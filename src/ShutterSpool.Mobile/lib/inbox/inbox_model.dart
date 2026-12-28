import 'dart:async';
import 'dart:convert';
import 'dart:ui' show Image, Size;

import 'package:flutter/foundation.dart';

import '../data/api.dart';
import '../data/offline_store.dart';

typedef Json = Map<String, dynamic>;

enum _PreviewRendition { grid, detail, inspection }

typedef _PreviewKey = ({
  String id,
  _PreviewRendition rendition,
  String? sourceAssetId,
});

String? previewSourceId(Json capture) {
  if (capture['offlinePreviewSourceAssetId'] case final String id) return id;
  if (capture['previewAssetId'] case final String id) return id;
  for (final asset in capture['assets'] as List? ?? const []) {
    if (asset is Map &&
        asset['isPrimary'] == true &&
        asset['variant'] == 'JPEG') {
      if (asset['id'] case final String id) return id;
    }
  }
  return null;
}

bool previewWithdrawn(Json capture) {
  final retention = capture['retention'];
  final source = previewSourceId(capture);
  return switch (retention?['disposition']) {
    'trash' || 'purging' || 'purged' => true,
    _ =>
      source != null &&
          (retention?['availableOriginals'] as List? ?? const []).any(
            (original) =>
                original is Map &&
                original['assetId'] == source &&
                original['state'] != 'available',
          ),
  };
}

bool captureIsFavorite(Json capture) =>
    capture['retention']?['isFavorite'] as bool? ??
    capture['isFavorite'] == true;

class InboxModel extends ChangeNotifier {
  InboxModel(this.api, {this.offlineStore, this.identity});

  final CompanionApi api;
  final OfflineStore? offlineStore;
  final OfflineIdentity? identity;
  bool offline = false;
  bool offlineLocked = false;
  bool photoChecksIncomplete = false;
  DateTime? lastWorkspaceCheck;
  int offlineLimitMiB = 250;
  bool _admitting = false;
  bool _concealEdits = false;
  Object? _editScope;
  bool _requireUnlock = false;
  bool unlockUnavailable = false;
  bool offlineStorageUnavailable = false;
  bool get needsDeviceUnlock =>
      offline &&
      offlineLocked &&
      _requireUnlock &&
      !_unlocking &&
      unlockUnavailable &&
      !offlineStorageUnavailable;
  Completer<void>? _photoCheck;
  Set<String> get selected => _concealEdits ? const {} : _selected;
  Map<String, Json> get drafts => _concealEdits ? const {} : _drafts;
  Map<String, String> get outcomes => _concealEdits ? const {} : _outcomes;
  bool _unlocking = false;
  bool _offlineEstablished = false;
  int _offlineGeneration = 0;
  int _observation = 0;
  final _decisions = <String, ({int order, String? source})>{};
  var _frames = Expando<({int generation, _PreviewKey key, bool stored})>();
  OfflineScope? get _scope => switch ((identity, workspaceId)) {
    (final identity?, final workspace?) => (
      identity: identity,
      workspace: workspace,
    ),
    _ => null,
  };
  bool get canBrowse => active && (access != null || offline && !offlineLocked);
  List<Json> workspaces = [];
  List<Json> items = [];
  Json? workspace;
  Json? detail;
  Json? access;
  final _selected = <String>{};
  final _drafts = <String, Json>{};
  final _outcomes = <String, String>{};
  final _favoriteMessages = <String, String>{};
  final _uncertainFavorites = <String, bool>{};
  final previews = <String, Uint8List>{};
  bool discoveryIncomplete = false;
  bool live = false;
  bool active = true;
  String? cursor;
  String? openId;
  String filter = 'all';
  int previewEpoch = 0;
  int previewRevision = 0;
  final _previewRevisions = <String, int>{};
  final _decodedFrames = <(Uint8List, bool), Image>{};
  int _decodedBytes = 0;

  static const _reauthorization = Duration(seconds: 55);
  static const _pollInterval = Duration(seconds: 40);
  static const _retryDelays = [
    Duration(milliseconds: 500),
    Duration(seconds: 1),
    Duration(seconds: 2),
  ];
  static const _previewBudget = 24 * 1024 * 1024;
  final _draftBase = <String, int>{};
  final _unfinishedTags = <String, String>{};
  final _pending = <String, _PendingChange>{};
  final _previewStates = <String, String>{};
  final _previewLoads = <_PreviewKey, _PreviewLoad>{};
  var _byId = <String, Json>{};
  int _authorizationGeneration = 0;
  bool _exportAuthorized = false;
  bool _freshWakePreviews = false;
  int _pages = 1;
  bool _disposed = false;
  bool _discovered = false;
  bool _again = false;
  String? _notice;
  String? _accessProblem;
  String? _pagingProblem;
  Completer<void>? _discovery;
  Completer<void>? _refresh;
  Completer<void>? _detailRead;
  Completer<void>? _mutation;
  var _previewScope = Completer<void>();
  var _inspectionPreviewScope = Completer<void>();
  (String, String, Size)? _focusSource;
  _PreviewKey? _rejectedInspection;
  final _rejectedPreviews = <String, ({String source, int revision})>{};
  var _previewSlot = Completer<void>();
  Timer? _periodic;
  Timer? _captureHints;
  Timer? _expiry;
  Timer? _renewal;
  Timer? _wakeRetry;
  int? _wakeAttempt;
  int _previewRequests = 0;

  int get authorizationGeneration => _authorizationGeneration;
  bool get busy =>
      _discovery != null ||
      _refresh != null ||
      _mutation != null ||
      _wakeRetry != null;
  bool get canCurate => access?['capabilities']?['canCurate'] == true;
  bool get canAutoPage =>
      canBrowse &&
      !offline &&
      !busy &&
      cursor != null &&
      _pagingProblem == null;
  bool get canExport =>
      canCurate ||
      access?['viewerPolicy']?['allowViewerJpegDownloadsAndSharing'] == true;
  bool get canJoin => _discovered && !discoveryIncomplete && workspaces.isEmpty;
  String? get workspaceId => workspace?['id'] as String?;
  String? get message => _accessProblem ?? _pagingProblem ?? _notice;
  Json? captureFor(String id) =>
      openId == id && detail != null ? detail : _byId[id];

  Json? displayPhoto(String id) {
    if (!canBrowse || offlineLocked || openId != id) return null;
    final row = captureFor(id);
    return row != null && _currentRow(row) ? row : null;
  }

  String? adjacentCapture(String id, int direction) {
    final position = items.indexWhere((item) => item['id'] == id);
    final next = position + direction;
    return position >= 0 && next >= 0 && next < items.length
        ? items[next]['id'] as String
        : null;
  }

  bool canPageForAdjacent(String id, int direction) =>
      canAutoPage && (direction > 0 || !items.any((item) => item['id'] == id));

  Future<String?> pageForAdjacent(String id, int direction) async {
    final workspace = workspaceId;
    final queryFilter = filter;
    final epoch = previewEpoch;
    // One page can locate a displaced photograph and another its neighbor.
    for (
      var pages = 0;
      pages < 2 && canPageForAdjacent(id, direction);
      pages++
    ) {
      final previous = cursor;
      await loadMore();
      if (workspaceId != workspace ||
          filter != queryFilter ||
          previewEpoch != epoch ||
          displayPhoto(id) == null) {
        return null;
      }
      if (adjacentCapture(id, direction) case final next?) return next;
      if (cursor == previous) break;
    }
    return null;
  }

  int previewVersion(String id, bool detail) =>
      _previewRevisions['$id/$detail'] ?? 0;

  String _previewCacheKey(Json row, bool detail) {
    final id = row['id'];
    final source = previewSourceId(row);
    return source == null ? '$id/$detail' : '$id/$detail/$source';
  }

  Uint8List? cachedPreview(Json row, {required bool detail}) {
    if (!canBrowse ||
        offlineLocked ||
        previewWithdrawn(row) ||
        !_currentRow(row)) {
      return null;
    }
    return previews[_previewCacheKey(row, detail)] ??
        (detail ? previews[_previewCacheKey(row, false)] : null);
  }

  Image? decodedPreview(Uint8List bytes, bool detail) {
    final key = (bytes, detail);
    final image = _decodedFrames.remove(key);
    if (image == null) return null;
    _decodedFrames[key] = image;
    return image.clone();
  }

  void rememberDecodedPreview(Uint8List bytes, bool detail, Image image) {
    if (!previews.containsValue(bytes)) return;
    final key = (bytes, detail);
    if (_decodedFrames.containsKey(key)) return;
    final length = image.width * image.height * 4;
    if (length > _previewBudget) return;
    while (_decodedBytes + length > _previewBudget) {
      final oldest = _decodedFrames.remove(_decodedFrames.keys.first)!;
      _decodedBytes -= oldest.width * oldest.height * 4;
      oldest.dispose();
    }
    _decodedFrames[key] = image.clone();
    _decodedBytes += length;
  }

  void _forgetDecodedPreview(Uint8List bytes) {
    if (previews.containsValue(bytes)) return;
    for (final detail in [false, true]) {
      final image = _decodedFrames.remove((bytes, detail));
      if (image == null) continue;
      _decodedBytes -= image.width * image.height * 4;
      image.dispose();
    }
  }

  void captureChanged() {
    _captureHints ??= Timer(const Duration(milliseconds: 150), () {
      _captureHints = null;
      unawaited(refresh());
    });
  }

