import 'dart:async';
import 'dart:convert';

import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:shutterspool_mobile/data/api.dart';
import 'package:shutterspool_mobile/data/live_updates.dart';

const _host = 'https://photos.example';
const _workspace = 'test-workspace';
const _recordEnd = '\u001e';

class FakeSignalR {
  FakeSignalR() {
    api = CompanionApi(Uri.parse(_host), (recipient) async {
      expectSync(recipient.origin, _host);
      return 'synthetic';
    }, client: MockClient.streaming(_respond));
  }

  late final CompanionApi api;
  final events = <StreamController<List<int>>>[];
  final sent = <String>[];
  final methods = <String>[];
  var cancelled = 0;
  bool redirect = false;
  String? deny;
  bool membershipRevoked = false;

  Future<http.StreamedResponse> _respond(
    http.BaseRequest request,
    http.ByteStream _,
  ) async {
    methods.add('${request.method} ${request.url.path}');
    if (deny == methods.last) {
      return http.StreamedResponse(
        const Stream.empty(),
        403,
        headers: {
          if (membershipRevoked)
            'x-shutterspool-access-denial': 'membership-revoked',
        },
      );
    }
    expectSync(request.url.origin, _host);
    expectSync(request.followRedirects, isFalse);
    expectSync(request.headers['authorization'], 'Bearer synthetic');
    expectSync(request.headers['X-ShutterSpool-Workspace'], _workspace);
    if (request.url.path.endsWith('/negotiate')) {
      expectSync(request.url.queryParameters['negotiateVersion'], '1');
      return _response({
        'connectionToken': 'transport-${events.length}',
        'availableTransports': [
          {
            'transport': 'ServerSentEvents',
            'transferFormats': ['Text'],
          },
        ],
        if (redirect) 'url': 'https://other.example/live',
      });
    }
    expectSync(request.url.path, '/live/changes');
    expectSync(request.url.queryParameters['workspace'], _workspace);
    if (request.method == 'GET') {
      expectSync(
        request.url.queryParameters['id'],
        'transport-${events.length}',
      );
      expectSync(request.headers['accept'], 'text/event-stream');
      final controller = StreamController<List<int>>.broadcast(
        onCancel: () {
          cancelled++;
        },
      );
      events.add(controller);
      return http.StreamedResponse(
        controller.stream,
        200,
        headers: {'content-type': 'text/event-stream; charset=utf-8'},
      );
    }
    expectSync(
      request.url.queryParameters['id'],
      'transport-${events.length - 1}',
    );
    expectSync(request.headers['content-type']?.split(';').first, 'text/plain');
    sent.add((request as http.Request).body);
    return http.StreamedResponse(Stream.value(const <int>[]), 200);
  }

  http.StreamedResponse _response(Map<String, Object> body) =>
      http.StreamedResponse(Stream.value(utf8.encode(jsonEncode(body))), 200);

  void sendChunk(String chunk) => events.last.add(utf8.encode(chunk));

  void close() {
    for (final event in events) {
      unawaited(event.close());
    }
    api.close();
  }
}

