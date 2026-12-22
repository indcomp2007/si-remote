// ───────────────────────── SI Remote 1.5/1.6: admin devices, web portal, server relay ─────────────────────────
//
// Joined between main.part.js and helpers.part.js by build.mjs, so it shares their scope.
//
// Admin devices (the Windows client's Admin option, the mobile app and the web portal) sign in with a one-time
// pairing code made in the console. A code becomes a long random device token (kept only as a hash) that can be
// revoked at any time. The same console API then works for them as for a browser sign-in.
//
// Relay: the usage monitor on each server polls this service (POST /api/agent/poll). Dashboard requests made by admins
// are queued in D1, picked up by the next poll, answered by the monitor and handed back to the waiting admin. Nothing
// needs to reach the server from outside, and nothing about the tunnel provider appears on the admin's side.
//
// 2.4.2 "Check from outside": a plain TCP connection from here to a direct server's host:port (cloudflare:sockets). In the Node test build the import is
// replaced by a stub (worker/test/run.sh); either build honours globalThis.__sirConnect, which the tests set to simulate a reachable or an unreachable server.

import { connect } from "cloudflare:sockets";

const WORKER_VERSION = "4.17";
const RELAY_MIN_VERSION = "1.5";   // older monitors keep working for the routes they know
const RELAY_NEW_VERSION = "1.6";   // the routes marked (1.6) below need a monitor of at least this version
const PAIR_TTL_MS = 15 * 60 * 1000;
const PORTAL_TICKET_TTL_MS = 60 * 1000;
const PORTAL_SESSION_MS = 12 * 3600 * 1000;
const DEVICE_IDLE_MS = 90 * 86400 * 1000;
const MAX_DEVICES_PER_EMAIL = 8;
const TOKEN_RE = /^sirt_[A-Za-z0-9_-]{43}$/;
const SESSION_RE = /^[A-Za-z0-9_-]{43}$/;
const PORTAL_COOKIE = "sirp";
const HOT_POLL_SECONDS = 2;
const HOT_WINDOW_MS = 3 * 60 * 1000;
const RELAY_MAX_RESULT = 1_400_000; // characters of base64 kept in one D1 row
// Dashboard calls an admin may relay to a server, and how many seconds an answer may be shared with other viewers.
const RELAY_GET = {
  "/api/live": 8, "/api/rules": 8, "/api/server": 45, "/api/users": 45, "/api/user": 45, "/api/logins": 45,
  "/api/users.csv": 0, "/api/logins.csv": 0,
  // 1.6
  "/api/network": 20, "/api/network.csv": 0, "/api/accounts": 10, "/api/apps": 120, "/api/browse": 0, "/api/security": 4,
  // 1.9 (never shared between viewers: time to live 0)
  "/api/winusers": 0, "/api/passpolicy": 0, "/api/backup": 0,
  // 2.0 (a few seconds only: the answer is the same for both roles but is cached per role)
  "/api/direct": 4,
  // 2.1 (security cards: a few seconds only, cached per role)
  "/api/ransom": 4, "/api/harden": 4, "/api/tuning": 4,
  // 2.2 (disk quota: usage of the quota folders, cached per role, readable by both roles)
  "/api/quota": 4,
  // 2.6 (DEVICE): the screenshots a server kept (list and one file); never shared between viewers (time to live 0)
  "/api/shots": 0, "/api/shots.file": 0,
  // 2.6 (RAPP): the published apps of a server (a few seconds, cached per role; both roles may read)
  "/api/remoteapps": 4,
};
const RELAY_POST = new Set(["/api/policy", "/api/network", "/api/account", "/api/settings", "/api/session", "/api/security",
  "/api/winuser", "/api/passpolicy", "/api/backup", "/api/direct", "/api/ransom", "/api/harden", "/api/tuning", "/api/remoteapps"]);
const RELAY_ONLY_16 = new Set(["/api/network", "/api/network.csv", "/api/accounts", "/api/apps", "/api/browse", "/api/security",
  "/api/account", "/api/settings", "/api/session"]);
const RELAY_NEWER_VERSION = "1.9";   // the routes below need a monitor of at least this version
const RELAY_ONLY_19 = new Set(["/api/winusers", "/api/passpolicy", "/api/backup", "/api/winuser"]);
const RELAY_DIRECT_VERSION = "2.0";   // the direct-link route below needs a monitor of at least this version
const RELAY_ONLY_20 = new Set(["/api/direct"]);
const RELAY_SECURITY_VERSION = "2.1";   // the security routes below need a monitor of at least this version
const RELAY_ONLY_21 = new Set(["/api/ransom", "/api/harden", "/api/tuning"]);
// Only the main administrator may use these. Their requests and answers hold passwords and keys, so they are wiped once delivered.
const RELAY_QUOTA_VERSION = "2.2";   // the quota route needs a monitor of at least this version
const RELAY_ONLY_22 = new Set(["/api/quota"]);
const RELAY_DEVICE_VERSION = "2.6";   // the screenshot routes need a monitor of at least this version
const RELAY_ONLY_26 = new Set(["/api/shots", "/api/shots.file", "/api/remoteapps"]);   // RAPP: /api/remoteapps too
// 2.3: the password check a PC asks for before its remote screen. It is NOT in RELAY_GET/RELAY_POST: no administrator can relay it;
// only pcAuthCheck (a PC with its own id and secret) queues it, with the caller role "pc".
const RELAY_AUTHCHECK_VERSION = "2.3";   // the monitor module that answers /api/authcheck exists from this version
const RELAY_AUTHCHECK_PATH = "/api/authcheck";
const RELAY_SUPER_SEE = new Set(["/api/network", "/api/network.csv"]);
const RELAY_SUPER_DO = new Set(["/api/backup", "/api/winuser", "/api/passpolicy", "/api/direct", "/api/ransom", "/api/harden", "/api/tuning", "/api/remoteapps"]);   // for POST; /api/backup is also super-only to read
const RELAY_SENSITIVE = new Set(["/api/winusers", "/api/winuser", "/api/passpolicy", "/api/backup"]);
// 2.6 (MSG + ADMIN): a message to everyone (both roles), server power and the bulk disable/enable (the main administrator only). Kept apart from the
// lists above so the three packages of 2.6 do not edit the same lines; the version check is the same as for the other 2.6 routes.
const RELAY_ADMIN_VERSION = "2.6";
const RELAY_ONLY_26_ADMIN = new Set(["/api/message", "/api/power", "/api/accounts/bulk"]);
RELAY_GET["/api/power"] = 4;   // what is set to happen on the server (a shutdown, a restart, a sign-out of everyone); both roles, a few seconds
for (const p of RELAY_ONLY_26_ADMIN) RELAY_POST.add(p);
// 4.17: the Find box (where an address is blocked, where a Windows user is held) — main administrator only, never shared between viewers
const RELAY_FIND_VERSION = "4.17";
RELAY_GET["/api/find"] = 0;
RELAY_SUPER_SEE.add("/api/find");
for (const p of ["/api/power", "/api/accounts/bulk"]) RELAY_SUPER_DO.add(p);
// 2.6 (FILES+PRINT): the sharing defaults of a server — files, printing, copy and paste. Both roles may read; only the main administrator changes them.
const RELAY_SHARE_VERSION = "2.6";
const RELAY_SHARE_PATH = "/api/share";
RELAY_GET[RELAY_SHARE_PATH] = 4;
RELAY_POST.add(RELAY_SHARE_PATH);
RELAY_SUPER_DO.add(RELAY_SHARE_PATH);
// 2.9: memory by program and closing a program (both roles; never shared between viewers)
const RELAY_PROC_VERSION = "4.4";
const RELAY_ONLY_29 = new Set(["/api/processes", "/api/process", "/api/history"]);
RELAY_GET["/api/processes"] = 0;
RELAY_GET["/api/history"] = 0;   // 2.9: browser history of the people of the server (kept 90 days by the server)
RELAY_POST.add("/api/process");

class HttpError extends Error {
  constructor(status, message) { super(message); this.status = status; }
}

const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

function versionAtLeast(v, min) {
  const a = String(v || "").split(".").map((x) => parseInt(x, 10) || 0);
  const b = String(min).split(".").map((x) => parseInt(x, 10) || 0);
  for (let i = 0; i < Math.max(a.length, b.length); i++) {
    const x = a[i] || 0, y = b[i] || 0;
    if (x !== y) return x > y;
  }
  return true;
}

function pageHeaders(extra = {}) {
  return {
    "Content-Type": "text/html; charset=utf-8", "Cache-Control": "no-store", "X-Frame-Options": "DENY",
    "Referrer-Policy": "no-referrer", "X-Content-Type-Options": "nosniff",
    "Content-Security-Policy": "default-src 'self'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; img-src 'self' data:; connect-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'",
    ...extra,
  };
}

function htmlPage(title, body, status = 200) {
  return new Response(page(title, body), { status, headers: pageHeaders() });
}

/** Removes rows nobody can use any more. Called from the servers' regular heartbeat. */
async function sweep(env) {
  const now = Date.now();
  await env.DB.batch([
    env.DB.prepare("DELETE FROM relay WHERE created_at < ?").bind(now - 600_000),
    env.DB.prepare("DELETE FROM pairing WHERE expires_at < ?").bind(now),
    env.DB.prepare("DELETE FROM portal_tickets WHERE expires_at < ?").bind(now),
    env.DB.prepare("DELETE FROM portal_sessions WHERE expires_at < ?").bind(now),
    env.DB.prepare("DELETE FROM relay_hot WHERE until_at < ?").bind(now - 3600_000),
  ]);
}

// ───────────────────────── Pairing and device tokens ─────────────────────────

async function pairKey(code) {
  return sha256("pair:" + String(code || "").toUpperCase().replace(/[^A-Z0-9]/g, ""));
}

async function activeDeviceCount(env, email) {
  return (await one(env, "SELECT COUNT(*) AS n FROM admin_devices WHERE email = ? AND revoked = 0", email)).n;
}

/**
 * Makes a one-time code that lets one new device sign in as <email>. With <onlySub> (2.4) the device made with the code is limited to
 * that one server: the service answers it for that server alone, and the admin program shows nothing else.
 */