  void previewReady(String capture, String source, String profile) {
    final detail = profile == 'detail';
    if (!canBrowse || offline || (!detail && profile != 'grid')) return;
    final row = detail ? this.detail : _byId[capture];
    if (row == null ||
        row['id'] != capture ||
        !_currentRow(row) ||
        previewWithdrawn(row) ||
        previewSourceId(row) != source) {
      return;
    }
    final key = _previewCacheKey(row, detail);
    if (previews.containsKey(key)) return;
    final rendition = detail
        ? _PreviewRendition.detail
        : _PreviewRendition.grid;
    for (final entry in _previewLoads.entries) {
      if (entry.key.id == capture &&
          entry.key.rendition == rendition &&
          entry.key.sourceAssetId == source) {
        entry.value.readyHint = true;
        return;
      }
    }
    if (_previewStates.remove(key) == null) return;
    _bumpPreviewVersion('$capture/$detail');
    _notify();
  }

  String? favoriteMessage(String id) =>
      _concealEdits ? null : _favoriteMessages[id];
  bool favoriteNeedsRefresh(String id) =>
      !_concealEdits && _uncertainFavorites.containsKey(id);
  bool canFavorite(String id) =>
      active &&
      canCurate &&
      !busy &&
      !_uncertainFavorites.containsKey(id) &&
      captureFor(id)?['retention']?['captureRevision'] is int;

  Future<void> setFavorite(String id, bool value) => setFavorites([id], value);

  Future<void> setFavorites(List<String> ids, bool value) async {
    if (!ids.every(canFavorite)) return;
    final revisions = {
      for (final id in ids)
        if (captureIsFavorite(captureFor(id)!) != value)
          id: captureFor(id)!['retention']['captureRevision'] as int,
    };
    if (revisions.isEmpty) return;
    final workspace = workspaceId!;
    final run = _mutation = Completer<void>();
    try {
      for (final entry in revisions.entries) {
        final id = entry.key;
        _favoriteMessages[id] = 'Saving Favorite…';
        _notice = _favoriteMessages[id];
        _uncertainFavorites[id] = value;
        _notify();
        try {
          await api.json(
            'PUT',
            '/management/captures/$id/favorite',
            workspace: workspace,
            body: {'expectedRevision': entry.value, 'isFavorite': value},
            abortTrigger: run.future,
          );
        } catch (error) {
          if (!identical(_mutation, run)) return;
          if (_scope != null && _offlineFailure(error)) {
            await _enterOffline();
            return;
          }
          if (error is ApiFailure && error.accessUnavailable) {
            _clearPrivate();
            _accessProblem = error.toString();
            _notify();
            return;
          }
          // A lost response can follow a committed write. The reread decides.
        }
        if (!identical(_mutation, run)) return;
        _favoriteMessages[id] = 'Checking current Favorite status…';
        _notice = _favoriteMessages[id];
      }
    } finally {
      if (identical(_mutation, run)) {
        _mutation = null;
        run.complete();
        _notify();
        await refresh();
      }
    }
  }

  void _notify() {
    if (!_disposed) notifyListeners();
  }

  void setLive(bool value) {
    if (live == value) return;
    live = value;
    _notify();
  }

  Future<T?> _stored<T>(
    Future<T> Function(OfflineStore store) operation,
  ) async {
    final store = offlineStore;
    if (store == null) return null;
    try {
      return await operation(store);
    } on Exception {
      return null;
    }
  }

  Future<void> _recordAccess(
    Json result,
    Completer<void> run, {
    required bool startChecks,
  }) async {
    final scope = _scope;
    if (scope == null || offlineStore == null) return;
    final checkedAt = DateTime.now().toUtc();
    lastWorkspaceCheck = checkedAt;
    final requireUnlock =
        result['viewerPolicy']?['requireDeviceUnlockForOfflineBrowsing'];
    _admitting = false;
    if (_concealEdits &&
        _editScope != null &&
        _editScope != _mediaScope(result)) {
      _forgetAllEdits();
    }
    final previous = access;
    final workspaceInfo = workspace!;
    if (offline ||
        previous != null && _mediaScope(previous) != _mediaScope(result)) {
      _cancelPhotoCheck();
      // Cover previous pixels before applying a newly learned policy or narrower scope.
      _offlineGeneration++;
      offline = false;
      _offlineEstablished = false;
      unlockUnavailable = false;
      offlineStorageUnavailable = false;
      offlineLocked = true;
      _unlocking = false;
      _authorizationGeneration++;
      _detailRead?.complete();
      _detailRead = null;
      access = null;
      items = [];
      detail = null;
      _byId = {};
      workspace = {'id': scope.workspace};
      _invalidatePreviews();
      _notify();
    }
    if (!identical(_refresh, run)) return;
    final pending = await _stored(
      (store) => store.confirm(
        scope,
        workspaceInfo,
        requireUnlock: requireUnlock is bool ? requireUnlock : null,
        visibility: _mediaVisibility(result),
        checkedAt: checkedAt,
        checkPhotos: startChecks,
      ),
    );
    if (!identical(_refresh, run)) return;
    _admitting = requireUnlock is bool && pending != null;
    photoChecksIncomplete = pending ?? true;
  }

  static String _mediaVisibility(Json access) => jsonEncode([
    access['membershipId'],
    access['role'] == 'Viewer',
    access['role'] == 'Viewer' &&
        access['viewerPolicy']?['includeUnreleased'] == true,
  ]);

  Future<bool> _observe(Map<String, String?> sources, int order) async {
    final scope = _scope;
    if (scope == null || offlineStore == null || sources.isEmpty) return true;
    final decisions = <String, String?>{};
    final withdrawn = <String>{};
    for (final entry in sources.entries) {
      final previous = _decisions[entry.key];
      if (previous != null && previous.order > order) continue;
      _decisions[entry.key] = (order: order, source: entry.value);
      decisions[entry.key] = entry.value;
      final shown = captureFor(entry.key);
      if (shown != null &&
          shown['offlinePreviewSourceAssetId'] != entry.value) {
        _byId.remove(entry.key);
        items = items.where((photo) => photo['id'] != entry.key).toList();
        if (openId == entry.key) {
          detail = null;
          _resetInspectionPreview();
        }
        withdrawn.add(entry.key);
      }
    }
    if (withdrawn.isNotEmpty) {
      _authorizationGeneration++;
      _previewLoads.removeWhere((key, load) {
        if (!withdrawn.contains(key.id)) return false;
        load.cancel.complete();
        return true;
      });
      _prunePreviewCache();
      _notify();
    }
    if (decisions.isEmpty) return true;
    final applied = await _stored((store) async {
      await store.apply(scope, decisions);
      return true;
    });
    if (applied != true && _scope == scope) _admitting = false;
    return applied == true;
  }

  Future<bool> _observeRows(List<Json> rows, int order) => _observe({
    for (final row in rows)
      if (row.containsKey('offlinePreviewSourceAssetId'))
        row['id'] as String: row['offlinePreviewSourceAssetId'] as String?,
  }, order);

  bool _currentRow(Json row) {
    final decision = _decisions[row['id']];
    return decision == null ||
        !row.containsKey('offlinePreviewSourceAssetId') ||
        decision.source == row['offlinePreviewSourceAssetId'];
  }

  Future<void> _checkRemaining() async {
    final scope = _scope;
    if (_photoCheck != null ||
        !photoChecksIncomplete ||
        !_admitting ||
        scope == null ||
        access == null) {
      return;
    }
    final run = _photoCheck = Completer<void>();
    try {
      while (identical(_photoCheck, run)) {
        final ids = await _stored((store) => store.pendingChecks(scope));
        if (!identical(_photoCheck, run) || ids == null) return;
        if (ids.isEmpty) {
          photoChecksIncomplete = false;
          _notify();
          return;
        }
        final order = ++_observation;
        final response = await api.json(
          'POST',
          '/management/captures/offline-preview-access',
          workspace: scope.workspace,
          body: {'captureIds': ids},
          abortTrigger: run.future,
        );
        if (!identical(_photoCheck, run)) return;
        final decisions = <String, String?>{};
        final items = response['items'];
        if (items is! List) return;
        for (final item in items) {
          if (item is! Json || !item.containsKey('sourceAssetId')) continue;
          final id = item['captureId'];
          final source = item['sourceAssetId'];
          if (id is String &&
              ids.contains(id) &&
              (source == null || source is String)) {
            decisions[id] = source as String?;
          }
        }
        if (!await _observe(decisions, order) ||
            decisions.length != ids.length) {
          return;
        }
      }
    } on ApiFailure catch (error) {
      if (identical(_photoCheck, run) && error.status == 403) {
        await workspaceDenied(scope.workspace);
      }
    } on Exception {
      // The next foreground check retries outstanding IDs without interrupting the live page.
    } finally {
      if (identical(_photoCheck, run)) _cancelPhotoCheck();
    }
  }

  void _cancelPhotoCheck() {
    _photoCheck?.complete();
    _photoCheck = null;
  }

