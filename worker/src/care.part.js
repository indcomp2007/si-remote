// ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
// 2.9: Care requests and Remote help.
//   Care: a person on a PC asks for help (the Care window of the PC program). The request travels with the PC's check-in, the admins of its
//   server and the organisation's local admins who see that PC are e-mailed; they answer, close it or forward it to Solution Infotech
//   (super-admins). The PC gets the state back at its next check-ins and shows it in the Care window.
//   Remote help: an admin asks to see a PC's screen; the person on the PC allows it (and, if asked, the use of mouse and keyboard) or not.
//   The PC sends pictures of its screen through this service (R2, one picture kept per session) and gets the admin's clicks and keys back
//   with each answer. The person sees a bar with Stop for as long as it lasts. Nothing happens without the person's OK.
// ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

const CARE_SUBJECT_MAX = 120, CARE_TEXT_MAX = 4000, CARE_SHOT_MAX = 700_000, CARE_PER_PING = 3, CARE_PAGE = 30;
const CARE_STATUS = ["open", "answered", "closed"];
const ASSIST_ASK_MS = 2 * 60_000;          // the person has two minutes to answer, counted from when the PC received the question
const ASSIST_REACH_MS = 10 * 60_000;       // 4.4.1: a PC that has not checked in yet (idle PCs do so every 5 minutes) gets ten minutes to pick it up
const ASSIST_IDLE_MS = 60_000;             // no admin looking (or no picture) for a minute ends the session
const ASSIST_MAX_MS = 2 * 3600_000;        // and no session lasts longer than two hours
const ASSIST_FRAME_MAX = 900_000;

function careSchema(env) {
  return [
    env.DB.prepare(`CREATE TABLE IF NOT EXISTS care (id TEXT PRIMARY KEY, sub TEXT, pc_id TEXT, org_id TEXT, ref TEXT, user TEXT, pc_name TEXT, subject TEXT, text TEXT,
      phone TEXT, shot INTEGER NOT NULL DEFAULT 0, status TEXT, forwarded INTEGER NOT NULL DEFAULT 0, forwarded_by TEXT, forwarded_at INTEGER, reply TEXT, replied_by TEXT,
      replied_at INTEGER, log TEXT, created INTEGER, updated INTEGER)`),
    env.DB.prepare(`CREATE UNIQUE INDEX IF NOT EXISTS care_ref ON care (sub, pc_id, ref)`),
    env.DB.prepare(`CREATE INDEX IF NOT EXISTS care_updated ON care (updated)`),
    env.DB.prepare(`CREATE TABLE IF NOT EXISTS assist (id TEXT PRIMARY KEY, sub TEXT, pc_id TEXT, by TEXT, secret TEXT, status TEXT, want_control INTEGER NOT NULL DEFAULT 0,
      control INTEGER NOT NULL DEFAULT 0, seq INTEGER NOT NULL DEFAULT 0, w INTEGER, h INTEGER, created INTEGER, answered_at INTEGER, ended_at INTEGER, end_reason TEXT,
      last_frame_at INTEGER, last_admin_at INTEGER, care_id TEXT, delivered_at INTEGER)`),
    env.DB.prepare(`CREATE INDEX IF NOT EXISTS assist_pc ON assist (sub, pc_id, status)`),
    env.DB.prepare(`CREATE TABLE IF NOT EXISTS assist_input (id INTEGER PRIMARY KEY AUTOINCREMENT, assist_id TEXT, events TEXT, created INTEGER)`),
  ];
}

// ───────── who may see a PC's requests and help it ─────────

/** What this person may do for this PC: null (nothing), or { see, assist } (super-admins, admins of its server, local admins who see the PC). */
async function pcHelpAccess(env, who, d) {
  if (!d) return null;
  if (isSuper(who)) return { see: true, assist: true, super: true };
  if (await one(env, "SELECT 1 AS x FROM admins WHERE sub = ? AND email = ?", d.sub, who)) return { see: true, assist: true, super: false };
  const s = await one(env, "SELECT org_id FROM servers WHERE sub = ?", d.sub);
  if (s && s.org_id) {
    const acc = await orgAccess(env, who, { id: s.org_id });
    if (acc && accSeesPc(acc, d)) return { see: true, assist: accMay(acc, "assist") || accMay(acc, "shots"), super: false };
  }
  return null;
}

