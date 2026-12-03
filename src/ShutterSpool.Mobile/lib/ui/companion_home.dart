import 'dart:async';

import 'package:material_ui/material_ui.dart';

import '../auth/auth_session.dart';
import '../data/api.dart';
import '../data/live_updates.dart';
import '../data/media_export.dart';
import '../inbox/inbox_model.dart';
import 'inbox_screen.dart';
import 'photo_widgets.dart';

typedef CompanionApiFactory = CompanionApi Function(
  Uri origin,
  Future<String> Function(Uri) bearer,
);

class CompanionHome extends StatefulWidget {
  const CompanionHome({
    super.key,
    required this.auth,
    required this.exporter,
    this.apiFactory,
  });

  final AuthSession auth;
  final MediaExport exporter;
  final CompanionApiFactory? apiFactory;

  @override
  State<CompanionHome> createState() => _CompanionHomeState();
}

class _CompanionHomeState extends State<CompanionHome> {
  final _instance = TextEditingController(
    text: 'https://demo.shutterspool.com',
  );
  InboxModel? _inbox;
  LiveUpdates? _live;
  String? _workspace;
  late final AppLifecycleListener _lifecycle;
  bool _foreground = true;
  bool _restoring = true;
  bool _signingIn = false;
  bool _signingOut = false;
  String? _signInMessage;
  int _authAttempt = 0;

  @override
  void initState() {
    super.initState();
    _lifecycle = AppLifecycleListener(
      onHide: () => _setForeground(false),
      onPause: () => _setForeground(false),
      onResume: () => _setForeground(true),
    );
    unawaited(_restore());
    unawaited(_platform(widget.exporter.initialize));
  }

  Future<void> _platform(Future<void> Function() action) async {
    try {
      await action();
    } catch (_) {
      // Platform cleanup may be unavailable before Android attaches a view.
    }
  }

  Future<void> _restore() async {
    final attempt = ++_authAttempt;
    try {
      if (await widget.auth.restore() && mounted && _authAttempt == attempt) {
        _connect();
      }
    } on AuthFailure catch (failure) {
      if (mounted && _authAttempt == attempt) _signInMessage = failure.message;
    } finally {
      if (mounted && _authAttempt == attempt) {
        setState(() => _restoring = false);
      }
    }
  }

  Future<void> _signIn() async {
    if (_signingIn || _signingOut || _restoring) return;
    final attempt = ++_authAttempt;
    final instance = _instance.text.trim();
    FocusManager.instance.primaryFocus?.unfocus();
    setState(() {
      _signingIn = true;
      _signInMessage = null;
    });
    try {
      await widget.auth.signIn(instance);
      if (mounted && _authAttempt == attempt) _connect();
    } on AuthFailure catch (failure) {
      if (mounted && _authAttempt == attempt) _signInMessage = failure.message;
    } finally {
      if (mounted && _authAttempt == attempt) {
        final notice = widget.auth.signInNotice;
        if (notice.isNotEmpty) {
          if (_inbox == null) {
            _signInMessage = [?_signInMessage, notice].join(' ');
          } else {
            ScaffoldMessenger.of(context)
                .showSnackBar(SnackBar(content: Text(notice)));
          }
        }
        setState(() => _signingIn = false);
      }
    }
  }

  void _connect() {
    final origin = widget.auth.origin;
    final subject = widget.auth.subject;
    if (origin == null || subject == null) return;
    final generation = widget.auth.generation;
    _instance.text = origin.origin;
    final createApi = widget.apiFactory ?? CompanionApi.new;
    final model = InboxModel(
      createApi(origin, (recipient) async {
        try {
          return await widget.auth.bearer(recipient, generation: generation);
        } on AuthFailure {
          // A bearer that cannot be re-established is an authorization failure to the inbox.
          throw const ApiFailure(401);
        }
      }),
    );
    _inbox = model..addListener(_inboxChanged);
    if (_foreground) {
      unawaited(model.discover());
    } else {
      model.foreground(false);
    }
  }

  Future<void> _disconnect({bool cancelled = false}) async {
    if (_signingOut) return;
    final attempt = ++_authAttempt;
    _dropInbox();
    setState(() {
      _restoring = false;
      _signingIn = false;
      _signingOut = true;
      _signInMessage = cancelled ? 'Sign-in cancelled.' : null;
    });
    try {
      await widget.auth.signOut();
    } on AuthFailure catch (failure) {
      if (mounted && _authAttempt == attempt) _signInMessage = failure.message;
    } finally {
      if (mounted && _authAttempt == attempt) {
        setState(() => _signingOut = false);
      }
    }
  }

