// SI Remote control plane — runs on https://siremote.solutioninfotech.in (4.7; before: https://provision.shavi.in, still served)
//
// Roles
//   Super-admin  admin@, marketing@ and support@solutioninfotech.in (fixed in SUPER_ADMINS below). Everything.
//   Admin        an email a super-admin assigns to a server. Dashboard, rules, PCs and client key of that server.
//   End user     a PC enrolled with UserSetup. Gets its own Access service token; can be blocked alone.
//
// 1.6: PCs also carry a USB-drive setting (allow, read only, block) that they fetch when they report in;
//      the admin window is one web page (PORTAL_HTML) that works for every server through the relay;
//      servers can send alerts with their report, which are e-mailed to the people who look after that server.
//
// Bindings (Worker › Settings › Bindings)
//   REQS    KV namespace          setup requests + rate limits (short-lived)
//   DB      D1 database           servers, admins, PCs, audit log (tables are created automatically)
//   MAILER  Send Email binding    sends from MAIL_FROM via Email Routing on shavi.in
//   FILES   R2 bucket             2.4: the uploaded program versions (bucket siremote-files; see updates.part.js). Without it, no updates are offered.
// Variables / secrets
//   CF_API_TOKEN   secret  Account › Cloudflare Tunnel › Edit; Account › Access: Apps and Policies › Edit;
//                          Account › Access: Service Tokens › Edit; Zone (shavi.in) › DNS › Edit
//   CLIENT_KEY     secret  32-byte AES key, base64 — must match Secrets.cs
//   ACCOUNT_ID, ZONE_ID, ZONE_NAME (shavi.in), ACCESS_TEAM, ACCESS_AUD (Access app covering /approve and /console),
//   MAIL_FROM, BASE_URL (https://siremote.solutioninfotech.in), ALSO_URLS (4.7: older addresses still accepted, https://provision.shavi.in), MONITOR_SESSION (optional, default 720h)

import { EmailMessage } from "cloudflare:email";

