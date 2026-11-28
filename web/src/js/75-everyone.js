/* ───────────────────────── Default access settings: the settings that apply to everyone on the server ─────────────────────────
   4.3: moved off the Users page onto its own "Default access settings" tab, and each section (program limits, people at one time,
   browser memory, copy/paste & devices) now has its OWN Save button, so one locked or domain-controlled section no longer blocks the rest. */
const EDGE_LABEL = (t) => (t < 60 ? t + " seconds" : t < 3600 ? t / 60 + " minutes" : t / 3600 + (t === 3600 ? " hour" : " hours"));
const CHROME_LEVELS = [[0, "Moderate: tabs sleep after a long time"], [1, "Balanced"], [2, "Maximum: tabs sleep soon"]];
const LIMIT_ACTIONS = [["close", "Close the new copy"], ["warn", "Warn only"]];
const EXE_RE = /^[\w][\w .\-]{0,60}\.exe$/i;
const SRV_SECTIONS = ["limits", "seats", "browsers", "redirection"];

/** The settings for everyone as they are stored (not as being edited). */
function usrSrvSaved() { try { return Usr.srvBase ? JSON.parse(Usr.srvBase) : null; } catch { return null; } }
/** Is one section (its own Save button) changed from what is stored? */
function usrSecDirty(key) { const sv = usrSrvSaved(); return !!(Usr.srv && sv) && JSON.stringify(Usr.srv[key]) !== JSON.stringify(sv[key]); }

