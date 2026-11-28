import 'package:flutter/material.dart';
import 'package:flutter/services.dart';

import '../api.dart';
import '../format.dart';
import '../models.dart';
import '../session.dart';
import '../theme.dart';
import '../widgets.dart';

/// Review one new server and approve or reject it. Approving needs the 6-digit code shown on the server's own screen,
/// which proves the person approving is the person who started the setup.
class ApprovalScreen extends StatefulWidget {
  const ApprovalScreen({super.key, required this.session, required this.id});

  final Session session;
  final String id;

  @override
  State<ApprovalScreen> createState() => _ApprovalScreenState();
}

class _ApprovalScreenState extends State<ApprovalScreen> {
  final TextEditingController _code = TextEditingController();
  ApprovalInfo? _info;
  String? _error;
  String? _result;
  bool _busy = false;

  @override
  void initState() {
    super.initState();
    _load();
  }

  @override
  void dispose() {
    _code.dispose();
    super.dispose();
  }

  Future<void> _load() async {
    final api = widget.session.api;
    if (api == null) return;
    try {
      final info = await api.approvalInfo(widget.id);
      if (!mounted) return;
      setState(() {
        _info = info;
        _error = null;
      });
    } on ApiException catch (e) {
      if (widget.session.handleError(e)) return;
      if (mounted) setState(() => _error = e.message);
    }
  }

  bool get _codeReady => _code.text.replaceAll(RegExp(r'[^0-9]'), '').length == 6;

  Future<void> _decide(String action) async {
    final api = widget.session.api;
    if (api == null || _busy) return;
    if (action == 'reject') {
      final go = await confirm(
        context,
        title: 'Reject this request?',
        message: 'Nothing is created. The server is told the request was rejected and has to run Server Setup again.',
        confirmLabel: 'Reject',
        danger: true,
      );
      if (!go || !mounted) return;
    }
    final code = _code.text.replaceAll(RegExp(r'[^0-9]'), '');
    setState(() => _busy = true);
    final status = await runApi<String>(context, widget.session, () => api.decide(widget.id, action, code));
    if (!mounted) return;
    setState(() => _busy = false);
    if (status == null) {
      // The message already told what went wrong (for example a wrong code); show how many tries are left.
      await _load();
      return;
    }
    setState(() => _result = status == 'rejected'
        ? 'Rejected. Nothing was created.'
        : 'Approved. The server is finishing its setup now. It appears in the Servers list once it reports in.');
  }

  @override
  Widget build(BuildContext context) {
    return Scaffold(
      appBar: AppBar(title: Text('Request ${widget.id}')),
      body: _body(),
    );
  }

  Widget _body() {
    final info = _info;
    if (info == null) {
      if (_error != null) return ErrorBox(message: _error!, onRetry: _load);
      return const Center(child: CircularProgressIndicator());
    }
    final scheme = Theme.of(context).colorScheme;
    final muted = TextStyle(color: scheme.onSurfaceVariant);
    final result = _result;
    return ListView(
      padding: const EdgeInsets.all(16),
      children: [
        Card(
          child: Padding(
            padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 10),
            child: Column(
              children: [
                InfoRow(label: 'Name', value: info.label.isEmpty ? '—' : info.label),
                InfoRow(label: 'Computer', value: info.computer.isEmpty ? '—' : info.computer),
                InfoRow(label: 'Public IP', value: info.ip.isEmpty ? '—' : info.ip, mono: true),
                InfoRow(label: 'Remote Desktop port', value: info.port == 0 ? '—' : '${info.port}', mono: true),
                InfoRow(label: 'Address asked for', value: info.name.isEmpty ? 'a random one' : info.name, mono: true),
                InfoRow(label: 'Dashboard', value: info.monitor ? 'Yes' : 'No'),
                InfoRow(label: 'Sent', value: ago(info.created)),
                InfoRow(label: 'State', value: info.status.isEmpty ? '—' : info.status),
              ],
            ),
          ),
        ),
        const SizedBox(height: 16),
        if (result != null)
          Card(
            color: scheme.secondaryContainer,
            child: Padding(
              padding: const EdgeInsets.all(16),
              child: Text(result, style: TextStyle(color: scheme.onSecondaryContainer)),
            ),
          )
        else if (!info.pending)
          Card(
            child: Padding(
              padding: const EdgeInsets.all(16),
              child: Text(
                'This request is already ${info.status}${info.approvedBy.isEmpty ? '' : ' (handled by ${info.approvedBy})'}.'
                '${info.error.isEmpty ? '' : '\n\n${info.error}'}',
              ),
            ),
          )
        else ...[
          Text('Approve only if you or a colleague started this setup. Nothing is created until you approve.', style: muted),
          const SizedBox(height: 16),
          Text('Code shown on the server screen', style: Theme.of(context).textTheme.labelLarge),
          const SizedBox(height: 8),
          TextField(
            controller: _code,
            enabled: !_busy,
            textAlign: TextAlign.center,
            keyboardType: TextInputType.number,
            inputFormatters: [FilteringTextInputFormatter.digitsOnly, LengthLimitingTextInputFormatter(6)],
            style: kMono.copyWith(fontSize: 26, letterSpacing: 6, fontWeight: FontWeight.w600),
            decoration: const InputDecoration(hintText: '000000', border: OutlineInputBorder()),
            onChanged: (_) => setState(() {}),
            onSubmitted: (_) {
              if (_codeReady) _decide('approve');
            },
          ),
          const SizedBox(height: 6),
          Text('Read it from the SI Remote Server Setup window on that server. ${plural(info.triesLeft, 'attempt', 'attempts')} left.', style: muted),
          const SizedBox(height: 16),
          FilledButton(
            onPressed: _busy || !_codeReady ? null : () => _decide('approve'),
            child: Padding(
              padding: const EdgeInsets.symmetric(vertical: 8),
              child: _busy
                  ? const SizedBox(width: 20, height: 20, child: CircularProgressIndicator(strokeWidth: 2.5))
                  : const Text('Approve'),
            ),
          ),
          const SizedBox(height: 8),
          OutlinedButton(
            onPressed: _busy ? null : () => _decide('reject'),
            style: OutlinedButton.styleFrom(foregroundColor: scheme.error),
            child: const Padding(padding: EdgeInsets.symmetric(vertical: 8), child: Text('Reject')),
          ),
        ],
      ],
    );
  }
}
