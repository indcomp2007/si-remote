/* ───────────────────────── Users & access: what each person sees and can use ───────────────────────── */
const Usr = {
  pg: null, host: null,
  data: null,              // GET /api/accounts
  rules: null,             // GET /api/rules (program limits, copy/paste for everyone, what is running, rule actions)
  rulesErr: null,
  cur: "",                 // the person in the editor
  work: null, base: "",    // the rule being edited, and the saved rule as JSON (to tell whether anything changed)
  saving: false, note: "", offerSignOut: false,
  quota: null, quotaErr: null, qunit: {},             // 2.2: GET /api/quota (usage of the folders with a disk quota); the unit (MB or GB) shown per folder
  srv: null, srvBase: "", srvSaving: false,         // settings for everyone being edited
  hdr: null, hdrBase: "", hdrSaving: false,         // workspace header being edited
  q: "", chip: "all",                                // 4.5: search text and filter chip of the list of people
  el: {},
};
const usrAlive = () => !!(Usr.pg && document.contains(Usr.pg));
const CLIP_LEVELS = [[0, "Off"], [1, "Text only"], [2, "Text and images"], [5, "Everything"]];
const clipLabel = (v) => (CLIP_LEVELS.find((c) => c[0] === v) || [0, "Everything"])[1];
const APP_LIMITS = [[-1, "Not allowed"], [1, "1 copy"], [2, "2 copies"], [3, "3 copies"], [4, "4 copies"], [5, "5 copies"], [0, "No limit"]];
const limitLabel = (v) => (v === -1 ? "Not allowed" : v === 0 ? "No limit" : v === 1 ? "1 copy" : v + " copies");
const BLOCKED_NAMES = ["Task Manager", "Command Prompt", "PowerShell", "Run", "Registry Editor", "Control Panel", "Settings"];

/* ───────── the rule of one person: defaults, copies, comparisons ───────── */
const hoursDefault = () => ({ on: false, days: [true, true, true, true, true, true, false], from: "09:00", to: "19:00", warnMinutes: 10 });
function normRule(r, acct) {
  const x = Object.assign({ user: "", account: "", blocked: false, copyOut: null, pasteIn: null, apps: {}, mode: "full", style: "centre", tiles: [], openAtSignIn: "", folders: [], network: false, revision: 0 }, clone(r || {}));
  x.network = x.network === true;   // 2.3: may this person reach other computers on the network (off = blocked)
  x.share = shareNorm(x.share);     // 2.6: { transfer, print, clipboard } — null parts follow the server's defaults
  x.hours = Object.assign(hoursDefault(), x.hours || {});
  if (!Array.isArray(x.hours.days) || x.hours.days.length !== 7) x.hours.days = hoursDefault().days;
  x.pcs = Object.assign({ mode: "any", list: [], ids: [] }, x.pcs || {});
  if (!Array.isArray(x.pcs.list)) x.pcs.list = [];
  x.pcs.ids = Array.isArray(x.pcs.ids) ? x.pcs.ids.filter((i) => i && /^[0-9a-f]{16}$/i.test(String(i.id || ""))).map((i) => ({ id: String(i.id).toLowerCase(), name: String(i.name || "") })) : [];
  if (!Array.isArray(x.tiles)) x.tiles = [];
  if (!Array.isArray(x.folders)) x.folders = [];
  if (!isObj(x.apps)) x.apps = {};
  if (x.mode !== "workspace") x.mode = "full";
  if (x.style !== "side") x.style = "centre";
  if (acct) { x.user = x.user || acct.user; x.account = x.account || acct.account; }
  return x;
}
/** What the workspace shows: when this changes, a signed-in person needs a new sign-in to see it. */
const wsSig = (r) => (r.mode !== "workspace" ? "full" : [r.style, r.tiles.join(","), r.openAtSignIn, r.folders.map((f) => [f.letter, f.path, f.access, f.name].join("=")).join("|")].join("|"));
const usrAccounts = () => (Usr.data && Usr.data.accounts) || [];
const usrAcct = (id) => usrAccounts().find((a) => a.id === id) || null;
const usrCatalog = () => (Usr.data && Usr.data.workspace && Usr.data.workspace.catalog) || [];
const usrDirty = () => !!Usr.work && JSON.stringify(Usr.work) !== Usr.base;
const usrDomain = () => (Usr.data && Usr.data.domain) || { joined: false };
const usrOverridden = (what) => !!(Usr.data && Array.isArray(Usr.data.overridden) && Usr.data.overridden.includes(what));
/** Is this person signed in now? The live numbers are fresher than the list. */
function usrLive(a) {
  const users = S.live && S.live.snapshot && S.live.snapshot.users;
  if (Array.isArray(users)) {
    const u = users.find((x) => (x.user || "").toLowerCase() === (a.user || "").toLowerCase());
    return u ? { now: true, pc: u.client || "", sessionId: u.sessionId } : { now: false, pc: "", sessionId: 0 };
  }
  return { now: !!a.now, pc: a.pc || "", sessionId: a.sessionId || 0 };
}
function usrLine(a) {
  if (a.isAdmin) return "Administrator";
  const r = a.id === Usr.cur && Usr.work ? Usr.work : normRule(a.rule, a);
  if (r.mode !== "workspace") return "Full desktop";
  return "Workspace  ·  " + plural(r.tiles.length, "app") + "  ·  " + plural(r.folders.length, "folder");
}
function usrFirstLetters(s) {
  const w = String(s || "").trim().split(/\s+/).filter(Boolean);
  if (!w.length) return "SI";
  return (w.length > 1 ? w[0][0] + w[1][0] : w[0].slice(0, 2)).toUpperCase();
}

/* ───────── opening the tab ───────── */
TABS.users = {
  reset() { Object.assign(Usr, { pg: null, data: null, rules: null, rulesErr: null, cur: "", work: null, base: "", saving: false, note: "", offerSignOut: false, srv: null, srvBase: "", hdr: null, hdrBase: "", quota: null, quotaErr: null, qunit: {}, q: "", chip: "all", prgTab: "srv", prgQ: "", prgOnly: false, prgCat: null, prgCatErr: null, prgPcs: null, el: {} }); IdView.rows.clear(); },
  mount(c, fresh) {
    Usr.host = c; Usr.pg = h("div", { class: "pg" }); mount(c, Usr.pg);
    const gate = monitorGate();
    if (gate) { mount(Usr.pg, h("div", { class: "pgh" }, h("h1", { class: "h1" }, "Users and access")), gate); return; }
    mount(Usr.pg, h("div", { class: "pgh" }, h("div", null, h("h1", { class: "h1" }, "Users and access"), h("p", { class: "sub" }, "The Windows accounts that sign in with Remote Desktop. Choose what each one sees."))), skel(5));
    usrLoad(!!fresh);
  },
  refresh(force) { if (usrAlive() && Usr.data) usrLoad(!!force); },
  onLive() { if (usrAlive() && Usr.data && !dialogs.open) { usrDrawList(); usrDrawHead(); usrDrawBar(); } },
  onDetail() { if (usrAlive() && Usr.data && Usr.work && !dialogs.open) { usrDrawPcs(); } },
  tick(due) { if (usrAlive() && Usr.data && !dialogs.open && due("usr", 20000)) usrLoadRules(true); if (usrAlive() && Usr.data && !old22() && !dialogs.open && due("usrq", 30000)) usrQuotaLoad(); },
};

/* 4.3: the settings that apply to everyone, moved off the Users page onto their own tab; each section saves on its own. Reuses the Users loader. */
TABS.defaults = {
  reset() { /* Usr state is shared with the Users tab and cleared by its reset() */ },
  mount(c, fresh) {
    Usr.host = c; Usr.pg = h("div", { class: "pg" }); mount(c, Usr.pg);
    const gate = monitorGate();
    if (gate) { mount(Usr.pg, h("div", { class: "pgh" }, h("h1", { class: "h1" }, "Default access settings")), gate); return; }
    mount(Usr.pg, h("div", { class: "pgh" }, h("div", null, h("h1", { class: "h1" }, "Default access settings"), h("p", { class: "sub" }, "The settings that apply to everyone on this server."))), skel(4));
    usrLoad(!!fresh);
  },
  refresh(force) { if (usrAlive() && Usr.data) usrLoad(!!force); },
  tick(due) { if (usrAlive() && Usr.data && !dialogs.open && due("usr", 20000)) usrLoadRules(true); },
};

