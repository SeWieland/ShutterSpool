import 'dart:async';
import 'dart:typed_data';

import 'package:material_ui/material_ui.dart';

import '../inbox/inbox_model.dart';

String captureId(Json capture) => capture['id'] as String;
String captureName(Json capture) =>
    capture['displayName'] as String? ?? 'Photograph';
Json curationOf(Json capture) => capture['curation'] as Json;
List<String> tagsOf(Json state) =>
    (state['tags'] as List? ?? const []).cast<String>();
bool isReleased(Json capture) => curationOf(capture)['releasedAt'] != null;
bool isHeld(Json capture) => curationOf(capture)['held'] == true;

String ratingLabel(int rating) => switch (rating) {
  -1 => 'Rejected',
  0 => 'Unrated',
  1 => 'Picked · 1 star',
  _ => 'Picked · $rating stars',
};

String releaseLabel(Json capture) {
  if (isReleased(capture)) return 'Released';
  if (isHeld(capture)) return 'Held';
  final state = curationOf(capture);
  return state['releaseDueAt'] is String
      ? 'Automatic release pending'
      : 'Awaiting release';
}

class StatusText extends StatelessWidget {
  const StatusText(this.message, {super.key});

  final String message;

  @override
  Widget build(BuildContext context) => Semantics(
    liveRegion: true,
    child: Text(
      message,
      style: TextStyle(color: Theme.of(context).colorScheme.onSurfaceVariant),
    ),
  );
}

class FavoriteButton extends StatelessWidget {
  const FavoriteButton({super.key, required this.model, required this.photo});

  final InboxModel model;
  final Json photo;

  @override
  Widget build(BuildContext context) {
    final favorite = captureIsFavorite(photo);
    final id = captureId(photo);
    const color = Color(0xfff3a6a0);
    if (!model.canCurate) {
      return favorite
          ? Semantics(
              label: 'Favorite',
              child: const Icon(Icons.favorite, color: color),
            )
          : const SizedBox.shrink();
    }
    return Semantics(
      toggled: favorite,
      hint: favorite
          ? 'Removing Favorite applies regular cleanup rules immediately; automatic cleanup keeps the Trash recovery window.'
          : null,
      child: IconButton.filledTonal(
        tooltip: favorite ? 'Remove Favorite' : 'Mark Favorite',
        constraints: const BoxConstraints(minWidth: 48, minHeight: 48),
        color: favorite ? color : null,
        icon: Icon(favorite ? Icons.favorite : Icons.favorite_border),
        onPressed: model.canFavorite(id)
            ? () => model.setFavorite(id, !favorite)
            : null,
      ),
    );
  }
}

class PhotoPreview extends StatefulWidget {
  const PhotoPreview({
    super.key,
    required this.model,
    required this.id,
    this.detail = false,
  });

  final InboxModel model;
  final String id;
  final bool detail;

  @override
  State<PhotoPreview> createState() => _PhotoPreviewState();
}

class _PhotoPreviewState extends State<PhotoPreview> {
  late final Future<Uint8List?> _load = widget.model.preview(
    widget.id,
    detail: widget.detail,
  );
  ImageProvider? _image;

  @override
  void dispose() {
    unawaited(_image?.evict());
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    Widget placeholder(String message, IconData icon) => ColoredBox(
      color: theme.colorScheme.surfaceContainer,
      child: Center(
        child: Padding(
          padding: const EdgeInsets.all(8),
          child: Column(
            mainAxisSize: MainAxisSize.min,
            children: [
              Icon(icon, color: theme.colorScheme.onSurfaceVariant),
              const SizedBox(height: 4),
              Text(
                message,
                maxLines: 2,
                overflow: TextOverflow.ellipsis,
                textAlign: TextAlign.center,
                style: theme.textTheme.labelSmall,
              ),
            ],
          ),
        ),
      ),
    );
    return FutureBuilder<Uint8List?>(
      future: _load,
      builder: (context, snapshot) {
        if (snapshot.connectionState != ConnectionState.done) {
          return placeholder('Loading preview', Icons.image_outlined);
        }
        final bytes = snapshot.data;
        if (bytes == null) {
          final pending =
              widget.model.previewState(widget.id, detail: widget.detail) ==
              'pending';
          return placeholder(
            pending ? 'Preview pending' : 'Preview unavailable',
            Icons.image_not_supported_outlined,
          );
        }
        return Image(
          image: _image ??= ResizeImage(
            MemoryImage(bytes),
            width: widget.detail ? 1280 : 416,
          ),
          width: double.infinity,
          height: double.infinity,
          fit: widget.detail ? BoxFit.contain : BoxFit.cover,
          excludeFromSemantics: true,
          errorBuilder: (_, _, _) => placeholder(
            'Preview unavailable',
            Icons.image_not_supported_outlined,
          ),
        );
      },
    );
  }
}
