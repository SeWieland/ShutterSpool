import 'dart:async';
import 'dart:convert';
import 'dart:math';

import 'package:crypto/crypto.dart';
import 'package:flutter/foundation.dart';
import 'package:flutter/services.dart';
import 'package:flutter_secure_storage/flutter_secure_storage.dart';
import 'package:flutter_web_auth_2/flutter_web_auth_2.dart';
import 'package:http/http.dart' as http;

import '../data/offline_store.dart';
import 'oidc.dart';
import 'token_verifier.dart';

export 'oidc.dart' show AuthFailure;

const _storageKey = 'shutterspool.oidc.session.v1';
const _unconfirmedSignOut = AuthFailure(
  'Signed out on this device. Remote sign-out could not be confirmed. '
  'You can revoke app access in your identity account.',
);
const _ordinarySessionNotice =
    'This provider uses its ordinary session lifetime for this app. You may need to sign in again sooner.';

class _Connection {
  _Connection(
    this.verifier,
    this.subject,
    this.nonce,
    this.access,
    this.refresh,
    this.expiry,
  );
  final TokenVerifier verifier;
  final String subject;
  final String nonce;
  final String access;
  final String? refresh;
  final int expiry;
}

class AuthSession {
  AuthSession({
    http.Client Function()? clientFactory,
    Future<String> Function(Uri)? browser,
    DateTime Function()? clock,
    this.offlineStore,
  }) : _clientFactory = clientFactory ?? http.Client.new,
       _browser = browser ?? _openBrowser,
       _clock = clock ?? DateTime.now;

  final http.Client Function() _clientFactory;
  final Future<String> Function(Uri) _browser;
  final DateTime Function() _clock;
  final OfflineStore? offlineStore;
  VoidCallback? onIdentityLocked;
  final _storage = const FlutterSecureStorage();
  Future<void> _storageQueue = Future.value();
  _Connection? _session;
  OfflineIdentity? _identity;
  bool _needsVerification = false;
  bool _cacheFenced = true;
  Future<void>? _reconnecting;
  bool _locked = false;
  Future<String>? _refreshing;
  AuthTransport? _transport;
  Completer<void>? _cancellation;
  int _generation = 0;
  bool _exchanging = false;
  bool _grantUnconfirmed = false;
  Future<bool>? _forgetting;
  final List<String> _notices = [];

  String get signInNotice => _notices.join(' ');
  OfflineIdentity? get identity => _locked ? null : _identity;
  OfflineStore? get availablePhotoStore => _cacheFenced ? offlineStore : null;
  bool get locked => _locked;
  bool get awaitingVerification => _needsVerification;
  Uri? get origin => identity == null ? null : Uri.parse(identity!.origin);
  String? get subject => identity?.subject;
  int get generation => _generation;

  static Future<String> _openBrowser(Uri uri) async {
    try {
      return await FlutterWebAuth2.authenticate(
        url: uri.toString(),
        callbackUrlScheme: 'https',
        options: const FlutterWebAuth2Options(
          httpsHost: 'mobile-auth.shutterspool.com',
          httpsPath: '/oauth/callback',
        ),
      );
    } on PlatformException catch (error) {
      if (error.code == 'CANCELED') throw cancelled;
      throw const AuthFailure(
        'The browser could not finish sign-in. Please try again.',
      );
    }
  }

  static String _random() {
    final random = Random.secure();
    return base64UrlEncode(List.generate(32, (_) => random.nextInt(256)))
        .replaceAll('=', '');
  }

  int _reset() {
    _generation++;
    _exchanging = false;
    _grantUnconfirmed = false;
    _notices.clear();
    _session = null;
    _identity = null;
    _needsVerification = false;
    _cacheFenced = true;
    _reconnecting = null;
    _locked = false;
    _refreshing = null;
    _cancellation?.complete();
    _cancellation = null;
    _transport?.client.close();
    _transport = null;
    return generation;
  }

  void _check(int expected) {
    if (expected != generation) throw cancelled;
  }

