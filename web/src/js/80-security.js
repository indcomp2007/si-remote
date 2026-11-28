/* ───────────────────────── Security: who can reach this server, and who is trying to ───────────────────────── */
const Sec = { pg: null, host: null, data: null, err: null, signedOff: {}, web: null, webAllow: null, busy: false, whoami: null, el: {},
  rs: null, hd: null, rsErr: null, hdErr: null, cf: null, ex: null, fAdd: "", ipA: "", ipM: "", cAdd: "", br: null };
const secAlive = () => !!(Sec.pg && document.contains(Sec.pg));
const secPending = () => !!(Sec.data && Sec.data.port && Sec.data.port.state === "pending");
/** The history keeps 20,000 events, so a bigger count is only known to be "at least that". */
const secCount = (n) => (n >= 20000 ? "20,000 or more" : num(n || 0));
const secWhen = (t) => (!ms(t) ? "—" : isToday(t) ? fmtTime(t) : fmtDT(t));
const MAIL_KINDS = [["m1", "Remote Desktop is open to the internet"], ["m2", "Someone signs in without SI Remote"], ["m3", "20 or more sign-ins fail within 10 minutes"], ["m4", "The SI Remote link is down for 5 minutes"], ["m5", "A PC key is about to expire (14 days before)"]];

TABS.security = {
  reset() { Sec.data = null; Sec.err = null; Sec.signedOff = {}; Sec.busy = false; Sec.pg = null; Sec.rs = null; Sec.hd = null; Sec.rsErr = null; Sec.hdErr = null; Sec.cf = null; Sec.ex = null; Sec.fAdd = ""; Sec.ipA = ""; Sec.ipM = ""; Sec.cAdd = ""; Sec.br = null; Sec.web = null; Sec.webAllow = null; },
  mount(c, fresh) {
    Sec.host = c; Sec.pg = h("div", { class: "pg" }); mount(c, Sec.pg);
    const gate = monitorGate();
    if (gate) { mount(Sec.pg, h("div", { class: "pgh" }, h("h1", { class: "h1" }, "Security")), gate); return; }
    mount(Sec.pg, secHeading(), skel(5));
    secLoad(!!fresh);
  },
  refresh(force) { if (secAlive() && Sec.data) secLoad(!!force); },
  tick(due) {
    if (!secAlive() || !Sec.data) return;
    secCountdown();
    if (due("sec", secPending() || dialogs.open ? 4000 : 20000)) secLoad(false, true);
  },
};
const secHeading = () => h("div", { class: "pgh" }, h("div", null, h("h1", { class: "h1" }, "Security"), h("p", { class: "sub" }, "Who can reach this server, and who is trying to.")));

async function secLoad(fresh, quiet) {
  const ok = ticket("sec"), gen = S.gen;
  try {
    const q = fresh ? { r: rnd() } : null;
    const [d, more] = await Promise.all([M.get("/api/security", q), sec21Fetch(q)]);
    if (!ok() || gen !== S.gen || !secAlive()) return;
    Sec.data = d; Sec.err = null;
    if (more) { Sec.rs = more.rs; Sec.rsErr = more.rsErr; Sec.hd = more.hd; Sec.hdErr = more.hdErr; }
    secDraw();
  } catch (e) {
    if (!ok() || gen !== S.gen || !secAlive() || (e && e.name === "AbortError")) return;
    if (quiet && Sec.data) return;
    mount(Sec.pg, secHeading(), failCard(e, () => { mount(Sec.pg, secHeading(), skel(5)); secLoad(true); }));
  }
}
/** One change on the server, then a fresh look. Returns the answer, or null when it failed (the reason is shown). */
async function secPost(body, okText) {
  Sec.busy = true; if (secAlive() && Sec.data) secDraw();
  try {
    const r = await M.post("/api/security", body);
    if (okText) say(typeof okText === "function" ? okText(r) : okText);
    return r || {};
  } catch (e) { sayErr(e); return null; }
  finally {
    Sec.busy = false;
    if (secAlive()) await secLoad(true, true);
    loadLive(true);
  }
}

/* ───────── drawing ───────── */
function secDraw() {
  if (!secAlive() || !Sec.data) return;
  const d = Sec.data;
  keepFocus(Sec.pg, () => mount(Sec.pg, secHeading(), secStatus(d), secSafety(d), sec21Cards(), secOffenders(d), secBrute(d), secSingle(d), secDirect(d), secMail(d)));
  secCountdown();
}

function secStatus(d) {
  const p = d.port, st = p.state, busy = Sec.busy;
  const card = (kind, ico, color, title, text, buttons) => h("div", { class: "card stat " + kind },
    h("div", { class: "sti" }, icon(ico, 24, color, 1.9)), h("div", { class: "stx" }, h("div", { class: "stt" }, title), h("div", { class: "std" }, text)), h("div", { class: "sta" }, buttons));
  const failed = secCount(d.failed24h) + " failed sign-ins from outside in the last 24 hours.";
  const btn = (text, cls, fn, fk) => h("button", { type: "button", class: "wbtn " + (cls || ""), disabled: busy, "data-fk": fk, onclick: fn }, text);
  if (st === "open") return card("bad", "shieldBad", "#B42318", "Remote Desktop is open to the internet",
    "Port " + p.rdpPort + " accepts connections from anywhere, around SI Remote. " + failed,
    [btn("Close it now", "pri", secClose, "s-close"), btn("Allow some addresses…", "", secAllow, "s-allow")]);
  if (st === "pending") {
    const until = ms(p.pendingUntil);
    return card("warn", "clock", "#8A5A00", "Remote Desktop is closed. Confirm that you can still connect.",
      h("span", null, "Connect to this server through SI Remote from a PC, then click Keep it closed. If you do nothing, SI Remote opens the port again" + (until ? " at " + fmtTime(until) : "") + ". ", h("b", { id: "sec-left" })),
      [btn("Keep it closed", "pri", secKeep, "s-keep"), btn("Open it again", "", secReopenNow, "s-reopen")]);
  }
  if (st === "allowlist") {
    const list = p.allowFrom || [];
    return card("warn", "shieldBad", "#8A5A00", "Remote Desktop only accepts allowed addresses",
      "Port " + p.rdpPort + " accepts connections only from " + (list.length > 3 ? list.slice(0, 3).join(", ") + " and " + (list.length - 3) + " more" : list.join(", ") || "no address") + ". Everyone else is refused before they can try a password. " + failed,
      [btn("Close it now", "pri", secClose, "s-close"), btn("Change addresses…", "", secAllow, "s-allow"), btn("Open it again…", "", secReopen, "s-reopen")]);
  }
  return card("ok", "shieldOk", "#1E5E38", "Remote Desktop is closed to the internet",
    "Only SI Remote can reach this server. Direct connections are refused before they can try a password. SI Remote re-checks the rule every 10 minutes.",
    [btn("Open it again…", "", secReopen, "s-reopen")]);
}
function secCountdown() {
  const el = $("#sec-left"); if (!el || !Sec.data) return;
  const until = ms(Sec.data.port.pendingUntil); if (!until) { el.textContent = ""; return; }
  const left = Math.max(0, Math.round((until - Date.now()) / 1000));
  el.textContent = left > 0 ? "(" + Math.floor(left / 60) + ":" + pad2(left % 60) + " left)" : "(opening again now)";
}

function secSafety(d) {
  const sf = d.safety || {}, wd = sf.watchdog || {}, rc = sf.ruleCheck || {}, em = sf.emergency || {}, busy = Sec.busy, open = d.port.state === "open";
  const row = (ico, title, desc, right) => h("div", { class: "sn" }, h("span", { class: "sni" }, icon(ico, 16)), h("div", null, h("div", { class: "snt" }, title), h("div", { class: "snd" }, desc)), h("div", { class: "snk" }, right));
  const linkPill = wd.linkUp ? pill("Link up" + (wd.since ? " since " + secWhen(wd.since) : ""), "grn") : pill(wd.downSince ? "Link down since " + secWhen(wd.downSince) : "Link not running", "red");
  const rulePill = open ? pill("The port is open", "gry") : rc.inEffect ? pill("In effect" + (rc.checkedAt ? "  ·  checked " + ago(rc.checkedAt) : ""), "grn") : pill("Not in effect", "red");
  return h("div", { class: "card mb" }, h("div", { class: "ph2" }, h("h2", null, "Safety net"), h("span", { class: "muted" }, "So that closing the port can never lock you out")),
    row("check", "Test before closing", "Before the port closes, SI Remote makes a test connection through its link. After closing you have 5 minutes to confirm, or the port opens again by itself.",
      swb(!!sf.testBeforeClosing, "Test before closing", (v) => secSetting({ testBeforeClosing: v }), { disabled: busy })),
    row("eye", "Link watchdog", "If the SI Remote link is down for 10 minutes while the port is closed, the port switches to “only allowed addresses” and the admins are alerted.",
      [linkPill, swb(!!wd.on, "Link watchdog", (v) => secSetting({ watchdog: v }), { disabled: busy })]),
    row("shieldOk", "Port rule check", "Every 10 minutes SI Remote checks that the port rule is really in effect. An update or a domain policy can remove it. If that happens, SI Remote puts it back and tells you.",
      [rulePill, h("button", { type: "button", class: "wbtn", disabled: busy, "data-fk": "s-check", onclick: secCheck }, "Check now")]),
    row("restart", "Restart the link", "Restarts the SI Remote link on this server. PCs reconnect within a minute.",
      h("button", { type: "button", class: "wbtn", disabled: busy, "data-fk": "s-restart", onclick: secRestart }, "Restart link")),
    row("emerg", "Emergency access", "If the link is down and you cannot get in, open Remote Desktop to your own address for 30 minutes. It works through the usage monitor, which does not need the link, and it closes by itself.",
      em.on ? [pill("Open until " + secWhen(em.until) + (em.address ? "  ·  " + (em.address === "any" ? "any address" : em.address) : ""), "amb"), h("button", { type: "button", class: "wbtn", disabled: busy, "data-fk": "s-emend", onclick: secEmergencyEnd }, "End now")]
        : h("button", { type: "button", class: "wbtn", disabled: busy, "data-fk": "s-emopen", onclick: secEmergency }, "Open for 30 minutes…")));
}
async function secSetting(change) {
  const r = await secPost(Object.assign({ action: "settings" }, change), "Saved.");
  if (!r) secDraw();
}

