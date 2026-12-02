import 'dart:async';
import 'dart:io';

import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:shutterspool_mobile/data/api.dart';
import 'package:shutterspool_mobile/data/media_export.dart';

class _Client extends http.BaseClient {
  _Client(this.response);
  final http.StreamedResponse response;
  @override
  Future<http.StreamedResponse> send(http.BaseRequest request) async =>
      response;
}

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
  final messenger =
      TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger;
  const jpeg = [255, 216, 255, 217];
  late List<int> expectedBytes;
  late Directory temp;
  late File part;
  late List<String> calls;
  late bool current;
  late String nativeStatus;
  late void Function() picked;
  late MediaExport exporter;

  setUp(() async {
    temp = await Directory.systemTemp.createTemp('jpeg-export-test');
    part = File('${temp.path}/transfer.part');
    calls = [];
    current = true;
    expectedBytes = jpeg;
    nativeStatus = 'saved';
    picked = () {};
    exporter = MediaExport();
    messenger.setMockMethodCallHandler(MediaExport.channel, (call) async {
      calls.add(call.method);
      switch (call.method) {
        case 'stage':
          return part.path;
        case 'chooseFolder':
          picked();
          return 'selected';
        case 'save':
        case 'share':
          expect(await part.readAsBytes(), expectedBytes);
          return nativeStatus;
        default:
          return null;
      }
    });
  });
  tearDown(() async {
    messenger.setMockMethodCallHandler(MediaExport.channel, null);
    await temp.delete(recursive: true);
  });

  Future<String> transfer(
    Stream<List<int>> body,
    int? length, {
    bool share = false,
  }) {
    final api = CompanionApi(
      Uri.parse('https://photos.example.test'),
      (_) async => 'test',
      client: _Client(
        http.StreamedResponse(
          body,
          200,
          contentLength: length,
          headers: {'content-type': 'image/jpeg'},
        ),
      ),
    );
    return exporter
        .transfer(api, 'workspace', 'capture', 'default', share, () => current)
        .whenComplete(api.close);
  }

  test('a valid transfer rechecks its context after folder selection before creating a document', () async {
    picked = () => current = false;
    expect(
      await transfer(Stream.value(jpeg), jpeg.length),
      contains('cancelled'),
    );
    expect(calls, contains('chooseFolder'));
    expect(calls, isNot(contains('save')));
    expect(await part.exists(), isFalse);
  });

  for (final expected in [0, 3, 5, null, 512 * 1024 * 1024 + 1]) {
    test(
      'an unconfirmed or mismatching JPEG length ($expected) never reaches a picker',
      () async {
        await transfer(Stream.value(jpeg), expected);
        expect(calls, isNot(contains('chooseFolder')));
        expect(calls, isNot(contains('save')));
        expect(await part.exists(), isFalse);
      },
    );
  }

  test(
    'incomplete provider close cleans staging and permits a deliberate retry',
    () async {
      nativeStatus = 'incomplete';
      expect(
        await transfer(Stream.value(jpeg), jpeg.length),
        contains('incomplete'),
      );
      expect(await part.exists(), isFalse);
      nativeStatus = 'saved';
      expect(await transfer(Stream.value(jpeg), jpeg.length), 'JPEG saved.');
      expect(await part.exists(), isFalse);
    },
  );

  test('a stalled response is cancelled promptly before any handoff', () async {
    final listening = Completer<void>();
    final bytes = StreamController<List<int>>(onListen: listening.complete);
    final pending = transfer(bytes.stream, 100);
    await listening.future;
    await exporter.cancel();
    expect(
      await pending.timeout(const Duration(seconds: 2)),
      contains('cancelled'),
    );
    expect(bytes.hasListener, isFalse);
    expect(await part.exists(), isFalse);
    await bytes.close();
  });

  test(
    'the ten-minute deadline cancels even a stream with continued activity',
    () async {
      final listening = Completer<void>();
      final body = StreamController<List<int>>(onListen: listening.complete);
      late void Function() expire;
      final result = runZoned(
        () => transfer(body.stream, 100),
        zoneSpecification: ZoneSpecification(
          createTimer: (self, parent, zone, delay, callback) {
            if (delay == const Duration(minutes: 10)) expire = callback;
            return parent.createTimer(zone, delay, callback);
          },
        ),
      );
      await listening.future;
      body.add([1]);
      expire();
      expect(
        await result.timeout(const Duration(seconds: 2)),
        contains('timed out'),
      );
      expect(calls, isNot(contains('chooseFolder')));
      expect(await part.exists(), isFalse);
      await body.close();
    },
  );

  test('sharing reports only the Android chooser handoff', () async {
    nativeStatus = 'shared';
    expect(
      await transfer(Stream.value(jpeg), jpeg.length, share: true),
      'JPEG handed to the share sheet.',
    );
    expect(calls, contains('share'));
    expect(calls, isNot(contains('chooseFolder')));
  });

  test(
    'large transport chunks are staged intact across file write boundaries',
    () async {
      expectedBytes = List.generate(160 * 1024 + 5, (i) => i % 251);
      expect(
        await transfer(Stream.value(expectedBytes), expectedBytes.length),
        'JPEG saved.',
      );
      expect(await part.exists(), isFalse);
    },
  );
}
