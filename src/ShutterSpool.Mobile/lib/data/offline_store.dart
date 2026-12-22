import 'dart:convert';

import 'package:crypto/crypto.dart';
import 'package:flutter/services.dart';

typedef OfflineIdentity = ({String origin, String issuer, String subject});
typedef OfflineScope = ({OfflineIdentity identity, String workspace});

class OfflinePolicy {
  const OfflinePolicy({
    required this.workspace,
    required this.requireUnlock,
    required this.checkedAt,
    required this.checksPending,
  });

  final Map<String, dynamic> workspace;
  final bool requireUnlock;
  final DateTime checkedAt;
  final bool checksPending;
}

class OfflineStore {
  const OfflineStore();

  static const _channel = MethodChannel('com.shutterspool.mobile/offline');
  static String _key(List<String> parts) =>
      sha256.convert(utf8.encode(jsonEncode(parts))).toString();

  Map<String, String> _account(OfflineIdentity id) => {
    'account': _key([id.origin, id.issuer, id.subject]),
  };

  Map<String, String> _scope(OfflineScope value) => {
    ..._account(value.identity),
    'scope': _key([
      value.identity.origin,
      value.identity.issuer,
      value.identity.subject,
      value.workspace,
    ]),
    'workspace': value.workspace,
  };

  Future<String?> selected(OfflineIdentity identity) =>
      _channel.invokeMethod<String>('selected', _account(identity));

  Future<void> forgetSelection(OfflineIdentity identity) =>
      _channel.invokeMethod<void>('forgetSelection', _account(identity));

  Future<void> retainWorkspaces(OfflineIdentity identity, List<String> ids) =>
      _channel.invokeMethod<void>('retainWorkspaces', {
        ..._account(identity),
        'ids': ids,
      });

  Future<void> lockIdentity(OfflineIdentity identity) =>
      _channel.invokeMethod<void>('lockIdentity', _account(identity));

  Future<void> signOut(OfflineIdentity identity) =>
      _channel.invokeMethod<void>('signOut', _account(identity));

  Future<void> removeWorkspace(OfflineScope scope) =>
      _channel.invokeMethod<void>('removeWorkspace', _scope(scope));

  Future<OfflinePolicy?> policy(OfflineScope scope) async {
    final value = await _channel.invokeMapMethod<String, dynamic>(
      'policy',
      _scope(scope),
    );
    if (value == null) return null;
    return OfflinePolicy(
      workspace:
          jsonDecode(value['workspace'] as String) as Map<String, dynamic>,
      requireUnlock: value['requireUnlock'] as bool,
      checkedAt: DateTime.fromMillisecondsSinceEpoch(
        value['checkedAt'] as int,
        isUtc: true,
      ),
      checksPending: value['checksPending'] as bool,
    );
  }

  Future<Map<String, dynamic>?> workspaceInfo(OfflineScope scope) async {
    final json = await _channel.invokeMethod<String>(
      'workspaceInfo',
      _scope(scope),
    );
    return json == null ? null : jsonDecode(json) as Map<String, dynamic>;
  }

  Future<bool> confirm(
    OfflineScope scope,
    Map<String, dynamic> workspace, {
    required bool? requireUnlock,
    required bool checkPhotos,
    required String visibility,
    required DateTime checkedAt,
  }) async => (await _channel.invokeMethod<bool>('confirm', {
    ..._scope(scope),
    'metadata': jsonEncode({'id': scope.workspace, 'name': workspace['name']}),
    'requireUnlock': requireUnlock,
    'checkPhotos': checkPhotos,
    'visibility': visibility,
    'checkedAt': checkedAt.millisecondsSinceEpoch,
  }))!;

  Future<List<String>> pendingChecks(OfflineScope scope) async =>
      (await _channel.invokeListMethod<String>(
        'pendingChecks',
        _scope(scope),
      ))!;

  Future<void> apply(OfflineScope scope, Map<String, String?> sources) =>
      _channel.invokeMethod<void>('apply', {
        ..._scope(scope),
        'sources': sources,
      });

  Future<List<Map<String, dynamic>>> photos(OfflineScope scope) async {
    final rows = await _channel.invokeListMethod<String>(
      'photos',
      _scope(scope),
    );
    return [for (final row in rows!) jsonDecode(row) as Map<String, dynamic>];
  }

  Future<Uint8List?> read(
    OfflineScope scope,
    String id, {
    required String source,
    required bool best,
    String minimumRendition = 'grid',
  }) => _channel.invokeMethod<Uint8List>('read', {
    ..._scope(scope),
    'id': id,
    'source': source,
    'best': best,
    'minimumRendition': minimumRendition,
  });

  Future<void> touch(OfflineScope scope, String id, String source) =>
      _channel.invokeMethod<void>('touch', {
        ..._scope(scope),
        'id': id,
        'source': source,
      });

  Future<void> admit(
    OfflineScope scope,
    Map<String, dynamic> capture,
    String source,
    String rendition,
    Uint8List bytes,
  ) {
    final state = capture['curation'] as Map?;
    final metadata = {
      'id': capture['id'],
      'displayName': capture['displayName'],
      'previewAssetId': source,
      'offlinePreviewSourceAssetId': source,
      'acceptedAt': capture['acceptedAt'],
      'isFavorite':
          capture['retention']?['isFavorite'] ?? capture['isFavorite'],
      'curation': {
        for (final key in ['rating', 'held', 'releasedAt', 'releaseDueAt'])
          key: state?[key],
      },
    };
    return _channel.invokeMethod<void>('admit', {
      ..._scope(scope),
      'id': capture['id'],
      'metadata': jsonEncode(metadata),
      'source': source,
      'rendition': rendition,
      'bytes': bytes,
    });
  }

  Future<int> budget() async => (await _channel.invokeMethod<int>('budget'))!;
  Future<void> setBudget(int mib) =>
      _channel.invokeMethod<void>('setBudget', {'mib': mib});
  Future<void> clear() => _channel.invokeMethod<void>('clear');
  Future<bool> unlock() async {
    try {
      return await _channel.invokeMethod<bool>('unlock') == true;
    } on PlatformException {
      return false;
    } on MissingPluginException {
      return false;
    }
  }
}