  Future<T> _safe<T>(Future<T> Function() work) async {
    try {
      return await work();
    } on AuthFailure {
      rethrow;
    } catch (_) {
      // Parsing, platform and verifier exceptions may contain credentials or callback arguments.
      throw invalidSession;
    }
  }

  Future<T> _stored<T>(Future<T> Function() work) {
    final result = _storageQueue.then((_) => work());
    _storageQueue = result.then<void>((_) {}, onError: (Object _) {});
    return result;
  }

  Future<void> signOut() {
    final previous = _session?.verifier.provider;
    final uncertain = _exchanging || _grantUnconfirmed;
    _reset();
    return _safe(() async {
      if (!await _forget(previous, clearPhotos: true) || uncertain) {
        throw _unconfirmedSignOut;
      }
    });
  }

  Future<bool> _forget(
    OidcProvider? previous, {
    bool clearPhotos = false,
  }) async {
    final pending = _forgetting;
    final current = _forgetStored(previous, clearPhotos);
    _forgetting = current;
    try {
      final cleared = await current;
      return (await pending ?? true) && cleared;
    } finally {
      if (identical(_forgetting, current)) _forgetting = null;
    }
  }

  Future<bool> _forgetStored(OidcProvider? previous, bool clearPhotos) async {
    final saved = await _stored(() async {
      final saved = await _storage.read(key: _storageKey);
      if (saved != null && offlineStore != null) {
        Object? record;
        try {
          record = jsonDecode(saved);
        } on FormatException {
          // A malformed saved connection cannot identify a cache to reopen.
        }
        if (record is Map<String, dynamic>) {
          final remove = clearPhotos || record['signedOut'] == true;
          // Keep the account addressable until interrupted removal or reauthentication finishes.
          await _storage.write(
            key: _storageKey,
            value: jsonEncode({
              'binding': record['binding'],
              'subject': record['subject'],
              'locked': true,
              if (remove) 'signedOut': true,
            }),
          );
          if (!remove) return saved;
          await offlineStore!.signOut(_savedIdentity(record));
        }
      }
      await _storage.delete(key: _storageKey);
      return saved;
    });
    if (saved == null) return true;
    try {
      final record = jsonDecode(saved) as Map<String, dynamic>;
      if (record['refresh'] == null) return true;
      final binding = record['binding'] as Map<String, dynamic>;
      // Old app builds pinned only the token endpoint. Never send a legacy
      // credential to a newly discovered host on sign-out.
      final endpoint = binding.containsKey('revocation')
          ? httpsUri(binding['revocation'])
          : previous?.revocation;
      if (endpoint == null ||
          (!binding.containsKey('revocation') &&
              endpoint.origin != httpsUri(binding['token']).origin)) {
        throw invalidSession;
      }
      await _revoke(
        endpoint,
        requiredText(binding['client']),
        requiredText(record['refresh']),
      );
      return true;
    } catch (_) {
      return false;
    }
  }

  Future<void> _revoke(Uri endpoint, String clientId, String refresh) async {
    final transport = AuthTransport(_clientFactory());
    try {
      await transport.json(
        endpoint,
        form: {
          'client_id': clientId,
          'token': refresh,
          'token_type_hint': 'refresh_token',
        },
        ignoreResponseBody: true,
      );
    } finally {
      transport.client.close();
    }
  }

