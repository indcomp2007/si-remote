import 'dart:async';

import 'package:flutter/material.dart';

import '../api.dart';
import '../format.dart';
import '../json_util.dart';
import '../models.dart';
import '../poller.dart';
import '../session.dart';
import '../theme.dart';
import '../widgets.dart';

/// Board P5: who can reach the server's Remote Desktop directly, and who is trying to. Closing the port tests first
/// (P5b) and then waits 5 minutes to be confirmed (P5c). Asks the server every 4 seconds while a closing waits or a
/// sheet is open on this tab, otherwise every 20 seconds, and only while it is the visible tab.
class SecurityTab extends StatefulWidget {
  const SecurityTab({super.key, required this.session, required this.server, required this.visible});

  final Session session;
  final Server server;
  final bool visible;

  @override
  State<SecurityTab> createState() => SecurityTabState();
}

const Map<String, String> _mailLabels = {
  'm1': 'Remote Desktop is open to the internet',
  'm2': 'Someone signs in without SI Remote',
  'm3': '20 or more sign-ins fail in 10 minutes',
  'm4': 'The SI Remote link is down for 5 minutes',
  'm5': 'A PC key is about to expire (14 days before)',
};

final RegExp _ipv4 = RegExp(r'^(25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)(\.(25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)){3}$');
final RegExp _ipv4Range = RegExp(r'^(25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)(\.(25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)){3}(/([0-9]|[12]\d|3[0-2]))?$');

class SecurityTabState extends State<SecurityTab> with AutomaticKeepAliveClientMixin<SecurityTab> implements Reloadable {
  late final Poller _poll = Poller(_fetch);
  SecurityState? _data;
  String? _error;
  bool _needsUpdate = false;
  bool _loading = false;
  bool _again = false;
  bool _busy = false;
  int _seq = 0;

  /// Sheets and dialogs open on this tab; while there are any, the state is checked every 4 seconds.
  int _overlays = 0;
  bool _expiredAsked = false;

  /// Switches turned by the admin whose change the server has not confirmed yet.
  final Map<String, bool> _flip = <String, bool>{};

  @override
  bool get wantKeepAlive => true;

  @override
  void initState() {
    super.initState();
    _needsUpdate = widget.server.needs16 || !widget.server.relay;
    if (widget.visible) _show();
  }

  @override
  void didUpdateWidget(covariant SecurityTab oldWidget) {
    super.didUpdateWidget(oldWidget);
    if (oldWidget.server.needs16 && !widget.server.needs16 && widget.server.relay) _needsUpdate = false;
    if (widget.visible && !oldWidget.visible) {
      _show();
    } else if (!widget.visible && oldWidget.visible) {
      _poll.stop();
    }
  }

  @override
  void dispose() {
    _poll.stop();
    super.dispose();
  }

  void _show() {
    if (!_needsUpdate && !widget.server.legacy) _fetch();
  }

  @override
  Future<void> reload() => _fetch();

  Future<void> _fetch() async {
    final api = widget.session.api;
    if (api == null || widget.server.legacy) return;
    if (_loading) {
      _again = true;
      return;
    }
    _loading = true;
    final seq = ++_seq;
    try {
      final d = await api.security(widget.server.sub);
      if (!mounted || seq != _seq) return;
      setState(() {
        _data = d;
        _error = null;
        _needsUpdate = false;
        _flip.clear();
        if (!d.port.pending) _expiredAsked = false;
      });
      _schedule();
    } on NeedsUpdateException {
      _poll.stop();
      if (mounted) setState(() => _needsUpdate = true);
    } on ApiException catch (e) {
      // Stop asking until someone asks again: a server that does not answer makes every call wait.
      _poll.stop();
      if (widget.session.handleError(e)) return;
      if (mounted && seq == _seq) setState(() => _error = e.message);
    } finally {
      _loading = false;
      if (_again && mounted) {
        _again = false;
        _fetch();
      }
    }
  }

  /// 4 seconds while a closing waits to be confirmed or a sheet is open here, otherwise 20 seconds.
  void _schedule() {
    final d = _data;
    if (!widget.visible || d == null || _error != null) {
      _poll.stop();
      return;
    }
    _poll.start(Duration(seconds: d.port.pending || _overlays > 0 ? 4 : 20));
  }

  /// Shows a sheet or dialog with the faster checking while it is open.
  Future<T?> _withOverlay<T>(Future<T?> Function() show) async {
    setState(() => _overlays++);
    _schedule();
    try {
      return await show();
    } finally {
      if (mounted) {
        setState(() => _overlays--);
        _schedule();
      }
    }
  }

  void _expired() {
    if (_expiredAsked) return;
    _expiredAsked = true;
    _fetch();
  }

  /// A change on the server (anything but closing the port). [done] is said when it worked.
  Future<Json?> _post(Map<String, dynamic> body, String done) async {
    final api = widget.session.api;
    if (api == null || _busy) return null;
    _seq++; // an older answer that is still on its way must not replace what comes next
    setState(() => _busy = true);
    final answer = await runApi<Json>(context, widget.session, () => api.securityAction(widget.server.sub, body));
    if (!mounted) return null;
    setState(() => _busy = false);
    if (answer != null && done.isNotEmpty) showMessage(context, done);
    await _fetch();
    return answer;
  }

