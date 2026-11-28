// ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
// 4.7: Remote help on MeshCentral (self-hosted at MESH_URL; see claude/Spec-4.5-meshcentral.md).
//   Variables: MESH_URL (https://help.shavi.in), MESH_USER (the MeshCentral administrator's user name), MESH_KEY (secret: the login-token key,
//   printed by `node meshcentral --logintokenkey`). With any of them missing everything here is off and the old Remote help keeps working.
//   The Worker talks to MeshCentral over its control websocket (control.ashx), signed in with a login cookie made from MESH_KEY, so the
//   administrator's password and 2FA are never needed here.
//   Groups: one per organisation, "SI Remote PCs" for PCs of servers without one, and "Servers". PC groups ask the person before anyone
//   sees the screen, opens files or a terminal, and show a bar while it lasts; the Servers group only notifies (nobody sits at a server).
//   PCs and servers get the agent's download link in their check-in / heartbeat answer (mesh:{ group, install, install32, service }) and
//   report the node id back (mesh:{ node, group }).
//   "Remote help…" (POST /mesh/open): super-admins open the screen as the MeshCentral administrator; everybody else as their own MeshCentral
//   user (made here on first use, random password nobody knows), given rights on that one device only: screen, mouse/keyboard and files,
//   never the terminal. The link signs them in for at most an hour.
// ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

const MESH_GROUP_NONE = "SI Remote PCs";
const MESH_GROUP_SERVERS = "Servers";
const MESH_CONSENT_PC = 8 | 16 | 32 | 64;       // ask before desktop, terminal, files; privacy bar
const MESH_CONSENT_SERVER = 1 | 2 | 4 | 64;     // notify only (no person at a server); privacy bar
const MESH_RIGHTS_HELPER = 8 | 512 | 2048;      // remote control (screen, mouse, keyboard, files), no terminal, no Intel AMT
const MESH_WAIT_MS = 12_000;
const MESH_NODE_RE = /^(node\/[^/]*\/)?[A-Za-z0-9@$+/=_-]{20,100}$/;
const MESH_SERVICE = "SIRemoteHelp";

function meshSchema(env) {
  return [
    env.DB.prepare(`CREATE TABLE IF NOT EXISTS mesh_groups (gkey TEXT PRIMARY KEY, meshid TEXT, name TEXT, created INTEGER)`),
    env.DB.prepare(`CREATE TABLE IF NOT EXISTS mesh_nodes (kind TEXT, sub TEXT, pc_id TEXT, node TEXT, gkey TEXT, updated INTEGER, PRIMARY KEY (kind, sub, pc_id))`),
    env.DB.prepare(`CREATE TABLE IF NOT EXISTS mesh_users (email TEXT PRIMARY KEY, muser TEXT, created INTEGER)`),
  ];
}

function meshOn(env) {
  return /^https:\/\/[a-z0-9.-]+(:\d+)?\/?$/i.test(String(env.MESH_URL || "").trim()) && !!String(env.MESH_USER || "").trim()
    && /^[0-9a-f]{64,}$/i.test(String(env.MESH_KEY || "").trim());
}
const meshBase = (env) => String(env.MESH_URL).trim().replace(/\/+$/, "");
const meshAdminId = (env) => "user//" + String(env.MESH_USER).trim().toLowerCase();
const meshShort = (id) => String(id || "").split("/").pop();
/** The node id as MeshCentral's page reads it from gotonode: raw ($ and @ kept; the page does not decode %24/%40). Only id characters pass. */
const meshGoto = (id) => meshShort(id).replace(/[^A-Za-z0-9@$_-]/g, "");

