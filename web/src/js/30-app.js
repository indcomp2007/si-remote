/* ───────────────────────── the window: header, server list, tabs, routing, refresh ───────────────────────── */
const S = {
  me: null, role: "",
  servers: [], pending: [], setups: [],
  view: "servers",            // servers | console
  cview: "servers",           // inside the console: servers | devices | activity
  sub: "", tab: "dashboard",
  d: null, detailP: null,     // the cloud service's detail of the open server: { server, role, admins, pcs, audit }
  live: null, liveAt: 0, liveErr: null,
  gen: 0,                     // changes whenever another server is opened; late answers for an older one are dropped
  single: null,               // own/local: { label, computer, version }
  tryOffline: 0,
  filterServers: "",
};
const UI = {};                // elements of the server view
const TABS = {};              // tab modules register themselves here

const TAB_LIST = [
  { id: "dashboard", label: "Dashboard", mon: true },
  { id: "programs", label: "Memory by program", mon: true, multi: true },   // 2.9 (42-programs.js)
  { id: "network", label: "Network", mon: true, net: true },
  { id: "pcs", label: "PCs", multi: true },
  { id: "users", label: "Users & access", mon: true },
  { id: "defaults", label: "Default access settings", mon: true },
  { id: "winusers", label: "Windows users", mon: true },
  { id: "browser", label: "Browser history", mon: true, multi: true },   // 2.9 (43-browser.js)
  { id: "security", label: "Security", mon: true },
  { id: "backup", label: "Backup", mon: true, sup: true },
  { id: "key", label: "Client key", multi: true },
  { id: "admins", label: "Admins", multi: true },
  { id: "activity", label: "Activity", multi: true },
  { id: "details", label: "Details" },
];
/** The Network page is for the main administrator only, and only on a server where it was switched on (the server says so in its live numbers). Backup is for the main administrator too. */
const tabsFor = () => TAB_LIST.filter((t) => (MULTI || !t.multi) && (!t.sup || isSuper()) && (!t.net || (isSuper() && !!S.live && S.live.network === true)));
/** A link to the Network page may be followed before the live numbers have arrived; the page then waits for them and goes to the Dashboard if the page is off. */
const isTab = (id) => (MULTI && id === "home") || tabsFor().some((t) => t.id === id) || (id === "network" && isSuper() && !S.live);
/** 2.8: a server opens on its home of section tiles (32-home.js); the server's own window keeps the Dashboard first. */
const FIRST_TAB = () => (MULTI ? "home" : "dashboard");

/**
 * May change everything this page shows for the open server. The main administrator (role "super") everywhere; 2.5: also whoever opened the
 * server's own window (mode "local"): a Windows administrator of that server, signed in as its admin, who owns the machine anyway. The monitor
 * applies the same rule (Caller.Main) and says so in /api/live as `main`. Nothing of the cloud service is on the page in that mode, so this
 * reaches monitor-level cards only (ransomware shield, program block, smooth display, wrong-password guard, one session per person, backups, seats …).
 */
const isSuper = () => MODE === "local" || S.role === "super" || (S.d && S.d.role === "super") || (S.me && S.me.role === "super") || !!(S.live && S.live.main === true);
/** Only the browser console may show where a server can be reached; the apps never do. */
const mayShowAddress = () => MODE === "console" && isSuper();

