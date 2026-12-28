import 'dart:async';
import 'dart:typed_data';
import 'dart:ui' as ui;

import 'package:flutter_test/flutter_test.dart';
import 'package:shutterspool_mobile/data/api.dart';
import 'package:shutterspool_mobile/inbox/inbox_model.dart';

class FakeApi extends CompanionApi {
  FakeApi() : super(Uri.parse('https://photos.example'), (_) async => 'test');
  final calls = <String>[];
  bool incomplete = true;
  Completer<Map<String, dynamic>>? page;
  Future<Json> Function(String, String, String?, Map<String, String>?, Json?)?
  respond;
  Future<PreviewData> Function(String, String, bool)? photo;
  @override
  Future<Map<String, dynamic>> json(
    String method,
    String path, {
    String? workspace,
    Map<String, String>? query,
    Map<String, dynamic>? body,
    Future<void>? abortTrigger,
  }) async {
    calls.add(path);
    if (respond case final handler?) {
      return handler(method, path, workspace, query, body);
    }
    if (path == '/workspaces') {
      return {
        'items': [
          {'id': 'a', 'name': 'Studio'},
        ],
        'incomplete': incomplete,
      };
    }
    if (path == '/management/access') {
      return {
        'role': 'Viewer',
        'capabilities': {'canCurate': false},
        'viewerPolicy': {},
      };
    }
    return page?.future ?? {'items': [], 'nextCursor': null};
  }

  @override
  Future<PreviewData> preview(
    String id,
    String workspace, {
    bool detail = false,
    String? sourceAssetId,
    Future<void>? abortTrigger,
  }) => photo!(id, workspace, detail);
}

const curator = {
  'role': 'Curator',
  'capabilities': {'canCurate': true},
  'viewerPolicy': {},
};
Json capture(
  String id,
  int revision, {
  int rating = 0,
  List<String> tags = const [],
  String? label,
}) => {
  'id': id,
  'curation': {
    'revision': revision,
    'rating': rating,
    'tags': tags,
    'label': label,
    'held': false,
  },
};
Json inboxPage(List<Json> items, [String? next]) => {
  'items': items,
  'nextCursor': next,
};