  Future<void> _enterOffline({bool retryStorage = false}) async {
    final scope = _scope;
    final store = offlineStore;
    if (scope == null || store == null || !active) return;
    if (offline && _offlineEstablished && !retryStorage) return;
    _authorizationGeneration++;
    _exportAuthorized = false;
    _expiry?.cancel();
    _concealEdits = true;
    _hidePrivate();
    _notice = null;
    final generation = ++_offlineGeneration;
    offline = true;
    offlineLocked = true;
    _offlineEstablished = false;
    _requireUnlock = false;
    _unlocking = false;
    unlockUnavailable = false;
    offlineStorageUnavailable = false;
    _admitting = false;
    workspace = {'id': scope.workspace};
    workspaces = [];
    _notify();
    try {
      final policy = await store.policy(scope);
      if (generation != _offlineGeneration) return;
      if (policy == null) {
        offline = false;
        offlineLocked = false;
        openId = null;
        _accessProblem = 'Connect to confirm workspace access.';
        _notify();
        return;
      }
      lastWorkspaceCheck = policy.checkedAt;
      _offlineEstablished = true;
      _requireUnlock = policy.requireUnlock;
      photoChecksIncomplete = policy.checksPending;
      if (_requireUnlock) {
        await unlockOffline();
      } else {
        await _loadOffline(scope, generation);
      }
    } on Exception {
      _localReadFailed(generation);
    }
  }

  void _localReadFailed(int generation) {
    if (generation != _offlineGeneration) return;
    offlineStorageUnavailable = true;
    _notify();
  }

  Future<void> retryOfflineStorage() async {
    if (offline && offlineStorageUnavailable) {
      await _enterOffline(retryStorage: true);
    }
  }

  Future<void> unlockOffline() async {
    final scope = _scope;
    if (scope == null ||
        !active ||
        !offline ||
        !_offlineEstablished ||
        !_requireUnlock ||
        !offlineLocked ||
        _unlocking ||
        offlineStorageUnavailable) {
      return;
    }
    final generation = _offlineGeneration;
    _unlocking = true;
    unlockUnavailable = false;
    _notify();
    try {
      final unlocked = await offlineStore!.unlock();
      if (generation != _offlineGeneration) return;
      if (unlocked) {
        await _loadOffline(scope, generation);
      } else {
        unlockUnavailable = true;
      }
    } on Exception {
      if (generation == _offlineGeneration) unlockUnavailable = true;
    } finally {
      if (generation == _offlineGeneration) {
        _unlocking = false;
        _notify();
      }
    }
  }

  Future<void> _loadOffline(OfflineScope scope, int generation) async {
    try {
      final information = await offlineStore!.workspaceInfo(scope);
      if (generation != _offlineGeneration) return;
      if (information == null) {
        _localReadFailed(generation);
        return;
      }
      final photos = await offlineStore!.photos(scope);
      if (generation != _offlineGeneration) return;
      workspace = information;
      items = photos.where((row) {
        final rejected = _rejectedPreviews[row['id']];
        return rejected == null ||
            rejected.source != row['offlinePreviewSourceAssetId'];
      }).toList();
      _byId = {for (final row in items) row['id'] as String: row};
      detail = _byId[openId];
      if (detail == null) openId = null;
      offlineLocked = false;
      offlineStorageUnavailable = false;
      _accessProblem = null;
      _pagingProblem = null;
      _notify();
    } on Exception {
      _localReadFailed(generation);
    }
  }

  Future<void> clearOfflinePhotos() async {
    final generation = ++_offlineGeneration;
    if (offline) {
      _hidePrivate();
      openId = null;
      offlineLocked = true;
      _offlineEstablished = false;
      _notify();
    }
    try {
      await offlineStore?.clear();
    } finally {
      if (!_disposed && generation == _offlineGeneration && offline && active) {
        await _enterOffline(retryStorage: true);
      }
    }
  }

  Future<void> setOfflineLimitMiB(int mib) async {
    final store = offlineStore;
    if (store == null) return;
    final generation = ++_offlineGeneration;
    final shown = offline && !offlineLocked;
    if (shown) {
      offlineLocked = true;
      unlockUnavailable = false;
      workspace = {'id': workspaceId};
      items = [];
      detail = null;
      _byId = {};
      _invalidatePreviews();
      _notify();
    }
    try {
      await store.setBudget(mib);
      offlineLimitMiB = mib;
    } finally {
      if (shown && offline && generation == _offlineGeneration) {
        await _loadOffline(_scope!, generation);
      }
      _notify();
    }
  }

  Future<void> admitDisplayed(
    String id,
    Uint8List bytes, {
    bool detail = false,
    bool inspection = false,
    required String sourceAssetId,
  }) async {
    final scope = _scope;
    final row = captureFor(id);
    final frame = _frames[bytes];
    final rendition = inspection
        ? _PreviewRendition.inspection
        : detail
        ? _PreviewRendition.detail
        : _PreviewRendition.grid;
    if (scope == null ||
        row == null ||
        !canBrowse ||
        frame == null ||
        frame.generation != _offlineGeneration ||
        frame.key.id != id ||
        frame.key.sourceAssetId != sourceAssetId ||
        _rejectedPreviews[id]?.source == sourceAssetId ||
        (frame.key.rendition != rendition &&
            !(detail && frame.key.rendition == _PreviewRendition.grid)) ||
        row['offlinePreviewSourceAssetId'] != sourceAssetId ||
        !_currentRow(row)) {
      return;
    }
    try {
      if (offline || frame.stored) {
        await offlineStore!.touch(scope, id, sourceAssetId);
      } else if (_admitting) {
        await offlineStore!.admit(
          scope,
          row,
          sourceAssetId,
          frame.key.rendition.name,
          bytes,
        );
      }
    } on Exception {
      // Device space is optional for connected browsing.
    }
  }

  Future<void> discover({bool initiallyOffline = false}) async {
    if (!active || _disposed || _discovery != null) return;
    final run = _discovery = Completer<void>();
    _accessProblem = null;
    _notify();
    String? saved;
    try {
      if (identity case final identity?) {
        saved = await _stored<String?>((store) => store.selected(identity));
        if (!identical(_discovery, run)) return;
        offlineLimitMiB =
            await _stored((store) => store.budget()) ?? offlineLimitMiB;
        if (!identical(_discovery, run)) return;
      }
      if (initiallyOffline) throw const ApiFailure(0);
      final result = await api.json(
        'GET',
        '/workspaces',
        abortTrigger: run.future,
      );
      if (!identical(_discovery, run)) return;
      workspaces = (result['items'] as List).cast<Json>();
      _discovered = true;
      discoveryIncomplete = result['incomplete'] != false;
      if (discoveryIncomplete) {
        _accessProblem = 'Workspace discovery is incomplete. Retry before choosing a workspace.';
        if (saved != null && workspace == null) {
          await _restoreOffline(saved);
        } else if (workspace == null) {
          _retryDiscovery();
        }
      } else {
        final current = workspaceId;
        if (current != null && !workspaces.any((row) => row['id'] == current)) {
          leaveWorkspace();
        }
        if (identity case final identity?) {
          await _stored(
            (store) => store.retainWorkspaces(
              identity,
              workspaces.map((row) => row['id'] as String).toList(),
            ),
          );
          if (!identical(_discovery, run)) return;
        }
        final previous = workspaces
            .where((row) => row['id'] == saved)
            .firstOrNull;
        if (workspace == null &&
            (previous != null || saved == null && workspaces.length == 1)) {
          await _choose(
            previous ?? workspaces.single,
            forgetSelection: previous == null,
          );
        }
      }
    } catch (error) {
      if (identical(_discovery, run)) {
        discoveryIncomplete = true;
        _accessProblem = 'Workspaces could not be loaded. Please retry.';
        if (saved != null && workspace == null && _offlineFailure(error)) {
          await _restoreOffline(saved);
        } else if (_offlineFailure(error)) {
          _retryDiscovery();
        }
      }
    } finally {
      if (identical(_discovery, run)) {
        _discovery = null;
        run.complete();
        _notify();
      }
    }
  }

  void _retryDiscovery() {
    _periodic?.cancel();
    _periodic = Timer.periodic(_pollInterval, (_) => unawaited(discover()));
  }

  Future<void> _restoreOffline(String id) async {
    workspace = {'id': id};
    _startForegroundChecks();
    await _enterOffline();
  }

  Future<void> choose(Json choice) => _choose(choice, forgetSelection: true);

  Future<void> _choose(Json choice, {required bool forgetSelection}) async {
    if (discoveryIncomplete || !active || _disposed) return;
    _leaveWorkspace(forgetSelection: forgetSelection);
    workspace = choice;
    _startForegroundChecks();
    await refresh();
  }

  void leaveWorkspace() => _leaveWorkspace(forgetSelection: true);

  void _leaveWorkspace({required bool forgetSelection}) {
    final account = identity;
    if (forgetSelection && account != null) {
      unawaited(_stored((store) => store.forgetSelection(account)));
    }
    _periodic?.cancel();
    _expiry?.cancel();
    workspace = null;
    filter = 'all';
    _pages = 1;
    _notice = null;
    _accessProblem = null;
    offline = false;
    offlineLocked = false;
    _offlineEstablished = false;
    _admitting = false;
    _offlineGeneration++;
    _decisions.clear();
    _rejectedPreviews.clear();
    lastWorkspaceCheck = null;
    photoChecksIncomplete = false;
    _clearPrivate();
    _notify();
  }

  void foreground(bool value) {
    if (active == value || _disposed) return;
    active = value;
    if (!value) {
      _offlineGeneration++;
      _unlocking = false;
      _offlineEstablished = false;
      unlockUnavailable = false;
      offlineStorageUnavailable = false;
      if (offline) {
        offlineLocked = true;
        workspace = {'id': workspaceId};
      }
      _periodic?.cancel();
      _expiry?.cancel();
      _hidePrivate();
    } else if (workspaceId != null) {
      _wakeAttempt = 0;
      _accessProblem = null;
      _startForegroundChecks();
      unawaited(refresh());
    } else {
      unawaited(discover());
    }
    _notify();
  }

