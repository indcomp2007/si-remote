import 'package:flutter/material.dart';

import '../api.dart';
import '../models.dart';
import '../session.dart';
import '../widgets.dart';
import 'web_screen.dart';

/// 4.5: the super-admin's first page. Counts, an approvals banner and big tiles. Native screens open from the bottom bar
/// ([onGo]); everything else opens the same admin window page the Windows program shows, already signed in.
class SuperHomeScreen extends StatefulWidget {
  const SuperHomeScreen({super.key, required this.session, required this.waiting, required this.onGo});

  final Session session;

  /// How many new servers wait for approval.
  final int waiting;

  /// Switch the bottom bar: 'servers', 'requests', 'devices', 'activity'.
  final void Function(String page) onGo;

  @override
  State<SuperHomeScreen> createState() => _SuperHomeScreenState();
}

class _SuperHomeScreenState extends State<SuperHomeScreen> {
  List<Server>? _servers;
  String? _error;
  bool _opening = false;

  Session get _session => widget.session;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    final api = _session.api;
    if (api == null) return;
    try {
      final list = await api.servers();
      if (mounted) setState(() { _servers = list; _error = null; });
    } on ApiException catch (e) {
      if (_session.handleError(e)) return;
      if (mounted) setState(() => _error = e.message);
    }
  }

  /// Opens one page of the admin window inside the app (the link signs this phone in once).
  Future<void> _openPage(String title, String hash) async {
    final api = _session.api;
    final base = _session.login?.base;
    if (api == null || base == null || _opening) return;
    setState(() => _opening = true);
    final url = await runApi<String>(context, _session, () => api.ticketUrl('/a/$hash'));
    if (mounted) setState(() => _opening = false);
    if (url == null || !mounted) return;
    await Navigator.of(context).push(
      MaterialPageRoute<void>(
        builder: (BuildContext ctx) => WebScreen(
          title: title,
          url: url,
          host: Uri.parse(base).host,
          onSignOut: () {
            if (mounted) signOutPhone(context, _session);
          },
        ),
      ),
    );
  }

  Widget _stat(String number, String label) => Expanded(
        child: Card(
          child: Padding(
            padding: const EdgeInsets.all(12),
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: <Widget>[
                Text(number, style: Theme.of(context).textTheme.headlineSmall?.copyWith(fontWeight: FontWeight.w700)),
                Text(label, style: Theme.of(context).textTheme.bodySmall),
              ],
            ),
          ),
        ),
      );

  Widget _tile(String title, String sub, VoidCallback onTap) => Card(
        clipBehavior: Clip.antiAlias,
        child: InkWell(
          onTap: onTap,
          child: Padding(
            padding: const EdgeInsets.all(14),
            child: Column(
              mainAxisAlignment: MainAxisAlignment.center,
              crossAxisAlignment: CrossAxisAlignment.start,
              children: <Widget>[
                Text(title, style: const TextStyle(fontSize: 15, fontWeight: FontWeight.w700)),
                const SizedBox(height: 4),
                Text(sub, style: Theme.of(context).textTheme.bodySmall),
              ],
            ),
          ),
        ),
      );

  @override
  Widget build(BuildContext context) {
    final servers = _servers;
    final online = servers == null ? 0 : servers.where((Server s) => s.online).length;
    final offline = servers == null ? 0 : servers.length - online;
    final tiles = <Widget>[
      _tile('Organisations', 'All clients', () => _openPage('Organisations', '#/orgs')),
      _tile('Servers', servers == null ? '' : '${servers.length} · $offline offline', () => widget.onGo('servers')),
      _tile('Approvals', widget.waiting == 0 ? 'None waiting' : '${widget.waiting} waiting', () => widget.onGo('requests')),
      _tile('Care requests', 'Help asked by people', () => _openPage('Care requests', '#/console/care')),
      _tile('Periods', 'Renewals and billing', () => _openPage('Periods', '#/console/billing')),
      _tile('Permissions', 'Who can do what', () => _openPage('Permissions', '#/console/permissions')),
      _tile('Program versions', 'Updates for servers and PCs', () => _openPage('Program versions', '#/console/updates')),
      _tile('Devices', 'Paired phones', () => widget.onGo('devices')),
    ];
    return Scaffold(
      appBar: AppBar(title: const Text('Solution Infotech'), actions: <Widget>[
        IconButton(tooltip: 'Refresh', icon: const Icon(Icons.refresh), onPressed: _load),
      ]),
      body: RefreshIndicator(
        onRefresh: _load,
        child: ListView(
          padding: const EdgeInsets.all(16),
          children: <Widget>[
            if (_error != null) ErrorBox(message: _error!, onRetry: _load),
            Row(children: <Widget>[
              _stat('${servers?.length ?? '–'}', 'Servers'),
              const SizedBox(width: 8),
              _stat('${servers == null ? '–' : online}', 'Online now'),
              const SizedBox(width: 8),
              _stat('${servers == null ? '–' : offline}', 'Offline'),
            ]),
            if (widget.waiting > 0) ...<Widget>[
              const SizedBox(height: 12),
              Card(
                color: const Color(0xFFFFF3D6),
                clipBehavior: Clip.antiAlias,
                child: ListTile(
                  title: Text('${widget.waiting} ${widget.waiting == 1 ? 'server is' : 'servers are'} waiting for approval',
                      style: const TextStyle(color: Color(0xFF6B4500), fontWeight: FontWeight.w700)),
                  trailing: const Icon(Icons.chevron_right, color: Color(0xFF6B4500)),
                  onTap: () => widget.onGo('requests'),
                ),
              ),
            ],
            const SizedBox(height: 12),
            GridView.count(
              crossAxisCount: 2,
              shrinkWrap: true,
              physics: const NeverScrollableScrollPhysics(),
              mainAxisSpacing: 10,
              crossAxisSpacing: 10,
              childAspectRatio: 1.7,
              children: tiles,
            ),
            const SizedBox(height: 8),
            const HelpText('Organisations, care requests, periods, permissions and program versions open the same admin window as on the PC.'),
          ],
        ),
      ),
    );
  }
}
