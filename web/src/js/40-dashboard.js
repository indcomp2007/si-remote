/* ───────────────────────── Dashboard ───────────────────────── */
const Dash = {
  pg: null, host: null,
  logins: null, loginsAt: 0, kind: "", q: "", showN: 100, sig: "",
  series: null, seriesDays: 1,
  users: null, userDays: 1, sortKey: "connectedHours", sortDir: -1,
  drawerName: "", back: null,
  el: {},
  reset() { this.logins = null; this.loginsAt = 0; this.series = null; this.users = null; this.sig = ""; this.drawerName = ""; this.showN = 100; this.kind = ""; this.q = ""; this.hFrom = ""; this.hTo = ""; this.hPage = 0; },
};

TABS.dashboard = {
  reset() { Dash.reset(); },
  mount(c, fresh) {
    Dash.host = c; Dash.drawerName = "";
    Dash.pg = h("div", { class: "pg" }); mount(c, Dash.pg);
    const gate = monitorGate(true);
    if (gate) { mount(Dash.pg, h("div", { class: "pgh" }, h("h1", { class: "h1" }, "Dashboard")), gate); return; }
    const E = Dash.el = {};
    E.updated = h("div", { class: "live" });
    E.kpis = h("div", { class: "cards4" });
    E.device = h("div");   // 2.6: a line when device control is on for this server
    E.facts = h("div", { class: "card mb facts" });
    E.quota = h("div");
    E.brute = h("div");
    E.who = h("div", { class: "card mb" });
    E.hist = h("div", { class: "card mb" });
    E.load = h("div", { class: "card mb" });
    E.rep = h("div", { class: "card mb" });
    mount(Dash.pg, h("div", { class: "pgh" }, h("h1", { class: "h1" }, "Dashboard"), E.updated),
      oldMonitor(curServer()) ? h("div", { class: "hint2 warn", style: { margin: "0 0 14px" } }, "This server runs an older version of SI Remote. Some numbers are missing, and sending messages or signing people out needs the 1.6 update. Run SI Remote Server on it and choose Update.") : null,
      E.kpis, E.device, E.facts, E.quota, E.brute, E.who, E.hist, E.load, E.rep);
    buildHistory(); buildLoad(); buildReport();
    drawLive();
    if (S.live) watchToday();   // 2.8: the live numbers may have come in on the server's home already; they are the starting point
    loadAll(!!fresh);
  },
  refresh(force) { if (Dash.el.who && document.contains(Dash.el.who)) loadAll(!!force); },
  onLive() { if (!Dash.el.who || !document.contains(Dash.el.who)) return; drawLive(); watchToday(); },
  onLiveError(e) { if (Dash.el.updated && document.contains(Dash.el.updated)) mount(Dash.el.updated, h("span", { class: "dot2 stale" }), "Not updated: " + errText(e)); },
  tick(due) { /* the numbers come from the live clock; the history and reports load on opening, on Refresh and when new sign-ins appear */ },
};

function loadAll(fresh) {
  if (!Dash.el.who) return;
  loadLogins(fresh); loadSeries(fresh); loadUsers(fresh);
}

/* ───────── live part: cards and the "who is using" table ───────── */
function kpi(k, v, sub, meterPct) {
  const cls = meterPct >= 90 ? "bad" : meterPct >= 80 ? "warn" : "";
  return h("div", { class: "card kpi" }, h("div", { class: "k" }, k), h("div", { class: "v" }, v),
    meterPct !== undefined ? h("div", { class: "meter" }, h("i", { class: cls, style: { width: Math.max(0, Math.min(100, meterPct)) + "%" } })) : null,
    h("div", { class: "s" }, sub));
}

/** 2.6 (DEVICE): a line on the Dashboard when device control is on for this server. */
function dashDeviceLine() {
  const s = curServer();
  if (!MULTI || !s || !s.localControl || old26()) return null;
  return h("div", { class: "hint2", id: "dash-device", style: { margin: "0 0 14px", display: "flex", alignItems: "center", gap: "10px", flexWrap: "wrap" } },
    icon ? icon("eye", 16) : null,
    h("span", null, "Device control is on. Screenshots are only taken while the banner “This PC is monitored” is shown."),
    isSuper() ? h("button", { type: "button", class: "lnk", "data-fk": "dash-device-open", onclick: () => { Pcs.view = "device"; go(tabHash("pcs")); } }, "Device control") : null);
}

