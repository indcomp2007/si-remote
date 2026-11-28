import 'package:flutter/material.dart';

import '../api.dart';
import '../format.dart';
import '../models.dart';
import '../poller.dart';
import '../session.dart';
import '../theme.dart';
import '../widgets.dart';
import 'person_screen.dart';

/// The Windows accounts that sign in with Remote Desktop (boards P4 and P4c). Tap one to choose what they see;
/// the app bar's "Add a person" adds one. Loads when it is shown and after changes; it does not poll.
class UsersTab extends StatefulWidget {
  const UsersTab({super.key, required this.session, required this.server, required this.pcs, required this.visible});

  final Session session;
  final Server server;

  /// The PCs set up with SI Remote for this server (offered under Allowed PCs).
  final List<Pc> pcs;
  final bool visible;

  @override
  State<UsersTab> createState() => UsersTabState();
}

class UsersTabState extends State<UsersTab> with AutomaticKeepAliveClientMixin<UsersTab> implements Reloadable {
  AccountsState? _data;
  String? _error;
  bool _needsUpdate = false;
  bool _loading = false;

  @override
  bool get wantKeepAlive => true;

  @override
  void initState() {
    super.initState();
    _needsUpdate = widget.server.needs16 || !widget.server.relay;
    if (widget.visible) _show();
  }

  @override
  void didUpdateWidget(covariant UsersTab oldWidget) {
    super.didUpdateWidget(oldWidget);
    if (oldWidget.server.needs16 && !widget.server.needs16 && widget.server.relay) _needsUpdate = false;
    if (widget.visible && !oldWidget.visible) _show();
  }

  void _show() {
    if (!_needsUpdate && !widget.server.legacy) _fetch();
  }

  @override
  Future<void> reload() => _fetch();

  Future<void> _fetch() async {
    final api = widget.session.api;
    if (api == null || _loading || widget.server.legacy) return;
    _loading = true;
    try {
      final d = await api.accounts(widget.server.sub);
      if (!mounted) return;
      setState(() {
        _data = d;
        _error = null;
        _needsUpdate = false;
      });
    } on NeedsUpdateException {
      if (mounted) setState(() => _needsUpdate = true);
    } on ApiException catch (e) {
      if (widget.session.handleError(e)) return;
      if (mounted) setState(() => _error = e.message);
    } finally {
      _loading = false;
    }
  }

  /// The app bar's "Add a person" (board P4c).
  Future<void> addPerson() async {
    if (widget.server.legacy || _needsUpdate) {
      showMessage(context, kNeedsUpdate, error: true);
      return;
    }
    final added = await showSheet<AddedPerson>(
      context,
      (BuildContext ctx) => AddPersonSheet(session: widget.session, sub: widget.server.sub, domain: _data?.domain),
    );
    if (added == null || !mounted) return;
    showMessage(context, '${shortAccount(added.account)} was added. Choose what they can use, then save.');
    await _fetch();
    if (!mounted) return;
    final data = _data;
    if (data == null) return;
    final person = _find(data, added.account) ?? added.person;
    if (person != null) await _openPerson(person);
  }

  static Account? _find(AccountsState data, String typed) {
    final full = typed.trim().toLowerCase();
    final short = shortAccount(typed).toLowerCase();
    for (final a in data.accounts) {
      if (a.account.toLowerCase() == full || a.name.toLowerCase() == short) return a;
    }
    return null;
  }

  Future<void> _openPerson(Account a) async {
    final data = _data;
    if (data == null) return;
    await Navigator.of(context).push(
      MaterialPageRoute<void>(
        builder: (BuildContext ctx) => PersonScreen(session: widget.session, server: widget.server, account: a, info: data, pcs: widget.pcs),
      ),
    );
    // The tab loads again by itself when it shows again.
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
    if (widget.server.legacy) return _scroll(const <Widget>[EmptyNote('This server was set up with version 1. Run the new Server Setup on it first.')]);
    if (_needsUpdate) return _scroll(<Widget>[NeedsUpdateBox(onRetry: reload)]);
    final data = _data;
    final error = _error;
    if (data == null) {
      if (error != null) return _scroll(<Widget>[ErrorBox(message: error, onRetry: reload)]);
      return const Center(child: CircularProgressIndicator());
    }
    final people = List<Account>.of(data.accounts)..sort((Account a, Account b) => a.name.toLowerCase().compareTo(b.name.toLowerCase()));
    return RefreshIndicator(
      onRefresh: reload,
      child: ListView(
        physics: const AlwaysScrollableScrollPhysics(),
        padding: const EdgeInsets.fromLTRB(12, 12, 12, 24),
        children: [
          if (error != null) StaleBanner(message: error, onRetry: reload),
          if (people.isEmpty) const EmptyNote('No one has signed in to this server yet. Use “Add a person” at the top to choose what someone can use.'),
          for (final a in people) _tile(context, data, a),
          const HelpText(
            'Shows people who have signed in or are in Remote Desktop Users.',
            size: 13,
            padding: EdgeInsets.fromLTRB(4, 4, 4, 0),
          ),
        ],
      ),
    );
  }

