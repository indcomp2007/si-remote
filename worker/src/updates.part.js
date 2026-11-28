// ───────────────────────── SI Remote 2.4: automatic updates (program releases in R2) ─────────────────────────
//
// Joined between admin.part.js and helpers.part.js by build.mjs, so it shares their scope.
//
// A super-admin uploads the built programs (UserSetup.exe, AdminSetup.exe, ServerSetup.exe) on the console's "Program versions" page.
// Each file lives in the R2 bucket (binding FILES, bucket siremote-files) under releases/<kind>/<version>.exe; the table `releases` keeps
// its size and SHA-256, `release_current` says which version of each kind is the one PCs and servers should move to.
//   PCs:     the check-in answer gains update:{ user:{ version, size, sha256 } } when the current "user" release is newer than the PC's
//            reported version; the PC downloads GET /api/pc/release/user/<version> (device headers, Range supported) and installs it itself.
//   Servers: the heartbeat answer gains update:{ server:{ version, size, sha256 }, window:"02:00-05:00" }; the monitor downloads
//            GET /api/agent/release/server/<version> (agent headers, Range supported) and installs it inside the window.
//   2.7:     SI Remote Admin asks GET /api/a/release/check (bearer of the paired admin device) and downloads GET /api/a/release/admin/<version>;
//            PCs report upd:{ state, version } in the check-in body and servers in the heartbeat body (Program versions counts them);
//            "Update now" (POST /releases/install-now) puts installNow:true in that server's next heartbeat answer.
// Nothing here is reachable without a device secret, an agent key, an admin device token or a super-admin sign-in.

const RELEASE_KINDS = ["user", "admin", "server", "localadmin"];   // 2.8: localadmin = SI Remote Local Admin
const RELEASE_MAX_BYTES = 100 * 1024 * 1024;          // the platform refuses larger request bodies on the free plan anyway
const RELEASE_VERSION_RE = /^\d{1,3}\.\d{1,4}(?:\.\d{1,5})?$/;
const RELEASE_DOWNLOADS_PER_DAY = 60;                 // per PC or server: a resumed download costs several requests
const UPDATE_WINDOW_DEFAULT = "02:00-05:00";
const UPDATE_WINDOW_RE = /^([01]\d|2[0-3]):([0-5]\d)-([01]\d|2[0-3]):([0-5]\d)$/;
const RELEASE_FILE_NAME = { user: "UserSetup", admin: "AdminSetup", server: "ServerSetup", localadmin: "LocalAdminSetup" };

/** Tables of this section; called from ensureSchema (idempotent). */
function updatesSchema(env) {
  return [
    env.DB.prepare(`CREATE TABLE IF NOT EXISTS releases (kind TEXT, version TEXT, size INTEGER, sha256 TEXT, uploaded INTEGER, by TEXT, PRIMARY KEY (kind, version))`),
    env.DB.prepare(`CREATE TABLE IF NOT EXISTS release_current (kind TEXT PRIMARY KEY, version TEXT)`),
    env.DB.prepare(`CREATE TABLE IF NOT EXISTS settings (key TEXT PRIMARY KEY, value TEXT)`),
  ];
}

const releaseKey = (kind, version) => `releases/${kind}/${version}.exe`;
const validKind = (k) => RELEASE_KINDS.includes(k);
const validVersion = (v) => typeof v === "string" && RELEASE_VERSION_RE.test(v);

async function settingGet(env, key, fallback) {
  const r = await one(env, "SELECT value FROM settings WHERE key = ?", key);
  return r && typeof r.value === "string" ? r.value : fallback;
}
async function settingSet(env, key, value) {
  await run(env, "INSERT INTO settings (key, value) VALUES (?, ?) ON CONFLICT(key) DO UPDATE SET value = excluded.value", key, value);
}
/** The server update window "HH:MM-HH:MM" (server local time); the default when none was set or the stored one is not valid. */
async function updateWindow(env) {
  const w = await settingGet(env, "update_window", UPDATE_WINDOW_DEFAULT);
  return UPDATE_WINDOW_RE.test(w) ? w : UPDATE_WINDOW_DEFAULT;
}

/** The current release of a kind as { version, size, sha256 }, or null when none is current. */
async function currentRelease(env, kind) {
  const r = await one(env, `SELECT r.version, r.size, r.sha256 FROM release_current c JOIN releases r ON r.kind = c.kind AND r.version = c.version WHERE c.kind = ?`, kind);
  return r ? { version: r.version, size: r.size, sha256: r.sha256 } : null;
}

/** True when the current release `cur` is newer than what the device reported (an unknown or empty version counts as old). */
function releaseIsNewer(cur, reported) {
  if (!cur) return false;
  const v = clean(reported, 20);
  if (!v) return true;
  return !versionAtLeast(v, cur.version);
}

/** Adds update:{ user:{…} } to a PC's check-in answer when the current "user" release is newer than the version the PC reported. */
async function addPcUpdate(env, out, reportedVersion) {
  try {
    if (!env.FILES) return;
    const cur = await currentRelease(env, "user");
    if (releaseIsNewer(cur, reportedVersion)) out.update = { user: cur };
  } catch (e) { console.error("pc update offer", e && e.message ? e.message : e); }
}

/** Adds update:{ server:{…}, window } to a server's heartbeat answer when the current "server" release is newer than the version it reported. */
async function addServerUpdate(env, out, reportedVersion) {
  try {
    if (!env.FILES) return;
    const cur = await currentRelease(env, "server");
    if (releaseIsNewer(cur, reportedVersion)) out.update = { server: cur, window: await updateWindow(env) };
  } catch (e) { console.error("server update offer", e && e.message ? e.message : e); }
}

/** An Activity row when a server reports another version than before ("Updated to 2.4"). */
async function noteServerVersion(env, s, version) {
  try {
    if (!version || !s.version || version === s.version) return;
    const up = versionAtLeast(version, s.version);
    await audit(env, "server", s.sub, up ? `Updated to ${version}` : `Version changed to ${version}`, `${s.label}: ${s.version} → ${version}`);
  } catch (e) { console.error("version note", e && e.message ? e.message : e); }
}

// ───────── 2.7: what PCs, servers and admin apps say about their update ─────────

/** What a PC (check-in body `upd`) or a server (heartbeat body `upd`) reports: the state of the update it is working on. */
const UPD_STATES = ["downloading", "ready", "waiting", "updating", "failed"];
/** { state, version } when the report is in the agreed form, else null. */
function normUpd(v) {
  if (!v || typeof v !== "object" || Array.isArray(v)) return null;
  const state = String(v.state || ""), version = String(v.version || "");
  return UPD_STATES.includes(state) && validVersion(version) ? { state, version } : null;
}

/**
 * Per kind: how many run the current version (or a newer one), how many are behind, and of those how many have the current version
 * downloaded but wait (a PC: a remote screen is open; a server: the night window or people signed in) or failed to install it.
 * rows: [{ v: the version it runs, state, sv: the version the state is about }].
 */
function kindSummary(current, rows) {
  const out = { version: current || null, total: rows.length, on: 0, behind: 0, waiting: 0, failed: 0, updating: 0 };
  if (!current) return out;
  for (const r of rows) {
    if (r.v && versionAtLeast(r.v, current)) { out.on++; continue; }
    out.behind++;
    if (r.sv !== current) continue;
    if (r.state === "waiting" || r.state === "ready") out.waiting++;
    else if (r.state === "failed") out.failed++;
    else if (r.state === "updating") out.updating++;
  }
  return out;
}

/** The `upd` a server reported in its last heartbeat (kept in its stats), or null. */
function serverUpd(srv) {
  if (!srv || !srv.stats) return null;
  try { return normUpd(JSON.parse(srv.stats).upd); } catch { return null; }
}

/**
 * 2.7: the heartbeat answer of a server a super-admin pressed "Update now" for carries update.installNow:true once (the monitor then installs
 * within minutes, outside the window, after a 5-minute notice to people signed in). The flag is cleared as soon as it was sent, or when nothing is offered.
 */
