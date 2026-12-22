import 'dart:async';
import 'dart:convert';
import 'dart:math' as math;
import 'dart:typed_data';

import 'package:http/http.dart' as http;

class ApiFailure implements Exception {
  const ApiFailure(
    this.status, {
    this.current,
    this.authorizationUnconfirmed = false,
  });
  final int status;
  final Map<String, dynamic>? current;
  final bool authorizationUnconfirmed;

  bool get accessUnavailable =>
      status == 401 || status == 403 || authorizationUnconfirmed;

  @override
  String toString() {
    if (accessUnavailable) {
      return 'Access is unavailable. Sign in or refresh your workspaces.';
    }
    return switch (status) {
      404 => 'This photograph is no longer available.',
      409 =>
        'This photograph changed. Review the current values before retrying.',
      429 || 503 => 'The server is busy. Please try again.',
      _ => 'The request could not be confirmed. Refresh before trying again.',
    };
  }
}

typedef PreviewData = ({String state, Uint8List? bytes});
typedef FocusRegion = ({
  Uint8List bytes,
  int sourceWidth,
  int sourceHeight,
  int left,
  int top,
  int side,
});

const inspectionPreviewDimension = 4096;

class CompanionApi {
  CompanionApi(this.origin, this.bearer, {http.Client? client})
    : _client = client ?? http.Client();

  final Uri origin;
  final Future<String> Function(Uri) bearer;
  Future<String> Function(Uri, String rejectedBearer)? refreshBearer;
  void Function(String workspace)? onMembershipRevoked;
  final http.Client _client;
  bool _closed = false;
  static const _timeout = Duration(seconds: 15);
  static const _responseLimit = 4 * 1024 * 1024;

  Future<http.StreamedResponse> send(
    String method,
    String path, {
    String? workspace,
    Map<String, String>? query,
    String? body,
    String contentType = 'application/json',
    String? accept,
    Future<void>? abortTrigger,
  }) async {
    if (_closed) throw const ApiFailure(0);
    final uri = origin.replace(path: path, queryParameters: query);
    final headerDeadline = Completer<void>();
    final timer = Timer(_timeout, headerDeadline.complete);
    final abort = abortTrigger == null
        ? headerDeadline.future
        : Future.any([abortTrigger, headerDeadline.future]);
    var cancelled = false;
    final cancelledResponse = abort.then<Never>((_) {
      cancelled = true;
      throw const ApiFailure(0);
    });

    Future<http.StreamedResponse> authorizedRequest(String token) async {
      if (_closed || cancelled) throw const ApiFailure(0);
      final request = http.AbortableRequest(method, uri, abortTrigger: abort)
        ..followRedirects = false;
      request.headers['authorization'] = 'Bearer $token';
      if (workspace != null) {
        request.headers['X-ShutterSpool-Workspace'] = workspace;
      }
      if (accept != null) request.headers['accept'] = accept;
      if (body != null) {
        request.headers['content-type'] = contentType;
        request.body = body;
      }
      final response = await _client.send(request);
      if (_closed || cancelled) {
        discard(response);
        throw const ApiFailure(0);
      }
      if (workspace != null &&
          response.statusCode == 403 &&
          response.headers.entries.any(
            (header) =>
                header.key.toLowerCase() == 'x-shutterspool-access-denial' &&
                header.value == 'membership-revoked',
          )) {
        onMembershipRevoked?.call(workspace);
      }
      if (response.statusCode >= 300 && response.statusCode < 400) {
        discard(response);
        throw ApiFailure(response.statusCode);
      }
      return response;
    }

    Future<http.StreamedResponse> request() async {
      final token = await bearer(uri);
      final response = await authorizedRequest(token);
      final refresh = refreshBearer;
      if (response.statusCode != 401 || refresh == null) return response;
      discard(response);
      return authorizedRequest(await refresh(uri, token));
    }

    try {
      return await Future.any([request(), cancelledResponse]);
    } finally {
      timer.cancel();
    }
  }

