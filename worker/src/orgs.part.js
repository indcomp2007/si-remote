// ───────────────────────── SI Remote 2.8: organisations, tags, local admins, locks ─────────────────────────
//
// Joined after updates.part.js by build.mjs, so it shares the scope of the other parts.
//
// An organisation is the client behind one or more servers and the office PCs and laptops of those servers.
//   orgs        id, name (unique, any case). servers.org_id points at it; servers.client keeps the organisation's name (the 2.5 field).
//   org_tags    the tags of an organisation (HO, Branch by default; admins add their own). devices.tag is one of them, or NULL for a new PC.
//   org_admins  the local admins of an organisation and their right B ("Local network & users"): which tags (["*"] = all) and which of the
//               ORG_PERMS. Right A ("Server monitoring & changes") is NOT stored here: it is the 1.5 `admins` table (sub, email), one row per
//               server, so every server route keeps working unchanged. The organisation screens read and write both.
//   org_locks   rules a super-admin locked for the organisation ("set by Solution Infotech"); local admins cannot change them.
//
// Super-admins see and do everything. A local admin sees the organisations where they have right B or right A on at least one server.
// Organisations are made from the client names servers already have (orgLink), so nothing has to be set up again after the update.

const ORG_ID_RE = "(o[0-9a-f]{12})";
const ORG_NAME_MAX = 80, ORG_TAG_MAX = 24, ORG_TAGS_MAX = 30, ORG_ADMIN_NAME_MAX = 60, PC_ASSIGNED_MAX = 60;
const ORG_TAGS_DEFAULT = ["HO", "Branch"];
/** What right B may include. Each is one tick on the local admin screen. */
const ORG_PERMS = ["approve", "users", "programs", "websites", "devices", "shots", "location", "power", "wipe", "assist"];   // 2.9: assist = remote help (with the person's OK)
const ORG_PERMS_DEFAULT = ["approve", "users", "programs", "websites", "location", "power"];
/** The rules a super-admin can lock for an organisation. */
const ORG_LOCK_KEYS = ["usb", "screenshots", "inventory", "hours", "rdp", "web"];
const ORG_LOCK_WORDS = { usb: "USB drives", screenshots: "Screenshots", inventory: "Inventory", hours: "Working hours", rdp: "Remote desktop access", web: "Website filter" };
const ORG_PCS_MAX = 2000;
const PC_ALIAS_MAX = 60;
// 2.9: the organisation's own columns (added to databases made by 2.8): the local PCs the client pays for (0 = unlimited; more only warns)
const ORG_COLUMNS = [["local_committed", "INTEGER NOT NULL DEFAULT 0"]];
const ORG_LOCAL_HOST = "local.siremote.invalid";   // the "server" address in an organisation key: nothing is there, a local PC never opens a remote screen
const ORG_LOCKED_ERROR = (key) => `${ORG_LOCK_WORDS[key] || key} is set by Solution Infotech and cannot be changed here.`;

function orgsSchema(env) {
  return [
    env.DB.prepare(`CREATE TABLE IF NOT EXISTS orgs (id TEXT PRIMARY KEY, name TEXT NOT NULL, created_at INTEGER, created_by TEXT)`),
    env.DB.prepare(`CREATE UNIQUE INDEX IF NOT EXISTS orgs_name ON orgs (name COLLATE NOCASE)`),
    env.DB.prepare(`CREATE TABLE IF NOT EXISTS org_tags (org_id TEXT, tag TEXT, sort INTEGER NOT NULL DEFAULT 0, PRIMARY KEY (org_id, tag))`),
    env.DB.prepare(`CREATE TABLE IF NOT EXISTS org_admins (org_id TEXT, email TEXT, name TEXT, b INTEGER NOT NULL DEFAULT 0, tags TEXT, perms TEXT,
      added_by TEXT, added_at INTEGER, PRIMARY KEY (org_id, email))`),
    env.DB.prepare(`CREATE INDEX IF NOT EXISTS org_admins_email ON org_admins (email)`),
    env.DB.prepare(`CREATE TABLE IF NOT EXISTS org_locks (org_id TEXT, key TEXT, by TEXT, at INTEGER, PRIMARY KEY (org_id, key))`),
  ];
}