async function serverInstallNow(env, s, out) {
  if (s.install_now !== 1) return;
  if (out.update && out.update.server) out.update.installNow = true;
  await run(env, "UPDATE servers SET install_now = 0 WHERE sub = ?", s.sub);
}

/**
 * 2.7: SI Remote Admin (a paired Windows admin device, bearer token) updates itself.
 *   GET /api/a/release/check   (X-App-Version: 2.6, or ?v=2.6) → { version, size, sha256 } of the current "admin" release when it is newer, else {}
 *   GET|HEAD /api/a/release/admin/<version>                     → the file, like GET /api/pc/release (Range, X-Sha256), 60 requests a day per device
 * The version the app sent is kept (admin_devices.app_ver) for the counts on Program versions. Phones are never offered a Windows program.
 */
async function adminAppRelease(request, env, device, path, method, url) {
  // 2.8: SI Remote Local Admin pairs as platform "windows-local" and updates from the "localadmin" release
  const plat = String(device.platform || "").toLowerCase();
  const windows = plat === "windows" || plat === "windows-local";
  const appKind = plat === "windows-local" ? "localadmin" : "admin";
  if (path === "/release/check") {
    if (method !== "GET") return json({ error: "Not found" }, 404);
    const v = clean(request.headers.get("X-App-Version") || url.searchParams.get("v") || "", 20);
    if (!validVersion(v)) return json({ error: "Send the app's version, such as 2.7." }, 400);
    if (v !== device.app_ver) await run(env, "UPDATE admin_devices SET app_ver = ? WHERE id = ?", v, device.id);
    if (!env.FILES || !windows) return json({});
    const cur = await currentRelease(env, appKind);
    return json(cur && releaseIsNewer(cur, v) ? { ...cur, kind: appKind } : {});
  }
  const m = /^\/release\/(admin|localadmin)\/(\d{1,3}\.\d{1,4}(?:\.\d{1,5})?)$/.exec(path);
  if (!m || m[1] !== appKind || (method !== "GET" && method !== "HEAD") || !windows) return json({ error: "not_found" }, 404);
  const limited = await downloadLimited(env, `rld:a:${device.id}`);
  if (limited) return limited;
  return serveRelease(request, env, appKind, m[2]);
}

// ───────── hashing a stream ─────────

/** SHA-256 of everything written to the returned writable, as lowercase hex (await .digest after the stream closed). */
function makeDigest() {
  if (typeof crypto.DigestStream === "function") {   // Workers: native, no CPU time spent in script
    const ds = new crypto.DigestStream("SHA-256");
    return { writable: ds, digest: async () => hex(new Uint8Array(await ds.digest)) };
  }
  // elsewhere (tests): collect and hash at the end
  const parts = [];
  let total = 0;
  const writable = new WritableStream({ write(chunk) { parts.push(chunk); total += chunk.byteLength; } });
  return {
    writable,
    digest: async () => {
      const all = new Uint8Array(total);
      let o = 0;
      for (const p of parts) { all.set(p, o); o += p.byteLength; }
      return hex(new Uint8Array(await crypto.subtle.digest("SHA-256", all)));
    },
  };
}
function hex(bytes) { return Array.from(bytes, (b) => b.toString(16).padStart(2, "0")).join(""); }

// ───────── console routes (super-admins only) ─────────

/**
 * POST /console/api/releases/upload?kind=user|admin|server&version=2.4 — the raw file as the body (Content-Length required, up to 100 MB).
 * Streamed into R2 while its SHA-256 is computed; the row replaces an earlier upload of the same kind and version.
 * Answers { ok, item:{ kind, version, size, sha256, uploaded, by, current } }.
 */
async function releaseUpload(request, env, who, url) {
  if (!isSuper(who)) return json({ error: "Only super-admins can upload program versions." }, 403);
  if (!env.FILES) return json({ error: "The file store is not set up. Add the R2 binding FILES to the service." }, 503);
  const kind = url.searchParams.get("kind") || "", version = url.searchParams.get("version") || "";
  if (!validKind(kind)) return json({ error: "Choose UserSetup, AdminSetup or ServerSetup." }, 400);
  if (!validVersion(version)) return json({ error: "Enter the version as it appears in the program, such as 2.4." }, 400);
  const len = parseInt(request.headers.get("Content-Length") || "", 10);
  if (!Number.isFinite(len) || len <= 0) return json({ error: "The file's size was not sent." }, 411);
  if (len > RELEASE_MAX_BYTES) return json({ error: "A program file can be up to 100 MB." }, 413);
  if (!request.body) return json({ error: "The file is missing." }, 400);
  const ctype = request.headers.get("Content-Type") || "";
  if (/json|form/i.test(ctype)) return json({ error: "Send the file itself as the request body." }, 400);

  const key = releaseKey(kind, version);
  const [forHash, forStore] = request.body.tee();
  const digest = makeDigest();
  const hashing = forHash.pipeTo(digest.writable);
  let body = forStore;
  if (typeof FixedLengthStream === "function") {   // R2 needs the length of a streamed body
    const fixed = new FixedLengthStream(len);
    forStore.pipeTo(fixed.writable).catch(() => {});
    body = fixed.readable;
  }
  let obj;
  try {
    obj = await env.FILES.put(key, body, { httpMetadata: { contentType: "application/octet-stream" }, customMetadata: { kind, version, by: who } });
    await hashing;
  } catch (e) {
    console.error("release upload", e && e.message ? e.message : e);
    return json({ error: "The file could not be stored. Try again." }, 502);
  }
  const size = obj && Number.isFinite(obj.size) ? obj.size : len;
  if (size !== len) { await env.FILES.delete(key).catch(() => {}); return json({ error: "The file arrived incomplete. Try again." }, 400); }
  const sha256 = await digest.digest();
  const now = Date.now();
  await run(env, `INSERT INTO releases (kind, version, size, sha256, uploaded, by) VALUES (?, ?, ?, ?, ?, ?)
      ON CONFLICT(kind, version) DO UPDATE SET size = excluded.size, sha256 = excluded.sha256, uploaded = excluded.uploaded, by = excluded.by`, kind, version, size, sha256, now, who);
  await audit(env, who, null, "Program version uploaded", `${RELEASE_FILE_NAME[kind]} ${version} (${Math.round(size / 1048576)} MB)`);
  const cur = await one(env, "SELECT version FROM release_current WHERE kind = ?", kind);
  return json({ ok: true, item: { kind, version, size, sha256, uploaded: now, by: who, current: !!cur && cur.version === version } });
}

/** Constant-time string compare (for the build push key). */
function pushKeyOk(got, want) {
  if (!want || typeof got !== "string" || got.length !== want.length) return false;
  let r = 0;
  for (let i = 0; i < want.length; i++) r |= got.charCodeAt(i) ^ want.charCodeAt(i);
  return r === 0;
}

/**
 * 4.5: POST /api/release/push/<kind>/<version> — the build machine uploads a freshly compiled program, so it can be
 * downloaded from Console → Program versions. No sign-in: the header X-Release-Key must equal the service secret
 * RELEASE_PUSH_KEY. The body is the raw .exe (Content-Length required, up to 100 MB). With ?current=1 the version is
 * also made current (rolled out to the fleet); by default it is upload-only, and the super-admin presses "Make current".
 */
