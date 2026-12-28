import 'dart:async';
import 'dart:convert';
import 'dart:math' as math;
import 'dart:typed_data';

import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:material_ui/material_ui.dart';
import 'package:shutterspool_mobile/auth/auth_session.dart';
import 'package:shutterspool_mobile/auth/oidc.dart' as oidc;
import 'package:shutterspool_mobile/data/api.dart';
import 'package:shutterspool_mobile/data/media_export.dart';
import 'package:shutterspool_mobile/inbox/inbox_model.dart';
import 'package:shutterspool_mobile/main.dart';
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

final _origin = Uri.parse('https://photos.example');

class _Session extends AuthSession {
  _Session({this.signedIn = true});

  bool signedIn;
  String? requestedInstance;
  final attempt = Completer<void>();
  Completer<bool>? restoreGate;
  AuthFailure? nextBearerFailure;

  @override
  Uri? get origin => signedIn ? _origin : null;

  @override
  String? get subject => signedIn ? 'synthetic-photographer' : null;

  @override
  Future<bool> restore() async {
    if (restoreGate case final gate?) signedIn = await gate.future;
    return signedIn;
  }

  @override
  Future<String> bearer(Uri recipient, {required int generation}) async {
    if (nextBearerFailure case final failure?) {
      nextBearerFailure = null;
      throw failure;
    }
    return 'synthetic';
  }

  @override
  Future<void> signIn(String instance) {
    requestedInstance = instance;
    return attempt.future;
  }

  @override
  Future<void> signOut() async {
    signedIn = false;
  }
}

class _Exporter extends MediaExport {
  final transfers = <(String, String, String, bool)>[];
  Uri? joined;
  Completer<void>? handoffGate;
  bool Function()? pendingScope;

  @override
  Future<void> initialize() async {}

  @override
  Future<void> cancel() async {}

  @override
  Future<void> join(Uri origin) async {
    joined = origin;
  }

  @override
  Future<String> transfer(
    CompanionApi api,
    String workspace,
    String capture,
    String choice,
    bool share,
    bool Function() current,
  ) async {
    expect(current(), isTrue);
    transfers.add((workspace, capture, choice, share));
    pendingScope = current;
    if (handoffGate case final gate?) await gate.future;
    if (!current()) return 'Transfer cancelled.';
    return share ? 'JPEG handed to the share sheet.' : 'JPEG saved.';
  }
}

Json _photo(String id, String name, {bool jpeg = true}) => {
  'id': id,
  'displayName': name,
  'assets': [
    {'id': '$id-asset', 'isPrimary': true, 'variant': jpeg ? 'JPEG' : 'Raw'},
  ],
  'previewAssetId': jpeg ? '$id-asset' : null,
  'isFavorite': false,
  'retention': {'captureRevision': 7, 'isFavorite': false},
  'curation': <String, dynamic>{
    'revision': 1,
    'rating': 0,
    'tags': <String>[],
    'held': false,
    'policy': 'Delay',
    'releaseDueAt': '2026-12-01T22:00:00Z',
  },
};

class _Api extends CompanionApi {
  _Api({
    this.curator = false,
    this.allowExport = false,
    this.includeUnreleased = false,
    this.previewResponse,
    Future<http.Response> Function(http.Request)? previewHttp,
  }) : super(
         _origin,
         (_) async => 'synthetic',
         client: MockClient((request) async {
           expect(request.url.path, startsWith('/media/previews/'));
           if (previewHttp != null) return previewHttp(request);
           return http.Response(
             '',
             200,
             headers: {
               'content-type': 'image/svg+xml',
               'x-preview-state': 'pending',
             },
           );
         }),
       );

  bool curator;
  bool allowExport;
  bool includeUnreleased;
  int membershipRevision = 1;
  int policyRevision = 1;
  bool workspaceAccess = true;
  bool incomplete = false;
  bool conflictOnce = false;
  bool failFavoriteRefresh = false;
  List<Json> workspaces = [
    {'id': 'studio', 'name': 'Studio', 'role': 'Viewer'},
  ];
  final photos = [
    _photo('amber', 'Amber.jpg'),
    _photo('silver', 'Silver.raw', jpeg: false),
  ];
  final commands = <(String, Json)>[];
  Completer<Json>? pageGate;
  final Future<PreviewData> Function(String id)? previewResponse;

  @override
  Future<PreviewData> preview(
    String id,
    String workspace, {
    bool detail = false,
    String? sourceAssetId,
    Future<void>? abortTrigger,
  }) =>
      previewResponse?.call(id) ??
      super.preview(id, workspace, detail: detail, abortTrigger: abortTrigger);

  Json _current(Json photo) => {
    ...photo,
    'curation': {...photo['curation'] as Json},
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
    if (workspace != null && !workspaceAccess) throw const ApiFailure(403);
    if (path == '/workspaces') {
      return {'items': workspaces, 'incomplete': incomplete};
    }
    if (path == '/management/access') {
      return {
        'membershipId': 'photographer',
        'revision': membershipRevision,
        'role': curator ? 'Curator' : 'Viewer',
        'capabilities': {'canCurate': curator},
        'viewerPolicy': {
          'allowViewerJpegDownloadsAndSharing': allowExport,
          'includeUnreleased': includeUnreleased,
          'revision': policyRevision,
        },
      };
    }
    if (path == '/management/captures') {
      if (failFavoriteRefresh &&
          commands.any((entry) => entry.$1 == 'favorite')) {
        throw const ApiFailure(503);
      }
      if (pageGate case final gate?) return await gate.future;
      return {'items': photos.map(_current).toList(), 'nextCursor': null};
    }
    if (path.startsWith('/management/captures/batch/')) {
      commands.add((path.split('/').last, body!));
      final operation = commands.last.$1;
      return {
        'items': [
          for (final item in (body['items'] as List).cast<Json>())
            _apply(operation, item),
        ],
      };
    }
    for (final photo in photos) {
      if (path == '/management/captures/${photo['id']}/favorite') {
        commands.add(('favorite', body!));
        photo['isFavorite'] = body['isFavorite'];
        photo['retention'] = {
          'captureRevision': 8,
          'isFavorite': body['isFavorite'],
        };
        return {};
      }
      if (path == '/management/captures/${photo['id']}') return _current(photo);
    }
    throw const ApiFailure(503);
  }

  Json _apply(String operation, Json item) {
    final photo = photos.singleWhere((photo) => photo['id'] == item['id']);
    final current = photo['curation'] as Json;
    current['revision'] = (current['revision'] as int) + 1;
    if (conflictOnce) {
      conflictOnce = false;
      current['rating'] = 1;
      current['tags'] = ['Server tag'];
      return {
        'id': item['id'],
        'status': 'conflict',
        'current': {...current},
      };
    }
    if (operation == 'curation') {
      current['rating'] = item['rating'];
      current['tags'] = item['tags'];
    } else if (operation == 'hold') {
      current['held'] = true;
    } else if (operation == 'release') {
      current['releasedAt'] = '2026-12-01T22:00:00Z';
    }
    return {
      'id': item['id'],
      'status': 'committed',
      'current': {...current},
    };
  }
}

