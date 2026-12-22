import 'dart:async';
import 'dart:convert';

import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:shutterspool_mobile/data/api.dart';

void main() {
  test('workspace denial is reported for streaming and mutation requests only with a revocation marker', () async {
    var marked = false;
    final revoked = <String>[];
    final api = CompanionApi(
      Uri.parse('https://photos.example'),
      (_) async => 'synthetic',
      client: MockClient(
        (_) async => http.Response(
          '',
          403,
          headers: {
            if (marked) 'X-ShutterSpool-Access-Denial': 'membership-revoked',
          },
        ),
      ),
    )..onMembershipRevoked = revoked.add;
    addTearDown(api.close);
    for (final signal in [false, true]) {
      marked = signal;
      await expectLater(
        api.json('PUT', '/management/captures/one/favorite', workspace: 'a'),
        throwsA(isA<ApiFailure>()),
      );
      final download = await api.send('GET', '/media/export', workspace: 'b');
      CompanionApi.discard(download);
      expect(revoked, signal ? ['a', 'b'] : isEmpty);
    }
  });
  test(
    'a rejected bearer gets one verified replacement at the same origin',
    () async {
      final tokens = <String?>[];
      final api =
          CompanionApi(
              Uri.parse('https://photos.example'),
              (_) async => 'first',
              client: MockClient((request) async {
                tokens.add(request.headers['authorization']);
                return http.Response('', 401);
              }),
            )
            ..refreshBearer = (recipient, rejected) async {
              expect(recipient.origin, 'https://photos.example');
              expect(rejected, 'first');
              return 'replacement';
            };
      addTearDown(api.close);
      await expectLater(
        api.json('GET', '/management/access'),
        throwsA(isA<ApiFailure>()),
      );
      expect(tokens, ['Bearer first', 'Bearer replacement']);
    },
  );
  test(
    'private requests bind bearer and workspace and never follow redirects',
    () async {
      final api = CompanionApi(
        Uri.parse('https://photos.example'),
        (uri) async => 'synthetic',
        client: MockClient((request) async {
          expect(request.followRedirects, isFalse);
          expect(request.headers['authorization'], 'Bearer synthetic');
          expect(request.headers['X-ShutterSpool-Workspace'], 'workspace-a');
          return http.Response(
            '',
            302,
            headers: {'location': 'https://other.example'},
          );
        }),
      );
      await expectLater(
        api.json('GET', '/management/access', workspace: 'workspace-a'),
        throwsA(isA<ApiFailure>()),
      );
    },
  );
  test('a stale response cannot populate a new context', () async {
    final api = CompanionApi(
      Uri.parse('https://photos.example'),
      (uri) async => 'synthetic',
      client: MockClient((request) async {
        return http.Response(
          jsonEncode({'items': [], 'incomplete': true}),
          200,
        );
      }),
    );
    final result = await api.json('GET', '/workspaces');
    expect(result['incomplete'], true);
    api.close();
    await expectLater(
      api.json('GET', '/workspaces'),
      throwsA(isA<ApiFailure>()),
    );
  });

  test(
    'closing the client while its bearer is pending never sends a late request',
    () async {
      final bearer = Completer<String>();
      final api = CompanionApi(
        Uri.parse('https://photos.example'),
        (_) => bearer.future,
        client: MockClient(
          (_) async => throw StateError('A closed client sent a request'),
        ),
      );
      final failure = expectLater(
        api.json('GET', '/management/access'),
        throwsA(isA<ApiFailure>()),
      );
      api.close();
      bearer.complete('synthetic');
      await failure;
    },
  );

  test(
    'an authorization failure keeps its status even with a non-JSON body',
    () async {
      final api = CompanionApi(
        Uri.parse('https://photos.example'),
        (_) async => 'synthetic',
        client: MockClient(
          (_) async => http.Response('<html>denied</html>', 403),
        ),
      );
      addTearDown(api.close);
      await expectLater(
        api.json('GET', '/management/access'),
        throwsA(
          isA<ApiFailure>().having((error) => error.status, 'status', 403),
        ),
      );
    },
  );

  testWidgets(
    'a slowly dripping body reaches the total request deadline and is cancelled',
    (tester) async {
      var cancelled = false;
      var listened = false;
      final body = StreamController<List<int>>.broadcast(
        onListen: () {
          listened = true;
        },
        onCancel: () {
          cancelled = true;
        },
      );
      final api = CompanionApi(
        Uri.parse('https://photos.example'),
        (_) async => 'synthetic',
        client: MockClient.streaming(
          (request, _) async => http.StreamedResponse(body.stream, 200),
        ),
      );
      addTearDown(api.close);
      Object? failure;
      unawaited(
        api
            .json('GET', '/management/access')
            .then<void>(
              (_) {},
              onError: (Object error) {
                failure = error;
              },
            ),
      );
      await tester.pump(Duration.zero);
      expect(listened, isTrue);
      for (var i = 0; i < 4; i++) {
        body.add([32]);
        await tester.pump(const Duration(seconds: 4));
      }
      expect(cancelled, isTrue);
      expect(failure, isA<ApiFailure>());
      unawaited(body.close());
    },
  );

  test('a preview placeholder preserves the Server pending, retry and missing states', () async {
    final api = CompanionApi(
      Uri.parse('https://photos.example'),
      (_) async => 'synthetic',
      client: MockClient((request) async {
        final state = request.url.pathSegments[2];
        return state == 'missing'
            ? http.Response('{}', 404)
            : http.Response(
                '<svg/>',
                200,
                headers: {
                  'content-type': 'image/svg+xml',
                  'x-preview-state': state,
                },
              );
      }),
    );
    addTearDown(api.close);
    expect(await api.preview('pending', 'workspace'), (
      state: 'pending',
      bytes: null,
    ));
    expect(await api.preview('missing', 'workspace'), (
      state: 'missing',
      bytes: null,
    ));
    expect(await api.preview('retry', 'workspace'), (
      state: 'retryable',
      bytes: null,
    ));
    expect(await api.preview('unavailable', 'workspace'), (
      state: 'unavailable',
      bytes: null,
    ));
  });

  testWidgets('a stalled preview 503 body preserves the response status', (
    tester,
  ) async {
    final body = StreamController<List<int>>.broadcast();
    addTearDown(body.close);
    final api = CompanionApi(
      Uri.parse('https://photos.example'),
      (_) async => 'synthetic',
      client: MockClient.streaming(
        (_, _) async => http.StreamedResponse(body.stream, 503),
      ),
    );
    addTearDown(api.close);
    final failure = expectLater(
      api.preview('photo', 'workspace'),
      throwsA(
        isA<ApiFailure>()
            .having((error) => error.status, 'status', 503)
            .having(
              (error) => error.accessUnavailable,
              'access unavailable',
              isTrue,
            ),
      ),
    );
    await tester.pump();
    await tester.pump(const Duration(seconds: 16));
    await failure;
  });

  test(
    'only inspection requests the bounded 4096 px Detail rendition',
    () async {
      const source = '82000000-0000-4000-8000-000000000001';
      final requests = <Uri>[];
      final api = CompanionApi(
        Uri.parse('https://photos.example'),
        (_) async => 'synthetic',
        client: MockClient.streaming((request, _) async {
          expect(request.headers['X-ShutterSpool-Workspace'], 'workspace');
          expect(request.headers['authorization'], 'Bearer synthetic');
          requests.add(request.url);
          final inspection = request.url.queryParameters.containsKey(
            'maximumDimension',
          );
          return http.StreamedResponse(
            Stream.value([1, 2, 3]),
            200,
            headers: {'content-type': 'image/webp'},
            contentLength: inspection ? 4 * 1024 * 1024 + 1 : 3,
          );
        }),
      );
      addTearDown(api.close);
      await api.preview('photo', 'workspace', sourceAssetId: source);
      await api.preview('photo', 'workspace', detail: true);
      await api.preview(
        'photo',
        'workspace',
        detail: true,
        sourceAssetId: source,
      );
      await expectLater(
        api.inspectionPreview('photo', 'workspace', sourceAssetId: source),
        throwsFormatException,
      );
      expect(requests.map((request) => request.path), [
        '/media/previews/photo/grid',
        '/media/previews/photo/detail',
        '/media/previews/photo/detail',
        '/media/previews/photo/detail',
      ]);
      expect(requests.map((request) => request.queryParameters), [
        {'sourceAssetId': source},
        <String, String>{},
        {'sourceAssetId': source},
        {'maximumDimension': '4096', 'sourceAssetId': source},
      ]);
    },
  );
}
