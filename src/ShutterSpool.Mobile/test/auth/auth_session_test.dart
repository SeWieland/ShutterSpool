import 'dart:async';
import 'dart:convert';

import 'package:crypto/crypto.dart';
import 'package:flutter_secure_storage/flutter_secure_storage.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:jose/jose.dart';
import 'package:shutterspool_mobile/auth/auth_session.dart';

const issuer = 'https://identity.example.test/realms/photos';
const origin = 'https://photos.example.test:8443';
const clientId = 'shutterspool-mobile';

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
  late bool redirectToken;
  late Map<String, dynamic> idOverrides;
  late String discoveryTokenEndpoint;
  late Future<void> Function() browserWait;
  late String Function(String) callback;
  late Future<void> Function() tokenWait;
  late List<Uri> contacted;
  late bool publishRotated;
  late bool corruptSignature;
  late AuthSession Function() session;
  setUp(() {
    clock = DateTime.utc(2026, 12, 1);
    exchanges = 0;
    keyReads = 0;
    accessOverrides = {};
    idOverrides = {};
    callbackOverrides = {};
    redirectConfig = false;
    redirectToken = false;
    discoveryTokenEndpoint = '$issuer/token';
    browserWait = () async {};
    callback = (url) => url;
    tokenWait = () async {};
    contacted = [];
    signingKey = key;
    protectedHeaders = {};
    publishRotated = false;
    corruptSignature = false;
    session = () => AuthSession(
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
            };
          case '$issuer/keys':
            keyReads++;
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
              'refresh_token': 'controlled-refresh',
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
              expect(form['refresh_token'], 'controlled-refresh');
            }
          default:
            fail('Unexpected HTTP recipient.');
        }
        return http.Response(jsonEncode(result), 200);
      }),
    );
  });

  test('signs in, restores, and refreshes once for simultaneous requests to the original instance', () async {
    final auth = session();
    await auth.signIn('$origin/');
    expect(auth.subject, 'photographer');
    expect(authorization.queryParameters['resource'], origin);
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
    await auth.signOut();
    completed.complete();
    await pending;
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