async function releasePush(request, env, kind, version, url) {
  if (!env.RELEASE_PUSH_KEY) return json({ error: "The push key is not set on the service." }, 503);
  if (!pushKeyOk(request.headers.get("X-Release-Key") || "", env.RELEASE_PUSH_KEY)) return json({ error: "Not allowed." }, 403);
  if (!env.FILES) return json({ error: "The file store is not set up." }, 503);
  if (!validKind(kind)) return json({ error: "Unknown program." }, 400);
  if (!validVersion(version)) return json({ error: "Bad version." }, 400);
  const len = parseInt(request.headers.get("Content-Length") || "", 10);
  if (!Number.isFinite(len) || len <= 0) return json({ error: "The file's size was not sent." }, 411);
  if (len > RELEASE_MAX_BYTES) return json({ error: "A program file can be up to 100 MB." }, 413);
  if (!request.body) return json({ error: "The file is missing." }, 400);

  const key = releaseKey(kind, version);
  const [forHash, forStore] = request.body.tee();
  const digest = makeDigest();
  const hashing = forHash.pipeTo(digest.writable);
  let body = forStore;
  if (typeof FixedLengthStream === "function") {
    const fixed = new FixedLengthStream(len);
    forStore.pipeTo(fixed.writable).catch(() => {});
    body = fixed.readable;
  }
  let obj;
  try {
    obj = await env.FILES.put(key, body, { httpMetadata: { contentType: "application/octet-stream" }, customMetadata: { kind, version, by: "build" } });
    await hashing;
  } catch (e) {
    console.error("release push", e && e.message ? e.message : e);
    return json({ error: "The file could not be stored." }, 502);
  }
  const size = obj && Number.isFinite(obj.size) ? obj.size : len;
  if (size !== len) { await env.FILES.delete(key).catch(() => {}); return json({ error: "The file arrived incomplete." }, 400); }
  const sha256 = await digest.digest();
  const now = Date.now();
  await run(env, `INSERT INTO releases (kind, version, size, sha256, uploaded, by) VALUES (?, ?, ?, ?, ?, ?)
      ON CONFLICT(kind, version) DO UPDATE SET size = excluded.size, sha256 = excluded.sha256, uploaded = excluded.uploaded, by = excluded.by`, kind, version, size, sha256, now, "build");
  const makeCurrent = url.searchParams.get("current") === "1";
  if (makeCurrent) await run(env, "INSERT INTO release_current (kind, version) VALUES (?, ?) ON CONFLICT(kind) DO UPDATE SET version = excluded.version", kind, version);
  await audit(env, "build", null, "Program version pushed", `${RELEASE_FILE_NAME[kind]} ${version} (${Math.round(size / 1048576)} MB)${makeCurrent ? " — made current" : ""}`);
  return json({ ok: true, kind, version, size, sha256, current: makeCurrent });
}

/** The other /console/api/releases… routes. Returns a Response, or null when the path is not one of these. */
async function releaseRoutes(env, who, path, method, body) {
  if (path !== "/releases" && !path.startsWith("/releases/")) return null;
  if (!isSuper(who)) return json({ error: "Only super-admins can manage program versions." }, 403);
  let m;
  if (path === "/releases" && method === "GET") {
    const rows = await all(env, "SELECT kind, version, size, sha256, uploaded, by FROM releases ORDER BY kind, uploaded DESC");
    const cur = new Map((await all(env, "SELECT kind, version FROM release_current")).map((r) => [r.kind, r.version]));
    const pcs = {}, servers = {}, admins = {};
    for (const r of await all(env, "SELECT client_ver AS v, COUNT(*) AS n FROM devices GROUP BY client_ver")) pcs[r.v || "unknown"] = r.n;
    for (const r of await all(env, "SELECT version AS v, COUNT(*) AS n FROM servers WHERE is_local = 0 GROUP BY version")) servers[r.v || "unknown"] = r.n;
    // 2.7: the Windows admin apps by the version they last sent with their update check
    const adminRows = await all(env, "SELECT app_ver AS v FROM admin_devices WHERE revoked = 0 AND lower(platform) = 'windows'");
    for (const r of adminRows) admins[r.v || "unknown"] = (admins[r.v || "unknown"] || 0) + 1;
    // 2.7: per kind "N on <current>, M waiting, K failed", and every server with what its monitor said about the update (for "Update now")
    const pcRows = (await all(env, "SELECT client_ver AS v, upd_state AS state, upd_ver AS sv FROM devices"));
    const srvRows = await all(env, "SELECT sub, label, version, last_seen, install_now, stats FROM servers WHERE is_local = 0 ORDER BY label");
    const curServer = cur.get("server") || null;
    const serverList = srvRows.map((s) => {
      const upd = serverUpd(s);
      return { sub: s.sub, label: s.label || s.sub, version: s.version || null, lastSeen: s.last_seen || null, installNow: s.install_now === 1,
        upd, behind: !!curServer && !(s.version && versionAtLeast(s.version, curServer)) };
    });
    const summary = {
      user: kindSummary(cur.get("user"), pcRows),
      admin: kindSummary(cur.get("admin"), adminRows.map((r) => ({ v: r.v }))),
      localadmin: kindSummary(cur.get("localadmin"), (await all(env, "SELECT app_ver AS v FROM admin_devices WHERE revoked = 0 AND lower(platform) = 'windows-local'")).map((r) => ({ v: r.v }))),
      server: kindSummary(curServer, serverList.map((s) => ({ v: s.version, state: s.upd && s.upd.state, sv: s.upd && s.upd.version }))),
    };
    return json({
      items: rows.map((r) => ({ ...r, current: cur.get(r.kind) === r.version })),
      current: Object.fromEntries(cur), pcs, servers, admins, summary, serverList, window: await updateWindow(env), store: !!env.FILES,
    });
  }
  // 2.7: "Update now" for one server — its next heartbeat answer carries installNow:true (the poll answer asks it to report soon)
  if (path === "/releases/install-now" && method === "POST") {
    const sub = String(body.sub || "");
    const s = /^[a-z][a-z0-9-]{1,29}$/.test(sub) ? await one(env, "SELECT sub, label, version FROM servers WHERE sub = ?", sub) : null;
    if (!s) return json({ error: "That server was not found." }, 404);
    if (!env.FILES) return json({ error: "The file store is not set up. Add the R2 binding FILES to the service." }, 503);
    const cur = await currentRelease(env, "server");
    if (!cur) return json({ error: "No ServerSetup version is current. Make one current first." }, 409);
    if (!releaseIsNewer(cur, s.version)) return json({ error: `This server already runs ServerSetup ${s.version}.` }, 409);
    await run(env, "UPDATE servers SET install_now = 1 WHERE sub = ?", s.sub);
    await audit(env, who, s.sub, "Server update requested", `${s.label || s.sub}: install ServerSetup ${cur.version} now (people signed in get 5 minutes' notice)`);
    return json({ ok: true, version: cur.version });
  }
  if (path === "/releases/current" && method === "POST") {
    const kind = String(body.kind || "");
    if (!validKind(kind)) return json({ error: "Choose UserSetup, AdminSetup or ServerSetup." }, 400);
    if (body.version === null || body.version === "") {
      await run(env, "DELETE FROM release_current WHERE kind = ?", kind);
      await audit(env, who, null, "Program version withdrawn", `${RELEASE_FILE_NAME[kind]}: no version is offered any more`);
      return json({ ok: true, current: null });
    }
    const version = String(body.version || "");
    if (!validVersion(version) || !(await one(env, "SELECT 1 AS x FROM releases WHERE kind = ? AND version = ?", kind, version)))
      return json({ error: "That version has not been uploaded." }, 404);
    await run(env, "INSERT INTO release_current (kind, version) VALUES (?, ?) ON CONFLICT(kind) DO UPDATE SET version = excluded.version", kind, version);
    await audit(env, who, null, "Program version made current", `${RELEASE_FILE_NAME[kind]} ${version}${kind === "user" ? " — PCs update at their next check-in when idle" : kind === "server" ? " — servers update in the night window" : kind === "localadmin" ? " — SI Remote Local Admin offers it at its next start or within 6 hours" : " — SI Remote Admin offers it at its next start or within 6 hours"}`);
    return json({ ok: true, current: version });
  }
  if (path === "/releases/window" && method === "POST") {
    const w = String(body.window || "").trim();
    if (!UPDATE_WINDOW_RE.test(w)) return json({ error: "Enter the window as HH:MM-HH:MM, for example 02:00-05:00." }, 400);
    if (w.slice(0, 5) === w.slice(6)) return json({ error: "The window must be longer than nothing." }, 400);
    await settingSet(env, "update_window", w);
    await audit(env, who, null, "Server update window set", w);
    return json({ ok: true, window: w });
  }
  if ((m = path.match(/^\/releases\/(user|admin|server)\/(\d{1,3}\.\d{1,4}(?:\.\d{1,5})?)$/)) && method === "DELETE") {
    const [, kind, version] = m;
    const cur = await one(env, "SELECT version FROM release_current WHERE kind = ?", kind);
    if (cur && cur.version === version) return json({ error: "That version is the current one. Make another version current first." }, 409);
    const row = await one(env, "SELECT 1 AS x FROM releases WHERE kind = ? AND version = ?", kind, version);
    if (!row) return json({ error: "That version was not found." }, 404);
    if (env.FILES) await env.FILES.delete(releaseKey(kind, version)).catch((e) => console.error("release delete", e));
    await run(env, "DELETE FROM releases WHERE kind = ? AND version = ?", kind, version);
    await audit(env, who, null, "Program version deleted", `${RELEASE_FILE_NAME[kind]} ${version}`);
    return json({ ok: true });
  }
  // 4.5: download an uploaded program from the console (super-admins). The console's own sign-in carries through a direct
  // link, so the Program versions page offers a plain Download button without exposing any address.
  if ((m = path.match(/^\/releases\/file\/(user|admin|server|localadmin)\/(\d{1,3}\.\d{1,4}(?:\.\d{1,5})?)$/)) && method === "GET") {
    const [, kind, version] = m;
    if (!env.FILES) return json({ error: "The file store is not set up." }, 503);
    const row = await one(env, "SELECT size FROM releases WHERE kind = ? AND version = ?", kind, version);
    if (!row) return json({ error: "That version was not found." }, 404);
    const obj = await env.FILES.get(releaseKey(kind, version));
    if (!obj) return json({ error: "That file is not in the store." }, 404);
    return new Response(obj.body, { status: 200, headers: {
      "Content-Type": "application/octet-stream",
      "Content-Length": String(row.size),
      "Content-Disposition": `attachment; filename="${RELEASE_FILE_NAME[kind]}-${version}.exe"`,
      "X-Content-Type-Options": "nosniff", "Cache-Control": "private, no-store",
    } });
  }
  return json({ error: "Not found" }, 404);
}