async function createPairCode(env, email, by, onlySub = null) {
  if ((await activeDeviceCount(env, email)) >= MAX_DEVICES_PER_EMAIL)
    throw new HttpError(409, `${email} already has ${MAX_DEVICES_PER_EMAIL} paired devices. Remove one first.`);
  const now = Date.now();
  await run(env, "DELETE FROM pairing WHERE expires_at < ?", now);
  const code = rand(ID_ALPHABET, 8);
  await run(env, "INSERT INTO pairing (hash, email, created_by, created_at, expires_at, only_sub) VALUES (?, ?, ?, ?, ?, ?)",
    await pairKey(code), email, by, now, now + PAIR_TTL_MS, onlySub || null);
  return { code: `${code.slice(0, 4)}-${code.slice(4)}`, expiresIn: PAIR_TTL_MS / 1000, email, only: onlySub || null };
}

/** POST /api/a/pair: a device trades its code for a token. No sign-in; limited by network address. */
async function devicePair(request, env) {
  const ip = clientIp(request);
  const rlKey = `rlp:${ip}`;
  const fails = parseInt((await env.REQS.get(rlKey)) || "0", 10);
  if (fails >= 10) return json({ error: "Too many wrong codes from this network. Try again in an hour." }, 429);
  let b;
  try { b = await request.json(); } catch { return json({ error: "Bad request." }, 400); }
  const now = Date.now();
  // One statement both checks and spends the code, so it can never be used twice.
  const row = await one(env, "DELETE FROM pairing WHERE hash = ? AND expires_at >= ? RETURNING email, created_by, only_sub", await pairKey(b.code), now);
  if (!row) {
    await env.REQS.put(rlKey, String(fails + 1), { expirationTtl: 3600 });
    return json({ error: "That code is wrong or has expired. Ask for a new one." }, 403);
  }
  if ((await activeDeviceCount(env, row.email)) >= MAX_DEVICES_PER_EMAIL)
    return json({ error: `${row.email} already has ${MAX_DEVICES_PER_EMAIL} paired devices. Remove one first.` }, 409);
  const token = "sirt_" + b64url(crypto.getRandomValues(new Uint8Array(32)));
  const id = randHex(12);
  const name = clean(b.name, 60) || "Device";
  const platform = clean(b.platform, 20) || "unknown";
  const only = row.only_sub || null;
  await run(env, `INSERT INTO admin_devices (id, email, name, platform, token_hash, created_at, last_seen, revoked, paired_by, only_sub)
      VALUES (?, ?, ?, ?, ?, ?, ?, 0, ?, ?)`, id, row.email, name, platform, await sha256(token), now, now, row.created_by, only);
  await audit(env, row.email, only, "Device paired", `${name} (${platform}); code made by ${row.created_by}${only ? `; for server ${only} only` : ""}`);
  try {
    await sendMail(env, [row.email], "A new device was paired with your SI Remote account",
      mailShell(`<h2 style="margin:0 0 12px;font-size:20px">New device paired</h2>
        <p><b>${esc(name)}</b> (${esc(platform)}) was just paired with your SI Remote admin account using a code made by ${esc(row.created_by)}.${only ? " It can open one server only." : ""}</p>
        <p>If this was not you, open the SI Remote console, go to <b>Devices</b> and remove it.</p>`));
  } catch (e) { console.error("pairing notice", e); }
  const onlyAll = only ? only.split(",") : [];   // 2.9: one server (only) or several (onlyList)
  return json({ token, deviceId: id, email: row.email, role: isSuper(row.email) ? "super" : "admin", superAdmins: SUPER_ADMINS, base: env.BASE_URL,
    only: onlyAll.length === 1 ? onlyAll[0] : null, onlyList: onlyAll.length > 1 ? onlyAll : null });
}

async function liveDevice(env, d) {
  if (!d) return null;
  const now = Date.now();
  if (now - (d.last_seen || d.created_at) > DEVICE_IDLE_MS) {
    await run(env, "UPDATE admin_devices SET revoked = 1 WHERE id = ?", d.id);
    return null;
  }
  if (now - (d.last_seen || 0) > 600_000) await run(env, "UPDATE admin_devices SET last_seen = ? WHERE id = ?", now, d.id);
  return d;
}

/** Device row for "Authorization: Bearer sirt_…", or null. */
async function authBearer(request, env) {
  const m = /^Bearer (\S+)$/.exec(request.headers.get("Authorization") || "");
  if (!m || !TOKEN_RE.test(m[1])) return null;
  return liveDevice(env, await one(env, "SELECT * FROM admin_devices WHERE token_hash = ? AND revoked = 0", await sha256(m[1])));
}

function cookieValue(request, name) {
  for (const part of (request.headers.get("Cookie") || "").split(";")) {
    const i = part.indexOf("=");
    if (i > 0 && part.slice(0, i).trim() === name) return part.slice(i + 1).trim();
  }
  return null;
}

/** Device row (plus the session's hash) for a portal browser session, or null. */
async function authPortal(request, env) {
  const sid = cookieValue(request, PORTAL_COOKIE);
  if (!sid || !SESSION_RE.test(sid)) return null;
  const hash = await sha256(sid);
  const d = await one(env, `SELECT d.* FROM portal_sessions s JOIN admin_devices d ON d.id = s.device_id
      WHERE s.hash = ? AND s.expires_at > ? AND d.revoked = 0`, hash, Date.now());
  const live = await liveDevice(env, d);
  return live ? { ...live, sessionHash: hash } : null;
}