  void _startForegroundChecks() {
    _periodic?.cancel();
    _periodic = Timer.periodic(_pollInterval, (_) {
      if (_wakeAttempt == null) {
        unawaited(_refreshInbox(retryScopeChange: true, renewOnly: live));
      }
    });
    if (_wakeAttempt == null) _armExpiry();
  }

  void _armExpiry() {
    _expiry?.cancel();
    _expiry = Timer(_reauthorization, _expire);
  }

  void _expire() {
    if (offlineStore != null && _scope != null && active) {
      unawaited(_enterOffline());
      return;
    }
    _clearPrivate();
    _accessProblem = 'Access could not be re-established. Refresh to continue.';
    _notify();
  }

  void _hidePrivate() {
    _captureHints?.cancel();
    _captureHints = null;
    _cancelPhotoCheck();
    _discovery?.complete();
    _discovery = null;
    _cancelRefresh();
    _detailRead?.complete();
    _detailRead = null;
    // A submitted write may still have reached the server. Reconcile it on return.
    _mutation?.complete();
    _mutation = null;
    access = null;
    live = false;
    detail = null;
    items = [];
    _byId = {};
    cursor = null;
    _pagingProblem = null;
    _invalidatePreviews();
  }

  void _clearPrivate() {
    _authorizationGeneration++;
    _exportAuthorized = false;
    _expiry?.cancel();
    _hidePrivate();
    _notice = null;
    openId = null;
    _forgetAllEdits();
  }

  void _forgetAllEdits() {
    _editScope = null;
    _selected.clear();
    _drafts.clear();
    _draftBase.clear();
    _unfinishedTags.clear();
    _outcomes.clear();
    _favoriteMessages.clear();
    _uncertainFavorites.clear();
    _pending.clear();
  }

  void _cancelRefresh() {
    _refresh?.complete();
    _refresh = null;
    _renewal?.cancel();
    _renewal = null;
    _wakeRetry?.cancel();
    _wakeRetry = null;
    _wakeAttempt = null;
    _again = false;
  }

  Future<void> refresh() => _refreshInbox(retryScopeChange: true);

  Future<Json> _readAccess(
    String id,
    Completer<void> run, {
    bool startChecks = false,
  }) async {
    final result = await api.json(
      'GET',
      '/management/access',
      workspace: id,
      abortTrigger: run.future,
    );
    if (identical(_refresh, run)) {
      await _recordAccess(result, run, startChecks: startChecks);
    }
    return result;
  }

  // Capture and preview reads all require Member. Curation/export denials have narrower meanings.
  Future<bool> _handleMemberReadFailure(Object error) async {
    final scope = _scope;
    if (scope == null || offlineStore == null) return false;
    if (error is ApiFailure && error.status == 403) {
      await workspaceDenied(scope.workspace);
      return true;
    }
    if (!_offlineFailure(error)) return false;
    await _enterOffline();
    return true;
  }

  Future<void> workspaceDenied(String workspaceId) async {
    if (_disposed || this.workspaceId != workspaceId) return;
    final scope = _scope;
    _offlineGeneration++;
    _admitting = false;
    offline = false;
    offlineLocked = false;
    _offlineEstablished = false;
    lastWorkspaceCheck = null;
    photoChecksIncomplete = false;
    _clearPrivate();
    workspace = null;
    workspaces = workspaces.where((row) => row['id'] != workspaceId).toList();
    discoveryIncomplete = true;
    _periodic?.cancel();
    _accessProblem = const ApiFailure(403).toString();
    _notify();
    if (scope != null) await _stored((store) => store.removeWorkspace(scope));
  }

  static Object _mediaScope(Json access) {
    final role = access['role'];
    final policy = role == 'Viewer' ? access['viewerPolicy'] : null;
    return (
      access['membershipId'],
      access['revision'],
      role,
      access['capabilities']?['canCurate'],
      policy?['includeUnreleased'],
      policy?['revision'],
    );
  }

  Future<void> _refreshInbox({
    required bool retryScopeChange,
    bool renewOnly = false,
  }) async {
    final id = workspaceId;
    if (!active || id == null || _disposed) return;
    if (_refresh != null || _mutation != null) {
      _again = true;
      return;
    }
    _wakeRetry?.cancel();
    _wakeRetry = null;
    final run = _refresh = Completer<void>();
    // Measure freshness from the first request in the page set.
    late final Timer validity;
    validity = _renewal = Timer(_reauthorization, () {
      if (identical(_expiry, validity)) {
        _expire();
      } else if (identical(_refresh, run)) {
        if (_wakeAttempt == null) {
          _expire();
        } else {
          // A slow wake read can expire while its previous private state is still hidden.
          unawaited(
            _readFailed(
              run,
              const ApiFailure(0),
            ).whenComplete(() => _finishRead(run)),
          );
        }
      }
    });
    final queryFilter = filter;
    final requestedDetail = openId;
    final previousDetailRead = _detailRead;
    _notify();
    try {
      final knownAccess = access;
      final previousAccess =
          knownAccess ?? await _readAccess(id, run, startChecks: true);
      if (!identical(_refresh, run)) return;
      if (renewOnly && knownAccess != null && !offline) {
        final renewed = await _readAccess(id, run);
        if (!identical(_refresh, run)) return;
        if (_mediaScope(knownAccess) == _mediaScope(renewed)) {
          if (requestedDetail != null) {
            final checked = await _checkedCapture(id, requestedDetail, run);
            if (!identical(_refresh, run)) return;
            if (openId == requestedDetail &&
                identical(_detailRead, previousDetailRead)) {
              if (checked == null) {
                _forgetMissingDetail(requestedDetail);
              } else {
                _applyCheckedDetail(checked);
              }
            }
          }
          access = renewed;
          if (_exportAuthorized && !canExport) _authorizationGeneration++;
          _exportAuthorized = canExport;
          _accessProblem = null;
          _freshWakePreviews = false;
          _retryFailedPreviews();
          _expiry?.cancel();
          _expiry = validity;
          _renewal = null;
          unawaited(_checkRemaining());
          return;
        }
        final reopen = openId;
        _clearPrivate();
        openId = reopen;
        await refresh();
        return;
      }
      Json? newDetail;
      // Check the open photo before requesting a page or a batch of cached IDs.
      if (requestedDetail != null && offlineStore != null) {
        newDetail = await _checkedCapture(id, requestedDetail, run);
        if (!identical(_refresh, run)) return;
      }
      final refreshed = <Json>[];
      String? next;
      for (var page = 0; page < _pages; page++) {
        final order = ++_observation;
        final (rows, following) = await _readPage(
          id,
          queryFilter,
          next,
          run.future,
        );
        if (!identical(_refresh, run)) return;
        await _observeRows(rows, order);
        if (!identical(_refresh, run)) return;
        for (final row in rows.where(_currentRow)) {
          refreshed.add(row);
        }
        next = following;
        if (next == null) break;
      }
      final fresh = {for (final item in refreshed) item['id'] as String: item};
      // New arrivals can displace an authorized Capture beyond the loaded pages.
      final retain = {
        ..._selected,
        ..._drafts.keys,
        ..._pending.keys,
        ..._uncertainFavorites.keys,
        ..._unfinishedTagTargets,
      };
      if (requestedDetail != null) retain.add(requestedDetail);
      for (final captureId in retain) {
        if (captureId == requestedDetail && offlineStore != null) {
          if (newDetail != null && _currentRow(newDetail)) {
            fresh[captureId] = newDetail;
          } else {
            newDetail = null;
            fresh.remove(captureId);
          }
          continue;
        }
        if (fresh.containsKey(captureId) && captureId != requestedDetail) {
          continue;
        }
        final row = await _checkedCapture(id, captureId, run);
        if (!identical(_refresh, run)) return;
        if (captureId == requestedDetail) newDetail = row;

        if (row == null) {
          fresh.remove(captureId);
        } else {
          fresh[captureId] = row;
        }
      }
      final newAccess = await _readAccess(id, run);
      if (!identical(_refresh, run)) return;
      // Page and detail responses can predate a membership or visibility change.
      if (_mediaScope(previousAccess) != _mediaScope(newAccess)) {
        final reopen = openId;
        _clearPrivate();
        openId = reopen;
        if (retryScopeChange) {
          await _refreshInbox(retryScopeChange: false);
        } else {
          _accessProblem = 'Workspace access changed. Refresh to continue.';
          _notify();
        }
        return;
      }
      final scope = _scope;
      if (scope != null && workspace?['name'] == null) {
        final info = await _stored((store) => store.workspaceInfo(scope));
        if (!identical(_refresh, run)) return;
        if (info != null) workspace = info;
      }
      final previouslyExportAuthorized = _exportAuthorized;
      final waking = _wakeAttempt != null;
      access = newAccess;
      _editScope = _mediaScope(newAccess);
      _concealEdits = false;
      offline = false;
      offlineLocked = false;
      _offlineEstablished = false;
      _wakeAttempt = null;
      _exportAuthorized = canExport;
      var exportRevoked = previouslyExportAuthorized && !_exportAuthorized;
      _accessProblem = null;
      _pagingProblem = null;
      if (openId == requestedDetail &&
          identical(_detailRead, previousDetailRead)) {
        final previous = detail;
        if (previous != null &&
            (newDetail == null ||
                previewSourceId(previous) != previewSourceId(newDetail) ||
                previewWithdrawn(newDetail))) {
          _resetInspectionPreview();
        }
        detail = newDetail;
        _detailRead?.complete();
        _detailRead = null;
        if (requestedDetail != null && newDetail == null) {
          exportRevoked = previouslyExportAuthorized;
          openId = null;
          _notice = 'The open photograph is no longer available.';
        }
      } else if (detail case final currentDetail?) {
        fresh[currentDetail['id'] as String] = currentDetail;
      }
      if (exportRevoked) _authorizationGeneration++;
      fresh.removeWhere((_, row) => !_currentRow(row));
      _byId = fresh;
      _prunePreviewCache();
      if (_favoriteMessages.containsValue(_notice)) _notice = null;
      _favoriteMessages.clear();
      for (final entry in _uncertainFavorites.entries) {
        final photo = fresh[entry.key];
        if (photo == null) {
          const message =
              'The photograph is no longer in this view. Favorite status could not be checked.';
          _favoriteMessages[entry.key] = message;
          _notice ??= message;
        } else if (captureIsFavorite(photo) != entry.value) {
          const message =
              'Favorite was not changed as requested. Check the current heart before trying again.';
          _favoriteMessages[entry.key] = message;
          _notice ??= message;
        }
      }
      _uncertainFavorites.removeWhere((id, _) => fresh.containsKey(id));
      items = List.unmodifiable(
        refreshed.where(
          (item) => fresh.containsKey(item['id']) && _currentRow(item),
        ),
      );
      cursor = next;
      _selected.removeWhere((id) => !fresh.containsKey(id));
      for (final id in {
        ..._drafts.keys,
        ..._outcomes.keys,
        ..._pending.keys,
        ..._unfinishedTagTargets,
      }) {
        if (!fresh.containsKey(id) || !canCurate) _forgetEdits(id);
      }
      _reconcile(fresh);
      _freshWakePreviews = waking;
      _retryFailedPreviews();
      _expiry?.cancel();
      _expiry = validity;
      _renewal = null;
      unawaited(_checkRemaining());
    } catch (error) {
      await _readFailed(run, error);
    } finally {
      _finishRead(run);
    }
  }

