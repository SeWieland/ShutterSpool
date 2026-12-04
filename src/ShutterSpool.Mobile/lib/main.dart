import 'package:flutter/foundation.dart';
import 'package:flutter/services.dart';
import 'package:material_ui/material_ui.dart';

import 'auth/auth_session.dart';
import 'data/media_export.dart';
import 'data/offline_store.dart';
import 'ui/companion_home.dart';

void main() {
  WidgetsFlutterBinding.ensureInitialized();
  PaintingBinding.instance.imageCache
    ..maximumSize = 60
    ..maximumSizeBytes = 24 * 1024 * 1024;
  LicenseRegistry.addLicense(() async* {
    final license = await rootBundle.loadString('assets/Manrope-OFL.txt');
    yield LicenseEntryWithLineBreaks(const ['Manrope'], license);
  });
  runApp(const MainApp());
}

class MainApp extends StatefulWidget {
  const MainApp({super.key, this.auth, this.exporter, this.apiFactory});

  final AuthSession? auth;
  final MediaExport? exporter;
  final CompanionApiFactory? apiFactory;

  @override
  State<MainApp> createState() => _MainAppState();
}

class _MainAppState extends State<MainApp> {
  late final _auth =
      widget.auth ?? AuthSession(offlineStore: const OfflineStore());
  late final _exporter = widget.exporter ?? MediaExport();

  @override
  Widget build(BuildContext context) {
    final colors =
        ColorScheme.fromSeed(
          seedColor: const Color(0xff527dff),
          brightness: Brightness.dark,
        ).copyWith(
          primary: const Color(0xffafc2ff),
          onPrimary: const Color(0xff09132c),
          surface: const Color(0xff111315),
          onSurface: const Color(0xfff0f3f7),
          surfaceContainer: const Color(0xff1b1e22),
          surfaceContainerHigh: const Color(0xff252930),
          onSurfaceVariant: const Color(0xffb4beca),
        );
    return MaterialApp(
      title: 'ShutterSpool',
      debugShowCheckedModeBanner: false,
      theme: ThemeData(
        useMaterial3: true,
        colorScheme: colors,
        fontFamily: 'Manrope',
        materialTapTargetSize: MaterialTapTargetSize.padded,
        filledButtonTheme: FilledButtonThemeData(
          style: FilledButton.styleFrom(minimumSize: const Size(48, 48)),
        ),
        outlinedButtonTheme: OutlinedButtonThemeData(
          style: OutlinedButton.styleFrom(minimumSize: const Size(48, 48)),
        ),
        textButtonTheme: TextButtonThemeData(
          style: TextButton.styleFrom(minimumSize: const Size(48, 48)),
        ),
      ),
      home: CompanionHome(
        auth: _auth,
        exporter: _exporter,
        apiFactory: widget.apiFactory,
      ),
    );
  }
}
