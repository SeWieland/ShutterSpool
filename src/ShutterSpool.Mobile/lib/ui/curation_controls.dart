import 'package:material_ui/material_ui.dart';

import '../inbox/inbox_model.dart';
import 'photo_widgets.dart';

class BulkCurationScreen extends StatelessWidget {
  const BulkCurationScreen({super.key, required this.model});

  final InboxModel model;

  @override
  Widget build(BuildContext context) => ListenableBuilder(
    listenable: model,
    builder: (context, _) {
      final visible = model.active && model.canCurate;
      return Scaffold(
        appBar: AppBar(
          title: Text(
            visible
                ? 'Curate ${model.selected.length} selected'
                : 'Curate selected',
          ),
        ),
        body: SafeArea(
          top: false,
          child: Center(
            child: ConstrainedBox(
              constraints: const BoxConstraints(maxWidth: 720),
              child: ListView(
                padding: const EdgeInsets.all(16),
                children: [
                  if (visible && model.selected.isNotEmpty)
                    CurationControls(model: model, ids: model.selected.toList())
                  else
                    StatusText(
                      model.busy || !model.active
                          ? 'Checking workspace access…'
                          : 'No selected photographs remain available.',
                    ),
                ],
              ),
            ),
          ),
        ),
      );
    },
  );
}

class CurationControls extends StatefulWidget {
  const CurationControls({
    super.key,
    required this.model,
    required this.ids,
    this.single = false,
  });

  final InboxModel model;
  final List<String> ids;
  final bool single;

  @override
  State<CurationControls> createState() => _CurationControlsState();
}

class _CurationControlsState extends State<CurationControls> {
  late final _tagInput = TextEditingController(
    text: _model.unfinishedTag(widget.ids),
  );
  String? _tagError;

  InboxModel get _model => widget.model;
  bool get _enabled => _model.active && _model.canCurate && !_model.busy;
  bool get _canReviewRelease =>
      _enabled &&
      !_model.hasUnfinishedTagFor(widget.ids) &&
      !widget.ids.any(_model.drafts.containsKey);

  List<Json> _current() =>
      widget.ids.map(_model.captureFor).whereType<Json>().toList();

  Json _editFor(Json capture) => {
    ...curationOf(capture),
    ...?_model.drafts[captureId(capture)],
  };

  @override
  void didUpdateWidget(CurationControls oldWidget) {
    super.didUpdateWidget(oldWidget);
    final text = _model.unfinishedTag(widget.ids);
    if (_tagInput.text == text) return;
    _tagInput.value = TextEditingValue(
      text: text,
      selection: TextSelection.collapsed(offset: text.length),
    );
    _tagError = null;
  }

  @override
  void dispose() {
    _tagInput.dispose();
    super.dispose();
  }

  void _rating(int rating) {
    if (!_enabled) return;
    for (final capture in _current()) {
      if (_editFor(capture)['rating'] != rating) {
        _model.edit(capture, rating: rating);
      }
    }
  }

  void _tagChanged(String text) {
    _model.setUnfinishedTag(widget.ids, text);
    setState(() => _tagError = null);
  }

  void _clearTagInput() {
    _tagInput.clear();
    _tagChanged('');
  }

  void _tag({required bool remove, String? tag}) {
    if (!_enabled) return;
    final value = (tag ?? _tagInput.text).trim();
    if (value.isEmpty || value.length > 64) {
      setState(() => _tagError = 'Enter a tag of 1–64 characters.');
      return;
    }
    final changes = <(Json, List<String>)>[];
    for (final capture in _current()) {
      final tags = tagsOf(_editFor(capture));
      final existing = tags.indexWhere(
        (item) => item.toLowerCase() == value.toLowerCase(),
      );
      if (remove && existing >= 0) {
        changes.add((capture, [...tags]..removeAt(existing)));
      } else if (!remove && existing < 0) {
        if (tags.length >= 32) {
          setState(() => _tagError = 'A photograph can have up to 32 tags.');
          return;
        }
        changes.add((capture, [...tags, value]));
      }
    }
    if (changes.isEmpty) {
      setState(
        () => _tagError = remove
            ? 'None of these photographs has this tag.'
            : 'This tag is already present.',
      );
      return;
    }
    for (final (capture, tags) in changes) {
      _model.edit(capture, tags: tags);
    }
    if (tag == null) {
      _clearTagInput();
    } else {
      setState(() => _tagError = null);
    }
  }

