import 'dart:async';

import 'package:flutter_test/flutter_test.dart';
import 'package:shutterspool_mobile/data/api.dart';
import 'package:shutterspool_mobile/inbox/inbox_model.dart';

import 'inbox_test.dart' show FakeApi, curator, capture, inboxPage;

void main() {
  test('favorite add uses the flag from the same retention revision', () async {
    var writes = 0;
    final api = FakeApi()
      ..respond = (method, path, workspace, query, body) async {
        if (method == 'PUT') {
          writes++;
          return {};
        }
        if (path == '/management/access') return curator;
        return inboxPage([
          {
            ...capture('one', 1),
            'isFavorite': true,
            'retention': {'captureRevision': 7, 'isFavorite': false},
          },
        ]);
      };
    final model = InboxModel(api);
    addTearDown(model.dispose);
    await model.choose({'id': 'a'});
    await model.setFavorite('one', true);
    expect(writes, 1);
  });

  for (final disappears in [false, true]) {
    test(
      'foreground read resolves interrupted Favorite, disappeared: $disappears',
      () async {
        final pending = Completer<Json>();
        var favorite = false;
        var failReads = false;
        final api = FakeApi()
          ..respond = (method, path, workspace, query, body) async {
            if (method == 'PUT') {
              favorite = true;
              return pending.future;
            }
            if (path == '/management/access') return curator;
            if (failReads) throw const ApiFailure(503);
            return inboxPage([
              if (!disappears || !favorite)
                {
                  ...capture('one', 1),
                  'isFavorite': favorite,
                  'retention': {'captureRevision': 7, 'isFavorite': favorite},
                },
            ]);
          };
        final model = InboxModel(api);
        addTearDown(model.dispose);
        await model.choose({'id': 'a'});
        final saving = model.setFavorite('one', true);
        model.foreground(false);
        failReads = true;
        model.foreground(true);
        await Future<void>.delayed(Duration.zero);
        pending.complete({});
        await saving;
        failReads = false;
        await model.refresh();
        if (disappears) {
          expect(model.items, isEmpty);
        } else {
          expect(model.items.single['retention']['isFavorite'], isTrue);
          expect(model.message, isNull);
        }
        expect(model.message, isNot('Saving Favorite…'));
        expect(model.favoriteMessage('one'), isNot('Saving Favorite…'));
      },
    );
  }

  test(
    'favorite uses retention revision and preserves pending curation',
    () async {
      var favorite = false;
      var writes = 0;
      Json photo() => {
        ...capture('one', 3),
        'isFavorite': favorite,
        'retention': {'captureRevision': 12, 'isFavorite': favorite},
      };
      final api = FakeApi()
        ..respond = (method, path, workspace, query, body) async {
          if (path == '/management/access') return curator;
          if (method == 'PUT') {
            expect(path, '/management/captures/one/favorite');
            expect(workspace, 'a');
            expect(body, {'expectedRevision': 12, 'isFavorite': true});
            writes++;
            favorite = true;
            return {};
          }
          return inboxPage([photo()]);
        };
      final model = InboxModel(api);
      addTearDown(model.dispose);
      await model.choose({'id': 'a'});
      model.edit(model.items.single, rating: 5);
      await model.setFavorite('one', true);
      expect(model.items.single['isFavorite'], isTrue);
      expect(model.drafts['one']?['rating'], 5);
      await model.setFavorite('one', true);
      expect(writes, 1);
    },
  );

  test('uncertain favorite cannot retry without a fresh read', () async {
    var failReads = false;
    var writes = 0;
    final api = FakeApi()
      ..respond = (method, path, workspace, query, body) async {
        if (method == 'PUT') {
          writes++;
          failReads = true;
          throw const ApiFailure(503);
        }
        if (failReads) throw const ApiFailure(503);
        if (path == '/management/access') return curator;
        return inboxPage([
          {
            ...capture('one', 1),
            'isFavorite': false,
            'retention': {'captureRevision': 7, 'isFavorite': false},
          },
        ]);
      };
    final model = InboxModel(api);
    addTearDown(model.dispose);
    await model.choose({'id': 'a'});
    await model.setFavorite('one', true);
    await model.setFavorite('one', true);
    expect(writes, 1);
    expect(model.items.single['isFavorite'], isFalse);
    expect(model.favoriteMessage('one'), contains('out of date'));
    failReads = false;
    await model.refresh();
    expect(model.canFavorite('one'), isTrue);
    expect(model.favoriteMessage('one'), contains('not changed as requested'));
    await model.refresh();
    expect(model.message, isNull);
  });

  test('late favorite response cannot update another workspace', () async {
    final pending = Completer<Json>();
    final api = FakeApi()
      ..respond = (method, path, workspace, query, body) async {
        if (method == 'PUT') return pending.future;
        if (path == '/management/access') return curator;
        return inboxPage([
          {
            ...capture('one', 1),
            'isFavorite': false,
            'retention': {'captureRevision': 7, 'isFavorite': false},
          },
        ]);
      };
    final model = InboxModel(api);
    addTearDown(model.dispose);
    await model.choose({'id': 'a'});
    final saving = model.setFavorite('one', true);
    model.leaveWorkspace();
    pending.complete({});
    await saving;
    expect(model.items, isEmpty);
    expect(model.favoriteMessage('one'), isNull);
  });
}
