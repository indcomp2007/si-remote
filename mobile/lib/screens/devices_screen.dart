import 'dart:async';

import 'package:flutter/material.dart';

import '../api.dart';
import '../config.dart';
import '../format.dart';
import '../models.dart';
import '../session.dart';
import '../theme.dart';
import '../widgets.dart';
import 'web_screen.dart';

/// Phones and PCs signed in to admin accounts: add one with a pairing code, remove one, sign this phone out.
class DevicesScreen extends StatefulWidget {
  const DevicesScreen({super.key, required this.session});

  final Session session;

  @override
  State<DevicesScreen> createState() => _DevicesScreenState();
}

class _DevicesScreenState extends State<DevicesScreen> {
  final TextEditingController _forEmail = TextEditingController();
  List<Device>? _devices;
  String? _error;
  bool _busy = false;
  PairCode? _code;
  int _left = 0;
  Timer? _tick;

  Session get _session => widget.session;

  @override
  void initState() {
    super.initState();
    _load();
  }

  @override
  void dispose() {
    _tick?.cancel();
    _forEmail.dispose();
    super.dispose();
  }

  Future<void> _load() async {
    final api = _session.api;
    if (api == null) return;
    try {
      final list = await api.devices(everyone: _session.isSuper);
      if (!mounted) return;
      setState(() {
        _devices = list;
        _error = null;
      });
    } on ApiException catch (e) {
      if (_session.handleError(e)) return;
      if (mounted) setState(() => _error = e.message);
    }
  }

  // ───────────── pairing codes ─────────────

  Future<void> _makeCode() async {
    final api = _session.api;
    if (api == null || _busy) return;
    final email = _session.isSuper ? _forEmail.text.trim() : '';
    setState(() => _busy = true);
    final code = await runApi<PairCode>(context, _session, () => api.newPairCode(email));
    if (!mounted) return;
    setState(() => _busy = false);
    if (code == null) return;
    _tick?.cancel();
    final until = DateTime.now().add(Duration(seconds: code.expiresIn));
    setState(() {
      _code = code;
      _left = code.expiresIn;
    });
    _tick = Timer.periodic(const Duration(seconds: 1), (Timer t) {
      if (!mounted) {
        t.cancel();
        return;
      }
      final left = until.difference(DateTime.now()).inSeconds;
      if (left <= 0) {
        t.cancel();
        setState(() {
          _code = null;
          _left = 0;
        });
      } else {
        setState(() => _left = left);
      }
    });
  }

  String get _countdown {
    final m = _left ~/ 60;
    final s = _left % 60;
    return '$m:${s.toString().padLeft(2, '0')}';
  }

  // ───────────── devices ─────────────

  Future<void> _revoke(Device d) async {
    if (d.current) {
      await _signOut();
      return;
    }
    final api = _session.api;
    if (api == null) return;
    final go = await confirm(
      context,
      title: 'Remove ${d.name}?',
      message: '${d.name} (${d.email}) is signed out at once and cannot use SI Remote until it is paired again with a new code.',
      confirmLabel: 'Remove',
      danger: true,
    );
    if (!go || !mounted) return;
    setState(() => _busy = true);
    final ok = await runApi<bool>(context, _session, () async {
      await api.revokeDevice(d.id);
      return true;
    });
    if (mounted) setState(() => _busy = false);
    if (ok == true && mounted) {
      showMessage(context, 'Device removed.');
      await _load();
    }
  }

  Future<void> _signOut() => signOutPhone(context, _session);

  /// The same admin window the Windows app shows (all servers), inside the app.
  Future<void> _openAdminWindow() async {
    final api = _session.api;
    final base = _session.login?.base;
    if (api == null || base == null || _busy) return;
    setState(() => _busy = true);
    final url = await runApi<String>(context, _session, () => api.ticketUrl('/a/'));
    if (mounted) setState(() => _busy = false);
    if (url == null || !mounted) return;
    await Navigator.of(context).push(
      MaterialPageRoute<void>(
        builder: (BuildContext ctx) => WebScreen(
          title: 'SI Remote · Admin',
          url: url,
          host: Uri.parse(base).host,
          onSignOut: () {
            if (mounted) _signOut();
          },
        ),
      ),
    );
  }

  // ───────────── screen ─────────────

  IconData _icon(String platform) {
    switch (platform) {
      case 'ios':
        return Icons.phone_iphone;
      case 'android':
        return Icons.phone_android;
      case 'windows':
        return Icons.desktop_windows;
      default:
        return Icons.devices_other;
    }
  }

