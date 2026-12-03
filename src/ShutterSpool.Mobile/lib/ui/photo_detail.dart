import 'package:material_ui/material_ui.dart';

import '../inbox/inbox_model.dart';
import 'curation_controls.dart';
import 'photo_widgets.dart';

typedef PhotoExport = Future<String> Function(
  String capture,
  String choice,
  bool share,
);

class PhotoDetail extends StatefulWidget {
  const PhotoDetail({
    super.key,
    required this.model,
    required this.id,
    required this.initialRead,
    required this.export,
  });

  final InboxModel model;
  final String id;
  final Future<void> initialRead;
  final PhotoExport export;

  @override
  State<PhotoDetail> createState() => _PhotoDetailState();
}

class _PhotoDetailState extends State<PhotoDetail> {
  late final _workspace = widget.model.workspaceId;
  bool _exporting = false;
  String? _exportMessage;

  Json? get _authorizedPhoto {
    final model = widget.model;
    final detail = model.detail;
    return model.active &&
            model.access != null &&
            model.workspaceId == _workspace &&
            detail?['id'] == widget.id
        ? detail
        : null;
  }

  bool _hasPrimaryJpeg(Json photo) =>
      photo['previewAssetId'] is String ||
      (photo['assets'] as List? ?? const []).any(
        (asset) =>
            asset is Map &&
            asset['isPrimary'] == true &&
            asset['variant'] == 'JPEG',
      );

  bool get _eligible {
    final photo = _authorizedPhoto;
    return widget.model.canExport && photo != null && _hasPrimaryJpeg(photo);
  }

  Future<void> _export(bool share) async {
    if (_exporting || !_eligible) return;
    final choice = await showModalBottomSheet<String>(
      context: context,
      useSafeArea: true,
      showDragHandle: true,
      isScrollControlled: true,
      builder: (context) => ListenableBuilder(
        listenable: widget.model,
        builder: (context, _) {
          return SafeArea(
            child: SingleChildScrollView(
              child: Padding(
                padding: const EdgeInsets.fromLTRB(20, 0, 20, 12),
                child: Column(
                  mainAxisSize: MainAxisSize.min,
                  crossAxisAlignment: CrossAxisAlignment.stretch,
                  children: [
                    Text(
                      share ? 'Share JPEG' : 'Download JPEG',
                      style: Theme.of(context).textTheme.titleLarge,
                    ),
                    const SizedBox(height: 8),
                    if (!_eligible)
                      const StatusText(
                        'JPEG export is unavailable for this photograph.',
                      )
                    else ...[
                      ListTile(
                        contentPadding: EdgeInsets.zero,
                        title: const Text('Default JPEG'),
                        subtitle: const Text('Smaller file for everyday use'),
                        onTap: () => Navigator.pop(context, 'default-jpeg'),
                      ),
                      ListTile(
                        contentPadding: EdgeInsets.zero,
                        title: const Text('HQ JPEG'),
                        subtitle: const Text('Larger, higher-quality JPEG'),
                        onTap: () => Navigator.pop(context, 'hq-jpeg'),
                      ),
                      ListTile(
                        contentPadding: EdgeInsets.zero,
                        title: const Text('Original JPEG'),
                        subtitle: const Text(
                          'Includes any embedded camera or location metadata.',
                        ),
                        onTap: () => Navigator.pop(context, 'original-jpeg'),
                      ),
                      if (!share)
                        const StatusText(
                          'Android will ask you to choose a folder.',
                        ),
                    ],
                    Align(
                      alignment: Alignment.centerRight,
                      child: TextButton(
                        onPressed: () => Navigator.pop(context),
                        child: const Text('Cancel'),
                      ),
                    ),
                  ],
                ),
              ),
            ),
          );
        },
      ),
    );
    if (!mounted || choice == null || !_eligible) return;
    setState(() {
      _exporting = true;
      _exportMessage = 'Preparing JPEG…';
    });
    String message;
    try {
      message = await widget.export(widget.id, choice, share);
    } catch (_) {
      message = 'Transfer incomplete. Please try again.';
    }
    if (!mounted) return;
    setState(() {
      _exporting = false;
      _exportMessage = message;
    });
  }

