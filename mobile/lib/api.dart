import 'dart:async';
import 'dart:convert';

import 'package:http/http.dart' as http;

import 'json_util.dart';
import 'models.dart';

/// The service refused or could not answer. [status] is 0 when it could not be reached.
class ApiException implements Exception {
  const ApiException(this.status, this.message, [this.data]);

  final int status;
  final String message;

  /// The decoded answer that came with the refusal, if any (some refusals carry details, such as the steps of a check).
  final Object? data;

  /// 401: this phone is no longer signed in (it was removed from the device list, or it was not used for a long time).
  bool get unauthorized => status == 401;

  @override
  String toString() => message;
}

/// Shown wherever a server is too old for a 1.6 page.
const String kNeedsUpdate = 'This server needs the SI Remote 1.6 update. Run SI Remote Server on it and choose Update.';

/// The server's monitor did not take the request in time (switched off, offline or busy).
const String kNoAnswer = 'The server did not answer. Try again in a moment.';

/// The server runs a version of SI Remote that cannot answer this (HTTP 409 from the service).
class NeedsUpdateException extends ApiException {
  const NeedsUpdateException() : super(409, kNeedsUpdate);
}

/// Calls to the SI Remote service made with this phone's device token.
class Api {
  Api({required this.base, required this.token});

  final String base;
  final String token;

  static final http.Client _client = http.Client();
  static const Duration _timeout = Duration(seconds: 40);

  static Future<dynamic> _send(String base, String method, String path, {String? token, Object? body}) async {
    final request = http.Request(method, Uri.parse('$base$path'));
    request.headers['Accept'] = 'application/json';
    if (token != null) request.headers['Authorization'] = 'Bearer $token';
    if (body != null) {
      request.headers['Content-Type'] = 'application/json';
      request.body = jsonEncode(body);
    }
    http.Response response;
    try {
      final streamed = await _client.send(request).timeout(_timeout);
      response = await http.Response.fromStream(streamed).timeout(_timeout);
    } on TimeoutException {
      throw const ApiException(0, 'The SI Remote service did not answer in time. Check the internet connection and try again.');
    } on Exception {
      throw const ApiException(0, 'Could not reach the SI Remote service. Check the internet connection and try again.');
    }
    dynamic data;
    if (response.bodyBytes.isNotEmpty) {
      try {
        data = jsonDecode(utf8.decode(response.bodyBytes));
      } on FormatException {
        data = null; // not JSON: an error page from somewhere in between
      }
    }
    if (response.statusCode < 200 || response.statusCode >= 300) {
      final error = data is Map ? data['error'] : null;
      final message = error is String && error.isNotEmpty ? error : 'The service answered with status ${response.statusCode}.';
      throw ApiException(response.statusCode, message, data);
    }
    return data;
  }

  Future<dynamic> get(String path) => _send(base, 'GET', '/api/a$path', token: token);

  Future<dynamic> post(String path, [Object? body]) =>
      _send(base, 'POST', '/api/a$path', token: token, body: body ?? <String, dynamic>{});

  Future<dynamic> delete(String path) => _send(base, 'DELETE', '/api/a$path', token: token);

  /// Trades a pairing code for this phone's own sign-in.
  static Future<Login> pair({required String base, required String code, required String name, required String platform}) async {
    final data = await _send(base, 'POST', '/api/a/pair', body: <String, dynamic>{'code': code, 'name': name, 'platform': platform});
    final j = asJson(data);
    final token = str(j, 'token');
    if (token.isEmpty) throw const ApiException(0, 'The service did not return a sign-in. Try again with a new code.');
    return Login(token: token, email: str(j, 'email'), role: str(j, 'role'), deviceId: str(j, 'deviceId'), base: base);
  }

  static String _s(String sub) => Uri.encodeComponent(sub);

  // ───────────── who am I ─────────────

  Future<String> role() async => str(asJson(await get('/me')), 'role');

  Future<void> logout() async {
    await post('/logout');
  }

  /// The internet address this phone is using now, as the service sees it ("" when it does not say).
  Future<String> myAddress() async => str(asJson(await _send(base, 'GET', '/api/whoami')), 'ip');

  // ───────────── servers ─────────────

  Future<List<Server>> servers() async => items(await get('/servers')).map(Server.fromJson).toList();

  Future<ServerDetail> server(String sub) async => ServerDetail.fromJson(asJson(await get('/server/${_s(sub)}')));

  /// [verb] is block, unblock or remove.
  Future<void> pcAction(String sub, String pcId, String verb) async {
    await post('/server/${_s(sub)}/pcs/${_s(pcId)}/$verb');
  }

  /// Changes several PCs at once. [action] is block, unblock, remove or usb (then [mode] is allow, ro or block).
  /// Returns how many PCs were changed. The service takes at most 300 PCs per call (30 when removing), so more are sent in parts.
  Future<int> pcsBatch(String sub, List<String> ids, String action, {String mode = ''}) async {
    var changed = 0;
    final size = action == 'remove' ? 30 : 300;
    for (var i = 0; i < ids.length; i += size) {
      final part = ids.sublist(i, i + size < ids.length ? i + size : ids.length);
      final j = asJson(await post('/server/${_s(sub)}/pcs/batch', <String, dynamic>{
        'ids': part,
        'action': action,
        if (mode.isNotEmpty) 'mode': mode,
      }));
      changed += intOrNull(j, 'changed') ?? part.length;
    }
    return changed;
  }