  Widget _tile(BuildContext context, AccountsState data, Account a) {
    final scheme = Theme.of(context).colorScheme;
    final String line;
    if (a.isAdmin) {
      line = 'Administrator · always full access';
    } else if (!a.rule.workspace) {
      line = 'Full desktop';
    } else {
      final apps = a.rule.tiles.where((String id) => data.workspace.app(id) != null).length;
      line = 'Workspace · ${plural(apps, 'app', 'apps')} · ${plural(a.rule.folders.length, 'folder', 'folders')}';
    }
    return Card(
      margin: const EdgeInsets.only(bottom: 8),
      clipBehavior: Clip.antiAlias,
      child: InkWell(
        onTap: () => _openPerson(a),
        child: ConstrainedBox(
          constraints: const BoxConstraints(minHeight: 72),
          child: Padding(
            padding: const EdgeInsets.fromLTRB(16, 8, 8, 8),
            child: Row(
              children: [
                Avatar(a.name, icon: a.isAdmin ? Icons.lock_outline : null),
                const SizedBox(width: 16),
                Expanded(
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    mainAxisSize: MainAxisSize.min,
                    children: [
                      Text(a.name, maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(fontSize: 16, height: 24 / 16)),
                      Text(line, maxLines: 1, overflow: TextOverflow.ellipsis, style: TextStyle(fontSize: 14, height: 20 / 14, color: scheme.onSurfaceVariant)),
                    ],
                  ),
                ),
              ],
            ),
          ),
        ),
      ),
    );
  }
}

/// "DOMAIN\name" -> "name".
String shortAccount(String account) {
  final t = account.trim();
  final i = t.lastIndexOf('\\');
  return i >= 0 ? t.substring(i + 1) : t;
}

/// What the add-person sheet gives back: the account as typed, and the person when the server sent them back.
class AddedPerson {
  const AddedPerson(this.account, this.person);

  final String account;
  final Account? person;
}

/// Board P4c: type a Windows account or pick someone the server already knows about.
class AddPersonSheet extends StatefulWidget {
  const AddPersonSheet({super.key, required this.session, required this.sub, required this.domain});

  final Session session;
  final String sub;
  final DomainInfo? domain;

  @override
  State<AddPersonSheet> createState() => _AddPersonSheetState();
}

class _AddPersonSheetState extends State<AddPersonSheet> {
  final TextEditingController _name = TextEditingController();
  List<Suggestion>? _suggestions;
  bool _busy = false;
  String? _error;

  @override
  void initState() {
    super.initState();
    _loadSuggestions();
  }

  @override
  void dispose() {
    _name.dispose();
    super.dispose();
  }

  Future<void> _loadSuggestions() async {
    final api = widget.session.api;
    if (api == null) return;
    try {
      final s = await api.accounts(widget.sub, suggest: true);
      if (mounted) setState(() => _suggestions = s.suggestions);
    } on ApiException catch (e) {
      if (widget.session.handleError(e)) return;
      if (mounted) setState(() => _suggestions = const <Suggestion>[]);
    }
  }

