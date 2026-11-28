import 'package:flutter/material.dart';

import '../api.dart';
import '../models.dart';
import '../session.dart';
import '../theme.dart';
import '../widgets.dart';

/// The folder chosen in [FolderPickerScreen], and the drive letters the server's own drives use.
class PickedFolder {
  const PickedFolder({required this.path, required this.driveLetters});

  final String path;
  final Set<String> driveLetters;
}

/// Browses the folders on the server (only folders, never files) to pick one that a person sees as a drive.
class FolderPickerScreen extends StatefulWidget {
  const FolderPickerScreen({super.key, required this.session, required this.server});

  final Session session;
  final Server server;

  @override
  State<FolderPickerScreen> createState() => _FolderPickerScreenState();
}

class _FolderPickerScreenState extends State<FolderPickerScreen> {
  final Set<String> _driveLetters = <String>{};
  FolderList? _list;
  String _path = '';
  String? _error;
  bool _loading = false;

  @override
  void initState() {
    super.initState();
    _loading = true;
    _load('');
  }

  /// Opens [path] (empty: the list of drives).
  void _go(String path) {
    if (_loading) return;
    setState(() => _loading = true);
    _load(path);
  }

  Future<void> _load(String path) async {
    final api = widget.session.api;
    if (api == null) return;
    try {
      final list = await api.browse(widget.server.sub, path);
      if (!mounted) return;
      setState(() {
        _list = list;
        _path = list.path.isNotEmpty ? list.path : path;
        _error = null;
        _loading = false;
        for (final d in list.drives) {
          if (d.path.isNotEmpty) _driveLetters.add(d.path.substring(0, 1).toUpperCase());
        }
      });
    } on ApiException catch (e) {
      if (widget.session.handleError(e)) return;
      if (!mounted) return;
      final first = _list == null;
      setState(() {
        _loading = false;
        if (first) _error = e.message;
      });
      // A refused folder (for example inside Windows): stay where we are and say why.
      if (!first) showMessage(context, e.message, error: true);
    }
  }

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    final muted = TextStyle(color: scheme.onSurfaceVariant);
    final list = _list;
    final error = _error;
    Widget body;
    if (list == null) {
      body = error != null ? ErrorBox(message: error, onRetry: () => _go('')) : const Center(child: CircularProgressIndicator());
    } else {
      final atDrives = _path.isEmpty;
      body = ListView(
        children: [
          if (!atDrives)
            ListTile(
              leading: const Icon(Icons.arrow_upward),
              title: const Text('Up'),
              subtitle: Text(list.parent.isEmpty ? 'All drives' : list.parent, maxLines: 1, overflow: TextOverflow.ellipsis),
              onTap: _loading ? null : () => _go(list.parent),
            ),
          if (atDrives)
            for (final d in list.drives)
              ListTile(
                leading: const Icon(Icons.storage),
                title: Text(d.path, style: kMono),
                subtitle: d.name.isEmpty ? null : Text(d.name),
                trailing: const Icon(Icons.chevron_right),
                onTap: _loading ? null : () => _go(d.path),
              ),
          if (!atDrives)
            for (final e in list.entries)
              ListTile(
                leading: const Icon(Icons.folder_outlined),
                title: Text(e.name, maxLines: 1, overflow: TextOverflow.ellipsis),
                trailing: const Icon(Icons.chevron_right),
                onTap: _loading ? null : () => _go(e.path),
              ),
          if (atDrives && list.drives.isEmpty) const EmptyNote('The server did not list any drives.'),
          if (!atDrives && list.entries.isEmpty) const EmptyNote('There are no folders inside this one.'),
        ],
      );
    }
    return Scaffold(
      appBar: AppBar(title: const Text('Choose a folder')),
      body: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          if (_loading) const LinearProgressIndicator(minHeight: 3),
          Padding(
            padding: const EdgeInsets.fromLTRB(16, 12, 16, 4),
            child: Text(_path.isEmpty ? 'Drives on ${widget.server.name}' : _path, style: _path.isEmpty ? muted : kMono),
          ),
          Expanded(child: body),
          Container(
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
                    Expanded(
                      child: Text(
                        _path.isEmpty ? 'Open a drive, then the folder you want.' : 'The person sees this folder as a drive.',
                        style: TextStyle(fontSize: 12, height: 16 / 12, color: scheme.onSurfaceVariant),
                      ),
                    ),
                    const SizedBox(width: 12),
                    FilledButton(
                      onPressed: _path.isEmpty || _loading
                          ? null
                          : () => Navigator.of(context).pop(PickedFolder(path: _path, driveLetters: Set<String>.of(_driveLetters))),
                      child: const Text('Use this folder'),
                    ),
                  ],
                ),
              ),
            ),
          ),
        ],
      ),
    );
  }
}

String _lastPart(String path) {
  var p = path.trim();
  while (p.endsWith('\\') && p.length > 1) {
    p = p.substring(0, p.length - 1);
  }
  final i = p.lastIndexOf('\\');
  final last = i >= 0 ? p.substring(i + 1) : p;
  return last.replaceAll(':', '');
}

/// Name, drive letter and access for a folder that was just picked. Returns the folder, or null when cancelled.
class FolderSheet extends StatefulWidget {
  const FolderSheet({super.key, required this.path, required this.letters});

  final String path;

  /// Free letters, the first one is suggested.
  final List<String> letters;

  @override
  State<FolderSheet> createState() => _FolderSheetState();
}

class _FolderSheetState extends State<FolderSheet> {
  late final TextEditingController _name = TextEditingController(text: _lastPart(widget.path));
  late String _letter = widget.letters.first;
  String _access = 'rw';

  @override
  void dispose() {
    _name.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final muted = TextStyle(color: Theme.of(context).colorScheme.onSurfaceVariant);
    final name = _name.text.trim();
    return SheetBody(
      title: 'Add a folder',
      content: [
        Text(widget.path, style: kMono.copyWith(color: muted.color)),
        const SizedBox(height: 16),
        TextField(
          controller: _name,
          maxLength: 32,
          decoration: const InputDecoration(
            labelText: 'Name of the drive',
            helperText: 'The person sees the folder as a drive with this name.',
            border: OutlineInputBorder(),
          ),
          onChanged: (_) => setState(() {}),
        ),
        Row(
          children: [
            Expanded(child: Text('Drive letter', style: muted)),
            SelectButton<String>(
              label: '$_letter:',
              current: _letter,
              choices: <Choice<String>>[for (final l in widget.letters) Choice<String>(l, '$l:')],
              onSelected: (String v) => setState(() => _letter = v),
            ),
          ],
        ),
        const SizedBox(height: 16),
        SegmentedChoice<String>(
          choices: const <Choice<String>>[Choice<String>('rw', 'Read and write'), Choice<String>('ro', 'Read only')],
          value: _access,
          onChanged: (String v) => setState(() => _access = v),
        ),
        HelpText(
          _access == 'ro'
              ? 'They can open the files, but cannot change, add or delete anything in this folder.'
              : 'They can work with the files here as far as the folder’s own Windows permissions allow.',
          size: 13,
        ),
        const SizedBox(height: 8),
      ],
      actions: [
        TextButton(onPressed: () => Navigator.of(context).pop(), child: const Text('Cancel')),
        FilledButton(
          onPressed: name.isEmpty
              ? null
              : () => Navigator.of(context).pop(FolderShare(name: name, path: widget.path, letter: _letter, access: _access)),
          child: const Text('Add folder'),
        ),
      ],
    );
  }
}