  /// Returns false when the welcome email was asked for but could not be sent.
  Future<bool> addAdmin(String sub, String email, bool sendKey) async {
    final j = asJson(await post('/server/${_s(sub)}/admins', <String, dynamic>{'email': email, 'sendKey': sendKey}));
    return !sendKey || flag(j, 'mailed');
  }

  Future<void> removeAdmin(String sub, String email) async {
    await delete('/server/${_s(sub)}/admins/${_s(email)}');
  }

  Future<String> rotateKey(String sub) async => str(asJson(await post('/server/${_s(sub)}/key/rotate')), 'enrollKey');

  Future<void> emailKey(String sub) async {
    await post('/server/${_s(sub)}/key/email');
  }

  Future<void> rename(String sub, String label) async {
    await post('/server/${_s(sub)}/label', <String, dynamic>{'label': label});
  }

  /// Removes the server and everything that belongs to it. Returns items that need manual clean-up, if any.
  Future<List<String>> deleteServer(String sub) async {
    final j = asJson(await post('/server/${_s(sub)}/delete', <String, dynamic>{'confirm': sub}));
    final problems = j['problems'];
    return problems is List ? problems.whereType<String>().toList() : <String>[];
  }

  /// Asks the server's monitor to answer quickly for a few minutes. Called while a server is open. With [pcs] (the PCs tab is open)
  /// the server's PCs also report in every 15 seconds meanwhile; other pages do not ask for it, because with many PCs that costs a lot.
  Future<void> wake(String sub, {bool pcs = false}) async {
    await post('/server/${_s(sub)}/wake', pcs ? <String, dynamic>{'pcs': true} : null);
  }

  /// The service's half of "Close it now": is the link connected, and are the server's address and sign-in rules in place?
  Future<StepsResult> linkCheck(String sub) async => StepsResult.fromJson(asJson(await post('/server/${_s(sub)}/link-check')));

  // ───────────── one server's monitor, through the service (1.6) ─────────────

  /// Turns the relay's refusals into what a person should read: the service's own 409 ("This server runs SI Remote 1.5 …", "This server has
  /// no usage monitor installed.") = the server is too old for this, 502 and 504 = the server did not answer. Everything else is passed on as
  /// it is, including the monitor's own 409 sentences (a person who has just signed out, a folder that cannot be read).
  static ApiException relayError(ApiException e) {
    if (e.status == 409 && e.message.startsWith('This server ')) return const NeedsUpdateException();
    if (e.status == 502 || e.status == 504) return ApiException(e.status, kNoAnswer, e.data);
    return e;
  }

  static Future<dynamic> _relay(Future<dynamic> Function() call) async {
    try {
      return await call();
    } on ApiException catch (e) {
      throw relayError(e);
    }
  }

  static String _query(Map<String, String>? query) {
    if (query == null || query.isEmpty) return '';
    return '?${query.entries.map((MapEntry<String, String> e) => '${Uri.encodeComponent(e.key)}=${Uri.encodeComponent(e.value)}').join('&')}';
  }

  String _dash(String sub, String x) => '/server/${_s(sub)}/dash/api/$x';

  /// GET /api/a/server/sub/dash/api/x: data from the server's monitor, as decoded JSON.
  Future<dynamic> dashGet(String sub, String x, [Map<String, String>? query]) => _relay(() => get('${_dash(sub, x)}${_query(query)}'));

  /// POST /api/a/server/sub/dash/api/x: a change on the server, answered with decoded JSON.
  Future<dynamic> dashPost(String sub, String x, Map<String, dynamic> body) => _relay(() => post(_dash(sub, x), body));

  // network
  Future<NetworkState> network(String sub) async => NetworkState.fromJson(asJson(await dashGet(sub, 'network')));

  /// [action] is scan (waits for the scan), known or forget (with the device [id]). Answers with the list afterwards.
  Future<NetworkState> networkAction(String sub, String action, {String id = ''}) async => NetworkState.fromJson(asJson(
        await dashPost(sub, 'network', <String, dynamic>{'action': action, if (id.isNotEmpty) 'id': id}),
      ));

  // people
  Future<AccountsState> accounts(String sub, {bool suggest = false}) async =>
      AccountsState.fromJson(asJson(await dashGet(sub, 'accounts', suggest ? <String, String>{'suggest': '1'} : null)));

  /// Saves one person's rule. Returns the person as the server now sees them, when the answer says.
  Future<Account?> saveAccount(String sub, String account, PersonRule rule) async {
    final j = asJson(await dashPost(sub, 'account', <String, dynamic>{'account': account, 'rule': rule.toJson()}));
    final a = obj(j, 'account');
    return a == null ? null : Account.fromJson(a);
  }

