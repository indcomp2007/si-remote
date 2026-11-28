import 'package:flutter/material.dart';

import '../api.dart';
import '../models.dart';
import '../session.dart';
import '../widgets.dart';
import 'server_tabs.dart';

/// The service-wide activity log (super-admins only): who added, blocked, approved or removed what.
class ActivityScreen extends StatefulWidget {
  const ActivityScreen({super.key, required this.session});

  final Session session;

  @override
  State<ActivityScreen> createState() => _ActivityScreenState();
}

class _ActivityScreenState extends State<ActivityScreen> {
  final TextEditingController _search = TextEditingController();
  List<AuditLine>? _lines;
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

  Future<void> _load() async {
    final api = widget.session.api;
    if (api == null) return;
    try {
      final list = await api.audit();
      if (!mounted) return;
      setState(() {
        _lines = list;
        _error = null;
      });
    } on ApiException catch (e) {
      if (widget.session.handleError(e)) return;
      if (mounted) setState(() => _error = e.message);
    }
  }

  @override
  Widget build(BuildContext context) {
    final lines = _lines;
    return Scaffold(
      appBar: AppBar(
        title: const Text('Activity'),
        actions: [IconButton(tooltip: 'Refresh', icon: const Icon(Icons.refresh), onPressed: _load)],
      ),
      body: lines == null
          ? (_error != null ? ErrorBox(message: _error!, onRetry: _load) : const Center(child: CircularProgressIndicator()))
          : _list(lines),
    );
  }

  Widget _list(List<AuditLine> lines) {
    final q = _search.text.trim().toLowerCase();
    final shown = q.isEmpty
        ? lines
        : lines.where((AuditLine l) => '${l.action} ${l.detail} ${l.actor} ${l.sub}'.toLowerCase().contains(q)).toList();
    return RefreshIndicator(
      onRefresh: _load,
      child: ListView.builder(
        physics: const AlwaysScrollableScrollPhysics(),
        itemCount: shown.length + 1,
        itemBuilder: (BuildContext context, int index) {
          if (index == 0) {
            return Padding(
              padding: const EdgeInsets.fromLTRB(12, 8, 12, 8),
              child: TextField(
                controller: _search,
                decoration: const InputDecoration(
                  prefixIcon: Icon(Icons.search),
                  hintText: 'Search the log',
                  border: OutlineInputBorder(),
                  isDense: true,
                ),
                onChanged: (_) => setState(() {}),
              ),
            );
          }
          return Column(
            children: [
              AuditTile(line: shown[index - 1], showServer: true),
              const Divider(height: 1),
            ],
          );
        },
      ),
    );
  }
}