/** The people a new request is e-mailed to: the server's admins and the local admins who see the PC; Solution Infotech when there is nobody. */
async function careMailTo(env, d) {
  const people = new Set((await serverAdmins(env, d.sub)));
  const s = await one(env, "SELECT org_id FROM servers WHERE sub = ?", d.sub);
  if (s && s.org_id) {
    for (const r of await all(env, "SELECT email, b, tags FROM org_admins WHERE org_id = ?", s.org_id)) {
      if (!r.b) continue;
      const tags = parseList(r.tags);
      if (tags.includes("*") || (d.tag && tags.includes(d.tag))) people.add(r.email);
    }
  }
  if (!people.size) SUPER_ADMINS.forEach((x) => people.add(x));
  return [...people].slice(0, 20);
}

const careWhen = (ms) => new Date(ms).toLocaleString("en-IN", { timeZone: "Asia/Kolkata" });
function careMail(title, c, extra) {
  return mailShell(`
    <h2 style="margin:0 0 12px;font-size:20px">${esc(title)}</h2>
    <p><b>${esc(c.subject)}</b></p>
    <p style="white-space:pre-wrap">${esc(c.text || "")}</p>
    <p style="color:#5B5B57;font-size:12px">${esc(c.user || "")} on ${esc(c.pc_name || "")} · ${esc(careWhen(c.created))}${c.phone ? " · phone " + esc(c.phone) : ""}</p>
    ${extra || ""}
    <p>To answer, open <b>SI Remote → Admin</b> and choose <b>Care requests</b>.</p>`);
}

function careLogAdd(row, entry) {
  let list = []; try { list = row.log ? JSON.parse(row.log) : []; } catch { list = []; }
  list.push(Object.assign({ at: Date.now() }, entry));
  return JSON.stringify(list.slice(-50));
}

// ───────── the PC's side: requests in, states out (the check-in) ─────────

/** Stores the requests a PC sent with its check-in (at most CARE_PER_PING; a request already stored is not stored again). */
async function careFromPc(env, srv, d, list) {
  let added = 0;
  for (const raw of list.slice(0, CARE_PER_PING)) {
    if (!raw || typeof raw !== "object") continue;
    const ref = String(raw.ref || "");
    if (!/^[0-9a-f]{12,32}$/.test(ref)) continue;
    if (await one(env, "SELECT 1 AS x FROM care WHERE sub = ? AND pc_id = ? AND ref = ?", srv.sub, d.id, ref)) continue;
    const subject = plainText(raw.subject, CARE_SUBJECT_MAX), text = String(raw.text || "").replace(/\r/g, "").slice(0, CARE_TEXT_MAX);
    if (!subject) continue;
    const id = randHex(8), now = Date.now();
    let shot = 0;
    if (typeof raw.shot === "string" && raw.shot.length > 100 && raw.shot.length <= CARE_SHOT_MAX && env.FILES) {
      try { await env.FILES.put(`care/${id}.jpg`, b64decode(raw.shot), { httpMetadata: { contentType: "image/jpeg" } }); shot = 1; } catch (e) { console.error("care shot", e && e.message); }
    }
    const row = { id, sub: srv.sub, pc_id: d.id, org_id: srv.org_id || null, ref, user: plainText(raw.user, 80), pc_name: d.pc_name, subject, text, phone: plainText(raw.phone, 40), shot, created: now, updated: now, tag: d.tag };
    await run(env, `INSERT INTO care (id, sub, pc_id, org_id, ref, user, pc_name, subject, text, phone, shot, status, log, created, updated)
        VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, 'open', ?, ?, ?)`,
      id, row.sub, row.pc_id, row.org_id, ref, row.user, row.pc_name, subject, text, row.phone, shot, careLogAdd({}, { by: row.user || "PC", what: "Asked" }), now, now);
    await audit(env, row.user || d.pc_name, srv.sub, "Care request", `${d.pc_name}: ${subject}`);
    try { await sendMail(env, await careMailTo(env, d), `${srv.label}: ${d.pc_name} asks for help — ${subject}`, careMail(`${d.pc_name} asks for help`, row)); }
    catch (e) { console.error("care mail", e && e.message); }
    added++;
  }
  return added;
}

