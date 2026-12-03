import 'dart:convert';
import 'dart:typed_data';
import 'dart:ui' as ui;

import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:shutterspool_mobile/auth/auth_session.dart';
import 'package:shutterspool_mobile/data/api.dart';

const workspaceId = '81000000-0000-4000-8000-000000000001';
const photoId = '82000000-0000-4000-8000-000000000001';
const _jpegAssetId = '82000000-0000-4000-8000-000000000003';
const rawId = '82000000-0000-4000-8000-000000000002';
final syntheticOrigin = Uri.https('synthetic.example.invalid');

// A 16 × 12 checkerboard encoded as WebP and JPEG, without camera metadata.
final previewBytes = base64Decode(
  'UklGRioAAABXRUJQVlA4TB4AAAAvD8ACAA/w1Nx/Zd+DbP7DAwKBBGF/yyVyiOh/Tgw=',
);
final jpegBytes = base64Decode(
  '/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAYEBQYFBAYGBQYHBwYIChAKCgkJChQODwwQFxQYGBcUFhYaHSUfGhsjHBYWICwgIyYnKSopGR8tMC0oMCUoKSj/2wBDAQcHBwoIChMKChMoGhYaKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCj/wAARCAAMABADASIAAhEBAxEB/8QAFQABAQAAAAAAAAAAAAAAAAAAAAP/xAAgEAAABAYDAAAAAAAAAAAAAAAAERKDBxQxNkVhZJLC/8QAFQEBAQAAAAAAAAAAAAAAAAAAAgT/xAAeEQABAwUBAQAAAAAAAAAAAAASEyJBAAMRMWFyMv/aAAwDAQACEQMRAD8ArfPBk3Vr6kSN1C+eDJurX1IkbqETsa74CJ2Nd8CSw9JJpEMhj69F3UU7zFFHDgoLOvI83Nf/2Q==',
);

// Two WebP overviews of a synthetic focus chart, with fine lines at its center.
final _detail2048 = base64Decode(
  'UklGRnYBAABXRUJQVlA4TGkBAAAv/8d/ARcgEEj8ZRpxDYFAopr2NAsJkspY/1fnP/4VgKJIkhpzWMATWk4n35w6'
  'ov8EkjauwXmK3HzRfPzfnf/4j//4j//4j//4j//4j//4j//4j//4j//4j//4j//4j//4j//4j//4j//4j//4j//4'
  'j//4j//4j//4j//4j//4j//4j//4j//4j//4j//4j//4j//4j//4j//4jP/23+/5j//4j//4j//4j//4j//4j//4'
  'j//4j//4j//4j//4j//4j//4j//4T6X4L1WVKv7jP/7jP/5befzH/935j//4j//4j//4j//4j//4j//4j//4j//4'
  'j//4j//4j//4j//4j/+EhP/23+/5j//4j//4j//4j//4j//4j//4j//4j//4j//4j//4j//4j//4j//4j//4j//4'
  'j//4j//4j//4j//4j//4j//4j//4j//4j//4j//4j//4j//4j//4j//4j//4j//0hv8CAA==',
);
final _detail4096 = base64Decode(
  'UklGRk4EAABXRUJQVlA4TEEEAAAv/8//AhcgEEj8ZRpxDYFAopr2NAsJkspY/1fnP/4VYDFo20iSwx/2/ncEImIC'
  'kHn/NGbeIYtu22z1Q4ohSZLkRmGdlmU457/3ZkT/CSRtXIW/BFAg/v6jiIg2/HL48X93/vvvv//++++///7777//'
  '/vvvv//++++///7777///vvvv//++++///7777///vvvv//++++///7777///vvvv//++++///7777///vvvv//+'
  '+++///7777///vvvv//++++///7777///vvvv//++++///7777///vvvv//++++///7777///vvvv//++++///77'
  '77///vvvv//++++///7777///vvvv//++++///7777///vvvv//++++///7777///vvvv//++++///7777///vvv'
  'v//++++///7777///vvvv//++++///7777///vvvv//++++///7777///vvvv//++++///7777///vvvv//++++/'
  '//7777///vvvv//++++///7777///vvvv//++++///7777///vvr//7/Hf9357///vvvv//++++///7777///vvv'
  'v//++++///7777///vvvv//++++///7777///vvvv//++++///7777///vvvv//++++///7777///vvvv//++++/'
  '//7777///vvvv//++++///7777///vvvv//++++///7777///vvvv//++++///7777///vvvv//++++///7LzX9R'
  '6iX+4z/+4z/+4z//+Y//+I//zj/+4//u+I//+I//+I//+I//+I//+I//+I//+I//+I//+I//+I//+I//+M9///33'
  '33///ffff//9999///3333///ffff//9999///3333///ffff//9999///3333///ffff//9999///3333///fff'
  'f//9999///33n//4j//4j//4j//4j//4j//4j//4j//4j//4j//4j//4j//4j//4j//4j//47/vJ//3/O/7vzn//'
  '/ffff//9999///3333///ffff//9999///3333///ffff//9999///3333///ffff//9999///3333///ffff//9'
  '999///3333///ffff//9999///3333///ffff//9999///3333///ffff//9999///3333///ffff//9999///33'
  '33///ffff//9999///3333///ffff//9999///3333///ffff//9999///3333///ffff//9999///3333///fff'
  'f//9999///3333///ffff//9999///3333///ffff//9999///3333///ffff//9999///3333///ffff//9999/'
  '//3333///ffff//9999///3333///ffff//9999///3333///ffff//9999///333//+/E8A',
);