function safeNext(next) {
  return typeof next === "string" && /^\/a\/[A-Za-z0-9\-_./?=&%#]*$/.test(next) && !next.includes("//") ? next : "/a/";
}

/** GET /a/login?t=…: spends a one-time ticket, starts a browser session, goes to the page the ticket was made for. */
async function portalLogin(env, url) {
  const t = url.searchParams.get("t") || "";
  const row = await one(env, "DELETE FROM portal_tickets WHERE hash = ? AND expires_at >= ? RETURNING device_id, next", await sha256("tk:" + t), Date.now());
  if (!row) return htmlPage("Link expired", "<p>This sign-in link has expired or was already used. Open it again from SI Remote.</p>", 403);
  const sid = b64url(crypto.getRandomValues(new Uint8Array(32)));
  const now = Date.now();
  await run(env, "INSERT INTO portal_sessions (hash, device_id, created_at, expires_at) VALUES (?, ?, ?, ?)", await sha256(sid), row.device_id, now, now + PORTAL_SESSION_MS);
  return new Response(null, {
    status: 302,
    headers: {
      Location: safeNext(row.next), "Cache-Control": "no-store", "Referrer-Policy": "no-referrer",
      "Set-Cookie": `${PORTAL_COOKIE}=${sid}; Path=/a; Max-Age=${PORTAL_SESSION_MS / 1000}; HttpOnly; Secure; SameSite=Strict`,
    },
  });
}

async function revokeDevice(env, d, actor) {
  await run(env, "UPDATE admin_devices SET revoked = 1 WHERE id = ?", d.id);
  await run(env, "DELETE FROM portal_sessions WHERE device_id = ?", d.id);
  await audit(env, actor, null, "Device removed", `${d.name} (${d.platform}) of ${d.email}`);
  await permLog(env, actor, "admin-device", "removed", d.email, `${d.name} (${d.platform})`, { sub: d.only_sub && !d.only_sub.includes(",") ? d.only_sub : null,
    before: { device: d.name, platform: d.platform, pairedBy: d.paired_by || "", since: d.created_at, lastSeen: d.last_seen, servers: d.only_sub ? d.only_sub.split(",") : "all" } });
}

function publicDevice(d, currentId) {
  return {
    id: d.id, email: d.email, name: d.name, platform: d.platform, createdAt: d.created_at, lastSeen: d.last_seen,
    pairedBy: d.paired_by, current: d.id === currentId,
    only: d.only_sub && !d.only_sub.includes(",") ? d.only_sub : null,   // 2.4: the one server this device is limited to (null = every server the person may see)
    onlyList: d.only_sub && d.only_sub.includes(",") ? d.only_sub.split(",") : null,   // 2.9: …or the several servers
  };
}

// ───────────────────────── Console API additions (used by every way of signing in) ─────────────────────────

/** Routes that are not about one server. Returns a Response, or null when the path is not one of these. */
async function adminRoutes(request, env, who, path, method, body, ctx) {
  const superAdmin = isSuper(who);
  let m;

  if (path === "/pair/new" && method === "POST") {
    const target = String(body.email || who).trim().toLowerCase();
    if (target !== who) {
      if (!superAdmin) return json({ error: "Only super-admins can make a code for someone else." }, 403);
      if (!EMAIL_RE.test(target)) return json({ error: "Enter a valid email address." }, 400);
      if (!isSuper(target) && !(await one(env, "SELECT 1 AS x FROM admins WHERE email = ?", target)) && !(await one(env, "SELECT 1 AS x FROM org_admins WHERE email = ?", target)))
        return json({ error: "That email is not an admin of any server or organisation yet. Add it first." }, 400);
    }
    // 2.4: optional `sub` — the device paired with this code is limited to that one server. Only the main administrator chooses it.
    // A device that is itself locked to a server can only make codes locked to the same server.
    // 2.9: `subs` — several servers (the device sees just those); `sub` — one, as in 2.4
    let wanted = Array.isArray(body.subs) ? [...new Set(body.subs.map(String).filter(Boolean))]
      : body.sub === undefined || body.sub === null || body.sub === "" ? [] : [String(body.sub)];
    if (ctx.only || ctx.onlyList) {
      const mine = ctx.only ? [ctx.only] : ctx.onlyList;
      if (wanted.some((x) => !mine.includes(x))) return json({ error: "This device is set up for some servers only." }, 403);
      if (!wanted.length) wanted = mine;
    }
    if (wanted.length > 50) return json({ error: "Choose up to 50 servers." }, 400);
    for (const x of wanted) {
      if (!superAdmin && !ctx.only && !ctx.onlyList) return json({ error: "Only super-admins can make a code for chosen servers." }, 403);
      if (!new RegExp(`^${SUB_RE}$`).test(x)) return json({ error: "Choose a server from the list." }, 400);
      if (!(await one(env, "SELECT 1 AS x FROM servers WHERE sub = ? AND is_local = 0", x))) return json({ error: "That server is not on the list." }, 404);
      if (!isSuper(target) && !(await one(env, "SELECT 1 AS x FROM admins WHERE sub = ? AND email = ?", x, target)))
        return json({ error: "That admin is not on that server. Add them to it first." }, 400);
    }
    const onlySub = wanted.length ? wanted.join(",") : null;
    const r = await createPairCode(env, target, who, onlySub);
    await audit(env, who, wanted.length === 1 ? wanted[0] : null, "Pairing code made", `for ${target}${wanted.length ? `, server${wanted.length > 1 ? "s" : ""} ${wanted.join(", ")} only` : ""}`);
    return json({ ...r, only: wanted.length === 1 ? wanted[0] : null, onlyList: wanted.length > 1 ? wanted : null });
  }

  if (path === "/devices" && method === "GET") {
    const everyone = superAdmin && !ctx.only && ctx.url && ctx.url.searchParams.get("all") === "1";
    const rows = everyone
      ? await all(env, "SELECT * FROM admin_devices WHERE revoked = 0 ORDER BY email, created_at")
      : await all(env, "SELECT * FROM admin_devices WHERE email = ? AND revoked = 0 ORDER BY created_at", who);
    return json(rows.map((d) => publicDevice(d, ctx.device ? ctx.device.id : null)));
  }

  if ((m = path.match(/^\/devices\/([0-9a-f]{24})\/revoke$/)) && method === "POST") {
    const d = await one(env, "SELECT * FROM admin_devices WHERE id = ? AND revoked = 0", m[1]);
    if (!d || (d.email !== who && (!superAdmin || ctx.only))) return json({ error: "Device not found." }, 404);
    await revokeDevice(env, d, who);
    return json({ ok: true });
  }

  // "Sign out": a browser session just ends; an app unpairs itself.
  if (path === "/logout" && method === "POST") {
    if (ctx.via === "portal" && ctx.device) {
      await run(env, "DELETE FROM portal_sessions WHERE hash = ?", ctx.device.sessionHash);
      return json({ ok: true });
    }
    if (ctx.via === "bearer" && ctx.device) {
      await revokeDevice(env, ctx.device, who);
      return json({ ok: true });
    }
    return json({ error: "Not signed in with a paired device." }, 400);
  }

  if (path === "/ticket" && method === "POST") {
    if (ctx.via !== "bearer" || !ctx.device) return json({ error: "Open the portal from a paired device." }, 400);
    const t = b64url(crypto.getRandomValues(new Uint8Array(24)));
    const now = Date.now();
    await run(env, "DELETE FROM portal_tickets WHERE expires_at < ?", now);
    await run(env, "INSERT INTO portal_tickets (hash, device_id, expires_at, next) VALUES (?, ?, ?, ?)",
      await sha256("tk:" + t), ctx.device.id, now + PORTAL_TICKET_TTL_MS, safeNext(body.next));
    return json({ url: `${env.BASE_URL}/a/login?t=${t}`, expiresIn: PORTAL_TICKET_TTL_MS / 1000 });
  }

  if ((m = path.match(new RegExp(`^/approve/${ID_RE}$`)))) {
    if (!superAdmin) return json({ error: "Only super-admins can approve new servers." }, 403);
    const id = m[1];
    if (method === "GET") {
      const rec = await getRec(env, id);
      if (!rec) return json({ error: "That request has expired." }, 404);
      return json({
        id: rec.id, status: rec.status, label: rec.label, computer: rec.computer, ip: rec.ip, port: rec.port, name: rec.name,
        monitor: !!rec.monitorPort, created: rec.created, triesLeft: CODE_ATTEMPTS - (rec.codeTries || 0), approvedBy: rec.approvedBy || null,
        hostname: rec.hostname || null, error: rec.error || null,
      });
    }
    if (method === "POST") {
      // 2.5: the approval dialog may name the client, the start date and the billing cycle (all optional; checked before the code is tried)
      let account = null;
      if (String(body.action || "") === "approve") {
        const a = parseAccount(body, { requireSomething: false });
        if (a.error) return json({ error: a.error }, 400);
        account = a.value;
      }
      const r = await decideRequest(env, id, who, String(body.action || ""), body.code, account);
      switch (r.outcome) {
        case "expired": return json({ error: "That request has expired." }, 404);
        case "notpending": return json({ error: `That request is already ${r.rec.status}.` }, 409);
        case "badaction": return json({ error: "Unknown action." }, 400);
        case "rejected": return json({ ok: true, status: "rejected" });
        case "blocked": return json({ error: `The code was wrong ${CODE_ATTEMPTS} times, so the request was rejected. Run Server Setup again.`, status: "rejected" }, 403);
        case "badcode": return json({ error: "That code does not match the one on the server screen.", triesLeft: r.left }, 403);
        case "failed": return json({ error: r.rec.error || "Setup failed.", status: "failed" }, 500);
        default: return json({ ok: true, status: "approved", hostname: r.rec.hostname });
      }
    }
  }
  return null;
}

// ───────────────────────── Web portal (/a) ─────────────────────────

/** Everything under /a: sign-in by ticket, the portal page, its API and the relayed dashboards. */
async function portalRoute(request, env, url) {
  const path = url.pathname, method = request.method;
  if (path === "/a/login" && method === "GET") return await portalLogin(env, url);
  const device = await authPortal(request, env);
  if (!device) {
    if (path.startsWith("/a/api/")) return json({ error: "Your session has ended. Open the portal again from SI Remote." }, 401);
    return htmlPage("Sign-in needed", "<p>Open this page from the SI Remote app or program, which signs you in.</p>", 403);
  }
  if (path === "/a") return new Response(null, { status: 302, headers: { Location: "/a/" } });
  if (path === "/a/" && method === "GET") return consolePage("portal");
  if (path.startsWith("/a/api/"))
    return await consoleApi(request, env, device.email, path.slice("/a/api".length), method, { via: "portal", device, url });
  return new Response("Not found", { status: 404 });
}

/** The admin window (one page for the browser console, the Windows program and the phone app). The page shows everything through the API. */
function consolePage(mode) {
  const portal = mode === "portal";
  return new Response(PORTAL_HTML
    .replaceAll("__API_BASE__", portal ? "/a/api" : "/console/api")
    .replaceAll("__MODE__", mode)
    .replaceAll("__VERSION__", WORKER_VERSION), { headers: pageHeaders() });
}

function relayAvailable(s) {
  return !s.legacy && !!s.monitor_hostname && versionAtLeast(s.version, RELAY_MIN_VERSION);
}

function safeSearch(url) {
  const q = url ? url.search.replace(/^\?/, "") : "";
  if (q.length > 300 || !/^[A-Za-z0-9=&._%+~!*'()\-]*$/.test(q)) throw new HttpError(400, "Bad request.");
  return q;
}

// ───────────────────────── Relay between admins and each server's monitor ─────────────────────────

/** The server's monitor answers every 2 seconds for the next few minutes. With pcs, its PCs also report every 15 seconds meanwhile. */
async function heat(env, sub, now, pcs = false) {
  const until = now + HOT_WINDOW_MS;
  await run(env,
    `INSERT INTO relay_hot (sub, until_at, pcs_until) VALUES (?, ?, ?) ON CONFLICT(sub) DO UPDATE SET until_at = excluded.until_at${pcs ? ", pcs_until = excluded.pcs_until" : ""}`,
    sub, until, pcs ? until : null);
}

async function gunzip(b64text) {
  const stream = new Blob([b64decode(b64text)]).stream().pipeThrough(new DecompressionStream("gzip"));
  return new Uint8Array(await new Response(stream).arrayBuffer());
}

async function relayResponse(r) {
  const bytes = r.enc === "gzip" ? await gunzip(r.result) : b64decode(r.result || "");
  const headers = { "Content-Type": r.ctype || "application/json; charset=utf-8", "Cache-Control": "no-store" };
  if (r.cd) headers["Content-Disposition"] = r.cd;
  return new Response(bytes, { status: r.status || 200, headers });
}

/** Queues a dashboard request for the server's monitor and waits for its answer. */
async function relayCall(env, { s, who, role, method, path, search, bodyText }) {
  if (s.legacy || !s.monitor_hostname) throw new HttpError(409, "This server has no usage monitor installed.");
  if (!versionAtLeast(s.version, RELAY_MIN_VERSION))
    throw new HttpError(409, `This server runs SI Remote ${s.version || "1.x"}. Run the new Server Setup on it and choose Update to manage it from here.`);
  if (method === "GET" ? RELAY_GET[path] === undefined : method !== "POST" || !RELAY_POST.has(path)) throw new HttpError(404, "Not found.");
  if (RELAY_ONLY_16.has(path) && !versionAtLeast(s.version, RELAY_NEW_VERSION))
    throw new HttpError(409, `This server runs SI Remote ${s.version || "1.x"}. Update it to ${RELAY_NEW_VERSION} to use this.`);
  if (RELAY_ONLY_19.has(path) && !versionAtLeast(s.version, RELAY_NEWER_VERSION))
    throw new HttpError(409, `This server runs SI Remote ${s.version || "1.x"}. Update it to ${RELAY_NEWER_VERSION} to use this.`);
  if (RELAY_ONLY_20.has(path) && !versionAtLeast(s.version, RELAY_DIRECT_VERSION))
    throw new HttpError(409, `This server runs SI Remote ${s.version || "1.x"}. Update it to ${RELAY_DIRECT_VERSION} to use this.`);
  if (RELAY_ONLY_21.has(path) && !versionAtLeast(s.version, RELAY_SECURITY_VERSION))
    throw new HttpError(409, `This server runs SI Remote ${s.version || "1.x"}. Update it to ${RELAY_SECURITY_VERSION} to use this.`);
  if (RELAY_ONLY_22.has(path) && !versionAtLeast(s.version, RELAY_QUOTA_VERSION))
    throw new HttpError(409, `This server runs SI Remote ${s.version || "1.x"}. Update it to ${RELAY_QUOTA_VERSION} to use this.`);
  if (RELAY_ONLY_26.has(path) && !versionAtLeast(s.version, RELAY_DEVICE_VERSION))
    throw new HttpError(409, `This server runs SI Remote ${s.version || "1.x"}. Update it to ${RELAY_DEVICE_VERSION} to use this.`);
  if (RELAY_ONLY_29.has(path) && !versionAtLeast(s.version, RELAY_PROC_VERSION))
    throw new HttpError(409, `This server runs SI Remote ${s.version || "1.x"}. Update it to ${RELAY_PROC_VERSION} to use this.`);
  if (RELAY_ONLY_26_ADMIN.has(path) && !versionAtLeast(s.version, RELAY_ADMIN_VERSION))
    throw new HttpError(409, `This server runs SI Remote ${s.version || "1.x"}. Update it to ${RELAY_ADMIN_VERSION} to use this.`);
  if (path === RELAY_SHARE_PATH && !versionAtLeast(s.version, RELAY_SHARE_VERSION))   // 2.6 (FILES+PRINT)
    throw new HttpError(409, `This server runs SI Remote ${s.version || "1.x"}. Update it to ${RELAY_SHARE_VERSION} to use this.`);
  if (path === "/api/find" && !versionAtLeast(s.version, RELAY_FIND_VERSION))
    throw new HttpError(409, `This server runs SI Remote ${s.version || "1.x"}. Update it to ${RELAY_FIND_VERSION} to search it.`);
  if (RELAY_SUPER_SEE.has(path) && role !== "super") throw new HttpError(403, "Only the main administrator can see this.");
  if (((method === "POST" && RELAY_SUPER_DO.has(path)) || (method === "GET" && path === "/api/backup")) && role !== "super")
    throw new HttpError(403, "Only the main administrator can do this.");
  if (bodyText.length > 64_000) throw new HttpError(413, "Too large.");
  const now = Date.now();
  const read = "SELECT status, ctype, enc, result, cd FROM relay";
  const ttl = method === "GET" ? RELAY_GET[path] : 0;
  const ckey = ttl > 0 ? `${path}?${search}#${path === "/api/live" ? who : role}` : null;
  if (ckey) {
    const hit = await one(env, `${read} WHERE sub = ? AND ckey = ? AND done_at > ? AND status = 200 ORDER BY done_at DESC LIMIT 1`, s.sub, ckey, now - ttl * 1000);
    if (hit) return relayResponse(hit);
  }
  // A change of rules makes anything remembered about rules and live state out of date.
  if (method === "POST") await run(env, "UPDATE relay SET ckey = NULL WHERE sub = ? AND ckey IS NOT NULL AND done_at IS NOT NULL", s.sub);
  const id = randHex(12);
  await run(env, "INSERT INTO relay (id, sub, ckey, method, path, query, body, who, role, created_at) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?)",
    id, s.sub, ckey, method, path, search, bodyText || null, who, role, now);
  await heat(env, s.sub, now);

  const waitMs = parseInt(env.RELAY_WAIT_MS || "28000", 10), stepMs = parseInt(env.RELAY_STEP_MS || "700", 10);
  const t0 = Date.now();
  while (Date.now() - t0 < waitMs) {
    await sleep(Date.now() - t0 < 6000 ? stepMs : stepMs * 2);
    const r = await one(env, `${read} WHERE id = ? AND done_at IS NOT NULL`, id);
    if (r) {
      const response = await relayResponse(r);
      if (method === "POST" || RELAY_SENSITIVE.has(path)) await run(env, "UPDATE relay SET body = NULL, result = NULL WHERE id = ?", id);
      return response;
    }
  }
  await run(env, "UPDATE relay SET taken_at = -1 WHERE id = ? AND taken_at IS NULL", id);
  if (method === "POST" || RELAY_SENSITIVE.has(path)) await run(env, "UPDATE relay SET body = NULL WHERE id = ?", id);
  throw new HttpError(504, "The server did not answer in time. It may be switched off, offline or busy. Try again in a moment.");
}

function idleSeconds(env) {
  const n = parseInt(env.POLL_IDLE_SECONDS || "20", 10);
  return Math.min(300, Math.max(5, Number.isFinite(n) ? n : 20));
}

/** POST /api/agent/poll: the monitor asks for dashboard requests. Idle polls only read the database. */
async function agentPoll(request, env) {
  const s = await agentServer(request, env);
  if (!s) return json({ error: "unknown_server" }, 403);
  let b = {};
  try { b = await request.json(); } catch { /* an empty poll is fine */ }
  const now = Date.now();
  const version = clean(b.version, 20);
  if (version && version !== s.version) await run(env, "UPDATE servers SET version = ? WHERE sub = ?", version, s.sub);
  const rows = await all(env, `SELECT id, method, path, query, body, who, role FROM relay
      WHERE sub = ? AND taken_at IS NULL AND done_at IS NULL AND created_at > ? ORDER BY created_at LIMIT 8`, s.sub, now - 60_000);
  if (rows.length)
    await env.DB.batch(rows.map((r) => env.DB.prepare("UPDATE relay SET taken_at = ?, body = NULL WHERE id = ? AND taken_at IS NULL").bind(now, r.id)));
  let hot = rows.length > 0;
  if (!hot) {
    const h = await one(env, "SELECT until_at FROM relay_hot WHERE sub = ?", s.sub);
    hot = !!h && h.until_at > now;
  }
  return json({
    next: hot ? HOT_POLL_SECONDS : idleSeconds(env),
    directMode: s.link_mode === "direct" ? "direct" : "tunnel", directRev: s.direct_rev || 0,
    reqs: rows.map((r) => ({ id: r.id, method: r.method, path: r.path, query: r.query || "", body: r.body, who: r.who, role: r.role })),
    ...(s.install_now === 1 ? { report: true } : {}),
    ...(await attackersMark(env).catch(() => ({}))),   // 4.13: attRev / attEpoch of the shared attacker list   // 2.7: "Update now" is waiting: the monitor sends its report (heartbeat) soon to pick it up
  });
}

/** POST /api/agent/relay-result: the monitor hands back the answer to one request. */
async function agentRelayResult(request, env) {
  const s = await agentServer(request, env);
  if (!s) return json({ error: "unknown_server" }, 403);
  let b;
  try { b = await request.json(); } catch { return json({ error: "bad_json" }, 400); }
  const id = String(b.id || "");
  const row = await one(env, "SELECT id FROM relay WHERE id = ? AND sub = ? AND done_at IS NULL", id, s.sub);
  if (!row) return json({ error: "unknown_request" }, 404);
  const result = String(b.body || "");
  if (result.length > RELAY_MAX_RESULT) return json({ error: "too_large" }, 413);
  const status = Number.isInteger(b.status) && b.status >= 100 && b.status <= 599 ? b.status : 502;
  const ctype = ["application/json; charset=utf-8", "text/csv; charset=utf-8", "text/plain; charset=utf-8", "text/html; charset=utf-8"].includes(b.type)
    ? b.type : "application/json; charset=utf-8";
  const cd = typeof b.cd === "string" && /^attachment; filename="[\w .\-]{1,120}"$/.test(b.cd) ? b.cd : null;
  await run(env, "UPDATE relay SET done_at = ?, status = ?, ctype = ?, enc = ?, result = ?, cd = ? WHERE id = ?",
    Date.now(), status, ctype, b.enc === "gzip" ? "gzip" : null, result, cd, id);
  return json({ ok: true });
}

/** POST /api/agent/tunnel-token: lets a server that is being updated fetch its own tunnel key again. */
async function agentTunnelToken(request, env) {
  const s = await agentServer(request, env);
  if (!s) return json({ error: "unknown_server" }, 403);
  if (s.link_mode === "direct") return json({ error: "direct" }, 409);
  if (!s.tunnel_id || s.legacy) return json({ error: "no_tunnel" }, 404);
  const tok = await cf(env, `/accounts/${env.ACCOUNT_ID}/cfd_tunnel/${s.tunnel_id}/token`);
  await audit(env, "server", s.sub, "Connection key re-issued", "To the server itself, while updating it");
  return json({ token: tok.result });
}

// ───────────────────────── 1.6: several PCs at once, and the check before Remote Desktop is closed ─────────────────────────

const PCS_BATCH_MAX = 300;
const PCS_REMOVE_MAX = 30;      // each removed PC costs a call to the access service; keep one request well under the platform's limit
const USB_WORDS = { allow: "Allow", ro: "Read only", block: "Block" };

// 2.2: the hotkey of the PC program, chosen per PC by the admin. Same rules as HotkeySpec.TryParse (C#) and the page.
const HOTKEY_DEFAULT = "Ctrl+Alt+Q";
const HOTKEY_ERROR = "Use Ctrl or Alt plus a letter, digit or F1\u2013F12, for example Ctrl+Alt+Q.";
/** The hotkey in its canonical form (modifiers in the order Ctrl, Alt, Shift, Win, then the key), or null when it is not allowed. */
function validHotkey(text) {
  if (typeof text !== "string" || text.length > 60) return null;
  const parts = text.replace(/\s+/g, "").split("+");
  if (parts.length < 2 || parts.length > 5) return null;
  const key = parts[parts.length - 1].toUpperCase();
  if (!/^([A-Z0-9]|F([1-9]|1[0-2]))$/.test(key)) return null;
  const mods = new Set();
  for (const m of parts.slice(0, -1)) {
    const name = { ctrl: "Ctrl", alt: "Alt", shift: "Shift", win: "Win" }[m.toLowerCase()];
    if (!name || mods.has(name)) return null;
    mods.add(name);
  }
  if (!mods.has("Ctrl") && !mods.has("Alt")) return null;
  if (mods.has("Win") && key === "L") return null;
  if (mods.size === 1 && mods.has("Ctrl") && "CVXZAS".includes(key) && key.length === 1) return null;
  if (mods.size === 1 && mods.has("Alt") && key === "F4") return null;
  return ["Ctrl", "Alt", "Shift", "Win"].filter((m) => mods.has(m)).concat([key]).join("+");
}

/** POST /server/<sub>/pcs/batch  { ids:[…], action:"block|unblock|remove|usb", mode?:"allow|ro|block" }  →  { ok, changed } */
async function pcsBatch(env, s, who, body) {
  const sub = s.sub;
  const action = String(body.action || "");
  if (!["block", "unblock", "remove", "usb", "hotkey"].includes(action)) throw new HttpError(400, "Choose what to do with the PCs.");
  const ids = Array.isArray(body.ids) ? [...new Set(body.ids.map((x) => String(x)))] : [];
  if (!ids.length) throw new HttpError(400, "Choose at least one PC.");
  if (ids.length > PCS_BATCH_MAX || !ids.every((x) => /^[0-9a-f]{24}$/.test(x))) throw new HttpError(400, "That list of PCs is not valid.");
  const mode = String(body.mode || "");
  if (action === "usb" && !USB_MODES.includes(mode)) throw new HttpError(400, "Choose Allow, Read only or Block for the USB drives.");
  const hotkey = action === "hotkey" ? validHotkey(body.hotkey) : null;
  if (action === "hotkey" && !hotkey) throw new HttpError(400, HOTKEY_ERROR);
  if (action === "remove" && ids.length > PCS_REMOVE_MAX) throw new HttpError(400, `Remove up to ${PCS_REMOVE_MAX} PCs at a time.`);

  // Only PCs of this server count (the database allows 100 values per query, so ask in pieces).
  const rows = [];
  for (let i = 0; i < ids.length; i += 80) {
    const part = ids.slice(i, i + 80);
    rows.push(...await all(env, `SELECT * FROM devices WHERE sub = ? AND id IN (${part.map(() => "?").join(",")})`, sub, ...part));
  }
  if (!rows.length) throw new HttpError(404, "Those PCs were not found.");
  rows.sort((a, b) => String(a.pc_name).localeCompare(String(b.pc_name), "en", { numeric: true, sensitivity: "base" }));   // log lines list PCs in name order
  const names = (list) => list.map((d) => d.pc_name).slice(0, 12).join(", ") + (list.length > 12 ? ` and ${list.length - 12} more` : "");
  const inList = (list) => `(${list.map(() => "?").join(",")})`;
  const pieces = (list) => { const out = []; for (let i = 0; i < list.length; i += 80) out.push(list.slice(i, i + 80)); return out; };

  if (action === "block" || action === "unblock") {
    const status = action === "block" ? "blocked" : "active";
    const todo = rows.filter((d) => d.status !== status);
    for (const part of pieces(todo))
      await run(env, `UPDATE devices SET status = ?, changed_by = ? WHERE sub = ? AND id IN ${inList(part)}`, status, who, sub, ...part.map((d) => d.id));
    if (todo.length) {
      await syncDevicePolicy(env, sub);
      if (todo.some((d) => d.cert_fp)) await bumpDirectRev(env, sub);
      await audit(env, who, sub, status === "blocked" ? "PCs blocked" : "PCs unblocked", names(todo));
    }
    return { ok: true, changed: todo.length };
  }

  if (action === "usb") {
    const todo = rows.filter((d) => d.usb !== mode);
    for (const part of pieces(todo))
      await run(env, `UPDATE devices SET usb = ? WHERE sub = ? AND id IN ${inList(part)}`, mode, sub, ...part.map((d) => d.id));
    if (todo.length) {
      await heat(env, sub, Date.now(), true);   // the PCs report in every 15 seconds for the next few minutes, so the change arrives quickly
      await audit(env, who, sub, "USB drives set", `${USB_WORDS[mode]}: ${names(todo)}`);
    }
    return { ok: true, changed: todo.length };
  }

  if (action === "hotkey") {
    const todo = rows.filter((d) => d.hotkey !== hotkey);
    for (const part of pieces(todo))
      await run(env, `UPDATE devices SET hotkey = ? WHERE sub = ? AND id IN ${inList(part)}`, hotkey, sub, ...part.map((d) => d.id));
    if (todo.length) {
      await heat(env, sub, Date.now(), true);
      for (const d of todo) await audit(env, who, sub, "Hotkey set", `Hotkey of PC ${d.pc_name} set to ${hotkey}`);
    }
    return { ok: true, changed: todo.length, hotkey };
  }

  // remove: delete the rows, rewrite the sign-in policy once, then drop the PCs' keys (best effort, in parallel)
  for (const part of pieces(rows)) await run(env, `DELETE FROM devices WHERE sub = ? AND id IN ${inList(part)}`, sub, ...part.map((d) => d.id));
  await syncDevicePolicy(env, sub);
  await Promise.all(rows.filter((d) => d.token_id).map((d) => cf(env, `/accounts/${env.ACCOUNT_ID}/access/service_tokens/${d.token_id}`, "DELETE").catch((e) => console.error("token delete", e))));
  if (rows.some((d) => d.cert_fp)) await bumpDirectRev(env, sub);
  await audit(env, who, sub, "PCs removed", `${names(rows)} (removed in the admin window)`);
  return { ok: true, changed: rows.length };
}

/**
 * 2.4.2: POST /server/<sub>/link-check with { probe: true } on a direct server — "Check from outside". Opens a plain TCP connection from this service to the
 * address and port PCs use and closes it at once (the listener expects TLS; it counts a connection that sends nothing and closes within a second as a probe,
 * not as a failed handshake). Answer { ok: true, reachable, ms, host, port, text } — ok says the check ran, reachable says what it found.
 */
const PROBE_TIMEOUT_MS = 5000;
async function linkProbe(env, s) {
  const host = directAddress(s), port = s.direct_port || 443;
  if (!host) return { ok: true, reachable: false, ms: 0, host: "", port, text: "Not reachable: this server has no address yet. It reports one with its next check-in." };
  const t0 = Date.now();
  const reachable = await tcpReachable(host, port, PROBE_TIMEOUT_MS);
  const ms = Date.now() - t0;
  const text = reachable ? "Reachable from the internet."
    : `Not reachable: nothing answered on ${host} port ${port} within ${Math.round(PROBE_TIMEOUT_MS / 1000)} seconds. Allow TCP ${port} at your hosting provider or router.`;
  return { ok: true, reachable, ms, host, port, text };
}

/** True when a TCP connection to host:port opens within the time. The connection is closed as soon as it is open; nothing is sent. */
async function tcpReachable(host, port, timeoutMs) {
  const open = globalThis.__sirConnect || connect;
  let socket = null, timer = null;
  try {
    socket = open({ hostname: host, port }, { secureTransport: "off", allowHalfOpen: false });
    const timeout = new Promise((_, reject) => { timer = setTimeout(() => reject(new Error("timeout")), timeoutMs); });
    await Promise.race([socket.opened, timeout]);
    return true;
  } catch (e) {
    console.error("link probe", host, port, e && e.message ? e.message : e);
    return false;
  } finally {
    if (timer) clearTimeout(timer);
    if (socket) { try { await Promise.race([socket.close(), new Promise((r) => setTimeout(r, 1000))]); } catch { /* never opened */ } }
  }
}

/**
 * POST /server/<sub>/link-check: what can be checked from here before Remote Desktop is closed on the server.
 * The server itself checks its own side (link running, loopback handshake). Texts never name the provider.
 */
async function linkCheck(env, s) {
  if (s.link_mode === "direct") {
    const st = linkSummary(s);
    const fresh = st.reportedAt && Date.now() - st.reportedAt < 15 * 60 * 1000;
    const steps = [
      st.listening === true && fresh ? { ok: true, text: `The direct link is listening on port ${st.port}` }
        : { ok: false, text: fresh ? "The direct link is not listening on the server" : "The server has not reported its direct link lately" },
      st.serverFp ? { ok: true, text: "The server's identity is known to the PCs" } : { ok: false, text: "The server has not reported its identity yet" },
    ];
    return { ok: steps.every((x) => x.ok), steps };
  }
  const steps = [];
  const step = async (fn, good, missing, unknown) => {
    try {
      const text = await fn();
      steps.push(text ? { ok: true, text: typeof text === "string" ? text : good } : { ok: false, text: missing });
    } catch (e) {
      console.error("link check", e && e.message ? e.message : e);
      steps.push({ ok: false, text: /\(404\)/.test(String((e && e.message) || "")) ? missing : unknown });
    }
  };
  const acct = `/accounts/${env.ACCOUNT_ID}`;
  await step(async () => {
    if (!s.tunnel_id) return false;
    const t = (await cf(env, `${acct}/cfd_tunnel/${s.tunnel_id}`)).result || {};
    const n = Array.isArray(t.connections) ? t.connections.length : 0;
    return (t.status === "healthy" || t.status === "degraded") && n > 0 ? `The SI Remote link is connected (${n} ${n === 1 ? "connection" : "connections"})` : false;
  }, "", "The SI Remote link is not connected", "The SI Remote link could not be checked just now");
  await step(async () => {
    if (!s.hostname) return false;
    const r = await cf(env, `/zones/${env.ZONE_ID}/dns_records?name=${encodeURIComponent(s.hostname)}`);
    return Array.isArray(r.result) && r.result.length > 0;
  }, "The address of this server is in place", "The address of this server is missing", "The address of this server could not be checked just now");
  await step(async () => {
    if (!s.rdp_app_id) return false;
    await cf(env, `${acct}/access/apps/${s.rdp_app_id}`);
    return true;
  }, "The sign-in rules are in place", "The sign-in rules are missing", "The sign-in rules could not be checked just now");
  return { ok: steps.every((x) => x.ok), steps };
}

// ───────────────────────── 2.0: the direct link ─────────────────────────

const FP_RE = /^[0-9a-f]{64}$/;
const DIRECT_BAD_PORTS = new Set([80, 135, 139, 445, 5985, 5986]);
const DNS_NAME_RE = /^[A-Za-z0-9](?:[A-Za-z0-9.-]{0,251}[A-Za-z0-9])?$/;
const IPV4_RE = /^(?:25[0-5]|2[0-4]\d|1?\d?\d)(?:\.(?:25[0-5]|2[0-4]\d|1?\d?\d)){3}$/;
const IPV6_RE = /^[0-9A-Fa-f:.]{2,45}$/;

/** A certificate fingerprint as 64 lowercase hex digits, or null. */
function normFp(v) {
  const t = String(v ?? "").trim().toLowerCase();
  return FP_RE.test(t) ? t : null;
}
function validHost(h) {
  if (typeof h !== "string") return false;
  if (IPV4_RE.test(h)) return true;
  if (h.includes(":")) return IPV6_RE.test(h) && (h.match(/:/g) || []).length >= 2;
  return DNS_NAME_RE.test(h) && !h.includes("..") && !/^[0-9.]+$/.test(h);
}
/** The name or address PCs use to reach a direct server: the one an administrator set, else the address its own calls come from. */
function directAddress(s) {
  if (s.direct_host) return s.direct_host;
  return s.ip && s.ip !== "unknown" && validHost(s.ip) ? s.ip : null;
}
/** 4.5: the backup names of a server (up to 3, valid names only). */
function backupNames(s) {
  try {
    const v = s && s.direct_backup ? JSON.parse(s.direct_backup) : [];
    return Array.isArray(v) ? v.filter((x) => typeof x === "string" && validHost(x)).slice(0, 3) : [];
  } catch { return []; }
}
function directState(s) {
  try { const v = s.direct_state ? JSON.parse(s.direct_state) : null; return v && typeof v === "object" ? v : null; } catch { return null; }
}
/** What people (both roles) see about a server's link. */
function linkSummary(s) {
  const st = directState(s) || {};
  const direct = s.link_mode === "direct";
  return {
    mode: direct ? "direct" : "tunnel",
    host: direct ? directAddress(s) : null,
    hostCustom: s.direct_host || null,
    backup: direct ? backupNames(s) : [],
    port: direct ? (s.direct_port || 443) : null,
    serverFp: s.server_fp || null,
    listening: direct && typeof st.listening === "boolean" ? st.listening : null,
    sessions: direct && Number.isInteger(st.sessions) ? st.sessions : null,
    reportedAt: st.at || null,
  };
}
/** What a PC is told at enrolment and at every check-in. */
function linkFor(s) {
  if (s.link_mode === "direct")
    return { mode: "direct", host: directAddress(s), port: s.direct_port || 443, fp: s.server_fp || null, hostname: null, backup: backupNames(s) };
  return { mode: "tunnel", host: null, port: null, fp: null, hostname: s.hostname };
}

async function bumpDirectRev(env, sub) {
  await run(env, "UPDATE servers SET direct_rev = COALESCE(direct_rev, 0) + 1 WHERE sub = ?", sub);
}

/** A new key for the server in its current mode: SIRK2 for a direct server, SIRK1 otherwise. */
async function makeKeyFor(env, s, enrollSecret) {
  if (s.link_mode === "direct") {
    return makeClientKey(env, {
      v: 4, h: s.hostname, n: s.label, p: CLIENT_LOCAL_PORT, s: s.sub, e: enrollSecret,
      m: "direct", a: directAddress(s), q: s.direct_port || 443, f: s.server_fp || null,
    }, "SIRK2");
  }
  return makeClientKey(env, { v: 3, h: s.hostname, n: s.label, p: CLIENT_LOCAL_PORT, s: s.sub, e: enrollSecret });
}
/** Rewrites the stored client key in the server's current mode, keeping the same enrolment secret (older copies of the key stay valid). */
async function refreshStoredKey(env, sub) {
  try {
    const s = await one(env, "SELECT * FROM servers WHERE sub = ?", sub);
    if (!s || !s.enroll_key) return;
    const raw = b64urlDecode(s.enroll_key.slice(s.enroll_key.indexOf(".") + 1));
    const tag = s.enroll_key.startsWith("SIRK2.") ? "SIRK2" : "SIRK1";
    const k = await crypto.subtle.importKey("raw", b64decode(env.CLIENT_KEY), "AES-GCM", false, ["decrypt"]);
    const e = JSON.parse(dec(new Uint8Array(await crypto.subtle.decrypt({ name: "AES-GCM", iv: raw.subarray(0, 12), additionalData: enc(tag) }, k, raw.subarray(12))))).e;
    if (!e) return;
    const key = await makeKeyFor(env, s, e);
    if (key !== s.enroll_key) await run(env, "UPDATE servers SET enroll_key = ? WHERE sub = ?", key, sub);
  } catch (err) { console.error("key refresh", err && err.message ? err.message : err); }
}

/** A direct server asks for nothing at the provider: only a free name and placeholders for the key format. */
async function provisionDirect(env, rec) {
  let sub = null;
  if (rec.name) {
    if (!(await nameFree(env, rec.name, false))) throw new Error(`${rec.name} was taken after the request was sent. Run setup again with another name.`);
    sub = rec.name;
  } else {
    for (let i = 0; i < 6 && !sub; i++) {
      const cand = rand(SUB_FIRST, 1) + rand(SUB_REST, 4);
      if (await nameFree(env, cand, false)) sub = cand;
    }
  }
  if (!sub) throw new Error("Could not find a free name");
  return {
    subdomain: sub, hostname: `${sub}.${env.ZONE_NAME}`, tunnelName: null, tunnelId: null, tunnelToken: null,
    monitorHostname: rec.monitorPort ? `${sub}${MON_SUFFIX}.${env.ZONE_NAME}` : null, monitorAud: null, rdpAppId: null, monitorAppId: null,
  };
}

/** Gives one PC its own service key (the PC receives it in the answer to its check-in), replacing an earlier one. */
async function issueDeviceToken(env, s, d) {
  const acct = `/accounts/${env.ACCOUNT_ID}`;
  const name = `SI Remote ${s.sub} ${d.pc_name}`.slice(0, 100);
  const tok = await cf(env, `${acct}/access/service_tokens`, "POST", { name, duration: "87600h" })
    .catch(() => cf(env, `${acct}/access/service_tokens`, "POST", { name }));
  await run(env, "UPDATE devices SET token_id = ?, client_id = ? WHERE id = ?", tok.result.id, tok.result.client_id, d.id);
  if (d.token_id) await cf(env, `${acct}/access/service_tokens/${d.token_id}`, "DELETE").catch((e) => console.error("token delete", e));
  await syncDevicePolicy(env, s.sub);
  return { clientId: tok.result.client_id, clientSecret: tok.result.client_secret };
}

/** POST /api/agent/direct: the monitor reports its link and receives the mode, port, address and the PCs allowed to connect. */
async function agentDirect(request, env) {
  const s = await agentServer(request, env);
  if (!s) return json({ error: "unknown_server" }, 403);
  let b = {};
  try { const text = await request.text(); if (text.length > 4096) return json({ error: "too_large" }, 413); b = JSON.parse(text); } catch { /* keep empty */ }
  if (!b || typeof b !== "object" || Array.isArray(b)) b = {};
  const sets = [], args = [];
  const fp = normFp(b.serverFp);
  const fpChanged = !!fp && fp !== s.server_fp;
  if (fpChanged) { sets.push("server_fp = ?"); args.push(fp); }
  // A port the administrator changed on the server itself is adopted when the console has not changed anything since the monitor last looked.
  let port = s.direct_port || 443, rev = s.direct_rev || 0;
  const rp = Number.isInteger(b.port) ? b.port : 0;
  if (rp >= 1 && rp <= 65535 && rp !== port && b.revision === rev && portProblem(s, rp) === null) {
    port = rp; rev++; sets.push("direct_port = ?", "direct_rev = ?"); args.push(rp, rev);
  }
  const ver = clean(b.version, 20);
  if (ver && ver !== s.version) { sets.push("version = ?"); args.push(ver); }
  const state = JSON.stringify({
    listening: b.listening === true, sessions: Number.isInteger(b.sessions) && b.sessions >= 0 ? Math.min(b.sessions, 100000) : 0,
    port: rp >= 1 && rp <= 65535 ? rp : null, at: Date.now(),
  });
  sets.push("direct_state = ?"); args.push(state);
  await run(env, `UPDATE servers SET ${sets.join(", ")} WHERE sub = ?`, ...args, s.sub);
  if (fpChanged || port !== (s.direct_port || 443)) await refreshStoredKey(env, s.sub);
  const rows = await all(env, "SELECT cert_fp, pc_name, hw_json, rdp FROM devices WHERE sub = ? AND status = 'active' AND cert_fp IS NOT NULL ORDER BY cert_fp, enrolled_at", s.sub);
  // 2.1: what each PC is (id is null for a PC that has not reported its hardware yet); old monitors ignore it
  const seen = new Set(), devices = [], deviceInfo = [];
  for (const r of rows) {
    if (seen.has(r.cert_fp)) continue;
    seen.add(r.cert_fp);
    devices.push(r.cert_fp);
    const h = parseHw(r.hw_json);
    // 2.8: rdp false = managed only: a 2.8 server takes its check before the remote screen and its screenshots, but no Remote Desktop
    deviceInfo.push({ fp: r.cert_fp, id: h && h.id ? h.id : null, name: (h && h.name) || plainText(r.pc_name, 63), os: h ? h.os : "", model: h ? h.model : "", rdp: r.rdp !== 0 });
  }
  return json({
    mode: s.link_mode === "direct" ? "direct" : "tunnel", port, host: directAddress(s),
    devices, revision: rev, deviceInfo,
  });
}

function portProblem(s, port) {
  if (!Number.isInteger(port) || port < 1 || port > 65535) return "Enter a port between 1 and 65535.";
  if (port === s.port) return "That port is used by Remote Desktop itself. Choose another one.";
  if (DIRECT_BAD_PORTS.has(port)) return "That port is used by Windows. Choose another one, such as 443 or 8443.";
  return null;
}

/** POST /server/<sub>/link (main administrator)  { host?: string|null, port?: number }  →  { ok, link } */
async function linkSettingsRoute(env, s, who, role, body) {
  if (role !== "super") return json({ error: "Only the main administrator can do this." }, 403);
  const sets = [], args = [], notes = [];
  if (body.host !== undefined) {
    const h = body.host === null ? "" : String(body.host).trim();
    if (h && !validHost(h)) return json({ error: "Enter a name such as pcs.example.com or an address such as 203.0.113.5." }, 400);
    if ((h || null) !== (s.direct_host || null)) { sets.push("direct_host = ?"); args.push(h || null); notes.push(h ? `address set to ${h}` : "address back to the server's own"); }
  }
  if (body.port !== undefined) {
    const port = typeof body.port === "string" && /^\d{1,5}$/.test(body.port) ? parseInt(body.port, 10) : body.port;
    const bad = portProblem(s, port);
    if (bad) return json({ error: bad }, 400);
    if (port !== (s.direct_port || 443)) { sets.push("direct_port = ?"); args.push(port); notes.push(`port ${port}`); }
  }
  if (body.backup !== undefined) {
    // 4.5: up to 3 backup names (for example a sub-domain whose address follows whichever provider is up). Names only: an IP is the main address's job.
    const raw = body.backup === null ? [] : body.backup;
    if (!Array.isArray(raw)) return json({ error: "Backup names must be a list." }, 400);
    const list = [];
    for (const x of raw) {
      const n = String(x ?? "").trim().toLowerCase();
      if (!n) continue;
      if (!validHost(n) || IPV4_RE.test(n) || n.includes(":")) return json({ error: `“${n}” is not a name such as backup.example.com.` }, 400);
      if (n === String(s.direct_host || "").toLowerCase()) return json({ error: "A backup name must differ from the main address." }, 400);
      if (!list.includes(n)) list.push(n);
    }
    if (list.length > 3) return json({ error: "Up to 3 backup names." }, 400);
    if (JSON.stringify(list) !== JSON.stringify(backupNames(s))) { sets.push("direct_backup = ?"); args.push(list.length ? JSON.stringify(list) : null); notes.push(list.length ? `backup names ${list.join(", ")}` : "backup names removed"); }
  }
  if (body.host === undefined && body.port === undefined && body.backup === undefined) return json({ error: "Nothing to change." }, 400);
  if (sets.length) {
    sets.push("direct_rev = COALESCE(direct_rev, 0) + 1");
    await run(env, `UPDATE servers SET ${sets.join(", ")} WHERE sub = ?`, ...args, s.sub);
    await refreshStoredKey(env, s.sub);
    await audit(env, who, s.sub, "Direct link changed", notes.join(", "));
  }
  const fresh = await one(env, "SELECT * FROM servers WHERE sub = ?", s.sub);
  return json({ ok: true, link: linkSummary(fresh) });
}

/** POST /server/<sub>/link-mode (main administrator)  { mode: "direct"|"tunnel", removeTunnel?: boolean }  →  { ok, link, problems } */
async function linkModeRoute(env, s, who, role, body) {
  if (role !== "super") return json({ error: "Only the main administrator can do this." }, 403);
  const mode = body.mode;
  if (mode !== "direct" && mode !== "tunnel") return json({ error: "Choose Direct or the private connection." }, 400);
  if (s.legacy) return json({ error: "Old servers cannot change this. Run the new Server Setup on this server first." }, 400);
  const problems = [];
  if (mode === "direct") {
    if (!versionAtLeast(s.version, RELAY_DIRECT_VERSION))
      return json({ error: `This server runs SI Remote ${s.version || "1.x"}. Update it to ${RELAY_DIRECT_VERSION} to use this.` }, 409);
    await run(env, "UPDATE servers SET link_mode = 'direct', direct_rev = COALESCE(direct_rev, 0) + 1 WHERE sub = ?", s.sub);
    if (body.removeTunnel === true) {
      const fresh = await one(env, "SELECT * FROM servers WHERE sub = ?", s.sub);
      problems.push(...await removeTunnelResources(env, fresh));
    }
  } else if (s.link_mode !== "direct" && s.tunnel_id) {
    // already on the private connection
  } else {
    try { await provisionTunnelFor(env, s); }
    catch (e) {
      console.error("switch to private connection failed", e && e.stack ? e.stack : e);
      return json({ error: "The private connection could not be set up just now. Nothing was changed. Try again in a moment." }, 502);
    }
    await run(env, "UPDATE servers SET link_mode = 'tunnel', direct_rev = COALESCE(direct_rev, 0) + 1 WHERE sub = ?", s.sub);
  }
  await refreshStoredKey(env, s.sub);
  await audit(env, who, s.sub, "Connection mode changed", mode === "direct"
    ? `PCs now connect directly${body.removeTunnel === true ? "; the private connection was removed" : ""}${problems.length ? " — " + problems.join("; ") : ""}`
    : "PCs now connect through the private connection");
  const fresh = await one(env, "SELECT * FROM servers WHERE sub = ?", s.sub);
  return json({ ok: true, link: linkSummary(fresh), problems });
}

/**
 * Makes (or completes) the private connection of a direct server: sign-in rules, connection, addresses. Idempotent: anything that
 * exists is kept. Each PC receives its own key at its next check-in (the key's secret can only be handed over once, so it is made then).
 * On a failure everything made here is taken away again and the error is thrown.
 */
async function provisionTunnelFor(env, s) {
  const zone = env.ZONE_NAME, acct = `/accounts/${env.ACCOUNT_ID}`;
  const hostname = s.hostname, monitorHostname = s.monitor_hostname || null;
  const monitorPort = s.monitor_port || 8765;
  const undo = [];
  const made = {};
  try {
    let rdpAppId = s.rdp_app_id, monitorAppId = s.monitor_app_id, tunnelId = s.tunnel_id, tunnelName = s.tunnel_name;
    if (!rdpAppId) {
      const hit = await cf(env, `/zones/${env.ZONE_ID}/dns_records?name=${encodeURIComponent(hostname)}`);
      if (hit.result.length) throw new Error(`${hostname} is already in use`);
      const rdpApp = await cf(env, `${acct}/access/apps`, "POST", {
        name: `SI Remote RDP – ${s.label}`.slice(0, 100), domain: hostname, type: "self_hosted", session_duration: "24h", app_launcher_visible: false,
      });
      rdpAppId = rdpApp.result.id; made.rdp_app_id = rdpAppId;
      undo.push(() => cf(env, `${acct}/access/apps/${rdpAppId}`, "DELETE"));
      await cf(env, `${acct}/access/apps/${rdpAppId}/policies`, "POST", {
        name: "Super-admins", decision: "allow", precedence: 10, include: SUPER_ADMINS.map((email) => ({ email: { email } })),
      });
    }
    if (monitorHostname && !monitorAppId) {
      const monApp = await cf(env, `${acct}/access/apps`, "POST", {
        name: `SI Remote Monitor – ${s.label}`.slice(0, 100), domain: monitorHostname, type: "self_hosted",
        session_duration: env.MONITOR_SESSION || "720h", app_launcher_visible: true,
      });
      monitorAppId = monApp.result.id; made.monitor_app_id = monitorAppId;
      undo.push(() => cf(env, `${acct}/access/apps/${monitorAppId}`, "DELETE"));
      await cf(env, `${acct}/access/apps/${monitorAppId}/policies`, "POST", {
        name: "Signed-in people (server checks admins)", decision: "allow", precedence: 1, include: [{ everyone: {} }],
      });
    }
    if (!tunnelId) {
      tunnelName = `srv-${s.sub}`;
      const t = await cf(env, `${acct}/cfd_tunnel`, "POST", { name: tunnelName, config_src: "cloudflare" });
      tunnelId = t.result.id; made.tunnel_id = tunnelId; made.tunnel_name = tunnelName;
      undo.push(() => cf(env, `${acct}/cfd_tunnel/${tunnelId}`, "DELETE"));
    }
    const ingress = [{ hostname, service: `rdp://localhost:${s.port}` }];
    if (monitorHostname) ingress.push({
      hostname: monitorHostname, service: `http://127.0.0.1:${monitorPort}`, originRequest: { httpHostHeader: `127.0.0.1:${monitorPort}` },
    });
    ingress.push({ service: "http_status:404" });
    await cf(env, `${acct}/cfd_tunnel/${tunnelId}/configurations`, "PUT", { config: { ingress } });
    for (const h of [hostname, monitorHostname].filter(Boolean)) {
      const have = await cf(env, `/zones/${env.ZONE_ID}/dns_records?name=${encodeURIComponent(h)}`);
      if (have.result.length) continue;
      const d = await cf(env, `/zones/${env.ZONE_ID}/dns_records`, "POST", {
        type: "CNAME", name: h, content: `${tunnelId}.cfargotunnel.com`, proxied: true, comment: `SI Remote ${s.sub} ${s.label}`.slice(0, 100),
      });
      undo.push(() => cf(env, `/zones/${env.ZONE_ID}/dns_records/${d.result.id}`, "DELETE"));
    }
    await run(env, "UPDATE servers SET rdp_app_id = ?, monitor_app_id = ?, tunnel_id = ?, tunnel_name = ? WHERE sub = ?",
      rdpAppId, monitorAppId || null, tunnelId, tunnelName || null, s.sub);
    undo.push(() => run(env, "UPDATE servers SET rdp_app_id = ?, monitor_app_id = ?, tunnel_id = ?, tunnel_name = ? WHERE sub = ?",
      s.rdp_app_id || null, s.monitor_app_id || null, s.tunnel_id || null, s.tunnel_name || null, s.sub));
    // PCs that already hold a service key of this server (from an earlier private-connection period) are let in again.
    s.rdp_app_id = rdpAppId;
    await syncDevicePolicy(env, s.sub);
  } catch (e) {
    for (const step of undo.reverse()) { try { await step(); } catch (u) { console.error("rollback step failed", u); } }
    throw e;
  }
}

/** Removes the sign-in rules, connection, addresses and PC keys of a server that now uses the direct link. Returns plain problem sentences. */
async function removeTunnelResources(env, s) {
  const problems = await deleteServer(env, { ...s, hostname: s.hostname }, { keepRows: true });
  await run(env, "UPDATE servers SET tunnel_id = NULL, tunnel_name = NULL, rdp_app_id = NULL, monitor_app_id = NULL, device_policy_id = NULL WHERE sub = ?", s.sub);
  await run(env, "UPDATE devices SET token_id = NULL, client_id = NULL WHERE sub = ?", s.sub);
  return problems.length ? ["some items of the private connection could not be removed"] : [];
}

// ───────────────────────── 2.3: the sign-in screen of the PC program (branding), and the password check before the remote screen ─────────────────────────

const BRAND_DEFAULT_COLOR = "#1F4E9C";
const BRAND_DEFAULT_WELCOME = "Sign in to continue";
const BRAND_NAME_MAX = 60, BRAND_WELCOME_MAX = 200, BRAND_LOGO_MAX_BYTES = 150 * 1024;
const BRAND_COLOR_RE = /^#[0-9a-f]{6}$/i;
const BRAND_LOGO_RE = /^data:image\/(png|jpeg);base64,([A-Za-z0-9+/]+={0,2})$/;
const BRAND_ERR = {
  color: "Choose a colour such as #1F4E9C.",
  name: `The name can have up to ${BRAND_NAME_MAX} characters.`,
  welcome: `The welcome line can have up to ${BRAND_WELCOME_MAX} characters.`,
  logo: "The logo must be a PNG or JPEG picture of up to 150 KB.",
};

/** The branding revision of a server: 0 until an administrator changes something. */
async function brandRev(env, sub) {
  const r = await one(env, "SELECT rev FROM branding WHERE sub = ?", sub);
  return r && Number.isInteger(r.rev) ? r.rev : 0;
}
/** What PCs and the admin page see: the saved values, or the defaults (name = the server's label). */
async function brandOf(env, s) {
  const r = (await one(env, "SELECT * FROM branding WHERE sub = ?", s.sub)) || {};
  return {
    name: r.name || s.label || "",
    color: BRAND_COLOR_RE.test(r.color || "") ? r.color.toUpperCase() : BRAND_DEFAULT_COLOR,
    welcome: r.welcome || BRAND_DEFAULT_WELCOME,
    logo: r.logo || null,
    rev: Number.isInteger(r.rev) ? r.rev : 0,
    custom: !!(r.name || r.color || r.welcome || r.logo),
  };
}
/** The logo as the page sends it: a data URL of a PNG or JPEG of up to 150 KB, with the picture's own first bytes. Returns the string, or null when it is not one. */
function validLogo(v) {
  if (typeof v !== "string" || v.length > Math.ceil(BRAND_LOGO_MAX_BYTES * 4 / 3) + 40) return null;
  const m = BRAND_LOGO_RE.exec(v);
  if (!m) return null;
  const b64 = m[2];
  const bytes = Math.floor(b64.length * 3 / 4) - (b64.endsWith("==") ? 2 : b64.endsWith("=") ? 1 : 0);
  if (bytes < 24 || bytes > BRAND_LOGO_MAX_BYTES) return null;
  if (m[1] === "png" && !b64.startsWith("iVBORw0KGgo")) return null;     // the PNG signature
  if (m[1] === "jpeg" && !b64.startsWith("/9j/")) return null;           // FF D8 FF
  return v;
}

/** POST /server/<sub>/branding  { name?, color?, welcome?, logo?: dataURL|null }  →  { ok, brand }. Each field is optional; an empty name or welcome goes back to the default. */
async function brandSaveRoute(env, s, who, body) {
  if (!body || typeof body !== "object" || Array.isArray(body)) return json({ error: "Bad request." }, 400);
  const cur = (await one(env, "SELECT * FROM branding WHERE sub = ?", s.sub)) || { name: null, color: null, welcome: null, logo: null, rev: 0 };
  const next = { name: cur.name, color: cur.color, welcome: cur.welcome, logo: cur.logo };
  const notes = [];
  if (body.name !== undefined) {
    if (body.name !== null && typeof body.name !== "string") return json({ error: BRAND_ERR.name }, 400);
    const t = plainText(body.name, BRAND_NAME_MAX + 1);
    if (t.length > BRAND_NAME_MAX) return json({ error: BRAND_ERR.name }, 400);
    next.name = t || null; notes.push(t ? `name "${t}"` : "name back to the server's");
  }
  if (body.color !== undefined) {
    if (body.color === null || body.color === "") next.color = null;
    else if (typeof body.color === "string" && BRAND_COLOR_RE.test(body.color.trim())) next.color = body.color.trim().toUpperCase();
    else return json({ error: BRAND_ERR.color }, 400);
    notes.push("colour " + (next.color || "default"));
  }
  if (body.welcome !== undefined) {
    if (body.welcome !== null && typeof body.welcome !== "string") return json({ error: BRAND_ERR.welcome }, 400);
    const t = plainText(body.welcome, BRAND_WELCOME_MAX + 1);
    if (t.length > BRAND_WELCOME_MAX) return json({ error: BRAND_ERR.welcome }, 400);
    next.welcome = t || null; notes.push(t ? "welcome line" : "welcome line back to the default");
  }
  if (body.logo !== undefined) {
    if (body.logo === null || body.logo === "") { next.logo = null; notes.push("no logo"); }
    else {
      const l = validLogo(body.logo);
      if (!l) return json({ error: BRAND_ERR.logo }, 400);
      next.logo = l; notes.push("logo");
    }
  }
  if (!notes.length) return json({ error: "Nothing to change." }, 400);
  const changed = ["name", "color", "welcome", "logo"].some((k) => (next[k] || null) !== (cur[k] || null));
  if (changed) {
    await run(env, `INSERT INTO branding (sub, name, color, welcome, logo, rev) VALUES (?, ?, ?, ?, ?, 1)
        ON CONFLICT(sub) DO UPDATE SET name = excluded.name, color = excluded.color, welcome = excluded.welcome, logo = excluded.logo, rev = branding.rev + 1`,
      s.sub, next.name, next.color, next.welcome, next.logo);
    await heat(env, s.sub, Date.now(), true);   // the PCs check in fast for a few minutes, so the new screen arrives quickly
    await audit(env, who, s.sub, "Sign-in screen changed", notes.join(", "));
  }
  return json({ ok: true, brand: await brandOf(env, s) });
}
/** DELETE /server/<sub>/branding: back to the defaults. The revision still moves on, so every PC fetches the defaults. */
async function brandResetRoute(env, s, who) {
  const cur = await one(env, "SELECT rev FROM branding WHERE sub = ?", s.sub);
  if (cur) {
    await run(env, "UPDATE branding SET name = NULL, color = NULL, welcome = NULL, logo = NULL, rev = rev + 1 WHERE sub = ?", s.sub);
    await heat(env, s.sub, Date.now(), true);
    await audit(env, who, s.sub, "Sign-in screen reset", "Back to the server's name, the default colour and no logo");
  }
  return json({ ok: true, brand: await brandOf(env, s) });
}

/**
 * GET /api/pc/branding?rev=N  (headers X-Device-Id, X-Device-Secret)  or  POST { id, secret, rev? }  →  { name, color, welcome, logo, rev }.
 * Authenticated like the check-in. The whole screen is always answered (it is small); the PC asks only when the check-in's brand.rev changed.
 */
async function pcBranding(request, env, url) {
  let d;
  if (request.method === "GET") {
    const id = request.headers.get("X-Device-Id") || "", secret = request.headers.get("X-Device-Secret") || "";
    const row = id ? await one(env, "SELECT * FROM devices WHERE id = ?", id) : null;
    d = row && secret && (await sha256(secret)) === row.secret_hash ? row : null;
  } else d = await deviceAuth(request, env);
  if (!d) return json({ status: "unknown" }, 404);
  const s = await one(env, "SELECT sub, label FROM servers WHERE sub = ?", d.sub);
  if (!s) return json({ status: "unknown" }, 404);
  const b = await brandOf(env, s);
  void url;
  return json({ name: b.name, color: b.color, welcome: b.welcome, logo: b.logo, rev: b.rev });
}

const AUTHCHECK_RATE = 20, AUTHCHECK_RATE_SECONDS = 300;
const AUTHCHECK_ERROR = { ok: false, code: "error", text: "The server did not answer. Try again." };

/**
 * POST /api/pc/authcheck { id, secret, user, password, pc? }: a PC on the hosted link asks the server's monitor whether the Windows sign-in
 * is right before it opens the remote screen. The request goes through the relay as POST /api/authcheck with who "pc" and the caller role "pc" (the
 * monitor refuses that path for anyone else), and the password is never written to the log or kept: the relay row loses the body as soon
 * as the monitor takes it, and the answer is wiped once delivered. The monitor answers the pre-check JSON ({ ok } or { ok:false, code, text,
 * retryAfter? }), which is handed back as it is. No answer within 20 seconds → { ok:false, code:"error", text:"The server did not answer. Try again." }.
 * A server older than 2.3 has no check, so the PC is told { ok:true, skipped:true } and goes on as before.
 */
async function pcAuthCheck(request, env) {
  const { d, b } = await deviceAuthBody(request, env);
  if (!d) return json({ status: "unknown" }, 404);
  if (d.status !== "active") return json({ ok: false, code: "pc", text: "This PC is blocked. Ask your administrator." });
  const user = typeof b.user === "string" ? b.user.trim() : "";
  const password = typeof b.password === "string" ? b.password : "";
  if (!user || user.length > 256 || !password || password.length > 512) return json({ ok: false, code: "wrong", text: "The user name or password is wrong." });
  const pc = /^[0-9a-f]{16}$/i.test(String(b.pc || "")) ? String(b.pc).toLowerCase() : (d.hw_id || "");
  // A PC program has its own limiter; this one only keeps a broken or hostile PC from flooding the relay.
  const rlKey = `rla:${d.id}`;
  const n = parseInt((await env.REQS.get(rlKey)) || "0", 10);
  if (n >= AUTHCHECK_RATE) return json({ ok: false, code: "paused", text: "Too many sign-in attempts from this PC. Wait a few minutes and try again.", retryAfter: AUTHCHECK_RATE_SECONDS });
  await env.REQS.put(rlKey, String(n + 1), { expirationTtl: AUTHCHECK_RATE_SECONDS });
  const s = await one(env, "SELECT * FROM servers WHERE sub = ?", d.sub);
  if (!s) return json({ status: "unknown" }, 404);
  if (s.legacy || !s.monitor_hostname || !versionAtLeast(s.version, RELAY_AUTHCHECK_VERSION)) return json({ ok: true, skipped: true });
  const now = Date.now();
  const id = randHex(12);
  await run(env, "INSERT INTO relay (id, sub, ckey, method, path, query, body, who, role, created_at) VALUES (?, ?, NULL, 'POST', ?, '', ?, ?, 'pc', ?)",
    id, s.sub, RELAY_AUTHCHECK_PATH, JSON.stringify({ user, password, pc }), "pc", now);
  await heat(env, s.sub, now);
  const waitMs = parseInt(env.AUTHCHECK_WAIT_MS || "20000", 10), stepMs = parseInt(env.RELAY_STEP_MS || "500", 10);
  const t0 = Date.now();
  const read = "SELECT status, enc, result FROM relay WHERE id = ? AND done_at IS NOT NULL";
  while (Date.now() - t0 < waitMs) {
    await sleep(stepMs);
    const r = await one(env, read, id);
    if (!r) continue;
    await run(env, "UPDATE relay SET body = NULL, result = NULL WHERE id = ?", id);
    let out = null;
    try {
      const bytes = r.enc === "gzip" ? await gunzip(r.result) : b64decode(r.result || "");
      const v = JSON.parse(dec(bytes));
      if (r.status === 200 && v && typeof v === "object" && typeof v.ok === "boolean") {
        out = { ok: v.ok };
        if (!v.ok) {
          out.code = /^[a-z]{1,16}$/.test(String(v.code || "")) ? v.code : "error";
          out.text = plainText(v.text, 300) || "The server refused the sign-in.";
          if (Number.isInteger(v.retryAfter) && v.retryAfter > 0) out.retryAfter = Math.min(v.retryAfter, 86400);
        }
      }
    } catch { out = null; }
    return json(out || { ok: false, code: "error", text: "The server could not check your sign-in. Try again." });
  }
  await run(env, "UPDATE relay SET taken_at = -1, body = NULL WHERE id = ? AND taken_at IS NULL", id);
  await run(env, "UPDATE relay SET body = NULL WHERE id = ?", id);
  return json(AUTHCHECK_ERROR);
}
