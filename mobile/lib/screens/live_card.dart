import 'package:flutter/material.dart';

import '../api.dart';
import '../format.dart';
import '../models.dart';
import '../poller.dart';
import '../session.dart';
import '../theme.dart';
import '../widgets.dart';

/// "Who is using the server now" on a server's Overview, with Send message, Disconnect and Sign out for each person.
/// It asks the server every 15 seconds, and only while the Overview is the visible tab.
class LiveCard extends StatefulWidget {
  const LiveCard({super.key, required this.session, required this.server, required this.visible, this.onInfo});

  final Session session;
  final Server server;
  final bool visible;

  /// Called with every answer of the server (the screen uses it to show or hide the Network tab).
  final void Function(LiveInfo info)? onInfo;

  @override
  State<LiveCard> createState() => LiveCardState();
}

class LiveCardState extends State<LiveCard> implements Reloadable {
  late final Poller _poll = Poller(_fetch);
  List<LiveSession>? _sessions;
  LiveSeats _seats = LiveSeats.none;
  String? _error;
  bool _needsUpdate = false;
  bool _loading = false;
  bool _busy = false;

  @override
  void initState() {
    super.initState();
    if (widget.visible) _fetch();
  }

  @override
  void didUpdateWidget(covariant LiveCard oldWidget) {
    super.didUpdateWidget(oldWidget);
    if (widget.visible && !oldWidget.visible) {
      _fetch();
    } else if (!widget.visible && oldWidget.visible) {
      _poll.stop();
    }
  }

  @override
  void dispose() {
    _poll.stop();
    super.dispose();
  }

  @override
  Future<void> reload() => _fetch();

  Future<void> _fetch() async {
    final api = widget.session.api;
    final s = widget.server;
    if (api == null || _loading || s.legacy || !s.relay) return;
    _loading = true;
    try {
      final info = await api.live(s.sub);
      if (!mounted) return;
      setState(() {
        _sessions = info.sessions;
        _seats = info.seats;
        _error = null;
        _needsUpdate = false;
      });
      widget.onInfo?.call(info);
      if (widget.visible) _poll.start(const Duration(seconds: 15));
    } on NeedsUpdateException {
      _poll.stop();
      if (mounted) setState(() => _needsUpdate = true);
    } on ApiException catch (e) {
      // Stop asking until someone asks again (pull down, Refresh): a server that does not answer makes every call wait.
      _poll.stop();
      if (widget.session.handleError(e)) return;
      if (mounted) setState(() => _error = e.message);
    } finally {
      _loading = false;
    }
  }

  Future<void> _act(LiveSession who, String action) async {
    final api = widget.session.api;
    if (api == null || _busy) return;
    var text = '';
    if (action == 'message') {
      final typed = await showDialog<String>(context: context, builder: (BuildContext ctx) => _MessageDialog(user: who.user));
      if (typed == null || typed.isEmpty || !mounted) return;
      text = typed;
    } else if (action == 'signout') {
      final go = await confirm(
        context,
        title: 'Sign out ${who.user}?',
        message: '${who.user} gets a 60-second warning to save their work, then their programs close.',
        confirmLabel: 'Sign out',
        danger: true,
      );
      if (!go || !mounted) return;
    }
    setState(() => _busy = true);
    final said = await runApi<String>(
      context,
      widget.session,
      () => api.session(
        widget.server.sub,
        action: action,
        sessionId: who.sessionId,
        user: who.user,
        text: text,
        reason: action == 'signout' ? 'admin' : '',
      ),
    );
    if (!mounted) return;
    setState(() => _busy = false);
    if (said == null) return;
    showMessage(context, said.isNotEmpty ? said : _done(action, who.user));
    await _fetch();
  }

