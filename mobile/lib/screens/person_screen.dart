import 'package:flutter/material.dart';

import '../api.dart';
import '../format.dart';
import '../models.dart';
import '../session.dart';
import '../theme.dart';
import '../widgets.dart';
import 'clip_screen.dart';
import 'folder_picker.dart';
import 'hours_screen.dart';
import 'program_picker.dart';

/// The person being edited, shared by the access page (P4) and its sub-pages (When and where; Copy and paste).
/// Changes stay here until "Save changes"; then the whole rule is sent at once.
class PersonDraft extends ChangeNotifier {
  PersonDraft({required this.session, required this.server, required Account account, required AccountsState info, required this.pcs})
      : _account = account,
        _saved = account.rule,
        _rule = account.rule,
        _info = info;

  final Session session;
  final Server server;

  /// The PCs set up with SI Remote for this server.
  final List<Pc> pcs;
  Account _account;
  PersonRule _saved;
  PersonRule _rule;
  AccountsState _info;
  ServerDefaults? _defaults;
  bool _busy = false;
  bool _gone = false;
  String? _savedNote;
  bool _offerSignOut = false;

  Account get account => _account;
  PersonRule get rule => _rule;
  AccountsState get info => _info;

  /// Copy, paste, drives and printers for everyone on the server (null until known).
  ServerDefaults? get defaults => _defaults;
  bool get busy => _busy;
  bool get dirty => !_rule.sameAs(_saved);
  String get name => _account.name;

  /// After a save that changed what the workspace shows while the person is signed in.
  bool get offerSignOut => _offerSignOut && !dirty;

  void _notify() {
    if (!_gone) notifyListeners();
  }

  @override
  void dispose() {
    _gone = true;
    super.dispose();
  }

  void edit(PersonRule r) {
    _rule = r;
    _savedNote = null;
    _offerSignOut = false;
    _notify();
  }

  void discard() {
    _rule = _saved;
    _savedNote = null;
    _offerSignOut = false;
    _notify();
  }

  void setInfo(AccountsState value) {
    _info = value;
    _notify();
  }

  void setDefaults(ServerDefaults value) {
    _defaults = value;
    _notify();
  }

  /// The sentence in the save bar.
  String get barText {
    if (dirty) return 'You have unsaved changes.';
    final note = _savedNote;
    if (note != null) return note;
    return 'Changes apply the next time $name signs in.';
  }

  /// Sends the person's rule. Throws [ApiException] when the server refuses; its sentence says why.
  Future<void> save() async {
    final api = session.api;
    if (api == null || _busy) return;
    _busy = true;
    _notify();
    try {
      final before = _saved;
      final sent = _rule;
      final fresh = await api.saveAccount(server.sub, _account.key, sent);
      final updated = fresh ?? _account.withRule(sent);
      _account = updated;
      _saved = updated.rule;
      _rule = updated.rule;
      final lookChanged = before.look != sent.look;
      _offerSignOut = lookChanged && updated.now && updated.sessionId != null;
      if (!lookChanged) {
        _savedNote = 'Saved.';
      } else if (updated.now) {
        _savedNote = 'Saved. $name is signed in. The change applies when they sign in again.';
      } else {
        _savedNote = 'Saved. $name sees this the next time they sign in.';
      }
    } finally {
      _busy = false;
      _notify();
    }
  }

  /// Signs the person out after a 60-second warning, so that the saved change applies. Returns the server's sentence.
  Future<String> signOutNow() async {
    final api = session.api;
    final id = _account.sessionId;
    if (api == null || id == null) return '';
    final said = await api.session(server.sub, action: 'signout', sessionId: id, user: _account.user.isNotEmpty ? _account.user : name, reason: 'access');
    _offerSignOut = false;
    _savedNote = 'Saved. $name is being signed out so that the change applies.';
    _notify();
    return said;
  }
}

