import 'dart:convert';

import 'package:flutter/material.dart';
import 'package:webview_flutter/webview_flutter.dart';

import '../widgets.dart';

/// A page of the SI Remote admin window shown inside the app: the same page the Windows app shows.
/// The link that opens it signs this phone in once; the page can only navigate within the service's own address.
/// There is no address bar, and nothing is added to the page. The page's own "Sign out" reaches the app through
/// the SIRemoteHost channel.
class WebScreen extends StatefulWidget {
  const WebScreen({super.key, required this.title, required this.url, required this.host, this.onSignOut});

  final String title;
  final String url;

  /// The only host the page may navigate to.
  final String host;

  /// Called after the page's "Sign out" has closed this screen.
  final VoidCallback? onSignOut;

  @override
  State<WebScreen> createState() => _WebScreenState();
}

class _WebScreenState extends State<WebScreen> {
  late final WebViewController _controller;
  int _progress = 0;
  String? _error;

  @override
  void initState() {
    super.initState();
    _controller = WebViewController()
      ..setJavaScriptMode(JavaScriptMode.unrestricted)
      ..addJavaScriptChannel('SIRemoteHost', onMessageReceived: _onHostMessage)
      ..setNavigationDelegate(
        NavigationDelegate(
          onNavigationRequest: _onNavigation,
          onProgress: (int p) {
            if (mounted) setState(() => _progress = p);
          },
          onPageStarted: (String url) {
            if (mounted) setState(() => _error = null);
          },
          onWebResourceError: (WebResourceError e) {
            if ((e.isForMainFrame ?? true) && mounted) {
              setState(() => _error = 'The page could not be loaded. Check the internet connection and try again.');
            }
          },
        ),
      )
      ..loadRequest(Uri.parse(widget.url));
  }

  /// The page asks the app to sign this phone out (its header's "Sign out").
  void _onHostMessage(JavaScriptMessage message) {
    // 4.7: {"type":"help","url":...,"name":...} — Remote help on the help server, in its own screen limited to that server
    if (message.message.startsWith('{') && mounted) {
      try {
        final m = jsonDecode(message.message);
        final uri = m is Map ? Uri.tryParse('${m['url'] ?? ''}') : null;
        if (m is Map && m['type'] == 'help' && uri != null && uri.scheme == 'https' && uri.query.contains('login=')) {
          final name = '${m['name'] ?? 'PC'}';
          Navigator.of(context).push(MaterialPageRoute<void>(
              builder: (_) => WebScreen(title: 'Remote help · $name', url: uri.toString(), host: uri.host)));
        }
      } catch (_) {/* not one of the page's messages */}
      return;
    }
    if (message.message != 'signout' || !mounted) return;
    final then = widget.onSignOut;
    Navigator.of(context).pop();
    if (then != null) then();
  }

  NavigationDecision _onNavigation(NavigationRequest request) {
    final uri = Uri.tryParse(request.url);
    if (uri == null) return NavigationDecision.prevent;
    final download = uri.scheme == 'blob' || uri.scheme == 'data' || uri.path.toLowerCase().endsWith('.csv');
    if (download) {
      // An export would replace the page with the raw file; the phone cannot keep it.
      if (request.isMainFrame && mounted) showMessage(context, 'Files such as CSV exports cannot be saved on the phone. Use a PC for that.', error: true);
      return NavigationDecision.prevent;
    }
    if (uri.scheme != 'https' || uri.host != widget.host) return NavigationDecision.prevent;
    return NavigationDecision.navigate;
  }

  @override
  Widget build(BuildContext context) {
    return PopScope(
      canPop: false,
      onPopInvokedWithResult: (bool didPop, Object? result) async {
        if (didPop) return;
        if (await _controller.canGoBack()) {
          await _controller.goBack();
        } else if (mounted) {
          Navigator.of(context).pop();
        }
      },
      child: Scaffold(
        appBar: AppBar(
          title: Text(widget.title, maxLines: 1, overflow: TextOverflow.ellipsis),
          actions: [
            IconButton(
              tooltip: 'Reload',
              icon: const Icon(Icons.refresh),
              onPressed: () => _controller.reload(),
            ),
          ],
          bottom: _progress < 100
              ? PreferredSize(
                  preferredSize: const Size.fromHeight(3),
                  child: LinearProgressIndicator(value: _progress == 0 ? null : _progress / 100, minHeight: 3),
                )
              : null,
        ),
        body: Stack(
          children: [
            WebViewWidget(controller: _controller),
            if (_error != null)
              Positioned.fill(
                child: ColoredBox(
                  color: Theme.of(context).scaffoldBackgroundColor,
                  child: ErrorBox(
                    message: _error!,
                    onRetry: () {
                      setState(() => _error = null);
                      _controller.reload();
                    },
                  ),
                ),
              ),
          ],
        ),
      ),
    );
  }
}