  static String _done(String action, String user) {
    if (action == 'message') return 'Message sent to $user.';
    if (action == 'disconnect') return '$user was disconnected. Their programs keep running.';
    return '$user gets a 60-second warning, then is signed out.';
  }

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    final muted = TextStyle(color: scheme.onSurfaceVariant);
    final sessions = _sessions;
    final error = _error;
    final rows = <Widget>[];
    if (_needsUpdate) {
      rows.add(Padding(padding: const EdgeInsets.fromLTRB(16, 4, 16, 16), child: Text(kNeedsUpdate, style: muted)));
    } else if (sessions == null) {
      if (error != null) {
        rows.add(Padding(
          padding: const EdgeInsets.fromLTRB(16, 4, 8, 8),
          child: Row(
            children: [
              Expanded(child: Text(error, style: muted)),
              TextButton(onPressed: _fetch, child: const Text('Try again')),
            ],
          ),
        ));
      } else if (!widget.server.online) {
        rows.add(Padding(
          padding: const EdgeInsets.fromLTRB(16, 4, 8, 8),
          child: Row(
            children: [
              Expanded(child: Text('The server has not reported for a while, so it may not answer.', style: muted)),
              TextButton(onPressed: _fetch, child: const Text('Ask now')),
            ],
          ),
        ));
      } else {
        rows.add(const Padding(padding: EdgeInsets.all(16), child: Center(child: CircularProgressIndicator())));
      }
    } else {
      if (error != null) {
        rows.add(Padding(
          padding: const EdgeInsets.fromLTRB(16, 0, 8, 4),
          child: Row(
            children: [
              Expanded(child: Text(error, style: TextStyle(color: Tones.warn(context), fontSize: 13))),
              TextButton(onPressed: _fetch, child: const Text('Try again')),
            ],
          ),
        ));
      }
      if (sessions.isEmpty) {
        rows.add(Padding(padding: const EdgeInsets.fromLTRB(16, 4, 16, 16), child: Text('Nobody is signed in right now.', style: muted)));
      }
      for (var i = 0; i < sessions.length; i++) {
        if (i > 0) rows.add(const RowDivider());
        rows.add(_row(context, sessions[i]));
      }
    }
    return Card(
      margin: EdgeInsets.zero,
      clipBehavior: Clip.antiAlias,
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Padding(
            padding: const EdgeInsets.fromLTRB(16, 12, 12, 8),
            child: Row(
              children: [
                Expanded(
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    mainAxisSize: MainAxisSize.min,
                    children: [
                      const Text('Who is using the server now', style: TextStyle(fontSize: 16, fontWeight: FontWeight.w500)),
                      if (sessions != null && _seats.limited)
                        Text(
                          '${_seats.used} of ${_seats.max} people',
                          style: TextStyle(fontSize: 13, height: 18 / 13, color: _seats.full ? Tones.bad(context) : scheme.onSurfaceVariant),
                        ),
                    ],
                  ),
                ),
                if (sessions != null) Pill('${sessions.length}'),
              ],
            ),
          ),
          if (_busy) const LinearProgressIndicator(minHeight: 2),
          ...rows,
        ],
      ),
    );
  }

  Widget _row(BuildContext context, LiveSession s) {
    final scheme = Theme.of(context).colorScheme;
    final pc = s.client.isEmpty ? 'Unknown PC' : s.client;
    final since = s.logonTime == null ? '' : ' since ${dayClock(s.logonTime)}';
    final Widget? via = s.via.isEmpty
        ? null
        : (s.direct ? Pill(s.address.isEmpty ? 'Direct' : 'Direct · ${s.address}', tone: Tone.amber) : const Pill('SI Remote', tone: Tone.green));
    return Padding(
      padding: const EdgeInsets.fromLTRB(16, 8, 4, 8),
      child: Row(
        children: [
          Avatar(s.user, size: 36),
          const SizedBox(width: 12),
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              mainAxisSize: MainAxisSize.min,
              children: [
                Text(s.user, maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(fontSize: 16, height: 24 / 16)),
                Text(
                  '$pc · ${s.stateText}$since',
                  maxLines: 1,
                  overflow: TextOverflow.ellipsis,
                  style: TextStyle(fontSize: 13, height: 18 / 13, color: scheme.onSurfaceVariant),
                ),
                if (via != null) Padding(padding: const EdgeInsets.only(top: 4), child: via),
              ],
            ),
          ),
          PopupMenuButton<String>(
            tooltip: 'Actions for ${s.user}',
            enabled: !_busy,
            onSelected: (String action) => _act(s, action),
            // A disconnected session has no screen: it cannot show a message and is already disconnected.
            itemBuilder: (BuildContext context) => <PopupMenuEntry<String>>[
              if (!s.disconnected)
                const PopupMenuItem<String>(value: 'message', child: _MenuText('Send message…', 'A note on top of their screen.')),
              if (!s.disconnected)
                const PopupMenuItem<String>(value: 'disconnect', child: _MenuText('Disconnect', 'Their programs keep running. They can reconnect.')),
              const PopupMenuItem<String>(value: 'signout', child: _MenuText('Sign out', '60-second warning, then their programs close.')),
            ],
          ),
        ],
      ),
    );
  }
}

