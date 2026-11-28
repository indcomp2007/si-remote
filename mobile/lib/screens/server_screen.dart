import 'dart:async';

import 'package:flutter/material.dart';

import '../api.dart';
import '../format.dart';
import '../models.dart';
import '../poller.dart';
import '../session.dart';
import '../widgets.dart';
import 'live_card.dart';
import 'network_tab.dart';
import 'security_tab.dart';
import 'server_tabs.dart';
import 'users_tab.dart';
import 'web_screen.dart';

enum _Tab { overview, network, pcs, users, security, key, admins, activity }

/// The tabs in the order they are shown (the boards' order). The Network tab is there only when [network] is true.
List<_Tab> _tabsFor(bool network) => <_Tab>[
      _Tab.overview,
      if (network) _Tab.network,
      _Tab.pcs,
      _Tab.users,
      _Tab.security,
      _Tab.key,
      _Tab.admins,
      _Tab.activity,
    ];

String _label(_Tab t) {
  switch (t) {
    case _Tab.overview:
      return 'Overview';
    case _Tab.network:
      return 'Network';
    case _Tab.pcs:
      return 'PCs';
    case _Tab.users:
      return 'Users';
    case _Tab.security:
      return 'Security';
    case _Tab.key:
      return 'Key';
    case _Tab.admins:
      return 'Admins';
    case _Tab.activity:
      return 'Activity';
  }
}

/// One server: overview and the full dashboard, its network, its PCs (allow, block, remove, USB drives), the people who
/// sign in and what they may use, its security, the client key, its admins and its activity.
///
/// Only the visible tab asks for news (and none while the app is in the background or another page covers this one).
/// While the screen is open the server is woken every 60 seconds, so that it and its PCs answer quickly.
class ServerScreen extends StatefulWidget {
  const ServerScreen({super.key, required this.session, required this.server});

  final Session session;

  /// The server as the list showed it; replaced by a fresh copy as soon as the details have loaded.
  final Server server;

  @override
  State<ServerScreen> createState() => _ServerScreenState();
}

class _ServerScreenState extends State<ServerScreen> with TickerProviderStateMixin, WidgetsBindingObserver implements RouteAware {
  late TabController _tabs;

  /// The tabs now shown. Network is in only for a super-admin when the server's live data says the page is switched on.
  List<_Tab> _order = _tabsFor(false);

  /// The server's live data said `network: true` (missing = false).
  bool _networkOn = false;
  final GlobalKey<LiveCardState> _liveKey = GlobalKey<LiveCardState>();
  final GlobalKey<NetworkTabState> _networkKey = GlobalKey<NetworkTabState>();
  final GlobalKey<UsersTabState> _usersKey = GlobalKey<UsersTabState>();
  final GlobalKey<SecurityTabState> _securityKey = GlobalKey<SecurityTabState>();
  ServerDetail? _detail;
  String? _error;
  bool _busy = false;
  bool _foreground = true;

  /// Another page (the full dashboard, a person's access …) is on top of this screen.
  bool _covered = false;
  int _shown = 0;
  int _loadSeq = 0;
  Timer? _wakeTimer;
  DateTime? _wokeAt;

  /// The last wake also asked the server's PCs to report in quickly (it was sent while the PCs tab was open).
  bool _wokePcs = false;

  Session get _session => widget.session;
  String get _sub => widget.server.sub;
  Server get _server => _detail?.server ?? widget.server;
  bool get _isSuper => _session.isSuper || _detail?.role == 'super';
  _Tab get _current => _shown < _order.length ? _order[_shown] : _Tab.overview;
  bool get _showNetwork => _isSuper && _networkOn;