void main() {
  test(
    'incomplete discovery never automatically opens a sole workspace',
    () async {
      final api = FakeApi();
      final inbox = InboxModel(api);
      await inbox.discover();
      expect(inbox.workspace, isNull);
      expect(inbox.discoveryIncomplete, isTrue);
      expect(api.calls, ['/workspaces']);
      inbox.dispose();
    },
  );
  test('switching away discards an in-flight authorized page', () async {
    final api = FakeApi()..incomplete = false;
    api.page = Completer<Map<String, dynamic>>();
    final inbox = InboxModel(api);
    final discovering = inbox.discover();
    await Future<void>.delayed(Duration.zero);
    inbox.leaveWorkspace();
    api.page!.complete({
      'items': [
        {'id': 'private-photo'},
      ],
    });
    await discovering;
    expect(inbox.items, isEmpty);
    expect(inbox.workspace, isNull);
    inbox.dispose();
  });

  testWidgets(
    'a hung refresh cannot extend the 60 second private content bound',
    (tester) async {
      final old = Completer<Json>();
      var pending = false;
      final api = FakeApi()
        ..respond = (method, path, workspace, query, body) async {
          if (pending) return old.future;
          if (path == '/management/access') return curator;
          if (path.endsWith('/one')) return capture('one', 1);
          return inboxPage([capture('one', 1)]);
        };
      final inbox = InboxModel(api);
      addTearDown(inbox.dispose);
      await inbox.choose({'id': 'a'});
      await inbox.open('one');
      inbox.toggle('one');
      final admitted = inbox.authorizationGeneration;
      pending = true;
      final hung = inbox.refresh();
      await tester.pump(const Duration(seconds: 60));
      expect(inbox.items, isEmpty);
      expect(inbox.detail, isNull);
      expect(inbox.canCurate, isFalse);
      expect(inbox.openId, isNull);
      expect(inbox.selected, isEmpty);
      expect(inbox.authorizationGeneration, greaterThan(admitted));
      pending = false;
      await inbox.refresh();
      expect(inbox.items.single['id'], 'one');
      old.complete(curator);
      await hung;
      expect(inbox.detail, isNull);
    },
  );

  testWidgets(
    'a timed-out multi-page recovery cannot publish data after access was denied',
    (tester) async {
      final secondPage = Completer<Json>();
      var denied = false;
      var recovering = false;
      var offline = false;
      final api = FakeApi()
        ..respond = (method, path, workspace, query, body) async {
          if (denied) throw const ApiFailure(403);
          if (offline) throw const ApiFailure(503);
          if (path.endsWith('/access')) return curator;
          if (query?['cursor'] != null) {
            return recovering
                ? secondPage.future
                : inboxPage([capture('two', 1)]);
          }
          return inboxPage([capture('one', 1)], 'next');
        };
      final inbox = InboxModel(api);
      addTearDown(inbox.dispose);
      await inbox.choose({'id': 'a'});
      await inbox.loadMore();
      expect(inbox.items, hasLength(2));

      denied = true;
      await inbox.refresh();
      expect(inbox.access, isNull);
      denied = false;
      recovering = true;
      final recovery = inbox.refresh();
      await tester.pump(const Duration(seconds: 56));
      secondPage.complete(inboxPage([capture('two', 2)]));
      await recovery;
      expect(inbox.items, isEmpty);
      expect(inbox.canCurate, isFalse);

      offline = true;
      await tester.pump(const Duration(seconds: 60));
      expect(inbox.items, isEmpty);
      expect(inbox.access, isNull);
    },
  );

  test('a filter switch starts immediately and returning to the same detail rejects its old response', () async {
    final oldPage = Completer<Json>();
    final oldDetail = Completer<Json>();
    bool hangPage = false;
    var detailReads = 0;
    final api = FakeApi()
      ..respond = (method, path, workspace, query, body) async {
        if (path == '/management/access') return curator;
        if (path.endsWith('/one')) {
          return ++detailReads == 1 ? oldDetail.future : capture('one', 2);
        }
        if (query?['selection'] == 'Picked') {
          return inboxPage([capture('picked', 1)]);
        }
        return hangPage ? oldPage.future : inboxPage([capture('one', 1)]);
      };
    final inbox = InboxModel(api);
    addTearDown(inbox.dispose);
    await inbox.choose({'id': 'a'});
    final firstOpen = inbox.open('one');
    inbox.closeDetail();
    await inbox.open('one');
    oldDetail.complete(capture('one', 1));
    await firstOpen;
    expect(inbox.detail?['curation']['revision'], 2);
    inbox.closeDetail();

    hangPage = true;
    final firstRefresh = inbox.refresh();
    await Future<void>.delayed(Duration.zero);
    await inbox.setFilter('picked');
    expect(inbox.items.single['id'], 'picked');
    oldPage.complete(inboxPage([capture('one', 1)]));
    await firstRefresh;
    expect(inbox.items.single['id'], 'picked');
  });

  test('a Capture displaced by a new page stays selected and drafted while individually authorized', () async {
    var shifted = false;
    var revoked = false;
    final pageReads = <String?>[];
    final api = FakeApi()
      ..respond = (method, path, workspace, query, body) async {
        if (path == '/management/access') return curator;
        if (path.endsWith('/two')) {
          if (revoked) throw const ApiFailure(404);
          return capture('two', 2);
        }
        pageReads.add(query?['cursor']);
        if (query?['cursor'] != null) {
          return inboxPage([capture(shifted ? 'one' : 'two', 1)]);
        }
        return inboxPage([capture(shifted ? 'new' : 'one', 1)], 'next');
      };
    final inbox = InboxModel(api);
    addTearDown(inbox.dispose);
    await inbox.choose({'id': 'a'});
    await inbox.loadMore();
    expect(pageReads, [null, 'next']);
    inbox.toggle('two');
    inbox.edit(inbox.items.last, rating: 4);
    shifted = true;
    await inbox.refresh();
    expect(pageReads, [null, 'next', null, 'next']);
    expect(inbox.items.map((row) => row['id']), ['new', 'one']);
    expect(inbox.drafts['two']?['rating'], 4);
    expect(inbox.selected, contains('two'));
    revoked = true;
    await inbox.refresh();
    expect(inbox.drafts, isEmpty);
    expect(inbox.selected, isEmpty);
  });

  for (final retainAccessProblem in [false, true]) {
    test(
      retainAccessProblem
          ? 'pagination failure and retry preserve an existing reauthorization error'
          : 'a successful pagination retry clears its error',
      () async {
        var failAccess = false;
        var failPage = true;
        const accessFailure = ApiFailure(500);
        const pageFailure = ApiFailure(503);
        final api = FakeApi()
          ..respond = (method, path, workspace, query, body) async {
            if (path.endsWith('/access')) {
              if (failAccess) throw accessFailure;
              return curator;
            }
            if (query?['cursor'] == 'next') {
              if (failPage) throw pageFailure;
              return inboxPage([capture('two', 1)]);
            }
            return inboxPage([capture('one', 1)], 'next');
          };
        final inbox = InboxModel(api);
        addTearDown(inbox.dispose);
        await inbox.choose({'id': 'a'});
        if (retainAccessProblem) {
          failAccess = true;
          await inbox.refresh();
          expect(inbox.message, accessFailure.toString());
        }

        await inbox.loadMore();
        expect(inbox.cursor, 'next');
        expect(
          inbox.message,
          (retainAccessProblem ? accessFailure : pageFailure).toString(),
        );

        failPage = false;
        await inbox.loadMore();
        expect(inbox.items.map((row) => row['id']), ['one', 'two']);
        expect(
          inbox.message,
          retainAccessProblem ? accessFailure.toString() : isNull,
        );
      },
    );
  }

  test('partial and missing acknowledgements preserve unsaved edits and release stays blocked', () async {
    final requestSent = Completer<Json>();
    final acknowledge = Completer<Json>();
    final requests = <Json>[];
    var authoritative = [
      capture('one', 1),
      capture('two', 1),
      capture('three', 1),
    ];
    final api = FakeApi()
      ..respond = (method, path, workspace, query, body) async {
        if (path == '/management/access') return curator;
        if (method == 'POST') {
          requests.add(body!);
          if (requests.length == 1) {
            requestSent.complete(body);
            return acknowledge.future;
          }
          authoritative[1] = capture(
            'two',
            5,
            rating: 3,
            tags: ['web'],
            label: 'blue',
          );
          return {
            'items': [
              {
                'id': 'two',
                'status': 'committed',
                'current': authoritative[1]['curation'],
              },
            ],
          };
        }
        return inboxPage(authoritative);
      };
    final inbox = InboxModel(api);
    addTearDown(inbox.dispose);
    await inbox.choose({'id': 'a'});
    final tags = ['original'];
    inbox.edit(inbox.items[0], rating: 3, tags: tags);
    inbox.edit(inbox.items[1], rating: 3);
    inbox.edit(inbox.items[2], rating: 3);
    tags.add('mutated');
    await inbox.save(inbox.items, operation: 'release');
    expect(api.calls.where((path) => path.endsWith('/release')), isEmpty);
    final saving = inbox.save(inbox.items);
    expect((await requestSent.future)['items'].first['tags'], ['original']);
    authoritative = [
      capture('one', 2, rating: 3, tags: ['original']),
      capture('two', 4, tags: ['web'], label: 'blue'),
      capture('three', 2, rating: 3, tags: ['web'], label: 'green'),
    ];
    acknowledge.complete({
      'items': [
        {
          'id': 'one',
          'status': 'committed',
          'current': authoritative[0]['curation'],
        },
        {
          'id': 'two',
          'status': 'conflict',
          'current': authoritative[1]['curation'],
        },
      ],
    });
    await saving;
    expect(inbox.outcomes['one'], 'committed');
    expect(inbox.outcomes['two'], 'conflict');
    expect(inbox.outcomes['three'], 'confirmed after refresh');
    expect(inbox.drafts.keys, ['two']);
    expect(inbox.retryable('curation'), {'two'});
    expect(inbox.captureFor('two')?['curation']['revision'], 4);
    await inbox.save(inbox.items);
    await inbox.retryOutstanding(
      ['one', 'two', 'three'],
      operation: 'curation',
      reviewedRevisions: {'two': 3},
    );
    expect(requests, hasLength(1));
    await inbox.retryOutstanding(
      ['one', 'two', 'three'],
      operation: 'curation',
      reviewedRevisions: {'two': 4},
    );
    expect(requests.last['items'], [
      {
        'id': 'two',
        'expectedRevision': 4,
        'rating': 3,
        'label': 'blue',
        'tags': ['web'],
      },
    ]);
    expect(inbox.drafts, isEmpty);
  });

  test('unfinished tag input follows its target set and blocks release until discarded or denied', () async {
    var narrowed = false;
    final api = FakeApi()
      ..respond = (method, path, workspace, query, body) async {
        if (path.endsWith('/access')) return curator;
        if (path.endsWith('/one') && narrowed) throw const ApiFailure(404);
        return inboxPage([
          if (!narrowed) capture('one', 1),
          capture('two', 1),
          capture('three', 1),
        ]);
      };
    final inbox = InboxModel(api);
    addTearDown(inbox.dispose);
    await inbox.choose({'id': 'a'});
    inbox.setUnfinishedTag(['one', 'two'], 'unfinished outside editor');
    inbox.setUnfinishedTag(['three'], 'separate text');
    expect(inbox.unfinishedTag(['two', 'one']), 'unfinished outside editor');
    expect(inbox.unfinishedTag(['two']), isEmpty);
    expect(inbox.hasUnfinishedTags, isTrue);
    expect(inbox.hasUnfinishedTagFor(['two']), isTrue);
    await inbox.save([inbox.captureFor('two')!], operation: 'release');
    expect(api.calls.where((path) => path.endsWith('/release')), isEmpty);

    inbox.foreground(false);
    expect(inbox.items, isEmpty);
    inbox.foreground(true);
    await Future<void>.delayed(Duration.zero);
    expect(inbox.unfinishedTag(['one', 'two']), 'unfinished outside editor');

    narrowed = true;
    await inbox.refresh();
    expect(inbox.hasUnfinishedTagFor(['two']), isFalse);
    expect(inbox.unfinishedTag(['three']), 'separate text');
    inbox.discardEdits(['three']);
    expect(inbox.hasUnfinishedTags, isFalse);
  });

  test('foreground hides data until reread and concurrent hints coalesce to one follow-up', () async {
    final heldRead = Completer<Json>();
    final resumed = Completer<Json>();
    var reads = 0;
    final api = FakeApi()
      ..respond = (method, path, workspace, query, body) async {
        if (path == '/management/access') return curator;
        return switch (++reads) {
          2 => heldRead.future,
          4 => resumed.future,
          _ => inboxPage([capture('one', reads)]),
        };
      };
    final inbox = InboxModel(api);
    addTearDown(inbox.dispose);
    await inbox.choose({'id': 'a'});
    final refreshing = inbox.refresh();
    for (var hint = 0; hint < 20; hint++) {
      await inbox.refresh();
    }
    expect(reads, 2);
    heldRead.complete(inboxPage([capture('one', 2)]));
    await refreshing;
    await Future<void>.delayed(Duration.zero);
    expect(reads, 3);
    expect(inbox.items.single['curation']['revision'], 3);

    final admitted = inbox.authorizationGeneration;
    inbox.foreground(false);
    expect(inbox.items, isEmpty);
    expect(inbox.authorizationGeneration, admitted);
    inbox.foreground(true);
    expect(inbox.items, isEmpty);
    resumed.complete(inboxPage([capture('one', 4)]));
    await Future<void>.delayed(Duration.zero);
    expect(reads, 4);
    expect(inbox.items.single['curation']['revision'], 4);
    expect(inbox.authorizationGeneration, admitted);
    inbox.leaveWorkspace();
    expect(inbox.authorizationGeneration, greaterThan(admitted));
  });

  test('an export policy change on resume fences a stage even if the same photograph is reauthorized', () async {
    var allowed = true;
    final api = FakeApi()
      ..respond = (method, path, workspace, query, body) async {
        if (path.endsWith('/access')) {
          return {
            'role': 'Viewer',
            'viewerPolicy': {'allowViewerJpegDownloadsAndSharing': allowed},
          };
        }
        if (path.endsWith('/one')) return capture('one', 1);
        return inboxPage([capture('one', 1)]);
      };
    final inbox = InboxModel(api);
    addTearDown(inbox.dispose);
    await inbox.choose({'id': 'a'});
    await inbox.open('one');
    final admitted = inbox.authorizationGeneration;
    expect(inbox.canExport, isTrue);

    inbox.foreground(false);
    expect(inbox.detail, isNull);
    expect(inbox.authorizationGeneration, admitted);
    allowed = false;
    inbox.foreground(true);
    await Future<void>.delayed(Duration.zero);
    expect(inbox.detail?['id'], 'one');
    expect(inbox.canExport, isFalse);
    expect(inbox.authorizationGeneration, greaterThan(admitted));

    allowed = true;
    await inbox.refresh();
    expect(inbox.canExport, isTrue);
    expect(inbox.authorizationGeneration, greaterThan(admitted));
  });

  test('changing access twice leaves rows and open detail hidden', () async {
    var revision = 1;
    var unstable = false;
    var pageReads = 0;
    final api = FakeApi()
      ..respond = (method, path, workspace, query, body) async {
        if (path.endsWith('/access')) {
          if (unstable) revision++;
          return {...curator, 'revision': revision};
        }
        if (path.endsWith('/one')) return capture('one', 1);
        pageReads++;
        return inboxPage([capture('one', 1)]);
      };
    final inbox = InboxModel(api);
    addTearDown(inbox.dispose);
    await inbox.choose({'id': 'a'});
    await inbox.open('one');
    expect(inbox.detail?['id'], 'one');

    unstable = true;
    await inbox.refresh();
    expect(pageReads, 3);
    expect(inbox.items, isEmpty);
    expect(inbox.detail, isNull);
    expect(inbox.access, isNull);

    unstable = false;
    await inbox.refresh();
    expect(inbox.items.single['id'], 'one');
    expect(inbox.detail?['id'], 'one');
  });

  for (final detail in [false, true]) {
    testWidgets(
      'a transient ${detail ? 'detail' : 'grid'} preview on wake recovers without an inbox refresh',
      (tester) async {
        var online = true;
        var attempts = 0;
        final api = FakeApi()
          ..respond = (method, path, workspace, query, body) async {
            if (path.endsWith('/access')) return curator;
            if (path.endsWith('/one')) return capture('one', 2);
            return inboxPage([capture('one', 2)]);
          }
          ..photo = (id, workspace, detail) async {
            attempts++;
            if (!online) throw const ApiFailure(0);
            return (state: 'ready', bytes: Uint8List.fromList([7]));
          };
        final inbox = InboxModel(api);
        try {
          await inbox.choose({'id': 'a'});
          if (detail) await inbox.open('one');
          await inbox.preview('one', detail: detail);
          inbox.foreground(false);
          expect(inbox.previews, isEmpty);
          inbox.foreground(true);
          await tester.pump();
          expect(inbox.captureFor('one')?['curation']['revision'], 2);

          online = false;
          final recovered = inbox.preview('one', detail: detail);
          final coalesced = inbox.preview('one', detail: detail);
          await tester.pump();
          expect(attempts, 2);
          final inboxReads = api.calls.length;
          online = true;
          await tester.pump(const Duration(seconds: 5));
          expect((await recovered).bytes, [7]);
          expect((await coalesced).bytes, [7]);
          expect(attempts, 3);
          expect(api.calls, hasLength(inboxReads));
        } finally {
          inbox.dispose();
        }
      },
    );
  }

  testWidgets(
    'a preview retry stops after its budget or a permanent response',
    (tester) async {
      final requests = <String>[];
      final api = FakeApi()
        ..respond = (method, path, workspace, query, body) async {
          if (path.endsWith('/access')) return curator;
          return inboxPage([capture('offline', 1), capture('missing', 1)]);
        }
        ..photo = (id, workspace, detail) async {
          requests.add(id);
          if (id == 'offline') throw const ApiFailure(503);
          return (state: 'missing', bytes: null);
        };
      final inbox = InboxModel(api);
      try {
        await inbox.choose({'id': 'a'});
        final retry = inbox.preview('offline');
        expect((await inbox.preview('missing')).state, 'missing');
        await tester.pump(const Duration(seconds: 5));
        expect((await retry).state, 'retryable');
        expect((await inbox.preview('offline')).state, 'retryable');
        expect((await inbox.preview('missing')).state, 'missing');
        expect(requests.where((request) => request == 'offline'), hasLength(4));
        expect(requests.where((request) => request == 'missing'), hasLength(1));
      } finally {
        inbox.dispose();
      }
    },
  );

  testWidgets(
    'switching workspaces cancels retry and discards late preview pixels',
    (tester) async {
      final late = Completer<PreviewData>();
      var retriesInOldWorkspace = 0;
      final api = FakeApi()
        ..respond = (method, path, workspace, query, body) async {
          if (path.endsWith('/access')) return curator;
          return inboxPage([capture('one', 1), capture('two', 1)]);
        }
        ..photo = (id, workspace, detail) async {
          if (workspace == 'b') {
            return (state: 'ready', bytes: Uint8List.fromList([5]));
          }
          if (id == 'two') return late.future;
          retriesInOldWorkspace++;
          throw const ApiFailure(0);
        };
      final inbox = InboxModel(api);
      try {
        await inbox.choose({'id': 'a'});
        final retry = inbox.preview('one');
        final stale = inbox.preview('two');
        await tester.pump();
        expect(retriesInOldWorkspace, 1);
        await inbox.choose({'id': 'b'});
        expect((await inbox.preview('two')).bytes, [5]);

        late.complete((state: 'ready', bytes: Uint8List.fromList([9])));
        await tester.pump(const Duration(seconds: 5));
        expect((await retry).state, 'discarded');
        expect((await stale).state, 'discarded');
        expect(retriesInOldWorkspace, 1);
        expect((await inbox.preview('two')).bytes, [5]);
      } finally {
        inbox.dispose();
      }
    },
  );

  for (final (scenario, failure, attempts, retainsDetail) in const [
    ('revoked access', ApiFailure(403), 1, false),
    (
      'unconfirmed authorization',
      ApiFailure(503, authorizationUnconfirmed: true),
      1,
      false,
    ),
    ('persistent connection failure', ApiFailure(0), 4, true),
  ]) {
    testWidgets(
      '$scenario on wake keeps an open detail and late pixels hidden',
      (tester) async {
        final late = Completer<PreviewData>();
        var fail = false;
        var accessReads = 0;
        final api = FakeApi()
          ..respond = (method, path, workspace, query, body) async {
            if (path.endsWith('/access')) {
              accessReads++;
              if (fail) throw failure;
              return curator;
            }
            if (path.endsWith('/one')) return capture('one', 1);
            return inboxPage([capture('one', 1)]);
          }
          ..photo = (id, workspace, detail) => late.future;
        final inbox = InboxModel(api);
        try {
          await inbox.choose({'id': 'a'});
          await inbox.open('one');
          inbox.toggle('one');
          inbox.edit(inbox.detail!, rating: 3);
          final stale = inbox.preview('one', detail: true);
          final previousReads = accessReads;

          inbox.foreground(false);
          fail = true;
          inbox.foreground(true);
          await tester.pump();
          late.complete((state: 'ready', bytes: Uint8List.fromList([9])));
          await tester.pump(const Duration(seconds: 5));

          expect(accessReads, previousReads + attempts);
          expect(inbox.openId, retainsDetail ? 'one' : isNull);
          expect(inbox.drafts, retainsDetail ? contains('one') : isEmpty);
          expect(inbox.selected, retainsDetail ? contains('one') : isEmpty);
          expect(inbox.captureFor('one'), isNull);
          expect(inbox.previews, isEmpty);
          expect((await stale).state, 'discarded');
        } finally {
          inbox.dispose();
        }
      },
    );
  }

  testWidgets(
    'a slow wake keeps edits and detail hidden until authorization succeeds',
    (tester) async {
      var waking = false;
      var attempts = 0;
      final api = FakeApi()
        ..respond = (method, path, workspace, query, body) async {
          if (path.endsWith('/access')) {
            if (waking && ++attempts <= 4) {
              await Future<void>.delayed(const Duration(seconds: 15));
              if (attempts < 4) throw const ApiFailure(0);
            }
            return curator;
          }
          if (path.endsWith('/one')) return capture('one', 1);
          return inboxPage([capture('one', 1)]);
        };
      final inbox = InboxModel(api);
      try {
        await inbox.choose({'id': 'a'});
        await inbox.open('one');
        inbox.edit(inbox.detail!, rating: 4);
        inbox.foreground(false);
        waking = true;
        inbox.foreground(true);
        await tester.pump(const Duration(seconds: 56));
        expect(inbox.access, isNull);
        expect(inbox.items, isEmpty);
        expect(inbox.detail, isNull);
        expect(inbox.openId, 'one');
        expect(inbox.drafts['one']?['rating'], 4);
        await tester.pump(const Duration(seconds: 10));
        expect(inbox.detail?['id'], 'one');
        expect(inbox.drafts['one']?['rating'], 4);
      } finally {
        inbox.dispose();
        await tester.pump(const Duration(seconds: 15));
      }
    },
  );

  test(
    'refresh keeps authorized preview loads and discards removed rows',
    () async {
      var count = 8;
      final arriving = <Completer<PreviewData>>[];
      final api = FakeApi()
        ..respond = (method, path, workspace, query, body) async {
          return path.endsWith('/access')
              ? curator
              : inboxPage([
                  for (var index = 0; index < count; index++)
                    capture('$index', 1),
                ]);
        }
        ..photo = (id, workspace, detail) {
          final response = Completer<PreviewData>();
          arriving.add(response);
          return response.future;
        };
      final inbox = InboxModel(api);
      addTearDown(inbox.dispose);
      await inbox.choose({'id': 'a'});
      final previews = [
        for (var index = 0; index < 8; index++) inbox.preview('$index'),
      ];
      expect(arriving, hasLength(4));
      final epoch = inbox.previewEpoch;
      count = 2;
      await inbox.refresh();
      expect(inbox.previewEpoch, epoch);
      for (final preview in arriving) {
        preview.complete((state: 'ready', bytes: Uint8List(4)));
      }
      final finished = await Future.wait(previews);
      expect(
        finished.take(2).map((item) => item.bytes),
        everyElement(hasLength(4)),
      );
      expect(finished.skip(2).map((item) => item.bytes), everyElement(isNull));
      expect(arriving, hasLength(4));
      expect(inbox.previews, hasLength(2));
      expect((await inbox.preview('not-authorized')).bytes, isNull);
      expect(arriving, hasLength(4));
    },
  );

  test('preview cache stays within both the byte and entry budgets', () async {
    var large = true;
    final api = FakeApi()
      ..respond = (method, path, workspace, query, body) async {
        return path.endsWith('/access')
            ? curator
            : inboxPage([
                for (var index = 0; index < 65; index++) capture('$index', 1),
              ]);
      }
      ..photo = (id, workspace, detail) async =>
          (state: 'ready', bytes: Uint8List(large ? 4 * 1024 * 1024 : 4));
    final inbox = InboxModel(api);
    addTearDown(inbox.dispose);
    await inbox.choose({'id': 'a'});
    final first = (await inbox.preview('0')).bytes!;
    final recorder = ui.PictureRecorder();
    ui.Canvas(recorder).drawColor(const ui.Color(0xff0000ff), ui.BlendMode.src);
    final picture = recorder.endRecording();
    final frame = await picture.toImage(1, 1);
    picture.dispose();
    inbox.rememberDecodedPreview(first, false, frame);
    inbox.rememberDecodedPreview(first, true, frame);
    frame.dispose();
    final cached = inbox.decodedPreview(first, false);
    expect(cached, isNotNull);
    cached?.dispose();
    for (var index = 1; index < 7; index++) {
      await inbox.preview('$index');
    }
    expect(
      inbox.previews.values.fold<int>(
        0,
        (total, bytes) => total + bytes.length,
      ),
      24 * 1024 * 1024,
    );
    expect(inbox.previews.containsKey('0/false'), isFalse);
    expect(inbox.decodedPreview(first, false), isNull);
    expect(inbox.decodedPreview(first, true), isNull);

    await inbox.refresh();
    large = false;
    for (var index = 0; index < 65; index++) {
      await inbox.preview('$index');
    }
    expect(inbox.previews, hasLength(60));
    expect(inbox.previews.containsKey('4/false'), isFalse);
    expect(inbox.previews.containsKey('64/false'), isTrue);
  });

  test('preview access denial clears cached and in-flight media', () async {
    final latePhoto = Completer<PreviewData>();
    final denied = Completer<PreviewData>();
    final api = FakeApi()
      ..respond = (method, path, workspace, query, body) async {
        return path.endsWith('/access')
            ? curator
            : inboxPage([
                capture('one', 1),
                capture('two', 1),
                capture('three', 1),
              ]);
      }
      ..photo = (id, workspace, detail) async {
        return switch (id) {
          'two' => await latePhoto.future,
          'three' => await denied.future,
          _ => (state: 'ready', bytes: Uint8List(4)),
        };
      };
    final inbox = InboxModel(api);
    addTearDown(inbox.dispose);
    await inbox.choose({'id': 'a'});
    expect((await inbox.preview('one')).bytes, hasLength(4));
    final lateRequest = inbox.preview('two');
    final forbiddenRequest = inbox.preview('three');

    denied.completeError(const ApiFailure(403));
    expect((await forbiddenRequest).bytes, isNull);
    expect(inbox.items, isEmpty);
    expect(inbox.previews, isEmpty);
    latePhoto.complete((state: 'ready', bytes: Uint8List(4)));
    expect((await lateRequest).bytes, isNull);
    expect(inbox.previews, isEmpty);
  });

  testWidgets(
    'live hints target pending renditions and healthy polling renews access',
    (tester) async {
      final reads = <(String, bool)>[];
      var pending = true;
      final photo = {...capture('one', 1), 'previewAssetId': 'one-jpeg'};
      final api = FakeApi()
        ..respond = (method, path, workspace, query, body) async {
          return switch (path) {
            '/management/access' => curator,
            '/management/captures/one' => photo,
            _ => inboxPage([photo, capture('two', 1)]),
          };
        }
        ..photo = (id, _, detail) async {
          reads.add((id, detail));
          return id == 'one' && pending
              ? (state: 'pending', bytes: null)
              : (state: 'ready', bytes: Uint8List(4));
        };
      final model = InboxModel(api);
      addTearDown(model.dispose);
      await model.choose({'id': 'a'});
      await model.open('one');
      await model.preview('one');
      await model.preview('one', detail: true);
      await model.preview('two');
      model.previewReady('one', 'old-jpeg', 'grid');
      expect(model.previewVersion('one', false), 0);

      pending = false;
      model.previewReady('one', 'one-jpeg', 'grid');
      model.previewReady('one', 'one-jpeg', 'detail');
      model.previewReady('one', 'one-jpeg', 'detail');
      expect(model.previewVersion('one', false), 1);
      expect(model.previewVersion('one', true), 1);
      expect(model.previewVersion('two', false), 0);
      await model.preview('one');
      await model.preview('one', detail: true);
      model.setLive(true);
      api.calls.clear();
      await tester.pump(const Duration(seconds: 40));
      expect(api.calls, ['/management/access', '/management/captures/one']);
      await model.preview('one');
      await model.preview('one', detail: true);
      await model.preview('two');
      expect(reads, [
        ('one', false),
        ('one', true),
        ('two', false),
        ('one', false),
        ('one', true),
      ]);

      api.calls.clear();
      model.captureChanged();
      model.captureChanged();
      await tester.pump(const Duration(milliseconds: 150));
      expect(
        api.calls.where((path) => path == '/management/captures'),
        hasLength(1),
      );
    },
  );

  test(
    'a late obsolete load cannot intercept a ready hint for its replacement',
    () async {
      var source = 'old';
      var newReady = false;
      var newReads = 0;
      final obsolete = Completer<PreviewData>();
      final api = FakeApi()
        ..respond = (_, path, _, _, _) async {
          return path == '/management/access'
              ? curator
              : inboxPage([
                  {...capture('one', 1), 'previewAssetId': source},
                ]);
        }
        ..photo = (_, _, _) async {
          if (source == 'old') return obsolete.future;
          newReads++;
          return newReady
              ? (state: 'ready', bytes: Uint8List.fromList([2]))
              : (state: 'pending', bytes: null);
        };
      final model = InboxModel(api);
      addTearDown(model.dispose);
      await model.choose({'id': 'a'});
      final oldRead = model.preview('one');
      source = 'new';
      await model.refresh();
      expect((await model.preview('one')).state, 'pending');
      newReady = true;
      model.previewReady('one', 'new', 'grid');
      expect(model.previewVersion('one', false), 1);
      expect((await model.preview('one')).bytes, [2]);
      obsolete.complete((state: 'ready', bytes: Uint8List.fromList([1])));
      expect((await oldRead).state, 'discarded');
      expect(model.cachedPreview(model.items.single, detail: false), [2]);
      expect(newReads, 2);
    },
  );

  testWidgets(
    'a missed hint cannot retain an unauthorized later page, preview or export',
    (tester) async {
      var narrowed = false;
      final api = FakeApi()
        ..respond = (method, path, workspace, query, body) async {
          if (path.endsWith('/access')) {
            return {
              'role': 'Viewer',
              'capabilities': {'canCurate': false},
              'viewerPolicy': {'allowViewerJpegDownloadsAndSharing': !narrowed},
            };
          }
          if (path.endsWith('/two')) {
            if (narrowed) throw const ApiFailure(404);
            return capture('two', 1);
          }
          if (query?['cursor'] != null) return inboxPage([capture('two', 1)]);
          return inboxPage([capture('one', 1)], narrowed ? null : 'next');
        }
        ..photo = (id, workspace, detail) async =>
            (state: 'ready', bytes: Uint8List(4));
      final inbox = InboxModel(api);
      addTearDown(inbox.dispose);
      await inbox.choose({'id': 'a'});
      await inbox.loadMore();
      await inbox.open('two');
      expect((await inbox.preview('two', detail: true)).bytes, hasLength(4));
      expect(inbox.items, hasLength(2));
      expect(inbox.canCurate, isFalse);
      expect(inbox.canExport, isTrue);
      final admitted = inbox.authorizationGeneration;

      narrowed = true;
      await tester.pump(const Duration(seconds: 40));
      expect(inbox.items.map((row) => row['id']), ['one']);
      expect(inbox.detail, isNull);
      expect(inbox.previews, isEmpty);
      expect(inbox.canExport, isFalse);
      expect(inbox.authorizationGeneration, greaterThan(admitted));
      expect((await inbox.preview('two', detail: true)).bytes, isNull);
    },
  );
}