Future<Uint8List> _focusChart(int left, int top) async {
  final recorder = ui.PictureRecorder();
  final canvas = ui.Canvas(recorder)
    ..translate(-left.toDouble(), -top.toDouble());
  final paint = ui.Paint()..isAntiAlias = false;
  for (var row = 0; row < 3; row++) {
    for (var col = 0; col < 4; col++) {
      paint.color = (row + col).isEven
          ? const ui.Color(0xffd8ae6b)
          : const ui.Color(0xff385c73);
      canvas.drawRect(
        ui.Rect.fromLTWH(col * 2048.0, row * 2048.0, 2048, 2048),
        paint,
      );
    }
  }
  paint.color = const ui.Color(0xffffffff);
  for (var x = 4048; x < 4144; x += 2) {
    canvas.drawRect(ui.Rect.fromLTWH(x.toDouble(), 3024, 1, 96), paint);
  }
  final picture = recorder.endRecording();
  final image = await picture.toImage(1024, 1024);
  try {
    final bytes = await image.toByteData(format: ui.ImageByteFormat.png);
    return bytes!.buffer.asUint8List(bytes.offsetInBytes, bytes.lengthInBytes);
  } finally {
    image.dispose();
    picture.dispose();
  }
}

class FixtureSession extends AuthSession {
  @override
  Uri get origin => syntheticOrigin;
  @override
  String get subject => 'synthetic-subject';
  @override
  Future<bool> restore() async => true;
  @override
  Future<String> bearer(Uri recipient, {required int generation}) async {
    if (recipient.origin != origin.origin) {
      throw StateError('Unexpected fixture recipient');
    }
    return 'synthetic-test-only';
  }
}

const pairedCaptureName =
    'Checkerboard calibration photograph with an intentionally long filename.jpg';
const pairedRawName = 'Checkerboard calibration original.NEF';
const _pairedRawId = '40000000-0000-0000-0000-000000000001';

class SyntheticWorkspace {
  SyntheticWorkspace({required this.curator, this.pairedPhoto = false}) {
    for (final id in [photoId, rawId]) {
      state[id] = {
        'id': id,
        'revision': 1,
        'rating': 0,
        'label': null,
        'tags': [],
        'selection': 'Neutral',
        'policy': 'Delay',
        'delaySeconds': 3600,
        'releaseDueAt': '2026-01-02T13:00:00Z',
        'held': false,
        'state': curator ? 'CURATING' : 'RELEASED',
        'releasedAt': curator ? null : '2026-01-02T12:05:00Z',
      };
    }
  }

