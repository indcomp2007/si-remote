import 'package:flutter/material.dart';

import '../api.dart';
import '../format.dart';
import '../models.dart';
import '../session.dart';
import '../theme.dart';
import '../widgets.dart';
import 'approval_screen.dart';

/// New servers waiting for a super-admin to approve them, and setups that were approved but never finished.
class ApprovalsScreen extends StatefulWidget {
  const ApprovalsScreen({super.key, required this.session, required this.onCount});

  final Session session;

  /// Told how many requests are waiting, so the tab can show a number.
  final void Function(int count) onCount;

  @override
  State<ApprovalsScreen> createState() => _ApprovalsScreenState();
}

class _ApprovalsScreenState extends State<ApprovalsScreen> {
  List<PendingRequest>? _pending;
  List<SetupItem> _setups = <SetupItem>[];
  String? _error;
  bool _busy = false;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    final api = widget.session.api;
    if (api == null) return;
    try {
      final pending = await api.pending();
      final setups = await api.setups();
      if (!mounted) return;
      setState(() {
        _pending = pending;
        _setups = setups;
        _error = null;
      });
      widget.onCount(pending.length);
    } on ApiException catch (e) {
      if (widget.session.handleError(e)) return;
      if (mounted) setState(() => _error = e.message);
    }
  }

  Future<void> _review(PendingRequest r) async {
    await Navigator.of(context).push(
      MaterialPageRoute<void>(builder: (BuildContext ctx) => ApprovalScreen(session: widget.session, id: r.id)),
    );
    if (mounted) await _load();
  }

  Future<void> _discard(SetupItem item) async {
    final go = await confirm(
      context,
      title: 'Discard this setup?',
      message: '${item.label.isEmpty ? item.id : item.label} did not finish installing. Discarding deletes the address and sign-in rules that were made for it. Run Server Setup on that server again afterwards.',
      confirmLabel: 'Discard',
      danger: true,
    );
    if (!go || !mounted) return;
    final api = widget.session.api;
    if (api == null) return;
    setState(() => _busy = true);
    final done = await runApi<bool>(context, widget.session, () async {
      await api.discardSetup(item.id);
      return true;
    });
    if (mounted) setState(() => _busy = false);
    if (done == true && mounted) {
      showMessage(context, 'The setup was discarded.');
      await _load();
    }
  }

  Future<void> _importLegacy() async {
    final api = widget.session.api;
    if (api == null) return;
    setState(() => _busy = true);
    final added = await runApi<int>(context, widget.session, () => api.importLegacy());
    if (mounted) setState(() => _busy = false);
    if (added == null || !mounted) return;
    showMessage(context, added == 0 ? 'There were no old servers to add.' : 'Added ${plural(added, 'old server', 'old servers')} to the list.');
  }

  @override
  Widget build(BuildContext context) {
    return Scaffold(
      appBar: AppBar(
        title: const Text('Requests'),
        actions: [
          IconButton(tooltip: 'Refresh', icon: const Icon(Icons.refresh), onPressed: _load),
          PopupMenuButton<String>(
            tooltip: 'More',
            enabled: !_busy,
            onSelected: (String v) => _importLegacy(),
            itemBuilder: (BuildContext context) => const <PopupMenuEntry<String>>[
              PopupMenuItem<String>(value: 'import', child: Text('Import old servers')),
            ],
          ),
        ],
      ),
      body: _body(),
    );
  }

  Widget _body() {
    final pending = _pending;
    if (pending == null) {
      if (_error != null) return ErrorBox(message: _error!, onRetry: _load);
      return const Center(child: CircularProgressIndicator());
    }
    final muted = TextStyle(color: Theme.of(context).colorScheme.onSurfaceVariant);
    return RefreshIndicator(
      onRefresh: _load,
      child: ListView(
        physics: const AlwaysScrollableScrollPhysics(),
        padding: const EdgeInsets.fromLTRB(12, 8, 12, 24),
        children: [
          if (_busy) const LinearProgressIndicator(minHeight: 3),
          if (pending.isEmpty && _setups.isEmpty) const EmptyNote('No new servers are waiting for approval.'),
          if (pending.isNotEmpty) ...[
            _heading('Waiting for approval', pending.length),
            for (final r in pending) _pendingCard(r, muted),
          ],
          if (_setups.isNotEmpty) ...[
            _heading('Unfinished setups', _setups.length),
            Padding(
              padding: const EdgeInsets.fromLTRB(4, 0, 4, 6),
              child: Text(
                'Approved, but the server has not finished installing. If the server offers Retry, use that; otherwise discard the setup here and run Server Setup again.',
                style: muted,
              ),
            ),
            for (final item in _setups) _setupCard(item, muted),
          ],
        ],
      ),
    );
  }

  Widget _heading(String text, int count) {
    return Padding(
      padding: const EdgeInsets.fromLTRB(4, 14, 4, 6),
      child: Row(
        children: [
          Text(text, style: Theme.of(context).textTheme.titleSmall),
          const SizedBox(width: 8),
          Text('$count', style: TextStyle(color: Theme.of(context).colorScheme.onSurfaceVariant)),
        ],
      ),
    );
  }

  Widget _pendingCard(PendingRequest r, TextStyle muted) {
    final lines = <String>[
      if (r.computer.isNotEmpty) r.computer,
      if (r.ip.isNotEmpty) 'Public IP ${r.ip}',
      'Sent ${ago(r.created)}',
    ];
    return Card(
      margin: const EdgeInsets.symmetric(vertical: 4),
      child: ListTile(
        leading: Icon(Icons.dns, color: Tones.warn(context)),
        title: Text(r.label.isEmpty ? r.id : r.label, maxLines: 1, overflow: TextOverflow.ellipsis),
        subtitle: Text(lines.join(' · '), style: muted.copyWith(fontSize: 13)),
        trailing: const Icon(Icons.chevron_right),
        onTap: _busy ? null : () => _review(r),
      ),
    );
  }

  Widget _setupCard(SetupItem item, TextStyle muted) {
    final failed = item.failed;
    return Card(
      margin: const EdgeInsets.symmetric(vertical: 4),
      child: Padding(
        padding: const EdgeInsets.all(14),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Row(
              children: [
                Expanded(
                  child: Text(
                    item.label.isEmpty ? item.id : item.label,
                    maxLines: 1,
                    overflow: TextOverflow.ellipsis,
                    style: Theme.of(context).textTheme.titleMedium,
                  ),
                ),
                StatusPill(text: failed ? 'Failed' : 'Installing', color: failed ? Tones.bad(context) : Tones.warn(context)),
              ],
            ),
            const SizedBox(height: 4),
            Text(
              [
                if (item.computer.isNotEmpty) item.computer,
                if (item.hostname.isNotEmpty) item.hostname,
                'approved ${ago(item.approvedAt)}${item.approvedBy.isEmpty ? '' : ' by ${item.approvedBy}'}',
              ].join(' · '),
              style: muted.copyWith(fontSize: 13),
            ),
            if (failed && item.error.isNotEmpty) ...[
              const SizedBox(height: 6),
              Text(item.error, style: TextStyle(color: Tones.bad(context), fontSize: 13)),
            ],
            Align(
              alignment: Alignment.centerRight,
              child: TextButton(
                onPressed: _busy ? null : () => _discard(item),
                style: TextButton.styleFrom(foregroundColor: Theme.of(context).colorScheme.error),
                child: const Text('Discard'),
              ),
            ),
          ],
        ),
      ),
    );
  }
}
