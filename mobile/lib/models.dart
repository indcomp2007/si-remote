import 'json_util.dart';

int nowMs() => DateTime.now().millisecondsSinceEpoch;

/// This phone's sign-in: a long random token that belongs to this phone only and can be revoked at any time.
class Login {
  const Login({required this.token, required this.email, required this.role, required this.deviceId, required this.base});

  final String token;
  final String email;
  final String role;
  final String deviceId;
  final String base;

  bool get isSuper => role == 'super';

  Login withRole(String newRole) => Login(token: token, email: email, role: newRole, deviceId: deviceId, base: base);
}

class Server {
  const Server({
    required this.sub,
    required this.label,
    required this.hostname,
    required this.computer,
    required this.ip,
    required this.port,
    required this.version,
    required this.approvedBy,
    required this.lastSeen,
    required this.createdAt,
    required this.legacy,
    required this.relay,
    required this.needs16,
    required this.pcs,
    required this.blockedPcs,
    required this.admins,
    required this.users,
    required this.active,
    required this.cpu,
    required this.mem,
    required this.disk,
    required this.failedToday,
    required this.portState,
    required this.linkState,
  });

  factory Server.fromJson(Json j) {
    final st = obj(j, 'stats');
    return Server(
      sub: str(j, 'sub'),
      label: str(j, 'label'),
      hostname: str(j, 'hostname'),
      computer: str(j, 'computer'),
      ip: str(j, 'ip'),
      port: intOr0(j, 'port'),
      version: str(j, 'version'),
      approvedBy: str(j, 'approvedBy'),
      lastSeen: intOrNull(j, 'lastSeen'),
      createdAt: intOrNull(j, 'createdAt'),
      legacy: flag(j, 'legacy'),
      relay: flag(j, 'relay'),
      needs16: flag(j, 'needs16'),
      pcs: intOr0(j, 'pcs'),
      blockedPcs: intOr0(j, 'blockedPcs'),
      admins: intOr0(j, 'admins'),
      users: intOrNull(st, 'users'),
      active: intOrNull(st, 'active'),
      cpu: dbl(st, 'cpu'),
      mem: dbl(st, 'mem'),
      disk: dbl(st, 'disk'),
      failedToday: intOr0(st, 'failedToday'),
      portState: str(st, 'port'),
      linkState: str(st, 'link'),
    );
  }

  final String sub;
  final String label;

  /// The Remote Desktop address. The service sends it to super-admins only; for everyone else it is empty.
  final String hostname;
  final String computer;
  final String ip;
  final int port;
  final String version;
  final String approvedBy;
  final int? lastSeen;
  final int? createdAt;
  final bool legacy;

  /// The server's monitor can be reached through the service (version 1.5 or newer).
  final bool relay;

  /// The server reports a version older than 1.6, so the 1.6 pages (Network, Users, Security) cannot work yet.
  final bool needs16;
  final int pcs;
  final int blockedPcs;
  final int admins;
  final int? users;
  final int? active;
  final double? cpu;
  final double? mem;
  final double? disk;
  final int failedToday;

  /// From the last report: open, allowlist, closed or pending ("" before 1.6).
  final String portState;

  /// From the last report: up or down ("" before 1.6).
  final String linkState;

  /// A server counts as online when it reported in the last 15 minutes (the same rule as the console).
  bool get online {
    final t = lastSeen;
    return !legacy && t != null && nowMs() - t <= 15 * 60 * 1000;
  }

  String get statusText => legacy ? 'Old version' : (online ? 'Online' : 'Offline');

  /// The name people know the server by.
  String get name {
    if (label.isNotEmpty) return label;
    if (computer.isNotEmpty) return computer;
    if (hostname.isNotEmpty) return hostname;
    return sub;
  }
}

/// allow, ro (read only) or block. A PC without a setting (set up before 1.6) allows USB drives.
String usbModeOf(String v) => v == 'ro' || v == 'block' ? v : 'allow';

class Pc {
  const Pc({
    required this.id,
    required this.name,
    required this.user,
    required this.enrolledAt,
    required this.lastSeen,
    required this.blocked,
    required this.changedBy,
    required this.usb,
    required this.usbApplied,
    required this.usbAt,
    required this.clientVer,
  });

  factory Pc.fromJson(Json j) => Pc(
        id: str(j, 'id'),
        name: str(j, 'pc'),
        user: str(j, 'user'),
        enrolledAt: intOrNull(j, 'enrolledAt'),
        lastSeen: intOrNull(j, 'lastSeen'),
        blocked: str(j, 'status') == 'blocked',
        changedBy: str(j, 'changedBy'),
        usb: str(j, 'usb'),
        usbApplied: str(j, 'usbApplied'),
        usbAt: intOrNull(j, 'usbAt'),
        clientVer: str(j, 'clientVer'),
      );

  final String id;
  final String name;
  final String user;
  final int? enrolledAt;
  final int? lastSeen;
  final bool blocked;
  final String changedBy;

  /// What an admin chose for the PC's USB drives (allow, ro, block).
  final String usb;

