import 'dart:async';
import 'dart:math' as math;

import 'package:flutter/foundation.dart';
import 'package:material_ui/material_ui.dart';

import '../inbox/inbox_model.dart';
import 'curation_controls.dart';
import 'offline_browsing.dart';
import 'photo_detail.dart';
import 'photo_widgets.dart';

class InboxScreen extends StatefulWidget {
  const InboxScreen({
    super.key,
    required this.model,
    required this.title,
    required this.accountActions,
    required this.export,
  });

  final InboxModel model;
  final String title;
  final List<Widget> accountActions;
  final PhotoExport export;

  @override
  State<InboxScreen> createState() => _InboxScreenState();
}

class _InboxScreenState extends State<InboxScreen> {
  final _scroll = ScrollController();
  List<String> _displayed = const [];
  int _displayedColumns = 2;
  double _displayedStride = 0;
  double _lastScrollOffset = 0;
  bool _withdrawingAccess = false;
  bool _selecting = false;

  InboxModel get _model => widget.model;

  @override
  void dispose() {
    _scroll.dispose();
    super.dispose();
  }

  void _updateAnchor(
    List<String> ids,
    int columns,
    double stride,
    bool authorized,
  ) {
    if (!authorized) {
      if (!_withdrawingAccess && _scroll.hasClients) {
        _lastScrollOffset = _scroll.offset;
      }
      if (_model.active && !_model.busy) {
        _displayed = const [];
        _lastScrollOffset = 0;
      }
      _withdrawingAccess = true;
      return;
    }
    final restoring = _withdrawingAccess;
    _withdrawingAccess = false;
    if (!restoring &&
        listEquals(ids, _displayed) &&
        columns == _displayedColumns &&
        stride == _displayedStride) {
      return;
    }
    final offset = restoring
        ? _lastScrollOffset
        : _scroll.hasClients
        ? _scroll.offset
        : 0.0;
    final row = _displayedStride == 0 ? 0 : (offset / _displayedStride).floor();
    final oldIndex = row * _displayedColumns;
    final nextIndex = row > 0 && oldIndex < _displayed.length
        ? ids.indexOf(_displayed[oldIndex])
        : -1;
    final target = nextIndex < 0
        ? offset
        : (nextIndex ~/ columns) * stride + offset.remainder(_displayedStride);
    _displayed = ids;
    _displayedColumns = columns;
    _displayedStride = stride;
    if (offset > 0 && (restoring || target != offset)) {
      WidgetsBinding.instance.addPostFrameCallback((_) {
        if (mounted && identical(_displayed, ids) && _scroll.hasClients) {
          _scroll.jumpTo(
            target.clamp(0, _scroll.position.maxScrollExtent).toDouble(),
          );
        }
      });
    }
  }

  void _filter(String filter) {
    if (filter == _model.filter) return;
    _lastScrollOffset = 0;
    if (_scroll.hasClients) _scroll.jumpTo(0);
    setState(() => _selecting = false);
    unawaited(_model.setFilter(filter));
  }

  void _toggle(String id) {
    if (!_model.canCurate) return;
    if (!_selecting) setState(() => _selecting = true);
    _model.toggle(id);
  }

  void _stopSelecting() {
    setState(() => _selecting = false);
    _model.clearSelection();
  }

  Future<void> _open(String id) async {
    final initialRead = _model.open(id);
    await Navigator.of(context).push(
      MaterialPageRoute<void>(
        allowSnapshotting: false,
        builder: (context) => PhotoDetail(
          model: _model,
          id: id,
          initialRead: initialRead,
          export: widget.export,
        ),
      ),
    );
    if (mounted) _model.closeDetail();
  }

