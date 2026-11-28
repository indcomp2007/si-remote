import 'package:flutter/material.dart';

import '../format.dart';
import '../models.dart';
import '../theme.dart';
import '../widgets.dart';

// Pages inside one server's screen that show what the SI Remote service knows (no call to the server itself).
// They only show data and report taps; server_screen.dart does the work.

// ───────────── Overview ─────────────

/// The server's state, its usage, who is signed in now, and the way to the full dashboard.
class OverviewTab extends StatelessWidget {
  const OverviewTab({
    super.key,
    required this.server,
    required this.busy,
    required this.onFullDashboard,
    required this.onRefresh,
    required this.live,
  });

  final Server server;
  final bool busy;
  final VoidCallback onFullDashboard;
  final Future<void> Function() onRefresh;

  /// "Who is using the server now" (only shown when the server can be asked).
  final Widget live;

  @override
  Widget build(BuildContext context) {
    final s = server;
    final scheme = Theme.of(context).colorScheme;
    final muted = TextStyle(color: scheme.onSurfaceVariant);
    final Color tone = s.legacy ? Tones.warn(context) : (s.online ? Tones.ok(context) : Tones.bad(context));
    final canOpen = !s.legacy && s.relay;
    final String note;
    if (s.legacy) {
      note = 'This server was set up with version 1. Run the new Server Setup on it to get monitoring, a dashboard and per-PC control.';
    } else if (s.relay) {
      note = 'The full dashboard shows the load over time, the sign-in history, time per person and the settings for everyone on this server. It opens inside this app, already signed in as you.';
    } else {
      note = 'This server needs the new Server Setup (choose Update) before its dashboard can be opened from here.';
    }
    final added = s.createdAt == null ? '—' : '${when(s.createdAt)} by ${s.approvedBy.isEmpty ? '—' : s.approvedBy}';
    return RefreshIndicator(
      onRefresh: onRefresh,
      child: ListView(
        physics: const AlwaysScrollableScrollPhysics(),
        padding: const EdgeInsets.all(16),
        children: [
          Card(
            child: Padding(
              padding: const EdgeInsets.all(16),
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Row(
                    children: [
                      StatusPill(text: s.statusText, color: tone),
                      const Spacer(),
                      Text(s.legacy ? '' : 'Last report ${ago(s.lastSeen)}', style: muted),
                    ],
                  ),
                  if (s.online && (s.cpu != null || s.mem != null || s.disk != null)) ...[
                    const SizedBox(height: 14),
                    Row(
                      children: [
                        Meter(label: 'CPU', value: s.cpu),
                        const SizedBox(width: 12),
                        Meter(label: 'Memory', value: s.mem),
                        const SizedBox(width: 12),
                        Meter(label: 'Disk', value: s.disk),
                      ],
                    ),
                  ],
                  if (s.users != null) ...[
                    const SizedBox(height: 12),
                    Text('${plural(s.users ?? 0, 'person', 'people')} signed in to the server right now', style: muted),
                  ],
                  if (s.failedToday > 0) ...[
                    const SizedBox(height: 4),
                    Text('${plural(s.failedToday, 'failed sign-in', 'failed sign-ins')} today', style: TextStyle(color: Tones.warn(context))),
                  ],
                  if (s.portState == 'open') ...[
                    const SizedBox(height: 4),
                    Text('Remote Desktop is open to the internet. See Security.', style: TextStyle(color: Tones.bad(context))),
                  ] else if (s.portState == 'pending') ...[
                    const SizedBox(height: 4),
                    Text('Remote Desktop was closed and waits to be confirmed. See Security.', style: TextStyle(color: Tones.warn(context))),
                  ],
                  if (s.linkState == 'down') ...[
                    const SizedBox(height: 4),
                    Text('The SI Remote link of this server is down.', style: TextStyle(color: Tones.bad(context))),
                  ],
                ],
              ),
            ),
          ),
          const SizedBox(height: 12),
          FilledButton.icon(
            onPressed: busy || !canOpen ? null : onFullDashboard,
            icon: const Icon(Icons.dashboard),
            label: const Text('Full dashboard'),
          ),
          Padding(
            padding: const EdgeInsets.fromLTRB(4, 8, 4, 16),
            child: Text(note, style: muted),
          ),
          if (canOpen) ...[live, const SizedBox(height: 12)],
          Card(
            child: Padding(
              padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 10),
              child: Column(
                children: [
                  InfoRow(label: 'Computer', value: s.computer.isEmpty ? '—' : s.computer),
                  if (s.hostname.isNotEmpty) InfoRow(label: 'Address', value: s.hostname, mono: true),
                  InfoRow(label: 'Public IP at setup', value: s.ip.isEmpty ? '—' : s.ip, mono: true),
                  InfoRow(label: 'Remote Desktop port', value: s.port == 0 ? '—' : '${s.port}', mono: true),
                  InfoRow(label: 'Added', value: added),
                  InfoRow(label: 'Version', value: s.version.isEmpty ? '—' : s.version, mono: true),
                  InfoRow(label: 'Server ID', value: s.sub, mono: true),
                ],
              ),
            ),
          ),
        ],
      ),
    );
  }
}