/** The states of this PC's requests of the last 30 days, for the Care window (newest first, at most 20). */
async function careForPc(env, sub, pcId) {
  const rows = await all(env, `SELECT id, ref, user, subject, status, forwarded, reply, replied_by, replied_at, created, updated FROM care
      WHERE sub = ? AND pc_id = ? AND updated > ? ORDER BY created DESC LIMIT 20`, sub, pcId, Date.now() - 30 * 86400_000);
  return rows.map((r) => ({ id: r.id, ref: r.ref, user: r.user || "", subject: r.subject, status: r.status, forwarded: r.forwarded === 1, reply: r.reply || "",
    repliedBy: r.replied_by || "", repliedAt: r.replied_at || null, created: r.created, updated: r.updated }));
}

/** 2.9: the care and remote-help part of a PC's check-in (any PC, device control on or not). */
async function careApplyPing(env, srv, d, b, out) {
  if (b.report && Array.isArray(b.report.care) && b.report.care.length) await careFromPc(env, srv, d, b.report.care);
  if ((b.report && Array.isArray(b.report.care)) || await one(env, "SELECT 1 AS x FROM care WHERE sub = ? AND pc_id = ? AND updated > ? LIMIT 1", srv.sub, d.id, Date.now() - 30 * 86400_000))
    out.care = await careForPc(env, srv.sub, d.id);
  // a remote-help session that is waiting for the person's answer, or running
  const a = await one(env, "SELECT * FROM assist WHERE sub = ? AND pc_id = ? AND status IN ('asking', 'live') ORDER BY created DESC LIMIT 1", srv.sub, d.id);
  if (a && !(await assistExpire(env, a))) {
    // 4.4.1: the person's two minutes start now, when the PC has the question (not when the admin asked)
    if (a.status === "asking" && !a.delivered_at) await run(env, "UPDATE assist SET delivered_at = ? WHERE id = ? AND delivered_at IS NULL", Date.now(), a.id);
    out.assist = { id: a.id, secret: a.secret, by: a.by, control: a.want_control === 1, state: a.status };
    out.next = Math.min(out.next || 300, 10);
  }
}

// ───────── the console: the list, one request, answer / close / forward ─────────

function careRow(r, acc) {
  return { id: r.id, sub: r.sub, pcId: r.pc_id, orgId: r.org_id, user: r.user || "", pc: r.pc_name || "", alias: r.alias || null, server: r.label || "", subject: r.subject, text: r.text || "",
    phone: r.phone || "", shot: r.shot === 1, status: r.status, forwarded: r.forwarded === 1, forwardedBy: r.forwarded_by || "", forwardedAt: r.forwarded_at || null,
    reply: r.reply || "", repliedBy: r.replied_by || "", repliedAt: r.replied_at || null, created: r.created, updated: r.updated,
    log: (() => { try { return r.log ? JSON.parse(r.log) : []; } catch { return []; } })(), canAssist: !!(acc && acc.assist), canForward: !!acc && !acc.super };
}