/* ───────────────────────── the open server ───────────────────────── */
function curServer() {
  if (!MULTI) {
    const l = S.live || {};
    return Object.assign({ sub: "", label: l.label || (S.single && S.single.label) || "This server", computer: (S.single && S.single.computer) || "", version: l.version || VERSION,
      hasMonitor: true, relay: true, legacy: false, needs16: false, lastSeen: S.liveAt || Date.now(), stats: null }, S.single || {});
  }
  const fromList = S.servers.find((s) => s.sub === S.sub);
  const fromDetail = S.d && S.d.server && S.d.server.sub === S.sub ? S.d.server : null;
  return fromDetail ? Object.assign({}, fromList || {}, fromDetail) : fromList || null;
}
const isOffline = (s) => !!s && MULTI && (!s.lastSeen || Date.now() - s.lastSeen > 15 * 60000);
function srvState(s) {
  if (!s) return { text: "", cls: "", pill: "gry" };
  if (s.legacy) return { text: "Old version", cls: "old", pill: "amb" };
  if (isOffline(s)) return { text: "Offline", cls: "off", pill: "red" };
  return { text: "Online", cls: "", pill: "grn" };
}
/** 2.5: how a server's PCs reach it, from the `link.mode` field of the /servers rows: Direct, or the hosted link (also every server older than 2.0). */
function linkKind(s) { return s && s.link && s.link.mode === "direct" ? { text: "Direct", cls: "dir", hosted: false } : { text: "Hosted", cls: "hos", hosted: true }; }
/** The small Direct / Hosted tag; shown after the status in the server list and in the Link column of the console. */
function linkTag(s) { const k = linkKind(s); return h("span", { class: cx("ltag", k.cls), title: k.hosted ? "PCs connect through the hosted link" : "PCs connect straight to this server" }, k.text); }
/** Can this server's usage monitor be asked for things? "ok", or the reason it cannot. */
function monState(s) {
  if (!MULTI) return "ok";
  if (!s) return "none";
  if (s.legacy) return "legacy";
  if (!s.hasMonitor) return "none";
  if (s.needs16 || (s.version && versionLess(s.version, "1.5"))) return "old";
  if (!s.version) return "wait";
  return "ok";
}
/** A monitor of version 1.5 answers the questions the 1.5 dashboard asked (live numbers, load, people, sign-ins) and nothing newer. */
const oldMonitor = (s) => !!s && MULTI && !s.legacy && !!s.hasMonitor && !!s.version && versionLess(s.version, "1.6") && !versionLess(s.version, "1.5");
/** Pages and cards that need the 1.9 monitor say so instead of showing an error. */
const UPDATE19_TEXT = "Update this server to 1.9 to use this.";
const old19 = () => { const s = curServer(); return !!s && !!s.version && versionLess(s.version, "1.9"); };
const need19Card = () => infoCard("This server needs an update", UPDATE19_TEXT);
/** 2.1: the security cards, the PC identity and the smooth-display switch need a 2.1 monitor. */
const UPDATE21_TEXT = "Update this server to 2.1 to use this.";
const old21 = () => { const s = curServer(); return !!s && !!s.version && versionLess(s.version, "2.1"); };
const miss21 = (e) => !!e && (e.status === 404 || e.status === 409);
/** The words for a failed 2.1 request: a server that is too old (or does not know the route) is asked to update. */
const sentence21 = (e) => (miss21(e) ? (e.status === 409 && /Update it to 2\.1/.test(e.message || "") ? e.message : UPDATE21_TEXT) : errText(e));
/** 2.2: disk quota needs a 2.2 monitor. */
const UPDATE22_TEXT = "Update this server to 2.2 to use this.";
const old22 = () => { const s = curServer(); return !!s && !!s.version && versionLess(s.version, "2.2"); };
const sentence22 = (e) => (miss21(e) ? (e.status === 409 && /Update it to 2\.2/.test(e.message || "") ? e.message : UPDATE22_TEXT) : errText(e));
/** 2.3: wrong-password protection per PC and per person, and network access per person need a 2.3 monitor. */
const UPDATE23_TEXT = "Update this server to 2.3 to use this.";
const old23 = () => { const s = curServer(); return !!s && !!s.version && versionLess(s.version, "2.3"); };
const sentence23 = (e) => (miss21(e) ? (e.status === 409 && /Update it to 2\.3/.test(e.message || "") ? e.message : UPDATE23_TEXT) : errText(e));
/** 2.6: published apps (RAPP) need a 2.6 monitor. */
const UPDATE26_TEXT = "Update this server to 2.6 to use this.";
const old26 = () => { const s = curServer(); return !!s && !!s.version && versionLess(s.version, "2.6"); };
const sentence26 = (e) => (miss21(e) ? (e.status === 409 && /Update it to 2\.6/.test(e.message || "") ? e.message : UPDATE26_TEXT) : errText(e));