// ───────── downloads by PCs and servers ─────────

/** GET /api/pc/release/<kind>/<version> with X-Device-Id / X-Device-Secret (like GET /api/pc/branding). Range: bytes=a-b supported. */
async function pcReleaseDownload(request, env, kind, version) {
  const id = request.headers.get("X-Device-Id") || "", secret = request.headers.get("X-Device-Secret") || "";
  const row = /^[0-9a-f]{24}$/.test(id) ? await one(env, "SELECT id, secret_hash FROM devices WHERE id = ?", id) : null;
  if (!row || !secret || (await sha256(secret)) !== row.secret_hash) return json({ status: "unknown" }, 404);
  if (kind !== "user" && kind !== "admin") return json({ error: "not_found" }, 404);
  const limited = await downloadLimited(env, `rld:${row.id}`);
  if (limited) return limited;
  return serveRelease(request, env, kind, version);
}

/** GET /api/agent/release/server/<version> with X-Agent-Server / X-Agent-Key (like the heartbeat). */
async function agentReleaseDownload(request, env, version) {
  const s = await agentServer(request, env);
  if (!s) return json({ error: "unknown_server" }, 403);
  const limited = await downloadLimited(env, `rld:${s.sub}`);
  if (limited) return limited;
  return serveRelease(request, env, "server", version);
}

async function downloadLimited(env, key, cap = RELEASE_DOWNLOADS_PER_DAY) {
  const n = parseInt((await env.REQS.get(key)) || "0", 10);
  if (n >= cap) return json({ error: "rate_limited" }, 429);
  await env.REQS.put(key, String(n + 1), { expirationTtl: 86400 });
  return null;
}

/** Streams releases/<kind>/<version>.exe from R2 (200, or 206 for a Range request). Only versions in the `releases` table are served. */
async function serveRelease(request, env, kind, version) {
  if (!env.FILES) return json({ error: "no_store" }, 503);
  if (!validKind(kind) || !validVersion(version)) return json({ error: "not_found" }, 404);
  const row = await one(env, "SELECT size, sha256 FROM releases WHERE kind = ? AND version = ?", kind, version);
  if (!row) return json({ error: "not_found" }, 404);
  const total = row.size;
  const headers = {
    "Content-Type": "application/octet-stream", "Cache-Control": "private, no-store", "Accept-Ranges": "bytes",
    "X-Content-Type-Options": "nosniff", "X-Sha256": row.sha256, "X-Release-Version": version,
    "Content-Disposition": `attachment; filename="${RELEASE_FILE_NAME[kind]}-${version}.exe"`,
  };
  const range = parseRange(request.headers.get("Range"), total);
  if (range === false) return new Response(null, { status: 416, headers: { "Content-Range": `bytes */${total}`, "Cache-Control": "no-store" } });
  if (request.method === "HEAD") return new Response(null, { status: 200, headers: { ...headers, "Content-Length": String(total) } });
  const obj = await env.FILES.get(releaseKey(kind, version), range ? { range: { offset: range.start, length: range.end - range.start + 1 } } : undefined);
  if (!obj || !obj.body) return json({ error: "not_found" }, 404);
  if (range) {
    return new Response(obj.body, { status: 206, headers: { ...headers, "Content-Length": String(range.end - range.start + 1), "Content-Range": `bytes ${range.start}-${range.end}/${total}` } });
  }
  return new Response(obj.body, { status: 200, headers: { ...headers, "Content-Length": String(total) } });
}

/** "bytes=a-b" | "bytes=a-" | "bytes=-n" → { start, end } (inclusive); null without a usable header; false when it cannot be satisfied. */
function parseRange(header, total) {
  if (!header) return null;
  const m = /^bytes=(\d*)-(\d*)$/.exec(header.trim());
  if (!m || (m[1] === "" && m[2] === "")) return null;
  let start, end;
  if (m[1] === "") { const n = parseInt(m[2], 10); if (n <= 0) return false; start = Math.max(0, total - n); end = total - 1; }
  else { start = parseInt(m[1], 10); end = m[2] === "" ? total - 1 : Math.min(parseInt(m[2], 10), total - 1); }
  if (!Number.isFinite(start) || !Number.isFinite(end) || start >= total || start > end) return false;
  return { start, end };
}

// ───────────────────────── SI Remote 2.6 (DEVICE): device control, screenshots, theft lock, inventory ─────────────────────────
//
// Joined into the same scope as main.part.js and admin.part.js by build.mjs, so it uses their helpers (one/all/run, json, clean, plainText,
// audit, isSuper, heat, agentServer, relayCall, …). Nothing here does anything unless a super-admin has turned Local control on for the server
// (servers.local_control = 1); while it is off, devicePing attaches no rules and no commands, and the PC does nothing.