/** GET /care?status=&forwarded=1&org=&q=&page=: the requests this person may see, newest change first. */
async function careList(env, who, sp) {
  const sup = isSuper(who);
  let where = "c.updated > ?"; const args = [Date.now() - 365 * 86400_000];
  const status = String(sp.get("status") || "");
  if (status === "active") where += " AND c.status IN ('open', 'answered')";
  else if (CARE_STATUS.includes(status)) { where += " AND c.status = ?"; args.push(status); }
  if (sp.get("forwarded") === "1") where += " AND c.forwarded = 1";
  const org = String(sp.get("org") || "");
  if (org) { where += " AND c.org_id = ?"; args.push(org); }
  const q = String(sp.get("q") || "").trim().replace(/[%_]/g, "").slice(0, 80);
  if (q) { where += " AND (c.subject LIKE ? OR c.text LIKE ? OR c.user LIKE ? OR c.pc_name LIKE ?)"; for (let i = 0; i < 4; i++) args.push("%" + q + "%"); }
  if (!sup) {
    // the servers this person is an admin of, and the organisations where they are a local admin with right B
    where += ` AND (c.sub IN (SELECT sub FROM admins WHERE email = ?) OR c.org_id IN (SELECT org_id FROM org_admins WHERE email = ? AND b = 1))`;
    args.push(who, who);
  }
  const rows = await all(env, `SELECT c.*, d.tag, d.alias, s.label FROM care c LEFT JOIN devices d ON d.id = c.pc_id AND d.sub = c.sub LEFT JOIN servers s ON s.sub = c.sub
      WHERE ${where} ORDER BY c.updated DESC LIMIT 1000`, ...args);
  const seen = [];
  for (const r of rows) {
    const acc = await pcHelpAccess(env, who, { sub: r.sub, id: r.pc_id, tag: r.tag });
    if (acc && acc.see) seen.push(careRow(r, acc));
  }
  const pages = Math.max(1, Math.ceil(seen.length / CARE_PAGE));
  const page = Math.min(Math.max(0, parseInt(sp.get("page") || "0", 10) || 0), pages - 1);
  const counts = { open: seen.filter((x) => x.status === "open").length, answered: seen.filter((x) => x.status === "answered").length, forwarded: seen.filter((x) => x.forwarded && x.status !== "closed").length };
  return { total: seen.length, page, pages, pageSize: CARE_PAGE, counts, items: seen.slice(page * CARE_PAGE, (page + 1) * CARE_PAGE) };
}