  Future<void> _setting(String key, bool value) async {
    final d = _data;
    final api = widget.session.api;
    if (d == null || api == null) return;
    setState(() => _flip[key] = value);
    final body = <String, dynamic>{
      'action': 'settings',
      'testBeforeClosing': _on('testBeforeClosing', d.testBeforeClosing),
      'watchdog': _on('watchdog', d.watchdogOn),
      'autoBlock': _on('autoBlock', d.autoBlock),
      'mail': <String, bool>{for (final k in kMailKinds) k: _on(k, d.mail[k] ?? true)},
    };
    _seq++;
    try {
      await api.securityAction(widget.server.sub, body);
    } on ApiException catch (e) {
      if (widget.session.handleError(e)) return;
      if (!mounted) return;
      setState(() => _flip.remove(key));
      showMessage(context, e.message, error: true);
      return;
    }
    await _fetch();
  }

  bool _on(String key, bool actual) => _flip[key] ?? actual;

  // ───────────── actions ─────────────

  Future<void> _closeNow() async {
    final d = _data;
    if (d == null || _busy) return;
    final test = _on('testBeforeClosing', d.testBeforeClosing);
    final closed = await _withOverlay<bool>(
      () => showSheet<bool>(context, (BuildContext ctx) => _CloseSheet(session: widget.session, server: widget.server, test: test)),
    );
    if (!mounted) return;
    if (closed == true) {
      showMessage(
        context,
        test ? 'Remote Desktop is closed. Confirm within 5 minutes that you can still connect.' : 'Remote Desktop is closed to the internet.',
      );
    }
    _seq++;
    await _fetch();
  }

  Future<void> _allowSome() async {
    final d = _data;
    if (d == null || _busy) return;
    final list = await _withOverlay<List<String>>(
      () => showSheet<List<String>>(context, (BuildContext ctx) => _AllowSheet(session: widget.session, current: d.port.allowFrom)),
    );
    if (list == null || !mounted) return;
    await _post(<String, dynamic>{'action': 'allowlist', 'addresses': list}, 'Remote Desktop now accepts only SI Remote and the allowed addresses.');
  }

  Future<void> _keep() => _post(<String, dynamic>{'action': 'keep'}, 'Remote Desktop stays closed. Only SI Remote can reach this server.');

  Future<void> _reopenNow() => _post(<String, dynamic>{'action': 'reopen'}, 'Remote Desktop is open to the internet again.');

  Future<void> _reopenAsk() async {
    final d = _data;
    if (d == null || _busy) return;
    final go = await _withOverlay<bool>(
      () => confirm(
        context,
        title: 'Open Remote Desktop to the internet again?',
        message: 'Anyone on the internet can then try to sign in to this server. '
            '${grouped(d.failed24h)} sign-ins failed from outside in the last 24 hours.\n\n'
            'If you only need a way in for a short time, use Emergency access instead. It closes by itself.',
        confirmLabel: 'Open it again',
        danger: true,
      ),
    );
    if (go != true || !mounted) return;
    await _reopenNow();
  }

  Future<void> _checkRule() async {
    final d = _data;
    final answer = await _post(<String, dynamic>{'action': 'check'}, '');
    if (answer == null || !mounted) return;
    if (d != null && d.port.open) {
      showMessage(context, 'The port is open, so there is no rule to check.');
    } else if (flag(answer, 'inEffect')) {
      showMessage(context, 'The port rule is in effect.');
    } else {
      showMessage(context, 'The port rule was not in effect. SI Remote is putting it back.', error: true);
    }
  }

  Future<void> _restartLink() async {
    if (_busy) return;
    final go = await _withOverlay<bool>(
      () => confirm(
        context,
        title: 'Restart the SI Remote link?',
        message: 'Everyone connected through SI Remote is disconnected for a moment. PCs reconnect within a minute.',
        confirmLabel: 'Restart',
      ),
    );
    if (go != true || !mounted) return;
    await _post(<String, dynamic>{'action': 'restart-link'}, 'The SI Remote link was restarted. PCs reconnect within a minute.');
  }

  Future<void> _emergencyOpen() async {
    if (_busy) return;
    final choice = await _withOverlay<_Emergency>(() => showSheet<_Emergency>(context, (BuildContext ctx) => _EmergencySheet(session: widget.session)));
    if (choice == null || !mounted) return;
    await _post(
      <String, dynamic>{'action': 'emergency', 'on': true, 'address': choice.address, 'minutes': 30, 'notify': choice.notify},
      'Emergency access is open to ${choice.address} for 30 minutes.',
    );
  }

  Future<void> _emergencyEnd() => _post(<String, dynamic>{'action': 'emergency', 'on': false}, 'Emergency access ended.');

  Future<void> _block(String ip, bool block) =>
      _post(<String, dynamic>{'action': block ? 'block' : 'unblock', 'ip': ip}, block ? '$ip is blocked.' : '$ip is unblocked.');

  Future<void> _signOff(DirectSession s) async {
    final api = widget.session.api;
    if (api == null || _busy) return;
    final go = await _withOverlay<bool>(
      () => confirm(
        context,
        title: 'Sign off ${s.user} now?',
        message: 'Their programs close at once. Anything they have not saved is lost.',
        confirmLabel: 'Sign off',
        danger: true,
      ),
    );
    if (go != true || !mounted) return;
    _seq++;
    setState(() => _busy = true);
    final said = await runApi<String>(
      context,
      widget.session,
      () => api.session(widget.server.sub, action: 'signoff', sessionId: s.sessionId, user: s.user),
    );
    if (!mounted) return;
    setState(() => _busy = false);
    if (said != null) showMessage(context, said.isNotEmpty ? said : '${s.user} was signed off.');
    await _fetch();
  }

