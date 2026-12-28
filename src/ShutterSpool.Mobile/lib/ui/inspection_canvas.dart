import 'dart:async';
import 'dart:math' as math;

import 'package:flutter/foundation.dart';
import 'package:flutter/services.dart';
import 'package:material_ui/material_ui.dart';

Future<void> setInspectionImmersive(bool enabled) async {
  if (defaultTargetPlatform != TargetPlatform.android) return;
  try {
    await const MethodChannel('com.shutterspool.mobile/inspection')
        .invokeMethod<void>('immersive', enabled);
  } on MissingPluginException {
    // Widget tests can exercise the canvas without an Android window.
  }
}

class InspectionCanvas extends StatefulWidget {
  const InspectionCanvas({
    super.key,
    required this.title,
    required this.closeLabel,
    required this.photo,
    this.controls,
    this.status,
  });

  final String title;
  final String closeLabel;
  final Widget photo;
  final Widget? controls;
  final Widget? status;

  @override
  State<InspectionCanvas> createState() => _InspectionCanvasState();
}

class _InspectionCanvasState extends State<InspectionCanvas> {
  bool _visible = true;
  bool _controlsFocused = false;
  bool _accessibleNavigation = false;
  final _activePointers = <int>{};
  Timer? _timer;

  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    _accessibleNavigation = MediaQuery.accessibleNavigationOf(context);
    _armTimer();
  }

  void _armTimer() {
    _timer?.cancel();
    if (!_visible ||
        _controlsFocused ||
        _accessibleNavigation ||
        _activePointers.isNotEmpty) {
      return;
    }
    _timer = Timer(const Duration(seconds: 3), () {
      if (mounted) setState(() => _visible = false);
    });
  }

  void _toggle() {
    setState(() => _visible = !_visible);
    _armTimer();
  }

  void _releasePointer(PointerEvent event) {
    _activePointers.remove(event.pointer);
    if (_activePointers.isEmpty) _armTimer();
  }

  @override
  void dispose() {
    _timer?.cancel();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final padding = MediaQuery.viewPaddingOf(context);
    final gestures = MediaQuery.systemGestureInsetsOf(context);
    final insets = EdgeInsets.fromLTRB(
      math.max(padding.left, gestures.left),
      padding.top,
      math.max(padding.right, gestures.right),
      math.max(padding.bottom, gestures.bottom),
    );
    return AnnotatedRegion<SystemUiOverlayStyle>(
      value: SystemUiOverlayStyle.light,
      child: Scaffold(
        backgroundColor: Colors.black,
        body: Listener(
          onPointerDown: (event) {
            _activePointers.add(event.pointer);
            _timer?.cancel();
          },
          onPointerUp: _releasePointer,
          onPointerCancel: _releasePointer,
          child: Stack(
            fit: StackFit.expand,
            children: [
              Semantics(
                label: _visible
                    ? 'Hide viewer controls'
                    : 'Show viewer controls',
                onTap: _toggle,
                child: GestureDetector(
                  behavior: HitTestBehavior.opaque,
                  excludeFromSemantics: true,
                  onTap: _toggle,
                  child: widget.photo,
                ),
              ),
              if (_visible || widget.status != null)
                Padding(
                  padding: insets,
                  child: Focus(
                    canRequestFocus: false,
                    onFocusChange: (focused) {
                      _controlsFocused = focused;
                      _armTimer();
                    },
                    child: Stack(
                      children: [
                        if (_visible)
                          Align(
                            alignment: Alignment.topCenter,
                            child: Material(
                              color: Colors.black87,
                              child: Row(
                                children: [
                                  IconButton(
                                    tooltip: widget.closeLabel,
                                    onPressed: () => Navigator.pop(context),
                                    icon: const Icon(
                                      Icons.arrow_back,
                                      color: Colors.white,
                                    ),
                                  ),
                                  Expanded(
                                    child: Text(
                                      widget.title,
                                      maxLines: 1,
                                      overflow: TextOverflow.ellipsis,
                                      style: const TextStyle(
                                        color: Colors.white,
                                      ),
                                    ),
                                  ),
                                ],
                              ),
                            ),
                          ),
                        Align(
                          alignment: Alignment.bottomCenter,
                          child: Column(
                            mainAxisSize: MainAxisSize.min,
                            children: [
                              if (widget.status case final status?)
                                Material(color: Colors.black87, child: status),
                              if (widget.controls case final controls?
                                  when _visible)
                                Material(
                                  color: Colors.black87,
                                  child: controls,
                                ),
                            ],
                          ),
                        ),
                      ],
                    ),
                  ),
                ),
            ],
          ),
        ),
      ),
    );
  }
}