async function careRoutes(env, who, path, method, body, ctx) {
  let m;
  if (path === "/care" && method === "GET") return json(await careList(env, who, ctx.url.searchParams));
  if ((m = path.match(/^\/care\/([0-9a-f]{16})(\/shot)?$/))) {
    const r = await one(env, "SELECT c.*, d.tag, d.alias, s.label FROM care c LEFT JOIN devices d ON d.id = c.pc_id AND d.sub = c.sub LEFT JOIN servers s ON s.sub = c.sub WHERE c.id = ?", m[1]);
    const acc = r ? await pcHelpAccess(env, who, { sub: r.sub, id: r.pc_id, tag: r.tag }) : null;
    if (!r || !acc) return json({ error: "That request was not found." }, 404);
    if (m[2] && method === "GET") {
      if (!r.shot || !env.FILES) return json({ error: "No picture." }, 404);
      const obj = await env.FILES.get(`care/${r.id}.jpg`);
      if (!obj) return json({ error: "No picture." }, 404);
      return new Response(obj.body, { headers: { "Content-Type": "image/jpeg", "Cache-Control": "private, max-age=300" } });
    }
    if (method === "GET") return json({ request: careRow(r, acc) });
    if (method !== "POST") return json({ error: "Not supported." }, 405);
    const action = String(body.action || ""), text = String(body.text || "").replace(/\r/g, "").trim().slice(0, 2000);
    const now = Date.now();
    if (action === "reply") {
      if (!text) return json({ error: "Write the answer." }, 400);
      await run(env, "UPDATE care SET status = 'answered', reply = ?, replied_by = ?, replied_at = ?, updated = ?, log = ? WHERE id = ?",
        text, who, now, now, careLogAdd(r, { by: who, what: "Answered", text }), r.id);
      await audit(env, who, r.sub, "Care request answered", `${r.pc_name}: ${r.subject}`);
    } else if (action === "close" || action === "reopen") {
      const st = action === "close" ? "closed" : "open";
      await run(env, "UPDATE care SET status = ?, updated = ?, log = ? WHERE id = ?", st, now, careLogAdd(r, { by: who, what: action === "close" ? "Closed" : "Opened again", text: text || undefined }), r.id);
      await audit(env, who, r.sub, action === "close" ? "Care request closed" : "Care request opened again", `${r.pc_name}: ${r.subject}`);
    } else if (action === "forward") {
      if (acc.super) return json({ error: "Solution Infotech already sees every request." }, 400);
      if (r.forwarded) return json({ error: "This request was already forwarded." }, 409);
      await run(env, "UPDATE care SET forwarded = 1, forwarded_by = ?, forwarded_at = ?, status = CASE WHEN status = 'closed' THEN 'open' ELSE status END, updated = ?, log = ? WHERE id = ?",
        who, now, now, careLogAdd(r, { by: who, what: "Forwarded to Solution Infotech", text: text || undefined }), r.id);
      await audit(env, who, r.sub, "Care request forwarded", `${r.pc_name}: ${r.subject} → Solution Infotech`);
      try { await sendMail(env, SUPER_ADMINS, `Forwarded by ${who}: ${r.pc_name} — ${r.subject}`, careMail(`${who} forwarded a request to you`, r, text ? `<p><i>${esc(text)}</i></p>` : "")); }
      catch (e) { console.error("care forward mail", e && e.message); }
    } else return json({ error: "Choose reply, close, reopen or forward." }, 400);
    const fresh = await one(env, "SELECT c.*, d.tag, d.alias, s.label FROM care c LEFT JOIN devices d ON d.id = c.pc_id AND d.sub = c.sub LEFT JOIN servers s ON s.sub = c.sub WHERE c.id = ?", r.id);
    await heat(env, r.sub, now, true);   // the PC hears of it soon
    return json({ ok: true, request: careRow(fresh, acc) });
  }

  // ── remote help ──
  if (path === "/assist" && method === "POST") {
    const sub = String(body.sub || ""), pcId = String(body.pc || "");
    const d = /^[0-9a-f]{24}$/.test(pcId) ? await one(env, "SELECT * FROM devices WHERE id = ? AND sub = ?", pcId, sub) : null;
    const acc = await pcHelpAccess(env, who, d);
    if (!d || !acc) return json({ error: "PC not found." }, 404);
    if (!acc.assist) return json({ error: "You may not see the screens of PCs." }, 403);
    if (d.status !== "active") return json({ error: "This PC is blocked." }, 409);
    const now = Date.now();
    await run(env, "UPDATE assist SET status = 'ended', ended_at = ?, end_reason = 'A new request was made' WHERE sub = ? AND pc_id = ? AND status IN ('asking', 'live')", now, d.sub, d.id);
    const id = randHex(8);
    const careId = /^[0-9a-f]{16}$/.test(String(body.care || "")) ? String(body.care) : null;
    await run(env, "INSERT INTO assist (id, sub, pc_id, by, secret, status, want_control, created, last_admin_at, care_id) VALUES (?, ?, ?, ?, ?, 'asking', ?, ?, ?, ?)",
      id, d.sub, d.id, who, randHex(24), body.control === true ? 1 : 0, now, now, careId);
    await heat(env, d.sub, now, true);
    await audit(env, who, d.sub, "Remote help asked", `${d.pc_name}${body.control === true ? " (with mouse and keyboard)" : " (view only)"}`);
    return json({ ok: true, id });
  }
  if ((m = path.match(/^\/assist\/([0-9a-f]{16})(\/frame|\/input|\/stop)?$/))) {
    const a = await one(env, "SELECT a.*, d.pc_name, d.alias FROM assist a LEFT JOIN devices d ON d.id = a.pc_id AND d.sub = a.sub WHERE a.id = ?", m[1]);
    if (!a || (a.by !== who && !isSuper(who))) return json({ error: "That session was not found." }, 404);
    const now = Date.now();
    await assistExpire(env, a);
    if (now - (a.last_admin_at || 0) > 5000) await run(env, "UPDATE assist SET last_admin_at = ? WHERE id = ?", now, a.id);
    if (!m[2] && method === "GET")
      return json({ id: a.id, status: a.status, control: a.control === 1, wantControl: a.want_control === 1, seq: a.seq, w: a.w, h: a.h, pc: a.alias || a.pc_name, endReason: a.end_reason || "",
        created: a.created, answeredAt: a.answered_at, lastFrameAt: a.last_frame_at, store: !!env.FILES });
    if (m[2] === "/frame" && method === "GET") {
      const after = parseInt(ctx.url.searchParams.get("after") || "-1", 10);
      if (!env.FILES || !a.seq || a.seq <= after) return new Response(null, { status: 204, headers: { "X-Seq": String(a.seq || 0), "X-Status": a.status } });
      const obj = await env.FILES.get(`assist/${a.id}.jpg`);
      if (!obj) return new Response(null, { status: 204, headers: { "X-Seq": "0", "X-Status": a.status } });
      return new Response(obj.body, { headers: { "Content-Type": "image/jpeg", "Cache-Control": "no-store", "X-Seq": String((obj.customMetadata && obj.customMetadata.seq) || a.seq), "X-Status": a.status } });
    }
    if (m[2] === "/input" && method === "POST") {
      if (a.status !== "live") return json({ error: "The session is not running." }, 409);
      if (a.control !== 1) return json({ error: "The person allowed watching only." }, 403);
      const events = (Array.isArray(body.events) ? body.events : []).slice(0, 60).map(assistEvent).filter(Boolean);
      if (events.length) await run(env, "INSERT INTO assist_input (assist_id, events, created) VALUES (?, ?, ?)", a.id, JSON.stringify(events), now);
      return json({ ok: true, queued: events.length });
    }
    if (m[2] === "/stop" && method === "POST") {
      if (a.status === "asking" || a.status === "live") await assistEnd(env, a, "Stopped by " + who);
      return json({ ok: true });
    }
    return json({ error: "Not supported." }, 405);
  }
  return null;
}