async function usrLoad(fresh) {
  const ok = ticket("usr"), gen = S.gen;
  try {
    const [acc, rules] = await Promise.all([
      M.get("/api/accounts", fresh ? { r: rnd() } : null),
      M.get("/api/rules", fresh ? { r: rnd() } : null).catch((e) => { Usr.rulesErr = e; return null; }),
    ]);
    if (!ok() || gen !== S.gen || !usrAlive()) return;
    Usr.data = acc;
    if (rules) { Usr.rules = rules; Usr.rulesErr = null; }
    usrStartSettings(false);
    usrQuotaLoad();
    if (S.tab !== "defaults") {
      const keep = Usr.cur && usrAcct(Usr.cur) ? Usr.cur : "";
      const first = usrAccounts().slice().sort((a, b) => a.id.localeCompare(b.id))[0];
      const pick = keep || (first ? first.id : "");
      if (pick && pick === Usr.cur && usrDirty()) { /* keep the unsaved edits */ }
      else usrSelectPerson(pick, true);
    }
    usrBuild();
  } catch (e) {
    if (!ok() || gen !== S.gen || !usrAlive() || (e && e.name === "AbortError")) return;
    mount(Usr.pg, h("div", { class: "pgh" }, h("h1", { class: "h1" }, "Users and access")), failCard(e, () => { mount(Usr.pg, h("div", { class: "pgh" }, h("h1", { class: "h1" }, "Users and access")), skel(5)); usrLoad(true); }));
  }
}
/** Only the rules part again (what is running, rule actions, the settings for everyone when they are not being edited). */
async function usrLoadRules(quiet) {
  const ok = ticket("usrr"), gen = S.gen;
  try {
    const rules = await M.get("/api/rules", quiet ? null : { r: rnd() });
    if (!ok() || gen !== S.gen || !usrAlive()) return;
    Usr.rules = rules; Usr.rulesErr = null;
    const before = Usr.srvBase;
    usrStartSettings(false);
    usrDrawEveryone(Usr.srvBase === before);
    if (Usr.srvBase !== before && Usr.work) { usrDrawCopy(); usrDrawShare(); usrDrawLimits(); }
  } catch (e) { if (!quiet && ok() && usrAlive()) sayErr(e); }
}
/** Takes the settings for everyone from the stored rules, unless they are being edited. */
function usrStartSettings(force) {
  const ws = (Usr.data && Usr.data.workspace) || { company: "", showNotice: true };
  if (force || !Usr.hdr || JSON.stringify(Usr.hdr) === Usr.hdrBase) { Usr.hdr = { company: ws.company || "", showNotice: ws.showNotice !== false }; Usr.hdrBase = JSON.stringify(Usr.hdr); }
  if (!Usr.rules || !Usr.rules.policy) return;
  if (force || !Usr.srv || JSON.stringify(Usr.srv) === Usr.srvBase) {
    const p = Usr.rules.policy, rd = p.redirection || {}, b = p.browsers || {};
    Usr.srv = {
      redirection: { copyOut: rd.copyOut === undefined || rd.copyOut === null ? 5 : rd.copyOut, pasteIn: rd.pasteIn === undefined || rd.pasteIn === null ? 5 : rd.pasteIn, drives: rd.drives !== false, printers: rd.printers !== false },
      limits: (p.apps || []).map((a) => ({ enabled: a.enabled !== false, exe: a.exe || "", label: a.label || "", perUser: a.perUser || 0, perServer: a.perServer || 0, action: a.action === "warn" ? "warn" : "close" })),
      seats: { max: (p.seats && Number.isInteger(p.seats.max) ? p.seats.max : 0), exemptAdmins: !(p.seats && p.seats.exemptAdmins === false) },
      browsers: { chromeMemorySaver: b.chromeMemorySaver !== false, chromeSavings: b.chromeSavings === undefined ? 2 : b.chromeSavings, edgeSleepingTabs: b.edgeSleepingTabs !== false, edgeTimeoutSeconds: b.edgeTimeoutSeconds || 300, noBackgroundApps: b.noBackgroundApps !== false },
    };
    Usr.srvBase = JSON.stringify(Usr.srv);
  }
}
function usrSelectPerson(id, silent) {
  Usr.cur = id;
  const a = usrAcct(id);
  Usr.work = a ? normRule(a.rule, a) : null;
  Usr.base = Usr.work ? JSON.stringify(Usr.work) : "";
  Usr.note = ""; Usr.offerSignOut = false;
  if (!silent) usrDrawAll();
}

/* ───────── building the page ───────── */
function usrBuild() {
  const E = Usr.el = {};
  if (S.tab === "defaults") { usrBuildDefaults(E); return; }   // 4.3: the settings for everyone now live on their own "Default access settings" tab
  const dom = usrDomain();
  E.hdr = h("div", { class: "card sect" });
  E.list = h("div", { class: "card ulist" });
  E.head = h("div", { class: "card edh" });
  E.admin = h("div");
  for (const k of ["mode", "look", "apps", "folders", "full", "signin", "hours", "pcs", "copy", "share", "limits"]) E["c" + k] = h("div");
  E.bar = h("div", { class: "savebar" });
  E.ed = h("div", { class: "ed" }, E.head, E.admin, E.cmode, E.clook, E.capps, E.cfolders, E.cfull, E.csignin, E.chours, E.cpcs, E.ccopy, E.cshare, E.climits, E.bar);
  mount(Usr.pg,
    h("div", { class: "pgh" }, h("div", null, h("h1", { class: "h1" }, "Users and access"), h("p", { class: "sub" }, "The Windows accounts that sign in with Remote Desktop. Choose what each one sees.")),
      isSuper() ? usrBulkButtons() : null),   // 2.6 (ADMIN): Disable all users / Enable all
    dom.joined ? h("div", { class: "hint2", style: { margin: "0 0 12px" } }, "This server is in the domain " + (dom.name || "") + ". Domain policy can override some of these settings. Those show “Controlled by domain policy” and cannot be changed here.") : null,
    h("div", { class: "hint2", style: { margin: "0 0 12px" } }, "Settings that apply to everyone (program limits, copy & paste, browser memory, how many people at once) are now on the ", h("b", null, "Default access settings"), " tab."),
    E.hdr, h("div", { class: "two mb" }, E.list, E.ed));
  usrDrawAll();
}

/** 4.3: the "Default access settings" tab — the settings that apply to everyone on this server, each section saved on its own. */
function usrBuildDefaults(E) {
  const dom = usrDomain();
  E.everyone = h("div", { class: "card mb", id: "for-everyone" });
  mount(Usr.pg,
    h("div", { class: "pgh" }, h("div", null, h("h1", { class: "h1" }, "Default access settings"),
      h("p", { class: "sub" }, "These apply to everyone on this server. Give one person their own copy & paste or program limit in Users & access."))),
    dom.joined ? h("div", { class: "hint2", style: { margin: "0 0 12px" } }, "This server is in the domain " + (dom.name || "") + ". Domain policy can override some of these settings. Those show “Controlled by domain policy” and cannot be changed here.") : null,
    E.everyone);
  usrDrawEveryone(false);
}
function usrDrawAll() {
  if (!usrAlive() || !Usr.el.list) return;
  usrDrawHeader(); usrDrawList(); usrDrawHead();
  const none = !Usr.work;
  for (const k of ["admin", "cmode", "clook", "capps", "cfolders", "cfull", "csignin", "chours", "cpcs", "ccopy", "cshare", "climits", "bar"]) Usr.el[k].hidden = none;
  Usr.el.head.hidden = none;
  if (none) { return; }
  usrDrawMode(); usrDrawLook(); usrDrawApps(); usrDrawFolders(); usrDrawSignin(); usrDrawHours(); usrDrawPcs(); usrDrawCopy(); usrDrawShare(); usrDrawLimits(); usrDrawBar();
}
/** After an edit: mark the page dirty and redraw the parts that depend on it. */
function usrTouch(...parts) {
  Usr.note = ""; Usr.offerSignOut = false;
  const f = { mode: usrDrawMode, look: usrDrawLook, apps: usrDrawApps, folders: usrDrawFolders, signin: usrDrawSignin, hours: usrDrawHours, pcs: usrDrawPcs, copy: usrDrawCopy, share: usrDrawShare, limits: usrDrawLimits };
  for (const p of parts) if (f[p]) f[p]();
  usrDrawList(); usrDrawBar();
}

/* ───────── the header for every workspace ───────── */
function usrDrawHeader() {
  const E = Usr.el, H = Usr.hdr || { company: "", showNotice: true };
  const dirty = JSON.stringify(H) !== Usr.hdrBase;
  const cur = usrAcct(Usr.cur);
  const preview = h("div", { class: "hp" }, h("span", { class: "hpl" }, usrFirstLetters(H.company || (Usr.data && Usr.data.serverName))),
    h("span", { class: "hpt" }, h("span", { class: "hpn" }, H.company || (Usr.data && Usr.data.serverName) || "This server"), h("span", { class: "hps" }, "Welcome, " + (cur ? cur.user : "name"))));
  const input = h("input", { class: "in", value: H.company, maxlength: 60, "aria-label": "Company name", placeholder: (Usr.data && Usr.data.serverName) || "Company name",
    oninput: () => { H.company = input.value; usrHeaderLive(); } });
  const save = h("button", { type: "button", class: "wbtn pri", disabled: !dirty || Usr.hdrSaving, onclick: usrSaveHeader }, Usr.hdrSaving ? "Saving…" : "Save");
  const notice = chkRow(H.showNotice, "Tell users their use of the server is recorded (a line at the bottom of the workspace)", (v) => { H.showNotice = v; usrHeaderLive(); }, { tight: true });
  Usr.el.hdrParts = { save, preview, input };
  mount(E.hdr, h("div", { class: "sh" }, "Workspace header · shown to every workspace user"),
    h("div", { class: "wsgrid" }, preview, h("div", { class: "dtl" }, h("span", null, "Company name"), input)),
    h("div", { style: { display: "flex", alignItems: "center", justifyContent: "space-between", gap: "12px", flexWrap: "wrap", marginTop: "10px" } }, notice, h("div", { style: { display: "flex", alignItems: "center", gap: "10px" } },
      h("span", { class: "muted" }, "Applies the next time people sign in."), save)));
}
function usrHeaderLive() {
  const P = Usr.el.hdrParts; if (!P) return;
  P.save.disabled = JSON.stringify(Usr.hdr) === Usr.hdrBase || Usr.hdrSaving;
  const cur = usrAcct(Usr.cur), name = Usr.hdr.company || (Usr.data && Usr.data.serverName) || "This server";
  const pn = P.preview.querySelector(".hpn"), pl = P.preview.querySelector(".hpl"), ps = P.preview.querySelector(".hps");
  if (pn) pn.textContent = name; if (pl) pl.textContent = usrFirstLetters(name); if (ps) ps.textContent = "Welcome, " + (cur ? cur.user : "name");
}
async function usrSaveHeader() {
  Usr.hdrSaving = true; usrHeaderLive();
  try {
    const ws = Usr.data.workspace;
    await M.post("/api/settings", { workspace: { company: Usr.hdr.company.trim(), showNotice: Usr.hdr.showNotice, catalog: ws.catalog || [] } });
    ws.company = Usr.hdr.company.trim(); ws.showNotice = Usr.hdr.showNotice;
    Usr.hdr.company = ws.company; Usr.hdrBase = JSON.stringify(Usr.hdr);
    say("Saved. People see the new header the next time they sign in.");
  } catch (e) { sayErr(e); }
  finally { Usr.hdrSaving = false; if (usrAlive()) usrDrawHeader(); }
}