  Future<void> signIn(String instance) => _safe(() async {
    final previous = _session?.verifier.provider;
    final uncertain = _exchanging || _grantUnconfirmed;
    final expected = _reset();
    final forgotten = await _forget(previous);
    _check(expected);
    if (!forgotten || uncertain) {
      _grantUnconfirmed = true;
      _notices.add(
        'Previous remote sign-out could not be confirmed. You can revoke app access in your previous identity account.',
      );
    }
    final selected = instanceOrigin(instance);
    final transport = _transport = AuthTransport(_clientFactory());
    final provider = await OidcProvider.discover(transport, selected);
    _check(expected);
    final cancellation = _cancellation = Completer<void>();
    var offline = provider.offlineAccess;
    late ({String code, String nonce, String verifier}) grant;
    try {
      grant = await _authorize(provider, cancellation, offline, expected);
    } on AuthFailure catch (failure) {
      if (!offline || failure != invalidScope) rethrow;
      offline = false;
      grant = await _authorize(provider, cancellation, offline, expected);
    }
    _check(expected);
    if (!offline) _notices.add(_ordinarySessionNotice);
    await _exchange(
      expected,
      TokenVerifier(provider, transport, _clock),
      grant.nonce,
      {
        'grant_type': 'authorization_code',
        'code': grant.code,
        'client_id': provider.clientId,
        'code_verifier': grant.verifier,
        'redirect_uri': callbackUrl,
        'resource': selected.origin,
      },
      requestedOffline: offline,
    );
    if (generation == expected) _grantUnconfirmed = false;
  });

  Future<({String code, String nonce, String verifier})> _authorize(
    OidcProvider provider,
    Completer<void> cancellation,
    bool offline,
    int expected,
  ) async {
    _check(expected);
    final state = _random();
    final nonce = _random();
    final verifier = _random();
    final challenge = base64UrlEncode(
      sha256.convert(ascii.encode(verifier)).bytes,
    ).replaceAll('=', '');
    final parameters = {
      ...provider.authorize.queryParameters,
      'response_type': 'code',
      'scope': offline ? 'openid offline_access' : 'openid',
      'prompt': offline ? 'login consent' : 'login',
      'client_id': provider.clientId,
      'redirect_uri': callbackUrl,
      'state': state,
      'nonce': nonce,
      'code_challenge': challenge,
      'code_challenge_method': 'S256',
      'resource': provider.origin.origin,
    };
    final response = await Future.any([
      _browser(provider.authorize.replace(queryParameters: parameters)),
      cancellation.future.then<String>((_) => throw cancelled),
    ]);
    _check(expected);
    return (
      code: authorizationCode(response, state, provider.issuer),
      nonce: nonce,
      verifier: verifier,
    );
  }

  Future<String> _exchange(
    int expected,
    TokenVerifier validator,
    String nonce,
    Map<String, String> form, {
    _Connection? old,
    bool requestedOffline = false,
  }) async {
    _check(expected);
    final provider = validator.provider;
    _exchanging = true;
    String? issued;
    var received = false;
    try {
      final tokens = await validator.transport.json(provider.token, form: form);
      issued = _refreshToken(tokens);
      received = true;
      _check(expected);
      final access = _accessToken(tokens);
      final subject = old != null && !tokens.containsKey('id_token')
          ? old.subject
          : await validator.idSubject(
              requiredText(tokens['id_token']),
              nonce,
              access,
              refresh: old != null,
            );
      if (old != null && subject != old.subject) throw invalidSession;
      final expiry = await validator.accessExpiry(access, subject);
      if (old == null) {
        _check(expected);
        // A fresh login must recheck photos retained from an invalid session.
        try {
          await offlineStore?.lockIdentity((
            origin: provider.origin.origin,
            issuer: provider.issuer,
            subject: subject,
          ));
        } on Exception {
          _check(expected);
          // Use the verified login online, but keep old copies inaccessible.
          _cacheFenced = false;
        }
      }
      await _publish(
        expected,
        _Connection(
          validator,
          subject,
          nonce,
          access,
          issued ?? old?.refresh,
          expiry,
        ),
      );
      final granted = tokens['scope'];
      if (requestedOffline &&
          (issued == null ||
              granted is String &&
                  !granted.split(' ').contains('offline_access'))) {
        _notices.add(_ordinarySessionNotice);
      }
      return access;
    } catch (failure) {
      // The provider may already have issued or rotated a grant when the response is lost.
      if (issued != null &&
          (generation != expected || issued != old?.refresh)) {
        try {
          final endpoint = provider.revocation;
          if (endpoint == null) throw invalidSession;
          await _revoke(endpoint, provider.clientId, issued);
        } catch (_) {
          if (generation == expected) _grantUnconfirmed = true;
          if (generation == expected &&
              old != null &&
              failure is AuthFailure &&
              failure.transient) {
            throw failure;
          }
          throw const AuthFailure(
            'App access could not be revoked. You can revoke it in your identity account.',
          );
        }
      } else if (generation == expected &&
          !received &&
          failure != requestRejected) {
        _grantUnconfirmed = true;
        if (old == null) {
          throw const AuthFailure(
            'Sign-in did not finish. Remote app access could not be confirmed. You can revoke app access in your identity account.',
          );
        }
      }
      rethrow;
    } finally {
      if (generation == expected) _exchanging = false;
    }
  }

