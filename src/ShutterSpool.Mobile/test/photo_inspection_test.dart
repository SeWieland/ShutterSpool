import 'dart:async';
import 'dart:typed_data';
import 'dart:ui' as ui;

import 'package:flutter_test/flutter_test.dart';
import 'package:http/testing.dart';
import 'package:material_ui/material_ui.dart';
import 'package:shutterspool_mobile/data/api.dart';
import 'package:shutterspool_mobile/inbox/inbox_model.dart';
import 'package:shutterspool_mobile/ui/inbox_screen.dart';
import 'package:shutterspool_mobile/ui/photo_widgets.dart';

import '../integration_test/synthetic_workspace.dart' show previewBytes;

const _studio = {'id': 'studio', 'name': 'Studio'};
const _close = 'Close fullscreen';
const _next = 'Next photograph';
const _previous = 'Previous photograph';

Finder get _canvas => find.byType(InteractiveViewer);
Finder _preview(String id) => find.byWidgetPredicate(
  (widget) => widget is PhotoPreview && widget.detail && widget.id == id,
);

class _PhotoApi extends CompanionApi {
  _PhotoApi({this.curator = false})
    : super(
        Uri.https('synthetic.example.invalid'),
        (_) async => 'synthetic',
        client: MockClient((_) => throw StateError('Unexpected HTTP request')),
      );

  final bool curator;
  final photos = {
    'one': _photo('one', 'First.jpg'),
    'two': _photo('two', 'Second.jpg'),
  };
  final previewReads = <String>[];
  final pageFilters = <String?>[];
  List<List<String>>? pages;
  bool member = true;
  bool firstPending = false;
  Completer<PreviewData>? secondDetail;
  Uint8List? detailBytes;

  static Json _photo(String id, String name) => {
    'id': id,
    'displayName': name,
    'previewAssetId': '$id-jpeg',
    'curation': {'revision': 1, 'rating': 0, 'tags': [], 'held': false},
  };

  @override
  Future<Json> json(
    String method,
    String path, {
    String? workspace,
    Map<String, String>? query,
    Json? body,
    Future<void>? abortTrigger,
  }) async {
    expect(method, 'GET');
    if (!member) throw const ApiFailure(403);
    if (path == '/management/access') {
      return {
        'role': curator ? 'Curator' : 'Viewer',
        'capabilities': {'canCurate': curator},
        'viewerPolicy': {'allowViewerJpegDownloadsAndSharing': false},
      };
    }
    if (path == '/management/captures') {
      pageFilters.add(query?['selection']);
      if (pages case final ordered?) {
        final page = int.parse(query?['cursor'] ?? '0');
        return {
          'items': [for (final id in ordered[page]) photos[id]!],
          'nextCursor': page + 1 < ordered.length ? '${page + 1}' : null,
        };
      }
      final paged = query?['cursor'] != null;
      return {
        'items': [?photos[paged ? 'two' : 'one']],
        'nextCursor': !paged && photos.containsKey('two') ? 'next' : null,
      };
    }
    if (photos[path.split('/').last] case final photo?) return photo;
    throw const ApiFailure(404);
  }

  @override
  Future<PreviewData> preview(
    String id,
    String workspace, {
    bool detail = false,
    Future<void>? abortTrigger,
  }) async {
    if (detail) {
      previewReads.add(id);
      if (id == 'one' && firstPending) return (state: 'pending', bytes: null);
      if (id == 'two' && secondDetail != null) return secondDetail!.future;
    }
    return (
      state: 'ready',
      bytes: detail && id == 'one' ? detailBytes ?? previewBytes : previewBytes,
    );
  }
}

Future<InboxModel> _launch(WidgetTester tester, _PhotoApi api) async {
  final model = InboxModel(api);
  await model.choose(_studio);
  await model.setFilter('picked');
  await tester.pumpWidget(
    MaterialApp(
      theme: ThemeData.dark(),
      home: InboxScreen(
        model: model,
        title: 'Studio',
        accountActions: const [],
        export: (_, _, _) => throw StateError('Unexpected export'),
      ),
    ),
  );
  addTearDown(() {
    model.dispose();
    api.close();
  });
  await tester.pumpAndSettle();
  await tester.tap(find.text('First.jpg'));
  await tester.pump(const Duration(milliseconds: 350));
  await tester.pumpAndSettle();
  return model;
}