/* ───────── the list of people ───────── */
/** 4.5: the filter chips of the list. Each returns whether a person belongs to it. */
const USR_CHIPS = [
  ["all", "All", () => true],
  ["now", "Signed in", (a) => usrLive(a).now],
  ["ws", "Workspace", (a) => !a.isAdmin && usrModeOf(a) === "workspace"],
  ["full", "Full desktop", (a) => !a.isAdmin && usrModeOf(a) !== "workspace"],
];
const usrModeOf = (a) => (a.id === Usr.cur && Usr.work ? Usr.work : normRule(a.rule, a)).mode;
function usrDrawList() {
  const E = Usr.el; if (!E.list) return;
  const all = usrAccounts().slice().sort((a, b) => a.id.localeCompare(b.id));
  const q = (Usr.q || "").trim().toLowerCase();
  const chip = USR_CHIPS.find((c) => c[0] === Usr.chip) || USR_CHIPS[0];
  const bySearch = all.filter((a) => !q || String(a.user || "").toLowerCase().includes(q) || String(a.account || "").toLowerCase().includes(q));
  const list = bySearch.filter((a) => chip[2](a));
  const chips = h("div", { class: "uchips", role: "group", "aria-label": "Filter people" }, USR_CHIPS.map((c) =>
    h("button", { type: "button", class: cx("uchip", c[0] === chip[0] && "on"), "aria-pressed": c[0] === chip[0] ? "true" : "false", "data-fk": "uc-" + c[0],
      onclick: () => { Usr.chip = c[0]; usrDrawList(); } }, c[1] + " " + bySearch.filter((a) => c[2](a)).length)));
  const search = h("input", { class: "in", type: "search", placeholder: "Search name or account", "aria-label": "Search people", value: Usr.q || "", "data-fk": "u-q",
    oninput: debounce((e) => { Usr.q = e.target.value; usrDrawList(); }, 120) });
  keepFocus(E.list, () => mount(E.list,
    h("div", { class: "uh" }, "Users on this server"),
    h("div", { class: "utools" }, search, chips, h("span", { class: "muted ucount" }, list.length + " of " + all.length + (all.length === 1 ? " person" : " people"))),
    h("div", { class: "uscroll" },
      list.map((a) => {
        const lv = usrLive(a);
        return h("button", { type: "button", class: cx("urow", a.id === Usr.cur && "sel"), "aria-current": a.id === Usr.cur ? "true" : null, "data-fk": "u-" + a.id, onclick: () => usrPick(a.id) },
          h("span", { class: "av" }, initialOf(a.user), lv.now ? h("span", { class: "live-dot", title: "Signed in now" }) : null),
          h("span", { class: "un" }, h("span", { class: "un1" }, a.user), h("span", { class: "un2" }, usrLine(a))));
      }),
      all.length ? (list.length ? null : h("div", { class: "empty" }, "No one matches. Clear the search or choose All.")) : h("div", { class: "empty" }, "Nobody yet. Use Add person… below."),
      !q && chip[0] === "all" ? h("div", { class: "urow lock" }, h("span", { class: "av" }, icon("lock", 14)), h("span", { class: "un" }, h("span", { class: "un1" }, "Administrator"), h("span", { class: "un2" }, "Always full access"))) : null),
    h("div", { class: "uf" }, h("button", { type: "button", class: "wbtn", style: { width: "100%" }, onclick: usrAdd }, "Add person…"),
      h("p", { class: "note", style: { margin: "8px 0 0" } }, "Shows people who have signed in or are in Remote Desktop Users."))));
}
function usrPick(id) {
  if (id === Usr.cur) return;
  if (!usrDirty()) { usrSelectPerson(id); return; }
  const name = (usrAcct(Usr.cur) || {}).user || "this person";
  openDialog({
    title: "Save changes to " + name + "?", okText: "Save",
    body: h("p", { style: { margin: "0" } }, "You changed what " + name + " can use. Save the changes, or discard them."),
    extra: [{ text: "Discard", run: () => { usrSelectPerson(id); } }],
    onOk: async () => { await usrSave(true); usrSelectPerson(id); },
  });
}

/* ───────── the person: header ───────── */
function usrDrawHead() {
  const E = Usr.el; if (!E.head) return;
  const a = usrAcct(Usr.cur); if (!a) { mount(E.head); mount(E.admin); return; }
  const lv = usrLive(a);
  mount(E.head, h("span", { class: "edn" }, a.user), h("span", { class: "muted mono" }, a.account), lv.now ? pill("Signed in now" + (lv.pc ? " from " + lv.pc : ""), "grn") : null,
    h("div", { class: "grow" }), h("button", { type: "button", class: "wbtn sm line", onclick: usrReset }, "Reset to defaults…"));
  mount(E.admin, a.isAdmin ? h("div", { class: "hint2", style: { margin: "0 0 12px" } }, "This account is an administrator. These limits do not apply to administrators, except stopping them from signing in.") : null);
}

/* ───────── What they see / workspace look ───────── */
const usrMode = (on, fk, title, desc, pick) => h("button", { type: "button", class: "mode", "aria-pressed": on, "data-fk": fk, onclick: pick }, h("span", { class: "mt" }, title), h("span", { class: "md" }, desc));
function usrDrawMode() {
  const w = Usr.work;
  keepFocus(Usr.el.cmode, () => mount(Usr.el.cmode, h("div", { class: "card sect" }, h("div", { class: "sh" }, "What they see"),
    h("div", { class: "modes" },
      usrMode(w.mode === "full", "m-full", "Full desktop", "The normal Windows desktop, Start menu and every drive.", () => { w.mode = "full"; usrTouch("mode", "look", "apps", "folders"); }),
      usrMode(w.mode === "workspace", "m-ws", "SI Remote workspace", "Only the apps and folders chosen below. No desktop, no Start menu, no other drives.", () => { w.mode = "workspace"; usrTouch("mode", "look", "apps", "folders"); })))));
}
function usrMini(kind) {
  const sp = (css) => h("span", { style: css });
  return kind === "centre"
    ? h("span", { class: "mini" }, sp({ left: "20%", top: "14%", width: "52%", height: "64%", borderRadius: "4px", background: "#fff" }), sp({ left: "20%", top: "14%", width: "52%", height: "16%", borderRadius: "4px 4px 0 0", background: "#1B5E9E" }), sp({ right: "0", top: "0", bottom: "0", width: "9%", background: "#0E3254" }))
    : h("span", { class: "mini" }, sp({ left: "5%", top: "10%", width: "22%", height: "66%", borderRadius: "4px", background: "#fff" }), sp({ left: "5%", top: "10%", width: "22%", height: "14%", borderRadius: "4px 4px 0 0", background: "#1B5E9E" }),
      sp({ left: "34%", top: "14%", width: "50%", height: "56%", borderRadius: "3px", background: "rgba(255,255,255,.85)" }), sp({ left: "0", right: "0", bottom: "0", height: "14%", background: "#0E3254" }));
}
function usrDrawLook() {
  const w = Usr.work, host = Usr.el.clook;
  host.hidden = w.mode !== "workspace";
  if (host.hidden) { mount(host); return; }
  const opt = (kind, fk, title, desc) => h("button", { type: "button", class: "mode", "aria-pressed": w.style === kind, "data-fk": fk, onclick: () => { w.style = kind; usrTouch("look"); } },
    usrMini(kind), h("span", { class: "mt" }, title), h("span", { class: "md" }, desc));
  keepFocus(host, () => mount(host, h("div", { class: "card sect" }, h("div", { class: "sh" }, "Workspace look"),
    h("div", { class: "modes" },
      opt("centre", "l-centre", "Centre panel", "Large tiles in the middle of the screen. Running apps sit on a taskbar at the right."),
      opt("side", "l-side", "Side panel", "A slim panel on the left that can shrink to icons. Running apps sit on a taskbar at the bottom.")))));
}