const DEVICE_RULES_V = 1;
const DEVICE_SHOT_MIN = 1, DEVICE_SHOT_MAX = 240;         // minutes between screenshots
const DEVICE_INV_MAX_HOURS = 168;                         // at most weekly
const DEVICE_LOCK_TEXT_MAX = 300, DEVICE_LOCK_PHONE_MAX = 40;
const DEVICE_CMD_KINDS = new Set(["shutdown", "restart", "signout", "lock", "unlock", "screenshot", "inventory", "message", "wipe"]);
const DEVICE_CMD_FANOUT = 300;                            // a '*' command becomes one row per active PC, up to this many
const DEVICE_INV_MAX_BYTES = 200_000;                     // one PC's stored inventory JSON
const DEVICE_SHOT_MAX_BYTES = 2_000_000;                  // one uploaded screenshot
const DEVICE_SHOT_PER_DAY = 600;                          // uploads from one PC a day
const DEVICE_SHOTS_BATCH = 25;                            // screenshots handed to a monitor in one heartbeat pull
const DEVICE_RULES_DEFAULT = { screenshots: { on: false, everyMin: 15, banner: true }, lock: null, hours: null, inventory: { everyHours: 24 }, web: { on: false, adult: true, blocked: [], allowed: [] } };
const WEB_DOMAIN_RE = /^(?=.{1,253}$)([a-z0-9](-?[a-z0-9])*\.)+[a-z]{2,}$/;
const WEB_MAX = 5000;
function cleanWebDomain(x) { let t = String(x == null ? "" : x).trim().toLowerCase(); if (!t || t[0] === "#") return null; const s = t.indexOf("://"); if (s >= 0) t = t.slice(s + 3); t = t.split("/")[0].split("?")[0].split("@").pop().split(":")[0].replace(/\.+$/, ""); if (t.startsWith("www.")) t = t.slice(4); if (t.startsWith("*.")) t = t.slice(2); return WEB_DOMAIN_RE.test(t) ? t : null; }
function normWebRule(w) { if (w === null) return { on: false, adult: true, blocked: [], allowed: [] }; if (typeof w !== "object" || Array.isArray(w)) return undefined; const list = (a) => { const out = []; for (const x of Array.isArray(a) ? a : []) { const c = cleanWebDomain(x); if (c && !out.includes(c)) out.push(c); if (out.length >= WEB_MAX) break; } return out; }; return { on: w.on === true, adult: w.adult !== false, blocked: list(w.blocked), allowed: list(w.allowed) }; }

/** The theft-lock settings, cleaned. null clears the lock; otherwise { on, text, phone } with a readable default text. */
function normLock(v) {
  if (v === null) return null;
  if (!v || typeof v !== "object") return undefined;
  const text = plainText(v.text, DEVICE_LOCK_TEXT_MAX) || "This PC has been locked. Please contact the owner to return it.";
  return { on: v.on === true, text, phone: plainText(v.phone, DEVICE_LOCK_PHONE_MAX) };
}

/** The validated fields of a rules change: only the keys that were sent. Returns { rules } or { error }. */
function normDeviceRules(body) {
  if (!body || typeof body !== "object" || Array.isArray(body)) return { error: "Send the device rules." };
  const out = {};
  if (body.screenshots !== undefined) {
    const ss = body.screenshots;
    if (!ss || typeof ss !== "object") return { error: "Choose the screenshot settings." };
    const everyMin = Math.round(Number(ss.everyMin));
    if (ss.on && (!Number.isFinite(everyMin) || everyMin < DEVICE_SHOT_MIN || everyMin > DEVICE_SHOT_MAX))
      return { error: "Take a screenshot every 1 to 240 minutes." };
    out.screenshots = { on: ss.on === true, everyMin: Number.isFinite(everyMin) ? Math.min(DEVICE_SHOT_MAX, Math.max(DEVICE_SHOT_MIN, everyMin)) : 15, banner: true };
  }
  if (body.lock !== undefined) {
    const lock = normLock(body.lock);
    if (lock === undefined) return { error: "Enter the message to show on the locked PC." };
    out.lock = lock;
  }
  if (body.inventory !== undefined) {
    const h = Math.round(Number(body.inventory && body.inventory.everyHours));
    if (!Number.isFinite(h) || h < 0 || h > DEVICE_INV_MAX_HOURS) return { error: "Collect the inventory every 0 to 168 hours (0 = only when asked)." };
    out.inventory = { everyHours: h };
  }
  if (body.hours !== undefined) out.hours = body.hours && typeof body.hours === "object" && !Array.isArray(body.hours) ? body.hours : null;
  if (body.web !== undefined) {   // 2.9: the website content filter for this row
    const w = normWebRule(body.web);
    if (w === undefined) return { error: "Choose the website filter settings." };
    out.web = w;
  }
  if (!Object.keys(out).length) return { error: "Nothing to change." };
  return { rules: out };
}

/** The stored rules of one row (the server default '*' or a PC), with the defaults filled in. */
function deviceRowRules(json) {
  let v = {};
  try { v = json ? JSON.parse(json) : {}; } catch { v = {}; }
  return {
    screenshots: Object.assign({}, DEVICE_RULES_DEFAULT.screenshots, v.screenshots || {}, { banner: true }),
    lock: v.lock === undefined ? DEVICE_RULES_DEFAULT.lock : v.lock,
    hours: v.hours === undefined ? DEVICE_RULES_DEFAULT.hours : v.hours,
    inventory: Object.assign({}, DEVICE_RULES_DEFAULT.inventory, v.inventory || {}),
    web: v.web === undefined ? DEVICE_RULES_DEFAULT.web : normWebRule(v.web),
    rev: 0,
  };
}

/** The rules a PC should apply: its own row over the server default over the built-in defaults, with a revision that moves on any change. */
async function deviceRulesFor(env, sub, pcId) {
  const rows = await all(env, "SELECT pc_id, json, rev FROM device_rules WHERE sub = ? AND (pc_id = '*' OR pc_id = ?)", sub, pcId);
  const star = rows.find((r) => r.pc_id === "*");
  const mine = rows.find((r) => r.pc_id === pcId);
  const base = star ? deviceRowRules(star.json) : deviceRowRules(null);
  const over = mine ? deviceRowRules(mine.json) : null;
  const eff = over ? { screenshots: over.screenshots, lock: over.lock, hours: over.hours, inventory: over.inventory, web: over.web } : base;
  return {
    v: DEVICE_RULES_V, rev: (star ? star.rev : 0) * 1000 + (mine ? mine.rev : 0), local: true,
    screenshots: eff.screenshots, lock: eff.lock, hours: eff.hours, inventory: eff.inventory, web: eff.web,
  };
}

/** The commands a PC still has to run: its own and the ones aimed at every PC that have not been run yet. */
async function deviceCommandsFor(env, sub, pcId) {
  const rows = await all(env, `SELECT id, kind, at, text, by FROM device_commands
      WHERE sub = ? AND pc_id = ? AND acked = 0 AND created > ? ORDER BY created LIMIT 50`, sub, pcId, Date.now() - 86400_000);
  return rows.map((r) => { const o = { id: r.id, kind: r.kind, by: r.by || "" }; if (r.at) o.at = r.at; if (r.text) o.text = r.text; return o; });
}

/** devicePing: attach rules + commands when Local control is on, and take in the PC's acks and report. */
async function deviceApplyPing(env, srv, d, b, out) {
  if (!srv) return;
  // the PC's acknowledgements: mark exactly those of its own commands done (a '*' command was already split into one row per PC)
  if (Array.isArray(b.ack) && b.ack.length) {
    const ids = [...new Set(b.ack.map((x) => String(x)))].filter((x) => /^[0-9a-f]{12}$/.test(x)).slice(0, 50);
    if (ids.length) await run(env, `UPDATE device_commands SET acked = 1 WHERE sub = ? AND pc_id = ? AND id IN (${ids.map(() => "?").join(",")})`, srv.sub, d.id, ...ids);
  }
  // the PC's report: the inventory it collected, where it is while locked (address + Wi-Fi), and how many screenshots it has sent
  if (b.report && typeof b.report === "object" && !Array.isArray(b.report)) {
    const cur = await one(env, "SELECT json FROM device_inventory WHERE sub = ? AND pc_id = ?", srv.sub, d.id);
    let obj = {}; try { obj = cur && cur.json ? JSON.parse(cur.json) : {}; } catch { obj = {}; }
    if (b.report.inventory && typeof b.report.inventory === "object") obj.inventory = b.report.inventory;
    if (b.report.lock && typeof b.report.lock === "object")
      obj.lock = { addr: clean(b.report.lock.addr, 45), wifi: plainText(b.report.lock.wifi, 80), at: Date.now() };
    if (Number.isInteger(b.report.shots)) obj.shots = Math.min(Math.max(0, b.report.shots), 10_000_000);
    const text = JSON.stringify(obj);
    if (text.length <= DEVICE_INV_MAX_BYTES)
      await run(env, `INSERT INTO device_inventory (sub, pc_id, json, updated) VALUES (?, ?, ?, ?)
          ON CONFLICT(sub, pc_id) DO UPDATE SET json = excluded.json, updated = excluded.updated`, srv.sub, d.id, text, Date.now());
  }
  // 2.9: the browser visits it read since its last check-in — from every active PC, whether or not device control is on
  if (d.status === "active" && b.report && Array.isArray(b.report.history) && b.report.history.length) await pcHistoryStore(env, srv.sub, d.id, b.report.history);
  // only an active PC of a server with Local control on is told what to do
  if (srv.local_control !== 1 || d.status !== "active") return;
  out.rules = await deviceRulesFor(env, srv.sub, d.id);
  out.commands = await deviceCommandsFor(env, srv.sub, d.id);
}

