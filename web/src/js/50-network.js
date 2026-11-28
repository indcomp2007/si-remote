/* ───────────────────────── Network: every device the server can see ───────────────────────── */
const Net = { pg: null, host: null, data: null, filter: "all", q: "", sel: "", busy: false, focusPanel: false, back: "", el: {} };
const NET_TYPE = { pc: "PC", server: "Server", router: "Router", printer: "Printer", camera: "Camera", phone: "Phone", unknown: "Unknown" };
const NET_SI = {
  server: { text: "This server", cls: "blu", detail: "This server" },
  yes: { text: "Installed", cls: "grn", detail: "Installed. Listed under PCs." },
  no: { text: "Not installed", cls: "amb", detail: "Not installed" },
  na: { text: "—", cls: "", detail: "Not a computer" },
};

const netAlive = () => !!(Net.pg && document.contains(Net.pg));
/** Is the SI Remote column available? It needs the cloud service's PC list, which only the multi-server pages have. */
const netHasSi = () => MULTI && !!S.d;
let netKeysFor = null, netKeys = null;
function netPcKeys() {
  if (netKeysFor !== S.d) { netKeysFor = S.d; netKeys = new Set(PCS_OF().map((p) => pcKey(p.pc))); }
  return netKeys;
}
/** "server" | "yes" | "no" | "na": SI Remote on this device. */
function netSi(d) {
  if (d.si === "server") return "server";
  if (!netHasSi() || d.type !== "pc") return "na";
  return netPcKeys().has(pcKey(d.name)) ? "yes" : "no";
}
const netIsNew = (d) => !!d.isNew && !d.known;

TABS.network = {
  reset() { Net.waiting = false; Net.data = null; Net.sel = ""; Net.filter = "all"; Net.q = ""; Net.busy = false; Net.pg = null; netKeysFor = null; },
  mount(c, fresh) {
    Net.host = c; Net.waiting = false; Net.pg = h("div", { class: "pg" }); mount(c, Net.pg);
    const gate = monitorGate();
    if (gate) { mount(Net.pg, h("div", { class: "pgh" }, h("h1", { class: "h1" }, "Network")), gate); return; }
    // nothing is asked of the server until its live numbers say the Network page is switched on
    if (!S.live) {
      Net.waiting = true;
      mount(Net.pg, h("div", { class: "pgh" }, h("h1", { class: "h1" }, "Network")), S.liveErr ? errCard(S.liveErr, () => reloadTab(true)) : skel(4));
      return;
    }
    if (S.live.network !== true || !isSuper()) { go(tabHash("dashboard")); return; }
    netBuild();
    netLoad(!!fresh);
  },
  onLive() { if (Net.waiting && netAlive() && S.live && S.live.network === true && isSuper()) { Net.waiting = false; netBuild(); netLoad(false); } },
  onLiveError(e) { if (Net.waiting && netAlive()) mount(Net.pg, h("div", { class: "pgh" }, h("h1", { class: "h1" }, "Network")), errCard(e, () => reloadTab(true))); },
  refresh(force) { if (netAlive() && Net.el.table) netLoad(!!force); },
  onDetail() { if (netAlive() && Net.el.table) netDraw(); },
  tick(due) { if (netAlive() && Net.el.table && !dialogs.open && due("net", Net.data && Net.data.scanning ? 4000 : 20000)) netLoad(false, true); },
};

function netBuild() {
  const E = Net.el = {};
  E.sub = h("p", { class: "sub" }, "Loading…");
  E.scan = h("button", { type: "button", class: "wbtn pri", onclick: netScan }, "Scan now");
  E.chips = h("div", { class: "seg", role: "group", "aria-label": "Show" });
  E.search = h("input", { class: "search", placeholder: "Search devices", "aria-label": "Search devices", value: Net.q,
    oninput: debounce((e) => { Net.q = e.target.value; netDraw(); }, 120) });
  E.table = h("div", { class: "card" });
  mount(Net.pg,
    h("div", { class: "pgh" }, h("div", null, h("h1", { class: "h1" }, "Network"), E.sub),
      h("div", { class: "acts" }, h("button", { type: "button", class: "wbtn", onclick: () => downloadCsv("/api/network.csv", null, "network.csv") }, "Export CSV"), E.scan)),
    h("div", { class: "bar" }, E.chips, h("div", { class: "sbox" }, icon("search", 14), E.search)),
    E.table,
    h("p", { class: "note" }, "The server scans its own network every few minutes, so only devices it can reach are listed. A laptop working from home appears under PCs, not here."));
  mount(E.table, skel(5));
}