/** partial = true: only the parts that nobody types into (what is running, rule actions). */
function usrDrawEveryone(partial) {
  const E = Usr.el; if (!E.everyone) return;
  if (partial && E.evRun && document.contains(E.evRun)) { usrDrawRunning(); usrDrawLog(); return; }
  if (!Usr.rules) {
    mount(E.everyone, h("div", { class: "ph2" }, h("h2", null, "For everyone on this server")),
      Usr.rulesErr ? h("div", { style: { padding: "12px 16px" } }, failCard(Usr.rulesErr, () => { mount(E.everyone, h("div", { class: "ph2" }, h("h2", null, "For everyone on this server")), skel(3)); usrLoadRules(false); })) : skel(3));
    return;
  }
  if (!Usr.srv) usrStartSettings(true);
  const s = Usr.srv, rules = Usr.rules;
  E.evRun = h("div"); E.evLog = h("div");
  for (const k of SRV_SECTIONS) E["bar_" + k] = null;

  /* program limits (4.5: the list of every program on the server, with copies per person) */
  const limHost = h("div");
  const PER = [[0, "No limit"], [1, "1 copy"], [2, "2 copies"], [3, "3 copies"], [4, "4 copies"], [5, "5 copies"], [8, "8 copies"], [10, "10 copies"], [20, "20 copies"]];
  const exeOf = (path) => { const m = String(path || "").replace(/^"+|"+$/g, "").split(/[\\/]/).pop().toLowerCase(); return EXE_RE.test(m) ? m : ""; };
  const loadCat = () => {
    if (Usr.prgCat || Usr.prgCatBusy) return; Usr.prgCatBusy = true;
    M.get("/api/apps").then((d) => { const seen = new Map(); for (const a of d.apps || []) { const x = exeOf(a.path); if (x && !seen.has(x)) seen.set(x, a.name || x); } Usr.prgCat = [...seen].map(([exe, name]) => ({ exe, name })); })
      .catch((e) => { Usr.prgCat = []; Usr.prgCatErr = e; }).then(() => { Usr.prgCatBusy = false; if (usrAlive()) drawLimits(false); });
  };
  const loadPcs = () => {
    if (Usr.prgPcs || Usr.prgPcsBusy) return; Usr.prgPcsBusy = true;
    Promise.resolve().then(() => W.get(W.sv("/device/inventory"))).then((d) => {
      const m = new Map(); let n = 0;
      for (const r of d.pcs || []) { const ps = ((r.inventory || {}).programs) || []; if (ps.length) n++; for (const p of ps) { const k = String(p.name || "").trim(); if (k) m.set(k, (m.get(k) || 0) + 1); } }
      Usr.prgPcs = { rows: [...m].map(([name, count]) => ({ name, count })).sort((a, b) => a.name.localeCompare(b.name)), pcs: n };
    }).catch(() => { Usr.prgPcs = { rows: [], pcs: 0, none: true }; }).then(() => { Usr.prgPcsBusy = false; if (usrAlive()) drawLimits(false); });
  };
  const setPer = (exe, name, v) => {
    const i = s.limits.findIndex((l) => l.exe === exe), l = s.limits[i];
    if (v === 0 && (!l || !l.perServer)) { if (i >= 0) s.limits.splice(i, 1); }
    else if (l) l.perUser = v;
    else { if (s.limits.length >= 200) { say("Up to 200 programs can have limits.", "err"); return; } s.limits.push({ enabled: true, exe, label: name, perUser: v, perServer: 0, action: "close" }); }
    usrSrvTouch(); drawLimits(false);
  };
  const drawLimits = (focusLast) => {
    const tab = Usr.prgTab || "srv", q = (Usr.prgQ || "").trim().toLowerCase();
    if (tab === "srv") loadCat(); else loadPcs();
    const tabs = h("div", { class: "seg", role: "group", "aria-label": "Where the programs are" },
      [["srv", "On this server" + (Usr.prgCat ? " (" + Usr.prgCat.length + ")" : "")], ["pcs", "On users' PCs" + (Usr.prgPcs ? " (" + Usr.prgPcs.rows.length + ")" : "")]].map(([v, t]) =>
        h("button", { type: "button", class: "segb" + (v === tab ? " on" : ""), "aria-pressed": v === tab, "data-fk": "pg-tab-" + v, onclick: () => { Usr.prgTab = v; drawLimits(false); } }, t)));
    const search = h("input", { class: "in", type: "search", style: { width: "240px" }, placeholder: "Search programs", "aria-label": "Search programs", value: Usr.prgQ || "", "data-fk": "pg-q",
      oninput: debounce((e) => { Usr.prgQ = e.target.value; drawLimits(false); }, 150) });
    const only = h("label", { class: "chk", style: { display: "flex", alignItems: "center", gap: "6px" } }, h("input", { type: "checkbox", checked: !!Usr.prgOnly, "data-fk": "pg-only", onchange: (e) => { Usr.prgOnly = e.target.checked; drawLimits(false); } }), "Limited only (" + s.limits.filter((l) => l.perUser || l.perServer).length + ")");
    const tools = h("div", { style: { display: "flex", gap: "12px", alignItems: "center", flexWrap: "wrap", padding: "0 16px 10px" } }, tabs, search, only,
      h("span", { class: "muted", style: { marginLeft: "auto", fontSize: "12px" } }, "Limit = how many copies one person can have open. No limit = unlimited."));
    let body;
    if (tab === "pcs") {
      const d = Usr.prgPcs;
      const rows = d ? d.rows.filter((r) => !q || r.name.toLowerCase().includes(q)) : [];
      body = !d ? skel(4) : h("div", null,
        d.none || !d.rows.length ? h("div", { class: "empty" }, "No PC has reported its programs yet. Ask a PC for its inventory in PCs & devices.") : [
          h("div", { class: "gh g-pgp" }, h("span", null, "Program"), h("span", null, "On PCs")),
          rows.slice(0, 300).map((r) => h("div", { class: "r g-pgp" }, h("span", { class: "f" }, h("b", null, r.name)), h("span", { class: "f muted" }, plural(r.count, "PC", "PCs"))))],
        h("p", { class: "note", style: { margin: "8px 16px 0" } }, "This list is for looking. Limits are enforced on the server; PCs only report what is installed."));
    } else {
      const cat = Usr.prgCat;
      if (!cat) body = skel(4);
      else {
        const byExe = new Map(cat.map((c) => [c.exe, c.name]));
        const all = cat.map((c) => ({ exe: c.exe, name: c.name, hand: false }));
        for (const l of s.limits) if (!byExe.has(l.exe)) all.push({ exe: l.exe, name: l.label || l.exe, hand: true });
        all.sort((a, b) => a.name.localeCompare(b.name));
        const rows = all.filter((r) => (!q || r.name.toLowerCase().includes(q) || r.exe.includes(q)) && (!Usr.prgOnly || s.limits.some((l) => l.exe === r.exe && (l.perUser || l.perServer))));
        body = h("div", null,
          Usr.prgCatErr ? h("div", { class: "hint2", style: { margin: "0 16px 8px" } }, "The program list could not be read from this server. Programs with a limit are still shown; add others by typing the program file below.") : null,
          h("div", { class: "gh g-pgs" }, h("span", null, "Program"), h("span", null, "Copies per person"), h("span", null, "When over the limit")),
          rows.length ? rows.slice(0, 400).map((r) => {
            const l = s.limits.find((x) => x.exe === r.exe), per = l ? l.perUser : 0;
            const opts = PER.some((o) => o[0] === per) ? PER : PER.concat([[per, per + " copies"]]).sort((a, b) => a[0] - b[0] || 0);
            return h("div", { class: "r g-pgs" },
              h("span", { class: "f", style: { display: "flex", flexDirection: "column", minWidth: 0 } }, h("b", null, r.name, l && (l.perUser || l.perServer) ? h("span", { style: { marginLeft: "8px" } }, pill("Limited", "amb")) : null), h("span", { class: "mono muted", style: { fontSize: "11.5px" } }, r.exe + (r.hand ? "  ·  added by hand" : ""))),
              h("span", { class: "f", "data-l": "Copies per person" }, selectEl(opts.map((o) => [o[0], o[1]]), per, (v) => setPer(r.exe, r.name, +v), { "aria-label": "Copies per person for " + r.name, "data-fk": "pg-per-" + r.exe })),
              h("span", { class: "f", "data-l": "When over the limit" }, selectEl(LIMIT_ACTIONS, l ? l.action : "close", (v) => { if (l) { l.action = v; usrSrvTouch(); } }, { "aria-label": "When over the limit for " + r.name, disabled: !l, "data-fk": "pg-act-" + r.exe })));
          }) : h("div", { class: "empty" }, "No program matches."),
          h("div", { style: { padding: "10px 16px 0", display: "flex", gap: "8px", alignItems: "center", flexWrap: "wrap" } },
            h("input", { class: "in mono", style: { width: "200px" }, placeholder: "program file, e.g. tally.exe", maxlength: 64, "aria-label": "Program file to add", "data-fk": "pg-add-exe" }),
            h("button", { type: "button", class: "wbtn", "data-fk": "pg-add", onclick: (e) => {
              const inp = e.target.parentNode.querySelector("input"), x = String(inp.value || "").trim().toLowerCase();
              if (!EXE_RE.test(x)) { say("“" + x + "” is not a program file name like tally.exe.", "err"); return; }
              if (!s.limits.some((l) => l.exe === x)) { if (s.limits.length >= 200) { say("Up to 200 programs can have limits.", "err"); return; } s.limits.push({ enabled: true, exe: x, label: x.replace(/\.exe$/i, ""), perUser: 1, perServer: 0, action: "close" }); usrSrvTouch(); }
              drawLimits(false);
            } }, "Add a program by file name")),
          h("p", { class: "note", style: { margin: "8px 16px 0" } }, "“Close the new copy” only closes a copy in its first " + (rules.graceSeconds || 60) + " seconds, before any work is done in it. A copy that is already running is never closed; its user gets a warning instead. Give one person a different limit, or block a program for them, in their own settings in Users & access."));
      }
    }
    keepFocus(limHost, () => mount(limHost, tools, body));
  };
  drawLimits(false);

  /* browser memory */
  const b = s.browsers;
  const edgeTimes = (rules.edgeTimeouts && rules.edgeTimeouts.length ? rules.edgeTimeouts : [30, 300, 900, 1800, 3600, 7200, 10800, 21600, 43200]).map((t) => [t, EDGE_LABEL(t)]);
  if (!edgeTimes.some((x) => x[0] === b.edgeTimeoutSeconds)) edgeTimes.push([b.edgeTimeoutSeconds, EDGE_LABEL(b.edgeTimeoutSeconds)]);
  const browsers = h("div", null,
    chkRow(b.chromeMemorySaver, "Chrome Memory Saver", (v) => { b.chromeMemorySaver = v; usrSrvTouch(); }, { sub: "Tabs you are not using give their memory back; they reload when you click them." }),
    h("div", { style: { padding: "0 0 6px 26px", maxWidth: "380px" } }, selectEl(CHROME_LEVELS, b.chromeSavings, (v) => { b.chromeSavings = +v; usrSrvTouch(); }, { "aria-label": "Chrome Memory Saver level" })),
    chkRow(b.edgeSleepingTabs, "Edge sleeping tabs", (v) => { b.edgeSleepingTabs = v; usrSrvTouch(); }, { sub: "Background tabs go to sleep after:" }),
    h("div", { style: { padding: "0 0 6px 26px", maxWidth: "380px" } }, selectEl(edgeTimes, b.edgeTimeoutSeconds, (v) => { b.edgeTimeoutSeconds = +v; usrSrvTouch(); }, { "aria-label": "Edge sleeping tabs after" })),
    chkRow(b.noBackgroundApps, "Close browsers fully", (v) => { b.noBackgroundApps = v; usrSrvTouch(); }, { sub: "Chrome and Edge stop running when their last window is closed, and Edge does not preload at sign-in." }),
    h("p", { class: "note", style: { margin: "6px 0 0" } }, "These apply to everyone on this server. Users see them after restarting the browser."));

  /* copy, paste, drives, printers */
  const rd = s.redirection, clipOver = usrOverridden("clipboard");
  const clipSel = (label, key, fk) => h("div", { class: "dtl" }, h("span", null, label), selectEl(CLIP_LEVELS, rd[key], (v) => { rd[key] = +v; usrSrvTouch(); }, { "aria-label": label, "data-fk": fk, disabled: clipOver }));
  const swRow = (label, key, what) => h("div", { class: "dtt" }, h("span", null, label),
    usrOverridden(what) ? pill("Controlled by domain policy", "blu") : swb(rd[key], label, (v) => { rd[key] = v; usrSrvTouch(); }));
  const copy = h("div", null,
    Usr.data && Usr.data.clipboardDirections === false ? h("div", { class: "hint2 warn", style: { margin: "0 0 10px" } }, "This server (" + ((Usr.data && Usr.data.os) || "this Windows version") + ") can only turn copy and paste fully on or off. Separate copy and paste settings need Windows Server 2022 with the July 2024 update or newer. Until then, any “Off” acts as off in both directions.") : null,
    clipOver ? h("div", { style: { marginBottom: "8px" } }, pill("Controlled by domain policy", "blu")) : null,
    h("div", { class: "dt" },
      clipSel("Copy from the server to users' PCs", "copyOut", "rd-out"), clipSel("Paste from users' PCs into the server", "pasteIn", "rd-in"),
      swRow("Users' PC drives (copying files from their PC)", "drives", "drives"), swRow("Users' printers", "printers", "printers")));

  /* people at one time */
  const se = s.seats, seatsOff = !isSuper() || old19();
  const seatsBox = h("div", null,
    h("div", { class: "dt" },
      h("div", { class: "dtl" }, h("label", { for: "seat-max" }, "People at one time (0 = no limit)"),
        h("input", { class: "in", id: "seat-max", type: "number", min: 0, max: 1000, step: 1, value: se.max, disabled: seatsOff, "data-fk": "seat-max",
          oninput: (e) => { const n = parseInt(e.target.value, 10); se.max = Number.isFinite(n) ? Math.max(0, Math.min(1000, n)) : 0; usrSrvTouch(); } })),
      h("div", { class: "dtl" }, h("span", null, " "), chkRow(se.exemptAdmins, "Administrators do not count", (v) => { se.exemptAdmins = v; usrSrvTouch(); }, { tight: true, disabled: seatsOff, fk: "seat-ex" }))),
    h("p", { class: "note", style: { margin: "8px 0 0" } }, !isSuper() ? "Only the main administrator can change this." : old19() ? UPDATE19_TEXT
      : "When this many people are signed in, the person who signed in last is asked to try again later and is signed out after 20 seconds."));

  /* 4.3: each editable section gets its own save bar */
  const secBlock = (title, sub, node, key) => {
    const bar = key ? (E["bar_" + key] = h("div", { class: "savebar flat" })) : null;
    return h("div", { class: "blk" }, h("div", { class: "sh" }, title, sub ? h("span", { class: "muted", style: { textTransform: "none", letterSpacing: "0", fontWeight: "400", marginLeft: "8px" } }, sub) : null), node, bar);
  };
  const roBlock = (title, sub, node) => h("div", { class: "blk" }, h("div", { class: "sh" }, title, sub ? h("span", { class: "muted", style: { textTransform: "none", letterSpacing: "0", fontWeight: "400", marginLeft: "8px" } }, sub) : null), node);

  mount(E.everyone,
    h("div", { class: "ph2", id: "everyone-h" }, h("h2", null, "For everyone on this server"), h("span", { class: "muted" }, "Each section is saved on its own, within a few seconds of saving.")),
    secBlock("Program limits", "How many copies of a program may run", limHost, "limits"),
    roBlock("Running now", "Limited programs that are open", E.evRun),
    secBlock("People at one time", "How many people may be signed in together", seatsBox, seatsOff ? null : "seats"),
    secBlock("Browser memory", "Give idle browser tabs their memory back", browsers, "browsers"),
    secBlock("Copy, paste and devices", "For everyone; people can have their own copy and paste levels in Users & access", copy, "redirection"),
    roBlock("Rule actions", "The latest programs closed, warned about or changed", E.evLog));
  usrDrawRunning(); usrDrawLog();
  for (const k of SRV_SECTIONS) usrDrawSecBar(k);
}