  /// Adds a person (they start as an SI Remote workspace with no apps and no folders). The server checks that the account exists.
  Future<Account?> addAccount(String sub, String account) async {
    final j = asJson(await dashPost(sub, 'account', <String, dynamic>{'account': account, 'create': true}));
    final a = obj(j, 'account');
    return a == null ? null : Account.fromJson(a);
  }

  /// Server-wide settings. Only the keys in [body] are replaced (workspace, redirection, limits, browsers).
  Future<void> saveSettings(String sub, Map<String, dynamic> body) async {
    await dashPost(sub, 'settings', body);
  }

  /// The programs in the server's Start menu that can be offered in the workspace.
  Future<List<AppChoice>> apps(String sub) async => items(asJson(await dashGet(sub, 'apps'))['apps']).map(AppChoice.fromJson).toList();

  /// The folders inside [path] on the server (empty: its drives).
  Future<FolderList> browse(String sub, String path) async =>
      FolderList.fromJson(asJson(await dashGet(sub, 'browse', <String, String>{'path': path})));

  /// Copy, paste, drives and printers as set for everyone on the server.
  Future<ServerDefaults> defaults(String sub) async => ServerDefaults.fromRules(asJson(await dashGet(sub, 'rules')));

  /// Who is signed in to the server now.
  Future<LiveInfo> live(String sub) async => LiveInfo.fromJson(asJson(await dashGet(sub, 'live')));

  /// Acts on a signed-in person. [action] is message (with [text]), disconnect, signout (with [reason] admin or access)
  /// or signoff (at once). Returns the server's sentence about what happens, if it sent one.
  Future<String> session(
    String sub, {
    required String action,
    required int sessionId,
    required String user,
    String text = '',
    String reason = '',
  }) async {
    final j = asJson(await dashPost(sub, 'session', <String, dynamic>{
      'action': action,
      'sessionId': sessionId,
      'user': user,
      if (text.isNotEmpty) 'text': text,
      if (reason.isNotEmpty) 'reason': reason,
    }));
    return str(j, 'message');
  }

  // security
  Future<SecurityState> security(String sub) async => SecurityState.fromJson(asJson(await dashGet(sub, 'security')));

  /// Any change on the Security tab except closing the port (see [closePort]). Returns the answer as it came.
  Future<Json> securityAction(String sub, Map<String, dynamic> body) async => asJson(await dashPost(sub, 'security', body));

  /// Closes Remote Desktop to the internet. With [test] the server first checks that SI Remote can still get in.
  /// A refusal that lists the steps comes back as a result with ok false (instead of an error), so the steps can be shown.
  Future<StepsResult> closePort(String sub, {required bool test}) async {
    try {
      return StepsResult.fromJson(asJson(await dashPost(sub, 'security', <String, dynamic>{'action': 'close', 'test': test})));
    } on NeedsUpdateException {
      rethrow;
    } on ApiException catch (e) {
      final d = e.data;
      if (d is Map<String, dynamic> && d['steps'] is List) return StepsResult.fromJson(d).withError(e.message);
      rethrow;
    }
  }

  // ───────────── devices ─────────────

  Future<List<Device>> devices({required bool everyone}) async =>
      items(await get(everyone ? '/devices?all=1' : '/devices')).map(Device.fromJson).toList();

  Future<void> revokeDevice(String id) async {
    await post('/devices/${_s(id)}/revoke');
  }

  /// Makes a one-time code that signs one more device in as [email] (empty = this admin).
  Future<PairCode> newPairCode(String email) async => PairCode.fromJson(asJson(await post('/pair/new', <String, dynamic>{'email': email})));

  /// A one-time link that opens a page of the admin window inside the app, already signed in.
  /// [next] is "/a/" or "/a/#/…". The link is only ever loaded, never shown.
  Future<String> ticketUrl(String next) async {
    final j = asJson(await post('/ticket', <String, dynamic>{'next': next}));
    final url = str(j, 'url');
    if (!url.startsWith('$base/a/login?t=')) {
      throw const ApiException(0, 'The service returned an unexpected link, so it was not opened.');
    }
    return url;
  }

  // ───────────── super-admins ─────────────

  Future<List<PendingRequest>> pending() async => items(await get('/pending')).map(PendingRequest.fromJson).toList();

  Future<List<SetupItem>> setups() async => items(await get('/setups')).map(SetupItem.fromJson).toList();

  Future<ApprovalInfo> approvalInfo(String id) async => ApprovalInfo.fromJson(asJson(await get('/approve/${_s(id)}')));

  /// [action] is approve or reject. [code] is the 6-digit code shown on the server's screen.
  Future<String> decide(String id, String action, String code) async {
    final j = asJson(await post('/approve/${_s(id)}', <String, dynamic>{'action': action, 'code': code}));
    return str(j, 'status');
  }

  Future<void> discardSetup(String id) async {
    await post('/setups/${_s(id)}/discard');
  }

  Future<int> importLegacy() async => intOr0(asJson(await post('/import-legacy')), 'added');

  Future<List<AuditLine>> audit() async => items(await get('/audit')).map(AuditLine.fromJson).toList();
}
