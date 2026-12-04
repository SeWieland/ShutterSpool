import 'dart:async';
import 'dart:math' as math;
import 'dart:ui' as ui;

import 'package:flutter/rendering.dart'
    show BoxParentData, PaintingContext, RenderPositionedBox;
import 'package:material_ui/material_ui.dart';

import '../data/api.dart';
import '../inbox/inbox_model.dart';
import 'photo_widgets.dart';

Offset focusPosition(Size canvas, Size photo, Offset scenePoint) {
  final fitted = applyBoxFit(BoxFit.contain, photo, canvas).destination;
  final rect = Alignment.center.inscribe(fitted, Offset.zero & canvas);
  return Offset(
    ((scenePoint.dx - rect.left) / rect.width).clamp(0, 1),
    ((scenePoint.dy - rect.top) / rect.height).clamp(0, 1),
  );
}

// Center can land between physical pixels on an odd-sized canvas.
class _PixelCenter extends SingleChildRenderObjectWidget {
  const _PixelCenter({required this.devicePixelRatio, required super.child});
  final double devicePixelRatio;

  @override
  _RenderPixelCenter createRenderObject(BuildContext context) =>
      _RenderPixelCenter(devicePixelRatio);

  @override
  void updateRenderObject(
    BuildContext context,
    _RenderPixelCenter renderObject,
  ) {
    if (renderObject.dpr != devicePixelRatio) {
      renderObject.dpr = devicePixelRatio;
      renderObject.markNeedsPaint();
    }
  }
}

class _RenderPixelCenter extends RenderPositionedBox {
  _RenderPixelCenter(this.dpr);
  double dpr;

  @override
  void paint(PaintingContext context, Offset offset) {
    final photo = child!;
    final center = Alignment.center.alongOffset(
      Offset(size.width - photo.size.width, size.height - photo.size.height),
    );
    final global = localToGlobal(center);
    final snapped = Offset(
      (global.dx * dpr).round() / dpr,
      (global.dy * dpr).round() / dpr,
    );
    (photo.parentData! as BoxParentData).offset = center + (snapped - global);
    super.paint(context, offset);
  }
}

class FocusInspection extends StatefulWidget {
  FocusInspection({
    super.key,
    required this.model,
    required this.id,
    required this.source,
    required this.initialCenter,
  }) : workspace = model.workspaceId,
       filter = model.filter;

  final InboxModel model;
  final String id;
  final Offset initialCenter;
  final String? workspace;
  final String filter;
  final String source;

  @override
  State<FocusInspection> createState() => _FocusInspectionState();
}

class _FocusInspectionState extends State<FocusInspection> {
  InboxModel get _model => widget.model;
  late int _epoch = _model.previewEpoch;
  bool _reloadAfterWake = false;
  late Offset _center = widget.initialCenter;
  Completer<void>? _request;
  FocusRegion? _region;
  ui.Image? _image;
  String? _status = 'Loading focus detail…';
  bool _canRetry = false;

  bool get _inScope {
    final photo = _model.detail;
    return _model.active &&
        !_model.offline &&
        _model.access != null &&
        _model.workspaceId == widget.workspace &&
        _model.filter == widget.filter &&
        _model.openId == widget.id &&
        photo != null &&
        photo['id'] == widget.id &&
        previewSourceId(photo) == widget.source &&
        !previewWithdrawn(photo);
  }

  @override
  void initState() {
    super.initState();
    _model.addListener(_scopeChanged);
    if (_inScope) {
      unawaited(_load());
    } else {
      _status = 'Focus detail unavailable.';
    }
  }

  void _scopeChanged() {
    if (_model.offline) {
      WidgetsBinding.instance.addPostFrameCallback((_) {
        if (mounted && ModalRoute.isCurrentOf(context) == true) {
          Navigator.of(context).pop();
        }
      });
    }
    if (!_inScope) {
      if (!_model.active) _reloadAfterWake = true;
      setState(() {
        _clear();
        _canRetry = true;
        _status = !_model.active || _model.busy
            ? 'Checking photograph access…'
            : 'Focus detail unavailable.';
      });
    } else if (_reloadAfterWake || _epoch != _model.previewEpoch) {
      _reloadAfterWake = false;
      _epoch = _model.previewEpoch;
      _clear();
      unawaited(_load());
    } else {
      setState(() {});
    }
  }

  void _clear() {
    _cancelRequest();
    _image?.dispose();
    _image = null;
    _region = null;
  }

  void _cancelRequest() {
    _request?.complete();
    _request = null;
  }