  // ───────────── page ─────────────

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
    final d = _data;
    final error = _error;
    if (d == null) {
      if (error != null) return _scroll(<Widget>[ErrorBox(message: error, onRetry: reload)]);
      return const Center(child: CircularProgressIndicator());
    }
    return RefreshIndicator(
      onRefresh: reload,
      child: ListView(
        physics: const AlwaysScrollableScrollPhysics(),
        padding: const EdgeInsets.fromLTRB(12, 12, 12, 24),
        children: [
          if (_busy) const Padding(padding: EdgeInsets.only(bottom: 8), child: LinearProgressIndicator(minHeight: 3)),
          if (error != null) StaleBanner(message: error, onRetry: reload),
          _portCard(context, d),
          if (d.port.pending) ...[
            const SizedBox(height: 12),
            _Countdown(until: d.port.pendingUntil, running: widget.visible, onExpired: _expired),
            const SizedBox(height: 12),
            _howToCheck(context),
          ],
          ..._safetyNet(context, d),
          ..._offenders(context, d),
          ..._direct(context, d),
          ..._mail(context, d),
        ],
      ),
    );
  }

  Widget _portCard(BuildContext context, SecurityState d) {
    final p = d.port;
    final failed = d.failed24h == 0
        ? 'No sign-ins failed from outside in the last 24 hours.'
        : '${grouped(d.failed24h)} failed sign-ins from outside in the last 24 hours.';
    final off = _busy;
    if (p.pending) {
      final until = p.pendingUntil;
      return _AlertCard(
        tone: Tone.amber,
        icon: Icons.schedule,
        title: 'Remote Desktop is closed. Confirm that you can still connect.',
        text: 'Connect through SI Remote from a PC, then tap Keep it closed. If you do nothing, SI Remote opens the port again '
            '${until == null ? 'by itself' : 'at ${clock(until)}'}.',
        actions: [
          FilledButton(onPressed: off ? null : _keep, child: const Text('Keep it closed')),
          OutlinedButton(onPressed: off ? null : _reopenNow, child: const Text('Open it again')),
        ],
      );
    }
    if (p.closed) {
      return _AlertCard(
        tone: Tone.green,
        icon: Icons.verified_user,
        title: 'Remote Desktop is closed to the internet',
        text: 'Only SI Remote can reach this server. Direct connections are refused before they can try a password. '
            'SI Remote re-checks the rule every 10 minutes.',
        actions: [OutlinedButton(onPressed: off ? null : _reopenAsk, child: const Text('Open it again…'))],
      );
    }
    if (p.allowlist) {
      final who = p.allowFrom.isEmpty ? 'the allowed addresses' : listText(p.allowFrom, max: 2);
      return _AlertCard(
        tone: Tone.amber,
        icon: Icons.shield,
        title: 'Remote Desktop is open to some addresses',
        text: 'Port ${p.rdpPort} accepts connections only from $who, besides SI Remote. $failed',
        actions: [
          FilledButton(onPressed: off ? null : _closeNow, child: const Text('Close it now')),
          OutlinedButton(onPressed: off ? null : _allowSome, child: const Text('Change addresses…')),
          TextButton(onPressed: off ? null : _reopenAsk, child: const Text('Open to everyone…')),
        ],
      );
    }
    return _AlertCard(
      tone: Tone.red,
      icon: Icons.warning_amber,
      title: 'Remote Desktop is open to the internet',
      text: 'Port ${p.rdpPort} accepts connections from anywhere, around SI Remote. $failed',
      actions: [
        FilledButton(onPressed: off ? null : _closeNow, child: const Text('Close it now')),
        OutlinedButton(onPressed: off ? null : _allowSome, child: const Text('Allow some addresses…')),
      ],
    );
  }

  Widget _howToCheck(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    return Card(
      margin: EdgeInsets.zero,
      child: Padding(
        padding: const EdgeInsets.all(16),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            _CardLabel('How to check'.toUpperCase()),
            _numbered(scheme, 1, 'On a PC, open SI Remote and connect to ${widget.server.name}.'),
            _numbered(scheme, 2, 'If the desktop or workspace opens, come back here and tap Keep it closed.'),
          ],
        ),
      ),
    );
  }

  static Widget _numbered(ColorScheme scheme, int n, String text) {
    return Padding(
      padding: const EdgeInsets.symmetric(vertical: 8),
      child: Row(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Container(
            width: 24,
            height: 24,
            alignment: Alignment.center,
            decoration: BoxDecoration(color: scheme.secondaryContainer, shape: BoxShape.circle),
            child: Text('$n', style: TextStyle(fontSize: 13, fontWeight: FontWeight.w500, color: scheme.onSecondaryContainer)),
          ),
          const SizedBox(width: 12),
          Expanded(child: Text(text)),
        ],
      ),
    );
  }

  List<Widget> _safetyNet(BuildContext context, SecurityState d) {
    final off = _busy;
    final portShut = !d.port.open;
    final Widget linkPill;
    if (d.linkUp) {
      final since = d.linkSince;
      linkPill = Pill(since == null ? 'Link up' : 'Link up since ${dayClock(since)}', tone: Tone.green);
    } else {
      final down = d.linkDownSince;
      linkPill = Pill(down == null ? 'Link down' : 'Link down since ${dayClock(down)}', tone: Tone.red);
    }
    final Widget rulePill;
    if (!portShut) {
      rulePill = const Pill('The port is open');
    } else if (d.ruleInEffect) {
      final at = d.ruleCheckedAt;
      rulePill = Pill(at == null ? 'In effect' : 'In effect · checked ${agoText(at)}', tone: Tone.green);
    } else {
      rulePill = const Pill('Not in effect', tone: Tone.red);
    }
    final until = d.emergencyUntil;
    return <Widget>[
      const SectionTitle('Safety net', top: 20, bottom: 2),
      const HelpText('So that closing the port can never lock you out.', size: 13, padding: EdgeInsets.fromLTRB(4, 0, 4, 8)),
      Card(
        margin: EdgeInsets.zero,
        clipBehavior: Clip.antiAlias,
        child: Column(
          children: [
            _SwitchRow(
              title: 'Test before closing',
              text: 'Tests a connection through the link first. After closing you have 5 minutes to confirm, or the port opens again by itself.',
              value: _on('testBeforeClosing', d.testBeforeClosing),
              onChanged: off ? null : (bool v) => _setting('testBeforeClosing', v),
            ),
            const RowDivider(),
            _SwitchRow(
              title: 'Link watchdog',
              text: 'If the link is down for 10 minutes while the port is closed, the port switches to "only allowed addresses" and the admins are alerted.',
              value: _on('watchdog', d.watchdogOn),
              onChanged: off ? null : (bool v) => _setting('watchdog', v),
              extra: linkPill,
            ),
            const RowDivider(),
            _ActionRow(
              title: 'Port rule check',
              text: 'Every 10 minutes SI Remote checks that the rule is really in effect. An update or a domain policy can remove it.',
              extra: rulePill,
              action: TextButton(onPressed: off ? null : _checkRule, child: const Text('Check now')),
            ),
            const RowDivider(),
            _ActionRow(
              title: 'Restart the link',
              text: 'PCs reconnect within a minute.',
              action: TextButton(onPressed: off ? null : _restartLink, child: const Text('Restart')),
            ),
            const RowDivider(),
            _ActionRow(
              title: 'Emergency access',
              text: 'If the link is down and you cannot get in, open Remote Desktop to your address for 30 minutes. It closes by itself.',
              extra: d.emergencyOn
                  ? Pill(
                      '${until == null ? 'Open' : 'Open until ${clock(until)}'}${_emergencyFor(d.emergencyAddress)}',
                      tone: Tone.amber,
                    )
                  : null,
              action: d.emergencyOn
                  ? TextButton(onPressed: off ? null : _emergencyEnd, child: const Text('End now'))
                  : TextButton(onPressed: off ? null : _emergencyOpen, child: const Text('Open…')),
            ),
          ],
        ),
      ),
    ];
  }

  /// " · 203.0.113.7" after "Open until …". The server's own window can also open it to any address.
  static String _emergencyFor(String address) {
    if (address.isEmpty) return '';
    return address == 'any' ? ' · any address' : ' · $address';
  }

  List<Widget> _offenders(BuildContext context, SecurityState d) {
    final off = _busy;
    final autoBlock = _on('autoBlock', d.autoBlock);
    final rows = <Widget>[];
    for (final o in d.offenders) {
      rows.add(const RowDivider());
      rows.add(_offenderRow(context, o, autoBlock, off));
    }
    if (d.offenders.isEmpty) {
      rows.add(const RowDivider());
      rows.add(Padding(
        padding: const EdgeInsets.all(16),
        child: Text('No outside address has failed 10 times in the last 24 hours.', style: TextStyle(color: Theme.of(context).colorScheme.onSurfaceVariant)),
      ));
    }
    return <Widget>[
      const SectionTitle('Repeat offenders', top: 20, bottom: 2),
      const HelpText('Outside addresses with 10 or more failed sign-ins in 24 hours.', size: 13, padding: EdgeInsets.fromLTRB(4, 0, 4, 8)),
      Card(
        margin: EdgeInsets.zero,
        clipBehavior: Clip.antiAlias,
        child: Column(
          children: [
            _SwitchRow(
              title: 'Block automatically',
              text: 'For 24 hours, without asking you.',
              value: autoBlock,
              onChanged: off ? null : (bool v) => _setting('autoBlock', v),
            ),
            ...rows,
          ],
        ),
      ),
    ];
  }

  Widget _offenderRow(BuildContext context, Offender o, bool autoBlock, bool off) {
    final scheme = Theme.of(context).colorScheme;
    final small = TextStyle(fontSize: 13, height: 18 / 13, color: scheme.onSurfaceVariant);
    final Widget status;
    Widget? action;
    if (o.status == 'blocked') {
      status = Pill(autoBlock ? 'Blocked 24 h' : 'Blocked', tone: Tone.green);
      action = TextButton(onPressed: off ? null : () => _block(o.ip, false), child: const Text('Unblock'));
    } else if (o.status == 'port-closed') {
      status = const Pill('Port closed', tone: Tone.blue);
    } else {
      status = const Pill('Not blocked', tone: Tone.red);
      action = TextButton(onPressed: off ? null : () => _block(o.ip, true), child: const Text('Block'));
    }
    final act = action;
    final last = o.last;
    return Padding(
      padding: const EdgeInsets.fromLTRB(16, 10, 8, 6),
      child: Row(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text(o.ip, style: kMono.copyWith(fontSize: 15, height: 24 / 15)),
                // A blocked address is listed even without failures in the last 24 hours (blocked by hand).
                Text(
                  o.n > 0
                      ? 'Tried: ${o.tried.isEmpty ? '—' : o.tried.join(', ')} · ${grouped(o.n)} failed'
                      : 'No failed sign-ins in the last 24 hours',
                  style: small,
                ),
                if (last != null) Text('Last attempt ${dayClock(last)}', style: small),
              ],
            ),
          ),
          const SizedBox(width: 8),
          Column(
            crossAxisAlignment: CrossAxisAlignment.end,
            children: [
              status,
              if (act != null) act,
            ],
          ),
        ],
      ),
    );
  }

  List<Widget> _direct(BuildContext context, SecurityState d) {
    final scheme = Theme.of(context).colorScheme;
    final off = _busy;
    final small = TextStyle(fontSize: 13, height: 18 / 13, color: scheme.onSurfaceVariant);
    final rows = <Widget>[];
    for (var i = 0; i < d.direct.length; i++) {
      final s = d.direct[i];
      final since = s.since;
      if (i > 0) rows.add(const RowDivider());
      rows.add(Padding(
        padding: const EdgeInsets.fromLTRB(16, 12, 16, 14),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Row(
              children: [
                Avatar(s.user, size: 36),
                const SizedBox(width: 12),
                Expanded(
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      Text(s.user, style: const TextStyle(fontSize: 16, height: 24 / 16)),
                      Text('${s.pc.isEmpty ? 'Unknown PC' : s.pc} · ${s.address.isEmpty ? 'unknown address' : s.address}', style: small),
                      if (since != null) Text('Connected directly since ${dayClock(since)}', style: small),
                    ],
                  ),
                ),
              ],
            ),
            const SizedBox(height: 12),
            Wrap(
              spacing: 8,
              runSpacing: 8,
              children: [
                OutlinedButton(
                  style: OutlinedButton.styleFrom(foregroundColor: scheme.error, side: BorderSide(color: scheme.error)),
                  onPressed: off ? null : () => _signOff(s),
                  child: const Text('Sign off'),
                ),
                if (s.address.isNotEmpty)
                  OutlinedButton(onPressed: off ? null : () => _block(s.address, true), child: const Text('Block address')),
              ],
            ),
          ],
        ),
      ));
    }
    if (rows.isEmpty) {
      rows.add(Padding(padding: const EdgeInsets.all(16), child: Text('Nobody is signed in without SI Remote right now.', style: small)));
    }
    return <Widget>[
      const SectionTitle('Signed in without SI Remote', top: 20, bottom: 2),
      const HelpText('The PC name comes from the device and can be faked. Check the address.', size: 13, padding: EdgeInsets.fromLTRB(4, 0, 4, 8)),
      Card(margin: EdgeInsets.zero, clipBehavior: Clip.antiAlias, child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: rows)),
    ];
  }

  List<Widget> _mail(BuildContext context, SecurityState d) {
    final off = _busy;
    final to = d.mailTo.isEmpty ? 'the super-admins and this server’s admins' : listText(d.mailTo, max: 2);
    final rows = <Widget>[];
    for (var i = 0; i < kMailKinds.length; i++) {
      final k = kMailKinds[i];
      if (i > 0) rows.add(const RowDivider());
      rows.add(_SwitchRow(
        title: _mailLabels[k] ?? k,
        value: _on(k, d.mail[k] ?? true),
        onChanged: off ? null : (bool v) => _setting(k, v),
      ));
    }
    return <Widget>[
      const SectionTitle('E-mail the admins when', top: 20, bottom: 2),
      HelpText('Sent to $to.', size: 13, padding: const EdgeInsets.fromLTRB(4, 0, 4, 8)),
      Card(margin: EdgeInsets.zero, clipBehavior: Clip.antiAlias, child: Column(children: rows)),
    ];
  }
}

