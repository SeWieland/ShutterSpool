import 'dart:async';
import 'dart:typed_data';

import 'package:flutter_test/flutter_test.dart';
import 'package:shutterspool_mobile/data/api.dart';
import 'package:shutterspool_mobile/data/offline_store.dart';
import 'package:shutterspool_mobile/inbox/inbox_model.dart';

import 'inbox_test.dart' show FakeApi, capture, curator, inboxPage;

const identity = (
  origin: 'https://photos.example',
  issuer: 'issuer',
  subject: 'test',
);
const workspace = {'id': 'a', 'name': 'Studio'};
Json photo(String id, String? source) => {
  ...capture(id, 1),
  'displayName': id,
  'offlinePreviewSourceAssetId': source,
};

class _Store extends OfflineStore {
  final entries = <String, Json>{};
  final pixels = <String, Map<String, Uint8List>>{};
  final unchecked = <String>{};
  final outstanding = <String>{};
  String? selection;
  String? visibility;
  bool required = false;
  DateTime? checked;
  bool unlocked = false;
  bool failBudgetRead = false;
  bool failBudgetWrite = false;
  bool failConfirm = false;
  int prompts = 0;
  int reads = 0;
  int admissions = 0;
  int touches = 0;
  Completer<bool>? prompt;
  Completer<Uint8List?>? reading;

  @override
  Future<String?> selected(OfflineIdentity identity) async => selection;
  @override
  Future<int> budget() async =>
      failBudgetRead ? throw Exception('read failed') : 250;
  @override
  Future<void> setBudget(int mib) async {
    if (failBudgetWrite) throw Exception('write failed');
  }

  @override
  Future<void> forgetSelection(OfflineIdentity identity) async =>
      selection = null;
  @override
  Future<void> retainWorkspaces(
    OfflineIdentity identity,
    List<String> ids,
  ) async {}
  @override
  Future<bool> confirm(
    OfflineScope scope,
    Json workspace, {
    required bool? requireUnlock,
    required bool checkPhotos,
    required String visibility,
    required DateTime checkedAt,
  }) async {
    if (failConfirm) throw Exception('confirm failed');
    if (requireUnlock == null && checked == null) return false;
    if (this.visibility != visibility) {
      unchecked.addAll(entries.keys);
      outstanding.addAll(entries.keys);
    } else if (checkPhotos) {
      outstanding.addAll(entries.keys);
    }
    this.visibility = visibility;
    selection = scope.workspace;
    required = requireUnlock ?? required;
    checked = checkedAt;
    return outstanding.isNotEmpty;
  }

  @override
  Future<OfflinePolicy?> policy(OfflineScope scope) async => checked == null
      ? null
      : OfflinePolicy(
          workspace: {'id': scope.workspace},
          requireUnlock: required,
          checkedAt: checked!,
          checksPending: outstanding.isNotEmpty,
        );
  @override
  Future<Json?> workspaceInfo(OfflineScope scope) async => workspace;
  @override
  Future<List<String>> pendingChecks(OfflineScope scope) async =>
      outstanding.take(100).toList();
  @override
  Future<void> apply(OfflineScope scope, Map<String, String?> sources) async {
    for (final entry in sources.entries) {
      unchecked.remove(entry.key);
      outstanding.remove(entry.key);
      if (entries[entry.key]?['offlinePreviewSourceAssetId'] != entry.value) {
        entries.remove(entry.key);
        pixels.remove(entry.key);
      }
    }
  }

  @override
  Future<List<Json>> photos(OfflineScope scope) async =>
      entries.values.where((row) => !unchecked.contains(row['id'])).toList();
  @override
  Future<bool> unlock() async {
    prompts++;
    return prompt?.future ?? Future.value(unlocked);
  }

  @override
  Future<void> admit(
    OfflineScope scope,
    Json capture,
    String source,
    String rendition,
    Uint8List bytes,
  ) async {
    admissions++;
    entries[capture['id'] as String] = capture;
    (pixels[capture['id'] as String] ??= {})[rendition] = bytes;
  }

  @override
  Future<void> touch(OfflineScope scope, String id, String source) async {
    touches++;
  }