function secOffenders(d) {
  const closed = d.port.state === "closed" || d.port.state === "pending";
  const stat = { blocked: ["Blocked for 24 hours", "grn"], "not-blocked": ["Not blocked", "red"], "port-closed": ["Port closed", "blu"] };
  const rows = (d.offenders || []).map((o) => {
    const [text, cls] = stat[o.status] || stat["not-blocked"];
    const act = o.status === "port-closed" ? null : h("button", { type: "button", class: "wbtn", disabled: Sec.busy, "data-fk": "o-" + o.ip, onclick: () => secBlock(o) }, o.status === "blocked" ? "Unblock" : "Block");
    return h("div", { class: "r g-off" },
      h("span", { class: "mono" }, o.ip), h("span", { "data-l": "User names tried", title: (o.tried || []).join(", ") }, (o.tried || []).join(", ") || "—"), h("span", { "data-l": "Failed" }, secCount(o.n)),
      h("span", { "data-l": "Last attempt" }, secWhen(o.last)), h("span", { "data-l": "Status" }, pill(text, cls)), h("span", null, act));
  });
  void closed;
  return h("div", { class: "card mb" },
    h("div", { class: "ph2" }, h("h2", null, "Repeat offenders"), h("span", { class: "muted" }, "Outside addresses with 10 or more failed sign-ins in 24 hours"), h("div", { class: "grow" }),
      h("div", { class: "tgl" }, swb(!!d.autoBlock, "Block automatically for 24 hours", (v) => secSetting({ autoBlock: v }), { disabled: Sec.busy }), h("span", null, "Block automatically for 24 hours"))),
    h("div", { class: "gh g-off" }, h("span", null, "Address"), h("span", null, "User names tried"), h("span", null, "Failed"), h("span", null, "Last attempt"), h("span", null, "Status"), h("span")),
    rows.length ? rows : emptyRow("No outside address has failed 10 or more times in the last 24 hours."));
}
async function secBlock(o) {
  const unblock = o.status === "blocked";
  await secPost({ action: unblock ? "unblock" : "block", ip: o.ip }, unblock ? o.ip + " is no longer blocked." : o.ip + " is blocked.");
}

function secDirect(d) {
  const key = (x) => x.sessionId + "|" + x.user;
  const live = d.direct || [], liveKeys = new Set(live.map(key));
  const gone = Object.keys(Sec.signedOff).filter((k) => !liveKeys.has(k)).map((k) => Sec.signedOff[k]);
  const rows = live.map((x) => ({ x, off: Sec.signedOff[key(x)] })).concat(gone.map((o) => ({ x: o.row, off: o })));
  return h("div", { class: "card mb" },
    h("div", { class: "ph2" }, h("h2", null, "Signed in without SI Remote"), h("span", { class: "muted" }, "The PC name is sent by the device and can be anything. Check the address.")),
    h("div", { class: "gh g-ses" }, h("span", null, "User"), h("span", null, "PC name"), h("span", null, "From address"), h("span", null, "Since"), h("span")),
    rows.length ? rows.map(({ x, off }) => h("div", { class: "r g-ses" },
      h("span", { class: "b" }, x.user), h("span", { "data-l": "PC name" }, x.pc || "—"), h("span", { class: "mono", "data-l": "From address" }, x.address || "—"), h("span", { "data-l": "Since" }, secWhen(x.since)),
      h("span", null, off ? pill("Signed off at " + fmtTime(off.at), "gry") : h("span", { style: { display: "flex", gap: "8px", flexWrap: "wrap" } },
        h("button", { type: "button", class: "wbtn dng", disabled: Sec.busy, "data-fk": "d-off-" + key(x), onclick: () => secSignOff(x) }, "Sign off"),
        h("button", { type: "button", class: "wbtn", disabled: Sec.busy || !x.address, "data-fk": "d-blk-" + key(x), onclick: () => secBlockAddress(x) }, "Block address"))))) : emptyRow("Nobody is signed in without SI Remote."));
}
async function secSignOff(x) {
  const yes = await confirmBox({ title: "Sign off " + x.user + "?", text: "They are signed off at once. Their programs close and unsaved work is lost.", okText: "Sign off", danger: true });
  if (!yes) return;
  Sec.busy = true; secDraw();
  try {
    await M.post("/api/session", { action: "signoff", sessionId: x.sessionId, user: x.user });
    Sec.signedOff[x.sessionId + "|" + x.user] = { at: Date.now(), row: x };
    say(x.user + " was signed off.");
  } catch (e) { sayErr(e); }
  finally { Sec.busy = false; if (secAlive()) await secLoad(true, true); loadLive(true); }
}
async function secBlockAddress(x) {
  const yes = await confirmBox({ title: "Block " + x.address + "?", text: "Nothing can connect from this address until you unblock it. Anyone using it right now is not signed off; use Sign off for that.", okText: "Block address", danger: true });
  if (yes) await secPost({ action: "block", ip: x.address }, x.address + " is blocked.");
}