  final bool curator;
  final bool pairedPhoto;
  bool allowExport = false;
  bool member = true;
  final state = <String, Map<String, dynamic>>{};
  final writes = <({String operation, String id, int expectedRevision})>[];
  final downloads = <String>[];
  final focusCenters = <(int, int)>[];
  int largePreviews = 0;
  final unexpected = <String>[];
  final favorites = <String>{};
  bool failRefresh = false;

  CompanionApi connect(Uri origin, Future<String> Function(Uri) bearer) =>
      CompanionApi(origin, bearer, client: MockClient(_respond));

  Map<String, dynamic> capture(String id) {
    final jpeg = id == photoId;
    final paired = jpeg && pairedPhoto;
    final name = paired
        ? pairedCaptureName
        : jpeg
        ? 'Checkerboard.jpg'
        : 'Calibration.raw';
    return {
      'id': id,
      'displayName': name,
      'acceptedAt': '2026-01-02T12:00:00Z',
      'curation': state[id],
      'isFavorite': favorites.contains(id),
      'retention': {'captureRevision': 1, 'isFavorite': favorites.contains(id)},
      'assets': [
        {
          'id': jpeg ? _jpegAssetId : id,
          'displayName': name,
          'variant': jpeg ? 'JPEG' : 'RAW',
          'detectedMediaType': jpeg ? 'image/jpeg' : 'image/x-raw',
          'detectedRole': jpeg ? 'JPEG' : 'RAW',
          'isPrimary': true,
          if (paired) 'relatedAssetId': _pairedRawId,
        },
        if (paired)
          {
            'id': _pairedRawId,
            'displayName': pairedRawName,
            'variant': 'RAW',
            'detectedMediaType': 'image/x-nikon-nef',
            'detectedRole': 'RAW',
            'isPrimary': true,
            'relatedAssetId': _jpegAssetId,
          },
      ],
      'assetsAvailable': paired ? 2 : 1,
      'previewAssetId': jpeg ? _jpegAssetId : null,
      'source': {'name': 'Fixture camera'},
      'deliverySummary': {'confirmed': 0},
    };
  }

