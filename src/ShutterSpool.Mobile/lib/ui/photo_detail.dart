import 'dart:async';

import 'package:material_ui/material_ui.dart';

import '../inbox/inbox_model.dart';
import 'curation_controls.dart';
import 'offline_browsing.dart';
import 'photo_inspection.dart';
import 'photo_widgets.dart';

typedef PhotoExport = Future<String> Function(
  String capture,
  String choice,
  bool share,
);

class PhotoDetail extends StatefulWidget {
  const PhotoDetail({
    super.key,
    required this.model,
    required this.id,
    required this.initialRead,
    required this.export,
  });

  final InboxModel model;
  final String id;
  final Future<void> initialRead;
  final PhotoExport export;

  @override
  State<PhotoDetail> createState() => _PhotoDetailState();
}

class _PhotoDetailState extends State<PhotoDetail> {
  late final _workspace = widget.model.workspaceId;
  late String _id = widget.id;
  late Future<void> _read = widget.initialRead;
  final _scroll = ScrollController();
  bool _paging = false;
  double _drag = 0;
  bool _exporting = false;
  String? _exportMessage;

  Json? get _authorizedPhoto {
    final model = widget.model;
    final detail = model.detail;
    return model.canBrowse &&
            model.workspaceId == _workspace &&
            detail?['id'] == _id &&
            identical(model.displayPhoto(_id), detail)
        ? detail
        : null;
  }

  bool _hasPrimaryJpeg(Json photo) =>
      photo['previewAssetId'] is String ||
      (photo['assets'] as List? ?? const []).any(
        (asset) =>
            asset is Map &&
            asset['isPrimary'] == true &&
            asset['variant'] == 'JPEG',
      );

  bool get _eligible {
    final photo = _authorizedPhoto;
    return !widget.model.offline &&
        widget.model.canExport &&
        photo != null &&
        _hasPrimaryJpeg(photo);
  }

  Future<void> _showCapture(String id) {
    final read = widget.model.open(id);
    setState(() {
      _id = id;
      _read = read;
      _exportMessage = null;
    });
    if (_scroll.hasClients) _scroll.jumpTo(0);
    return read;
  }

  Future<void> _navigate(int direction) async {
    final model = widget.model;
    if (_paging || !model.canBrowse || model.workspaceId != _workspace) return;
    final current = _id;
    final filter = model.filter;
    var target = model.adjacentCapture(current, direction);
    if (target == null && model.canPageForAdjacent(current, direction)) {
      setState(() => _paging = true);
      try {
        target = await model.pageForAdjacent(current, direction);
      } finally {
        if (mounted) setState(() => _paging = false);
      }
    }
    if (target != null &&
        mounted &&
        _id == current &&
        model.filter == filter &&
        model.displayPhoto(current) != null &&
        ModalRoute.isCurrentOf(context) == true) {
      unawaited(_showCapture(target));
    }
  }

  @override
  void dispose() {
    _scroll.dispose();
    super.dispose();
  }

  void _inspect() {
    if (widget.model.displayPhoto(_id) == null ||
        widget.model.workspaceId != _workspace ||
        ModalRoute.isCurrentOf(context) != true) {
      return;
    }
    Navigator.of(context).push(
      MaterialPageRoute<void>(
        allowSnapshotting: false,
        builder: (context) =>
            PhotoInspection(model: widget.model, id: _id, open: _showCapture),
      ),
    );
  }