// ───────────── PCs and USB drives ─────────────

class PcsTab extends StatefulWidget {
  const PcsTab({
    super.key,
    required this.pcs,
    required this.legacy,
    required this.busy,
    required this.onAction,
    required this.onBatch,
    required this.onRefresh,
  });

  final List<Pc> pcs;
  final bool legacy;
  final bool busy;

  /// One PC: [verb] is block, unblock or remove.
  final void Function(Pc pc, String verb) onAction;

  /// Several PCs at once: [action] is block, unblock, remove or usb (with [mode] allow, ro or block). True when it worked.
  final Future<bool> Function(List<Pc> pcs, String action, String mode) onBatch;
  final Future<void> Function() onRefresh;

  @override
  State<PcsTab> createState() => _PcsTabState();
}

class _PcsTabState extends State<PcsTab> {
  final TextEditingController _search = TextEditingController();
  final Set<String> _selected = <String>{};

  @override
  void didUpdateWidget(covariant PcsTab oldWidget) {
    super.didUpdateWidget(oldWidget);
    // A PC that is no longer listed cannot stay selected.
    final ids = <String>{for (final p in widget.pcs) p.id};
    _selected.removeWhere((String id) => !ids.contains(id));
  }

  @override
  void dispose() {
    _search.dispose();
    super.dispose();
  }

  List<Pc> get _chosen => widget.pcs.where((Pc p) => _selected.contains(p.id)).toList();

  void _toggle(Pc pc) {
    setState(() {
      if (!_selected.remove(pc.id)) _selected.add(pc.id);
    });
  }

  Future<void> _usb(List<Pc> pcs) async {
    if (pcs.isEmpty || widget.busy) return;
    final modes = <String>{for (final p in pcs) p.usbMode};
    final name = pcs.first.name.isEmpty ? 'this PC' : pcs.first.name;
    final mode = await showSheet<String>(
      context,
      (BuildContext ctx) => _UsbSheet(
        title: pcs.length == 1 ? 'USB drives on $name' : 'USB drives on ${pcs.length} PCs',
        initial: modes.length == 1 ? modes.first : '',
      ),
    );
    if (mode == null || !mounted) return;
    final ok = await widget.onBatch(pcs, 'usb', mode);
    if (ok && mounted) setState(_selected.clear);
  }

