import 'dart:async';

import 'package:flutter/foundation.dart';
import 'package:material_ui/material_ui.dart';

import '../inbox/inbox_model.dart';

String captureId(Json capture) => capture['id'] as String;
String? _previewSourceId(Json capture) {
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

String captureName(Json capture) =>
    capture['displayName'] as String? ?? 'Photograph';
Json curationOf(Json capture) => capture['curation'] as Json;
List<String> tagsOf(Json state) =>
    (state['tags'] as List? ?? const []).cast<String>();
bool isReleased(Json capture) => curationOf(capture)['releasedAt'] != null;
bool isHeld(Json capture) => curationOf(capture)['held'] == true;

String ratingLabel(int rating) => switch (rating) {
  -1 => 'Rejected',
  0 => 'Unrated',
  1 => 'Picked · 1 star',
  _ => 'Picked · $rating stars',
};

String releaseLabel(Json capture) {
  if (isReleased(capture)) return 'Released';
  if (isHeld(capture)) return 'Held';
  final state = curationOf(capture);
  return state['releaseDueAt'] is String
      ? 'Automatic release pending'
      : 'Awaiting release';
}

class StatusText extends StatelessWidget {
  const StatusText(this.message, {super.key});

  final String message;

  @override
  Widget build(BuildContext context) => Semantics(
    liveRegion: true,
    child: Text(
      message,
      style: TextStyle(color: Theme.of(context).colorScheme.onSurfaceVariant),
    ),
  );
}

class FavoriteButton extends StatelessWidget {
  const FavoriteButton({super.key, required this.model, required this.photo});

  final InboxModel model;
  final Json photo;

  @override
  Widget build(BuildContext context) {
    final favorite = captureIsFavorite(photo);
    final id = captureId(photo);
    const color = Color(0xfff3a6a0);
    if (!model.canCurate) {
      return favorite
          ? Semantics(
              label: 'Favorite',
              child: const Icon(Icons.favorite, color: color),
            )
          : const SizedBox.shrink();
    }
    return Semantics(
      toggled: favorite,
      hint: favorite
          ? 'Removing Favorite applies regular cleanup rules immediately; automatic cleanup keeps the Trash recovery window.'
          : null,
      child: IconButton.filledTonal(
        tooltip: favorite ? 'Remove Favorite' : 'Mark Favorite',
        constraints: const BoxConstraints(minWidth: 48, minHeight: 48),
        color: favorite ? color : null,
        icon: Icon(favorite ? Icons.favorite : Icons.favorite_border),
        onPressed: model.canFavorite(id)
            ? () => model.setFavorite(id, !favorite)
            : null,
      ),
    );
  }
}

class PhotoPreview extends StatefulWidget {
  factory PhotoPreview({
    required InboxModel model,
    required Json capture,
    bool detail = false,
  }) {
    final id = captureId(capture);
    final source = _previewSourceId(capture);
    final retention = capture['retention'];
    final withdrawn = switch (retention?['disposition']) {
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
    return PhotoPreview._(
      key: ValueKey((id, detail, source, withdrawn, model.previewEpoch)),
      model: model,
      id: id,
      revision: model.previewRevision,
      detail: detail,
      withdrawn: withdrawn,
    );
  }

  const PhotoPreview._({
    super.key,
    required this.model,
    required this.id,
    required this.revision,
    required this.detail,
    required this.withdrawn,
  });

  final InboxModel model;
  final String id;
  final int revision;
  final bool detail;
  final bool withdrawn;

  @override
  State<PhotoPreview> createState() => _PhotoPreviewState();
}

class _PhotoPreviewState extends State<PhotoPreview> {
  ImageProvider? _image;
  ImageInfo? _frame;
  Uint8List? _bytes;
  VoidCallback? _cancelCandidate;
  String _state = 'loading';

  @override
  void initState() {
    super.initState();
    if (widget.withdrawn) {
      _state = 'unavailable';
    } else {
      unawaited(_load());
    }
  }

  @override
  void didUpdateWidget(PhotoPreview oldWidget) {
    super.didUpdateWidget(oldWidget);
    if (!widget.withdrawn && oldWidget.revision != widget.revision) {
      unawaited(_load());
    }
  }

  Future<void> _load() async {
    _cancelCandidate?.call();
    final model = widget.model;
    final epoch = model.previewEpoch;
    final revision = widget.revision;
    bool currentRevision() =>
        model.previewEpoch == epoch && model.previewRevision == revision;
    final result = await model.preview(widget.id, detail: widget.detail);
    if (!mounted || !currentRevision() || result.state == 'discarded') return;

    final bytes = result.bytes;
    if (bytes == null) {
      if (result.state == 'retryable' && _frame != null) return;
      setState(() {
        _clearFrame();
        _state = result.state;
      });
      return;
    }
    if (listEquals(bytes, _bytes)) return;

    final candidate = ResizeImage(
      MemoryImage(bytes),
      width: widget.detail ? 1280 : 416,
    );
    final stream = candidate.resolve(createLocalImageConfiguration(context));
    late final ImageStreamListener listener;
    void detach() {
      stream.removeListener(listener);
      _cancelCandidate = null;
    }

    _cancelCandidate = () {
      detach();
      unawaited(candidate.evict());
    };
    listener = ImageStreamListener(
      (frame, _) {
        detach();
        if (!mounted || !currentRevision()) {
          frame.dispose();
          unawaited(candidate.evict());
          return;
        }
        setState(() {
          _clearFrame();
          _image = candidate;
          _frame = frame;
          _bytes = bytes;
        });
      },
      onError: (_, _) {
        _cancelCandidate?.call();
        if (mounted && currentRevision() && _frame == null) {
          setState(() => _state = 'unavailable');
        }
      },
    );
    stream.addListener(listener);
  }

  void _clearFrame() {
    unawaited(_image?.evict());
    _frame?.dispose();
    _frame = null;
    _image = null;
    _bytes = null;
  }

  @override
  void dispose() {
    _cancelCandidate?.call();
    _clearFrame();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    Widget placeholder(String message, IconData icon) => ColoredBox(
      color: theme.colorScheme.surfaceContainer,
      child: Center(
        child: Padding(
          padding: const EdgeInsets.all(8),
          child: Column(
            mainAxisSize: MainAxisSize.min,
            children: [
              Icon(icon, color: theme.colorScheme.onSurfaceVariant),
              const SizedBox(height: 4),
              Text(
                message,
                maxLines: 2,
                overflow: TextOverflow.ellipsis,
                textAlign: TextAlign.center,
                style: theme.textTheme.labelSmall,
              ),
            ],
          ),
        ),
      ),
    );
    if (_frame case final frame?) {
      return RawImage(
        image: frame.image,
        scale: frame.scale,
        width: double.infinity,
        height: double.infinity,
        fit: widget.detail ? BoxFit.contain : BoxFit.cover,
        invertColors: MediaQuery.invertColorsOf(context),
        filterQuality: FilterQuality.medium,
      );
    }
    if (_state == 'loading') {
      return placeholder('Loading preview', Icons.image_outlined);
    }
    return placeholder(
      _state == 'pending' ? 'Preview pending' : 'Preview unavailable',
      Icons.image_not_supported_outlined,
    );
  }
}