  Future<(List<Json>, String?)> _readPage(
    String workspace,
    String filter,
    String? cursor,
    Future<void> abort,
  ) async {
    final result = await api.json(
      'GET',
      '/management/captures',
      workspace: workspace,
      query: {
        'limit': '30',
        'cursor': ?cursor,
        if (filter == 'picked') 'selection': 'Picked',
        if (filter == 'unreleased') 'released': 'false',
      },
      abortTrigger: abort,
    );
    return (
      (result['items'] as List).cast<Json>(),
      result['nextCursor'] as String?,
    );
  }

  Future<void> _readFailed(
    Completer<void> run,
    Object error, {
    bool paging = false,
  }) async {
    if (!identical(_refresh, run)) return;
    if (await _handleMemberReadFailure(error) || !identical(_refresh, run)) {
      return;
    }
    final attempt = _wakeAttempt;
    if (!paging &&
        access == null &&
        attempt != null &&
        attempt < _retryDelays.length &&
        _isTransient(error)) {
      _wakeAttempt = attempt + 1;
      _wakeRetry = Timer(_retryDelays[attempt], () => unawaited(refresh()));
      return;
    }
    _wakeAttempt = null;
    final problem = error is ApiFailure
        ? error.toString()
        : 'Connection unavailable. Pull to refresh.';
    if (offline || offlineLocked) {
      _offlineGeneration++;
      offline = false;
      offlineLocked = false;
      _offlineEstablished = false;
      _unlocking = false;
      _admitting = false;
      unlockUnavailable = false;
      offlineStorageUnavailable = false;
      _hidePrivate();
      workspace = {'id': workspaceId};
      if (error is ApiFailure && error.accessUnavailable) _forgetAllEdits();
      _accessProblem = problem;
      _notify();
      return;
    }
    if (error is ApiFailure && error.accessUnavailable) {
      _accessProblem = problem;
      _clearPrivate();
      _notify();
    } else if (paging) {
      _pagingProblem = problem;
    } else {
      _accessProblem = problem;
      if (attempt != null) _armExpiry();
    }
    for (final id in _uncertainFavorites.keys) {
      final previous = _favoriteMessages[id];
      _favoriteMessages[id] = 'Favorite status could not be refreshed. The displayed heart may be out of date. Refresh before trying again.';
      if (_notice == previous) _notice = _favoriteMessages[id];
    }
  }

  static bool _offlineFailure(Object error) =>
      _isTransient(error) ||
      error is ApiFailure && error.authorizationUnconfirmed;

  void _finishRead(Completer<void> run) {
    if (!identical(_refresh, run)) return;
    _refresh = null;
    _renewal?.cancel();
    _renewal = null;
    run.complete();
    final again = _again;
    _again = false;
    _notify();
    if (again) unawaited(refresh());
  }

  Future<Json?> _readCapture(
    String workspace,
    String id,
    Future<void> abort,
  ) async {
    try {
      return await api.json(
        'GET',
        '/management/captures/$id',
        workspace: workspace,
        abortTrigger: abort,
      );
    } on ApiFailure catch (error) {
      if (error.status != 404) rethrow;
      return null;
    }
  }

  Future<Json?> _checkedCapture(
    String workspace,
    String id,
    Completer<void> run,
  ) async {
    final order = ++_observation;
    final row = await _readCapture(workspace, id, run.future);
    if (!identical(_refresh, run) && !identical(_detailRead, run)) return null;
    if (row == null) {
      await _observe({id: null}, order);
    } else {
      await _observeRows([row], order);
    }
    return row == null || !_currentRow(row) ? null : row;
  }

  Future<void> loadMore() async {
    final id = workspaceId;
    final next = cursor;
    if (busy || next == null || access == null || id == null) return;
    final run = _refresh = Completer<void>();
    _notify();
    try {
      final order = ++_observation;
      final (rows, following) = await _readPage(id, filter, next, run.future);
      if (!identical(_refresh, run)) return;
      if (following == next) {
        throw StateError('The paging cursor did not advance.');
      }
      await _observeRows(rows, order);
      if (!identical(_refresh, run)) return;
      final seen = {for (final row in items) row['id'] as String};
      final appended = rows
          .where((row) => _currentRow(row) && seen.add(row['id'] as String))
          .toList();
      _byId.addEntries(
        appended.map((row) => MapEntry(row['id'] as String, row)),
      );
      items = List.unmodifiable([...items, ...appended]);
      cursor = following;
      _pages++;
      _pagingProblem = null;
    } catch (error) {
      await _readFailed(run, error, paging: true);
    } finally {
      _finishRead(run);
    }
  }

  Future<void> setFilter(String value) async {
    if (offline || value == filter) return;
    _cancelRefresh();
    _detailRead?.complete();
    _detailRead = null;
    filter = value;
    _pages = 1;
    items = [];
    cursor = null;
    _pagingProblem = null;
    _invalidatePreviews();
    await refresh();
  }

  Future<void> open(String id) => _open(id);

  Future<void> _open(String id, {_PreviewKey? rejectedInspection}) async {
    final workspace = workspaceId;
    if (offline) {
      if (!canBrowse || !_byId.containsKey(id)) return;
      _resetInspectionPreview();
      openId = id;
      detail = _byId[id];
      _notify();
      return;
    }
    if (workspace == null || access == null || !active) return;
    if (rejectedInspection == null) {
      _resetInspectionPreview();
    } else {
      _invalidatePreviews();
      _rejectedInspection = rejectedInspection;
    }
    if (openId case final previous? when previous != id) {
      _cancelDetailPreview(previous);
    }
    _detailRead?.complete();
    final run = _detailRead = Completer<void>();
    openId = id;
    detail = null;
    _notify();
    try {
      final result = await _checkedCapture(workspace, id, run);
      if (!identical(_detailRead, run)) return;
      if (result == null) {
        _forgetMissingDetail(id);
      } else {
        _applyCheckedDetail(result);
      }
      _notify();
    } catch (error) {
      if (!identical(_detailRead, run)) return;
      if (await _handleMemberReadFailure(error) ||
          !identical(_detailRead, run)) {
        return;
      }
      if (error is ApiFailure && error.accessUnavailable) {
        _clearPrivate();
        _accessProblem = error.toString();
      } else {
        _notice = 'Photograph unavailable. Refresh to retry.';
      }
      _notify();
    }
  }

  void _applyCheckedDetail(Json result) {
    final id = result['id'] as String;
    final prior = _byId[id];
    detail = result;
    _byId[id] = result;
    if (prior != null &&
        (previewSourceId(prior) != previewSourceId(result) ||
            previewWithdrawn(result))) {
      _resetInspectionPreview();
      items = [
        for (final item in items)
          if (item['id'] == id) result else item,
      ];
      _prunePreviewCache();
    }
  }

  void _forgetMissingDetail(String id) {
    if (_exportAuthorized) _authorizationGeneration++;
    openId = null;
    detail = null;
    _byId.remove(id);
    items = items.where((row) => row['id'] != id).toList();
    _selected.remove(id);
    _forgetEdits(id);
    _invalidatePreviews();
    _notice = 'The open photograph is no longer available.';
  }

  void closeDetail() {
    _resetInspectionPreview();
    if (openId case final id?) _cancelDetailPreview(id);
    _detailRead?.complete();
    _detailRead = null;
    openId = null;
    detail = null;
    _notify();
  }