/** A MeshCentral login cookie (as its encodeCookie: AES-256-GCM with the first 32 bytes of the key; iv | tag | data, base64 with @ and $). */
async function meshCookie(env, o) {
  const hex = String(env.MESH_KEY).trim();
  const raw = new Uint8Array(hex.match(/../g).map((h) => parseInt(h, 16))).slice(0, 32);
  const key = await crypto.subtle.importKey("raw", raw, "AES-GCM", false, ["encrypt"]);
  const iv = crypto.getRandomValues(new Uint8Array(12));
  const data = enc(JSON.stringify({ ...o, time: Math.floor(Date.now() / 1000) }));
  const sealed = new Uint8Array(await crypto.subtle.encrypt({ name: "AES-GCM", iv, tagLength: 128 }, key, data));   // data | tag
  const out = new Uint8Array(12 + sealed.length);
  out.set(iv, 0); out.set(sealed.slice(sealed.length - 16), 12); out.set(sealed.slice(0, sealed.length - 16), 28);
  return b64(out).replace(/\+/g, "@").replace(/\//g, "$");
}

function meshWithin(p, what) {
  let t;
  return Promise.race([p, new Promise((_, rej) => { t = setTimeout(() => rej(new Error(what)), MESH_WAIT_MS); })]).finally(() => clearTimeout(t));
}

/** Opens the control websocket as the MeshCentral administrator, runs fn(ask) and closes. ask(msg) sends one command and waits for its answer. */
async function meshSession(env, fn) {
  const auth = await meshCookie(env, { u: meshAdminId(env), a: 3 });
  const resp = await fetch(meshBase(env) + "/control.ashx?auth=" + encodeURIComponent(auth), { headers: { Upgrade: "websocket" } });
  const ws = resp.webSocket;
  if (!ws) throw new Error(`The help server refused the connection (HTTP ${resp.status}).`);
  ws.accept();
  const waiting = new Map();
  let onReady, onFail;
  const ready = new Promise((res, rej) => { onReady = res; onFail = rej; });
  const failAll = (e) => { onFail(e); for (const w of waiting.values()) w.rej(e); waiting.clear(); };
  ws.addEventListener("message", (ev) => {
    let m;
    try { m = JSON.parse(typeof ev.data === "string" ? ev.data : dec(ev.data)); } catch { return; }
    if (!m || typeof m !== "object") return;
    if (m.action === "close") { failAll(new Error("The help server did not accept the sign-in (" + (m.cause || m.msg || "closed") + "). Check MESH_USER and MESH_KEY.")); return; }
    if (m.action === "serverinfo" || m.action === "userinfo") onReady();
    const k = m.responseid || m.tag;
    if (k && waiting.has(k)) { waiting.get(k).res(m); waiting.delete(k); }
  });
  ws.addEventListener("close", () => failAll(new Error("The help server closed the connection.")));
  ws.addEventListener("error", () => failAll(new Error("The help server connection failed.")));
  try {
    await meshWithin(ready, "The help server did not answer the sign-in.");
    const ask = (msg) => {
      const id = "si" + randHex(6);
      const p = new Promise((res, rej) => waiting.set(id, { res, rej }));
      ws.send(JSON.stringify({ ...msg, responseid: id, tag: id }));
      return meshWithin(p, `The help server did not answer "${msg.action}".`);
    };
    return await fn(ask);
  } finally { try { ws.close(1000, "done"); } catch { /* already closed */ } }
}

function meshOk(r, what) {
  if (r && r.result !== undefined && r.result !== "ok" && r.result !== true) throw new Error(`${what}: ${typeof r.result === "string" ? r.result : JSON.stringify(r.result)}`);
  return r;
}

/** The meshid of a group (made, and its consent set, the first time). null while a recent failure is being waited out (5 minutes). */
async function meshGroupFor(env, gkey, name, consent) {
  const r = await one(env, "SELECT meshid FROM mesh_groups WHERE gkey = ?", gkey);
  if (r && r.meshid) return r.meshid;
  const gate = `meshg:${gkey}`;
  if (await env.REQS.get(gate)) return null;
  await env.REQS.put(gate, "1", { expirationTtl: 300 });
  const meshid = await meshSession(env, async (ask) => {
    const find = async () => {
      const l = await ask({ action: "meshes" });
      const hit = (Array.isArray(l.meshes) ? l.meshes : []).find((x) => x && x.name === name && !x.deleted);
      return hit ? hit._id : null;
    };
    let id = await find();
    if (!id) {
      const c = meshOk(await ask({ action: "createmesh", meshname: name, meshtype: 2, desc: "SI Remote" }), "Making the group " + name);
      id = c.meshid || (await find());
    }
    if (!id) throw new Error("The group " + name + " was made but not found.");
    meshOk(await ask({ action: "editmesh", meshid: id, consent }), "Setting the consent of " + name);
    return id;
  });
  await run(env, "INSERT OR REPLACE INTO mesh_groups (gkey, meshid, name, created) VALUES (?, ?, ?, ?)", gkey, meshid, name, Date.now());
  await env.REQS.delete(gate);
  return meshid;
}

/** Which group a PC (by its server's organisation) or a server belongs to. */
async function meshGroupOf(env, kind, srv) {
  if (kind === "server") return { gkey: "servers", name: MESH_GROUP_SERVERS, consent: MESH_CONSENT_SERVER };
  if (srv && srv.org_id) {
    const o = await one(env, "SELECT name FROM orgs WHERE id = ?", srv.org_id);
    if (o && o.name) return { gkey: "org:" + srv.org_id, name: String(o.name).slice(0, 60), consent: MESH_CONSENT_PC };
  }
  return { gkey: "none", name: MESH_GROUP_NONE, consent: MESH_CONSENT_PC };
}

function meshNodeId(v) {
  const s = String(v || "").trim();
  if (!MESH_NODE_RE.test(s)) return null;
  return s.startsWith("node/") ? s : "node//" + s.replace(/\+/g, "@").replace(/\//g, "$");
}

/**
 * Check-in (kind "pc", id = the PC's id) or heartbeat (kind "server", id = ""): stores the node id the program reports (b = { node, group })
 * and adds mesh:{ group, install, install32, service } to the answer. Nothing when MeshCentral is not set up.
 */
async function meshApplyPing(env, kind, srv, id, b, out) {
  if (!meshOn(env) || !srv) return;
  const g = await meshGroupOf(env, kind, srv);
  const node = b && typeof b === "object" ? meshNodeId(b.node) : null;
  if (node) {
    const cur = await one(env, "SELECT node, gkey FROM mesh_nodes WHERE kind = ? AND sub = ? AND pc_id = ?", kind, srv.sub, id);
    if (!cur || cur.node !== node || cur.gkey !== g.gkey)
      await run(env, "INSERT OR REPLACE INTO mesh_nodes (kind, sub, pc_id, node, gkey, updated) VALUES (?, ?, ?, ?, ?, ?)", kind, srv.sub, id, node, g.gkey, Date.now());
  }
  const meshid = await meshGroupFor(env, g.gkey, g.name, g.consent).catch((e) => { console.error("mesh group", g.gkey, e && e.message); return null; });
  if (!meshid) return;
  const short = meshShort(meshid);
  const dl = (n) => `${meshBase(env)}/meshagents?id=${n}&meshid=${encodeURIComponent(short)}&installflags=0`;
  out.mesh = { group: short, install: dl(4), install32: dl(3), service: MESH_SERVICE };
}

/** The MeshCentral user a (non-super) admin opens screens as, made on first use; given rights on this one device. */
async function meshHelperFor(env, who, node) {
  const email = String(who).toLowerCase();
  const r = await one(env, "SELECT muser FROM mesh_users WHERE email = ?", email);
  const muser = r ? r.muser : "sih-" + (await sha256(email)).slice(0, 16);
  const uid = "user//" + muser;
  await meshSession(env, async (ask) => {
    if (!r) {
      const a = await ask({ action: "adduser", username: muser, pass: randHex(24) + "Aa1!", realname: email, emailVerified: true, resetNextLogin: false });
      if (a.result && a.result !== "ok" && !/exist/i.test(String(a.result))) throw new Error("Making the help user: " + a.result);
    }
    meshOk(await ask({ action: "adddeviceuser", nodeid: node, userids: [uid], rights: MESH_RIGHTS_HELPER }), "Giving the help user this device");
  });
  if (!r) await run(env, "INSERT OR REPLACE INTO mesh_users (email, muser, created) VALUES (?, ?, ?)", email, muser, Date.now());
  return uid;
}

/** Console routes: GET /mesh/status (super-admins: is the help server reachable?), POST /mesh/open { sub, pc } or { sub, server: true }. */
async function meshRoutes(env, who, path, method, body, ctx = {}) {
  if (path === "/mesh/status" && method === "GET") {
    if (!isSuper(who)) return json({ error: "Only Solution Infotech." }, 403);
    if (!meshOn(env)) return json({ on: false, error: "MESH_URL, MESH_USER and MESH_KEY are not all set (MESH_KEY must be the long hex key)." });
    try {
      const info = await meshSession(env, async (ask) => {
        const l = await ask({ action: "meshes" });
        return { groups: (Array.isArray(l.meshes) ? l.meshes : []).filter((x) => x && !x.deleted).map((x) => x.name) };
      });
      const known = await all(env, "SELECT gkey, name FROM mesh_groups ORDER BY name");
      const nodes = await one(env, "SELECT COUNT(*) AS n FROM mesh_nodes");
      return json({ on: true, url: meshBase(env), user: String(env.MESH_USER).trim(), signedIn: true, groups: info.groups, made: known, devicesReported: nodes ? nodes.n : 0 });
    } catch (e) { return json({ on: true, url: meshBase(env), signedIn: false, error: String(e && e.message || e) }, 502); }
  }

  // 4.7 test page (super-admins): links to one PC's screen made in different ways, to find which one MeshCentral accepts.
  if (path === "/mesh/testlinks" && method === "GET") {
    if (!isSuper(who)) return json({ error: "Only Solution Infotech." }, 403);
    if (!meshOn(env)) return json({ error: "The help server is not set up." }, 409);
    const name = String(new URL(ctx.url).searchParams.get("name") || "").trim();
    const rows = await all(env, `SELECT n.node, d.pc_name, d.alias FROM mesh_nodes n LEFT JOIN devices d ON d.id = n.pc_id AND d.sub = n.sub
      WHERE n.kind = 'pc' AND (? = '' OR UPPER(d.pc_name) = UPPER(?) OR UPPER(d.alias) = UPPER(?)) ORDER BY n.updated DESC LIMIT 5`, name, name, name);
    if (!rows.length) return json({ error: "No PC with the help agent" + (name ? " named " + name : "") + "." }, 404);
    const n = meshShort(rows[0].node), b = meshBase(env), tk = async () => encodeURIComponent(await meshCookie(env, { u: meshAdminId(env), a: 3 }));
    const links = [
      ["A", "as the button does it (screen, menus hidden)", `${b}/?login=${await tk()}&gotonode=${meshGoto(n)}&viewmode=11&hide=31`],
      ["B", "screen, menus shown", `${b}/?login=${await tk()}&gotonode=${meshGoto(n)}&viewmode=11`],
      ["C", "the PC's page only", `${b}/?login=${await tk()}&gotonode=${meshGoto(n)}`],
      ["D", "sign-in only", `${b}/?login=${await tk()}`],
    ];
    const body = `<p>PC: <b>${esc(rows[0].alias || rows[0].pc_name || "?")}</b>. Close every help.shavi.in tab, then open each link, click Connect on the Desktop tab if needed, and note which ones show the screen. The links work for one hour.</p>` +
      links.map(([k, what, u]) => `<p><b>${k}</b> – ${esc(what)}<br><a href="${esc(u)}" target="_blank" rel="noopener">Open link ${k}</a></p>`).join("");
    return new Response(page("Remote help test links", body, 640), { headers: pageHeaders({ "Content-Security-Policy": "default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; frame-ancestors 'none'" }) });
  }

  if (path === "/mesh/open" && method === "POST") {
    if (!meshOn(env)) return json({ error: "The new Remote help is not set up.", fallback: true }, 409);
    const sub = String(body.sub || ""), pcId = String(body.pc || "");
    let kind, label, acc;
    if (pcId) {
      const d = /^[0-9a-f]{24}$/.test(pcId) ? await one(env, "SELECT * FROM devices WHERE id = ? AND sub = ?", pcId, sub) : null;
      acc = await pcHelpAccess(env, who, d);
      if (!d || !acc) return json({ error: "PC not found." }, 404);
      if (!acc.assist) return json({ error: "You may not see the screens of PCs." }, 403);
      if (d.status !== "active") return json({ error: "This PC is blocked." }, 409);
      kind = "pc"; label = d.alias || d.pc_name;
    } else if (body.server === true) {
      const s = await one(env, "SELECT sub, label FROM servers WHERE sub = ?", sub);
      if (!s) return json({ error: "Server not found." }, 404);
      if (!isSuper(who) && !(await one(env, "SELECT 1 AS x FROM admins WHERE sub = ? AND email = ?", sub, who))) return json({ error: "Server not found." }, 404);
      kind = "server"; label = s.label;
    } else return json({ error: "Choose a PC or the server." }, 400);
    const n = await one(env, "SELECT node FROM mesh_nodes WHERE kind = ? AND sub = ? AND pc_id = ?", kind, sub, kind === "pc" ? pcId : "");
    if (!n) return json({ error: `Remote help is not installed on ${kind === "pc" ? "this PC" : "this server"} yet. It installs itself at the next check-in (within about 5 minutes) once the program is updated; try again then.`, fallback: true }, 409);
    let uid;
    try { uid = isSuper(who) ? meshAdminId(env) : await meshHelperFor(env, who, n.node); }
    catch (e) { return json({ error: "The help server could not be reached: " + (e && e.message || e) }, 502); }
    const token = await meshCookie(env, { u: uid, a: 3 });
    const url = `${meshBase(env)}/?login=${encodeURIComponent(token)}&gotonode=${meshGoto(n.node)}&viewmode=11&hide=31`;
    await audit(env, who, sub, "Remote help opened", label);
    return json({ ok: true, url, name: label });
  }
  return null;
}
