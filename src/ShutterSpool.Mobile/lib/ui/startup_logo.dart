import 'dart:math' as math;

import 'package:material_ui/material_ui.dart';

class StartupLogo extends StatefulWidget {
  const StartupLogo({super.key});

  @override
  State<StartupLogo> createState() => _StartupLogoState();
}

class _StartupLogoState extends State<StartupLogo>
    with SingleTickerProviderStateMixin {
  static const _clickPeriod = Duration(milliseconds: 1200);
  static const _clicksPerRibbonTurn = 12;
  late final _turn = AnimationController(
    vsync: this,
    duration: _clickPeriod * _clicksPerRibbonTurn,
  );

  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    if (MediaQuery.disableAnimationsOf(context)) {
      _turn.reset();
    } else if (!_turn.isAnimating) {
      _turn.repeat();
    }
  }

  @override
  void dispose() {
    _turn.dispose();
    super.dispose();
  }

  static double _smoothStep(double t) {
    final x = t.clamp(0.0, 1.0);
    return x * x * (3 - 2 * x);
  }

  @override
  Widget build(BuildContext context) {
    return Semantics(
      label: 'Restoring sign-in…',
      child: SizedBox.square(
        dimension: 72,
        child: AnimatedBuilder(
          animation: _turn,
          builder: (context, child) {
            final clicks = _turn.value * _clicksPerRibbonTurn;
            final phase = clicks % 1;
            final windUp = -5 * _smoothStep(phase / .16);
            final advance = 68 * _smoothStep((phase - .16) / .43);
            final settle = -3 * _smoothStep((phase - .59) / .19);
            final shutterDegrees =
                60 * clicks.floor() + windUp + advance + settle;
            return Stack(
              fit: StackFit.expand,
              children: [
                Transform.rotate(
                  angle: _turn.value * 2 * math.pi,
                  child: const Image(
                    image: AssetImage('assets/startup-ribbons.png'),
                    excludeFromSemantics: true,
                  ),
                ),
                Transform.rotate(
                  angle: shutterDegrees * math.pi / 180,
                  child: const Image(
                    image: AssetImage('assets/startup-shutter.png'),
                    excludeFromSemantics: true,
                  ),
                ),
              ],
            );
          },
        ),
      ),
    );
  }
}