/* ───────── apps ───────── */
function appSub(path) { const p = String(path || ""); const i = Math.max(p.lastIndexOf("\\"), p.lastIndexOf("/")); return i > 0 ? p.slice(0, i) : p; }
function usrSetTile(id, on) {
  const w = Usr.work, cat = usrCatalog().map((c) => c.id);
  const set = new Set(w.tiles);
  if (on) set.add(id); else set.delete(id);
  w.tiles = cat.filter((c) => set.has(c)).concat(Array.from(set).filter((c) => !cat.includes(c)));
  if (w.openAtSignIn && !w.tiles.includes(w.openAtSignIn)) w.openAtSignIn = "";
}
function usrDrawApps() {
  const w = Usr.work, host = Usr.el.capps;
  host.hidden = w.mode !== "workspace";
  if (host.hidden) { mount(host); return; }
  const cat = usrCatalog();
  const openOpts = [["", "Nothing"]].concat(cat.filter((c) => w.tiles.includes(c.id)).map((c) => [c.id, c.name]));
  keepFocus(host, () => mount(host, h("div", { class: "card sect" }, h("div", { class: "sh" }, "Apps they can open"),
    cat.length ? h("div", { class: "apps" }, cat.map((c) => {
      const on = w.tiles.includes(c.id);
      return h("button", { type: "button", class: "apptile", role: "switch", "aria-checked": on, "data-fk": "a-" + c.id, onclick: () => {
        if (!on && w.tiles.length >= 40) { say("A person can have up to 40 apps.", "err"); return; }
        usrSetTile(c.id, !on); usrTouch("apps"); } },
        h("span", { class: "tile" }, c.ini || initialOf(c.name)), h("span", { class: "an" }, h("span", { class: "an1" }, c.name), h("span", { class: "an2", title: c.path }, appSub(c.path))), swLook(on));
    })) : h("div", { class: "muted", style: { padding: "2px 0 6px" } }, "No programs are offered yet. Use Add a program… to choose from the programs on this server."),
    h("div", { style: { marginTop: "10px" } }, h("button", { type: "button", class: "wbtn", "data-fk": "a-add", onclick: usrAddProgram }, "Add a program…")),
    h("div", { class: "frow two-col", style: { marginTop: "10px", borderTop: "1px solid var(--line2)" } },
      h("span", { class: "fcol" }, h("span", { class: "fn1" }, "Open at sign-in"), h("span", { class: "fn2 wrap" }, "Starts this app as soon as they sign in. Good for people who use one app.")),
      (() => { const s = selectEl(openOpts, w.openAtSignIn, (v) => { w.openAtSignIn = v; usrTouch(); }, { "aria-label": "Open at sign-in", "data-fk": "a-open" }); return s; })()),
    h("div", { style: { paddingTop: "12px", borderTop: "1px solid var(--line2)" } }, h("div", { class: "fn1", style: { marginBottom: "6px" } }, "Always blocked in the workspace"),
      BLOCKED_NAMES.map((n) => h("span", { class: "bchip" }, n)), h("p", { class: "note", style: { margin: "2px 0 0" } }, "Blocked for every workspace user. Administrators are not affected.")))));
}

/* ───────── folders shown as drives ───────── */
const QUOTA_MAX_MB = 10000000;
const QUOTA_STATE = { ok: ["OK", "grn"], warn: ["Nearly full", "amb"], full: ["Full", "red"], unknown: ["Not measured yet", "gry"] };
/** Reads the usage of the folders with a quota (2.2 servers only). A failure is kept; the editor still works without the numbers. */
async function usrQuotaLoad() {
  if (old22()) { Usr.quota = null; Usr.quotaErr = null; return; }
  const ok = ticket("usrq");
  try {
    const d = await M.get("/api/quota");
    if (!ok() || !usrAlive()) return;
    Usr.quota = d && Array.isArray(d.items) ? d : { items: [], canManage: false }; Usr.quotaErr = null;
  } catch (e) { if (!ok() || !usrAlive() || (e && e.name === "AbortError")) return; Usr.quota = null; Usr.quotaErr = e; }
  if (Usr.work && Usr.el && Usr.el.cfolders) usrDrawFolders();
}
const usrQuotaOf = (f) => {
  const a = usrAcct(Usr.cur), items = (Usr.quota && Usr.quota.items) || [];
  return a ? items.find((i) => String(i.user || "").toLowerCase() === String(a.user || "").toLowerCase() && (String(i.letter || "").toUpperCase() === String(f.letter).toUpperCase() || String(i.path || "").toLowerCase() === String(f.path).toLowerCase())) || null : null;
};
/** 20480 -> "20 GB", 1500 -> "1,500 MB" */
const mbText = (mb) => (mb >= 1024 ? (Math.round(mb / 1024 * 10) / 10).toLocaleString("en-US") + " GB" : Math.round(mb).toLocaleString("en-US") + " MB");
function usrQuotaRow(f, i) {
  const w = Usr.work, uk = Usr.cur + ":" + f.letter;
  const mb = f.quotaMb > 0 ? f.quotaMb : 0;
  if (!Usr.qunit[uk]) Usr.qunit[uk] = mb >= 1024 && mb % 1024 === 0 ? "GB" : "MB";
  const unit = Usr.qunit[uk], mult = unit === "GB" ? 1024 : 1;
  const savedKey = () => { try { return (JSON.parse(Usr.base).folders || []).some((x) => x.letter === f.letter && x.quotaMb !== undefined); } catch { return false; } };
  const setMb = (n) => { if (n > 0) f.quotaMb = n; else if (savedKey()) f.quotaMb = 0; else delete f.quotaMb; };
  const num = h("input", { class: "in qnum", type: "number", min: "0", step: "any", inputmode: "decimal", placeholder: "No limit", "aria-label": "Disk quota of " + f.name, "data-fk": "f-q-" + i,
    value: mb ? String(mb / mult) : "", oninput: () => {
      const t = num.value.trim(), v = t === "" ? 0 : Number(t);
      if (!Number.isFinite(v) || v < 0) { f.quotaMb = -1; } else setMb(Math.round(v * mult));
      usrTouch(); usrQuotaFlag(num, f);
    } });
  const sel = selectEl([["MB", "MB"], ["GB", "GB"]], unit, (v) => {
    Usr.qunit[uk] = v;
    const t = num.value.trim();
    if (t !== "" && Number.isFinite(Number(t)) && Number(t) >= 0) setMb(Math.round(Number(t) * (v === "GB" ? 1024 : 1)));
    usrTouch("folders");
  }, { "aria-label": "Unit of the disk quota of " + f.name, "data-fk": "f-qu-" + i });
  const it = usrQuotaOf(f);
  let use = null;
  if (mb && it) {
    const used = Number(it.usedMb) || 0, total = Number(it.quotaMb) || mb, pc = Number.isFinite(Number(it.percent)) ? Number(it.percent) : Math.round(used / total * 100);
    const st = QUOTA_STATE[it.state] || QUOTA_STATE.unknown;
    use = h("div", { class: "qusage", "data-state": it.state || "unknown" },
      h("div", { class: "meter" }, h("i", { class: it.state === "full" ? "bad" : it.state === "warn" ? "warn" : "", style: { width: Math.max(0, Math.min(100, pc)) + "%" } })),
      h("div", { class: "qline" }, pill(st[0], st[1]), h("span", null, it.state === "unknown" ? "Usage not measured yet" : mbText(used) + " of " + mbText(total) + "  \u00b7  " + pc + "%"),
        it.checkedAt ? h("span", { class: "muted" }, "checked " + ago(it.checkedAt)) : null));
  } else if (mb && Usr.quotaErr) use = h("div", { class: "qline muted" }, sentence22(Usr.quotaErr));
  else if (mb && Usr.quota) use = h("div", { class: "qline muted" }, "Usage appears here after the quota is saved and measured.");
  return h("div", { class: "fquota" },
    h("label", { class: "qlab" }, "Disk quota"),
    h("div", { class: "qin" }, num, sel, h("span", { class: "muted qhint" }, mb ? "Writes stop at the limit; they can still delete and read." : "Empty means no limit.")),
    use);
}
/** A number that cannot be a quota gets a red box right away. */
function usrQuotaFlag(num, f) { num.classList.toggle("bad", f.quotaMb !== undefined && f.quotaMb !== 0 && !(Number.isInteger(f.quotaMb) && f.quotaMb >= 1 && f.quotaMb <= QUOTA_MAX_MB)); }
function usrDrawFolders() {
  const w = Usr.work, host = Usr.el.cfolders;
  host.hidden = w.mode !== "workspace";
  Usr.el.cfull.hidden = w.mode === "workspace";
  mount(Usr.el.cfull, w.mode === "workspace" ? null : h("div", { class: "card sect" }, h("div", { class: "muted" }, "This user gets the normal Windows desktop. Choose SI Remote workspace to limit the apps and folders.")));
  if (host.hidden) { mount(host); return; }
  const oldSrv = old22(), anyRw = w.folders.some((f) => f.access === "rw");
  keepFocus(host, () => mount(host, h("div", { class: "card sect" }, h("div", { class: "sh" }, "Folders shown as drives"),
    w.folders.map((f, i) => h("div", { class: "fblock" }, h("div", { class: "frow" },
      h("span", { class: "fl" }, f.letter + ":"),
      h("span", { class: "fcol" }, h("span", { class: "fn1" }, f.name + " (" + f.letter + ":)"), h("span", { class: "fn2 mono", title: f.path }, f.path)),
      selectEl([["rw", "Read and write"], ["ro", "Read only"]], f.access, (v) => { f.access = v; if (v !== "rw" && f.quotaMb !== undefined) f.quotaMb = 0; usrTouch("folders"); }, { "aria-label": "Access to " + f.name, "data-fk": "f-acc-" + i }),
      h("button", { type: "button", class: "xbtn", "aria-label": "Remove " + f.name, title: "Remove", "data-fk": "f-del-" + i, onclick: () => { w.folders.splice(i, 1); usrTouch("folders"); } }, icon("close"))),
      f.access === "rw" && !oldSrv ? usrQuotaRow(f, i) : null)),
    w.folders.length ? null : h("div", { class: "muted", style: { padding: "4px 0 8px" } }, "No folders. This user sees no drives at all."),
    oldSrv && anyRw ? h("p", { class: "note", id: "quota-old", style: { marginTop: "8px" } }, "Disk quota: " + UPDATE22_TEXT) : null,
    h("div", { style: { marginTop: "10px" } }, h("button", { type: "button", class: "wbtn", "data-fk": "f-add", onclick: usrAddFolder }, "Add a folder\u2026")),
    h("p", { class: "note", style: { marginTop: "10px" } }, "The user sees each folder as a drive, named as shown above, and nothing else. Every other drive and folder on the server is hidden and blocked."),
    usrNetworkRow(w))));
}
/** 2.3: the network switch of the person (field `network`, off = blocked). Older servers get the update sentence instead. */
function usrNetworkRow(w) {
  if (old23()) return h("div", { class: "netrow", id: "net-old" }, h("div", { class: "dtt", style: { minHeight: "0" } }, h("span", null, h("b", null, "Allow network access"), h("span", { class: "muted", style: { display: "block" } }, UPDATE23_TEXT))));
  return h("div", { class: "netrow", id: "net-row" },
    h("div", { class: "dtt", style: { minHeight: "0" } },
      h("span", null, h("b", null, "Allow network access"), h("span", { class: "muted", style: { display: "block" } }, w.network
        ? "This person can open other computers on the network (such as \\\\server) and map network drives."
        : "Off: the network is hidden and blocked for this person. Only the drives above are reachable.")),
      swb(w.network, "Allow network access", (v) => { w.network = v; usrTouch("folders"); }, { disabled: false })),
    h("p", { class: "note", style: { margin: "6px 0 0" } }, "Off for everyone unless you switch it on. A program's own Open box can still type a network path when the share needs no other sign-in."));
}

