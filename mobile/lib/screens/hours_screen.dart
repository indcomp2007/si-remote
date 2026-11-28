import 'package:flutter/material.dart';

import '../format.dart';
import '../models.dart';
import '../theme.dart';
import '../widgets.dart';
import 'person_screen.dart';

/// Board P4b, "When and where": working hours and allowed PCs of one person. Edits the same draft as the access page.
class HoursScreen extends StatefulWidget {
  const HoursScreen({super.key, required this.draft, this.showPcs = false});

  final PersonDraft draft;

  /// Opened from the "Allowed PCs" row: scroll to that part.
  final bool showPcs;

  @override
  State<HoursScreen> createState() => _HoursScreenState();
}

class _PcOption {
  const _PcOption(this.name, this.note);

  final String name;
  final String note;
}

String _pad(int v) => v.toString().padLeft(2, '0');

int _minutes(String hhmm) {
  final p = hhmm.split(':');
  if (p.length != 2) return 0;
  return (int.tryParse(p[0]) ?? 0) * 60 + (int.tryParse(p[1]) ?? 0);
}

/// Minutes since midnight -> "HH:mm" (kept within the day).
String _clockOf(int minutes) {
  final m = minutes.clamp(0, 23 * 60 + 59).toInt();
  return '${_pad(m ~/ 60)}:${_pad(m % 60)}';
}

/// Every half hour of the day from [first] to [last] (in minutes), plus [current] when it is not on the half hour.
List<String> _slots(int first, int last, String current) {
  final out = <String>[for (var m = first; m <= last; m += 30) _clockOf(m)];
  if (!out.contains(current)) {
    out.add(current);
    out.sort();
  }
  return out;
}

final RegExp _pcName = RegExp(r'^[A-Za-z0-9_.-]{1,63}$');

class _HoursScreenState extends State<HoursScreen> {
  final GlobalKey _pcsKey = GlobalKey();

  PersonDraft get _d => widget.draft;

  @override
  void initState() {
    super.initState();
    if (widget.showPcs) {
      WidgetsBinding.instance.addPostFrameCallback((Duration stamp) {
        final target = _pcsKey.currentContext;
        if (target != null) Scrollable.ensureVisible(target, duration: const Duration(milliseconds: 250));
      });
    }
  }

  void _hours(WorkHours h) => _d.edit(_d.rule.copyWith(hours: h));

  void _pcs(PcRule p) => _d.edit(_d.rule.copyWith(pcs: p));

  void _setFrom(String v) {
    final h = _d.rule.hours;
    var to = h.to;
    if (_minutes(v) >= _minutes(to)) to = _clockOf(_minutes(v) + 60);
    if (_minutes(v) >= _minutes(to)) return; // nothing is later than this
    _hours(h.copyWith(from: v, to: to));
  }

  void _setTo(String v) {
    final h = _d.rule.hours;
    var from = h.from;
    if (_minutes(v) <= _minutes(from)) from = _clockOf(_minutes(v) - 60);
    if (_minutes(v) <= _minutes(from)) return; // nothing is earlier than this
    _hours(h.copyWith(from: from, to: v));
  }

  void _toggleDay(int i) {
    final h = _d.rule.hours;
    final days = List<bool>.of(h.days);
    days[i] = !days[i];
    _hours(h.copyWith(days: days));
  }

  void _togglePc(String name, bool on) {
    final p = _d.rule.pcs;
    final key = pcKey(name);
    final rest = <String>[for (final n in p.list) if (pcKey(n) != key) n];
    _pcs(PcRule(mode: p.mode, list: on ? <String>[...rest, name] : rest));
  }

  Future<void> _addPc() async {
    final typed = await askText(
      context,
      title: 'Add a PC',
      label: 'PC name',
      message: 'The name of the PC as Windows shows it, for example RECEPTION-2.',
      confirmLabel: 'Add',
    );
    if (typed == null || !mounted) return;
    final name = typed.trim().toUpperCase();
    if (name.isEmpty) return;
    if (!_pcName.hasMatch(name)) {
      showMessage(context, 'A PC name has only letters, digits, dots, dashes and underscores, and at most 63 of them.', error: true);
      return;
    }
    if (_d.rule.pcs.list.length >= 200) {
      showMessage(context, 'A person can have at most 200 allowed PCs.', error: true);
      return;
    }
    _togglePc(name, true);
  }

  static bool _listed(List<_PcOption> options, String name) {
    final key = pcKey(name);
    return options.any((_PcOption o) => pcKey(o.name) == key);
  }