  @override
  Widget build(BuildContext context) => ListenableBuilder(
    listenable: widget.model,
    builder: (context, _) {
      final model = widget.model;
      final photo = _authorizedPhoto;
      final theme = Theme.of(context);
      final previewHeight = MediaQuery.sizeOf(context).height * .48;
      return Scaffold(
        appBar: AppBar(title: const Text('Photograph')),
        body: SafeArea(
          top: false,
          child: Center(
            child: ConstrainedBox(
              constraints: const BoxConstraints(maxWidth: 800),
              child: RefreshIndicator(
                onRefresh: model.refresh,
                child: ListView(
                  physics: const AlwaysScrollableScrollPhysics(),
                  padding: const EdgeInsets.fromLTRB(16, 0, 16, 24),
                  children: [
                    if (model.busy)
                      const LinearProgressIndicator(
                        semanticsLabel: 'Checking photograph',
                      ),
                    if (photo == null)
                      Padding(
                        padding: const EdgeInsets.only(top: 32),
                        child: FutureBuilder<void>(
                          future: widget.initialRead,
                          builder: (context, snapshot) => StatusText(
                            !model.active ||
                                    model.busy ||
                                    snapshot.connectionState !=
                                        ConnectionState.done
                                ? 'Checking photograph access…'
                                : model.message ?? 'Photograph unavailable. Pull to refresh.',
                          ),
                        ),
                      )
                    else ...[
                      ClipRRect(
                        borderRadius: BorderRadius.circular(12),
                        child: ConstrainedBox(
                          constraints: BoxConstraints(maxHeight: previewHeight),
                          child: AspectRatio(
                            aspectRatio: 4 / 3,
                            child: PhotoPreview(
                              key: ValueKey(
                                '${widget.id}/detail/${model.previewEpoch}',
                              ),
                              model: model,
                              id: widget.id,
                              detail: true,
                            ),
                          ),
                        ),
                      ),
                      const SizedBox(height: 12),
                      Semantics(
                        header: true,
                        child: Text(
                          captureName(photo),
                          style: theme.textTheme.titleLarge,
                        ),
                      ),
                      const SizedBox(height: 6),
                      Align(
                        alignment: Alignment.centerLeft,
                        child: FavoriteButton(model: model, photo: photo),
                      ),
                      if (captureIsFavorite(photo) && model.canCurate)
                        const StatusText(
                          'Removing Favorite applies regular cleanup rules immediately; automatic cleanup keeps the Trash recovery window.',
                        ),
                      if (model.favoriteMessage(widget.id) case final message?)
                        StatusText(message),
                      if (model.favoriteNeedsRefresh(widget.id) && !model.busy)
                        Align(
                          alignment: Alignment.centerLeft,
                          child: TextButton.icon(
                            onPressed: model.refresh,
                            icon: const Icon(Icons.refresh),
                            label: const Text('Refresh Favorite'),
                          ),
                        ),
                      Text(
                        releaseLabel(photo),
                        style: theme.textTheme.titleMedium,
                      ),
                      if (model.canCurate && isReleased(photo)) ...[
                        const SizedBox(height: 4),
                        Text(_deliveryLabel(photo)),
                      ],
                      if (model.canExport) ...[
                        const SizedBox(height: 12),
                        if (_hasPrimaryJpeg(photo))
                          Wrap(
                            spacing: 8,
                            runSpacing: 8,
                            children: [
                              FilledButton.tonalIcon(
                                onPressed: _exporting
                                    ? null
                                    : () => _export(false),
                                icon: const Icon(Icons.download),
                                label: const Text('Download JPEG'),
                              ),
                              OutlinedButton.icon(
                                onPressed: _exporting
                                    ? null
                                    : () => _export(true),
                                icon: const Icon(Icons.share_outlined),
                                label: const Text('Share JPEG'),
                              ),
                            ],
                          )
                        else
                          const StatusText(
                            'JPEG export unavailable. This photograph has no primary JPEG.',
                          ),
                        if (_exportMessage case final message?)
                          Padding(
                            padding: const EdgeInsets.only(top: 8),
                            child: StatusText(message),
                          ),
                      ],
                      for (final asset
                          in (photo['assets'] as List? ?? const []))
                        if (asset case {
                          'displayName': final String name,
                          'variant': final String variant,
                        })
                          Padding(
                            padding: const EdgeInsets.only(top: 8),
                            child: Wrap(
                              spacing: 12,
                              runSpacing: 4,
                              crossAxisAlignment: WrapCrossAlignment.center,
                              children: [
                                Text(
                                  variant.toUpperCase(),
                                  style: theme.textTheme.labelLarge,
                                ),
                                Text(name),
                              ],
                            ),
                          ),
                      if (model.canCurate) ...[
                        const SizedBox(height: 16),
                        const Divider(),
                        CurationControls(
                          model: model,
                          ids: [widget.id],
                          single: true,
                        ),
                      ],
                    ],
                  ],
                ),
              ),
            ),
          ),
        ),
      );
    },
  );

  String _deliveryLabel(Json photo) {
    final confirmed =
        (photo['deliverySummary'] as Map?)?['confirmed'] as int? ?? 0;
    return switch (confirmed) {
      0 => 'No destination delivery confirmed yet.',
      1 => '1 destination delivery confirmed.',
      _ => '$confirmed destination deliveries confirmed.',
    };
  }
}
