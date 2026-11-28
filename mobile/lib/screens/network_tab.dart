import 'package:flutter/material.dart';

import '../api.dart';
import '../format.dart';
import '../models.dart';
import '../poller.dart';
import '../session.dart';
import '../theme.dart';
import '../widgets.dart';

/// The devices on the server's own network (board P2). "SI Remote" / "Not installed" comes from the PC list of the
/// service, matched by PC name. Refreshes every 20 seconds while it is the visible tab.
class NetworkTab extends StatefulWidget {
  const NetworkTab({super.key, required this.session, required this.server, required this.pcs, required this.visible});

  final Session session;
  final Server server;

  /// The PCs set up with SI Remote for this server; null while that list has not loaded yet
  /// (no device is then called "Not installed").
  final List<Pc>? pcs;
  final bool visible;

  @override
  State<NetworkTab> createState() => NetworkTabState();
}

enum _Filter { all, si, noSi, fresh, offline }

class NetworkTabState extends State<NetworkTab> with AutomaticKeepAliveClientMixin<NetworkTab> implements Reloadable {
  late final Poller _poll = Poller(_fetch);
  final TextEditingController _search = TextEditingController();
  NetworkState? _data;
  String? _error;
  bool _needsUpdate = false;
  bool _loading = false;
  bool _again = false;
  bool _busy = false;
  int _seq = 0;
  _Filter _filter = _Filter.all;

  @override
  bool get wantKeepAlive => true;

  @override
  void initState() {
    super.initState();
    _needsUpdate = widget.server.needs16 || !widget.server.relay;
    if (widget.visible) _show();
  }

  @override
  void didUpdateWidget(covariant NetworkTab oldWidget) {
    super.didUpdateWidget(oldWidget);
    if (oldWidget.server.needs16 && !widget.server.needs16 && widget.server.relay) _needsUpdate = false;
    if (widget.visible && !oldWidget.visible) {
      _show();
    } else if (!widget.visible && oldWidget.visible) {
      _poll.stop();
    }
  }

  @override
  void dispose() {
    _poll.stop();
    _search.dispose();
    super.dispose();
  }

  void _show() {
    if (!_needsUpdate && !widget.server.legacy) _fetch();
  }

  @override
  Future<void> reload() => _fetch();

  Future<void> _fetch() async {
    final api = widget.session.api;
    if (api == null || widget.server.legacy) return;
    if (_loading) {
      _again = true;
      return;
    }
    _loading = true;
    final seq = ++_seq;
    try {
      final d = await api.network(widget.server.sub);
      if (!mounted || seq != _seq) return;
      setState(() {
        _data = d;
        _error = null;
        _needsUpdate = false;
      });
      if (widget.visible) _poll.start(const Duration(seconds: 20));
    } on NeedsUpdateException {
      _poll.stop();
      if (mounted) setState(() => _needsUpdate = true);
    } on ApiException catch (e) {
      // Stop asking until someone asks again: a server that does not answer makes every call wait.
      _poll.stop();
      if (widget.session.handleError(e)) return;
      if (mounted && seq == _seq) setState(() => _error = e.message);
    } finally {
      _loading = false;
      if (_again && mounted) {
        _again = false;
        _fetch();
      }
    }
  }

  /// A change on the server; its answer is the list as it is afterwards.
  Future<void> _change(String action, NetDevice? device, String done) async {
    final api = widget.session.api;
    if (api == null || _busy) return;
    _seq++; // an older answer that is still on its way must not replace this one
    setState(() => _busy = true);
    final d = await runApi<NetworkState>(
      context,
      widget.session,
      () => api.networkAction(widget.server.sub, action, id: device?.id ?? ''),
    );
    if (!mounted) return;
    setState(() {
      _busy = false;
      if (d != null) {
        _data = d;
        _error = null;
      }
    });
    if (d == null) return;
    if (action == 'scan') {
      final fresh = d.devices.where((NetDevice x) => x.isNew).length;
      showMessage(context, 'Scan finished: ${plural(d.devices.length, 'device', 'devices')} found, $fresh new.');
    } else {
      showMessage(context, done);
    }
  }