  void clearSelection() {
    if (_concealEdits) return;
    _selected.clear();
    _notify();
  }

  void toggle(String id) {
    if (access == null || captureFor(id) == null) return;
    if (!_selected.remove(id) && _selected.length < 100) _selected.add(id);
    _notify();
  }

  Future<FocusRegion> focusRegion(
    String id, {
    required String sourceAssetId,
    required int x,
    required int y,
    required Future<void> abortTrigger,
  }) async {
    final workspace = workspaceId;
    final scope = _inspectionPreviewScope;
    var cancelled = false;
    bool current() {
      final photo = detail;
      return !cancelled &&
          identical(scope, _inspectionPreviewScope) &&
          active &&
          access != null &&
          workspaceId == workspace &&
          openId == id &&
          photo != null &&
          photo['id'] == id &&
          previewSourceId(photo) == sourceAssetId &&
          !previewWithdrawn(photo);
    }

    if (workspace == null || !current()) throw const ApiFailure(404);
    final abort = Future.any([abortTrigger, scope.future]);
    unawaited(abort.then((_) => cancelled = true));
    try {
      final region = await api.focusRegion(
        id,
        workspace,
        sourceAssetId: sourceAssetId,
        x: x,
        y: y,
        abortTrigger: abort,
      );
      if (!current()) throw const ApiFailure(0);
      _focusSource = (
        id,
        sourceAssetId,
        Size(region.sourceWidth.toDouble(), region.sourceHeight.toDouble()),
      );
      return region;
    } on ApiFailure catch (error) {
      if (current()) {
        if (await _handleMemberReadFailure(error) || !current()) rethrow;
        if (error.accessUnavailable) {
          _clearPrivate();
          _accessProblem = error.toString();
          _notify();
        } else if (error.status == 404) {
          // A concealed Capture and a server without focus support both return 404.
          unawaited(open(id));
        }
      }
      rethrow;
    }
  }

  Size? focusSourceSize(String id, String source) => switch (_focusSource) {
    (final capture, final asset, final size)
        when id == capture && source == asset =>
      size,
    _ => null,
  };

  void _invalidatePreviews() {
    _frames = Expando<({int generation, _PreviewKey key, bool stored})>();
    _resetPreviewRequests();
    _resetInspectionPreview();
    previewEpoch++;
  }

  void _resetInspectionPreview() {
    _focusSource = null;
    _inspectionPreviewScope.complete();
    _inspectionPreviewScope = Completer<void>();
    _rejectedInspection = null;
    _previewLoads.removeWhere(
      (key, _) => key.rendition == _PreviewRendition.inspection,
    );
  }

  void _cancelDetailPreview(String id) {
    _previewLoads.removeWhere((key, load) {
      if (key.id != id || key.rendition != _PreviewRendition.detail) {
        return false;
      }
      load.cancel.complete();
      return true;
    });
  }

  void _resetPreviewRequests() {
    _previewScope.complete();
    _previewScope = Completer<void>();
    _freshWakePreviews = false;
    previews.clear();
    for (final image in _decodedFrames.values) {
      image.dispose();
    }
    _decodedFrames.clear();
    _decodedBytes = 0;
    _previewStates.clear();
    _previewRevisions.clear();
    _previewLoads.removeWhere(
      (key, _) => key.rendition != _PreviewRendition.inspection,
    );
  }

  void _bumpPreviewVersion(String key) =>
      _previewRevisions[key] = (_previewRevisions[key] ?? 0) + 1;

  void _retryFailedPreviews() {
    for (final entry in _previewStates.entries) {
      if (entry.value == 'ready') continue;
      final separator = entry.key.indexOf('/', entry.key.indexOf('/') + 1);
      _bumpPreviewVersion(
        separator < 0 ? entry.key : entry.key.substring(0, separator),
      );
    }
    _previewStates.removeWhere((_, state) => state != 'ready');
    // A confirmed source rejection permits a fresh request after reconciliation.
    previewRevision++;
  }

  void _prunePreviewCache() {
    final visible = {
      for (final row in _byId.values)
        if (!previewWithdrawn(row)) ...[
          _previewCacheKey(row, false),
          _previewCacheKey(row, true),
        ],
    };
    final discarded = <Uint8List>{};
    previews.removeWhere((key, bytes) {
      if (visible.contains(key)) return false;
      discarded.add(bytes);
      return true;
    });
    for (final bytes in discarded) {
      _forgetDecodedPreview(bytes);
    }
    _previewStates.removeWhere((key, _) => !visible.contains(key));
    _previewRevisions.removeWhere(
      (key, _) => !_byId.containsKey(key.substring(0, key.indexOf('/'))),
    );
  }

  Future<PreviewData> preview(
    String id, {
    bool detail = false,
    Future<void>? abortTrigger,
    ValueChanged<Uint8List>? onLocalFallback,
  }) => _preview(
    id,
    detail ? _PreviewRendition.detail : _PreviewRendition.grid,
    abortTrigger,
    onLocalFallback: onLocalFallback,
  );

  Future<PreviewData> inspectionPreview(
    String id, {
    Future<void>? abortTrigger,
  }) => _preview(id, _PreviewRendition.inspection, abortTrigger);

  Future<PreviewData> _preview(
    String id,
    _PreviewRendition rendition,
    Future<void>? abortTrigger, {
    ValueChanged<Uint8List>? onLocalFallback,
  }) async {
    final detail = rendition != _PreviewRendition.grid;
    final inspection = rendition == _PreviewRendition.inspection;
    final open = this.detail;
    final visibleRow = detail ? open : _byId[id];
    final visible =
        visibleRow != null &&
        visibleRow['id'] == id &&
        !previewWithdrawn(visibleRow);
    final workspace = workspaceId;
    if (offline) {
      final scope = _scope;
      final row = captureFor(id);
      final source = row?['offlinePreviewSourceAssetId'] as String?;
      if (!canBrowse || scope == null || !visible || source == null) {
        return (state: 'discarded', bytes: null);
      }
      final generation = _offlineGeneration;
      final key = _previewCacheKey(visibleRow, detail);
      if (previews.remove(key) case final cached?) {
        previews[key] = cached;
        return (state: 'ready', bytes: cached);
      }
      final bytes = await _stored(
        (store) => store.read(scope, id, source: source, best: detail),
      );
      if (bytes == null ||
          !offline ||
          !canBrowse ||
          generation != _offlineGeneration ||
          (detail && openId != id) ||
          !identical(captureFor(id), row)) {
        return (state: 'discarded', bytes: null);
      }
      _frames[bytes] = (
        generation: generation,
        key: (id: id, rendition: rendition, sourceAssetId: source),
        stored: true,
      );
      _rememberPreviewBytes(key, bytes);
      return (state: 'ready', bytes: bytes);
    }
    if (!active || access == null || workspace == null || !visible) {
      return (state: 'discarded', bytes: null);
    }
    final sourceAssetId = previewSourceId(visibleRow);
    final key = _previewCacheKey(visibleRow, detail);
    final loadKey = (
      id: id,
      rendition: rendition,
      sourceAssetId: sourceAssetId,
    );
    final rejected = _rejectedPreviews[id];
    final localRejected = rejected != null && rejected.source == sourceAssetId;
    if (localRejected && rejected.revision == previewRevision) {
      return (state: 'missing', bytes: null);
    }
    if (_rejectedInspection == loadKey) {
      return (state: 'unavailable', bytes: null);
    }
    final requestScope = inspection ? _inspectionPreviewScope : _previewScope;
    final generation = _offlineGeneration;
    var cancelled = false;
    if (abortTrigger != null) {
      unawaited(abortTrigger.then((_) => cancelled = true));
    }
    bool current() =>
        !cancelled &&
        generation == _offlineGeneration &&
        _currentPreview(loadKey, workspace, requestScope);
    const discarded = (state: 'discarded', bytes: null);
    if (!current()) return discarded;

    if (!inspection && !localRejected) {
      if (previews.remove(key) case final cached?) {
        previews[key] = cached;
        return (state: 'ready', bytes: cached);
      }
    }

    // The current authorized metadata binds the local pixels to the immutable
    // primary JPEG. A fresh rendition is needed only if local quality is lower.
    Uint8List? fallback;
    final localScope = _scope;
    if (!localRejected &&
        _admitting &&
        localScope != null &&
        sourceAssetId != null &&
        visibleRow['offlinePreviewSourceAssetId'] == sourceAssetId) {
      final local = await _stored(
        (store) => store.read(
          localScope,
          id,
          source: sourceAssetId,
          best: detail,
          minimumRendition: rendition.name,
        ),
      );
      if (!current()) return discarded;
      if (local != null) {
        _frames[local] = (generation: generation, key: loadKey, stored: true);
        if (!inspection) _rememberPreviewBytes(key, local);
        return (state: 'ready', bytes: local);
      }
      if (rendition == _PreviewRendition.detail) {
        fallback = await _stored<Uint8List?>(
          (store) =>
              store.read(localScope, id, source: sourceAssetId, best: true),
        );
        if (!current()) return discarded;
        if (fallback != null) {
          _frames[fallback] = (
            generation: generation,
            key: loadKey,
            stored: true,
          );
        }
      }
    }
    if (!localRejected &&
        rendition == _PreviewRendition.detail &&
        fallback == null) {
      fallback = previews[_previewCacheKey(visibleRow, false)];
    }
    if (fallback != null && onLocalFallback != null) {
      // The memory path can reach this point during a widget's initState.
      // Paint only after initialization and recheck the current view.
      await Future<void>.value();
      if (!current()) return discarded;
      onLocalFallback(fallback);
      if (!current()) return discarded;
    }

    PreviewData withFallback(PreviewData result) =>
        fallback != null &&
            result.bytes == null &&
            const {'retryable', 'pending', 'unavailable'}.contains(result.state)
        ? (state: 'fallback', bytes: fallback)
        : result;
    if (!inspection) {
      final previous = _previewStates[key];
      if (previous != null && previous != 'ready') {
        return withFallback((state: previous, bytes: null));
      }
    }
    final load = _previewLoads.putIfAbsent(loadKey, () {
      final load = _PreviewLoad();
      load.result = _loadPreview(loadKey, workspace, key, requestScope, load);
      return load;
    });
    load.consumers++;
    try {
      final result = abortTrigger == null
          ? await load.result
          : await Future.any<PreviewData>([
              load.result,
              abortTrigger.then((_) => discarded),
            ]);
      return current() ? withFallback(result) : discarded;
    } finally {
      load.consumers--;
      if (load.consumers == 0 && identical(_previewLoads[loadKey], load)) {
        _previewLoads.remove(loadKey);
        load.cancel.complete();
      }
    }
  }