  String _accessToken(Map<String, dynamic> tokens) {
    if (requiredText(tokens['token_type']).toLowerCase() != 'bearer') {
      throw invalidSession;
    }
    return requiredText(tokens['access_token']);
  }

  String? _refreshToken(Map<String, dynamic> tokens) =>
      tokens['refresh_token'] == null
      ? null
      : requiredText(tokens['refresh_token']);

  Future<void> _publish(int expected, _Connection next) async {
    await _stored(() {
      _check(expected);
      return _storage.write(
        key: _storageKey,
        value: jsonEncode({
          'binding': next.verifier.provider.binding,
          'subject': next.subject,
          'nonce': next.nonce,
          'access': next.access,
          'expiry': next.expiry,
          'refresh': next.refresh,
          if (!_cacheFenced) 'offlineDisabled': true,
        }),
      );
    });
    _check(expected);
    _session = next;
    final provider = next.verifier.provider;
    _identity = (
      origin: provider.origin.origin,
      issuer: provider.issuer,
      subject: next.subject,
    );
  }

  OfflineIdentity _savedIdentity(Map<String, dynamic> record) {
    final binding = record['binding'] as Map<String, dynamic>;
    return (
      origin: instanceOrigin(requiredText(binding['origin'])).origin,
      issuer: requiredText(binding['issuer']),
      subject: requiredText(record['subject']),
    );
  }

  Future<bool> restore() => _safe(() async {
    final expected = _reset();
    final saved = await _stored(() => _storage.read(key: _storageKey));
    _check(expected);
    if (saved == null) return false;
    final record = jsonDecode(saved) as Map<String, dynamic>;
    _identity = _savedIdentity(record);
    _cacheFenced = record['offlineDisabled'] != true;
    if (record['signedOut'] == true) {
      await _forget(null, clearPhotos: true);
      _check(expected);
      _identity = null;
      return false;
    }
    if (record['locked'] == true) {
      _locked = true;
      throw invalidSession;
    }
    _needsVerification = true;
    try {
      await _reconnect(expected, record: record);
    } on AuthFailure catch (failure) {
      if (!failure.transient) rethrow;
    }
    return true;
  });

  void verifyOnReconnect() {
    if (identity != null) _needsVerification = true;
  }

  Future<void> _reconnect(int expected, {Map<String, dynamic>? record}) async {
    final pending = _reconnecting ??= _verify(expected, record);
    try {
      await pending;
    } finally {
      if (identical(_reconnecting, pending)) _reconnecting = null;
    }
  }

  Future<void> _verify(int expected, Map<String, dynamic>? record) async {
    await _guardIdentity(expected, () async {
      await _refreshing;
      _check(expected);
      final saved =
          record ??
          jsonDecode(
            requiredText(await _stored(() => _storage.read(key: _storageKey))),
          ) as Map<String, dynamic>;
      if (saved['locked'] == true ||
          saved['signedOut'] == true ||
          _savedIdentity(saved) != identity) {
        throw invalidSession;
      }
      await _restoreConnection(expected, saved);
      _check(expected);
      _needsVerification = false;
    });
  }