/// The bar at the bottom of the person pages: what happens with the changes, and Discard / Save changes / Sign out now.
class SaveBar extends StatelessWidget {
  const SaveBar({super.key, required this.draft});

  final PersonDraft draft;

  Future<void> _save(BuildContext context) async {
    final d = draft;
    final ok = await runApi<bool>(context, d.session, () async {
      await d.save();
      return true;
    });
    if (ok == true && context.mounted) showMessage(context, d.barText);
  }

  Future<void> _signOut(BuildContext context) async {
    final d = draft;
    final go = await confirm(
      context,
      title: 'Sign out ${d.name} now?',
      message: '${d.name} gets a 60-second warning to save their work, then is signed out so that the change applies.',
      confirmLabel: 'Sign out',
      danger: true,
    );
    if (!go || !context.mounted) return;
    final said = await runApi<String>(context, d.session, d.signOutNow);
    if (said != null && context.mounted) showMessage(context, said.isNotEmpty ? said : '${d.name} gets a 60-second warning, then is signed out.');
  }

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    final d = draft;
    return Container(
      decoration: BoxDecoration(
        color: scheme.surfaceContainer,
        boxShadow: const <BoxShadow>[BoxShadow(color: Color(0x1F000000), blurRadius: 8, offset: Offset(0, -2))],
      ),
      child: SafeArea(
        top: false,
        child: Padding(
          padding: const EdgeInsets.fromLTRB(16, 12, 16, 12),
          child: Row(
            children: [
              Expanded(child: Text(d.barText, style: TextStyle(fontSize: 12, height: 16 / 12, color: scheme.onSurfaceVariant))),
              const SizedBox(width: 12),
              if (d.dirty) ...[
                TextButton(onPressed: d.busy ? null : d.discard, child: const Text('Discard')),
                const SizedBox(width: 4),
              ],
              if (d.offerSignOut)
                OutlinedButton(onPressed: d.busy ? null : () => _signOut(context), child: const Text('Sign out now'))
              else
                FilledButton(onPressed: d.busy || !d.dirty ? null : () => _save(context), child: const Text('Save changes')),
            ],
          ),
        ),
      ),
    );
  }
}

/// "Copy out: text only · Paste in: everything · Printers: on" for the person's Copy and paste row.
String clipSummary(PersonDraft d) {
  final r = d.rule;
  final def = d.defaults;
  final parts = <String>[];
  if (d.info.overrides('clipboard')) {
    parts.add('Copy and paste: controlled by domain policy');
  } else {
    final out = r.copyOut ?? def?.copyOut;
    final into = r.pasteIn ?? def?.pasteIn;
    parts.add('Copy out: ${out == null ? 'as for everyone' : clipName(out).toLowerCase()}');
    parts.add('Paste in: ${into == null ? 'as for everyone' : clipName(into).toLowerCase()}');
  }
  if (def != null && !d.info.overrides('printers')) parts.add('Printers: ${def.printers ? 'on' : 'off'}');
  return parts.join(' · ');
}

/// Board P4: what one person sees and may use, on one scrolling page.
class PersonScreen extends StatefulWidget {
  const PersonScreen({super.key, required this.session, required this.server, required this.account, required this.info, required this.pcs});

  final Session session;
  final Server server;
  final Account account;
  final AccountsState info;
  final List<Pc> pcs;

  @override
  State<PersonScreen> createState() => _PersonScreenState();
}

class _PersonScreenState extends State<PersonScreen> {
  late final PersonDraft _draft = PersonDraft(
    session: widget.session,
    server: widget.server,
    account: widget.account,
    info: widget.info,
    pcs: widget.pcs,
  );

  static const List<String> _alwaysBlocked = <String>[
    'Task Manager',
    'Command Prompt',
    'PowerShell',
    'Run',
    'Registry Editor',
    'Control Panel',
    'Settings',
  ];

  @override
  void initState() {
    super.initState();
    _loadDefaults();
  }