Future<void> _openFullscreen(WidgetTester tester) async {
  await tester.tap(find.byTooltip('Open fullscreen'));
  await tester.pumpAndSettle();
  expect(find.byTooltip(_close), findsOneWidget);
}

IconButton _button(WidgetTester tester, String tooltip) => tester
    .widgetList<IconButton>(find.byType(IconButton))
    .singleWhere((button) => button.tooltip == tooltip);

TransformationController _transform(WidgetTester tester) =>
    tester.widget<InteractiveViewer>(_canvas).transformationController!;

Future<void> _pinch(WidgetTester tester) async {
  final center = tester.getCenter(_canvas);
  final left = await tester.startGesture(center - const Offset(30, 0));
  final right = await tester.startGesture(center + const Offset(30, 0));
  await left.moveBy(const Offset(-45, 0));
  await right.moveBy(const Offset(45, 0));
  await left.up();
  await right.up();
  await tester.pumpAndSettle();
}

Future<void> _decode(
  WidgetTester tester,
  Finder preview,
  Uint8List bytes,
) async {
  await tester.runAsync(() async {
    await precacheImage(
      ResizeImage(
        MemoryImage(bytes),
        policy: ResizeImagePolicy.fit,
        width: 1280,
        height: 2048,
      ),
      tester.element(preview),
    );
  });
  await tester.pump();
}

ui.Image? _displayed(WidgetTester tester) => tester
    .widgetList<RawImage>(
      find.descendant(of: _canvas, matching: find.byType(RawImage)),
    )
    .singleOrNull
    ?.image;

Future<ImageInfo> _decodedFrame(WidgetTester tester, Uint8List bytes) async {
  final image = await tester.runAsync(() async {
    final codec = await ui.instantiateImageCodec(bytes);
    final frame = await codec.getNextFrame();
    codec.dispose();
    return frame.image;
  });
  return ImageInfo(image: image!);
}

Future<Uint8List> _syntheticPreview(
  WidgetTester tester,
  int width,
  int height,
) async => (await tester.runAsync(() async {
  final recorder = ui.PictureRecorder();
  Canvas(recorder).drawColor(Colors.blue, BlendMode.src);
  final picture = recorder.endRecording();
  final image = await picture.toImage(width, height);
  final pixels = await image.toByteData(format: ui.ImageByteFormat.png);
  image.dispose();
  picture.dispose();
  return pixels!.buffer.asUint8List();
}))!;

Future<
  ({
    _PhotoApi api,
    InboxModel model,
    Uint8List bytes,
    Completer<ImageInfo> pending,
  })
>
_startSharpen(WidgetTester tester) async {
  final bytes = await _syntheticPreview(tester, 2048, 1024);
  final api = _PhotoApi()..detailBytes = bytes;
  final model = await _launch(tester, api);
  await _decode(tester, _preview('one'), bytes);
  await _openFullscreen(tester);
  await _decode(tester, _preview('one'), bytes);
  expect(_displayed(tester)?.width, 1280);

  final sharp = ResizeImage(
    MemoryImage(bytes),
    policy: ResizeImagePolicy.fit,
    width: 2048,
    height: 2048,
  );
  final pending = Completer<ImageInfo>();
  final key = await sharp.obtainKey(ImageConfiguration.empty);
  final stream = OneFrameImageStreamCompleter(pending.future);
  addTearDown(stream.keepAlive().dispose);
  PaintingBinding.instance.imageCache.putIfAbsent(key, () => stream);
  for (var i = 0; i < 2; i++) {
    await tester.tap(find.byTooltip('Zoom in'));
    await tester.pumpAndSettle();
  }
  expect(_displayed(tester)?.width, 1280);
  return (api: api, model: model, bytes: bytes, pending: pending);
}

