import 'package:flutter/widgets.dart';
import 'package:shutterspool_mobile/main.dart';

import 'synthetic_workspace.dart';

// Emulator-only entry point: use the real detail, MediaExport and Android picker.
// The transport owns no sockets. Repeated downloads serve identical JPEG bytes.
void main() {
  final workspace = SyntheticWorkspace(curator: false)..allowExport = true;
  runApp(MainApp(auth: FixtureSession(), apiFactory: workspace.connect));
}
