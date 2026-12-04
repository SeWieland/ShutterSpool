import 'package:material_ui/material_ui.dart';

import '../inbox/inbox_model.dart';
import 'photo_widgets.dart';

class OfflineStatus extends StatelessWidget {
  const OfflineStatus({super.key, required this.model});

  final InboxModel model;

  @override
  Widget build(BuildContext context) {
    final visibleOffline = model.offline && !model.offlineLocked;
    if (!visibleOffline && !model.photoChecksIncomplete) {
      return const SizedBox.shrink();
    }
    final localizations = MaterialLocalizations.of(context);
    final checked = model.lastWorkspaceCheck?.toLocal();
    final checkedAt = checked == null
        ? null
        : '${localizations.formatShortDate(checked)}, '
              '${localizations.formatTimeOfDay(TimeOfDay.fromDateTime(checked), alwaysUse24HourFormat: MediaQuery.alwaysUse24HourFormatOf(context))}';
    return Padding(
      padding: const EdgeInsets.symmetric(vertical: 8),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          if (visibleOffline)
            const StatusText('Offline · Photos on this device'),
          if (visibleOffline && checkedAt != null)
            StatusText('Last successful workspace access check: $checkedAt'),
          if (model.photoChecksIncomplete && !model.offlineLocked)
            StatusText(
              visibleOffline
                  ? 'Offline photo checks will resume when connected.'
                  : 'Checking offline photo access…',
            ),
        ],
      ),
    );
  }
}

class OfflineUnlock extends StatelessWidget {
  const OfflineUnlock({super.key, required this.model});

  final InboxModel model;

  @override
  Widget build(BuildContext context) {
    final storageUnavailable = model.offlineStorageUnavailable;
    final unlock = model.needsDeviceUnlock;
    if (!storageUnavailable && !unlock) {
      return Center(
        child: Padding(
          padding: const EdgeInsets.all(24),
          child: StatusText(
            model.offline
                ? 'Checking offline photo access…'
                : 'Checking workspace access…',
          ),
        ),
      );
    }

    return Center(
      child: SingleChildScrollView(
        padding: const EdgeInsets.all(24),
        child: Column(
          mainAxisSize: MainAxisSize.min,
          children: [
            Icon(
              storageUnavailable ? Icons.photo_outlined : Icons.lock_outline,
              size: 32,
            ),
            const SizedBox(height: 12),
            Text(
              storageUnavailable
                  ? 'Offline photos could not be opened'
                  : 'Offline photos are locked',
              textAlign: TextAlign.center,
              style: Theme.of(context).textTheme.titleLarge,
            ),
            const SizedBox(height: 8),
            Semantics(
              liveRegion: true,
              child: Text(
                storageUnavailable
                    ? 'Try again or reconnect to view photos.'
                    : 'Device unlock did not complete. Try again, set up a '
                          'screen lock in Android settings, or reconnect to '
                          'view photos.',
                textAlign: TextAlign.center,
              ),
            ),
            const SizedBox(height: 12),
            FilledButton(
              onPressed: storageUnavailable
                  ? model.retryOfflineStorage
                  : model.unlockOffline,
              child: Text(
                storageUnavailable
                    ? 'Retry offline photos'
                    : 'Unlock offline photos',
              ),
            ),
          ],
        ),
      ),
    );
  }
}

class OfflineStorageSettings extends StatefulWidget {
  const OfflineStorageSettings({super.key, required this.model});

  final InboxModel model;

  static Future<void> show(BuildContext context, InboxModel model) =>
      Navigator.of(context).push<void>(
        MaterialPageRoute(
          allowSnapshotting: false,
          builder: (_) => OfflineStorageSettings(model: model),
        ),
      );

  @override
  State<OfflineStorageSettings> createState() => _OfflineStorageSettingsState();
}

class _OfflineStorageSettingsState extends State<OfflineStorageSettings> {
  bool _saving = false;
  String? _message;

  Future<void> _save(Future<void> Function() change, {String? success}) async {
    if (_saving) return;
    setState(() {
      _saving = true;
      _message = null;
    });
    try {
      await change();
      _message = success;
    } catch (_) {
      _message = 'Could not change offline photo storage. Try again.';
    } finally {
      if (mounted) setState(() => _saving = false);
    }
  }

  Future<void> _clear() async {
    final confirmed = await showDialog<bool>(
      context: context,
      builder: (context) => AlertDialog(
        title: const Text('Clear offline photos?'),
        content: const Text(
          'This removes offline copies for every account on this device. '
          'You will stay signed in.',
        ),
        actions: [
          TextButton(
            onPressed: () => Navigator.pop(context, false),
            child: const Text('Cancel'),
          ),
          FilledButton(
            onPressed: () => Navigator.pop(context, true),
            child: const Text('Clear offline photos'),
          ),
        ],
      ),
    );
    if (!mounted || confirmed != true) return;
    await _save(
      widget.model.clearOfflinePhotos,
      success: 'Offline photos cleared.',
    );
  }

  @override
  Widget build(BuildContext context) => Scaffold(
    appBar: AppBar(title: const Text('Offline photo storage')),
    body: SafeArea(
      top: false,
      child: ListenableBuilder(
        listenable: widget.model,
        builder: (context, _) => ListView(
          padding: const EdgeInsets.all(16),
          children: [
            Text(
              'Storage limit',
              style: Theme.of(context).textTheme.titleLarge,
            ),
            const SizedBox(height: 8),
            const Text(
              'This limit covers all accounts on this device. When space runs '
              'out, the photos you viewed least recently are removed first.',
            ),
            const SizedBox(height: 8),
            RadioGroup<int>(
              groupValue: widget.model.offlineLimitMiB,
              onChanged: (limit) {
                if (limit != null && limit != widget.model.offlineLimitMiB) {
                  _save(() => widget.model.setOfflineLimitMiB(limit));
                }
              },
              child: Column(
                children: [
                  for (final (limit, label) in [
                    (100, '100 MiB'),
                    (250, '250 MiB (default)'),
                    (1024, '1 GiB'),
                  ])
                    RadioListTile<int>(
                      contentPadding: EdgeInsets.zero,
                      title: Text(label),
                      value: limit,
                      enabled: !_saving,
                    ),
                ],
              ),
            ),
            const Divider(),
            Align(
              alignment: AlignmentDirectional.centerStart,
              child: TextButton.icon(
                onPressed: _saving ? null : _clear,
                icon: const Icon(Icons.delete_outline),
                label: const Text('Clear offline photos'),
              ),
            ),
            if (_message case final message?) StatusText(message),
          ],
        ),
      ),
    ),
  );
}