function drawLive() {
  const E = Dash.el, l = S.live;
  if (!E.kpis || !document.contains(E.kpis)) return;
  if (E.device) mount(E.device, dashDeviceLine());
  const snap = l && l.snapshot;
  if (!snap) {
    mount(E.updated, h("span", { class: "dot2 stale" }), l ? "Collecting the first sample…" : "Loading…");
    mount(E.kpis, [1, 2, 3, 4].map(() => h("div", { class: "card kpi" }, skel(2))));
    mount(E.facts); E.facts.hidden = true;
    mount(E.who, h("div", { class: "ph2" }, h("h2", null, "Who is using the server now")), l ? emptyRow("The first reading arrives within a minute.") : skel(3));
    return;
  }
  const sv = snap.server, users = snap.users || [];
  const age = (Date.now() - ms(snap.time)) / 1000;
  mount(E.updated, h("span", { class: cx("dot2", age > 120 && "stale") }), "Updated " + fmtTime(snap.time) + (age > 120 ? " (the data is old)" : ""));
  const direct = users.filter((u) => u.via === "direct").length, viaKnown = users.every((u) => u.via === "direct" || u.via === "link");
  const seats = isObj(l.seats) ? l.seats : null;
  const worst = (sv.disks || []).slice().sort((a, b) => b.usedPct - a.usedPct)[0];
  mount(E.kpis,
    kpi("Users now", String(users.length), [!users.length ? "Nobody is signed in" : !viaKnown ? "Connection type not known" : direct ? direct + " without SI Remote" : "All connected with SI Remote",
      seats && seats.max > 0 ? h("div", { class: "seatline" }, "Limit " + seats.max + "  ·  " + (seats.used || 0) + " of " + seats.max + " used ", seats.full ? pill("Full", "red") : null) : null]),
    kpi("CPU", pct0(sv.cpu), l.peakCpuToday !== undefined && l.peakCpuToday !== null ? "Peak today " + pct0(l.peakCpuToday) : pct1(sv.cpuUsers) + " from users · " + sv.cores + " cores", sv.cpu),
    kpi("Memory", pct0(sv.memPct), sv.memUsedGb + " of " + sv.memTotalGb + " GB", sv.memPct),
    kpi("Fullest disk", worst ? pct0(worst.usedPct) : "—", worst ? worst.drive + " " + Math.round((worst.totalGb - worst.freeGb) * 10) / 10 + " of " + worst.totalGb + " GB" : "No fixed disks", worst ? worst.usedPct : undefined));

  const t = l.today || {};
  const up = sv.uptimeSeconds || 0, dd = Math.floor(up / 86400), hh = Math.floor((up % 86400) / 3600);
  const br = users.reduce((a, u) => a + (u.browserMemMb || 0), 0), brUsers = users.filter((u) => u.browserMemMb > 0).length;
  E.facts.hidden = false;
  mount(E.facts,
    h("div", { class: "fact" }, h("div", { class: "k" }, "Sign-ins today"), h("div", { class: "v" }, num((t.Logon || 0) + (t.Reconnect || 0))), h("div", { class: "s" }, "Logons and reconnects")),
    h("div", { class: "fact" }, h("div", { class: "k" }, "Failed sign-ins today"), h("div", { class: cx("v", t.Failed && "bad") }, num(t.Failed || 0)), h("div", { class: "s" }, t.Failed ? "Wrong passwords or names" : "None")),
    h("div", { class: "fact" }, h("div", { class: "k" }, "Running for"), h("div", { class: "v" }, dd ? dd + "d " + hh + "h" : hh + "h " + Math.floor((up % 3600) / 60) + "m"), h("div", { class: "s" }, "Since " + fmtDT(sv.bootTime))),
    h("div", { class: "fact" }, h("div", { class: "k" }, "Browsers"), h("div", { class: "v" }, br ? fmtMem(br) : "—"),
      h("div", { class: "s" }, br ? Math.round(br / 1024 / (sv.memTotalGb || 1) * 100) + "% of memory · " + plural(brUsers, "person", "people") : "None open")));
  drawQuotaLine(); drawBruteLine();
  if (!pop.close) drawWho();
}

/** 2.3: a line when PCs are paused or blocked after wrong passwords: the live numbers carry brute { paused, blocked }. */
function drawBruteLine() {
  const E = Dash.el, b = S.live && isObj(S.live.brute) ? S.live.brute : null; if (!E.brute) return;
  const paused = b ? b.paused | 0 : 0, blocked = b ? b.blocked | 0 : 0;
  mount(E.brute, paused || blocked ? h("div", { class: cx("hint2", blocked ? "bad" : "warn"), id: "brute-line", style: { margin: "0 0 14px" } },
    blocked ? plural(blocked, "PC") + " blocked" : null, blocked && paused ? "  \u00b7  " : null, paused ? plural(paused, "PC") + " paused" : null,
    " after wrong passwords  \u00b7  ", h("button", { type: "button", class: "lnk", onclick: () => go(MULTI ? "#/s/" + S.sub + "/security" : "#/security") }, "See Security")) : null);
}
/** 2.2: a line when folders with a disk quota are full (or nearly): the live numbers carry quota { full, warn }. */
function drawQuotaLine() {
  const E = Dash.el, q = S.live && isObj(S.live.quota) ? S.live.quota : null; if (!E.quota) return;
  const full = q ? q.full | 0 : 0, warn = q ? q.warn | 0 : 0;
  mount(E.quota, full || warn ? h("div", { class: cx("hint2", full ? "bad" : "warn"), id: "quota-line", style: { margin: "0 0 14px" } },
    full ? plural(full, "folder") + " full" : null, full && warn ? "  \u00b7  " : null, warn ? warn + (warn === 1 ? " folder is" : " folders are") + " nearly full" : null,
    "  \u00b7  ", h("button", { type: "button", class: "lnk", onclick: () => go(MULTI ? "#/s/" + S.sub + "/users" : "#/users") }, "See disk quotas")) : null);
}