  Future<void> _add() async {
    final name = _name.text.trim();
    final api = widget.session.api;
    if (api == null || name.isEmpty || _busy) return;
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      final person = await api.addAccount(widget.sub, name);
      if (!mounted) return;
      Navigator.of(context).pop(AddedPerson(name, person));
    } on ApiException catch (e) {
      if (widget.session.handleError(e)) return;
      if (mounted) {
        setState(() {
          _busy = false;
          _error = e.message;
        });
      }
    }
  }

  void _pick(Suggestion s) {
    setState(() {
      _name.text = s.account;
      _error = null;
    });
  }

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    final muted = TextStyle(fontSize: 13, height: 18 / 13, color: scheme.onSurfaceVariant);
    final typed = _name.text.trim();
    final list = _suggestions;
    final known = list != null && list.any((Suggestion s) => s.account.toLowerCase() == typed.toLowerCase());
    final d = widget.domain;
    final hint = d != null && d.joined && d.name.isNotEmpty ? '${d.name}\\name' : 'name';
    return SheetBody(
      title: 'Add a person',
      content: [
        const SizedBox(height: 6),
        TextField(
          controller: _name,
          enabled: !_busy,
          autofocus: true,
          autocorrect: false,
          enableSuggestions: false,
          decoration: InputDecoration(labelText: 'Windows account', hintText: hint, border: const OutlineInputBorder(), errorText: _error, errorMaxLines: 3),
          onChanged: (_) => setState(() => _error = null),
          onSubmitted: (_) => _add(),
        ),
        if (typed.isNotEmpty && _error == null)
          Padding(
            padding: const EdgeInsets.fromLTRB(16, 6, 16, 0),
            child: Text(
              known
                  ? 'Account found. It starts as an SI Remote workspace with no apps and no folders.'
                  : 'It starts as an SI Remote workspace with no apps and no folders. SI Remote checks the account when you add it.',
              style: TextStyle(fontSize: 12, height: 16 / 12, color: known ? ToneColors.of(context, Tone.green).fore : scheme.onSurfaceVariant),
            ),
          ),
        Padding(
          padding: const EdgeInsets.fromLTRB(0, 16, 0, 4),
          child: Text(
            'People SI Remote already knows about',
            style: TextStyle(fontSize: 14, height: 20 / 14, fontWeight: FontWeight.w500, color: scheme.primary),
          ),
        ),
        ..._suggestionRows(context, muted),
        Padding(
          padding: const EdgeInsets.fromLTRB(0, 8, 0, 14),
          child: Text(
            'Type DOMAIN\\name for a domain account, or just the name for an account on this server. SI Remote never lists your whole directory.',
            style: muted,
          ),
        ),
      ],
      actions: [
        TextButton(onPressed: _busy ? null : () => Navigator.of(context).pop(), child: const Text('Cancel')),
        FilledButton(
          onPressed: _busy || typed.isEmpty ? null : _add,
          child: _busy
              ? const SizedBox(width: 20, height: 20, child: CircularProgressIndicator(strokeWidth: 2.5))
              : const Text('Add person'),
        ),
      ],
    );
  }

  List<Widget> _suggestionRows(BuildContext context, TextStyle muted) {
    final list = _suggestions;
    if (list == null) {
      return const <Widget>[
        Padding(
          padding: EdgeInsets.all(12),
          child: Center(child: SizedBox(width: 20, height: 20, child: CircularProgressIndicator(strokeWidth: 2.5))),
        ),
      ];
    }
    if (list.isEmpty) return <Widget>[Text('Nobody else has signed in to this server yet.', style: muted)];
    final rows = <Widget>[];
    for (var i = 0; i < list.length; i++) {
      final s = list[i];
      if (i > 0) rows.add(const RowDivider());
      rows.add(
        InkWell(
          onTap: _busy ? null : () => _pick(s),
          child: ConstrainedBox(
            constraints: const BoxConstraints(minHeight: 56),
            child: Padding(
              padding: const EdgeInsets.symmetric(vertical: 6),
              child: Row(
                children: [
                  Avatar(shortAccount(s.account), size: 36),
                  const SizedBox(width: 12),
                  Expanded(
                    child: Column(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      mainAxisSize: MainAxisSize.min,
                      children: [
                        Text(s.account, maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(fontSize: 16, height: 24 / 16)),
                        if (s.why.isNotEmpty) Text(s.why, maxLines: 1, overflow: TextOverflow.ellipsis, style: muted),
                      ],
                    ),
                  ),
                  if (s.tag.isNotEmpty) ...[
                    const SizedBox(width: 8),
                    Pill(s.tag == 'Remote Desktop Users' ? 'RDP users' : s.tag),
                  ],
                ],
              ),
            ),
          ),
        ),
      );
    }
    return rows;
  }
}
