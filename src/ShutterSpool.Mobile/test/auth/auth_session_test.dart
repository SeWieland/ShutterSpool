import 'dart:async';
import 'dart:convert';

import 'package:crypto/crypto.dart';
import 'package:flutter_secure_storage/flutter_secure_storage.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:jose/jose.dart';
import 'package:shutterspool_mobile/auth/auth_session.dart';
import 'package:shutterspool_mobile/data/offline_store.dart';

const issuer = 'https://identity.example.test/realms/photos';
const origin = 'https://photos.example.test:8443';
const clientId = 'shutterspool-mobile';

class _PhotoStore extends OfflineStore {
  bool interrupted = false;
  bool canFence = true;
  final removed = <OfflineIdentity>[];

  @override
  Future<void> lockIdentity(OfflineIdentity id) async {
    if (!canFence) throw Exception('Storage unavailable');
  }

  @override
  Future<void> signOut(OfflineIdentity id) async {
    if (interrupted) throw StateError('Interrupted');
    removed.add(id);
  }
}

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
  late JsonWebKey key;
  late Map<String, dynamic> publicKey;
  late JsonWebKey otherKey;
  late JsonWebKey signingKey;
  setUpAll(() {
    final generated = JsonWebKey.generate('RS256', keyBitLength: 2048).toJson();
    key = JsonWebKey.fromJson({...generated, 'kid': 'active'});
    otherKey = JsonWebKey.fromJson({
      ...JsonWebKey.generate('RS256', keyBitLength: 2048).toJson(),
      'kid': 'rotation',
    });
    publicKey = {
      for (final k in ['kty', 'n', 'e', 'kid']) k: key[k],
      'alg': 'RS256',
      'use': 'sig',
    };
  });

  setUp(() => FlutterSecureStorage.setMockInitialValues({}));

  late Uri authorization;
  late String access;
  late Map<String, dynamic> accessOverrides;
  late DateTime clock;
  late Map<String, dynamic> protectedHeaders;
  String sign(Map<String, dynamic> claims) {
    final builder = JsonWebSignatureBuilder()
      ..jsonContent = claims
      ..addRecipient(signingKey, algorithm: 'RS256');
    protectedHeaders.forEach(builder.setProtectedHeader);
    return builder.build().toCompactSerialization();
  }

  late Map<String, String> callbackOverrides;
  late int exchanges;
  late int keyReads;
  late bool redirectConfig;
  late bool discoveryUnavailable;
  late bool keysUnavailable;
  late bool redirectToken;
  late Map<String, dynamic> idOverrides;
  late String discoveryTokenEndpoint;
  late String? revocationEndpoint;
  late List<String> scopes;
  late List<Map<String, String>> revocations;
  late int revocationStatus;
  late Future<void> Function() revokeWait;
  final uncertainRemote = throwsA(
    isA<AuthFailure>().having(
      (failure) => failure.message,
      'message',
      contains('Remote sign-out could not be confirmed'),
    ),
  );
  late Future<void> Function() browserWait;
  late String Function(String) callback;
  late Future<void> Function() tokenWait;
  late int tokenStatus;
  late List<Uri> contacted;
  late bool publishRotated;
  late bool corruptSignature;
  late AuthSession Function() session;
  OfflineStore? photoStore;
  setUp(() {
    photoStore = null;
    clock = DateTime.utc(2026, 12, 1);
    exchanges = 0;
    keyReads = 0;
    accessOverrides = {};
    idOverrides = {};
    callbackOverrides = {};
    redirectConfig = false;
    discoveryUnavailable = false;
    keysUnavailable = false;
    redirectToken = false;
    discoveryTokenEndpoint = '$issuer/token';
    revocationEndpoint = '$issuer/revoke';
    scopes = ['openid', 'offline_access'];
    revocations = [];
    revocationStatus = 200;
    revokeWait = () async {};
    browserWait = () async {};
    callback = (url) => url;
    tokenWait = () async {};
    tokenStatus = 200;
    contacted = [];
    signingKey = key;
    protectedHeaders = {};
    publishRotated = false;
    corruptSignature = false;
    session = () => AuthSession(
      offlineStore: photoStore,
      clock: () => clock,
      browser: (url) async {
        authorization = url;
        await browserWait();
        return callback(
          Uri.parse(url.queryParameters['redirect_uri']!)
              .replace(
                queryParameters: {
                  'code': 'controlled-code',
                  'state': url.queryParameters['state']!,
                  'iss': issuer,
                  ...callbackOverrides,
                },
              )
              .toString(),
        );
      },
      clientFactory: () => MockClient((req) async {
        contacted.add(req.url);
        expect(req.followRedirects, isFalse);
        Object result;
        switch (req.url.toString()) {
          case '$origin/auth/config':
            if (discoveryUnavailable) return http.Response('', 503);
            if (redirectConfig) {
              return http.Response(
                '',
                302,
                headers: {'location': 'https://elsewhere.test/config'},
              );
            }
            result = {
              'authority': issuer,
              'mobile': {'clientId': clientId},
            };
          case '$issuer/.well-known/openid-configuration':
            result = {
              'issuer': issuer,
              'authorization_endpoint': '$issuer/login',
              'token_endpoint': discoveryTokenEndpoint,
              'jwks_uri': '$issuer/keys',
              'scopes_supported': scopes,
              'revocation_endpoint': ?revocationEndpoint,
            };
          case '$issuer/revoke':
            expect(req.method, 'POST');
            revocations.add(req.bodyFields);
            await revokeWait();
            return http.Response(
              '',
              revocationStatus,
              headers: {'location': 'https://elsewhere.test/revoke'},
            );
          case '$issuer/keys':
            keyReads++;
            if (keysUnavailable) return http.Response('', 503);
            result = {
              'keys': [
                publicKey,
                if (publishRotated)
                  {
                    for (final k in ['n', 'e', 'kid', 'kty']) k: otherKey[k],
                  },
              ],
            };
          case '$issuer/token':
            exchanges++;
            await tokenWait();
            if (tokenStatus != 200) return http.Response('', tokenStatus);
            if (redirectToken) {
              return http.Response(
                '',
                307,
                headers: {'location': 'https://elsewhere.test/token'},
              );
            }
            final form = req.bodyFields;
            expect(form['resource'], origin);
            expect(form['client_id'], clientId);
            final now = clock.millisecondsSinceEpoch ~/ 1000;
            final common = {
              'iss': issuer,
              'iat': now,
              'exp': now + 60,
              'sub': 'photographer',
            };
            access = sign({
              ...common,
              'azp': clientId,
              'typ': 'Bearer',
              'aud': origin,
              ...accessOverrides,
            });
            if (corruptSignature) {
              final parts = access.split('.');
              parts[2] =
                  '${parts[2][0] == 'A' ? 'B' : 'A'}${parts[2].substring(1)}';
              access = parts.join('.');
            }
            result = {
              'token_type': 'Bearer',
              'access_token': access,
              'refresh_token': 'controlled-refresh-$exchanges',
            };
            if (form['grant_type'] == 'authorization_code') {
              expect(form['code'], 'controlled-code');
              expect(
                form['redirect_uri'],
                'https://mobile-auth.shutterspool.com/oauth/callback',
              );
              expect(
                authorization.queryParameters['code_challenge_method'],
                'S256',
              );
              expect(
                authorization.queryParameters['code_challenge'],
                base64UrlEncode(
                  sha256.convert(utf8.encode(form['code_verifier']!)).bytes,
                ).replaceAll('=', ''),
              );
              (result as Map)['id_token'] = sign({
                ...common,
                'aud': clientId,
                'nonce': authorization.queryParameters['nonce'],
                ...idOverrides,
              });
            } else {
              expect(form['refresh_token'], startsWith('controlled-refresh-'));
            }
          default:
            fail('Unexpected HTTP recipient.');
        }
        return http.Response(jsonEncode(result), 200);
      }),
    );
  });

  test(
    'a rate-limited token refresh can be retried without signing in again',
    () async {
      final auth = session();
      await auth.signIn(origin);
      clock = clock.add(const Duration(seconds: 61));
      tokenStatus = 429;
      await expectLater(
        auth.bearer(Uri.parse(origin), generation: auth.generation),
        throwsA(
          isA<AuthFailure>().having((error) => error.transient, 'transient', true),
        ),
      );
      tokenStatus = 200;
      final token = await auth.bearer(
        Uri.parse(origin),
        generation: auth.generation,
      );
      expect(token, access);
      expect(exchanges, 3);
    },
  );

  test('offline restore keeps the saved identity and verifies a fresh bearer on reconnect', () async {
    await session().signIn(origin);
    clock = clock.add(const Duration(days: 400));
    discoveryUnavailable = true;
    final restored = session();
    expect(await restored.restore(), isTrue);
    expect(restored.identity, (origin: origin, issuer: issuer, subject: 'photographer'));
    await expectLater(
      restored.bearer(Uri.parse(origin), generation: restored.generation),
      throwsA(isA<AuthFailure>().having((e) => e.transient, 'temporary failure', isTrue)),
    );
    expect(exchanges, 1);
    discoveryUnavailable = false;
    await restored.bearer(Uri.parse(origin), generation: restored.generation);
    expect(exchanges, 2);
  });

  test('a rejected refresh stays locked through an offline restart', () async {
    final auth = session();
    await auth.signIn(origin);
    tokenStatus = 400;
    await expectLater(
      auth.refreshBearer(Uri.parse(origin), access, generation: auth.generation),
      throwsA(isA<AuthFailure>()),
    );
    discoveryUnavailable = true;
    final restarted = session();
    await expectLater(restarted.restore(), throwsA(isA<AuthFailure>()));
    expect(restarted.identity, isNull);
    expect(restarted.locked, isTrue);
  });

  test('an issuer outage during rotation leaves the verified account available offline', () async {
    final auth = session();
    await auth.signIn(origin);
    clock = clock.add(const Duration(hours: 1));
    keysUnavailable = true;
    revocationStatus = 503;
    await expectLater(
      auth.bearer(Uri.parse(origin), generation: auth.generation),
      throwsA(isA<AuthFailure>().having((e) => e.transient, 'temporary failure', isTrue)),
    );
    expect(auth.subject, 'photographer');
  });

  test('an interrupted sign-out finishes removing the account before restore', () async {
    final photos = _PhotoStore();
    photoStore = photos;
    final auth = session();
    await auth.signIn(origin);
    final identity = auth.identity!;
    photos.interrupted = true;
    await expectLater(auth.signOut(), throwsA(isA<AuthFailure>()));
    discoveryUnavailable = true;
    photos.interrupted = false;
    expect(await session().restore(), isFalse);
    expect(photos.removed, [identity]);
    expect(await session().restore(), isFalse);
  });

  test('a cache failure during login permits connected use and fences offline copies across restart', () async {
    photoStore = _PhotoStore()..canFence = false;
    final auth = session();
    await auth.signIn(origin);
    expect(await auth.bearer(Uri.parse(origin), generation: auth.generation), access);
    expect(auth.availablePhotoStore, isNull);
    discoveryUnavailable = true;
    final restarted = session();
    expect(await restarted.restore(), isTrue);
    expect(restarted.availablePhotoStore, isNull);
  });

  test('signs in, restores, and refreshes once for simultaneous requests to the original instance', () async {
    final auth = session();
    await auth.signIn('$origin/');
    expect(auth.subject, 'photographer');
    expect(authorization.queryParameters['resource'], origin);
    expect(authorization.queryParameters['scope'], 'openid offline_access');
    expect(
      authorization.queryParameters['prompt']!.split(' '),
      contains('login'),
    );
    final restored = session();
    expect(await restored.restore(), isTrue);
    final resource = Uri.parse('$origin/api/workspaces');
    expect(
      await restored.bearer(resource, generation: restored.generation),
      access,
    );
    clock = clock.add(const Duration(minutes: 2));
    final tokens = await Future.wait(
      List.generate(
        2,
        (_) => restored.bearer(resource, generation: restored.generation),
      ),
    );
    expect(tokens, [access, access]);
    expect(exchanges, 2);
    expect(keyReads, 2);
    await expectLater(
      restored.bearer(
        Uri.parse('https://photos.example.test/api'),
        generation: restored.generation,
      ),
      throwsA(isA<AuthFailure>()),
    );
    await restored.signOut();
    expect(revocations, [
      {
        'client_id': clientId,
        'token_type_hint': 'refresh_token',
        'token': 'controlled-refresh-2',
      },
    ]);
  });

  test(
    'an external provider without offline scope keeps ordinary sign-in',
    () async {
      scopes = ['openid'];
      await session().signIn(origin);
      expect(authorization.queryParameters['scope'], 'openid');
    },
  );

  test(
    'a validated invalid_scope retries once with fresh ordinary authorization',
    () async {
      final requests = <Uri>[];
      callback = (url) {
        requests.add(authorization);
        if (requests.length > 1) return url;
        final parsed = Uri.parse(url);
        return parsed
            .replace(
              queryParameters: {...parsed.queryParameters}
                ..remove('code')
                ..['error'] = 'invalid_scope',
            )
            .toString();
      };
      final auth = session();
      await auth.signIn(origin);
      expect(requests.map((r) => r.queryParameters['scope']), [
        'openid offline_access',
        'openid',
      ]);
      for (final parameter in ['nonce', 'state', 'code_challenge']) {
        expect(
          requests.first.queryParameters[parameter],
          isNot(requests.last.queryParameters[parameter]),
        );
      }
      expect(exchanges, 1);
      expect(auth.signInNotice, contains('ordinary session lifetime'));
    },
  );

  test('a forged invalid_scope callback cannot trigger fallback', () async {
    var attempts = 0;
    callback = (url) {
      attempts++;
      final parsed = Uri.parse(url);
      return parsed
          .replace(
            queryParameters: {...parsed.queryParameters}
              ..remove('code')
              ..['state'] = 'foreign'
              ..['error'] = 'invalid_scope',
          )
          .toString();
    };
    await expectLater(session().signIn(origin), throwsA(isA<AuthFailure>()));
    expect(attempts, 1);
    expect(exchanges, 0);
  });

  test('an unavailable previous revoker leaves a warning without blocking new sign-in', () async {
    await session().signIn(origin);
    revocationStatus = 503;
    final auth = session();
    await auth.signIn(origin);
    expect(auth.subject, 'photographer');
    expect(exchanges, 2);
    expect(
      auth.signInNotice,
      contains('Previous remote sign-out could not be confirmed'),
    );
  });

  test('cancelling account replacement reports failed previous revocation to the active sign-out', () async {
    final auth = session();
    await auth.signIn(origin);
    final started = Completer<void>();
    final finish = Completer<void>();
    revocationStatus = 503;
    revokeWait = () {
      started.complete();
      return finish.future;
    };
    final signIn = expectLater(
      auth.signIn(origin),
      throwsA(isA<AuthFailure>()),
    );
    await started.future;
    final signOut = expectLater(auth.signOut(), uncertainRemote);
    finish.complete();
    await Future.wait([signIn, signOut]);
    expect(await session().restore(), isFalse);
    expect(revocations, hasLength(1));
  });

  test('cancelling the next browser login retains a completed remote revocation failure', () async {
    final auth = session();
    await auth.signIn(origin);
    revocationStatus = 503;
    final opened = Completer<void>();
    final close = Completer<void>();
    browserWait = () {
      opened.complete();
      return close.future;
    };
    final attempt = expectLater(
      auth.signIn(origin),
      throwsA(isA<AuthFailure>()),
    );
    await opened.future;
    await expectLater(auth.signOut(), uncertainRemote);
    close.complete();
    await attempt;
    expect(await session().restore(), isFalse);
    expect(revocations, hasLength(1));
  });

  test('a long-idle device accepts only a verified replacement after key retirement', () async {
    await session().signIn(origin);
    clock = clock.add(const Duration(days: 70));
    signingKey = otherKey;
    final oldKey = publicKey;
    publicKey = {
      for (final k in ['n', 'e', 'kid', 'kty']) k: otherKey[k],
    };
    try {
      final restored = session();
      expect(await restored.restore(), isTrue);
      expect(restored.subject, 'photographer');
      expect(exchanges, 2);
      expect(
        await restored.bearer(
          Uri.parse(origin),
          generation: restored.generation,
        ),
        access,
      );
    } finally {
      publicKey = oldKey;
    }
  });

  test('an existing ordinary session can upgrade its old storage binding and sign out', () async {
    await session().signIn(origin);
    const storage = FlutterSecureStorage();
    final entry = (await storage.readAll()).entries.single;
    final record = jsonDecode(entry.value) as Map<String, dynamic>;
    (record['binding'] as Map).remove('revocation');
    record.remove('expiry');
    await storage.write(key: entry.key, value: jsonEncode(record));
    final restored = session();
    expect(await restored.restore(), isTrue);
    await restored.signOut();
    expect(revocations.single['token'], 'controlled-refresh-1');
  });

  test('a redirected revocation clears local credentials and reports an unconfirmed remote sign-out', () async {
    final auth = session();
    await auth.signIn(origin);
    revocationStatus = 307;
    await expectLater(
      auth.signOut(),
      throwsA(
        isA<AuthFailure>().having(
          (error) => error.message,
          'message',
          contains('on this device'),
        ),
      ),
    );
    expect(contacted.any((url) => url.host == 'elsewhere.test'), isFalse);
    expect(revocations, hasLength(1));
    expect(auth.subject, isNull);
    expect(await session().restore(), isFalse);
  });

  test('restore refuses a changed revocation endpoint', () async {
    await session().signIn(origin);
    revocationEndpoint = 'https://elsewhere.test/revoke';
    await expectLater(session().restore(), throwsA(isA<AuthFailure>()));
    expect(contacted.any((url) => url.host == 'elsewhere.test'), isFalse);
  });

  for (final invalid in [
    {'iss': '$issuer/sibling'},
    {'state': 'foreign'},
  ]) {
    test(
      'rejects callback with mismatched ${invalid.keys.single} before exchanging',
      () async {
        callbackOverrides = invalid;
        await expectLater(
          session().signIn(origin),
          throwsA(isA<AuthFailure>()),
        );
        expect(exchanges, 0);
      },
    );
  }

  for (final seconds in [3, 30]) {
    test('signs in when the issuer clock is $seconds seconds ahead', () async {
      final issued = clock.millisecondsSinceEpoch ~/ 1000 + seconds;
      idOverrides = {'iat': issued, 'nbf': issued, 'exp': issued + 300};
      accessOverrides = {'iat': issued, 'nbf': issued, 'exp': issued + 300};
      final auth = session();
      await auth.signIn(origin);
      expect(
        await auth.bearer(Uri.parse(origin), generation: auth.generation),
        access,
      );
    });
  }

  for (final tokenType in ['ID', 'access']) {
    for (final claim in ['iat', 'nbf']) {
      test('rejects a $tokenType token with $claim 31 seconds ahead', () async {
        final overrides = tokenType == 'ID' ? idOverrides : accessOverrides;
        overrides[claim] = clock.millisecondsSinceEpoch ~/ 1000 + 31;
        await expectLater(
          session().signIn(origin),
          throwsA(isA<AuthFailure>()),
        );
      });
    }
  }

  for (final (reason, claims) in [
    ('at exact expiry', (int now) => {'iat': now - 60, 'exp': now}),
    (
      'with nbf equal to expiry',
      (int now) => {'nbf': now + 10, 'exp': now + 10},
    ),
    ('with nbf after expiry', (int now) => {'nbf': now + 11, 'exp': now + 10}),
    ('with a nonnumeric nbf', (int _) => {'nbf': 'tomorrow'}),
  ]) {
    test('rejects a signed bearer $reason', () async {
      accessOverrides = claims(clock.millisecondsSinceEpoch ~/ 1000);
      await expectLater(session().signIn(origin), throwsA(isA<AuthFailure>()));
    });
  }

  for (final invalid in <Map<String, dynamic>>[
    {
      'aud': [origin, 'web'],
    },
    {'aud': 'https://photos.example.test'},
    {'azp': 'web'},
    {'iss': '$issuer/sibling'},
    {'sub': 'another-account'},
    {'typ': 'ID'},
    {'exp': 0},
    {'nbf': 2000000000},
  ]) {
    test(
      'rejects invalid signed bearer ${invalid.keys.single} ${invalid.values.single}',
      () async {
        accessOverrides = invalid;
        final auth = session();
        await expectLater(auth.signIn(origin), throwsA(isA<AuthFailure>()));
        expect(auth.subject, isNull);
        expect(await session().restore(), isFalse);
      },
    );
  }

  test(
    'a token-supplied key cannot replace the trusted issuer signing key',
    () async {
      signingKey = JsonWebKey.fromJson({...otherKey.toJson(), 'kid': 'active'});
      protectedHeaders = {
        'jwk': {
          for (final field in ['kty', 'n', 'e', 'kid'])
            field: signingKey[field],
        },
      };
      final auth = session();
      await expectLater(auth.signIn(origin), throwsA(isA<AuthFailure>()));
      expect(keyReads, greaterThan(0));
      expect(auth.subject, isNull);
      expect(await session().restore(), isFalse);
      expect(
        contacted.every(
          (url) =>
              url.origin == Uri.parse(origin).origin ||
              url.origin == Uri.parse(issuer).origin,
        ),
        isTrue,
      );
    },
  );

  test('rejects an invalid ID token nonce', () async {
    idOverrides = {'nonce': 'foreign'};
    await expectLater(session().signIn(origin), throwsA(isA<AuthFailure>()));
  });

  test('registered callback path, scheme, origin, and single-valued arguments are exact', () async {
    for (final transform in <String Function(String)>[
      (url) => url.replaceFirst('/oauth/callback', '/callback'),
      (url) => url.replaceFirst('https:', 'http:'),
      (url) => url.replaceFirst('.com/', '.com:443/'),
      (url) => '$url&code=duplicate',
      (url) => '$url#fragment',
    ]) {
      callback = transform;
      await expectLater(session().signIn(origin), throwsA(isA<AuthFailure>()));
      expect(exchanges, 0);
    }
  });

  test('restore verifies the persisted bearer against current issuer keys before reuse', () async {
    await session().signIn(origin);
    final oldKey = publicKey;
    publicKey = {...oldKey, 'n': otherKey['n'], 'e': otherKey['e']};
    try {
      final restored = session();
      await expectLater(restored.restore(), throwsA(isA<AuthFailure>()));
      expect(restored.subject, isNull);
      expect(exchanges, 1);
    } finally {
      publicKey = oldKey;
    }
  });

  test(
    'rejects an additional untrusted ID token audience even when azp matches',
    () async {
      idOverrides = {
        'aud': [clientId, 'other-client'],
        'azp': clientId,
      };
      await expectLater(session().signIn(origin), throwsA(isA<AuthFailure>()));
    },
  );

  test(
    'corrupt access signatures prevent initial sign-in and refresh',
    () async {
      corruptSignature = true;
      final auth = session();
      await expectLater(auth.signIn(origin), throwsA(isA<AuthFailure>()));
      corruptSignature = false;
      await auth.signIn(origin);
      clock = clock.add(const Duration(minutes: 2));
      corruptSignature = true;
      await expectLater(
        auth.bearer(Uri.parse(origin), generation: auth.generation),
        throwsA(isA<AuthFailure>()),
      );
    },
  );

  test('rotation rereads the bound key set once during the cooldown', () async {
    final auth = session();
    await auth.signIn(origin);
    clock = clock.add(const Duration(minutes: 2));
    signingKey = otherKey;
    for (var i = 0; i < 2; i++) {
      await expectLater(
        auth.bearer(Uri.parse(origin), generation: auth.generation),
        throwsA(isA<AuthFailure>()),
      );
    }
    expect(keyReads, 2);
    clock = clock.add(const Duration(seconds: 31));
    publishRotated = true;
    expect(
      await auth.bearer(Uri.parse(origin), generation: auth.generation),
      access,
    );
    expect(keyReads, 3);
  });

  test('sign-out during refresh discards a late response and clears protected storage', () async {
    final auth = session();
    await auth.signIn(origin);
    final started = Completer<void>();
    final completed = Completer<void>();
    tokenWait = () {
      started.complete();
      return completed.future;
    };
    clock = clock.add(const Duration(minutes: 2));
    final pending = expectLater(
      auth.bearer(Uri.parse(origin), generation: auth.generation),
      throwsA(isA<AuthFailure>()),
    );
    await started.future;
    await expectLater(auth.signOut(), uncertainRemote);
    completed.complete();
    await pending;
    expect(revocations.map((r) => r['token']), [
      'controlled-refresh-1',
      'controlled-refresh-2',
    ]);
    expect(await session().restore(), isFalse);
    expect(auth.subject, isNull);
  });

  test(
    'a cancelled browser callback cannot exchange or resurrect its session',
    () async {
      final started = Completer<void>();
      final completed = Completer<void>();
      browserWait = () {
        started.complete();
        return completed.future;
      };
      final auth = session();
      final pending = expectLater(
        auth.signIn(origin),
        throwsA(isA<AuthFailure>()),
      );
      await started.future;
      await auth.signOut();
      await pending;
      completed.complete();
      await Future<void>.delayed(Duration.zero);
      expect(exchanges, 0);
      expect(auth.origin, isNull);
    },
  );

  test('a grant received after sign-in was cancelled is revoked', () async {
    final started = Completer<void>();
    final released = Completer<void>();
    tokenWait = () {
      started.complete();
      return released.future;
    };
    final auth = session();
    final pending = expectLater(
      auth.signIn(origin),
      throwsA(isA<AuthFailure>()),
    );
    await started.future;
    await expectLater(auth.signOut(), uncertainRemote);
    released.complete();
    await pending;
    expect(revocations.single['token'], 'controlled-refresh-1');
    expect(await session().restore(), isFalse);
  });

  test('lost issuance response reports uncertain revocation and leaves local storage empty', () async {
    tokenWait = () async =>
        throw http.ClientException('Synthetic response lost');
    final auth = session();
    await expectLater(auth.signIn(origin), throwsA(isA<AuthFailure>()));
    await expectLater(auth.signOut(), uncertainRemote);
    expect(await session().restore(), isFalse);
    expect(revocations, isEmpty);
  });

  test('failed revocation of a late rotated token cannot report confirmed sign-out', () async {
    final auth = session();
    await auth.signIn(origin);
    final started = Completer<void>();
    final released = Completer<void>();
    tokenWait = () {
      started.complete();
      return released.future;
    };
    clock = clock.add(const Duration(minutes: 2));
    final pending = expectLater(
      auth.bearer(Uri.parse(origin), generation: auth.generation),
      throwsA(isA<AuthFailure>()),
    );
    await started.future;
    await expectLater(auth.signOut(), uncertainRemote);
    revocationStatus = 503;
    released.complete();
    await pending;
    expect(revocations.last['token'], 'controlled-refresh-2');
    expect(await session().restore(), isFalse);
  });

  test('restoring refuses changed token recipient before transmitting saved refresh', () async {
    await session().signIn(origin);
    clock = clock.add(const Duration(minutes: 2));
    discoveryTokenEndpoint = 'https://elsewhere.test/token';
    await expectLater(session().restore(), throwsA(isA<AuthFailure>()));
    expect(exchanges, 1);
    expect(contacted.any((url) => url.host == 'elsewhere.test'), isFalse);
  });

  test('rejects cross-origin discovery and token redirects', () async {
    redirectConfig = true;
    await expectLater(session().signIn(origin), throwsA(isA<AuthFailure>()));
    expect(exchanges, 0);
    redirectConfig = false;
    redirectToken = true;
    await expectLater(session().signIn(origin), throwsA(isA<AuthFailure>()));
    expect(exchanges, 1);
    expect(contacted.any((url) => url.host == 'elsewhere.test'), isFalse);
  });
}
