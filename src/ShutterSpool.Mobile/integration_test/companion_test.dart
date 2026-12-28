import 'package:flutter_test/flutter_test.dart';
import 'package:integration_test/integration_test.dart';
import 'package:material_ui/material_ui.dart';
import 'package:shutterspool_mobile/main.dart';

import 'synthetic_workspace.dart';

Finder photoTile(String name) => find.byWidgetPredicate(
  (widget) => widget is Semantics && widget.properties.label == name,
  description: 'Gallery tile named $name',
);

Future<void> tap(WidgetTester tester, Finder finder) async {
  await tester.ensureVisible(finder);
  await tester.pumpAndSettle();
  await tester.tap(finder);
  await tester.pump(const Duration(milliseconds: 350));
  await tester.pumpAndSettle();
}

Future<void> pullToRefresh(WidgetTester tester) async {
  await tester.drag(find.byType(ListView), const Offset(0, 420));
  await tester.pumpAndSettle();
}

Future<void> waitForFrame(WidgetTester tester, bool Function() ready) async {
  for (var attempt = 0; attempt < 100 && !ready(); attempt++) {
    await tester.pump(const Duration(milliseconds: 50));
  }
  expect(ready(), isTrue);
}

void main() {
  final binding = IntegrationTestWidgetsFlutterBinding.ensureInitialized();

  testWidgets(
    'Viewer sees authorized photos, export choices and policy changes',
    (tester) async {
      final workspace = SyntheticWorkspace(curator: false, pairedPhoto: true);
      await tester.pumpWidget(
        MainApp(auth: FixtureSession(), apiFactory: workspace.connect),
      );
      await tester.pumpAndSettle();

      expect(find.widgetWithText(AppBar, 'Synthetic studio'), findsOneWidget);
      expect(find.text('Select'), findsNothing);
      expect(find.text('Preview pending'), findsOneWidget);
      await binding.convertFlutterSurfaceToImage();
      await tester.pump();
      await binding.takeScreenshot('synthetic-viewer-gallery');

      await tap(tester, photoTile(pairedCaptureName));
      expect(find.text('Download JPEG'), findsNothing);
      expect(find.text('Share JPEG'), findsNothing);
      expect(find.text('JPEG'), findsOneWidget);
      expect(find.text('RAW'), findsOneWidget);
      expect(find.text(pairedRawName), findsOneWidget);
      await binding.takeScreenshot('synthetic-paired-detail');
      await tap(tester, find.byTooltip('Open fullscreen'));
      final canvas = find.byType(InteractiveViewer);
      expect(canvas, findsOneWidget);
      await binding.takeScreenshot('synthetic-viewer-fullscreen');
      final center = tester.getCenter(canvas);
      final left = await tester.startGesture(center - const Offset(30, 0));
      final right = await tester.startGesture(center + const Offset(30, 0));
      await left.moveBy(const Offset(-45, 0));
      await right.moveBy(const Offset(45, 0));
      await left.up();
      await right.up();
      await tester.pumpAndSettle();
      expect(
        tester
            .widget<InteractiveViewer>(canvas)
            .transformationController!
            .value
            .getMaxScaleOnAxis(),
        greaterThan(1),
      );
      expect(workspace.focusCenters, isEmpty);
      final zoom = find.byTooltip('Zoom in');
      for (var step = 0; step < 3 && workspace.largePreviews == 0; step++) {
        await tap(tester, zoom);
      }
      final displayed = find.descendant(
        of: canvas,
        matching: find.byType(RawImage),
      );
      await waitForFrame(
        tester,
        () =>
            displayed.evaluate().isNotEmpty &&
            tester.widget<RawImage>(displayed).image?.width == 4096,
      );
      expect(workspace.largePreviews, 1);
      await tap(tester, find.byTooltip('Inspect focus'));
      final focus = find.byKey(const ValueKey('focus-crop'));
      await waitForFrame(tester, () => focus.evaluate().isNotEmpty);
      expect(workspace.focusCenters, hasLength(1));
      await binding.takeScreenshot('synthetic-focus-200-percent');
      await tap(tester, find.byTooltip('Move focus right'));
      await waitForFrame(
        tester,
        () => workspace.focusCenters.length == 2 && focus.evaluate().isNotEmpty,
      );
      expect(
        workspace.focusCenters.last.$1,
        greaterThan(workspace.focusCenters.first.$1),
      );
      expect(workspace.downloads, isEmpty);
      await tap(tester, find.byTooltip('Close focus view'));
      await tester.drag(canvas, const Offset(-240, 0));
      await tester.pumpAndSettle();
      await tap(tester, find.byTooltip('Fit photograph'));
      await tester.drag(canvas, const Offset(-240, 0));
      await tester.pumpAndSettle();
      final pending = find.text('Preview pending');
      final pendingPosition = tester.getCenter(pending);
      await tester.drag(canvas, const Offset(0, 200));
      await tester.pumpAndSettle();
      expect(tester.getCenter(pending), pendingPosition);
      expect(tester.getRect(canvas).contains(pendingPosition), isTrue);
      await tap(tester, find.byTooltip('Close fullscreen'));
      expect(find.text('Calibration.raw'), findsWidgets);
      await tester.pageBack();
      await tester.pumpAndSettle();
      await tap(tester, photoTile(pairedCaptureName));
      workspace.allowExport = true;
      await pullToRefresh(tester);
      await tap(tester, find.text('Download JPEG'));
      expect(find.text('HQ JPEG'), findsOneWidget);
      expect(
        find.text('Includes any embedded camera or location metadata.'),
        findsOneWidget,
      );
      await binding.takeScreenshot('synthetic-jpeg-choices');
      await tap(tester, find.text('Cancel'));
      expect(workspace.downloads, isEmpty);

      await tester.pageBack();
      await tester.pumpAndSettle();
      await tap(tester, photoTile('Calibration.raw'));
      expect(
        find.text(
          'JPEG export unavailable. This photograph has no primary JPEG.',
        ),
        findsOneWidget,
      );
      await tester.pageBack();
      await tester.pumpAndSettle();
      await tap(tester, photoTile(pairedCaptureName));
      expect(find.text('Share JPEG'), findsOneWidget);

      workspace.allowExport = false;
      await pullToRefresh(tester);
      expect(find.text('Download JPEG'), findsNothing);
      expect(find.text('Share JPEG'), findsNothing);
      workspace.member = false;
      await pullToRefresh(tester);
      expect(find.text(pairedCaptureName), findsNothing);
      expect(find.text('Released'), findsNothing);
      await tester.pageBack();
      await tester.pumpAndSettle();
      expect(find.text('Workspace access is unavailable.'), findsOneWidget);
      expect(find.text('Calibration.raw'), findsNothing);
      expect(workspace.writes, isEmpty);
      expect(workspace.unexpected, isEmpty);
      await tester.pumpWidget(const SizedBox.shrink());
    },
  );

  testWidgets(
    'Curator reviews a partial batch, retries one edit and confirms release',
    (tester) async {
      final workspace = SyntheticWorkspace(curator: true);
      await tester.pumpWidget(
        MainApp(auth: FixtureSession(), apiFactory: workspace.connect),
      );
      await tester.pumpAndSettle();
      expect(find.widgetWithText(AppBar, 'Synthetic studio'), findsOneWidget);
      await tester.tap(photoTile('Checkerboard.jpg'));
      await tester.pump(const Duration(milliseconds: 80));
      await tester.tap(photoTile('Checkerboard.jpg'));
      await tester.pumpAndSettle();
      expect(workspace.favorites, contains(photoId));
      expect(find.byIcon(Icons.favorite), findsOneWidget);
      expect(find.byTooltip('Remove Favorite'), findsNothing);
      expect(find.text('Photograph'), findsNothing);
      await binding.convertFlutterSurfaceToImage();
      await tester.pump();
      await binding.takeScreenshot('synthetic-favorite-heart');
      await tap(tester, photoTile('Checkerboard.jpg'));
      expect(find.text('Automatic release pending'), findsOneWidget);
      workspace.failRefresh = true;
      await tap(tester, find.byTooltip('Remove Favorite'));
      expect(workspace.favorites, isEmpty);
      await tester.ensureVisible(find.text('Refresh Favorite'));
      await tester.pumpAndSettle();
      expect(find.textContaining('out of date'), findsOneWidget);
      await binding.takeScreenshot('synthetic-favorite-recovery');
      workspace.failRefresh = false;
      await tap(tester, find.text('Refresh Favorite'));
      await tester.drag(find.byType(ListView), const Offset(0, 700));
      await tester.pumpAndSettle();
      expect(find.byTooltip('Mark Favorite'), findsOneWidget);
      expect(find.text('Refresh Favorite'), findsNothing);
      await tester.pageBack();
      await tester.pumpAndSettle();

      await tap(tester, find.text('Select'));
      await tap(tester, photoTile('Checkerboard.jpg'));
      await tap(tester, photoTile('Calibration.raw'));
      await tap(tester, find.text('Curate selected (2)'));
      await tap(tester, find.byTooltip('Rate 4 stars'));
      expect(find.text('Picked · 4 stars'), findsOneWidget);
      await tester.pump();
      await binding.takeScreenshot('synthetic-bulk-rating');
      await tester.enterText(find.byType(TextField), 'calibration');
      await tester.testTextInput.receiveAction(TextInputAction.done);
      await tester.pumpAndSettle();
      final releaseButton = find.widgetWithText(FilledButton, 'Release now');
      expect(tester.widget<FilledButton>(releaseButton).onPressed, isNull);
      // Another curator committed this capture after our last read.
      workspace.state[photoId]!.addAll({
        'revision': 2,
        'rating': 2,
        'selection': 'Picked',
        'tags': ['other'],
      });
      await tap(tester, find.text('Save edits'));

      expect(workspace.writes.map((w) => (w.id, w.expectedRevision)), [
        (photoId, 1),
        (rawId, 1),
      ]);
      expect(find.text('Current: Picked · 2 stars · other'), findsOneWidget);
      expect(
        find.text('Pending: Picked · 4 stars · calibration'),
        findsOneWidget,
      );
      expect(workspace.state[rawId]!['tags'], ['calibration']);
      await tester.ensureVisible(find.text('Review current values'));
      await tester.pump();
      await binding.takeScreenshot('synthetic-curation-conflict');
      await tap(tester, find.text('Retry pending edits'));
      expect(workspace.writes.length, 3);
      expect(workspace.writes.last, (
        operation: 'curation',
        id: photoId,
        expectedRevision: 2,
      ));
      expect(workspace.state[photoId]!['tags'], ['calibration']);

      await tap(tester, find.text('Hold'));
      expect(
        workspace.state.values.every((item) => item['held'] == true),
        isTrue,
      );
      // Another curator wrote this photograph after the hold was acknowledged.
      final changed = workspace.state[photoId]!;
      changed['revision'] = (changed['revision'] as int) + 1;
      await tap(tester, find.text('Restore release policy'));
      final heldState = find.text('Current workflow: Held');
      expect(heldState, findsOneWidget);
      await tester.ensureVisible(find.text('Review current values'));
      await tester.pump();
      await binding.takeScreenshot('synthetic-workflow-conflict');
      await tap(tester, find.text('Retry restore'));
      expect(
        workspace.state.values.every((item) => item['held'] == false),
        isTrue,
      );
      await tap(tester, find.text('Release now'));
      expect(find.text('Release 2 photographs now?'), findsOneWidget);
      expect(
        workspace.writes.where((write) => write.operation == 'release'),
        isEmpty,
      );
      await tap(tester, find.text('Confirm release'));
      expect(
        workspace.writes
            .where((write) => write.operation == 'release')
            .map((write) => write.id),
        [photoId, rawId],
      );
      expect(
        workspace.state.values.every((item) => item['releasedAt'] != null),
        isTrue,
      );
      expect(workspace.unexpected, isEmpty);
      await tester.pumpWidget(const SizedBox.shrink());
    },
  );
}
