import 'dart:async';
import 'dart:math' as math;

import 'package:material_ui/material_ui.dart';

import '../data/api.dart' show inspectionPreviewDimension;
import '../inbox/inbox_model.dart';
import 'focus_inspection.dart';
import 'inspection_canvas.dart';
import 'offline_browsing.dart';
import 'photo_widgets.dart';

class PhotoInspection extends StatefulWidget {
  const PhotoInspection({
    super.key,
    required this.model,
    required this.id,
    required this.open,
  });

  final InboxModel model;
  final String id;
  final Future<void> Function(String id) open;

  @override
  State<PhotoInspection> createState() => _PhotoInspectionState();
}

class _PhotoInspectionState extends State<PhotoInspection> {
  static const _fitThreshold = 1.01;
  final _transform = TransformationController();
  final _canvas = GlobalKey();
  late final _workspace = widget.model.workspaceId;
  late final _filter = widget.model.filter;
  late String _id = widget.id;
  bool _moving = false;
  late bool _wasOffline = widget.model.offline;
  String? _pagingNotice;
  Offset? _swipeStart;
  Offset _swipeDistance = Offset.zero;
  final _pointers = <int>{};
  bool _multiTouch = false;

  InboxModel get _model => widget.model;
  bool get _inScope =>
      _model.canBrowse &&
      !_model.offlineLocked &&
      _model.workspaceId == _workspace &&
      (_model.offline || _model.filter == _filter);
  double get _scale => _transform.value.getMaxScaleOnAxis();
  bool get _atFit => _scale < _fitThreshold;
  double _maximumZoom(Size? canvas, Size? frame) {
    if (canvas == null || canvas.isEmpty || frame == null) return 4.0;
    final fitted = applyBoxFit(BoxFit.contain, frame, canvas).destination;
    final physicalSide =
        fitted.longestSide * MediaQuery.devicePixelRatioOf(context);
    return math.max(4.0, inspectionPreviewDimension / physicalSide);
  }

  bool _canNavigate(int direction) =>
      !_moving &&
      (_model.adjacentCapture(_id, direction) != null ||
          _model.canPageForAdjacent(_id, direction));

  Future<void> _navigate(int direction) async {
    if (!_inScope ||
        _model.displayPhoto(_id) == null ||
        !_canNavigate(direction)) {
      return;
    }
    final start = _id;
    var target = _model.adjacentCapture(start, direction);
    if (target == null) {
      setState(() {
        _moving = true;
        _pagingNotice = null;
      });
      try {
        target = await _model.pageForAdjacent(start, direction);
      } finally {
        if (mounted) setState(() => _moving = false);
      }
      if (!mounted ||
          ModalRoute.isCurrentOf(context) != true ||
          !_inScope ||
          _id != start ||
          _model.displayPhoto(start) == null) {
        return;
      }
      if (target == null && _model.message == null) {
        setState(
          () => _pagingNotice = 'No adjacent photograph in the loaded view.',
        );
      }
    }
    if (target == null) return;
    _fit();
    setState(() {
      _id = target!;
      _pagingNotice = null;
    });
    unawaited(widget.open(target));
  }

  void _fit() => _transform.value = Matrix4.identity();

  @override
  void initState() {
    super.initState();
    _model.addListener(_connectionChanged);
    unawaited(setInspectionImmersive(true));
  }

  void _connectionChanged() {
    if (_wasOffline == _model.offline) return;
    _wasOffline = _model.offline;
    _pagingNotice = null;
    _swipeStart = null;
    _fit();
  }

  Size? get _canvasSize {
    final box = _canvas.currentContext?.findRenderObject() as RenderBox?;
    return box != null && box.hasSize ? box.size : null;
  }

  void _zoom(double factor, Size frame) {
    final size = _canvasSize;
    if (size == null) return;
    final scale = (_scale * factor).clamp(1.0, _maximumZoom(size, frame));
    if (scale == 1) {
      _fit();
      return;
    }
    final center = size.center(Offset.zero);
    final scene = _transform.toScene(center);
    final x = (center.dx - scene.dx * scale).clamp(
      size.width * (1 - scale),
      0.0,
    );
    final y = (center.dy - scene.dy * scale).clamp(
      size.height * (1 - scale),
      0.0,
    );
    _transform.value = Matrix4.diagonal3Values(scale, scale, scale)
      ..setTranslationRaw(x, y, 0);
  }

  void _startSwipe(ScaleStartDetails details, bool atFit) {
    _swipeDistance = Offset.zero;
    _swipeStart = atFit && details.pointerCount == 1
        ? details.focalPoint
        : null;
  }

  void _trackSwipe(ScaleUpdateDetails details, bool atFit) {
    if (!atFit || details.pointerCount != 1) {
      _swipeStart = null;
    }
    if (_swipeStart case final start?) {
      _swipeDistance = details.focalPoint - start;
    }
  }

  void _finishSwipe(bool atFit) {
    final startedAtFit = _swipeStart != null;
    _swipeStart = null;
    final dx = _swipeDistance.dx;
    if (!_multiTouch &&
        startedAtFit &&
        atFit &&
        dx.abs() >= 64 &&
        dx.abs() > _swipeDistance.dy.abs() * 1.5) {
      unawaited(_navigate(dx < 0 ? 1 : -1));
    }
  }