  bool _currentPreview(
    _PreviewKey key,
    String workspace,
    Completer<void> scope,
  ) {
    final (:id, :rendition, :sourceAssetId) = key;
    final inspection = rendition == _PreviewRendition.inspection;
    if (!active ||
        offline ||
        access == null ||
        workspaceId != workspace ||
        !identical(
          inspection ? _inspectionPreviewScope : _previewScope,
          scope,
        )) {
      return false;
    }
    if (rendition == _PreviewRendition.grid) {
      final row = _byId[id];
      return row != null &&
          _currentRow(row) &&
          !previewWithdrawn(row) &&
          previewSourceId(row) == sourceAssetId;
    }
    final photo = inspection ? detail : displayPhoto(id);
    return openId == id &&
        photo != null &&
        photo['id'] == id &&
        _currentRow(photo) &&
        previewSourceId(photo) == sourceAssetId &&
        !previewWithdrawn(photo);
  }

  Future<void> _rejectPreviewSource(
    String id,
    String source, {
    _PreviewKey? rejectedInspection,
  }) async {
    final newlyRejected = _rejectedPreviews[id]?.source != source;
    final generation = _offlineGeneration;
    final detailRead = _detailRead;
    final scope = _scope;
    final rejection = (source: source, revision: previewRevision);
    _rejectedPreviews[id] = rejection;
    // A bound 404 rejects the pixels, not necessarily the Capture. Fence all
    // outstanding frames before checking its current authorized metadata.
    _invalidatePreviews();
    _rejectedInspection = rejectedInspection;
    final removal = scope == null || offlineStore == null
        ? null
        : _stored((store) async {
            await store.apply(scope, {id: null});
            return true;
          });
    _notify();
    if (removal != null) {
      final removed = await removal;
      if (removed != true && generation == _offlineGeneration) {
        _admitting = false;
      }
    }
    if (generation != _offlineGeneration ||
        !active ||
        access == null ||
        _rejectedPreviews[id] != rejection) {
      return;
    }
    if (rejectedInspection != null) {
      if (openId != id || !identical(_detailRead, detailRead)) return;
      // Reopening checks current metadata. Permit fresh regular requests
      // afterwards, but never serve the rejected pixels from local storage.
      _rejectedPreviews[id] = (source: source, revision: previewRevision - 1);
      unawaited(_open(id, rejectedInspection: rejectedInspection));
    } else if (newlyRejected) {
      unawaited(refresh());
    }
  }

  Future<PreviewData> _loadPreview(
    _PreviewKey loadKey,
    String workspace,
    String key,
    Completer<void> scope,
    _PreviewLoad load,
  ) async {
    final (:id, :rendition, :sourceAssetId) = loadKey;
    final detail = rendition != _PreviewRendition.grid;
    final inspection = rendition == _PreviewRendition.inspection;
    final generation = _offlineGeneration;
    bool current() =>
        !load.cancel.isCompleted && _currentPreview(loadKey, workspace, scope);

    final abort = Future.any([load.cancel.future, scope.future]);
    final discarded = abort.then<PreviewData>(
      (_) => (state: 'discarded', bytes: null),
    );
    // The wake revision starts without frames. A Server rendering failure can look
    // like unavailable media, so try again before publishing that placeholder.
    final retryUnavailable = _freshWakePreviews;
    for (var attempt = 0; ; attempt++) {
      if (attempt > 0) {
        final ready = Completer<void>();
        final timer = Timer(_retryDelays[attempt - 1], ready.complete);
        await Future.any([ready.future, abort]);
        timer.cancel();
      }
      while (_previewRequests >= 4 && current()) {
        await Future.any([_previewSlot.future, abort]);
      }
      if (!current()) return (state: 'discarded', bytes: null);

      _previewRequests++;
      try {
        final preview = await Future.any([
          inspection
              ? api.inspectionPreview(
                  id,
                  workspace,
                  sourceAssetId: sourceAssetId,
                  abortTrigger: abort,
                )
              : api.preview(
                  id,
                  workspace,
                  detail: detail,
                  sourceAssetId: sourceAssetId,
                  abortTrigger: abort,
                ),
          discarded,
        ]);
        if (!current()) return (state: 'discarded', bytes: null);
        final bytes = preview.bytes;
        if (bytes != null &&
            sourceAssetId != null &&
            _admitting &&
            generation == _offlineGeneration &&
            preview.state == 'ready') {
          _frames[bytes] = (
            generation: generation,
            key: loadKey,
            stored: false,
          );
        }
        if (bytes != null &&
            bytes.length <= _previewBudget &&
            preview.state == 'ready' &&
            _rejectedPreviews[id]?.source == sourceAssetId) {
          _rejectedPreviews.remove(id);
        }
        if (inspection) {
          if (preview.state == 'missing') {
            // A bound request can return 404 when the primary JPEG changes.
            if (sourceAssetId != null) {
              await _rejectPreviewSource(
                id,
                sourceAssetId,
                rejectedInspection: loadKey,
              );
            } else {
              unawaited(_open(id, rejectedInspection: loadKey));
            }
            return (state: 'discarded', bytes: null);
          }
          return bytes == null || bytes.length <= _previewBudget
              ? preview
              : (state: 'unavailable', bytes: null);
        }
        if (preview.state == 'missing' && sourceAssetId != null) {
          await _rejectPreviewSource(id, sourceAssetId);
          return (state: 'discarded', bytes: null);
        }
        if (bytes == null &&
            preview.state == 'pending' &&
            load.readyHint &&
            attempt < _retryDelays.length) {
          load.readyHint = false;
          continue;
        }
        if (bytes == null || bytes.length > _previewBudget) {
          if (retryUnavailable &&
              (preview.state == 'unavailable' ||
                  preview.state == 'retryable') &&
              attempt < _retryDelays.length) {
            continue;
          }
          final state = bytes == null ? preview.state : 'unavailable';
          _rememberPreviewState(key, state);
          return (state: state, bytes: null);
        }
        _rememberPreviewBytes(key, bytes);
        _rememberPreviewState(key, 'ready');
        return preview;
      } catch (error) {
        if (!current()) return (state: 'discarded', bytes: null);
        if (error is ApiFailure &&
            error.status == 403 &&
            await _handleMemberReadFailure(error)) {
          return (state: 'discarded', bytes: null);
        }
        if (!current()) return (state: 'discarded', bytes: null);
        if (error is ApiFailure && error.accessUnavailable) {
          _clearPrivate();
          _accessProblem = error.toString();
          _notify();
          return (state: 'discarded', bytes: null);
        }
        final retryable = _isTransient(error);
        if (retryable && !inspection && attempt < _retryDelays.length) continue;
        final state = retryable ? 'retryable' : 'unavailable';
        if (!inspection) _rememberPreviewState(key, state);
        return (state: state, bytes: null);
      } finally {
        _previewRequests--;
        _previewSlot.complete();
        _previewSlot = Completer<void>();
      }
    }
  }

  void _rememberPreviewBytes(String key, Uint8List bytes) {
    if (bytes.length > _previewBudget) return;
    if (previews.remove(key) case final previous?
        when !identical(bytes, previous)) {
      _forgetDecodedPreview(previous);
    }
    while (previews.isNotEmpty &&
        (previews.length >= 60 ||
            previews.values.fold<int>(
                  bytes.length,
                  (size, data) => size + data.length,
                ) >
                _previewBudget)) {
      _forgetDecodedPreview(previews.remove(previews.keys.first)!);
    }
    previews[key] = bytes;
  }

  static bool _isTransient(Object error) =>
      error is TimeoutException ||
      error is ApiFailure &&
          !error.accessUnavailable &&
          (error.status == 0 || error.status == 429 || error.status >= 500);

  void _rememberPreviewState(String key, String state) {
    _previewStates[key] = state;
    if (_previewStates.length > 60) {
      _previewStates.remove(_previewStates.keys.first);
    }
  }