  @override
  void dispose() {
    _draft.dispose();
    super.dispose();
  }

  Future<void> _loadDefaults() async {
    final api = widget.session.api;
    if (api == null) return;
    try {
      final d = await api.defaults(widget.server.sub);
      if (mounted) _draft.setDefaults(d);
    } on ApiException catch (e) {
      // Without them the copy-and-paste summary says "as for everyone".
      widget.session.handleError(e);
    }
  }

  /// Leaving with unsaved changes: Save / Discard / Cancel.
  Future<void> _leave() async {
    final d = _draft;
    if (d.busy) return;
    final choice = await showDialog<String>(
      context: context,
      builder: (BuildContext ctx) => AlertDialog(
        title: Text('Save changes to ${d.name}?'),
        content: const Text('You changed what this person can use and have not saved it yet.'),
        actions: [
          TextButton(onPressed: () => Navigator.of(ctx).pop(), child: const Text('Cancel')),
          TextButton(onPressed: () => Navigator.of(ctx).pop('discard'), child: const Text('Discard')),
          FilledButton(onPressed: () => Navigator.of(ctx).pop('save'), child: const Text('Save')),
        ],
      ),
    );
    if (!mounted || choice == null) return;
    if (choice == 'discard') {
      d.discard();
      Navigator.of(context).pop();
      return;
    }
    final ok = await runApi<bool>(context, widget.session, () async {
      await d.save();
      return true;
    });
    if (ok == true && mounted) Navigator.of(context).pop();
  }

  void _openHours({bool pcs = false}) {
    Navigator.of(context).push(MaterialPageRoute<void>(builder: (BuildContext ctx) => HoursScreen(draft: _draft, showPcs: pcs)));
  }

  void _openClip() {
    Navigator.of(context).push(MaterialPageRoute<void>(builder: (BuildContext ctx) => ClipScreen(draft: _draft)));
  }

  void _turnOn(String id) {
    final r = _draft.rule;
    if (r.tiles.contains(id)) return;
    _draft.edit(r.copyWith(tiles: <String>[...r.tiles, id]));
  }

  void _setTile(String id, bool on) {
    final r = _draft.rule;
    if (on) {
      if (r.tiles.length >= 40) {
        showMessage(context, 'A workspace can have at most 40 apps.', error: true);
        return;
      }
      _turnOn(id);
    } else {
      _draft.edit(r.copyWith(
        tiles: <String>[for (final t in r.tiles) if (t != id) t],
        openAtSignIn: r.openAtSignIn == id ? '' : r.openAtSignIn,
      ));
    }
  }

  Future<void> _addProgram() async {
    final d = _draft;
    final offered = <String>{for (final a in d.info.workspace.catalog) a.path.toLowerCase()};
    final choice = await Navigator.of(context).push<AppChoice>(
      MaterialPageRoute<AppChoice>(
        builder: (BuildContext ctx) => ProgramPickerScreen(session: widget.session, server: widget.server, personName: d.name, offered: offered),
      ),
    );
    if (choice == null || !mounted) return;
    final ws = d.info.workspace;
    CatalogApp? existing;
    for (final a in ws.catalog) {
      if (a.path.toLowerCase() == choice.path.toLowerCase()) {
        existing = a;
        break;
      }
    }
    if (existing != null) {
      // Already offered on this server: only this person's switch changes.
      if (d.rule.tiles.contains(existing.id)) {
        showMessage(context, '${existing.name} is already turned on for ${d.name}.');
      } else {
        _setTile(existing.id, true);
        showMessage(context, '${existing.name} is turned on for ${d.name}. Save changes to keep it.');
      }
      return;
    }
    if (ws.catalog.length >= 40) {
      showMessage(context, 'This server already offers 40 programs, the most a workspace can have.', error: true);
      return;
    }
    final label = choice.name.isEmpty ? 'Program' : (choice.name.length > 40 ? choice.name.substring(0, 40) : choice.name);
    final letters = choice.ini.isNotEmpty ? choice.ini : tileLetters(label);
    final app = CatalogApp(
      raw: const <String, dynamic>{},
      id: catalogIdFor(choice.id.isNotEmpty ? choice.id : label, ws.catalog),
      name: label,
      path: choice.path,
      args: '',
      ini: letters.length > 2 ? letters.substring(0, 2) : letters,
    );
    final next = ws.withCatalog(<CatalogApp>[...ws.catalog, app]);
    final api = widget.session.api;
    if (api == null) return;
    final ok = await runApi<bool>(context, widget.session, () async {
      await api.saveSettings(widget.server.sub, <String, dynamic>{'workspace': next.toJson()});
      return true;
    });
    if (ok != true || !mounted) return;
    d.setInfo(d.info.withWorkspace(next));
    _setTile(app.id, true);
    showMessage(context, '${app.name} can now be offered on this server, and is turned on for ${d.name}. Save changes to keep it.');
  }

