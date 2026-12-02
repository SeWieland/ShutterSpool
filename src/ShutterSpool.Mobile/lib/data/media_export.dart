import 'dart:async';
import 'dart:io';
import 'dart:math' show min;

import 'package:flutter/services.dart';

import 'api.dart';

class MediaExport {
  static const channel = MethodChannel('com.shutterspool.mobile/media');
  static const _maximum = 512 * 1024 * 1024;
  bool _busy = false;
  int _generation = 0;
  Completer<void>? _stop;
  StreamIterator<List<int>>? _stream;

  Future<void> cancel() async {
    _generation++;
    if (_stop case final stop? when !stop.isCompleted) stop.complete();
    await Future.wait([
      channel.invokeMethod<void>('cancel'),
      if (_stream != null) _stream!.cancel(),
    ]);
  }

  Future<void> initialize() => channel.invokeMethod<void>('clean');
  Future<void> join(Uri origin) => channel.invokeMethod<void>('browse', {
    'url': origin.resolve('/').toString(),
  });

  Future<String> transfer(
    CompanionApi api,
    String workspace,
    String capture,
    String choice,
    bool share,
    bool Function() current,
  ) async {
    if (_busy) return 'Another transfer is in progress.';
    _busy = true;
    final stop = _stop = Completer<void>();
    final generation = _generation;
    bool valid() => generation == _generation && current();
    var timedOut = false;
    final deadline = Timer(const Duration(minutes: 10), () {
      timedOut = true;
      unawaited(cancel().catchError((Object _) {}));
    });
    String stopped() => timedOut
        ? 'Transfer timed out. Please try again.'
        : 'Transfer cancelled.';
    File? file;
    try {
      if (!valid()) return stopped();
      final path = await channel.invokeMethod<String>('stage');
      if (path == null) throw const ApiFailure(0);
      file = File(path);
      if (!valid()) return stopped();
      final response = await api.send(
        'GET',
        '/media/captures/$capture/downloads/$choice',
        workspace: workspace,
        accept: 'image/jpeg',
        abortTrigger: stop.future,
      );
      final mime = response.headers['content-type']
          ?.split(';')
          .first
          .trim()
          .toLowerCase();
      final expected = response.contentLength;
      if (!valid() ||
          response.statusCode != 200 ||
          mime != 'image/jpeg' ||
          expected == null ||
          expected <= 0 ||
          expected > _maximum) {
        await response.stream.listen((_) {}).cancel();
        if (!valid()) return stopped();
        if (response.statusCode != 200) throw ApiFailure(response.statusCode);
        return 'JPEG unavailable or its size could not be confirmed within the 512 MiB limit.';
      }
      late final RandomAccessFile output;
      try {
        output = await file.open(mode: FileMode.write);
      } catch (_) {
        await response.stream.listen((_) {}).cancel();
        rethrow;
      }
      try {
        if (!valid()) {
          await response.stream.listen((_) {}).cancel();
          return stopped();
        }
        final stream = _stream = StreamIterator(
          response.stream.timeout(const Duration(seconds: 30)),
        );
        var length = 0;
        while (valid() && await stream.moveNext()) {
          if (!valid()) return stopped();
          final chunk = stream.current;
          length += chunk.length;
          if (length > expected) throw const ApiFailure(0);
          for (var start = 0; start < chunk.length; start += 64 * 1024) {
            if (!valid()) return stopped();
            await output.writeFrom(
              chunk,
              start,
              min(start + 64 * 1024, chunk.length),
            );
          }
        }
        if (!valid()) return stopped();
        if (length != expected) throw const ApiFailure(0);
        await output.flush();
      } finally {
        await output.close();
      }
      if (!valid()) return stopped();
      final arguments = {
        'path': path,
        'name': 'ShutterSpool-$capture-$choice.jpg',
        'length': expected,
      };
      if (!share) {
        final selection = await channel.invokeMethod<String>(
          'chooseFolder',
          arguments,
        );
        if (!valid()) return stopped();
        if (selection != 'selected') {
          return selection == 'cancelled'
              ? 'Save cancelled.'
              : 'Save incomplete. Please try again.';
        }
      }
      final status = await channel.invokeMethod<String>(
        share ? 'share' : 'save',
        arguments,
      );
      return switch (status) {
        'shared' => 'JPEG handed to the share sheet.',
        'saved' => 'JPEG saved.',
        'cancelled' => stopped(),
        _ => 'Transfer incomplete. Please try again.',
      };
    } catch (_) {
      return valid() ? 'Transfer incomplete. Please try again.' : stopped();
    } finally {
      deadline.cancel();
      try {
        try {
          await _stream?.cancel();
        } finally {
          if (file != null) {
            try {
              if (await file.exists()) await file.delete();
            } finally {
              await channel.invokeMethod<void>('release', {'path': file.path});
            }
          }
        }
      } catch (_) {
        // The native lease expires independently and startup removes interrupted private stages.
      } finally {
        _stop = null;
        _stream = null;
        _busy = false;
      }
    }
  }
}
