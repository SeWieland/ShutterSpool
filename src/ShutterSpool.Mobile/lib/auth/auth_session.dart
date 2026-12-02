import 'dart:async';
import 'dart:convert';
import 'dart:math';

import 'package:crypto/crypto.dart';
import 'package:flutter/foundation.dart';
import 'package:flutter/services.dart';
import 'package:flutter_secure_storage/flutter_secure_storage.dart';
import 'package:flutter_web_auth_2/flutter_web_auth_2.dart';
import 'package:http/http.dart' as http;

import 'oidc.dart';
import 'token_verifier.dart';

export 'oidc.dart' show AuthFailure;

const _storageKey = 'shutterspool.oidc.session.v1';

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
  }) : _clientFactory = clientFactory ?? http.Client.new,
       _browser = browser ?? _openBrowser,
       _clock = clock ?? DateTime.now;

  final http.Client Function() _clientFactory;
  final Future<String> Function(Uri) _browser;
  final DateTime Function() _clock;
  final _storage = const FlutterSecureStorage();
  Future<void> _storageQueue = Future.value();
  _Connection? _session;
  Future<String>? _refreshing;
  AuthTransport? _transport;
  Completer<void>? _cancellation;
  int _generation = 0;

  Uri? get origin => _session?.verifier.provider.origin;
  String? get subject => _session?.subject;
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
    _session = null;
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
    _reset();
    return _safe(() => _stored(() => _storage.delete(key: _storageKey)));
  }

  Future<void> signIn(String instance) => _safe(() async {
    final expected = _reset();
    await _stored(() => _storage.delete(key: _storageKey));
    _check(expected);
    final selected = instanceOrigin(instance);
    final transport = _transport = AuthTransport(_clientFactory());
    final provider = await OidcProvider.discover(transport, selected);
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
      'scope': 'openid',
      'client_id': provider.clientId,
      'redirect_uri': callbackUrl,
      'state': state,
      'nonce': nonce,
      'code_challenge': challenge,
      'code_challenge_method': 'S256',
      'resource': selected.origin,
    };
    final cancellation = _cancellation = Completer<void>();
    final response = await Future.any([
      _browser(provider.authorize.replace(queryParameters: parameters)),
      cancellation.future.then<String>((_) => throw cancelled),
    ]);
    _check(expected);
    final code = authorizationCode(response, state, provider.issuer);
    final tokens = await transport.json(
      provider.token,
      form: {
        'grant_type': 'authorization_code',
        'code': code,
        'client_id': provider.clientId,
        'code_verifier': verifier,
        'redirect_uri': callbackUrl,
        'resource': selected.origin,
      },
    );
    _check(expected);
    final access = _accessToken(tokens);
    final validator = TokenVerifier(provider, transport, _clock);
    final subject = await validator.idSubject(
      requiredText(tokens['id_token']),
      nonce,
      access,
    );
    final expiry = await validator.accessExpiry(access, subject);
    await _publish(
      expected,
      _Connection(
        validator,
        subject,
        nonce,
        access,
        _refreshToken(tokens),
        expiry,
      ),
    );
  });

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
          'refresh': next.refresh,
        }),
      );
    });
    _check(expected);
    _session = next;
  }

  Future<bool> restore() => _safe(() async {
    final expected = _reset();
    final saved = await _stored(() => _storage.read(key: _storageKey));
    _check(expected);
    if (saved == null) return false;
    final record = jsonDecode(saved) as Map<String, dynamic>;
    final binding = record['binding'] as Map<String, dynamic>;
    final selected = instanceOrigin(requiredText(binding['origin']));
    final transport = _transport = AuthTransport(_clientFactory());
    final provider = await OidcProvider.discover(transport, selected);
    _check(expected);
    if (!mapEquals<String, dynamic>(provider.binding, binding)) {
      throw invalidSession;
    }
    final verifier = TokenVerifier(provider, transport, _clock);
    final sub = requiredText(record['subject']);
    final nonce = requiredText(record['nonce']);
    final access = requiredText(record['access']);
    final expiry = await verifier.accessExpiry(access, sub, allowExpired: true);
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
    return true;
  });

  bool _valid(_Connection session) =>
      session.expiry > _clock().millisecondsSinceEpoch ~/ 1000;

  Future<String> bearer(Uri recipient, {required int generation}) =>
      _safe(() async {
        _check(generation);
        final session = _session;
        if (session == null ||
            recipient.scheme != 'https' ||
            recipient.authority.contains('@') ||
            recipient.hasFragment ||
            recipient.origin != session.verifier.provider.origin.origin) {
          throw invalidSession;
        }
        if (_valid(session)) return session.access;
        final refresh = _refreshing ??= _refresh(generation, session);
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
    final tokens = await old.verifier.transport.json(
      original.token,
      form: {
        'grant_type': 'refresh_token',
        'refresh_token': refresh,
        'client_id': original.clientId,
        'resource': original.origin.origin,
      },
    );
    _check(expected);
    final access = _accessToken(tokens);
    if (tokens.containsKey('id_token')) {
      final sub = await old.verifier.idSubject(
        requiredText(tokens['id_token']),
        old.nonce,
        access,
        refresh: true,
      );
      if (sub != old.subject) throw invalidSession;
    }
    final expiry = await old.verifier.accessExpiry(access, old.subject);
    final next = _Connection(
      old.verifier,
      old.subject,
      old.nonce,
      access,
      _refreshToken(tokens) ?? refresh,
      expiry,
    );
    await _publish(expected, next);
    return access;
  }
}