  Future<void> _addFolder() async {
    final d = _draft;
    if (d.rule.folders.length >= 8) {
      showMessage(context, 'A person can have at most 8 folders.', error: true);
      return;
    }
    final picked = await Navigator.of(context).push<PickedFolder>(
      MaterialPageRoute<PickedFolder>(builder: (BuildContext ctx) => FolderPickerScreen(session: widget.session, server: widget.server)),
    );
    if (picked == null || !mounted) return;
    final r = d.rule;
    if (r.folders.any((FolderShare f) => f.path.toLowerCase() == picked.path.toLowerCase())) {
      showMessage(context, 'That folder is already one of ${d.name}’s drives.', error: true);
      return;
    }
    final used = <String>{for (final f in r.folders) f.letter, ...picked.driveLetters};
    final letters = <String>[
      for (var c = 'Z'.codeUnitAt(0); c >= 'D'.codeUnitAt(0); c--)
        if (!used.contains(String.fromCharCode(c))) String.fromCharCode(c),
    ];
    if (letters.isEmpty) {
      showMessage(context, 'There is no free drive letter left for ${d.name}.', error: true);
      return;
    }
    final share = await showSheet<FolderShare>(context, (BuildContext ctx) => FolderSheet(path: picked.path, letters: letters));
    if (share == null || !mounted) return;
    final now = d.rule;
    d.edit(now.copyWith(folders: <FolderShare>[...now.folders, share]));
  }

  void _setAccess(FolderShare f, String access) {
    final r = _draft.rule;
    _draft.edit(r.copyWith(folders: <FolderShare>[for (final x in r.folders) identical(x, f) ? x.withAccess(access) : x]));
  }

  void _removeFolder(FolderShare f) {
    final r = _draft.rule;
    _draft.edit(r.copyWith(folders: <FolderShare>[for (final x in r.folders) if (!identical(x, f)) x]));
  }

  @override
  Widget build(BuildContext context) {
    return ListenableBuilder(
      listenable: _draft,
      builder: (BuildContext context, Widget? child) {
        final d = _draft;
        return PopScope(
          canPop: !d.dirty && !d.busy,
          onPopInvokedWithResult: (bool didPop, Object? result) {
            if (!didPop) _leave();
          },
          child: Scaffold(
            appBar: AppBar(title: Text('Access for ${d.name}', maxLines: 1, overflow: TextOverflow.ellipsis)),
            body: Column(
              children: [
                if (d.busy) const LinearProgressIndicator(minHeight: 3),
                Expanded(
                  child: ListView(
                    padding: const EdgeInsets.fromLTRB(12, 8, 12, 24),
                    children: _content(context, d),
                  ),
                ),
                SaveBar(draft: d),
              ],
            ),
          ),
        );
      },
    );
  }