/** Re-render every section's save bar after any edit. */
function usrSrvTouch() { for (const k of SRV_SECTIONS) usrDrawSecBar(k); }

const SEC_SAVE_LABEL = { limits: "Save limits", seats: "Save limit", browsers: "Save browser settings", redirection: "Save copy & paste" };
function usrDrawSecBar(key) {
  const bar = Usr.el["bar_" + key]; if (!bar) return;
  const dirty = usrSecDirty(key), busy = !!Usr.srvSaving, mine = Usr.srvSaving === key;
  const text = dirty ? "Unsaved changes in this section." : "Saved.";
  keepFocus(bar, () => mount(bar, h("span", { class: "sbt", role: "status" }, dirty ? text : ""),
    h("div", { class: "sbb" },
      h("button", { type: "button", class: "wbtn sm", "data-fk": "sv-discard-" + key, disabled: !dirty || busy, onclick: () => usrSecDiscard(key) }, "Discard"),
      h("button", { type: "button", class: "wbtn sm pri", "data-fk": "sv-save-" + key, disabled: !dirty || busy, onclick: () => usrSaveSec(key) }, mine ? "Saving…" : (SEC_SAVE_LABEL[key] || "Save")))));
}
function usrSecDiscard(key) { const sv = usrSrvSaved(); if (!sv || !Usr.srv) return; Usr.srv[key] = clone(sv[key]); usrDrawEveryone(false); }

