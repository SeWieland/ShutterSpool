import 'dart:async';
import 'dart:math' as math;
import 'dart:ui' as ui;

import 'package:material_ui/material_ui.dart';

import '../data/api.dart';
import '../inbox/inbox_model.dart';
import 'inspection_canvas.dart';
import 'offline_browsing.dart';
import 'photo_widgets.dart';

Offset focusPosition(Size canvas, Size photo, Offset scenePoint) {
  final fitted = applyBoxFit(BoxFit.contain, photo, canvas).destination;
  final rect = Alignment.center.inscribe(fitted, Offset.zero & canvas);
  return Offset(
    ((scenePoint.dx - rect.left) / rect.width).clamp(0, 1),
    ((scenePoint.dy - rect.top) / rect.height).clamp(0, 1),
  );
}

Offset _boundedCenter(Offset center, Size photo, Size canvas) {
  final x = math.min(.5, canvas.width / (2 * photo.width));
  final y = math.min(.5, canvas.height / (2 * photo.height));
  return Offset(center.dx.clamp(x, 1 - x), center.dy.clamp(y, 1 - y));
}

Rect focusPhotoRect({
  required Size canvas,
  required Size source,
  required Offset center,
  required double zoom,
  required double devicePixelRatio,
}) {
  final rendered = source * (zoom / devicePixelRatio);
  final bounded = _boundedCenter(center, rendered, canvas);
  final origin =
      canvas.center(Offset.zero) -
      Offset(rendered.width * bounded.dx, rendered.height * bounded.dy);
  double snap(double value) =>
      (value * devicePixelRatio).round() / devicePixelRatio;
  return Offset(snap(origin.dx), snap(origin.dy)) & rendered;
}

class FocusInspection extends StatefulWidget {
  FocusInspection({
    super.key,
    required this.model,
    required this.id,
    required this.source,
    required this.initialCenter,
    this.initialFrameSize,
  }) : workspace = model.workspaceId,
       filter = model.filter;

  final InboxModel model;
  final String id;
  final Offset initialCenter;
  final Size? initialFrameSize;
  final String? workspace;
  final String filter;
  final String source;

  @override
  State<FocusInspection> createState() => _FocusInspectionState();
}

class _FocusInspectionState extends State<FocusInspection> {
  InboxModel get _model => widget.model;
  late int _epoch = _model.previewEpoch;
  late Offset _center = widget.initialCenter;
  late Size? _sourceSize = _model.focusSourceSize(widget.id, widget.source);
  double _zoom = 2;
  double _startZoom = 2;
  Offset? _gestureAnchor;
  Completer<void>? _request;
  Offset? _loadedCenter;
  FocusRegion? _region;
  ui.Image? _image;
  bool _failed = false;
  bool _resumeWhenEligible = false;
  bool _wasOffline = false;

  Json? get _photo {
    if (_model.workspaceId != widget.workspace ||
        (!_model.offline && _model.filter != widget.filter)) {
      return null;
    }
    final photo = _model.displayPhoto(widget.id);
    return photo != null &&
            previewSourceId(photo) == widget.source &&
            !previewWithdrawn(photo)
        ? photo
        : null;
  }

  bool get _eligible =>
      !_model.offline && _photo != null && _model.detail?['id'] == widget.id;

  @override
  void initState() {
    super.initState();
    _model.addListener(_scopeChanged);
    _wasOffline = _model.offline;
    if (_eligible) unawaited(_load());
  }

  void _scopeChanged() {
    final eligible = _eligible;
    final epochChanged = _epoch != _model.previewEpoch;
    final resumedOnline = _wasOffline && !_model.offline;
    _wasOffline = _model.offline;
    _epoch = _model.previewEpoch;
    if (epochChanged || !_model.active || resumedOnline) {
      _resumeWhenEligible = true;
    }
    if (!eligible || epochChanged) {
      final retryRequested = _failed || _request != null;
      _clear();
      // A region 404 may reread photo access. Wait for deliberate retry if
      // that read authorizes the same source again.
      _failed = retryRequested && !_resumeWhenEligible;
    }
    if (eligible && _resumeWhenEligible) {
      _resumeWhenEligible = false;
      unawaited(_load());
    } else {
      setState(() {});
    }
  }

  void _clear() {
    _cancel();
    _image?.dispose();
    _image = null;
    _region = null;
    _sourceSize = null;
    _loadedCenter = null;
    _gestureAnchor = null;
    _failed = false;
  }