  List<Widget> _content(BuildContext context, PersonDraft d) {
    final scheme = Theme.of(context).colorScheme;
    final muted = TextStyle(color: scheme.onSurfaceVariant);
    final a = d.account;
    final r = d.rule;
    final String where;
    if (a.now) {
      where = a.pc.isEmpty ? 'signed in now' : 'signed in now from ${a.pc}';
    } else {
      final seen = a.lastSeen;
      where = seen == null ? 'not signed in yet' : 'last signed in ${dayText(seen)}';
    }
    final locked = d.busy;
    return <Widget>[
      Padding(
        padding: const EdgeInsets.fromLTRB(4, 0, 4, 4),
        child: Text('${d.server.name} · $where${a.account.isEmpty ? '' : '\n${a.account}'}', style: muted),
      ),
      if (a.isAdmin) ...[
        const SizedBox(height: 8),
        const NoteBox('These limits do not apply to administrators. This account is a member of the server’s Administrators group, so it always gets the full desktop at any time and from any PC.'),
      ],
      const SectionTitle('What they see'),
      SegmentedChoice<String>(
        choices: const <Choice<String>>[Choice<String>('full', 'Full desktop'), Choice<String>('workspace', 'SI Remote workspace')],
        value: r.mode,
        onChanged: locked ? null : (String v) => d.edit(r.copyWith(mode: v)),
      ),
      HelpText(r.workspace
          ? 'Only the apps and folders chosen below. No desktop, no Start menu, no other drives.'
          : 'The normal Windows desktop, Start menu and every drive.'),
      if (r.workspace) ..._workspace(context, d) else ...[
        const SizedBox(height: 12),
        Card(
          margin: EdgeInsets.zero,
          child: Padding(
            padding: const EdgeInsets.all(16),
            child: Text('This user gets the normal Windows desktop. Choose SI Remote workspace to limit the apps and folders.', style: muted),
          ),
        ),
      ],
      const SectionTitle('Rules'),
      NavCard(title: 'Working hours', subtitle: hoursSummary(r.hours), onTap: () => _openHours()),
      NavCard(title: 'Allowed PCs', subtitle: pcsSummary(r.pcs), onTap: () => _openHours(pcs: true)),
      NavCard(
        title: 'Copy, paste, drives, printers',
        subtitle: clipSummary(d),
        onTap: _openClip,
        extra: _policyPills(d),
      ),
    ];
  }

  Widget? _policyPills(PersonDraft d) {
    final pills = <Widget>[
      if (d.info.overrides('drives')) const Pill('PC drives: controlled by domain policy', tone: Tone.blue),
      if (d.info.overrides('printers')) const Pill('Printers: controlled by domain policy', tone: Tone.blue),
    ];
    if (pills.isEmpty) return null;
    return Wrap(spacing: 6, runSpacing: 6, children: pills);
  }