  @override
  void dispose() {
    unawaited(setInspectionImmersive(false));
    _model.removeListener(_connectionChanged);
    _transform.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) => ListenableBuilder(
    listenable: _model,
    builder: (context, _) {
      final photo = _inScope ? _model.displayPhoto(_id) : null;
      final previous = photo != null && _canNavigate(-1);
      final next = photo != null && _canNavigate(1);
      final message = _model.offline ? null : _pagingNotice ?? _model.message;
      if (_model.offlineLocked || photo == null) {
        return InspectionCanvas(
          title: 'Photograph',
          closeLabel: 'Close fullscreen',
          photo: SafeArea(
            child: _model.offlineLocked
                ? OfflineUnlock(model: _model)
                : Center(
                    child: Padding(
                      padding: const EdgeInsets.all(16),
                      child: StatusText(
                        !_model.active || _model.busy || _moving
                            ? 'Checking photograph access…'
                            : _model.message ?? 'Photograph unavailable.',
                      ),
                    ),
                  ),
          ),
        );
      }
      return ValueListenableBuilder(
        valueListenable: _transform,
        builder: (context, _, _) {
          final size = _canvasSize;
          return PhotoPreview(
            model: _model,
            capture: photo,
            detail: true,
            zoomedViewport: _atFit || size == null
                ? null
                : size * (MediaQuery.devicePixelRatioOf(context) * _scale),
            builder: (preview, frameSize) {
              final hasFrame = frameSize != null;
              final maximumZoom = _maximumZoom(size, frameSize);
              return InspectionCanvas(
                title: captureName(photo),
                closeLabel: 'Close fullscreen',
                photo: Stack(
                  fit: StackFit.expand,
                  children: [
                    if (!hasFrame) preview,
                    Listener(
                      onPointerDown: (event) {
                        if (_pointers.isEmpty) _multiTouch = false;
                        _pointers.add(event.pointer);
                        if (_pointers.length > 1) _multiTouch = true;
                      },
                      onPointerUp: (event) => _pointers.remove(event.pointer),
                      onPointerCancel: (event) =>
                          _pointers.remove(event.pointer),
                      child: InteractiveViewer(
                        key: ValueKey(_id),
                        maxScale: maximumZoom,
                        panEnabled: hasFrame,
                        scaleEnabled: hasFrame,
                        transformationController: _transform,
                        onInteractionStart: (details) =>
                            _startSwipe(details, !hasFrame || _atFit),
                        onInteractionUpdate: (details) =>
                            _trackSwipe(details, !hasFrame || _atFit),
                        onInteractionEnd: (_) =>
                            _finishSwipe(!hasFrame || _atFit),
                        child: SizedBox.expand(
                          key: _canvas,
                          child: hasFrame ? preview : null,
                        ),
                      ),
                    ),
                  ],
                ),
                status:
                    _model.offline ||
                        _model.photoChecksIncomplete ||
                        message != null
                    ? Padding(
                        padding: const EdgeInsets.symmetric(
                          horizontal: 12,
                          vertical: 4,
                        ),
                        child: Column(
                          mainAxisSize: MainAxisSize.min,
                          children: [
                            OfflineStatus(model: _model),
                            if (message != null) StatusText(message),
                          ],
                        ),
                      )
                    : null,
                controls: _toolbar(
                  previous,
                  next,
                  frameSize,
                  maximumZoom,
                  _model.detail?['id'] == _id ? previewSourceId(photo) : null,
                ),
              );
            },
          );
        },
      );
    },
  );

  void _inspectFocus(Size frame, String source) {
    final size = _canvasSize;
    final photo = _model.detail;
    if (size == null ||
        _model.offline ||
        !_inScope ||
        photo == null ||
        photo['id'] != _id ||
        previewSourceId(photo) != source ||
        previewWithdrawn(photo)) {
      return;
    }
    final center = focusPosition(
      size,
      frame,
      _transform.toScene(size.center(Offset.zero)),
    );
    final viewer = FocusInspection(
      model: _model,
      id: _id,
      source: source,
      initialCenter: center,
      initialFrameSize: frame,
    );
    Navigator.push<void>(
      context,
      MaterialPageRoute(allowSnapshotting: false, builder: (_) => viewer),
    );
  }

  Widget _toolbar(
    bool previous,
    bool next,
    Size? frameSize,
    double maximumZoom,
    String? source,
  ) => Padding(
    padding: const EdgeInsets.all(8),
    child: SizedBox(
      width: 328,
      child: Wrap(
        alignment: WrapAlignment.spaceEvenly,
        children: [
          _control(
            'Previous photograph',
            const Icon(Icons.chevron_left),
            previous ? () => _navigate(-1) : null,
          ),
          _control(
            'Zoom out',
            const Icon(Icons.zoom_out),
            frameSize != null && !_atFit
                ? () => _zoom(1 / math.sqrt2, frameSize)
                : null,
          ),
          _control(
            'Fit photograph',
            const Icon(Icons.fit_screen),
            frameSize != null && !_atFit ? _fit : null,
          ),
          _control(
            'Zoom in',
            const Icon(Icons.zoom_in),
            frameSize != null && _scale < maximumZoom
                ? () => _zoom(math.sqrt2, frameSize)
                : null,
          ),
          if (!_model.offline)
            _control(
              'Inspect focus',
              const Icon(Icons.center_focus_strong),
              frameSize != null && !_moving && source != null
                  ? () => _inspectFocus(frameSize, source)
                  : null,
            ),
          _control(
            'Next photograph',
            const Icon(Icons.chevron_right),
            next ? () => _navigate(1) : null,
          ),
        ],
      ),
    ),
  );

  Widget _control(String tooltip, Widget icon, VoidCallback? onPressed) =>
      IconButton(
        tooltip: tooltip,
        color: Colors.white,
        constraints: const BoxConstraints(minWidth: 48, minHeight: 48),
        onPressed: onPressed,
        icon: icon,
      );
}