  Future<void> _batch(String action) async {
    final pcs = _chosen;
    if (pcs.isEmpty || widget.busy) return;
    final ok = await widget.onBatch(pcs, action, '');
    if (ok && mounted) setState(_selected.clear);
  }

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    final muted = TextStyle(color: scheme.onSurfaceVariant);
    final all = widget.pcs;
    final q = _search.text.trim().toLowerCase();
    final shown = q.isEmpty ? all : all.where((Pc p) => '${p.name} ${p.user}'.toLowerCase().contains(q)).toList();
    final blocked = all.where((Pc p) => p.blocked).length;
    final selecting = _selected.isNotEmpty;
    final list = RefreshIndicator(
      onRefresh: widget.onRefresh,
      child: ListView(
        physics: const AlwaysScrollableScrollPhysics(),
        padding: EdgeInsets.fromLTRB(12, 12, 12, selecting ? 150 : 24),
        children: [
          if (widget.legacy)
            const EmptyNote('This server was set up with version 1, so it has no list of PCs. Run the new Server Setup on it first.')
          else if (all.isEmpty)
            const EmptyNote('No PC has been set up for this server yet. Give the client key (Key tab) to the person installing SI Remote on a PC.')
          else ...[
            if (all.length > 6)
              Padding(
                padding: const EdgeInsets.only(bottom: 8),
                child: TextField(
                  controller: _search,
                  decoration: const InputDecoration(
                    prefixIcon: Icon(Icons.search),
                    hintText: 'Search PC or user',
                    border: OutlineInputBorder(),
                    isDense: true,
                  ),
                  onChanged: (_) => setState(() {}),
                ),
              ),
            Padding(
              padding: const EdgeInsets.fromLTRB(4, 0, 4, 8),
              child: Text(
                blocked > 0 ? '${plural(all.length, 'PC', 'PCs')} · $blocked blocked' : plural(all.length, 'PC', 'PCs'),
                style: muted,
              ),
            ),
            if (shown.isEmpty) const EmptyNote('Nothing matches your search.'),
            for (final pc in shown) _tile(context, pc),
            if (all.length > 1 && !selecting)
              HelpText('Tap PCs to select several, then choose what to do with them.', size: 13, padding: const EdgeInsets.fromLTRB(4, 4, 4, 0)),
          ],
        ],
      ),
    );
    if (!selecting) return list;
    return Stack(
      children: [
        Positioned.fill(child: list),
        Positioned(left: 0, right: 0, bottom: 0, child: _selectionBar(context)),
      ],
    );
  }

  Widget _tile(BuildContext context, Pc pc) {
    final scheme = Theme.of(context).colorScheme;
    final selected = _selected.contains(pc.id);
    final who = pc.user.isEmpty ? 'unknown user' : pc.user;
    final sub = pc.blocked
        ? '$who · blocked${pc.changedBy.isEmpty ? '' : ' by ${pc.changedBy}'}'
        : '$who · last seen ${agoMs(pc.lastSeen)}';
    final mode = pc.usbMode;
    final Color usbColor = mode == 'block' ? Tones.bad(context) : (mode == 'ro' ? Tones.warn(context) : Tones.ok(context));
    final Widget lead = selected
        ? Icon(Icons.check_circle, color: scheme.primary)
        : Icon(pc.blocked ? Icons.block : Icons.computer, color: pc.blocked ? Tones.bad(context) : Tones.ok(context));
    final name = pc.name.isEmpty ? 'Unnamed PC' : pc.name;
    return Card(
      margin: const EdgeInsets.only(bottom: 8),
      clipBehavior: Clip.antiAlias,
      color: selected ? scheme.secondaryContainer : null,
      child: InkWell(
        onTap: widget.busy ? null : () => _toggle(pc),
        child: ConstrainedBox(
          constraints: const BoxConstraints(minHeight: 72),
          child: Padding(
            padding: const EdgeInsets.fromLTRB(16, 8, 4, 8),
            child: Row(
              children: [
                lead,
                const SizedBox(width: 16),
                Expanded(
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    mainAxisSize: MainAxisSize.min,
                    children: [
                      Text(name, maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(fontSize: 16, height: 24 / 16)),
                      Text(sub, maxLines: 1, overflow: TextOverflow.ellipsis, style: TextStyle(fontSize: 14, height: 20 / 14, color: scheme.onSurfaceVariant)),
                      const SizedBox(height: 2),
                      Row(
                        children: [
                          Icon(Icons.usb, size: 16, color: usbColor),
                          const SizedBox(width: 6),
                          Flexible(
                            child: Text(
                              'USB drives: ${usbLabel(mode)}${pc.usbWaiting ? ' · waiting for the PC' : ''}',
                              maxLines: 1,
                              overflow: TextOverflow.ellipsis,
                              style: TextStyle(fontSize: 13, height: 18 / 13, fontWeight: FontWeight.w500, color: usbColor),
                            ),
                          ),
                        ],
                      ),
                    ],
                  ),
                ),
                PopupMenuButton<String>(
                  tooltip: 'Actions for $name',
                  enabled: !widget.busy,
                  onSelected: (String verb) {
                    if (verb == 'usb') {
                      _usb(<Pc>[pc]);
                    } else {
                      widget.onAction(pc, verb);
                    }
                  },
                  itemBuilder: (BuildContext context) => <PopupMenuEntry<String>>[
                    if (pc.blocked)
                      const PopupMenuItem<String>(value: 'unblock', child: Text('Allow this PC'))
                    else
                      const PopupMenuItem<String>(value: 'block', child: Text('Block this PC')),
                    const PopupMenuItem<String>(value: 'usb', child: Text('USB drives…')),
                    const PopupMenuItem<String>(value: 'remove', child: Text('Remove this PC…')),
                  ],
                ),
              ],
            ),
          ),
        ),
      ),
    );
  }

  Widget _selectionBar(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    final chosen = _chosen;
    final anyBlocked = chosen.any((Pc p) => p.blocked);
    final anyAllowed = chosen.any((Pc p) => !p.blocked);
    final off = widget.busy;
    return Container(
      decoration: BoxDecoration(
        color: scheme.surfaceContainer,
        boxShadow: const <BoxShadow>[BoxShadow(color: Color(0x1F000000), blurRadius: 8, offset: Offset(0, -2))],
      ),
      child: SafeArea(
        top: false,
        child: Padding(
          padding: const EdgeInsets.fromLTRB(4, 4, 12, 12),
          child: Column(
            mainAxisSize: MainAxisSize.min,
            children: [
              Row(
                children: [
                  IconButton(tooltip: 'Clear the selection', icon: const Icon(Icons.close), onPressed: () => setState(_selected.clear)),
                  Expanded(child: Text('${chosen.length} selected', style: const TextStyle(fontSize: 16, fontWeight: FontWeight.w500))),
                  TextButton(
                    onPressed: chosen.length == widget.pcs.length
                        ? null
                        : () => setState(() => _selected.addAll(<String>[for (final p in widget.pcs) p.id])),
                    child: const Text('Select all'),
                  ),
                ],
              ),
              Padding(
                padding: const EdgeInsets.only(left: 8),
                child: Wrap(
                  spacing: 8,
                  runSpacing: 8,
                  children: [
                    OutlinedButton.icon(
                      onPressed: off ? null : () => _usb(chosen),
                      icon: const Icon(Icons.usb, size: 18),
                      label: const Text('USB drives'),
                    ),
                    FilledButton(onPressed: off || !anyBlocked ? null : () => _batch('unblock'), child: const Text('Allow')),
                    FilledButton(
                      style: FilledButton.styleFrom(backgroundColor: scheme.error, foregroundColor: scheme.onError),
                      onPressed: off || !anyAllowed ? null : () => _batch('block'),
                      child: const Text('Block'),
                    ),
                    OutlinedButton(onPressed: off ? null : () => _batch('remove'), child: const Text('Remove')),
                  ],
                ),
              ),
            ],
          ),
        ),
      ),
    );
  }
}