const SUPER_ADMINS = ["admin@solutioninfotech.in", "marketing@solutioninfotech.in", "support@solutioninfotech.in"];
const ID_ALPHABET = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
const SUB_FIRST = "abcdefghijkmnpqrstuvwxyz";
const SUB_REST = "abcdefghijkmnpqrstuvwxyz23456789";
const PENDING_TTL = 1800;
const APPROVED_TTL = 86400;
const CLIENT_LOCAL_PORT = 13389;
const ID_RE = "(REQ-[A-Z0-9]{6})";
const SUB_RE = "([a-z][a-z0-9-]{1,29})";
const CODE_ATTEMPTS = 5;
const MON_SUFFIX = "-mon";
const NAME_RE = /^[a-z][a-z0-9-]{1,28}[a-z0-9]$/;
const EMAIL_RE = /^[^\s@<>"']{1,64}@[a-z0-9.-]{1,190}\.[a-z]{2,}$/i;
const RESERVED = new Set(["www", "mail", "api", "provision", "monitor", "admin", "approve", "console", "ftp", "smtp", "imap", "pop", "vpn", "remote", "ns1", "ns2"]);
const MAX_PCS_PER_SERVER = 300;

export default {
  async fetch(request, env, ctx) {
    const url = new URL(request.url);
    const path = url.pathname;
    const method = request.method;
    try {
      await ensureSchema(env);
      // ── programs (no browser login) ──
      if (path === "/api/whoami" && method === "GET") return json({ ip: clientIp(request) });
      if (path === "/api/request" && method === "POST") return await createRequest(request, env);
      let m;
      if ((m = path.match(new RegExp(`^/api/status/${ID_RE}$`))) && method === "GET") return await getStatus(request, env, m[1]);
      if ((m = path.match(new RegExp(`^/api/resend/${ID_RE}$`))) && method === "POST") return await resend(request, env, m[1]);
      if ((m = path.match(new RegExp(`^/api/complete/${ID_RE}$`))) && method === "POST") return await complete(request, env, m[1]);
      if (path === "/api/agent/heartbeat" && method === "POST") return await heartbeat(request, env);
      if (path === "/api/agent/poll" && method === "POST") return await agentPoll(request, env);
      if (path === "/api/agent/attackers" && method === "POST") return await agentAttackers(request, env);   // 4.13
      if (/^\/api\/country\/[a-z]{2}$/.test(path) && method === "GET") return await countryList(path.slice(-2));   // 4.14: India's list for servers that cannot reach ipdeny.com
      if (path === "/api/agent/relay-result" && method === "POST") return await agentRelayResult(request, env);
      if (path === "/api/agent/tunnel-token" && method === "POST") return await agentTunnelToken(request, env);
      if (path === "/api/agent/direct" && method === "POST") return await agentDirect(request, env);
      if (path === "/api/enroll" && method === "POST") return await enroll(request, env);
      if (path === "/api/device/ping" && method === "POST") return await devicePing(request, env);
      if (path === "/api/device/remove" && method === "POST") return await deviceSelfRemove(request, env);
      if (path === "/api/device/diag" && method === "POST") return await deviceDiag(request, env);   // 2.9: the end user's connection diagnosis
      // 2.6 (DEVICE): a tunnel PC uploads one screenshot (the file is the body); the server's monitor pulls the batch at its heartbeat and deletes it
      if (path === "/api/pc/shot" && method === "POST") return await pcShotUpload(request, env);
      if (path === "/api/agent/shots" && method === "POST") return await agentShots(request, env);
      // 2.9: remote help — the person's answer, the pictures of the screen (each answer carries the admin's clicks and keys), Stop (care.part.js)
      if (path === "/api/assist/answer" && method === "POST") return await assistAnswer(request, env);
      if (path === "/api/assist/frame" && method === "POST") return await assistFrame(request, env);
      if (path === "/api/assist/end" && method === "POST") return await assistPcEnd(request, env);
      // 2.3: the sign-in screen of the PC program (per-server branding) and the password check before the remote screen
      if (path === "/api/pc/branding" && (method === "GET" || method === "POST")) return await pcBranding(request, env, url);
      if (path === "/api/pc/authcheck" && method === "POST") return await pcAuthCheck(request, env);
      // 2.4: program files for automatic updates (updates.part.js)
      if ((m = path.match(/^\/api\/pc\/release\/(user|admin|server)\/([0-9.]{3,12})$/)) && (method === "GET" || method === "HEAD")) return await pcReleaseDownload(request, env, m[1], m[2]);
      if ((m = path.match(/^\/api\/agent\/release\/server\/([0-9.]{3,12})$/)) && (method === "GET" || method === "HEAD")) return await agentReleaseDownload(request, env, m[1]);
      // 4.5: the build machine uploads a freshly compiled program (header X-Release-Key = RELEASE_PUSH_KEY). No sign-in.
      if ((m = path.match(/^\/api\/release\/push\/(user|admin|server|localadmin)\/([0-9.]{3,12})$/)) && method === "POST") return await releasePush(request, env, m[1], m[2], url);

      // ── admin devices (mobile app, Windows client Admin option): pairing code once, then a device token ──
      if (path === "/api/a/pair" && method === "POST") return await devicePair(request, env);
      if (path.startsWith("/api/a/")) {
        const device = await authBearer(request, env);
        if (!device) return json({ error: "This device is no longer signed in. Pair it again." }, 401);
        return await consoleApi(request, env, device.email, path.slice("/api/a".length), method, { via: "bearer", device, url });
      }
      // ── web portal opened from those apps (one-time ticket, then a browser session) ──
      if (path === "/a" || path.startsWith("/a/")) return await portalRoute(request, env, url);

      // ── people (4.7: SI Remote's own sign-in, signin.part.js; the provider's sign-in token is still accepted while it is in place) ──
      const signinR = await signinRoute(request, env, url);
      if (signinR) return signinR;
      if (path === "/approve/servers" || path === "/console/") return Response.redirect(`${env.BASE_URL}/console`, 302);
      if ((m = path.match(new RegExp(`^/approve/${ID_RE}$`)))) {
        const who = await webUser(request, env);
        if (!who && method === "GET") return Response.redirect(`${url.origin}/signin?next=${encodeURIComponent(path)}`, 302);
        if (!isSuper(who)) return html(page("Not allowed", `<p>Only Solution Infotech super-admins can approve new servers.</p>`), 403);
        if (method === "GET") return await approvePage(env, m[1], who);
        if (method === "POST") return await approveAction(request, env, m[1], who);
      }
      if (path === "/console" || path.startsWith("/console/api/")) {
        const who = await webUser(request, env);
        if (!who) return path === "/console" ? Response.redirect(`${url.origin}/signin?next=/console`, 302) : json({ error: "signed_out" }, 401);
        if (path === "/console") return consolePage("console");
        return await consoleApi(request, env, who, path.slice("/console/api".length), method, { via: "access", url });
      }
      if (path === "/" || path === "/approve" || path === "/approve/") return Response.redirect(`${url.origin}/console`, 302);   // 4.7: the address alone opens the console (sign-in first when needed)
      return new Response("Not found", { status: 404 });
    } catch (e) {
      if (e instanceof HttpError) return json({ error: e.message }, e.status);
      console.error("unhandled", e && e.stack ? e.stack : e);
      return json({ error: "server_error" }, 500);
    }
  },
  // 4.8: cron "30 15 * * *" (21:00 IST) sends the day's queued alerts as two e-mails per person
  async scheduled(event, env, ctx) {
    ctx.waitUntil(sendDailyReports(env).catch((e) => console.error("daily reports", e && e.stack ? e.stack : e)));
  },
};

// ───────────────────────── Database ─────────────────────────

let schemaReady = false;
async function ensureSchema(env) {
  if (schemaReady) return;
  await env.DB.batch([
    env.DB.prepare(`CREATE TABLE IF NOT EXISTS servers (
      sub TEXT PRIMARY KEY, hostname TEXT, label TEXT, computer TEXT, ip TEXT, port INTEGER,
      tunnel_id TEXT, tunnel_name TEXT, monitor_hostname TEXT, rdp_app_id TEXT, monitor_app_id TEXT,
      device_policy_id TEXT, enroll_key TEXT, enroll_hash TEXT, agent_hash TEXT,
      approved_by TEXT, created_at INTEGER, last_seen INTEGER, version TEXT, stats TEXT, legacy INTEGER DEFAULT 0)`),
    env.DB.prepare(`CREATE TABLE IF NOT EXISTS admins (
      sub TEXT, email TEXT, added_by TEXT, added_at INTEGER, PRIMARY KEY (sub, email))`),
    env.DB.prepare(`CREATE TABLE IF NOT EXISTS devices (
      id TEXT PRIMARY KEY, sub TEXT, pc_name TEXT, win_user TEXT, token_id TEXT, client_id TEXT, secret_hash TEXT,
      enrolled_at INTEGER, last_seen INTEGER, status TEXT, changed_by TEXT)`),
    env.DB.prepare(`CREATE INDEX IF NOT EXISTS devices_sub ON devices (sub)`),
    env.DB.prepare(`CREATE TABLE IF NOT EXISTS audit (
      id INTEGER PRIMARY KEY AUTOINCREMENT, at INTEGER, actor TEXT, sub TEXT, action TEXT, detail TEXT)`),
    env.DB.prepare(`CREATE INDEX IF NOT EXISTS audit_sub ON audit (sub, at)`),
    // 1.5: paired admin devices, the web portal's sign-in, and the relay to each server's monitor
    env.DB.prepare(`CREATE TABLE IF NOT EXISTS admin_devices (
      id TEXT PRIMARY KEY, email TEXT, name TEXT, platform TEXT, token_hash TEXT, created_at INTEGER, last_seen INTEGER,
      revoked INTEGER DEFAULT 0, paired_by TEXT)`),
    env.DB.prepare(`CREATE INDEX IF NOT EXISTS admin_devices_token ON admin_devices (token_hash)`),
    env.DB.prepare(`CREATE INDEX IF NOT EXISTS admin_devices_email ON admin_devices (email)`),
    env.DB.prepare(`CREATE TABLE IF NOT EXISTS pairing (
      hash TEXT PRIMARY KEY, email TEXT, created_by TEXT, created_at INTEGER, expires_at INTEGER)`),
    env.DB.prepare(`CREATE TABLE IF NOT EXISTS portal_tickets (hash TEXT PRIMARY KEY, device_id TEXT, expires_at INTEGER, next TEXT)`),
    env.DB.prepare(`CREATE TABLE IF NOT EXISTS portal_sessions (hash TEXT PRIMARY KEY, device_id TEXT, created_at INTEGER, expires_at INTEGER)`),
    env.DB.prepare(`CREATE TABLE IF NOT EXISTS relay (
      id TEXT PRIMARY KEY, sub TEXT, ckey TEXT, method TEXT, path TEXT, query TEXT, body TEXT, who TEXT, role TEXT,
      created_at INTEGER, taken_at INTEGER, done_at INTEGER, status INTEGER, ctype TEXT, enc TEXT, result TEXT, cd TEXT)`),
    env.DB.prepare(`CREATE INDEX IF NOT EXISTS relay_wait ON relay (sub, taken_at, done_at)`),
    env.DB.prepare(`CREATE INDEX IF NOT EXISTS relay_cache ON relay (sub, ckey, done_at)`),
    env.DB.prepare(`CREATE TABLE IF NOT EXISTS relay_hot (sub TEXT PRIMARY KEY, until_at INTEGER)`),
    // 2.3: the sign-in screen of the PC program, per server (name, colour, welcome line, logo as a data URL); rev tells PCs when to fetch it again
    env.DB.prepare(`CREATE TABLE IF NOT EXISTS branding (sub TEXT PRIMARY KEY, name TEXT, color TEXT, welcome TEXT, logo TEXT, rev INTEGER NOT NULL DEFAULT 0)`),
    // 2.3: the addresses each server blocked by itself (wrong passwords, repeat offenders); every server receives the union of the others' in its heartbeat answer
    env.DB.prepare(`CREATE TABLE IF NOT EXISTS blocked_shared (sub TEXT, addr TEXT, until INTEGER, reason TEXT, updated INTEGER, PRIMARY KEY (sub, addr))`),
    // 4.13: attackers blocked on one server, shared with every server (own rule there, own cap); unblocked = lifted everywhere; flagged = a server saw it sign in
    env.DB.prepare(`CREATE TABLE IF NOT EXISTS attack_blocks (ip TEXT PRIMARY KEY, kind TEXT, reason TEXT, first_sub TEXT, first_label TEXT, at INTEGER, updated INTEGER,
      unblocked INTEGER NOT NULL DEFAULT 0, flagged TEXT, force INTEGER NOT NULL DEFAULT 0, servers INTEGER NOT NULL DEFAULT 1)`),
    env.DB.prepare(`CREATE INDEX IF NOT EXISTS attack_blocks_upd ON attack_blocks (updated)`),
    env.DB.prepare(`CREATE INDEX IF NOT EXISTS attack_blocks_sub ON attack_blocks (first_sub, at)`),
    // 2.4: uploaded program versions, which one is current, and settings such as the server update window (updates.part.js)
    ...updatesSchema(env),
    // 2.8: organisations, their tags, local admins (right B; right A stays in admins) and locked rules (orgs.part.js)
    ...orgsSchema(env),
    ...meshSchema(env),
    ...signinSchema(env),   // 4.7: own sign-in   // 4.7: Remote help on MeshCentral
    ...careSchema(env),   // 2.9: care requests, remote help
    // 2.5: which renewal e-mails were sent, per server and renewal date ("soon" = 7 days before, "overdue" = a day after), so none is sent twice
    env.DB.prepare(`CREATE TABLE IF NOT EXISTS billing_mail (sub TEXT, renews_on TEXT, kind TEXT, sent_at INTEGER, PRIMARY KEY (sub, renews_on, kind))`),
    // 2.6 (RAPP): the published apps of each server, as its monitor last reported them at the heartbeat; the PCs receive them at their check-in
    env.DB.prepare(`CREATE TABLE IF NOT EXISTS server_apps (sub TEXT, id TEXT, name TEXT, exe TEXT, args TEXT, icon TEXT, rev INTEGER NOT NULL DEFAULT 0, PRIMARY KEY (sub, id))`),
    // 2.6 (DEVICE): the control rules of each server (pc_id = '*' is the default for every PC; a PC's own row overrides it), the commands a PC
    // still has to run, and the inventory each PC last reported (with its theft-lock report and screenshot count folded in).
    env.DB.prepare(`CREATE TABLE IF NOT EXISTS device_rules (sub TEXT, pc_id TEXT, json TEXT, rev INTEGER NOT NULL DEFAULT 1, PRIMARY KEY (sub, pc_id))`),
    env.DB.prepare(`CREATE TABLE IF NOT EXISTS device_commands (id TEXT PRIMARY KEY, sub TEXT, pc_id TEXT, kind TEXT, at TEXT, text TEXT, by TEXT, created INTEGER, acked INTEGER NOT NULL DEFAULT 0)`),
    env.DB.prepare(`CREATE INDEX IF NOT EXISTS device_commands_pc ON device_commands (sub, pc_id, acked)`),
    env.DB.prepare(`CREATE TABLE IF NOT EXISTS device_inventory (sub TEXT, pc_id TEXT, json TEXT, updated INTEGER, PRIMARY KEY (sub, pc_id))`),
    // 2.9: the browser history of managed PCs (Chrome and Edge, every person), sent with their check-ins; kept PC_HISTORY_DAYS days
    env.DB.prepare(`CREATE TABLE IF NOT EXISTS device_history (sub TEXT, pc_id TEXT, at INTEGER, user TEXT, browser TEXT, url TEXT, title TEXT)`),
    env.DB.prepare(`CREATE INDEX IF NOT EXISTS device_history_pc ON device_history (sub, pc_id, at)`),
    // 2.9: every right given, changed or taken away, with what it was before (Console → Permissions); never deleted
    env.DB.prepare(`CREATE TABLE IF NOT EXISTS perm_log (id INTEGER PRIMARY KEY AUTOINCREMENT, at INTEGER, actor TEXT, kind TEXT, action TEXT, subject TEXT, scope TEXT, sub TEXT, org_id TEXT, before TEXT, after TEXT)`),
    env.DB.prepare(`CREATE INDEX IF NOT EXISTS perm_log_at ON perm_log (at)`),
  ]);
  // 1.6: USB-drive control, the PC program's version and the PCs' fast check-in. Databases made by 1.5 get the columns once.
  for (const [table, columns] of [["devices", DEVICE_COLUMNS], ["servers", SERVER_COLUMNS], ["relay_hot", HOT_COLUMNS], ["pairing", PAIR_COLUMNS], ["admin_devices", ADMIN_DEVICE_COLUMNS], ["orgs", ORG_COLUMNS], ["assist", ASSIST_COLUMNS]]) {
    const have = new Set((await all(env, `PRAGMA table_info(${table})`)).map((c) => c.name));
    for (const [name, def] of columns) {
      if (have.has(name)) continue;
      try { await env.DB.prepare(`ALTER TABLE ${table} ADD COLUMN ${name} ${def}`).run(); }
      catch (e) { if (!/duplicate column/i.test(String((e && e.message) || e))) throw e; }   // another copy of the Worker was faster
    }
  }
  // 2.5: servers that existed before the account columns start their service when they were added (or now, when even that is unknown)
  await run(env, "UPDATE servers SET service_start = COALESCE(created_at, ?) WHERE service_start IS NULL", Date.now());
  schemaReady = true;
}
const DEVICE_COLUMNS = [
  ["usb", "TEXT NOT NULL DEFAULT 'allow'"],
  ["usb_applied", "TEXT"],
  ["usb_at", "INTEGER"],
  ["client_ver", "TEXT"],
  ["cert_fp", "TEXT"],        // 2.0: SHA-256 of the PC's own certificate (the direct link's allow-list)
  ["link_applied", "TEXT"],   // 2.0: "direct" or "tunnel", as the PC last reported it
  ["hw_json", "TEXT"],        // 2.1: what the PC says about its hardware (hashes only; see normHw)
  ["hotkey", "TEXT NOT NULL DEFAULT 'Ctrl+Alt+Q'"],   // 2.2: the hotkey the PC program listens for, chosen by the admin
  ["hw_id", "TEXT"],          // 2.1: the PC's hardware id (16 hex), the identity people are bound to
  // 2.7: what the PC last said about its automatic update (check-in body upd:{state,version}); NULL = nothing pending
  ["upd_state", "TEXT"],
  ["upd_ver", "TEXT"],
  ["upd_at", "INTEGER"],
  // 2.8: the tag the organisation gave the PC (HO, Branch …; NULL = new), whether the PC may open the remote screen (0 = managed only:
  // no Connect button, not allowed through the hosted link, refused by a direct server), and the person an admin assigned to it
  ["tag", "TEXT"],
  ["rdp", "INTEGER NOT NULL DEFAULT 1"],
  ["assigned", "TEXT"],
  ["alias", "TEXT"],   // 2.9: the friendly name an admin gave the PC (shown instead of its Windows name)
];
const SERVER_COLUMNS = [
  ["allow_remember", "INTEGER NOT NULL DEFAULT 1"],   // 1.9: may people save their Windows password on their PC
  // 2.0: the direct link. Servers that exist keep "tunnel".
  ["link_mode", "TEXT DEFAULT 'tunnel'"],
  ["direct_host", "TEXT"],
  ["direct_backup", "TEXT"],   // 4.5: JSON list of up to 3 backup names; PCs try them when the main address does not answer
  ["direct_port", "INTEGER DEFAULT 443"],
  ["server_fp", "TEXT"],
  ["direct_rev", "INTEGER DEFAULT 0"],
  ["direct_state", "TEXT"],
  ["monitor_port", "INTEGER"],
  // 2.5: the customer account behind a server — the client's name, when the service started (ms) and how many months one bill covers
  ["client", "TEXT"],
  ["service_start", "INTEGER"],
  ["billing_months", "INTEGER NOT NULL DEFAULT 12"],
  // 2.6: device control (screenshots, theft lock, inventory, power). Off until a super-admin turns it on; PCs ignore everything while off.
  ["local_control", "INTEGER NOT NULL DEFAULT 0"],
  // 2.6 (RAPP): the revision of the published-apps list the monitor last reported (server_apps holds the apps themselves)
  ["apps_rev", "INTEGER NOT NULL DEFAULT 0"],
  // 2.7: a super-admin pressed "Update now": the next heartbeat answer carries update.installNow (then it is cleared)
  ["install_now", "INTEGER NOT NULL DEFAULT 0"],
  // 4.10: the public address the server's monitor reports from (its outgoing address), so every server's address is on the common list of addresses allowed abroad
  ["agent_ip", "TEXT"],
  // 2.8: the organisation the server belongs to (orgs.id); client keeps the organisation's name
  ["org_id", "TEXT"],
  // 2.9: is_local = 1 for the hidden "local" entry of an organisation (its key lets PCs join with no server; never listed as a server);
  // users_committed = the Windows users the client pays for on this server (0 = unlimited; more only warns)
  ["is_local", "INTEGER NOT NULL DEFAULT 0"],
  ["users_committed", "INTEGER NOT NULL DEFAULT 0"],
];
const HOT_COLUMNS = [
  ["pcs_until", "INTEGER"],   // the PCs of this server report every 15 seconds until then (set by the PCs tab and by a USB change)
];
// 2.4: a pairing code, and the device made with it, can be limited to ONE server (the admin program then shows only that server, and the
// service answers only for it). NULL = every server the person may see.
const PAIR_COLUMNS = [["only_sub", "TEXT"]];
const ADMIN_DEVICE_COLUMNS = [["only_sub", "TEXT"], ["app_ver", "TEXT"]];
const ASSIST_COLUMNS = [["delivered_at", "INTEGER"]];   // 4.4.1: when the PC first received a remote-help question (the answer timer starts then)   // 2.7: app_ver = the version SI Remote Admin sent with its update check

const one = (env, sql, ...args) => env.DB.prepare(sql).bind(...args).first();
const all = async (env, sql, ...args) => (await env.DB.prepare(sql).bind(...args).all()).results || [];
const run = (env, sql, ...args) => env.DB.prepare(sql).bind(...args).run();

async function audit(env, actor, sub, action, detail = "") {
  await run(env, "INSERT INTO audit (at, actor, sub, action, detail) VALUES (?, ?, ?, ?, ?)",
    Date.now(), actor, sub || null, action, String(detail).slice(0, 500));
}

/**
 * 2.9: one change of a right in the permission history: kind "server-admin" (right A on one server), "local-admin" (an organisation's local
 * admin, rights A and B), "admin-device" (a phone or PC signed in to an admin account), "server" / "organisation" (deleted with the rights in it).
 * before / after: what the right was (objects, stored as JSON). Never throws: the change itself has already happened.
 */
async function permLog(env, actor, kind, action, subject, scope, { sub = null, orgId = null, before = null, after = null } = {}) {
  try {
    await run(env, "INSERT INTO perm_log (at, actor, kind, action, subject, scope, sub, org_id, before, after) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?)",
      Date.now(), actor || "", kind, action, String(subject || "").slice(0, 200), String(scope || "").slice(0, 200), sub, orgId,
      before ? JSON.stringify(before).slice(0, 4000) : null, after ? JSON.stringify(after).slice(0, 4000) : null);
  } catch (e) { console.error("perm log", e && e.message ? e.message : e); }
}
const PERM_PAGE = 50;
/** GET /permissions?from=&to=&tz=&q=&action=&page= (super-admins): the permission history, newest first. */
async function permHistory(env, sp) {
  const tz = Math.max(-840, Math.min(840, parseInt(sp.get("tz") || "0", 10) || 0));
  const day = (d) => { const x = /^(\d{4})-(\d{2})-(\d{2})$/.exec(String(d || "")); return x ? Date.UTC(+x[1], +x[2] - 1, +x[3]) + tz * 60_000 : null; };
  const from = day(sp.get("from")) ?? 0, to = (day(sp.get("to")) ?? Date.now()) + 86400_000;
  let where = "at >= ? AND at < ?"; const args = [from, to];
  const action = String(sp.get("action") || "");
  if (["added", "changed", "removed"].includes(action)) { where += " AND action = ?"; args.push(action); }
  const q = String(sp.get("q") || "").trim().replace(/[%_]/g, "").slice(0, 80);
  if (q) { where += " AND (subject LIKE ? OR scope LIKE ? OR actor LIKE ?)"; args.push("%" + q + "%", "%" + q + "%", "%" + q + "%"); }
  const total = (await one(env, `SELECT COUNT(*) AS n FROM perm_log WHERE ${where}`, ...args)).n;
  const pages = Math.max(1, Math.ceil(total / PERM_PAGE));
  const page = Math.min(Math.max(0, parseInt(sp.get("page") || "0", 10) || 0), pages - 1);
  const rows = await all(env, `SELECT id, at, actor, kind, action, subject, scope, sub, org_id AS orgId, before, after FROM perm_log WHERE ${where} ORDER BY at DESC, id DESC LIMIT ? OFFSET ?`, ...args, PERM_PAGE, page * PERM_PAGE);
  const parse = (t) => { try { return t ? JSON.parse(t) : null; } catch { return null; } };
  return { total, page, pages, pageSize: PERM_PAGE, items: rows.map((r) => ({ ...r, before: parse(r.before), after: parse(r.after) })) };
}

async function serverAdmins(env, sub) {
  return (await all(env, "SELECT email FROM admins WHERE sub = ? ORDER BY email", sub)).map((r) => r.email);
}

/** "super", "admin" or null for this person on this server. */
async function roleOn(env, who, sub) {
  if (isSuper(who)) return "super";
  if (!who || !sub) return null;
  return (await one(env, "SELECT 1 AS ok FROM admins WHERE sub = ? AND email = ?", sub, who)) ? "admin" : null;
}

// ───────────────────────── Server Setup program ─────────────────────────

async function createRequest(request, env) {
  const ip = clientIp(request);
  const rlKey = `rl:${ip}`;
  const count = parseInt((await env.REQS.get(rlKey)) || "0", 10);
  if (count >= 5) return json({ error: "rate_limited" }, 429);
  await env.REQS.put(rlKey, String(count + 1), { expirationTtl: 3600 });

  let body;
  try { body = await request.json(); } catch { return json({ error: "bad_json" }, 400); }
  const computer = clean(body.computer, 63);
  const label = clean(body.label, 80) || computer;
  const port = parseInt(body.port, 10);
  if (!computer || !(port >= 1 && port <= 65535)) return json({ error: "invalid_input" }, 400);
  const monitorPort = parseInt(body.monitorPort, 10);
  const wantMonitor = monitorPort >= 1024 && monitorPort <= 65535;

  const mode = body.mode === "direct" ? "direct" : "tunnel";   // 2.0: an older Server Setup sends no mode and gets the private connection
  let name = String(body.name || "").trim().toLowerCase();
  if (name) {
    const problem = nameProblem(name);
    if (problem) return json({ error: "invalid_name", message: problem }, 400);
    if (!(await nameFree(env, name, mode !== "direct"))) return json({ error: "name_taken", message: `${name}.${env.ZONE_NAME} is already in use.` }, 409);
  }

  const id = "REQ-" + rand(ID_ALPHABET, 6);
  const pollSecret = randHex(32);
  const code = String(100000 + (crypto.getRandomValues(new Uint32Array(1))[0] % 900000));
  const rec = {
    id, status: "pending", computer, label, port, ip, name: name || null, mode,
    directPort: (mode === "direct" && Number.isInteger(body.directPort) && body.directPort >= 1 && body.directPort <= 65535 && ![80, 135, 139, 445, 3389, 5985, 5986].includes(body.directPort) && body.directPort !== port) ? body.directPort : 443,
    monitorPort: wantMonitor ? monitorPort : null,
    appVersion: clean(body.appVersion, 20),
    created: Date.now(), pollHash: await sha256(pollSecret), resends: 0,
    codeHash: await sha256(`${id}:${code}`), codeTries: 0,
  };
  await putRec(env, rec, PENDING_TTL);
  await sendMail(env, SUPER_ADMINS, `Approve RDP connection ${id} – ${label}`, approvalEmail(env, rec));
  return json({ id, pollSecret, code, expiresIn: PENDING_TTL });
}

async function getStatus(request, env, id) {
  const rec = await loadAuthed(request, env, id);
  if (!rec) return json({ status: "expired" }, 404);
  const out = { status: rec.status, approvedBy: rec.approvedBy || null, mode: rec.mode === "direct" ? "direct" : "tunnel" };
  if (rec.status === "approved") {
    Object.assign(out, {
      hostname: rec.hostname, subdomain: rec.subdomain,
      tunnelName: rec.tunnelName, tunnelId: rec.tunnelId, tunnelToken: rec.tunnelToken,
      monitorHostname: rec.monitorHostname || null, accessTeam: env.ACCESS_TEAM, monitorAud: rec.monitorAud || null,
      agentSecret: rec.agentSecret, provisionBase: env.BASE_URL,
    });
  }
  if (rec.status === "failed") out.error = rec.error;
  return json(out);
}

async function resend(request, env, id) {
  const rec = await loadAuthed(request, env, id);
  if (!rec) return json({ status: "expired" }, 404);
  if (rec.status !== "pending") return json({ status: rec.status }, 409);
  if (rec.resends >= 3) return json({ error: "too_many_resends" }, 429);
  rec.resends++;
  const left = Math.max(60, Math.floor((rec.created + PENDING_TTL * 1000 - Date.now()) / 1000));
  await putRec(env, rec, left);
  await sendMail(env, SUPER_ADMINS, `Approve RDP connection ${id} – ${rec.label} (reminder)`, approvalEmail(env, rec));
  return json({ status: "pending", resends: rec.resends });
}

async function complete(request, env, id) {
  const rec = await loadAuthed(request, env, id);
  if (!rec) return json({ status: "expired" }, 404);
  if (rec.status === "completed") return json({ status: "completed", clientKey: rec.clientKey, connections: rec.connections || 0, mode: rec.mode === "direct" ? "direct" : "tunnel" });
  if (rec.status !== "approved") return json({ status: rec.status }, 409);

  const direct = rec.mode === "direct";
  let connections = 0;
  if (!direct) {   // a direct server has nothing at the provider to wait for
    const t = await cf(env, `/accounts/${env.ACCOUNT_ID}/cfd_tunnel/${rec.tunnelId}`);
    const tunnelStatus = t.result.status;
    connections = (t.result.connections || []).length;
    if (tunnelStatus !== "healthy" && tunnelStatus !== "degraded") return json({ status: "waiting", tunnelStatus, connections }, 202);
  }

  const enrollSecret = randHex(24);
  const clientKey = await makeKeyFor(env, {
    link_mode: direct ? "direct" : "tunnel", hostname: rec.hostname, label: rec.label, sub: rec.subdomain, ip: rec.ip,
    direct_host: null, direct_port: rec.directPort || 443, server_fp: null,
  }, enrollSecret);
  // 2.5: the account the approver filled in (client, start date, billing cycle); the service starts at the approval unless a date was chosen
  const acct = rec.account || {};
  await run(env, `INSERT OR REPLACE INTO servers (sub, hostname, label, computer, ip, port, tunnel_id, tunnel_name, monitor_hostname,
      rdp_app_id, monitor_app_id, device_policy_id, enroll_key, enroll_hash, agent_hash, approved_by, created_at, last_seen, version, stats, legacy,
      link_mode, direct_port, direct_rev, monitor_port, client, service_start, billing_months)
      VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, NULL, ?, ?, ?, ?, ?, ?, ?, NULL, 0, ?, ?, 0, ?, ?, ?, ?)`,
    rec.subdomain, rec.hostname, rec.label, rec.computer, rec.ip, rec.port, rec.tunnelId || null, rec.tunnelName || null, rec.monitorHostname || null,
    rec.rdpAppId || null, rec.monitorAppId || null, clientKey, await sha256(enrollSecret), rec.agentHash, rec.approvedBy, Date.now(), Date.now(), rec.appVersion || null,
    direct ? "direct" : "tunnel", rec.directPort || 443, rec.monitorPort || null,
    acct.client || null, acct.serviceStart ? isoToMs(acct.serviceStart) : (rec.approvedAt || Date.now()), BILLING_CYCLES.includes(acct.billingMonths) ? acct.billingMonths : 12);
  await audit(env, rec.approvedBy, rec.subdomain, "Server added", `${rec.label} (${rec.computer}, ${rec.ip})${direct ? " · direct link" : ""}`);

  rec.status = "completed";
  rec.clientKey = clientKey;
  rec.connections = connections;
  rec.completedAt = Date.now();
  delete rec.tunnelToken;
  delete rec.agentSecret;
  await putRec(env, rec, APPROVED_TTL);
  await sendMail(env, SUPER_ADMINS, `Client key – ${rec.label} (${rec.subdomain})`, clientKeyEmail(env, rec.label, direct ? "" : rec.hostname, clientKey, true));
  return json({ status: "completed", clientKey, connections, mode: direct ? "direct" : "tunnel" });
}

// ───────────────────────── Approval page (super-admins only) ─────────────────────────

async function approvePage(env, id, who, note = "") {
  const rec = await getRec(env, id);
  if (!rec) return html(page("Request expired", `<p>${esc(id)} has expired or does not exist.</p>`), 404);
  const details = detailsTable(rec);
  if (rec.status !== "pending") {
    return html(page(`${esc(id)}: ${esc(rec.status)}`, `${details}${rec.approvedBy ? `<p class="muted">Handled by ${esc(rec.approvedBy)}.</p>` : ""}${rec.error ? `<p class="bad">${esc(rec.error)}</p>` : ""}<p><a href="/console">Open the console</a></p>`));
  }
  return html(page(`Approve ${esc(id)}?`, `
    ${note ? `<p class="bad">${esc(note)}</p>` : ""}
    <p>A server is asking for a hidden RDP address on ${esc(env.ZONE_NAME)}. Approve only if you started this setup.</p>
    ${details}
    <form method="post">
      <label for="code" style="display:block;font-weight:600;margin:18px 0 6px">Code shown on the server screen</label>
      <input id="code" name="code" inputmode="numeric" autocomplete="off" maxlength="7" placeholder="000 000"
        style="font:600 22px Consolas,monospace;letter-spacing:4px;width:170px;height:44px;padding:0 10px;border:1px solid #C9C9C5;border-radius:4px">
      <p class="muted">Read it from the SI Remote Server Setup window on that server. ${CODE_ATTEMPTS - (rec.codeTries || 0)} attempts left.</p>
      <div class="actions">
        <button name="action" value="reject" class="secondary">Reject</button>
        <button name="action" value="approve" class="primary">Approve and create the connection</button>
      </div>
    </form>
    <p class="muted">Signed in as ${esc(who)}</p>`));
}

/**
 * Rejects or approves one pending setup request. Shared by the approval web page and the paired-device API.
 * Returns { outcome, rec, left? } where outcome is expired | notpending | badaction | rejected | blocked | badcode | failed | approved.
 */
async function decideRequest(env, id, who, action, codeInput, account = null) {
  const rec = await getRec(env, id);
  if (!rec) return { outcome: "expired" };
  if (rec.status !== "pending") return { outcome: "notpending", rec };
  if (account) rec.account = account;   // 2.5: client, start date and billing cycle chosen at approval; written to the servers row when the server completes

  if (action === "reject") {
    rec.status = "rejected"; rec.approvedBy = who; rec.approvedAt = Date.now();
    await putRec(env, rec, 3600);
    await audit(env, who, null, "Setup rejected", `${rec.id} ${rec.label} (${rec.computer}, ${rec.ip})`);
    return { outcome: "rejected", rec };
  }
  if (action !== "approve") return { outcome: "badaction", rec };

  const code = String(codeInput || "").replace(/\D/g, "");
  if ((await sha256(`${id}:${code}`)) !== rec.codeHash) {
    rec.codeTries = (rec.codeTries || 0) + 1;
    if (rec.codeTries >= CODE_ATTEMPTS) {
      rec.status = "rejected"; rec.approvedBy = `${who} (wrong code ${CODE_ATTEMPTS}×)`; rec.approvedAt = Date.now();
      await putRec(env, rec, 3600);
      await audit(env, who, null, "Setup blocked", `${rec.id}: wrong code ${CODE_ATTEMPTS} times`);
      return { outcome: "blocked", rec };
    }
    const left = Math.max(60, Math.floor((rec.created + PENDING_TTL * 1000 - Date.now()) / 1000));
    await putRec(env, rec, left);
    return { outcome: "badcode", rec, left: CODE_ATTEMPTS - rec.codeTries };
  }

  rec.status = "provisioning"; rec.approvedBy = who; rec.approvedAt = Date.now();
  await putRec(env, rec, APPROVED_TTL);
  try {
    const p = await provision(env, rec);
    const agentSecret = randHex(32);
    Object.assign(rec, p, { status: "approved", agentSecret, agentHash: await sha256(agentSecret) });
    await putRec(env, rec, APPROVED_TTL);
    return { outcome: "approved", rec, p };
  } catch (e) {
    console.error("provision failed", e && e.stack ? e.stack : e);
    rec.status = "failed"; rec.error = String(e.message || e).slice(0, 400);
    await putRec(env, rec, 3600);
    return { outcome: "failed", rec };
  }
}

/** 4.7: the service's own addresses: BASE_URL (the main one, siremote.solutioninfotech.in) and the older ones in ALSO_URLS (comma-separated,
 *  e.g. https://provision.shavi.in), which programs installed before the move still use. */
function ownOrigin(env, origin) {
  if (!origin) return false;
  const list = [env.BASE_URL, ...String(env.ALSO_URLS || "").split(",")].map((u) => { try { return new URL(String(u).trim()).origin; } catch { return null; } }).filter(Boolean);
  return list.includes(origin);
}

async function approveAction(request, env, id, who) {
  const origin = request.headers.get("Origin");
  if (origin && origin !== "null" && !ownOrigin(env, origin)) return html(page("Blocked", "<p>Cross-site request blocked.</p>"), 403);
  const form = await request.formData();
  const r = await decideRequest(env, id, who, form.get("action"), form.get("code"));
  switch (r.outcome) {
    case "expired": return html(page("Request expired", `<p>${esc(id)} has expired.</p>`), 404);
    case "notpending": return approvePage(env, id, who);
    case "badaction": return html(page("Unknown action", ""), 400);
    case "rejected": return html(page(`${esc(id)} rejected`, `<p>The server will be told the request was rejected. Nothing was created.</p>${detailsTable(r.rec)}`));
    case "blocked": return html(page(`${esc(id)} blocked`, `<p class="bad">The code was wrong ${CODE_ATTEMPTS} times, so this request was rejected. Run Server Setup again to start over.</p>`), 403);
    case "badcode": return approvePage(env, id, who, "That code does not match the one on the server. Check the Server Setup window and try again.");
    case "failed": return html(page(`${esc(id)} failed`, `<p class="bad">${esc(r.rec.error)}</p>`), 500);
    default: if (r.rec.mode === "direct") return html(page(`${esc(id)} approved`, `
      <p>The server was approved with a direct link. Nothing was created outside SI Remote; the server is installing now and the client key will be emailed when it is online.</p>
      ${detailsTable(r.rec)}<p><a href="/console">Open the console</a> to assign admins to this server.</p>`));
    else return html(page(`${esc(id)} approved`, `
      <p>Connection <b>${esc(r.p.tunnelName)}</b> and address <b>${esc(r.p.hostname)}</b> were created. The server is installing now; the client key will be emailed when it is online.</p>
      ${detailsTable(r.rec)}<p><a href="/console">Open the console</a> to assign admins to this server.</p>`));
  }
}

async function provision(env, rec) {
  if (rec.mode === "direct") return provisionDirect(env, rec);
  const zone = env.ZONE_NAME;
  const acct = `/accounts/${env.ACCOUNT_ID}`;
  let sub = null;
  if (rec.name) {
    if (!(await nameFree(env, rec.name))) throw new Error(`${rec.name}.${zone} was taken after the request was sent. Run setup again with another name.`);
    sub = rec.name;
  } else {
    for (let i = 0; i < 6 && !sub; i++) {
      const cand = rand(SUB_FIRST, 1) + rand(SUB_REST, 4);
      if (await nameFree(env, cand)) sub = cand;
    }
  }
  if (!sub) throw new Error("Could not find a free subdomain");
  const hostname = `${sub}.${zone}`;
  const monitorHostname = rec.monitorPort ? `${sub}${MON_SUFFIX}.${zone}` : null;
  const tunnelName = `srv-${sub}`;
  const undo = [];

  try {
    // RDP address: PCs get access one by one when they enrol (their own service tokens); super-admins can sign in.
    const rdpApp = await cf(env, `${acct}/access/apps`, "POST", {
      name: `SI Remote RDP – ${rec.label}`.slice(0, 100), domain: hostname, type: "self_hosted",
      session_duration: "24h", app_launcher_visible: false,
    });
    const rdpAppId = rdpApp.result.id;
    undo.push(() => cf(env, `${acct}/access/apps/${rdpAppId}`, "DELETE"));
    await cf(env, `${acct}/access/apps/${rdpAppId}/policies`, "POST", {
      name: "Super-admins", decision: "allow", precedence: 10, include: SUPER_ADMINS.map((email) => ({ email: { email } })),
    });

    // Dashboard: Access proves who the person is; the server itself checks they are an admin of it.
    let monitorAppId = null, monitorAud = null;
    if (monitorHostname) {
      const monApp = await cf(env, `${acct}/access/apps`, "POST", {
        name: `SI Remote Monitor – ${rec.label}`.slice(0, 100), domain: monitorHostname, type: "self_hosted",
        session_duration: env.MONITOR_SESSION || "720h", app_launcher_visible: true,
      });
      monitorAppId = monApp.result.id;
      monitorAud = monApp.result.aud;
      undo.push(() => cf(env, `${acct}/access/apps/${monitorAppId}`, "DELETE"));
      await cf(env, `${acct}/access/apps/${monitorAppId}/policies`, "POST", {
        name: "Signed-in people (server checks admins)", decision: "allow", precedence: 1, include: [{ everyone: {} }],
      });
    }

    const t = await cf(env, `${acct}/cfd_tunnel`, "POST", { name: tunnelName, config_src: "cloudflare" });
    const tunnelId = t.result.id;
    undo.push(() => cf(env, `${acct}/cfd_tunnel/${tunnelId}`, "DELETE"));
    const ingress = [{ hostname, service: `rdp://localhost:${rec.port}` }];
    if (monitorHostname) ingress.push({
      hostname: monitorHostname, service: `http://127.0.0.1:${rec.monitorPort}`,
      originRequest: { httpHostHeader: `127.0.0.1:${rec.monitorPort}` },
    });
    ingress.push({ service: "http_status:404" });
    await cf(env, `${acct}/cfd_tunnel/${tunnelId}/configurations`, "PUT", { config: { ingress } });

    for (const h of [hostname, monitorHostname].filter(Boolean)) {
      const d = await cf(env, `/zones/${env.ZONE_ID}/dns_records`, "POST", {
        type: "CNAME", name: h, content: `${tunnelId}.cfargotunnel.com`, proxied: true,
        comment: `SI Remote ${rec.id} ${rec.label}`.slice(0, 100),
      });
      undo.push(() => cf(env, `/zones/${env.ZONE_ID}/dns_records/${d.result.id}`, "DELETE"));
    }

    const tok = await cf(env, `${acct}/cfd_tunnel/${tunnelId}/token`);
    return { subdomain: sub, hostname, tunnelName, tunnelId, tunnelToken: tok.result, monitorHostname, monitorAud, rdpAppId, monitorAppId };
  } catch (e) {
    for (const step of undo.reverse()) { try { await step(); } catch (u) { console.error("rollback step failed", u); } }
    throw e;
  }
}

function nameProblem(name) {
  if (!NAME_RE.test(name)) return "Use 3–30 lowercase letters, digits or hyphens, starting with a letter.";
  if (name.includes("--")) return "Do not use two hyphens in a row.";
  if (name.endsWith(MON_SUFFIX)) return `Names ending in "${MON_SUFFIX}" are reserved for monitoring.`;
  if (RESERVED.has(name)) return "That name is reserved.";
  return null;
}

async function nameFree(env, name, checkAddresses = true) {
  if (await one(env, "SELECT 1 AS x FROM servers WHERE sub = ?", name)) return false;
  if (!checkAddresses) return true;   // 2.0: a direct server creates no address, so nothing at the provider is looked at
  for (const h of [`${name}.${env.ZONE_NAME}`, `${name}${MON_SUFFIX}.${env.ZONE_NAME}`]) {
    const r = await cf(env, `/zones/${env.ZONE_ID}/dns_records?name=${encodeURIComponent(h)}`);
    if (r.result.length) return false;
  }
  return true;
}

// ───────────────────────── Usage monitor on each server ─────────────────────────

async function agentServer(request, env) {
  const sub = request.headers.get("X-Agent-Server") || "";
  const key = request.headers.get("X-Agent-Key") || "";
  if (!sub || !key) return null;
  const s = await one(env, "SELECT * FROM servers WHERE sub = ?", sub);
  if (!(s && s.agent_hash && (await sha256(key)) === s.agent_hash)) return null;
  // 2.0: a direct server is found by the address its own calls come from (kept up to date; a name set by an administrator wins)
  const ip = clientIp(request);
  if (s.link_mode === "direct" && ip !== "unknown" && ip !== s.ip) {
    await run(env, "UPDATE servers SET ip = ? WHERE sub = ?", ip, sub);
    s.ip = ip;
  }
  return s;
}

/**
 * Every few minutes (sooner when it has something to say): the server reports its health and receives the list of people
 * allowed on its dashboard. 1.6 reports may also carry alerts, which are e-mailed to the people who look after the server.
 */
async function heartbeat(request, env) {
  const s = await agentServer(request, env);
  if (!s) return json({ error: "unknown_server" }, 403);
  let body = {};
  let text = "";
  try {
    text = await request.text();
    if (text.length <= HEARTBEAT_MAX) body = JSON.parse(text);
  } catch { /* keep empty */ }
  if (!body || typeof body !== "object" || Array.isArray(body)) body = {};
  // 16 KB as before; only a report that carries the published apps (2.6 RAPP: icons) may be larger, up to HEARTBEAT_MAX
  if (text.length > 16_384 && (text.length > HEARTBEAT_MAX || !Array.isArray(body.apps))) return json({ error: "too_large" }, 413);
  const alerts = Array.isArray(body.alerts) ? body.alerts.slice(0, 5) : [];
  delete body.alerts;
  const meshRep = body.mesh; delete body.mesh;   // 4.7: { node, group } of the server's MeshCentral agent
  body.alertTo = alertTargets(body.alertTo);   // 4.6: the addresses chosen on the server's Security tab (empty = the admins); kept in stats for the key-expiry mail
  delete body.blocked;   // 4.9: blocks are per server; the list a monitor still sends is ignored
  const foreignLocal = body.foreignLocal; delete body.foreignLocal;
  const attRep = body.attackers; delete body.attackers;   // 4.13: { epoch, rev, add, unshare, conflict } from a 4.13 server   // 4.10: once per server: its own allowed addresses outside India, for the common list
  const apps = Array.isArray(body.apps) ? body.apps.slice(0, APPS_MAX) : null;   // 2.6 RAPP: null = unchanged (or an older monitor); an array replaces the list
  const appsRev = Number.isInteger(body.appsRev) && body.appsRev >= 0 ? body.appsRev : null;
  delete body.apps; delete body.appsRev;
  if (body.share !== undefined) body.share = shareOf(body.share);
  if (body.upd !== undefined) body.upd = normUpd(body.upd);   // 2.7: the monitor's update state ({state, version} or null), kept in stats for Program versions   // 2.6 (FILES+PRINT): the server's sharing defaults, kept in stats in a known shape
  const stats = JSON.stringify(body);
  if (stats.length > 4000) return json({ error: "too_large" }, 413);
  const version = clean(body.version, 20) || s.version;
  await noteServerVersion(env, s, version);   // 2.4: an Activity row "Updated to X" when the server reports a new version
  await run(env, "UPDATE servers SET last_seen = ?, stats = ?, version = ? WHERE sub = ?", Date.now(), stats, version, s.sub);
  await sweep(env).catch((e) => console.error("sweep", e));
  s.alertTo = body.alertTo;
  s.version = version;   // 4.10: the daily e-mail names the version the server runs now
  await mailAlerts(env, s, alerts).catch((e) => console.error("alert mail", e));
  await keyExpiryCheck(env, s).catch((e) => console.error("key expiry", e));
  await billingCheck(env).catch((e) => console.error("billing check", e));   // 2.5: at most once a day for the whole account
  // 4.9: security is per server — an empty list makes every monitor (old ones too) lift the blocks it took over from other servers
  const out = { superAdmins: SUPER_ADMINS, admins: await serverAdmins(env, s.sub), label: s.label, shared: [] };
  // 4.10: the account's common list of addresses allowed abroad (the servers' own addresses included); a failure sends nothing, so the server keeps its list
  try {
    const pip = clientIp(request);
    if (publicV4(pip) && pip !== s.agent_ip) { await run(env, "UPDATE servers SET agent_ip = ? WHERE sub = ?", pip, s.sub); s.agent_ip = pip; }
    await foreignMigrate(env, s, foreignLocal);
    out.foreignAllow = await foreignAllowFor(env);
  } catch (e) { console.error("foreign allow", e && e.message ? e.message : e); }
  // 4.13: the account-wide list of attackers, as a delta (old servers send no "attackers" and keep getting shared: [])
  if (attRep && typeof attRep === "object" && !Array.isArray(attRep)) {
    try { out.attackers = await attackersSync(env, s, attRep); } catch (e) { console.error("attackers", e && e.message ? e.message : e); }
  }
  out.appsRev = await storeServerApps(env, s, apps, appsRev).catch((e) => { console.error("server apps", e); return 0; });   // 2.6 RAPP: the revision held here (the monitor sends the list again when it differs)
  await addServerUpdate(env, out, version);   // 2.4: update:{ server:{ version, size, sha256 }, window } when a newer server release is current
  await serverInstallNow(env, s, out);
  await meshApplyPing(env, "server", s, "", meshRep, out).catch((e) => console.error("mesh heartbeat", e && e.message ? e.message : e));   // 4.7   // 2.7: "Update now" → update.installNow:true, once
  return json(out);
}

/**
 * 2.6 (FILES+PRINT): the sharing defaults of a server as its monitor reports them at the heartbeat ({ transfer, print, clipboard }) and as every PC of
 * that server receives them in its check-in answer (share). Anything odd becomes the open defaults: files on, printing on, copy and paste "on".
 * clipboard: "on" (everything, files too), "text" (text and pictures, no files), "off". A person's own choices are enforced on the server, not here.
 */
const SHARE_CLIPBOARD = ["on", "text", "off"];
function shareOf(raw) {
  const o = raw && typeof raw === "object" && !Array.isArray(raw) ? raw : {};
  return { transfer: o.transfer !== false, print: o.print !== false, clipboard: SHARE_CLIPBOARD.includes(o.clipboard) ? o.clipboard : "on" };
}
/** The sharing defaults a server row holds (from its last heartbeat), or the open defaults for a server that never reported them (older than 2.6). */
function serverShare(srv) {
  if (!srv || !srv.stats) return shareOf(null);
  try { return shareOf(JSON.parse(srv.stats).share); } catch { return shareOf(null); }
}
const HEARTBEAT_MAX = 400_000;   // 2.6: the report may carry the published apps with their icons (up to 30 × 8 KB); the stats part stays under 4000 characters
const APPS_MAX = 30;
const APP_ID_RE = /^[a-z0-9]{8}$/;
const APP_ICON_MAX = 8 * 1024;
/** True for a base64 PNG of at most 8 KB (the icon a monitor extracted). */
function validAppIcon(icon) {
  if (typeof icon !== "string" || !icon || icon.length > Math.ceil(APP_ICON_MAX / 3) * 4 + 4 || !/^[A-Za-z0-9+/]+={0,2}$/.test(icon)) return false;
  return icon.startsWith("iVBORw0KGgo");   // the PNG signature, base64
}
/**
 * 2.6 RAPP: the heartbeat's published apps. `apps` is the monitor's full list ([{ id, name, exe, args, icon, rev }]) or null when it sent none
 * (nothing changes then); `appsRev` is the monitor's revision of that list (the highest row rev when it did not say). The rows replace the
 * server's earlier ones, servers.apps_rev takes the revision, and the PCs are asked to check in quickly when it changed. Returns the revision held here.
 */
async function storeServerApps(env, s, apps, appsRev) {
  if (apps !== null) {
    const rows = [];
    const seen = new Set();
    for (const a of apps) {
      if (!a || typeof a !== "object") continue;
      const id = clean(a.id, 8).toLowerCase();
      if (!APP_ID_RE.test(id) || seen.has(id)) continue;
      const exe = plainText(a.exe, 260);
      if (!exe || !/^[A-Za-z]:\\/.test(exe) || !/\.exe$/i.test(exe)) continue;
      seen.add(id);
      const rev = Number.isInteger(a.rev) && a.rev >= 0 ? a.rev : 0;
      rows.push({ id, name: plainText(a.name, 60) || exe.split("\\").pop().replace(/\.exe$/i, ""), exe, args: plainText(a.args, 200), icon: validAppIcon(a.icon) ? a.icon : null, rev });
    }
    const rev = appsRev !== null ? appsRev : rows.length ? Math.max(...rows.map((r) => r.rev)) : 0;
    const stmts = [env.DB.prepare("DELETE FROM server_apps WHERE sub = ?").bind(s.sub)];
    for (const r of rows) stmts.push(env.DB.prepare("INSERT INTO server_apps (sub, id, name, exe, args, icon, rev) VALUES (?, ?, ?, ?, ?, ?, ?)").bind(s.sub, r.id, r.name, r.exe, r.args, r.icon, r.rev));
    stmts.push(env.DB.prepare("UPDATE servers SET apps_rev = ? WHERE sub = ?").bind(rev, s.sub));
    await env.DB.batch(stmts);
    if ((Number(s.apps_rev) || 0) !== rev) await heat(env, s.sub, Date.now(), true);   // the PCs learn of the change at their next (quick) check-in
    return rev;
  }
  return Number(s.apps_rev) || 0;
}
/** A server's published apps as the PCs and the console receive them: [{ id, name, exe, args, icon, rev }] in the order they were added (rev). */
async function serverAppsList(env, sub) {
  const rows = await all(env, "SELECT id, name, exe, args, icon, rev FROM server_apps WHERE sub = ? ORDER BY rev, id", sub);
  return rows.map((r) => ({ id: r.id, name: r.name, exe: r.exe, args: r.args || "", icon: r.icon || null, rev: Number(r.rev) || 0 }));
}
// ───────── 4.10: one account-wide list of addresses allowed abroad ─────────
// A super-admin edits it in Console → Allowed abroad. Every server receives it (with every server's own public address added) in its heartbeat answer as
// foreignAllow:["1.2.3.4","5.6.0.0/16",…]; it is the only thing that lets an address outside India sign in or reach Remote Desktop and the direct link.
const FOREIGN_MAX = 500;
const FOREIGN_KEY = "foreign_allow";

/** True for a plain IPv4 address on the internet (the same idea as the server's Firewall.IsPublic): not private, loopback, link-local, CGNAT, multicast or reserved. */
function publicV4(addr) {
  if (typeof addr !== "string" || !IPV4_RE.test(addr)) return false;
  const [a, b] = addr.split(".").map(Number);
  if (a === 0 || a === 10 || a === 127 || a >= 224) return false;
  if (a === 100 && b >= 64 && b <= 127) return false;
  if (a === 169 && b === 254) return false;
  if (a === 172 && b >= 16 && b <= 31) return false;
  if (a === 192 && b === 168) return false;
  if (a === 192 && b === 0 && addr.split(".")[2] === "0") return false;
  if (a === 198 && (b === 18 || b === 19)) return false;
  return true;
}

/** "1.2.3.4" or "1.2.3.0/24" (8–32 bits) on the internet → its canonical text (the first address of the range, "/bits" unless 32); "" otherwise. */
function foreignEntry(v) {
  const m = /^(\d{1,3}(?:\.\d{1,3}){3})(?:\/(\d{1,2}))?$/.exec(String(v ?? "").trim());
  if (!m || !IPV4_RE.test(m[1])) return "";
  const bits = m[2] === undefined ? 32 : Number(m[2]);
  if (!Number.isInteger(bits) || bits < 8 || bits > 32) return "";
  const n = m[1].split(".").reduce((acc, x) => (acc * 256) + Number(x), 0);
  const size = 2 ** (32 - bits);
  const start = Math.floor(n / size) * size;
  const text = [24, 16, 8, 0].map((sh) => Math.floor(start / 2 ** sh) % 256).join(".");
  if (!publicV4(text)) return "";
  return bits === 32 ? text : `${text}/${bits}`;
}

/** The list as stored: [{ addr, note, by, at }]. */
async function foreignList(env) {
  try {
    const v = JSON.parse(await settingGet(env, FOREIGN_KEY, "[]"));
    return Array.isArray(v) ? v.filter((x) => x && typeof x === "object" && foreignEntry(x.addr) === x.addr) : [];
  } catch { return []; }
}
async function foreignSave(env, list) { await settingSet(env, FOREIGN_KEY, JSON.stringify(list.slice(0, FOREIGN_MAX))); }

/** Every server's own public addresses: [{ sub, label, ip }] (the direct address and the address its monitor reports from). */
async function serverAddresses(env) {
  const rows = await all(env, "SELECT sub, label, ip, agent_ip FROM servers ORDER BY label");
  const out = [];
  for (const r of rows) for (const ip of new Set([r.ip, r.agent_ip])) if (publicV4(ip)) out.push({ sub: r.sub, label: r.label || r.sub, ip });
  return out;
}

/** What every server receives: the list and the servers' own addresses, each once. */
async function foreignAllowFor(env) {
  const set = new Set((await foreignList(env)).map((x) => x.addr));
  for (const s of await serverAddresses(env)) set.add(s.ip);
  return [...set].slice(0, 1000);
}

/** 4.10, once per server: the addresses outside India on its own allowed lists join the common list, so nothing that worked before 4.10 is lost. */
async function foreignMigrate(env, s, raw) {
  if (!Array.isArray(raw) || !raw.length) return;
  const list = await foreignList(env);
  const have = new Set(list.map((x) => x.addr));
  const added = [];
  for (const v of raw.slice(0, 50)) {
    const addr = foreignEntry(v);
    if (!addr || have.has(addr) || list.length >= FOREIGN_MAX) continue;
    have.add(addr);
    list.push({ addr, note: `From the allowed list of ${s.label || s.sub} (4.10 update)`, by: "server", at: Date.now() });
    added.push(addr);
  }
  if (!added.length) return;
  await foreignSave(env, list);
  await audit(env, "server", s.sub, "Allowed abroad (moved from the server's own list)", added.join(", "));
}

/** Console routes (super-admins): GET /foreign-allow, POST /foreign-allow { addr, note }, POST /foreign-allow/remove { addr }. Null when not one of these. */
// ───────── 4.10 (owner, 12 Dec 2026): 5 failed sign-ins from one address inside an office network are e-mailed at once ─────────
// It can be malware or ransomware on a PC there. Who gets it: the server's usual alert people AND this account-wide list (super-admins
// edit it on Console → Allowed abroad). The one place the default address is written:
const LAN_ALERT_KEY = "lan_alert_to", LAN_ALERT_DEFAULT = ["admin@solutioninfotech.in", "support@solutioninfotech.in"];
async function lanAlertTo(env) {
  try { const v = JSON.parse(await settingGet(env, LAN_ALERT_KEY, "null")); if (Array.isArray(v)) return alertTargets(v); } catch { /* the default */ }
  return LAN_ALERT_DEFAULT.slice();
}
async function lanAlertRoutes(env, who, path, method, body, ctx) {
  if (path !== "/lan-alert-to") return null;
  if (!isSuper(who) || ctx.only || ctx.onlyList) return json({ error: "Only super-admins can change who gets these e-mails." }, 403);
  if (method === "GET") return json({ list: await lanAlertTo(env), max: 5 });
  if (method !== "POST") return json({ error: "Not found." }, 404);
  const raw = Array.isArray(body.list) ? body.list : String(body.list || "").split(/[\s,;]+/);
  const list = alertTargets(raw.filter(Boolean));
  if (raw.filter(Boolean).length !== list.length) return json({ error: "Enter up to 5 valid e-mail addresses." }, 400);
  await settingSet(env, LAN_ALERT_KEY, JSON.stringify(list));
  await audit(env, who, null, "Office-network sign-in alerts: recipients", list.join(", ") || "(only each server's alert people)");
  return json({ ok: true, list });
}

/* ───────── 4.13: attackers blocked on all servers ─────────
   Owner, 13 Dec 2026: "if an IP is attacking and is blocked for one server, it must be blocked for all servers" (scope "attackers only").
   Each 4.13 server reports its new blocks with a kind (foreign, names, flood, direct, manual, wrong). Scope "attackers" shares every kind but "wrong"
   (a real user's 5 wrong passwords block only that server); "all" shares every block; "off" none. Servers get a delta after their last rev, or the
   whole list (newest 5,000) when their epoch differs (first time, or the scope changed). Servers ≤4.12 keep receiving shared: [] (their caps were small). */
const SHARE_SCOPE_KEY = "block_share_scope", SHARE_EPOCH_KEY = "block_share_epoch", SHARE_SCOPES = ["attackers", "all", "off"];
const ATT_KINDS = ["foreign", "names", "flood", "direct", "manual", "wrong"], ATT_MAX = 5000, ATT_DELTA = 1000, ATT_RATE = 500;
const ATT_KIND_LABEL = { foreign: "Outside India", names: "Fake or disabled user names", flood: "Flood / many user names", direct: "Direct-link flood", manual: "Blocked by hand (all servers)", wrong: "Wrong passwords" };
async function shareScope(env) { const v = await settingGet(env, SHARE_SCOPE_KEY, "attackers"); return SHARE_SCOPES.includes(v) ? v : "attackers"; }
async function shareEpoch(env) { return String(await settingGet(env, SHARE_EPOCH_KEY, "1")); }
function attActive(scope) {
  return `unblocked = 0 AND (flagged IS NULL OR force = 1)` + (scope === "all" ? "" : ` AND kind <> 'wrong'`);
}
function v4num(a) { const p = String(a).split(".").map(Number); return ((p[0] << 24) >>> 0) + (p[1] << 16) + (p[2] << 8) + p[3]; }
function inEntries(ip, entries) {
  const n = v4num(ip);
  for (const e of entries) {
    const [base, bits] = String(e).split("/"); const b = bits ? Number(bits) : 32;
    if (!IPV4_RE.test(base) || !(b >= 0 && b <= 32)) continue;
    const mask = b === 0 ? 0 : (0xFFFFFFFF << (32 - b)) >>> 0;
    if (((n & mask) >>> 0) === ((v4num(base) & mask) >>> 0)) return true;
  }
  return false;
}
async function attackersSync(env, s, rep) {
  const scope = await shareScope(env), epoch = await shareEpoch(env);
  const now = Date.now(); let seq = 0; const stamp = () => now * 1000 + (seq++);
  const label = plainText(s.label, 60) || "a server";
  const stmts = [];
  const ipList = (v, max) => (Array.isArray(v) ? v : []).slice(0, max).map((x) => String(x || "").trim()).filter(publicV4);
  for (const ip of ipList(rep.unshare, 200))
    stmts.push(env.DB.prepare("UPDATE attack_blocks SET unblocked = 1, updated = ? WHERE ip = ? AND unblocked = 0").bind(stamp(), ip));
  for (const ip of ipList(rep.conflict, 200))
    stmts.push(env.DB.prepare("UPDATE attack_blocks SET flagged = ?, updated = ? WHERE ip = ? AND force = 0 AND flagged IS NULL").bind("signed in successfully on " + label, stamp(), ip));
  const adds = Array.isArray(rep.add) ? rep.add.slice(0, 100) : [];
  if (adds.length && scope !== "off") {
    const r = await env.DB.prepare("SELECT COUNT(*) AS n FROM attack_blocks WHERE first_sub = ? AND at > ?").bind(s.sub, now - 3600_000).first();
    let room = ATT_RATE - (Number(r && r.n) || 0);
    const allowed = await foreignAllowFor(env);
    for (const x of adds) {
      if (room <= 0) break;
      const ip = String((x && x.addr) || "").trim();
      const kind = ATT_KINDS.includes(x && x.kind) ? x.kind : "";
      if (!publicV4(ip) || !kind || inEntries(ip, allowed)) continue;
      const u = stamp();
      stmts.push(env.DB.prepare(`INSERT INTO attack_blocks (ip, kind, reason, first_sub, first_label, at, updated) VALUES (?, ?, ?, ?, ?, ?, ?)
        ON CONFLICT(ip) DO UPDATE SET servers = attack_blocks.servers + 1,
          updated = CASE WHEN attack_blocks.unblocked = 1 OR (attack_blocks.kind = 'wrong' AND excluded.kind <> 'wrong') THEN excluded.updated ELSE attack_blocks.updated END,
          kind = CASE WHEN attack_blocks.kind = 'wrong' THEN excluded.kind ELSE attack_blocks.kind END,
          at = CASE WHEN attack_blocks.unblocked = 1 THEN excluded.at ELSE attack_blocks.at END,
          unblocked = 0`).bind(ip, kind, plainText(x.reason, 120), s.sub, label, now, u));
      room--;
    }
  }
  if (stmts.length) await env.DB.batch(stmts);
  const cols = "ip, kind, reason, first_label, at, force, updated, unblocked, flagged";
  const item = (r) => ({ addr: r.ip, kind: r.kind, reason: String(r.reason || "").slice(0, 100), from: r.first_label, at: r.at, force: r.force === 1 || undefined });
  const rev = Number(rep.rev) || 0;
  if (scope === "off") return { epoch, rev: stamp(), full: true, add: [], remove: [] };
  if (rep.epoch !== epoch || rev <= 0) {
    const top = await env.DB.prepare("SELECT MAX(updated) AS m FROM attack_blocks").first();
    const rows = (await env.DB.prepare(`SELECT ${cols} FROM attack_blocks WHERE ${attActive(scope)} ORDER BY at DESC LIMIT ${ATT_MAX}`).all()).results || [];
    return { epoch, rev: Number(top && top.m) || 1, full: true, add: rows.map(item), remove: [] };
  }
  const rows = (await env.DB.prepare(`SELECT ${cols}, (${attActive(scope)}) AS live FROM attack_blocks WHERE updated > ? ORDER BY updated LIMIT ${ATT_DELTA}`).bind(rev).all()).results || [];
  return { epoch, rev: rows.length ? rows[rows.length - 1].updated : rev, full: false, more: rows.length >= ATT_DELTA,
    add: rows.filter((r) => r.live === 1).map(item), remove: rows.filter((r) => r.live !== 1).map((r) => r.ip) };
}

/** GET /api/country/xx (4.14): the ipdeny.com list of a country, cached a day at the edge (public data), for servers that cannot reach ipdeny.com themselves. */
async function countryList(cc) {
  const r = await fetch("https://www.ipdeny.com/ipblocks/data/aggregated/" + cc + "-aggregated.zone", { cf: { cacheTtl: 86400, cacheEverything: true } }).catch(() => null);
  if (!r || !r.ok) return new Response("not available", { status: 502 });
  const text = await r.text();
  if (text.length > 2_000_000 || !/^\d{1,3}(\.\d{1,3}){3}\/\d{1,2}$/m.test(text)) return new Response("not available", { status: 502 });
  return new Response(text, { headers: { "content-type": "text/plain; charset=utf-8", "cache-control": "public, max-age=86400" } });
}

/** POST /api/agent/attackers (4.13): a server sends its new attacker blocks at once and gets the delta of the account-wide list (seconds, not the 5-minute report). */
async function agentAttackers(request, env) {
  const s = await agentServer(request, env);
  if (!s) return json({ error: "unknown_server" }, 403);
  let text = "", body = {};
  try { text = await request.text(); if (text.length <= 32_768) body = JSON.parse(text); } catch { /* empty */ }
  if (text.length > 32_768) return json({ error: "too_large" }, 413);
  if (!body || typeof body !== "object" || Array.isArray(body)) body = {};
  return json({ attackers: await attackersSync(env, s, body) });
}
/** 4.13: for the fast poll: the newest change of the list and the epoch, so a server fetches the delta within seconds. */
async function attackersMark(env) {
  const r = await env.DB.prepare("SELECT MAX(updated) AS m FROM attack_blocks").first().catch(() => null);
  return { attRev: Number(r && r.m) || 0, attEpoch: await shareEpoch(env) };
}

/** Console → Allowed abroad → "Blocked on all servers": the list (search), the scope, unblock everywhere, block a flagged address anyway. Super-admins. */
async function attackRoutes(env, who, path, method, body, ctx) {
  if (path !== "/attack-blocks") return null;
  if (!isSuper(who) || ctx.only || ctx.onlyList) return json({ error: "Only super-admins can see or change the addresses blocked on all servers." }, 403);
  if (method === "GET") {
    const scope = await shareScope(env);
    const q = String((ctx.url && ctx.url.searchParams.get("q")) || "").trim().slice(0, 60);
    const like = "%" + q.replace(/[%_\\]/g, (c) => "\\" + c) + "%";
    const where = q ? `WHERE ip LIKE ? ESCAPE '\\' OR first_label LIKE ? ESCAPE '\\' OR reason LIKE ? ESCAPE '\\'` : "";
    const st = env.DB.prepare(`SELECT ip, kind, reason, first_label, at, unblocked, flagged, force, servers FROM attack_blocks ${where} ORDER BY (flagged IS NOT NULL AND force = 0 AND unblocked = 0) DESC, at DESC LIMIT 500`);
    const list = ((q ? await st.bind(like, like, like).all() : await st.all()).results) || [];
    const counts = await env.DB.prepare(`SELECT SUM(CASE WHEN ${attActive(scope)} THEN 1 ELSE 0 END) AS live, SUM(CASE WHEN flagged IS NOT NULL AND force = 0 AND unblocked = 0 THEN 1 ELSE 0 END) AS flagged, COUNT(*) AS n FROM attack_blocks`).first();
    return json({ scope, scopes: SHARE_SCOPES, kinds: ATT_KIND_LABEL, list, live: Number(counts && counts.live) || 0, flagged: Number(counts && counts.flagged) || 0, total: Number(counts && counts.n) || 0, max: ATT_MAX });
  }
  if (method !== "POST") return json({ error: "Not found." }, 404);
  const u = Date.now() * 1000;
  if (body.action === "scope") {
    if (!SHARE_SCOPES.includes(body.scope)) return json({ error: "Choose attackers, all or off." }, 400);
    await settingSet(env, SHARE_SCOPE_KEY, body.scope);
    await settingSet(env, SHARE_EPOCH_KEY, String(Date.now()));   // every server takes the whole list again at its next report
    await audit(env, who, null, "Blocked on all servers: scope", body.scope);
    return json({ ok: true, scope: body.scope });
  }
  const ip = String(body.ip || "").trim();
  if (!publicV4(ip)) return json({ error: "That is not an address on the internet." }, 400);
  if (body.action === "unblock") {
    const r = await env.DB.prepare("UPDATE attack_blocks SET unblocked = 1, updated = ? WHERE ip = ? AND unblocked = 0").bind(u, ip).run();
    if (!r.meta || !r.meta.changes) return json({ error: "That address is not blocked on all servers." }, 404);
    await audit(env, who, null, "Blocked on all servers: unblocked", ip);
    return json({ ok: true });
  }
  if (body.action === "force") {
    const r = await env.DB.prepare("UPDATE attack_blocks SET force = 1, updated = ? WHERE ip = ? AND flagged IS NOT NULL").bind(u, ip).run();
    if (!r.meta || !r.meta.changes) return json({ error: "That address is not flagged." }, 404);
    await audit(env, who, null, "Blocked on all servers: blocked anyway (was flagged)", ip);
    return json({ ok: true });
  }
  return json({ error: "Not found." }, 404);
}

async function foreignRoutes(env, who, path, method, body, ctx) {
  const ar = await attackRoutes(env, who, path, method, body, ctx);
  if (ar) return ar;
  const la = await lanAlertRoutes(env, who, path, method, body, ctx);
  if (la) return la;
  if (path !== "/foreign-allow" && path !== "/foreign-allow/remove") return null;
  if (!isSuper(who) || ctx.only || ctx.onlyList) return json({ error: "Only super-admins can change the addresses allowed abroad." }, 403);
  if (path === "/foreign-allow" && method === "GET")
    return json({ list: await foreignList(env), servers: await serverAddresses(env), max: FOREIGN_MAX });
  if (method !== "POST") return json({ error: "Not found." }, 404);
  const addr = foreignEntry(body.addr);
  if (!addr) return json({ error: "Enter an address on the internet such as 88.214.25.124, or a range such as 88.214.25.0/24 (8 to 32 bits). Addresses inside a network are always allowed." }, 400);
  const list = await foreignList(env);
  if (path === "/foreign-allow/remove") {
    const next = list.filter((x) => x.addr !== addr);
    if (next.length === list.length) return json({ error: "That address is not on the list." }, 404);
    await foreignSave(env, next);
    await audit(env, who, null, "Allowed abroad: removed", addr);
    return json({ ok: true, list: next });
  }
  if (list.some((x) => x.addr === addr)) return json({ error: "That address is on the list already." }, 409);
  if (list.length >= FOREIGN_MAX) return json({ error: `Up to ${FOREIGN_MAX} addresses can be allowed. Remove some first.` }, 409);
  list.push({ addr, note: plainText(body.note, 80), by: who, at: Date.now() });
  await foreignSave(env, list);
  await audit(env, who, null, "Allowed abroad: added", addr + (body.note ? ` (${plainText(body.note, 80)})` : ""));
  return json({ ok: true, list });
}

const ALERT_ID_RE = /^[a-f0-9]{12}$/;
const ALERT_KIND_RE = /^[a-z][a-z-]{1,23}$/;
const ALERT_MAIL_PER_HOUR = 12;
const ALERT_KIND_LABEL = { quota: "Folder quota", brute: "Wrong passwords", exposed: "Remote Desktop port open to the internet", billing: "Period", power: "Server power", "signin-digest": "Sign-in attempts blocked (once a day)", "direct-signin": "Signed in without SI Remote", "pc-cannot-connect": "PC could not connect", "new-user": "Windows user made outside SI Remote", "foreign-signin": "Signed in from outside India — blocked", "admin-group": "Administrator added outside SI Remote", flood: "Flood of failed sign-ins", "lan-attempts": "Failed sign-ins from inside the office network", firewall: "Windows Firewall" };   // 4.13: turned on from SI Remote, or switched back by the safety net   // 2.2: shown above the text of an alert of this kind in the e-mail; 2.5: billing = the renewal e-mails

/** 4.6: up to 5 valid, distinct, lower-case addresses from the server's report; anything else is dropped. */
function alertTargets(v) {
  if (!Array.isArray(v)) return [];
  return [...new Set(v.filter((x) => typeof x === "string").map((x) => x.trim().toLowerCase()).filter((x) => x.length <= 254 && EMAIL_RE.test(x)))].slice(0, 5);
}

/** Who gets this server's e-mails: the addresses chosen for it, otherwise the super-admins and the server's admins. */
async function alertPeople(env, s) {
  let to = s.alertTo;
  if (!Array.isArray(to)) { try { to = alertTargets(JSON.parse(s.stats || "{}").alertTo); } catch { to = []; } }
  if (to.length) return to;
  return [...new Set([...SUPER_ADMINS, ...(await serverAdmins(env, s.sub))])].slice(0, 20);
}

/** E-mails alerts the server has not sent before. One mail per person per report, however many alerts it carries. */
async function mailAlerts(env, s, raw) {
  const fresh = [];
  for (const a of raw) {
    if (!a || typeof a !== "object") continue;
    const id = String(a.id || ""), kind = String(a.kind || ""), text = plainText(a.text, 900);   // 4.10: was 300, which cut off the advice in the office-PC and abroad alerts
    if (!ALERT_ID_RE.test(id) || !ALERT_KIND_RE.test(kind) || !text) continue;
    if (await env.REQS.get(`al:${id}`)) continue;
    await env.REQS.put(`al:${id}`, "1", { expirationTtl: 86400 });
    const at = Number.isFinite(a.at) && a.at > 1e12 && a.at < Date.now() + 86400_000 ? a.at : Date.now();
    const lines = Array.isArray(a.lines) ? a.lines.slice(0, 60).map((l) => plainText(l, 240)).filter(Boolean) : [];   // 2.9: the details of the daily e-mail
    fresh.push({ kind, text, at, lines });
  }
  if (!fresh.length) return;
  // 4.8: everything except ransomware waits for the 21:00 report
  const people0 = await alertPeople(env, s);
  for (const a of fresh.filter((x) => !ALERT_NOW.has(x.kind))) await queueAlert(env, people0, s.sub, (s.label || s.sub) + (s.version ? ` · SI Remote Server ${clean(s.version, 20)}` : ""), a.kind, a.text, a.at, a.lines);   // 4.10: the version beside the server's name in the 21:00 report
  fresh.splice(0, fresh.length, ...fresh.filter((x) => ALERT_NOW.has(x.kind)));
  if (!fresh.length) return;
  // A broken or hostile server must not be able to fill people's mailboxes.
  const capKey = `alc:${s.sub}`;
  const sent = parseInt((await env.REQS.get(capKey)) || "0", 10);
  if (sent >= ALERT_MAIL_PER_HOUR) { console.error("alert mail limit reached for", s.sub); return; }
  await env.REQS.put(capKey, String(sent + 1), { expirationTtl: 3600 });

  let people = await alertPeople(env, s);
  if (fresh.some((a) => a.kind === "lan-attempts")) people = [...new Set([...people, ...(await lanAlertTo(env))])];   // 4.10
  const subject = fresh.length === 1 ? `${s.label}: ${fresh[0].text.length > 140 ? fresh[0].text.slice(0, 139) + "…" : fresh[0].text}` : `${s.label}: ${fresh.length} alerts`;
  await sendMail(env, people, subject, alertEmail(s, fresh));
  await audit(env, "server", s.sub, "Alert e-mailed", fresh.map((a) => a.text).join(" · "));
}

// ───────── 4.8: daily reports at 21:00 IST instead of an e-mail per alert ─────────
const ALERT_NOW = new Set(["ransomware", "new-user", "foreign-signin", "admin-group", "flood", "lan-attempts", "firewall"]);   // 4.13: Windows Firewall turned on / switched back: at once   // 4.10: sign-ins from abroad, administrators added outside SI Remote and floods too   // still e-mailed at once (4.9: a Windows user made outside SI Remote too)
const BLOCK_KINDS = new Set(["signin-digest", "brute", "failed-signins", "exposed", "direct-attack"]);   // → "Block list" e-mail; the rest → "Sign-in report"
let alertQueueReady = false;

/** Keeps one alert for the 21:00 report of each recipient. */
async function queueAlert(env, people, sub, label, kind, text, at, lines) {
  if (!alertQueueReady) {
    await run(env, "CREATE TABLE IF NOT EXISTS alert_queue (id INTEGER PRIMARY KEY AUTOINCREMENT, sub TEXT, label TEXT, kind TEXT, text TEXT, at INTEGER, lines TEXT, people TEXT)");
    alertQueueReady = true;
  }
  await run(env, "INSERT INTO alert_queue (sub, label, kind, text, at, lines, people) VALUES (?, ?, ?, ?, ?, ?, ?)",
    sub, label || sub, kind, text, at || Date.now(), JSON.stringify(lines || []), JSON.stringify(people || []));
}

/** Cron: per recipient, one "Sign-in report" and one "Block list" e-mail covering every server; sent alerts are removed. */
async function sendDailyReports(env) {
  await run(env, "CREATE TABLE IF NOT EXISTS alert_queue (id INTEGER PRIMARY KEY AUTOINCREMENT, sub TEXT, label TEXT, kind TEXT, text TEXT, at INTEGER, lines TEXT, people TEXT)");
  const rows = await all(env, "SELECT * FROM alert_queue ORDER BY label, at");
  if (!rows.length) return;
  const byPerson = new Map();
  for (const r of rows) {
    let people = []; try { people = JSON.parse(r.people || "[]"); } catch { /* none */ }
    for (const p of people) { if (!byPerson.has(p)) byPerson.set(p, []); byPerson.get(p).push(r); }
  }
  const day = new Date().toLocaleDateString("en-IN", { timeZone: "Asia/Kolkata", day: "numeric", month: "short", year: "numeric" });
  for (const [person, list] of byPerson) {
    const blocks = list.filter((r) => BLOCK_KINDS.has(r.kind)), signins = list.filter((r) => !BLOCK_KINDS.has(r.kind));
    try {
      if (signins.length) await sendMail(env, [person], `SI Remote sign-in report — ${day}`, reportEmail("Sign-in report — last 24 hours", signins));
      if (blocks.length) await sendMail(env, [person], `SI Remote block list — ${day}`, reportEmail("Block list — last 24 hours", blocks));
    } catch (e) { console.error("daily report to", person, e && e.message); }
  }
  await run(env, "DELETE FROM alert_queue WHERE id <= ?", Math.max(...rows.map((r) => r.id)));
}

function reportEmail(title, list) {
  const when = (ms) => new Date(ms).toLocaleString("en-IN", { timeZone: "Asia/Kolkata", day: "numeric", month: "short", hour: "2-digit", minute: "2-digit" });
  const servers = new Map();
  for (const r of list) { if (!servers.has(r.label)) servers.set(r.label, []); servers.get(r.label).push(r); }
  const lines = (r) => { try { return JSON.parse(r.lines || "[]"); } catch { return []; } };
  return mailShell(`
    <h2 style="margin:0 0 12px;font-size:20px">${esc(title)}</h2>
    ${[...servers].map(([label, rs]) => `<h3 style="margin:16px 0 6px;font-size:16px">${esc(label)}</h3>
    <ul style="padding-left:18px;margin:0">${rs.map((r) => `<li style="margin:6px 0">${ALERT_KIND_LABEL[r.kind] ? `<span style="color:#5B5B57;font-size:11px;text-transform:uppercase;letter-spacing:.06em">${esc(ALERT_KIND_LABEL[r.kind])}</span><br>` : ""}${esc(r.text)} <span style="color:#5B5B57;font-size:12px">· ${esc(when(r.at))}</span>${lines(r).length ? `<ul style="padding-left:16px;margin:4px 0 0;font-size:13px">${lines(r).map((l) => `<li>${esc(l)}</li>`).join("")}</ul>` : ""}</li>`).join("")}</ul>`).join("")}
    <p style="color:#5B5B57;font-size:12px;margin-top:16px">Sent every day at 9 pm. Details: SI Remote → Admin → the server → Security.</p>`);
}

function alertEmail(s, list) {
  const when = (ms) => new Date(ms).toLocaleString("en-IN", { timeZone: "Asia/Kolkata" });
  return mailShell(`
    <h2 style="margin:0 0 12px;font-size:20px">${esc(s.label)}</h2>
    <ul style="padding-left:18px">${list.map((a) => `<li style="margin:8px 0">${ALERT_KIND_LABEL[a.kind] ? `<span style="color:#5B5B57;font-size:11px;text-transform:uppercase;letter-spacing:.06em">${esc(ALERT_KIND_LABEL[a.kind])}</span><br>` : ""}<b>${esc(a.text)}</b><br><span style="color:#5B5B57;font-size:12px">${esc(when(a.at))}</span>${a.lines && a.lines.length ? `<ul style="padding-left:16px;margin:6px 0 0;font-size:13px">${a.lines.map((l) => `<li style="margin:3px 0">${esc(l)}</li>`).join("")}</ul>` : ""}</li>`).join("")}</ul>
    <p>To look into it, open <b>SI Remote → Admin</b> on your PC or phone, choose <b>${esc(s.label)}</b> and open <b>Security</b>.</p>
    <p style="color:#5B5B57;font-size:12px">You can choose which of these e-mails are sent under Security → "E-mail the admins when".</p>`);
}

const KEY_WARN_MS = 14 * 86400_000;

/** At most once a day per server: tells the admins about PC keys that are about to run out (a PC with an expired key cannot connect). */
async function keyExpiryCheck(env, s) {
  if (s.legacy || s.link_mode === "direct") return;
  const gate = `expchk:${s.sub}`;
  if (await env.REQS.get(gate)) return;
  await env.REQS.put(gate, "1", { expirationTtl: 20 * 3600 });
  const devs = await all(env, "SELECT id, pc_name, token_id FROM devices WHERE sub = ? AND status = 'active' AND token_id IS NOT NULL AND token_id != '' ORDER BY pc_name", s.sub);
  if (!devs.length) return;
  const r = await cf(env, `/accounts/${env.ACCOUNT_ID}/access/service_tokens?per_page=1000`);
  const ends = new Map((Array.isArray(r.result) ? r.result : []).map((t) => [t.id, Date.parse(t.expires_at || "")]));
  const soon = [];
  for (const d of devs) {
    const at = ends.get(d.token_id);
    if (!Number.isFinite(at) || at - Date.now() > KEY_WARN_MS) continue;
    if (await env.REQS.get(`exp:${d.token_id}`)) continue;
    soon.push({ d, at });
  }
  if (!soon.length) return;
  for (const x of soon) await env.REQS.put(`exp:${x.d.token_id}`, "1", { expirationTtl: 60 * 86400 });
  const day = (ms) => new Date(ms).toLocaleDateString("en-IN", { timeZone: "Asia/Kolkata", day: "numeric", month: "short", year: "numeric" });
  const people = await alertPeople(env, s);
  await sendMail(env, people, `${s.label}: ${soon.length === 1 ? "a PC's key is" : soon.length + " PC keys are"} about to run out`, mailShell(`
    <h2 style="margin:0 0 12px;font-size:20px">${esc(s.label)}</h2>
    <p>The key of ${soon.length === 1 ? "this PC" : "these PCs"} ${soon.length === 1 ? "runs" : "run"} out soon. A PC whose key has run out cannot connect any more.</p>
    <ul style="padding-left:18px">${soon.map((x) => `<li><b>${esc(x.d.pc_name)}</b> · ${x.at < Date.now() ? "ran out" : "runs out"} on ${esc(day(x.at))}</li>`).join("")}</ul>
    <p>To fix it, remove the PC under <b>SI Remote → Admin → PCs</b> and set it up again with the client key.</p>`));
  await audit(env, "server", s.sub, "PC keys running out", soon.map((x) => x.d.pc_name).join(", "));
}

// ───────────────────────── Billing (2.5): client, service start, renewal dates and the renewal e-mails ─────────────────────────

const BILLING_CYCLES = [1, 2, 3, 4, 6, 9, 12];
const BILLING_TZ = "Asia/Kolkata";
const BILLING_GRACE_DAYS = 15;     // a renewal date that passed this recently is still "the" renewal (shown as overdue); after that the next cycle counts
const BILLING_SOON_DAYS = 7;       // the first e-mail goes this many days before the renewal date
const BILLING_MAX_CLIENT = 60;
const ISO_DATE_RE = /^(\d{4})-(\d{2})-(\d{2})$/;

/** The calendar date (YYYY-MM-DD, Indian time) of a moment in milliseconds. */
function isoDay(ms) {
  return new Date(ms).toLocaleDateString("en-CA", { timeZone: BILLING_TZ, year: "numeric", month: "2-digit", day: "2-digit" });
}
/** Noon in India on that calendar date, in milliseconds (so the date reads the same in any zone that matters). */
function isoToMs(iso) {
  const m = ISO_DATE_RE.exec(iso);
  return Date.UTC(+m[1], +m[2] - 1, +m[3], 6, 30);
}
/** True for a real calendar date written as YYYY-MM-DD (no 31 February). */
function validIsoDate(iso) {
  const m = ISO_DATE_RE.exec(String(iso || ""));
  if (!m) return false;
  const d = new Date(Date.UTC(+m[1], +m[2] - 1, +m[3]));
  return d.getUTCFullYear() === +m[1] && d.getUTCMonth() === +m[2] - 1 && d.getUTCDate() === +m[3];
}
const isoOfUtc = (d) => d.toISOString().slice(0, 10);
const daysBetween = (fromIso, toIso) => Math.round((Date.parse(toIso + "T00:00:00Z") - Date.parse(fromIso + "T00:00:00Z")) / 86400_000);
/** `start` plus `n` months, keeping the day of the month where it exists (31 Jan + 1 month = 28 or 29 Feb, never 3 March). */
function addMonthsIso(startIso, n) {
  const [, y, mo, d] = ISO_DATE_RE.exec(startIso).map(Number);
  const first = new Date(Date.UTC(y, mo - 1 + n, 1));
  const last = new Date(Date.UTC(first.getUTCFullYear(), first.getUTCMonth() + 1, 0)).getUTCDate();
  return isoOfUtc(new Date(Date.UTC(first.getUTCFullYear(), first.getUTCMonth(), Math.min(d, last))));
}
/**
 * The renewal that matters today: start + k·months for the smallest k ≥ 1 whose date is on or after today minus the grace days.
 * Returns { renewsOn (YYYY-MM-DD), daysToRenewal (0 = today, negative = overdue by that many days), cycle: k }.
 */
function renewalOf(startIso, months, todayIso) {
  const n = BILLING_CYCLES.includes(months) ? months : 12;
  const floor = daysBetween(startIso, todayIso) - BILLING_GRACE_DAYS;    // days from the start to the earliest date still counted
  let k = Math.max(1, Math.floor(floor / (31 * n)));                      // a safe lower bound (a cycle is never longer than 31·n days)
  while (daysBetween(startIso, addMonthsIso(startIso, k * n)) < floor) k++;
  const renewsOn = addMonthsIso(startIso, k * n);
  return { renewsOn, daysToRenewal: daysBetween(todayIso, renewsOn), cycle: k };
}
export const billingMath = { renewalOf, addMonthsIso, isoDay, isoToMs, daysBetween };

/** The account fields of a servers row, as the pages receive them. */
function accountOf(s, now = Date.now()) {
  const startMs = Number.isFinite(s.service_start) && s.service_start > 0 ? s.service_start : (s.created_at || now);
  const months = BILLING_CYCLES.includes(s.billing_months) ? s.billing_months : 12;
  const serviceStart = isoDay(startMs);
  const r = renewalOf(serviceStart, months, isoDay(now));
  return { client: s.client || null, serviceStart, billingMonths: months, renewsOn: r.renewsOn, daysToRenewal: r.daysToRenewal };
}

/**
 * Checks the account fields of a request body: { client?, serviceStart? (YYYY-MM-DD), billingMonths? }. Fields that are missing are left
 * alone (value has only the keys that were sent). Returns { value } or { error: sentence }.
 */
function parseAccount(body, opts = {}) {
  const value = {};
  if (body.client !== undefined) {
    if (body.client !== null && typeof body.client !== "string") return { error: `The client name can have up to ${BILLING_MAX_CLIENT} characters.` };
    const t = plainText(body.client, BILLING_MAX_CLIENT + 1);
    if (t.length > BILLING_MAX_CLIENT) return { error: `The client name can have up to ${BILLING_MAX_CLIENT} characters.` };
    value.client = t || null;
  }
  if (body.serviceStart !== undefined && body.serviceStart !== null && body.serviceStart !== "") {
    const iso = String(body.serviceStart).trim();
    if (!validIsoDate(iso)) return { error: "Enter the start date as YYYY-MM-DD." };
    const today = isoDay(Date.now());
    if (iso < "2000-01-01" || daysBetween(today, iso) > 366) return { error: "The start date must be a real date, not more than a year ahead." };
    value.serviceStart = iso;
  }
  if (body.billingMonths !== undefined && body.billingMonths !== null && body.billingMonths !== "") {
    const n = typeof body.billingMonths === "number" ? body.billingMonths : Number(String(body.billingMonths).trim());
    if (!BILLING_CYCLES.includes(n)) return { error: "Choose a billing cycle of 1, 2, 3, 4, 6, 9 or 12 months." };
    value.billingMonths = n;
  }
  if (opts.requireSomething !== false && !Object.keys(value).length) return { error: "Nothing to change." };
  return { value };
}

// ───────────────────────── 2.6 (ADMIN): client groups ─────────────────────────

/** The servers this person may see, as the /servers route lists them (before the per-row extras). */
async function visibleServers(env, who, superAdmin, only, onlyList = null) {
  let rows = superAdmin
    ? await all(env, "SELECT * FROM servers WHERE is_local = 0 ORDER BY label")
    : await all(env, "SELECT s.* FROM servers s JOIN admins a ON a.sub = s.sub WHERE a.email = ? AND s.is_local = 0 ORDER BY s.label", who);
  if (only) rows = rows.filter((s) => s.sub === only);
  if (onlyList) rows = rows.filter((s) => onlyList.includes(s.sub));   // 2.9: a device paired for several servers
  return rows;
}

/**
 * GET /console/api/clients → [{ client, servers: [sub…], labels: [label…], pcs, renewsOn, daysToRenewal }], one row per client name among the servers
 * the person may see, named clients first (A–Z), then one row with client null for the servers that have no client. renewsOn / daysToRenewal are
 * the earliest renewal among the client's servers.
 */
async function clientGroups(env, who, superAdmin, only, onlyList = null) {
  const rows = await visibleServers(env, who, superAdmin, only, onlyList);
  const pcs = await all(env, "SELECT sub, COUNT(*) AS n FROM devices WHERE status = 'active' GROUP BY sub");
  const groups = new Map();
  for (const s of rows) {
    const key = s.client || "";
    if (!groups.has(key)) groups.set(key, { client: s.client || null, servers: [], labels: [], pcs: 0, renewsOn: null, daysToRenewal: null });
    const g = groups.get(key), a = accountOf(s);
    g.servers.push(s.sub); g.labels.push(s.label);
    g.pcs += (pcs.find((p) => p.sub === s.sub) || { n: 0 }).n;
    if (g.daysToRenewal === null || a.daysToRenewal < g.daysToRenewal) { g.daysToRenewal = a.daysToRenewal; g.renewsOn = a.renewsOn; }
  }
  return [...groups.values()].sort((x, y) => (x.client === null) - (y.client === null) || String(x.client).localeCompare(String(y.client), undefined, { sensitivity: "base" }));
}

const CLIENT_BULK_MAX_TEXT = 300;

/**
 * POST /console/api/client/<name>/bulk { action: "disable" | "enable" | "message", text? } (super-admins): the same request to every server of that
 * client through the relay, all at once — disable/enable → POST /api/accounts/bulk, message → POST /api/message to everyone. Answers per server:
 * { client, action, results: [{ sub, label, ok, message? | error? }], done }. A server without a usage monitor, offline, or older than 2.6 answers
 * with its own sentence and the others still go ahead. One audit row for the whole request.
 */
async function clientBulkRoute(env, who, superAdmin, rawName, body) {
  if (!superAdmin) return json({ error: "Only super-admins can do this." }, 403);
  let name;
  try { name = decodeURIComponent(rawName); } catch { return json({ error: "That client is not on the list." }, 404); }
  if (!name || name.length > BILLING_MAX_CLIENT) return json({ error: "That client is not on the list." }, 404);
  const action = String(body.action || "");
  if (!["disable", "enable", "message"].includes(action)) return json({ error: "Choose Disable all users, Enable all or Message." }, 400);
  let text = "";
  if (action === "message") {
    text = typeof body.text === "string" ? body.text.replace(/\r\n?/g, "\n").replace(/[^\S\n]+/g, " ").trim() : "";
    if (!text) return json({ error: "Type a message first." }, 400);
    if (text.length > CLIENT_BULK_MAX_TEXT) return json({ error: `A message can be up to ${CLIENT_BULK_MAX_TEXT} characters.` }, 400);
  }
  const servers = await all(env, "SELECT * FROM servers WHERE client = ? ORDER BY label", name);
  if (!servers.length) return json({ error: "That client is not on the list." }, 404);
  const path = action === "message" ? "/api/message" : "/api/accounts/bulk";
  const bodyText = JSON.stringify(action === "message" ? { to: "all", text } : { action, scope: "all" });
  const results = await Promise.all(servers.map(async (s) => {
    const row = { sub: s.sub, label: s.label, ok: false };
    if (!relayAvailable(s)) { row.error = "This server has no usage monitor installed."; return row; }
    try {
      const r = await relayCall(env, { s, who, role: "super", method: "POST", path, search: "", bodyText });
      let answer = null;
      try { answer = await r.json(); } catch { answer = null; }
      if (r.status === 200 && answer && answer.ok !== false) { row.ok = true; row.message = (answer && answer.message) || "Done."; }
      else row.error = (answer && answer.error) || `The server answered with an error (${r.status}).`;
    } catch (e) { row.error = e instanceof HttpError ? e.message : "The server did not answer in time. It may be switched off, offline or busy. Try again in a moment."; }
    return row;
  }));
  const done = results.filter((r) => r.ok).length;
  const what = action === "message" ? "Message sent to a client's servers" : action === "disable" ? "All users disabled for a client" : "All users enabled for a client";
  await audit(env, who, null, what, `${name}: ${done} of ${servers.length} servers` + (action === "message" ? ` · ${text.length > 80 ? text.slice(0, 80) + "…" : text}` : "") +
    results.filter((r) => !r.ok).map((r) => ` · ${r.label}: ${r.error}`).join(""));
  return json({ client: name, action, results, done, total: servers.length });
}

/** POST /console/api/server/<sub>/account (super-admins): changes the client name, the start date or the billing cycle. */
async function accountRoute(env, s, who, body) {
  const a = parseAccount(body);
  if (a.error) return json({ error: a.error }, 400);
  const v = a.value, sets = [], args = [], said = [];
  if (v.client !== undefined) { sets.push("client = ?", "org_id = NULL"); args.push(v.client); said.push(`client ${s.client || "—"} → ${v.client || "—"}`); }
  if (v.serviceStart !== undefined) { sets.push("service_start = ?"); args.push(isoToMs(v.serviceStart)); said.push(`service started ${v.serviceStart}`); }
  if (v.billingMonths !== undefined) { sets.push("billing_months = ?"); args.push(v.billingMonths); said.push(`billed every ${v.billingMonths} month${v.billingMonths === 1 ? "" : "s"}`); }
  await run(env, `UPDATE servers SET ${sets.join(", ")} WHERE sub = ?`, ...args, s.sub);
  await audit(env, who, s.sub, "Account changed", said.join(" · "));
  if (v.client !== undefined) await orgLink(env);   // 2.8: the server joins the organisation of that name (made when new)
  const row = await one(env, "SELECT * FROM servers WHERE sub = ?", s.sub);
  return json({ ok: true, account: accountOf(row) });
}

/**
 * Once a day for the whole account (KV key billing:<day>): e-mails the super-admins about every server whose renewal is at most 7 days away
 * ("soon") or passed a day ago or more ("overdue"). billing_mail remembers each (server, renewal date, kind) so no e-mail is sent twice.
 */
async function billingCheck(env, now = Date.now()) {
  const today = isoDay(now);
  const gate = `billing:${today}`;
  if (await env.REQS.get(gate)) return 0;
  await env.REQS.put(gate, "1", { expirationTtl: 2 * 86400 });
  let sent = 0;
  for (const s of await all(env, "SELECT * FROM servers WHERE is_local = 0 ORDER BY label")) {
    const a = accountOf(s, now);
    const kind = a.daysToRenewal <= -1 ? "overdue" : a.daysToRenewal <= BILLING_SOON_DAYS ? "soon" : null;
    if (!kind) continue;
    if (await one(env, "SELECT 1 AS x FROM billing_mail WHERE sub = ? AND renews_on = ? AND kind = ?", s.sub, a.renewsOn, kind)) continue;
    await run(env, "INSERT OR IGNORE INTO billing_mail (sub, renews_on, kind, sent_at) VALUES (?, ?, ?, ?)", s.sub, a.renewsOn, kind, now);
    const subject = `Renewal: ${a.client ? a.client + " / " : ""}${s.label} on ${longDay(a.renewsOn)}`;
    try {
      await sendMail(env, SUPER_ADMINS, subject, billingEmail(s, a, kind));
      await audit(env, "service", s.sub, "Renewal e-mailed", `${kind === "soon" ? "Renews" : "Was due"} on ${a.renewsOn}${a.client ? " · " + a.client : ""}`);
      sent++;
    } catch (e) { console.error("billing mail", s.sub, e); }
  }
  return sent;
}

/** "31 Jan 2026" from "2026-01-31". */
function longDay(iso) {
  return new Date(Date.parse(iso + "T12:00:00Z")).toLocaleDateString("en-IN", { timeZone: "UTC", day: "numeric", month: "short", year: "numeric" });
}

function billingEmail(s, a, kind) {
  const cycle = a.billingMonths === 1 ? "every month" : a.billingMonths === 12 ? "every year" : `every ${a.billingMonths} months`;
  const line = kind === "soon"
    ? (a.daysToRenewal === 0 ? `The service renews today, ${longDay(a.renewsOn)}.` : `The service renews in ${a.daysToRenewal} day${a.daysToRenewal === 1 ? "" : "s"}, on ${longDay(a.renewsOn)}.`)
    : `The renewal of ${longDay(a.renewsOn)} is ${-a.daysToRenewal} day${a.daysToRenewal === -1 ? "" : "s"} overdue.`;
  return mailShell(`
    <h2 style="margin:0 0 12px;font-size:20px">${esc(s.label)}</h2>
    <span style="color:#5B5B57;font-size:11px;text-transform:uppercase;letter-spacing:.06em">${esc(ALERT_KIND_LABEL.billing)}</span>
    <p style="margin:6px 0 12px"><b>${esc(line)}</b></p>
    <table style="border-collapse:collapse;font-size:14px;margin:12px 0">
      <tr><td style="padding:6px 16px 6px 0;color:#5B5B57">Client</td><td style="padding:6px 0">${esc(a.client || "—")}</td></tr>
      <tr><td style="padding:6px 16px 6px 0;color:#5B5B57">Server</td><td style="padding:6px 0">${esc(s.label)}${s.computer ? ` (${esc(s.computer)})` : ""}</td></tr>
      <tr><td style="padding:6px 16px 6px 0;color:#5B5B57">Service started</td><td style="padding:6px 0">${esc(longDay(a.serviceStart))}</td></tr>
      <tr><td style="padding:6px 16px 6px 0;color:#5B5B57">Period</td><td style="padding:6px 0">${esc(cycle)}</td></tr>
      <tr><td style="padding:6px 16px 6px 0;color:#5B5B57">Renews on</td><td style="padding:6px 0"><b>${esc(longDay(a.renewsOn))}</b></td></tr>
    </table>
    <p>Open SI Remote Admin → <b>Periods</b> to see every server's renewal date, or the server's <b>Details</b> to change the client, the start date or the period.</p>`);
}

// ───────────────────────── End-user PCs ─────────────────────────

// ───────────────────────── PC identity by hardware (2.1) ─────────────────────────

const HW_ID_RE = /^[0-9a-f]{16}$/;
const HW_PART_RE = /^[0-9a-f]{24}$/;
const HW_DATE_RE = /^\d{4}-\d{2}-\d{2}$/;
const HW_STABLE = ["uuid", "board", "disk"];

/**
 * Checks the "hw" object a PC sends (enrolment and check-in). Returns the cleaned object or null when it is missing or not in the
 * agreed form: id 16 hex (or empty when the PC has no stable part), every part 24 hex or empty, texts up to 80 characters, name up to 63.
 */
function normHw(h) {
  if (!h || typeof h !== "object" || Array.isArray(h)) return null;
  if (h.v !== 1) return null;
  const id = String(h.id ?? "").trim().toLowerCase();
  if (id !== "" && !HW_ID_RE.test(id)) return null;
  const src = h.parts && typeof h.parts === "object" && !Array.isArray(h.parts) ? h.parts : {};
  const parts = {};
  for (const k of ["uuid", "board", "disk", "mac", "mguid"]) {
    const v = String(src[k] ?? "").trim().toLowerCase();
    if (v !== "" && !HW_PART_RE.test(v)) return null;
    parts[k] = v;
  }
  const text = (v, max) => plainText(typeof v === "string" ? v : "", max);
  const installed = typeof h.installed === "string" && HW_DATE_RE.test(h.installed) ? h.installed : "";
  return { v: 1, id, parts, os: text(h.os, 80), installed, model: text(h.model, 80), name: text(h.name, 63) };
}

/** B2: the same machine when at least two of the three stable parts are equal and not empty, or when both ids are equal and not empty. */
function sameMachine(a, b) {
  if (!a || !b) return false;
  if (a.id && a.id === b.id) return true;
  let n = 0;
  for (const k of HW_STABLE) if (a.parts && b.parts && a.parts[k] && a.parts[k] === b.parts[k]) n++;
  return n >= 2;
}

function parseHw(text) {
  if (!text) return null;
  try { return normHw(JSON.parse(text)); } catch { return null; }
}

/** "ABCD-1234" from the first 8 characters of a hardware id; empty when there is none. */
function hwShortId(id) {
  const t = String(id || "").toUpperCase();
  return HW_ID_RE.test(t.toLowerCase()) ? t.slice(0, 4) + "-" + t.slice(4, 8) : "";
}

async function enroll(request, env) {
  const ip = clientIp(request);
  const rlKey = `rle:${ip}`;
  const count = parseInt((await env.REQS.get(rlKey)) || "0", 10);
  if (count >= 30) return json({ error: "rate_limited", message: "Too many PCs set up from this network in the last hour." }, 429);
  await env.REQS.put(rlKey, String(count + 1), { expirationTtl: 3600 });

  let b;
  try { b = await request.json(); } catch { return json({ error: "bad_json" }, 400); }
  const s = await one(env, "SELECT * FROM servers WHERE sub = ?", String(b.s || ""));
  if (!s || !s.enroll_hash || (await sha256(String(b.e || ""))) !== s.enroll_hash)
    return json({ error: "bad_key", message: "This key is no longer valid. Ask your administrator for the current key." }, 403);
  const n = await one(env, "SELECT COUNT(*) AS n FROM devices WHERE sub = ?", s.sub);
  if (n.n >= MAX_PCS_PER_SERVER) return json({ error: "too_many", message: "This server already has the maximum number of PCs." }, 409);

  const pc = clean(b.pc, 63) || "PC";
  const user = clean(b.user, 80);
  const certFp = b.certFp === undefined || b.certFp === null || b.certFp === "" ? null : normFp(b.certFp);
  if (b.certFp !== undefined && b.certFp !== null && b.certFp !== "" && !certFp)
    return json({ error: "bad_cert", message: "This PC's identity could not be read. Run the setup again." }, 400);
  const direct = s.link_mode === "direct";
  if (direct && !certFp) return json({ error: "bad_cert", message: "This PC's identity is missing. Update the PC program and run the setup again." }, 400);
  const id = randHex(12);
  // 2.1: what the PC says about its hardware (anything not in the agreed form is ignored; the PC still enrols)
  const hw = normHw(b.hw);
  const hwJson = hw ? JSON.stringify(hw) : null;
  const hwId = hw && hw.id ? hw.id : null;
  // A PC set up again with the same identity replaces its earlier entry.
  if (certFp) for (const old of await all(env, "SELECT * FROM devices WHERE sub = ? AND cert_fp = ?", s.sub, certFp))
    await removeDevice(env, old, `${user || "?"} on ${pc}`, "set up again on the same PC");
  // 2.1: the same machine under another certificate is a PC that was set up again: its earlier entry goes, its USB setting and any block stay.
  let inherit = null;
  if (hw) {
    for (const old of await all(env, "SELECT * FROM devices WHERE sub = ? AND hw_json IS NOT NULL", s.sub)) {
      if (!sameMachine(hw, parseHw(old.hw_json))) continue;
      if (certFp && old.cert_fp === certFp) continue;
      if (!inherit || old.status !== "active") inherit = { status: old.status, usb: old.usb, hotkey: old.hotkey, changedBy: old.changed_by };
      await removeDevice(env, old, `${user || "?"} on ${pc}`, "PC reinstalled");
      await audit(env, `${user || "?"} on ${pc}`, s.sub, "PC reinstalled", `${old.pc_name} · ${pc}`);
    }
  }
  let out;
  if (direct) {
    const deviceSecret = randHex(24);
    await run(env, `INSERT INTO devices (id, sub, pc_name, win_user, token_id, client_id, secret_hash, enrolled_at, last_seen, status, changed_by, cert_fp, link_applied, hw_json, hw_id)
        VALUES (?, ?, ?, ?, NULL, NULL, ?, ?, ?, 'active', NULL, ?, NULL, ?, ?)`,
      id, s.sub, pc, user, await sha256(deviceSecret), Date.now(), Date.now(), certFp, hwJson, hwId);
    out = { deviceId: id, deviceSecret, clientId: "", clientSecret: "", hostname: s.hostname, label: s.label };
  } else {
    const tok = await cf(env, `/accounts/${env.ACCOUNT_ID}/access/service_tokens`, "POST", { name: `SI Remote ${s.sub} ${pc}`.slice(0, 100), duration: "87600h" })
      .catch(() => cf(env, `/accounts/${env.ACCOUNT_ID}/access/service_tokens`, "POST", { name: `SI Remote ${s.sub} ${pc}`.slice(0, 100) }));
    await run(env, `INSERT INTO devices (id, sub, pc_name, win_user, token_id, client_id, secret_hash, enrolled_at, last_seen, status, changed_by, cert_fp, hw_json, hw_id)
        VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, 'active', NULL, ?, ?, ?)`,
      id, s.sub, pc, user, tok.result.id, tok.result.client_id, await sha256(tok.result.client_secret), Date.now(), Date.now(), certFp, hwJson, hwId);
    try { await syncDevicePolicy(env, s.sub); }
    catch (e) {
      await run(env, "DELETE FROM devices WHERE id = ?", id);
      await cf(env, `/accounts/${env.ACCOUNT_ID}/access/service_tokens/${tok.result.id}`, "DELETE").catch(() => {});
      throw e;
    }
    out = { deviceId: id, deviceSecret: tok.result.client_secret, clientId: tok.result.client_id, clientSecret: tok.result.client_secret, hostname: s.hostname, label: s.label };
  }
  if (s.is_local) await run(env, "UPDATE devices SET rdp = 0 WHERE id = ?", id);   // 2.9: a PC that joined with an organisation's key has no server to open
  if (inherit) {
    const sets = [], args = [];
    if (inherit.status && inherit.status !== "active") { sets.push("status = ?", "changed_by = ?"); args.push(inherit.status, inherit.changedBy || null); }
    if (USB_MODES.includes(inherit.usb) && inherit.usb !== "allow") { sets.push("usb = ?"); args.push(inherit.usb); }
    if (validHotkey(inherit.hotkey) && inherit.hotkey !== HOTKEY_DEFAULT) { sets.push("hotkey = ?"); args.push(inherit.hotkey); }
    if (sets.length) {
      await run(env, `UPDATE devices SET ${sets.join(", ")} WHERE id = ?`, ...args, id);
      if (inherit.status && inherit.status !== "active") await syncDevicePolicy(env, s.sub).catch(() => {});
    }
  }
  if (certFp || inherit) await bumpDirectRev(env, s.sub);
  await audit(env, `${user || "?"} on ${pc}`, s.sub, "PC enrolled", `${pc} · ${user} · ${ip}`);
  return json({ ...out, link: linkFor(s) });
}

/**
 * 2.1: adds hardware information to the PC rows of the server detail: hw { id, os, model, installed, name, shortId } (null while the PC
 * has not reported), hwDuplicates (ids of other active rows that are the same machine) and nameDuplicate (another active PC has the same name).
 */
function pcRowsWithHardware(rows) {
  const active = rows.filter((r) => r.status === "active");
  const parsed = new Map();
  for (const r of rows) parsed.set(r.id, parseHw(r.hwJson));
  return rows.map((r) => {
    const { hwJson, ...rest } = r;
    const h = parsed.get(r.id);
    const isActive = r.status === "active";
    const dup = [];
    let nameDup = false;
    if (isActive) {
      for (const o of active) {
        if (o.id === r.id) continue;
        if (h && sameMachine(h, parsed.get(o.id))) dup.push(o.id);
        if (String(o.pc || "").toLowerCase() === String(r.pc || "").toLowerCase()) nameDup = true;
      }
    }
    return {
      ...rest,
      hw: h ? { id: h.id || null, os: h.os, model: h.model, installed: h.installed, name: h.name, shortId: hwShortId(h.id) } : null,
      hwDuplicates: dup,
      nameDuplicate: nameDup,
    };
  });
}

/** Rewrites the server's "Client PCs" Access policy from the database: exactly the active PCs' tokens. */
async function syncDevicePolicy(env, sub) {
  const s = await one(env, "SELECT rdp_app_id, device_policy_id FROM servers WHERE sub = ?", sub);
  if (!s || !s.rdp_app_id) return;
  const tokens = (await all(env, "SELECT token_id FROM devices WHERE sub = ? AND status = 'active' AND rdp != 0 AND token_id IS NOT NULL AND token_id != ''", sub)).map((r) => r.token_id);
  const base = `/accounts/${env.ACCOUNT_ID}/access/apps/${s.rdp_app_id}/policies`;
  if (!tokens.length) {
    if (s.device_policy_id) {
      await cf(env, `${base}/${s.device_policy_id}`, "DELETE").catch(() => {});
      await run(env, "UPDATE servers SET device_policy_id = NULL WHERE sub = ?", sub);
    }
    return;
  }
  const body = { name: "Client PCs", decision: "non_identity", precedence: 1, include: tokens.map((token_id) => ({ service_token: { token_id } })) };
  if (s.device_policy_id) {
    try { await cf(env, `${base}/${s.device_policy_id}`, "PUT", body); return; }
    catch (e) { if (!String(e.message).includes("(404)")) throw e; }
  }
  const p = await cf(env, base, "POST", body);
  await run(env, "UPDATE servers SET device_policy_id = ? WHERE sub = ?", p.result.id, sub);
}

/** The PC's row and the body it sent, or { d: null } when the PC is not known or its secret is wrong. */
async function deviceAuthBody(request, env) {
  let b;
  try { b = await request.json(); } catch { return { d: null, b: {} }; }
  if (!b || typeof b !== "object") return { d: null, b: {} };
  const d = await one(env, "SELECT * FROM devices WHERE id = ?", String(b.id || ""));
  return d && (await sha256(String(b.secret || ""))) === d.secret_hash ? { d, b } : { d: null, b };
}
async function deviceAuth(request, env) {
  return (await deviceAuthBody(request, env)).d;
}

const USB_MODES = ["allow", "ro", "block"];
const PING_WRITE_MS = 8 * 60 * 1000;   // last_seen is rewritten at most this often; the PCs tab counts a PC as online within 12 minutes
const PC_HOT_SECONDS = 15;
/** Seconds between two reports of a PC while nobody has the PCs open: 300, or the Worker variable PC_IDLE_SECONDS (60 to 600; the PCs tab counts a PC online for 12 minutes). */
function pcIdleSeconds(env) {
  const n = parseInt(env.PC_IDLE_SECONDS || "300", 10);
  return Math.min(600, Math.max(60, Number.isFinite(n) ? n : 300));
}

/**
 * A PC reports in. It says which USB-drive setting it has applied and which version of the PC program it runs, and learns whether it
 * is blocked, which USB-drive setting it should apply, and when to report again (sooner while an admin is looking at the PCs).
 */
async function devicePing(request, env) {
  const { d, b } = await deviceAuthBody(request, env);
  if (!d) return json({ status: "unknown" }, 404);
  const now = Date.now();
  const sets = [], args = [];
  if (!d.last_seen || now - d.last_seen > PING_WRITE_MS) { sets.push("last_seen = ?"); args.push(now); }
  if (USB_MODES.includes(b.usb) && b.usb !== d.usb_applied) { sets.push("usb_applied = ?", "usb_at = ?"); args.push(b.usb, now); }
  const ver = clean(b.ver, 20);
  if (ver && ver !== d.client_ver) { sets.push("client_ver = ?"); args.push(ver); }
  // 2.7: upd:{ state, version } while the PC works on an update, upd:null when nothing is pending (an older PC sends neither: nothing changes)
  if (b.upd !== undefined) {
    const u = normUpd(b.upd);
    const us = u ? u.state : null, uv = u ? u.version : null;
    if (us !== (d.upd_state ?? null) || uv !== (d.upd_ver ?? null)) { sets.push("upd_state = ?", "upd_ver = ?", "upd_at = ?"); args.push(us, uv, now); }
  }
  // 2.0: the PC's own certificate (a PC set up before 2.0 adds it here) and which kind of link it currently uses
  const certFp = b.certFp === undefined || b.certFp === null || b.certFp === "" ? null : normFp(b.certFp);
  let certChanged = false;
  if (certFp && certFp !== d.cert_fp) { sets.push("cert_fp = ?"); args.push(certFp); certChanged = true; }
  if (b.linkMode === "direct" || b.linkMode === "tunnel") { if (b.linkMode !== d.link_applied) { sets.push("link_applied = ?"); args.push(b.linkMode); } }
  // 2.1: the PC's hardware report; stored when it changed. The monitor learns of a change (direct_rev) when the id or the descriptions differ.
  let hwChanged = false;
  const hw = normHw(b.hw);
  if (hw) {
    const hwJson = JSON.stringify(hw);
    if (hwJson !== d.hw_json) {
      const was = parseHw(d.hw_json);
      sets.push("hw_json = ?", "hw_id = ?"); args.push(hwJson, hw.id || null);
      hwChanged = !was || was.id !== hw.id || was.name !== hw.name || was.os !== hw.os || was.model !== hw.model;
    }
  }
  if (sets.length) await run(env, `UPDATE devices SET ${sets.join(", ")} WHERE id = ?`, ...args, d.id);
  if (certChanged || (hwChanged && (certFp || d.cert_fp))) await bumpDirectRev(env, d.sub);
  const hot = await one(env, "SELECT pcs_until FROM relay_hot WHERE sub = ?", d.sub);
  const out = { status: d.status, usb: USB_MODES.includes(d.usb) ? d.usb : "allow", hotkey: validHotkey(d.hotkey) || HOTKEY_DEFAULT, next: hot && hot.pcs_until > now ? PC_HOT_SECONDS : pcIdleSeconds(env), remember: await rememberAllowed(env, d.sub) };
  out.brand = { rev: await brandRev(env, d.sub) };
  out.rdp = d.rdp !== 0;   // 2.8: false = managed only (the PC program shows no Connect button for this server)   // 2.3: the PC fetches /api/pc/branding when this differs from what it has cached
  const srv = await one(env, "SELECT * FROM servers WHERE sub = ?", d.sub);
  if (srv) {
    out.link = linkFor(srv);
    // A PC of a server on the private connection that has no key of its own yet gets one now (or again, when it says it lost it).
    if (srv.link_mode !== "direct" && d.status === "active" && srv.rdp_app_id && (!d.token_id || b.hasToken === false)) {
      const t = await issueDeviceToken(env, srv, d);
      out.link.tokenId = t.clientId; out.link.tokenSecret = t.clientSecret;
    }
  }
  // 2.6 RAPP: the published apps. appsRev always; the list itself only when the PC's cached revision (body appsRev) differs, so a check-in stays small.
  if (srv && d.status === "active") {
    out.appsRev = Number(srv.apps_rev) || 0;
    if (b.appsRev !== out.appsRev) out.apps = await serverAppsList(env, d.sub);
  }
  out.share = serverShare(srv);   // 2.6 (FILES+PRINT): the server's sharing defaults (files, printing, copy and paste) for this PC's remote screen
  await addPcUpdate(env, out, ver || d.client_ver);   // 2.4: update:{ user:{ version, size, sha256 } } when a newer PC program is current
  await deviceApplyPing(env, srv, d, b, out).catch((e) => console.error("device ping", e && e.message ? e.message : e));   // 2.6: rules + commands out, ack + report in
  if (srv && d.status === "active") await meshApplyPing(env, "pc", srv, d.id, b.mesh, out).catch((e) => console.error("mesh ping", e && e.message ? e.message : e));   // 4.7: MeshCentral agent
  if (srv && d.status === "active") await careApplyPing(env, srv, d, b, out).catch((e) => console.error("care ping", e && e.message ? e.message : e));   // 2.9: care requests, remote help
  return json(out);
}

async function rememberAllowed(env, sub) {
  const r = await one(env, "SELECT allow_remember FROM servers WHERE sub = ?", sub);
  return !r || r.allow_remember !== 0;
}

async function deviceSelfRemove(request, env) {
  const d = await deviceAuth(request, env);
  if (!d) return json({ status: "unknown" }, 404);
  await removeDevice(env, d, `${d.win_user || "?"} on ${d.pc_name}`, "PC uninstalled SI Remote");
  return json({ status: "removed" });
}

async function removeDevice(env, d, actor, why) {
  await run(env, "DELETE FROM devices WHERE id = ?", d.id);
  await syncDevicePolicy(env, d.sub);
  if (d.token_id) await cf(env, `/accounts/${env.ACCOUNT_ID}/access/service_tokens/${d.token_id}`, "DELETE").catch((e) => console.error("token delete", e));
  if (d.cert_fp) await bumpDirectRev(env, d.sub);
  await audit(env, actor, d.sub, "PC removed", `${d.pc_name} · ${d.win_user} (${why})`);
}

// ───────────────────────── Console API ─────────────────────────

/**
 * One API for every way of signing in. `ctx.via` is "access" (browser, company sign-in), "portal" (browser session started
 * from an app) or "bearer" (an app with a device token). Only the first two carry ambient credentials, so only they need
 * the cross-site check.
 */
async function consoleApi(request, env, who, path, method, ctx = { via: "access" }) {
  if (method !== "GET" && ctx.via !== "bearer") {
    if (!ownOrigin(env, request.headers.get("Origin")) || request.headers.get("X-SIRemote") !== "1")
      return json({ error: "Cross-site request blocked." }, 403);
  }
  if (path === "/releases/upload" && method === "POST") return await releaseUpload(request, env, who, ctx.url || new URL(request.url));   // 2.4: the body is the file, not JSON
  // 2.7: SI Remote Admin's own update check and download (paired admin devices only; the download is a file, not JSON)
  if (ctx.via === "bearer" && ctx.device && (path === "/release/check" || path.startsWith("/release/admin/") || path.startsWith("/release/localadmin/")))
    return await adminAppRelease(request, env, ctx.device, path, method, ctx.url || new URL(request.url));
  const body = method === "GET" ? {} : await request.json().catch(() => ({}));
  const superAdmin = isSuper(who);
  // 2.4: a device paired with a code made for one server sees that server only. The lock is the device's, not the person's: the same
  // person's browser sign-in or another device is not limited. Enforced here for every route, not only in the page.
  // 2.9: only_sub may name several servers ("a,b"): one = the 2.4 lock to one server; several = the device sees just those servers
  const onlyAll = ctx.device && typeof ctx.device.only_sub === "string" && ctx.device.only_sub ? ctx.device.only_sub.split(",").filter(Boolean) : [];
  const only = onlyAll.length === 1 ? onlyAll[0] : null;
  const onlyList = onlyAll.length > 1 ? onlyAll : null;
  ctx.only = only; ctx.onlyList = onlyList;
  if (!ctx.url) ctx.url = new URL(request.url);   // 2.9: the routes read their query from here
  let m;

  if (path === "/me") {
    await orgLink(env);
    const orgs = only || onlyList ? [] : await orgsOf(env, who);
    return json({
      email: who, role: superAdmin ? "super" : "admin", superAdmins: SUPER_ADMINS, via: ctx.via || "access", version: WORKER_VERSION,
      features: { usb: true, network: true, direct: true, branding: true, updates: !!env.FILES, device: true, orgs: true, mesh: meshOn(env) },
      device: ctx.device ? { id: ctx.device.id, name: ctx.device.name, platform: ctx.device.platform } : null,
      only,
      onlyList,   // 2.9: the servers this device is limited to, when there are several (null otherwise)
      orgs,   // 2.8: [{ id, name }] the organisations this person may open
    });
  }

  if ((only || onlyList) && (path === "/pending" || path === "/setups" || path === "/audit" || path === "/permissions" || path === "/import-legacy" || path.startsWith("/setups/") || path.startsWith("/approve/")))
    return json({ error: "This device is set up for one server only." }, 403);

  const extra = await adminRoutes(request, env, who, path, method, body, ctx);
  if (extra) return extra;
  const meshR = await meshRoutes(env, who, path, method, body, ctx);   // 4.7: Remote help on MeshCentral (mesh.part.js)
  if (meshR) return meshR;
  const careR = await careRoutes(env, who, path, method, body, ctx);   // 2.9: care requests, remote help (care.part.js)
  if (careR) return careR;
  const orgR = await orgRoutes(env, who, path, method, body, ctx);   // 2.8: organisations, local admins, PCs & laptops
  if (orgR) return orgR;
  const rel = await releaseRoutes(env, who, path, method, body);   // 2.4: program versions (super-admins)
  if (rel) return rel;
  const fa = await foreignRoutes(env, who, path, method, body, ctx);   // 4.10: the account's addresses allowed abroad (super-admins)
  if (fa) return fa;

  if (path === "/servers" && method === "GET") {
    await orgLink(env);
    await billingCheck(env).catch((e) => console.error("billing check", e));   // 2.5: the day's renewal e-mails go out even when no server has reported yet
    const rows = await visibleServers(env, who, superAdmin, only, onlyList);
    const pcs = await all(env, "SELECT sub, status, COUNT(*) AS n FROM devices GROUP BY sub, status");
    const adm = await all(env, "SELECT sub, COUNT(*) AS n FROM admins GROUP BY sub");
    // 4.10: the ServerSetup version made current in Program versions, so the list can mark a server that is behind it
    const latest = env.FILES ? await currentRelease(env, "server").catch(() => null) : null;
    return json(rows.map((s) => ({
      ...publicServer(s, superAdmin),
      latestServer: latest ? latest.version : null,
      pcs: pcs.filter((p) => p.sub === s.sub && p.status === "active").reduce((a, p) => a + p.n, 0),
      blockedPcs: pcs.filter((p) => p.sub === s.sub && p.status === "blocked").reduce((a, p) => a + p.n, 0),
      admins: (adm.find((a) => a.sub === s.sub) || { n: 0 }).n,
    })));
  }

  // 2.6 (ADMIN): the servers grouped by client, and the actions on every server of one client at once
  if (path === "/clients" && method === "GET") return json(await clientGroups(env, who, superAdmin, only, onlyList));
  if ((m = path.match(/^\/client\/([^/]+)\/bulk$/)) && method === "POST") {
    if (only || onlyList) return json({ error: "This device is set up for some servers only." }, 403);
    return await clientBulkRoute(env, who, superAdmin, m[1], body);
  }

  if (path === "/pending" && method === "GET") {
    if (!superAdmin) return json({ error: "Only super-admins can see setup requests." }, 403);
    const list = await env.REQS.list({ prefix: "req:" });
    const out = [];
    for (const k of list.keys) {
      const r = JSON.parse((await env.REQS.get(k.name)) || "null");
      if (r && r.status === "pending") out.push({ id: r.id, label: r.label, computer: r.computer, ip: r.ip, name: r.name, created: r.created });
    }
    return json(out.sort((a, b) => b.created - a.created));
  }

  if (path === "/setups" && method === "GET") {
    if (!superAdmin) return json({ error: "Only super-admins can see setups." }, 403);
    let cursor; const out = [];
    do {
      const list = await env.REQS.list({ prefix: "req:", cursor });
      for (const k of list.keys) {
        const r = JSON.parse((await env.REQS.get(k.name)) || "null");
        if (r && ["approved", "provisioning", "failed"].includes(r.status) && (r.tunnelId || r.hostname))
          out.push({ id: r.id, label: r.label, computer: r.computer, ip: r.ip, hostname: r.hostname || null, status: r.status,
            approvedBy: r.approvedBy, approvedAt: r.approvedAt, error: r.error || null });
      }
      cursor = list.list_complete ? null : list.cursor;
    } while (cursor);
    return json(out.sort((a, b) => (b.approvedAt || 0) - (a.approvedAt || 0)));
  }

  if ((m = path.match(new RegExp(`^/setups/${ID_RE}/discard$`))) && method === "POST") {
    if (!superAdmin) return json({ error: "Only super-admins can discard setups." }, 403);
    const r = await getRec(env, m[1]);
    if (!r) return json({ error: "That setup has already expired." }, 404);
    if (r.status === "completed") return json({ error: "That setup finished; remove the server instead." }, 409);
    const problems = await deleteServer(env, {
      sub: r.subdomain || "", hostname: r.hostname, monitor_hostname: r.monitorHostname, tunnel_id: r.tunnelId,
      rdp_app_id: r.rdpAppId, monitor_app_id: r.monitorAppId,
    }, { keepRows: true });
    r.status = "discarded"; delete r.tunnelToken; delete r.agentSecret;
    await putRec(env, r, 3600);
    await audit(env, who, null, "Unfinished setup discarded", `${r.id} ${r.label} (${r.hostname || "no address"})${problems.length ? " — " + problems.join("; ") : ""}`);
    return json({ ok: true, problems });
  }

  if (path === "/permissions" && method === "GET") {   // 2.9: the permission history (every right given, changed or taken away)
    if (!superAdmin) return json({ error: "Only super-admins can see the permission history." }, 403);
    return json(await permHistory(env, ctx.url.searchParams));
  }
  if (path === "/audit" && method === "GET") {
    if (!superAdmin) return json({ error: "Only super-admins can see the full log." }, 403);
    return json(await all(env, "SELECT * FROM audit ORDER BY at DESC LIMIT 300"));
  }

  if (path === "/import-legacy" && method === "POST") {
    if (!superAdmin) return json({ error: "Only super-admins can import servers." }, 403);
    let cursor, added = 0;
    do {
      const list = await env.REQS.list({ prefix: "srv:", cursor });
      for (const k of list.keys) {
        const r = JSON.parse((await env.REQS.get(k.name)) || "null");
        if (!r || await one(env, "SELECT 1 AS x FROM servers WHERE sub = ?", r.subdomain)) continue;
        const addedAt = r.completedAt || Date.now();
        await run(env, `INSERT INTO servers (sub, hostname, label, computer, ip, port, tunnel_id, tunnel_name, monitor_hostname, rdp_app_id, monitor_app_id,
            approved_by, created_at, last_seen, legacy, service_start) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, NULL, 1, ?)`,
          r.subdomain, r.hostname, r.label, r.computer, r.ip, r.port, r.tunnelId, r.tunnelName, r.monitorHostname || null,
          r.rdpAppId || null, r.monitorAppId || null, r.approvedBy, addedAt, addedAt);
        added++;
      }
      cursor = list.list_complete ? null : list.cursor;
    } while (cursor);
    await audit(env, who, null, "Old servers imported", `${added} server(s)`);
    return json({ added });
  }

  if ((m = path.match(new RegExp(`^/server/${SUB_RE}(/.*)?$`)))) {
    const sub = m[1], rest = m[2] || "";
    if (only && sub !== only) return json({ error: "Server not found." }, 404);   // 2.4: a device locked to one server knows no other
    if (onlyList && !onlyList.includes(sub)) return json({ error: "Server not found." }, 404);   // 2.9: …or to several
    const role = await roleOn(env, who, sub);
    const s = await one(env, "SELECT * FROM servers WHERE sub = ?", sub);
    if (!s || !role) return json({ error: "Server not found." }, 404);
    const needSuper = () => role === "super" ? null : json({ error: "Only super-admins can do this." }, 403);

    if (rest === "" && method === "GET") {
      return json({
        server: { ...publicServer(s, role === "super"), enrollKey: s.enroll_key || null },
        role,
        admins: await all(env, "SELECT email, added_by AS addedBy, added_at AS addedAt FROM admins WHERE sub = ? ORDER BY email", sub),
        pcs: pcRowsWithHardware(await all(env, `SELECT id, pc_name AS pc, win_user AS user, enrolled_at AS enrolledAt, last_seen AS lastSeen, status, changed_by AS changedBy,
            usb, hotkey, usb_applied AS usbApplied, usb_at AS usbAt, client_ver AS clientVer, cert_fp AS certFp, link_applied AS linkMode, hw_json AS hwJson, alias
            FROM devices WHERE sub = ? ORDER BY status, pc_name`, sub)),
        audit: await all(env, "SELECT at, actor, action, detail FROM audit WHERE sub = ? ORDER BY at DESC LIMIT 100", sub),
      });
    }
    if (rest === "/admins" && method === "POST") {
      const deny = needSuper(); if (deny) return deny;
      const email = String(body.email || "").trim().toLowerCase();
      if (!EMAIL_RE.test(email)) return json({ error: "Enter a valid email address." }, 400);
      if (isSuper(email)) return json({ error: "Super-admins already have access to every server." }, 400);
      const had = await one(env, "SELECT 1 AS x FROM admins WHERE sub = ? AND email = ?", sub, email);
      await run(env, "INSERT OR IGNORE INTO admins (sub, email, added_by, added_at) VALUES (?, ?, ?, ?)", sub, email, who, Date.now());
      await audit(env, who, sub, "Admin added", email);
      if (!had) await permLog(env, who, "server-admin", "added", email, s.label, { sub, orgId: s.org_id || null, after: { right: "Admin of this server" } });
      let mailed = null;
      if (body.sendKey && s.enroll_key) {
        // Cloudflare Email Routing only delivers to verified destination addresses.
        try { await sendMail(env, [email], `You are an admin of ${s.label}`, adminWelcomeEmail(env, s, who)); mailed = true; }
        catch (e) { console.error("welcome mail", e); mailed = false; }
      }
      return json({ ok: true, mailed });
    }
    if ((m = rest.match(/^\/admins\/(.+)$/)) && method === "DELETE") {
      const deny = needSuper(); if (deny) return deny;
      const email = decodeURIComponent(m[1]).toLowerCase();
      const was = await one(env, "SELECT added_by, added_at FROM admins WHERE sub = ? AND email = ?", sub, email);
      await run(env, "DELETE FROM admins WHERE sub = ? AND email = ?", sub, email);
      await audit(env, who, sub, "Admin removed", email);
      if (was) await permLog(env, who, "server-admin", "removed", email, s.label, { sub, orgId: s.org_id || null, before: { right: "Admin of this server", addedBy: was.added_by, addedAt: was.added_at } });
      return json({ ok: true });
    }
    if (rest === "/pcs/batch" && method === "POST") return json(await pcsBatch(env, s, who, body));
    if ((m = rest.match(/^\/pc\/([0-9a-f]{24})\/hotkey$/)) && method === "POST") {
      const d = await one(env, "SELECT * FROM devices WHERE id = ? AND sub = ?", m[1], sub);
      if (!d) return json({ error: "PC not found." }, 404);
      const hotkey = validHotkey(body.hotkey);
      if (!hotkey) return json({ error: HOTKEY_ERROR }, 400);
      if (hotkey !== d.hotkey) {
        await run(env, "UPDATE devices SET hotkey = ? WHERE id = ?", hotkey, d.id);
        await heat(env, sub, Date.now(), true);
        await audit(env, who, sub, "Hotkey set", `Hotkey of PC ${d.pc_name} set to ${hotkey}`);
      }
      return json({ ok: true, hotkey });
    }
    if ((m = rest.match(/^\/pcs\/([0-9a-f]{24})\/(block|unblock|remove)$/)) && method === "POST") {
      const d = await one(env, "SELECT * FROM devices WHERE id = ? AND sub = ?", m[1], sub);
      if (!d) return json({ error: "PC not found." }, 404);
      if (m[2] === "remove") { await removeDevice(env, d, who, "removed in console"); return json({ ok: true }); }
      const status = m[2] === "block" ? "blocked" : "active";
      await run(env, "UPDATE devices SET status = ?, changed_by = ? WHERE id = ?", status, who, d.id);
      await syncDevicePolicy(env, sub);
      if (d.cert_fp) await bumpDirectRev(env, sub);
      await audit(env, who, sub, status === "blocked" ? "PC blocked" : "PC unblocked", `${d.pc_name} · ${d.win_user}`);
      return json({ ok: true });
    }
    if (rest === "/key/rotate" && method === "POST") {
      if (s.legacy) return json({ error: "Old servers have no per-PC key. Run the new Server Setup on this server first." }, 400);
      const enrollSecret = randHex(24);
      const key = await makeKeyFor(env, s, enrollSecret);
      await run(env, "UPDATE servers SET enroll_key = ?, enroll_hash = ? WHERE sub = ?", key, await sha256(enrollSecret), sub);
      await audit(env, who, sub, "Client key replaced", "PCs already set up keep working; the old key can no longer set up new PCs.");
      return json({ enrollKey: key });
    }
    if (rest === "/key/email" && method === "POST") {
      if (!s.enroll_key) return json({ error: "This server has no client key yet." }, 400);
      await sendMail(env, [who], `Client key – ${s.label} (${s.sub})`, clientKeyEmail(env, s.label, role === "super" ? s.hostname : "", s.enroll_key, role === "super"));
      await audit(env, who, sub, "Client key emailed", who);
      return json({ ok: true });
    }
    if (rest === "/label" && method === "POST") {
      const deny = needSuper(); if (deny) return deny;
      const label = clean(body.label, 80);
      if (!label) return json({ error: "Enter a name." }, 400);
      await run(env, "UPDATE servers SET label = ? WHERE sub = ?", label, sub);
      await audit(env, who, sub, "Server renamed", `${s.label} → ${label}`);
      return json({ ok: true });
    }
    // 2.5: the customer account behind this server (client, start date, billing cycle); super-admins only
    if (rest === "/account" && method === "POST") {
      const deny = needSuper(); if (deny) return deny;
      return await accountRoute(env, s, who, body);
    }
    // 2.9: the Windows users the client pays for on this server (0 = unlimited); going over it only warns
    if (rest === "/committed" && method === "POST") {
      const deny = needSuper(); if (deny) return deny;
      const n = Number(body.users);
      if (!Number.isInteger(n) || n < 0 || n > 100000) return json({ error: "Enter a whole number of users (0 = unlimited)." }, 400);
      await run(env, "UPDATE servers SET users_committed = ? WHERE sub = ?", n, sub);
      await audit(env, who, sub, "Users committed changed", n ? `${n} users` : "unlimited");
      return json({ ok: true, committed: n });
    }
    // 2.9: a PC's alias (friendly name); both roles; empty clears it
    if ((m = rest.match(/^\/pc\/([0-9a-f]{24})\/alias$/)) && method === "POST") {
      const d = await one(env, "SELECT * FROM devices WHERE id = ? AND sub = ?", m[1], sub);
      if (!d) return json({ error: "PC not found." }, 404);
      const alias = plainText(body.alias, PC_ALIAS_MAX) || null;
      await run(env, "UPDATE devices SET alias = ? WHERE id = ?", alias, d.id);
      await audit(env, who, sub, "PC alias set", `${d.pc_name} → ${alias || "(none)"}`);
      return json({ ok: true, alias });
    }
    if (rest === "/pc-options" && method === "POST") {
      if (typeof body.allowRemember !== "boolean") return json({ error: "Choose on or off." }, 400);
      await run(env, "UPDATE servers SET allow_remember = ? WHERE sub = ?", body.allowRemember ? 1 : 0, sub);
      await audit(env, who, sub, "PC options changed", body.allowRemember ? "People may save their Windows password on their PC" : "People may not save their Windows password on their PC");
      return json({ ok: true });
    }
    // 2.3: the sign-in screen of the PCs of this server (both roles may read and change it)
    if (rest === "/branding" && method === "GET") return json(await brandOf(env, s));
    // 2.6 RAPP: the published apps as the service holds them (what the PCs receive); both roles may read. Changes go through the monitor (/dash/api/remoteapps).
    if (rest === "/apps" && method === "GET") return json({ apps: await serverAppsList(env, sub), rev: Number(s.apps_rev) || 0 });
    if (rest === "/branding" && method === "POST") return await brandSaveRoute(env, s, who, body);
    if (rest === "/branding" && method === "DELETE") return await brandResetRoute(env, s, who);
    // 2.6 (DEVICE): local control switch, rules editor, inventory, screenshots gallery, device commands
    {
      const dev = await deviceServerRoutes(env, s, who, role, rest, method, body, ctx);
      if (dev) return dev;
    }
    if (rest === "/link" && method === "POST") return await linkSettingsRoute(env, s, who, role, body);
    if (rest === "/link-mode" && method === "POST") return await linkModeRoute(env, s, who, role, body);
    if (rest === "/delete" && method === "POST") {
      const deny = needSuper(); if (deny) return deny;
      if (body.confirm !== sub) return json({ error: `Type ${sub} to confirm.` }, 400);
      const gone = await all(env, "SELECT email, added_by, added_at FROM admins WHERE sub = ?", sub);
      const problems = await deleteServer(env, s);
      if (gone.length) await permLog(env, who, "server", "removed", s.label, s.label, { sub, orgId: s.org_id || null,
        before: { right: "Admins of this server (the server was deleted)", admins: gone.map((r) => ({ email: r.email, addedBy: r.added_by, addedAt: r.added_at })) } });
      await audit(env, who, sub, "Server deleted", problems.length ? `With problems: ${problems.join("; ")}` : `${s.label} and its connection, addresses and access rules`);
      return json({ ok: true, problems });
    }
    // Remote dashboard: the monitor on the server answers through the relay (see admin.part.js).
    // Opening a server makes its monitor answer quickly for a few minutes. Only the PCs tab ({ pcs: true }) also makes the server's PCs
    // report in quickly: with many PCs, doing that for every open page would cost a lot of requests.
    if (rest === "/wake" && method === "POST") {
      await heat(env, sub, Date.now(), body.pcs === true);
      return json({ ok: true, relay: relayAvailable(s) });
    }
    if (rest === "/link-check" && method === "POST") {
      // 2.4.2: { probe: true } on a direct server = "Check from outside" (a TCP connection from here to the server's port); audited
      if (body.probe === true) {
        if (s.link_mode !== "direct") return json({ error: "This server uses the hosted link; there is no port to check." }, 409);
        const r = await linkProbe(env, s);
        await audit(env, who, sub, "Link checked", `${r.host || "(no address)"}:${r.port} · ${r.reachable ? "reachable" : "not reachable"} · ${r.ms} ms`);
        return json(r);
      }
      return json(await linkCheck(env, s));
    }
    if ((m = rest.match(/^\/dash(\/api\/[a-z.]+(?:\/[a-z.]+)?)$/))) {   // 2.6: one more segment for /api/accounts/bulk (the relay allow-lists decide what passes)
      return await relayCall(env, {
        s, who, role, method, path: m[1], search: safeSearch(ctx.url), bodyText: method === "POST" ? JSON.stringify(body) : "",
      });
    }
  }
  return json({ error: "Not found" }, 404);
}

/**
 * What a person may see about a server. No web address of any monitor is ever included; the Remote Desktop address, the server's
 * public address and its port are for super-admins only.
 */
function publicServer(s, superAdmin = false) {
  let stats = null;
  try { stats = s.stats ? JSON.parse(s.stats) : null; } catch { }
  if (stats && typeof stats === "object") { delete stats.alerts; delete stats.address; delete stats.monitorHostname; }
  const hasMonitor = !!s.monitor_hostname && !s.legacy;
  const out = {
    sub: s.sub, label: s.label, computer: s.computer, approvedBy: s.approved_by, createdAt: s.created_at,
    lastSeen: s.last_seen, version: s.version, allowRemember: s.allow_remember !== 0, stats, legacy: !!s.legacy, relay: relayAvailable(s),
    hasMonitor, needs16: hasMonitor && !!s.version && !versionAtLeast(s.version, RELAY_NEW_VERSION),
    link: linkSummary(s),
    localControl: s.local_control === 1,   // 2.6: device control switched on for this server
    orgId: s.org_id || null,               // 2.8: the organisation (client is its name)
    committed: Number(s.users_committed) || 0,   // 2.9: Windows users paid for (0 = unlimited); stats.accounts says how many there are
    ...accountOf(s),   // 2.5: client, serviceStart, billingMonths, renewsOn, daysToRenewal
  };
  if (superAdmin) { out.hostname = s.hostname; out.ip = s.ip; out.port = s.port; }
  return out;
}

async function deleteServer(env, s, opts = {}) {
  const acct = `/accounts/${env.ACCOUNT_ID}`;
  const problems = [];
  const attempt = async (what, fn) => { try { await fn(); } catch (e) { problems.push(`${what}: ${String(e.message).slice(0, 120)}`); } };
  for (const d of await all(env, "SELECT token_id FROM devices WHERE sub = ? AND token_id IS NOT NULL AND token_id != ''", s.sub))
    await attempt("PC token", () => cf(env, `${acct}/access/service_tokens/${d.token_id}`, "DELETE"));
  for (const app of [s.rdp_app_id, s.monitor_app_id].filter(Boolean))
    await attempt("sign-in rules", () => cf(env, `${acct}/access/apps/${app}`, "DELETE"));
  for (const h of (s.tunnel_id ? [s.hostname, s.monitor_hostname] : []).filter(Boolean)) {   // no tunnel, no addresses were ever made
    await attempt(`DNS ${h}`, async () => {
      const r = await cf(env, `/zones/${env.ZONE_ID}/dns_records?name=${encodeURIComponent(h)}`);
      for (const rec of r.result) await cf(env, `/zones/${env.ZONE_ID}/dns_records/${rec.id}`, "DELETE");
    });
  }
  if (s.tunnel_id) {
    await attempt("connection links", () => cf(env, `${acct}/cfd_tunnel/${s.tunnel_id}/connections`, "DELETE"));
    await attempt("connection", () => cf(env, `${acct}/cfd_tunnel/${s.tunnel_id}`, "DELETE"));
  }
  if (opts.keepRows) return problems;
  await env.DB.batch([
    env.DB.prepare("DELETE FROM devices WHERE sub = ?").bind(s.sub),
    env.DB.prepare("DELETE FROM admins WHERE sub = ?").bind(s.sub),
    env.DB.prepare("DELETE FROM relay WHERE sub = ?").bind(s.sub),
    env.DB.prepare("DELETE FROM relay_hot WHERE sub = ?").bind(s.sub),
    env.DB.prepare("DELETE FROM server_apps WHERE sub = ?").bind(s.sub),   // 2.6 RAPP
    env.DB.prepare("DELETE FROM servers WHERE sub = ?").bind(s.sub),
  ]);
  await env.REQS.delete(`srv:${s.sub}`);
  return problems;
}

// ───────────────────────── Access sign-in check ─────────────────────────

let jwks = null, jwksAt = 0;
/** Returns the signed-in email from the Cloudflare Access token, or null. Roles are decided by the caller. */
async function verifyAccess(request, env) {
  try {
    const jwt = request.headers.get("Cf-Access-Jwt-Assertion");
    if (!jwt) return null;
    const [h, p, s] = jwt.split(".");
    if (!h || !p || !s) return null;
    const header = JSON.parse(dec(b64urlDecode(h)));
    const payload = JSON.parse(dec(b64urlDecode(p)));
    const issuer = `https://${env.ACCESS_TEAM}.cloudflareaccess.com`;
    if (payload.iss !== issuer) return null;
    const aud = Array.isArray(payload.aud) ? payload.aud : [payload.aud];
    if (!aud.includes(env.ACCESS_AUD)) return null;
    if (!payload.exp || payload.exp * 1000 < Date.now()) return null;
    if (!jwks || Date.now() - jwksAt > 3600_000) {
      const r = await fetch(`${issuer}/cdn-cgi/access/certs`);
      jwks = (await r.json()).keys; jwksAt = Date.now();
    }
    const jwk = jwks.find((k) => k.kid === header.kid);
    if (!jwk) return null;
    const key = await crypto.subtle.importKey("jwk", jwk, { name: "RSASSA-PKCS1-v1_5", hash: "SHA-256" }, false, ["verify"]);
    const ok = await crypto.subtle.verify("RSASSA-PKCS1-v1_5", key, b64urlDecode(s), enc(`${h}.${p}`));
    if (!ok) return null;
    const email = String(payload.email || "").toLowerCase();
    return email || null;
  } catch (e) {
    console.error("access verify", e);
    return null;
  }
}

// ───────────────────────── Email ─────────────────────────

async function sendMail(env, recipients, subject, bodyHtml) {
  const from = env.MAIL_FROM;
  let sent = 0, lastErr = null;
  for (const to of recipients) {
    try {
      await env.MAILER.send(new EmailMessage(from, to, mime(from, to, subject, bodyHtml)));
      sent++;
    } catch (e) {
      lastErr = e;
      console.error(`mail to ${to} failed`, e);
    }
  }
  if (!sent) throw lastErr || new Error("no recipients");
}

function approvalEmail(env, rec) {
  const link = `${env.BASE_URL}/approve/${rec.id}`;
  return mailShell(`
    <h2 style="margin:0 0 12px;font-size:20px">Approve RDP connection request ${esc(rec.id)}</h2>
    <p>A server ran SI Remote Server Setup and is waiting for approval. Nothing is created until you approve.</p>
    <p><b>You will need the 6-digit code shown on that server's screen.</b> It is never sent by email.</p>
    ${detailsTable(rec)}
    <p style="margin:20px 0"><a href="${link}" style="background:#1B5E9E;color:#fff;padding:10px 18px;border-radius:4px;text-decoration:none;font-weight:600">Review request</a></p>
    <p style="color:#5B5B57;font-size:12px">Expires 30 minutes after it was sent. If you did not start this, ignore this email — someone else ran the setup program.</p>`);
}

/** forSuper: the person may see the Remote Desktop address and the console link (super-admins); admins use SI Remote → Admin instead. */
function clientKeyEmail(env, label, hostname, key, forSuper) {
  return mailShell(`
    <h2 style="margin:0 0 12px;font-size:20px">Client key – ${esc(label)}</h2>
    <p>Give this key to the users of <b>${esc(label)}</b>. They run UserSetup.exe and paste it; each PC is registered on its own, so you can block a single PC later under <b>SI Remote → Admin → PCs</b>.</p>
    <div style="font-family:Consolas,monospace;font-size:13px;word-break:break-all;background:#F2F5F8;border:1px solid #C7D8EA;border-radius:6px;padding:12px">${esc(key)}</div>
    <p><b>How users connect:</b> run UserSetup.exe, paste the key, click Set up, then press the hotkey your administrator chose (<b>Ctrl + Alt + Q</b> unless it was changed) to open the server.</p>
    ${forSuper && hostname ? `<p>Address: <code>${esc(hostname)}</code></p>` : ""}
    ${forSuper ? `<p><a href="${esc(env.BASE_URL)}/console">Open the SI Remote console</a></p>` : `<p>Admins: open <b>SI Remote → Admin</b> on your PC or phone to see who is using the server and to manage access.</p>`}`);
}

function adminWelcomeEmail(env, s, by) {
  return mailShell(`
    <h2 style="margin:0 0 12px;font-size:20px">You are an admin of ${esc(s.label)}</h2>
    <p>${esc(by)} gave you admin access to this server in SI Remote.</p>
    <p>Open <b>SI Remote → Admin</b> on your PC (the <b>AdminSetup.exe</b> program) or in the SI Remote phone app. Ask ${esc(by)} for a one-time pairing code the first time. You will see who is using the server, the PCs and USB drives, what each person may use, and the security of Remote Desktop.</p>
    <p>Client key for your users:</p>
    <div style="font-family:Consolas,monospace;font-size:13px;word-break:break-all;background:#F2F5F8;border:1px solid #C7D8EA;border-radius:6px;padding:12px">${esc(s.enroll_key)}</div>`);
}

function detailsTable(rec) {
  const rows = [
    ["Request", rec.id],
    ["Label", rec.label],
    ["Requested address", rec.name || "random"],
    ["Computer", rec.computer],
    ["Public IP", rec.ip],
    ["RDP port", rec.port],
    ["Requested", new Date(rec.created).toLocaleString("en-IN", { timeZone: "Asia/Kolkata" })],
  ];
  if (rec.monitorPort) rows.push(["Monitoring", "yes"]);
  if (rec.hostname) rows.push(["Address", rec.hostname], ["Connection", rec.tunnelName]);
  return `<table style="border-collapse:collapse;font-size:14px;margin:12px 0">${rows
    .map(([k, v]) => `<tr><td style="padding:6px 16px 6px 0;color:#5B5B57">${esc(k)}</td><td style="padding:6px 0;font-family:Consolas,monospace">${esc(v)}</td></tr>`)
    .join("")}</table>`;
}