  void _cancel() {
    _request?.complete();
    _request = null;
  }

  Future<void> _load() async {
    if (!_eligible) return;
    _cancel();
    final request = _request = Completer<void>();
    final wanted = _center;
    final epoch = _epoch;
    setState(() => _failed = false);
    bool current() =>
        mounted && !request.isCompleted && _eligible && _epoch == epoch;
    try {
      final region = await _model.focusRegion(
        widget.id,
        sourceAssetId: widget.source,
        x: (wanted.dx * 10000).round(),
        y: (wanted.dy * 10000).round(),
        abortTrigger: request.future,
      );
      if (!current()) return;
      final codec = await ui.instantiateImageCodec(region.bytes);
      try {
        if (!current()) return;
        final frame = await codec.getNextFrame();
        if (!current()) {
          frame.image.dispose();
          return;
        }
        setState(() {
          _image?.dispose();
          _image = frame.image;
          _region = region;
          _loadedCenter = wanted;
          _sourceSize = Size(
            region.sourceWidth.toDouble(),
            region.sourceHeight.toDouble(),
          );
        });
      } finally {
        codec.dispose();
      }
    } catch (_) {
      if (current()) setState(() => _failed = true);
    } finally {
      if (!request.isCompleted) request.complete();
      if (identical(_request, request)) setState(() => _request = null);
    }
  }

  @override
  void dispose() {
    _model.removeListener(_scopeChanged);
    _clear();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final photo = _photo;
    if (photo == null) {
      return InspectionCanvas(
        title: 'Focus',
        closeLabel: 'Close focus view',
        photo: _model.offlineLocked
            ? SafeArea(child: OfflineUnlock(model: _model))
            : Center(
                child: StatusText(
                  !_model.active || _model.busy
                      ? 'Checking photograph access…'
                      : 'Focus detail unavailable.',
                ),
              ),
      );
    }
    return PhotoPreview(
      model: _model,
      capture: photo,
      detail: true,
      builder: (preview, frame) => LayoutBuilder(
        builder: (context, bounds) {
          final canvas = bounds.biggest;
          final dpr = MediaQuery.devicePixelRatioOf(context);
          final available = frame ?? widget.initialFrameSize;
          final estimate = available == null
              ? null
              : available *
                    math.max(
                      1,
                      applyBoxFit(
                            BoxFit.contain,
                            available,
                            canvas,
                          ).destination.width *
                          dpr *
                          1.5 /
                          available.width,
                    );
          return _view(context, canvas, preview, _sourceSize ?? estimate);
        },
      ),
    );
  }