  /// The PCs offered under "Only these PCs": those set up with SI Remote, the person's own PC, and any other name in the rule.
  List<_PcOption> _options() {
    final d = _d;
    final out = <_PcOption>[];
    for (final pc in d.pcs) {
      if (pc.name.isEmpty || _listed(out, pc.name)) continue;
      out.add(_PcOption(pc.name, pc.user.isEmpty ? 'set up with SI Remote' : 'set up for ${pc.user}'));
    }
    final here = d.account.pc;
    if (here.isNotEmpty && !_listed(out, here)) out.add(_PcOption(here, d.account.now ? 'signed in from here now' : 'used by ${d.name} before'));
    for (final n in d.rule.pcs.list) {
      if (!_listed(out, n)) out.add(_PcOption(n, 'not set up with SI Remote'));
    }
    return out;
  }

  @override
  Widget build(BuildContext context) {
    return ListenableBuilder(
      listenable: _d,
      builder: (BuildContext context, Widget? child) {
        final d = _d;
        return Scaffold(
          appBar: AppBar(title: const Text('When and where')),
          body: Column(
            children: [
              if (d.busy) const LinearProgressIndicator(minHeight: 3),
              Expanded(
                // A plain scroll view (not a list): every part is built, so "Allowed PCs" can be scrolled to.
                child: SingleChildScrollView(
                  padding: const EdgeInsets.fromLTRB(12, 8, 12, 24),
                  child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: _content(context, d)),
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
    final h = d.rule.hours;
    final p = d.rule.pcs;
    final locked = d.busy;
    final zone = d.info.zone;
    final options = _options();
    final pcRows = <Widget>[];
    for (var i = 0; i < options.length; i++) {
      if (i > 0) pcRows.add(const RowDivider());
      pcRows.add(_pcRow(context, options[i], p.has(options[i].name), locked));
    }
    return <Widget>[
      Padding(padding: const EdgeInsets.fromLTRB(4, 0, 4, 4), child: Text('${d.name} · ${d.server.name}', style: muted)),
      if (d.account.isAdmin) ...[
        const SizedBox(height: 8),
        const NoteBox('These limits do not apply to administrators.'),
      ],
      const SectionTitle('Working hours'),
      Card(
        margin: EdgeInsets.zero,
        clipBehavior: Clip.antiAlias,
        child: Column(
          children: [
            InkWell(
              onTap: locked ? null : () => _hours(h.copyWith(on: !h.on)),
              child: ConstrainedBox(
                constraints: const BoxConstraints(minHeight: 60),
                child: Padding(
                  padding: const EdgeInsets.fromLTRB(16, 6, 12, 6),
                  child: Row(
                    children: [
                      const Expanded(child: Text('Only allow sign-in during these hours', style: TextStyle(fontSize: 16, height: 24 / 16))),
                      Switch(value: h.on, onChanged: locked ? null : (bool v) => _hours(h.copyWith(on: v))),
                    ],
                  ),
                ),
              ),
            ),
            if (h.on) ...[
              const RowDivider(),
              Padding(
                padding: const EdgeInsets.fromLTRB(12, 10, 12, 12),
                child: Row(
                  children: [
                    for (var i = 0; i < 7; i++)
                      Expanded(
                        child: Padding(
                          padding: const EdgeInsets.symmetric(horizontal: 3),
                          child: _DayButton(label: kDayNames[i], on: h.days[i], onTap: locked ? null : () => _toggleDay(i)),
                        ),
                      ),
                  ],
                ),
              ),
              const RowDivider(),
              LabelRow(
                label: 'From',
                child: SelectButton<String>(
                  label: clockText(h.from),
                  current: h.from,
                  enabled: !locked,
                  choices: <Choice<String>>[for (final s in _slots(0, 23 * 60, h.from)) Choice<String>(s, clockText(s))],
                  onSelected: _setFrom,
                ),
              ),
              const RowDivider(),
              LabelRow(
                label: 'Until',
                child: SelectButton<String>(
                  label: clockText(h.to),
                  current: h.to,
                  enabled: !locked,
                  choices: <Choice<String>>[
                    for (final s in _slots(30, 23 * 60 + 30, h.to)) Choice<String>(s, clockText(s)),
                    if (h.to != '23:59') Choice<String>('23:59', clockText('23:59')),
                  ],
                  onSelected: _setTo,
                ),
              ),
              const RowDivider(),
              LabelRow(
                label: 'Warn them',
                child: SelectButton<int>(
                  label: '${h.warnMinutes} minutes before',
                  current: h.warnMinutes,
                  enabled: !locked,
                  choices: const <Choice<int>>[
                    Choice<int>(5, '5 minutes before'),
                    Choice<int>(10, '10 minutes before'),
                    Choice<int>(15, '15 minutes before'),
                  ],
                  onSelected: (int v) => _hours(h.copyWith(warnMinutes: v)),
                ),
              ),
              const RowDivider(),
              const LabelRow(label: 'When time is up', child: Text('Sign them out', style: TextStyle(fontWeight: FontWeight.w500))),
            ],
          ],
        ),
      ),
      if (h.on) ...[
        HelpText(
          'Outside these hours they cannot sign in. If time runs out while they are signed in, they get the warning, then are signed out. '
          'The server’s clock decides${zone.isEmpty ? '' : ' ($zone)'}. Administrators are not affected.',
        ),
        if (!h.days.contains(true)) HelpText('No day is chosen, so they cannot sign in at all.', color: Tones.warn(context)),
      ] else
        const HelpText('They can sign in at any time.'),
      SectionTitle('Allowed PCs', key: _pcsKey),
      SegmentedChoice<String>(
        choices: const <Choice<String>>[Choice<String>('any', 'Any PC'), Choice<String>('only', 'Only these PCs')],
        value: p.mode,
        onChanged: locked ? null : (String v) => _pcs(PcRule(mode: v, list: p.list)),
      ),
      if (p.only) ...[
        const SizedBox(height: 12),
        Card(
          margin: EdgeInsets.zero,
          clipBehavior: Clip.antiAlias,
          child: options.isEmpty
              ? Padding(
                  padding: const EdgeInsets.all(16),
                  child: Text('No PC has been set up with SI Remote for this server yet. Add a PC by its name.', style: muted),
                )
              : Column(children: pcRows),
        ),
        Align(
          alignment: Alignment.centerLeft,
          child: TextButton.icon(
            onPressed: locked ? null : _addPc,
            icon: const Icon(Icons.add, size: 20),
            label: const Text('Add a PC name…'),
          ),
        ),
        const HelpText(
          'PC names come from the PC itself, so this stops mistakes and casual misuse, not a determined attacker.',
          padding: EdgeInsets.fromLTRB(4, 0, 4, 0),
        ),
        if (p.list.isEmpty) HelpText('No PC is chosen, so they cannot sign in from any PC.', color: Tones.warn(context)),
      ] else
        const HelpText('They can sign in from any PC.'),
    ];
  }

  Widget _pcRow(BuildContext context, _PcOption o, bool on, bool locked) {
    final scheme = Theme.of(context).colorScheme;
    return InkWell(
      onTap: locked ? null : () => _togglePc(o.name, !on),
      child: ConstrainedBox(
        constraints: const BoxConstraints(minHeight: 60),
        child: Padding(
          padding: const EdgeInsets.fromLTRB(4, 6, 16, 6),
          child: Row(
            children: [
              Checkbox(value: on, onChanged: locked ? null : (bool? v) => _togglePc(o.name, v ?? false)),
              const SizedBox(width: 4),
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  mainAxisSize: MainAxisSize.min,
                  children: [
                    Text(o.name, maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(fontSize: 16, height: 24 / 16)),
                    Text(o.note, maxLines: 1, overflow: TextOverflow.ellipsis, style: TextStyle(fontSize: 13, height: 18 / 13, color: scheme.onSurfaceVariant)),
                  ],
                ),
              ),
            ],
          ),
        ),
      ),
    );
  }
}

/// One day of the week, on or off (the boards' day chips).
class _DayButton extends StatelessWidget {
  const _DayButton({required this.label, required this.on, required this.onTap});

  final String label;
  final bool on;
  final VoidCallback? onTap;

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    return Semantics(
      button: true,
      selected: on,
      child: Material(
        color: on ? scheme.secondaryContainer : Colors.transparent,
        shape: RoundedRectangleBorder(
          borderRadius: BorderRadius.circular(8),
          side: BorderSide(color: on ? scheme.secondaryContainer : scheme.outline),
        ),
        clipBehavior: Clip.antiAlias,
        child: InkWell(
          onTap: onTap,
          child: SizedBox(
            height: 36,
            child: Center(
              child: Text(
                label,
                maxLines: 1,
                style: TextStyle(fontSize: 13, fontWeight: FontWeight.w500, color: on ? scheme.onSecondaryContainer : scheme.onSurface),
              ),
            ),
          ),
        ),
      ),
    );
  }
}