  @override
  Widget build(BuildContext context) => ListenableBuilder(
    listenable: _model,
    builder: (context, _) {
      final authorized = _model.canBrowse && !_model.offlineLocked;
      final offline = _model.offline;
      final selecting = _selecting && !offline && _model.canCurate;
      final theme = Theme.of(context);
      return PopScope(
        canPop: !selecting,
        onPopInvokedWithResult: (didPop, _) {
          if (!didPop && selecting) _stopSelecting();
        },
        child: Scaffold(
          appBar: AppBar(
            titleSpacing: 4,
            title: Text(
              authorized ? widget.title : 'Photographs',
              maxLines: 1,
              overflow: TextOverflow.ellipsis,
            ),
            actions: [
              if (authorized && !offline)
                Semantics(
                  liveRegion: true,
                  child: Tooltip(
                    message: _model.live
                        ? 'Live updates on'
                        : 'Live updates unavailable',
                    triggerMode: TooltipTriggerMode.tap,
                    child: SizedBox.square(
                      dimension: 48,
                      child: Icon(
                        _model.live ? Icons.sensors : Icons.sensors_off,
                        size: 20,
                        color: theme.colorScheme.onSurfaceVariant,
                      ),
                    ),
                  ),
                ),
              ...widget.accountActions,
            ],
            leading: selecting
                ? IconButton(
                    tooltip: 'Clear selection',
                    onPressed: _stopSelecting,
                    icon: const Icon(Icons.close),
                  )
                : Center(
                    child: Image.asset(
                      'assets/shutter-color.png',
                      width: 28,
                      height: 28,
                      excludeFromSemantics: true,
                    ),
                  ),
          ),
          body: SafeArea(
            top: false,
            child: Center(
              child: ConstrainedBox(
                constraints: const BoxConstraints(maxWidth: 1120),
                child: _model.offlineLocked
                    ? OfflineUnlock(model: _model)
                    : Column(
                        children: [
                          if (authorized)
                            Align(
                              alignment: AlignmentDirectional.centerStart,
                              child: Padding(
                                padding: const EdgeInsets.symmetric(
                                  horizontal: 16,
                                ),
                                child: OfflineStatus(model: _model),
                              ),
                            ),
                          if (authorized && !offline)
                            Padding(
                              padding: const EdgeInsets.symmetric(
                                horizontal: 16,
                              ),
                              child: Wrap(
                                spacing: 8,
                                runSpacing: 4,
                                crossAxisAlignment: WrapCrossAlignment.center,
                                children: [
                                  PopupMenuButton<String>(
                                    tooltip: 'Filter photographs',
                                    onSelected: _filter,
                                    initialValue: _model.filter,
                                    itemBuilder: (_) => [
                                      const PopupMenuItem(
                                        value: 'all',
                                        child: Text('All photographs'),
                                      ),
                                      const PopupMenuItem(
                                        value: 'picked',
                                        child: Text('Picked'),
                                      ),
                                      if (_model.canCurate ||
                                          _model.access?['viewerPolicy']?['includeUnreleased'] ==
                                              true)
                                        const PopupMenuItem(
                                          value: 'unreleased',
                                          child: Text('Unreleased'),
                                        ),
                                    ],
                                    child: ConstrainedBox(
                                      constraints: const BoxConstraints(
                                        minHeight: 48,
                                      ),
                                      child: Row(
                                        mainAxisSize: MainAxisSize.min,
                                        children: [
                                          const Icon(
                                            Icons.filter_list,
                                            size: 20,
                                          ),
                                          const SizedBox(width: 8),
                                          Flexible(
                                            child: Text(switch (_model.filter) {
                                              'picked' => 'Picked',
                                              'unreleased' => 'Unreleased',
                                              _ => 'All photographs',
                                            }),
                                          ),
                                          const Icon(
                                            Icons.arrow_drop_down,
                                            size: 20,
                                          ),
                                        ],
                                      ),
                                    ),
                                  ),
                                  if (_model.canCurate && !selecting)
                                    TextButton.icon(
                                      onPressed: () =>
                                          setState(() => _selecting = true),
                                      icon: const Icon(Icons.checklist),
                                      label: const Text('Select'),
                                    ),
                                  if (selecting)
                                    FilledButton.tonal(
                                      onPressed: _model.selected.isEmpty
                                          ? null
                                          : () => Navigator.of(context).push(
                                              MaterialPageRoute<void>(
                                                builder: (_) =>
                                                    BulkCurationScreen(
                                                      model: _model,
                                                    ),
                                              ),
                                            ),
                                      child: Text(
                                        'Curate selected (${_model.selected.length})',
                                      ),
                                    ),
                                ],
                              ),
                            ),
                          if (!offline)
                            if (_model.message case final message?)
                              Padding(
                                padding: const EdgeInsets.fromLTRB(
                                  16,
                                  4,
                                  16,
                                  8,
                                ),
                                child: Align(
                                  alignment: Alignment.centerLeft,
                                  child: StatusText(message),
                                ),
                              ),
                          SizedBox(
                            height: 4,
                            child: _model.busy
                                ? const LinearProgressIndicator(
                                    semanticsLabel: 'Checking photographs',
                                  )
                                : null,
                          ),
                          Expanded(
                            child: LayoutBuilder(
                              builder: (context, box) {
                                final columns = (box.maxWidth / 174)
                                    .floor()
                                    .clamp(2, 5);
                                const space = 8.0;
                                final width =
                                    (box.maxWidth -
                                        2 * space -
                                        (columns - 1) * space) /
                                    columns;
                                final caption = math.min(
                                  MediaQuery.textScalerOf(context).scale(15) *
                                          2.4 +
                                      16,
                                  110.0,
                                );
                                final extent = width * .8 + caption;
                                final items = authorized
                                    ? _model.items
                                    : const <Json>[];
                                final indices = {
                                  for (final (index, item) in items.indexed)
                                    captureId(item): index,
                                };
                                _updateAnchor(
                                  indices.keys.toList(),
                                  columns,
                                  extent + space,
                                  authorized,
                                );
                                return RefreshIndicator(
                                  onRefresh: _model.refresh,
                                  child: CustomScrollView(
                                    controller: _scroll,
                                    physics:
                                        const AlwaysScrollableScrollPhysics(),
                                    slivers: [
                                      if (items.isEmpty)
                                        SliverFillRemaining(
                                          hasScrollBody: false,
                                          child: Center(
                                            child: Padding(
                                              padding: const EdgeInsets.all(24),
                                              child: Column(
                                                mainAxisSize: MainAxisSize.min,
                                                children: [
                                                  Icon(
                                                    authorized
                                                        ? Icons
                                                              .collections_outlined
                                                        : Icons.photo_outlined,
                                                    size: 36,
                                                  ),
                                                  const SizedBox(height: 12),
                                                  Text(
                                                    offline && authorized
                                                        ? 'No photos saved for offline viewing.'
                                                        : authorized
                                                        ? (_model.busy
                                                              ? 'Loading photographs…'
                                                              : _model.filter ==
                                                                    'all'
                                                              ? 'No photographs yet.'
                                                              : 'No photographs match this filter.')
                                                        : (_model.busy ||
                                                                  !_model.active
                                                              ? 'Checking workspace access…'
                                                              : 'Workspace access is unavailable.'),
                                                    textAlign: TextAlign.center,
                                                  ),
                                                  if (offline && authorized)
                                                    const Padding(
                                                      padding: EdgeInsets.only(
                                                        top: 8,
                                                      ),
                                                      child: StatusText(
                                                        'Open photos while connected to keep previews on this device.',
                                                      ),
                                                    ),
                                                  if (!_model.busy &&
                                                      !authorized &&
                                                      _model.active)
                                                    TextButton(
                                                      onPressed: _model.refresh,
                                                      child: const Text(
                                                        'Refresh workspace',
                                                      ),
                                                    ),
                                                ],
                                              ),
                                            ),
                                          ),
                                        ),
                                      if (items.isNotEmpty)
                                        SliverPadding(
                                          padding: const EdgeInsets.fromLTRB(
                                            space,
                                            space,
                                            space,
                                            16,
                                          ),
                                          sliver: SliverGrid.builder(
                                            gridDelegate:
                                                SliverGridDelegateWithFixedCrossAxisCount(
                                                  crossAxisCount: columns,
                                                  mainAxisSpacing: space,
                                                  crossAxisSpacing: space,
                                                  mainAxisExtent: extent,
                                                ),
                                            itemCount: items.length,
                                            findChildIndexCallback: (key) =>
                                                indices[(key
                                                        as ValueKey<String>)
                                                    .value],
                                            itemBuilder: (context, index) {
                                              final capture = items[index];
                                              final id = captureId(capture);
                                              return _PhotoTile(
                                                key: ValueKey(id),
                                                model: _model,
                                                capture: capture,
                                                selecting: selecting,
                                                selected: _model.selected
                                                    .contains(id),
                                                open: selecting
                                                    ? () => _toggle(id)
                                                    : () => _open(id),
                                                select:
                                                    !offline && _model.canCurate
                                                    ? () => _toggle(id)
                                                    : null,
                                              );
                                            },
                                          ),
                                        ),
                                      if (authorized &&
                                          !offline &&
                                          _model.cursor != null)
                                        SliverToBoxAdapter(
                                          child: Center(
                                            child: Padding(
                                              padding: const EdgeInsets.only(
                                                bottom: 16,
                                              ),
                                              child: OutlinedButton(
                                                onPressed: _model.busy
                                                    ? null
                                                    : _model.loadMore,
                                                child: const Text(
                                                  'Load more photographs',
                                                ),
                                              ),
                                            ),
                                          ),
                                        ),
                                    ],
                                  ),
                                );
                              },
                            ),
                          ),
                        ],
                      ),
              ),
            ),
          ),
        ),
      );
    },
  );
}