/* ───────── sign-in, working hours, allowed PCs ───────── */
function usrDrawSignin() {
  const w = Usr.work;
  mount(Usr.el.csignin, h("div", { class: "card sect" }, h("div", { class: "sh" }, "Sign-in"),
    h("div", { class: "dtt", style: { minHeight: "0" } }, h("span", null, h("b", null, "Can sign in"), h("span", { class: "muted", style: { display: "block" } }, "Turn this off to stop " + (usrAcct(Usr.cur) || { user: "this person" }).user + " signing in at all. They are signed out a few seconds after signing in.")),
      swb(!w.blocked, "Can sign in", (v) => { w.blocked = !v; usrTouch(); }, { disabled: false }))));
}
const HOURS_FROM = (() => { const a = []; for (let m = 5 * 60; m <= 14 * 60; m += 30) a.push(pad2(Math.floor(m / 60)) + ":" + pad2(m % 60)); return a; })();
const HOURS_TO = (() => { const a = []; for (let m = 12 * 60; m <= 23 * 60 + 30; m += 30) a.push(pad2(Math.floor(m / 60)) + ":" + pad2(m % 60)); return a; })();
function timeOptions(list, cur) { const l = list.includes(cur) ? list : list.concat([cur]).sort(); return l.map((t) => [t, clock12(t)]); }
function usrDrawHours() {
  const w = Usr.work, hr = w.hours;
  const sel = (label, opts, val, set, fk) => h("div", { class: "dtl" }, h("span", null, label), selectEl(opts, val, set, { "aria-label": label, "data-fk": fk }));
  keepFocus(Usr.el.chours, () => mount(Usr.el.chours, h("div", { class: "card sect" }, h("div", { class: "sh" }, "Working hours"),
    h("div", { class: "dtt", style: { minHeight: "0", marginBottom: "10px" } }, h("span", null, "Only allow sign-in during these hours"), swb(hr.on, "Working hours", (v) => { hr.on = v; usrTouch("hours"); })),
    hr.on ? [
      h("div", { class: "days" }, DAY_NAMES.map((d, i) => h("button", { type: "button", class: "dchip", "aria-pressed": !!hr.days[i], "data-fk": "d-" + i, "aria-label": DAY_LONG[i], onclick: () => { hr.days[i] = !hr.days[i]; usrTouch("hours"); } }, d))),
      h("div", { class: "dt" },
        sel("From", timeOptions(HOURS_FROM, hr.from), hr.from, (v) => { hr.from = v; usrTouch(); }, "h-from"),
        sel("Until", timeOptions(HOURS_TO, hr.to), hr.to, (v) => { hr.to = v; usrTouch(); }, "h-to"),
        sel("Warn them", [[5, "5 minutes before"], [10, "10 minutes before"], [15, "15 minutes before"]], hr.warnMinutes, (v) => { hr.warnMinutes = +v; usrTouch(); }, "h-warn"),
        h("div", { class: "dtl" }, h("span", null, "When time is up"), h("div", { class: "sel2", style: { display: "flex", alignItems: "center", cursor: "default", backgroundImage: "none" } }, "Sign them out"))),
      h("p", { class: "note", style: { marginTop: "10px" } }, "Outside these hours they cannot sign in. If time runs out while they are signed in, they get the warning, then are signed out. The server's clock decides (" + usrZone() + "). Administrators are not affected."),
    ] : h("div", { class: "muted" }, "They can sign in at any time."))));
}
function usrZone() {
  try { const n = new Date().toLocaleTimeString("en-US", { timeZoneName: "long" }); const m = /(?:AM|PM)\s+(.*)$/.exec(n); return m ? m[1] : "this server's time zone"; } catch { return "this server's time zone"; }
}
function usrDrawPcs() {
  const w = Usr.work, p = w.pcs, a = usrAcct(Usr.cur), byId = !old21();
  const known = new Map();                                // key → { name, sub, id? }
  const lv = a ? usrLive(a) : { pc: "" };
  const hwOf = (pc) => (byId && pc.hw && /^[0-9a-f]{16}$/i.test(String(pc.hw.id || "")) ? String(pc.hw.id).toLowerCase() : "");
  for (const pc of PCS_OF()) {
    const id = hwOf(pc), who = "set up for " + (pc.user || "a user");
    if (id) known.set("id:" + id, { name: pc.pc, id, sub: [pc.hw.model, idChip(pc.hw.shortId || hwShort(id), "up-" + id, usrDrawPcs), who].filter(Boolean).map((x, i) => [i ? "  \u00b7  " : null, x]) });
    else known.set(pcKey(pc.pc), { name: pc.pc, sub: who + (byId ? "  ·  ID not reported yet, so it is allowed by name" : "") });
  }
  if (lv.pc && !known.has(pcKey(lv.pc)) && !Array.from(known.values()).some((k) => k.id && pcKey(k.name) === pcKey(lv.pc))) known.set(pcKey(lv.pc), { name: lv.pc, sub: "signed in now" });
  const listed = new Set(p.list.map(pcKey)), ids = new Set(p.ids.map((i) => i.id));
  for (const n of p.list) if (!known.has(pcKey(n)) && !Array.from(known.values()).some((k) => k.id && pcKey(k.name) === pcKey(n))) known.set(pcKey(n), { name: n, sub: "added by name" });
  if (byId) for (const i of p.ids) if (!known.has("id:" + i.id)) known.set("id:" + i.id, { name: i.name || "PC " + hwShort(i.id), id: i.id, sub: [idChip(hwShort(i.id), "up-" + i.id, usrDrawPcs), "  \u00b7  not set up on this server now"] });
  const rows = Array.from(known.entries()).sort((x, y) => x[1].name.localeCompare(y[1].name) || String(x[1].id || "").localeCompare(String(y[1].id || "")));
  const isOn = (key, info) => (info.id ? ids.has(info.id) || listed.has(pcKey(info.name)) : listed.has(key));
  const nameIn = h("input", { class: "in", placeholder: "Add a PC by its name", maxlength: 63, "aria-label": "Add a PC by its name", "data-fk": "p-name", style: { maxWidth: "240px" } });
  const addName = () => {
    const v = nameIn.value.trim(); if (!v) return;
    if (!/^[A-Za-z0-9_.-]{1,63}$/.test(v)) { say("A PC name uses letters, numbers, dots, dashes and underscores.", "err"); return; }
    if (p.list.length + p.ids.length >= 200) { say("Up to 200 PCs can be listed.", "err"); return; }
    if (!p.list.some((x) => pcKey(x) === pcKey(v))) p.list.push(v);
    usrTouch("pcs");
  };
  nameIn.addEventListener("keydown", (e) => { if (e.key === "Enter") { e.preventDefault(); addName(); } });
  keepFocus(Usr.el.cpcs, () => mount(Usr.el.cpcs, h("div", { class: "card sect" }, h("div", { class: "sh" }, "Allowed PCs"),
    h("div", { class: "seg", style: { marginBottom: "8px" }, role: "group", "aria-label": "Allowed PCs" },
      h("button", { type: "button", class: cx("segb", p.mode === "any" && "on"), "aria-pressed": p.mode === "any", "data-fk": "p-any", onclick: () => { p.mode = "any"; usrTouch("pcs"); } }, "Any PC"),
      h("button", { type: "button", class: cx("segb", p.mode === "only" && "on"), "aria-pressed": p.mode === "only", "data-fk": "p-only", onclick: () => { p.mode = "only"; usrTouch("pcs"); } }, "Only these PCs")),
    p.mode === "only" ? [
      rows.length ? rows.map(([key, info]) => chkRow(isOn(key, info), info.name, (v) => {
        if (info.id) {
          p.ids = p.ids.filter((x) => x.id !== info.id); p.list = p.list.filter((x) => pcKey(x) !== pcKey(info.name));
          if (v) p.ids.push({ id: info.id, name: info.name });
        } else { p.list = p.list.filter((x) => pcKey(x) !== key); if (v) p.list.push(info.name); }
        usrTouch();
      }, { tight: true, sub: info.sub, fk: "p-" + key })) : null,
      h("div", { style: { display: "flex", gap: "8px", margin: "8px 0 2px", alignItems: "center" } }, nameIn, h("button", { type: "button", class: "wbtn", onclick: addName }, "Add")),
      h("p", { class: "note", style: { marginTop: "6px" } }, byId ? "A PC is recognised by its ID, which comes from the PC's hardware, so renaming a PC or setting it up again does not lose its place. A PC that has not reported an ID yet, or was added by name, is matched by its name. A PC name can be changed by the person using it."
        : "PC names come from the PC itself, so this stops mistakes and casual misuse, not a determined attacker."),
    ] : h("div", { class: "muted" }, "They can sign in from any PC."))));
}