/** One admin input event, checked: click / down / up / move (x, y as 0..1 of the screen, b left|right|middle), wheel (d), text (s), key (k + ctrl/alt/shift/win). */
function assistEvent(e) {
  if (!e || typeof e !== "object") return null;
  const t = String(e.t || ""), f = (v) => Math.min(1, Math.max(0, Number(v) || 0));
  const btn = ["left", "right", "middle"].includes(e.b) ? e.b : "left";
  if (["click", "dbl", "down", "up", "move"].includes(t)) return { t, x: Math.round(f(e.x) * 10000) / 10000, y: Math.round(f(e.y) * 10000) / 10000, b: btn };
  if (t === "wheel") return { t, d: Math.max(-20, Math.min(20, Math.round(Number(e.d) || 0))), x: f(e.x), y: f(e.y) };
  if (t === "text") { const s = String(e.s || "").slice(0, 200); return s ? { t, s } : null; }
  if (t === "key") { const k = String(e.k || ""); return /^[A-Za-z0-9]$|^(Enter|Tab|Escape|Backspace|Delete|Home|End|PageUp|PageDown|ArrowUp|ArrowDown|ArrowLeft|ArrowRight|Insert|F([1-9]|1[0-2])| )$/.test(k)
    ? { t, k, ctrl: !!e.ctrl, alt: !!e.alt, shift: !!e.shift, win: !!e.win } : null; }
  return null;
}

/** Ends a session that waited too long for an answer, that nobody watches any more, whose PC stopped sending, or that ran too long. True when it ended. */
async function assistExpire(env, a) {
  if (a.status !== "asking" && a.status !== "live") return false;
  const now = Date.now();
  let reason = null;
  if (a.status === "asking" && a.delivered_at && now - a.delivered_at > ASSIST_ASK_MS) reason = "Nobody answered on the PC";
  else if (a.status === "asking" && !a.delivered_at && now - a.created > ASSIST_REACH_MS) reason = "The PC did not check in (is it on, with the SI Remote service running?)";
  else if (a.status === "live" && now - (a.last_admin_at || a.created) > ASSIST_IDLE_MS) reason = "The admin closed the window";
  else if (a.status === "live" && now - (a.last_frame_at || a.answered_at || a.created) > ASSIST_IDLE_MS) reason = "The PC stopped sending its screen";
  else if (now - a.created > ASSIST_MAX_MS) reason = "Two hours are up";
  if (!reason) return false;
  await assistEnd(env, a, reason, a.status === "asking" ? "expired" : "ended");
  a.status = a.status === "asking" ? "expired" : "ended";
  return true;
}

async function assistEnd(env, a, reason, status = "ended") {
  await run(env, "UPDATE assist SET status = ?, ended_at = ?, end_reason = ? WHERE id = ? AND status IN ('asking', 'live')", status, Date.now(), reason, a.id);
  await run(env, "DELETE FROM assist_input WHERE assist_id = ?", a.id);
  if (env.FILES) { try { await env.FILES.delete(`assist/${a.id}.jpg`); } catch { /* gone */ } }
  await audit(env, a.by, a.sub, "Remote help ended", `${a.pc_name || a.pc_id}: ${reason}`);
}

// ───────── the PC's side of remote help (the person's helper program; the session's own secret) ─────────