/** The /server/<sub>/device/* and /local-control routes. Returns a Response, or null when the path is not one of these. */
async function deviceServerRoutes(env, s, who, role, rest, method, body, ctx) {
  const superAdmin = role === "super";
  if (rest === "/local-control" && method === "POST") {
    if (!superAdmin) return json({ error: "Only the main administrator can turn device control on or off." }, 403);
    if (typeof body.on !== "boolean") return json({ error: "Choose on or off." }, 400);
    await run(env, "UPDATE servers SET local_control = ? WHERE sub = ?", body.on ? 1 : 0, s.sub);
    await heat(env, s.sub, Date.now(), true);   // PCs report in fast for a few minutes, so the change reaches them quickly
    await audit(env, who, s.sub, "Local control changed", body.on ? "Device control turned on" : "Device control turned off — PCs ignore all device rules");
    return json({ ok: true, localControl: body.on });
  }
  if (rest === "/device/rules" && method === "GET") {
    const rows = await all(env, "SELECT pc_id, json, rev FROM device_rules WHERE sub = ?", s.sub);
    const perPc = {};
    for (const r of rows) if (r.pc_id !== "*") perPc[r.pc_id] = deviceRowRules(r.json);
    const star = rows.find((r) => r.pc_id === "*");
    return json({ localControl: s.local_control === 1, default: star ? deviceRowRules(star.json) : deviceRowRules(null), perPc });
  }
  if (rest === "/device/rules" && method === "POST") {
    if (!superAdmin) return json({ error: "Only the main administrator can change device rules." }, 403);
    const pc = body.pc === "*" || body.pc === undefined || body.pc === null || body.pc === "" ? "*" : String(body.pc);
    if (pc !== "*" && (!/^[0-9a-f]{24}$/.test(pc) || !(await one(env, "SELECT 1 AS x FROM devices WHERE id = ? AND sub = ?", pc, s.sub))))
      return json({ error: "That PC is not on this server." }, 404);
    const parsed = normDeviceRules(body.rules === undefined ? body : body.rules);
    if (parsed.error) return json({ error: parsed.error }, 400);
    const cur = await one(env, "SELECT json, rev FROM device_rules WHERE sub = ? AND pc_id = ?", s.sub, pc);
    let obj = {}; try { obj = cur && cur.json ? JSON.parse(cur.json) : {}; } catch { obj = {}; }
    Object.assign(obj, parsed.rules);
    await run(env, `INSERT INTO device_rules (sub, pc_id, json, rev) VALUES (?, ?, ?, 1)
        ON CONFLICT(sub, pc_id) DO UPDATE SET json = excluded.json, rev = device_rules.rev + 1`, s.sub, pc, JSON.stringify(obj));
    await heat(env, s.sub, Date.now(), true);
    await audit(env, who, s.sub, "Device rules changed", (pc === "*" ? "All PCs" : "PC " + pc) + ": " + Object.keys(parsed.rules).join(", "));
    return json({ ok: true, rules: deviceRowRules(JSON.stringify(obj)) });
  }
  if (rest === "/device/command" && method === "POST") {
    if (!superAdmin) return json({ error: "Only the main administrator can send device commands." }, 403);
    const kind = String(body.kind || "");
    if (!DEVICE_CMD_KINDS.has(kind)) return json({ error: "Choose a device command." }, 400);
    const pc = body.pc === "*" ? "*" : String(body.pc || "");
    const at = typeof body.at === "string" && /^\d{4}-\d{2}-\d{2}T/.test(body.at) && Number.isFinite(Date.parse(body.at)) ? body.at : null;
    const textVal = kind === "message" ? plainText(body.text, 300) : (kind === "shutdown" || kind === "restart" || kind === "signout" ? plainText(body.text, 300) : "");
    if (kind === "message" && !textVal) return json({ error: "Write the message to show." }, 400);
    let targets;
    if (pc === "*") targets = (await all(env, "SELECT id FROM devices WHERE sub = ? AND status = 'active' ORDER BY pc_name LIMIT ?", s.sub, DEVICE_CMD_FANOUT)).map((r) => r.id);
    else {
      if (!/^[0-9a-f]{24}$/.test(pc) || !(await one(env, "SELECT 1 AS x FROM devices WHERE id = ? AND sub = ?", pc, s.sub))) return json({ error: "That PC is not on this server." }, 404);
      targets = [pc];
    }
    if (!targets.length) return json({ error: "No active PC to send this to." }, 409);
    const now = Date.now();
    const stmts = targets.map((id) => env.DB.prepare("INSERT INTO device_commands (id, sub, pc_id, kind, at, text, by, created, acked) VALUES (?, ?, ?, ?, ?, ?, ?, ?, 0)")
      .bind(randHex(6), s.sub, id, kind, at, textVal || null, who, now));
    for (let i = 0; i < stmts.length; i += 50) await env.DB.batch(stmts.slice(i, i + 50));
    await heat(env, s.sub, now, true);
    await audit(env, who, s.sub, "Device command", kind + " → " + (pc === "*" ? targets.length + " PCs" : "1 PC"));
    return json({ ok: true, sent: targets.length });
  }
  if (rest === "/device/commands" && method === "GET") {
    const rows = await all(env, `SELECT c.id, c.pc_id AS pcId, c.kind, c.at, c.text, c.by, c.created, d.pc_name AS pc
        FROM device_commands c JOIN devices d ON d.id = c.pc_id AND d.sub = c.sub
        WHERE c.sub = ? AND c.acked = 0 AND c.created > ? ORDER BY c.created DESC LIMIT 200`, s.sub, Date.now() - 86400_000);
    return json({ commands: rows });
  }
  // 2.9: the commands of the last 7 days, done or waiting, newest first (the "Command history" of Local PCs and devices)
  if (rest === "/device/history" && method === "GET") {
    const rows = await all(env, `SELECT c.id, c.pc_id AS pcId, c.kind, c.text, c.by, c.created, c.acked, d.pc_name AS pc, d.alias
        FROM device_commands c LEFT JOIN devices d ON d.id = c.pc_id AND d.sub = c.sub
        WHERE c.sub = ? AND c.created > ? ORDER BY c.created DESC LIMIT 300`, s.sub, Date.now() - 7 * 86400_000);
    return json({ commands: rows.map((r) => ({ ...r, acked: r.acked === 1 })) });
  }
  if (rest === "/device/browser" && method === "GET") {   // 2.9: one PC's browser history (?pc=&from=&to=&tz=&q=&user=&page=)
    const pc = String(ctx.url.searchParams.get("pc") || "");
    if (!/^[0-9a-f]{24}$/.test(pc)) return json({ error: "Choose a PC." }, 400);
    if (!(await one(env, "SELECT id FROM devices WHERE id = ? AND sub = ?", pc, s.sub))) return json({ error: "PC not found." }, 404);
    return json(await pcHistoryQuery(env, s.sub, pc, ctx.url.searchParams));
  }
  if (rest === "/device/inventory" && method === "GET") {
    const rows = await all(env, `SELECT i.pc_id AS pcId, i.json, i.updated, d.pc_name AS pc, d.win_user AS user, d.status
        FROM device_inventory i JOIN devices d ON d.id = i.pc_id AND d.sub = i.sub WHERE i.sub = ? ORDER BY d.pc_name`, s.sub);
    const out = rows.map((r) => { let v = {}; try { v = r.json ? JSON.parse(r.json) : {}; } catch { v = {}; }
      return { pcId: r.pcId, pc: r.pc, user: r.user, status: r.status, updated: r.updated, inventory: v.inventory || null, lock: v.lock || null, shots: v.shots || 0, diag: v.diag || null }; });
    return json({ localControl: s.local_control === 1, pcs: out });
  }
  if (rest === "/device/shots" && method === "GET")
    return await relayCall(env, { s, who, role, method, path: "/api/shots", search: safeSearch(ctx.url), bodyText: "" });
  if (rest === "/device/shot" && method === "GET")
    return await relayCall(env, { s, who, role, method, path: "/api/shots.file", search: safeSearch(ctx.url), bodyText: "" });
  return null;
}