async function netLoad(fresh, quiet) {
  const ok = ticket("net"), gen = S.gen;
  try {
    const d = await M.get("/api/network", fresh ? { r: rnd() } : null);
    if (!ok() || gen !== S.gen || !netAlive()) return;
    Net.data = d; netDraw();
  } catch (e) {
    if (!ok() || gen !== S.gen || !netAlive() || (e && e.name === "AbortError")) return;
    if (quiet && Net.data) return;
    mount(Net.el.table, failCard(e, () => { mount(Net.el.table, skel(5)); netLoad(true); }));
    mount(Net.el.sub, "");
  }
}

function netFilterFn() {
  const f = Net.filter, q = Net.q.trim().toLowerCase();
  return (d) => {
    if (f === "si" && !["server", "yes"].includes(netSi(d))) return false;
    if (f === "nosi" && netSi(d) !== "no") return false;
    if (f === "new" && !netIsNew(d)) return false;
    if (f === "off" && d.online) return false;
    if (!q) return true;
    return (d.name + " " + (d.sub || "") + " " + d.ip + " " + d.mac + " " + d.maker + " " + (NET_TYPE[d.type] || "")).toLowerCase().includes(q);
  };
}

function netDraw() {
  const E = Net.el, data = Net.data; if (!E.table || !data) return;
  const devs = (data.devices || []).slice().sort((a, b) => ipKey(a.ip) - ipKey(b.ip) || a.name.localeCompare(b.name));
  const hasSi = netHasSi();
  const counts = { all: devs.length, si: 0, nosi: 0, nw: 0, off: 0 };
  for (const d of devs) {
    const si = netSi(d);
    if (si === "server" || si === "yes") counts.si++;
    if (si === "no") counts.nosi++;
    if (netIsNew(d)) counts.nw++;
    if (!d.online) counts.off++;
  }
  if (!hasSi && (Net.filter === "si" || Net.filter === "nosi")) Net.filter = "all";
  const chipDefs = [["all", "All", counts.all]].concat(hasSi ? [["si", "SI Remote", counts.si], ["nosi", "No SI Remote", counts.nosi]] : [], [["new", "New", counts.nw], ["off", "Offline", counts.off]]);
  mount(E.chips, chipDefs.map(([v, t, n]) => h("button", { type: "button", class: cx("segb", Net.filter === v && "on"), "aria-pressed": Net.filter === v,
    onclick: () => { Net.filter = v; netDraw(); } }, h("span", null, t), h("span", null, n))));

  const online = devs.filter((d) => d.online).length;
  mount(E.sub, devs.length + (devs.length === 1 ? " device" : " devices") + (data.subnet ? " on " + data.subnet : "") + "  ·  " + online + " online  ·  " +
    (data.scanning ? "scanning now…" : data.scannedAt ? "scanned " + ago(data.scannedAt) : "not scanned yet"));
  E.scan.disabled = Net.busy || !!data.scanning;
  mount(E.scan, Net.busy || data.scanning ? "Scanning…" : "Scan now");

  const rows = devs.filter(netFilterFn());
  const gcls = hasSi ? "g-net" : "g-net nosi";
  const head = h("div", { class: "gh " + gcls }, h("span", null, "Device"), h("span", null, "Type"), h("span", null, "Address"), h("span", null, "Maker"), hasSi ? h("span", null, "SI Remote") : null, h("span", null, "Last seen"));
  const body = rows.map((d) => {
    const si = netSi(d), info = NET_SI[si];
    return h("button", { type: "button", class: cx("row", gcls, Net.sel === d.id && "sel"), "aria-pressed": Net.sel === d.id, "data-fk": "r-" + d.id, onclick: () => { Net.sel = Net.sel === d.id ? "" : d.id; Net.focusPanel = !!Net.sel; Net.back = "r-" + d.id; netDraw(); } },
      h("span", { class: "c-dev" },
        h("span", { class: cx("dot", d.online && "on"), title: d.online ? "Online" : "Offline" }),
        icon(ICONS[d.type] ? d.type : "unknown", 18, "currentColor", 1.8),
        h("span", { class: "nm" }, h("span", { class: "nm1" }, d.name), h("span", { class: "nm2" }, d.sub || "")),
        netIsNew(d) ? pill("New", "amb") : null),
      h("span", { "data-l": "Type" }, NET_TYPE[d.type] || "Unknown"),
      h("span", { class: "mono", "data-l": "Address" }, d.ip),
      h("span", { "data-l": "Maker" }, d.maker || "Not listed"),
      hasSi ? h("span", { "data-l": "SI Remote" }, si === "na" ? h("span", { class: "muted" }, "—") : pill(info.text, info.cls)) : null,
      h("span", { "data-l": "Last seen" }, d.online ? "Now" : ago(d.last)));
  });
  keepFocus(E.table, () => mount(E.table, head, body.length ? body : emptyRow(devs.length ? "Nothing matches this filter." : "No devices were found yet. The first scan runs soon after the server starts. You can also press Scan now.")));
  netDrawer();
}