  Widget _view(
    BuildContext context,
    Size canvas,
    Widget preview,
    Size? source,
  ) {
    final dpr = MediaQuery.devicePixelRatioOf(context);
    final rect = source == null
        ? Offset.zero & canvas
        : focusPhotoRect(
            canvas: canvas,
            source: source,
            center: _center,
            zoom: _zoom,
            devicePixelRatio: dpr,
          );
    final region = _region;
    final scale = _zoom / dpr;
    final crop = region == null
        ? null
        : Rect.fromLTWH(
            rect.left + region.left * scale,
            rect.top + region.top * scale,
            region.side * scale,
            region.side * scale,
          );
    final showsOriginal =
        crop != null && _image != null && crop.overlaps(Offset.zero & canvas);

    void move(Offset center, double zoom) {
      if (source == null) return;
      _cancel();
      setState(() {
        _zoom = zoom;
        _center = _boundedCenter(center, source * (zoom / dpr), canvas);
      });
    }

    void zoomBy(double factor) {
      move(_center, (_zoom * factor).clamp(1.0, 4.0));
      _refreshCoverage(canvas, dpr);
    }

    Widget arrow(String name, IconData icon, Offset direction) {
      final delta = Offset(
        source == null ? 0 : direction.dx * canvas.width / rect.width * .6,
        source == null ? 0 : direction.dy * canvas.height / rect.height * .6,
      );
      final target = _boundedCenter(_center + delta, rect.size, canvas);
      return IconButton(
        tooltip: 'Move focus $name',
        onPressed:
            source == null ||
                target == _boundedCenter(_center, rect.size, canvas)
            ? null
            : () {
                move(target, _zoom);
                _refreshCoverage(canvas, dpr);
              },
        icon: Icon(icon),
      );
    }

    final status = _model.offline
        ? 'Offline • preview'
        : _failed
        ? 'Focus detail unavailable.'
        : _request != null
        ? 'Loading focus detail…'
        : showsOriginal
        ? 'Original detail • ${(_zoom * 100).round()}%'
        : 'Preview • ${(_zoom * 100).round()}%';

    return InspectionCanvas(
      title: 'Focus',
      closeLabel: 'Close focus view',
      photo: GestureDetector(
        behavior: HitTestBehavior.opaque,
        onScaleStart: source == null
            ? null
            : (event) {
                _startZoom = _zoom;
                final local = event.localFocalPoint - rect.topLeft;
                _gestureAnchor = Offset(
                  local.dx / rect.width,
                  local.dy / rect.height,
                );
              },
        onScaleUpdate: source == null
            ? null
            : (event) {
                final anchor = _gestureAnchor;
                if (anchor == null) return;
                final zoom = (_startZoom * event.scale).clamp(1.0, 4.0);
                final delta =
                    canvas.center(Offset.zero) - event.localFocalPoint;
                move(
                  anchor +
                      Offset(
                        delta.dx * dpr / (source.width * zoom),
                        delta.dy * dpr / (source.height * zoom),
                      ),
                  zoom,
                );
              },
        onScaleEnd: source == null
            ? null
            : (_) {
                _gestureAnchor = null;
                _refreshCoverage(canvas, dpr);
              },
        child: ClipRect(
          child: Stack(
            fit: StackFit.expand,
            children: [
              Positioned.fromRect(rect: rect, child: preview),
              if (crop != null && _image != null && _eligible)
                Positioned.fromRect(
                  rect: crop,
                  child: RawImage(
                    key: const ValueKey('focus-crop'),
                    image: _image,
                    fit: BoxFit.fill,
                    filterQuality: FilterQuality.none,
                    invertColors: MediaQuery.invertColorsOf(context),
                  ),
                ),
            ],
          ),
        ),
      ),
      status: Padding(
        padding: const EdgeInsets.symmetric(horizontal: 8),
        child: Wrap(
          alignment: WrapAlignment.center,
          crossAxisAlignment: WrapCrossAlignment.center,
          children: [
            Text(status, style: Theme.of(context).textTheme.labelSmall),
            if (_eligible && _failed)
              TextButton(
                onPressed: _load,
                child: const Text('Retry focus detail'),
              ),
          ],
        ),
      ),
      controls: Wrap(
        alignment: WrapAlignment.center,
        children: [
          IconButton(
            tooltip: 'Zoom out',
            onPressed: source != null && _zoom > 1
                ? () => zoomBy(1 / math.sqrt2)
                : null,
            icon: const Icon(Icons.zoom_out),
          ),
          arrow('left', Icons.chevron_left, const Offset(-1, 0)),
          arrow('up', Icons.keyboard_arrow_up, const Offset(0, -1)),
          arrow('down', Icons.keyboard_arrow_down, const Offset(0, 1)),
          arrow('right', Icons.chevron_right, const Offset(1, 0)),
          IconButton(
            tooltip: 'Zoom in',
            onPressed: source != null && _zoom < 4
                ? () => zoomBy(math.sqrt2)
                : null,
            icon: const Icon(Icons.zoom_in),
          ),
        ],
      ),
    );
  }

  void _refreshCoverage(Size canvas, double dpr) {
    final source = _sourceSize;
    if (!_eligible) return;
    if (source == null) {
      unawaited(_load());
      return;
    }
    final region = _region;
    final extent = Size(
      canvas.width * dpr / _zoom,
      canvas.height * dpr / _zoom,
    );
    final center = _boundedCenter(_center, source, extent);
    final visible = Rect.fromCenter(
      center: Offset(center.dx * source.width, center.dy * source.height),
      width: math.min(extent.width, source.width),
      height: math.min(extent.height, source.height),
    );
    final covered =
        region != null &&
        visible.left >= region.left &&
        visible.top >= region.top &&
        visible.right <= region.left + region.side &&
        visible.bottom <= region.top + region.side;
    if (!covered && (_loadedCenter != center || _failed)) {
      _center = center;
      unawaited(_load());
    } else {
      _cancel();
      setState(() => _failed = false);
    }
  }
}
