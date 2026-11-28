import 'package:flutter/material.dart';

import '../format.dart';
import '../theme.dart';
import '../widgets.dart';
import 'person_screen.dart';

/// Copy and paste for one person, and what their PC's drives and printers do (those two are the same for everyone on
/// the server, because Windows has no setting per person). Edits the same draft as the access page.
class ClipScreen extends StatelessWidget {
  const ClipScreen({super.key, required this.draft});

  final PersonDraft draft;

  /// -1 stands for "as for everyone" (a menu cannot offer null).
  static List<Choice<int>> _choices(int? current, int? fallback) => <Choice<int>>[
        Choice<int>(-1, fallback == null ? 'As for everyone' : 'As for everyone (${clipName(fallback)})'),
        const Choice<int>(0, 'Off'),
        const Choice<int>(1, 'Text only'),
        const Choice<int>(2, 'Text and images'),
        if (current == 3 || current == 4) Choice<int>(current ?? 5, clipName(current ?? 5)),
        const Choice<int>(5, 'Everything'),
      ];

  /// The menu for one direction, or a pill when domain policy decides copy and paste.
  static Widget _level(PersonDraft d, int? value, int? fallback, void Function(int? v) apply) {
    if (d.info.overrides('clipboard')) return const Pill('Controlled by domain policy', tone: Tone.blue);
    return SelectButton<int>(
      label: value == null ? 'As for everyone' : clipName(value),
      current: value ?? -1,
      enabled: !d.busy,
      maxWidth: 150,
      choices: _choices(value, fallback),
      onSelected: (int v) => apply(v < 0 ? null : v),
    );
  }

  /// On / Off for everyone on the server, or a pill when domain policy decides it.
  static Widget _device(bool overridden, bool? on) {
    if (overridden) return const Pill('Controlled by domain policy', tone: Tone.blue);
    return Text(on == null ? '—' : (on ? 'On' : 'Off'), style: const TextStyle(fontWeight: FontWeight.w500));
  }

  @override
  Widget build(BuildContext context) {
    return ListenableBuilder(
      listenable: draft,
      builder: (BuildContext context, Widget? child) {
        final d = draft;
        return Scaffold(
          appBar: AppBar(title: const Text('Copy, paste, drives, printers')),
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
        );
      },
    );
  }

  List<Widget> _content(BuildContext context, PersonDraft d) {
    final scheme = Theme.of(context).colorScheme;
    final muted = TextStyle(color: scheme.onSurfaceVariant);
    final r = d.rule;
    final def = d.defaults;
    final info = d.info;
    return <Widget>[
      Padding(padding: const EdgeInsets.fromLTRB(4, 0, 4, 4), child: Text('${d.name} · ${d.server.name}', style: muted)),
      SectionTitle('Copy and paste for ${d.name}'),
      Card(
        margin: EdgeInsets.zero,
        clipBehavior: Clip.antiAlias,
        child: Column(
          children: [
            LabelRow(
              label: 'Copy from the server to their PC',
              child: _level(d, r.copyOut, def?.copyOut, (int? v) => d.edit(r.withClipboard(copyOut: v, pasteIn: r.pasteIn))),
            ),
            const RowDivider(),
            LabelRow(
              label: 'Paste from their PC into the server',
              child: _level(d, r.pasteIn, def?.pasteIn, (int? v) => d.edit(r.withClipboard(copyOut: r.copyOut, pasteIn: v))),
            ),
          ],
        ),
      ),
      if (!info.clipboardDirections)
        HelpText(
          'This server (${info.os.isEmpty ? 'this Windows version' : info.os}) can only turn copy and paste fully on or off. '
          'Separate copy and paste settings need Windows Server 2022 with the July 2024 update or newer. '
          'Until then, any "Off" acts as off in both directions.',
          color: Tones.warn(context),
        ),
      const HelpText('"As for everyone" follows the setting for everyone on this server.'),
      const SectionTitle('For everyone on this server'),
      Card(
        margin: EdgeInsets.zero,
        clipBehavior: Clip.antiAlias,
        child: Column(
          children: [
            LabelRow(label: 'Their PC’s drives (copy files from their PC)', child: _device(info.overrides('drives'), def?.drives)),
            const RowDivider(),
            LabelRow(label: 'Their printers', child: _device(info.overrides('printers'), def?.printers)),
          ],
        ),
      ),
      const HelpText(
        'Drives and printers are the same for everyone on this server, because Windows has no setting for one person. '
        'Change them in Full dashboard (in the menu of the server).',
      ),
    ];
  }
}