void main() {
  testWidgets(
    'ready events are scoped by source and profile without capture rereads',
    (tester) async {
      final server = FakeSignalR();
      var reconcile = 0;
      var captures = 0;
      final ready = <(String, String, String)>[];
      final live = LiveUpdates(
        server.api,
        _workspace,
        () => reconcile++,
        (_) {},
        onCaptureChanged: () => captures++,
        onPreviewReady: (capture, source, profile) =>
            ready.add((capture, source, profile)),
      );
      try {
        await live.start();
        server.sendChunk('data: {}$_recordEnd\n\n');
        await tester.pump();

        void hint(String target, Map<String, String> data) {
          server.sendChunk(
            'data: ${jsonEncode({
              'type': 1,
              'target': target,
              'arguments': [data],
            })}$_recordEnd\n\n',
          );
        }

        for (final kind in ['preview-preparing', 'preview-finished']) {
          hint('captureChanged', {'captureId': 'one', 'kind': kind});
        }
        for (final profile in ['grid', 'detail']) {
          hint('previewReady', {
            'captureId': 'one',
            'assetId': 'jpeg',
            'profile': profile,
          });
        }
        await tester.pump();
        expect(reconcile, 1);
        expect(captures, 0);
        expect(ready, [('one', 'jpeg', 'grid'), ('one', 'jpeg', 'detail')]);

        hint('captureChanged', {'captureId': 'one', 'kind': 'grouped'});
        hint('resyncRequired', {});
        await tester.pump();
        expect(captures, 1);
        expect(reconcile, 2);
      } finally {
        live.close();
        server.close();
      }
    },
  );

  for (final stage in ['negotiate', 'stream', 'handshake', 'ping']) {
    testWidgets(
      'marked membership revocation during $stage closes the live connection',
      (tester) async {
        final server = FakeSignalR()..membershipRevoked = true;
        final denials = <String>[];
        final live = LiveUpdates(server.api, _workspace, () {}, (_) {});
        server.api.onMembershipRevoked = (workspace) {
          denials.add(workspace);
          live.close();
        };
        try {
          server.deny = switch (stage) {
            'negotiate' => 'POST /live/changes/negotiate',
            'stream' => 'GET /live/changes',
            'handshake' => 'POST /live/changes',
            _ => null,
          };
          unawaited(live.start());
          await tester.pump();
          if (stage == 'ping') {
            server.sendChunk('data: {}$_recordEnd\n\n');
            await tester.pump();
            server.deny = 'POST /live/changes';
            await tester.pump(const Duration(seconds: 15));
          }
          expect(denials, [_workspace]);
          final count = server.methods.length;
          await tester.pump(const Duration(seconds: 40));
          expect(server.methods, hasLength(count));
        } finally {
          live.close();
          server.close();
        }
      },
    );
  }
  testWidgets('a forbidden live stream without revocation reconnects', (
    tester,
  ) async {
    final server = FakeSignalR()..deny = 'GET /live/changes';
    final denials = <String>[];
    final connections = <bool>[];
    var hints = 0;
    server.api.onMembershipRevoked = denials.add;
    final live = LiveUpdates(
      server.api,
      _workspace,
      () => hints++,
      connections.add,
    );
    try {
      await live.start();
      expect(connections, [false]);
      expect(denials, isEmpty);
      expect(hints, 0);

      server.deny = null;
      await tester.pump(const Duration(seconds: 10));
      server.sendChunk('data: {}$_recordEnd\n\n');
      await tester.pump();
      expect(connections, [false, true]);
      expect(denials, isEmpty);
      expect(hints, 1);
    } finally {
      live.close();
      server.close();
    }
  });
  testWidgets('SSE negotiates, reassembles frames and rereads on reconnect', (
    tester,
  ) async {
    final server = FakeSignalR();
    final connections = <bool>[];
    var hints = 0;
    final live = LiveUpdates(server.api, _workspace, () {
      hints++;
    }, connections.add);
    try {
      unawaited(live.start());
      await tester.pump(Duration.zero);
      expect(server.methods, [
        'POST /live/changes/negotiate',
        'GET /live/changes',
        'POST /live/changes',
      ]);
      expect(server.sent, ['{"protocol":"json","version":1}$_recordEnd']);
      expect(connections, isEmpty);
      server.sendChunk(': ready\r\n\r\ndata: {');
      server.sendChunk('}$_recordEnd\r\n\r\ndata: {"type":1,"target":"resync');
      server.sendChunk('Required"}$_recordEnd\n\n');
      server.sendChunk(
        'data: {"type":1,"target":"sourceActivityChanged"}$_recordEnd\n\n',
      );
      server.sendChunk('data: {"type":1,"target":"captureChanged"\n');
      server.sendChunk('data: , "arguments":[]}$_recordEnd\n\n');
      await tester.pump();
      expect(connections, [true]);
      expect(hints, 3);

      await tester.pump(const Duration(seconds: 15));
      expect(server.sent.last, '{"type":6}$_recordEnd');
      server.sendChunk('data: {"type":7}$_recordEnd\n\n');
      await tester.pump();
      expect(connections, [true, false]);
      expect(server.cancelled, 1);

      await tester.pump(const Duration(seconds: 10));
      expect(server.events, hasLength(2));
      server.sendChunk('data: {}$_recordEnd\n\n');
      await tester.pump();
      expect(connections, [true, false, true]);
      expect(hints, 4);
      live.close();
      await tester.pump();
      expect(server.cancelled, 2);
      await tester.pump(const Duration(seconds: 60));
      expect(server.events, hasLength(2));
    } finally {
      live.close();
      server.close();
    }
  });

  testWidgets(
    'SSE rejects an oversized unfinished event and cancels its stream',
    (tester) async {
      final server = FakeSignalR();
      final connections = <bool>[];
      final live = LiveUpdates(
        server.api,
        _workspace,
        () => fail('Unexpected hint'),
        connections.add,
      );
      try {
        unawaited(live.start());
        await tester.pump(Duration.zero);
        server.sendChunk('data: ${'x' * (64 * 1024 + 1)}');
        await tester.pump();
        expect(connections, [false]);
        expect(server.cancelled, 1);
      } finally {
        live.close();
        server.close();
      }
    },
  );

  testWidgets('SSE rejects negotiation redirects before opening a transport', (
    tester,
  ) async {
    final server = FakeSignalR()..redirect = true;
    final connections = <bool>[];
    final live = LiveUpdates(
      server.api,
      _workspace,
      () => fail('Unexpected hint'),
      connections.add,
    );
    try {
      unawaited(live.start());
      await tester.pump(Duration.zero);
      expect(connections, [false]);
      expect(server.events, isEmpty);
    } finally {
      live.close();
      server.close();
    }
  });
}