  @override
  Widget build(BuildContext context) {
    return Scaffold(
      appBar: AppBar(
        title: const Text('Devices'),
        actions: [IconButton(tooltip: 'Refresh', icon: const Icon(Icons.refresh), onPressed: _load)],
      ),
      body: RefreshIndicator(
        onRefresh: _load,
        child: ListView(
          physics: const AlwaysScrollableScrollPhysics(),
          padding: const EdgeInsets.fromLTRB(12, 8, 12, 32),
          children: [
            if (_busy) const LinearProgressIndicator(minHeight: 3),
            _accountCard(),
            _heading('Add another device'),
            _pairCard(),
            _heading(_session.isSuper ? 'All paired devices' : 'Your paired devices'),
            ..._deviceCards(),
            _heading('More'),
            Card(
              child: ListTile(
                leading: const Icon(Icons.dashboard_outlined),
                title: const Text('Open the admin window'),
                subtitle: const Text('All your servers, in the same page as on Windows'),
                trailing: const Icon(Icons.chevron_right),
                onTap: _busy ? null : _openAdminWindow,
              ),
            ),
            const SizedBox(height: 12),
            OutlinedButton.icon(
              onPressed: _busy ? null : _signOut,
              style: OutlinedButton.styleFrom(foregroundColor: Theme.of(context).colorScheme.error),
              icon: const Icon(Icons.logout),
              label: const Padding(padding: EdgeInsets.symmetric(vertical: 8), child: Text('Sign out of this phone')),
            ),
          ],
        ),
      ),
    );
  }

  Widget _heading(String text) {
    return Padding(
      padding: const EdgeInsets.fromLTRB(4, 18, 4, 6),
      child: Text(text, style: Theme.of(context).textTheme.titleSmall),
    );
  }

  Widget _accountCard() {
    final scheme = Theme.of(context).colorScheme;
    final muted = TextStyle(color: scheme.onSurfaceVariant);
    return Card(
      child: Padding(
        padding: const EdgeInsets.all(16),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Text(_session.email, style: Theme.of(context).textTheme.titleMedium),
            const SizedBox(height: 4),
            Text(_session.isSuper ? 'Super-admin: all servers' : 'Admin: the servers assigned to you', style: muted),
            const SizedBox(height: 10),
            Text('SI Remote Admin $kAppVersion', style: muted.copyWith(fontSize: 12)),
          ],
        ),
      ),
    );
  }

  Widget _pairCard() {
    final scheme = Theme.of(context).colorScheme;
    final muted = TextStyle(color: scheme.onSurfaceVariant);
    final code = _code;
    return Card(
      child: Padding(
        padding: const EdgeInsets.all(16),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Text(
              'A pairing code signs one more phone or PC in. It works once and for 15 minutes. Type it on the new device where it asks for a pairing code.',
              style: muted,
            ),
            if (_session.isSuper) ...[
              const SizedBox(height: 12),
              TextField(
                controller: _forEmail,
                enabled: !_busy,
                keyboardType: TextInputType.emailAddress,
                autocorrect: false,
                decoration: const InputDecoration(
                  labelText: 'Admin email (leave empty for yourself)',
                  border: OutlineInputBorder(),
                  isDense: true,
                ),
              ),
            ],
            const SizedBox(height: 12),
            FilledButton.tonalIcon(
              onPressed: _busy ? null : _makeCode,
              icon: const Icon(Icons.pin),
              label: const Text('Make a pairing code'),
            ),
            if (code != null) ...[
              const SizedBox(height: 16),
              Center(child: SelectableText(code.code, style: kMono.copyWith(fontSize: 30, letterSpacing: 4, fontWeight: FontWeight.w700))),
              const SizedBox(height: 4),
              Center(child: Text('For ${code.email} · expires in $_countdown', style: muted)),
              Center(
                child: TextButton.icon(
                  onPressed: () => copyText(context, code.code, 'Pairing code copied.'),
                  icon: const Icon(Icons.copy, size: 18),
                  label: const Text('Copy code'),
                ),
              ),
            ],
          ],
        ),
      ),
    );
  }

  List<Widget> _deviceCards() {
    final list = _devices;
    if (list == null) {
      if (_error != null) return [ErrorBox(message: _error!, onRetry: _load)];
      return [const Padding(padding: EdgeInsets.all(24), child: Center(child: CircularProgressIndicator()))];
    }
    if (list.isEmpty) return [const EmptyNote('No devices are paired yet.')];
    final scheme = Theme.of(context).colorScheme;
    return [
      for (final d in list)
        Card(
          margin: const EdgeInsets.symmetric(vertical: 4),
          child: ListTile(
            leading: Icon(_icon(d.platform)),
            title: Row(
              children: [
                Flexible(child: Text(d.name.isEmpty ? 'Device' : d.name, maxLines: 1, overflow: TextOverflow.ellipsis)),
                if (d.current) ...[
                  const SizedBox(width: 8),
                  StatusPill(text: 'This phone', color: scheme.primary),
                ],
              ],
            ),
            subtitle: Text(
              [
                if (_session.isSuper && d.email.isNotEmpty) d.email,
                'paired ${when(d.createdAt)}',
                'last used ${ago(d.lastSeen)}',
                if (d.pairedBy.isNotEmpty && d.pairedBy != d.email) 'code from ${d.pairedBy}',
              ].join(' · '),
              style: TextStyle(color: scheme.onSurfaceVariant, fontSize: 13),
            ),
            isThreeLine: true,
            trailing: IconButton(
              tooltip: d.current ? 'Sign out' : 'Remove device',
              icon: Icon(d.current ? Icons.logout : Icons.delete_outline),
              onPressed: _busy ? null : () => _revoke(d),
            ),
          ),
        ),
    ];
  }
}