  /// What the PC last reported it has applied ("" when it never reported).
  final String usbApplied;
  final int? usbAt;
  final String clientVer;

  String get usbMode => usbModeOf(usb);

  /// The USB setting was changed and the PC has not applied it yet.
  bool get usbWaiting => usbMode != usbModeOf(usbApplied);
}

class Person {
  const Person({required this.email, required this.addedBy, required this.addedAt});

  factory Person.fromJson(Json j) => Person(email: str(j, 'email'), addedBy: str(j, 'addedBy'), addedAt: intOrNull(j, 'addedAt'));

  final String email;
  final String addedBy;
  final int? addedAt;
}

class AuditLine {
  const AuditLine({required this.at, required this.actor, required this.sub, required this.action, required this.detail});

  factory AuditLine.fromJson(Json j) => AuditLine(
        at: intOrNull(j, 'at'),
        actor: str(j, 'actor'),
        sub: str(j, 'sub'),
        action: str(j, 'action'),
        detail: str(j, 'detail'),
      );

  final int? at;
  final String actor;
  final String sub;
  final String action;
  final String detail;
}

class ServerDetail {
  const ServerDetail({
    required this.server,
    required this.enrollKey,
    required this.role,
    required this.admins,
    required this.pcs,
    required this.audit,
  });

  factory ServerDetail.fromJson(Json j) {
    final s = obj(j, 'server') ?? <String, dynamic>{};
    return ServerDetail(
      server: Server.fromJson(s),
      enrollKey: str(s, 'enrollKey'),
      role: str(j, 'role'),
      admins: items(j['admins']).map(Person.fromJson).toList(),
      pcs: items(j['pcs']).map(Pc.fromJson).toList(),
      audit: items(j['audit']).map(AuditLine.fromJson).toList(),
    );
  }

  final Server server;
  final String enrollKey;
  final String role;
  final List<Person> admins;
  final List<Pc> pcs;
  final List<AuditLine> audit;
}

/// A phone or PC signed in to an admin account.
class Device {
  const Device({
    required this.id,
    required this.email,
    required this.name,
    required this.platform,
    required this.createdAt,
    required this.lastSeen,
    required this.pairedBy,
    required this.current,
  });

  factory Device.fromJson(Json j) => Device(
        id: str(j, 'id'),
        email: str(j, 'email'),
        name: str(j, 'name'),
        platform: str(j, 'platform'),
        createdAt: intOrNull(j, 'createdAt'),
        lastSeen: intOrNull(j, 'lastSeen'),
        pairedBy: str(j, 'pairedBy'),
        current: flag(j, 'current'),
      );

  final String id;
  final String email;
  final String name;
  final String platform;
  final int? createdAt;
  final int? lastSeen;
  final String pairedBy;
  final bool current;
}

/// A one-time code that signs one more device in.
class PairCode {
  const PairCode({required this.code, required this.expiresIn, required this.email});

  factory PairCode.fromJson(Json j) => PairCode(code: str(j, 'code'), expiresIn: intOr0(j, 'expiresIn'), email: str(j, 'email'));

  final String code;
  final int expiresIn;
  final String email;
}

/// A new server waiting for a super-admin to approve it.
class PendingRequest {
  const PendingRequest({
    required this.id,
    required this.label,
    required this.computer,
    required this.ip,
    required this.name,
    required this.created,
  });

  factory PendingRequest.fromJson(Json j) => PendingRequest(
        id: str(j, 'id'),
        label: str(j, 'label'),
        computer: str(j, 'computer'),
        ip: str(j, 'ip'),
        name: str(j, 'name'),
        created: intOrNull(j, 'created'),
      );

  final String id;
  final String label;
  final String computer;
  final String ip;
  final String name;
  final int? created;
}

/// A server that was approved but has not finished installing.
class SetupItem {
  const SetupItem({
    required this.id,
    required this.label,
    required this.computer,
    required this.hostname,
    required this.status,
    required this.approvedBy,
    required this.approvedAt,
    required this.error,
  });

  factory SetupItem.fromJson(Json j) => SetupItem(
        id: str(j, 'id'),
        label: str(j, 'label'),
        computer: str(j, 'computer'),
        hostname: str(j, 'hostname'),
        status: str(j, 'status'),
        approvedBy: str(j, 'approvedBy'),
        approvedAt: intOrNull(j, 'approvedAt'),
        error: str(j, 'error'),
      );

  final String id;
  final String label;
  final String computer;
  final String hostname;
  final String status;
  final String approvedBy;
  final int? approvedAt;
  final String error;

  bool get failed => status == 'failed';
}

/// Everything shown before a super-admin approves or rejects a new server.
class ApprovalInfo {
  const ApprovalInfo({
    required this.id,
    required this.status,
    required this.label,
    required this.computer,
    required this.ip,
    required this.port,
    required this.name,
    required this.monitor,
    required this.created,
    required this.triesLeft,
    required this.approvedBy,
    required this.hostname,
    required this.error,
  });

