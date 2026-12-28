import 'dart:async';
import 'dart:typed_data';
import 'dart:ui' as ui;

import 'package:flutter_secure_storage/flutter_secure_storage.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:http/testing.dart';
import 'package:material_ui/material_ui.dart';
import 'package:shutterspool_mobile/data/api.dart';
import 'package:shutterspool_mobile/inbox/inbox_model.dart';
import 'package:shutterspool_mobile/ui/inbox_screen.dart';
import 'package:shutterspool_mobile/ui/photo_widgets.dart';

import '../integration_test/synthetic_workspace.dart' show previewBytes;

Finder _namedPhoto(String name) => find.byWidgetPredicate(
  (widget) => switch (widget) {
    Text(data: final text) => text == name,
    Semantics(properties: final semantics) => semantics.label == name,
    _ => false,
  },
  description: 'photograph named $name',
);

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
  final pageCursors = <String?>[];
  List<List<String>>? pages;
  bool failPaging = false;
  bool member = true;
  bool firstPending = false;
  Completer<PreviewData>? secondDetail;
  final detailGates = <String, Completer<Json>>{};
  Uint8List? detailBytes;
  final inspectionReads = <String>[];
  final inspection = Completer<PreviewData>();
  bool inspectionCancelled = false;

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
      final cursor = query?['cursor'];
      pageCursors.add(cursor);
      if (failPaging && cursor != null) throw const ApiFailure(503);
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
    final id = path.split('/').last;
    if (detailGates[id] case final gate?) return gate.future;
    if (photos[id] case final photo?) return photo;
    throw const ApiFailure(404);
  }

  @override
  Future<PreviewData> preview(
    String id,
    String workspace, {
    bool detail = false,
    String? sourceAssetId,
    Future<void>? abortTrigger,
  }) async {
    if (id == 'one' && firstPending) return (state: 'pending', bytes: null);
    if (detail) {
      previewReads.add(id);
      if (id == 'two' && secondDetail != null) return secondDetail!.future;
    }
    return (
      state: 'ready',
      bytes: detail && id == 'one' ? detailBytes ?? previewBytes : previewBytes,
    );
  }

  @override
  Future<PreviewData> inspectionPreview(
    String id,
    String workspace, {
    String? sourceAssetId,
    Future<void>? abortTrigger,
  }) {
    expect(sourceAssetId, photos[id]?['previewAssetId']);
    inspectionReads.add(id);
    if (sourceAssetId == 'replacement') {
      return Future.value((state: 'ready', bytes: previewBytes));
    }
    unawaited(abortTrigger?.then((_) => inspectionCancelled = true));
    return inspection.future;
  }
}

class _CachedPhotos extends InboxModel {
  _CachedPhotos() : super(_PhotoApi()) {
    workspace = _studio;
    offline = true;
    lastWorkspaceCheck = DateTime.utc(2026, 12, 3, 10);
    photoChecksIncomplete = true;
    items = [
      for (final (id, name) in [('one', 'First.jpg'), ('two', 'Second.jpg')])
        {
          'id': id,
          'displayName': name,
          'offlinePreviewSourceAssetId': '$id-jpeg',
        },
    ];
  }

  bool _requiresDeviceUnlock = false;
  bool _storageUnavailable = false;
  int unlockAttempts = 0;
  int storageRetries = 0;

  @override
  bool get needsDeviceUnlock => _requiresDeviceUnlock;

  @override
  bool get offlineStorageUnavailable => _storageUnavailable;

  @override
  Future<void> open(String id) async {
    openId = id;
    detail = items.singleWhere((photo) => photo['id'] == id);
    notifyListeners();
  }

  @override
  Future<PreviewData> preview(
    String id, {
    bool detail = false,
    Future<void>? abortTrigger,
    ValueChanged<Uint8List>? onLocalFallback,
  }) async => (state: 'ready', bytes: previewBytes);