  Future<void> _open(NetDevice d, bool installed, bool missing) async {
    final action = await showSheet<String>(context, (BuildContext ctx) => _DeviceSheet(device: d, installed: installed, missing: missing));
    if (action == null || !mounted) return;
    if (action == 'known') {
      await _change('known', d, '${d.title} is marked as known.');
    } else if (action == 'forget') {
      await _change('forget', d, '${d.title} was removed from the list. It comes back if the server finds it again.');
    }
  }

  Widget _scroll(List<Widget> children) {
    return RefreshIndicator(
      onRefresh: reload,
      child: ListView(
        physics: const AlwaysScrollableScrollPhysics(),
        padding: const EdgeInsets.fromLTRB(12, 32, 12, 24),
        children: children,
      ),
    );
  }

  @override
  Widget build(BuildContext context) {
    super.build(context);
    final server = widget.server;
    if (server.legacy) return _scroll(const <Widget>[EmptyNote('This server was set up with version 1. Run the new Server Setup on it first.')]);
    if (_needsUpdate) return _scroll(<Widget>[NeedsUpdateBox(onRetry: reload)]);
    final data = _data;
    final error = _error;
    if (data == null) {
      if (error != null) return _scroll(<Widget>[ErrorBox(message: error, onRetry: reload)]);
      return const Center(child: CircularProgressIndicator());
    }

    final m = _Merge(widget.pcs);
    final all = data.devices;
    final online = all.where((NetDevice d) => d.online).length;
    final q = _search.text.trim().toLowerCase();
    final shown = all
        .where((NetDevice d) => m.pass(d, _filter))
        .where((NetDevice d) => q.isEmpty || '${d.title} ${d.ip} ${d.maker} ${d.mac}'.toLowerCase().contains(q))
        .toList()
      ..sort((NetDevice a, NetDevice b) {
        final r = m.rank(a).compareTo(m.rank(b));
        return r != 0 ? r : _ipValue(a.ip).compareTo(_ipValue(b.ip));
      });
    final scanned = data.scanning
        ? 'Scanning now…'
        : (data.scannedAt == null ? 'Not scanned yet' : 'Scanned ${agoText(data.scannedAt)}');
    final muted = TextStyle(color: Theme.of(context).colorScheme.onSurfaceVariant);

    return RefreshIndicator(
      onRefresh: reload,
      child: ListView(
        physics: const AlwaysScrollableScrollPhysics(),
        padding: const EdgeInsets.fromLTRB(12, 4, 12, 24),
        children: [
          if (_busy) const LinearProgressIndicator(minHeight: 3),
          if (error != null) Padding(padding: const EdgeInsets.only(top: 8), child: StaleBanner(message: error, onRetry: reload)),
          Padding(
            padding: const EdgeInsets.fromLTRB(4, 4, 0, 0),
            child: Row(
              children: [
                Expanded(
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      Text('${plural(all.length, 'device', 'devices')} · $online online', style: muted),
                      Text(scanned, style: muted.copyWith(fontSize: 12, height: 16 / 12)),
                    ],
                  ),
                ),
                TextButton.icon(
                  onPressed: _busy ? null : () => _change('scan', null, ''),
                  icon: const Icon(Icons.refresh, size: 20),
                  label: const Text('Scan now'),
                ),
              ],
            ),
          ),
          SingleChildScrollView(
            scrollDirection: Axis.horizontal,
            padding: const EdgeInsets.symmetric(vertical: 6),
            child: Row(
              children: [
                _chip(_Filter.all, 'All', all.length),
                _chip(_Filter.si, 'SI Remote', all.where(m.hasSi).length),
                _chip(_Filter.noSi, 'No SI Remote', all.where(m.noSi).length),
                _chip(_Filter.fresh, 'New', all.where((NetDevice d) => d.isNew).length),
                _chip(_Filter.offline, 'Offline', all.length - online),
              ],
            ),
          ),
          if (all.length >= 12)
            Padding(
              padding: const EdgeInsets.only(bottom: 8),
              child: TextField(
                controller: _search,
                decoration: const InputDecoration(
                  prefixIcon: Icon(Icons.search),
                  hintText: 'Search devices',
                  border: OutlineInputBorder(),
                  isDense: true,
                ),
                onChanged: (_) => setState(() {}),
              ),
            ),
          if (all.isEmpty)
            const EmptyNote('The server has not found any devices yet. Press Scan now to look.')
          else if (shown.isEmpty)
            const EmptyNote('Nothing matches this filter.'),
          for (final d in shown) _tile(context, d, m.hasSi(d), m.noSi(d)),
          const HelpText(
            'The server scans its own network every few minutes, so only devices it can reach are listed. A laptop working from home appears under PCs, not here.',
            size: 13,
            padding: EdgeInsets.fromLTRB(4, 8, 4, 0),
          ),
        ],
      ),
    );
  }

  Widget _chip(_Filter f, String label, int n) {
    return Padding(
      padding: const EdgeInsets.only(right: 8),
      child: FilterChip(
        label: Text('$label $n'),
        selected: _filter == f,
        onSelected: (bool on) => setState(() => _filter = f),
      ),
    );
  }

  static int _ipValue(String ip) {
    final parts = ip.split('.');
    if (parts.length != 4) return 0x7fffffff;
    var v = 0;
    for (final p in parts) {
      final n = int.tryParse(p) ?? 0;
      v = v * 256 + n;
    }
    return v;
  }

  static IconData _icon(NetDevice d) {
    if (d.isServer) return Icons.dns;
    switch (d.type) {
      case 'pc':
        return Icons.computer;
      case 'server':
        return Icons.dns;
      case 'router':
        return Icons.router;
      case 'printer':
        return Icons.print;
      case 'camera':
        return Icons.videocam;
      case 'phone':
        return Icons.smartphone;
      default:
        return Icons.help_outline;
    }
  }

  /// [si]: has SI Remote; [missing]: a computer without it.
  Widget _tile(BuildContext context, NetDevice d, bool si, bool missing) {
    final scheme = Theme.of(context).colorScheme;
    final Color color;
    if (d.isServer) {
      color = scheme.primary;
    } else if (!d.online) {
      color = scheme.outline;
    } else if (si) {
      color = Tones.ok(context);
    } else if (d.isNew || missing) {
      color = Tones.warn(context);
    } else {
      color = scheme.onSurfaceVariant;
    }
    final String sub;
    if (!d.online) {
      sub = 'Offline · seen ${agoText(d.last)}';
    } else if (d.isNew) {
      sub = '${d.ip} · new today';
    } else {
      sub = d.maker.isEmpty ? d.ip : '${d.ip} · ${d.maker}';
    }
    Widget? pill;
    if (d.isServer) {
      pill = const Pill('This server', tone: Tone.blue);
    } else if (si) {
      pill = const Pill('SI Remote', tone: Tone.green);
    } else if (d.isNew) {
      pill = const Pill('New', tone: Tone.amber);
    } else if (missing) {
      pill = const Pill('Not installed', tone: Tone.amber);
    }
    final p = pill;
    return Card(
      margin: const EdgeInsets.only(bottom: 8),
      clipBehavior: Clip.antiAlias,
      child: InkWell(
        onTap: _busy ? null : () => _open(d, si, missing),
        child: ConstrainedBox(
          constraints: const BoxConstraints(minHeight: 72),
          child: Padding(
            padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 8),
            child: Row(
              children: [
                Icon(_icon(d), color: color),
                const SizedBox(width: 16),
                Expanded(
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    mainAxisSize: MainAxisSize.min,
                    children: [
                      Text(d.title, maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(fontSize: 16, height: 24 / 16)),
                      Text(sub, maxLines: 1, overflow: TextOverflow.ellipsis, style: TextStyle(fontSize: 14, height: 20 / 14, color: scheme.onSurfaceVariant)),
                    ],
                  ),
                ),
                if (p != null) ...[const SizedBox(width: 8), p],
              ],
            ),
          ),
        ),
      ),
    );
  }
}

