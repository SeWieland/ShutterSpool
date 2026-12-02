import 'dart:async';
import 'dart:convert';
import 'dart:typed_data';

import 'package:http/http.dart' as http;

const callbackUrl = 'https://mobile-auth.shutterspool.com/oauth/callback';

class AuthFailure implements Exception {
  const AuthFailure(this.message);
  final String message;
  @override
  String toString() => message;
}

const invalidSession = AuthFailure(
  'Sign-in could not be verified. Please sign in again.',
);
const cancelled = AuthFailure('Sign-in was cancelled. You can try again.');
const unavailable = AuthFailure(
  'Could not reach the sign-in service. Check the connection and try again.',
);

String requiredText(dynamic value) {
  if (value is! String || value.trim().isEmpty) throw invalidSession;
  return value;
}

Uri httpsUri(dynamic value) {
  final uri = Uri.tryParse(requiredText(value));
  if (uri == null ||
      uri.scheme != 'https' ||
      uri.host.isEmpty ||
      uri.authority.contains('@') ||
      uri.hasFragment ||
      uri.port < 1 ||
      uri.port > 65535) {
    throw invalidSession;
  }
  return uri;
}

Uri instanceOrigin(String value) {
  try {
    final uri = httpsUri(value.trim());
    if ((uri.path.isEmpty || uri.path == '/') && !uri.hasQuery) {
      return Uri.parse(uri.origin);
    }
  } catch (_) {
    // All invalid user-entered addresses get the same editable feedback.
  }
  throw const AuthFailure(
    'Enter the HTTPS address of your ShutterSpool instance.',
  );
}

class AuthTransport {
  AuthTransport(this.client);
  final http.Client client;

  Future<Map<String, dynamic>> json(
    Uri uri, {
    Map<String, String>? form,
  }) async {
    final abort = Completer<void>();
    try {
      return await _json(
        uri,
        form,
        abort.future,
      ).timeout(const Duration(seconds: 15));
    } on TimeoutException {
      throw unavailable;
    } on http.ClientException {
      throw unavailable;
    } finally {
      abort.complete();
    }
  }

  Future<Map<String, dynamic>> _json(
    Uri initial,
    Map<String, String>? form,
    Future<void> abort,
  ) async {
    var uri = initial;
    for (var redirects = 0; redirects <= 3; redirects++) {
      final request =
          http.AbortableRequest(
              form == null ? 'GET' : 'POST',
              uri,
              abortTrigger: abort,
            )
            ..followRedirects = false
            ..headers['Accept'] = 'application/json';
      if (form != null) request.bodyFields = form;
      final response = await client.send(request);
      final received = BytesBuilder(copy: false);
      await for (final chunk in response.stream) {
        if (received.length + chunk.length > 256 * 1024) throw invalidSession;
        received.add(chunk);
      }
      if (form == null &&
          const {301, 302, 303, 307, 308}.contains(response.statusCode)) {
        final next = httpsUri(
          uri.resolve(requiredText(response.headers['location'])).toString(),
        );
        if (next.origin != initial.origin) throw invalidSession;
        uri = next;
        continue;
      }
      if (response.statusCode >= 500) throw unavailable;
      if (response.statusCode != 200) throw invalidSession;
      return jsonDecode(utf8.decode(received.takeBytes()))
          as Map<String, dynamic>;
    }
    throw invalidSession;
  }
}

class OidcProvider {
  OidcProvider(
    this.origin,
    this.issuer,
    this.clientId,
    this.authorize,
    this.token,
    this.keys,
  );
  final Uri origin;
  final String issuer;
  final String clientId;
  final Uri authorize;
  final Uri token;
  final Uri keys;

  Map<String, String> get binding => {
    'origin': origin.toString(),
    'issuer': issuer,
    'client': clientId,
    'authorization': authorize.toString(),
    'token': token.toString(),
    'keys': keys.toString(),
  };

  static Future<OidcProvider> discover(
    AuthTransport transport,
    Uri origin,
  ) async {
    final config = await transport.json(origin.resolve('/auth/config'));
    final mobile = config['mobile'];
    if (mobile == null) {
      throw const AuthFailure(
        'Mobile sign-in is unavailable on this instance. Check its address or contact the operator.',
      );
    }
    final client = requiredText(mobile['clientId']);
    final issuer = requiredText(config['authority']);
    final authority = httpsUri(issuer);
    if (authority.hasQuery) throw invalidSession;
    final path = authority.path.replaceFirst(RegExp(r'/$'), '');
    final discovery = await transport.json(
      authority.replace(path: '$path/.well-known/openid-configuration'),
    );
    if (discovery['issuer'] != issuer) throw invalidSession;
    return OidcProvider(
      origin,
      issuer,
      client,
      httpsUri(discovery['authorization_endpoint']),
      httpsUri(discovery['token_endpoint']),
      httpsUri(discovery['jwks_uri']),
    );
  }
}

String authorizationCode(String response, String state, String issuer) {
  // Compare the entire registered redirect before interpreting its query.
  final callback = Uri.parse(response);
  if (callback.hasFragment || response.split('?').first != callbackUrl) {
    throw invalidSession;
  }
  final params = callback.queryParametersAll;
  if (params.values.any((values) => values.length != 1) ||
      params['state']?.single != state ||
      params['iss']?.single != issuer) {
    throw invalidSession;
  }
  if (params.containsKey('error')) throw cancelled;
  return requiredText(params['code']?.single);
}
