import 'dart:async';

import 'package:flutter/foundation.dart';

import '../data/api.dart';

typedef Json = Map<String, dynamic>;

enum _PreviewRendition { grid, detail, inspection }

typedef _PreviewKey = ({
  String id,
  _PreviewRendition rendition,
  String? sourceAssetId,
});

String? previewSourceId(Json capture) {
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
  InboxModel(this.api);

  final CompanionApi api;
  List<Json> workspaces = [];
  List<Json> items = [];
  Json? workspace;
  Json? detail;
  Json? access;
  final selected = <String>{};
  final drafts = <String, Json>{};
  final outcomes = <String, String>{};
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
  _PreviewKey? _rejectedInspection;
  var _previewSlot = Completer<void>();
  Timer? _periodic;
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
  bool get canExport =>
      canCurate ||
      access?['viewerPolicy']?['allowViewerJpegDownloadsAndSharing'] == true;
  bool get canJoin => _discovered && !discoveryIncomplete && workspaces.isEmpty;
  String? get workspaceId => workspace?['id'] as String?;
  String? get message => _accessProblem ?? _pagingProblem ?? _notice;
  Json? captureFor(String id) =>
      openId == id && detail != null ? detail : _byId[id];

  String? favoriteMessage(String id) => _favoriteMessages[id];
  bool favoriteNeedsRefresh(String id) => _uncertainFavorites.containsKey(id);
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

  Future<void> discover() async {
    if (!active || _disposed || _discovery != null) return;
    final run = _discovery = Completer<void>();
    _accessProblem = null;
    _notify();
    try {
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
      } else if (workspaces.length == 1 && workspace == null) {
        await choose(workspaces.single);
      }
    } catch (_) {
      if (identical(_discovery, run)) {
        discoveryIncomplete = true;
        _accessProblem = 'Workspaces could not be loaded. Please retry.';
      }
    } finally {
      if (identical(_discovery, run)) {
        _discovery = null;
        run.complete();
        _notify();
      }
    }
  }

  Future<void> choose(Json choice) async {
    if (discoveryIncomplete || !active || _disposed) return;
    leaveWorkspace();
    workspace = choice;
    _startForegroundChecks();
    await refresh();
  }

  void leaveWorkspace() {
    _periodic?.cancel();
    _expiry?.cancel();
    workspace = null;
    filter = 'all';
    _pages = 1;
    _notice = null;
    _accessProblem = null;
    _clearPrivate();
    _notify();
  }

  void foreground(bool value) {
    if (active == value || _disposed) return;
    active = value;
    if (!value) {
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
      if (_wakeAttempt == null) unawaited(refresh());
    });
    if (_wakeAttempt == null) _armExpiry();
  }

  void _armExpiry() {
    _expiry?.cancel();
    _expiry = Timer(_reauthorization, _expire);
  }

  void _expire() {
    _clearPrivate();
    _accessProblem = 'Access could not be re-established. Refresh to continue.';
    _notify();
  }

  void _hidePrivate() {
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
    selected.clear();
    drafts.clear();
    _draftBase.clear();
    _unfinishedTags.clear();
    outcomes.clear();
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

  Future<Json> _readAccess(String id, Future<void> abort) =>
      api.json('GET', '/management/access', workspace: id, abortTrigger: abort);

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

  Future<void> _refreshInbox({required bool retryScopeChange}) async {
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
          _readFailed(run, const ApiFailure(0));
          _finishRead(run);
        }
      }
    });
    final queryFilter = filter;
    final requestedDetail = openId;
    final previousDetailRead = _detailRead;
    _notify();
    try {
      final previousAccess = access ?? await _readAccess(id, run.future);
      if (!identical(_refresh, run)) return;
      final refreshed = <Json>[];
      String? next;
      for (var page = 0; page < _pages; page++) {
        final (rows, following) = await _readPage(
          id,
          queryFilter,
          next,
          run.future,
        );
        if (!identical(_refresh, run)) return;
        refreshed.addAll(rows);
        next = following;
        if (next == null) break;
      }
      final fresh = {for (final item in refreshed) item['id'] as String: item};
      // New arrivals can displace an authorized Capture beyond the loaded pages.
      final retain = {
        ...selected,
        ...drafts.keys,
        ..._pending.keys,
        ..._unfinishedTagTargets,
      };
      if (requestedDetail != null) retain.add(requestedDetail);
      Json? newDetail;
      for (final captureId in retain) {
        if (fresh.containsKey(captureId) && captureId != requestedDetail) {
          continue;
        }
        final row = await _readCapture(id, captureId, run.future);
        if (!identical(_refresh, run)) return;
        if (captureId == requestedDetail) newDetail = row;
        if (row == null) {
          fresh.remove(captureId);
        } else {
          fresh[captureId] = row;
        }
      }
      final newAccess = await _readAccess(id, run.future);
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
      final previouslyExportAuthorized = _exportAuthorized;
      final waking = _wakeAttempt != null;
      access = newAccess;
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
      _byId = fresh;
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
        refreshed.where((item) => fresh.containsKey(item['id'])),
      );
      cursor = next;
      selected.removeWhere((id) => !fresh.containsKey(id));
      for (final id in {
        ...drafts.keys,
        ...outcomes.keys,
        ..._pending.keys,
        ..._unfinishedTagTargets,
      }) {
        if (!fresh.containsKey(id) || !canCurate) _forgetEdits(id);
      }
      _reconcile(fresh);
      _resetPreviewRequests();
      _freshWakePreviews = waking;
      previewRevision++;
      _expiry?.cancel();
      _expiry = validity;
      _renewal = null;
    } catch (error) {
      _readFailed(run, error);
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

  void _readFailed(Completer<void> run, Object error, {bool paging = false}) {
    if (!identical(_refresh, run)) return;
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

  Future<void> loadMore() async {
    final id = workspaceId;
    final next = cursor;
    if (busy || next == null || access == null || id == null) return;
    final run = _refresh = Completer<void>();
    _notify();
    try {
      final (rows, following) = await _readPage(id, filter, next, run.future);
      if (!identical(_refresh, run)) return;
      final seen = {for (final row in items) row['id'] as String};
      final appended = rows
          .where((row) => seen.add(row['id'] as String))
          .toList();
      _byId.addEntries(
        appended.map((row) => MapEntry(row['id'] as String, row)),
      );
      items = List.unmodifiable([...items, ...appended]);
      cursor = following;
      _pages++;
      _pagingProblem = null;
    } catch (error) {
      _readFailed(run, error, paging: true);
    } finally {
      _finishRead(run);
    }
  }

  Future<void> setFilter(String value) async {
    if (value == filter) return;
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
    if (workspace == null || access == null || !active) return;
    if (rejectedInspection == null) {
      _resetInspectionPreview();
    } else {
      _invalidatePreviews();
      _rejectedInspection = rejectedInspection;
    }
    _detailRead?.complete();
    final run = _detailRead = Completer<void>();
    openId = id;
    detail = null;
    bool forDetail(String key) =>
        key == '$id/true' || key.startsWith('$id/true/');
    _previewStates.removeWhere((key, _) => forDetail(key));
    _cancelDetailPreview(id);
    previews.removeWhere((key, _) => forDetail(key));
    _notify();
    try {
      final result = await _readCapture(workspace, id, run.future);
      if (!identical(_detailRead, run)) return;
      detail = result;
      if (result == null) _forgetMissingDetail(id);
      _notify();
    } catch (error) {
      if (!identical(_detailRead, run)) return;
      if (error is ApiFailure && error.accessUnavailable) {
        _clearPrivate();
        _accessProblem = error.toString();
      } else {
        _notice = 'Photograph unavailable. Refresh to retry.';
      }
      _notify();
    }
  }

  void _forgetMissingDetail(String id) {
    if (_exportAuthorized) _authorizationGeneration++;
    openId = null;
    detail = null;
    _byId.remove(id);
    items = items.where((row) => row['id'] != id).toList();
    selected.remove(id);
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
    selected.clear();
    _notify();
  }

  void toggle(String id) {
    if (access == null || captureFor(id) == null) return;
    if (!selected.remove(id) && selected.length < 100) selected.add(id);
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
      return region;
    } on ApiFailure catch (error) {
      if (current()) {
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

  void _invalidatePreviews() {
    _resetPreviewRequests();
    _resetInspectionPreview();
    previewEpoch++;
  }

  void _resetInspectionPreview() {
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
    _previewStates.clear();
    _previewLoads.removeWhere(
      (key, _) => key.rendition != _PreviewRendition.inspection,
    );
  }

  Future<PreviewData> preview(
    String id, {
    bool detail = false,
    Future<void>? abortTrigger,
  }) => _preview(
    id,
    detail ? _PreviewRendition.detail : _PreviewRendition.grid,
    abortTrigger,
  );

  Future<PreviewData> inspectionPreview(
    String id, {
    Future<void>? abortTrigger,
  }) => _preview(id, _PreviewRendition.inspection, abortTrigger);

  Future<PreviewData> _preview(
    String id,
    _PreviewRendition rendition,
    Future<void>? abortTrigger,
  ) async {
    final detail = rendition != _PreviewRendition.grid;
    final inspection = rendition == _PreviewRendition.inspection;
    final open = this.detail;
    final visible = detail
        ? open != null && open['id'] == id && !previewWithdrawn(open)
        : _byId.containsKey(id);
    final workspace = workspaceId;
    if (!active || access == null || workspace == null || !visible) {
      return (state: 'discarded', bytes: null);
    }
    final sourceAssetId = detail && open != null ? previewSourceId(open) : null;
    final key = sourceAssetId == null
        ? '$id/$detail'
        : '$id/$detail/$sourceAssetId';
    if (!inspection) {
      if (previews.remove(key) case final cached?) {
        previews[key] = cached;
        return (state: 'ready', bytes: cached);
      }
      final previous = _previewStates[key];
      if (previous != null && previous != 'ready') {
        return (state: previous, bytes: null);
      }
    }
    final loadKey = (
      id: id,
      rendition: rendition,
      sourceAssetId: sourceAssetId,
    );
    if (_rejectedInspection == loadKey) {
      return (state: 'unavailable', bytes: null);
    }
    final load = _previewLoads.putIfAbsent(loadKey, () {
      final load = _PreviewLoad();
      load.result = _loadPreview(
        loadKey,
        workspace,
        key,
        inspection ? _inspectionPreviewScope : _previewScope,
        inspection ? null : _detailRead,
        load.cancel,
      );
      return load;
    });
    load.consumers++;
    try {
      return abortTrigger == null
          ? await load.result
          : await Future.any<PreviewData>([
              load.result,
              abortTrigger.then((_) => (state: 'discarded', bytes: null)),
            ]);
    } finally {
      load.consumers--;
      if (load.consumers == 0 && identical(_previewLoads[loadKey], load)) {
        _previewLoads.remove(loadKey);
        load.cancel.complete();
      }
    }
  }

  Future<PreviewData> _loadPreview(
    _PreviewKey loadKey,
    String workspace,
    String key,
    Completer<void> scope,
    Completer<void>? detailRead,
    Completer<void> cancellation,
  ) async {
    final (:id, :rendition, :sourceAssetId) = loadKey;
    final detail = rendition != _PreviewRendition.grid;
    final inspection = rendition == _PreviewRendition.inspection;
    bool current() {
      if (cancellation.isCompleted ||
          !identical(
            inspection ? _inspectionPreviewScope : _previewScope,
            scope,
          )) {
        return false;
      }
      if (!detail) return _byId.containsKey(id);
      final photo = this.detail;
      return openId == id &&
          (inspection || identical(_detailRead, detailRead)) &&
          photo != null &&
          photo['id'] == id &&
          previewSourceId(photo) == sourceAssetId &&
          !previewWithdrawn(photo);
    }

    final abort = Future.any([
      cancellation.future,
      scope.future,
      if (detail && detailRead != null) detailRead.future,
    ]);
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
        if (inspection) {
          if (preview.state == 'missing') {
            // A bound request can return 404 when the primary JPEG changes.
            unawaited(_open(id, rejectedInspection: loadKey));
            return (state: 'discarded', bytes: null);
          }
          return bytes == null || bytes.length <= _previewBudget
              ? preview
              : (state: 'unavailable', bytes: null);
        }
        if (bytes == null || bytes.length > _previewBudget) {
          if (retryUnavailable &&
              preview.state == 'unavailable' &&
              attempt < _retryDelays.length) {
            continue;
          }
          final state = bytes == null ? preview.state : 'unavailable';
          _rememberPreviewState(key, state);
          return (state: state, bytes: null);
        }
        while (previews.isNotEmpty &&
            (previews.length >= 60 ||
                previews.values.fold<int>(
                      bytes.length,
                      (size, data) => size + data.length,
                    ) >
                    _previewBudget)) {
          previews.remove(previews.keys.first);
        }
        previews[key] = bytes;
        _rememberPreviewState(key, 'ready');
        return preview;
      } catch (error) {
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
    drafts[id] = Map.unmodifiable({
      ...?drafts[id],
      'rating': ?rating,
      if (tags != null) 'tags': List<String>.unmodifiable(tags),
    });
    if (!_pending.containsKey(id)) outcomes.remove(id);
    _notify();
  }

  void discardEdits(Iterable<String> ids) {
    final targets = ids.toSet();
    _discardUnfinishedTags(targets);
    for (final id in targets) {
      _removeDraft(id);
      if (_pending[id]?.operation == 'curation') _pending.remove(id);
      if (!_pending.containsKey(id)) outcomes.remove(id);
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
        (ids.any(drafts.containsKey) || hasUnfinishedTagFor(ids))) {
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
      if (operation == 'curation' && !drafts.containsKey(id)) continue;
      if (operation != 'curation' && curation['releasedAt'] != null) continue;
      final revision = operation == 'curation'
          ? _draftBase[id]!
          : curation['revision'] as int;
      submissions[id] = _PendingChange(
        operation,
        revision,
        operation == 'curation' ? drafts[id] : null,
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
      final draft = drafts[id];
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
      outcomes[entry.key] = 'unknown';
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
        outcomes[id] = status;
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
        outcomes[id] = 'confirmed after refresh';
        _acknowledge(id, change, current);
        confirmed = true;
        releasedNow = releasedNow || change.operation == 'release';
      } else if (released && change.operation != 'curation') {
        outcomes[id] = 'unavailable';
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
    if (change.operation != 'curation' || !drafts.containsKey(id)) return;
    if (drafts[id]!.length == change.edits!.length &&
        _matchesEdits(change.edits!, drafts[id]!)) {
      _removeDraft(id);
    } else if (current?['revision'] case final int revision) {
      _draftBase[id] = revision;
    }
  }

  void _removeDraft(String id) {
    drafts.remove(id);
    _draftBase.remove(id);
  }

  void _forgetEdits(String id) {
    _removeDraft(id);
    _discardUnfinishedTags({id});
    outcomes.remove(id);
    _pending.remove(id);
  }

  bool _matchesEdits(Json edits, Json current) =>
      (!edits.containsKey('rating') || edits['rating'] == current['rating']) &&
      (!edits.containsKey('tags') ||
          listEquals(edits['tags'] as List?, current['tags'] as List?));

  bool get hasUnfinishedTags => _unfinishedTags.isNotEmpty;

  String unfinishedTag(Iterable<String> ids) =>
      _unfinishedTags[_tagKey(ids)] ?? '';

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
      _unfinishedTagTargets.any(ids.toSet().contains);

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
}

class _PendingChange {
  _PendingChange(this.operation, this.revision, this.edits);

  final String operation;
  final int revision;
  final Json? edits;
  int? reviewRevision;
}