  factory ApprovalInfo.fromJson(Json j) => ApprovalInfo(
        id: str(j, 'id'),
        status: str(j, 'status'),
        label: str(j, 'label'),
        computer: str(j, 'computer'),
        ip: str(j, 'ip'),
        port: intOr0(j, 'port'),
        name: str(j, 'name'),
        monitor: flag(j, 'monitor'),
        created: intOrNull(j, 'created'),
        triesLeft: intOr0(j, 'triesLeft'),
        approvedBy: str(j, 'approvedBy'),
        hostname: str(j, 'hostname'),
        error: str(j, 'error'),
      );

  final String id;
  final String status;
  final String label;
  final String computer;
  final String ip;
  final int port;
  final String name;
  final bool monitor;
  final int? created;
  final int triesLeft;
  final String approvedBy;
  final String hostname;
  final String error;

  bool get pending => status == 'pending';
}

// ═════════════════════════════ 1.6: data from the server's monitor (through the service) ═════════════════════════════

/// The key PC names are compared by: lower case, domain suffix removed, first 15 characters (what Windows keeps).
String pcKey(String name) {
  var n = name.trim().toLowerCase();
  final slash = n.lastIndexOf('\\');
  if (slash >= 0) n = n.substring(slash + 1);
  final dot = n.indexOf('.');
  if (dot > 0) n = n.substring(0, dot);
  return n.length > 15 ? n.substring(0, 15) : n;
}

bool _sameStrings(List<String> a, List<String> b) {
  if (a.length != b.length) return false;
  for (var i = 0; i < a.length; i++) {
    if (a[i] != b[i]) return false;
  }
  return true;
}

// ───────────── Network ─────────────

/// One device the server found on its own network.
class NetDevice {
  const NetDevice({
    required this.id,
    required this.name,
    required this.sub,
    required this.ip,
    required this.mac,
    required this.type,
    required this.maker,
    required this.first,
    required this.last,
    required this.online,
    required this.isServer,
    required this.isNew,
    required this.known,
  });

  factory NetDevice.fromJson(Json j) => NetDevice(
        id: str(j, 'id'),
        name: str(j, 'name'),
        sub: str(j, 'sub'),
        ip: str(j, 'ip'),
        mac: str(j, 'mac'),
        type: str(j, 'type'),
        maker: str(j, 'maker'),
        first: timeOf(j, 'first'),
        last: timeOf(j, 'last'),
        online: flag(j, 'online'),
        isServer: str(j, 'si') == 'server',
        isNew: flag(j, 'isNew'),
        known: flag(j, 'known'),
      );

  /// The MAC address without separators, in lower case.
  final String id;
  final String name;

  /// A second line from the server, such as "This server" or "No name".
  final String sub;
  final String ip;
  final String mac;

  /// pc, server, router, printer, camera, phone or unknown.
  final String type;
  final String maker;
  final DateTime? first;
  final DateTime? last;
  final bool online;

  /// This is the server itself.
  final bool isServer;

  /// First seen in the last 24 hours and not marked as known.
  final bool isNew;
  final bool known;

  String get title => name.isEmpty ? 'Unknown device' : name;

  /// Something that could run SI Remote: a PC, or a server other than this one.
  bool get isComputer => !isServer && (type == 'pc' || type == 'server');

  /// "PC", "Printer" … for people.
  String get typeText {
    switch (type) {
      case 'pc':
        return 'PC';
      case 'server':
        return 'Server';
      case 'router':
        return 'Router';
      case 'printer':
        return 'Printer';
      case 'camera':
        return 'Camera';
      case 'phone':
        return 'Phone';
      default:
        return 'Unknown';
    }
  }
}

class NetworkState {
  const NetworkState({required this.subnet, required this.scannedAt, required this.scanning, required this.devices});

  factory NetworkState.fromJson(Json j) => NetworkState(
        subnet: str(j, 'subnet'),
        scannedAt: timeOf(j, 'scannedAt'),
        scanning: flag(j, 'scanning'),
        devices: items(j['devices']).map(NetDevice.fromJson).toList(),
      );

  final String subnet;
  final DateTime? scannedAt;
  final bool scanning;
  final List<NetDevice> devices;
}

// ───────────── Users and access ─────────────

class DomainInfo {
  const DomainInfo({required this.joined, required this.name, required this.controller});

  factory DomainInfo.fromJson(Json? j) => DomainInfo(joined: flag(j, 'joined'), name: str(j, 'name'), controller: flag(j, 'controller'));

  final bool joined;
  final String name;
  final bool controller;
}

/// A program that can be offered as a tile in the SI Remote workspace (the server's catalog).
class CatalogApp {
  const CatalogApp({required this.raw, required this.id, required this.name, required this.path, required this.args, required this.ini});

  factory CatalogApp.fromJson(Json j) => CatalogApp(
        raw: j,
        id: str(j, 'id'),
        name: str(j, 'name'),
        path: str(j, 'path'),
        args: str(j, 'args'),
        ini: str(j, 'ini'),
      );

  /// What the server sent, so that a field this app does not know goes back unchanged.
  final Json raw;
  final String id;
  final String name;
  final String path;
  final String args;
  final String ini;

  /// The folder the program is in, shown under its name.
  String get folder {
    final i = path.lastIndexOf('\\');
    return i > 0 ? path.substring(0, i) : path;
  }