class _VisiblePreviews extends InboxModel {
  _VisiblePreviews() : super(_Api());

  final displayed = <String, String>{};

  @override
  bool get canBrowse => true;

  @override
  Future<PreviewData> preview(
    String id, {
    bool detail = false,
    Future<void>? abortTrigger,
    ValueChanged<Uint8List>? onLocalFallback,
  }) async => (state: 'ready', bytes: previewBytes);

  @override
  Future<void> admitDisplayed(
    String id,
    Uint8List bytes, {
    bool detail = false,
    bool inspection = false,
    required String sourceAssetId,
  }) async => displayed[id] = sourceAssetId;
}

Future<void> _launch(WidgetTester tester, _Api api, _Exporter exporter) async {
  await tester.pumpWidget(
    MainApp(auth: _Session(), exporter: exporter, apiFactory: (_, _) => api),
  );
  await tester.pumpAndSettle();
}

Future<void> _tap(WidgetTester tester, Finder target) async {
  await tester.ensureVisible(target);
  await tester.pumpAndSettle();
  await tester.tap(target);
  await tester.pump(const Duration(milliseconds: 350));
  await tester.pumpAndSettle();
}

Future<void> _exit(WidgetTester tester) async {
  await tester.pumpWidget(const SizedBox.shrink());
  await tester.pumpAndSettle();
}

void _lifecycle(WidgetTester tester, List<AppLifecycleState> states) {
  for (final state in states) {
    tester.binding.handleAppLifecycleStateChanged(state);
  }
}

Finder _preview(String id) => find.byWidgetPredicate(
  (widget) => widget is PhotoPreview && widget.id == id,
);

Future<void> _decodeGridPreview(
  WidgetTester tester,
  Finder preview,
  Uint8List bytes, {
  void Function(Object, StackTrace?)? onError,
  bool detail = false,
}) async {
  await tester.runAsync(() async {
    await precacheImage(
      detail
          ? ResizeImage(
              MemoryImage(bytes),
              policy: ResizeImagePolicy.fit,
              width: 1280,
              height: 2048,
            )
          : ResizeImage(MemoryImage(bytes), width: 416),
      tester.element(preview),
      onError: onError,
    );
  });
  await tester.pump();
}

RawImage _gridImage(WidgetTester tester, Finder preview) =>
    tester.widget<RawImage>(
      find.descendant(of: preview, matching: find.byType(RawImage)),
    );

const _background = [
  AppLifecycleState.inactive,
  AppLifecycleState.hidden,
  AppLifecycleState.paused,
];
const _foreground = [
  AppLifecycleState.hidden,
  AppLifecycleState.inactive,
  AppLifecycleState.resumed,
];

