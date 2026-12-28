import 'dart:async';
import 'dart:convert';

import 'api.dart';

/// SignalR JSON over SSE. Hints always trigger authorized HTTP reconciliation.
class LiveUpdates {
  LiveUpdates(
    this.api,
    this.workspace,
    this.onHint,
    this.onConnection, {
    this.onCaptureChanged,
    this.onPreviewReady,
  });

  final CompanionApi api;
  final String workspace;
  final void Function() onHint;
  final void Function(bool) onConnection;
  final void Function()? onCaptureChanged;
  final void Function(String capture, String source, String profile)?
  onPreviewReady;
  _LiveAttempt? _attempt;
  Timer? _retry;
  bool _closed = false;
  static const _frameLimit = 64 * 1024;
  static const _separator = '\u001e';
  static const _hints = {'captureChanged', 'previewReady', 'resyncRequired'};

  Future<void> start() async {
    if (_closed || _attempt != null) return;
    _retry?.cancel();
    final attempt = _attempt = _LiveAttempt();
    try {
      final negotiated = await api.json(
        'POST',
        '/live/changes/negotiate',
        workspace: workspace,
        query: {'negotiateVersion': '1'},
        abortTrigger: attempt.abort.future,
      );
      if (!identical(_attempt, attempt)) return;
      final token = negotiated['connectionToken'];
      final transports = negotiated['availableTransports'] as List?;
      if (token is! String ||
          token.isEmpty ||
          negotiated.containsKey('url') ||
          negotiated.containsKey('accessToken') ||
          transports == null ||
          !transports.any(
            (item) =>
                item is Map &&
                item['transport'] == 'ServerSentEvents' &&
                (item['transferFormats'] as List?)?.contains('Text') == true,
          )) {
        throw const ApiFailure(0);
      }
      final query = {'id': token, 'workspace': workspace};
      final response = await api.send(
        'GET',
        '/live/changes',
        workspace: workspace,
        query: query,
        accept: 'text/event-stream',
        abortTrigger: attempt.abort.future,
      );
      if (!identical(_attempt, attempt) ||
          response.statusCode != 200 ||
          response.headers['content-type']
                  ?.split(';')
                  .first
                  .trim()
                  .toLowerCase() !=
              'text/event-stream') {
        CompanionApi.discard(response);
        throw ApiFailure(response.statusCode);
      }

      attempt.handshake = Timer(
        const Duration(seconds: 15),
        () => _disconnect(attempt),
      );
      attempt.stream = _frames(response.stream).listen(
        (frame) => _receive(attempt, query, frame),
        onError: (Object _) => _disconnect(attempt),
        onDone: () => _disconnect(attempt),
        cancelOnError: true,
      );
      await _post(attempt, query, '{"protocol":"json","version":1}$_separator');
      if (!identical(_attempt, attempt)) return;
      attempt.sentHandshake = true;
      _ready(attempt, query);
    } catch (_) {
      _disconnect(attempt);
    }
  }

  void _receive(_LiveAttempt attempt, Map<String, String> query, String frame) {
    if (!identical(_attempt, attempt)) return;
    try {
      final value = jsonDecode(frame) as Map<String, dynamic>;
      if (!attempt.receivedHandshake) {
        if (value.isNotEmpty) throw const ApiFailure(0);
        attempt.receivedHandshake = true;
        _ready(attempt, query);
      } else if (value['type'] == 7) {
        _disconnect(attempt);
      } else if (attempt.connected &&
          value['type'] == 1 &&
          _hints.contains(value['target'])) {
        switch (value['target']) {
          case 'captureChanged':
            if (value['arguments'] case [
              {'kind': 'preview-preparing' || 'preview-finished'},
            ]) {
              break;
            }
            (onCaptureChanged ?? onHint)();
          case 'previewReady' when onPreviewReady != null:
            if (value['arguments'] case [
              {
                'captureId': String capture,
                'assetId': String source,
                'profile': String profile,
              },
            ]) {
              onPreviewReady!(capture, source, profile);
            }
          default:
            onHint();
        }
      }
    } catch (_) {
      _disconnect(attempt);
    }
  }