  @override
  Future<void> refresh() async {}

  void lock({
    bool requiresDeviceUnlock = false,
    bool storageUnavailable = false,
  }) {
    offlineLocked = true;
    _requiresDeviceUnlock = requiresDeviceUnlock;
    _storageUnavailable = storageUnavailable;
    notifyListeners();
  }

  @override
  Future<void> unlockOffline() async {
    unlockAttempts++;
    lock();
  }

  @override
  Future<void> retryOfflineStorage() async {
    storageRetries++;
    lock();
  }
}

Future<InboxModel> _mountInbox(WidgetTester tester, _PhotoApi api) async {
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
  return model;
}

Future<InboxModel> _launch(WidgetTester tester, _PhotoApi api) async {
  final model = await _mountInbox(tester, api);
  await tester.tap(_namedPhoto('First.jpg'));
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
  Uint8List bytes, {
  int width = 1280,
  int height = 2048,
}) async {
  await tester.runAsync(() async {
    await precacheImage(
      ResizeImage(
        MemoryImage(bytes),
        policy: ResizeImagePolicy.fit,
        width: width,
        height: height,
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

Future<({_PhotoApi api, InboxModel model, Uint8List regular})> _startDeepZoom(
  WidgetTester tester,
) async {
  tester.view.physicalSize = const Size(320, 640);
  tester.view.devicePixelRatio = 1;
  addTearDown(tester.view.resetPhysicalSize);
  addTearDown(tester.view.resetDevicePixelRatio);
  final regular = await _syntheticPreview(tester, 2048, 1024);
  final api = _PhotoApi()..detailBytes = regular;
  final model = await _launch(tester, api);
  await _decode(tester, _preview('one'), regular);
  expect(api.inspectionReads, isEmpty);
  await _openFullscreen(tester);
  await _decode(tester, _preview('one'), regular);
  expect(api.inspectionReads, isEmpty);
  for (var i = 0; i < 8; i++) {
    final zoom = _button(tester, 'Zoom in');
    if (zoom.onPressed == null) break;
    await tester.tap(find.byTooltip('Zoom in'));
    await tester.pumpAndSettle();
    await _decode(tester, _preview('one'), regular, width: 2048);
  }
  final fitted = applyBoxFit(
    BoxFit.contain,
    const Size(2048, 1024),
    tester.getSize(_canvas),
  ).destination;
  expect(
    _transform(tester).value.getMaxScaleOnAxis() * fitted.longestSide,
    closeTo(4096, 1),
  );
  expect(api.inspectionReads, ['one']);
  return (api: api, model: model, regular: regular);
}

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
    'Gallery keeps names accessible and stores its portrait columns',
    (tester) async {
      FlutterSecureStorage.setMockInitialValues({});
      addTearDown(() => FlutterSecureStorage.setMockInitialValues({}));
      tester.view.devicePixelRatio = 1;
      tester.view.physicalSize = const Size(360, 640);
      addTearDown(tester.view.resetDevicePixelRatio);
      addTearDown(tester.view.resetPhysicalSize);
      final api = _PhotoApi();
      await _mountInbox(tester, api);
      final grid = find.byType(SliverGrid);
      SliverGridDelegateWithFixedCrossAxisCount columns() =>
          tester.widget<SliverGrid>(grid).gridDelegate
              as SliverGridDelegateWithFixedCrossAxisCount;
      expect(columns().crossAxisCount, 2);
      expect(columns().crossAxisSpacing, 2);
      expect(find.text('First.jpg'), findsNothing);
      expect(_namedPhoto('First.jpg'), findsOneWidget);

      await tester.tap(find.byTooltip('Appearance'));
      await tester.pumpAndSettle();
      await tester.tap(
        find.byWidgetPredicate(
          (widget) => widget is CheckedPopupMenuItem<int> && widget.value == 3,
        ),
      );
      await tester.pumpAndSettle();
      expect(columns().crossAxisCount, 3);
      tester.view.physicalSize = const Size(640, 360);
      await tester.pumpAndSettle();
      expect(columns().crossAxisCount, 5);

      await tester.pumpWidget(const SizedBox.shrink());
      tester.view.physicalSize = const Size(360, 640);
      await _mountInbox(tester, _PhotoApi());
      expect(columns().crossAxisCount, 3);
      await tester.pumpWidget(const SizedBox.shrink());
    },
  );

  testWidgets(
    'Detail can revisit and swipe through authorized warm frames before metadata',
    (tester) async {
      final api = _PhotoApi()
        ..pages = [
          ['one', 'two'],
        ];
      final model = await _launch(tester, api);
      await _decode(tester, _preview('one'), previewBytes);
      await tester.binding.handlePopRoute();
      await tester.pumpAndSettle();
      final metadata = api.detailGates['one'] = Completer<Json>();
      await tester.tap(_namedPhoto('First.jpg'));
      await tester.pumpAndSettle();
      expect(model.detail, isNull);
      expect(
        find.descendant(of: _preview('one'), matching: find.byType(RawImage)),
        findsOneWidget,
      );
      expect(find.text('Loading preview'), findsNothing);
      expect(find.text('Checking photograph access…'), findsNothing);
      expect(api.previewReads, ['one']);

      final detail = find.byType(ListView);
      await tester.drag(detail, const Offset(-160, 0));
      await tester.pumpAndSettle();
      expect(model.openId, 'two');
      await tester.drag(detail, const Offset(160, 0));
      await tester.pumpAndSettle();
      expect(model.openId, 'one');
      expect(model.detail, isNull);
      expect(
        find.descendant(of: _preview('one'), matching: find.byType(RawImage)),
        findsOneWidget,
      );
      metadata.complete(api.photos['one']!);
      await tester.pumpAndSettle();
      expect(model.detail?['id'], 'one');
      expect(api.previewReads.where((id) => id == 'one'), hasLength(1));
      await tester.pumpWidget(const SizedBox.shrink());
    },
  );

  testWidgets(
    'fullscreen chrome hides and returns without changing the canvas',
    (tester) async {
      await _launch(tester, _PhotoApi());
      await _openFullscreen(tester);
      for (final size in [const Size(360, 640), const Size(640, 360)]) {
        await tester.binding.setSurfaceSize(size);
        await tester.pump();
        final fitted = tester.getRect(_canvas);
        expect(fitted.size, size);
        await tester.pump(const Duration(seconds: 3));
        expect(find.byTooltip(_close), findsNothing);
        expect(tester.getRect(_canvas), fitted);
        await tester.tap(_canvas);
        await tester.pump();
        expect(find.byTooltip(_close), findsOneWidget);
        expect(tester.getRect(_canvas), fitted);
      }
      await tester.binding.handlePopRoute();
      await tester.pumpAndSettle();
      expect(find.byTooltip('Open fullscreen'), findsOneWidget);
      await tester.binding.setSurfaceSize(null);
    },
  );

  testWidgets('viewer chrome waits for the last finger to release', (
    tester,
  ) async {
    await _launch(tester, _PhotoApi());
    await _openFullscreen(tester);
    await _decode(tester, _preview('one'), previewBytes);
    final center = tester.getCenter(_canvas);
    final first = await tester.startGesture(center - const Offset(30, 0));
    final second = await tester.startGesture(center + const Offset(30, 0));
    await first.moveBy(const Offset(-35, 0));
    await second.moveBy(const Offset(35, 0));
    await second.up();
    await tester.pump(const Duration(seconds: 4));
    expect(find.byTooltip(_close), findsOneWidget);
    await first.moveBy(const Offset(0, 60));
    await first.up();
    await tester.pump(const Duration(seconds: 3));
    expect(find.byTooltip(_close), findsNothing);
    await tester.pumpWidget(const SizedBox.shrink());
  });

  testWidgets(
    'Gallery fills the viewport, then loads the last page on scroll',
    (tester) async {
      final api = _PhotoApi();
      final middle = List.generate(24, (index) => 'middle-$index');
      for (final id in middle) {
        api.photos[id] = _PhotoApi._photo(id, '$id.jpg');
      }
      api.pages = [
        ['one'],
        middle,
        ['two'],
      ];

      await _mountInbox(tester, api);
      expect(api.pageCursors.whereType<String>(), ['1']);
      expect(_namedPhoto('First.jpg'), findsOneWidget);
      expect(find.text('Load more photographs'), findsNothing);

      await tester.scrollUntilVisible(
        _namedPhoto('Second.jpg'),
        300,
        scrollable: find.byType(Scrollable),
      );
      await tester.pumpAndSettle();
      expect(_namedPhoto('Second.jpg'), findsOneWidget);
      expect(api.pageCursors.whereType<String>(), ['1', '2']);
    },
  );

  testWidgets('Gallery keeps photographs after a page error until refresh', (
    tester,
  ) async {
    final api = _PhotoApi()..failPaging = true;
    await _mountInbox(tester, api);
    expect(api.pageCursors.whereType<String>(), ['next']);
    expect(_namedPhoto('First.jpg'), findsOneWidget);
    expect(_namedPhoto('Second.jpg'), findsNothing);

    api.failPaging = false;
    await tester.drag(find.byType(CustomScrollView), const Offset(0, 360));
    await tester.pumpAndSettle();
    expect(_namedPhoto('Second.jpg'), findsOneWidget);
    expect(api.pageCursors.whereType<String>(), ['next', 'next']);
  });

  testWidgets('cached photographs can be inspected with the session offline', (
    tester,
  ) async {
    final model = _CachedPhotos();
    addTearDown(model.dispose);
    await tester.pumpWidget(
      MaterialApp(
        home: InboxScreen(
          model: model,
          title: 'Studio',
          accountActions: const [],
          export: (_, _, _) => throw StateError('Unexpected export'),
        ),
      ),
    );
    expect(find.text('Offline · Photos on this device'), findsOneWidget);
    expect(
      find.textContaining('Last successful workspace access check'),
      findsOneWidget,
    );
    expect(find.textContaining('2026'), findsOneWidget);
    expect(
      find.text('Offline photo checks will resume when connected.'),
      findsOneWidget,
    );
    expect(find.byTooltip('Filter photographs'), findsNothing);
    await tester.tap(_namedPhoto('First.jpg'));
    await tester.pumpAndSettle();
    expect(_namedPhoto('First.jpg'), findsOneWidget);
    expect(find.text('Download JPEG'), findsNothing);
    expect(find.text('Share JPEG'), findsNothing);
    expect(find.byTooltip('Mark Favorite'), findsNothing);
    await tester.tap(find.byTooltip(_next));
    await tester.pumpAndSettle();
    expect(_namedPhoto('Second.jpg'), findsOneWidget);

    await _openFullscreen(tester);
    await _decode(
      tester,
      _preview('two'),
      previewBytes,
      width: 4096,
      height: 4096,
    );
    expect(_displayed(tester), isNotNull);
    expect(find.byTooltip('Inspect focus'), findsNothing);
    await tester.tap(find.byTooltip('Zoom in'));
    await tester.pumpAndSettle();
    expect(_transform(tester).value.getMaxScaleOnAxis(), greaterThan(1));

    model.foreground(false);
    await tester.pumpAndSettle();
    expect(_namedPhoto('Second.jpg'), findsNothing);
    expect(_displayed(tester), isNull);

    model.foreground(true);
    await tester.pumpAndSettle();
    expect(find.text('Checking offline photo access…'), findsOneWidget);
    expect(find.text('Unlock offline photos'), findsNothing);
    expect(_namedPhoto('Second.jpg'), findsNothing);
    expect(_displayed(tester), isNull);

    model.lock(requiresDeviceUnlock: true);
    await tester.pumpAndSettle();
    expect(find.text('Offline photos are locked'), findsOneWidget);
    expect(
      find.textContaining('screen lock in Android settings'),
      findsOneWidget,
    );
    expect(_namedPhoto('Second.jpg'), findsNothing);
    expect(_displayed(tester), isNull);
    await tester.tap(find.text('Unlock offline photos'));
    await tester.pumpAndSettle();
    expect(model.unlockAttempts, 1);
    expect(find.text('Checking offline photo access…'), findsOneWidget);
    expect(find.text('Unlock offline photos'), findsNothing);

    model.lock(storageUnavailable: true);
    await tester.pumpAndSettle();
    expect(find.text('Offline photos could not be opened'), findsOneWidget);
    expect(find.text('Unlock offline photos'), findsNothing);
    await tester.tap(find.text('Retry offline photos'));
    await tester.pumpAndSettle();
    expect(model.storageRetries, 1);
    expect(find.text('Checking offline photo access…'), findsOneWidget);
  });

  test('inspection consumers coalesce on the current source asset', () async {
    final api = _PhotoApi();
    final model = InboxModel(api)
      ..workspace = _studio
      ..access = {'role': 'Viewer'}
      ..openId = 'one'
      ..detail = api.photos['one'];
    addTearDown(api.close);
    addTearDown(model.dispose);

    final abort = Completer<void>();
    final abandoned = model.inspectionPreview(
      'one',
      abortTrigger: abort.future,
    );
    final ongoing = model.inspectionPreview('one');
    expect(api.inspectionReads, ['one']);
    abort.complete();
    expect((await abandoned).state, 'discarded');
    expect(api.inspectionCancelled, isFalse);

    api.photos['one'] = {
      ...api.photos['one']!,
      'previewAssetId': 'replacement',
    };
    model.detail = api.photos['one'];
    expect((await model.inspectionPreview('one')).state, 'ready');
    expect(api.inspectionReads, ['one', 'one']);
    api.inspection.complete((state: 'ready', bytes: previewBytes));
    expect((await ongoing).state, 'discarded');
  });

  testWidgets(
    'a 320 dp fullscreen viewer fits six labeled touch targets on one row',
    (tester) async {
      final api = _PhotoApi();
      await _launch(tester, api);
      await _openFullscreen(tester);
      await tester.binding.setSurfaceSize(const Size(320, 640));
      addTearDown(() => tester.binding.setSurfaceSize(null));
      await tester.pump();
      final row = tester.getCenter(find.byTooltip(_previous)).dy;
      for (final name in [
        _previous,
        'Zoom out',
        'Fit photograph',
        'Zoom in',
        'Inspect focus',
        _next,
      ]) {
        final target = find.byTooltip(name);
        expect(tester.getCenter(target).dy, row);
        expect(tester.getSize(target).width, greaterThanOrEqualTo(48));
        expect(tester.getSize(target).height, greaterThanOrEqualTo(48));
      }
      expect(find.byTooltip('Inspect focus'), findsOneWidget);
    },
  );
  testWidgets('focus activation checks the source of the displayed frame', (
    tester,
  ) async {
    final api = _PhotoApi();
    final model = await _launch(tester, api);
    await _openFullscreen(tester);
    await _decode(tester, _preview('one'), previewBytes);
    final inspect = _button(tester, 'Inspect focus').onPressed!;
    api.photos['one'] = {
      ...api.photos['one']!,
      'previewAssetId': 'replacement',
    };
    await model.refresh();
    inspect();
    await tester.pump();
    expect(find.byTooltip('Close focus view'), findsNothing);
  });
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
      expect(_namedPhoto('Second.jpg'), findsOneWidget);
      expect(_button(tester, _next).onPressed, isNull);
      expect(api.pageFilters.last, 'Picked');

      await tester.binding.handlePopRoute();
      await tester.pumpAndSettle();
      expect(find.byTooltip(_close), findsNothing);
      expect(_namedPhoto('Second.jpg'), findsOneWidget);
      expect(find.text('Download JPEG'), findsNothing);
      expect(find.text('Share JPEG'), findsNothing);

      await tester.binding.handlePopRoute();
      await tester.pumpAndSettle();
      expect(model.openId, isNull);
      expect(_namedPhoto('First.jpg'), findsOneWidget);
      expect(_namedPhoto('Second.jpg'), findsOneWidget);
    },
  );

  testWidgets(
    'A live-displaced photograph finds its neighbor with bounded paging',
    (tester) async {
      final api = _PhotoApi()
        ..pages = [
          ['one', 'two'],
        ];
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
      expect(_namedPhoto('First.jpg'), findsOneWidget);

      final previousPages = api.pageFilters.length;
      await tester.tap(find.byTooltip(_previous));
      await tester.pumpAndSettle();
      expect(api.pageFilters.skip(previousPages), ['Picked', 'Picked']);
      expect(_namedPhoto('First.jpg'), findsOneWidget);

      await tester.tap(find.byTooltip(_previous));
      await tester.pumpAndSettle();
      expect(api.pageFilters.skip(previousPages), [
        'Picked',
        'Picked',
        'Picked',
      ]);
      expect(model.openId, 'c');
      expect(_namedPhoto('C.jpg'), findsOneWidget);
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
      expect(_namedPhoto('Second.jpg'), findsOneWidget);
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
      expect(_namedPhoto('Second.jpg'), findsOneWidget);

      api.photos.remove('two');
      await model.refresh();
      await tester.pumpAndSettle();
      expect(_namedPhoto('Second.jpg'), findsNothing);
      expect(_preview('two'), findsNothing);
      api.secondDetail!.complete((state: 'ready', bytes: previewBytes));
      await tester.pumpAndSettle();
      expect(find.byType(RawImage), findsNothing);

      await tester.tap(find.byTooltip(_close));
      await tester.pumpAndSettle();
      expect(_namedPhoto('Second.jpg'), findsNothing);
      expect(_namedPhoto('First.jpg'), findsNothing);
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
    expect(_namedPhoto('Second.jpg'), findsOneWidget);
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
    expect(_namedPhoto('First.jpg'), findsNothing);
    expect(_displayed(tester), isNull);
    state.pending.complete(await _decodedFrame(tester, state.bytes));
    await tester.pumpAndSettle();
    expect(_displayed(tester), isNull);
    expect(find.byTooltip(_close), findsOneWidget);
  });

  testWidgets('Deep zoom decodes the 4096 px response once across refresh', (
    tester,
  ) async {
    final (:api, :model, regular: _) = await _startDeepZoom(tester);
    final base = _displayed(tester);
    expect(base?.width, 2048);
    await tester.drag(_canvas, const Offset(-60, 30));
    await tester.pumpAndSettle();
    final transform = _transform(tester);
    final zoom = transform.value.clone();
    await model.refresh();
    await tester.pumpAndSettle();
    expect(api.inspectionCancelled, isFalse);
    expect(_displayed(tester), same(base));

    final inspection = await _syntheticPreview(tester, 4096, 2048);
    api.inspection.complete((state: 'ready', bytes: inspection));
    await tester.pump();
    await _decode(
      tester,
      _preview('one'),
      inspection,
      width: 4096,
      height: 4096,
    );
    expect(_displayed(tester)?.width, 4096);
    expect(_displayed(tester)?.height, 2048);
    expect(transform.value, zoom);
    expect(
      tester
          .widget<RawImage>(
            find.descendant(of: _canvas, matching: find.byType(RawImage)),
          )
          .filterQuality,
      FilterQuality.none,
    );

    await model.refresh();
    await tester.pumpAndSettle();
    expect(_displayed(tester)?.width, 4096);
    expect(api.inspectionReads, ['one']);
  });

  testWidgets('Deep zoom keeps the regular frame on rendering failure', (
    tester,
  ) async {
    final (:api, :model, regular: _) = await _startDeepZoom(tester);
    final frame = _displayed(tester);
    api.inspection.complete((state: 'unavailable', bytes: null));
    await tester.pumpAndSettle();
    expect(_displayed(tester), same(frame));
    await model.refresh();
    await _pinch(tester);
    expect(api.inspectionReads, ['one']);
    expect(_displayed(tester), same(frame));
  });

  testWidgets('A 404 during deep zoom clears the withdrawn photograph', (
    tester,
  ) async {
    final (:api, :model, regular: _) = await _startDeepZoom(tester);
    api.photos.remove('one');
    api.inspection.complete((state: 'missing', bytes: null));
    await tester.pumpAndSettle();
    expect(model.detail, isNull);
    expect(_namedPhoto('First.jpg'), findsNothing);
    expect(_displayed(tester), isNull);
  });

  testWidgets(
    'A stale inspection rereads the capture and drops the old frame',
    (tester) async {
      final (:api, :model, regular: _) = await _startDeepZoom(tester);
      api.photos['one'] = {
        ...api.photos['one']!,
        'previewAssetId': 'replacement',
      };
      api.detailBytes = previewBytes;
      api.inspection.complete((state: 'missing', bytes: null));
      await tester.pumpAndSettle();
      expect(model.detail?['previewAssetId'], 'replacement');
      await _decode(tester, _preview('one'), previewBytes);
      expect(_displayed(tester)?.width, 16);
    },
  );

  testWidgets('A bound 404 does not retry inspection for the same source', (
    tester,
  ) async {
    final (:api, :model, :regular) = await _startDeepZoom(tester);
    final firstReads = api.previewReads.length;
    api.inspection.complete((state: 'missing', bytes: null));
    await tester.pumpAndSettle();
    expect(model.detail?['previewAssetId'], 'one-jpeg');
    await _decode(tester, _preview('one'), regular);
    await _decode(tester, _preview('one'), regular, width: 2048);
    expect(api.previewReads.length, greaterThan(firstReads));
    expect(api.inspectionReads, ['one']);
    expect(_displayed(tester)?.width, inInclusiveRange(1280, 2048));
  });

  testWidgets('An inspection access denial clears the displayed photograph', (
    tester,
  ) async {
    final (:api, :model, regular: _) = await _startDeepZoom(tester);
    api.inspection.completeError(const ApiFailure(403));
    await tester.pumpAndSettle();
    expect(model.access, isNull);
    expect(_displayed(tester), isNull);
  });

  testWidgets('A same-size inspection response leaves the regular frame', (
    tester,
  ) async {
    final (:api, model: _, :regular) = await _startDeepZoom(tester);
    final before = _displayed(tester);
    api.inspection.complete((state: 'ready', bytes: regular));
    await tester.pump();
    await _decode(tester, _preview('one'), regular, width: 4096, height: 4096);
    expect(_displayed(tester), same(before));
    expect(api.inspectionReads, ['one']);
  });

  testWidgets('Changing photograph cancels the 4096 px request', (
    tester,
  ) async {
    final (:api, :model, :regular) = await _startDeepZoom(tester);
    await tester.tap(find.byTooltip(_next));
    await tester.pumpAndSettle();
    expect(model.openId, 'two');
    expect(api.inspectionCancelled, isTrue);
    await _decode(tester, _preview('two'), previewBytes);
    final next = _displayed(tester);
    expect(next?.width, 16);
    api.inspection.complete((state: 'ready', bytes: regular));
    await tester.pumpAndSettle();
    expect(_displayed(tester), same(next));
  });
}