  Json toJson() => <String, dynamic>{...raw, 'id': id, 'name': name, 'path': path, 'args': args, 'ini': ini};
}

/// Settings every workspace user on the server shares.
class WorkspaceInfo {
  const WorkspaceInfo({required this.raw, required this.company, required this.showNotice, required this.catalog});

  factory WorkspaceInfo.fromJson(Json? j) {
    final m = j ?? <String, dynamic>{};
    return WorkspaceInfo(
      raw: m,
      company: str(m, 'company'),
      showNotice: flagOr(m, 'showNotice', true),
      catalog: items(m['catalog']).map(CatalogApp.fromJson).toList(),
    );
  }

  final Json raw;
  final String company;
  final bool showNotice;
  final List<CatalogApp> catalog;

  CatalogApp? app(String id) {
    for (final a in catalog) {
      if (a.id == id) return a;
    }
    return null;
  }

  WorkspaceInfo withCatalog(List<CatalogApp> list) => WorkspaceInfo(raw: raw, company: company, showNotice: showNotice, catalog: list);

  /// The "workspace" part of POST /api/settings: everything as it is, with [catalog] as the list of programs.
  Json toJson() => <String, dynamic>{
        ...raw,
        'company': company,
        'showNotice': showNotice,
        'catalog': <Json>[for (final a in catalog) a.toJson()],
      };
}

/// A folder that a workspace user sees as a drive.
class FolderShare {
  const FolderShare({required this.name, required this.path, required this.letter, required this.access});

  factory FolderShare.fromJson(Json j) {
    final l = str(j, 'letter').trim().toUpperCase();
    return FolderShare(
      name: str(j, 'name'),
      path: str(j, 'path'),
      letter: l.isEmpty ? '' : l.substring(0, 1),
      access: str(j, 'access') == 'ro' ? 'ro' : 'rw',
    );
  }

  final String name;
  final String path;

  /// One letter, D to Z.
  final String letter;

  /// rw (read and write) or ro (read only).
  final String access;

  bool get readOnly => access == 'ro';

  FolderShare withAccess(String value) => FolderShare(name: name, path: path, letter: letter, access: value);

  Json toJson() => <String, dynamic>{'name': name, 'path': path, 'letter': letter, 'access': access};

  String get signature => '$letter=$path=$access=$name';
}

String _hhmm(String v, String fallback) => RegExp(r'^([01]\d|2[0-3]):[0-5]\d$').hasMatch(v) ? v : fallback;

/// Days and hours in which a person may be signed in. The server's clock decides.
class WorkHours {
  const WorkHours({required this.on, required this.days, required this.from, required this.to, required this.warnMinutes});

  factory WorkHours.fromJson(Json? j) {
    final days = <bool>[true, true, true, true, true, true, false];
    final given = j?['days'];
    if (given is List && given.length == 7) {
      for (var i = 0; i < 7; i++) {
        days[i] = given[i] == true;
      }
    }
    final w = intOrNull(j, 'warnMinutes');
    final int warn = w != null && (w == 5 || w == 10 || w == 15) ? w : 10;
    return WorkHours(
      on: flag(j, 'on'),
      days: days,
      from: _hhmm(str(j, 'from'), '09:00'),
      to: _hhmm(str(j, 'to'), '19:00'),
      warnMinutes: warn,
    );
  }

  final bool on;

  /// Monday first, seven values.
  final List<bool> days;

  /// "09:00".
  final String from;

  /// "19:00".
  final String to;

  /// 5, 10 or 15.
  final int warnMinutes;

  WorkHours copyWith({bool? on, List<bool>? days, String? from, String? to, int? warnMinutes}) => WorkHours(
        on: on ?? this.on,
        days: days ?? this.days,
        from: from ?? this.from,
        to: to ?? this.to,
        warnMinutes: warnMinutes ?? this.warnMinutes,
      );

  bool sameAs(WorkHours o) {
    if (on != o.on || from != o.from || to != o.to || warnMinutes != o.warnMinutes || days.length != o.days.length) return false;
    for (var i = 0; i < days.length; i++) {
      if (days[i] != o.days[i]) return false;
    }
    return true;
  }

  Json toJson() => <String, dynamic>{'on': on, 'days': List<bool>.of(days), 'from': from, 'to': to, 'warnMinutes': warnMinutes};
}

/// Which PCs a person may sign in from, compared with the PC name Remote Desktop reports.
class PcRule {
  const PcRule({required this.mode, required this.list});

  factory PcRule.fromJson(Json? j) => PcRule(mode: str(j, 'mode') == 'only' ? 'only' : 'any', list: strs(j, 'list'));

  /// any or only.
  final String mode;
  final List<String> list;

  bool get only => mode == 'only';

  bool has(String pc) {
    final k = pcKey(pc);
    for (final n in list) {
      if (pcKey(n) == k) return true;
    }
    return false;
  }

  Json toJson() => <String, dynamic>{'mode': mode, 'list': List<String>.of(list)};
}