void main() {
  testWidgets(
    'Viewer pages and swipes at fit, then Back returns to the displayed detail',
    (tester) async {
      final api = _PhotoApi();
      final model = await _launch(tester, api);
      await _openFullscreen(tester);
      await _decode(tester, _preview('one'), previewBytes);
      expect(_button(tester, _previous).onPressed, isNull);
      expect(find.text('Download JPEG'), findsNothing);
      expect(find.text('Share JPEG'), findsNothing);

      await _pinch(tester);
      final transform = _transform(tester);
      expect(transform.value.getMaxScaleOnAxis(), greaterThan(1));
      final pinched = transform.value.clone();
      await tester.drag(_canvas, const Offset(-180, 0));
      await tester.pumpAndSettle();
      expect(transform.value, isNot(pinched));
      expect(model.openId, 'one');
      expect(_button(tester, _previous).onPressed, isNull);

      await tester.tap(find.byTooltip('Fit photograph'));
      await tester.pumpAndSettle();
      await tester.drag(_canvas, const Offset(-180, 0));
      await tester.pumpAndSettle();
      expect(model.openId, 'two');
      expect(find.text('Second.jpg'), findsOneWidget);
      expect(_button(tester, _next).onPressed, isNull);
      expect(api.pageFilters.last, 'Picked');

      await tester.binding.handlePopRoute();
      await tester.pumpAndSettle();
      expect(find.byTooltip(_close), findsNothing);
      expect(find.text('Second.jpg'), findsOneWidget);
      expect(find.text('Download JPEG'), findsNothing);
      expect(find.text('Share JPEG'), findsNothing);

      await tester.binding.handlePopRoute();
      await tester.pumpAndSettle();
      expect(model.openId, isNull);
      expect(find.text('First.jpg'), findsOneWidget);
      expect(find.text('Second.jpg'), findsOneWidget);
    },
  );

  testWidgets(
    'A live-displaced photograph finds its neighbor with bounded paging',
    (tester) async {
      final api = _PhotoApi();
      final model = await _launch(tester, api);
      await _openFullscreen(tester);
      for (final (id, name) in [
        ('a', 'A.jpg'),
        ('b', 'B.jpg'),
        ('c', 'C.jpg'),
      ]) {
        api.photos[id] = _PhotoApi._photo(id, name);
      }
      api.pages = [
        ['a'],
        ['b'],
        ['c'],
        ['one', 'two'],
      ];
      await model.refresh();
      await tester.pumpAndSettle();
      expect(model.items.map(captureId), ['a']);
      expect(find.text('First.jpg'), findsOneWidget);

      final previousPages = api.pageFilters.length;
      await tester.tap(find.byTooltip(_previous));
      await tester.pumpAndSettle();
      expect(api.pageFilters.skip(previousPages), ['Picked', 'Picked']);
      expect(find.text('First.jpg'), findsOneWidget);

      await tester.tap(find.byTooltip(_previous));
      await tester.pumpAndSettle();
      expect(api.pageFilters.skip(previousPages), [
        'Picked',
        'Picked',
        'Picked',
      ]);
      expect(model.openId, 'c');
      expect(find.text('C.jpg'), findsOneWidget);
      await tester.tap(find.byTooltip(_next));
      await tester.pumpAndSettle();
      expect(model.openId, 'one');
    },
  );

  for (final withdrawn in [false, true]) {
    final status = withdrawn ? 'Preview unavailable' : 'Preview pending';
    testWidgets(
      '$status stays centered and disables zoom gestures and controls',
      (tester) async {
        final api = _PhotoApi()..firstPending = !withdrawn;
        if (withdrawn) {
          api.photos['one']!['retention'] = {'disposition': 'trash'};
        }
        final model = await _launch(tester, api);
        await _openFullscreen(tester);
        expect(find.text(status), findsOneWidget);
        for (final name in ['Zoom in', 'Zoom out', 'Fit photograph']) {
          expect(_button(tester, name).onPressed, isNull);
          final data = tester
              .getSemantics(find.byTooltip(name))
              .getSemanticsData();
          expect(data.hasAction(ui.SemanticsAction.tap), isFalse);
        }

        final original = tester.getCenter(find.text(status));
        await _pinch(tester);
        expect(_transform(tester).value.getMaxScaleOnAxis(), 1);
        expect(tester.getCenter(find.text(status)), original);
        await tester.drag(_canvas, const Offset(-180, 0));
        await tester.pumpAndSettle();
        expect(model.openId, 'two');
      },
    );
  }

  testWidgets('Initial detail decode caps the height of a portrait preview', (
    tester,
  ) async {
    final bytes = await _syntheticPreview(tester, 1280, 2560);
    final api = _PhotoApi()..detailBytes = bytes;
    await _launch(tester, api);
    await _openFullscreen(tester);
    await _decode(tester, _preview('one'), bytes);
    expect(_displayed(tester)?.width, 1024);
    expect(_displayed(tester)?.height, 2048);
    expect(api.previewReads, ['one']);
  });

  testWidgets(
    'Closing inspection keeps pending edits on their original photograph',
    (tester) async {
      final model = await _launch(tester, _PhotoApi(curator: true));
      model.edit(model.detail!, rating: 3);
      await tester.pump();
      await _openFullscreen(tester);
      await tester.tap(find.byTooltip(_next));
      await tester.pumpAndSettle();
      await tester.tap(find.byTooltip(_close));
      await tester.pumpAndSettle();
      expect(find.text('Second.jpg'), findsOneWidget);
      expect(model.drafts['one']?['rating'], 3);
      expect(model.drafts.containsKey('two'), isFalse);
    },
  );

  testWidgets(
    'A removed photograph disappears from fullscreen before a late preview',
    (tester) async {
      final api = _PhotoApi()..secondDetail = Completer<PreviewData>();
      final model = await _launch(tester, api);
      await _openFullscreen(tester);
      await tester.tap(find.byTooltip(_next));
      await tester.pumpAndSettle();
      expect(find.text('Second.jpg'), findsOneWidget);

      api.photos.remove('two');
      await model.refresh();
      await tester.pumpAndSettle();
      expect(find.text('Second.jpg'), findsNothing);
      expect(_preview('two'), findsNothing);
      api.secondDetail!.complete((state: 'ready', bytes: previewBytes));
      await tester.pumpAndSettle();
      expect(find.byType(RawImage), findsNothing);

      await tester.tap(find.byTooltip(_close));
      await tester.pumpAndSettle();
      expect(find.text('Second.jpg'), findsNothing);
      expect(find.text('First.jpg'), findsNothing);
    },
  );

  testWidgets(
    'Sharpening reuses authorized bytes and preserves magnification',
    (tester) async {
      final (:api, :bytes, :pending, model: _) = await _startSharpen(tester);
      await tester.drag(_canvas, const Offset(-100, 50));
      await tester.pumpAndSettle();
      final controller = tester
          .widget<InteractiveViewer>(_canvas)
          .transformationController!;
      final transform = controller.value.clone();
      pending.complete(await _decodedFrame(tester, bytes));
      await tester.pumpAndSettle();
      expect(_displayed(tester)?.width, 2048);
      expect(controller.value, transform);
      expect(api.previewReads, ['one']);
    },
  );

  testWidgets('A failed sharper decode leaves the authorized frame visible', (
    tester,
  ) async {
    final state = await _startSharpen(tester);
    final frame = _displayed(tester);
    state.pending.completeError(StateError('Synthetic decode error'));
    await tester.pumpAndSettle();
    expect(_displayed(tester), same(frame));
    expect(state.api.previewReads, ['one']);
  });

  testWidgets('A late sharper frame cannot replace the photo after a swipe', (
    tester,
  ) async {
    final state = await _startSharpen(tester);
    await tester.tap(find.byTooltip('Fit photograph'));
    await tester.pumpAndSettle();
    await tester.drag(_canvas, const Offset(-180, 0));
    await tester.pumpAndSettle();
    await _decode(tester, _preview('two'), previewBytes);
    expect(find.text('Second.jpg'), findsOneWidget);
    final second = _displayed(tester);
    expect(second?.width, 16);
    state.pending.complete(await _decodedFrame(tester, state.bytes));
    await tester.pumpAndSettle();
    expect(_displayed(tester), same(second));
  });

  testWidgets('Workspace access loss clears fullscreen during sharpening', (
    tester,
  ) async {
    final state = await _startSharpen(tester);
    state.api.member = false;
    await state.model.refresh();
    await tester.pumpAndSettle();
    expect(find.text('First.jpg'), findsNothing);
    expect(_displayed(tester), isNull);
    state.pending.complete(await _decodedFrame(tester, state.bytes));
    await tester.pumpAndSettle();
    expect(_displayed(tester), isNull);
    expect(find.byTooltip(_close), findsOneWidget);
  });
}