  void edit(Json capture, {int? rating, List<String>? tags}) {
    final id = capture['id'] as String;
    if (!canCurate ||
        captureFor(id) == null ||
        (rating == null && tags == null)) {
      return;
    }
    final curation = capture['curation'] as Json;
    _draftBase.putIfAbsent(id, () => curation['revision'] as int);
    _drafts[id] = Map.unmodifiable({
      ...?_drafts[id],
      'rating': ?rating,
      if (tags != null) 'tags': List<String>.unmodifiable(tags),
    });
    if (!_pending.containsKey(id)) _outcomes.remove(id);
    _notify();
  }

  void discardEdits(Iterable<String> ids) {
    if (_concealEdits) return;
    final targets = ids.toSet();
    _discardUnfinishedTags(targets);
    for (final id in targets) {
      _removeDraft(id);
      if (_pending[id]?.operation == 'curation') _pending.remove(id);
      if (!_pending.containsKey(id)) _outcomes.remove(id);
    }
    _notify();
  }

  bool _allowMutation(Iterable<String> ids, String operation) {
    if (!canCurate ||
        busy ||
        workspaceId == null ||
        ids.isEmpty ||
        ids.length > 100) {
      return false;
    }
    if (operation == 'release' &&
        (ids.any(_drafts.containsKey) || hasUnfinishedTagFor(ids))) {
      _notice = 'Save or discard every pending edit before release.';
      _notify();
      return false;
    }
    return true;
  }

  Future<void> save(
    List<Json> captures, {
    String operation = 'curation',
  }) async {
    final ids = captures.map((capture) => capture['id'] as String).toSet();
    if (!_allowMutation(ids, operation)) return;
    if (ids.any(_pending.containsKey)) {
      _notice = 'Review outstanding changes before retrying.';
      _notify();
      return;
    }
    final submissions = <String, _PendingChange>{};
    for (final capture in captures) {
      final id = capture['id'] as String;
      if (captureFor(id) == null) continue;
      final curation = capture['curation'] as Json;
      if (operation == 'curation' && !_drafts.containsKey(id)) continue;
      if (operation != 'curation' && curation['releasedAt'] != null) continue;
      final revision = operation == 'curation'
          ? _draftBase[id]!
          : curation['revision'] as int;
      submissions[id] = _PendingChange(
        operation,
        revision,
        operation == 'curation' ? _drafts[id] : null,
      );
    }
    await _submit(submissions, operation);
  }

  Set<String> retryable(String operation) => !canCurate
      ? {}
      : {
          for (final entry in _pending.entries)
            if (entry.value.operation == operation &&
                entry.value.reviewRevision != null)
              entry.key,
        };

  Future<void> retryOutstanding(
    Iterable<String> ids, {
    required String operation,
    Map<String, int>? reviewedRevisions,
  }) async {
    final reviewed = retryable(operation).intersection(ids.toSet());
    if (!_allowMutation(reviewed, operation)) return;
    final submissions = <String, _PendingChange>{};
    for (final id in reviewed) {
      final revision = _pending[id]!.reviewRevision!;
      if ((reviewedRevisions != null && reviewedRevisions[id] != revision) ||
          captureFor(id)?['curation']['revision'] != revision) {
        continue;
      }
      final draft = _drafts[id];
      if (operation == 'curation' && draft == null) continue;
      submissions[id] = _PendingChange(
        operation,
        revision,
        operation == 'curation' ? draft : null,
      );
    }
    if (submissions.length != reviewed.length) {
      _notice = 'Current values changed. Review outstanding changes again.';
      _notify();
    }
    await _submit(submissions, operation);
  }

  Future<void> _submit(
    Map<String, _PendingChange> submissions,
    String operation,
  ) async {
    if (submissions.isEmpty) return;
    final workspace = workspaceId!;
    final run = _mutation = Completer<void>();
    final request = <Json>[];
    for (final entry in submissions.entries) {
      final change = entry.value;
      _pending[entry.key] = change;
      _outcomes[entry.key] = 'unknown';
      final current = captureFor(entry.key)!['curation'] as Json;
      request.add({
        'id': entry.key,
        'expectedRevision': change.revision,
        if (change.edits case final edits?) ...{
          'rating': edits['rating'] ?? current['rating'],
          'label': current['label'],
          'tags':
              edits['tags'] ??
              List<String>.unmodifiable(
                (current['tags'] as List).cast<String>(),
              ),
        },
      });
    }
    _notice = 'Saving…';
    _notify();
    try {
      final result = await api.json(
        'POST',
        '/management/captures/batch/$operation',
        workspace: workspace,
        body: {'items': request},
        abortTrigger: run.future,
      );
      if (!identical(_mutation, run)) return;
      for (final item in (result['items'] as List).cast<Json>()) {
        final id = item['id'] as String;
        final change = submissions[id];
        if (change == null) continue;
        final status = item['status'] as String;
        final current = item['current'] as Json?;
        if (current != null) _applyCuration(id, current);
        _outcomes[id] = status;
        if (status == 'committed') _acknowledge(id, change, current);
      }
      _notice = submissions.keys.any(_pending.containsKey)
          ? 'Some changes were not confirmed. Review current values before retrying.'
          : operation == 'release'
          ? 'Release recorded. Delivery is a separate step.'
          : 'Changes saved.';
    } catch (_) {
      if (identical(_mutation, run)) {
        _notice = 'Outcome unknown. Current values will be refreshed. Review before retrying outstanding changes.';
      }
    } finally {
      if (identical(_mutation, run)) {
        _mutation = null;
        _again = false;
        run.complete();
        await refresh();
      }
    }
  }

  void _applyCuration(String id, Json curation) {
    Json update(Json row) => {...row, 'curation': curation};
    if (_byId[id] case final row?) _byId[id] = update(row);
    items = [
      for (final row in items)
        if (row['id'] == id) update(row) else row,
    ];
    if (detail?['id'] == id) detail = update(detail!);
  }

  void _reconcile(Map<String, Json> fresh) {
    bool confirmed = false;
    bool releasedNow = false;
    for (final id in _pending.keys.toList()) {
      final change = _pending[id]!;
      final current = fresh[id]?['curation'] as Json?;
      if (current == null) continue;
      final released = current['releasedAt'] != null;
      final satisfied = switch (change.operation) {
        'curation' => _matchesEdits(change.edits!, current),
        'release' => released,
        'hold' => !released && current['held'] == true,
        'restore' => !released && current['held'] == false,
        _ => false,
      };
      if (satisfied) {
        _outcomes[id] = 'confirmed after refresh';
        _acknowledge(id, change, current);
        confirmed = true;
        releasedNow = releasedNow || change.operation == 'release';
      } else if (released && change.operation != 'curation') {
        _outcomes[id] = 'unavailable';
        _pending.remove(id);
      } else {
        change.reviewRevision = current['revision'] as int;
      }
    }
    if (confirmed && _pending.isEmpty) {
      _notice = releasedNow
          ? 'Release recorded. Delivery is a separate step.'
          : 'Changes confirmed after refresh.';
    }
  }

  void _acknowledge(String id, _PendingChange change, Json? current) {
    _pending.remove(id);
    if (change.operation != 'curation' || !_drafts.containsKey(id)) return;
    if (_drafts[id]!.length == change.edits!.length &&
        _matchesEdits(change.edits!, _drafts[id]!)) {
      _removeDraft(id);
    } else if (current?['revision'] case final int revision) {
      _draftBase[id] = revision;
    }
  }

  void _removeDraft(String id) {
    _drafts.remove(id);
    _draftBase.remove(id);
  }

  void _forgetEdits(String id) {
    _removeDraft(id);
    _discardUnfinishedTags({id});
    _outcomes.remove(id);
    _pending.remove(id);
  }

  bool _matchesEdits(Json edits, Json current) =>
      (!edits.containsKey('rating') || edits['rating'] == current['rating']) &&
      (!edits.containsKey('tags') ||
          listEquals(edits['tags'] as List?, current['tags'] as List?));

  bool get hasUnfinishedTags => !_concealEdits && _unfinishedTags.isNotEmpty;

  String unfinishedTag(Iterable<String> ids) =>
      _concealEdits ? '' : _unfinishedTags[_tagKey(ids)] ?? '';

  void setUnfinishedTag(Iterable<String> ids, String text) {
    final targets = ids.toSet();
    if (!canCurate ||
        targets.isEmpty ||
        targets.any((id) => captureFor(id) == null)) {
      return;
    }
    final key = _tagKey(targets);
    if (text.trim().isEmpty) {
      _unfinishedTags.remove(key);
    } else {
      _unfinishedTags[key] = text;
    }
  }

  bool hasUnfinishedTagFor(Iterable<String> ids) =>
      !_concealEdits && _unfinishedTagTargets.any(ids.toSet().contains);

  Iterable<String> get _unfinishedTagTargets =>
      _unfinishedTags.keys.expand((key) => key.split(','));

  String _tagKey(Iterable<String> ids) =>
      (ids.toSet().toList()..sort()).join(',');

  void _discardUnfinishedTags(Set<String> ids) {
    _unfinishedTags.removeWhere((key, _) => key.split(',').any(ids.contains));
  }

  @override
  void dispose() {
    _disposed = true;
    _offlineGeneration++;
    _periodic?.cancel();
    _expiry?.cancel();
    _clearPrivate();
    api.close();
    super.dispose();
  }
}

class _PreviewLoad {
  final cancel = Completer<void>();
  late final Future<PreviewData> result;
  int consumers = 0;
  bool readyHint = false;
}

class _PendingChange {
  _PendingChange(this.operation, this.revision, this.edits);

  final String operation;
  final int revision;
  final Json? edits;
  int? reviewRevision;
}