// ───────────── pieces of the page ─────────────

class _CardLabel extends StatelessWidget {
  const _CardLabel(this.text);

  final String text;

  @override
  Widget build(BuildContext context) {
    return Text(
      text,
      style: TextStyle(fontSize: 12, height: 16 / 12, fontWeight: FontWeight.w500, letterSpacing: 0.5, color: Theme.of(context).colorScheme.onSurfaceVariant),
    );
  }
}

/// The coloured card at the top: open (red), some addresses or waiting (amber), closed (green).
class _AlertCard extends StatelessWidget {
  const _AlertCard({required this.tone, required this.icon, required this.title, required this.text, required this.actions});

  final Tone tone;
  final IconData icon;
  final String title;
  final String text;
  final List<Widget> actions;

  @override
  Widget build(BuildContext context) {
    final c = ToneColors.of(context, tone);
    final scheme = Theme.of(context).colorScheme;
    return Container(
      padding: const EdgeInsets.all(16),
      decoration: BoxDecoration(color: c.back, border: Border.all(color: c.line), borderRadius: BorderRadius.circular(12)),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Row(
            children: [
              Container(
                width: 40,
                height: 40,
                alignment: Alignment.center,
                decoration: BoxDecoration(color: scheme.surfaceContainerLowest, shape: BoxShape.circle),
                child: Icon(icon, color: c.fore),
              ),
              const SizedBox(width: 12),
              Expanded(child: Text(title, style: TextStyle(fontSize: 16, height: 22 / 16, fontWeight: FontWeight.w700, color: c.fore))),
            ],
          ),
          const SizedBox(height: 10),
          Text(text, style: TextStyle(color: scheme.onSurface)),
          const SizedBox(height: 14),
          Wrap(spacing: 8, runSpacing: 8, children: actions),
        ],
      ),
    );
  }
}