/// One person's access rule (the "rule" object of /api/accounts and /api/account). Hand-edited copies keep every
/// field this app does not change (blocked, program limits, revision …) exactly as the server sent them.
class PersonRule {
  const PersonRule({
    required this.raw,
    required this.mode,
    required this.style,
    required this.tiles,
    required this.openAtSignIn,
    required this.folders,
    required this.hours,
    required this.pcs,
    required this.copyOut,
    required this.pasteIn,
  });

  factory PersonRule.fromJson(Json? j) {
    final m = j ?? <String, dynamic>{};
    return PersonRule(
      raw: m,
      mode: str(m, 'mode') == 'workspace' ? 'workspace' : 'full',
      style: str(m, 'style') == 'side' ? 'side' : 'centre',
      tiles: strs(m, 'tiles'),
      openAtSignIn: str(m, 'openAtSignIn'),
      folders: items(m['folders']).map(FolderShare.fromJson).toList(),
      hours: WorkHours.fromJson(obj(m, 'hours')),
      pcs: PcRule.fromJson(obj(m, 'pcs')),
      copyOut: intOrNull(m, 'copyOut'),
      pasteIn: intOrNull(m, 'pasteIn'),
    );
  }

  final Json raw;

  /// full or workspace.
  final String mode;

  /// centre or side.
  final String style;

  /// Catalog ids, in the order the tiles are shown.
  final List<String> tiles;

  /// A tile id, or "".
  final String openAtSignIn;
  final List<FolderShare> folders;
  final WorkHours hours;
  final PcRule pcs;

  /// Copy from the server to the person's PC (0 off … 5 everything); null follows the server's setting.
  final int? copyOut;

  /// Paste from the person's PC into the server; null follows the server's setting.
  final int? pasteIn;

  bool get workspace => mode == 'workspace';

  PersonRule copyWith({
    String? mode,
    String? style,
    List<String>? tiles,
    String? openAtSignIn,
    List<FolderShare>? folders,
    WorkHours? hours,
    PcRule? pcs,
  }) =>
      PersonRule(
        raw: raw,
        mode: mode ?? this.mode,
        style: style ?? this.style,
        tiles: tiles ?? this.tiles,
        openAtSignIn: openAtSignIn ?? this.openAtSignIn,
        folders: folders ?? this.folders,
        hours: hours ?? this.hours,
        pcs: pcs ?? this.pcs,
        copyOut: copyOut,
        pasteIn: pasteIn,
      );

  /// The same rule with other copy and paste levels (null = as for everyone on the server).
  PersonRule withClipboard({required int? copyOut, required int? pasteIn}) => PersonRule(
        raw: raw,
        mode: mode,
        style: style,
        tiles: tiles,
        openAtSignIn: openAtSignIn,
        folders: folders,
        hours: hours,
        pcs: pcs,
        copyOut: copyOut,
        pasteIn: pasteIn,
      );

  /// What the workspace shows. A change here only takes effect when the person signs in again.
  String get look => <String>[
        mode,
        style,
        tiles.join(','),
        openAtSignIn,
        <String>[for (final f in folders) f.signature].join(','),
      ].join('|');

  bool sameAs(PersonRule o) =>
      look == o.look &&
      hours.sameAs(o.hours) &&
      pcs.mode == o.pcs.mode &&
      _sameStrings(pcs.list, o.pcs.list) &&
      copyOut == o.copyOut &&
      pasteIn == o.pasteIn;

  Json toJson() => <String, dynamic>{
        ...raw,
        'mode': mode,
        'style': style,
        'tiles': List<String>.of(tiles),
        'openAtSignIn': openAtSignIn,
        'folders': <Json>[for (final f in folders) f.toJson()],
        'hours': hours.toJson(),
        'pcs': pcs.toJson(),
        'copyOut': copyOut,
        'pasteIn': pasteIn,
      };
}

/// A Windows account that signs in to the server with Remote Desktop.
class Account {
  const Account({
    required this.id,
    required this.account,
    required this.user,
    required this.isAdmin,
    required this.now,
    required this.pc,
    required this.sessionId,
    required this.lastSeen,
    required this.lastSeenText,
    required this.source,
    required this.rule,
  });

  factory Account.fromJson(Json j) => Account(
        id: str(j, 'id'),
        account: str(j, 'account'),
        user: str(j, 'user'),
        isAdmin: flag(j, 'isAdmin'),
        now: flag(j, 'now'),
        pc: str(j, 'pc'),
        sessionId: intOrNull(j, 'sessionId'),
        lastSeen: timeOf(j, 'lastSeen'),
        lastSeenText: str(j, 'lastSeen'),
        source: str(j, 'source'),
        rule: PersonRule.fromJson(obj(j, 'rule')),
      );

  final String id;

  /// DOMAIN\name (or SERVER\name).
  final String account;

  /// The short name; sessions are matched by it.
  final String user;

  /// A member of the server's Administrators group: the limits do not apply.
  final bool isAdmin;

  /// Signed in right now.
  final bool now;
  final String pc;
  final int? sessionId;
  final DateTime? lastSeen;

  /// The time exactly as the server wrote it (it carries the server's offset from UTC).
  final String lastSeenText;