/// Which devices have SI Remote: the server itself, and every device whose name is the name of a PC set up with
/// SI Remote (compared without case and domain, on the first 15 characters).
class _Merge {
  _Merge(List<Pc>? pcs)
      : _known = pcs != null,
        _installed = <String>{for (final p in pcs ?? const <Pc>[]) if (p.name.isNotEmpty) pcKey(p.name)};

  /// The PC list has loaded; before that nobody is called "Not installed".
  final bool _known;
  final Set<String> _installed;

  bool hasSi(NetDevice d) => d.isServer || (d.name.isNotEmpty && _installed.contains(pcKey(d.name)));

  /// A computer without SI Remote.
  bool noSi(NetDevice d) => _known && d.isComputer && !hasSi(d);

  bool pass(NetDevice d, _Filter f) {
    switch (f) {
      case _Filter.all:
        return true;
      case _Filter.si:
        return hasSi(d);
      case _Filter.noSi:
        return noSi(d);
      case _Filter.fresh:
        return d.isNew;
      case _Filter.offline:
        return !d.online;
    }
  }

  /// The order of the list: this server, PCs with SI Remote, PCs without, new devices, offline ones, the rest.
  int rank(NetDevice d) {
    if (d.isServer) return 0;
    if (hasSi(d)) return 1;
    if (noSi(d) && d.online) return 2;
    if (d.isNew) return 3;
    if (!d.online) return 4;
    return 5;
  }
}