/// A row with a switch on the right (the whole row can be tapped).
class _SwitchRow extends StatelessWidget {
  const _SwitchRow({required this.title, required this.value, required this.onChanged, this.text, this.extra});

  final String title;
  final String? text;
  final bool value;
  final ValueChanged<bool>? onChanged;
  final Widget? extra;

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    final change = onChanged;
    final t = text;
    final more = extra;
    return InkWell(
      onTap: change == null ? null : () => change(!value),
      child: ConstrainedBox(
        constraints: const BoxConstraints(minHeight: 60),
        child: Padding(
          padding: const EdgeInsets.fromLTRB(16, 8, 12, 8),
          child: Row(
            children: [
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  mainAxisSize: MainAxisSize.min,
                  children: [
                    Text(title, style: const TextStyle(fontSize: 16, height: 24 / 16)),
                    if (t != null) Text(t, style: TextStyle(fontSize: 13, height: 18 / 13, color: scheme.onSurfaceVariant)),
                    if (more != null) Padding(padding: const EdgeInsets.only(top: 4), child: more),
                  ],
                ),
              ),
              const SizedBox(width: 12),
              Switch(value: value, onChanged: change),
            ],
          ),
        ),
      ),
    );
  }
}

/// A row with a text button on the right.
class _ActionRow extends StatelessWidget {
  const _ActionRow({required this.title, required this.text, required this.action, this.extra});