  void _dropInbox() {
    _live?.close();
    _live = null;
    _workspace = null;
    final model = _inbox;
    _inbox = null;
    model?.removeListener(_inboxChanged);
    model?.dispose();
    _clearImages();
    unawaited(_platform(widget.exporter.cancel));
  }

  void _setForeground(bool foreground) {
    if (_foreground == foreground) return;
    _foreground = foreground;
    _inbox?.foreground(foreground);
    if (!foreground) _clearImages();
  }

  void _clearImages() {
    PaintingBinding.instance.imageCache.clear();
    PaintingBinding.instance.imageCache.clearLiveImages();
  }

  void _inboxChanged() {
    final model = _inbox!;
    final workspace = model.workspaceId;
    if (workspace != _workspace) {
      _live?.close();
      _live = null;
      if (_workspace != null) {
        _clearImages();
        unawaited(_platform(widget.exporter.cancel));
      }
      _workspace = workspace;
    }
    if (!model.active || workspace == null || model.access == null) {
      _live?.close();
      _live = null;
      if (model.live) model.setLive(false);
    } else if (_live == null) {
      late final LiveUpdates connection;
      bool current() =>
          identical(_live, connection) &&
          model.active &&
          model.workspaceId == workspace;
      connection = LiveUpdates(
        model.api,
        workspace,
        () {
          if (current()) unawaited(model.refresh());
        },
        (live) {
          if (current()) model.setLive(live);
        },
      );
      _live = connection;
      unawaited(connection.start());
    }
    if (mounted) setState(() {});
  }

  Future<void> _join(InboxModel model) async {
    try {
      await widget.exporter.join(model.api.origin);
    } catch (_) {
      if (mounted && identical(_inbox, model)) {
        ScaffoldMessenger.of(context).showSnackBar(
          const SnackBar(
            content: Text('The browser could not be opened. Try again.'),
          ),
        );
      }
    }
  }

  Future<void> _accountAction(String action) async {
    final model = _inbox;
    if (model == null) return;
    if (model.drafts.isNotEmpty || model.hasUnfinishedTags) {
      final discard = await showDialog<bool>(
        context: context,
        builder: (context) => AlertDialog(
          title: const Text('Discard pending edits?'),
          content: const Text(
            'Leaving this workspace clears unsaved ratings, tags and unfinished tag text on this device.',
          ),
          actions: [
            TextButton(
              onPressed: () => Navigator.pop(context, false),
              child: const Text('Stay here'),
            ),
            FilledButton(
              onPressed: () => Navigator.pop(context, true),
              child: const Text('Discard and leave'),
            ),
          ],
        ),
      );
      if (!mounted || !identical(model, _inbox) || discard != true) return;
    }
    if (action == 'signOut') {
      await _disconnect();
    } else {
      model.leaveWorkspace();
    }
  }