  void _ready(_LiveAttempt attempt, Map<String, String> query) {
    if (attempt.connected ||
        !attempt.sentHandshake ||
        !attempt.receivedHandshake) {
      return;
    }
    attempt.connected = true;
    attempt.handshake?.cancel();
    attempt.ping = Timer.periodic(const Duration(seconds: 15), (_) async {
      if (attempt.pinging || !identical(_attempt, attempt)) return;
      attempt.pinging = true;
      try {
        await _post(attempt, query, '{"type":6}$_separator');
      } catch (_) {
        _disconnect(attempt);
      } finally {
        attempt.pinging = false;
      }
    });
    onConnection(true);
    if (identical(_attempt, attempt)) onHint();
  }

  Future<void> _post(
    _LiveAttempt attempt,
    Map<String, String> query,
    String body,
  ) async {
    final response = await api.send(
      'POST',
      '/live/changes',
      workspace: workspace,
      query: query,
      body: body,
      contentType: 'text/plain',
      abortTrigger: attempt.abort.future,
    );
    if (response.statusCode != 200) {
      CompanionApi.discard(response);
      throw ApiFailure(response.statusCode);
    }
    await CompanionApi.boundedBytes(
      response,
      _frameLimit,
      abortTrigger: attempt.abort.future,
    );
  }

  Stream<String> _frames(Stream<List<int>> stream) {
    final line = StringBuffer();
    final event = StringBuffer();
    final frame = StringBuffer();
    final parser = StreamTransformer<String, String>.fromHandlers(
      handleData: (chunk, sink) {
        var offset = 0;
        while (offset < chunk.length) {
          final newline = chunk.indexOf('\n', offset);
          final end = newline == -1 ? chunk.length : newline;
          if (line.length + end - offset > _frameLimit) {
            throw const ApiFailure(0);
          }
          line.write(chunk.substring(offset, end));
          offset = end + 1;
          if (newline == -1) continue;
          final raw = line.toString();
          line.clear();
          final value = raw.endsWith('\r')
              ? raw.substring(0, raw.length - 1)
              : raw;
          if (value.isEmpty && event.isNotEmpty) {
            final data = event.toString();
            event.clear();
            var start = 0;
            while (start < data.length) {
              final separator = data.indexOf(_separator, start);
              final end = separator == -1 ? data.length : separator;
              if (frame.length + end - start > _frameLimit) {
                throw const ApiFailure(0);
              }
              frame.write(data.substring(start, end));
              start = end + 1;
              if (separator != -1) {
                final complete = frame.toString();
                frame.clear();
                if (complete.isNotEmpty) sink.add(complete);
              }
            }
          } else if (value.startsWith('data:')) {
            var data = value.substring(5);
            if (data.startsWith(' ')) data = data.substring(1);
            if (event.isNotEmpty) event.write('\n');
            if (event.length + data.length > _frameLimit) {
              throw const ApiFailure(0);
            }
            event.write(data);
          }
        }
      },
    );
    return utf8.decoder
        .bind(stream)
        .timeout(const Duration(seconds: 45))
        .transform(parser);
  }

  void _disconnect(_LiveAttempt attempt) {
    if (!identical(_attempt, attempt)) return;
    _attempt = null;
    attempt.close();
    if (_closed) return;
    onConnection(false);
    if (!_closed && _attempt == null) {
      _retry = Timer(const Duration(seconds: 10), start);
    }
  }

  void close() {
    _closed = true;
    _retry?.cancel();
    _attempt?.close();
    _attempt = null;
  }
}

class _LiveAttempt {
  final abort = Completer<void>();
  StreamSubscription<String>? stream;
  Timer? handshake;
  Timer? ping;
  bool sentHandshake = false;
  bool receivedHandshake = false;
  bool connected = false;
  bool pinging = false;

  void close() {
    handshake?.cancel();
    ping?.cancel();
    abort.complete();
    unawaited(stream?.cancel());
  }
}