/* ───────── copy, paste and devices ───────── */
function usrDrawCopy() {
  const saved = usrSrvSaved();
  const w = Usr.work, rd = (saved && saved.redirection) || { copyOut: 5, pasteIn: 5, drives: true, printers: true };
  const clipSel = (label, key, def, fk) => {
    const opts = [["", "Same as everyone (" + clipLabel(def) + ")"]].concat(CLIP_LEVELS);
    return h("div", { class: "dtl" }, h("span", null, label), selectEl(opts, w[key] === null || w[key] === undefined ? "" : w[key], (v) => { w[key] = v === "" ? null : +v; usrTouch(); }, { "aria-label": label, "data-fk": fk, disabled: usrOverridden("clipboard") }));
  };
  const status = (on, what) => (usrOverridden(what) ? pill("Controlled by domain policy", "blu") : pill(on ? "On for everyone" : "Off for everyone", on ? "grn" : "gry"));
  keepFocus(Usr.el.ccopy, () => mount(Usr.el.ccopy, h("div", { class: "card sect" }, h("div", { class: "sh" }, "Copy, paste and devices"),
    h("div", { class: "dt" },
      clipSel("Copy from the server to their PC", "copyOut", rd.copyOut, "c-out"),
      clipSel("Paste from their PC into the server", "pasteIn", rd.pasteIn, "c-in"),
      h("div", { class: "dtt" }, h("span", null, "Their PC's drives (copy files from their PC)"), status(rd.drives, "drives")),
      h("div", { class: "dtt" }, h("span", null, "Their printers"), status(rd.printers, "printers"))),
    h("p", { class: "note", style: { marginTop: "8px" } }, "Windows can switch drives and printers only for the whole server. Change them under ",
      h("button", { type: "button", class: "lnk", onclick: () => { const e = $("#for-everyone"); if (e) e.scrollIntoView({ behavior: "smooth", block: "start" }); } }, "For everyone on this server"), ". ",
      Usr.data && Usr.data.clipboardDirections === false ? "This server can only turn copy and paste fully on or off, so “Off” here also stops the other direction." : ""))));
}

/* ───────── 2.6: sharing (files, printing, copy and paste) of this person ───────── */
const SHARE_CLIPBOARD = [["on", "On"], ["text", "Text only (no files)"], ["off", "Off"]];
const SHARE_ONOFF = [["on", "On"], ["off", "Off"]];
const shareClipLabel = (v) => (v === "text" ? "Text only" : v === "off" ? "Off" : "On");
/** The person's share part in one shape: { transfer: true|false|null, print: true|false|null, clipboard: "on"|"text"|"off"|null }. */
function shareNorm(sh) {
  const o = isObj(sh) ? sh : {};
  const onoff = (v) => (v === true || v === false ? v : null);
  return { transfer: onoff(o.transfer), print: onoff(o.print), clipboard: ["on", "text", "off"].includes(o.clipboard) ? o.clipboard : null };
}
/** What is posted: the parts that are set, or null when the person follows every default. */
function shareWire(sh) {
  const n = shareNorm(sh);
  const out = {};
  if (n.transfer !== null) out.transfer = n.transfer;
  if (n.print !== null) out.print = n.print;
  if (n.clipboard !== null) out.clipboard = n.clipboard;
  return Object.keys(out).length ? out : null;
}
/** The server's defaults as the Sharing card shows them: from /api/rules (drives, printers, the copy/paste levels), the same source as "For everyone". */
function shareDefaults() {
  const saved = usrSrvSaved(), rd = (saved && saved.redirection) || { copyOut: 5, pasteIn: 5, drives: true, printers: true };
  const off = rd.copyOut === 0 && rd.pasteIn === 0, on = rd.copyOut >= 5 && rd.pasteIn >= 5;
  return { transfer: rd.drives !== false, print: rd.printers !== false, clipboard: off ? "off" : on ? "on" : "text" };
}
function usrDrawShare() {
  const w = Usr.work, host = Usr.el.cshare; if (!host) return;
  if (old26()) {
    mount(host, h("div", { class: "card sect", id: "share-card" }, h("div", { class: "sh" }, "Sharing"), h("p", { id: "share-old", class: "muted", style: { margin: "0" } }, UPDATE26_TEXT)));
    return;
  }
  const d = shareDefaults(), sh = w.share, who = (usrAcct(Usr.cur) || { user: "this person" }).user;
  const textOk = !(Usr.data && Usr.data.clipboardDirections === false);
  const onoffSel = (label, key, def, fk, hint) => {
    const opts = [["", "Same as everyone (" + (def ? "On" : "Off") + ")"]].concat(SHARE_ONOFF);
    return h("div", { class: "dtl" }, h("span", null, label, h("span", { class: "muted", style: { display: "block", fontSize: "12px" } }, hint)),
      selectEl(opts, sh[key] === null ? "" : (sh[key] ? "on" : "off"), (v) => { sh[key] = v === "" ? null : v === "on"; usrTouch("share"); }, { "aria-label": label, "data-fk": fk }));
  };
  const clipOpts = [["", "Same as everyone (" + shareClipLabel(d.clipboard) + ")"]].concat(SHARE_CLIPBOARD);
  const eff = { transfer: sh.transfer === null ? d.transfer : sh.transfer, print: sh.print === null ? d.print : sh.print, clipboard: sh.clipboard === null ? d.clipboard : sh.clipboard };
  keepFocus(host, () => mount(host, h("div", { class: "card sect", id: "share-card" }, h("div", { class: "sh" }, "Sharing"),
    h("div", { class: "dt" },
      onoffSel("Files from their PC", "transfer", d.transfer, "sh-files", "Their PC's transfer folder shows on the server as “My PC”."),
      onoffSel("Their printers", "print", d.print, "sh-print", "Print from the server to a printer at their PC."),
      h("div", { class: "dtl" }, h("span", null, "Copy and paste", h("span", { class: "muted", style: { display: "block", fontSize: "12px" } }, "Text only lets them copy text and pictures, but not files.")),
        selectEl(clipOpts, sh.clipboard === null ? "" : sh.clipboard, (v) => { sh.clipboard = v === "" ? null : v; usrTouch("share"); }, { "aria-label": "Copy and paste", "data-fk": "sh-clip" }))),
    h("p", { class: "note", id: "share-sum", style: { marginTop: "8px" } }, who + " gets: files " + (eff.transfer ? "on" : "off") + ", printers " + (eff.print ? "on" : "off") + ", copy and paste " + shareClipLabel(eff.clipboard).toLowerCase() + ". "
      + "The defaults for everyone are under Details → Sharing defaults. A choice here is kept on the server and wins over the copy and paste levels above."
      + (textOk ? "" : " This server cannot keep files out while letting text through, so Text only counts as On here.")))));
}

/* ───────── program limits of this person ───────── */
function usrDrawLimits() {
  const w = Usr.work, host = Usr.el.climits;
  const lim = ((usrSrvSaved() || {}).limits || []).filter((l) => l.exe);
  host.hidden = !lim.length;
  if (!lim.length) { mount(host); return; }
  keepFocus(host, () => mount(host, h("div", { class: "card sect" }, h("div", { class: "sh" }, "Program limits for this person"),
    lim.map((l, i) => {
      const cur = w.apps[l.exe] === undefined ? "" : w.apps[l.exe];
      const opts = [["", "Same as everyone (" + (l.perUser === 0 ? "No limit" : limitLabel(l.perUser)) + ")"]].concat(APP_LIMITS);
      return h("div", { class: "frow two-col", style: i ? { borderTop: "1px solid var(--line2)" } : null },
        h("span", { class: "fcol" }, h("span", { class: "fn1" }, l.label || l.exe), h("span", { class: "fn2 mono" }, l.exe)),
        selectEl(opts, cur, (v) => { if (v === "") delete w.apps[l.exe]; else w.apps[l.exe] = +v; usrTouch(); }, { "aria-label": (l.label || l.exe) + " for " + (usrAcct(Usr.cur) || { user: "this person" }).user, "data-fk": "lim-" + i }));
    }))));
}

/* ───────── the save bar ───────── */
function usrDrawBar() {
  const bar = Usr.el.bar; if (!bar || !Usr.work) return;
  const a = usrAcct(Usr.cur); if (!a) return;
  const dirty = usrDirty();
  const text = dirty ? "You have unsaved changes." : Usr.note || "Changes apply the next time " + a.user + " signs in.";
  keepFocus(bar, () => mount(bar, h("span", { class: "sbt", role: "status" }, text),
    h("div", { class: "sbb" },
      !dirty && Usr.offerSignOut ? h("button", { type: "button", class: "wbtn", "data-fk": "b-out", onclick: usrSignOutNow }, "Sign out now") : null,
      h("button", { type: "button", class: "wbtn", "data-fk": "b-discard", disabled: !dirty || Usr.saving, onclick: usrDiscard }, "Discard"),
      h("button", { type: "button", class: "wbtn pri", "data-fk": "b-save", disabled: !dirty || Usr.saving, onclick: () => usrSave(false) }, Usr.saving ? "Saving…" : "Save changes"))));
}
function usrDiscard() { Usr.work = normRule(JSON.parse(Usr.base)); Usr.note = ""; Usr.offerSignOut = false; usrDrawAll(); say(""); }

