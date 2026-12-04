import 'dart:convert';

import 'package:crypto/crypto.dart';
import 'package:jose/jose.dart';

import 'oidc.dart';

class TokenVerifier {
  static const _clockTolerance = Duration(seconds: 30);

  TokenVerifier(this.provider, this.transport, this.clock);
  final OidcProvider provider;
  final AuthTransport transport;
  final DateTime Function() clock;
  Map<String, JsonWebKey> _keys = {};
  DateTime? _lastAttempt;
  DateTime? _loaded;

  Future<JsonWebKey> _key(String kid) async {
    final now = clock();
    final stale =
        _loaded == null ||
        !now.isBefore(_loaded!.add(const Duration(minutes: 10)));
    if (stale || !_keys.containsKey(kid)) {
      if (_lastAttempt != null &&
          now.isBefore(_lastAttempt!.add(const Duration(seconds: 30)))) {
        throw _loaded == _lastAttempt ? signingKeyUnavailable : unavailable;
      }
      _lastAttempt = now;
      final doc = await transport.json(provider.keys);
      final keys = <String, JsonWebKey>{};
      for (final jwk in doc['keys'] as List) {
        if (jwk['kty'] != 'RSA' ||
            (jwk['use'] != null && jwk['use'] != 'sig') ||
            (jwk['alg'] != null && jwk['alg'] != 'RS256') ||
            jwk['kid'] is! String) {
          continue;
        }
        final keyId = jwk['kid'] as String;
        if (keys.containsKey(keyId)) throw invalidSession;
        keys[keyId] = JsonWebKey.fromJson(jwk as Map<String, dynamic>);
      }
      _keys = keys;
      _loaded = now;
    }
    return _keys[kid] ?? (throw signingKeyUnavailable);
  }

  Future<Map<String, dynamic>> _claims(
    String token, {
    bool allowExpired = false,
  }) async {
    final signature = JsonWebSignature.fromCompactSerialization(token);
    final header = signature.commonProtectedHeader;
    if (header.algorithm != 'RS256' ||
        header['crit'] != null ||
        header['b64'] != null) {
      throw invalidSession;
    }
    final key = await _key(requiredText(header.keyId));
    final payload = await signature.getPayload(
      JsonWebKeyStore()..addKey(key),
      allowedAlgorithms: const ['RS256'],
    );
    final claims = payload.jsonContent as Map<String, dynamic>;
    final now = clock().millisecondsSinceEpoch ~/ 1000;
    final latestStart = now + _clockTolerance.inSeconds;
    final exp = claims['exp'];
    final iat = claims['iat'];
    final nbf = claims['nbf'];
    if (claims['iss'] != provider.issuer ||
        exp is! int ||
        iat is! int ||
        exp <= iat ||
        iat > latestStart ||
        (!allowExpired && exp <= now) ||
        (nbf != null && (nbf is! int || nbf > latestStart || nbf >= exp))) {
      throw invalidSession;
    }
    requiredText(claims['sub']);
    return claims;
  }

  Future<String> idSubject(
    String jwt,
    String nonce,
    String bearer, {
    bool refresh = false,
  }) async {
    final claims = await _claims(jwt);
    final aud = claims['aud'];
    final azp = claims['azp'];
    if (!_soleAudience(aud, provider.clientId) ||
        (azp != null && azp != provider.clientId) ||
        ((!refresh || claims.containsKey('nonce')) &&
            claims['nonce'] != nonce)) {
      throw invalidSession;
    }
    if (claims.containsKey('at_hash')) {
      final digest = sha256.convert(ascii.encode(bearer)).bytes;
      final hash = base64UrlEncode(digest.sublist(0, digest.length ~/ 2))
          .replaceAll('=', '');
      if (claims['at_hash'] != hash) throw invalidSession;
    }
    return claims['sub'] as String;
  }

  Future<int> accessExpiry(
    String jwt,
    String subject, {
    bool allowExpired = false,
  }) async {
    final claims = await _claims(jwt, allowExpired: allowExpired);
    final aud = claims['aud'];
    final expected = provider.origin.origin;
    if (claims['azp'] != provider.clientId ||
        claims['typ'] != 'Bearer' ||
        claims['sub'] != subject ||
        !_soleAudience(aud, expected)) {
      throw invalidSession;
    }
    return claims['exp'] as int;
  }

  bool _soleAudience(dynamic claim, String expected) =>
      claim == expected ||
      (claim is List && claim.length == 1 && claim.single == expected);
}