  /// policy, signed-in, group or local.
  final String source;
  final PersonRule rule;

  String get name {
    if (user.isNotEmpty) return user;
    final i = account.lastIndexOf('\\');
    return i >= 0 ? account.substring(i + 1) : account;
  }

  /// What is sent back as "account" when the person is saved.
  String get key => account.isNotEmpty ? account : user;

  Account withRule(PersonRule r) => Account(
        id: id,
        account: account,
        user: user,
        isAdmin: isAdmin,
        now: now,
        pc: pc,
        sessionId: sessionId,
        lastSeen: lastSeen,
        lastSeenText: lastSeenText,
        source: source,
        rule: r,
      );
}

/// Someone the server knows about who has no rule yet (offered when adding a person).
class Suggestion {
  const Suggestion({required this.account, required this.why, required this.tag});

  factory Suggestion.fromJson(Json j) => Suggestion(account: str(j, 'account'), why: str(j, 'why'), tag: str(j, 'tag'));

  final String account;
  final String why;

  /// "Has signed in", "Remote Desktop Users" or "This server".
  final String tag;
}

/// GET /api/accounts.
class AccountsState {
  const AccountsState({
    required this.domain,
    required this.serverName,
    required this.workspace,
    required this.accounts,
    required this.overridden,
    required this.clipboardDirections,
    required this.os,
    required this.suggestions,
  });

  factory AccountsState.fromJson(Json j) => AccountsState(
        domain: DomainInfo.fromJson(obj(j, 'domain')),
        serverName: str(j, 'serverName'),
        workspace: WorkspaceInfo.fromJson(obj(j, 'workspace')),
        accounts: items(j['accounts']).map(Account.fromJson).toList(),
        overridden: strs(j, 'overridden'),
        clipboardDirections: flagOr(j, 'clipboardDirections', true),
        os: str(j, 'os'),
        suggestions: items(j['suggestions']).map(Suggestion.fromJson).toList(),
      );

  final DomainInfo domain;
  final String serverName;
  final WorkspaceInfo workspace;
  final List<Account> accounts;

  /// Settings that Windows policy (for example the domain's) keeps changing back: drives, printers, clipboard.
  final List<String> overridden;

  /// Windows on this server can limit copy and paste separately (otherwise only fully on or off).
  final bool clipboardDirections;
  final String os;
  final List<Suggestion> suggestions;

  bool overrides(String setting) => overridden.contains(setting);

  AccountsState withWorkspace(WorkspaceInfo w) => AccountsState(
        domain: domain,
        serverName: serverName,
        workspace: w,
        accounts: accounts,
        overridden: overridden,
        clipboardDirections: clipboardDirections,
        os: os,
        suggestions: suggestions,
      );

  /// The server's time zone in words, worked out from the offset in the times it sent ("" when unknown).
  String get zone {
    final re = RegExp(r'([+-])(\d\d):(\d\d)$');
    for (final a in accounts) {
      final m = re.firstMatch(a.lastSeenText);
      if (m == null) continue;
      final offset = '${m.group(1)}${m.group(2)}:${m.group(3)}';
      return offset == '+05:30' ? 'India Standard Time' : 'UTC$offset';
    }
    return '';
  }
}

/// A catalog id for a new program: [a-z0-9_-], at most 24 characters, not used by [catalog] yet.
String catalogIdFor(String wanted, List<CatalogApp> catalog) {
  final taken = <String>{for (final a in catalog) a.id};
  var base = wanted.toLowerCase().replaceAll(RegExp(r'[^a-z0-9_-]+'), '-').replaceAll(RegExp(r'^-+|-+$'), '');
  if (base.isEmpty) base = 'app';
  if (base.length > 20) base = base.substring(0, 20);
  if (!taken.contains(base)) return base;
  for (var i = 2; i < 1000; i++) {
    final id = '$base-$i';
    if (!taken.contains(id)) return id;
  }
  return 'app-${taken.length}';
}

/// A program found in the server's Start menu (GET /api/apps).
class AppChoice {
  const AppChoice({required this.id, required this.name, required this.sub, required this.path, required this.ini});

  factory AppChoice.fromJson(Json j) => AppChoice(id: str(j, 'id'), name: str(j, 'name'), sub: str(j, 'sub'), path: str(j, 'path'), ini: str(j, 'ini'));

  final String id;
  final String name;
  final String sub;
  final String path;
  final String ini;
}

/// A drive or a folder in the folder browser.
class FolderItem {
  const FolderItem({required this.name, required this.path});

  final String name;
  final String path;
}

/// GET /api/browse: the folders inside [path], or the server's drives when [path] is empty.
class FolderList {
  const FolderList({required this.path, required this.parent, required this.drives, required this.entries});

  factory FolderList.fromJson(Json j) => FolderList(
        path: str(j, 'path'),
        parent: str(j, 'parent'),
        drives: <FolderItem>[for (final d in items(j['drives'])) FolderItem(name: str(d, 'label'), path: str(d, 'path'))],
        entries: <FolderItem>[for (final e in items(j['entries'])) FolderItem(name: str(e, 'name'), path: str(e, 'path'))],
      );

