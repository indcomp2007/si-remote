import 'dart:async';

import 'package:flutter/material.dart';

import '../api.dart';
import '../format.dart';
import '../models.dart';
import '../session.dart';
import '../theme.dart';
import '../widgets.dart';
import 'server_screen.dart';

/// The list of servers this admin looks after (every server for a super-admin).
class ServersScreen extends StatefulWidget {
  const ServersScreen({super.key, required this.session});

  final Session session;

  @override
  State<ServersScreen> createState() => _ServersScreenState();
}

class _ServersScreenState extends State<ServersScreen> {
  final TextEditingController _search = TextEditingController();
  List<Server>? _servers;
  String? _error;
  bool _loading = false;
  Timer? _timer;

  @override
  void initState() {
    super.initState();
    _load();
    _timer = Timer.periodic(const Duration(seconds: 60), (Timer t) => _load(quiet: true));
  }

  @override
  void dispose() {
    _timer?.cancel();
    _search.dispose();
    super.dispose();
  }

  Future<void> _load({bool quiet = false}) async {
    final api = widget.session.api;
    if (api == null || _loading) return;
    _loading = true;
    try {
      final list = await api.servers();
      if (!mounted) return;
      setState(() {
        _servers = list;
        _error = null;
      });
    } on ApiException catch (e) {
      if (widget.session.handleError(e)) return;
      // A failed background refresh keeps the list that is already on the screen.
      if (mounted && (!quiet || _servers == null)) setState(() => _error = e.message);
    } finally {
      _loading = false;
    }
  }

  void _open(Server s) {
    Navigator.of(context)
        .push(MaterialPageRoute<void>(builder: (BuildContext context) => ServerScreen(session: widget.session, server: s)))
        .then((_) {
      if (mounted) _load(quiet: true);
    });
  }

  List<Server> _filtered(List<Server> all) {
    final q = _search.text.trim().toLowerCase();
    if (q.isEmpty) return all;
    return all.where((Server s) => '${s.label} ${s.hostname} ${s.computer} ${s.ip}'.toLowerCase().contains(q)).toList();
  }

  @override
  Widget build(BuildContext context) {
    final servers = _servers;
    return Scaffold(
      appBar: AppBar(
        title: Text(widget.session.isSuper ? 'All servers' : 'Your servers'),
        actions: [
          IconButton(
            tooltip: 'Refresh',
            icon: const Icon(Icons.refresh),
            onPressed: () => _load(),
          ),
        ],
      ),
      body: _body(servers),
    );
  }

  Widget _body(List<Server>? servers) {
    if (servers == null) {
      if (_error != null) return ErrorBox(message: _error!, onRetry: () => _load());
      return const Center(child: CircularProgressIndicator());
    }
    if (servers.isEmpty) {
      return RefreshIndicator(
        onRefresh: () => _load(),
        child: ListView(
          physics: const AlwaysScrollableScrollPhysics(),
          children: [
            EmptyNote(
              widget.session.isSuper
                  ? 'No servers yet. A server appears here after its setup request has been approved.'
                  : 'No servers are assigned to you yet. Ask a super-admin to add you to your company\'s server.',
            ),
          ],
        ),
      );
    }
    final shown = _filtered(servers);
    final online = servers.where((Server s) => s.online).length;
    return RefreshIndicator(
      onRefresh: () => _load(),
      child: ListView(
        physics: const AlwaysScrollableScrollPhysics(),
        padding: const EdgeInsets.fromLTRB(12, 8, 12, 24),
        children: [
          TextField(
            controller: _search,
            decoration: const InputDecoration(
              prefixIcon: Icon(Icons.search),
              hintText: 'Search name, address or computer',
              border: OutlineInputBorder(),
              isDense: true,
            ),
            onChanged: (_) => setState(() {}),
          ),
          Padding(
            padding: const EdgeInsets.fromLTRB(4, 12, 4, 4),
            child: Text(
              '${plural(servers.length, 'server', 'servers')} · $online online now',
              style: TextStyle(color: Theme.of(context).colorScheme.onSurfaceVariant),
            ),
          ),
          if (_error != null)
            Padding(
              padding: const EdgeInsets.symmetric(vertical: 4),
              child: Text(_error!, style: TextStyle(color: Tones.bad(context))),
            ),
          if (shown.isEmpty) const EmptyNote('Nothing matches your search.'),
          for (final s in shown) _ServerCard(server: s, onTap: () => _open(s)),
        ],
      ),
    );
  }
}

class _ServerCard extends StatelessWidget {
  const _ServerCard({required this.server, required this.onTap});

  final Server server;
  final VoidCallback onTap;

  @override
  Widget build(BuildContext context) {
    final s = server;
    final scheme = Theme.of(context).colorScheme;
    final muted = TextStyle(color: scheme.onSurfaceVariant, fontSize: 13);
    final Color tone = s.legacy ? Tones.warn(context) : (s.online ? Tones.ok(context) : Tones.bad(context));
    final showMeters = s.online && (s.cpu != null || s.mem != null || s.disk != null);
    // The Remote Desktop address only comes for super-admins; admins see the computer name alone.
    final line = <String>[if (s.computer.isNotEmpty && s.computer != s.name) s.computer, if (s.hostname.isNotEmpty) s.hostname].join(' · ');
    return Card(
      margin: const EdgeInsets.symmetric(vertical: 5),
      clipBehavior: Clip.antiAlias,
      child: InkWell(
        onTap: onTap,
        child: Padding(
          padding: const EdgeInsets.all(14),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Row(
                children: [
                  Expanded(
                    child: Text(
                      s.name,
                      maxLines: 1,
                      overflow: TextOverflow.ellipsis,
                      style: Theme.of(context).textTheme.titleMedium?.copyWith(fontWeight: FontWeight.w600),
                    ),
                  ),
                  const SizedBox(width: 8),
                  StatusPill(text: s.statusText, color: tone),
                ],
              ),
              if (line.isNotEmpty) ...[
                const SizedBox(height: 2),
                Text(line, maxLines: 1, overflow: TextOverflow.ellipsis, style: muted),
              ],
              if (showMeters) ...[
                const SizedBox(height: 10),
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
              const SizedBox(height: 10),
              Wrap(
                spacing: 14,
                runSpacing: 4,
                children: [
                  _fact(context, Icons.computer, plural(s.pcs, 'PC', 'PCs')),
                  if (s.blockedPcs > 0) _fact(context, Icons.block, '${s.blockedPcs} blocked'),
                  if (s.users != null) _fact(context, Icons.person, '${s.users} signed in'),
                  if (s.failedToday > 0) _fact(context, Icons.warning_amber, '${s.failedToday} failed sign-ins today'),
                  if (!s.online && !s.legacy) _fact(context, Icons.schedule, 'Last report ${ago(s.lastSeen)}'),
                ],
              ),
            ],
          ),
        ),
      ),
    );
  }

  Widget _fact(BuildContext context, IconData icon, String text) {
    final color = Theme.of(context).colorScheme.onSurfaceVariant;
    return Row(
      mainAxisSize: MainAxisSize.min,
      children: [
        Icon(icon, size: 15, color: color),
        const SizedBox(width: 4),
        Text(text, style: TextStyle(color: color, fontSize: 13)),
      ],
    );
  }
}