function drawWho() {
  const E = Dash.el; if (!E.who) return;
  const snap = S.live && S.live.snapshot, users = snap ? snap.users || [] : [];
  // 2.6 (MSG): one message to everyone who is signed in, through the monitor's /api/message (both roles; a 2.6 monitor)
  const head = h("div", { class: "ph2" }, h("h2", null, "Who is using the server now"), pill(String(users.length), "gry"), h("div", { class: "grow" }),
    !oldMonitor(curServer()) ? h("button", { type: "button", class: "wbtn", "data-fk": "msg-all", disabled: old26() || !users.length, title: old26() ? UPDATE26_TEXT : null, onclick: messageAllDialog }, "Message everyone…") : null);
  const rows = users.map((u) => {
    const direct = u.via === "direct";
    const st = u.state === "Disconnected" ? "Disconnected" : (u.idleMinutes || 0) >= 5 ? "Idle" : "Active";
    const logon = ms(u.logonTime) ? (isToday(u.logonTime) ? fmtTime(u.logonTime) : fmtDT(u.logonTime)) : "—";
    const sub = ["CPU " + pct1(u.cpu), fmtMem(u.memMb || 0)].concat(u.workspace ? ["Workspace"] : []).join(" · ");
    const act = actionsMenu("Actions for " + u.user, [
      { title: "Send message…", desc: "A note on top of their screen.", run: () => sendMessageDialog(u) },
      { title: "Disconnect", desc: "Their programs keep running. They can reconnect.", run: () => sessionAction({ action: "disconnect", sessionId: u.sessionId, user: u.user }, u.user + " was disconnected.") },
      { title: "Sign out", desc: "60-second warning, then their programs close.", run: async () => {
        if (await confirmBox({ title: "Sign out " + u.user + "?", text: "They get a 60-second warning, then their programs close. Unsaved work is lost.", okText: "Sign out", danger: true }))
          sessionAction({ action: "signout", sessionId: u.sessionId, user: u.user, reason: "admin" }, u.user + " gets a 60-second warning, then is signed out.");
      } },
    ], "who");
    return h("div", { class: "r g-who click", title: "Show details", onclick: (e) => { if (e.target.closest("[data-pop]")) return; openUserDrawer(u.user); } },
      h("span", { class: "nm", "data-l": "User" }, h("span", { class: "nm1" }, u.user), h("span", { class: "nm2" }, sub)),
      h("span", { "data-l": "PC" }, u.client || "—", whoPcLine(u)),
      h("span", { "data-l": "Connection" }, u.via === "direct" ? pill("Direct" + (u.address ? " · " + u.address : ""), "amb") : u.via === "link" ? pill("SI Remote", "grn") : pill("Not known", "gry")),
      h("span", { "data-l": "State" }, st),
      h("span", { "data-l": "Since" }, logon),
      act);
  });
  mount(E.who, head,
    h("div", { class: "gh g-who" }, h("span", null, "User"), h("span", null, "PC"), h("span", null, "Connection"), h("span", null, "State"), h("span", null, "Since"), h("span")),
    rows.length ? rows : emptyRow("Nobody is signed in."));
}

/** 2.1: the PC a session really comes from, by its hardware ID, under the name the PC reports. */
function whoPcLine(u) {
  const pc = isObj(u.pc) ? u.pc : null; if (!pc) return null;
  const sid = pc.shortId || hwShort(pc.id), nm = String(pc.name || "");
  const reg = nm && u.client && nm.toLowerCase() !== String(u.client).toLowerCase() ? "registered as " + nm : "";
  if (!sid && !reg) return null;
  const chip = idChip(sid, "who-" + (u.sessionId || u.user) + "-" + sid, drawWho);
  return h("span", { class: "pctag", "data-pcid": sid || "1" }, chip, chip && reg ? "  \u00b7  " : null, reg || null);
}

function sessionAction(body, okText) {
  return M.post("/api/session", body).then((r) => { say((r && r.message) || okText); setTimeout(() => loadLive(true), 1500); }).catch(sayErr);
}

function sendMessageDialog(u) {
  const ta = h("textarea", { class: "ta", rows: 3, maxlength: 300, id: "d-msg" });
  ta.value = "Please save your work. The server will restart in 10 minutes.";
  const QUICK = [["Server restarts soon", "Please save your work. The server will restart in 10 minutes."], ["Please sign out", "Please sign out now. Maintenance is starting."], ["Call the office", "Please call the office when you see this."]];
  const dlg = openDialog({
    title: "Send a message to " + u.user, okText: "Send message",
    body: h("div", null, h("label", { class: "lbl", for: "d-msg" }, "Message"), ta,
      h("div", { class: "chips2" }, QUICK.map(([l, t]) => h("button", { type: "button", class: "chipb", onclick: () => { ta.value = t; dlg.enable(true); ta.focus(); } }, l))),
      h("p", { class: "note", style: { margin: "12px 0 0" } }, "It appears as a message on their screen. They click OK to close it. Works for people signed in without SI Remote too.")),
    onOk: async () => {
      const t = ta.value.trim(); if (!t) throw new Error("Write a message first.");
      const r = await M.post("/api/session", { action: "message", sessionId: u.sessionId, user: u.user, text: t });
      say((r && r.message) || "Message sent to " + u.user + ".");
    },
  });
  ta.addEventListener("input", () => dlg.enable(ta.value.trim().length > 0));
}

