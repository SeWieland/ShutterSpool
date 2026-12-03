import 'dart:convert';
import 'dart:typed_data';

import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:shutterspool_mobile/auth/auth_session.dart';
import 'package:shutterspool_mobile/data/api.dart';

const workspaceId = '81000000-0000-4000-8000-000000000001';
const photoId = '82000000-0000-4000-8000-000000000001';
const rawId = '82000000-0000-4000-8000-000000000002';
final syntheticOrigin = Uri.https('synthetic.example.invalid');

// A 16 × 12 checkerboard encoded as WebP and JPEG, without camera metadata.
final previewBytes = base64Decode(
  'UklGRioAAABXRUJQVlA4TB4AAAAvD8ACAA/w1Nx/Zd+DbP7DAwKBBGF/yyVyiOh/Tgw=',
);
final jpegBytes = base64Decode(
  '/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAYEBQYFBAYGBQYHBwYIChAKCgkJChQODwwQFxQYGBcUFhYaHSUfGhsjHBYWICwgIyYnKSopGR8tMC0oMCUoKSj/2wBDAQcHBwoIChMKChMoGhYaKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCj/wAARCAAMABADASIAAhEBAxEB/8QAFQABAQAAAAAAAAAAAAAAAAAAAAP/xAAgEAAABAYDAAAAAAAAAAAAAAAAERKDBxQxNkVhZJLC/8QAFQEBAQAAAAAAAAAAAAAAAAAAAgT/xAAeEQABAwUBAQAAAAAAAAAAAAASEyJBAAMRMWFyMv/aAAwDAQACEQMRAD8ArfPBk3Vr6kSN1C+eDJurX1IkbqETsa74CJ2Nd8CSw9JJpEMhj69F3UU7zFFHDgoLOvI83Nf/2Q==',
);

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
          'id': id,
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
            'relatedAssetId': id,
          },
      ],
      'assetsAvailable': paired ? 2 : 1,
      'previewAssetId': jpeg ? id : null,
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