  @override
  void dispose() {
    _lifecycle.dispose();
    _dropInbox();
    _instance.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    if (_restoring) {
      return Scaffold(
        body: SafeArea(
          child: Center(
            child: Column(
              mainAxisSize: MainAxisSize.min,
              children: [
                Image.asset(
                  'assets/shutter-color.png',
                  width: 72,
                  height: 72,
                  excludeFromSemantics: true,
                ),
                const SizedBox(height: 20),
                const SizedBox.square(
                  dimension: 24,
                  child: CircularProgressIndicator(
                    strokeWidth: 2,
                    semanticsLabel: 'Restoring sign-in…',
                  ),
                ),
              ],
            ),
          ),
        ),
      );
    }

    final model = _inbox;
    if (model == null) {
      final waiting = _signingIn || _signingOut;
      return Scaffold(
        body: SafeArea(
          child: Center(
            child: ConstrainedBox(
              constraints: const BoxConstraints(maxWidth: 480),
              child: ListView(
                shrinkWrap: true,
                padding: const EdgeInsets.all(24),
                children: [
                  Align(
                    alignment: Alignment.centerLeft,
                    child: Image.asset(
                      'assets/shutter-color.png',
                      width: 52,
                      height: 52,
                      excludeFromSemantics: true,
                    ),
                  ),
                  const SizedBox(height: 20),
                  Text(
                    'ShutterSpool',
                    style: Theme.of(context).textTheme.headlineMedium,
                  ),
                  const SizedBox(height: 8),
                  const Text(
                    'Connect to the demo or enter your own ShutterSpool instance.',
                  ),
                  const SizedBox(height: 24),
                  TextField(
                    controller: _instance,
                    enabled: !waiting,
                    autocorrect: false,
                    enableSuggestions: false,
                    keyboardType: TextInputType.url,
                    textInputAction: TextInputAction.go,
                    onSubmitted: (_) => _signIn(),
                    decoration: const InputDecoration(
                      labelText: 'Instance URL',
                      border: OutlineInputBorder(),
                    ),
                  ),
                  const SizedBox(height: 16),
                  if (_signInMessage case final message?) ...[
                    StatusText(message),
                    const SizedBox(height: 12),
                  ],
                  FilledButton(
                    onPressed: waiting ? null : _signIn,
                    child: Text(
                      _signingIn
                          ? 'Waiting for browser…'
                          : _signingOut
                          ? 'Signing out…'
                          : 'Sign in with browser',
                    ),
                  ),
                  if (_signingIn)
                    TextButton(
                      onPressed: () => _disconnect(cancelled: true),
                      child: const Text('Cancel sign-in'),
                    ),
                ],
              ),
            ),
          ),
        ),
      );
    }

    final workspace = model.workspace;
    final actions = [
      PopupMenuButton<String>(
        tooltip: 'Account and workspaces',
        onSelected: _accountAction,
        itemBuilder: (_) => [
          if (workspace != null)
            const PopupMenuItem(value: 'workspaces', child: Text('Workspaces')),
          const PopupMenuItem(value: 'signOut', child: Text('Sign out')),
        ],
      ),
    ];
    if (workspace == null) {
      return Scaffold(
        appBar: AppBar(title: const Text('Workspaces'), actions: actions),
        body: SafeArea(
          top: false,
          child: WorkspacePicker(model: model, onJoin: () => _join(model)),
        ),
      );
    }
    return InboxScreen(
      key: ValueKey(workspace['id']),
      model: model,
      title: workspace['name'] as String? ?? 'Workspace',
      accountActions: actions,
      export: (capture, choice, share) async {
        final origin = widget.auth.origin;
        final subject = widget.auth.subject;
        final authGeneration = widget.auth.generation;
        final authorizationGeneration = model.authorizationGeneration;
        final workspaceId = model.workspaceId;
        if (workspaceId == null ||
            !model.active ||
            !model.canExport ||
            model.detail?['id'] != capture) {
          return 'JPEG export is unavailable.';
        }
        bool current() =>
            mounted &&
            identical(_inbox, model) &&
            model.workspaceId == workspaceId &&
            model.authorizationGeneration == authorizationGeneration &&
            widget.auth.origin == origin &&
            widget.auth.subject == subject &&
            widget.auth.generation == authGeneration;
        return widget.exporter.transfer(
          model.api,
          workspaceId,
          capture,
          choice,
          share,
          current,
        );
      },
    );
  }
}

class WorkspacePicker extends StatelessWidget {
  const WorkspacePicker({super.key, required this.model, required this.onJoin});

  final InboxModel model;
  final VoidCallback onJoin;

  @override
  Widget build(BuildContext context) {
    if (!model.active || model.busy) {
      return const Center(
        child: CircularProgressIndicator(
          semanticsLabel: 'Checking workspace access',
        ),
      );
    }
    return Center(
      child: ConstrainedBox(
        constraints: const BoxConstraints(maxWidth: 560),
        child: ListView(
          padding: const EdgeInsets.all(20),
          children: [
            if (model.discoveryIncomplete) ...[
              StatusText(model.message ?? 'Workspace discovery is incomplete.'),
              const SizedBox(height: 12),
              FilledButton(
                onPressed: model.discover,
                child: const Text('Retry workspace discovery'),
              ),
            ] else if (model.canJoin) ...[
              Text(
                'Join a workspace',
                style: Theme.of(context).textTheme.headlineSmall,
              ),
              const SizedBox(height: 8),
              const Text(
                'Open ShutterSpool in your browser to accept an invitation.',
              ),
              const SizedBox(height: 16),
              FilledButton(
                onPressed: onJoin,
                child: const Text('Open Join workspace in browser'),
              ),
              TextButton(
                onPressed: model.discover,
                child: const Text('Refresh workspaces'),
              ),
            ] else ...[
              for (final workspace in model.workspaces)
                ListTile(
                  leading: const Icon(Icons.photo_library_outlined),
                  title: Text(workspace['name'] as String? ?? 'Workspace'),
                  subtitle: workspace['role'] is String
                      ? Text(workspace['role'] as String)
                      : null,
                  trailing: const Icon(Icons.chevron_right),
                  onTap: () => model.choose(workspace),
                ),
            ],
          ],
        ),
      ),
    );
  }
}