  Future<T> _guardIdentity<T>(int expected, Future<T> Function() verify) async {
    try {
      return await _safe(verify);
    } on AuthFailure catch (failure) {
      _check(expected);
      if (!failure.transient && failure != cancelled) {
        _locked = true;
        _session = null;
        _needsVerification = false;
        onIdentityLocked?.call();
        await _stored(() async {
          _check(expected);
          final saved = await _storage.read(key: _storageKey);
          if (saved == null) return;
          final record = jsonDecode(saved) as Map<String, dynamic>;
          await _storage.write(
            key: _storageKey,
            value: jsonEncode({...record, 'locked': true}),
          );
          await offlineStore?.lockIdentity(_savedIdentity(record));
        });
      }
      rethrow;
    }
  }

  Future<void> _restoreConnection(
    int expected,
    Map<String, dynamic> record,
  ) async {
    final binding = record['binding'] as Map<String, dynamic>;
    final selected = instanceOrigin(requiredText(binding['origin']));
    _transport?.client.close();
    final transport = _transport = AuthTransport(_clientFactory());
    final provider = await OidcProvider.discover(transport, selected);
    _check(expected);
    final currentBinding = provider.binding;
    if (!binding.containsKey('revocation')) {
      currentBinding.remove('revocation');
      if (provider.revocation != null &&
          provider.revocation!.origin != provider.token.origin) {
        throw invalidSession;
      }
    }
    if (!mapEquals<String, dynamic>(currentBinding, binding)) {
      throw invalidSession;
    }
    final verifier = TokenVerifier(provider, transport, _clock);
    final sub = requiredText(record['subject']);
    final nonce = requiredText(record['nonce']);
    final access = requiredText(record['access']);
    // A long-idle device can outlive the access token's signing key. An
    // expired cached token is never reused; its replacement is fully verified.
    final cachedExpiry = record['expiry'];
    final int expiry;
    if (cachedExpiry is int &&
        cachedExpiry <= _clock().millisecondsSinceEpoch ~/ 1000) {
      expiry = cachedExpiry;
    } else {
      try {
        expiry = await verifier.accessExpiry(access, sub, allowExpired: true);
      } on AuthFailure catch (failure) {
        if (failure == signingKeyUnavailable) throw invalidSession;
        rethrow;
      }
    }
    _check(expected);
    final restored = _Connection(
      verifier,
      sub,
      nonce,
      access,
      record['refresh'] as String?,
      expiry,
    );
    if (_valid(restored)) {
      _session = restored;
    } else {
      await _refresh(expected, restored);
    }
  }

  bool _valid(_Connection session) =>
      session.expiry > _clock().millisecondsSinceEpoch ~/ 1000;

  Future<String> bearer(Uri recipient, {required int generation}) =>
      _bearer(recipient, generation, null);

  Future<String> refreshBearer(
    Uri recipient,
    String rejected, {
    required int generation,
  }) => _bearer(recipient, generation, rejected);

  Future<String> _bearer(Uri recipient, int generation, String? rejected) =>
      _safe(() async {
        _check(generation);
        if (identity == null ||
            recipient.scheme != 'https' ||
            recipient.authority.contains('@') ||
            recipient.hasFragment ||
            recipient.origin != identity!.origin) {
          throw invalidSession;
        }
        if (_needsVerification) await _reconnect(generation);
        _check(generation);
        final session = _session;
        if (session == null) throw invalidSession;
        if (_valid(session) && session.access != rejected) {
          return session.access;
        }
        final refresh = _refreshing ??= _guardIdentity(
          generation,
          () => _refresh(generation, session),
        );
        try {
          final token = await refresh;
          _check(generation);
          return token;
        } finally {
          if (identical(_refreshing, refresh)) _refreshing = null;
        }
      });

  Future<String> _refresh(int expected, _Connection old) async {
    _check(expected);
    final original = old.verifier.provider;
    final refresh = old.refresh;
    if (refresh == null) {
      throw const AuthFailure('Your session expired. Please sign in again.');
    }
    return _exchange(expected, old.verifier, old.nonce, {
      'grant_type': 'refresh_token',
      'refresh_token': refresh,
      'client_id': original.clientId,
      'resource': original.origin.origin,
    }, old: old);
  }
}