  Future<Map<String, dynamic>> json(
    String method,
    String path, {
    String? workspace,
    Map<String, String>? query,
    Map<String, dynamic>? body,
    Future<void>? abortTrigger,
  }) async {
    final (response, bytes) = await _read(
      method,
      path,
      workspace: workspace,
      query: query,
      body: body == null ? null : jsonEncode(body),
      abortTrigger: abortTrigger,
    );
    final status = response.statusCode;
    if (status < 200 || status >= 300) {
      throw _failure(status, bytes, workspace: workspace);
    }
    final decoded = jsonDecode(utf8.decode(bytes));
    if (decoded is! Map<String, dynamic>) {
      throw const FormatException('Expected a JSON object.');
    }
    return decoded;
  }

  Future<PreviewData> preview(
    String id,
    String workspace, {
    bool detail = false,
    String? sourceAssetId,
    Future<void>? abortTrigger,
  }) => _preview(
    id,
    workspace,
    detail ? 'detail' : 'grid',
    query: sourceAssetId != null ? {'sourceAssetId': sourceAssetId} : null,
    abortTrigger: abortTrigger,
  );

  Future<PreviewData> inspectionPreview(
    String id,
    String workspace, {
    String? sourceAssetId,
    Future<void>? abortTrigger,
  }) => _preview(
    id,
    workspace,
    'detail',
    query: {
      'maximumDimension': '$inspectionPreviewDimension',
      'sourceAssetId': ?sourceAssetId,
    },
    abortTrigger: abortTrigger,
  );

  Future<PreviewData> _preview(
    String id,
    String workspace,
    String profile, {
    Map<String, String>? query,
    Future<void>? abortTrigger,
  }) async {
    final (response, bytes) = await _read(
      'GET',
      '/media/previews/$id/$profile',
      workspace: workspace,
      query: query,
      abortTrigger: abortTrigger,
    );
    final state = response.headers['x-preview-state'];
    if (response.statusCode == 404) return (state: 'missing', bytes: null);
    if (response.statusCode != 200) {
      throw _failure(response.statusCode, bytes, workspace: workspace);
    }
    final mediaType = response.headers['content-type']
        ?.split(';')
        .first
        .trim()
        .toLowerCase();
    if (mediaType == 'image/webp' && bytes.isNotEmpty) {
      return (state: 'ready', bytes: bytes);
    }
    return (
      state: switch (state) {
        'pending' => 'pending',
        'retry' => 'retryable',
        _ => 'unavailable',
      },
      bytes: null,
    );
  }

  Future<FocusRegion> focusRegion(
    String id,
    String workspace, {
    required String sourceAssetId,
    required int x,
    required int y,
    Future<void>? abortTrigger,
  }) async {
    RangeError.checkValueInInterval(x, 0, 10000, 'x');
    RangeError.checkValueInInterval(y, 0, 10000, 'y');
    final (response, bytes) = await _read(
      'GET',
      '/media/previews/$id/focus',
      workspace: workspace,
      responseLimit: 5 * 1024 * 1024,
      query: {'sourceAssetId': sourceAssetId, 'x': '$x', 'y': '$y'},
      abortTrigger: abortTrigger,
    );
    if (response.statusCode != 200) {
      throw _failure(response.statusCode, bytes, workspace: workspace);
    }
    final data = ByteData.sublistView(bytes);
    const invalid = FormatException('Invalid focus region.');
    if (response.headers['content-type']
                ?.split(';')
                .first
                .trim()
                .toLowerCase() !=
            'image/png' ||
        bytes.length < 33 ||
        data.getUint32(0) != 0x89504e47 ||
        data.getUint32(4) != 0x0d0a1a0a ||
        data.getUint32(8) != 13 ||
        data.getUint32(12) != 0x49484452) {
      throw invalid;
    }
    int header(String name) => int.tryParse(response.headers[name] ?? '') ?? -1;
    final width = header('x-source-width');
    final height = header('x-source-height');
    final left = header('x-crop-left');
    final top = header('x-crop-top');
    final side = math.min(1024, math.min(width, height));
    if (side <= 0 ||
        data.getUint32(16) != side ||
        data.getUint32(20) != side ||
        left < 0 ||
        top < 0 ||
        left > width - side ||
        top > height - side) {
      throw invalid;
    }
    return (
      bytes: bytes,
      sourceWidth: width,
      sourceHeight: height,
      left: left,
      top: top,
      side: side,
    );
  }