/// The USB choice for one or more PCs (board P3).
class _UsbSheet extends StatefulWidget {
  const _UsbSheet({required this.title, required this.initial});

  final String title;

  /// allow, ro, block, or "" when the PCs differ.
  final String initial;

  @override
  State<_UsbSheet> createState() => _UsbSheetState();
}

class _UsbSheetState extends State<_UsbSheet> {
  late String _mode = widget.initial;

  @override
  Widget build(BuildContext context) {
    final muted = TextStyle(color: Theme.of(context).colorScheme.onSurfaceVariant);
    return SheetBody(
      title: widget.title,
      content: [
        RadioRow(
          title: 'Allow',
          subtitle: 'USB drives work as normal.',
          selected: _mode == 'allow',
          onTap: () => setState(() => _mode = 'allow'),
        ),
        RadioRow(
          title: 'Read only',
          subtitle: 'Files can be opened from a USB drive but not copied onto it.',
          selected: _mode == 'ro',
          onTap: () => setState(() => _mode = 'ro'),
        ),
        RadioRow(
          title: 'Block',
          subtitle: 'USB drives do not show up on the PC.',
          selected: _mode == 'block',
          onTap: () => setState(() => _mode = 'block'),
        ),
        Padding(
          padding: const EdgeInsets.fromLTRB(0, 4, 0, 16),
          child: Text('A PC applies it within about 5 minutes while it is on. The person at the PC sees a short notice.', style: muted),
        ),
      ],
      actions: [
        TextButton(onPressed: () => Navigator.of(context).pop(), child: const Text('Cancel')),
        FilledButton(onPressed: _mode.isEmpty ? null : () => Navigator.of(context).pop(_mode), child: const Text('Save')),
      ],
    );
  }
}