  Future<void> _load() async {
    if (!_inScope) return;
    setState(() {
      _cancelRequest();
      _canRetry = false;
      _status = _image == null
          ? 'Loading focus detail…'
          : 'Loading next focus area…';
    });
    final request = _request = Completer<void>();
    bool current() => mounted && !request.isCompleted && _inScope;
    try {
      final region = await _model.focusRegion(
        widget.id,
        sourceAssetId: widget.source,
        x: (_center.dx * 10000).round(),
        y: (_center.dy * 10000).round(),
        abortTrigger: request.future,
      );
      if (!current()) return;
      // Private crops stay outside Flutter's shared image cache.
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
          _status = null;
        });
      } finally {
        codec.dispose();
      }
    } catch (error) {
      if (current()) {
        setState(() {
          _canRetry = true;
          _status = switch (error) {
            _ when _image != null => 'Could not load the new focus area.',
            ApiFailure(status: 0 || 429 || >= 500) =>
              'Focus detail could not be loaded.',
            _ => 'Focus detail unavailable.',
          };
        });
      }
    } finally {
      if (!request.isCompleted) request.complete();
      if (identical(_request, request)) _request = null;
    }
  }

  @override
  void dispose() {
    _model.removeListener(_scopeChanged);
    _clear();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) => Scaffold(
    backgroundColor: Colors.black,
    appBar: AppBar(
      backgroundColor: Colors.black,
      foregroundColor: Colors.white,
      leading: IconButton(
        tooltip: 'Close focus view',
        icon: const Icon(Icons.arrow_back),
        onPressed: () => Navigator.pop(context),
      ),
      title: const Text('1:1 focus'),
    ),
    body: SafeArea(
      top: false,
      child: _image == null || !_inScope
          ? Center(
              child: Column(
                mainAxisSize: MainAxisSize.min,
                children: [
                  StatusText(_status ?? 'Focus detail unavailable.'),
                  if (_inScope && _canRetry)
                    TextButton(
                      onPressed: _load,
                      child: const Text('Retry focus detail'),
                    ),
                ],
              ),
            )
          : LayoutBuilder(builder: _view),
    ),
  );

  Widget _view(BuildContext context, BoxConstraints bounds) {
    final region = _region!;
    final dpr = MediaQuery.devicePixelRatioOf(context);
    // Keep the square within both the phone's canvas and the source crop.
    final span = math.min(
      region.side.toDouble(),
      math.max(
        1.0,
        (math.min(bounds.maxWidth, bounds.maxHeight - 64) * dpr)
            .floorToDouble(),
      ),
    );
    final half = span / 2;
    Offset clampCenter(Offset point) => Offset(
      point.dx.clamp(half, region.sourceWidth - half),
      point.dy.clamp(half, region.sourceHeight - half),
    );
    Offset currentCenter() => clampCenter(
      Offset(_center.dx * region.sourceWidth, _center.dy * region.sourceHeight),
    );
    final center = currentCenter();
    bool covered(Offset p) =>
        p.dx - half >= region.left &&
        p.dx + half <= region.left + region.side &&
        p.dy - half >= region.top &&
        p.dy + half <= region.top + region.side;
    void move(Offset offset) {
      final point = clampCenter(currentCenter() + offset);
      setState(() {
        _canRetry = false;
        _status = covered(point) ? null : 'Release to load this area.';
        _center = Offset(
          point.dx / region.sourceWidth,
          point.dy / region.sourceHeight,
        );
      });
    }

    void settle() {
      final point = currentCenter();
      if (!covered(point)) {
        unawaited(_load());
      } else {
        _cancelRequest();
        setState(() => _status = null);
      }
    }

    Widget arrow(String name, IconData icon, Offset direction) {
      final delta = direction * (span * .75);
      return IconButton(
        tooltip: 'Move focus $name',
        constraints: const BoxConstraints(minWidth: 48, minHeight: 48),
        onPressed: clampCenter(center + delta) == center
            ? null
            : () {
                move(delta);
                settle();
              },
        icon: Icon(icon),
      );
    }

    double origin(double offset) =>
        offset.clamp(span - region.side, 0).round() / dpr;

    return Column(
      children: [
        Expanded(
          child: Stack(
            fit: StackFit.expand,
            children: [
              _PixelCenter(
                devicePixelRatio: dpr,
                child: GestureDetector(
                  onPanStart: (_) => _cancelRequest(),
                  onPanUpdate: (event) => move(-event.delta * dpr),
                  onPanEnd: (_) => settle(),
                  onPanCancel: settle,
                  behavior: HitTestBehavior.opaque,
                  child: Semantics(
                    image: true,
                    label: _status == null
                        ? 'Photograph at 1:1'
                        : 'Previous focus area at 1:1',
                    child: SizedBox.square(
                      dimension: span / dpr,
                      child: Stack(
                        children: [
                          Positioned(
                            left: origin(region.left - center.dx + half),
                            top: origin(region.top - center.dy + half),
                            width: region.side / dpr,
                            height: region.side / dpr,
                            child: RawImage(
                              image: _image,
                              fit: BoxFit.fill,
                              filterQuality: FilterQuality.none,
                            ),
                          ),
                        ],
                      ),
                    ),
                  ),
                ),
              ),
              if (_status case final status?)
                Align(
                  alignment: Alignment.bottomCenter,
                  child: ColoredBox(
                    color: Colors.black87,
                    child: Padding(
                      padding: const EdgeInsets.symmetric(horizontal: 8),
                      child: Wrap(
                        alignment: WrapAlignment.center,
                        crossAxisAlignment: WrapCrossAlignment.center,
                        children: [
                          StatusText(status),
                          if (_canRetry)
                            TextButton(
                              onPressed: _load,
                              child: const Text('Retry focus detail'),
                            ),
                        ],
                      ),
                    ),
                  ),
                ),
            ],
          ),
        ),
        Padding(
          padding: const EdgeInsets.all(8),
          child: Row(
            mainAxisAlignment: MainAxisAlignment.center,
            children: [
              arrow('left', Icons.arrow_back, const Offset(-1, 0)),
              arrow('up', Icons.arrow_upward, const Offset(0, -1)),
              arrow('down', Icons.arrow_downward, const Offset(0, 1)),
              arrow('right', Icons.arrow_forward, const Offset(1, 0)),
            ],
          ),
        ),
      ],
    );
  }
}