  @override
  void initState() {
    super.initState();
    _tabs = TabController(length: _order.length, vsync: this);
    _tabs.addListener(_tabChanged);
    WidgetsBinding.instance.addObserver(this);
    _load();
    _wake();
    _wakeTimer = Timer.periodic(const Duration(seconds: 60), (Timer t) {
      if (_foreground) _wake();
    });
  }

  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    final route = ModalRoute.of(context);
    if (route is PageRoute<dynamic>) pageRoutes.subscribe(this, route);
  }

  @override
  void dispose() {
    pageRoutes.unsubscribe(this);
    _wakeTimer?.cancel();
    WidgetsBinding.instance.removeObserver(this);
    _tabs.removeListener(_tabChanged);
    _tabs.dispose();
    super.dispose();
  }

  // RouteAware: another page came on top of this screen, or went away again.
  @override
  void didPushNext() {
    if (mounted) setState(() => _covered = true);
  }

  @override
  void didPopNext() {
    if (mounted) setState(() => _covered = false);
  }

  @override
  void didPush() {}

  @override
  void didPop() {}

  @override
  void didChangeAppLifecycleState(AppLifecycleState state) {
    final fg = state == AppLifecycleState.resumed;
    if (fg == _foreground || !mounted) return;
    setState(() => _foreground = fg);
    if (fg) _wake();
  }

  void _tabChanged() {
    if (!mounted || _tabs.index == _shown) return;
    setState(() => _shown = _tabs.index);
    if (_current == _Tab.pcs) {
      // Opening the PCs tab makes the PCs check in often, so that USB changes show up soon.
      _wake(soon: true);
      _load();
    }
  }

  /// Shows or hides the Network tab. A new tab controller is made when the list changes; if the Network tab was open when it
  /// goes away, the overview is shown.
  void _syncTabs() {
    if (!mounted) return;
    final wanted = _tabsFor(_showNetwork);
    if (wanted.length == _order.length) return;
    final keep = _current;
    final index = wanted.contains(keep) ? wanted.indexOf(keep) : 0;
    final old = _tabs;
    old.removeListener(_tabChanged);
    final fresh = TabController(length: wanted.length, vsync: this, initialIndex: index);
    fresh.addListener(_tabChanged);
    setState(() {
      _tabs = fresh;
      _order = wanted;
      _shown = index;
    });
    WidgetsBinding.instance.addPostFrameCallback((_) => old.dispose());
  }

  /// Every answer of the live card: only the server's own word decides whether the Network tab exists.
  void _liveInfo(LiveInfo info) {
    if (!mounted) return;
    _networkOn = info.network;
    _syncTabs();
  }

  /// True for the tab that is on screen now, while the app is in front and no other page covers this one.
  bool _visible(_Tab t) => _foreground && !_covered && _current == t;

  Future<void> _load() async {
    final api = _session.api;
    if (api == null) return;
    final seq = ++_loadSeq;
    try {
      final d = await api.server(_sub);
      if (!mounted || seq != _loadSeq) return;
      setState(() {
        _detail = d;
        _error = null;
      });
      _syncTabs();
    } on ApiException catch (e) {
      if (_session.handleError(e)) return;
      if (mounted && seq == _loadSeq) setState(() => _error = e.message);
    }
  }

  /// Asks the server's monitor to answer quickly for a few minutes, and, while the PCs tab is open, its PCs too (they then report in
  /// every 15 seconds). A refused wake only means slower answers.
  /// With [soon], nothing is sent when a wake that asked for the same was sent less than 20 seconds ago.
  Future<void> _wake({bool soon = false}) async {
    final s = _server;
    final api = _session.api;
    if (api == null || s.legacy || !s.relay) return;
    final pcs = _current == _Tab.pcs;
    final last = _wokeAt;
    if (soon && last != null && DateTime.now().difference(last).inSeconds < 20 && (_wokePcs || !pcs)) return;
    _wokeAt = DateTime.now();
    _wokePcs = pcs;
    try {
      await api.wake(_sub, pcs: pcs);
    } on ApiException catch (e) {
      _session.handleError(e);
    }
  }

  /// Runs one change on the service, then reloads. Returns true when it worked; problems are shown in a message.
  Future<bool> _do(Future<void> Function(Api api) work, {String? done}) async {
    final api = _session.api;
    if (api == null || _busy || !mounted) return false;
    setState(() => _busy = true);
    bool ok = false;
    try {
      await work(api);
      ok = true;
      if (done != null && mounted) showMessage(context, done);
    } on ApiException catch (e) {
      if (!_session.handleError(e) && mounted) showMessage(context, e.message, error: true);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
    if (ok) await _load();
    return ok;
  }

  Future<void> _refreshOverview() async {
    final live = _liveKey.currentState;
    await Future.wait<void>(<Future<void>>[_load(), if (live != null) live.reload()]);
  }

  /// The app bar's Refresh: loads the visible tab again.
  void _refresh() {
    switch (_current) {
      case _Tab.overview:
        _refreshOverview();
      case _Tab.network:
        _networkKey.currentState?.reload();
      case _Tab.users:
        _usersKey.currentState?.reload();
      case _Tab.security:
        _securityKey.currentState?.reload();
      case _Tab.pcs:
      case _Tab.key:
      case _Tab.admins:
      case _Tab.activity:
        _load();
    }
  }

  // ───────────── PCs ─────────────

  Future<void> _pcAction(Pc pc, String verb) async {
    final name = pc.name.isEmpty ? 'this PC' : pc.name;
    if (verb == 'block') {
      final go = await confirm(
        context,
        title: 'Block $name?',
        message: '$name cannot connect to the server until you allow it again. Anyone using it is disconnected.',
        confirmLabel: 'Block',
        danger: true,
      );
      if (!go) return;
    } else if (verb == 'remove') {
      final go = await confirm(
        context,
        title: 'Remove $name?',
        message: '$name loses its access for good. To use it again, SI Remote has to be set up on it again with the client key.',
        confirmLabel: 'Remove',
        danger: true,
      );
      if (!go) return;
    }
    final String done = verb == 'block' ? 'PC blocked.' : (verb == 'unblock' ? 'PC allowed.' : 'PC removed.');
    await _do((Api api) => api.pcAction(_sub, pc.id, verb), done: done);
  }

  /// Several PCs at once (and every USB change, also for one PC).
  Future<bool> _pcBatch(List<Pc> pcs, String action, String mode) async {
    if (pcs.isEmpty) return false;
    final what = pcs.length == 1 ? (pcs.first.name.isEmpty ? 'this PC' : pcs.first.name) : '${pcs.length} PCs';
    if (action == 'block') {
      final go = await confirm(
        context,
        title: 'Block $what?',
        message: 'They cannot connect to the server until you allow them again. Anyone using them is disconnected.',
        confirmLabel: 'Block',
        danger: true,
      );
      if (!go || !mounted) return false;
    } else if (action == 'remove') {
      final go = await confirm(
        context,
        title: 'Remove $what?',
        message: 'They lose their access for good. To use them again, SI Remote has to be set up on them again with the client key.',
        confirmLabel: 'Remove',
        danger: true,
      );
      if (!go || !mounted) return false;
    }
    var changed = pcs.length;
    final ok = await _do((Api api) async {
      changed = await api.pcsBatch(_sub, <String>[for (final p in pcs) p.id], action, mode: mode);
    });
    if (!ok || !mounted) return ok;
    final count = plural(changed, 'PC', 'PCs');
    final String done;
    if (action == 'usb') {
      done = 'USB drives set to ${usbLabel(mode)} on $count. A PC applies it within about 5 minutes while it is on.';
    } else if (action == 'block') {
      done = '$count blocked.';
    } else if (action == 'unblock') {
      done = '$count allowed.';
    } else {
      done = '$count removed.';
    }
    showMessage(context, done);
    if (action == 'usb') _wake();
    return ok;
  }

  // ───────────── client key ─────────────

  Future<void> _copyKey() async {
    final key = _detail?.enrollKey ?? '';
    if (key.isEmpty) return;
    await copyText(context, key, 'Client key copied.');
  }

  Future<void> _emailKey() async {
    await _do((Api api) => api.emailKey(_sub), done: 'The client key was emailed to ${_session.email}.');
  }

  Future<void> _replaceKey() async {
    final go = await confirm(
      context,
      title: 'Replace the client key?',
      message: 'PCs that are already set up keep working. The old key can no longer set up new PCs. Anything that still holds the old key (emails, notes) must be replaced.',
      confirmLabel: 'Replace key',
      danger: true,
    );
    if (!go) return;
    await _do((Api api) => api.rotateKey(_sub), done: 'The client key was replaced.');
  }

  // ───────────── admins ─────────────

  Future<void> _addAdmin() async {
    final choice = await askNewAdmin(context);
    if (choice == null) return;
    bool mailed = true;
    final ok = await _do((Api api) async {
      mailed = await api.addAdmin(_sub, choice.email, choice.sendKey);
    });
    if (ok && mounted) {
      showMessage(
        context,
        mailed
            ? '${choice.email} is now an admin of this server.'
            : '${choice.email} was added, but the email with the client key could not be sent.',
        error: !mailed,
      );
    }
  }

  Future<void> _removeAdmin(Person admin) async {
    final go = await confirm(
      context,
      title: 'Remove ${admin.email}?',
      message: '${admin.email} can no longer see or change this server.',
      confirmLabel: 'Remove',
      danger: true,
    );
    if (!go) return;
    await _do((Api api) => api.removeAdmin(_sub, admin.email), done: '${admin.email} was removed.');
  }

  // ───────────── super-admin only ─────────────

  Future<void> _rename() async {
    final name = await askText(
      context,
      title: 'Rename server',
      label: 'Name',
      initial: _server.label,
      confirmLabel: 'Rename',
    );
    final label = name?.trim() ?? '';
    if (label.isEmpty || label == _server.label) return;
    await _do((Api api) => api.rename(_sub, label), done: 'Renamed.');
  }

  Future<void> _removeServer() async {
    final s = _server;
    final typed = await askText(
      context,
      title: 'Remove this server?',
      message: 'This removes ${s.name} and everything that belongs to it: its address, its sign-in rules and its list of PCs. '
          'The PCs lose access and the server has to be set up again. This cannot be undone.\n\nType the server ID “$_sub” to confirm.',
      label: 'Server ID',
      confirmLabel: 'Remove',
    );
    if (typed == null) return;
    if (typed.trim() != _sub) {
      if (mounted) showMessage(context, 'That is not the server ID, so nothing was removed.', error: true);
      return;
    }
    final api = _session.api;
    if (api == null || !mounted) return;
    setState(() => _busy = true);
    final problems = await runApi<List<String>>(context, _session, () => api.deleteServer(_sub));
    if (mounted) setState(() => _busy = false);
    if (problems == null || !mounted) return;
    if (problems.isNotEmpty) {
      await showDialog<void>(
        context: context,
        builder: (BuildContext ctx) => AlertDialog(
          title: const Text('Removed, with problems'),
          content: Text('The server was removed, but these items need to be cleaned up by hand:\n\n${problems.join('\n')}'),
          actions: [FilledButton(onPressed: () => Navigator.of(ctx).pop(), child: const Text('OK'))],
        ),
      );
    } else if (mounted) {
      showMessage(context, 'The server was removed.');
    }
    if (mounted) Navigator.of(context).pop();
  }

  // ───────────── full dashboard ─────────────

  /// The same admin window page the Windows app shows, opened on this server's dashboard.
  Future<void> _openFullDashboard() async {
    final s = _server;
    if (s.legacy) {
      showMessage(context, 'This server was set up with version 1 and has no dashboard here. Run the new Server Setup on it.', error: true);
      return;
    }
    if (!s.relay) {
      showMessage(context, 'This server needs the new Server Setup (choose Update) before its dashboard can be opened from here.', error: true);
      return;
    }
    if (!s.online) {
      final go = await confirm(
        context,
        title: 'Server not reporting',
        message: '${s.name} has not reported for a while, so its dashboard may not open. Try anyway?',
        confirmLabel: 'Try anyway',
      );
      if (!go || !mounted) return;
    }
    final api = _session.api;
    final base = _session.login?.base;
    if (api == null || base == null || _busy) return;
    setState(() => _busy = true);
    String? url;
    try {
      await _wake();
      url = await api.ticketUrl('/a/#/s/${Uri.encodeComponent(s.sub)}/dashboard');
    } on ApiException catch (e) {
      if (!_session.handleError(e) && mounted) showMessage(context, e.message, error: true);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
    final link = url;
    if (link == null || !mounted) return;
    await Navigator.of(context).push(
      MaterialPageRoute<void>(
        builder: (BuildContext ctx) => WebScreen(title: s.name, url: link, host: Uri.parse(base).host, onSignOut: _signOutFromPage),
      ),
    );
  }

  void _signOutFromPage() {
    if (mounted) signOutPhone(context, _session);
  }

  // ───────────── screen ─────────────

  Widget _moreMenu() {
    return PopupMenuButton<String>(
      tooltip: 'More',
      enabled: !_busy,
      onSelected: (String v) {
        if (v == 'dashboard') {
          _openFullDashboard();
        } else if (v == 'rename') {
          _rename();
        } else if (v == 'remove') {
          _removeServer();
        }
      },
      itemBuilder: (BuildContext context) => <PopupMenuEntry<String>>[
        const PopupMenuItem<String>(value: 'dashboard', child: Text('Full dashboard')),
        if (_isSuper) const PopupMenuItem<String>(value: 'rename', child: Text('Rename server')),
        if (_isSuper) const PopupMenuItem<String>(value: 'remove', child: Text('Remove server…')),
      ],
    );
  }

  /// A tab that shows what the service knows about the server: waits for the details.
  Widget _needDetail(Widget Function(ServerDetail d) child) {
    final d = _detail;
    if (d != null) return child(d);
    final e = _error;
    if (e != null) return ErrorBox(message: e, onRetry: _load);
    return const Center(child: CircularProgressIndicator());
  }

  Widget _page(_Tab t, Server s, List<Pc> pcs) {
    switch (t) {
      case _Tab.overview:
        return OverviewTab(
          server: s,
          busy: _busy,
          onFullDashboard: _openFullDashboard,
          onRefresh: _refreshOverview,
          live: LiveCard(key: _liveKey, session: _session, server: s, visible: _visible(_Tab.overview), onInfo: _liveInfo),
        );
      case _Tab.network:
        return NetworkTab(key: _networkKey, session: _session, server: s, pcs: _detail?.pcs, visible: _visible(_Tab.network));
      case _Tab.pcs:
        return _needDetail(
          (ServerDetail d) => PcsTab(
            pcs: d.pcs,
            legacy: s.legacy,
            busy: _busy,
            onAction: _pcAction,
            onBatch: _pcBatch,
            onRefresh: _load,
          ),
        );
      case _Tab.users:
        return UsersTab(key: _usersKey, session: _session, server: s, pcs: pcs, visible: _visible(_Tab.users));
      case _Tab.security:
        return SecurityTab(key: _securityKey, session: _session, server: s, visible: _visible(_Tab.security));
      case _Tab.key:
        return _needDetail(
          (ServerDetail d) => KeyTab(
            enrollKey: d.enrollKey,
            legacy: s.legacy,
            busy: _busy,
            onCopy: _copyKey,
            onEmail: _emailKey,
            onReplace: _replaceKey,
            onRefresh: _load,
          ),
        );
      case _Tab.admins:
        return _needDetail(
          (ServerDetail d) => AdminsTab(
            admins: d.admins,
            isSuper: _isSuper,
            busy: _busy,
            onAdd: _addAdmin,
            onRemove: _removeAdmin,
            onRefresh: _load,
          ),
        );
      case _Tab.activity:
        return _needDetail((ServerDetail d) => ActivityTab(lines: d.audit, onRefresh: _load));
    }
  }

  @override
  Widget build(BuildContext context) {
    final s = _server;
    final pcs = _detail?.pcs ?? const <Pc>[];
    final onUsers = _current == _Tab.users;
    return Scaffold(
      appBar: AppBar(
        title: Text(s.name, maxLines: 1, overflow: TextOverflow.ellipsis),
        actions: onUsers
            ? <Widget>[
                IconButton(
                  tooltip: 'Add a person',
                  icon: const Icon(Icons.person_add_alt_1),
                  onPressed: () => _usersKey.currentState?.addPerson(),
                ),
              ]
            : <Widget>[
                IconButton(tooltip: 'Refresh', icon: const Icon(Icons.refresh), onPressed: _refresh),
                _moreMenu(),
              ],
        bottom: TabBar(
          controller: _tabs,
          isScrollable: true,
          tabAlignment: TabAlignment.start,
          tabs: <Widget>[for (final t in _order) Tab(text: _label(t))],
        ),
      ),
      body: Column(
        children: [
          if (_busy) const LinearProgressIndicator(minHeight: 3),
          Expanded(
            child: TabBarView(
              controller: _tabs,
              children: <Widget>[
                for (final t in _order) _page(t, s, pcs),
              ],
            ),
          ),
        ],
      ),
    );
  }
}
