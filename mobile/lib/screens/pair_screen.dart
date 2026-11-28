import 'package:flutter/material.dart';

import '../api.dart';
import '../config.dart';
import '../format.dart';
import '../session.dart';
import '../theme.dart';
import '../widgets.dart';

/// First start (and after being signed out): the admin types a pairing code made on another device.
class PairScreen extends StatefulWidget {
  const PairScreen({super.key, required this.session});

  final Session session;

  @override
  State<PairScreen> createState() => _PairScreenState();
}

class _PairScreenState extends State<PairScreen> {
  final TextEditingController _code = TextEditingController();

  /// Empty means the standard service; the address itself is never shown.
  final TextEditingController _base = TextEditingController();
  bool _busy = false;
  bool _advanced = false;
  String? _error;

  @override
  void dispose() {
    _code.dispose();
    _base.dispose();
    super.dispose();
  }

  bool get _complete => cleanCode(_code.text).length == 8;

  Future<void> _submit() async {
    if (_busy || !_complete) return;
    FocusScope.of(context).unfocus();
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      await widget.session.pair(base: _base.text, code: cleanCode(_code.text));
      // Success: the session changed and the app replaces this screen.
    } on ApiException catch (e) {
      if (mounted) setState(() => _error = e.message);
    } catch (e) {
      if (mounted) setState(() => _error = 'Could not sign in: $e');
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    final muted = TextStyle(fontSize: 14, height: 20 / 14, color: scheme.onSurfaceVariant);
    final notice = widget.session.notice;
    final error = _error;
    return Scaffold(
      body: SafeArea(
        child: Center(
          child: SingleChildScrollView(
            padding: const EdgeInsets.all(24),
            child: ConstrainedBox(
              constraints: const BoxConstraints(maxWidth: 420),
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.stretch,
                children: [
                  Icon(Icons.admin_panel_settings_outlined, size: 56, color: scheme.primary),
                  const SizedBox(height: 16),
                  Text(
                    'SI Remote Admin',
                    textAlign: TextAlign.center,
                    style: TextStyle(fontSize: 28, height: 36 / 28, fontWeight: FontWeight.w400, color: scheme.onSurface),
                  ),
                  const SizedBox(height: 8),
                  Text('Manage your servers and their PCs from your phone.', textAlign: TextAlign.center, style: muted),
                  if (notice != null) ...[
                    const SizedBox(height: 20),
                    Card(
                      color: scheme.secondaryContainer,
                      child: Padding(
                        padding: const EdgeInsets.all(14),
                        child: Text(notice, style: TextStyle(color: scheme.onSecondaryContainer)),
                      ),
                    ),
                  ],
                  const SizedBox(height: 28),
                  const Text('Pairing code', style: TextStyle(fontSize: 14, fontWeight: FontWeight.w500)),
                  const SizedBox(height: 8),
                  TextField(
                    controller: _code,
                    enabled: !_busy,
                    textAlign: TextAlign.center,
                    textCapitalization: TextCapitalization.characters,
                    autocorrect: false,
                    enableSuggestions: false,
                    textInputAction: TextInputAction.go,
                    inputFormatters: [CodeFormatter()],
                    style: kMono.copyWith(fontSize: 26, letterSpacing: 4, fontWeight: FontWeight.w600),
                    decoration: InputDecoration(
                      hintText: 'ABCD-EFGH',
                      contentPadding: const EdgeInsets.symmetric(horizontal: 12, vertical: 16),
                      border: OutlineInputBorder(borderRadius: BorderRadius.circular(4)),
                    ),
                    onChanged: (_) => setState(() => _error = null),
                    onSubmitted: (_) => _submit(),
                  ),
                  if (error != null) ...[
                    const SizedBox(height: 10),
                    Text(error, style: TextStyle(color: Tones.bad(context))),
                  ],
                  const SizedBox(height: 16),
                  FilledButton(
                    style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(52), shape: const StadiumBorder()),
                    onPressed: _busy || !_complete ? null : _submit,
                    child: _busy
                        ? const SizedBox(width: 20, height: 20, child: CircularProgressIndicator(strokeWidth: 2.5))
                        : const Text('Sign in', style: TextStyle(fontSize: 14, fontWeight: FontWeight.w500)),
                  ),
                  const SizedBox(height: 28),
                  const Text('Where do I get a code?', style: TextStyle(fontSize: 14, height: 20 / 14, fontWeight: FontWeight.w500)),
                  const SizedBox(height: 8),
                  Text(
                    '1. On a Windows PC, open SI Remote, choose Admin and open Devices. Or open the Devices page of this app on another phone.\n'
                    '2. Press “Make a pairing code”.\n'
                    '3. Type the code here. It works once and for 15 minutes.',
                    style: muted,
                  ),
                  const SizedBox(height: 8),
                  Text('This phone gets its own sign-in. It can be removed from the device list at any time.', style: muted),
                  const SizedBox(height: 20),
                  Text('Version $kAppVersion', textAlign: TextAlign.center, style: muted.copyWith(fontSize: 12)),
                  const SizedBox(height: 4),
                  Center(
                    child: TextButton(
                      onPressed: _busy ? null : () => setState(() => _advanced = !_advanced),
                      child: Text(_advanced ? 'Hide advanced' : 'Advanced', style: const TextStyle(fontSize: 12)),
                    ),
                  ),
                  if (_advanced) ...[
                    TextField(
                      controller: _base,
                      enabled: !_busy,
                      keyboardType: TextInputType.url,
                      autocorrect: false,
                      decoration: const InputDecoration(
                        labelText: 'Service address',
                        hintText: 'Empty: the standard service',
                        border: OutlineInputBorder(),
                      ),
                    ),
                    const SizedBox(height: 6),
                    Text('Leave this empty unless Solution Infotech gives you another service address.', style: muted),
                  ],
                ],
              ),
            ),
          ),
        ),
      ),
    );
  }
}