  static ApiFailure _failure(int status, Uint8List bytes, {String? workspace}) {
    Map<String, dynamic>? problem;
    try {
      final decoded = jsonDecode(utf8.decode(bytes));
      if (decoded is Map<String, dynamic>) problem = decoded;
    } on FormatException {
      // A server or proxy may return an empty or non-JSON error body.
    }
    final current = problem?['current'];
    return ApiFailure(
      status,
      current: current is Map<String, dynamic> ? current : null,
      // Authorization uses 503 too. Only the server's ordinary dependency error confirms the distinction.
      authorizationUnconfirmed:
          workspace != null &&
          status == 503 &&
          problem?['errorCode'] != 'DEPENDENCY_UNAVAILABLE',
    );
  }

  Future<(http.StreamedResponse, Uint8List)> _read(
    String method,
    String path, {
    String? workspace,
    Map<String, String>? query,
    String? body,
    int responseLimit = _responseLimit,
    Future<void>? abortTrigger,
  }) async {
    final deadline = Completer<void>();
    final timer = Timer(_timeout, deadline.complete);
    final abort = abortTrigger == null
        ? deadline.future
        : Future.any([abortTrigger, deadline.future]);
    try {
      final response = await send(
        method,
        path,
        workspace: workspace,
        query: query,
        body: body,
        abortTrigger: abort,
      );
      // Preserve authorization status even when a proxy hangs after the response headers.
      if (const {401, 403, 404}.contains(response.statusCode)) {
        discard(response);
        return (response, Uint8List(0));
      }
      try {
        final bytes = await boundedBytes(
          response,
          responseLimit,
          abortTrigger: abort,
        );
        if (_closed) throw const ApiFailure(0);
        return (response, bytes);
      } catch (_) {
        if (workspace != null && response.statusCode == 503) {
          throw const ApiFailure(503, authorizationUnconfirmed: true);
        }
        rethrow;
      }
    } on http.ClientException {
      throw const ApiFailure(0);
    } finally {
      timer.cancel();
    }
  }

  static Future<Uint8List> boundedBytes(
    http.StreamedResponse response,
    int maximum, {
    Future<void>? abortTrigger,
  }) async {
    final declared = response.contentLength;
    if (declared != null && declared > maximum) {
      discard(response);
      throw const FormatException('Response exceeds the byte limit.');
    }
    final bytes = BytesBuilder(copy: false);
    final result = Completer<Uint8List>();
    void fail([Object error = const ApiFailure(0)]) {
      if (!result.isCompleted) result.completeError(error);
    }

    final timer = Timer(_timeout, fail);
    if (abortTrigger != null) unawaited(abortTrigger.then((_) => fail()));
    final read = response.stream.listen(
      (chunk) {
        if (result.isCompleted) return;
        if (bytes.length + chunk.length > maximum) {
          fail(const FormatException('Response exceeds the byte limit.'));
        } else {
          bytes.add(chunk);
        }
      },
      onError: (Object error, StackTrace stack) {
        if (!result.isCompleted) result.completeError(error, stack);
      },
      onDone: () {
        if (!result.isCompleted) result.complete(bytes.takeBytes());
      },
      cancelOnError: true,
    );
    try {
      return await result.future;
    } finally {
      timer.cancel();
      _cancel(read);
    }
  }

  static void discard(http.StreamedResponse response) =>
      _cancel(response.stream.listen((_) {}, onError: (Object _) {}));

  // An adapter's cancellation cleanup cannot delay the caller's deadline.
  static void _cancel(StreamSubscription<List<int>> subscription) =>
      unawaited(subscription.cancel().onError((_, _) {}));

  void close() {
    _closed = true;
    _client.close();
  }
}