function secMail(d) {
  const mail = d.mail || {}, to = d.mailTo || [], own = Array.isArray(d.mailOwn) ? d.mailOwn : null;
  const who = to.length ? "Sent to " + (to.length > 3 ? to.slice(0, 3).join(", ") + " and " + (to.length - 3) + " more" : to.join(", ")) : "Sent to the admins of this server";
  const ownKey = own ? own.join(", ") : "";
  if (Sec.mailTo === undefined || Sec.mailToFor !== ownKey) { Sec.mailTo = ownKey; Sec.mailToFor = ownKey; }
  const saveTo = async () => {
    const list = Sec.mailTo.split(/[,;\s]+/).map((x) => x.trim()).filter(Boolean);
    if (list.length > 5 || list.some((x) => !/^[^\s@<>"']{1,64}@[a-z0-9.-]{1,190}\.[a-z]{2,}$/i.test(x))) { say("Type up to 5 e-mail addresses like name@example.com, separated by commas.", "err"); return; }
    Sec.mailTo = undefined;
    await secPost({ action: "settings", mailTo: list }, list.length ? "Saved. This server's e-mails now go to " + list.join(", ") + "." : "Saved. This server's e-mails go to its admins.");
  };
  const toIn = h("input", { class: "in", id: "m-to", type: "text", placeholder: "Empty = the admins of this server", autocomplete: "off", maxlength: 600, "aria-label": "Send these e-mails to", "data-fk": "m-to", value: Sec.mailTo || "", disabled: Sec.busy,
    oninput: (e) => { Sec.mailTo = e.target.value; }, onkeydown: (e) => { if (e.key === "Enter") { e.preventDefault(); saveTo(); } } });
  const toRow = own === null ? null : h("div", { class: "blk", style: { display: "flex", gap: "8px", flexWrap: "wrap", alignItems: "center" } },
    h("label", { for: "m-to", style: { fontWeight: "600" } }, "Send these e-mails to"),
    h("div", { style: { flex: "1 1 260px", maxWidth: "460px" } }, toIn),
    h("button", { type: "button", class: "wbtn pri", disabled: Sec.busy, "data-fk": "m-to-save", onclick: saveTo }, "Save"),
    h("span", { class: "muted", style: { fontSize: "12px" } }, "Up to 5 addresses, separated by commas. Each one must be added once as a destination address in e-mail routing, or the mail is not delivered."));
  return h("div", { class: "card" }, h("div", { class: "ph2" }, h("h2", null, "E-mail the admins when"), h("span", { class: "muted" }, who)),
    toRow,
    MAIL_KINDS.map(([k, label]) => chkRow(mail[k] !== false, label, async (v) => {
      const next = {}; MAIL_KINDS.forEach(([kk]) => { next[kk] = kk === k ? v : mail[kk] !== false; });
      const r = await secPost({ action: "settings", mail: next }, "Saved.");
      if (!r && secAlive()) secDraw();
    }, { disabled: Sec.busy, fk: "m-" + k })));
}

/* ───────── actions ───────── */
async function secKeep() { await secPost({ action: "keep" }, "Remote Desktop stays closed. Only SI Remote can reach this server."); }
async function secReopenNow() { await secPost({ action: "reopen" }, "Remote Desktop is open to the internet again."); }
async function secCheck() {
  const open = Sec.data && Sec.data.port.state === "open";
  if (open) { say("The port is open, so there is no rule to check."); return; }
  await secPost({ action: "check" }, (r) => (r && r.inEffect === false ? "The port rule was not in effect." : "The port rule is in effect."));
}
async function secRestart() {
  const yes = await confirmBox({ title: "Restart the SI Remote link?", text: "PCs lose their connection for a moment and reconnect within a minute.", okText: "Restart link" });
  if (yes) await secPost({ action: "restart-link" }, "SI Remote link restarted. PCs reconnect within a minute.");
}
async function secEmergencyEnd() { await secPost({ action: "emergency", on: false }, "Emergency access ended."); }

function secReopen() {
  const d = Sec.data;
  openDialog({ title: "Open Remote Desktop to the internet again?", okText: "Open it again", okClass: "wbtn dng",
    body: h("div", null, h("p", { style: { margin: "0 0 10px" } }, "Anyone on the internet can then try to sign in to this server. " + secCount(d.failed24h) + " sign-ins failed from outside in the last 24 hours."),
      h("div", { class: "hint2", style: { margin: "0" } }, "If you only need a way in for a short time, use Emergency access instead. It closes by itself.")),
    onOk: async () => {
      const r = await M.post("/api/security", { action: "reopen" });
      void r; say("Remote Desktop is open to the internet again.");
      secLoad(true, true); loadLive(true);
    } });
}

function secClose() {
  const d = Sec.data, test = !!(d.safety && d.safety.testBeforeClosing);
  const list = h("ul", { class: "steps" });
  const planned = ["The SI Remote link is running", "A test connection through the link worked", "Emergency access is ready. It works without the link.", "Close the port"];
  const drawRows = (rows) => mount(list, rows.map((r) => h("li", null,
    r.ok === null ? h("span", { class: "stp spin" }) : r.ok === undefined ? h("span", { class: "stp" }) : h("span", { class: cx("tick", r.ok === false && "no") }, icon(r.ok ? "check" : "close", 12, "#fff", 3.2)),
    h("span", { class: r.ok === undefined || r.ok === null ? "muted" : null }, r.text))));
  drawRows(planned.map((text) => ({ ok: undefined, text })));
  const body = test
    ? h("div", null, h("p", { style: { margin: "0 0 8px" } }, "Before the port closes, SI Remote checks that you can still get in."), list,
      h("div", { class: "hint2", style: { margin: "0" } }, "After it closes you have 5 minutes to connect through SI Remote and click Keep it closed. If you do not, the port opens again by itself."))
    : h("div", { class: "hint2 warn", style: { margin: "0" } }, "Test before closing is off. The port closes at once and stays closed. If SI Remote cannot connect, use Emergency access.");
  openDialog({ title: "Close Remote Desktop to the internet", okText: test ? "Close the port and start the check" : "Close the port", body,
    onOk: async () => {
      if (!test) {
        await M.post("/api/security", { action: "close", test: false });
        say("Remote Desktop is closed to the internet.");
        secLoad(true, true); loadLive(true);
        return true;
      }
      const rows = [];
      const add = (steps) => (steps || []).forEach((s) => rows.push({ ok: !!s.ok, text: s.text }));
      try {
        if (MULTI) {
          rows.push({ ok: null, text: "Checking the connection to this server…" }); drawRows(rows);
          const link = await W.post(W.sv("/link-check"), {});
          rows.pop(); add(link.steps); drawRows(rows);
          if (!link.ok) throw new Error("Remote Desktop was left open because the connection check did not pass.");
        }
        rows.push({ ok: null, text: "Testing the connection on the server…" }); drawRows(rows);
        let r;
        try { r = await M.post("/api/security", { action: "close", test: true }); }
        catch (e) { rows.pop(); if (e && e.data && Array.isArray(e.data.steps)) add(e.data.steps); drawRows(rows); throw e; }
        rows.pop(); add(r.steps);
        if (r.ok === false) { drawRows(rows); throw new Error(r.error || "Remote Desktop was left open because a check did not pass."); }
        rows.push({ ok: true, text: "Remote Desktop is closed" }); drawRows(rows);
        await sleep(700);
      } catch (e) { secLoad(true, true); throw e; }
      say("Remote Desktop is closed. Confirm within 5 minutes that you can still connect.");
      secLoad(true, true); loadLive(true);
      return true;
    } });
}

function secEmergency() {
  const ip = h("input", { id: "d-ip", class: "in mono", placeholder: "49.36.112.20", inputmode: "decimal", autocomplete: "off", maxlength: 15, "aria-label": "Allow this address" });
  const note = h("p", { class: "note", style: { margin: "6px 0 0" } }, MULTI ? "Looking up the address you are using now…" : "Type the public address you will connect from.");
  let notify = true;
  const dlg = openDialog({ title: "Emergency access", okText: "Open for 30 minutes", enterOk: true,
    body: h("div", null, h("p", { style: { margin: "0 0 12px" } }, "Remote Desktop will accept connections from one address for 30 minutes, then close by itself. Use it only when SI Remote cannot connect."),
      h("label", { class: "lbl", for: "d-ip" }, "Allow this address"), ip, note,
      chkRow(true, "E-mail the other admins when it opens and when it ends", (v) => { notify = v; }, { tight: true })),
    onOk: async () => {
      const a = ip.value.trim();
      if (!isPublicV4(a)) throw new Error("Enter the public address you will connect from, like 49.36.112.20.");
      const r = await M.post("/api/security", { action: "emergency", on: true, address: a, minutes: 30, notify });
      void r; say("Emergency access is open to " + a + " for 30 minutes.");
      secLoad(true, true); loadLive(true);
    } });
  if (MULTI) {
    const done = (a) => { if (!dlg.isOpen()) return; if (a && !ip.value) ip.value = a; mount(note, a ? "This is the address you are using now." : "Type the public address you will connect from."); };
    if (Sec.whoami) done(Sec.whoami);
    else request("/api/whoami").then((r) => { Sec.whoami = (r && r.ip) || ""; done(Sec.whoami); }).catch(() => done(""));
  }
}
const isPublicV4 = (a) => /^\d{1,3}(\.\d{1,3}){3}$/.test(a) && a.split(".").every((x) => +x <= 255) && !/^(0\.|10\.|127\.|192\.168\.|172\.(1[6-9]|2\d|3[01])\.|169\.254\.|2(2[4-9]|[3-5]\d)\.)/.test(a);
const isV4OrRange = (a) => { const m = /^(\d{1,3}(?:\.\d{1,3}){3})(?:\/(\d{1,2}))?$/.exec(a); return !!m && m[1].split(".").every((x) => +x <= 255) && (m[2] === undefined || +m[2] <= 32); };

function secAllow() {
  const d = Sec.data, cur = (d.port.allowFrom || []).slice();
  const ta = h("textarea", { id: "d-list", class: "ta", rows: 5, "aria-label": "Allowed addresses", spellcheck: "false", style: { fontFamily: "Consolas, monospace" } });
  ta.value = cur.join("\n");
  const msg = h("p", { class: "note", style: { margin: "6px 0 0" } }, "One address per line. A range like 45.249.164.0/24 works too.");
  const suggest = h("button", { type: "button", class: "wbtn", style: { marginTop: "8px" }, onclick: async () => {
    suggest.disabled = true;
    try {
      const logins = Dash.logins || await M.get("/api/logins", { days: 30 });
      const have = new Set(ta.value.split(/[\s,;]+/).filter(Boolean));
      const found = Array.from(new Set((logins || []).filter((e) => e.kind === "Logon" || e.kind === "Reconnect").map((e) => e.address).filter(isPublicV4)));
      const add = found.filter((a) => !have.has(a));
      if (!add.length) { mount(msg, "No other public addresses were found in the last 30 days of sign-ins."); return; }
      ta.value = Array.from(have).concat(add).join("\n"); dlg.enable(true);
      mount(msg, "Added " + plural(add.length, "address", "addresses") + " your users signed in from. Check them, then save.");
    } catch (e) { mount(msg, errText(e)); } finally { suggest.disabled = false; }
  } }, "Add addresses users signed in from");
  const dlg = openDialog({ title: d.port.state === "allowlist" ? "Change the allowed addresses" : "Allow some addresses", okText: "Only allow these addresses",
    body: h("div", null, h("p", { style: { margin: "0 0 10px" } }, "Remote Desktop will accept direct connections only from these public addresses (offices, or people who still connect without SI Remote). Everyone else is refused before they can try a password."),
      h("label", { class: "lbl", for: "d-list" }, "Allowed addresses"), ta, suggest, msg),
    onOk: async () => {
      const list = Array.from(new Set(ta.value.split(/[\s,;]+/).map((x) => x.trim()).filter(Boolean)));
      if (!list.length) throw new Error("Add at least one address.");
      const bad = list.find((a) => !isV4OrRange(a));
      if (bad) throw new Error("“" + bad + "” is not an address like 45.249.164.12 or a range like 45.249.164.0/24.");
      await M.post("/api/security", { action: "allowlist", addresses: list });
      say("Remote Desktop now accepts direct connections only from " + plural(list.length, "address", "addresses") + ".");
      secLoad(true, true); loadLive(true);
    } });
  ta.addEventListener("input", () => dlg.enable(ta.value.trim().length > 0));
}


/* ───────────────────────── 2.1: ransomware shield, programs in user folders, country filter, blocked addresses ───────────────────────── */
const SEC_COUNTRIES = [["IN", "India"], ["US", "United States"], ["GB", "United Kingdom"], ["CA", "Canada"], ["AU", "Australia"], ["NZ", "New Zealand"], ["AE", "United Arab Emirates"], ["SA", "Saudi Arabia"],
  ["SG", "Singapore"], ["MY", "Malaysia"], ["LK", "Sri Lanka"], ["NP", "Nepal"], ["BD", "Bangladesh"], ["PK", "Pakistan"], ["DE", "Germany"], ["FR", "France"], ["IT", "Italy"], ["ES", "Spain"],
  ["NL", "Netherlands"], ["CH", "Switzerland"], ["SE", "Sweden"], ["IE", "Ireland"], ["JP", "Japan"], ["KR", "South Korea"], ["CN", "China"], ["HK", "Hong Kong"], ["RU", "Russia"], ["BR", "Brazil"],
  ["ZA", "South Africa"], ["NG", "Nigeria"], ["KE", "Kenya"], ["EG", "Egypt"], ["TR", "Turkey"], ["ID", "Indonesia"], ["TH", "Thailand"], ["VN", "Vietnam"], ["PH", "Philippines"], ["QA", "Qatar"],
  ["KW", "Kuwait"], ["OM", "Oman"], ["BH", "Bahrain"], ["MX", "Mexico"]];
const secCountryName = (cc) => { const f = SEC_COUNTRIES.find((c) => c[0] === cc); return f ? f[1] + " (" + cc + ")" : cc; };
const RS_MODES = [["alert", "Only warn me", "Tells the administrators. Nothing is stopped."],
  ["stop", "Stop it and warn me", "Stops the program, signs that person out, blocks their address and tells the administrators."],
  ["lockdown", "Lock down", "As “Stop it”, and also signs out everybody who is not an administrator and makes shared folders read-only until you press Clear."]];
const RS_SENS = [[1, "Low: about 300 files in 10 seconds"], [2, "Normal: about 150 files in 10 seconds"], [3, "High: about 60 files in 10 seconds"]];
const RS_KIND = { alarm: ["Alarm", "red"], test: ["Test", "blu"], clear: ["Cleared", "grn"], info: ["Note", "gry"] };

/** Reads the three 2.1 answers; each failure is kept for its own card. Returns null for a server that is too old. */
async function sec21Fetch(q) {
  if (old21()) return null;
  const one = (route) => M.get(route, q).then((x) => ({ x }), (e) => ({ e }));
  const [a, b] = await Promise.all([one("/api/ransom"), one("/api/harden")]);
  return { rs: a.x || null, rsErr: a.x ? null : a.e, hd: b.x || null, hdErr: b.x ? null : b.e };
}
/** One change, then a fresh look. Returns the answer, or null when it failed (the reason is shown). */
async function sec21Post(route, body, okText) {
  Sec.busy = true; if (secAlive() && Sec.data) secDraw();
  try {
    const r = await M.post(route, body);
    if (okText) say(typeof okText === "function" ? okText(r || {}) : okText);
    return r || {};
  } catch (e) { sayErr(miss21(e) ? new Error(sentence21(e)) : e); return null; }
  finally {
    Sec.busy = false;
    if (secAlive()) await secLoad(true, true);
    loadLive(true);
  }
}
const secCan = (o) => (o && typeof o.canManage === "boolean" ? o.canManage : isSuper());
const secNote = (t) => h("p", { class: "note", style: { margin: "8px 0 0" } }, t);
const secHead2 = (title, sub, right) => h("div", { class: "ph2" }, h("h2", null, title), sub ? h("span", { class: "muted" }, sub) : null, h("div", { class: "grow" }), right || null);
const secOnlySuper = () => h("div", { class: "hint2", style: { margin: "0 0 12px" } }, "Only the main administrator can change this.");
/** A card whose data is still loading or failed; null when it is there. */
function secWait(title, data, err) {
  if (data) return null;
  return h("div", { class: "card mb", "data-card": title }, secHead2(title), h("div", { class: "blk" }, err ? h("p", { class: "t-bad", style: { margin: "0" } }, sentence21(err)) : skel(2)));
}
const secSeg = (options, value, onPick, label, disabled) => h("div", { class: "seg", role: "group", "aria-label": label },
  options.map(([v, t, sub]) => h("button", { type: "button", class: cx("segb", v === value && "on"), "aria-pressed": v === value, disabled: !!disabled, title: sub || null, "data-fk": "sg-" + label + "-" + v,
    onclick: () => { if (v !== value) onPick(v); } }, t)));

function sec21Cards() {
  if (old21()) return h("div", { class: "card mb", id: "sec21-old" }, secHead2("More protection", "Ransomware shield, programs in user folders, country filter, blocked addresses"),
    h("div", { class: "blk" }, h("p", { style: { margin: "0" } }, UPDATE21_TEXT)));
  return [secRansom(), secExe(), secWeb(), secCountry(), secBadIps()];
}

/* ───────── Ransomware shield ───────── */
function secRansom() {
  const r = Sec.rs, wait = secWait("Ransomware shield", r, Sec.rsErr); if (wait) return wait;
  const can = secCan(r), busy = Sec.busy, dis = busy || !can;
  const st = r.on ? (r.state === "alarm" ? "alarm" : "watching") : "off";
  const stPill = st === "alarm" ? pill("Alarm", "red") : st === "watching" ? pill("Watching", "grn") : pill("Off", "gry");
  const save = (change, okText) => sec21Post("/api/ransom", Object.assign({ action: "save" }, change), okText || "Saved.");
  const folders = Array.isArray(r.folders) ? r.folders : [];
  const addFolder = () => {
    const v = Sec.fAdd.trim(); if (!v) return;
    if (!/^[A-Za-z]:\\|^\\\\/.test(v)) { say("Type a folder like D:\\Data.", "err"); return; }
    if (folders.length >= 20) { say("Up to 20 folders can be watched.", "err"); return; }
    if (folders.some((f) => f.toLowerCase() === v.toLowerCase())) { Sec.fAdd = ""; secDraw(); return; }
    Sec.fAdd = ""; save({ folders: folders.concat([v]) }, "The folder is now watched.");
  };
  const fIn = h("input", { class: "in mono", id: "rs-folder", placeholder: "D:\\Data", "aria-label": "Folder to watch", "data-fk": "rs-folder", maxlength: 260, value: Sec.fAdd, disabled: dis,
    oninput: (e) => { Sec.fAdd = e.target.value; }, onkeydown: (e) => { if (e.key === "Enter") { e.preventDefault(); addFolder(); } } });
  const ev = Array.isArray(r.events) ? r.events.slice(0, 8) : [];
  const alarm = st === "alarm" ? h("div", { class: "hint2 warn", id: "rs-alarm", style: { margin: "0 0 12px" } },
    h("b", null, "Possible ransomware. "), hideAddr((r.last && r.last.text) || "Many files were changed very quickly."), r.since ? "  (since " + secWhen(r.since) + ")" : "") : null;
  return h("div", { class: "card mb", id: "rs-card" },
    secHead2("Ransomware shield", "Watches for files being locked by a harmful program", [stPill, swb(!!r.on, "Ransomware shield", (v) => save({ on: v }, v ? "The ransomware shield is on." : "The ransomware shield is off."), { disabled: dis })]),
    h("div", { class: "blk" },
      can ? null : secOnlySuper(), alarm,
      h("p", { style: { margin: "0 0 12px" } }, "When many files change within seconds, or a hidden decoy file is touched, the shield reacts as you choose below. It never touches administrators."),
      h("div", { class: "lbl" }, "When it sees ransomware"),
      secSeg(RS_MODES, r.mode, (v) => save({ mode: v }), "Reaction", dis),
      secNote((RS_MODES.find((m) => m[0] === r.mode) || RS_MODES[1])[2]),
      h("div", { class: "dt", style: { marginTop: "14px" } },
        h("div", { class: "dtl" }, h("label", { for: "rs-sens" }, "How easily it reacts"), selectEl(RS_SENS, r.sensitivity, (v) => save({ sensitivity: +v }), { id: "rs-sens", "aria-label": "How easily it reacts", disabled: dis, "data-fk": "rs-sens" })),
        h("div", { class: "dtl" }, h("span", null, "Decoy files"),
          h("div", { class: "dtt" }, h("span", { id: "rs-can-l" }, "Hidden files that nobody should touch"), swb(!!r.canaries, "Decoy files", (v) => save({ canaries: v }), { disabled: dis })))),
      h("div", { class: "lbl", style: { marginTop: "14px" } }, "Folders watched"),
      folders.length ? folders.map((f) => h("div", { class: "rsf" }, h("span", { class: "mono" }, f),
        h("button", { type: "button", class: "wbtn", disabled: dis, "data-fk": "rs-rm-" + f, "aria-label": "Stop watching " + f, onclick: () => save({ folders: folders.filter((x) => x !== f) }, "The folder is no longer watched.") }, "Remove")))
        : h("p", { class: "muted", id: "rs-all", style: { margin: "0 0 6px" } }, "Every drive of this server, except the Windows and program folders."),
      h("div", { style: { display: "flex", gap: "8px", margin: "8px 0 0", alignItems: "center", flexWrap: "wrap" } }, h("div", { style: { flex: "1 1 220px", maxWidth: "340px" } }, fIn),
        h("button", { type: "button", class: "wbtn", disabled: dis, "data-fk": "rs-add", onclick: addFolder }, "Add folder")),
      r.on ? secNote("Watching " + plural(Number(r.watched) || 0, "folder") + " with " + plural(Number(r.canaryCount) || 0, "decoy file") + ".") : null,
      h("div", { style: { display: "flex", gap: "8px", flexWrap: "wrap", marginTop: "14px" } },
        h("button", { type: "button", class: "wbtn" + (st === "alarm" ? " pri" : ""), disabled: dis || st !== "alarm", "data-fk": "rs-clear", onclick: () => sec21Post("/api/ransom", { action: "clear" }, "The alarm was cleared.") }, "Clear alarm"),
        h("button", { type: "button", class: "wbtn", disabled: dis || !r.on, "data-fk": "rs-test", onclick: () => sec21Post("/api/ransom", { action: "test" }, "A test alarm was sent. Nothing was stopped.") }, "Send a test alarm"))),
    h("div", { class: "gh g-rse" }, h("span", null, "When"), h("span", null, "What"), h("span", null, "Details")),
    ev.length ? ev.map((e) => { const k = RS_KIND[e.kind] || RS_KIND.info; return h("div", { class: "r g-rse rse" }, h("span", { "data-l": "When" }, secWhen(e.at)), h("span", { "data-l": "What" }, pill(k[0], k[1])), h("span", { "data-l": "Details" }, hideAddr(e.text || ""))); })
      : emptyRow("Nothing has happened yet."));
}

/* ───────── Programs in user folders ───────── */
const exeName = (pat) => {
  const t = String(pat || "").toLowerCase();
  return /downloads/.test(t) ? "Downloads" : /desktop/.test(t) ? "Desktop" : /roaming/.test(t) ? "Each person's application data" : /temp/.test(t) ? "Temporary files" : pat;
};
function secExe() {
  const hd = Sec.hd, wait = secWait("Programs in user folders", hd, Sec.hdErr); if (wait) return wait;
  const x = hd.exeBlock || {}, can = secCan(hd), busy = Sec.busy, dis = busy || !can;
  const names = Array.from(new Set((x.patterns || []).map(exeName)));
  const exCur = Sec.ex === null ? (x.exceptions || []).join("\n") : Sec.ex;
  const dirty = Sec.ex !== null && Sec.ex.split(/\r?\n/).map((l) => l.trim()).filter(Boolean).join("\n") !== (x.exceptions || []).join("\n");
  const stPill = x.on ? (x.applied ? pill("On", "grn") : pill("Waiting to be applied", "amb")) : pill("Off", "gry");
  const post = (b, t) => sec21Post("/api/harden", Object.assign({ action: "exeblock", on: !!x.on }, b), t);
  const turnOn = async () => {
    const yes = await confirmBox({ title: "Block programs in user folders?", text: ["People other than administrators will not be able to start programs from their Downloads, Desktop and temporary folders.",
      "Programs installed for one person only (some browsers and Teams) may stop working until you add their folder as an exception. It takes effect at each person's next sign-in."], okText: "Turn it on" });
    if (yes) await post({ on: true }, "Programs in user folders are now blocked from each person's next sign-in.");
    else if (secAlive()) secDraw();
  };
  const saveEx = () => {
    const list = Sec.ex.split(/\r?\n/).map((l) => l.trim()).filter(Boolean);
    const bad = list.find((l) => l.length > 260 || !/^([A-Za-z]:\\|%[A-Za-z]+%|\\\\)/.test(l));
    if (bad) { say("“" + bad.slice(0, 40) + "” is not a folder. Type one folder per line, like C:\\Tools.", "err"); return; }
    if (list.length > 100) { say("Up to 100 folders can be listed.", "err"); return; }
    Sec.ex = null; post({ exceptions: list }, "The exceptions were saved.");
  };
  const exTa = h("textarea", { class: "ta mono", id: "exe-ex", rows: 3, "aria-label": "Folders where programs may still run", spellcheck: "false", disabled: dis, "data-fk": "exe-ex", placeholder: "C:\\Tools",
    oninput: (e) => { Sec.ex = e.target.value; const b = $("#exe-save"); if (b) b.disabled = false; } });
  exTa.value = exCur;
  return h("div", { class: "card mb", id: "exe-card" },
    secHead2("Programs in user folders", "Stops programs started from Downloads, Desktop and temporary folders", [stPill, swb(!!x.on, "Block programs in user folders", (v) => (v ? turnOn() : post({ on: false }, "Programs in user folders can run again from each person's next sign-in.")), { disabled: dis })]),
    h("div", { class: "blk" },
      can ? null : secOnlySuper(),
      h("p", { style: { margin: "0 0 8px" } }, "Most harmful programs arrive as a download or an e-mail attachment and start from one of these folders. With this on, people who are not administrators cannot start programs from them."),
      h("p", { class: "muted", id: "exe-list", style: { margin: "0 0 6px" } }, "Blocked folders: " + (names.join(", ") || "none") + ". SI Remote's own folders are always allowed."),
      chkRow(!!x.scripts, "Also block scripts (such as .ps1, .vbs and .js files)", (v) => post({ scripts: v }, "Saved."), { disabled: dis, sub: "Some office tools run scripts. Leave this off unless you are sure.", fk: "exe-scripts" }),
      h("div", { class: "lbl", style: { marginTop: "12px" } }, "Folders where programs may still run (one per line)"),
      exTa,
      h("div", { style: { marginTop: "8px" } }, h("button", { type: "button", id: "exe-save", class: "wbtn", disabled: dis || !dirty, "data-fk": "exe-save", onclick: saveEx }, "Save exceptions")),
      secNote("It takes effect at each person's next sign-in. Administrators are not affected. " + (x.note ? hideAddr(x.note) : "")),
      h("div", { class: "hint2 warn", style: { margin: "10px 0 0" } }, "Programs that install for one person only, such as some browsers and Teams, may stop working until you add their folder as an exception.")));
}

/* ───────── 2.9: Website content filter (server) ───────── */
function secWeb() {
  const hd = Sec.hd, wait = secWait("Website filter", hd, Sec.hdErr); if (wait) return wait;
  const x = hd.webBlock, can = secCan(hd), busy = Sec.busy, dis = busy || !can;
  if (!x) return h("div", { class: "card mb", id: "web-card" }, secHead2("Websites", "Block websites on this server, including adult sites"),
    h("div", { class: "blk" }, h("p", { id: "web-old", style: { margin: "0" } }, "Update this server to 4.4 to filter websites.")));
  const stPill = x.on ? pill(plural(x.appliedCount || 0, "site") + " blocked", "grn") : pill("Off", "gry");
  const post = (b, t) => sec21Post("/api/harden", Object.assign({ action: "webblock" }, b), t);
  const blkCur = Sec.web === null || Sec.web === undefined ? (x.blocked || []).join("\n") : Sec.web;
  const alwCur = Sec.webAllow === null || Sec.webAllow === undefined ? (x.allowed || []).join("\n") : Sec.webAllow;
  const norm = (t) => t.split(/\r?\n/).map((l) => l.trim()).filter(Boolean).join("\n");
  const dirty = (Sec.web != null && norm(Sec.web) !== (x.blocked || []).join("\n")) || (Sec.webAllow != null && norm(Sec.webAllow) !== (x.allowed || []).join("\n"));
  const blkTa = h("textarea", { class: "ta mono", id: "web-blk", rows: 4, "aria-label": "Websites to block", spellcheck: "false", disabled: dis, placeholder: "facebook.com\nyoutube.com",
    oninput: (e) => { Sec.web = e.target.value; const b = $("#web-save"); if (b) b.disabled = false; } });
  blkTa.value = blkCur;
  const alwTa = h("textarea", { class: "ta mono", id: "web-allow", rows: 2, "aria-label": "Websites to always allow", spellcheck: "false", disabled: dis, placeholder: "example.com",
    oninput: (e) => { Sec.webAllow = e.target.value; const b = $("#web-save"); if (b) b.disabled = false; } });
  alwTa.value = alwCur;
  const save = () => { const bl = norm(Sec.web != null ? Sec.web : blkCur), al = norm(Sec.webAllow != null ? Sec.webAllow : alwCur); Sec.web = null; Sec.webAllow = null; post({ on: !!x.on, blocked: bl ? bl.split("\n") : [], allowed: al ? al.split("\n") : [] }, "Saved."); };
  return h("div", { class: "card mb", id: "web-card" },
    secHead2("Websites", "Block websites on this server, including adult sites", [stPill, swb(!!x.on, "Filter websites", (v) => post({ on: v }, v ? "Websites are now filtered on this server." : "Websites are no longer filtered."), { disabled: dis })]),
    h("div", { class: "blk" },
      can ? null : secOnlySuper(),
      h("p", { style: { margin: "0 0 10px" } }, "Blocks websites for everyone who uses this server, in every browser. It uses the Windows hosts file, so nothing is installed and no browser setting is needed."),
      chkRow(x.adult !== false, "Block adult sites (a built-in list of " + num(x.adultCount || 0) + " well-known sites)", (v) => post({ on: !!x.on, adult: v }, "Saved."), { disabled: dis, fk: "web-adult", sub: "Covers the best-known pornographic sites. Add your own below for the rest." }),
      h("div", { class: "lbl", style: { marginTop: "12px" } }, "Also block these sites (one per line)"),
      blkTa,
      h("div", { class: "lbl", style: { marginTop: "10px" } }, "Never block these sites (one per line)"),
      alwTa,
      h("div", { style: { marginTop: "8px" } }, h("button", { type: "button", id: "web-save", class: "wbtn", disabled: dis || !dirty, "data-fk": "web-save", onclick: save }, "Save sites")),
      secNote(x.note || "") ));
}

/* ───────── Country filter ───────── */
function secCountry() {
  const hd = Sec.hd, wait = secWait("Country filter", hd, Sec.hdErr); if (wait) return wait;
  const c = hd.country || {}, can = secCan(hd), busy = Sec.busy, dis = busy || !can;
  const cur = Sec.cf || { mode: c.mode === "block" ? "block" : "allow", countries: (c.countries || []).slice() };
  const dirty = !!Sec.cf && (cur.mode !== (c.mode === "block" ? "block" : "allow") || cur.countries.slice().sort().join() !== (c.countries || []).slice().sort().join());
  const edit = (f) => { Sec.cf = Sec.cf || { mode: cur.mode, countries: cur.countries.slice() }; f(Sec.cf); secDraw(); };
  const addC = () => {
    const raw = Sec.cAdd.trim(); if (!raw) return;
    const m = /\(([A-Za-z]{2})\)\s*$/.exec(raw), byName = SEC_COUNTRIES.find((x) => x[1].toLowerCase() === raw.toLowerCase());
    const cc = (m ? m[1] : byName ? byName[0] : raw).toUpperCase();
    if (!/^[A-Z]{2}$/.test(cc)) { say("Choose a country from the list, or type its two-letter code, like IN.", "err"); return; }
    Sec.cAdd = "";
    if (cur.countries.includes(cc)) { secDraw(); return; }
    if (cur.countries.length >= 60) { say("Up to 60 countries can be listed.", "err"); return; }
    edit((d) => { d.countries.push(cc); });
  };
  const save = (on) => {
    if (on && !cur.countries.length) { say("Choose at least one country first.", "err"); secDraw(); return; }
    Sec.cf = null;
    sec21Post("/api/harden", { action: "country", on: !!on, mode: cur.mode, countries: cur.countries }, on ? "The country filter is on." : (c.on ? "The country filter is off." : "Saved."));
  };
  const cIn = h("input", { class: "in", id: "cf-add", list: "cf-list", placeholder: "Country, like India or IN", "aria-label": "Add a country", "data-fk": "cf-add", maxlength: 40, value: Sec.cAdd, disabled: dis, autocomplete: "off",
    oninput: (e) => { Sec.cAdd = e.target.value; }, onkeydown: (e) => { if (e.key === "Enter") { e.preventDefault(); addC(); } } });
  const state = !c.on ? null : c.listReady ? "The list of addresses is ready (" + num(Number(c.ranges) || 0) + " ranges" + (c.updatedAt ? ", updated " + secWhen(c.updatedAt) : "") + ")."
    : c.refreshing ? "The list of addresses is being downloaded. The filter starts working when it is ready." : "The list of addresses is not ready yet, so the filter is not working yet.";
  const missing = (c.missing || []).filter(Boolean);
  const stPill = !c.on ? pill("Off", "gry") : c.listReady ? pill("On", "grn") : pill("Waiting for the list", "amb");
  return h("div", { class: "card mb", id: "cf-card" },
    secHead2("Country filter", "Allow or refuse PCs by the country they connect from", [stPill, swb(!!c.on, "Country filter", (v) => save(v), { disabled: dis })]),
    h("div", { class: "blk" },
      can ? null : secOnlySuper(),
      h("p", { style: { margin: "0 0 8px" } }, "Checks where a PC connects from, before it can try anything. It applies to PCs that connect with the Direct link only. It does not apply to the hosted link, and it never blocks your local network."),
      secSeg([["allow", "Only these countries"], ["block", "All except these countries"]], cur.mode, (v) => edit((d) => { d.mode = v; }), "Country rule", dis),
      h("div", { style: { display: "flex", gap: "6px", flexWrap: "wrap", margin: "10px 0 0" }, id: "cf-chips" }, cur.countries.length ? cur.countries.map((cc) => h("span", { class: "pill gry cfp" }, secCountryName(cc),
        can ? h("button", { type: "button", class: "cfx", "aria-label": "Remove " + secCountryName(cc), disabled: busy, "data-fk": "cf-rm-" + cc, onclick: () => edit((d) => { d.countries = d.countries.filter((x) => x !== cc); }) }, "×") : null))
        : h("span", { class: "muted" }, "No country chosen yet.")),
      h("datalist", { id: "cf-list" }, SEC_COUNTRIES.map(([cc, n]) => h("option", { value: n + " (" + cc + ")" }))),
      h("div", { style: { display: "flex", gap: "8px", margin: "10px 0 0", alignItems: "center", flexWrap: "wrap" } }, h("div", { style: { flex: "1 1 220px", maxWidth: "320px" } }, cIn),
        h("button", { type: "button", class: "wbtn", disabled: dis, "data-fk": "cf-addb", onclick: addC }, "Add country"),
        h("button", { type: "button", class: "wbtn pri", disabled: dis || !dirty, "data-fk": "cf-save", onclick: () => save(!!c.on) }, "Save"),
        h("button", { type: "button", class: "wbtn", disabled: dis || !c.on, "data-fk": "cf-refresh", onclick: () => sec21Post("/api/harden", { action: "countryrefresh" }, "The list of addresses is being refreshed.") }, "Refresh the list now")),
      state ? h("p", { class: cx("note", c.on && !c.listReady && "t-bad"), id: "cf-state", style: { margin: "10px 0 0" } }, state) : null,
      missing.length ? secNote("No list yet for " + missing.map(secCountryName).join(", ") + ".") : null,
      c.note ? secNote(hideAddr(c.note)) : null));
}

/* ───────── Blocked addresses ───────── */
function secBadIps() {
  const hd = Sec.hd, wait = secWait("Blocked addresses", hd, Sec.hdErr); if (wait) return wait;
  const can = secCan(hd), busy = Sec.busy, dis = busy || !can, list = Array.isArray(hd.badIps) ? hd.badIps : [];
  const add = () => {
    const a = Sec.ipA.trim(), m = Sec.ipM.trim();
    if (!/^\d{1,3}(\.\d{1,3}){3}$/.test(a) || a.split(".").some((x) => +x > 255)) { say("Type one address like 203.0.113.7.", "err"); return; }
    if (m && (!/^\d{1,6}$/.test(m) || +m < 1 || +m > 525600)) { say("Minutes must be a number from 1 to 525600, or empty to block until you unblock it.", "err"); return; }
    const body = { action: "ipblock", addr: a }; if (m) body.minutes = +m;
    Sec.ipA = ""; Sec.ipM = "";
    sec21Post("/api/harden", body, a + " is blocked" + (m ? " for " + plural(+m, "minute") : "") + ".");
  };
  const ipIn = h("input", { class: "in mono", id: "bip-addr", placeholder: "203.0.113.7", inputmode: "decimal", autocomplete: "off", maxlength: 15, "aria-label": "Address to block", "data-fk": "bip-addr", value: Sec.ipA, disabled: dis,
    oninput: (e) => { Sec.ipA = e.target.value; }, onkeydown: (e) => { if (e.key === "Enter") { e.preventDefault(); add(); } } });
  const mIn = h("input", { class: "in", id: "bip-min", type: "number", min: 1, max: 525600, step: 1, placeholder: "Minutes (optional)", "aria-label": "Minutes to block for", "data-fk": "bip-min", value: Sec.ipM, disabled: dis,
    oninput: (e) => { Sec.ipM = e.target.value; }, onkeydown: (e) => { if (e.key === "Enter") { e.preventDefault(); add(); } } });
  return h("div", { class: "card mb", id: "bip-card" },
    secHead2("Blocked addresses", "Nothing can connect from these addresses", pill(String(list.length), "gry")),
    can ? h("div", { class: "blk", style: { display: "flex", gap: "8px", flexWrap: "wrap", alignItems: "center" } },
      h("div", { style: { flex: "1 1 160px", maxWidth: "200px" } }, ipIn), h("div", { style: { flex: "1 1 160px", maxWidth: "200px" } }, mIn),
      h("button", { type: "button", class: "wbtn pri", disabled: dis, "data-fk": "bip-add", onclick: add }, "Block address"),
      h("span", { class: "muted", style: { fontSize: "12px" } }, "Leave the minutes empty to block until you unblock it.")) : h("div", { class: "blk" }, secOnlySuper()),
    h("div", { class: "gh g-bip" }, h("span", null, "Address"), h("span", null, "Why"), h("span", null, "Since"), h("span", null, "Until"), h("span", null, "Added"), h("span")),
    list.length ? list.map((b) => h("div", { class: "r g-bip", "data-addr": b.addr },
      h("span", { class: "mono" }, b.addr), h("span", { "data-l": "Why", title: b.reason || "" }, b.reason || "—"), h("span", { "data-l": "Since" }, secWhen(b.since)),
      h("span", { "data-l": "Until" }, b.until ? secWhen(b.until) : "Until you unblock it"), h("span", { "data-l": "Added" }, b.from ? pill("Shared from " + b.from, "blu") : b.auto ? pill("Automatic", "blu") : pill("By hand", "gry")),
      h("span", null, can ? h("button", { type: "button", class: "wbtn", disabled: busy, "data-fk": "bip-un-" + b.addr, onclick: () => sec21Post("/api/harden", { action: "ipunblock", addr: b.addr }, b.addr + " is no longer blocked.") }, "Unblock") : null)))
      : emptyRow("No address is blocked."));
}


/* ───────────────────────── 2.3: wrong passwords (brute-force protection per PC and per person) ───────────────────────── */
const BRUTE_FIELDS = [["pauseAfter", 1, 100], ["pauseWindowMin", 1, 1440], ["pauseMin", 1, 1440], ["blockAfter", 1, 1000], ["blockWindowMin", 1, 1440]];
/** 2.4: the permanent block of internet addresses (a server before 2.4 does not send these fields: the lines are then not shown). */
const BRUTE_PERM_FIELDS = [["permAfter", 0, 1000], ["permWindowMin", 1, 10080], ["unknownNames", 1, 20], ["unknownTries", 1, 100]];
const BRUTE_DEFAULT = { on: true, pauseAfter: 5, pauseWindowMin: 10, pauseMin: 15, blockAfter: 20, blockWindowMin: 1440, lockAccount: true };
const BRUTE_PERM_DEFAULT = { permAfter: 10, permWindowMin: 1440, unknownOn: true, unknownNames: 2, unknownTries: 3 };
const BRUTE_STATE = { ok: ["OK", "grn"], paused: ["Paused", "amb"], blocked: ["Blocked", "red"] };
/** The settings as saved on the server, with the defaults for anything missing. */
const bruteSaved = (d) => Object.assign({}, BRUTE_DEFAULT, brutePerm(d) ? BRUTE_PERM_DEFAULT : {}, isObj(d.brute) ? d.brute : {});
/** True when the server knows the permanent block (2.4): it sends permAfter. */
const brutePerm = (d) => isObj(d.brute) && d.brute.permAfter !== undefined;
/** True when the server blocks PCs only by hand (2.4, known-good addresses): its brutePcs rows carry adminBlocked. An older server shows no Block button. */
const bruteBlockable = (d) => Array.isArray(d.brutePcs) && d.brutePcs.length > 0 && d.brutePcs.every((p) => p.adminBlocked !== undefined);
/** "" when the numbers can be saved, else the sentence. */
function bruteProblem(b) {
  const fields = b.permAfter === undefined ? BRUTE_FIELDS : BRUTE_FIELDS.concat(BRUTE_PERM_FIELDS);
  for (const [k, lo, hi] of fields) { const v = b[k]; if (!Number.isInteger(v) || v < lo || v > hi) return "Use whole numbers: " + bruteLabel(k) + " between " + num(lo) + " and " + num(hi) + "."; }
  if (b.blockAfter <= b.pauseAfter) return "Block after more wrong passwords than pause after.";
  return "";
}
const bruteLabel = (k) => ({ pauseAfter: "wrong passwords before a pause", pauseWindowMin: "the minutes they are counted in", pauseMin: "the minutes of a pause", blockAfter: "wrong passwords before a block", blockWindowMin: "the minutes they are counted in",
  permAfter: "wrong passwords before a permanent block (0 = never)", permWindowMin: "the minutes they are counted in", unknownNames: "different user names that do not exist", unknownTries: "attempts with user names that do not exist" })[k] || k;

function secBrute(d) {
  const card = (body, right) => h("div", { class: "card mb", id: "brute-card" }, secHead2("Wrong passwords", "Pauses a PC that keeps sending wrong passwords; blocks an address that keeps going", right), body);
  if (old23() || !isObj(d.brute)) return card(h("div", { class: "blk" }, h("p", { id: "brute-old", style: { margin: "0" } }, UPDATE23_TEXT)));
  const saved = bruteSaved(d), can = isSuper(), busy = Sec.busy, dis = busy || !can;
  const cur = Sec.br || saved;
  const dirty = !!Sec.br && JSON.stringify(Sec.br) !== JSON.stringify(saved);
  const edit = (f) => { Sec.br = Sec.br || Object.assign({}, saved); f(Sec.br); secDraw(); };
  const numIn = (k, fk, min = 1) => h("input", { class: cx("in bnum", !Number.isInteger(cur[k]) && "bad"), type: "number", inputmode: "numeric", min, step: 1, id: "br-" + k, "data-fk": fk, "aria-label": bruteLabel(k), disabled: dis,
    value: cur[k] === undefined || cur[k] === null ? "" : String(cur[k]),
    oninput: (e) => { const v = e.target.value.trim(); Sec.br = Sec.br || Object.assign({}, saved); Sec.br[k] = /^\d{1,6}$/.test(v) ? +v : NaN; const b = $("#br-save"); if (b) b.disabled = dis; } });
  const sentence = (parts) => h("div", { class: "bline" }, parts.map((x) => (typeof x === "string" ? h("span", null, x) : x)));
  const list = Array.isArray(d.brutePcs) ? d.brutePcs : [];
  const stPill = !saved.on ? pill("Off", "gry") : list.some((p) => p.state === "blocked") ? pill(plural(list.filter((p) => p.state === "blocked").length, "PC") + " blocked", "red")
    : list.some((p) => p.state === "paused") ? pill(plural(list.filter((p) => p.state === "paused").length, "PC") + " paused", "amb") : pill("On", "grn");
  const save = async () => {
    const b = Object.assign({}, saved, Sec.br || {});
    const problem = bruteProblem(b);
    if (problem) { say(problem, "err"); return; }
    const r = await secPost({ action: "bruteSave", brute: b }, "Saved.");
    if (r) Sec.br = null; else if (secAlive()) secDraw();
  };
  const switchOn = async (v) => {
    const r = await secPost({ action: "bruteSave", brute: Object.assign({}, saved, Sec.br || {}, { on: v }) }, v ? "Wrong passwords are counted again." : "Wrong passwords are no longer counted. PCs are never paused or blocked.");
    if (r) Sec.br = null; else if (secAlive()) secDraw();
  };
  const rows = list.map((p) => {
    const [text, cls] = BRUTE_STATE[p.state] || BRUTE_STATE.ok;
    const key = "br-" + (p.id || p.certFp8 || p.name);
    // 2.4: a PC (a hardware id or a certificate, never an address) is blocked only by hand, with Block; a known address (signed in lately, or allowed) is never blocked
    const isPc = bruteBlockable(d) && !!p.id && !/^addr:/.test(p.id);
    const unblock = p.state !== "ok" && can ? h("button", { type: "button", class: "wbtn", disabled: busy, "data-fk": "br-un-" + (p.id || p.name), onclick: () => secPost({ action: "bruteUnblock", id: p.id }, (p.name || "The PC") + " can try again.") }, "Unblock") : null;
    const block = isPc && p.state !== "blocked" && can ? h("button", { type: "button", class: "wbtn", disabled: busy, "data-fk": "br-bl-" + p.id, onclick: () => secPost({ action: "bruteBlock", id: p.id }, (p.name || "The PC") + " is blocked until you unblock it.") }, "Block") : null;
    return h("div", { class: "r g-brt", "data-pc": p.id || "" },
      h("span", { class: "b" }, p.name || "PC", p.certFp8 || hwShort(p.id) ? h("span", { class: "muted", style: { display: "block", fontWeight: "400" } }, idChip(hwShort(p.id) || p.certFp8, key, secDraw)) : null),
      h("span", { "data-l": "User" }, p.user || "—", Array.isArray(p.names) && p.names.length ? h("span", { class: "muted", style: { display: "block", fontSize: "12px" } }, "Names that do not exist: " + p.names.join(", ")) : null),
      h("span", { "data-l": "Wrong passwords" }, num(p.failures || 0)),
      h("span", { "data-l": "Status" }, p.known === true && p.state !== "blocked" ? pill("Known address — not blocked", "grn") : p.state === "blocked" && p.permanent ? pill("Permanent", "red") : pill(text, cls)),
      h("span", { "data-l": "Until" }, p.state === "ok" ? "—" : p.until ? secWhen(p.until) : "You unblock it"),
      h("span", { style: { display: "flex", gap: "6px", flexWrap: "wrap" } }, unblock, block));
  });
  return card([
    h("div", { class: "blk" },
      can ? null : secOnlySuper(),
      h("p", { style: { margin: "0 0 12px" } }, bruteBlockable(d)
        ? "Every wrong password is counted for the PC it came from and for the person. A PC that sends too many is paused for a while; it is blocked only when you block it here. An address on the internet that keeps going is blocked until you unblock it — never one that signed in successfully in the last 30 days, is on the allowed list or is an exception." + (cur.foreignBlock !== undefined ? " The admins get one e-mail a day with everything that was blocked." : " The admins are alerted each time.")
        : "Every wrong password is counted for the PC it came from and for the person. A PC that sends too many is paused for a while, and one that keeps going is blocked until you unblock it. The admins are alerted each time."),
      sentence(["Pause a PC after", numIn("pauseAfter", "br-pa"), "wrong passwords within", numIn("pauseWindowMin", "br-pw"), "minutes, for", numIn("pauseMin", "br-pm"), "minutes."]),
      sentence(["Block it after", numIn("blockAfter", "br-ba"), "wrong passwords within", numIn("blockWindowMin", "br-bw"), "minutes."]),
      brutePerm(d) ? h("div", { id: "brute-perm", style: { marginTop: "12px" } },
        h("p", { style: { margin: "0 0 8px" } }, "Addresses on the internet that reach the Remote Desktop port directly can also be blocked for good. Such a block has no end: you lift it with Unblock, here or on the blocked-addresses list, and the other servers of your account block the address too. Addresses on the allowed list, and addresses someone signed in from in the last 30 days, are never blocked for good."),
        sentence(["Block permanently after", numIn("permAfter", "br-pa2", 0), "wrong passwords within", numIn("permWindowMin", "br-pw2"), "minutes (0 = never)."]),
        chkRow(cur.unknownOn !== false, "Block permanently when user names that do not exist are tried", (v) => edit((b) => { b.unknownOn = v; }), { disabled: dis, fk: "br-unk", sub: "Someone who tries names like admin or test, which are not on this server, is guessing." }),
        sentence(["after", numIn("unknownNames", "br-un"), "different names or", numIn("unknownTries", "br-ut"), "attempts within 24 hours."])) : null,
      cur.foreignBlock !== undefined ? h("div", { id: "brute-foreign", style: { marginTop: "12px" } },
        chkRow(cur.foreignBlock !== false, "Block an address outside " + (cur.homeCountry || "India") + " permanently at its first wrong password", (v) => edit((b) => { b.foreignBlock = v; }),
          { disabled: dis, fk: "br-for", sub: "Never an address you unblocked by hand (it becomes an exception), one someone signed in from in the last 30 days, or one on the allowed list." + (d.brute.homeListReady === false ? " The list of " + (d.brute.homeCountry || "India") + "'s addresses is still being downloaded; until then the normal rules apply." : "") })) : null,
      chkRow(cur.lockAccount !== false, "Also lock the Windows account for the pause time (the lockout rule of Windows)", (v) => edit((b) => { b.lockAccount = v; }), { disabled: dis, fk: "br-lock", sub: "Windows then refuses that person's password everywhere for the pause time, not only through SI Remote." }),
      h("div", { style: { display: "flex", gap: "8px", marginTop: "10px", alignItems: "center", flexWrap: "wrap" } },
        h("button", { type: "button", id: "br-save", class: "wbtn pri", disabled: dis || !dirty, "data-fk": "br-save", onclick: save }, "Save"),
        dirty ? h("button", { type: "button", class: "wbtn", disabled: busy, "data-fk": "br-discard", onclick: () => { Sec.br = null; secDraw(); } }, "Discard") : null,
        h("span", { class: "muted", style: { fontSize: "12px" } }, "A PC on the hosted link is checked before its remote screen opens; a PC on the Direct link at its handshake."))),
    h("div", { class: "gh g-brt" }, h("span", null, "PC"), h("span", null, "User"), h("span", null, "Wrong passwords"), h("span", null, "Status"), h("span", null, "Until"), h("span")),
    rows.length ? rows : emptyRow("No PC has sent a wrong password lately."),
    Array.isArray(d.bruteExceptions) ? bruteExceptionsBlock(d.bruteExceptions, can, busy) : null,
  ], [stPill, swb(!!saved.on, "Wrong passwords", switchOn, { disabled: dis })]);
}

/** 2.9: addresses that are never blocked automatically (unblocking an address by hand puts it here). */
function bruteExceptionsBlock(list, can, busy) {
  const inp = h("input", { class: "in", placeholder: "88.214.25.124", "aria-label": "Address to add as an exception", style: { width: "180px" }, disabled: !can || busy });
  return h("div", { class: "blk", id: "brute-exceptions", style: { borderTop: "1px solid var(--line2)" } },
    h("h3", { style: { margin: "0 0 4px", fontSize: "14px" } }, "Exceptions"),
    h("p", { class: "muted", style: { margin: "0 0 8px", fontSize: "12.5px" } }, "Addresses that are never blocked automatically, wherever they are. An address you unblock by hand is added here."),
    list.length ? h("div", { class: "brexc" }, list.map((x) => h("div", { class: "r g-brx", "data-addr": x.addr },
      h("span", { class: "mono b" }, x.addr), h("span", { class: "muted" }, [x.by, x.at ? fmtWhen(x.at) : ""].filter(Boolean).join(" · ")),
      can ? h("button", { type: "button", class: "wbtn sm", disabled: busy, onclick: () => secPost({ action: "bruteException", addr: x.addr, remove: true }, x.addr + " is no longer an exception.") }, "Remove") : h("span")))) : h("p", { class: "muted", style: { margin: "0 0 8px" } }, "No exceptions."),
    can ? h("div", { style: { display: "flex", gap: "8px", marginTop: "8px" } }, inp,
      h("button", { type: "button", class: "wbtn", disabled: busy, onclick: () => { const a = inp.value.trim(); if (a) secPost({ action: "bruteException", addr: a }, a + " is never blocked automatically now."); } }, "Add exception")) : null);
}

/* ───────────────────────── 2.4.2: one session per person ───────────────────────── */
const UPDATE242_TEXT = "Update this server to 2.4.2 to use this.";
/** The card "One session per person": two switches (super only) and the sentence that says what happens. A server before 2.4.2 sends no `single`. */
function secSingle(d) {
  const card = (body, right) => h("div", { class: "card mb", id: "single-card" }, secHead2("One session per person", "A person is signed in from one PC at a time", right), body);
  if (!isObj(d.single)) return card(h("div", { class: "blk" }, h("p", { id: "single-old", style: { margin: "0" } }, UPDATE242_TEXT)));
  const x = d.single, can = isSuper(), busy = Sec.busy, dis = busy || !can;
  const on = x.on !== false, takeover = x.takeover !== false;
  const save = (change, okText) => secPost({ action: "singleSave", single: Object.assign({ on, takeover }, change) }, okText);
  const stPill = !on ? pill("Off", "gry") : x.applied === false ? pill("On — waiting for Windows", "amb") : pill("On", "grn");
  const sentence = !on
    ? "Off: a person may be signed in from several PCs at the same time, each with its own session."
    : takeover
      ? "When somebody signs in from a second PC, the new sign-in takes over: the session on the first PC is signed out, and the Activity list shows which PC signed in and which was signed out."
      : "When somebody signs in from a second PC while still signed in on the first, the new sign-in is refused: \"This account is already signed in from OFFICE-1. Sign out there first, or ask your administrator.\"";
  return card(h("div", { class: "blk" },
    can ? null : secOnlySuper(),
    h("p", { style: { margin: "0 0 12px" } }, "Each person has one session on this server. A sign-in from another PC either takes over that session or is refused. Administrators are not limited. Windows is told to keep one session per person as well, so the rule holds even for sign-ins that do not come through SI Remote."),
    h("div", { class: "swrow", style: { display: "flex", alignItems: "center", gap: "10px", marginBottom: "8px" } },
      swb(on, "One session per person", (v) => save({ on: v }, v ? "One session per person is on." : "One session per person is off. People may sign in from several PCs at once."), { disabled: dis }),
      h("span", null, "One session per person")),
    h("div", { class: "swrow", style: { display: "flex", alignItems: "center", gap: "10px", marginBottom: "12px" } },
      swb(takeover, "A new sign-in takes over the existing session", (v) => save({ takeover: v }, v ? "A new sign-in now takes over the existing session." : "A new sign-in is now refused while the person is signed in elsewhere."), { disabled: dis || !on }),
      h("span", { class: cx(!on && "muted") }, "A new sign-in takes over the existing session (off: the new sign-in is refused)")),
    h("p", { id: "single-sentence", class: "note", style: { margin: "0" } }, sentence),
    on && x.applied === false ? h("p", { id: "single-applied", class: "t-bad", style: { margin: "8px 0 0" } }, "The Windows setting for one session per person is not in place yet. SI Remote writes it again at its next start; until then SI Remote itself signs out the extra session within a few seconds.") : null),
  [stPill]);
}