  Future<void> _release(List<Json> eligible, {bool retry = false}) async {
    if (!_canReviewRelease || eligible.isEmpty) return;
    final workspace = _model.workspaceId;
    final review = {
      for (final capture in eligible)
        captureId(capture): curationOf(capture)['revision'] as int,
    };
    bool current() =>
        _canReviewRelease &&
        _model.workspaceId == workspace &&
        review.entries.every((entry) {
          final photo = _model.captureFor(entry.key);
          return photo != null &&
              !isReleased(photo) &&
              curationOf(photo)['revision'] == entry.value &&
              (!retry || _model.retryable('release').contains(entry.key));
        });
    final release = await showDialog<bool>(
      context: context,
      builder: (context) => ListenableBuilder(
        listenable: _model,
        builder: (context, _) => AlertDialog(
          title: Text(
            review.length == 1
                ? 'Release photograph now?'
                : 'Release ${review.length} photographs now?',
          ),
          content: Text(
            _model.busy
                ? 'Checking current release state…'
                : current()
                ? 'This records the release for routing. Destination delivery is tracked separately.'
                : 'The photographs changed. Review their current state before releasing.',
          ),
          actions: [
            TextButton(
              onPressed: () => Navigator.pop(context, false),
              child: const Text('Cancel'),
            ),
            FilledButton(
              onPressed: current() ? () => Navigator.pop(context, true) : null,
              child: const Text('Confirm release'),
            ),
          ],
        ),
      ),
    );
    if (!mounted || release != true || !current()) return;
    if (retry) {
      await _model.retryOutstanding(
        review.keys,
        operation: 'release',
        reviewedRevisions: review,
      );
    } else {
      await _model.save(
        review.keys.map((id) => _model.captureFor(id)!).toList(),
        operation: 'release',
      );
    }
  }

  Future<void> _discard() async {
    final workspace = _model.workspaceId;
    final targets = widget.ids.toSet();
    final discard = await showDialog<bool>(
      context: context,
      builder: (context) => AlertDialog(
        title: const Text('Discard pending edits?'),
        content: const Text(
          'Unsaved ratings, tags and unfinished tag text for these photographs will be discarded. The server’s current values will remain.',
        ),
        actions: [
          TextButton(
            onPressed: () => Navigator.pop(context, false),
            child: const Text('Keep editing'),
          ),
          FilledButton(
            onPressed: () => Navigator.pop(context, true),
            child: const Text('Discard edits'),
          ),
        ],
      ),
    );
    if (!mounted ||
        discard != true ||
        !_enabled ||
        _model.workspaceId != workspace) {
      return;
    }
    _model.discardEdits(targets);
  }