  final String path;
  final String parent;
  final List<FolderItem> drives;
  final List<FolderItem> entries;
}

/// Copy, paste, drives and printers as set for everyone on the server (from GET /api/rules).
class ServerDefaults {
  const ServerDefaults({required this.copyOut, required this.pasteIn, required this.drives, required this.printers});

  factory ServerDefaults.fromRules(Json j) {
    final r = obj(obj(j, 'policy'), 'redirection');
    return ServerDefaults(
      copyOut: intOrNull(r, 'copyOut') ?? 5,
      pasteIn: intOrNull(r, 'pasteIn') ?? 5,
      drives: flagOr(r, 'drives', true),
      printers: flagOr(r, 'printers', true),
    );
  }

  final int copyOut;
  final int pasteIn;
  final bool drives;
  final bool printers;
}

// ───────────── Who is signed in (GET /api/live) ─────────────

class LiveSession {
  const LiveSession({
    required this.user,
    required this.domain,
    required this.sessionId,
    required this.state,
    required this.client,
    required this.logonTime,
    required this.idleMinutes,
    required this.via,
    required this.address,
    required this.workspace,
  });

  factory LiveSession.fromJson(Json j) => LiveSession(
        user: str(j, 'user'),
        domain: str(j, 'domain'),
        sessionId: intOr0(j, 'sessionId'),
        state: str(j, 'state'),
        client: str(j, 'client'),
        logonTime: timeOf(j, 'logonTime'),
        idleMinutes: dbl(j, 'idleMinutes') ?? 0.0,
        via: str(j, 'via'),
        address: str(j, 'address'),
        workspace: flag(j, 'workspace'),
      );

  final String user;
  final String domain;
  final int sessionId;

  /// Active or Disconnected (or another Windows session state).
  final String state;

  /// The PC name Remote Desktop reports.
  final String client;
  final DateTime? logonTime;
  final double idleMinutes;

  /// link (through SI Remote) or direct; "" from servers older than 1.6.
  final String via;

  /// Where a direct session comes from.
  final String address;
  final bool workspace;

  bool get direct => via == 'direct';

  bool get disconnected => state == 'Disconnected';

  /// "Active", "Idle" or "Disconnected".
  String get stateText {
    if (disconnected) return 'Disconnected';
    if (state == 'Active') return idleMinutes >= 5 ? 'Idle' : 'Active';
    return state.isEmpty ? 'Signed in' : state;
  }
}

/// The limit on people at one time (`seats` in GET /api/live).
class LiveSeats {
  const LiveSeats({required this.max, required this.used, required this.full});

  factory LiveSeats.fromJson(Json? j) => LiveSeats(
        max: intOr0(j, 'max'),
        used: intOr0(j, 'used'),
        full: flag(j, 'full'),
      );

  /// No limit and nothing counted: what servers older than 1.9 give.
  static const LiveSeats none = LiveSeats(max: 0, used: 0, full: false);

  /// 0 = no limit.
  final int max;
  final int used;
  final bool full;

  bool get limited => max > 0;
}

/// All of GET /api/live: who is signed in, and the 1.9 fields (all missing = off on older servers).
class LiveInfo {
  const LiveInfo({required this.sessions, required this.network, required this.seats, required this.features});

  factory LiveInfo.fromJson(Json j) => LiveInfo(
        sessions: items(obj(j, 'snapshot')?['users']).map(LiveSession.fromJson).where((LiveSession s) => s.user.isNotEmpty).toList(),
        network: flag(j, 'network'),
        seats: LiveSeats.fromJson(obj(j, 'seats')),
        features: <String, bool>{
          for (final e in (obj(j, 'features') ?? <String, dynamic>{}).entries)
            if (e.value is bool) e.key: e.value == true,
        },
      );

  final List<LiveSession> sessions;

  /// The Network page is switched on for this server (the server's own setting; missing = off).
  final bool network;
  final LiveSeats seats;

  /// What this server's monitor can do (winusers, backup …); missing = not known.
  final Map<String, bool> features;
}

// ───────────── Security ─────────────

/// Who may reach the server's Remote Desktop port directly.
class PortInfo {
  const PortInfo({
    required this.mode,
    required this.state,
    required this.rdpPort,
    required this.allowFrom,
    required this.pendingUntil,
    required this.applied,
  });

  factory PortInfo.fromJson(Json? j) {
    final mode = str(j, 'mode');
    final state = str(j, 'state');
    final m = mode.isEmpty ? 'open' : mode;
    return PortInfo(
      mode: m,
      state: state.isEmpty ? m : state,
      rdpPort: intOrNull(j, 'rdpPort') ?? 3389,
      allowFrom: strs(j, 'allowFrom'),
      pendingUntil: timeOf(j, 'pendingUntil'),
      applied: str(j, 'applied'),
    );
  }

  /// open, allowlist or closed (what was chosen).
  final String mode;

  /// open, allowlist, closed or pending (a closing waits to be confirmed).
  final String state;
  final int rdpPort;
  final List<String> allowFrom;

