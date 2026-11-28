import 'dart:async';

import 'package:flutter/widgets.dart';

/// Tells a screen when another full page covers it, so that it can stop asking servers for news.
/// Registered with the app's navigator in main.dart. Sheets and dialogs are not pages, so they do not count.
final RouteObserver<PageRoute<dynamic>> pageRoutes = RouteObserver<PageRoute<dynamic>>();

/// A server tab that can load its data again (the app bar's Refresh button asks the visible one).
abstract class Reloadable {
  Future<void> reload();
}

/// Calls [tick] every so often while it is started. Each server tab has its own and starts it only while it is the
/// visible tab, so that the phone never asks a server for news nobody is looking at.
class Poller {
  Poller(this.tick);

  final Future<void> Function() tick;
  Timer? _timer;
  Duration _every = Duration.zero;

  bool get running => _timer != null;

  /// Asks every [every] from now on. Calling it again with the same interval keeps the running timer.
  void start(Duration every) {
    if (_timer != null && every == _every) return;
    _timer?.cancel();
    _every = every;
    _timer = Timer.periodic(every, (Timer t) => unawaited(tick()));
  }

  void stop() {
    _timer?.cancel();
    _timer = null;
  }
}