  Future<void> _export(bool share) async {
    if (_exporting || !_eligible) return;
    final choice = await showModalBottomSheet<String>(
      context: context,
      useSafeArea: true,
      showDragHandle: true,
      isScrollControlled: true,
      builder: (context) => ListenableBuilder(
        listenable: widget.model,
        builder: (context, _) {
          return SafeArea(
            child: SingleChildScrollView(
              child: Padding(
                padding: const EdgeInsets.fromLTRB(20, 0, 20, 12),
                child: Column(
                  mainAxisSize: MainAxisSize.min,
                  crossAxisAlignment: CrossAxisAlignment.stretch,
                  children: [
                    Text(
                      share ? 'Share JPEG' : 'Download JPEG',
                      style: Theme.of(context).textTheme.titleLarge,
                    ),
                    const SizedBox(height: 8),
                    if (!_eligible)
                      const StatusText(
                        'JPEG export is unavailable for this photograph.',
                      )
                    else ...[
                      ListTile(
                        contentPadding: EdgeInsets.zero,
                        title: const Text('Default JPEG'),
                        subtitle: const Text('Smaller file for everyday use'),
                        onTap: () => Navigator.pop(context, 'default-jpeg'),
                      ),
                      ListTile(
                        contentPadding: EdgeInsets.zero,
                        title: const Text('HQ JPEG'),
                        subtitle: const Text('Larger, higher-quality JPEG'),
                        onTap: () => Navigator.pop(context, 'hq-jpeg'),
                      ),
                      ListTile(
                        contentPadding: EdgeInsets.zero,
                        title: const Text('Original JPEG'),
                        subtitle: const Text(
                          'Includes any embedded camera or location metadata.',
                        ),
                        onTap: () => Navigator.pop(context, 'original-jpeg'),
                      ),
                      if (!share)
                        const StatusText(
                          'Android will ask you to choose a folder.',
                        ),
                    ],
                    Align(
                      alignment: Alignment.centerRight,
                      child: TextButton(
                        onPressed: () => Navigator.pop(context),
                        child: const Text('Cancel'),
                      ),
                    ),
                  ],
                ),
              ),
            ),
          );
        },
      ),
    );
    if (!mounted || choice == null || !_eligible) return;
    setState(() {
      _exporting = true;
      _exportMessage = 'Preparing JPEG…';
    });
    final id = _id;
    String message;
    try {
      message = await widget.export(id, choice, share);
    } catch (_) {
      message = 'Transfer incomplete. Please try again.';
    }
    if (!mounted) return;
    setState(() {
      _exporting = false;
      if (_id == id) _exportMessage = message;
    });
  }