/** 2.6 (MSG): a message to everyone signed in on this server now (disconnected people do not see it). */
function messageAllDialog() {
  const users = (S.live && S.live.snapshot && S.live.snapshot.users) || [];
  const seen = users.filter((u) => u.state !== "Disconnected").length;
  const ta = h("textarea", { class: "ta", rows: 3, maxlength: 300, id: "d-msg-all" });
  ta.value = "Please save your work. The server will restart in 10 minutes.";
  const QUICK = [["Server restarts soon", "Please save your work. The server will restart in 10 minutes."], ["Please sign out", "Please sign out now. Maintenance is starting."], ["Call the office", "Please call the office when you see this."]];
  const dlg = openDialog({
    title: "Message everyone on " + curServer().label, okText: "Send to " + plural(seen, "person", "people"),
    body: h("div", null, h("label", { class: "lbl", for: "d-msg-all" }, "Message"), ta,
      h("div", { class: "chips2" }, QUICK.map(([l, t]) => h("button", { type: "button", class: "chipb", onclick: () => { ta.value = t; dlg.enable(true); ta.focus(); } }, l))),
      h("p", { class: "note", style: { margin: "12px 0 0" } }, "It appears on the screen of everyone signed in now. People who are disconnected do not see it; they are not counted.")),
    onOk: async () => {
      const t = ta.value.trim(); if (!t) throw new Error("Write a message first.");
      const r = await M.post("/api/message", { to: "all", text: t }).catch((e) => { throw new Error(sentence26(e)); });
      say((r && r.message) || "Message sent.");
    },
  });
  ta.addEventListener("input", () => dlg.enable(ta.value.trim().length > 0));
}

