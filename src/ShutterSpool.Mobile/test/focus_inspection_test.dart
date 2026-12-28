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

  test('focus zoom maps source pixels to physical pixels across densities', () {
    const source = Size(4000, 3000);
    for (final dpr in [1.0, 2.0, 3.5]) {
      for (final zoom in [1.0, 2.0, 4.0]) {
        final photo = focusPhotoRect(
          canvas: const Size(393, 843),
          source: source,
          center: const Offset(.42, .61),
          zoom: zoom,
          devicePixelRatio: dpr,
        );
        expect(photo.size.width * dpr, closeTo(source.width * zoom, .001));
        expect(photo.size.height * dpr, closeTo(source.height * zoom, .001));
        expect(photo.left * dpr, closeTo((photo.left * dpr).round(), .001));
        expect(photo.top * dpr, closeTo((photo.top * dpr).round(), .001));
      }
    }
  });

  testWidgets(
    'focus pans on the preview before the crop and hides stale crops on denial',
    (tester) async {
      tester.view.devicePixelRatio = 2;
      tester.view.physicalSize = const Size(641, 2481);
      addTearDown(tester.view.resetPhysicalSize);
      addTearDown(tester.view.resetDevicePixelRatio);

      Future<Uint8List> samples(int width, int height) async {
        final recorder = ui.PictureRecorder();
        Canvas(recorder).drawColor(Colors.blue, BlendMode.src);
        final picture = recorder.endRecording();
        final image = await picture.toImage(width, height);
        final data = await image.toByteData(format: ui.ImageByteFormat.png);
        image.dispose();
        picture.dispose();
        return data!.buffer.asUint8List();
      }

      final (bytes, preview) = (await tester.runAsync(
        () async => (await samples(1024, 1024), await samples(800, 400)),
      ))!;
      final reads = <Uri>[];
      final firstResponse = Completer<void>();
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
          if (req.url.path.endsWith('/detail')) {
            return http.Response.bytes(
              preview,
              200,
              headers: {'content-type': 'image/webp'},
            );
          }
          reads.add(req.url);
          if (focusStatus != 200) return http.Response('', focusStatus);
          if (reads.length == 1) await firstResponse.future;
          if (reads.length == 3) await lateResponse.future;
          final x = int.parse(req.url.queryParameters['x']!);
          final y = int.parse(req.url.queryParameters['y']!);
          return http.Response.bytes(
            bytes,
            200,
            headers: {
              'content-type': 'image/png',
              'x-source-width': '2000',
              'x-source-height': '1600',
              'x-crop-left': (x * .2 - 512).round().clamp(0, 976).toString(),
              'x-crop-top': (y * .16 - 512).round().clamp(0, 576).toString(),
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
      final crop = find.byKey(const ValueKey('focus-crop'));
      final overview = find.byWidgetPredicate(
        (widget) =>
            widget is RawImage && widget.key != const ValueKey('focus-crop'),
      );
      Future<void> waitFor(Finder finder) => tester.runAsync(() async {
        for (var i = 0; i < 50 && finder.evaluate().isEmpty; i++) {
          await Future<void>.delayed(const Duration(milliseconds: 10));
          await tester.pump();
        }
      });
      Future<void> pan() async {
        final gesture = await tester.startGesture(const Offset(160, 620));
        for (var i = 0; i < 5; i++) {
          await gesture.moveBy(const Offset(-12, 0));
          await tester.pump();
        }
        await gesture.up();
        await tester.pump();
      }

      await waitFor(overview);
      final fitBeforePan = tester.getRect(overview);
      expect(crop, findsNothing);
      expect(reads, hasLength(1));
      await pan();
      expect(tester.getRect(overview).left, lessThan(fitBeforePan.left));
      expect(reads, hasLength(2));
      firstResponse.complete();
      await waitFor(crop);
      expect(tester.getSize(crop), const Size(1024, 1024));
      final origin = tester.getTopLeft(crop) * 2;
      expect(origin.dx, origin.dx.roundToDouble());
      expect(origin.dy, origin.dy.roundToDouble());
      expect(int.parse(reads.last.queryParameters['x']!), greaterThan(5000));

      await model.refresh();
      await tester.pump();
      expect(tester.getSize(crop), const Size(1024, 1024));
      expect(reads, hasLength(2));
      await pan();
      expect(reads, hasLength(3));
      expect(crop, findsOneWidget);
      expect(overview, findsOneWidget);
      expect(find.text('Loading focus detail…'), findsOneWidget);
      final moved = reads.last.queryParameters;

      model.foreground(false);
      lateResponse.complete();
      await tester.pump();
      expect(find.byType(RawImage), findsNothing);
      expect(find.byTooltip('Move focus right'), findsNothing);
      resuming = true;
      model.foreground(true);
      await tester.pump();
      expect(reads, hasLength(3));
      expect(find.byType(RawImage), findsNothing);
      wakeAccess.complete();
      await tester.pump();
      await waitFor(crop);
      await waitFor(overview);
      expect(reads.last.queryParameters, moved);
      expect(crop, findsOneWidget);

      focusStatus = 429;
      await tester.tap(find.byTooltip('Move focus left'));
      await tester.pump();
      expect(crop, findsOneWidget);
      expect(find.text('Retry focus detail'), findsOneWidget);

      focusStatus = 404;
      await tester.tap(find.text('Retry focus detail'));
      await tester.pump();
      expect(crop, findsNothing);
      expect(overview, findsOneWidget);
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
      await tester.pumpWidget(const SizedBox.shrink());
    },
  );
}