  @override
  Widget build(BuildContext context) => ListenableBuilder(
    listenable: widget.model,
    builder: (context, _) {
      final model = widget.model;
      final photo = model.workspaceId == _workspace
          ? model.displayPhoto(_id)
          : null;
      final metadata = _authorizedPhoto;
      final offline = model.offline;
      final theme = Theme.of(context);
      return Scaffold(
        appBar: AppBar(
          title: const Text('Photograph'),
          actions: [
            if (photo != null)
              IconButton(
                tooltip: 'Open fullscreen',
                onPressed: _inspect,
                icon: const Icon(Icons.fullscreen),
              ),
            if (photo != null)
              for (final (direction, label, icon) in [
                (-1, 'Previous photograph', Icons.chevron_left),
                (1, 'Next photograph', Icons.chevron_right),
              ])
                IconButton(
                  tooltip: label,
                  onPressed:
                      !_paging &&
                          (model.adjacentCapture(_id, direction) != null ||
                              model.canPageForAdjacent(_id, direction))
                      ? () => _navigate(direction)
                      : null,
                  icon: Icon(icon),
                ),
          ],
        ),
        body: SafeArea(
          top: false,
          child: model.offlineLocked
              ? OfflineUnlock(model: model)
              : Center(
                  child: ConstrainedBox(
                    constraints: const BoxConstraints(maxWidth: 800),
                    child: RefreshIndicator(
                      onRefresh: model.refresh,
                      child: GestureDetector(
                        behavior: HitTestBehavior.translucent,
                        onHorizontalDragStart: (_) => _drag = 0,
                        onHorizontalDragUpdate: (details) =>
                            _drag += details.primaryDelta ?? 0,
                        onHorizontalDragEnd: (_) {
                          if (_drag.abs() >= 48) {
                            unawaited(_navigate(_drag < 0 ? 1 : -1));
                          }
                        },
                        child: ListView(
                          controller: _scroll,
                          physics: const AlwaysScrollableScrollPhysics(),
                          padding: const EdgeInsets.fromLTRB(8, 0, 8, 24),
                          children: [
                            Column(
                              crossAxisAlignment: CrossAxisAlignment.stretch,
                              children: [
                                if (model.canBrowse)
                                  OfflineStatus(model: model),
                                SizedBox(
                                  height: 4,
                                  child: model.busy && photo == null
                                      ? const LinearProgressIndicator(
                                          semanticsLabel: 'Checking photograph',
                                        )
                                      : null,
                                ),
                                if (photo == null)
                                  Padding(
                                    padding: const EdgeInsets.only(top: 32),
                                    child: FutureBuilder<void>(
                                      future: _read,
                                      builder: (context, snapshot) =>
                                          StatusText(
                                            !model.active ||
                                                    model.busy ||
                                                    snapshot.connectionState !=
                                                        ConnectionState.done
                                                ? 'Checking photograph access…'
                                                : model.message ?? 'Photograph unavailable. Pull to refresh.',
                                          ),
                                    ),
                                  )
                                else ...[
                                  PhotoPreview(
                                    model: model,
                                    capture: photo,
                                    detail: true,
                                    builder: (preview, frame) => AspectRatio(
                                      aspectRatio: frame?.aspectRatio ?? 4 / 3,
                                      child: GestureDetector(
                                        onTap: _inspect,
                                        child: preview,
                                      ),
                                    ),
                                  ),
                                  const SizedBox(height: 12),
                                  Semantics(
                                    header: true,
                                    child: Text(
                                      captureName(photo),
                                      style: theme.textTheme.titleLarge,
                                    ),
                                  ),
                                  if (!offline && metadata != null) ...[
                                    const SizedBox(height: 6),
                                    Align(
                                      alignment: Alignment.centerLeft,
                                      child: FavoriteButton(
                                        model: model,
                                        photo: metadata,
                                      ),
                                    ),
                                    if (captureIsFavorite(metadata) &&
                                        model.canCurate)
                                      const StatusText(
                                        'Removing Favorite applies regular cleanup rules immediately; automatic cleanup keeps the Trash recovery window.',
                                      ),
                                    if (model.favoriteMessage(_id)
                                        case final message?)
                                      StatusText(message),
                                    if (model.favoriteNeedsRefresh(_id) &&
                                        !model.busy)
                                      Align(
                                        alignment: Alignment.centerLeft,
                                        child: TextButton.icon(
                                          onPressed: model.refresh,
                                          icon: const Icon(Icons.refresh),
                                          label: const Text('Refresh Favorite'),
                                        ),
                                      ),
                                    Text(
                                      releaseLabel(metadata),
                                      style: theme.textTheme.titleMedium,
                                    ),
                                    if (model.canCurate &&
                                        isReleased(metadata)) ...[
                                      const SizedBox(height: 4),
                                      Text(_deliveryLabel(metadata)),
                                    ],
                                    if (model.canExport) ...[
                                      const SizedBox(height: 12),
                                      if (_hasPrimaryJpeg(metadata))
                                        Wrap(
                                          spacing: 8,
                                          runSpacing: 8,
                                          children: [
                                            FilledButton.tonalIcon(
                                              onPressed: _exporting
                                                  ? null
                                                  : () => _export(false),
                                              icon: const Icon(Icons.download),
                                              label: const Text(
                                                'Download JPEG',
                                              ),
                                            ),
                                            OutlinedButton.icon(
                                              onPressed: _exporting
                                                  ? null
                                                  : () => _export(true),
                                              icon: const Icon(
                                                Icons.share_outlined,
                                              ),
                                              label: const Text('Share JPEG'),
                                            ),
                                          ],
                                        )
                                      else
                                        const StatusText(
                                          'JPEG export unavailable. This photograph has no primary JPEG.',
                                        ),
                                      if (_exportMessage case final message?)
                                        Padding(
                                          padding: const EdgeInsets.only(
                                            top: 8,
                                          ),
                                          child: StatusText(message),
                                        ),
                                    ],
                                    for (final asset
                                        in (metadata['assets'] as List? ??
                                            const []))
                                      if (asset case {
                                        'displayName': final String name,
                                        'variant': final String variant,
                                      })
                                        Padding(
                                          padding: const EdgeInsets.only(
                                            top: 8,
                                          ),
                                          child: Wrap(
                                            spacing: 12,
                                            runSpacing: 4,
                                            crossAxisAlignment:
                                                WrapCrossAlignment.center,
                                            children: [
                                              Text(
                                                variant.toUpperCase(),
                                                style:
                                                    theme.textTheme.labelLarge,
                                              ),
                                              Text(name),
                                            ],
                                          ),
                                        ),
                                    if (model.canCurate) ...[
                                      const SizedBox(height: 16),
                                      const Divider(),
                                      CurationControls(
                                        key: ValueKey(_id),
                                        model: model,
                                        ids: [_id],
                                        single: true,
                                      ),
                                    ],
                                  ],
                                ],
                              ],
                            ),
                          ],
                        ),
                      ),
                    ),
                  ),
                ),
        ),
      );
    },
  );

  String _deliveryLabel(Json photo) {
    final confirmed =
        (photo['deliverySummary'] as Map?)?['confirmed'] as int? ?? 0;
    return switch (confirmed) {
      0 => 'No destination delivery confirmed yet.',
      1 => '1 destination delivery confirmed.',
      _ => '$confirmed destination deliveries confirmed.',
    };
  }
}