/* ───────── sign-in history ───────── */
/* 2.9: the sign-in history is short: one day (today unless a date is picked) or a date range, Success / Failed / Other, 25 rows a page */
const HIST_PAGE = 25;
const HIST_KINDS = { success: ["Logon", "Reconnect"], failed: ["Failed"], other: ["Logoff", "Disconnect"] };
const isoDay = (t) => { const d = new Date(ms(t)); return d.getFullYear() + "-" + pad2(d.getMonth() + 1) + "-" + pad2(d.getDate()); };
function buildHistory() {
  const E = Dash.el;
  if (!Dash.hFrom) { Dash.hFrom = isoDay(Date.now()); Dash.hTo = Dash.hFrom; Dash.hPage = 0; }
  E.histRows = h("div"); E.histCount = pill("0", "gry"); E.histPager = h("div", { class: "pager" });
  const seg = segEl([["", "All"], ["success", "Success"], ["failed", "Failed"], ["other", "Other"]], Dash.kind, (v) => { Dash.kind = v; Dash.hPage = 0; drawHistory(); }, "Show");
  const q = h("input", { class: "search plain", placeholder: "Search user or PC", "aria-label": "Search sign-ins", value: Dash.q, style: { width: "160px" },
    oninput: debounce((e) => { Dash.q = e.target.value; Dash.hPage = 0; drawHistory(); }, 150) });
  const from = h("input", { class: "in", type: "date", value: Dash.hFrom, "aria-label": "From", style: { width: "140px" },
    onchange: (e) => { Dash.hFrom = e.target.value || isoDay(Date.now()); if (Dash.hTo < Dash.hFrom) { Dash.hTo = Dash.hFrom; to.value = Dash.hTo; } Dash.hPage = 0; drawHistory(); } });
  const to = h("input", { class: "in", type: "date", value: Dash.hTo, "aria-label": "To", style: { width: "140px" },
    onchange: (e) => { Dash.hTo = e.target.value || Dash.hFrom; if (Dash.hTo < Dash.hFrom) { Dash.hFrom = Dash.hTo; from.value = Dash.hFrom; } Dash.hPage = 0; drawHistory(); } });
  const quick = (label, days) => h("button", { type: "button", class: "wbtn sm", onclick: () => { Dash.hTo = isoDay(Date.now()); Dash.hFrom = isoDay(Date.now() - (days - 1) * 86400000); from.value = Dash.hFrom; to.value = Dash.hTo; Dash.hPage = 0; drawHistory(); } }, label);
  mount(E.hist, h("div", { class: "ph2" }, h("h2", null, "Sign-in history"), E.histCount, seg, h("div", { class: "grow" }), q,
    h("button", { type: "button", class: "wbtn", onclick: () => downloadCsv("/api/logins.csv", { days: 30 }, "sign-ins.csv") }, "Export CSV")),
    h("div", { class: "hrange" }, h("span", { class: "muted" }, "From"), from, h("span", { class: "muted" }, "to"), to, quick("Today", 1), quick("7 days", 7), quick("30 days", 30)),
    h("div", { class: "gh g-his" }, h("span", null, "Time"), h("span", null, "Event"), h("span", null, "User"), h("span", null, "PC"), h("span", null, "Detail")), E.histRows, E.histPager);
  drawHistory();
}
const LOCAL_ADDR = /^(::1|127\.0\.0\.1|LOCAL|-)?$/i;
function drawHistory() {
  const E = Dash.el; if (!E.histRows) return;
  if (!Dash.logins) { mount(E.histRows, skel(3)); mount(E.histPager); return; }
  const q = Dash.q.trim().toLowerCase(), kinds = HIST_KINDS[Dash.kind] || null;
  const all = Dash.logins.filter((e) => { const d = isoDay(e.time); return d >= Dash.hFrom && d <= Dash.hTo; })
    .filter((e) => (!kinds || kinds.includes(e.kind)) && (!q || ((e.user || "") + " " + (e.client || "") + " " + (e.address || "")).toLowerCase().includes(q)));
  mount(E.histCount, num(all.length));
  const cls = { Logon: "grn", Reconnect: "grn", Logoff: "gry", Disconnect: "gry", Failed: "red" };
  const pages = Math.max(1, Math.ceil(all.length / HIST_PAGE));
  if (Dash.hPage >= pages) Dash.hPage = pages - 1;
  const rows = all.slice(Dash.hPage * HIST_PAGE, (Dash.hPage + 1) * HIST_PAGE).map((e) => h("div", { class: "r g-his" },
    h("span", { "data-l": "Time" }, isToday(e.time) ? fmtTime(e.time) : fmtDT(e.time)),
    h("span", { "data-l": "Event" }, pill(e.kind, cls[e.kind] || "gry")),
    h("span", { "data-l": "User" }, e.user || "—"),
    h("span", { "data-l": "PC" }, e.client || "—"),
    h("span", { class: "mono", "data-l": "Detail", title: [e.detail, e.address].filter(Boolean).join(" · ") }, [e.detail, LOCAL_ADDR.test(e.address || "") ? "" : e.address].filter(Boolean).join(" · "))));
  mount(E.histRows, rows.length ? rows : emptyRow(Dash.logins.length ? "No matching sign-in events for these dates." : "No sign-in events yet."));
  mount(E.histPager, pager(Dash.hPage, pages, all.length, (n) => { Dash.hPage = n; drawHistory(); }));
}
/** 2.9: Previous · "1–25 of 140" · Next, instead of a long scrolling list. Nothing when everything fits on one page. */
function pager(page, pages, total, go2, size = HIST_PAGE) {
  if (pages <= 1) return null;
  return h("div", { class: "pgr" },
    h("button", { type: "button", class: "wbtn sm", disabled: page <= 0, onclick: () => go2(page - 1) }, "Previous"),
    h("span", { class: "muted" }, (page * size + 1) + "–" + Math.min(total, (page + 1) * size) + " of " + num(total)),
    h("button", { type: "button", class: "wbtn sm", disabled: page >= pages - 1, onclick: () => go2(page + 1) }, "Next"));
}
async function loadLogins(fresh) {
  const ok = ticket("logins"), gen = S.gen;
  try {
    const d = await M.get("/api/logins", Object.assign({ days: 30 }, fresh ? { r: rnd() } : {}));
    if (!ok() || gen !== S.gen) return;
    Dash.logins = Array.isArray(d) ? d : []; Dash.loginsAt = Date.now(); drawHistory();
  } catch (e) { if (!ok() || gen !== S.gen) return; if (Dash.el.histRows) mount(Dash.el.histRows, failCard(e, () => loadLogins(true))); }
}
/** New sign-ins show up without polling the history itself: the live numbers say when the day's counts changed. */
function watchToday() {
  const t = (S.live && S.live.today) || {};
  const sig = [t.Logon || 0, t.Reconnect || 0, t.Logoff || 0, t.Disconnect || 0, t.Failed || 0].join(",");
  if (!Dash.sig) { Dash.sig = sig; return; }
  if (sig === Dash.sig) return;
  // changed: reload the history, but not more than once in 20 seconds; if it is too soon, the next live reading looks again
  if (Date.now() - Dash.loginsAt > 20000) { Dash.sig = sig; loadLogins(true); }
}