/** After a section saves: move that section's baseline to the new value and reflect it in the stored policy (other unsaved sections are kept). */
function usrSecCommit(key) {
  const base = usrSrvSaved() || {}; base[key] = clone(Usr.srv[key]); Usr.srvBase = JSON.stringify(base);
  const p = Usr.rules && Usr.rules.policy;
  if (p) {
    if (key === "redirection") p.redirection = clone(Usr.srv.redirection);
    else if (key === "browsers") p.browsers = clone(Usr.srv.browsers);
    else if (key === "seats") p.seats = clone(Usr.srv.seats);
    else if (key === "limits") p.apps = clone(Usr.srv.limits);
  }
}

async function usrSaveSec(key) {
  const s = Usr.srv; if (!s || Usr.srvSaving) return;
  if (key === "limits") return usrSaveLimits();
  if (key === "seats" && (!isSuper() || old19())) return;
  const body = key === "seats" ? { seats: { max: s.seats.max, exemptAdmins: !!s.seats.exemptAdmins } }
    : key === "browsers" ? { browsers: s.browsers }
    : { redirection: { copyOut: s.redirection.copyOut, pasteIn: s.redirection.pasteIn, drives: !!s.redirection.drives, printers: !!s.redirection.printers } };
  Usr.srvSaving = key; usrSrvTouch();
  try {
    await M.post("/api/settings", body);
    usrSecCommit(key);
    say(key === "browsers" ? "Saved. Users see it after restarting the browser." : "Saved. Applies on this server within a few seconds.");
    if (key === "seats") loadLive(true);
  } catch (e) { sayErr(e); }
  finally {
    Usr.srvSaving = false;
    if (usrAlive()) { usrDrawEveryone(false); if (Usr.work && key === "redirection") usrDrawCopy(); }
  }
}

