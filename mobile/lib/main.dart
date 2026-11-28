import 'package:flutter/material.dart';

import 'poller.dart';
import 'screens/home_screen.dart';
import 'screens/pair_screen.dart';
import 'session.dart';
import 'theme.dart';

Future<void> main() async {
  WidgetsFlutterBinding.ensureInitialized();
  final session = Session();
  runApp(SiRemoteApp(session: session));
  await session.load();
}

class SiRemoteApp extends StatefulWidget {
  const SiRemoteApp({super.key, required this.session});

  final Session session;

  @override
  State<SiRemoteApp> createState() => _SiRemoteAppState();
}

class _SiRemoteAppState extends State<SiRemoteApp> {
  final GlobalKey<NavigatorState> _navigator = GlobalKey<NavigatorState>();
  bool _wasSignedIn = false;

  @override
  void initState() {
    super.initState();
    widget.session.addListener(_sessionChanged);
  }

  @override
  void dispose() {
    widget.session.removeListener(_sessionChanged);
    super.dispose();
  }

  void _sessionChanged() {
    final signedIn = widget.session.login != null;
    if (_wasSignedIn && !signedIn) {
      // Signed out (or removed from the device list): close every page and dialog that was open on top of the app.
      _navigator.currentState?.popUntil((route) => route.isFirst);
    }
    _wasSignedIn = signedIn;
  }

  @override
  Widget build(BuildContext context) {
    return MaterialApp(
      title: 'SI Remote Admin',
      navigatorKey: _navigator,
      navigatorObservers: <NavigatorObserver>[pageRoutes],
      debugShowCheckedModeBanner: false,
      theme: buildTheme(Brightness.light),
      darkTheme: buildTheme(Brightness.dark),
      themeMode: ThemeMode.system,
      home: ListenableBuilder(
        listenable: widget.session,
        builder: (BuildContext context, Widget? child) {
          final s = widget.session;
          if (!s.ready) return const _Splash();
          final login = s.login;
          if (login == null) return PairScreen(session: s);
          return HomeScreen(key: ValueKey<String>(login.deviceId), session: s);
        },
      ),
    );
  }
}

class _Splash extends StatelessWidget {
  const _Splash();

  @override
  Widget build(BuildContext context) {
    return const Scaffold(body: Center(child: CircularProgressIndicator()));
  }
}
