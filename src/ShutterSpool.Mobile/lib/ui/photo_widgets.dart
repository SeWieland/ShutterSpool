import 'dart:async';
import 'dart:math' as math;

import 'package:flutter/foundation.dart';
import 'package:material_ui/material_ui.dart';

import '../data/api.dart';
import '../inbox/inbox_model.dart';

String captureId(Json capture) => capture['id'] as String;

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
    Size? zoomedViewport,
    Widget Function(Widget preview, Size? frameSize)? builder,
  }) {
    final id = captureId(capture);
    final source = previewSourceId(capture);
    final withdrawn = previewWithdrawn(capture);
    return PhotoPreview._(
      key: ValueKey((id, detail, source, withdrawn, model.previewEpoch)),
      model: model,
      id: id,
      source: source,
      revision: model.previewRevision,
      detail: detail,
      withdrawn: withdrawn,
      zoomedViewport: zoomedViewport,
      builder: builder,
    );
  }

  const PhotoPreview._({
    super.key,
    required this.model,
    required this.id,
    required this.source,
    required this.revision,
    required this.detail,
    required this.withdrawn,
    required this.zoomedViewport,
    required this.builder,
  });

  final InboxModel model;
  final String id;
  final String? source;
  final int revision;
  final bool detail;
  final bool withdrawn;
  final Size? zoomedViewport;
  final Widget Function(Widget preview, Size? frameSize)? builder;

  @override
  State<PhotoPreview> createState() => _PhotoPreviewState();
}

enum _PreviewQuality { fit, sharp, inspection }