  final String title;
  final String text;
  final Widget action;
  final Widget? extra;

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    final more = extra;
    return ConstrainedBox(
      constraints: const BoxConstraints(minHeight: 60),
      child: Padding(
        padding: const EdgeInsets.fromLTRB(16, 8, 8, 8),
        child: Row(
          children: [
            Expanded(
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                mainAxisSize: MainAxisSize.min,
                children: [
                  Text(title, style: const TextStyle(fontSize: 16, height: 24 / 16)),
                  Text(text, style: TextStyle(fontSize: 13, height: 18 / 13, color: scheme.onSurfaceVariant)),
                  if (more != null) Padding(padding: const EdgeInsets.only(top: 4), child: more),
                ],
              ),
            ),
            const SizedBox(width: 8),
            action,
          ],
        ),
      ),
    );
  }
}

/// Board P5c: the time left to confirm a closing, counted down every second from the server's deadline.
class _Countdown extends StatefulWidget {
  const _Countdown({required this.until, required this.running, required this.onExpired});

  final DateTime? until;

  /// False while the tab is not visible: the clock then stops.
  final bool running;
  final VoidCallback onExpired;

  @override
  State<_Countdown> createState() => _CountdownState();
}

class _CountdownState extends State<_Countdown> {
  Timer? _timer;

  @override
  void initState() {
    super.initState();
    if (widget.running) _start();
  }

  @override
  void didUpdateWidget(covariant _Countdown oldWidget) {
    super.didUpdateWidget(oldWidget);
    if (widget.running && _timer == null) {
      _start();
    } else if (!widget.running) {
      _stop();
    }
  }

  @override
  void dispose() {
    _stop();
    super.dispose();
  }

  void _start() {
    _timer = Timer.periodic(const Duration(seconds: 1), (Timer t) {
      if (!mounted) return;
      setState(() {});
      final u = widget.until;
      if (u != null && !u.isAfter(DateTime.now())) widget.onExpired();
    });
  }

  void _stop() {
    _timer?.cancel();
    _timer = null;
  }

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    final u = widget.until;
    final left = u == null ? Duration.zero : u.difference(DateTime.now());
    final secs = left.isNegative ? 0 : left.inSeconds;
    final shown = '${secs ~/ 60}:${(secs % 60).toString().padLeft(2, '0')}';
    final fraction = (secs / 300).clamp(0.0, 1.0).toDouble();
    return Card(
      margin: EdgeInsets.zero,
      child: Padding(
        padding: const EdgeInsets.all(16),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            _CardLabel('Time left to confirm'.toUpperCase()),
            const SizedBox(height: 2),
            Text(shown, style: const TextStyle(fontSize: 32, height: 40 / 32, fontWeight: FontWeight.w400)),
            Padding(
              padding: const EdgeInsets.fromLTRB(0, 8, 0, 10),
              child: ClipRRect(
                borderRadius: BorderRadius.circular(2),
                child: LinearProgressIndicator(value: fraction, minHeight: 4, color: Tones.warn(context), backgroundColor: scheme.surfaceContainerHighest),
              ),
            ),
            Text(
              'If the time runs out, the port opens again by itself and the admins get an e-mail.',
              style: TextStyle(fontSize: 13, height: 18 / 13, color: scheme.onSurfaceVariant),
            ),
          ],
        ),
      ),
    );
  }
}

// ───────────── sheets ─────────────

/// Board P5b: closing the port. With the test on, the link is checked first; the server then tests a connection
/// through the link and closes the port only when every step passes. Returns true when the port was closed.
class _CloseSheet extends StatefulWidget {
  const _CloseSheet({required this.session, required this.server, required this.test});

  final Session session;
  final Server server;
  final bool test;

  @override
  State<_CloseSheet> createState() => _CloseSheetState();
}

class _CloseSheetState extends State<_CloseSheet> {
  List<CheckStep> _steps = const <CheckStep>[];
  bool _checking = false;
  bool _closing = false;
  bool _ready = true;
  String? _problem;
  String? _note;

  @override
  void initState() {
    super.initState();
    if (widget.test) {
      _checking = true;
      _runCheck();
    }
  }

  /// "Check again".
  void _check() {
    setState(() {
      _checking = true;
      _problem = null;
      _note = null;
    });
    _runCheck();
  }