async function usrSaveLimits() {
  const s = Usr.srv;
  const seen = new Set();
  for (const l of s.limits) {
    l.exe = String(l.exe || "").trim().toLowerCase(); l.label = String(l.label || "").trim() || l.exe;
    if (!EXE_RE.test(l.exe)) { say("“" + l.exe + "” is not a program file name like tally.exe.", "err"); return; }
    if (seen.has(l.exe)) { say("Each program can be listed only once.", "err"); return; }
    seen.add(l.exe);
  }
  // 2.9: a changed or new program limit — first show who gets it (everyone who follows the default), ticked; unticked people keep what they have
  const keep = await usrLimitImpact(s.limits, ((usrSrvSaved() || {}).limits) || []);
  if (keep === null) return;   // cancelled
  Usr.srvSaving = "limits"; usrSrvTouch();
  try {
    await M.post("/api/settings", { limits: s.limits.map((l) => ({ enabled: !!l.enabled, exe: l.exe, label: l.label, perUser: l.perUser, perServer: l.perServer, action: l.action })) });
    // the people who were unticked keep their old limit as their own setting
    let kept = 0;
    for (const k of keep) {
      const a = usrAccounts().find((x) => x.id === k.id); if (!a) continue;
      const r = normRule(a.rule, a);
      for (const [exe, v] of Object.entries(k.apps)) r.apps[exe] = v;
      const prev = Usr.cur; Usr.cur = a.id;
      try { const res = await M.post("/api/account", { account: a.account, rule: usrWire(r) }); const i = usrAccounts().findIndex((x) => x.id === a.id); if (i >= 0 && res && res.account) Usr.data.accounts[i] = res.account; kept++; }
      finally { Usr.cur = prev; }
    }
    usrSecCommit("limits");
    Usr.rules = await M.get("/api/rules", { r: rnd() });   // refresh "running now" and the rule-actions log
    say("Saved. The rules apply on this server within a few seconds." + (kept ? " " + plural(kept, "person keeps", "people keep") + " their old limit." : ""));
    loadLive(true);                                              // the Dashboard shows the new limit
  } catch (e) { sayErr(e); }
  finally {
    Usr.srvSaving = false;
    if (usrAlive()) { usrDrawEveryone(false); if (Usr.work) { usrDrawCopy(); usrDrawLimits(); } }
  }
}