void main() {
  testWidgets('a decoded preview enters the cache only when visible', (
    tester,
  ) async {
    final model = _VisiblePreviews();
    addTearDown(model.dispose);
    await tester.pumpWidget(
      MaterialApp(
        home: Scaffold(
          body: Align(
            alignment: Alignment.topCenter,
            child: SizedBox(
              height: 190,
              child: ListView.builder(
                itemCount: 3,
                itemExtent: 120,
                itemBuilder: (_, index) => PhotoPreview(
                  model: model,
                  capture: {
                    ..._photo('$index', '$index.jpg'),
                    'offlinePreviewSourceAssetId': '$index-asset',
                  },
                ),
              ),
            ),
          ),
        ),
      ),
    );
    final offscreen = find.byWidgetPredicate(
      (widget) => widget is PhotoPreview && widget.id == '2',
      skipOffstage: false,
    );
    await _decodeGridPreview(tester, offscreen, previewBytes);
    final offscreenImage = find.descendant(
      of: offscreen,
      matching: find.byType(RawImage, skipOffstage: false),
      skipOffstage: false,
    );
    expect(tester.widget<RawImage>(offscreenImage).image, isNotNull);
    expect(model.displayed, {'0': '0-asset', '1': '1-asset'});

    await tester.ensureVisible(offscreen);
    await tester.pumpAndSettle();
    expect(model.displayed['2'], '2-asset');
  });

  testWidgets(
    'memory-only grid paints during detail widget initialization while detail is delayed',
    (tester) async {
      final detail = Completer<PreviewData>();
      var requests = 0;
      final api = _Api(
        previewResponse: (_) async => ++requests == 1
            ? (state: 'ready', bytes: previewBytes)
            : detail.future,
      );
      api.photos.first['offlinePreviewSourceAssetId'] = 'amber-asset';
      final inbox = InboxModel(api);
      try {
        await inbox.choose({'id': 'studio'});
        expect((await inbox.preview('amber')).bytes, previewBytes);
        await inbox.open('amber');
        await tester.pumpWidget(
          MaterialApp(
            home: Scaffold(
              body: PhotoPreview(
                model: inbox,
                capture: inbox.detail!,
                detail: true,
              ),
            ),
          ),
        );
        final photo = _preview('amber');
        await _decodeGridPreview(tester, photo, previewBytes, detail: true);
        final frame = _gridImage(tester, photo).image;
        expect(frame, isNotNull);
        expect(requests, 2);
        expect(detail.isCompleted, isFalse);
        detail.complete((state: 'retryable', bytes: null));
        await tester.pumpAndSettle();
        expect(_gridImage(tester, photo).image, same(frame));
      } finally {
        if (!detail.isCompleted) {
          detail.complete((state: 'retryable', bytes: null));
        }
        await _exit(tester);
        inbox.dispose();
      }
    },
  );

  for (final detail in [false, true]) {
    testWidgets(
      'an unavailable SVG on wake can recover the ${detail ? 'detail' : 'grid'} preview',
      (tester) async {
        var waking = false;
        var withdrawn = false;
        var requests = 0;
        final rendition = detail ? 'detail' : 'grid';
        final api = _Api(
          previewHttp: (request) async {
            if (!request.url.path.endsWith('/amber/$rendition') || !waking) {
              return http.Response(
                '<svg/>',
                200,
                headers: {
                  'content-type': 'image/svg+xml',
                  'x-preview-state': 'pending',
                },
              );
            }
            requests++;
            if (requests == 1 || withdrawn) {
              return http.Response(
                '<svg/>',
                200,
                headers: {
                  'content-type': 'image/svg+xml',
                  'x-preview-state': 'unavailable',
                },
              );
            }
            return http.Response.bytes(
              previewBytes,
              200,
              headers: {'content-type': 'image/webp'},
            );
          },
        );
        try {
          await _launch(tester, api, _Exporter());
          if (detail) await _tap(tester, _namedPhoto('Amber.jpg'));
          final photo = find.byWidgetPredicate(
            (widget) =>
                widget is PhotoPreview &&
                widget.id == 'amber' &&
                widget.detail == detail,
          );
          _lifecycle(tester, _background);
          waking = true;
          _lifecycle(tester, _foreground);
          await tester.pump();
          await tester.pump();
          expect(requests, 1);
          await tester.pump(const Duration(seconds: 5));
          expect(requests, 2);
          await _decodeGridPreview(tester, photo, previewBytes, detail: detail);
          expect(_gridImage(tester, photo).image, isNotNull);

          withdrawn = true;
          api.photos.first['retention'] = {'disposition': 'trash'};
          await tester.pump(const Duration(seconds: 40));
          await tester.pumpAndSettle();
          await tester.pump(const Duration(seconds: 5));
          expect(requests, 2);
          expect(
            find.descendant(
              of: photo,
              matching: find.text('Preview unavailable'),
            ),
            findsOneWidget,
          );
        } finally {
          await _exit(tester);
        }
      },
    );
  }

  testWidgets('a disposed preview stops retrying after its last consumer', (
    tester,
  ) async {
    var requests = 0;
    final inbox = InboxModel(
      _Api(
        previewResponse: (_) async {
          requests++;
          if (requests < 3) throw const ApiFailure(0);
          return (state: 'pending', bytes: null);
        },
      ),
    );
    await inbox.choose({'id': 'studio'});
    final photo = inbox.items.first;
    Future<void> show(Set<int> consumers) => tester.pumpWidget(
      MaterialApp(
        home: Column(
          children: [
            for (final id in consumers)
              SizedBox(
                key: ValueKey(id),
                height: 100,
                child: PhotoPreview(model: inbox, capture: photo),
              ),
          ],
        ),
      ),
    );
    try {
      await show({1, 2});
      expect(requests, 1);
      await show({2});
      await tester.pump(const Duration(milliseconds: 600));
      expect(requests, 2);
      await show({});
      await tester.pump(const Duration(seconds: 5));
      expect(requests, 2);

      await show({2});
      await tester.pump();
      expect(requests, 3);
      expect(find.text('Preview pending'), findsOneWidget);
    } finally {
      await _exit(tester);
      inbox.dispose();
    }
  });

  testWidgets('a disposed preview releases a slot and rejects its late reply', (
    tester,
  ) async {
    final oldPhoto = Completer<PreviewData>();
    final pending = Completer<PreviewData>();
    final requests = <String>[];
    final api = _Api(
      previewResponse: (id) {
        requests.add(id);
        if (id == 'amber') {
          return requests.where((request) => request == id).length == 1
              ? oldPhoto.future
              : Future.value((state: 'pending', bytes: null));
        }
        return pending.future;
      },
    );
    api.photos.addAll([
      for (final id in ['three', 'four', 'five', 'six']) _photo(id, id),
    ]);
    final inbox = InboxModel(api);
    await inbox.choose({'id': 'studio'});
    Future<void> show(Set<String> hidden) => tester.pumpWidget(
      MaterialApp(
        home: Column(
          children: [
            for (final photo in inbox.items)
              if (!hidden.contains(captureId(photo)))
                SizedBox(
                  key: ValueKey(captureId(photo)),
                  height: 75,
                  child: PhotoPreview(model: inbox, capture: photo),
                ),
          ],
        ),
      ),
    );
    try {
      await show({});
      expect(requests, ['amber', 'silver', 'three', 'four']);
      await show({'six'});
      await show({'amber', 'six'});
      await tester.pump();
      expect(requests, ['amber', 'silver', 'three', 'four', 'five']);

      pending.complete((state: 'pending', bytes: null));
      await show({'six'});
      await tester.pump();
      expect(requests.where((request) => request == 'amber'), hasLength(2));
      oldPhoto.complete((state: 'ready', bytes: previewBytes));
      await tester.pump();
      expect(inbox.previews, isEmpty);
      expect(find.text('Preview pending'), findsNWidgets(5));
      expect(requests, isNot(contains('six')));
    } finally {
      if (!oldPhoto.isCompleted) {
        oldPhoto.complete((state: 'pending', bytes: null));
      }
      if (!pending.isCompleted) {
        pending.complete((state: 'pending', bytes: null));
      }
      await _exit(tester);
      inbox.dispose();
    }
  });

  for (final malformed in ['[]', '{"items": false}']) {
    testWidgets('a malformed wake response $malformed is terminal', (
      tester,
    ) async {
      var waking = false;
      var captureReads = 0;
      final api = CompanionApi(
        _origin,
        (_) async => 'synthetic',
        client: MockClient((request) async {
          if (request.url.path == '/management/access') {
            return http.Response('{"role":"Viewer"}', 200);
          }
          captureReads++;
          return http.Response(waking ? malformed : '{"items":[]}', 200);
        }),
      );
      final inbox = InboxModel(api);
      try {
        await inbox.choose({'id': 'studio'});
        inbox.foreground(false);
        waking = true;
        inbox.foreground(true);
        await tester.pump();
        await tester.pump(const Duration(seconds: 5));
        expect(captureReads, 2);
        expect(inbox.access, isNull);
      } finally {
        inbox.dispose();
      }
    });
  }

  for (final denied in [false, true]) {
    testWidgets(
      denied
          ? 'a rejected bearer on wake keeps the prior photograph hidden'
          : 'a transient bearer failure on wake recovers without a live hint',
      (tester) async {
        final session = _Session();
        final api = _Api();
        var accessReads = 0;
        try {
          await tester.pumpWidget(
            MainApp(
              auth: session,
              exporter: _Exporter(),
              apiFactory: (origin, bearer) => CompanionApi(
                origin,
                bearer,
                client: MockClient((request) async {
                  final path = request.url.path;
                  if (path.startsWith('/media/previews/')) {
                    return http.Response('', 404);
                  }
                  if (path == '/live/changes/negotiate') {
                    return http.Response('', 503);
                  }
                  if (path == '/management/access') accessReads++;
                  final body = await api.json(request.method, path);
                  return http.Response(jsonEncode(body), 200);
                }),
              ),
            ),
          );
          await tester.pumpAndSettle();
          expect(_namedPhoto('Amber.jpg'), findsOneWidget);

          _lifecycle(tester, _background);
          session.nextBearerFailure = denied
              ? oidc.requestRejected
              : oidc.unavailable;
          final readsBeforeWake = accessReads;
          _lifecycle(tester, _foreground);
          await tester.pump();
          expect(_namedPhoto('Amber.jpg'), findsNothing);
          expect(accessReads, readsBeforeWake);

          await tester.pump(const Duration(seconds: 5));
          await tester.pumpAndSettle();
          expect(
            _namedPhoto('Amber.jpg'),
            denied ? findsNothing : findsOneWidget,
          );
          expect(
            accessReads,
            denied ? readsBeforeWake : greaterThan(readsBeforeWake),
          );
        } finally {
          await _exit(tester);
          api.close();
        }
      },
    );
  }

  testWidgets('compact workspace header keeps filters and account accessible', (
    tester,
  ) async {
    tester.view.physicalSize = const Size(360, 800);
    tester.view.devicePixelRatio = 1;
    tester.platformDispatcher.textScaleFactorTestValue = 1.6;
    addTearDown(tester.view.resetPhysicalSize);
    addTearDown(tester.view.resetDevicePixelRatio);
    addTearDown(tester.platformDispatcher.clearTextScaleFactorTestValue);
    const name = 'December portrait session at the riverside studio';
    final api = _Api(curator: true);
    api.workspaces.single['name'] = name;
    await _launch(tester, api, _Exporter());
    expect(find.widgetWithText(AppBar, name), findsOneWidget);
    expect(find.text(name), findsOneWidget);
    expect(find.byTooltip('Live updates unavailable'), findsOneWidget);
    final filter = find.byTooltip('Filter photographs');
    expect(
      tester.getTopLeft(filter).dy,
      closeTo(tester.getBottomLeft(find.byType(AppBar)).dy, 2),
    );
    expect(find.text('Select'), findsOneWidget);
    await _tap(tester, find.byTooltip('Account and workspaces'));
    expect(find.text('Sign out'), findsOneWidget);
    await _exit(tester);
  });

  testWidgets('idle refresh keeps the grid image and tile position', (
    tester,
  ) async {
    var requests = 0;
    final api = _Api(
      previewResponse: (id) async {
        if (id == 'amber') requests++;
        return (state: 'ready', bytes: previewBytes);
      },
    );
    await _launch(tester, api, _Exporter());
    final photo = _preview('amber');
    await _decodeGridPreview(tester, photo, previewBytes);
    final tile = tester.getRect(photo);
    final pixels = _gridImage(tester, photo).image;
    expect(pixels, isNotNull);

    final page = api.pageGate = Completer<Json>();
    await tester.pump(const Duration(seconds: 40));
    final pendingRect = tester.getRect(photo);
    api.pageGate = null;
    page.complete({
      'items': api.photos.map(api._current).toList(),
      'nextCursor': null,
    });
    await tester.pump();
    await tester.pump();
    expect(requests, 1);
    expect(
      find.descendant(of: photo, matching: find.text('Loading preview')),
      findsNothing,
    );
    expect(_gridImage(tester, photo).image, same(pixels));
    expect(pendingRect, tile);
    expect(tester.getRect(photo), tile);
    await tester.pump(const Duration(seconds: 40));
    await tester.pumpAndSettle();
    expect(requests, 1);
    expect(_gridImage(tester, photo).image, same(pixels));
    expect(tester.getRect(photo), tile);
    await _exit(tester);
  });

  testWidgets(
    'a source replacement clears the old frame before decoding the new one',
    (tester) async {
      var next = Future<PreviewData>.value((
        state: 'ready',
        bytes: previewBytes,
      ));
      final api = _Api(
        previewResponse: (id) => id == 'amber'
            ? next
            : Future.value((state: 'ready', bytes: previewBytes)),
      );
      await _launch(tester, api, _Exporter());
      final photo = _preview('amber');
      await _decodeGridPreview(tester, photo, previewBytes);
      final pixels = _gridImage(tester, photo).image;
      expect(pixels, isNotNull);

      api.photos.first['previewAssetId'] = 'replacement';
      (api.photos.first['assets'] as List).clear();
      final corrupt = Uint8List.fromList([0, 1, 2]);
      next = Future.value((state: 'ready', bytes: corrupt));
      await tester.pump(const Duration(seconds: 40));
      await tester.pump();
      var failed = false;
      await _decodeGridPreview(
        tester,
        photo,
        corrupt,
        onError: (_, _) => failed = true,
      );
      expect(failed, isTrue);
      expect(
        find.descendant(of: photo, matching: find.byType(RawImage)),
        findsNothing,
      );

      final replacement = base64Decode(
        'UklGRh4AAABXRUJQVlA4TBEAAAAvD8ACAAfQkZKXo/+BiOh/AAA=',
      );
      api.photos.first['previewAssetId'] = 'third';
      next = Future.value((state: 'ready', bytes: replacement));
      await tester.pump(const Duration(seconds: 40));
      await tester.pump();
      expect(
        find.descendant(of: photo, matching: find.byType(RawImage)),
        findsNothing,
      );
      await _decodeGridPreview(tester, photo, replacement);
      expect(_gridImage(tester, photo).image, isNotNull);
      expect(_gridImage(tester, photo).image, isNot(same(pixels)));

      api.photos.first['retention'] = {'disposition': 'trash'};
      await tester.pump(const Duration(seconds: 40));
      await tester.pumpAndSettle();
      expect(
        find.descendant(of: photo, matching: find.byType(RawImage)),
        findsNothing,
      );
      expect(
        find.descendant(of: photo, matching: find.text('Preview unavailable')),
        findsOneWidget,
      );
      await _exit(tester);
    },
  );

  testWidgets(
    'a warm grid survives a generation outage until its source is withdrawn',
    (tester) async {
      var outage = false;
      var requests = 0;
      final api = _Api(
        previewHttp: (request) async {
          if (request.url.path.contains('/amber/')) requests++;
          if (outage) {
            return http.Response(
              '<svg/>',
              200,
              headers: {
                'content-type': 'image/svg+xml',
                'x-preview-state': 'retry',
              },
            );
          }
          return http.Response.bytes(
            previewBytes,
            200,
            headers: {'content-type': 'image/webp'},
          );
        },
      );
      api.photos.first['offlinePreviewSourceAssetId'] = 'amber-asset';
      await _launch(tester, api, _Exporter());
      final photo = _preview('amber');
      final image = find.descendant(of: photo, matching: find.byType(RawImage));
      for (
        var attempt = 0;
        attempt < 20 && image.evaluate().isEmpty;
        attempt++
      ) {
        await tester.runAsync(
          () => Future<void>.delayed(const Duration(milliseconds: 5)),
        );
        await tester.pump();
      }
      final frame = _gridImage(tester, photo).image;
      expect(frame, isNotNull);
      final revision = tester.widget<PhotoPreview>(photo).revision;
      expect(requests, 1);

      // A metadata refresh should leave authorized cached pixels alone.
      outage = true;
      await tester.pump(const Duration(seconds: 40));
      await tester.pumpAndSettle();
      expect(tester.widget<PhotoPreview>(photo).revision, revision);
      expect(requests, 1);
      expect(_gridImage(tester, photo).image, same(frame));

      outage = false;
      await tester.pump(const Duration(seconds: 40));
      await tester.pumpAndSettle();
      expect(requests, 1);
      expect(_gridImage(tester, photo).image, same(frame));

      api.photos.first['retention'] = {
        'disposition': 'active',
        'captureRevision': 8,
        'availableOriginals': [
          {'assetId': 'amber-asset', 'state': 'pendingRemoval'},
        ],
      };
      await tester.pump(const Duration(seconds: 40));
      await tester.pumpAndSettle();
      expect(image, findsNothing);
      expect(requests, 1);
      await _exit(tester);
    },
  );

  testWidgets('a new arrival keeps the decoded frame on a moved tile', (
    tester,
  ) async {
    var requests = 0;
    final api = _Api(
      previewResponse: (id) async {
        if (id == 'amber') requests++;
        return (state: 'ready', bytes: previewBytes);
      },
    );
    await _launch(tester, api, _Exporter());
    final photo = _preview('amber');
    await _decodeGridPreview(tester, photo, previewBytes);
    final frame = _gridImage(tester, photo).image;
    expect(frame, isNotNull);
    final originalSlot = tester.getRect(photo);

    api.photos.insert(0, _photo('blue', 'Blue.jpg'));
    await tester.pump(const Duration(seconds: 40));
    await tester.pump();
    expect(requests, 1);
    expect(tester.getRect(photo), isNot(originalSlot));
    expect(_gridImage(tester, photo).image, same(frame));

    await _exit(tester);
  });

  testWidgets('known source withdrawal clears preview before any replacement', (
    tester,
  ) async {
    final replacement = Completer<PreviewData>();
    var requests = 0;
    final api = _Api(
      previewResponse: (id) async => id != 'amber' || ++requests == 1
          ? (state: 'ready', bytes: previewBytes)
          : replacement.future,
    );
    await _launch(tester, api, _Exporter());
    final photo = _preview('amber');
    await _decodeGridPreview(tester, photo, previewBytes);
    expect(_gridImage(tester, photo).image, isNotNull);

    api.photos.first['retention'] = {
      'disposition': 'active',
      'captureRevision': 8,
      'availableOriginals': [
        {'assetId': 'amber-asset', 'state': 'pendingRemoval'},
      ],
    };
    await tester.pump(const Duration(seconds: 40));
    await tester.pump();
    expect(
      find.descendant(of: photo, matching: find.byType(RawImage)),
      findsNothing,
    );
    expect(
      find.descendant(of: photo, matching: find.text('Preview unavailable')),
      findsOneWidget,
    );
    expect(requests, 1);
    await _exit(tester);
  });

  testWidgets(
    'membership denial withdraws the warm grid during a preview outage',
    (tester) async {
      var status = 200;
      const reason = 'DEPENDENCY_UNAVAILABLE';
      final api = _Api(
        previewHttp: (_) async => status == 200
            ? http.Response.bytes(
                previewBytes,
                200,
                headers: {'content-type': 'image/webp'},
              )
            : http.Response(
                jsonEncode({'status': status, 'errorCode': reason}),
                status,
                headers: {'content-type': 'application/problem+json'},
              ),
      );
      await _launch(tester, api, _Exporter());
      final photo = _preview('amber');
      final image = find.descendant(of: photo, matching: find.byType(RawImage));
      // HTTP creates a separate byte buffer, so let its image stream decode first.
      for (
        var attempt = 0;
        attempt < 20 && image.evaluate().isEmpty;
        attempt++
      ) {
        await tester.runAsync(
          () => Future<void>.delayed(const Duration(milliseconds: 5)),
        );
        await tester.pump();
      }
      expect(_gridImage(tester, photo).image, isNotNull);

      status = 503;
      await tester.pump(const Duration(seconds: 40));
      await tester.pumpAndSettle();
      expect(image, findsOneWidget);

      api.workspaceAccess = false;
      await tester.pump(const Duration(seconds: 40));
      await tester.pumpAndSettle();
      expect(photo, findsNothing);
      expect(find.text('Workspace access is unavailable.'), findsOneWidget);
      await _exit(tester);
    },
  );

  for (final demoted in [true, false]) {
    testWidgets(
      'access revalidation discards an older page on ${demoted ? 'demotion' : 'Viewer policy change'}',
      (tester) async {
        final api = _Api(
          curator: demoted,
          includeUnreleased: !demoted,
          previewResponse: (_) async => (state: 'ready', bytes: previewBytes),
        );
        await _launch(tester, api, _Exporter());
        final photo = _preview('amber');
        await _decodeGridPreview(tester, photo, previewBytes);
        expect(_gridImage(tester, photo).image, isNotNull);
        final staleRows = api.photos.map(api._current).toList();

        final oldPage = api.pageGate = Completer<Json>();
        await tester.pump(const Duration(seconds: 40));
        expect(photo, findsOneWidget);
        if (demoted) {
          api.curator = false;
          api.membershipRevision++;
        } else {
          api.includeUnreleased = false;
          api.policyRevision++;
        }
        api.photos.removeAt(0);
        final newPage = api.pageGate = Completer<Json>();
        oldPage.complete({'items': staleRows, 'nextCursor': null});
        await tester.pump();
        await tester.pump();
        expect(photo, findsNothing);
        expect(_namedPhoto('Silver.raw'), findsNothing);

        newPage.complete({
          'items': api.photos.map(api._current).toList(),
          'nextCursor': null,
        });
        await tester.pumpAndSettle();
        expect(photo, findsNothing);
        expect(_namedPhoto('Silver.raw'), findsOneWidget);
        expect(find.widgetWithText(AppBar, 'Studio'), findsOneWidget);
        await _exit(tester);
      },
    );
  }

  testWidgets('Favorite detail exposes failed reconciliation and retry', (
    tester,
  ) async {
    final api = _Api(curator: true)..failFavoriteRefresh = true;
    await _launch(tester, api, _Exporter());
    await _tap(tester, _namedPhoto('Amber.jpg'));
    await _tap(tester, find.byTooltip('Mark Favorite'));
    expect(api.commands.single.$1, 'favorite');
    expect(find.textContaining('out of date'), findsOneWidget);
    expect(find.text('Favorite saved.'), findsNothing);
    api.failFavoriteRefresh = false;
    await _tap(tester, find.text('Refresh Favorite'));
    await tester.drag(find.byType(ListView), const Offset(0, 700));
    await tester.pumpAndSettle();
    expect(find.byTooltip('Remove Favorite'), findsOneWidget);
    expect(find.text('Refresh Favorite'), findsNothing);
    expect(find.textContaining('out of date'), findsNothing);
    await _exit(tester);
  });

  testWidgets('double tap during refresh gives feedback without navigating', (
    tester,
  ) async {
    final api = _Api(curator: true);
    await _launch(tester, api, _Exporter());
    final gate = api.pageGate = Completer<Json>();
    await tester.pump(const Duration(seconds: 40));
    final tile = _namedPhoto('Amber.jpg');
    await tester.tap(tile);
    await tester.pump(const Duration(milliseconds: 80));
    await tester.tap(tile);
    await tester.pump();
    expect(find.textContaining('Double-tap again'), findsOneWidget);
    expect(find.text('Photograph'), findsNothing);
    expect(api.commands, isEmpty);
    api.pageGate = null;
    gate.complete({
      'items': api.photos.map(api._current).toList(),
      'nextCursor': null,
    });
    await tester.pumpAndSettle();
    await tester.tap(tile);
    await tester.pump(const Duration(milliseconds: 80));
    await tester.tap(tile);
    await tester.pumpAndSettle();
    expect(api.commands.single.$1, 'favorite');
    await _exit(tester);
  });

  testWidgets('double tap toggles the heart without opening detail', (
    tester,
  ) async {
    final api = _Api(curator: true);
    await _launch(tester, api, _Exporter());
    expect(find.byIcon(Icons.favorite_border), findsNothing);
    expect(find.byTooltip('Mark Favorite'), findsNothing);
    final tile = _namedPhoto('Amber.jpg');
    await tester.tap(tile);
    await tester.pump(const Duration(milliseconds: 80));
    await tester.tap(tile);
    await tester.pumpAndSettle();
    expect(api.commands.single.$1, 'favorite');
    expect(api.commands.single.$2, {'expectedRevision': 7, 'isFavorite': true});
    expect(find.text('Photograph'), findsNothing);
    expect(find.byIcon(Icons.favorite), findsOneWidget);
    expect(find.byTooltip('Remove Favorite'), findsNothing);
    await tester.tap(tile);
    await tester.pump(const Duration(milliseconds: 80));
    await tester.tap(tile);
    await tester.pumpAndSettle();
    expect(api.commands.length, 2);
    expect(api.commands.last.$2, {'expectedRevision': 8, 'isFavorite': false});
    expect(find.byIcon(Icons.favorite), findsNothing);
    expect(find.text('Photograph'), findsNothing);
    expect(api.photos.first['isFavorite'], isFalse);
    await _exit(tester);
  });

  testWidgets('Viewer sees a favorite without being able to change it', (
    tester,
  ) async {
    final api = _Api();
    api.photos.first['isFavorite'] = true;
    api.photos.first['retention'] = null;
    await _launch(tester, api, _Exporter());
    expect(find.byTooltip('Mark Favorite'), findsNothing);
    expect(find.byTooltip('Remove Favorite'), findsNothing);
    expect(find.byIcon(Icons.favorite), findsOneWidget);
    await _tap(tester, _namedPhoto('Amber.jpg'));
    expect(find.text('Photograph'), findsOneWidget);
    expect(api.commands, isEmpty);
    await _exit(tester);
  });
  testWidgets(
    'Startup shows the logo until the saved session opens the workspace',
    (tester) async {
      final restore = Completer<bool>();
      final auth = _Session(signedIn: false)..restoreGate = restore;
      final api = _Api();
      final loading = find.bySemanticsLabel('Restoring sign-in…');
      final layers = find.descendant(
        of: loading,
        matching: find.byType(Transform),
      );
      double angle(Finder layer) {
        final matrix = tester.widget<Transform>(layer).transform;
        return math.atan2(matrix.entry(1, 0), matrix.entry(0, 0)) *
            180 /
            math.pi;
      }

      await tester.pumpWidget(
        MainApp(auth: auth, exporter: _Exporter(), apiFactory: (_, _) => api),
      );
      expect(find.byType(TextField), findsNothing);
      expect(_namedPhoto('Amber.jpg'), findsNothing);
      expect(loading, findsOneWidget);
      expect(find.byType(CircularProgressIndicator), findsNothing);
      expect(layers, findsNWidgets(2));
      // The shutter holds its 60-degree detent while the ribbons keep moving.
      await tester.pump(const Duration(milliseconds: 950));
      expect(angle(layers.first), closeTo(23.75, .001));
      expect(angle(layers.last), closeTo(60, .001));
      await tester.pump(const Duration(milliseconds: 150));
      expect(angle(layers.first), closeTo(27.5, .001));
      expect(angle(layers.last), closeTo(60, .001));
      await tester.pump(const Duration(milliseconds: 1200));
      expect(angle(layers.last), closeTo(120, .001));

      tester.platformDispatcher.accessibilityFeaturesTestValue =
          const FakeAccessibilityFeatures(disableAnimations: true);
      addTearDown(
        tester.platformDispatcher.clearAccessibilityFeaturesTestValue,
      );
      await tester.pumpAndSettle();
      expect(angle(layers.first), 0);
      expect(angle(layers.last), 0);
      expect(loading, findsOneWidget);

      restore.complete(true);
      await tester.pumpAndSettle();
      expect(_namedPhoto('Amber.jpg'), findsOneWidget);
      expect(find.byType(TextField), findsNothing);
      expect(loading, findsNothing);
      await _exit(tester);
    },
  );

  testWidgets('A restore failure shows the error and enables browser sign-in', (
    tester,
  ) async {
    final restore = Completer<bool>();
    final auth = _Session(signedIn: false)..restoreGate = restore;
    await tester.pumpWidget(MainApp(auth: auth, exporter: _Exporter()));
    expect(find.byType(TextField), findsNothing);

    const message = 'Your session expired. Please sign in again.';
    restore.completeError(const AuthFailure(message));
    await tester.pumpAndSettle();
    expect(find.text(message), findsOneWidget);
    expect(find.text('Instance URL'), findsOneWidget);
    final signIn = find.widgetWithText(FilledButton, 'Sign in with browser');
    expect(tester.widget<FilledButton>(signIn).onPressed, isNotNull);
  });

  testWidgets(
    'Without a saved session, signs in to the edited instance and can cancel',
    (tester) async {
      final restore = Completer<bool>();
      final auth = _Session(signedIn: false)..restoreGate = restore;
      await tester.pumpWidget(MainApp(auth: auth, exporter: _Exporter()));
      expect(find.byType(TextField), findsNothing);

      restore.complete(false);
      await tester.pumpAndSettle();
      expect(find.text('Instance URL'), findsOneWidget);
      expect(find.text('https://demo.shutterspool.com'), findsOneWidget);
      await tester.enterText(find.byType(TextField), 'https://photos.example');
      await _tap(tester, find.text('Sign in with browser'));
      expect(auth.requestedInstance, 'https://photos.example');
      expect(find.text('Waiting for browser…'), findsOneWidget);
      await _tap(tester, find.text('Cancel sign-in'));
      auth.attempt.complete();
      await tester.pumpAndSettle();
      expect(find.text('https://photos.example'), findsOneWidget);
      expect(find.text('Sign-in cancelled.'), findsOneWidget);
      expect(find.text('Sign in with browser'), findsOneWidget);
    },
  );

  testWidgets(
    'incomplete workspace discovery is retryable and confirmed empty membership opens the browser',
    (tester) async {
      final api = _Api()..incomplete = true;
      final exporter = _Exporter();
      await _launch(tester, api, exporter);
      expect(find.text('Retry workspace discovery'), findsOneWidget);
      expect(find.text('Studio'), findsNothing);
      expect(find.text('Open Join workspace in browser'), findsNothing);
      api
        ..incomplete = false
        ..workspaces = [];
      await _tap(tester, find.text('Retry workspace discovery'));
      await _tap(tester, find.text('Open Join workspace in browser'));
      expect(exporter.joined, _origin);
      await _exit(tester);
    },
  );

  testWidgets(
    'authorized Viewer selects Original JPEG and never sees curation or RAW-only actions',
    (tester) async {
      final api = _Api(allowExport: true);
      final exporter = _Exporter();
      await _launch(tester, api, exporter);
      expect(find.widgetWithText(AppBar, 'Studio'), findsOneWidget);
      expect(find.text('Select'), findsNothing);
      await _tap(tester, _namedPhoto('Amber.jpg'));
      expect(find.text('Curation'), findsNothing);
      await _tap(tester, find.text('Share JPEG'));
      expect(
        find.text('Includes any embedded camera or location metadata.'),
        findsOneWidget,
      );
      expect(find.text('Default JPEG'), findsOneWidget);
      expect(find.text('HQ JPEG'), findsOneWidget);
      await _tap(tester, find.text('Original JPEG'));
      expect(exporter.transfers, [('studio', 'amber', 'original-jpeg', true)]);
      expect(find.text('JPEG handed to the share sheet.'), findsOneWidget);
      await _tap(tester, find.byTooltip('Back'));
      await _tap(tester, _namedPhoto('Silver.raw'));
      expect(
        find.text(
          'JPEG export unavailable. This photograph has no primary JPEG.',
        ),
        findsOneWidget,
      );
      expect(find.text('Share JPEG'), findsNothing);
      await _exit(tester);
    },
  );

  testWidgets(
    'Viewer export disappears when current policy is disabled and can never submit from a stale choice',
    (tester) async {
      final api = _Api(allowExport: true);
      final exporter = _Exporter();
      await _launch(tester, api, exporter);
      await _tap(tester, _namedPhoto('Amber.jpg'));
      await _tap(tester, find.text('Download JPEG'));
      api.allowExport = false;
      await tester.pump(const Duration(seconds: 40));
      await tester.pumpAndSettle();
      expect(
        find.text('JPEG export is unavailable for this photograph.'),
        findsOneWidget,
      );
      expect(find.text('Original JPEG'), findsNothing);
      await _tap(tester, find.text('Cancel'));
      expect(find.text('Download JPEG'), findsNothing);
      expect(exporter.transfers, isEmpty);
      await _exit(tester);
    },
  );

  testWidgets(
    'foreground return withholds previously loaded photographs until authorization is refreshed',
    (tester) async {
      final api = _Api();
      await _launch(tester, api, _Exporter());
      expect(_namedPhoto('Amber.jpg'), findsOneWidget);
      _lifecycle(tester, _background);
      final gate = api.pageGate = Completer<Json>();
      _lifecycle(tester, _foreground);
      await tester.pump();
      expect(_namedPhoto('Amber.jpg'), findsNothing);
      expect(find.text('Checking workspace access…'), findsOneWidget);
      gate.complete({'items': [], 'nextCursor': null});
      await tester.pumpAndSettle();
      expect(_namedPhoto('Amber.jpg'), findsNothing);
      expect(find.text('No photographs yet.'), findsOneWidget);
      await _exit(tester);
    },
  );

  testWidgets(
    'a pending export survives a picker pause but cannot reuse restored workspace access',
    (tester) async {
      final api = _Api(allowExport: true);
      final exporter = _Exporter()..handoffGate = Completer<void>();
      await _launch(tester, api, exporter);
      await _tap(tester, _namedPhoto('Amber.jpg'));
      await _tap(tester, find.text('Download JPEG'));
      await _tap(tester, find.text('Default JPEG'));
      expect(exporter.transfers, [('studio', 'amber', 'default-jpeg', false)]);
      final current = exporter.pendingScope!;

      _lifecycle(tester, _background);
      expect(current(), isTrue);
      _lifecycle(tester, _foreground);
      await tester.pumpAndSettle();
      expect(current(), isTrue);

      api.workspaceAccess = false;
      await tester.pump(const Duration(seconds: 40));
      await tester.pumpAndSettle();
      expect(current(), isFalse);

      api.workspaceAccess = true;
      await tester.pump(const Duration(seconds: 40));
      await tester.pumpAndSettle();
      await _tap(tester, find.byTooltip('Back'));
      await _tap(tester, _namedPhoto('Amber.jpg'));
      expect(find.text('Download JPEG'), findsOneWidget);
      expect(current(), isFalse);
      exporter.handoffGate!.complete();
      await tester.pumpAndSettle();
      await _exit(tester);
    },
  );

  testWidgets(
    'curator reviews a stale rating and tag before retrying and confirming release',
    (tester) async {
      final api = _Api(curator: true)..conflictOnce = true;
      await _launch(tester, api, _Exporter());
      await _tap(tester, _namedPhoto('Amber.jpg'));
      final tag = find.byType(TextField);
      await tester.ensureVisible(tag);
      await tester.enterText(tag, 'Pending tag');
      await tester.pumpAndSettle();
      expect(
        tester
            .widget<FilledButton>(
              find.widgetWithText(FilledButton, 'Release now'),
            )
            .onPressed,
        isNull,
      );
      await _tap(tester, find.text('Add tag'));
      await _tap(tester, find.byTooltip('Rate 3 stars'));
      expect(
        tester
            .widget<FilledButton>(
              find.widgetWithText(FilledButton, 'Release now'),
            )
            .onPressed,
        isNull,
      );
      await _tap(tester, find.text('Save edits'));
      expect(
        find.text('Current: Picked · 1 star · Server tag'),
        findsOneWidget,
      );
      expect(
        find.text('Pending: Picked · 3 stars · Pending tag'),
        findsOneWidget,
      );
      await _tap(tester, find.text('Retry pending edits'));
      expect(api.commands.map((command) => command.$1), [
        'curation',
        'curation',
      ]);
      final retry = (api.commands.last.$2['items'] as List).single as Json;
      expect(
        [retry['expectedRevision'], retry['rating'], retry['tags']],
        [
          2,
          3,
          ['Pending tag'],
        ],
      );
      await _tap(tester, find.text('Release now'));
      expect(api.commands.length, 2);
      expect(
        find.text(
          'This records the release for routing. Destination delivery is tracked separately.',
        ),
        findsOneWidget,
      );
      await _tap(tester, find.text('Confirm release'));
      expect(api.commands.last.$1, 'release');
      expect(
        find.text('No destination delivery confirmed yet.'),
        findsOneWidget,
      );
      await _exit(tester);
    },
  );

  testWidgets(
    'typed tag survives Back and authorized refresh, then clears on discard and access loss',
    (tester) async {
      final api = _Api(curator: true);
      await _launch(tester, api, _Exporter());
      await _tap(tester, _namedPhoto('Amber.jpg'));
      final input = find.byType(TextField);
      await tester.ensureVisible(input);
      await tester.enterText(input, 'Unfinished tag');
      await tester.pumpAndSettle();
      await _tap(tester, find.byTooltip('Back'));
      await _tap(tester, _namedPhoto('Amber.jpg'));
      expect(
        tester.widget<TextField>(input).controller!.text,
        'Unfinished tag',
      );

      _lifecycle(tester, _background);
      final gate = api.pageGate = Completer<Json>();
      _lifecycle(tester, _foreground);
      await tester.pump();
      expect(input, findsNothing);
      api.pageGate = null;
      gate.complete({'items': api.photos, 'nextCursor': null});
      await tester.pumpAndSettle();
      expect(
        tester.widget<TextField>(input).controller!.text,
        'Unfinished tag',
      );
      await _tap(tester, find.text('Discard pending edits'));
      await _tap(tester, find.text('Discard edits'));
      expect(tester.widget<TextField>(input).controller!.text, isEmpty);

      await tester.ensureVisible(input);
      await tester.enterText(input, 'Discard on revoke');
      api.workspaceAccess = false;
      await tester.pump(const Duration(seconds: 40));
      await tester.pumpAndSettle();
      expect(input, findsNothing);
      api.workspaceAccess = true;
      await tester.pump(const Duration(seconds: 40));
      await tester.pumpAndSettle();
      await _tap(tester, find.byTooltip('Back'));
      await _tap(tester, _namedPhoto('Amber.jpg'));
      expect(tester.widget<TextField>(input).controller!.text, isEmpty);
      await _exit(tester);
    },
  );

  testWidgets(
    'workflow conflict presents the authoritative state before restoring release policy',
    (tester) async {
      final api = _Api(curator: true)..conflictOnce = true;
      (api.photos.first['curation'] as Json)['held'] = true;
      await _launch(tester, api, _Exporter());
      await _tap(tester, _namedPhoto('Amber.jpg'));
      await _tap(tester, find.text('Restore release policy'));
      expect(find.text('Current workflow: Held'), findsOneWidget);
      expect(find.text('Retry restore'), findsOneWidget);
      expect(api.commands.single.$1, 'restore');
      await _exit(tester);
    },
  );

  testWidgets(
    'paired detail keeps the full name and labels both source files',
    (tester) async {
      const fullName =
          'Extraordinarily long photograph filename at the riverside.jpg';
      final api = _Api();
      api.photos[0] = _photo('amber', fullName)
        ..['assets'] = [
          {
            'id': 'amber-asset',
            'displayName': 'Riverside JPEG.jpg',
            'variant': 'JPEG',
            'isPrimary': true,
          },
          {
            'id': 'amber-raw',
            'displayName': 'Riverside Original.NEF',
            'variant': 'RAW',
            'isPrimary': true,
          },
        ];
      await _launch(tester, api, _Exporter());
      await _tap(tester, _namedPhoto(fullName));
      expect(tester.widget<Text>(find.text(fullName)).maxLines, isNull);
      expect(find.text('Riverside JPEG.jpg'), findsOneWidget);
      expect(find.text('Riverside Original.NEF'), findsOneWidget);
      expect(find.text('JPEG'), findsOneWidget);
      expect(find.text('RAW'), findsOneWidget);
      await _exit(tester);
    },
  );

  testWidgets(
    'bulk edits preserve existing tags and write only the selected photographs before hold',
    (tester) async {
      final api = _Api(curator: true);
      (api.photos.first['curation'] as Json)
        ..['tags'] = ['Keep']
        ..['rating'] = 2;
      (api.photos[1]['curation'] as Json)['rating'] = 4;
      api.photos.add(_photo('blue', 'Blue.jpg'));
      await _launch(tester, api, _Exporter());
      await _tap(tester, find.text('Select'));
      await _tap(tester, _namedPhoto('Amber.jpg'));
      await _tap(tester, _namedPhoto('Silver.raw'));
      await _tap(tester, find.text('Curate selected (2)'));
      await _tap(tester, find.text('Mark Favorite'));
      expect(api.photos.map(captureIsFavorite), [true, true, false]);
      await _tap(tester, find.text('Remove Favorite'));
      expect(api.photos.map(captureIsFavorite), [false, false, false]);
      api.commands.clear();
      expect(find.text('Mixed ratings'), findsOneWidget);
      await _tap(tester, find.byTooltip('Rate 4 stars'));
      expect(find.text('Picked · 4 stars'), findsOneWidget);
      final selectedStar = find.byWidgetPredicate(
        (widget) => widget is IconButton && widget.tooltip == 'Rate 4 stars',
      );
      expect(tester.widget<IconButton>(selectedStar).isSelected, isTrue);
      final tag = find.byType(TextField);
      await tester.ensureVisible(tag);
      await tester.enterText(tag, 'Bulk');
      await _tap(tester, find.text('Add tag'));
      await _tap(tester, find.text('Save edits'));
      final items = (api.commands.single.$2['items'] as List).cast<Json>();
      expect(items.map((item) => [item['id'], item['rating'], item['tags']]), [
        [
          'amber',
          4,
          ['Keep', 'Bulk'],
        ],
        [
          'silver',
          4,
          ['Bulk'],
        ],
      ]);
      await _tap(tester, find.text('Hold'));
      expect(api.commands.last.$1, 'hold');
      final held = (api.commands.last.$2['items'] as List).cast<Json>();
      expect(held.map((item) => [item['id'], item['expectedRevision']]), [
        ['amber', 2],
        ['silver', 2],
      ]);
      expect(find.text('Hold'), findsNothing);
      expect(find.text('Restore release policy'), findsOneWidget);
      await _exit(tester);
    },
  );
}