/* ───────── load chart ───────── */
function buildLoad() {
  const E = Dash.el;
  E.loadBody = h("div", { class: "chart" }, skel(4));
  const seg = segEl([[1, "24 hours"], [7, "7 days"], [30, "30 days"]], Dash.seriesDays, (v) => { Dash.seriesDays = v; Dash.series = null; drawLoad(); loadSeries(false); }, "Range");
  mount(E.load, h("div", { class: "ph2" }, h("h2", null, "Load"), h("div", { class: "legend" }, h("span", null, h("i", { style: { background: "#1B5E9E" } }), "CPU"), h("span", null, h("i", { style: { background: "#C2540A" } }), "Memory")), h("div", { class: "grow" }), seg), E.loadBody);
  drawLoad();
}
async function loadSeries(fresh) {
  const ok = ticket("series"), gen = S.gen, days = Dash.seriesDays;
  try {
    const d = await M.get("/api/server", Object.assign({ days }, fresh ? { r: rnd() } : {}));
    if (!ok() || gen !== S.gen || days !== Dash.seriesDays) return;
    Dash.series = Array.isArray(d) ? d : []; drawLoad();
  } catch (e) { if (!ok() || gen !== S.gen) return; if (Dash.el.loadBody) mount(Dash.el.loadBody, failCard(e, () => loadSeries(true))); }
}
const SVGNS = "http://www.w3.org/2000/svg";
function svgEl(tag, attrs) { const el = document.createElementNS(SVGNS, tag); for (const k in attrs) el.setAttribute(k, attrs[k]); return el; }
function drawLoad() {
  const host = Dash.el.loadBody; if (!host) return;
  const pts = Dash.series, days = Dash.seriesDays;
  if (!pts) { mount(host, skel(4)); return; }
  if (!pts.length) { mount(host, emptyRow("No data yet for this range. A reading is added every 30 seconds.")); return; }
  const series = [{ key: "cpu", name: "CPU", color: "#1B5E9E" }, { key: "mem", name: "Memory", color: "#C2540A" }];
  const W = 760, H = 260, L = 38, R = 86, T = 10, B = 26;
  const t0 = ms(pts[0].t), t1 = Math.max(t0 + 1, ms(pts[pts.length - 1].t));
  const x = (t) => L + (ms(t) - t0) / (t1 - t0) * (W - L - R);
  const y = (v) => T + (1 - Math.min(100, Math.max(0, v)) / 100) * (H - T - B);
  const gap = (days <= 1 ? 15 : 120) * 60000;
  const svg = svgEl("svg", { viewBox: "0 0 " + W + " " + H, role: "img", "aria-label": "CPU and memory use over time" });
  for (const v of [0, 25, 50, 75, 100]) {
    svg.appendChild(svgEl("line", { x1: L, x2: W - R, y1: y(v), y2: y(v), stroke: "#E2E2DF", "stroke-width": 1 }));
    const tx = svgEl("text", { x: L - 6, y: y(v) + 4, fill: "#5B5B57", "font-size": 11, "text-anchor": "end" }); tx.textContent = v + "%"; svg.appendChild(tx);
  }
  for (let i = 0; i <= 6; i++) {
    const t = t0 + (t1 - t0) * i / 6, d = new Date(t);
    const tx = svgEl("text", { x: x(t), y: H - 6, fill: "#5B5B57", "font-size": 11, "text-anchor": "middle" });
    tx.textContent = days <= 1 ? d.toLocaleTimeString(LOC, { hour: "2-digit", minute: "2-digit", hour12: true }) : d.toLocaleDateString(LOC, { day: "numeric", month: "short" });
    svg.appendChild(tx);
  }
  for (const s of series) {
    let d = "", prev = null;
    for (const p of pts) { const t = ms(p.t); d += (prev === null || t - prev > gap ? "M" : "L") + x(p.t).toFixed(1) + "," + y(p[s.key]).toFixed(1); prev = t; }
    svg.appendChild(svgEl("path", { d, fill: "none", stroke: s.color, "stroke-width": 2, "stroke-linejoin": "round", "stroke-linecap": "round" }));
    const last = pts[pts.length - 1];
    const lb = svgEl("text", { x: W - R + 8, y: y(last[s.key]) + 4, fill: "#5B5B57", "font-size": 11 }); lb.textContent = s.name + " " + Math.round(last[s.key]) + "%"; svg.appendChild(lb);
  }
  const xh = svgEl("line", { x1: 0, x2: 0, y1: T, y2: H - B, stroke: "#7D838B", "stroke-width": 1, visibility: "hidden" });
  const dots = series.map((s) => svgEl("circle", { r: 4, fill: s.color, stroke: "#fff", "stroke-width": 2, visibility: "hidden" }));
  svg.appendChild(xh); dots.forEach((d) => svg.appendChild(d));
  const hit = svgEl("rect", { x: L, y: T, width: W - L - R, height: H - T - B, fill: "transparent" }); svg.appendChild(hit);
  const tip = h("div", { class: "tip" });
  mount(host, svg, tip);
  const move = (ev) => {
    const r = svg.getBoundingClientRect(), cx0 = (ev.touches && ev.touches[0] ? ev.touches[0].clientX : ev.clientX), px = (cx0 - r.left) / r.width * W;
    let best = pts[0], bd = Infinity;
    for (const p of pts) { const dd = Math.abs(x(p.t) - px); if (dd < bd) { bd = dd; best = p; } }
    const bx = x(best.t);
    xh.setAttribute("x1", bx); xh.setAttribute("x2", bx); xh.setAttribute("visibility", "visible");
    series.forEach((s, i) => { dots[i].setAttribute("cx", bx); dots[i].setAttribute("cy", y(best[s.key])); dots[i].setAttribute("visibility", "visible"); });
    mount(tip, h("b", null, days <= 1 ? fmtDT(best.t) : new Date(ms(best.t)).toLocaleString(LOC, { day: "numeric", month: "short", hour: "2-digit", hour12: true })),
      series.map((s) => h("div", { class: "tr" }, h("i", { style: { background: s.color } }), s.name + " " + pct1(best[s.key]))),
      h("div", { class: "tr" }, "Peak CPU " + pct1(best.cpuMax)), h("div", { class: "tr" }, "Users " + best.users + " (" + best.active + " active)"));
    tip.style.display = "block";
    tip.style.left = Math.min(r.width - tip.offsetWidth, Math.max(0, bx / W * r.width + 12)) + "px"; tip.style.top = "8px";
  };
  const leave = () => { tip.style.display = "none"; xh.setAttribute("visibility", "hidden"); dots.forEach((d) => d.setAttribute("visibility", "hidden")); };
  svg.addEventListener("mousemove", move); svg.addEventListener("mouseleave", leave);
  svg.addEventListener("touchstart", move, { passive: true }); svg.addEventListener("touchmove", move, { passive: true });
}