class _PhotoTile extends StatelessWidget {
  const _PhotoTile({
    super.key,
    required this.model,
    required this.capture,
    required this.selecting,
    required this.selected,
    required this.open,
    required this.select,
  });

  final InboxModel model;
  final Json capture;
  final bool selecting;
  final bool selected;
  final VoidCallback open;
  final VoidCallback? select;

  @override
  Widget build(BuildContext context) {
    final id = captureId(capture);
    final name = captureName(capture);
    final theme = Theme.of(context);
    final offline = model.offline;
    final rating = offline ? 0 : curationOf(capture)['rating'] as int? ?? 0;
    final caption = offline
        ? null
        : model.drafts.containsKey(id)
        ? 'Unsaved edits'
        : model.canCurate && rating != 0
        ? ratingLabel(rating)
        : releaseLabel(capture);
    return Semantics(
      button: true,
      selected: selecting ? selected : null,
      child: Material(
        borderRadius: BorderRadius.circular(10),
        clipBehavior: Clip.antiAlias,
        color: selected
            ? theme.colorScheme.secondaryContainer
            : theme.colorScheme.surfaceContainer,
        child: InkWell(
          onTap: open,
          onDoubleTap: !offline && !selecting && model.canCurate
              ? () {
                  if (model.canFavorite(id)) {
                    model.setFavorite(id, !captureIsFavorite(capture));
                  } else {
                    ScaffoldMessenger.of(context).showSnackBar(
                      SnackBar(
                        content: Text(
                          model.busy
                              ? 'Another update is in progress. Double-tap again when it finishes.'
                              : 'Refresh the gallery, then double-tap to change Favorite.',
                        ),
                      ),
                    );
                  }
                }
              : null,
          onLongPress: selecting ? null : select,
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              Expanded(
                child: Stack(
                  fit: StackFit.expand,
                  children: [
                    PhotoPreview(model: model, capture: capture),
                    if (!offline && captureIsFavorite(capture))
                      Positioned(
                        right: 8,
                        top: 8,
                        child: Semantics(
                          label: 'Favorite',
                          child: const Icon(
                            Icons.favorite,
                            size: 20,
                            color: Color(0xfff3a6a0),
                            shadows: [
                              Shadow(blurRadius: 4, color: Colors.black),
                            ],
                          ),
                        ),
                      ),
                    if (selecting)
                      Positioned(
                        left: 8,
                        top: 8,
                        child: Icon(
                          selected
                              ? Icons.check_circle
                              : Icons.radio_button_unchecked,
                          color: Colors.white,
                          shadows: const [
                            Shadow(blurRadius: 4, color: Colors.black),
                          ],
                        ),
                      ),
                  ],
                ),
              ),
              Padding(
                padding: const EdgeInsets.fromLTRB(8, 6, 8, 8),
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Text(
                      name,
                      maxLines: 1,
                      overflow: TextOverflow.ellipsis,
                      style: theme.textTheme.labelLarge,
                    ),
                    if (caption != null)
                      Text(
                        caption,
                        maxLines: 1,
                        overflow: TextOverflow.ellipsis,
                        style: theme.textTheme.labelSmall,
                      ),
                  ],
                ),
              ),
            ],
          ),
        ),
      ),
    );
  }
}