/** Problems with what was entered, in words; "" when it can be saved. */
function usrCheck(w) {
  if (w.hours.on) {
    if (!w.hours.days.some(Boolean)) return "Choose at least one day for the working hours.";
    if (!(w.hours.from < w.hours.to)) return "“Until” must be later than “From”.";
  }
  for (const f of w.folders) if (f.access === "rw" && f.quotaMb !== undefined && f.quotaMb !== 0 && !(Number.isInteger(f.quotaMb) && f.quotaMb >= 1 && f.quotaMb <= QUOTA_MAX_MB)) return "The disk quota of " + f.name + " must be between 1 MB and 10,000,000 MB.";
  if (w.pcs.mode === "only" && !w.pcs.list.length && !(w.pcs.ids || []).length) return "Choose at least one PC, or choose Any PC.";
  return "";
}
function usrWire(w) {
  const r = clone(w);
  const apps = {}; for (const k in r.apps) if (typeof r.apps[k] === "number") apps[k] = r.apps[k];
  r.apps = apps;
  { const a = usrAcct(Usr.cur), had = !!(a && a.rule && a.rule.pcs && Array.isArray(a.rule.pcs.ids) && a.rule.pcs.ids.length);
    if (old21() || (!r.pcs.ids.length && !had)) delete r.pcs.ids; }
  if (r.openAtSignIn && !r.tiles.includes(r.openAtSignIn)) r.openAtSignIn = "";
  for (const f of r.folders) {
    if (old22()) delete f.quotaMb;
    else if (f.access !== "rw" && f.quotaMb !== undefined) f.quotaMb = 0;
  }
  if (old23()) delete r.network; else r.network = r.network === true;
  if (old26()) delete r.share; else r.share = shareWire(r.share);   // 2.6: null when the person follows every default
  return r;
}
/** Saves the person in the editor. With rethrow, a failure is thrown (for a dialog) instead of shown at the bottom. */
async function usrSave(rethrow) {
  const a = usrAcct(Usr.cur), w = Usr.work; if (!a || !w) return false;
  const problem = usrCheck(w);
  if (problem) { if (rethrow) throw new Error(problem); say(problem, "err"); return false; }
  Usr.saving = true; usrDrawBar();
  const before = JSON.parse(Usr.base);
  try {
    const r = await M.post("/api/account", { account: a.account, rule: usrWire(w) });
    const i = usrAccounts().findIndex((x) => x.id === a.id);
    const acc = r && r.account ? r.account : Object.assign({}, a, { rule: usrWire(w) });
    if (i >= 0) Usr.data.accounts[i] = acc;
    Usr.work = normRule(acc.rule, acc); Usr.base = JSON.stringify(Usr.work);
    const touched = wsSig(normRule(before)) !== wsSig(Usr.work);
    const lv = usrLive(acc);
    Usr.offerSignOut = lv.now && touched;
    Usr.note = touched
      ? (lv.now ? "Saved. " + acc.user + " is signed in. The change applies when they sign in again." : "Saved. " + acc.user + " sees the change the next time they sign in.")
      : "Saved. " + acc.user + " gets the change within a few seconds, or at the next sign-in.";
    say("Saved.");
    return true;
  } catch (e) {
    if (rethrow) throw e;
    sayErr(e); return false;
  } finally { Usr.saving = false; if (usrAlive()) { usrDrawAll(); } }
}
async function usrSignOutNow() {
  const a = usrAcct(Usr.cur); if (!a) return;
  const lv = usrLive(a); if (!lv.now) { Usr.offerSignOut = false; usrDrawBar(); return; }
  try {
    const r = await M.post("/api/session", { action: "signout", sessionId: lv.sessionId, user: a.user, reason: "access" });
    say((r && r.message) || a.user + " gets a 60-second warning, then is signed out.");
    Usr.offerSignOut = false; usrDrawBar();
    setTimeout(() => loadLive(true), 1500);
  } catch (e) { sayErr(e); }
}
async function usrReset() {
  const a = usrAcct(Usr.cur); if (!a) return;
  const yes = await confirmBox({ title: "Reset " + a.user + " to the defaults?", text: "They go back to the full desktop with no limits: no workspace, no folders, no working hours and no allowed-PC list. Their sign-in history is not touched.", okText: "Reset", danger: true });
  if (!yes) return;
  try {
    await M.post("/api/account", { account: a.account, remove: true });
    say(a.user + " was reset to the defaults.");
    Usr.work = null; Usr.base = "";
    await usrLoad(true);
  } catch (e) { sayErr(e); }
}

/* ───────── adding a person ───────── */
function usrAdd() {
  const inp = h("input", { id: "d-acc", class: "in", placeholder: (usrDomain().joined && usrDomain().name ? usrDomain().name : "SERVER") + "\\priya", autocomplete: "off", spellcheck: "false", maxlength: 120 });
  const sugHost = h("div", { class: "sugs" }, skel(2));
  const body = h("div", null, h("label", { class: "lbl", for: "d-acc" }, "Windows account"), inp,
    h("div", { class: "std", style: { marginTop: "6px", color: "var(--muted)" } }, "It starts as an SI Remote workspace with no apps and no folders. You choose what it can use next."),
    h("div", { class: "lbl", style: { marginTop: "14px" } }, "People SI Remote already knows about"), sugHost,
    h("p", { class: "note", style: { margin: "10px 0 0" } }, "Type DOMAIN\\name for a domain account, or just the name for an account on this server. SI Remote never lists your whole directory."));
  const dlg = openDialog({
    title: "Add a person", okText: "Add person", enterOk: true, body,
    onOk: async () => {
      const name = inp.value.trim(); if (!name) throw new Error("Enter the Windows account.");
      const r = await M.post("/api/account", { account: name, create: true });
      const acc = r && r.account; if (!acc) throw new Error("The account could not be added.");
      const i = usrAccounts().findIndex((x) => x.id === acc.id);
      if (i >= 0) Usr.data.accounts[i] = acc; else Usr.data.accounts.push(acc);
      usrSelectPerson(acc.id, true); usrDrawAll();
      say(acc.user + " was added as an SI Remote workspace with no apps and no folders. Choose what they can use.");
    },
  });
  dlg.enable(false);
  inp.addEventListener("input", () => dlg.enable(inp.value.trim().length > 0));
  M.get("/api/accounts", { suggest: 1 }).then((d) => {
    if (!dlg.isOpen()) return;
    const have = new Set(usrAccounts().map((a) => a.account.toLowerCase()));
    const list = ((d && d.suggestions) || []).filter((s) => !have.has(String(s.account).toLowerCase()));
    mount(sugHost, list.length ? list.map((s) => h("button", { type: "button", class: "sug", onclick: () => { inp.value = s.account; dlg.enable(true); inp.focus(); } },
      h("span", { class: "un" }, h("span", { class: "un1 mono" }, s.account), h("span", { class: "un2" }, s.why)), pill(s.tag, "gry"))) : h("div", { class: "empty" }, "No other people found yet."));
  }).catch((e) => { if (dlg.isOpen()) mount(sugHost, h("div", { class: "empty" }, errText(e))); });
}