  Future<void> _runCheck() async {
    final api = widget.session.api;
    if (api == null) return;
    try {
      final r = await api.linkCheck(widget.server.sub);
      if (!mounted) return;
      setState(() {
        _checking = false;
        _steps = r.steps;
        _ready = r.ok;
        if (!r.ok) {
          _problem = 'The SI Remote link is not ready, so closing the port now could lock you out. '
              'Try again in a few minutes, or restart the link first.';
        }
      });
    } on ApiException catch (e) {
      if (widget.session.handleError(e)) return;
      if (!mounted) return;
      setState(() {
        _checking = false;
        _steps = const <CheckStep>[];
        _ready = true;
        _note = 'The link could not be checked from here (${e.message}) The server still tests the link itself before it closes the port.';
      });
    }
  }

  Future<void> _close() async {
    final api = widget.session.api;
    if (api == null || _closing) return;
    setState(() {
      _closing = true;
      _problem = null;
    });
    try {
      final r = await api.closePort(widget.server.sub, test: widget.test);
      if (!mounted) return;
      if (r.ok) {
        Navigator.of(context).pop(true);
        return;
      }
      setState(() {
        _closing = false;
        // With the test, a failed step must be checked again first; without it, Close can simply be tried again.
        if (widget.test) _ready = false;
        if (r.steps.isNotEmpty) _steps = r.steps;
        _problem = r.error.isNotEmpty ? r.error : 'Remote Desktop was left open, because a test did not pass.';
      });
    } on ApiException catch (e) {
      if (widget.session.handleError(e)) return;
      if (mounted) {
        setState(() {
          _closing = false;
          _problem = e.message;
        });
      }
    }
  }

  Widget _step(BuildContext context, bool? ok, String text, {bool busy = false}) {
    final scheme = Theme.of(context).colorScheme;
    final Widget mark;
    if (busy) {
      mark = const SizedBox(width: 24, height: 24, child: Padding(padding: EdgeInsets.all(3), child: CircularProgressIndicator(strokeWidth: 2.5)));
    } else if (ok == true) {
      mark = Container(
        width: 24,
        height: 24,
        decoration: BoxDecoration(color: Tones.ok(context), shape: BoxShape.circle),
        child: const Icon(Icons.check, size: 14, color: Color(0xFFFFFFFF)),
      );
    } else if (ok == false) {
      mark = Container(
        width: 24,
        height: 24,
        decoration: BoxDecoration(color: Tones.bad(context), shape: BoxShape.circle),
        child: const Icon(Icons.close, size: 14, color: Color(0xFFFFFFFF)),
      );
    } else {
      mark = Container(
        width: 24,
        height: 24,
        decoration: BoxDecoration(shape: BoxShape.circle, border: Border.all(color: scheme.outline, width: 2)),
      );
    }
    return ConstrainedBox(
      constraints: const BoxConstraints(minHeight: 44),
      child: Row(
        children: [
          mark,
          const SizedBox(width: 12),
          Expanded(
            child: Text(
              text,
              style: TextStyle(fontSize: 15, height: 20 / 15, color: ok == null && !busy ? scheme.onSurfaceVariant : scheme.onSurface),
            ),
          ),
        ],
      ),
    );
  }

  @override
  Widget build(BuildContext context) {
    final muted = TextStyle(color: Theme.of(context).colorScheme.onSurfaceVariant);
    final problem = _problem;
    final note = _note;
    final lines = <Widget>[];
    if (widget.test) {
      if (_checking) lines.add(_step(context, null, 'Checking the SI Remote link…', busy: true));
      for (final s in _steps) {
        if (lines.isNotEmpty) lines.add(const RowDivider());
        lines.add(_step(context, s.ok, s.text));
      }
      if (lines.isNotEmpty) lines.add(const RowDivider());
      lines.add(_step(context, null, _closing ? 'Testing a connection through the link, then closing the port…' : 'Close the port', busy: _closing));
    }
    return SheetBody(
      title: 'Close Remote Desktop to the internet',
      content: widget.test
          ? <Widget>[
              Text('Before the port closes, SI Remote checks that you can still get in.', style: muted),
              const SizedBox(height: 8),
              ...lines,
              if (note != null) ...[const SizedBox(height: 8), NoteBox(note)],
              if (problem != null) ...[
                const SizedBox(height: 8),
                Text(problem, style: TextStyle(color: Tones.bad(context))),
              ],
              const SizedBox(height: 14),
              const NoteBox('After it closes you have 5 minutes to connect through SI Remote and tap Keep it closed. If you do not, the port opens again by itself.'),
              const SizedBox(height: 16),
            ]
          : <Widget>[
              const NoteBox(
                'Test before closing is off. The port closes at once and stays closed. If SI Remote cannot connect, use Emergency access.',
                tone: Tone.amber,
              ),
              if (problem != null) ...[
                const SizedBox(height: 8),
                Text(problem, style: TextStyle(color: Tones.bad(context))),
              ],
              const SizedBox(height: 16),
            ],
      actions: [
        TextButton(onPressed: _closing ? null : () => Navigator.of(context).pop(false), child: const Text('Cancel')),
        if (widget.test && !_ready)
          TextButton(onPressed: _checking || _closing ? null : _check, child: const Text('Check again')),
        FilledButton(onPressed: _checking || _closing || !_ready ? null : _close, child: const Text('Close the port')),
      ],
    );
  }
}

/// "Allow some addresses…": the addresses that may still reach Remote Desktop directly. Returns them, or null.
class _AllowSheet extends StatefulWidget {
  const _AllowSheet({required this.session, required this.current});

  final Session session;
  final List<String> current;

  @override
  State<_AllowSheet> createState() => _AllowSheetState();
}