/// What the server knows about one device, with Mark as known and Remove from list.
class _DeviceSheet extends StatelessWidget {
  const _DeviceSheet({required this.device, required this.installed, required this.missing});

  final NetDevice device;
  final bool installed;

  /// A computer without SI Remote (false while the PC list is not known).
  final bool missing;

  @override
  Widget build(BuildContext context) {
    final d = device;
    final String si;
    if (d.isServer) {
      si = 'This server';
    } else if (installed) {
      si = 'Installed. Listed under PCs.';
    } else if (missing) {
      si = 'Not installed';
    } else if (d.isComputer) {
      si = '—'; // the list of PCs has not loaded yet
    } else {
      si = 'Not a computer';
    }
    final first = d.first;
    return SheetBody(
      title: d.title,
      content: [
        if (d.sub.isNotEmpty) Text(d.sub, style: TextStyle(color: Theme.of(context).colorScheme.onSurfaceVariant)),
        const SizedBox(height: 8),
        InfoRow(label: 'Address', value: d.ip.isEmpty ? '—' : d.ip, mono: true),
        InfoRow(label: 'MAC', value: d.mac.isEmpty ? '—' : d.mac, mono: true),
        InfoRow(label: 'Maker', value: d.maker.isEmpty ? 'Not listed' : d.maker),
        InfoRow(label: 'Type', value: d.typeText),
        InfoRow(label: 'First seen', value: first == null ? '—' : '${dayText(first)}, ${clock(first)}'),
        InfoRow(label: 'Last seen', value: d.online ? 'Online now' : agoText(d.last)),
        InfoRow(label: 'SI Remote', value: si),
        if (missing) ...[
          const SizedBox(height: 12),
          const NoteBox('Set this PC up with the client key to manage it from here: allow or block it, control its USB drives and see who uses it.'),
        ],
        if (d.isNew) ...[
          const SizedBox(height: 12),
          const NoteBox('First seen today. If you know this device, mark it as known. If not, check the router before anything else.'),
        ],
        const SizedBox(height: 8),
      ],
      actions: [
        TextButton(
          style: TextButton.styleFrom(foregroundColor: Theme.of(context).colorScheme.error),
          onPressed: () => Navigator.of(context).pop('forget'),
          child: const Text('Remove from list'),
        ),
        if (d.isNew) FilledButton(onPressed: () => Navigator.of(context).pop('known'), child: const Text('Mark as known')),
      ],
    );
  }
}