  List<Widget> _workspace(BuildContext context, PersonDraft d) {
    final scheme = Theme.of(context).colorScheme;
    final r = d.rule;
    final catalog = d.info.workspace.catalog;
    final locked = d.busy;
    final onApps = <CatalogApp>[for (final id in r.tiles) if (d.info.workspace.app(id) != null) d.info.workspace.app(id)!];
    final open = d.info.workspace.app(r.openAtSignIn);
    final appRows = <Widget>[];
    for (var i = 0; i < catalog.length; i++) {
      if (i > 0) appRows.add(const RowDivider());
      appRows.add(_appRow(context, catalog[i], r.tiles.contains(catalog[i].id), locked));
    }
    final folderRows = <Widget>[];
    for (var i = 0; i < r.folders.length; i++) {
      if (i > 0) folderRows.add(const RowDivider());
      folderRows.addAll(_folderRows(context, r.folders[i], locked));
    }
    return <Widget>[
      const SectionTitle('Workspace look'),
      SegmentedChoice<String>(
        choices: const <Choice<String>>[Choice<String>('centre', 'Centre panel'), Choice<String>('side', 'Side panel')],
        value: r.style,
        onChanged: locked ? null : (String v) => d.edit(r.copyWith(style: v)),
      ),
      const HelpText('Centre panel: large tiles in the middle, running apps on a taskbar at the right. Side panel: a slim panel on the left, taskbar at the bottom.'),
      const SectionTitle('Apps they can open'),
      Card(
        margin: EdgeInsets.zero,
        clipBehavior: Clip.antiAlias,
        child: catalog.isEmpty
            ? Padding(
                padding: const EdgeInsets.all(16),
                child: Text('No programs are offered on this server yet. Add a program to offer it in the workspace.', style: TextStyle(color: scheme.onSurfaceVariant)),
              )
            : Column(children: appRows),
      ),
      Align(
        alignment: Alignment.centerLeft,
        child: TextButton.icon(
          onPressed: locked ? null : _addProgram,
          icon: const Icon(Icons.add, size: 20),
          label: const Text('Add a program…'),
        ),
      ),
      const SectionTitle('Open at sign-in', top: 8),
      Card(
        margin: EdgeInsets.zero,
        child: LabelRow(
          label: 'Starts automatically',
          child: SelectButton<String>(
            label: open == null ? 'Nothing' : open.name,
            current: open == null ? '' : open.id,
            enabled: !locked,
            maxWidth: 150,
            choices: <Choice<String>>[
              const Choice<String>('', 'Nothing'),
              for (final app in onApps) Choice<String>(app.id, app.name),
            ],
            onSelected: (String v) => d.edit(r.copyWith(openAtSignIn: v)),
          ),
        ),
      ),
      const HelpText('Starts this app as soon as they sign in. Good for people who use one app.'),
      const SectionTitle('Always blocked in the workspace'),
      Card(
        margin: EdgeInsets.zero,
        child: Padding(
          padding: const EdgeInsets.fromLTRB(16, 14, 16, 14),
          child: Wrap(
            spacing: 8,
            runSpacing: 8,
            children: [for (final c in _alwaysBlocked) _BlockedChip(c)],
          ),
        ),
      ),
      const HelpText('Blocked for every workspace user. Administrators are not affected.'),
      const SectionTitle('Folders shown as drives'),
      Card(
        margin: EdgeInsets.zero,
        clipBehavior: Clip.antiAlias,
        child: r.folders.isEmpty
            ? Padding(
                padding: const EdgeInsets.all(16),
                child: Text('No folders. This user sees no drives at all.', style: TextStyle(color: scheme.onSurfaceVariant)),
              )
            : Column(children: folderRows),
      ),
      Align(
        alignment: Alignment.centerLeft,
        child: TextButton.icon(
          onPressed: locked || r.folders.length >= 8 ? null : _addFolder,
          icon: const Icon(Icons.add, size: 20),
          label: const Text('Add a folder…'),
        ),
      ),
      const HelpText(
        'The user sees each folder as a drive, named as shown, and nothing else. Every other drive and folder on the server is hidden and blocked. '
        'With Read and write, the folder’s own Windows permissions still decide what they can change.',
        padding: EdgeInsets.fromLTRB(4, 0, 4, 0),
      ),
    ];
  }