class _AllowSheetState extends State<_AllowSheet> {
  late final TextEditingController _list = TextEditingController(text: widget.current.join('\n'));
  String _mine = '';
  String? _error;

  @override
  void initState() {
    super.initState();
    _whoAmI();
  }

  @override
  void dispose() {
    _list.dispose();
    super.dispose();
  }

  Future<void> _whoAmI() async {
    final api = widget.session.api;
    if (api == null) return;
    try {
      final ip = await api.myAddress();
      if (mounted) setState(() => _mine = ip);
    } on ApiException {
      // Only a convenience: the button that adds this phone's address does not appear.
    }
  }

  List<String> get _entries => _list.text.split(RegExp(r'[\s,;]+')).map((String s) => s.trim()).where((String s) => s.isNotEmpty).toList();

  void _addMine() {
    final now = _entries;
    if (now.contains(_mine)) return;
    setState(() {
      _list.text = <String>[...now, _mine].join('\n');
      _error = null;
    });
  }

  void _submit() {
    final list = _entries;
    if (list.isEmpty) {
      setState(() => _error = 'Type at least one address.');
      return;
    }
    for (final a in list) {
      if (!_ipv4Range.hasMatch(a)) {
        setState(() => _error = '$a is not an internet address. Use the form 45.249.164.20 or 45.249.164.0/24.');
        return;
      }
    }
    Navigator.of(context).pop(list);
  }

  @override
  Widget build(BuildContext context) {
    final muted = TextStyle(color: Theme.of(context).colorScheme.onSurfaceVariant);
    return SheetBody(
      title: 'Allow some addresses',
      content: [
        Text(
          'Remote Desktop then accepts direct connections only from these addresses, besides SI Remote. '
          'Everyone else is refused before they can try a password.',
          style: muted,
        ),
        const SizedBox(height: 16),
        TextField(
          controller: _list,
          minLines: 3,
          maxLines: 6,
          keyboardType: TextInputType.multiline,
          autocorrect: false,
          enableSuggestions: false,
          style: kMono,
          decoration: InputDecoration(
            labelText: 'Addresses',
            hintText: '45.249.164.0/24',
            helperText: 'One address or range per line.',
            errorText: _error,
            errorMaxLines: 3,
            border: const OutlineInputBorder(),
          ),
          onChanged: (_) => setState(() => _error = null),
        ),
        if (_mine.isNotEmpty)
          Align(
            alignment: Alignment.centerLeft,
            child: TextButton.icon(
              onPressed: _addMine,
              icon: const Icon(Icons.add, size: 20),
              label: Text('Add this phone’s address ($_mine)'),
            ),
          ),
        const SizedBox(height: 8),
      ],
      actions: [
        TextButton(onPressed: () => Navigator.of(context).pop(), child: const Text('Cancel')),
        FilledButton(onPressed: _submit, child: const Text('Allow only these')),
      ],
    );
  }
}

class _Emergency {
  const _Emergency(this.address, this.notify);

  final String address;
  final bool notify;
}

/// "Emergency access": Remote Desktop opens to one address for 30 minutes.
class _EmergencySheet extends StatefulWidget {
  const _EmergencySheet({required this.session});

  final Session session;

  @override
  State<_EmergencySheet> createState() => _EmergencySheetState();
}

class _EmergencySheetState extends State<_EmergencySheet> {
  final TextEditingController _address = TextEditingController();
  bool _notify = true;
  String? _error;

  @override
  void initState() {
    super.initState();
    _whoAmI();
  }

  @override
  void dispose() {
    _address.dispose();
    super.dispose();
  }

  Future<void> _whoAmI() async {
    final api = widget.session.api;
    if (api == null) return;
    try {
      final ip = await api.myAddress();
      if (mounted && _address.text.isEmpty && _ipv4.hasMatch(ip)) setState(() => _address.text = ip);
    } on ApiException {
      // The admin types the address.
    }
  }

  void _submit() {
    final a = _address.text.trim();
    if (!_ipv4.hasMatch(a)) {
      setState(() => _error = 'Type one internet address, for example 49.36.112.20.');
      return;
    }
    Navigator.of(context).pop(_Emergency(a, _notify));
  }

  @override
  Widget build(BuildContext context) {
    return SheetBody(
      title: 'Emergency access',
      content: [
        const Text('Remote Desktop will accept connections from one address for 30 minutes, then close by itself. Use it only when SI Remote cannot connect.'),
        const SizedBox(height: 16),
        TextField(
          controller: _address,
          autocorrect: false,
          enableSuggestions: false,
          keyboardType: TextInputType.text,
          style: kMono,
          decoration: InputDecoration(
            labelText: 'Allow this address',
            helperText: 'Filled in with the address this phone uses now. If you will connect from a PC, type that PC’s internet address.',
            helperMaxLines: 3,
            errorText: _error,
            errorMaxLines: 3,
            border: const OutlineInputBorder(),
          ),
          onChanged: (_) => setState(() => _error = null),
        ),
        const SizedBox(height: 4),
        CheckboxListTile(
          contentPadding: EdgeInsets.zero,
          controlAffinity: ListTileControlAffinity.leading,
          value: _notify,
          onChanged: (bool? v) => setState(() => _notify = v ?? false),
          title: const Text('E-mail the other admins when it opens and when it ends'),
        ),
        const SizedBox(height: 8),
      ],
      actions: [
        TextButton(onPressed: () => Navigator.of(context).pop(), child: const Text('Cancel')),
        FilledButton(onPressed: _submit, child: const Text('Open for 30 minutes')),
      ],
    );
  }
}
