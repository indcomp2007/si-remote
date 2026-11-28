import 'dart:io' show Platform;

import 'package:flutter/foundation.dart';
import 'package:flutter_secure_storage/flutter_secure_storage.dart';
import 'package:webview_flutter/webview_flutter.dart' show WebViewCookieManager;

import 'api.dart';
import 'format.dart';
import 'models.dart';

/// The phone's sign-in state. The app listens to it: no login = pairing screen, otherwise the app itself.
/// The device token lives in the system's secure storage (Android Keystore / iOS Keychain).
class Session extends ChangeNotifier {
  Session() : _store = const FlutterSecureStorage();

  static const String _kToken = 'sir_token';
  static const String _kBase = 'sir_base';
  static const String _kEmail = 'sir_email';
  static const String _kRole = 'sir_role';
  static const String _kDevice = 'sir_device';

  final FlutterSecureStorage _store;

  /// False until the stored sign-in has been read.
  bool ready = false;
  Login? login;
  Api? api;

  /// Why the sign-in screen is showing, when it is not just a first start.
  String? notice;

  bool get isSuper => login?.isSuper ?? false;
  String get email => login?.email ?? '';

  Future<void> load() async {
    try {
      final token = await _store.read(key: _kToken);
      final base = await _store.read(key: _kBase);
      if (token != null && token.isNotEmpty && base != null && base.isNotEmpty) {
        _set(Login(
          token: token,
          base: base,
          email: await _store.read(key: _kEmail) ?? '',
          role: await _store.read(key: _kRole) ?? 'admin',
          deviceId: await _store.read(key: _kDevice) ?? '',
        ));
      }
    } catch (_) {
      // The stored sign-in cannot be read (for example after a backup was restored onto another phone): start clean.
      await _wipeStorage();
    }
    ready = true;
    notifyListeners();
  }

  void _set(Login l) {
    login = l;
    api = Api(base: l.base, token: l.token);
  }

  void _clearMemory() {
    login = null;
    api = null;
  }

  /// Forgets the stored sign-in and the web page sign-in (the dashboard's cookie) that went with it.
  Future<void> _wipeStorage() async {
    try {
      await _store.deleteAll();
    } catch (_) {
      // nothing more can be done
    }
    try {
      await WebViewCookieManager().clearCookies();
    } catch (_) {
      // no web view on this device, or nothing to clear
    }
  }

  /// Trades a pairing code for this phone's own sign-in. Throws [ApiException] with a message a person can read.
  Future<void> pair({required String base, required String code}) async {
    final clean = normalizeBase(base);
    final result = await Api.pair(
      base: clean,
      code: code,
      name: Platform.isIOS ? 'iPhone / iPad' : 'Android phone',
      platform: Platform.isIOS ? 'ios' : 'android',
    );
    await _store.write(key: _kToken, value: result.token);
    await _store.write(key: _kBase, value: result.base);
    await _store.write(key: _kEmail, value: result.email);
    await _store.write(key: _kRole, value: result.role);
    await _store.write(key: _kDevice, value: result.deviceId);
    _set(result);
    notice = null;
    notifyListeners();
  }

  /// Checks that this phone is still signed in and picks up a changed role.
  Future<void> refresh() async {
    final a = api;
    final l = login;
    if (a == null || l == null) return;
    try {
      final role = await a.role();
      if (role.isNotEmpty && role != l.role) {
        await _store.write(key: _kRole, value: role);
        _set(l.withRole(role));
        notifyListeners();
      }
    } on ApiException catch (e) {
      handleError(e);
    }
  }

  /// Returns true when [e] means this phone was signed out; the sign-in screen is then shown.
  bool handleError(ApiException e) {
    if (!e.unauthorized || login == null) return false;
    expire('This phone is no longer signed in. It was removed from the device list, or it was not used for a long time. Sign in again with a new code.');
    return true;
  }

  /// Forgets the sign-in and shows the pairing screen with [why].
  Future<void> expire(String why) async {
    _clearMemory();
    notice = why;
    notifyListeners();
    await _wipeStorage();
  }

  /// Signs this phone out for good: the service forgets its token.
  /// Throws [ApiException] when the service cannot be reached; [forgetHere] then still works.
  Future<void> signOut() async {
    final a = api;
    if (a != null) {
      try {
        await a.logout();
      } on ApiException catch (e) {
        if (!e.unauthorized) rethrow;
      }
    }
    await forgetHere();
  }

  /// Forgets the sign-in on this phone only. It stays in the device list until someone removes it there.
  Future<void> forgetHere() async {
    _clearMemory();
    notice = null;
    notifyListeners();
    await _wipeStorage();
  }
}