// ───────── 2.9: browser history of managed PCs ─────────
const PC_HISTORY_DAYS = 60;
const PC_HISTORY_BATCH = 300;
const PC_HISTORY_PAGE = 50;
/** Stores the visits a PC sent (at most PC_HISTORY_BATCH a check-in); now and then removes what is older than PC_HISTORY_DAYS. */
async function pcHistoryStore(env, sub, pcId, list) {
  const now = Date.now(), oldest = now - PC_HISTORY_DAYS * 86400_000;
  const rows = list.slice(0, PC_HISTORY_BATCH).map((v) => (v && typeof v === "object" ? v : {}))
    .map((v) => ({ at: Number(v.at), user: plainText(v.user, 80), browser: v.browser === "Edge" ? "Edge" : "Chrome", url: String(v.url || "").slice(0, 600), title: plainText(v.title, 200) }))
    .filter((v) => Number.isFinite(v.at) && v.at > oldest && v.at < now + 86400_000 && /^https?:\/\//i.test(v.url));
  if (!rows.length) return 0;
  await env.DB.batch(rows.map((v) => env.DB.prepare("INSERT INTO device_history (sub, pc_id, at, user, browser, url, title) VALUES (?, ?, ?, ?, ?, ?, ?)")
    .bind(sub, pcId, Math.round(v.at), v.user, v.browser, v.url, v.title)));
  if (Math.random() < 0.02) await run(env, "DELETE FROM device_history WHERE at < ?", oldest);
  return rows.length;
}
/** "yyyy-mm-dd" in the viewer's time zone (tz = minutes as Date.getTimezoneOffset gives them) to the Unix ms of that day's start. */
function dayStartMs(day, tz) {
  const m = /^(\d{4})-(\d{2})-(\d{2})$/.exec(String(day || ""));
  if (!m) return null;
  return Date.UTC(+m[1], +m[2] - 1, +m[3]) + tz * 60_000;
}
const hostOf = (u) => { try { const h = new URL(u).hostname; return h.startsWith("www.") ? h.slice(4) : h; } catch { return ""; } };
/** One PC's visits of a date range (31 days at most), newest first, a page at a time, with its people and most visited sites. */
async function pcHistoryQuery(env, sub, pcId, sp) {
  const tz = Math.max(-840, Math.min(840, parseInt(sp.get("tz") || "0", 10) || 0));
  const todayStr = new Date(Date.now() - tz * 60_000).toISOString().slice(0, 10);
  let to = dayStartMs(sp.get("to"), tz) ?? dayStartMs(todayStr, tz);
  let from = dayStartMs(sp.get("from"), tz) ?? to;
  if (from > to) [from, to] = [to, from];
  if (to - from > 30 * 86400_000) from = to - 30 * 86400_000;
  const end = to + 86400_000;
  const user = String(sp.get("user") || "").trim().slice(0, 80), q = String(sp.get("q") || "").trim().slice(0, 100);
  let where = "sub = ? AND pc_id = ? AND at >= ? AND at < ?"; const args = [sub, pcId, from, end];
  const users = await all(env, `SELECT user, COUNT(*) AS count FROM device_history WHERE ${where} GROUP BY user ORDER BY count DESC LIMIT 50`, ...args);
  if (user) { where += " AND user = ?"; args.push(user); }
  if (q) { where += " AND (url LIKE ? OR title LIKE ?)"; const like = "%" + q.replace(/[%_]/g, "") + "%"; args.push(like, like); }
  const total = (await one(env, `SELECT COUNT(*) AS n FROM device_history WHERE ${where}`, ...args)).n;
  const pages = Math.max(1, Math.ceil(total / PC_HISTORY_PAGE));
  const page = Math.min(Math.max(0, parseInt(sp.get("page") || "0", 10) || 0), pages - 1);
  const items = await all(env, `SELECT at, user, browser, url, title FROM device_history WHERE ${where} ORDER BY at DESC LIMIT ? OFFSET ?`, ...args, PC_HISTORY_PAGE, page * PC_HISTORY_PAGE);
  const recent = await all(env, `SELECT url FROM device_history WHERE ${where} ORDER BY at DESC LIMIT 2000`, ...args);
  const counts = new Map(); for (const r of recent) { const h = hostOf(r.url); if (h) counts.set(h, (counts.get(h) || 0) + 1); }
  const sites = [...counts].sort((a, b) => b[1] - a[1]).slice(0, 10).map(([site, count]) => ({ site, count }));
  const day = (ms) => new Date(ms - tz * 60_000).toISOString().slice(0, 10);
  return { from: day(from), to: day(to), keepDays: PC_HISTORY_DAYS, users, sites, total, page, pages, pageSize: PC_HISTORY_PAGE, items };
}

/** The screenshot key for a server, PC, date (yyyymmdd) and time (hhmmss) with a little randomness so two in the same second do not clash. */
function shotKey(sub, pcId, at) {
  const d = new Date(at);
  const p = (n) => String(n).padStart(2, "0");
  const date = "" + d.getUTCFullYear() + p(d.getUTCMonth() + 1) + p(d.getUTCDate());
  const time = "" + p(d.getUTCHours()) + p(d.getUTCMinutes()) + p(d.getUTCSeconds());
  return `shots/${sub}/${pcId}/${date}/${time}-${randHex(3)}.jpg`;
}

/** POST /api/pc/shot: a tunnel PC uploads one screenshot (the JPEG is the body). Device headers like the release download; stored in R2 for the monitor to pull. */
async function pcShotUpload(request, env) {
  if (!env.FILES) return json({ error: "no_store" }, 503);
  const id = request.headers.get("X-Device-Id") || "", secret = request.headers.get("X-Device-Secret") || "";
  const row = /^[0-9a-f]{24}$/.test(id) ? await one(env, "SELECT * FROM devices WHERE id = ?", id) : null;
  if (!row || !secret || (await sha256(secret)) !== row.secret_hash) return json({ status: "unknown" }, 404);
  if (row.status !== "active") return json({ error: "blocked" }, 403);
  const srv = await one(env, "SELECT local_control FROM servers WHERE sub = ?", row.sub);
  if (!srv || srv.local_control !== 1) return json({ error: "off" }, 409);
  const len = parseInt(request.headers.get("Content-Length") || "", 10);
  if (Number.isFinite(len) && len > DEVICE_SHOT_MAX_BYTES) return json({ error: "too_large" }, 413);
  const limited = await downloadLimited(env, `shot:${row.id}`, DEVICE_SHOT_PER_DAY);
  if (limited) return limited;
  const buf = new Uint8Array(await request.arrayBuffer());
  if (!buf.byteLength || buf.byteLength > DEVICE_SHOT_MAX_BYTES) return json({ error: "bad_shot" }, 400);
  const at = Date.parse(request.headers.get("X-Shot-At") || "") || Date.now();
  await env.FILES.put(shotKey(row.sub, row.id, at), buf, { httpMetadata: { contentType: "image/jpeg" }, customMetadata: { sub: row.sub, pc: row.id } });
  return json({ ok: true });
}

/** POST /api/agent/shots: the server's monitor pulls a batch of uploaded screenshots (base64) and the service deletes them from the store. */
async function agentShots(request, env) {
  const s = await agentServer(request, env);
  if (!s) return json({ error: "unknown_server" }, 403);
  if (!env.FILES) return json({ shots: [] });
  const listed = await env.FILES.list({ prefix: `shots/${s.sub}/`, limit: DEVICE_SHOTS_BATCH });
  const shots = [];
  for (const obj of (listed.objects || [])) {
    try {
      const got = await env.FILES.get(obj.key);
      if (got) {
        const bytes = new Uint8Array(await got.arrayBuffer());
        const parts = obj.key.split("/");   // shots / <sub> / <pc> / <date> / <time>.jpg
        shots.push({ key: obj.key, pc: parts[2] || "", date: parts[3] || "", name: parts[4] || "", data: b64(bytes) });
      }
      await env.FILES.delete(obj.key);
    } catch (e) { console.error("shot pull", e && e.message ? e.message : e); }
  }
  return json({ shots });
}

// ───────── 2.9: connection diagnosis (the end user's "Why can't I connect?" button) ─────────
const DIAG_MAIL_PER_HOURS = 1;   // at most one e-mail per PC per this many hours
/**
 * POST /api/device/diag {id, secret, service, port, net, mode, app}: the PC says what it sees locally (is the background service running, is the
 * local port open, does it have internet); the service adds what it knows (is the server online, is the Remote Desktop port open, the link, is the
 * PC blocked), works out the likely reasons, records the problem on the PC and e-mails the server's admins (and the organisation's local admins
 * who look after the PC), at most once an hour per PC. Returns the reasons, a verdict, and whether the problem is at the PC's end.
 */
async function deviceDiag(request, env) {
  const { d, b } = await deviceAuthBody(request, env);
  if (!d) return json({ status: "unknown" }, 404);
  const s = await one(env, "SELECT * FROM servers WHERE sub = ?", d.sub);
  const now = Date.now();
  let stats = {}; try { stats = s && s.stats ? JSON.parse(s.stats) : {}; } catch { stats = {}; }
  const serverOnline = !!(s && s.last_seen && now - s.last_seen < 3 * 60_000);
  const portState = stats.port || null;                 // open | allowlist | closed | pending
  const link = stats.link || null;
  const linkMode = s ? s.link_mode : (b.mode || null);
  const blocked = d.status !== "active";
  const svc = b.service === true, portOpen = b.port === true, net = b.net !== false;

  const reasons = [];
  let atYourEnd = false, verdict = "";
  if (!net) { reasons.push("This PC has no internet connection."); atYourEnd = true; verdict = "This PC cannot reach the internet. Check its Wi-Fi or network cable, then try again."; }
  else if (blocked) { reasons.push("This PC has been blocked by the administrator."); verdict = "This PC has been blocked. Contact your administrator."; }
  else if (!svc) { reasons.push("The SI Remote background service is not running on this PC."); atYourEnd = true; verdict = "The SI Remote background service is not running. Restart this PC; if it keeps happening, tell your administrator."; }
  else if (!serverOnline) { reasons.push("The server is not reporting in — it may be switched off, restarting or offline."); verdict = "The office server appears to be switched off or offline. Your administrator has been told."; }
  else if (linkMode === "direct" && portState === "closed") { reasons.push("The Remote Desktop port on the server is closed to this PC."); verdict = "The server is not accepting connections right now. Your administrator has been told."; }
  else if (linkMode === "direct" && portState === "allowlist") { reasons.push("The server only accepts a list of addresses, and this PC's address may not be on it."); verdict = "The server only accepts certain locations. Your administrator has been told."; }
  else if (!portOpen) { reasons.push("The SI Remote connector could not open its local connection on this PC."); verdict = "SI Remote could not open its connection on this PC. Restart this PC; if it keeps happening, tell your administrator."; atYourEnd = true; }
  else if (link === false || link === "down") { reasons.push("The link between the server and SI Remote is down."); verdict = "The connection to the server is down right now. Your administrator has been told."; }
  else { reasons.push("No clear cause found. The sign-in details may be wrong, or the problem may be brief — try again."); verdict = "No clear problem was found. Check the user name and password, then try again."; }

  // record it on the PC (the admin sees it in the PC's details)
  try {
    const cur = await one(env, "SELECT json FROM device_inventory WHERE sub = ? AND pc_id = ?", d.sub, d.id);
    let obj = {}; try { obj = cur && cur.json ? JSON.parse(cur.json) : {}; } catch { obj = {}; }
    obj.diag = { at: now, reasons, atYourEnd, serverOnline, portState, link, blocked, service: svc, port: portOpen, net, by: clean(b.user, 80) };
    const text = JSON.stringify(obj);
    if (text.length <= DEVICE_INV_MAX_BYTES)
      await run(env, `INSERT INTO device_inventory (sub, pc_id, json, updated) VALUES (?, ?, ?, ?)
          ON CONFLICT(sub, pc_id) DO UPDATE SET json = excluded.json, updated = excluded.updated`, d.sub, d.id, text, now);
  } catch (e) { console.error("diag store", e && e.message); }
  await audit(env, d.win_user || d.pc_name || "PC", d.sub, "Connection problem", `${d.pc_name}: ${reasons[0]}`).catch(() => {});

  // e-mail the admins, at most once an hour per PC (a flapping PC must not fill mailboxes)
  if (!atYourEnd || !svc || !net) {
    const gate = `diagmail:${d.id}`;
    if (!(await env.REQS.get(gate))) {
      await env.REQS.put(gate, "1", { expirationTtl: DIAG_MAIL_PER_HOURS * 3600 });
      try {
        const org = s && s.org_id ? await one(env, "SELECT name FROM orgs WHERE id = ?", s.org_id) : null;
        const people = await careMailTo(env, d);
        await sendMail(env, people, `${s ? s.label : d.sub}: ${d.pc_name} cannot connect`, diagEmail(s, d, org, reasons, { serverOnline, portState, link, blocked }));
      } catch (e) { console.error("diag mail", e && e.message); }
    }
  }
  return json({ ok: true, reasons, verdict, atYourEnd, serverOnline, portState, link, blocked });
}

function diagEmail(s, d, org, reasons, state) {
  const when = (ms) => new Date(ms).toLocaleString("en-IN", { timeZone: "Asia/Kolkata" });
  const row = (k, v) => `<tr><td style="color:#5B5B57;padding:2px 10px 2px 0">${esc(k)}</td><td><b>${esc(v)}</b></td></tr>`;
  return mailShell(`
    <h2 style="margin:0 0 12px;font-size:20px">A PC cannot connect</h2>
    <p>${esc(d.pc_name || "A PC")}${d.win_user ? " (" + esc(d.win_user) + ")" : ""} could not connect to <b>${esc(s ? s.label : d.sub)}</b> through SI Remote.</p>
    <p style="margin:0 0 4px"><b>Likely reasons</b></p>
    <ul style="padding-left:18px;margin:0 0 12px">${reasons.map((r) => `<li style="margin:4px 0">${esc(r)}</li>`).join("")}</ul>
    <table style="font-size:13px;border-collapse:collapse">
      ${org ? row("Organisation", org.name) : ""}
      ${row("Server", s ? s.label : d.sub)}
      ${row("PC", d.pc_name || "")}
      ${row("Windows user", d.win_user || "")}
      ${row("Server reporting in", state.serverOnline ? "Yes" : "No")}
      ${row("Remote Desktop port", state.portState || "unknown")}
      ${row("This PC blocked", state.blocked ? "Yes" : "No")}
      ${row("Checked", when(Date.now()))}
    </table>
    <p style="margin-top:14px">Open <b>SI Remote → Admin</b>, choose the server and open the PC for more, or <b>Security</b> to check the Remote Desktop port.</p>`);
}