  /// When an unconfirmed closing ends and the port opens again by itself.
  final DateTime? pendingUntil;
  final String applied;

  bool get open => state == 'open';
  bool get allowlist => state == 'allowlist';
  bool get closed => state == 'closed';
  bool get pending => state == 'pending';
}

/// An outside address with many failed sign-ins.
class Offender {
  const Offender({required this.ip, required this.tried, required this.n, required this.last, required this.status});

  factory Offender.fromJson(Json j) => Offender(
        ip: str(j, 'ip'),
        tried: strs(j, 'tried'),
        n: intOr0(j, 'n'),
        last: timeOf(j, 'last'),
        status: str(j, 'status'),
      );

  final String ip;

  /// The user names it tried.
  final List<String> tried;
  final int n;
  final DateTime? last;

  /// blocked, not-blocked or port-closed.
  final String status;
}

/// Someone signed in directly, not through SI Remote.
class DirectSession {
  const DirectSession({required this.user, required this.pc, required this.address, required this.since, required this.sessionId});

  factory DirectSession.fromJson(Json j) => DirectSession(
        user: str(j, 'user'),
        pc: str(j, 'pc'),
        address: str(j, 'address'),
        since: timeOf(j, 'since'),
        sessionId: intOr0(j, 'sessionId'),
      );

  final String user;
  final String pc;
  final String address;
  final DateTime? since;
  final int sessionId;
}

/// The five e-mail switches, in the order the Security tab shows them.
const List<String> kMailKinds = <String>['m1', 'm2', 'm3', 'm4', 'm5'];

/// GET /api/security.
class SecurityState {
  const SecurityState({
    required this.port,
    required this.failed24h,
    required this.testBeforeClosing,
    required this.watchdogOn,
    required this.linkUp,
    required this.linkSince,
    required this.linkDownSince,
    required this.ruleInEffect,
    required this.ruleCheckedAt,
    required this.emergencyOn,
    required this.emergencyUntil,
    required this.emergencyAddress,
    required this.autoBlock,
    required this.offenders,
    required this.direct,
    required this.mail,
    required this.mailTo,
  });

  factory SecurityState.fromJson(Json j) {
    final safety = obj(j, 'safety');
    final watchdog = obj(safety, 'watchdog');
    final rule = obj(safety, 'ruleCheck');
    final emergency = obj(safety, 'emergency');
    final mail = obj(j, 'mail');
    return SecurityState(
      port: PortInfo.fromJson(obj(j, 'port')),
      failed24h: intOr0(j, 'failed24h'),
      testBeforeClosing: flagOr(safety, 'testBeforeClosing', true),
      watchdogOn: flagOr(watchdog, 'on', true),
      linkUp: flagOr(watchdog, 'linkUp', true),
      linkSince: timeOf(watchdog, 'since'),
      linkDownSince: timeOf(watchdog, 'downSince'),
      ruleInEffect: flag(rule, 'inEffect'),
      ruleCheckedAt: timeOf(rule, 'checkedAt'),
      emergencyOn: flag(emergency, 'on'),
      emergencyUntil: timeOf(emergency, 'until'),
      emergencyAddress: str(emergency, 'address'),
      autoBlock: flagOr(j, 'autoBlock', true),
      offenders: items(j['offenders']).map(Offender.fromJson).toList(),
      direct: items(j['direct']).map(DirectSession.fromJson).toList(),
      mail: <String, bool>{for (final k in kMailKinds) k: flagOr(mail, k, true)},
      mailTo: strs(j, 'mailTo'),
    );
  }

  final PortInfo port;
  final int failed24h;
  final bool testBeforeClosing;
  final bool watchdogOn;
  final bool linkUp;
  final DateTime? linkSince;
  final DateTime? linkDownSince;
  final bool ruleInEffect;
  final DateTime? ruleCheckedAt;
  final bool emergencyOn;
  final DateTime? emergencyUntil;
  final String emergencyAddress;
  final bool autoBlock;
  final List<Offender> offenders;
  final List<DirectSession> direct;

  /// m1 … m5 → on or off.
  final Map<String, bool> mail;
  final List<String> mailTo;
}

/// One line of a check ("The SI Remote link is running").
class CheckStep {
  const CheckStep({required this.ok, required this.text});

  factory CheckStep.fromJson(Json j) => CheckStep(ok: flag(j, 'ok'), text: str(j, 'text'));

  final bool ok;
  final String text;
}

/// The answer of a check that has steps: the link check, and closing the port with the test first.
class StepsResult {
  const StepsResult({required this.ok, required this.steps, required this.error});

  factory StepsResult.fromJson(Json j) => StepsResult(
        ok: flag(j, 'ok'),
        steps: items(j['steps']).map(CheckStep.fromJson).toList(),
        error: str(j, 'error'),
      );

  final bool ok;
  final List<CheckStep> steps;

  /// Why it did not work (empty when it did).
  final String error;

  /// The same result, with [fallback] as the reason when the answer did not give one.
  StepsResult withError(String fallback) => StepsResult(ok: ok, steps: steps, error: error.isNotEmpty ? error : fallback);
}