/* ───────── time per person ───────── */
function buildReport() {
  const E = Dash.el;
  E.repBody = h("div", { class: "tw" }, skel(3)); E.repCount = pill("0", "gry");
  const seg = segEl([[1, "Today"], [7, "7 days"], [30, "30 days"]], Dash.userDays, (v) => { Dash.userDays = v; Dash.users = null; drawReport(); loadUsers(false); }, "Range");
  mount(E.rep, h("div", { class: "ph2" }, h("h2", null, "Time per person"), E.repCount, seg, h("div", { class: "grow" }),
    h("button", { type: "button", class: "wbtn", onclick: () => downloadCsv("/api/users.csv", { days: Dash.userDays }, "time-per-person.csv") }, "Export CSV")), E.repBody);
  drawReport();
}
async function loadUsers(fresh) {
  const ok = ticket("users"), gen = S.gen, days = Dash.userDays;
  try {
    const d = await M.get("/api/users", Object.assign({ days }, fresh ? { r: rnd() } : {}));
    if (!ok() || gen !== S.gen || days !== Dash.userDays) return;
    Dash.users = Array.isArray(d) ? d : []; drawReport();
  } catch (e) { if (!ok() || gen !== S.gen) return; if (Dash.el.repBody) mount(Dash.el.repBody, failCard(e, () => loadUsers(true))); }
}
function drawReport() {
  const E = Dash.el; if (!E.repBody) return;
  if (!Dash.users) { mount(E.repBody, skel(3)); return; }
  mount(E.repCount, String(Dash.users.length));
  const k = Dash.sortKey, dir = Dash.sortDir;
  const rows = Dash.users.slice().sort((a, b) => (a[k] > b[k] ? 1 : a[k] < b[k] ? -1 : 0) * dir);
  const th = (key, label, numeric) => h("th", { class: cx("sort", numeric && "num"), "aria-sort": key === k ? (dir > 0 ? "ascending" : "descending") : "none", tabindex: "0",
    onclick: () => { Dash.sortDir = Dash.sortKey === key ? -Dash.sortDir : (key === "user" ? 1 : -1); Dash.sortKey = key; drawReport(); },
    onkeydown: (e) => { if (e.key === "Enter" || e.key === " ") { e.preventDefault(); e.target.click(); } } }, label + (key === k ? (dir > 0 ? " ▲" : " ▼") : ""));
  mount(E.repBody, rows.length ? h("table", { class: "tbl" },
    h("thead", null, h("tr", null, th("user", "User"), th("connectedHours", "Connected h", true), th("activeHours", "Active h", true), th("avgCpu", "Avg CPU", true), th("peakCpu", "Peak CPU", true),
      th("avgMemMb", "Avg RAM", true), th("peakMemMb", "Peak RAM", true), th("lastSeen", "Last seen"), h("th", null, "PCs"))),
    h("tbody", null, rows.map((u) => h("tr", { class: "click", tabindex: "0", onclick: () => openUserDrawer(u.user), onkeydown: (e) => { if (e.key === "Enter") openUserDrawer(u.user); } },
      h("td", null, h("b", null, u.user)), h("td", { class: "num" }, (u.connectedHours || 0).toFixed(1)), h("td", { class: "num" }, (u.activeHours || 0).toFixed(1)),
      h("td", { class: "num" }, pct1(u.avgCpu)), h("td", { class: "num" }, pct1(u.peakCpu)), h("td", { class: "num" }, fmtMem(u.avgMemMb)), h("td", { class: "num" }, fmtMem(u.peakMemMb)),
      h("td", null, fmtDT(u.lastSeen)), h("td", null, (u.clients || []).join(", ") || "—"))))) : emptyRow("No activity was recorded for this range."));
}