// ───────────── Client key ─────────────

class KeyTab extends StatelessWidget {
  const KeyTab({
    super.key,
    required this.enrollKey,
    required this.legacy,
    required this.busy,
    required this.onCopy,
    required this.onEmail,
    required this.onReplace,
    required this.onRefresh,
  });

  final String enrollKey;
  final bool legacy;
  final bool busy;
  final VoidCallback onCopy;
  final VoidCallback onEmail;
  final VoidCallback onReplace;
  final Future<void> Function() onRefresh;

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    final muted = TextStyle(color: scheme.onSurfaceVariant);
    final hasKey = enrollKey.isNotEmpty && !legacy;
    return RefreshIndicator(
      onRefresh: onRefresh,
      child: ListView(
        physics: const AlwaysScrollableScrollPhysics(),
        padding: const EdgeInsets.all(16),
        children: [
          Text(
            'Whoever installs SI Remote on a PC enters this key once during setup. PCs that are already set up keep working if you replace the key; the old key can then no longer set up new PCs.',
            style: muted,
          ),
          const SizedBox(height: 16),
          if (!hasKey)
            Card(
              child: Padding(
                padding: const EdgeInsets.all(16),
                child: Text(
                  legacy
                      ? 'Old servers have no per-PC key. Run the new Server Setup on this server first.'
                      : 'This server has no client key yet. Use “Replace key” to make one.',
                ),
              ),
            )
          else
            Card(
              child: Padding(
                padding: const EdgeInsets.all(16),
                child: Text(enrollKey, maxLines: 7, overflow: TextOverflow.ellipsis, style: kMono),
              ),
            ),
          const SizedBox(height: 12),
          FilledButton.icon(
            onPressed: busy || !hasKey ? null : onCopy,
            icon: const Icon(Icons.copy),
            label: const Text('Copy key'),
          ),
          const SizedBox(height: 8),
          OutlinedButton.icon(
            onPressed: busy || !hasKey ? null : onEmail,
            icon: const Icon(Icons.email),
            label: const Text('Email the key to me'),
          ),
          const SizedBox(height: 8),
          TextButton.icon(
            onPressed: busy || legacy ? null : onReplace,
            style: TextButton.styleFrom(foregroundColor: scheme.error),
            icon: const Icon(Icons.autorenew),
            label: const Text('Replace key'),
          ),
        ],
      ),
    );
  }
}

// ───────────── Admins ─────────────

class AdminChoice {
  const AdminChoice(this.email, this.sendKey);

  final String email;
  final bool sendKey;
}

/// Asks for a new admin's email address. Returns null when cancelled.
Future<AdminChoice?> askNewAdmin(BuildContext context) {
  final controller = TextEditingController();
  bool sendKey = true;
  return showDialog<AdminChoice>(
    context: context,
    builder: (BuildContext ctx) => StatefulBuilder(
      builder: (BuildContext ctx, StateSetter setLocal) => AlertDialog(
        title: const Text('Add an admin'),
        content: Column(
          mainAxisSize: MainAxisSize.min,
          children: [
            TextField(
              controller: controller,
              autofocus: true,
              autocorrect: false,
              keyboardType: TextInputType.emailAddress,
              decoration: const InputDecoration(labelText: 'Email address'),
            ),
            const SizedBox(height: 8),
            CheckboxListTile(
              contentPadding: EdgeInsets.zero,
              controlAffinity: ListTileControlAffinity.leading,
              value: sendKey,
              onChanged: (bool? v) => setLocal(() => sendKey = v ?? false),
              title: const Text('Email them the client key'),
            ),
          ],
        ),
        actions: [
          TextButton(onPressed: () => Navigator.of(ctx).pop(), child: const Text('Cancel')),
          FilledButton(
            onPressed: () {
              final email = controller.text.trim();
              if (email.contains('@') && email.contains('.')) Navigator.of(ctx).pop(AdminChoice(email, sendKey));
            },
            child: const Text('Add'),
          ),
        ],
      ),
    ),
  );
}