/* ───────── adding a program to the workspace ───────── */
function guessIni(name) {
  const w = String(name || "").trim().split(/[\s._-]+/).filter(Boolean);
  if (!w.length) return "Ap";
  return w.length > 1 ? (w[0][0] + w[1][0]).toUpperCase() : (w[0][0].toUpperCase() + (w[0][1] || "").toLowerCase());
}
async function usrSaveCatalog(catalog) {
  const ws = Usr.data.workspace;
  await M.post("/api/settings", { workspace: { company: ws.company || "", showNotice: ws.showNotice !== false, catalog } });
  ws.catalog = catalog;
}
function usrAddProgram() {
  if (!Usr.work) return;
  const q = h("input", { class: "search plain", placeholder: "Search programs", "aria-label": "Search programs", style: { width: "100%" } });
  const listHost = h("div", { class: "sugs", style: { maxHeight: "260px" } }, skel(3));
  const offered = h("div");
  let apps = null;
  const draw = () => {
    const have = usrCatalog(), ids = new Set(have.map((c) => c.id)), paths = new Set(have.map((c) => String(c.path).toLowerCase()));
    const term = q.value.trim().toLowerCase();
    if (apps) {
      const rows = apps.filter((a) => !term || (a.name + " " + a.path).toLowerCase().includes(term)).slice(0, 80);
      mount(listHost, rows.length ? rows.map((a) => {
        const already = paths.has(String(a.path).toLowerCase());
        return h("div", { class: "sug", style: { cursor: "default" } }, h("span", { class: "un" }, h("span", { class: "un1" }, a.name), h("span", { class: "un2 mono", title: a.path }, a.path)),
          already ? pill("Offered", "gry") : h("button", { type: "button", class: "wbtn sm", onclick: () => add(a) }, "Add"));
      }) : h("div", { class: "empty" }, apps.length ? "No program matches." : "No programs were found on this server."));
    }
    mount(offered, have.length ? [h("div", { class: "lbl", style: { margin: "14px 0 6px" } }, "Offered in workspaces"),
      h("div", { class: "sugs" }, have.map((c) => h("div", { class: "sug", style: { cursor: "default" } }, h("span", { class: "un" }, h("span", { class: "un1" }, c.name), h("span", { class: "un2 mono", title: c.path }, c.path)),
        h("button", { type: "button", class: "wbtn sm line", onclick: () => remove(c) }, "Remove"))))] : null);
    void ids;
  };
  const add = async (a) => {
    dlg.error("");
    try {
      const have = usrCatalog();
      if (have.length >= 40) throw new Error("Up to 40 programs can be offered.");
      let id = String(a.id || a.name || "app").toLowerCase().replace(/[^a-z0-9_-]+/g, "-").replace(/^-+|-+$/g, "").slice(0, 24) || "app";
      const used = new Set(have.map((c) => c.id));
      for (let n = 2; used.has(id); n++) id = id.slice(0, 20) + "-" + n;
      await usrSaveCatalog(have.concat([{ id, name: String(a.name).slice(0, 40), path: a.path, args: String(a.args || "").slice(0, 200), ini: a.ini || guessIni(a.name) }]));
      if (Usr.work && Usr.work.mode === "workspace" && Usr.work.tiles.length < 40) usrSetTile(id, true);
      say(a.name + " was added. It is turned on for " + (usrAcct(Usr.cur) || { user: "this person" }).user + "; save to keep that.");
      usrDrawApps(); usrDrawList(); usrDrawBar(); draw();
    } catch (e) { dlg.error(errText(e)); }
  };
  const remove = async (c) => {
    dlg.error("");
    if (usrDirty()) { dlg.error("Save or discard your changes first, then remove the program."); return; }
    try {
      await usrSaveCatalog(usrCatalog().filter((x) => x.id !== c.id));
      for (const a of usrAccounts()) { if (!a.rule) continue; a.rule.tiles = (a.rule.tiles || []).filter((t) => t !== c.id); if (a.rule.openAtSignIn === c.id) a.rule.openAtSignIn = ""; }
      usrSelectPerson(Usr.cur, true); usrDrawAll();
      say(c.name + " is no longer offered.");
      draw();
    } catch (e) { dlg.error(errText(e)); }
  };
  const dlg = openDialog({ title: "Add a program", wide: true, okText: "Done", noCancel: true,
    body: h("div", null, h("label", { class: "lbl", for: "d-q" }, "Programs on this server"), q, listHost,
      h("p", { class: "note", style: { margin: "6px 0 0" } }, "Programs come from the Start menu. If one is missing, make sure it has a Start menu shortcut on the server."), offered) });
  q.id = "d-q";
  q.addEventListener("input", debounce(draw, 100));
  draw();
  M.get("/api/apps").then((d) => { if (!dlg.isOpen()) return; apps = (d && d.apps) || []; draw(); }).catch((e) => { if (dlg.isOpen()) mount(listHost, h("div", { class: "empty" }, errText(e))); });
}

/* ───────── adding a folder ───────── */
function usrAddFolder() {
  const w = Usr.work; if (!w) return;
  if (w.folders.length >= 8) { say("A person can have up to 8 folders.", "err"); return; }
  const st = { step: 1, path: "", parent: "", drives: [], entries: [], loading: true, error: "", chosen: "", name: "", letter: "", access: "rw", realLetters: new Set() };
  const body = h("div");
  const free = () => { const used = new Set(w.folders.map((f) => f.letter)); const a = []; for (let c = 90; c >= 68; c--) { const L = String.fromCharCode(c); if (!used.has(L) && !st.realLetters.has(L)) a.push(L); } return a; };
  const browse = async (path) => {
    st.loading = true; st.error = ""; draw();
    const ok = ticket("browse");
    try {
      const d = await M.get("/api/browse", { path });
      if (!ok() || !dlg.isOpen()) return;
      st.path = d.path || ""; st.parent = d.parent || ""; st.entries = d.entries || []; st.drives = d.drives || st.drives;
      for (const dr of st.drives) { const m = /^([A-Za-z]):/.exec(dr.path || ""); if (m) st.realLetters.add(m[1].toUpperCase()); }
      st.loading = false; draw();
    } catch (e) { if (!ok() || !dlg.isOpen()) return; st.loading = false; st.error = errText(e); draw(); }
  };
  const draw = () => {
    if (!dlg.isOpen()) return;
    if (st.step === 1) {
      dlg.setOk("Use this folder"); dlg.enable(!!st.path && !st.loading);
      const items = st.path ? st.entries.map((e) => ({ label: e.name, path: e.path, icon: "folder" })) : st.drives.map((d) => ({ label: d.path + (d.label ? "  " + d.label : ""), path: d.path, icon: "pc" }));
      mount(body,
        h("div", { style: { display: "flex", alignItems: "center", gap: "8px", marginBottom: "8px" } },
          h("button", { type: "button", class: "wbtn sm", disabled: !st.path || st.loading, onclick: () => browse(st.path ? st.parent : "") }, "Up"),
          h("span", { class: "mono", style: { minWidth: "0", overflow: "hidden", textOverflow: "ellipsis", whiteSpace: "nowrap" }, title: st.path }, st.path || "Drives on this server")),
        st.error ? h("div", { class: "hint2 bad", style: { margin: "0 0 8px" } }, st.error) : null,
        h("div", { class: "sugs", style: { maxHeight: "280px" } }, st.loading ? skel(3) : items.length ? items.map((it) => h("button", { type: "button", class: "sug", onclick: () => browse(it.path) },
          h("span", { style: { display: "flex", alignItems: "center", gap: "8px", minWidth: "0" } }, icon(it.icon, 16), h("span", { class: "un1", style: { minWidth: "0" } }, it.label)))) : h("div", { class: "empty" }, "This folder has no folders inside it.")),
        h("p", { class: "note", style: { margin: "8px 0 0" } }, "Open the folder you want to share, then choose Use this folder."));
    } else {
      dlg.setOk("Add folder"); dlg.enable(true);
      const nameIn = h("input", { class: "in", value: st.name, maxlength: 40, "aria-label": "Name", oninput: () => { st.name = nameIn.value; } });
      mount(body,
        h("div", { class: "kvr", style: { padding: "0 0 10px", border: "0" } }, h("span", { class: "kk" }, "Folder"), h("span", { class: "mono" }, st.chosen)),
        h("div", { class: "dt" },
          h("div", { class: "dtl" }, h("span", null, "Name shown to the user"), nameIn),
          h("div", { class: "dtl" }, h("span", null, "Drive letter"), selectEl(free().map((l) => [l, l + ":"]), st.letter, (v) => { st.letter = v; }, { "aria-label": "Drive letter" })),
          h("div", { class: "dtl" }, h("span", null, "Access"), selectEl([["rw", "Read and write"], ["ro", "Read only"]], st.access, (v) => { st.access = v; }, { "aria-label": "Access" }))),
        h("p", { class: "note", style: { margin: "10px 0 0" } }, h("button", { type: "button", class: "lnk", onclick: () => { st.step = 1; draw(); } }, "Choose a different folder")));
    }
  };
  const dlg = openDialog({ title: "Add a folder", okText: "Use this folder", body,
    onOk: () => {
      if (st.step === 1) {
        if (!st.path) throw new Error("Open a folder first.");
        st.chosen = st.path; st.name = st.path.replace(/[\\/]+$/, "").split(/[\\/]/).pop() || st.path; st.name = st.name.slice(0, 40);
        const f = free(); if (!f.length) throw new Error("No free drive letters are left.");
        st.letter = f[0]; st.step = 2; draw(); return false;
      }
      const name = st.name.trim(); if (!name) throw new Error("Enter a name for the folder.");
      if (!st.letter) throw new Error("Choose a drive letter.");
      w.folders.push({ name, path: st.chosen, letter: st.letter, access: st.access });
      usrTouch("folders");
    } });
  draw();
  browse("");
}

/* ───────── 2.6 (ADMIN): everyone at once — POST /api/accounts/bulk {action, scope:"all"} (the main administrator; a 2.6 monitor) ───────── */
function usrBulkButtons() {
  const old = old26();
  const blocked = usrAccounts().filter((a) => a.rule && a.rule.blocked).length;
  return h("div", { class: "ubulk", title: old ? UPDATE26_TEXT : null },
    h("button", { type: "button", class: "wbtn dng", "data-fk": "u-disable-all", disabled: old || Usr.bulkBusy, onclick: () => usrBulk("disable") }, "Disable all users…"),
    h("button", { type: "button", class: "wbtn", "data-fk": "u-enable-all", disabled: old || Usr.bulkBusy, onclick: () => usrBulk("enable") }, blocked ? "Enable all (" + blocked + ")" : "Enable all"));
}
async function usrBulk(action) {
  const label = curServer().label;
  const yes = action === "disable"
    ? await confirmBox({ title: "Disable all users of " + label + "?", danger: true, okText: "Disable all users",
      text: ["Everyone is signed out within seconds and cannot sign in until you choose Enable all. Administrators are left alone, and so is anyone SI Remote cannot check.", "Unsaved work is lost."] })
    : await confirmBox({ title: "Enable all users of " + label + "?", okText: "Enable all", text: "Everyone who was disabled can sign in again. Their other settings stay as they are." });
  if (!yes) return;
  Usr.bulkBusy = true; usrBuildHeaderButtons();
  try {
    const r = await M.post("/api/accounts/bulk", { action, scope: "all" });
    say((r && r.message) || "Done.");
    usrLoad(true);
  } catch (e) { say(sentence26(e), "err"); }
  finally { Usr.bulkBusy = false; usrBuildHeaderButtons(); }
}
function usrBuildHeaderButtons() {
  const el = Usr.pg && Usr.pg.querySelector(".ubulk"); if (!el) return;
  el.replaceWith(usrBulkButtons());
}
