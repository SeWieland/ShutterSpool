import 'dart:async';
import 'dart:convert';
import 'dart:typed_data';
import 'dart:ui' as ui;

import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:material_ui/material_ui.dart';
import 'package:shutterspool_mobile/data/api.dart';
import 'package:shutterspool_mobile/inbox/inbox_model.dart';
import 'package:shutterspool_mobile/ui/focus_inspection.dart';

const _source = '82000000-0000-4000-8000-000000000001';

void main() {
  test(
    'focus selection accounts for letterboxing and clamps to the photograph',
    () {
      const canvas = Size(400, 800);
      const image = Size(2000, 1000);
      expect(
        focusPosition(canvas, image, const Offset(300, 350)),
        const Offset(.75, .25),
      );
      expect(
        focusPosition(canvas, image, const Offset(100, 100)),
        const Offset(.25, 0),
      );
    },
  );

  test('focus rejects a malformed crop before image decoding', () async {
    final png = ByteData(33)
      ..setUint32(0, 0x89504e47)
      ..setUint32(4, 0x0d0a1a0a)
      ..setUint32(8, 13)
      ..setUint32(12, 0x49484452)
      ..setUint32(16, 1024)
      ..setUint32(20, 1024);
    final api = CompanionApi(
      Uri.https('synthetic.invalid'),
      (_) async => 'test',
      client: MockClient((req) async {
        expect(req.url.path, '/media/previews/one/focus');
        expect(req.url.queryParameters, {
          'sourceAssetId': _source,
          'x': '7500',
          'y': '2500',
        });
        expect(req.headers['X-ShutterSpool-Workspace'], 'studio');
        return http.Response.bytes(
          png.buffer.asUint8List(),
          200,
          headers: {
            'content-type': 'image/png',
            'x-source-width': '2048',
            'x-source-height': '2048',
            'x-crop-left': '1500',
            'x-crop-top': '0',
          },
        );
      }),
    );
    addTearDown(api.close);
    await expectLater(
      api.focusRegion(
        'one',
        'studio',
        sourceAssetId: _source,
        x: 7500,
        y: 2500,
      ),
      throwsFormatException,
    );
  });

  test('focus refuses requests and responses with a replaced source', () async {
    const replacement = '82000000-0000-4000-8000-000000000002';
    const photo = {'id': 'one', 'previewAssetId': _source};
    final requestSent = Completer<void>();
    final response = Completer<http.Response>();
    final api = CompanionApi(
      Uri.https('synthetic.invalid'),
      (_) async => 'test',
      client: MockClient((req) async {
        expect(req.url.queryParameters['sourceAssetId'], _source);
        requestSent.complete();
        return response.future;
      }),
    );
    final model = InboxModel(api)
      ..workspace = {'id': 'studio'}
      ..access = {'role': 'Viewer'}
      ..openId = 'one'
      ..detail = photo;
    addTearDown(model.dispose);
    addTearDown(api.close);
    final abort = Completer<void>();
    addTearDown(abort.complete);
    Future<FocusRegion> read(String asset) => model.focusRegion(
      'one',
      sourceAssetId: asset,
      x: 5000,
      y: 5000,
      abortTrigger: abort.future,
    );

    await expectLater(
      read(replacement),
      throwsA(isA<ApiFailure>().having((error) => error.status, 'status', 404)),
    );
    expect(requestSent.isCompleted, isFalse);
    final stale = expectLater(
      read(_source),
      throwsA(isA<ApiFailure>().having((error) => error.status, 'status', 0)),
    );
    await requestSent.future;
    model.detail = {...photo, 'previewAssetId': replacement};
    final png = ByteData(33)
      ..setUint32(0, 0x89504e47)
      ..setUint32(4, 0x0d0a1a0a)
      ..setUint32(8, 13)
      ..setUint32(12, 0x49484452)
      ..setUint32(16, 40)
      ..setUint32(20, 40);
    response.complete(
      http.Response.bytes(
        png.buffer.asUint8List(),
        200,
        headers: {
          'content-type': 'image/png',
          'x-source-width': '200',
          'x-source-height': '40',
          'x-crop-left': '80',
          'x-crop-top': '0',
        },
      ),
    );
    await stale;
  });

  testWidgets(
    'viewer retains 1:1 pixels on revalidation and hides late movement on background',
    (tester) async {
      tester.view.devicePixelRatio = 2;
      tester.view.physicalSize = const Size(641, 1281);
      addTearDown(tester.view.resetPhysicalSize);
      addTearDown(tester.view.resetDevicePixelRatio);
      final bytes = await tester.runAsync(() async {
        final recorder = ui.PictureRecorder();
        Canvas(recorder).drawColor(Colors.blue, BlendMode.src);
        final picture = recorder.endRecording();
        final image = await picture.toImage(40, 40);
        final data = await image.toByteData(format: ui.ImageByteFormat.png);
        image.dispose();
        picture.dispose();
        return data!.buffer.asUint8List();
      });
      final reads = <Uri>[];
      final lateResponse = Completer<void>();
      final wakeAccess = Completer<void>();
      var resuming = false;
      var focusStatus = 200;
      const photo = {'id': 'one', 'previewAssetId': _source};
      const access = {'role': 'Viewer'};
      final api = CompanionApi(
        Uri.https('synthetic.invalid'),
        (_) async => 'test',
        client: MockClient((req) async {
          if (req.url.path.startsWith('/management/')) {
            if (resuming && req.url.path == '/management/access') {
              await wakeAccess.future;
            }
            return http.Response(
              jsonEncode(switch (req.url.path) {
                '/management/access' => access,
                '/management/captures' => {
                  'items': [photo],
                },
                '/management/captures/one' => photo,
                _ => throw StateError('Unexpected URL'),
              }),
              200,
            );
          }
          reads.add(req.url);
          if (focusStatus != 200) return http.Response('', focusStatus);
          if (reads.length > 1) await lateResponse.future;
          return http.Response.bytes(
            bytes!,
            200,
            headers: {
              'content-type': 'image/png',
              'x-source-width': '200',
              'x-source-height': '40',
              'x-crop-left':
                  (int.parse(req.url.queryParameters['x']!) * 200 / 10000 - 20)
                      .round()
                      .clamp(0, 160)
                      .toString(),
              'x-crop-top': '0',
            },
          );
        }),
      );
      final model = InboxModel(api)
        ..workspace = {'id': 'studio'}
        ..access = access
        ..openId = 'one'
        ..detail = photo;
      addTearDown(model.dispose);
      addTearDown(api.close);
      await tester.pumpWidget(
        MaterialApp(
          home: FocusInspection(
            model: model,
            id: 'one',
            source: _source,
            initialCenter: const Offset(.5, .5),
          ),
        ),
      );
      Future<void> waitForImage() => tester.runAsync(() async {
        for (
          var i = 0;
          i < 50 && find.byType(RawImage).evaluate().isEmpty;
          i++
        ) {
          await Future<void>.delayed(const Duration(milliseconds: 10));
          await tester.pump();
        }
      });
      await waitForImage();
      expect(tester.getSize(find.byType(RawImage)), const Size(20, 20));
      final origin = tester.getTopLeft(find.byType(RawImage)) * 2;
      expect(origin.dx, origin.dx.roundToDouble());
      expect(origin.dy, origin.dy.roundToDouble());
      expect(reads.single.queryParameters, {
        'sourceAssetId': _source,
        'x': '5000',
        'y': '5000',
      });
      await model.refresh();
      await tester.pump();
      expect(tester.getSize(find.byType(RawImage)), const Size(20, 20));
      expect(reads.length, 1);
      final drag = await tester.startGesture(
        tester.getCenter(find.byType(RawImage)),
      );
      for (var i = 0; i < 5; i++) {
        await drag.moveBy(const Offset(-10, 0));
        await tester.pump();
      }
      expect(reads.length, 1);
      await drag.up();
      await tester.pump();
      expect(reads.length, 2);
      expect(int.parse(reads.last.queryParameters['x']!), greaterThan(5000));
      expect(find.byType(RawImage), findsOneWidget);
      expect(find.text('Loading next focus area…'), findsOneWidget);
      expect(find.byTooltip('Move focus left'), findsOneWidget);
      await tester.tap(find.byTooltip('Move focus left'));
      await tester.pump();
      expect(reads.length, 3);
      final moved = reads.last.queryParameters;
      expect(
        int.parse(moved['x']!),
        lessThan(int.parse(reads[1].queryParameters['x']!)),
      );
      model.foreground(false);
      lateResponse.complete();
      await tester.pump();
      expect(find.byType(RawImage), findsNothing);
      expect(find.byTooltip('Move focus right'), findsNothing);
      resuming = true;
      model.foreground(true);
      await tester.pump();
      expect(reads.length, 3);
      expect(find.byType(RawImage), findsNothing);
      wakeAccess.complete();
      await tester.pump();
      await waitForImage();
      expect(reads.last.queryParameters, moved);
      expect(find.byType(RawImage), findsOneWidget);

      focusStatus = 429;
      await tester.tap(find.byTooltip('Move focus left'));
      await tester.pump();
      expect(find.byType(RawImage), findsOneWidget);
      expect(find.text('Retry focus detail'), findsOneWidget);

      // Older servers can answer 404. Retry requires fresh Capture access.
      focusStatus = 404;
      await tester.tap(find.text('Retry focus detail'));
      await tester.pump();
      expect(find.byType(RawImage), findsNothing);
      expect(find.text('Focus detail unavailable.'), findsOneWidget);
      expect(find.text('Retry focus detail'), findsOneWidget);
      final checkedCenter = reads.last.queryParameters;
      focusStatus = 403;
      await tester.tap(find.text('Retry focus detail'));
      await tester.pump();
      expect(reads.last.queryParameters, checkedCenter);
      expect(model.access, isNull);
      expect(model.detail, isNull);
      expect(find.text('Retry focus detail'), findsNothing);
      expect(find.byType(RawImage), findsNothing);
    },
  );
}