function netDrawer() {
  const old = $(".drawer.netdrawer", Net.host);
  const key = old && old.contains(document.activeElement) ? document.activeElement.getAttribute("data-fk") || "" : null;   // null: the keyboard was not in the panel
  if (old) old.remove();
  const d = ((Net.data && Net.data.devices) || []).find((x) => x.id === Net.sel);
  if (!d) {
    Net.sel = "";
    if (Net.back) { const el = $('[data-fk="' + Net.back + '"]', Net.host); Net.back = ""; if (el && key !== null) { try { el.focus(); } catch { /* hidden */ } } }
    return;
  }
  const si = netSi(d), isNew = netIsNew(d);
  const close = () => { Net.sel = ""; netDraw(); };
  const dr = h("div", { class: "drawer netdrawer", role: "dialog", "aria-label": "Device details" },
    h("div", { class: "dh" }, h("h3", null, d.name), h("button", { type: "button", class: "xbtn", "aria-label": "Close details", "data-fk": "nd-close", onclick: close }, icon("close"))),
    h("div", { class: "db" },
      h("dl", { class: "kv2" },
        h("dt", null, "Address"), h("dd", { class: "mono" }, d.ip),
        h("dt", null, "MAC"), h("dd", { class: "mono" }, d.mac),
        h("dt", null, "Maker"), h("dd", null, d.maker || "Not listed"),
        h("dt", null, "Type"), h("dd", null, NET_TYPE[d.type] || "Unknown"),
        h("dt", null, "First seen"), h("dd", null, fmtWhen(d.first)),
        h("dt", null, "Last seen"), h("dd", null, d.online ? "Online now" : fmtWhen(d.last)),
        netHasSi() || si === "server" ? [h("dt", null, "SI Remote"), h("dd", null, NET_SI[si].detail)] : null),
      si === "no" ? h("p", { class: "hint2" }, "Set this PC up with the client key to manage it from here: allow or block it, control its USB drives and see who uses it.") : null,
      isNew ? h("p", { class: "hint2" }, "First seen recently. If you know this device, mark it as known. If not, check the router before anything else.") : null),
    h("div", { class: "df" },
      d.known ? null : h("button", { type: "button", class: "wbtn pri", "data-fk": "nd-known", onclick: () => netMark(d) }, "Mark as known"),
      d.si === "server" ? null : h("button", { type: "button", class: "wbtn line", "data-fk": "nd-forget", onclick: () => netForget(d) }, "Remove from list")));
  dr.addEventListener("keydown", (e) => { if (e.key === "Escape") { e.stopPropagation(); close(); } });
  Net.host.appendChild(dr);
  if (Net.focusPanel || key !== null) {              // opened by the person, or redrawn while they were in it: the keyboard stays in the panel
    Net.focusPanel = false;
    const el = (key && dr.querySelector('[data-fk="' + key + '"]')) || dr.querySelector(".xbtn");
    if (el) { try { el.focus(); } catch { /* hidden */ } }
  }
}

async function netScan() {
  if (Net.busy) return;
  Net.busy = true; netDraw();
  try {
    const d = await M.post("/api/network", { action: "scan" });
    if (netAlive()) { Net.data = d; }
    const devs = (d && d.devices) || [];
    say("Scan finished: " + plural(devs.length, "device") + " found, " + devs.filter(netIsNew).length + " new.");
  } catch (e) { sayErr(e); }
  finally { Net.busy = false; if (netAlive()) netDraw(); }
}
async function netMark(d) {
  try { const r = await M.post("/api/network", { action: "known", id: d.id }); Net.data = r; say(d.name + " marked as known."); if (netAlive()) netDraw(); }
  catch (e) { sayErr(e); }
}
async function netForget(d) {
  const yes = await confirmBox({ title: "Remove " + d.name + " from the list?", text: "If it is still on the network it appears again at the next scan.", okText: "Remove", danger: true });
  if (!yes) return;
  try { const r = await M.post("/api/network", { action: "forget", id: d.id }); Net.data = r; Net.sel = ""; say(d.name + " was removed from the list."); if (netAlive()) netDraw(); }
  catch (e) { sayErr(e); }
}