/* ───────── one person: the side panel ───────── */
function closeUserDrawer() { const d = $(".drawer.userdrawer", Dash.host || document); if (d) d.remove(); Dash.drawerName = ""; if (Dash.back) { const b = Dash.back; Dash.back = null; b(); } }
async function openUserDrawer(name) {
  closeUserDrawer(); closePop();
  Dash.drawerName = name;
  const prevFocus = document.activeElement;
  const body = h("div", { class: "db" }, skel(4)), sub = h("div", { class: "muted", style: { padding: "0 16px 8px" } }, "Loading…");
  const dr = h("div", { class: "drawer wide userdrawer", role: "dialog", "aria-label": "Details of " + name },
    h("div", { class: "dh" }, h("h3", null, name), h("button", { type: "button", class: "xbtn", "aria-label": "Close details", onclick: closeUserDrawer }, icon("close"))), sub, body);
  dr.addEventListener("keydown", (e) => { if (e.key === "Escape") { e.stopPropagation(); closeUserDrawer(); } });
  (Dash.host || document.body).appendChild(dr);
  Dash.back = drawerFocus(dr);
  void prevFocus;
  const ok = ticket("udrawer"), gen = S.gen;
  try {
    const d = await M.get("/api/user", { name, days: 30 });
    if (!ok() || gen !== S.gen || !document.contains(dr)) return;
    const now = ((S.live && S.live.snapshot && S.live.snapshot.users) || []).filter((u) => (u.user || "").toLowerCase() === name.toLowerCase());
    const days = d.perDay || [], sum = (k) => days.reduce((a, x) => a + (x[k] || 0), 0);
    mount(sub, now.length ? "Signed in now from " + now.map((u) => u.client || "an unknown PC").join(", ") : "Not signed in");
    const apps = now.flatMap((u) => u.top || []);
    mount(body,
      h("h4", null, "Last 30 days"),
      h("div", { class: "cards4", style: { gridTemplateColumns: "repeat(3,minmax(0,1fr))", marginBottom: "0" } },
        [["Connected", sum("connectedHours").toFixed(1) + " h"], ["Active", sum("activeHours").toFixed(1) + " h"], ["Days used", String(days.length)]].map(([k, v]) => h("div", { class: "card kpi" }, h("div", { class: "k" }, k), h("div", { class: "v", style: { fontSize: "20px" } }, v)))),
      h("h4", null, "CPU by hour today"), hourlyChart(d.hourlyCpuToday || []),
      apps.length ? [h("h4", null, "Busiest programs now"), h("table", { class: "tbl" }, h("thead", null, h("tr", null, h("th", null, "Program"), h("th", { class: "num" }, "CPU"), h("th", { class: "num" }, "Memory"))),
        h("tbody", null, apps.map((p) => h("tr", null, h("td", null, p.name), h("td", { class: "num" }, pct1(p.cpu)), h("td", { class: "num" }, fmtMem(p.memMb))))))] : null,
      h("h4", null, "Per day"),
      days.length ? h("table", { class: "tbl" }, h("thead", null, h("tr", null, h("th", null, "Date"), h("th", { class: "num" }, "Conn. h"), h("th", { class: "num" }, "Active h"), h("th", { class: "num" }, "Avg CPU"), h("th", { class: "num" }, "Peak RAM"), h("th", null, "First – last"))),
        h("tbody", null, days.slice().reverse().map((x) => h("tr", null, h("td", null, new Date(ms(x.date)).toLocaleDateString(LOC, { weekday: "short", day: "numeric", month: "short" })),
          h("td", { class: "num" }, (x.connectedHours || 0).toFixed(1)), h("td", { class: "num" }, (x.activeHours || 0).toFixed(1)), h("td", { class: "num" }, pct1(x.avgCpu)), h("td", { class: "num" }, fmtMem(x.peakMemMb)),
          h("td", null, fmtTime(x.first) + " – " + fmtTime(x.last)))))) : emptyRow("No activity."),
      h("h4", null, "Recent sign-ins"),
      (d.events || []).length ? h("table", { class: "tbl" }, h("tbody", null, d.events.map((e) => h("tr", null, h("td", null, fmtDT(e.time)), h("td", null, e.kind), h("td", null, e.client || "—"))))) : emptyRow("None in the last 30 days."));
  } catch (e) { if (ok() && document.contains(dr)) mount(sub, errText(e)); }
}
function hourlyChart(vals) {
  const W = 560, H = 140, L = 32, B = 20, T = 8, max = Math.max(5, ...vals) * 1.15, bw = (W - L) / 24;
  const svg = svgEl("svg", { viewBox: "0 0 " + W + " " + H, role: "img", "aria-label": "CPU by hour today", style: "width:100%;height:auto" });
  for (const f of [0, 0.5, 1]) {
    const yy = T + (1 - f) * (H - T - B);
    svg.appendChild(svgEl("line", { x1: L, x2: W, y1: yy, y2: yy, stroke: "#E2E2DF" }));
    const t = svgEl("text", { x: L - 5, y: yy + 4, fill: "#5B5B57", "font-size": 10, "text-anchor": "end" }); t.textContent = Math.round(max * f) + "%"; svg.appendChild(t);
  }
  vals.forEach((v, i) => {
    const hh = v / max * (H - T - B), xx = L + i * bw + 1;
    if (v > 0) { const r = svgEl("rect", { x: xx, y: H - B - hh, width: bw - 2, height: hh, fill: "#1B5E9E", rx: 2 }); const tt = svgEl("title", {}); tt.textContent = i + ":00 – " + pct1(v) + " CPU"; r.appendChild(tt); svg.appendChild(r); }
    if (i % 3 === 0) { const t = svgEl("text", { x: xx + bw / 2 - 1, y: H - 5, fill: "#5B5B57", "font-size": 10, "text-anchor": "middle" }); t.textContent = String(i); svg.appendChild(t); }
  });
  return h("div", { class: "chart", style: { padding: "0" } }, svg);
}