class _PhotoPreviewState extends State<PhotoPreview> {
  static const _detailWidth = 1280;
  static const _sharpLimit = 2048;
  ImageProvider? _image;
  ImageInfo? _frame;
  Uint8List? _bytes;
  Completer<void>? _previewRequest;
  Completer<void>? _inspectionRequest;
  VoidCallback? _cancelCandidate;
  _PreviewQuality? _decoding;
  _PreviewQuality _quality = _PreviewQuality.fit;
  bool _sharpenAttempted = false;
  bool _inspectionAttempted = false;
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
    } else if (oldWidget.zoomedViewport != widget.zoomedViewport) {
      _trySharpen();
    }
  }

  bool _current(int epoch, [int? revision]) {
    final model = widget.model;
    final detail = model.detail;
    return model.active &&
        model.access != null &&
        model.previewEpoch == epoch &&
        (revision == null || model.previewRevision == revision) &&
        (!widget.detail ||
            (detail != null &&
                detail['id'] == widget.id &&
                previewSourceId(detail) == widget.source &&
                !previewWithdrawn(detail)));
  }

  Future<void> _load() async {
    if (_decoding == _PreviewQuality.fit) _cancelCandidate?.call();
    _previewRequest?.complete();
    final request = _previewRequest = Completer<void>();
    final model = widget.model;
    final epoch = model.previewEpoch;
    final revision = widget.revision;
    final result = await model.preview(
      widget.id,
      detail: widget.detail,
      abortTrigger: request.future,
    );
    if (identical(_previewRequest, request)) _previewRequest = null;
    if (!mounted || !_current(epoch, revision) || result.state == 'discarded') {
      return;
    }

    final bytes = result.bytes;
    if (bytes == null) {
      if (_frame != null &&
          (result.state == 'retryable' ||
              (_inspectionAttempted && result.state != 'missing'))) {
        return;
      }
      _inspectionRequest?.complete();
      _inspectionRequest = null;
      _cancelCandidate?.call();
      setState(() {
        _clearFrame();
        _state = result.state;
      });
      return;
    }
    if (_quality == _PreviewQuality.inspection ||
        _decoding == _PreviewQuality.inspection) {
      return;
    }
    if (listEquals(bytes, _bytes)) {
      _trySharpen();
      return;
    }
    _cancelCandidate?.call();
    _decode(bytes, _PreviewQuality.fit);
  }

  void _trySharpen() {
    final viewport = widget.zoomedViewport;
    final bytes = _bytes;
    final image = _frame?.image;
    if (viewport == null ||
        bytes == null ||
        image == null ||
        !_current(widget.model.previewEpoch, widget.revision)) {
      return;
    }
    final decoded = Size(image.width.toDouble(), image.height.toDouble());
    final visible = applyBoxFit(BoxFit.contain, decoded, viewport).destination;
    if (visible.longestSide > math.max(_sharpLimit, decoded.longestSide) &&
        !_inspectionAttempted) {
      _inspectionAttempted = true;
      unawaited(_loadInspection());
    }
    if (visible.longestSide > decoded.longestSide &&
        !_sharpenAttempted &&
        _cancelCandidate == null &&
        image.width >= _detailWidth &&
        image.height < _sharpLimit &&
        _quality == _PreviewQuality.fit) {
      _sharpenAttempted = true;
      _decode(bytes, _PreviewQuality.sharp);
    }
  }

  Future<void> _loadInspection() async {
    final request = _inspectionRequest = Completer<void>();
    final epoch = widget.model.previewEpoch;
    final result = await widget.model.inspectionPreview(
      widget.id,
      abortTrigger: request.future,
    );
    if (identical(_inspectionRequest, request)) _inspectionRequest = null;
    if (!mounted || request.isCompleted || !_current(epoch)) return;
    if (result.bytes case final bytes?) {
      _cancelCandidate?.call();
      _decode(bytes, _PreviewQuality.inspection);
    }
  }

  void _decode(Uint8List bytes, _PreviewQuality quality) {
    final epoch = widget.model.previewEpoch;
    final revision = quality == _PreviewQuality.fit ? widget.revision : null;
    final memory = MemoryImage(bytes);
    final (width, height) = switch (quality) {
      _PreviewQuality.fit => (_detailWidth, _sharpLimit),
      _PreviewQuality.sharp => (_sharpLimit, _sharpLimit),
      _PreviewQuality.inspection => (
        inspectionPreviewDimension,
        inspectionPreviewDimension,
      ),
    };
    final candidate = widget.detail
        ? ResizeImage(
            memory,
            policy: ResizeImagePolicy.fit,
            width: width,
            height: height,
          )
        : ResizeImage(memory, width: 416);
    final stream = candidate.resolve(createLocalImageConfiguration(context));
    late final ImageStreamListener listener;
    void detach() {
      stream.removeListener(listener);
      _cancelCandidate = null;
      _decoding = null;
    }

    _decoding = quality;
    _cancelCandidate = () {
      if (quality == _PreviewQuality.sharp) _sharpenAttempted = false;
      detach();
      unawaited(candidate.evict());
    };
    listener = ImageStreamListener(
      (frame, _) {
        detach();
        final current = _frame?.image;
        if (!mounted ||
            !_current(epoch, revision) ||
            (quality != _PreviewQuality.fit &&
                current != null &&
                frame.image.width <= current.width &&
                frame.image.height <= current.height)) {
          frame.dispose();
          unawaited(candidate.evict());
          return;
        }
        setState(() {
          _clearFrame();
          _image = candidate;
          _frame = frame;
          _bytes = quality == _PreviewQuality.inspection ? null : bytes;
          _quality = quality;
          _sharpenAttempted = quality != _PreviewQuality.fit;
        });
        _trySharpen();
      },
      onError: (_, _) {
        detach();
        unawaited(candidate.evict());
        if (mounted && _current(epoch, revision) && _frame == null) {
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
    _quality = _PreviewQuality.fit;
  }

  @override
  void dispose() {
    _previewRequest?.complete();
    _inspectionRequest?.complete();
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
    final frame = _frame;
    final frameSize = frame == null
        ? null
        : Size(frame.image.width.toDouble(), frame.image.height.toDouble());
    final viewport = widget.zoomedViewport;
    final Widget preview;
    if (frame != null) {
      preview = RawImage(
        image: frame.image,
        scale: frame.scale,
        width: double.infinity,
        height: double.infinity,
        fit: widget.detail ? BoxFit.contain : BoxFit.cover,
        invertColors: MediaQuery.invertColorsOf(context),
        filterQuality:
            frameSize != null &&
                viewport != null &&
                applyBoxFit(
                      BoxFit.contain,
                      frameSize,
                      viewport,
                    ).destination.longestSide >=
                    frameSize.longestSide - 0.5
            ? FilterQuality.none
            : FilterQuality.medium,
      );
    } else {
      preview = switch (_state) {
        'loading' => placeholder('Loading preview', Icons.image_outlined),
        'pending' => placeholder(
          'Preview pending',
          Icons.image_not_supported_outlined,
        ),
        'retryable' => placeholder(
          'Preview connection unavailable',
          Icons.image_not_supported_outlined,
        ),
        _ => placeholder(
          'Preview unavailable',
          Icons.image_not_supported_outlined,
        ),
      };
    }
    return widget.builder?.call(preview, frameSize) ?? preview;
  }
}
