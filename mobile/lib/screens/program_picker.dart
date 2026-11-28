import 'package:flutter/material.dart';

import '../api.dart';
import '../format.dart';
import '../models.dart';
import '../session.dart';
import '../widgets.dart';

/// "Add a program…": the programs in the server's Start menu. Returns the one chosen, or null.
class ProgramPickerScreen extends StatefulWidget {
  const ProgramPickerScreen({super.key, required this.session, required this.server, required this.personName, required this.offered});

  final Session session;
  final Server server;
  final String personName;

  /// Paths (lower case) of the programs the server already offers.
  final Set<String> offered;

  @override
  State<ProgramPickerScreen> createState() => _ProgramPickerScreenState();
}

class _ProgramPickerScreenState extends State<ProgramPickerScreen> {
  final TextEditingController _search = TextEditingController();
  List<AppChoice>? _apps;
  String? _error;

  @override
  void initState() {
    super.initState();
    _load();
  }

  @override
  void dispose() {
    _search.dispose();
    super.dispose();
  }

  void _retry() {
    setState(() => _error = null);
    _load();
  }

  Future<void> _load() async {
    final api = widget.session.api;
    if (api == null) return;
    try {
      final list = await api.apps(widget.server.sub);
      if (mounted) setState(() => _apps = list);
    } on ApiException catch (e) {
      if (widget.session.handleError(e)) return;
      if (mounted) setState(() => _error = e.message);
    }
  }

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    final muted = TextStyle(color: scheme.onSurfaceVariant);
    final apps = _apps;
    final error = _error;
    Widget body;
    if (apps == null) {
      body = error != null ? ErrorBox(message: error, onRetry: _retry) : const Center(child: CircularProgressIndicator());
    } else {
      final q = _search.text.trim().toLowerCase();
      final shown = q.isEmpty ? apps : apps.where((AppChoice a) => '${a.name} ${a.sub}'.toLowerCase().contains(q)).toList();
      body = ListView(
        padding: const EdgeInsets.only(bottom: 24),
        children: [
          if (shown.isEmpty) const EmptyNote('Nothing matches your search.'),
          for (final a in shown)
            ListTile(
              leading: Container(
                width: 36,
                height: 36,
                alignment: Alignment.center,
                decoration: BoxDecoration(color: scheme.primaryContainer, borderRadius: BorderRadius.circular(8)),
                child: Text(
                  a.ini.isNotEmpty ? a.ini : tileLetters(a.name),
                  style: TextStyle(fontSize: 12, fontWeight: FontWeight.w700, color: scheme.onPrimaryContainer),
                ),
              ),
              title: Text(a.name.isEmpty ? a.path : a.name, maxLines: 1, overflow: TextOverflow.ellipsis),
              subtitle: Text(a.sub.isEmpty ? a.path : a.sub, maxLines: 1, overflow: TextOverflow.ellipsis),
              trailing: widget.offered.contains(a.path.toLowerCase()) ? const Pill('Offered') : null,
              onTap: () => Navigator.of(context).pop(a),
            ),
        ],
      );
    }
    return Scaffold(
      appBar: AppBar(title: const Text('Add a program')),
      body: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Padding(
            padding: const EdgeInsets.fromLTRB(16, 8, 16, 4),
            child: Text(
              'Programs from the server’s Start menu. The one you choose can then be offered to every workspace user on this server, and is turned on for ${widget.personName}.',
              style: muted,
            ),
          ),
          Padding(
            padding: const EdgeInsets.fromLTRB(12, 8, 12, 8),
            child: TextField(
              controller: _search,
              decoration: const InputDecoration(
                prefixIcon: Icon(Icons.search),
                hintText: 'Search programs',
                border: OutlineInputBorder(),
                isDense: true,
              ),
              onChanged: (_) => setState(() {}),
            ),
          ),
          Expanded(child: body),
        ],
      ),
    );
  }
}