/** The number of copies a person may run: their own setting, else the program's default. */
function usrEffLimit(exe, user) {
  const p = (Usr.rules && Usr.rules.policy) || {};
  const a = (p.apps || []).find((x) => x.exe === exe); if (!a) return 0;
  const u = (p.users || []).find((x) => String(x.user).toLowerCase() === String(user).toLowerCase());
  return u && u.apps && u.apps[exe] !== undefined && u.apps[exe] !== null ? u.apps[exe] : a.perUser;
}
function usrDrawRunning() {
  const host = Usr.el.evRun; if (!host || !Usr.rules) return;
  const c = Usr.rules.counts || [];
  mount(host, c.length ? h("div", { class: "tw" }, h("table", { class: "tbl" },
    h("thead", null, h("tr", null, h("th", null, "Program"), h("th", null, "User"), h("th", { class: "num" }, "Copies"), h("th", { class: "num" }, "Allowed"))),
    h("tbody", null, c.map((x) => {
      const lim = x.exe ? usrEffLimit(x.exe, x.user) : x.limit;
      const over = lim === -1 ? x.count > 0 : lim > 0 && x.count > lim;
      return h("tr", null, h("td", null, x.app), h("td", null, x.user), h("td", { class: cx("num", over && "over") }, x.count), h("td", { class: "num" }, lim === -1 ? "not allowed" : lim || "no limit"));
    })))) : h("p", { class: "muted", style: { margin: "0" } }, "None of the limited programs is open."));
}
function usrDrawLog() {
  const host = Usr.el.evLog; if (!host || !Usr.rules) return;
  const ev = Usr.rules.events || [];
  const cls = { Closed: "red", Warned: "amb", Changed: "blu", Failed: "red" };
  mount(host, ev.length ? h("div", { class: "tw", style: { maxHeight: "280px", overflowY: "auto" } }, h("table", { class: "tbl" },
    h("thead", null, h("tr", null, h("th", null, "Time"), h("th", null, "User"), h("th", null, "Program"), h("th", null, "Action"), h("th", null, "Detail"))),
    h("tbody", null, ev.map((e) => h("tr", null, h("td", { style: { whiteSpace: "nowrap" } }, fmtDT(e.time)), h("td", null, e.user), h("td", null, e.app), h("td", null, pill(e.action, cls[e.action] || "gry")), h("td", { class: "muted" }, e.detail)))))) :
    h("p", { class: "muted", style: { margin: "0" } }, "No program was blocked or warned yet."));
}