const parseList = (text) => { try { const v = JSON.parse(text || "[]"); return Array.isArray(v) ? v.map(String) : []; } catch { return []; } };
const orgTagClean = (v) => plainText(v, ORG_TAG_MAX + 1).replace(/[,"\\]/g, "").trim();
const sameText = (a, b) => String(a || "").localeCompare(String(b || ""), undefined, { sensitivity: "base" }) === 0;

async function orgById(env, id) { return id ? await one(env, "SELECT * FROM orgs WHERE id = ?", id) : null; }
async function orgTags(env, id) { return (await all(env, "SELECT tag FROM org_tags WHERE org_id = ? ORDER BY sort, tag", id)).map((r) => r.tag); }

/** The organisation with this name (any case), made with the default tags when there is none yet. */
async function orgByName(env, name, who) {
  const n = plainText(name, ORG_NAME_MAX);
  if (!n) return null;
  const found = await one(env, "SELECT * FROM orgs WHERE name = ? COLLATE NOCASE", n);
  if (found) return found;
  const id = "o" + randHex(6);
  try {
    await run(env, "INSERT INTO orgs (id, name, created_at, created_by) VALUES (?, ?, ?, ?)", id, n, Date.now(), who || null);
  } catch (e) {
    const again = await one(env, "SELECT * FROM orgs WHERE name = ? COLLATE NOCASE", n);   // another request made it at the same moment
    if (again) return again;
    throw e;
  }
  await env.DB.batch(ORG_TAGS_DEFAULT.map((t, i) => env.DB.prepare("INSERT OR IGNORE INTO org_tags (org_id, tag, sort) VALUES (?, ?, ?)").bind(id, t, i)));
  return await orgById(env, id);
}

/**
 * Puts every server that has a client name but no organisation into the organisation of that name (made when missing), and keeps the
 * client name of every server equal to its organisation's name. Cheap when there is nothing to do; called by the routes that list things.
 */
async function orgLink(env) {
  for (const s of await all(env, "SELECT sub, client FROM servers WHERE org_id IS NULL AND client IS NOT NULL AND client != ''")) {
    const o = await orgByName(env, s.client, "update to 2.8");
    if (o) await run(env, "UPDATE servers SET org_id = ?, client = ? WHERE sub = ?", o.id, o.name, s.sub);
  }
}

/** The organisation of a server (row), or null. */
async function orgOfServer(env, s) { return s && s.org_id ? await orgById(env, s.org_id) : null; }

/**
 * What this person may do in this organisation, or null when they may not see it.
 *   super     everything
 *   a         the servers of the organisation where they have right A (the admins table)
 *   b         right B: PCs, users and rules of the PCs with one of `tags` (all = every tag, also PCs without one), limited to `perms`
 */
async function orgAccess(env, who, org) {
  if (!org) return null;
  const subs = (await all(env, "SELECT sub FROM servers WHERE org_id = ? AND is_local = 0 ORDER BY label", org.id)).map((r) => r.sub);
  if (isSuper(who)) return { super: true, a: subs, b: true, all: true, tags: ["*"], perms: new Set(ORG_PERMS), name: null };
  if (!who) return null;
  const row = await one(env, "SELECT * FROM org_admins WHERE org_id = ? AND email = ?", org.id, who);
  const a = (await all(env, "SELECT s.sub FROM servers s JOIN admins a ON a.sub = s.sub WHERE s.org_id = ? AND a.email = ? ORDER BY s.label", org.id, who)).map((r) => r.sub);
  if (!row && !a.length) return null;
  const b = !!(row && row.b);
  const tags = b ? parseList(row.tags) : [];
  return { super: false, a, b, all: tags.includes("*"), tags: tags.filter((t) => t !== "*"), perms: new Set(b ? parseList(row.perms).filter((p) => ORG_PERMS.includes(p)) : []), name: row ? row.name : null };
}
const accSeesPc = (acc, d) => !!acc && (acc.super || (acc.b && (acc.all || (!!d.tag && acc.tags.includes(d.tag)))));
const accMay = (acc, perm) => !!acc && (acc.super || (acc.b && acc.perms.has(perm)));
const accJson = (acc) => ({ super: acc.super, a: acc.a, b: acc.b, allTags: acc.all, tags: acc.all ? ["*"] : acc.tags, perms: [...acc.perms] });

async function orgLocks(env, id) {
  const out = {};
  for (const r of await all(env, "SELECT key, by, at FROM org_locks WHERE org_id = ?", id)) out[r.key] = { by: r.by, at: r.at };
  return out;
}
/** Throws 403 when a local admin tries to change something the organisation has locked. Super-admins are never stopped. */
async function orgNotLocked(env, acc, orgId, key) {
  if (acc.super) return;
  if (await one(env, "SELECT 1 AS x FROM org_locks WHERE org_id = ? AND key = ?", orgId, key)) throw new HttpError(403, ORG_LOCKED_ERROR(key));
}

/** The organisations this person may see: [{ id, name }]. Used by /me. */
async function orgsOf(env, who) {
  if (isSuper(who)) return await all(env, "SELECT id, name FROM orgs ORDER BY name COLLATE NOCASE");
  return await all(env, `SELECT id, name FROM orgs WHERE id IN (SELECT org_id FROM org_admins WHERE email = ?)
      OR id IN (SELECT s.org_id FROM servers s JOIN admins a ON a.sub = s.sub WHERE a.email = ? AND s.org_id IS NOT NULL) ORDER BY name COLLATE NOCASE`, who, who);
}

/** One PC as the organisation screens show it. `inv` is the device_inventory row (or undefined). */
function orgPcRow(d, s, inv) {
  let v = {};
  try { v = inv && inv.json ? JSON.parse(inv.json) : {}; } catch { v = {}; }
  const i = v.inventory && typeof v.inventory === "object" ? v.inventory : null;
  const hw = parseHw(d.hw_json);
  const disks = i && Array.isArray(i.disks) ? i.disks : [];
  return {
    sub: d.sub, server: s ? (s.is_local ? "Local (no server)" : s.label) : "", local: !!(s && s.is_local), id: d.id, pc: d.pc_name, alias: d.alias || null, user: d.win_user, assigned: d.assigned || null, tag: d.tag || null,
    rdp: d.rdp !== 0, status: d.status, lastSeen: d.last_seen, enrolledAt: d.enrolled_at, clientVer: d.client_ver || null, usb: d.usb || "allow",
    kind: i && (i.chassis === "laptop" || i.chassis === "desktop") ? i.chassis : null,
    os: (i && i.os) || (hw && hw.os) || "", model: (i && i.model) || (hw && hw.model) || "", cpu: i && i.cpu ? String(i.cpu) : "",
    ramGb: i && Number.isFinite(Number(i.ramGb)) ? Number(i.ramGb) : null,
    diskGb: disks.reduce((a, x) => a + (Number(x && x.totalGb) || 0), 0) || null,
    serial: i && i.serial ? String(i.serial) : "", programs: i && Array.isArray(i.programs) ? i.programs.length : null,
    invAt: inv ? inv.updated : null, lock: v.lock || null, shots: v.shots || 0, diag: v.diag || null,
    localControl: !!s && s.local_control === 1,
  };
}

/** The PCs of an organisation this person may see. */
async function orgPcs(env, org, acc) {
  const servers = await all(env, "SELECT * FROM servers WHERE org_id = ?", org.id);
  if (!servers.length) return [];
  const bySub = new Map(servers.map((s) => [s.sub, s]));
  const subs = servers.map((s) => s.sub), q = subs.map(() => "?").join(",");
  const rows = await all(env, `SELECT * FROM devices WHERE sub IN (${q}) ORDER BY pc_name LIMIT ${ORG_PCS_MAX}`, ...subs);
  const inv = await all(env, `SELECT sub, pc_id, json, updated FROM device_inventory WHERE sub IN (${q})`, ...subs);
  const invOf = new Map(inv.map((r) => [r.sub + "/" + r.pc_id, r]));
  return rows.filter((d) => accSeesPc(acc, d)).map((d) => orgPcRow(d, bySub.get(d.sub), invOf.get(d.sub + "/" + d.id)));
}

/** The PCs a request names ([{ sub, id }]) that belong to the organisation and that this person may see. Throws when none. */
async function orgPickPcs(env, org, acc, list) {
  if (!Array.isArray(list) || !list.length) throw new HttpError(400, "Choose at least one PC.");
  if (list.length > 300) throw new HttpError(400, "Choose up to 300 PCs at a time.");
  const want = new Set(list.map((x) => x && typeof x === "object" ? String(x.sub) + "/" + String(x.id) : ""));
  const all_ = await all(env, "SELECT d.* FROM devices d JOIN servers s ON s.sub = d.sub WHERE s.org_id = ?", org.id);
  const out = all_.filter((d) => want.has(d.sub + "/" + d.id) && accSeesPc(acc, d));
  if (!out.length) throw new HttpError(404, "Those PCs were not found.");
  return out;
}
const pcNames = (list) => list.map((d) => d.pc_name).slice(0, 12).join(", ") + (list.length > 12 ? ` and ${list.length - 12} more` : "");
const bySubOf = (list) => { const m = new Map(); for (const d of list) { if (!m.has(d.sub)) m.set(d.sub, []); m.get(d.sub).push(d); } return m; };

/** 2.9: the hidden "local" entry of an organisation (a servers row with is_local = 1), made on first use. Its key lets PCs join with no server. */
const orgLocalSub = (org) => "loc" + String(org.id).slice(1);
async function orgLocal(env, org, create) {
  const sub = orgLocalSub(org);
  let s = await one(env, "SELECT * FROM servers WHERE sub = ?", sub);
  if (s || !create) return s;
  const secret = randHex(24), now = Date.now();
  await run(env, `INSERT INTO servers (sub, hostname, label, computer, created_at, last_seen, version, link_mode, direct_host, direct_port, direct_rev, local_control,
      org_id, client, is_local, enroll_hash, service_start, billing_months) VALUES (?, ?, ?, ?, ?, NULL, NULL, 'direct', ?, 443, 0, 1, ?, ?, 1, ?, ?, 12)`,
    sub, "", org.name + " (local PCs)", "", now, ORG_LOCAL_HOST, org.id, org.name, await sha256(secret), now);
  s = await one(env, "SELECT * FROM servers WHERE sub = ?", sub);
  const key = await makeKeyFor(env, s, secret);
  await run(env, "UPDATE servers SET enroll_key = ? WHERE sub = ?", key, sub);
  return await one(env, "SELECT * FROM servers WHERE sub = ?", sub);
}
/** How many Windows accounts a server's monitor last reported (heartbeat stats.accounts.total), or null. */
const statsAccounts = (s) => { try { const v = s.stats ? JSON.parse(s.stats) : null; return v && v.accounts && typeof v.accounts === "object" ? v.accounts : null; } catch { return null; } };

/**
 * 4.10: the Organisations list in a fixed number of queries (about 6, whatever the number of organisations). Before, every organisation cost
 * about 10 queries and read the full inventory of every PC, so with many organisations the request ran into Cloudflare's per-request limits
 * (D1 queries, CPU) and the page stayed on its loading skeleton. Gives the same rows as orgSummary + accJson did.
 */
async function orgListAll(env, who, superAdmin) {
  const orgs = await orgsOf(env, who);
  const out = [];
  if (orgs.length) {
    const ids = new Set(orgs.map((o) => o.id));
    const full = (await all(env, "SELECT * FROM orgs")).filter((o) => ids.has(o.id));
    const servers = (await all(env, "SELECT * FROM servers WHERE org_id IS NOT NULL ORDER BY label")).filter((x) => ids.has(x.org_id));
    const devs = await all(env, "SELECT d.sub, d.id, d.tag, d.last_seen FROM devices d JOIN servers s ON s.sub = d.sub WHERE s.org_id IS NOT NULL");
    const adminsN = new Map((await all(env, "SELECT org_id, COUNT(*) AS n FROM org_admins GROUP BY org_id")).map((r) => [r.org_id, r.n]));
    const tagsOf = new Map();
    for (const r of await all(env, "SELECT org_id, tag FROM org_tags ORDER BY sort, tag")) { if (!tagsOf.has(r.org_id)) tagsOf.set(r.org_id, []); tagsOf.get(r.org_id).push(r.tag); }
    let mineB = new Map(), mineA = new Set();
    if (!superAdmin) {
      mineB = new Map((await all(env, "SELECT * FROM org_admins WHERE email = ?", who)).map((r) => [r.org_id, r]));
      mineA = new Set((await all(env, "SELECT sub FROM admins WHERE email = ?", who)).map((r) => r.sub));
    }
    const devBySub = new Map();
    for (const d of devs) { if (!devBySub.has(d.sub)) devBySub.set(d.sub, []); devBySub.get(d.sub).push(d); }
    const now = Date.now();
    for (const org of full.sort((x, y) => String(x.name).localeCompare(String(y.name), undefined, { sensitivity: "base" }))) {
      const all_ = servers.filter((x) => x.org_id === org.id);
      const real = all_.filter((x) => !x.is_local);
      const subs = real.map((x) => x.sub);
      let acc;
      if (superAdmin) acc = { super: true, a: subs, b: true, all: true, tags: ["*"], perms: new Set(ORG_PERMS), name: null };
      else {
        const row = mineB.get(org.id), a = subs.filter((x) => mineA.has(x));
        if (!row && !a.length) continue;
        const b = !!(row && row.b), tags = b ? parseList(row.tags) : [];
        acc = { super: false, a, b, all: tags.includes("*"), tags: tags.filter((t) => t !== "*"), perms: new Set(b ? parseList(row.perms).filter((p) => ORG_PERMS.includes(p)) : []), name: row ? row.name : null };
      }
      const pcs = all_.flatMap((x) => devBySub.get(x.sub) || []).filter((d) => accSeesPc(acc, d)).slice(0, ORG_PCS_MAX);
      const local = all_.find((x) => x.sub === orgLocalSub(org)) || null;
      const usersCreated = real.reduce((a, x) => { const v = statsAccounts(x); return v && Number.isFinite(Number(v.total)) ? (a ?? 0) + Number(v.total) : a; }, null);
      let earliest = null;
      for (const x of real) { const a = accountOf(x); if (a.renewsOn && (!earliest || a.renewsOn < earliest.renewsOn)) earliest = a; }
      out.push({
        id: org.id, name: org.name, createdAt: org.created_at, tags: tagsOf.get(org.id) || [],
        servers: real.length, online: real.filter((x) => x.last_seen && now - x.last_seen < 15 * 60000).length,
        pcs: pcs.length, pcsOnline: pcs.filter((d) => d.last_seen && now - d.last_seen < 12 * 60000).length, pcsNew: pcs.filter((d) => !d.tag).length,
        localAdmins: adminsN.get(org.id) || 0,
        usersCommitted: real.reduce((a, x) => a + (Number(x.users_committed) || 0), 0), usersUnlimited: real.some((x) => !(Number(x.users_committed) > 0)),
        usersCreated, localCommitted: Number(org.local_committed) || 0,
        localPcs: local ? pcs.filter((d) => d.sub === local.sub).length : 0, hasLocalKey: !!local,
        renewsOn: earliest ? earliest.renewsOn : null, daysToRenewal: earliest ? earliest.daysToRenewal : null, billingMonths: earliest ? earliest.billingMonths : null,
        me: accJson(acc),
      });
    }
  }
  // super-admins also get one row for the servers without an organisation
  if (superAdmin) {
    const loose = await all(env, "SELECT sub FROM servers WHERE org_id IS NULL");
    if (loose.length) out.push({ id: null, name: null, servers: loose.length, subs: loose.map((r) => r.sub) });
  }
  return out;
}

async function orgSummary(env, org, acc) {
  const servers = await all(env, "SELECT * FROM servers WHERE org_id = ? AND is_local = 0 ORDER BY label", org.id);
  const pcs = await orgPcs(env, org, acc);
  const local = await orgLocal(env, org, false);
  const usersCreated = servers.reduce((a, s) => { const x = statsAccounts(s); return x && Number.isFinite(Number(x.total)) ? (a ?? 0) + Number(x.total) : a; }, null);
  const admins = await all(env, "SELECT COUNT(*) AS n FROM org_admins WHERE org_id = ?", org.id);
  let earliest = null;
  for (const s of servers) { const a = accountOf(s); if (a.renewsOn && (!earliest || a.renewsOn < earliest.renewsOn)) earliest = a; }
  return {
    id: org.id, name: org.name, createdAt: org.created_at, tags: await orgTags(env, org.id),
    servers: servers.length, online: servers.filter((s) => s.last_seen && Date.now() - s.last_seen < 15 * 60000).length,
    pcs: pcs.length, pcsOnline: pcs.filter((p) => p.lastSeen && Date.now() - p.lastSeen < 12 * 60000).length, pcsNew: pcs.filter((p) => !p.tag).length,
    localAdmins: admins.length ? admins[0].n : 0,
    // 2.9: committed (paid for, 0 = unlimited) against what there is — Windows users on the servers, PCs that joined with the organisation key
    usersCommitted: servers.reduce((a, s) => a + (Number(s.users_committed) || 0), 0), usersUnlimited: servers.some((s) => !(Number(s.users_committed) > 0)),
    usersCreated, localCommitted: Number(org.local_committed) || 0,
    localPcs: local ? pcs.filter((p) => p.sub === local.sub).length : 0, hasLocalKey: !!local,
    renewsOn: earliest ? earliest.renewsOn : null, daysToRenewal: earliest ? earliest.daysToRenewal : null, billingMonths: earliest ? earliest.billingMonths : null,
  };
}

/** The local admins of an organisation: right B from org_admins, right A from the admins table. */
async function orgAdminList(env, org) {
  const subs = (await all(env, "SELECT sub FROM servers WHERE org_id = ? AND is_local = 0", org.id)).map((r) => r.sub);
  const rows = await all(env, "SELECT * FROM org_admins WHERE org_id = ? ORDER BY name COLLATE NOCASE, email", org.id);
  const aRows = subs.length ? await all(env, `SELECT sub, email FROM admins WHERE sub IN (${subs.map(() => "?").join(",")})`, ...subs) : [];
  const map = new Map();
  for (const r of rows) map.set(r.email, { email: r.email, name: r.name || "", b: !!r.b, tags: parseList(r.tags), perms: parseList(r.perms), servers: [], addedBy: r.added_by, addedAt: r.added_at });
  for (const r of aRows) {
    if (!map.has(r.email)) map.set(r.email, { email: r.email, name: "", b: false, tags: [], perms: [], servers: [], addedBy: null, addedAt: null });
    map.get(r.email).servers.push(r.sub);
  }
  const devices = await all(env, "SELECT email, MAX(last_seen) AS seen FROM admin_devices WHERE revoked = 0 GROUP BY email");
  const seen = new Map(devices.map((d) => [d.email, d.seen]));
  return [...map.values()].map((x) => ({ ...x, lastSeen: seen.get(x.email) || null }))
    .sort((x, y) => String(x.name || x.email).localeCompare(String(y.name || y.email), undefined, { sensitivity: "base" }));
}

/**
 * The organisation routes of the console API (/console/api/orgs…, /a/api/orgs…). Returns null when the path is not one of them.
 */
async function orgRoutes(env, who, path, method, body, ctx) {
  let m;
  if (path !== "/orgs" && !path.startsWith("/org/")) return null;
  if (ctx.only || ctx.onlyList) return json({ error: "This device is set up for some servers only." }, 403);
  const superAdmin = isSuper(who);
  await orgLink(env);

  if (path === "/orgs" && method === "GET") {
    // 4.10: always an answer: after 20 seconds an error the page shows with Retry, never a request that stays pending
    let timer;
    const late = new Promise((resolve) => { timer = setTimeout(() => resolve(null), 20000); });
    const list = await Promise.race([orgListAll(env, who, superAdmin), late]).finally(() => clearTimeout(timer));
    if (list === null) { console.error("orgs list: no answer within 20 seconds"); return json({ error: "The organisations took too long to load. Try again in a moment." }, 503); }
    return json(list);
  }
  if (path === "/orgs" && method === "POST") {
    if (!superAdmin) return json({ error: "Only Solution Infotech can add organisations." }, 403);
    const name = plainText(body.name, ORG_NAME_MAX + 1);
    if (!name) return json({ error: "Enter the organisation's name." }, 400);
    if (name.length > ORG_NAME_MAX) return json({ error: `The name can have up to ${ORG_NAME_MAX} characters.` }, 400);
    if (await one(env, "SELECT 1 AS x FROM orgs WHERE name = ? COLLATE NOCASE", name)) return json({ error: "There is already an organisation with that name." }, 409);
    const lc = body.localCommitted === undefined ? 0 : Number(body.localCommitted);
    if (!Number.isInteger(lc) || lc < 0 || lc > 100000) return json({ error: "Enter a whole number of local PCs (0 = unlimited)." }, 400);
    let org = await orgByName(env, name, who);
    if (lc) { await run(env, "UPDATE orgs SET local_committed = ? WHERE id = ?", lc, org.id); org = await orgById(env, org.id); }
    await audit(env, who, null, "Organisation added", org.name + (lc ? ` · ${lc} local PCs committed` : ""));
    return json({ ok: true, org: await orgSummary(env, org, await orgAccess(env, who, org)) });
  }

  if (!(m = path.match(new RegExp(`^/org/${ORG_ID_RE}(/.*)?$`)))) return json({ error: "Organisation not found." }, 404);
  const org = await orgById(env, m[1]);
  const rest = m[2] || "";
  const acc = await orgAccess(env, who, org);
  if (!org || !acc) return json({ error: "Organisation not found." }, 404);
  const needSuper = () => acc.super ? null : json({ error: "Only Solution Infotech can do this." }, 403);
  const needB = () => acc.b ? null : json({ error: "You do not look after the PCs of this organisation." }, 403);

  if (rest === "" && method === "GET") {
    const servers = await all(env, "SELECT * FROM servers WHERE org_id = ? AND is_local = 0 ORDER BY label", org.id);
    const pcsBy = await all(env, `SELECT sub, COUNT(*) AS n FROM devices WHERE sub IN (SELECT sub FROM servers WHERE org_id = ?) AND status = 'active' GROUP BY sub`, org.id);
    return json({
      org: await orgSummary(env, org, acc), me: accJson(acc), locks: await orgLocks(env, org.id),
      servers: servers.filter((s) => acc.super || acc.a.includes(s.sub)).map((s) => ({ ...publicServer(s, acc.super), pcs: (pcsBy.find((r) => r.sub === s.sub) || { n: 0 }).n })),
      admins: acc.super ? await orgAdminList(env, org) : null,
      perms: ORG_PERMS, lockKeys: ORG_LOCK_KEYS,
    });
  }
  if (rest === "" && method === "POST" && body.name === undefined && body.localCommitted !== undefined) {   // 2.9: only the committed local PCs
    const deny = needSuper(); if (deny) return deny;
    const lc = Number(body.localCommitted);
    if (!Number.isInteger(lc) || lc < 0 || lc > 100000) return json({ error: "Enter a whole number of local PCs (0 = unlimited)." }, 400);
    await run(env, "UPDATE orgs SET local_committed = ? WHERE id = ?", lc, org.id);
    await audit(env, who, null, "Local PCs committed changed", `${org.name}: ${lc || "unlimited"}`);
    return json({ ok: true, localCommitted: lc });
  }
  if (rest === "" && method === "POST") {
    const deny = needSuper(); if (deny) return deny;
    const name = plainText(body.name, ORG_NAME_MAX + 1);
    if (!name) return json({ error: "Enter the organisation's name." }, 400);
    if (name.length > ORG_NAME_MAX) return json({ error: `The name can have up to ${ORG_NAME_MAX} characters.` }, 400);
    const other = await one(env, "SELECT id FROM orgs WHERE name = ? COLLATE NOCASE", name);
    if (other && other.id !== org.id) return json({ error: "There is already an organisation with that name." }, 409);
    await run(env, "UPDATE orgs SET name = ? WHERE id = ?", name, org.id);
    await run(env, "UPDATE servers SET client = ? WHERE org_id = ?", name, org.id);
    await run(env, "UPDATE servers SET label = ? WHERE org_id = ? AND is_local = 1", name + " (local PCs)", org.id);
    await audit(env, who, null, "Organisation renamed", `${org.name} → ${name}`);
    return json({ ok: true });
  }
  if (rest === "/delete" && method === "POST") {
    const deny = needSuper(); if (deny) return deny;
    if (await one(env, "SELECT 1 AS x FROM servers WHERE org_id = ? AND is_local = 0", org.id)) return json({ error: "Move or delete its servers first." }, 409);
    const local = await orgLocal(env, org, false);
    if (local && await one(env, "SELECT 1 AS x FROM devices WHERE sub = ?", local.sub)) return json({ error: "Remove its local PCs first." }, 409);
    if (local) await run(env, "DELETE FROM servers WHERE sub = ?", local.sub);
    const goneAdmins = await all(env, "SELECT * FROM org_admins WHERE org_id = ?", org.id);
    if (goneAdmins.length) await permLog(env, who, "organisation", "removed", org.name, org.name, { orgId: org.id,
      before: { right: "Local admins of this organisation (it was deleted)", admins: goneAdmins.map((r) => ({ email: r.email, ...permOrgAdmin(r, []) })) } });
    await env.DB.batch([
      env.DB.prepare("DELETE FROM org_admins WHERE org_id = ?").bind(org.id), env.DB.prepare("DELETE FROM org_tags WHERE org_id = ?").bind(org.id),
      env.DB.prepare("DELETE FROM org_locks WHERE org_id = ?").bind(org.id), env.DB.prepare("DELETE FROM orgs WHERE id = ?").bind(org.id),
    ]);
    await audit(env, who, null, "Organisation deleted", org.name);
    return json({ ok: true });
  }

  // ── 2.9: the organisation key: PCs install UserSetup with it and join with no server (managed only) ──
  if (rest === "/localkey" && (method === "GET" || method === "POST")) {
    if (!acc.super && !accMay(acc, "approve")) return json({ error: "You may not see the organisation key." }, 403);
    let local = await orgLocal(env, org, true);
    if (method === "POST" && body.rotate === true) {
      const secret = randHex(24);
      const key = await makeKeyFor(env, local, secret);
      await run(env, "UPDATE servers SET enroll_key = ?, enroll_hash = ? WHERE sub = ?", key, await sha256(secret), local.sub);
      await audit(env, who, null, "Organisation key replaced", `${org.name}: PCs already set up keep working`);
      local = await orgLocal(env, org, false);
    }
    return json({ key: local.enroll_key, pcs: (await one(env, "SELECT COUNT(*) AS n FROM devices WHERE sub = ?", local.sub)).n, localCommitted: Number(org.local_committed) || 0 });
  }

  // ── servers of the organisation (super-admins move a server in or out) ──
  if (rest === "/servers" && method === "POST") {
    const deny = needSuper(); if (deny) return deny;
    const sub = String(body.sub || "");
    const s = await one(env, "SELECT * FROM servers WHERE sub = ? AND is_local = 0", sub);
    if (!s) return json({ error: "That server is not on the list." }, 404);
    if (body.add === false) {
      if (s.org_id !== org.id) return json({ ok: true });
      await run(env, "UPDATE servers SET org_id = NULL, client = NULL WHERE sub = ?", sub);
      await audit(env, who, sub, "Server moved", `out of ${org.name}`);
    } else {
      await run(env, "UPDATE servers SET org_id = ?, client = ? WHERE sub = ?", org.id, org.name, sub);
      await audit(env, who, sub, "Server moved", `into ${org.name}`);
    }
    return json({ ok: true });
  }

  // ── tags ──
  if (rest === "/tags" && method === "POST") {
    if (!acc.super && !(acc.b && acc.all)) return json({ error: "Only an admin of every tag can change the tags." }, 403);
    const tags = await orgTags(env, org.id);
    if (body.add !== undefined) {
      const t = orgTagClean(body.add);
      if (!t) return json({ error: "Enter the tag's name." }, 400);
      if (t.length > ORG_TAG_MAX) return json({ error: `A tag can have up to ${ORG_TAG_MAX} characters.` }, 400);
      if (tags.some((x) => sameText(x, t))) return json({ error: "That tag is already there." }, 409);
      if (tags.length >= ORG_TAGS_MAX) return json({ error: `An organisation can have up to ${ORG_TAGS_MAX} tags.` }, 409);
      await run(env, "INSERT INTO org_tags (org_id, tag, sort) VALUES (?, ?, ?)", org.id, t, tags.length);
      await audit(env, who, null, "Tag added", `${org.name}: ${t}`);
    } else if (body.rename && typeof body.rename === "object") {
      const from = tags.find((x) => x === String(body.rename.from || ""));
      const to = orgTagClean(body.rename.to);
      if (!from) return json({ error: "That tag is not there." }, 404);
      if (!to || to.length > ORG_TAG_MAX) return json({ error: `A tag can have 1 to ${ORG_TAG_MAX} characters.` }, 400);
      if (tags.some((x) => x !== from && sameText(x, to))) return json({ error: "That tag is already there." }, 409);
      await env.DB.batch([
        env.DB.prepare("UPDATE org_tags SET tag = ? WHERE org_id = ? AND tag = ?").bind(to, org.id, from),
        env.DB.prepare("UPDATE devices SET tag = ? WHERE tag = ? AND sub IN (SELECT sub FROM servers WHERE org_id = ?)").bind(to, from, org.id),
      ]);
      for (const r of await all(env, "SELECT email, tags FROM org_admins WHERE org_id = ?", org.id)) {
        const list = parseList(r.tags);
        if (list.includes(from)) await run(env, "UPDATE org_admins SET tags = ? WHERE org_id = ? AND email = ?", JSON.stringify(list.map((x) => (x === from ? to : x))), org.id, r.email);
      }
      await audit(env, who, null, "Tag renamed", `${org.name}: ${from} → ${to}`);
    } else if (body.remove !== undefined) {
      const t = tags.find((x) => x === String(body.remove));
      if (!t) return json({ error: "That tag is not there." }, 404);
      await env.DB.batch([
        env.DB.prepare("DELETE FROM org_tags WHERE org_id = ? AND tag = ?").bind(org.id, t),
        env.DB.prepare("UPDATE devices SET tag = NULL WHERE tag = ? AND sub IN (SELECT sub FROM servers WHERE org_id = ?)").bind(t, org.id),
      ]);
      for (const r of await all(env, "SELECT email, tags FROM org_admins WHERE org_id = ?", org.id)) {
        const list = parseList(r.tags);
        if (list.includes(t)) await run(env, "UPDATE org_admins SET tags = ? WHERE org_id = ? AND email = ?", JSON.stringify(list.filter((x) => x !== t)), org.id, r.email);
      }
      await audit(env, who, null, "Tag removed", `${org.name}: ${t} (its PCs are now without a tag)`);
    } else return json({ error: "Nothing to change." }, 400);
    return json({ ok: true, tags: await orgTags(env, org.id) });
  }

  // ── local admins (super-admins) ──
  if (rest === "/admins" && method === "POST") {
    const deny = needSuper(); if (deny) return deny;
    const email = String(body.email || "").trim().toLowerCase();
    if (!EMAIL_RE.test(email)) return json({ error: "Enter a valid email address." }, 400);
    if (isSuper(email)) return json({ error: "Solution Infotech already has every right." }, 400);
    const name = plainText(body.name, ORG_ADMIN_NAME_MAX);
    const tags = await orgTags(env, org.id);
    const b = body.b === true;
    const wantTags = Array.isArray(body.tags) ? body.tags.map(String) : [];
    const scope = wantTags.includes("*") ? ["*"] : wantTags.filter((t) => tags.includes(t));
    if (b && !scope.length) return json({ error: "Choose the tags this admin looks after." }, 400);
    const perms = Array.isArray(body.perms) ? [...new Set(body.perms.map(String).filter((p) => ORG_PERMS.includes(p)))] : ORG_PERMS_DEFAULT;
    const orgSubs = (await all(env, "SELECT sub FROM servers WHERE org_id = ? AND is_local = 0", org.id)).map((r) => r.sub);
    const wantSubs = Array.isArray(body.servers) ? [...new Set(body.servers.map(String))] : null;
    if (wantSubs && wantSubs.some((x) => !orgSubs.includes(x))) return json({ error: "Choose servers of this organisation." }, 400);
    if (!b && wantSubs && !wantSubs.length) return json({ error: "Give this admin right A, right B or both." }, 400);
    const now = Date.now();
    const had = await one(env, "SELECT * FROM org_admins WHERE org_id = ? AND email = ?", org.id, email);
    const beforeA = had ? (await all(env, "SELECT a.sub, s.label FROM admins a JOIN servers s ON s.sub = a.sub WHERE a.email = ? AND s.org_id = ? AND s.is_local = 0", email, org.id)) : [];
    await run(env, `INSERT INTO org_admins (org_id, email, name, b, tags, perms, added_by, added_at) VALUES (?, ?, ?, ?, ?, ?, ?, ?)
        ON CONFLICT(org_id, email) DO UPDATE SET name = excluded.name, b = excluded.b, tags = excluded.tags, perms = excluded.perms`,
      org.id, email, name || null, b ? 1 : 0, JSON.stringify(b ? scope : []), JSON.stringify(b ? perms : []), who, now);
    if (wantSubs) {
      const stmts = orgSubs.filter((x) => !wantSubs.includes(x)).map((x) => env.DB.prepare("DELETE FROM admins WHERE sub = ? AND email = ?").bind(x, email))
        .concat(wantSubs.map((x) => env.DB.prepare("INSERT OR IGNORE INTO admins (sub, email, added_by, added_at) VALUES (?, ?, ?, ?)").bind(x, email, who, now)));
      if (stmts.length) await env.DB.batch(stmts);
    }
    {
      const labels = Object.fromEntries((await all(env, "SELECT sub, label FROM servers WHERE org_id = ? AND is_local = 0", org.id)).map((r) => [r.sub, r.label]));
      const after = permOrgAdmin({ name, b: b ? 1 : 0, tags: JSON.stringify(b ? scope : []), perms: JSON.stringify(b ? perms : []) }, wantSubs ? wantSubs.map((x) => ({ sub: x, label: labels[x] || x })) : beforeA);
      const before = had ? permOrgAdmin(had, beforeA) : null;
      if (!before || JSON.stringify(before) !== JSON.stringify(after)) await permLog(env, who, "local-admin", had ? "changed" : "added", email, org.name, { orgId: org.id, before, after });
    }
    await audit(env, who, null, had ? "Local admin changed" : "Local admin added",
      `${org.name}: ${email}` + (wantSubs ? ` · A: ${wantSubs.length ? wantSubs.join(", ") : "none"}` : "") + ` · B: ${b ? (scope.includes("*") ? "all tags" : scope.join(", ")) + " (" + perms.join(", ") + ")" : "none"}`);
    return json({ ok: true, admins: await orgAdminList(env, org) });
  }
  if ((m = rest.match(/^\/admins\/([^/]+)$/)) && method === "DELETE") {
    const deny = needSuper(); if (deny) return deny;
    let email; try { email = decodeURIComponent(m[1]).toLowerCase(); } catch { return json({ error: "Not found" }, 404); }
    const subs = (await all(env, "SELECT sub FROM servers WHERE org_id = ?", org.id)).map((r) => r.sub);
    const wasRow = await one(env, "SELECT * FROM org_admins WHERE org_id = ? AND email = ?", org.id, email);
    const wasA = await all(env, "SELECT a.sub, s.label FROM admins a JOIN servers s ON s.sub = a.sub WHERE a.email = ? AND s.org_id = ? AND s.is_local = 0", email, org.id);
    if (wasRow || wasA.length) await permLog(env, who, "local-admin", "removed", email, org.name, { orgId: org.id, before: permOrgAdmin(wasRow || {}, wasA) });
    await env.DB.batch([env.DB.prepare("DELETE FROM org_admins WHERE org_id = ? AND email = ?").bind(org.id, email)]
      .concat(subs.map((x) => env.DB.prepare("DELETE FROM admins WHERE sub = ? AND email = ?").bind(x, email))));
    await audit(env, who, null, "Local admin removed", `${org.name}: ${email}`);
    return json({ ok: true, admins: await orgAdminList(env, org) });
  }
  if ((m = rest.match(/^\/admins\/([^/]+)\/code$/)) && method === "POST") {
    const deny = needSuper(); if (deny) return deny;
    let email; try { email = decodeURIComponent(m[1]).toLowerCase(); } catch { return json({ error: "Not found" }, 404); }
    const list = await orgAdminList(env, org);
    if (!list.some((x) => x.email === email)) return json({ error: "That person is not a local admin of this organisation." }, 404);
    const r = await createPairCode(env, email, who, null);
    let mailed = null;
    if (body.mail === true) {
      try {
        await sendMail(env, [email], `Your SI Remote Local Admin code – ${org.name}`, mailShell(`<h2 style="margin:0 0 12px;font-size:20px">SI Remote Local Admin</h2>
          <p>Solution Infotech made you a local admin of <b>${esc(org.name)}</b>.</p>
          <p>Open <b>SI Remote Local Admin</b> on your PC and enter this code within 15 minutes:</p>
          <p style="font-size:26px;font-weight:700;letter-spacing:3px">${esc(r.code)}</p>
          <p>Ask Solution Infotech for the program if you do not have it yet.</p>`));
        mailed = true;
      } catch (e) { console.error("local admin code mail", e); mailed = false; }
    }
    await audit(env, who, null, "Local admin code made", `${org.name}: ${email}${mailed ? " (e-mailed)" : ""}`);
    return json({ ...r, mailed });
  }

  // ── locks (super-admins) ──
  if (rest === "/locks" && method === "POST") {
    const deny = needSuper(); if (deny) return deny;
    const key = String(body.key || "");
    if (!ORG_LOCK_KEYS.includes(key)) return json({ error: "Choose a rule to lock." }, 400);
    if (typeof body.locked !== "boolean") return json({ error: "Choose locked or not." }, 400);
    if (body.locked) await run(env, "INSERT OR REPLACE INTO org_locks (org_id, key, by, at) VALUES (?, ?, ?, ?)", org.id, key, who, Date.now());
    else await run(env, "DELETE FROM org_locks WHERE org_id = ? AND key = ?", org.id, key);
    await audit(env, who, null, body.locked ? "Rule locked" : "Rule unlocked", `${org.name}: ${ORG_LOCK_WORDS[key]}`);
    return json({ ok: true, locks: await orgLocks(env, org.id) });
  }

  // ── PCs & laptops (right B, within the admin's tags) ──
  if (rest === "/pcs" && method === "GET") {
    const deny = needB(); if (deny) return deny;
    return json({ pcs: await orgPcs(env, org, acc), tags: await orgTags(env, org.id), locks: await orgLocks(env, org.id), me: accJson(acc) });
  }
  if ((m = rest.match(/^\/pc\/([a-z][a-z0-9-]{1,29})\/([0-9a-f]{24})$/)) && method === "GET") {
    const deny = needB(); if (deny) return deny;
    const d = await one(env, "SELECT d.* FROM devices d JOIN servers s ON s.sub = d.sub WHERE d.sub = ? AND d.id = ? AND s.org_id = ?", m[1], m[2], org.id);
    if (!d || !accSeesPc(acc, d)) return json({ error: "PC not found." }, 404);
    const s = await one(env, "SELECT * FROM servers WHERE sub = ?", d.sub);
    const inv = await one(env, "SELECT json, updated FROM device_inventory WHERE sub = ? AND pc_id = ?", d.sub, d.id);
    let v = {}; try { v = inv && inv.json ? JSON.parse(inv.json) : {}; } catch { v = {}; }
    const cmds = await all(env, "SELECT kind, at, text, by, created FROM device_commands WHERE sub = ? AND pc_id = ? AND acked = 0 AND created > ? ORDER BY created DESC LIMIT 20", d.sub, d.id, Date.now() - 86400_000);
    return json({ pc: orgPcRow(d, s, inv), inventory: v.inventory || null, rules: await deviceRulesFor(env, d.sub, d.id), commands: cmds });
  }
  if ((m = rest.match(/^\/pc\/([a-z][a-z0-9-]{1,29})\/([0-9a-f]{24})\/browser$/)) && method === "GET") {   // 2.9: one PC's browser history
    const deny = needB(); if (deny) return deny;
    const d = await one(env, "SELECT d.* FROM devices d JOIN servers s ON s.sub = d.sub WHERE d.sub = ? AND d.id = ? AND s.org_id = ?", m[1], m[2], org.id);
    if (!d || !accSeesPc(acc, d)) return json({ error: "PC not found." }, 404);
    return json(await pcHistoryQuery(env, d.sub, d.id, ctx && ctx.url ? ctx.url.searchParams : new URLSearchParams()));
  }
  if (rest === "/pcs" && method === "POST") {
    const deny = needB(); if (deny) return deny;
    const pcs = await orgPickPcs(env, org, acc, body.pcs);
    const changes = [], heatSubs = new Set(), directSubs = new Set(), policySubs = new Set();
    if (body.tag !== undefined) {
      const tags = await orgTags(env, org.id);
      const t = body.tag === null || body.tag === "" ? null : String(body.tag);
      if (t !== null && !tags.includes(t)) return json({ error: "Choose one of the organisation's tags." }, 400);
      if (!acc.super && !acc.all && (t === null || !acc.tags.includes(t))) return json({ error: "You can only use the tags you look after." }, 403);
      for (const d of pcs) if ((d.tag || null) !== t) changes.push(env.DB.prepare("UPDATE devices SET tag = ? WHERE id = ?").bind(t, d.id));
      await audit(env, who, null, "PCs tagged", `${org.name}: ${t || "no tag"} → ${pcNames(pcs)}`);
    }
    if (body.alias !== undefined) {   // 2.9: one PC's friendly name
      if (pcs.length !== 1) return json({ error: "Give one PC at a time an alias." }, 400);
      const a = body.alias === null ? null : plainText(body.alias, PC_ALIAS_MAX) || null;
      changes.push(env.DB.prepare("UPDATE devices SET alias = ? WHERE id = ?").bind(a, pcs[0].id));
      await audit(env, who, pcs[0].sub, "PC alias set", `${pcs[0].pc_name} → ${a || "(none)"}`);
    }
    if (body.assigned !== undefined) {
      if (!accMay(acc, "users")) return json({ error: "You may not assign people to PCs." }, 403);
      const a = body.assigned === null ? null : plainText(body.assigned, PC_ASSIGNED_MAX) || null;
      for (const d of pcs) changes.push(env.DB.prepare("UPDATE devices SET assigned = ? WHERE id = ?").bind(a, d.id));
      await audit(env, who, null, "PCs assigned", `${org.name}: ${a || "nobody"} → ${pcNames(pcs)}`);
    }
    if (body.rdp !== undefined) {
      if (typeof body.rdp !== "boolean") return json({ error: "Choose on or off." }, 400);
      if (!accMay(acc, "users")) return json({ error: "You may not change remote desktop access." }, 403);
      await orgNotLocked(env, acc, org.id, "rdp");
      if (body.rdp && pcs.some((d) => d.sub === orgLocalSub(org))) return json({ error: "A PC that joined with the organisation key has no server to open." }, 400);
      for (const d of pcs) if ((d.rdp !== 0) !== body.rdp) {
        changes.push(env.DB.prepare("UPDATE devices SET rdp = ? WHERE id = ?").bind(body.rdp ? 1 : 0, d.id));
        heatSubs.add(d.sub); policySubs.add(d.sub); if (d.cert_fp) directSubs.add(d.sub);
      }
      await audit(env, who, null, body.rdp ? "Remote desktop allowed" : "Remote desktop taken away", `${org.name}: ${pcNames(pcs)}`);
    }
    if (body.usb !== undefined) {
      if (!USB_MODES.includes(body.usb)) return json({ error: "Choose Allow, Read only or Block for the USB drives." }, 400);
      if (!accMay(acc, "devices")) return json({ error: "You may not change USB drives." }, 403);
      await orgNotLocked(env, acc, org.id, "usb");
      for (const d of pcs) if (d.usb !== body.usb) { changes.push(env.DB.prepare("UPDATE devices SET usb = ? WHERE id = ?").bind(body.usb, d.id)); heatSubs.add(d.sub); }
      await audit(env, who, null, "USB drives set", `${org.name}: ${USB_WORDS[body.usb]} → ${pcNames(pcs)}`);
    }
    if (body.status !== undefined) {
      if (body.status !== "active" && body.status !== "blocked") return json({ error: "Choose block or unblock." }, 400);
      if (!accMay(acc, "approve")) return json({ error: "You may not block or unblock PCs." }, 403);
      for (const d of pcs) if (d.status !== body.status) {
        changes.push(env.DB.prepare("UPDATE devices SET status = ?, changed_by = ? WHERE id = ?").bind(body.status, who, d.id));
        policySubs.add(d.sub); if (d.cert_fp) directSubs.add(d.sub);
      }
      await audit(env, who, null, body.status === "blocked" ? "PCs blocked" : "PCs unblocked", `${org.name}: ${pcNames(pcs)}`);
    }
    if (body.tag === undefined && body.assigned === undefined && body.alias === undefined && body.rdp === undefined && body.usb === undefined && body.status === undefined)
      return json({ error: "Nothing to change." }, 400);
    for (let i = 0; i < changes.length; i += 50) await env.DB.batch(changes.slice(i, i + 50));
    const now = Date.now();
    for (const sub of heatSubs) await heat(env, sub, now, true);
    for (const sub of policySubs) await syncDevicePolicy(env, sub).catch((e) => console.error("device policy", e));
    for (const sub of directSubs) await bumpDirectRev(env, sub);
    return json({ ok: true, changed: changes.length });
  }
  // Device rules (screenshots, working hours, inventory, theft lock) for chosen PCs, or for every PC of the organisation (pcs: "*", which
  // writes each server's default row; only an admin of every tag). Each rule needs its tick, and a locked rule is refused for local admins.
  if (rest === "/rules" && method === "POST") {
    const deny = needB(); if (deny) return deny;
    const parsed = normDeviceRules(body.rules);
    if (parsed.error) return json({ error: parsed.error }, 400);
    const need = { screenshots: "shots", hours: "users", lock: "wipe", inventory: null, web: "websites" };
    for (const key of Object.keys(parsed.rules)) {
      if (need[key] && !accMay(acc, need[key])) return json({ error: "You may not change this rule." }, 403);
      if (ORG_LOCK_KEYS.includes(key)) await orgNotLocked(env, acc, org.id, key);
    }
    let targets;   // [{ sub, pc }]
    if (body.pcs === "*") {
      if (!acc.super && !acc.all) return json({ error: "Only an admin of every tag can set the rules of every PC." }, 403);
      targets = (await all(env, "SELECT sub FROM servers WHERE org_id = ?", org.id)).map((r) => ({ sub: r.sub, pc: "*" }));
      if (!targets.length) return json({ error: "This organisation has no server yet." }, 409);
    } else targets = (await orgPickPcs(env, org, acc, body.pcs)).map((d) => ({ sub: d.sub, pc: d.id }));
    for (const t of targets) {
      const cur = await one(env, "SELECT json FROM device_rules WHERE sub = ? AND pc_id = ?", t.sub, t.pc);
      let obj = {}; try { obj = cur && cur.json ? JSON.parse(cur.json) : {}; } catch { obj = {}; }
      Object.assign(obj, parsed.rules);
      await run(env, `INSERT INTO device_rules (sub, pc_id, json, rev) VALUES (?, ?, ?, 1)
          ON CONFLICT(sub, pc_id) DO UPDATE SET json = excluded.json, rev = device_rules.rev + 1`, t.sub, t.pc, JSON.stringify(obj));
    }
    const now = Date.now();
    for (const sub of new Set(targets.map((t) => t.sub))) await heat(env, sub, now, true);
    await audit(env, who, null, "Device rules changed", `${org.name}: ${Object.keys(parsed.rules).join(", ")} → ${body.pcs === "*" ? "every PC" : targets.length + " PC(s)"}`);
    return json({ ok: true, changed: targets.length });
  }
  if (rest === "/command" && method === "POST") {
    const deny = needB(); if (deny) return deny;
    const kind = String(body.kind || "");
    if (!DEVICE_CMD_KINDS.has(kind)) return json({ error: "Choose a device command." }, 400);
    const need = { shutdown: "power", restart: "power", signout: "power", message: "power", lock: "power", unlock: "power", screenshot: "shots", wipe: "wipe", inventory: null }[kind];
    if (need && !accMay(acc, need)) return json({ error: "You may not do this." }, 403);
    const pcs = (await orgPickPcs(env, org, acc, body.pcs)).filter((d) => d.status === "active");
    if (!pcs.length) return json({ error: "No active PC to send this to." }, 409);
    const textVal = kind === "message" || kind === "shutdown" || kind === "restart" || kind === "signout" ? plainText(body.text, 300) : "";
    if (kind === "message" && !textVal) return json({ error: "Write the message to show." }, 400);
    const now = Date.now();
    const stmts = pcs.map((d) => env.DB.prepare("INSERT INTO device_commands (id, sub, pc_id, kind, at, text, by, created, acked) VALUES (?, ?, ?, ?, NULL, ?, ?, ?, 0)")
      .bind(randHex(6), d.sub, d.id, kind, textVal || null, who, now));
    for (let i = 0; i < stmts.length; i += 50) await env.DB.batch(stmts.slice(i, i + 50));
    const subs = bySubOf(pcs);
    for (const sub of subs.keys()) await heat(env, sub, now, true);
    const off = (await all(env, `SELECT label FROM servers WHERE local_control = 0 AND sub IN (${[...subs.keys()].map(() => "?").join(",")})`, ...subs.keys())).map((r) => r.label);
    await audit(env, who, null, "Device command", `${org.name}: ${kind} → ${pcNames(pcs)}`);
    return json({ ok: true, sent: pcs.length, waiting: off.length ? `Device control is off on ${off.join(", ")}: those PCs will not act on it until Solution Infotech turns it on.` : null });
  }
  return json({ error: "Not found" }, 404);
}

/** 2.9: a local admin's rights as the permission history shows them: right A (the servers), right B (tags and what they may do). */
function permOrgAdmin(r, servers) {
  const js = (t) => { try { return JSON.parse(t || "[]"); } catch { return []; } };
  const tags = js(r.tags), perms = js(r.perms);
  return { name: r.name || "", rightA: (servers || []).map((x) => x.label || x.sub), rightB: r.b ? { tags: tags.includes("*") ? ["all tags"] : tags, may: perms } : null };
}