  Future<http.Response> _respond(http.Request request) async {
    final path = request.url.path;
    http.Response json(Object value, [int status = 200]) => http.Response(
      jsonEncode(value),
      status,
      headers: {'content-type': 'application/json'},
    );
    http.Response media(Uint8List bytes, String type) => http.Response.bytes(
      bytes,
      200,
      headers: {'content-type': type, 'content-length': '${bytes.length}'},
    );
    if (request.url.origin != syntheticOrigin.origin ||
        request.headers['authorization'] != 'Bearer synthetic-test-only') {
      unexpected.add('recipient or bearer');
      return json({}, 401);
    }
    if (path == '/workspaces') {
      return json({
        'incomplete': false,
        'items': [
          {
            'id': workspaceId,
            'name': 'Synthetic studio',
            'role': curator ? 'Curator' : 'Viewer',
          },
        ],
      });
    }
    if (request.headers['X-ShutterSpool-Workspace'] != workspaceId || !member) {
      return json({}, 403);
    }
    if (path == '/live/changes/negotiate') return json({}, 503);
    if (path == '/management/access') {
      return json({
        'role': curator ? 'Curator' : 'Viewer',
        'capabilities': {'canCurate': curator},
        'viewerPolicy': {'allowViewerJpegDownloadsAndSharing': allowExport},
      });
    }
    if (path == '/management/captures') {
      if (failRefresh) {
        return json({'errorCode': 'DEPENDENCY_UNAVAILABLE'}, 503);
      }
      return json({
        'items': state.keys.map(capture).toList(),
        'nextCursor': null,
      });
    }
    if (request.method == 'PUT' &&
        path == '/management/captures/$photoId/favorite') {
      if (!curator) return json({}, 403);
      final body = jsonDecode(request.body) as Map<String, dynamic>;
      if (body['expectedRevision'] != 1) return json({}, 409);
      if (body['isFavorite'] == true) {
        favorites.add(photoId);
      } else {
        favorites.remove(photoId);
      }
      return json({});
    }
    if (request.method == 'GET' &&
        state.containsKey(request.url.pathSegments.last) &&
        path.startsWith('/management/captures/')) {
      return json(capture(request.url.pathSegments.last));
    }
    if (path == '/media/previews/$photoId/focus') {
      final query = request.url.queryParameters;
      if (query['sourceAssetId'] != _jpegAssetId) return http.Response('', 404);
      final x = int.parse(query['x']!);
      final y = int.parse(query['y']!);
      focusCenters.add((x, y));
      final left = (8192 * x ~/ 10000 - 512).clamp(0, 8192 - 1024);
      final top = (6144 * y ~/ 10000 - 512).clamp(0, 6144 - 1024);
      return http.Response.bytes(
        await _focusChart(left, top),
        200,
        headers: {
          'content-type': 'image/png',
          'x-source-width': '8192',
          'x-source-height': '6144',
          'x-crop-left': '$left',
          'x-crop-top': '$top',
        },
      );
    }
    if (path == '/media/previews/$photoId/detail') {
      if (request.url.queryParameters['sourceAssetId'] != _jpegAssetId) {
        return http.Response('', 404);
      }
      if (request.url.queryParameters['maximumDimension'] == '4096') {
        largePreviews++;
        return media(_detail4096, 'image/webp');
      }
      return media(_detail2048, 'image/webp');
    }
    if (path.startsWith('/media/previews/$photoId/')) {
      return media(previewBytes, 'image/webp');
    }
    if (path.startsWith('/media/previews/$rawId/')) {
      return http.Response(
        '<svg xmlns="http://www.w3.org/2000/svg"/>',
        200,
        headers: {
          'content-type': 'image/svg+xml',
          'x-preview-state': 'pending',
        },
      );
    }
    if (path.startsWith('/media/captures/$photoId/downloads/')) {
      if (!curator && !allowExport) return json({}, 403);
      downloads.add(request.url.pathSegments.last);
      return media(jpegBytes, 'image/jpeg');
    }
    if (request.method == 'POST' &&
        path.startsWith('/management/captures/batch/')) {
      if (!curator) return json({}, 403);
      final operation = request.url.pathSegments.last;
      final results = <Map<String, dynamic>>[];
      for (final item
          in (jsonDecode(request.body)['items'] as List)
              .cast<Map<String, dynamic>>()) {
        final id = item['id'] as String;
        final current = state[id]!;
        final expected = item['expectedRevision'] as int;
        writes.add((operation: operation, id: id, expectedRevision: expected));
        if (expected != current['revision']) {
          results.add({
            'id': id,
            'status': 'conflict',
            'current': current,
            'errorCode': 'CAPTURE_REVISION_CONFLICT',
          });
          continue;
        }
        switch (operation) {
          case 'curation':
            current.addAll({
              'rating': item['rating'],
              'label': item['label'],
              'tags': item['tags'],
              'selection': switch (item['rating']) {
                -1 => 'Rejected',
                0 => 'Neutral',
                _ => 'Picked',
              },
            });
          case 'hold':
            current['held'] = true;
          case 'restore':
            current['held'] = current['policy'] == 'Manual';
          case 'release':
            current.addAll({
              'state': 'RELEASED',
              'releasedAt': '2026-01-02T12:10:00Z',
              'held': false,
            });
          default:
            throw StateError('Unexpected operation $operation');
        }
        current['revision'] = expected + 1;
        results.add({'id': id, 'status': 'committed', 'current': current});
      }
      return json({'items': results});
    }
    unexpected.add('${request.method} $path');
    return json({}, 404);
  }
}