/**
 * 2.9: which people a change of the program limits for everyone reaches: everyone who is not an administrator and has no limit of their own for
 * that program. Asks with every person ticked; resolves with [{ id, apps: { exe: old limit } }] for the unticked ones (they keep the old limit as
 * their own), [] when nobody is affected or all stay ticked, or null when cancelled.
 */
function usrLimitImpact(now, before) {
  const changed = now.filter((l) => l.exe).map((l) => { const b = before.find((x) => x.exe === l.exe);
    const was = b ? (b.enabled === false ? 0 : b.perUser) : 0, will = l.enabled === false ? 0 : l.perUser;
    return was === will ? null : { exe: l.exe, label: l.label || l.exe, was, will }; }).filter(Boolean);
  if (!changed.length) return Promise.resolve([]);
  const people = usrAccounts().filter((a) => !a.isAdmin).map((a) => {
    const own = (a.rule && a.rule.apps) || {};
    const hits = changed.filter((c) => own[c.exe] === undefined || own[c.exe] === null);
    return hits.length ? { a, hits } : null;
  }).filter(Boolean);
  if (!people.length) return Promise.resolve([]);
  const ticked = new Set(people.map((p) => p.a.id));
  const lim = (v) => (v === 0 ? "no limit" : limitLabel(v));
  return new Promise((res) => {
    let result = null;
    openDialog({ title: "Who gets the new limit?", okText: "Save", wide: true,
      body: h("div", null,
        h("p", { style: { margin: "0 0 10px" } }, changed.map((c) => c.label + ": " + lim(c.was) + " → " + lim(c.will)).join("  ·  ")),
        h("p", { class: "muted", style: { margin: "0 0 8px" } }, "Ticked people get the change. Untick someone to keep their current limit for them (it becomes their own setting)."),
        h("div", { class: "opgrid", id: "lim-impact" }, people.map((p) => chkRow(true, p.a.user, (v) => { if (v) ticked.add(p.a.id); else ticked.delete(p.a.id); },
          { tight: true, sub: p.hits.map((c) => c.label).join(", ") })))),
      onOk: () => { result = people.filter((p) => !ticked.has(p.a.id)).map((p) => ({ id: p.a.id, apps: Object.fromEntries(p.hits.map((c) => [c.exe, c.was])) })); },
      onClose: (ok) => res(ok ? result : null) });
  });
}