/// A menu entry with a line that says what it does.
class _MenuText extends StatelessWidget {
  const _MenuText(this.title, this.detail);

  final String title;
  final String detail;

  @override
  Widget build(BuildContext context) {
    return Padding(
      padding: const EdgeInsets.symmetric(vertical: 6),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        mainAxisSize: MainAxisSize.min,
        children: [
          Text(title, style: const TextStyle(fontWeight: FontWeight.w500)),
          Text(detail, style: TextStyle(fontSize: 12, color: Theme.of(context).colorScheme.onSurfaceVariant)),
        ],
      ),
    );
  }
}

/// "Send a message to …" with a few ready texts. Returns the text, or null when cancelled.
class _MessageDialog extends StatefulWidget {
  const _MessageDialog({required this.user});

  final String user;

  @override
  State<_MessageDialog> createState() => _MessageDialogState();
}

class _MessageDialogState extends State<_MessageDialog> {
  static const List<List<String>> _ready = <List<String>>[
    <String>['Server restarts soon', 'Please save your work. The server will restart in 10 minutes.'],
    <String>['Please sign out', 'Please sign out now. Maintenance is starting.'],
    <String>['Call the office', 'Please call the office when you see this.'],
  ];

  final TextEditingController _text = TextEditingController(text: 'Please save your work. The server will restart in 10 minutes.');

  @override
  void dispose() {
    _text.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final muted = TextStyle(fontSize: 13, color: Theme.of(context).colorScheme.onSurfaceVariant);
    final text = _text.text.trim();
    return AlertDialog(
      title: Text('Send a message to ${widget.user}'),
      content: SingleChildScrollView(
        child: Column(
          mainAxisSize: MainAxisSize.min,
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            TextField(
              controller: _text,
              autofocus: true,
              minLines: 3,
              maxLines: 5,
              maxLength: 300,
              decoration: const InputDecoration(labelText: 'Message', border: OutlineInputBorder()),
              onChanged: (_) => setState(() {}),
            ),
            Wrap(
              spacing: 8,
              runSpacing: 4,
              children: [
                for (final r in _ready) ActionChip(label: Text(r[0]), onPressed: () => setState(() => _text.text = r[1])),
              ],
            ),
            const SizedBox(height: 12),
            Text('It appears as a message on their screen. They click OK to close it. Works for people signed in without SI Remote too.', style: muted),
          ],
        ),
      ),
      actions: [
        TextButton(onPressed: () => Navigator.of(context).pop(), child: const Text('Cancel')),
        FilledButton(onPressed: text.isEmpty ? null : () => Navigator.of(context).pop(text), child: const Text('Send message')),
      ],
    );
  }
}