  @override
  Future<Uint8List?> read(
    OfflineScope scope,
    String id, {
    required String source,
    required bool best,
    String minimumRendition = 'grid',
  }) async {
    reads++;
    if (reading case final pending?) return pending.future;
    if (entries[id]?['offlinePreviewSourceAssetId'] != source ||
        unchecked.contains(id)) {
      return null;
    }
    const renditions = ['grid', 'detail', 'inspection'];
    final candidates = renditions.skip(renditions.indexOf(minimumRendition));
    for (final rendition in best ? candidates.toList().reversed : candidates) {
      if (pixels[id]?[rendition] case final bytes?) return bytes;
    }
    return null;
  }

  @override
  Future<void> clear() async {
    entries.clear();
    pixels.clear();
    unchecked.clear();
    outstanding.clear();
  }

  @override
  Future<void> removeWorkspace(OfflineScope scope) async {
    await clear();
    selection = null;
    checked = null;
  }
}

class _InspectionApi extends FakeApi {
  @override
  Future<PreviewData> inspectionPreview(
    String id,
    String workspace, {
    String? sourceAssetId,
    Future<void>? abortTrigger,
  }) async => (state: 'missing', bytes: null);
}

void main() {
  test(
    'connected previews survive generation outage and app restart',
    () async {
      final store = _Store();
      var outage = false;
      var requests = 0;
      final api = FakeApi()
        ..respond = (_, path, _, _, _) async {
          return path.endsWith('/access')
              ? {
                  ...curator,
                  'viewerPolicy': {
                    'requireDeviceUnlockForOfflineBrowsing': true,
                  },
                }
              : inboxPage([photo('warm', 'j1'), photo('cold', 'j2')]);
        }
        ..photo = (_, _, _) async {
          requests++;
          return outage
              ? (state: 'unavailable', bytes: null)
              : (state: 'ready', bytes: Uint8List.fromList([7]));
        };
      final first = InboxModel(api, identity: identity, offlineStore: store);
      await first.choose(workspace);
      final frame = await first.preview('warm');
      await first.admitDisplayed('warm', frame.bytes!, sourceAssetId: 'j1');
      first.dispose();

      outage = true;
      final model = InboxModel(api, identity: identity, offlineStore: store);
      addTearDown(model.dispose);
      await model.choose(workspace);
      final warm = await model.preview('warm');
      expect(warm.bytes, [7]);
      expect(requests, 1);
      await model.admitDisplayed('warm', warm.bytes!, sourceAssetId: 'j1');
      expect(store.admissions, 1);
      expect(store.touches, 1);
      expect(store.prompts, 0);
      expect((await model.preview('cold')).state, 'unavailable');
      expect(requests, 2);
      expect(model.offline, isFalse);

      outage = false;
      await model.refresh();
      expect((await model.preview('cold')).bytes, [7]);
      expect(requests, 3);
      expect((await model.preview('warm')).bytes, [7]);
      expect(requests, 3);
    },
  );

  test('saved grid renders while detail is fetched and survives a generation failure', () async {
    final store = _Store();
    final detailResponse = Completer<PreviewData>();
    var detailRequests = 0;
    final api = FakeApi()
      ..respond = (_, path, _, _, _) async {
        return path.endsWith('/access')
            ? {
                ...curator,
                'viewerPolicy': {
                  'requireDeviceUnlockForOfflineBrowsing': false,
                },
              }
            : path.endsWith('/one')
            ? photo('one', 'j1')
            : inboxPage([photo('one', 'j1')]);
      }
      ..photo = (_, _, detail) async {
        if (detail) {
          detailRequests++;
          return detailResponse.future;
        }
        return (state: 'ready', bytes: Uint8List.fromList([1]));
      };
    final model = InboxModel(api, offlineStore: store, identity: identity);
    addTearDown(model.dispose);
    await model.choose(workspace);
    final grid = await model.preview('one');
    await model.admitDisplayed('one', grid.bytes!, sourceAssetId: 'j1');
    await model.open('one');
    final local = Completer<Uint8List>();
    final loading = model.preview(
      'one',
      detail: true,
      onLocalFallback: local.complete,
    );
    expect(await local.future, [1]);
    expect(detailRequests, 1);
    detailResponse.complete((state: 'unavailable', bytes: null));
    final fallback = await loading;
    expect(fallback.bytes, [1]);
    await model.admitDisplayed(
      'one',
      fallback.bytes!,
      detail: true,
      sourceAssetId: 'j1',
    );
    expect(store.pixels['one']!.keys, ['grid']);
    expect(store.touches, 1);
    expect(model.offline, isFalse);
    api.photo = (_, _, _) async =>
        (state: 'ready', bytes: Uint8List.fromList([9]));
    await model.refresh();
    final improved = await model.preview('one', detail: true);
    expect(improved.bytes, [9]);
    await model.admitDisplayed(
      'one',
      improved.bytes!,
      detail: true,
      sourceAssetId: 'j1',
    );
    expect(store.pixels['one']!.keys, ['grid', 'detail']);
  });

  test('withdrawn source and late local reads cannot display stale pixels', () async {
    final store = _Store();
    var source = 'old';
    final api = FakeApi()
      ..respond = (_, path, _, _, _) async {
        return path.endsWith('/access')
            ? {
                ...curator,
                'viewerPolicy': {
                  'requireDeviceUnlockForOfflineBrowsing': false,
                },
              }
            : inboxPage([photo('one', source)]);
      }
      ..photo = (_, _, _) async =>
          (state: 'ready', bytes: Uint8List.fromList([1]));
    final model = InboxModel(api, offlineStore: store, identity: identity);
    addTearDown(model.dispose);
    await model.choose(workspace);
    final frame = await model.preview('one');
    await model.admitDisplayed('one', frame.bytes!, sourceAssetId: 'old');
    await model.refresh();
    // Simulate eviction from the in-memory cache to exercise the stored frame.
    model.previews.clear();
    store.reading = Completer<Uint8List?>();
    final pending = model.preview('one');
    source = 'new';
    await model.refresh();
    store.reading!.complete(Uint8List.fromList([1]));
    store.reading = null;
    expect((await pending).state, 'discarded');
    expect(store.pixels, isEmpty);
    api.photo = (_, _, _) async => (state: 'unavailable', bytes: null);
    expect((await model.preview('one')).bytes, isNull);
  });

  test(
    'a preview transport failure leaves the authorized page usable',
    () async {
      final store = _Store();
      final api = FakeApi()
        ..respond = (_, path, _, _, _) async {
          return path.endsWith('/access')
              ? {
                  ...curator,
                  'viewerPolicy': {
                    'requireDeviceUnlockForOfflineBrowsing': false,
                  },
                }
              : inboxPage([photo('warm', 'j1'), photo('cold', 'j2')]);
        }
        ..photo = (id, _, _) async {
          if (id == 'cold') throw const ApiFailure(503);
          return (state: 'ready', bytes: Uint8List.fromList([7]));
        };
      final model = InboxModel(api, identity: identity, offlineStore: store);
      addTearDown(model.dispose);
      await model.choose(workspace);
      final warm = await model.preview('warm');
      await model.admitDisplayed('warm', warm.bytes!, sourceAssetId: 'j1');
      await model.refresh();
      expect((await model.preview('cold')).state, 'retryable');
      expect(model.items.map((row) => row['id']), ['warm', 'cold']);
      expect(model.offline, isFalse);
      expect((await model.preview('warm')).bytes, [7]);
      api.photo = (_, _, _) async =>
          (state: 'ready', bytes: Uint8List.fromList([9]));
      await model.refresh();
      expect((await model.preview('cold')).bytes, [9]);
    },
  );

  test(
    'a detail membership denial withdraws the authorized grid fallback',
    () async {
      final store = _Store();
      final denied = Completer<PreviewData>();
      final api = FakeApi()
        ..respond = (_, path, _, _, _) async {
          return path.endsWith('/access')
              ? {
                  ...curator,
                  'viewerPolicy': {
                    'requireDeviceUnlockForOfflineBrowsing': false,
                  },
                }
              : path.endsWith('/one')
              ? photo('one', 'j1')
              : inboxPage([photo('one', 'j1')]);
        }
        ..photo = (_, _, detail) async => detail
            ? denied.future
            : (state: 'ready', bytes: Uint8List.fromList([1]));
      final model = InboxModel(api, identity: identity, offlineStore: store);
      addTearDown(model.dispose);
      await model.choose(workspace);
      final grid = await model.preview('one');
      await model.admitDisplayed('one', grid.bytes!, sourceAssetId: 'j1');
      await model.open('one');
      final local = Completer<Uint8List>();
      final loading = model.preview(
        'one',
        detail: true,
        onLocalFallback: local.complete,
      );
      expect(await local.future, [1]);
      denied.completeError(const ApiFailure(403));
      expect((await loading).state, 'discarded');
      expect(model.canBrowse, isFalse);
      expect(model.items, isEmpty);
      expect(store.pixels, isEmpty);
    },
  );

  test('a bound preview 404 rejects local pixels but keeps authorized metadata and controls', () async {
    final store = _Store();
    var missing = false;
    var requests = 0;
    final api = FakeApi()
      ..respond = (_, path, _, _, _) async {
        return path.endsWith('/access')
            ? {
                ...curator,
                'viewerPolicy': {
                  'requireDeviceUnlockForOfflineBrowsing': false,
                },
              }
            : path.endsWith('/one')
            ? photo('one', 'j1')
            : inboxPage([photo('one', 'j1')]);
      }
      ..photo = (_, _, _) async {
        requests++;
        return missing
            ? (state: 'missing', bytes: null)
            : (state: 'ready', bytes: Uint8List.fromList([7]));
      };
    final model = InboxModel(api, identity: identity, offlineStore: store);
    addTearDown(model.dispose);
    await model.choose(workspace);
    final frame = await model.preview('one');
    await model.admitDisplayed('one', frame.bytes!, sourceAssetId: 'j1');
    await model.open('one');
    missing = true;
    expect((await model.preview('one', detail: true)).bytes, isNull);
    await Future<void>.delayed(Duration.zero);
    expect(model.items.single['id'], 'one');
    expect(model.detail?['id'], 'one');
    expect(model.canCurate, isTrue);
    expect(store.pixels, isEmpty);

    // Repeated same-source 404s cannot perpetually refresh the gallery.
    final revision = model.previewRevision;
    expect((await model.preview('one')).bytes, isNull);
    await Future<void>.delayed(Duration.zero);
    expect(model.previewRevision, revision);
    final failedRequests = requests;
    expect((await model.preview('one')).bytes, isNull);
    expect(requests, failedRequests);
    expect(model.captureFor('one'), isNotNull);

    missing = false;
    await model.refresh();
    expect((await model.preview('one')).bytes, [7]);
    expect(requests, failedRequests + 1);
  });

  test('inspection 404 withdraws saved pixels before a failed metadata follow-up enters offline browsing', () async {
    final store = _Store();
    var followUpDown = false;
    final api = _InspectionApi()
      ..respond = (_, path, _, _, _) async {
        if (path.endsWith('/access')) {
          return {
            ...curator,
            'viewerPolicy': {'requireDeviceUnlockForOfflineBrowsing': false},
          };
        }
        if (path.endsWith('/one')) {
          if (followUpDown) {
            expect(store.pixels.containsKey('one'), isFalse);
            throw const ApiFailure(503);
          }
          return photo('one', 'j1');
        }
        return inboxPage([photo('one', 'j1'), photo('keep', 'j2')]);
      }
      ..photo = (_, _, _) async =>
          (state: 'ready', bytes: Uint8List.fromList([7]));
    final model = InboxModel(api, identity: identity, offlineStore: store);
    addTearDown(model.dispose);
    await model.choose(workspace);
    for (final (id, source) in [('one', 'j1'), ('keep', 'j2')]) {
      final frame = await model.preview(id);
      await model.admitDisplayed(id, frame.bytes!, sourceAssetId: source);
    }
    await model.open('one');
    final detail = await model.preview('one', detail: true);
    await model.admitDisplayed(
      'one',
      detail.bytes!,
      detail: true,
      sourceAssetId: 'j1',
    );
    followUpDown = true;
    final reads = api.calls.length;
    expect((await model.inspectionPreview('one')).state, 'discarded');
    await Future<void>.delayed(Duration.zero);
    expect(api.calls.skip(reads), ['/management/captures/one']);
    expect(model.offline, isTrue);
    expect(model.items.map((row) => row['id']), ['keep']);
    expect(model.openId, isNull);
    expect((await model.preview('one')).bytes, isNull);
    expect((await model.preview('keep')).bytes, [7]);
    expect(store.pixels.keys, ['keep']);
  });

  test('a terminal page error on reconnect releases the checking cover and leaves private content hidden', () async {
    final store = _Store()
      ..selection = 'a'
      ..checked = DateTime.utc(2020)
      ..entries['one'] = photo('one', 'j1');
    final api = FakeApi()
      ..respond = (_, path, _, _, _) async {
        if (path.endsWith('/access')) {
          return {
            ...curator,
            'viewerPolicy': {'requireDeviceUnlockForOfflineBrowsing': true},
          };
        }
        throw const ApiFailure(400);
      };
    final model = InboxModel(api, identity: identity, offlineStore: store);
    addTearDown(model.dispose);
    await model.discover(initiallyOffline: true);
    expect(model.canBrowse, isTrue);
    await model.refresh();
    expect(model.offlineLocked, isFalse);
    expect(model.canBrowse, isFalse);
    expect(model.items, isEmpty);
    expect(model.message, isNotNull);
  });
  test('a failed local read leaves later access decisions effective, and failed policy confirmation prevents admission', () async {
    final store = _Store()..failBudgetRead = true;
    var required = false;
    final api = FakeApi()
      ..respond = (_, path, _, _, _) async {
        if (path == '/workspaces') {
          return {
            'items': [workspace],
            'incomplete': false,
          };
        }
        if (path.endsWith('/access')) {
          return {
            ...curator,
            'viewerPolicy': {'requireDeviceUnlockForOfflineBrowsing': required},
          };
        }
        return inboxPage([photo('one', 'j1')]);
      }
      ..photo = (_, _, _) async =>
          (state: 'ready', bytes: Uint8List.fromList([1]));
    final model = InboxModel(api, identity: identity, offlineStore: store);
    addTearDown(model.dispose);
    await model.discover();
    expect(store.selection, 'a');
    store.failConfirm = true;
    await model.refresh();
    final frame = await model.preview('one');
    await model.admitDisplayed('one', frame.bytes!, sourceAssetId: 'j1');
    expect(store.entries, isEmpty);
    store.failConfirm = false;
    required = true;
    await model.refresh();
    expect(store.required, isTrue);
    await model.workspaceDenied('other');
    expect(store.selection, 'a');
    await model.workspaceDenied('a');
    expect(store.selection, isNull);
  });

  test(
    'a cap write failure restores the already unlocked view and allows retry',
    () async {
      final store = _Store()
        ..selection = 'a'
        ..checked = DateTime.utc(2020)
        ..failBudgetWrite = true
        ..entries['one'] = photo('one', 'j1');
      final model = InboxModel(
        FakeApi(),
        identity: identity,
        offlineStore: store,
      );
      addTearDown(model.dispose);
      await model.discover(initiallyOffline: true);
      await expectLater(model.setOfflineLimitMiB(100), throwsException);
      expect(model.items.map((row) => row['id']), ['one']);
      expect(model.offlineLocked, isFalse);
      expect(model.needsDeviceUnlock, isFalse);
      store.failBudgetWrite = false;
      await model.setOfflineLimitMiB(100);
      expect(model.offlineLimitMiB, 100);
      expect(store.prompts, 0);
    },
  );

  test('an ambiguous save and unfinished tags stay hidden offline and return after same-scope authorization', () async {
    var down = false;
    final store = _Store();
    final api = FakeApi()
      ..respond = (method, path, _, _, _) async {
        if (method == 'POST') down = true;
        if (down) throw const ApiFailure(0);
        if (path.endsWith('/access')) {
          return {
            ...curator,
            'viewerPolicy': {'requireDeviceUnlockForOfflineBrowsing': false},
          };
        }
        return inboxPage([photo('one', 'j1')]);
      };
    final model = InboxModel(api, identity: identity, offlineStore: store);
    addTearDown(model.dispose);
    await model.choose(workspace);
    model.edit(model.items.single, rating: 4);
    model.setUnfinishedTag(['one'], 'unfinished');
    await model.save(model.items);
    expect(model.offline, isTrue);
    expect(model.drafts, isEmpty);
    expect(model.outcomes, isEmpty);
    expect(model.unfinishedTag(['one']), isEmpty);
    down = false;
    await model.refresh();
    expect(model.drafts['one']?['rating'], 4);
    expect(model.outcomes, contains('one'));
    expect(model.unfinishedTag(['one']), 'unfinished');
    expect(
      api.calls.where((path) => path.endsWith('/batch/curation')),
      hasLength(1),
    );
    await model.workspaceDenied('a');
    expect(model.drafts, isEmpty);
    expect(model.unfinishedTag(['one']), isEmpty);
  });

  test('the live page is usable during a sweep and reconnect resumes at outstanding IDs', () async {
    final store = _Store()
      ..selection = 'a'
      ..checked = DateTime.utc(2020);
    for (var i = 0; i < 201; i++) {
      store.entries['p$i'] = photo('p$i', 'j$i');
    }
    final first = Completer<Json>();
    var networkDown = false;
    final batches = <List<String>>[];
    final api = FakeApi()
      ..respond = (_, path, _, _, body) async {
        if (networkDown) throw const ApiFailure(0);
        if (path.endsWith('/access')) {
          return {
            ...curator,
            'viewerPolicy': {'requireDeviceUnlockForOfflineBrowsing': false},
          };
        }
        if (path.endsWith('/offline-preview-access')) {
          final ids = (body!['captureIds'] as List).cast<String>();
          batches.add(ids);
          if (batches.length == 1) return first.future;
          if (batches.length == 2) throw const ApiFailure(429);
          return {
            'items': [
              for (final id in ids)
                {
                  'captureId': id,
                  'sourceAssetId':
                      store.entries[id]?['offlinePreviewSourceAssetId'],
                },
            ],
          };
        }
        return inboxPage([photo('visible', 'new')]);
      };
    final model = InboxModel(api, identity: identity, offlineStore: store);
    addTearDown(model.dispose);
    await model.discover(initiallyOffline: true);
    await model.refresh();
    await Future<void>.delayed(Duration.zero);
    expect(model.items.single['id'], 'visible');
    expect(model.canCurate, isTrue);
    expect(model.busy, isFalse);
    expect(model.photoChecksIncomplete, isTrue);
    expect(batches.single, hasLength(100));
    first.complete({
      'items': [
        for (final id in batches.first)
          {
            'captureId': id,
            'sourceAssetId': store.entries[id]?['offlinePreviewSourceAssetId'],
          },
      ],
    });
    await Future<void>.delayed(Duration.zero);
    expect(model.offline, isFalse);
    expect(model.items.single['id'], 'visible');
    expect(store.outstanding, hasLength(101));
    networkDown = true;
    await model.refresh();
    expect(model.offline, isTrue);
    final oldOutstanding = store.outstanding.toList();
    networkDown = false;
    await model.refresh();
    await Future<void>.delayed(Duration.zero);
    expect(batches.skip(2).expand((ids) => ids), [
      ...oldOutstanding,
      ...batches.first,
    ]);
    expect(model.photoChecksIncomplete, isFalse);
    expect(store.outstanding, isEmpty);
  });

  testWidgets(
    'foreground polling restores the same workspace and removes its cache on confirmed denial',
    (tester) async {
      final store = _Store()
        ..selection = 'a'
        ..checked = DateTime.utc(2020)
        ..entries['one'] = photo('one', 'j1');
      var denied = false;
      final scopes = <String?>[];
      final api = FakeApi()
        ..respond = (_, path, scope, _, _) async {
          scopes.add(scope);
          if (path.endsWith('/access')) {
            return {
              ...curator,
              'viewerPolicy': {'requireDeviceUnlockForOfflineBrowsing': false},
            };
          }
          if (denied) throw const ApiFailure(403);
          return inboxPage([photo('one', 'j1')]);
        };
      final model = InboxModel(api, identity: identity, offlineStore: store);
      try {
        await model.discover(initiallyOffline: true);
        expect(model.offline, isTrue);
        expect(api.calls, isEmpty);
        await tester.pump(const Duration(seconds: 40));
        expect(model.offline, isFalse);
        expect(model.workspaceId, 'a');
        expect(scopes, everyElement('a'));
        denied = true;
        await model.refresh();
        expect(model.canBrowse, isFalse);
        expect(store.entries, isEmpty);
        expect(store.selection, isNull);
      } finally {
        model.dispose();
      }
    },
  );

  test('leaving a workspace discards a late successful unlock', () async {
    final store = _Store()
      ..selection = 'a'
      ..checked = DateTime.utc(2020)
      ..required = true
      ..prompt = Completer<bool>()
      ..entries['one'] = photo('one', 'j1');
    final model = InboxModel(
      FakeApi(),
      identity: identity,
      offlineStore: store,
    );
    addTearDown(model.dispose);
    final opening = model.discover(initiallyOffline: true);
    await Future<void>.delayed(Duration.zero);
    expect(store.prompts, 1);
    expect(model.items, isEmpty);
    model.leaveWorkspace();
    store.prompt!.complete(true);
    await opening;
    expect(model.workspace, isNull);
    expect(model.canBrowse, isFalse);
    expect(model.items, isEmpty);
  });

  test('only shown bound pixels survive cold start, expiry, and offline navigation', () async {
    final store = _Store();
    final api = FakeApi()
      ..respond = (_, path, _, _, _) async => path.endsWith('/access')
          ? {
              ...curator,
              'viewerPolicy': {'requireDeviceUnlockForOfflineBrowsing': false},
            }
          : inboxPage([photo('shown', 's'), photo('prefetched', 'p')]);
    api.photo = (_, _, _) async =>
        (state: 'ready', bytes: Uint8List.fromList([7]));
    final online = InboxModel(api, offlineStore: store, identity: identity);
    await online.choose(workspace);
    final shown = await online.preview('shown');
    await online.preview('prefetched');
    await online.admitDisplayed('shown', shown.bytes!, sourceAssetId: 's');
    expect(store.entries.keys, ['shown']);
    online.dispose();

    final lastCheck = store.checked = DateTime.utc(2020);
    final offlineApi = FakeApi()
      ..respond = (_, _, _, _, _) async => throw const ApiFailure(0);
    final offline = InboxModel(
      offlineApi,
      offlineStore: store,
      identity: identity,
    );
    addTearDown(offline.dispose);
    await offline.discover(initiallyOffline: true);
    expect(offline.lastWorkspaceCheck, lastCheck);
    expect(offline.items.map((row) => row['id']), ['shown']);
    expect(offline.canBrowse, isTrue);
    expect(offline.canCurate, isFalse);
    expect(offline.canExport, isFalse);
    await offline.open('shown');
    expect((await offline.inspectionPreview('shown')).bytes, [7]);
    await offline.setFavorite('shown', true);
    await offline.save([offline.detail!], operation: 'release');
    expect(offlineApi.calls, isEmpty);

    store.reading = Completer<Uint8List?>();
    final late = offline.preview('shown');
    await offline.clearOfflinePhotos();
    store.reading!.complete(Uint8List.fromList([7]));
    expect((await late).bytes, isNull);
    expect(offline.items, isEmpty);
    expect(offline.openId, isNull);
    expect(offline.offline, isTrue);
  });

  test('reconnect narrows first, checks the open photo before paging and hides unchecked photos across restart', () async {
    final store = _Store();
    var narrowed = false;
    var offline = false;
    final batches = <List<String>>[];
    final api = FakeApi()
      ..respond = (_, path, _, _, body) async {
        if (offline) throw const ApiFailure(0);
        if (path.endsWith('/access')) {
          return {
            'role': 'Viewer',
            'viewerPolicy': {
              'includeUnreleased': !narrowed,
              'requireDeviceUnlockForOfflineBrowsing': narrowed,
              'allowViewerJpegDownloadsAndSharing': false,
            },
          };
        }
        if (path.endsWith('/open')) {
          return photo('open', narrowed ? 'replaced' : 'j1');
        }
        if (path.endsWith('/offline-preview-access')) {
          batches.add((body!['captureIds'] as List).cast<String>());
          throw const ApiFailure(0);
        }
        return inboxPage([
          photo('open', narrowed ? 'replaced' : 'j1'),
          photo('keep', 'j2'),
          if (!narrowed) photo('outside', 'j3'),
        ]);
      }
      ..photo = (_, _, _) async =>
          (state: 'ready', bytes: Uint8List.fromList([7]));
    final model = InboxModel(api, offlineStore: store, identity: identity);
    await model.choose(workspace);
    for (final row in model.items) {
      final id = row['id'] as String;
      final preview = await model.preview(id);
      await model.admitDisplayed(
        id,
        preview.bytes!,
        sourceAssetId: row['offlinePreviewSourceAssetId'] as String,
      );
    }
    await model.open('open');
    offline = true;
    await model.refresh();
    expect(model.detail?['id'], 'open');
    final count = api.calls.length;
    offline = false;
    narrowed = true;
    await model.refresh();
    await Future<void>.delayed(Duration.zero);
    expect(api.calls.skip(count).take(3), [
      '/management/access',
      '/management/captures/open',
      '/management/captures',
    ]);
    expect(batches, [
      ['outside'],
    ]);
    expect(store.entries.containsKey('open'), isFalse);
    offline = true;
    await model.refresh();
    expect(model.offlineLocked, isTrue);
    expect(model.items, isEmpty);
    expect(model.workspace?['name'], isNull);
    expect(model.photoChecksIncomplete, isTrue);
    model.dispose();

    final restarted = InboxModel(
      FakeApi(),
      offlineStore: store,
      identity: identity,
    );
    addTearDown(restarted.dispose);
    await restarted.discover(initiallyOffline: true);
    expect(restarted.offlineLocked, isTrue);
    store.unlocked = true;
    await restarted.unlockOffline();
    expect(restarted.items.map((row) => row['id']), ['keep']);
    restarted.foreground(false);
    expect(restarted.canBrowse, isFalse);
    expect(restarted.items, isEmpty);
    expect(restarted.workspace?['name'], isNull);
  });

  test('an ordinary refresh fences an older successful detail and a delayed bound grid response', () async {
    final store = _Store();
    final heldRead = Completer<Json>();
    final heldPixels = Completer<PreviewData>();
    var denied = false;
    final api = FakeApi()
      ..respond = (_, path, _, _, _) async {
        if (path.endsWith('/access')) {
          return {
            ...curator,
            'viewerPolicy': {'requireDeviceUnlockForOfflineBrowsing': false},
          };
        }
        if (path.endsWith('/one')) {
          if (denied) throw const ApiFailure(404);
          return heldRead.future;
        }
        return inboxPage([
          if (!denied) photo('one', 'j1'),
          photo('two', denied ? 'new' : 'old'),
        ]);
      }
      ..photo = (id, _, _) async => id == 'two'
          ? heldPixels.future
          : (state: 'ready', bytes: Uint8List.fromList([1]));
    final model = InboxModel(api, offlineStore: store, identity: identity);
    addTearDown(model.dispose);
    await model.choose(workspace);
    final frame = await model.preview('one');
    await model.admitDisplayed('one', frame.bytes!, sourceAssetId: 'j1');
    final lateRead = model.open('one');
    final lateFrame = model.preview('two');
    denied = true;
    await model.refresh();
    heldRead.complete(photo('one', 'j1'));
    heldPixels.complete((state: 'ready', bytes: Uint8List.fromList([2])));
    await lateRead;
    expect((await lateFrame).bytes, isNull);
    await model.admitDisplayed('one', frame.bytes!, sourceAssetId: 'j1');
    expect(store.entries, isEmpty);
    expect(model.captureFor('one'), isNull);
    expect(model.captureFor('two')?['offlinePreviewSourceAssetId'], 'new');
  });
}
