import 'package:flutter/material.dart';

import '../api.dart';
import '../session.dart';
import 'activity_screen.dart';
import 'approvals_screen.dart';
import 'devices_screen.dart';
import 'servers_screen.dart';
import 'super_home_screen.dart';

enum _Page { home, servers, requests, activity, devices }

/// The signed-in app: a bottom bar with Servers, Devices and, for super-admins, Requests and Activity.
class HomeScreen extends StatefulWidget {
  const HomeScreen({super.key, required this.session});

  final Session session;

  @override
  State<HomeScreen> createState() => _HomeScreenState();
}

class _HomeScreenState extends State<HomeScreen> with WidgetsBindingObserver {
  late _Page _page = widget.session.isSuper ? _Page.home : _Page.servers;
  int _waiting = 0;

  Session get _session => widget.session;

  List<_Page> get _pages => <_Page>[
        if (_session.isSuper) _Page.home,
        _Page.servers,
        if (_session.isSuper) _Page.requests,
        if (_session.isSuper) _Page.activity,
        _Page.devices,
      ];

  @override
  void initState() {
    super.initState();
    WidgetsBinding.instance.addObserver(this);
    _session.refresh();
    _loadWaiting();
  }

  @override
  void dispose() {
    WidgetsBinding.instance.removeObserver(this);
    super.dispose();
  }

  @override
  void didChangeAppLifecycleState(AppLifecycleState state) {
    if (state == AppLifecycleState.resumed) {
      _session.refresh();
      _loadWaiting();
    }
  }

  /// How many new servers wait for approval (shown as a number on the Requests tab).
  Future<void> _loadWaiting() async {
    final api = _session.api;
    if (api == null || !_session.isSuper) return;
    try {
      final list = await api.pending();
      if (mounted && list.length != _waiting) setState(() => _waiting = list.length);
    } on ApiException catch (e) {
      _session.handleError(e);
    }
  }

  NavigationDestination _destination(_Page page) {
    switch (page) {
      case _Page.home:
        return const NavigationDestination(icon: Icon(Icons.home), label: 'Home');
      case _Page.servers:
        return const NavigationDestination(icon: Icon(Icons.dns), label: 'Servers');
      case _Page.requests:
        return NavigationDestination(
          icon: Badge(isLabelVisible: _waiting > 0, label: Text('$_waiting'), child: const Icon(Icons.inbox)),
          label: 'Requests',
        );
      case _Page.activity:
        return const NavigationDestination(icon: Icon(Icons.history), label: 'Activity');
      case _Page.devices:
        return const NavigationDestination(icon: Icon(Icons.devices), label: 'Devices');
    }
  }

  Widget _body(_Page page) {
    switch (page) {
      case _Page.home:
        return SuperHomeScreen(
          session: _session,
          waiting: _waiting,
          onGo: (String name) => setState(() {
            _page = const <String, _Page>{
              'servers': _Page.servers,
              'requests': _Page.requests,
              'devices': _Page.devices,
              'activity': _Page.activity,
            }[name] ?? _Page.home;
          }),
        );
      case _Page.servers:
        return ServersScreen(session: _session);
      case _Page.requests:
        return ApprovalsScreen(
          session: _session,
          onCount: (int n) {
            if (mounted && n != _waiting) setState(() => _waiting = n);
          },
        );
      case _Page.activity:
        return ActivityScreen(session: _session);
      case _Page.devices:
        return DevicesScreen(session: _session);
    }
  }

  @override
  Widget build(BuildContext context) {
    final pages = _pages;
    final page = pages.contains(_page) ? _page : pages.first;
    return Scaffold(
      body: _body(page),
      bottomNavigationBar: NavigationBar(
        selectedIndex: pages.indexOf(page),
        onDestinationSelected: (int i) => setState(() => _page = pages[i]),
        destinations: [for (final p in pages) _destination(p)],
      ),
    );
  }
}