  @override
  Widget build(BuildContext context) {
    final photos = _current();
    if (photos.isEmpty) return const SizedBox.shrink();
    final theme = Theme.of(context);
    final single = widget.single;
    final edit = _editFor(photos.first);
    final ratings = {
      for (final photo in photos) _editFor(photo)['rating'] as int? ?? 0,
    };
    final rating = ratings.length == 1 ? ratings.single : null;
    final unfinished = _model.hasUnfinishedTagFor(widget.ids);
    final pending = photos
        .where((photo) => _model.drafts.containsKey(captureId(photo)))
        .toList();
    final needReview = photos.where((photo) {
      final status = _model.outcomes[captureId(photo)];
      return status != null &&
          status != 'committed' &&
          status != 'confirmed after refresh';
    }).toList();
    final retryCuration = _model.retryable('curation');
    final newEdits = pending
        .where(
          (photo) =>
              !retryCuration.contains(captureId(photo)) &&
              !needReview.contains(photo),
        )
        .toList();
    final unreleased = photos.where((photo) => !isReleased(photo)).toList();
    final release = unreleased
        .where((photo) => !needReview.contains(photo))
        .toList();
    final hold = release.where((photo) => !isHeld(photo)).toList();
    final restore = release
        .where(
          (photo) => isHeld(photo) && curationOf(photo)['policy'] != 'Manual',
        )
        .toList();

    return Column(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        Text(
          single ? 'Curation' : 'Edit selected photographs',
          style: theme.textTheme.titleLarge,
        ),
        if (_model.message case final message?)
          Padding(
            padding: const EdgeInsets.only(top: 6),
            child: StatusText(message),
          ),
        if (!single) ...[
          Wrap(
            spacing: 8,
            children: [
              for (final value in [true, false])
                OutlinedButton(
                  onPressed:
                      widget.ids.every(_model.canFavorite) &&
                          photos.any(
                            (photo) => captureIsFavorite(photo) != value,
                          )
                      ? () => _model.setFavorites(widget.ids, value)
                      : null,
                  child: Text(value ? 'Mark Favorite' : 'Remove Favorite'),
                ),
            ],
          ),
          if (!_model.busy && widget.ids.any(_model.favoriteNeedsRefresh))
            TextButton.icon(
              onPressed: _model.refresh,
              icon: const Icon(Icons.refresh),
              label: const Text('Refresh Favorites'),
            ),
          if (photos.any(captureIsFavorite))
            const Text(
              'Removing Favorite applies regular cleanup rules immediately; automatic cleanup keeps the Trash recovery window.',
            ),
        ],
        if (single && isReleased(photos.single))
          const Padding(
            padding: EdgeInsets.only(top: 6),
            child: StatusText(
              'Ratings and tags here are current curation. Release uses its saved snapshot.',
            ),
          ),
        const SizedBox(height: 12),
        Text(
          rating == null ? 'Mixed ratings' : ratingLabel(rating),
          style: theme.textTheme.titleSmall,
        ),
        Wrap(
          spacing: 4,
          children: [
            for (var stars = 1; stars <= 5; stars++)
              IconButton(
                tooltip: stars == 1 ? 'Rate 1 star' : 'Rate $stars stars',
                isSelected: rating == stars,
                onPressed: _enabled ? () => _rating(stars) : null,
                icon: Icon(
                  rating != null && rating >= stars
                      ? Icons.star_rounded
                      : Icons.star_border_rounded,
                  color: rating != null && rating >= stars
                      ? theme.colorScheme.primary
                      : null,
                ),
              ),
          ],
        ),
        Wrap(
          spacing: 8,
          runSpacing: 4,
          children: [
            Semantics(
              selected: rating == 0,
              child: TextButton(
                onPressed: _enabled ? () => _rating(0) : null,
                child: const Text('Clear rating'),
              ),
            ),
            Semantics(
              selected: rating == -1,
              child: TextButton(
                onPressed: _enabled ? () => _rating(-1) : null,
                child: const Text('Reject'),
              ),
            ),
          ],
        ),
        const SizedBox(height: 8),
        TextField(
          controller: _tagInput,
          enabled: _enabled,
          textInputAction: TextInputAction.done,
          onSubmitted: (_) => _tag(remove: false),
          onChanged: _tagChanged,
          decoration: InputDecoration(
            labelText: single ? 'Tag' : 'Tag for selected photographs',
            errorText: _tagError,
            border: const OutlineInputBorder(),
            suffixIcon: _tagInput.text.isEmpty
                ? null
                : IconButton(
                    onPressed: _enabled ? _clearTagInput : null,
                    tooltip: 'Clear tag input',
                    icon: const Icon(Icons.clear),
                  ),
          ),
        ),
        const SizedBox(height: 8),
        Wrap(
          spacing: 8,
          runSpacing: 8,
          children: [
            OutlinedButton(
              onPressed: _enabled ? () => _tag(remove: false) : null,
              child: const Text('Add tag'),
            ),
            if (!single)
              OutlinedButton(
                onPressed: _enabled ? () => _tag(remove: true) : null,
                child: const Text('Remove tag'),
              ),
            if (single)
              for (final tag in tagsOf(edit))
                InputChip(
                  label: Text(
                    tag,
                    maxLines: 1,
                    overflow: TextOverflow.ellipsis,
                  ),
                  deleteButtonTooltipMessage: 'Remove tag $tag',
                  onDeleted: _enabled
                      ? () => _tag(remove: true, tag: tag)
                      : null,
                ),
          ],
        ),
        if (pending.isNotEmpty || unfinished) ...[
          const SizedBox(height: 16),
          StatusText(
            pending.isEmpty
                ? 'Unfinished tag input'
                : single
                ? 'Unsaved edits'
                : pending.length == 1
                ? '1 photograph has unsaved edits'
                : '${pending.length} photographs have unsaved edits',
          ),
          const SizedBox(height: 6),
          Wrap(
            spacing: 8,
            runSpacing: 8,
            children: [
              if (pending.isNotEmpty)
                FilledButton(
                  onPressed: _enabled && newEdits.isNotEmpty
                      ? () => _model.save(newEdits)
                      : null,
                  child: const Text('Save edits'),
                ),
              TextButton(
                onPressed: _enabled ? _discard : null,
                child: const Text('Discard pending edits'),
              ),
            ],
          ),
        ],
        if (needReview.isNotEmpty) ...[
          const SizedBox(height: 16),
          Text('Review current values', style: theme.textTheme.titleMedium),
          for (final photo in needReview)
            _ReviewResult(
              photo: photo,
              draft: _model.drafts[captureId(photo)],
              status: _model.outcomes[captureId(photo)]!,
            ),
          Wrap(
            spacing: 8,
            runSpacing: 8,
            children: [
              for (final (action, label) in const [
                ('curation', 'Retry pending edits'),
                ('hold', 'Retry hold'),
                ('restore', 'Retry restore'),
                ('release', 'Review release retry'),
              ])
                if (photos.any(
                  (photo) =>
                      _model.retryable(action).contains(captureId(photo)),
                ))
                  OutlinedButton(
                    onPressed:
                        (action == 'release' ? _canReviewRelease : _enabled)
                        ? () {
                            final retry = photos
                                .where(
                                  (photo) => _model
                                      .retryable(action)
                                      .contains(captureId(photo)),
                                )
                                .toList();
                            if (action == 'release') {
                              _release(retry, retry: true);
                            } else {
                              _model.retryOutstanding(
                                retry.map(captureId),
                                operation: action,
                                reviewedRevisions: {
                                  for (final photo in retry)
                                    captureId(photo):
                                        curationOf(photo)['revision'] as int,
                                },
                              );
                            }
                          }
                        : null,
                    child: Text(label),
                  ),
              TextButton(
                onPressed: _enabled ? _model.refresh : null,
                child: const Text('Refresh current values'),
              ),
            ],
          ),
        ],
        if (unreleased.isNotEmpty) ...[
          const SizedBox(height: 12),
          const Divider(),
          const SizedBox(height: 6),
          Text('Release controls', style: theme.textTheme.titleMedium),
          if (pending.isNotEmpty)
            const Padding(
              padding: EdgeInsets.only(top: 6),
              child: StatusText(
                'Save or discard every pending edit before release.',
              ),
            ),
          if (unfinished)
            Padding(
              padding: const EdgeInsets.only(top: 6),
              child: StatusText(
                _tagInput.text.trim().isNotEmpty
                    ? 'Add or clear the entered tag before release.'
                    : 'Finish the tag in its editor or discard pending edits before release.',
              ),
            ),
          const SizedBox(height: 8),
          Wrap(
            spacing: 8,
            runSpacing: 8,
            children: [
              if (hold.isNotEmpty)
                OutlinedButton(
                  onPressed: _enabled
                      ? () => _model.save(hold, operation: 'hold')
                      : null,
                  child: const Text('Hold'),
                ),
              if (restore.isNotEmpty)
                OutlinedButton(
                  onPressed: _enabled
                      ? () => _model.save(restore, operation: 'restore')
                      : null,
                  child: const Text('Restore release policy'),
                ),
              if (release.isNotEmpty)
                FilledButton.tonal(
                  onPressed: _canReviewRelease ? () => _release(release) : null,
                  child: const Text('Release now'),
                ),
            ],
          ),
        ],
        if (!single) ...[
          const SizedBox(height: 16),
          Text('Selected photographs', style: theme.textTheme.titleMedium),
          for (final photo in photos.where(
            (photo) => !needReview.contains(photo),
          ))
            ListTile(
              contentPadding: EdgeInsets.zero,
              title: Text(captureName(photo)),
              trailing: captureIsFavorite(photo)
                  ? const Icon(Icons.favorite, semanticLabel: 'Favorite')
                  : null,
              subtitle: Text(
                '${releaseLabel(photo)} · ${ratingLabel(_editFor(photo)['rating'] as int? ?? 0)}',
              ),
            ),
        ],
      ],
    );
  }
}

class _ReviewResult extends StatelessWidget {
  const _ReviewResult({
    required this.photo,
    required this.draft,
    required this.status,
  });

  final Json photo;
  final Json? draft;
  final String status;

  String _values(Json state) {
    final tags = tagsOf(state);
    return '${ratingLabel(state['rating'] as int? ?? 0)} · ${tags.isEmpty ? 'No tags' : tags.join(', ')}';
  }

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    final current = curationOf(photo);
    return Padding(
      padding: const EdgeInsets.symmetric(vertical: 8),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Text(captureName(photo), style: theme.textTheme.titleSmall),
          StatusText(switch (status) {
            'unknown' => 'Outcome unknown',
            'conflict' => 'Changed on the server',
            _ => 'Change needs review',
          }),
          Text('Current workflow: ${releaseLabel(photo)}'),
          Text('Current: ${_values(current)}'),
          if (draft case final edit?)
            Text('Pending: ${_values({...current, ...edit})}'),
        ],
      ),
    );
  }
}