/* ───── 2.2: the hotkey of the PC program (same rules as HotkeySpec in the PC program and validHotkey in the cloud service) ───── */
const HOTKEY_DEFAULT = "Ctrl+Alt+Q";
const HOTKEY_ERROR = "Use Ctrl or Alt plus a letter, digit or F1\u2013F12, for example Ctrl+Alt+Q.";
/** The hotkey in its written form (Ctrl, Alt, Shift, Win, then the key), or null when it is not allowed. */
function hotkeyNorm(text) {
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
/** The key of a keyboard event as the hotkey names it ("Q", "5", "F9"), or "" for a key that cannot be used (or a modifier). */
function hotkeyKeyOf(e) {
  const c = String(e.code || "");
  let m;
  if ((m = /^Key([A-Z])$/.exec(c))) return m[1];
  if ((m = /^(?:Digit|Numpad)([0-9])$/.exec(c))) return m[1];
  if (/^F([1-9]|1[0-2])$/.test(c)) return c;
  const k = String(e.key || "");
  if (/^[a-z0-9]$/i.test(k)) return k.toUpperCase();
  if (/^F([1-9]|1[0-2])$/.test(k)) return k;
  return "";
}

/* ───── 2.2: IDs are hidden until asked for ───── */
const IdView = { all: false, rows: new Set() };
const idShown = (key) => IdView.all || IdView.rows.has(key);
/** "ID ••••" with a Show button (or the ID with a Hide button). `key` tells rows apart; `redraw` draws the page part again. `bare`: no "ID " in front. */
function idChip(sid, key, redraw, bare) {
  if (!sid) return null;
  const on = idShown(key), pre = bare ? "" : "ID ";
  const flip = (e) => { e.preventDefault(); e.stopPropagation(); if (IdView.rows.has(key)) IdView.rows.delete(key); else IdView.rows.add(key); redraw(); };
  return h("span", { class: "idc", "data-idkey": key },
    h("span", { class: on ? "idv" : "idh" }, pre + (on ? sid : "\u2022\u2022\u2022\u2022")),
    IdView.all ? null : h("span", { class: "idshow", role: "button", tabindex: "0", "data-fk": "id-" + key, "aria-label": (on ? "Hide" : "Show") + " the ID", "aria-pressed": on,
      onclick: flip, onkeydown: (e) => { if (e.key === "Enter" || e.key === " ") flip(e); } }, on ? "Hide" : "Show"));
}
/** "ABCD-1234" from a 16-character hardware id; "" when it is not one. */
const hwShort = (id) => { const t = String(id || "").toUpperCase(); return /^[0-9A-F]{16}$/.test(t) ? t.slice(0, 4) + "-" + t.slice(4, 8) : ""; };
/** A failed load: a server that does not know the route (404, or the cloud service's 409) gets the update card instead of an error. */
const fail19 = (e, retry) => (e && (e.status === 404 || e.status === 409) ? need19Card() : errCard(e, retry));
/** Can the live numbers be asked for? */
const liveOk = (s) => monState(s) === "ok" || oldMonitor(s);
/** A card explaining why the server's own data cannot be shown, or null when it can. `allowOld`: the tab also works with a 1.5 monitor. */
function monitorGate(allowOld) {
  const s = curServer(), st = monState(s);
  if (st === "ok" || (allowOld && oldMonitor(s))) {
    if (isOffline(s) && Date.now() > S.tryOffline) {
      return infoCard("This server is not reporting",
        "It may be switched off or not connected to the internet. It last reported " + ago(s.lastSeen) + ".",
        h("button", { type: "button", class: "wbtn", onclick: () => { S.tryOffline = Date.now() + 5 * 60000; reloadTab(true); } }, "Try anyway"));
    }
    return null;
  }
  if (st === "legacy") return infoCard("This server uses version 1", "It was set up with the first version of SI Remote, which has no usage monitor. Run the new SI Remote Server on it to see users, the network and security here.");
  if (st === "none") return infoCard("No usage monitor on this server", "Run SI Remote Server on it and choose Update to see users, the network and security here.");
  if (st === "wait") return infoCard("This server has not reported yet", "It can take a few minutes after setup. Try again shortly.");
  return needsUpdateCard();
}
const PCS_OF = () => (S.d && S.d.pcs) || [];

/** 4.9: the versions made current in Console → Program versions, one Download each (super-admins: the same /releases routes). */
async function openDownloads() {
  const body = h("div", null, skel(2));
  openDialog({ title: "Download apps", okText: "Close", noCancel: true, body });
  try {
    const cur = (await W.get("/releases")).current || {};
    const rows = [["user", "UserSetup", "PCs of the people who connect"], ["admin", "AdminSetup", "Solution Infotech admins"], ["localadmin", "LocalAdminSetup", "a client's own admins"], ["server", "ServerSetup", "servers"]]
      .map(([k, name, who]) => h("div", { class: "kvr", "data-kind": k },
        h("span", { class: "k" }, name, h("span", { class: "muted", style: { display: "block", fontWeight: "400", fontSize: "12px" } }, "For " + who)),
        h("span", { class: "v" }, cur[k] ? h("a", { class: "wbtn sm", href: BASE + "/releases/file/" + k + "/" + encodeURIComponent(cur[k]), download: name + "-" + cur[k] + ".exe" }, "Download " + cur[k]) : h("span", { class: "muted" }, "No version is current"))));
    mount(body, rows, h("p", { class: "note", style: { margin: "10px 0 0" } }, "Always the version made current in Console → Program versions."));
  } catch (e) {
    mount(body, h("p", { class: "hint2 bad", style: { margin: "0" } }, errText(e)));
  }
}

/* ───────────────────────── header ───────────────────────── */
function drawHeader() {
  const hd = $("#hd"); if (!hd) return;
  const role = S.role === "super" ? "Super-admin" : orgsOn() ? "Local admin" : "Admin";
  let line;
  if (MULTI) line = [S.me ? S.me.email : "", role, ONLY ? ((S.servers[0] || {}).label || "") : plural(S.servers.length, "server")].filter(Boolean).join("  ·  ");
  else line = [S.me ? S.me.email : "", S.me && S.me.role ? role : "", curServer().label].filter(Boolean).join("  ·  ");
  const btns = [];
  if (MULTI && !ONLY && orgsOn()) {   // 2.8: the organisations (super-admins: all; a local admin: theirs)
    const mine = (S.me.orgs || []);
    btns.push(h("button", { type: "button", class: cx("btn", (S.view === "orgs" || S.view === "org") && "on"), onclick: () => go(isSuper() || mine.length !== 1 ? "#/orgs" : "#/o/" + encodeURIComponent(mine[0].id)) },
      isSuper() || mine.length !== 1 ? "Organisations" : mine[0].name));
  }
  if (MULTI && !ONLY && (isSuper() || !orgsOn() || S.servers.length)) {
    btns.push(h("button", { type: "button", class: cx("btn", S.view === "console" && S.cview === "devices" && "on"), onclick: () => go("#/console/devices") }, "Devices"));
    btns.push(h("button", { type: "button", class: cx("btn", S.view === "console" && S.cview !== "devices" && S.cview !== "care" && "on"), onclick: () => go("#/console") }, "Console"));
  }
  if (MULTI && !ONLY) btns.splice(Math.max(0, btns.length - 1), 0, h("button", { type: "button", class: cx("btn", S.view === "console" && S.cview === "care" && "on"), "data-fk": "hd-care", onclick: () => go("#/console/care") }, "Care"));   // 2.9
  if (MULTI && isSuper()) btns.push(h("button", { type: "button", class: "btn", "data-fk": "hd-dl", onclick: openDownloads }, "Download apps"));   // 4.9
  if (MODE !== "local") btns.push(h("button", { type: "button", class: "btn", onclick: signOut }, "Sign out"));
  mount(hd,
    h("div", { class: "hd-l" },
      h("span", { class: "hd-logo" }, h("img", { src: LOGO_PNG, alt: "Solution Infotech", draggable: "false" })),   // 2.4: the company logo on a white plate
      h("div", { class: "hd-tx" }, h("div", { class: "hd-t" }, APP_LOCAL ? "SI Remote · Local Admin" : "SI Remote · Admin"), h("div", { class: "hd-w" }, line))),
    h("div", { class: "hd-b" }, btns));
}

async function signOut() {
  if (MODE === "console") { location.href = "/signout"; return; }   // 4.7: own sign-in
  if (inHost()) { hostPost("signout"); return; }          // the app asks "Sign out on this PC?" itself, then signs this device out and closes the window
  if (MODE === "portal") { try { await W.post("/logout", {}); } catch { /* the session had already ended */ } }
  sessionEnded = true;
  mount($("#app"), h("div", { class: "gate" }, h("div", { class: "card" }, h("h1", null, "Signed out"),
    h("p", { class: "muted", style: { fontSize: "13.3px" } }, inHost() ? "You can close this window." : "You can close this page."))));
}

/* ───────────────────────── loading the lists ───────────────────────── */
async function loadServers(quiet) {
  const ok = ticket("servers");
  try {
    const [list, pending, setups] = await Promise.all([
      W.get("/servers"),
      S.role === "super" && !ONLY ? W.get("/pending").catch(() => []) : Promise.resolve([]),
      S.role === "super" && !ONLY ? W.get("/setups").catch(() => []) : Promise.resolve([]),
    ]);
    if (!ok()) return;
    S.servers = ONLY ? list.filter((x) => x.sub === ONLY) : list; S.pending = ONLY ? [] : pending; S.setups = ONLY ? [] : setups;
    drawHeader(); drawServerList(); drawTop();
    if (S.view === "console") consoleDraw();
  } catch (e) { if (!quiet) throw e; }
}

function fetchDetail() {
  if (!MULTI || !S.sub) return Promise.resolve(null);
  const gen = S.gen, sub = S.sub;
  const p = W.get("/server/" + encodeURIComponent(sub)).then((d) => {
    if (gen !== S.gen) return null;
    S.d = d;
    const i = S.servers.findIndex((s) => s.sub === sub);
    if (i >= 0) S.servers[i] = Object.assign({}, S.servers[i], d.server);
    drawTop(); drawServerList(); drawTabs();
    const m = TABS[S.tab]; if (m && m.onDetail) m.onDetail();
    return d;
  });
  return p;
}
/** Waits for the cloud service's detail of the open server (PCs, admins, activity). */
function needDetail() { return S.detailP || Promise.resolve(null); }
function reloadDetail() { S.detailP = fetchDetail(); return S.detailP; }

/* ───────────────────────── the server view ───────────────────────── */
function buildServerView() {
  const main = $("#main");
  const left = MULTI && !ONLY ? h("div", { class: "left" },
    h("div", { class: "lh" }, "Servers"),
    h("div", { class: "ls" }, h("input", { class: "in", id: "srvq", placeholder: "Search servers", "aria-label": "Search servers", value: S.filterServers,
      oninput: (e) => { S.filterServers = e.target.value; drawServerList(); } })),
    h("div", { class: "lhd" }, h("span", null, "Server"), h("span", null, "Status"), h("span", { class: "lhl" }, "Link")),
    h("div", { class: "llist", id: "llist" })) : null;
  UI.top = h("div", { class: "top" });
  UI.tabs = h("div", { class: "tabs", role: "tablist", "aria-label": "Sections" });
  UI.content = h("div", { class: "content", id: "content" });
  mount(main, h("div", { class: "body" }, left, h("div", { class: "right" }, UI.top, UI.tabs, UI.content)));
  UI.llist = $("#llist");
  UI.tabs.addEventListener("keydown", (e) => {
    if (e.key !== "ArrowRight" && e.key !== "ArrowLeft") return;
    const ids = secTabs().map((t) => t.id), i = ids.indexOf(S.tab);
    if (i < 0) return;
    const n = ids[(i + (e.key === "ArrowRight" ? 1 : ids.length - 1)) % ids.length];
    go(tabHash(n)); setTimeout(() => { const b = $('[data-tab="' + n + '"]', UI.tabs); if (b) b.focus(); }, 0);
  });
  drawServerList(); drawTop(); drawTabs();
}

/* ───── 2.6: the servers grouped by client (the left list and the console's table) ───── */
/** The groups whose rows are folded away, remembered on this device. The key is the client's name ("" = the servers without a client). */
const Grp = { closed: new Set((() => { try { return JSON.parse(store.get("grp") || "[]"); } catch { return []; } })()) };
const grpKey = (s) => (s && s.client ? String(s.client) : "");
const grpClosed = (key) => Grp.closed.has(key);
function grpToggle(key) {
  if (Grp.closed.has(key)) Grp.closed.delete(key); else Grp.closed.add(key);
  store.set("grp", JSON.stringify([...Grp.closed]));
  drawServerList(); if (S.view === "console") consoleDraw();
}
/** [{ key, client, servers }] in the order shown: named clients A–Z, then the servers without a client. Empty when no server at all has a client (the list stays flat). */
function clientGroups(list) {
  if (!S.servers.some((s) => s.client)) return [];
  const map = new Map();
  for (const s of list) { const k = grpKey(s); if (!map.has(k)) map.set(k, { key: k, client: s.client || null, servers: [] }); map.get(k).servers.push(s); }
  return [...map.values()].sort((a, b) => (a.client === null) - (b.client === null) || String(a.client).localeCompare(String(b.client), undefined, { sensitivity: "base" }));
}
/** The collapsible header of one client in the left list: the fold button with the name and the count, and (main administrator) the actions on all its servers. */
function grpHeader(g, cls) {
  const closed = grpClosed(g.key), name = g.client || "No client";
  return h("div", { class: cx("lgrp", cls, closed && "closed"), "data-grp": g.key },
    h("button", { type: "button", class: "lgb", "aria-expanded": !closed, "aria-label": (closed ? "Show " : "Hide ") + plural(g.servers.length, "server") + " of " + name, "data-fk": "grp-" + g.key, onclick: () => grpToggle(g.key) },
      h("span", { class: "lgc" }, icon("chev", 12, "currentColor", 2.4)), h("span", { class: "lgn", title: name }, name), h("span", { class: "lgk" }, String(g.servers.length))),
    isSuper() && g.client ? clientActions(g) : null);
}

function drawServerList() {
  if (!UI.llist || S.view !== "servers") return;
  const q = S.filterServers.trim().toLowerCase();
  const rows = S.servers.filter((s) => !q || (s.label + " " + (s.computer || "") + " " + (s.client || "")).toLowerCase().includes(q));
  const row = (s, hidden) => {
    const st = srvState(s);
    // 2.5: the client's name under the server's name (muted; hidden on a phone, where the rows are pills)
    return h("button", { type: "button", class: cx("lrow", s.sub === S.sub && "sel", "hasc", hidden && "lhide"), "aria-current": s.sub === S.sub ? "true" : null, onclick: () => go("#/s/" + encodeURIComponent(s.sub) + "/" + (isTab(S.tab) ? S.tab : FIRST_TAB())) },
      h("span", { class: "ln", title: s.label + (s.client ? "  ·  " + s.client : "") }, h("span", { class: "ln1" }, s.label), h("span", { class: "ln2", title: srvVer(s).title, style: srvVer(s).behind ? { color: "#8A5A00" } : null }, [s.client, srvVer(s).text.replace("Server ", "v")].filter(Boolean).join("  ·  "))), h("span", { class: cx("lst", st.cls) }, st.text), linkTag(s), srvFwTag(s));
  };
  // 2.6: grouped by client when any server has one; a search still shows only the matching servers (and only the headers that have some)
  const groups = clientGroups(rows);
  mount(UI.llist, groups.length ? groups.map((g) => [grpHeader(g), g.servers.map((s) => row(s, grpClosed(g.key) && s.sub !== S.sub))]) : rows.map((s) => row(s, false)),
    rows.length ? null : h("div", { class: "empty" }, S.servers.length ? "No server matches." : "No servers yet."));
}

/** 4.10: the SI Remote Server version a server last reported ("unknown" before it reported one); behind = older than the version made current in Program versions. */
function srvVer(s) {
  const v = s && !s.legacy ? String(s.version || "") : "";
  const behind = !!v && !!(s && s.latestServer) && versionLess(v, s.latestServer);
  return { text: "Server " + (v || "version unknown"), behind, title: v ? (behind ? "SI Remote Server " + v + " — " + s.latestServer + " is current; it updates in the night window" : "SI Remote Server " + v) : "This server has not reported its SI Remote Server version yet" };
}
/** 4.10: the version as a small tag; amber when it is behind. */
function srvVerTag(s) {
  const x = srvVer(s);
  return h("span", { class: "sver", title: x.title, style: { fontSize: "11.5px", fontWeight: "500", padding: "1px 6px", borderRadius: "6px", whiteSpace: "nowrap", marginLeft: "6px",
    background: x.behind ? "#FDF0D5" : "transparent", color: x.behind ? "#8A5A00" : "var(--muted, #6B6B66)", border: x.behind ? "1px solid #F2D39A" : "1px solid var(--line2, #E4E4E0)" } }, x.text + (x.behind ? " → " + s.latestServer : ""));
}

/* 4.13: a red "Firewall OFF" tag beside a server whose Windows Firewall is off for a profile in use (stats.fwOff from 4.13 servers). */
function srvFwTag(s) {
  const st = s && s.stats;
  if (!st || st.fwOff !== true) return null;
  return h("span", { class: "sfw", title: "Windows Firewall is off on this server, so SI Remote's blocks have no effect. Turn it on: open the server → Security.",
    style: { fontSize: "11.5px", fontWeight: "600", padding: "1px 6px", borderRadius: "6px", whiteSpace: "nowrap", marginLeft: "6px", background: "#FDE2E2", color: "#B42318", border: "1px solid #F5B5B5" } }, "Firewall OFF");
}

function liveCount() { return S.live && S.live.snapshot && Array.isArray(S.live.snapshot.users) ? S.live.snapshot.users.length : null; }
function drawTop() {
  if (!UI.top || S.view !== "servers") return;
  const s = curServer(); if (!s) { mount(UI.top); return; }
  const st = srvState(s);
  const bits = [];
  if (s.computer) bits.push(s.computer);
  const n = liveCount();
  if (n !== null) bits.push(plural(n, "person", "people") + " now");
  if (MULTI) bits.push("last report " + ago(s.lastSeen)); else if (S.liveAt) bits.push("updated " + fmtTime(S.liveAt));
  mount(UI.top,
    h("div", null, orgCrumb(s), h("div", { class: "trow" }, h("span", { class: "stitle" }, s.label), srvVerTag(s), srvFwTag(s), MULTI ? h("span", { class: cx("sstat", st.cls) }, st.text) : null),
      h("div", { class: "ssub" }, bits.join("   ·   "))),
    h("button", { type: "button", class: "btn", id: "refreshBtn", onclick: () => refreshAll() }, "Refresh"));
}

const portIsOpen = () => {
  if (S.live && S.live.port) return S.live.port.state === "open";
  const s = curServer(); return !!(s && s.stats && s.stats.port === "open");
};
function drawTabs() {
  if (!UI.tabs || S.view !== "servers") return;
  // 2.8: on the server's home the tiles are the way in; inside a section only that section's pages are shown, with the way back home
  const home = MULTI && S.tab === "home";
  UI.tabs.hidden = home;
  UI.tabs.setAttribute("data-all", tabsFor().map((t) => t.id).join(" "));   // every page this person may open on this server (the tests read it)
  if (home) { mount(UI.tabs); return; }
  const sec = MULTI ? sectionOf(S.tab) : null;
  mount(UI.tabs, sec ? [h("button", { type: "button", class: "tback", onclick: () => go(tabHash("home")) }, icon("chev", 12, "currentColor", 2.4), "Home"), h("span", { class: "tsec" }, sec.title)] : null,
    secTabs().map((t) => h("button", { type: "button", class: cx("tab", t.id === S.tab && "on"), role: "tab", "data-tab": t.id, "aria-selected": t.id === S.tab, tabindex: t.id === S.tab ? "0" : "-1",
    onclick: () => go(tabHash(t.id)) }, h("span", null, t.label), t.id === "security" && portIsOpen() ? h("span", { class: "adot", title: "Remote Desktop is open to the internet" }) : null, h("span", { class: "ul" }))));
}
const tabHash = (id) => (MULTI ? "#/s/" + encodeURIComponent(S.sub) + "/" + id : "#/" + id);

/* ───────────────────────── opening a server and a tab ───────────────────────── */
function resetServerData() {
  S.d = null; S.detailP = null; S.live = null; S.liveAt = 0; S.liveErr = null; S.tryOffline = 0;
  for (const k in TABS) if (TABS[k].reset) TABS[k].reset();
  seqs.live = (seqs.live || 0) + 1;
}

async function openServer(sub, tab) {
  S.view = "servers"; S.gen++;
  S.sub = sub; resetServerData();
  store.set("sub", sub);
  buildServerView(); drawHeader();
  resetTimers();
  if (MULTI) { reloadDetail().catch(() => { /* shown by the tabs that need it */ }); wake(); }
  showTab(isTab(tab) ? tab : FIRST_TAB());
  if (liveOk(curServer())) loadLive();
}

function showTab(tab) {
  closePop();
  S.tab = tab;
  drawTabs();
  const mod = TABS[tab];
  mount(UI.content);
  if (mod) mod.mount(UI.content);
  if (mod && S.liveErr && mod.onLiveError) mod.onLiveError(S.liveErr);   // 2.8: a failure while the home was shown is said on the page opened next
  resetTimers();
}
function reloadTab(fresh) {
  const m = TABS[S.tab];
  if (m) { closePop(); mount(UI.content); m.mount(UI.content, fresh); }
  if (liveOk(curServer())) loadLive(fresh);
}

async function refreshAll() {
  const b = $("#refreshBtn"); if (b) b.disabled = true;
  try {
    if (MULTI) { await Promise.all([loadServers(true), reloadDetail().catch(() => null)]); }
    const m = TABS[S.tab];
    if (m && m.refresh) m.refresh(true);
    if (liveOk(curServer())) loadLive(true);
  } finally { if (b) setTimeout(() => { b.disabled = false; }, 800); }
}

/* ───────────────────────── live numbers of the open server ───────────────────────── */
const rnd = () => Math.floor(Math.random() * 1e6);
async function loadLive(fresh) {
  const s = curServer(); if (!s || !liveOk(s)) return;
  if (isOffline(s) && Date.now() > S.tryOffline) return;
  const ok = ticket("live"), gen = S.gen;
  try {
    const d = await M.get("/api/live", fresh ? { r: rnd() } : null);
    if (!ok() || gen !== S.gen) return;
    S.live = d; S.liveAt = Date.now(); S.liveErr = null;
    if (!MULTI) { S.me = { email: d.me, role: d.role }; S.role = d.role; }
    drawTop(); drawTabs();
    if (S.tab === "network" && !tabsFor().some((t) => t.id === "network")) { go(tabHash("dashboard")); return; }     // the Network page was switched off
    const m = TABS[S.tab]; if (m && m.onLive) m.onLive();
  } catch (e) {
    if (!ok() || gen !== S.gen || (e && e.name === "AbortError")) return;
    S.liveErr = e;
    const m = TABS[S.tab]; if (m && m.onLiveError) m.onLiveError(e);
  }
}

/**
 * Tells the cloud service this server is being looked at, so its monitor answers quickly for a few minutes. On the PCs tab it also asks
 * the server's PCs to report in every 15 seconds meanwhile, so a change of USB setting arrives in seconds. Other pages do not: with
 * many PCs that would cost a lot of requests.
 */
function wake(pcs = S.tab === "pcs") {
  if (!MULTI || !S.sub) return;
  W.post("/server/" + encodeURIComponent(S.sub) + "/wake", pcs ? { pcs: true } : {}).catch(() => { /* a missed nudge only slows the next answer */ });
}

/* ───────────────────────── the clock that keeps the open tab fresh ───────────────────────── */
let timers = {};
const resetTimers = () => { timers = {}; };
function due(name, every) {
  const n = Date.now();
  if (timers[name] === undefined) { timers[name] = n; return false; }   // the first look was made when the tab opened
  if (n - timers[name] >= every) { timers[name] = n; return true; }
  return false;
}
setInterval(() => {
  if (document.hidden || sessionEnded || !S.me) return;
  if (S.view === "console") { consoleTick(); return; }
  if (S.view === "orgs" || S.view === "org") { orgTick(false); return; }
  if (S.view !== "servers" || (MULTI && !S.sub)) return;
  if (liveOk(curServer()) && (!isOffline(curServer()) || Date.now() <= S.tryOffline) && due("live", S.tab === "dashboard" ? 8000 : 15000)) loadLive();
  const m = TABS[S.tab]; if (m && m.tick) m.tick(due);
  if (MULTI && due("wake", 60000)) wake();
  if (MULTI && due("servers", 60000)) loadServers(true);
}, 1000);
document.addEventListener("visibilitychange", () => {
  if (document.hidden || sessionEnded || !S.me) return;
  resetTimers();
  if (S.view === "servers" && (S.sub || !MULTI)) {
    if (liveOk(curServer())) loadLive();
    const m = TABS[S.tab]; if (m && m.refresh) m.refresh(false);
    if (MULTI) { wake(); reloadDetail().catch(() => null); }
  } else if (S.view === "console") consoleTick(true);
  else if (S.view === "orgs" || S.view === "org") orgTick(true);
});

/* ───────────────────────── routing (#/s/<server>/<tab>, #/console/…) ───────────────────────── */
function parseHash() {
  const p = location.hash.replace(/^#\/?/, "").split("/").filter(Boolean).map((x) => { try { return decodeURIComponent(x); } catch { return x; } });
  if (!MULTI) { const t = p[0] === "s" ? p[2] : p[0]; return { view: "servers", tab: isTab(t) ? t : "dashboard" }; }   // "#/security" and "#/s/local/security" both work
  if (p[0] === "orgs") return { view: "orgs" };                                                     // 2.8 (45-orgs.js)
  if (p[0] === "o" && p[1]) return { view: "org", org: p[1], page: p[2] || "", arg: p[3] || "" };
  if (p[0] === "console") return { view: "console", cview: ["devices", "activity", "updates", "billing", "care", "permissions", "abroad"].includes(p[1]) ? p[1] : "servers" };   // 2.9: care, permissions
  if (p[0] === "s" && p[1]) return { view: "servers", sub: p[1], tab: isTab(p[2]) ? p[2] : FIRST_TAB() };
  return { view: "servers", sub: "", tab: FIRST_TAB() };
}
function go(hash) { if (location.hash === hash) applyRoute(); else location.hash = hash; }

async function applyRoute() {
  if (sessionEnded || !S.me) return;
  closePop();
  const r = parseHash();
  if (r.view === "orgs" || r.view === "org") {
    if (!ONLY && orgsOn()) { if (r.view === "orgs") showOrgs(); else showOrg(r.org, r.page, r.arg); return; }
    r.view = "servers"; r.sub = ""; r.tab = FIRST_TAB();
  }
  if (r.view === "console" && !ONLY) { showConsole(r.cview); return; }
  if (r.view === "console") { r.view = "servers"; r.sub = ONLY; r.tab = FIRST_TAB(); }
  if (!MULTI) {
    if (S.view !== "servers" || !UI.content || !document.contains(UI.content)) { S.view = "servers"; buildServerView(); }
    if (S.tab !== r.tab || !UI.content.firstChild) showTab(r.tab);
    return;
  }
  let sub = r.sub;
  if (!sub || !S.servers.some((x) => x.sub === sub)) {
    const remembered = store.get("sub");
    sub = S.servers.some((x) => x.sub === remembered) ? remembered : S.servers.length ? S.servers[0].sub : "";
    if (!sub) { if (!ONLY && orgsOn()) { go(orgsHome()); return; } showNoServers(); return; }
    if (r.sub && r.sub !== sub && !ONLY) { say("That server is not on your list.", "err"); }
  }
  if (sub !== S.sub || S.view !== "servers" || !UI.content || !document.contains(UI.content)) await openServer(sub, r.tab);
  else if (r.tab !== S.tab) showTab(r.tab);
  else if (!UI.content.firstChild) showTab(r.tab);
}
window.addEventListener("hashchange", applyRoute);

function showNoServers() {
  S.view = "servers"; S.sub = "";
  mount($("#main"), h("div", { class: "gate" }, h("div", { class: "card" }, h("h1", null, "No servers yet"),
    h("p", { class: "muted", style: { fontSize: "13.3px" } }, S.role === "super" ? "Run SI Remote Server on a server to add it. It appears under Console → Waiting for approval." : "No server has been assigned to you yet. Ask Solution Infotech."),
    S.role === "super" ? h("button", { type: "button", class: "wbtn pri", onclick: () => go("#/console") }, "Open the console") : null)));
}

/* ───────────────────────── starting up ───────────────────────── */
function buildShell() {
  mount($("#app"),
    h("div", { class: "hd", id: "hd" }),
    h("div", { id: "main", style: { flex: "1", minHeight: "0", display: "flex", flexDirection: "column", position: "relative" } }, h("div", { class: "gate" }, h("div", { class: "card" }, skel(3)))),
    h("div", { class: "ft" }, h("div", { class: "msg", id: "msg", role: "status", "aria-live": "polite" }), h("div", { class: "foot-r" }, VERSION ? "SI Remote " + VERSION : "")));
}

async function boot() {
  buildShell();
  try {
    if (MULTI) {
      S.me = await W.get("/me"); S.role = S.me.role;
      if (S.me.only) lockTo(S.me.only);     // 2.4: a device paired for one server behaves like the one-server shortcut
      drawHeader();
      await loadServers();
    } else {
      const d = await M.get("/api/live");
      S.live = d; S.liveAt = Date.now();
      S.me = { email: d.me, role: d.role }; S.role = d.role;
      S.single = { label: d.label, version: d.version };
      drawHeader();
    }
  } catch (e) {
    if (sessionEnded) return;
    mount($("#main"), h("div", { class: "gate" }, h("div", { class: "card" }, h("h1", null, "SI Remote could not start"), h("p", { class: "muted", style: { fontSize: "13.3px" } }, errText(e)),
      h("button", { type: "button", class: "wbtn", onclick: () => location.reload() }, "Try again"))));
    return;
  }
  drawHeader();
  // 2.8: with organisations, the window opens on them (Solution Infotech: the list; a local admin: their organisation) unless a page was asked for
  if (MULTI && !ONLY && orgsOn() && !location.hash.replace(/^#\/?/, "")) { try { history.replaceState(null, "", orgsHome()); } catch { location.hash = orgsHome(); } }
  applyRoute();
}