  Widget _appRow(BuildContext context, CatalogApp app, bool on, bool locked) {
    final scheme = Theme.of(context).colorScheme;
    final letters = app.ini.isNotEmpty ? app.ini : tileLetters(app.name);
    return InkWell(
      onTap: locked ? null : () => _setTile(app.id, !on),
      child: ConstrainedBox(
        constraints: const BoxConstraints(minHeight: 56),
        child: Padding(
          padding: const EdgeInsets.fromLTRB(16, 6, 12, 6),
          child: Row(
            children: [
              Container(
                width: 36,
                height: 36,
                alignment: Alignment.center,
                decoration: BoxDecoration(color: scheme.primaryContainer, borderRadius: BorderRadius.circular(8)),
                child: Text(letters, style: TextStyle(fontSize: 12, fontWeight: FontWeight.w700, color: scheme.onPrimaryContainer)),
              ),
              const SizedBox(width: 12),
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  mainAxisSize: MainAxisSize.min,
                  children: [
                    Text(app.name, maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(fontSize: 16, height: 24 / 16)),
                    Text(app.folder, maxLines: 1, overflow: TextOverflow.ellipsis, style: TextStyle(fontSize: 13, height: 18 / 13, color: scheme.onSurfaceVariant)),
                  ],
                ),
              ),
              Switch(value: on, onChanged: locked ? null : (bool v) => _setTile(app.id, v)),
            ],
          ),
        ),
      ),
    );
  }

  List<Widget> _folderRows(BuildContext context, FolderShare f, bool locked) {
    final scheme = Theme.of(context).colorScheme;
    final drive = f.letter.isEmpty ? '?:' : '${f.letter}:';
    return <Widget>[
      ConstrainedBox(
        constraints: const BoxConstraints(minHeight: 56),
        child: Padding(
          padding: const EdgeInsets.fromLTRB(16, 6, 4, 6),
          child: Row(
            children: [
              Container(
                width: 36,
                height: 36,
                alignment: Alignment.center,
                decoration: BoxDecoration(color: scheme.surfaceContainerHighest, borderRadius: BorderRadius.circular(8)),
                child: Text(drive, style: TextStyle(fontSize: 14, fontWeight: FontWeight.w700, color: scheme.onSurface)),
              ),
              const SizedBox(width: 12),
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  mainAxisSize: MainAxisSize.min,
                  children: [
                    Text('${f.name} ($drive)', maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(fontSize: 16, height: 24 / 16)),
                    Text(f.path, maxLines: 1, overflow: TextOverflow.ellipsis, style: TextStyle(fontSize: 13, height: 18 / 13, color: scheme.onSurfaceVariant)),
                  ],
                ),
              ),
              IconButton(
                tooltip: 'Remove this folder',
                icon: const Icon(Icons.close),
                onPressed: locked ? null : () => _removeFolder(f),
              ),
            ],
          ),
        ),
      ),
      LabelRow(
        label: 'Access',
        child: SelectButton<String>(
          label: f.readOnly ? 'Read only' : 'Read and write',
          current: f.access,
          enabled: !locked,
          choices: const <Choice<String>>[Choice<String>('rw', 'Read and write'), Choice<String>('ro', 'Read only')],
          onSelected: (String v) => _setAccess(f, v),
        ),
      ),
    ];
  }
}

/// "Mon to Sat, 9:00 am to 7:00 pm. Warned 10 minutes before, then signed out."
String hoursSummary(WorkHours h) {
  if (!h.on) return 'They can sign in at any time.';
  if (!h.days.contains(true)) return 'No day is chosen, so they cannot sign in at all.';
  return '${daysText(h.days)}, ${clockText(h.from)} to ${clockText(h.to)}. Warned ${h.warnMinutes} minutes before, then signed out.';
}

/// "Any PC", "Only ACCOUNTS-01", "Only ACCOUNTS-01 and RECEPTION", "Only 3 PCs".
String pcsSummary(PcRule p) {
  if (!p.only) return 'Any PC';
  if (p.list.isEmpty) return 'Only chosen PCs, but none is chosen yet';
  if (p.list.length <= 2) return 'Only ${p.list.join(' and ')}';
  return 'Only ${p.list.length} PCs';
}

class _BlockedChip extends StatelessWidget {
  const _BlockedChip(this.text);

  final String text;

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    return Container(
      padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 5),
      decoration: BoxDecoration(
        color: scheme.surfaceContainerLowest,
        border: Border.all(color: scheme.outlineVariant),
        borderRadius: BorderRadius.circular(8),
      ),
      child: Text(text, style: const TextStyle(fontSize: 14)),
    );
  }
}