async function assistPcAuth(env, id, secret) {
  if (!/^[0-9a-f]{16}$/.test(String(id || "")) || !secret) return null;
  const a = await one(env, "SELECT a.*, d.pc_name, d.alias FROM assist a LEFT JOIN devices d ON d.id = a.pc_id AND d.sub = a.sub WHERE a.id = ?", String(id));
  return a && a.secret === String(secret) ? a : null;
}

/** POST /api/assist/answer {id, secret, allow, control}: the person allowed (watching, or also mouse and keyboard) or refused. */
async function assistAnswer(request, env) {
  let b; try { b = await request.json(); } catch { b = {}; }
  const a = await assistPcAuth(env, b.id, b.secret);
  if (!a) return json({ error: "unknown" }, 404);
  if (await assistExpire(env, a) || a.status !== "asking") return json({ ok: false, status: a.status });
  const now = Date.now();
  if (b.allow === true) {
    const control = b.control === true && a.want_control === 1 ? 1 : 0;
    await run(env, "UPDATE assist SET status = 'live', control = ?, answered_at = ?, last_frame_at = ? WHERE id = ?", control, now, now, a.id);
    await audit(env, a.by, a.sub, "Remote help allowed", `${a.pc_name}: ${control ? "watching, mouse and keyboard" : "watching only"}`);
    return json({ ok: true, status: "live", control: control === 1 });
  }
  await run(env, "UPDATE assist SET status = 'denied', answered_at = ?, ended_at = ?, end_reason = 'The person did not allow it' WHERE id = ?", now, now, a.id);
  await audit(env, a.by, a.sub, "Remote help refused", `${a.pc_name}: the person did not allow it`);
  return json({ ok: true, status: "denied" });
}

/**
 * POST /api/assist/frame: one picture of the PC's screen (the JPEG is the body; X-Assist-Id, X-Assist-Secret, X-Assist-W, X-Assist-H). Answers the
 * state and the admin's clicks and keys since the last picture: { status, control, input: [...] }. status other than "live" = stop now.
 */
async function assistFrame(request, env) {
  const a = await assistPcAuth(env, request.headers.get("X-Assist-Id"), request.headers.get("X-Assist-Secret"));
  if (!a) return json({ status: "unknown" }, 404);
  if (await assistExpire(env, a) || a.status !== "live") return json({ status: a.status, control: false, input: [] });
  if (!env.FILES) return json({ status: "no_store" }, 503);
  const buf = new Uint8Array(await request.arrayBuffer());
  const now = Date.now();
  if (buf.byteLength > 100 && buf.byteLength <= ASSIST_FRAME_MAX) {
    const seq = (a.seq || 0) + 1;
    await env.FILES.put(`assist/${a.id}.jpg`, buf, { httpMetadata: { contentType: "image/jpeg" }, customMetadata: { seq: String(seq) } });
    const w = parseInt(request.headers.get("X-Assist-W") || "0", 10) || null, h = parseInt(request.headers.get("X-Assist-H") || "0", 10) || null;
    await run(env, "UPDATE assist SET seq = ?, last_frame_at = ?, w = COALESCE(?, w), h = COALESCE(?, h) WHERE id = ?", seq, now, w, h, a.id);
  }
  let input = [];
  if (a.control === 1) {
    const rows = await all(env, "SELECT id, events FROM assist_input WHERE assist_id = ? ORDER BY id LIMIT 20", a.id);
    for (const r of rows) { try { input = input.concat(JSON.parse(r.events)); } catch { /* skip */ } }
    if (rows.length) await run(env, `DELETE FROM assist_input WHERE assist_id = ? AND id <= ?`, a.id, rows[rows.length - 1].id);
  }
  return json({ status: "live", control: a.control === 1, input });
}

/** POST /api/assist/end {id, secret}: the person pressed Stop. */
async function assistPcEnd(request, env) {
  let b; try { b = await request.json(); } catch { b = {}; }
  const a = await assistPcAuth(env, b.id, b.secret);
  if (!a) return json({ error: "unknown" }, 404);
  if (a.status === "asking" || a.status === "live") await assistEnd(env, { ...a }, "Stopped on the PC");
  return json({ ok: true });
}