class AdminsTab extends StatelessWidget {
  const AdminsTab({
    super.key,
    required this.admins,
    required this.isSuper,
    required this.busy,
    required this.onAdd,
    required this.onRemove,
    required this.onRefresh,
  });

  final List<Person> admins;
  final bool isSuper;
  final bool busy;
  final VoidCallback onAdd;
  final void Function(Person admin) onRemove;
  final Future<void> Function() onRefresh;

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    final muted = TextStyle(color: scheme.onSurfaceVariant);
    return RefreshIndicator(
      onRefresh: onRefresh,
      child: ListView(
        physics: const AlwaysScrollableScrollPhysics(),
        padding: const EdgeInsets.fromLTRB(12, 16, 12, 24),
        children: [
          Padding(
            padding: const EdgeInsets.symmetric(horizontal: 4),
            child: Text(
              'Admins can see this server, block or allow its PCs and use its client key. Super-admins can also see every other server.',
              style: muted,
            ),
          ),
          const SizedBox(height: 12),
          if (isSuper)
            Align(
              alignment: Alignment.centerLeft,
              child: FilledButton.tonalIcon(
                onPressed: busy ? null : onAdd,
                icon: const Icon(Icons.person_add),
                label: const Text('Add admin'),
              ),
            )
          else
            Padding(
              padding: const EdgeInsets.symmetric(horizontal: 4),
              child: Text('Only super-admins can add or remove admins.', style: muted),
            ),
          const SizedBox(height: 8),
          if (admins.isEmpty) const EmptyNote('No admin has been assigned to this server yet.'),
          for (final a in admins)
            Card(
              margin: const EdgeInsets.symmetric(vertical: 4),
              child: ListTile(
                leading: const Icon(Icons.person),
                title: Text(a.email, maxLines: 1, overflow: TextOverflow.ellipsis),
                subtitle: Text(
                  a.addedBy.isEmpty ? 'Added ${when(a.addedAt)}' : 'Added by ${a.addedBy} · ${when(a.addedAt)}',
                  style: TextStyle(color: scheme.onSurfaceVariant, fontSize: 13),
                ),
                trailing: isSuper
                    ? IconButton(
                        tooltip: 'Remove admin',
                        icon: const Icon(Icons.delete_outline),
                        onPressed: busy ? null : () => onRemove(a),
                      )
                    : null,
              ),
            ),
        ],
      ),
    );
  }
}

// ───────────── Activity ─────────────

class ActivityTab extends StatelessWidget {
  const ActivityTab({super.key, required this.lines, required this.onRefresh});

  final List<AuditLine> lines;
  final Future<void> Function() onRefresh;

  @override
  Widget build(BuildContext context) {
    return RefreshIndicator(
      onRefresh: onRefresh,
      child: lines.isEmpty
          ? ListView(physics: const AlwaysScrollableScrollPhysics(), children: const [EmptyNote('Nothing has happened on this server yet.')])
          : ListView.separated(
              physics: const AlwaysScrollableScrollPhysics(),
              padding: const EdgeInsets.symmetric(vertical: 8),
              itemCount: lines.length,
              separatorBuilder: (BuildContext context, int index) => const Divider(height: 1),
              itemBuilder: (BuildContext context, int index) => AuditTile(line: lines[index], showServer: false),
            ),
    );
  }
}

/// One line of the activity log.
class AuditTile extends StatelessWidget {
  const AuditTile({super.key, required this.line, required this.showServer});

  final AuditLine line;
  final bool showServer;

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    final parts = <String>[
      if (line.detail.isNotEmpty) line.detail,
      '${line.actor.isEmpty ? 'system' : line.actor} · ${when(line.at)}${showServer && line.sub.isNotEmpty ? ' · ${line.sub}' : ''}',
    ];
    return ListTile(
      dense: true,
      title: Text(line.action.isEmpty ? '—' : line.action),
      subtitle: Text(parts.join('\n'), style: TextStyle(color: scheme.onSurfaceVariant, fontSize: 12.5)),
      isThreeLine: parts.length > 1,
    );
  }
}
