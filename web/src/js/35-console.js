/* ───────────────────────── Console: all servers, approvals, devices, activity log ───────────────────────── */
const Con = { page: null, q: "", devices: null, devAll: false, devErr: null, audit: null, auditErr: null, pair: null, pairEmail: "", pairSub: "", pairSubs: new Set(), busy: false };
/** The label of a server this device may see, or its name when it is not on the list (2.4: devices locked to one server). */
const serverLabel = (sub) => { const s = S.servers.find((x) => x.sub === sub); return s ? s.label : sub; };
const conAlive = () => S.view === "console" && !!(Con.page && document.contains(Con.page));

function backToServers() {
  const mine = (sub) => sub && S.servers.some((x) => x.sub === sub);
  const sub = mine(S.sub) ? S.sub : mine(store.get("sub")) ? store.get("sub") : S.servers[0] ? S.servers[0].sub : "";
  go(sub ? "#/s/" + encodeURIComponent(sub) + "/" + (isTab(S.tab) ? S.tab : FIRST_TAB()) : "#/");
}

function showConsole(cview) {
  closePop();
  const v = cview === "devices" || cview === "care" || ((cview === "activity" || cview === "updates" || cview === "billing" || cview === "permissions" || cview === "abroad") && isSuper()) ? cview : "servers";   // 2.9: care (everyone), permissions (super)   // 2.4: updates = Program versions (95-updates.js); 2.5: billing (37-billing.js)
  const again = S.view === "console" && conAlive();
  S.view = "console"; S.cview = v;
  if (!again) {
    S.gen++;                                   // answers still on their way for the server that was open are dropped
    Con.pair = null; Con.busy = false;
    mount($("#main"), h("div", { class: "cbody" },
      h("div", { class: "cbar" }, h("button", { type: "button", class: "btn", onclick: backToServers }, "Back to servers"), h("span", { class: "muted" }, "Console")),
      h("div", { class: "cwrap" }, Con.page = h("div", { class: "pg", style: { background: "#fff" } }))));
  }
  resetTimers();
  drawHeader();
  consoleDraw();
  if (v === "devices") conLoadDevices(); else if (v === "activity") conLoadAudit(); else if (v === "updates") conLoadReleases(); else if (v === "permissions") conLoadPermissions(); else if (v === "abroad") conLoadAbroad(); else if (v === "care") { /* the box loads itself */ } else loadServers(true);
}

function consoleTick(back) {
  if (!conAlive()) return;
  conPairTick();
  if (S.cview === "servers" || S.cview === "billing") { if (back || due("conservers", 30000)) loadServers(true); }
  else if (back) { if (S.cview === "devices") conLoadDevices(); else if (S.cview === "updates") conLoadReleases(); else if (S.cview === "permissions") conLoadPermissions(); else if (S.cview === "abroad") conLoadAbroad(); else if (S.cview === "care") { /* its own Refresh */ } else conLoadAudit(); }
}

function conRefresh() {
  if (S.cview === "devices") conLoadDevices(); else if (S.cview === "activity") conLoadAudit(); else if (S.cview === "updates") conLoadReleases();
  else if (S.cview === "permissions") conLoadPermissions(); else if (S.cview === "abroad") conLoadAbroad(); else if (S.cview === "care") { ConCare.box = null; consoleDraw(); }
  else loadServers().then(() => say("Updated.")).catch(sayErr);
}

function consoleDraw() {
  if (!conAlive()) return;
  const v = S.cview;
  const tabs = [["servers", "Servers"], ["devices", "Devices"], ["care", "Care requests"]].concat(isSuper() ? [["activity", "Activity log"]] : []).concat(updTab()).concat(billingTab()).concat(isSuper() ? [["permissions", "Permissions"]] : []).concat(abrTab());   // 2.9; 4.10: Allowed abroad
  const nav = h("div", { class: "cnav", style: { alignItems: "center" } },
    tabs.map(([id, t]) => h("button", { type: "button", class: cx("cnb", id === v && "on"), "aria-current": id === v ? "page" : null, "data-fk": "cn-" + id, onclick: () => go(id === "servers" ? "#/console" : "#/console/" + id) }, t)),
    h("div", { class: "grow" }), h("button", { type: "button", class: "wbtn", "data-fk": "cn-refresh", onclick: conRefresh }, "Refresh"));
  keepFocus(Con.page, () => mount(Con.page, nav, v === "devices" ? conDevices() : v === "activity" ? conActivity() : v === "updates" ? conUpdates() : v === "billing" ? conBilling() : v === "permissions" ? conPermissions() : v === "abroad" ? conAbroad() : v === "care" ? conCare() : conServers()));
}

/* ───────── servers ───────── */
function conServers() {
  const sup = isSuper(), list = S.servers, online = list.filter((s) => !s.legacy && !isOffline(s)).length;
  const q = Con.q.trim().toLowerCase();
  const rows = list.filter((s) => !q || (s.label + " " + (s.computer || "") + " " + (s.client || "") + (mayShowAddress() ? " " + (s.hostname || "") : "")).toLowerCase().includes(q));
  const head = h("div", { class: "ph2" },
    list.length > 8 ? h("input", { class: "search plain", placeholder: "Search servers", "aria-label": "Search servers", value: Con.q, style: { width: "220px" }, "data-fk": "cq",
      oninput: debounce((e) => { Con.q = e.target.value; consoleDraw(); }, 150) }) : null,
    h("div", { class: "grow" }),
    sup ? h("button", { type: "button", class: "wbtn", disabled: Con.busy, "data-fk": "c-import", title: "Adds servers set up with version 1 to this list", onclick: conImport }, "Import old servers") : null);
  return [
    h("h1", { class: "h1", style: { marginBottom: "4px" } }, sup ? "All servers" : "Your servers"),
    h("p", { class: "sub", style: { margin: "0 0 4px" } }, plural(list.length, "server") + "  ·  " + online + " online now"),
    h("p", { class: "sub", id: "con-links", style: { margin: "0 0 14px" } }, conLinkSummary(list)),
    sup && typeof conFind === "function" ? conFind() : null,   // 4.17
    sup && S.pending.length ? conPending() : null,
    sup && S.setups.length ? conSetups() : null,
    h("div", { class: "card" }, head,
      h("div", { class: "gh g-con" }, h("span", null, "Status"), h("span", null, "Server"), h("span", null, "Client"), h("span", null, "Link"), h("span", null, "Users now"), h("span", null, "CPU"), h("span", null, "Memory"), h("span", null, "Fullest disk"), h("span", null, "PCs"), h("span", null, "Admins"), h("span", null, "Renews"), h("span", null, "Dashboard")),
      rows.length ? conServerRows(rows) : emptyRow(list.length ? "No server matches." : sup ? "No servers yet. Run SI Remote Server on a server to add it." : "No servers have been assigned to you yet. Ask Solution Infotech.")),
  ];
}

/** 2.6: the table's rows grouped by client (a header row per client that folds like the left list), or flat when no server has a client. */
function conServerRows(rows) {
  const groups = clientGroups(rows);
  if (!groups.length) return rows.map(conServerRow);
  return groups.map((g) => [grpHeader(g, "cgh"), grpClosed(g.key) ? null : g.servers.map(conServerRow)]);
}

/** 2.5: "Hosted link: N servers · N PCs  ·  Direct: N servers" (PC counts from the `pcs` field of the /servers rows: the active PCs). */
function conLinkSummary(list) {
  const hosted = list.filter((s) => linkKind(s).hosted), direct = list.length - hosted.length;
  const pcs = hosted.reduce((a, s) => a + (s.pcs || 0), 0);
  return (hosted.length ? "Hosted link: " + plural(hosted.length, "server") + " · " + plural(pcs, "PC") : "Hosted link: not used") + "  ·  Direct: " + plural(direct, "server");
}

function conServerRow(s) {
  const st = srvState(s), z = s.stats || {}, fresh = !s.legacy && !isOffline(s) && s.stats;
  const val = (v, f) => (fresh && v !== undefined && v !== null ? f(v) : "—");
  const open = () => go("#/s/" + encodeURIComponent(s.sub) + "/dashboard");
  const sub = [s.computer].concat(mayShowAddress() && s.hostname ? [s.hostname] : []).concat(s.needs16 ? ["needs the 1.6 update"] : []).filter(Boolean).join("  ·  ");
  return h("div", { class: "r g-con click", onclick: (e) => { if (!e.target.closest("button")) open(); } },
    h("span", { "data-l": "Status" }, pill(st.text, st.pill)),
    h("span", { class: "nm", "data-l": "Server" }, h("span", { class: "nm1" }, s.label, srvVerTag(s), srvFwTag(s)), h("span", { class: "nm2" }, sub)),   // 4.10: the SI Remote Server version
    h("span", { class: "cl", "data-l": "Client", title: s.client || null }, s.client || "—"),   // 2.5
    h("span", { "data-l": "Link" }, linkTag(s)),
    h("span", { "data-l": "Users now" }, val(z.users, num)),
    h("span", { "data-l": "CPU" }, val(z.cpu, pct0)),
    h("span", { "data-l": "Memory" }, val(z.mem, pct0)),
    h("span", { "data-l": "Fullest disk" }, val(z.disk, pct0)),
    h("span", { "data-l": "PCs", title: s.blockedPcs ? s.blockedPcs + " blocked" : null }, s.legacy ? "—" : String(s.pcs || 0) + (s.blockedPcs ? " (" + s.blockedPcs + " blocked)" : "")),
    h("span", { "data-l": "Admins" }, String(s.admins || 0)),
    h("span", { "data-l": "Renews", title: hasAccount(s) ? "Renews on " + fmtDay(s.renewsOn) : null }, hasAccount(s) ? renewTag(s) : "—"),   // 2.5
    h("span", null, h("button", { type: "button", class: "wbtn pri", onclick: open }, "Open")));
}

async function conImport() {
  Con.busy = true; consoleDraw();
  try {
    const r = await W.post("/import-legacy", {});
    say(r.added ? plural(r.added, "old server was", "old servers were") + " added." : "There were no old servers to add.");
    await loadServers(true);
  } catch (e) { sayErr(e); }
  finally { Con.busy = false; consoleDraw(); }
}

function conPending() {
  return h("div", { class: "card mb" },
    h("div", { class: "ph2" }, h("h2", null, "Waiting for approval"), pill(String(S.pending.length), "amb")),
    S.pending.map((p) => h("div", { class: "r g-pend" },
      h("span", { class: "nm", "data-l": "Server" }, h("span", { class: "nm1" }, p.label || "New server"), h("span", { class: "nm2" }, p.computer || "")),
      h("span", { class: "muted", "data-l": "Asked" }, "asked " + ago(p.created)),
      h("span", null, h("button", { type: "button", class: "wbtn pri", "data-fk": "rv-" + p.id, onclick: () => conApprove(p) }, "Review")))));
}

function conSetups() {
  return h("div", { class: "card mb" },
    h("div", { class: "ph2" }, h("h2", null, "Unfinished setups"), pill(String(S.setups.length), "amb"),
      h("span", { class: "muted" }, "Approved, but the server has not finished installing. If the server shows Retry, use it; otherwise discard here and run the setup again.")),
    S.setups.map((x) => h("div", { class: "r g-setup" },
      h("span", { class: "nm", "data-l": "Server" }, h("span", { class: "nm1" }, x.label || x.id), h("span", { class: "nm2" }, [x.computer, x.id].filter(Boolean).join("  ·  "))),
      h("span", { "data-l": "State" }, x.status === "failed" ? pill("Failed", "red") : pill("Installing", "amb"), x.error ? h("span", { class: "muted", style: { display: "block", whiteSpace: "normal" } }, hideAddr(x.error)) : null),
      h("span", { class: "muted", "data-l": "Approved" }, ago(x.approvedAt) + (x.approvedBy ? " by " + x.approvedBy : "")),
      h("span", null, h("button", { type: "button", class: "wbtn dng", "data-fk": "dc-" + x.id, onclick: () => conDiscard(x) }, "Discard")))));
}

async function conDiscard(x) {
  const yes = await confirmBox({ title: "Discard " + (x.label || x.id) + "?", text: "Its connection, address and sign-in rules are deleted. Run SI Remote Server setup on that server again afterwards.", okText: "Discard", danger: true });
  if (!yes) return;
  try {
    const r = await W.post("/setups/" + encodeURIComponent(x.id) + "/discard", {});
    const p = (r && r.problems) || [];
    say(p.length ? "Discarded, but some items need manual cleanup: " + hideAddr(p.join("; ")) : "Discarded. You can run the setup on that server again.", p.length ? "err" : undefined);
    await loadServers(true);
  } catch (e) { sayErr(e); }
}

async function conApprove(p) {
  let r;
  try { r = await W.get("/approve/" + encodeURIComponent(p.id)); } catch (e) { sayErr(e); return; }
  const rows = [["Request", r.id], ["Server name", r.label], ["Computer", r.computer], ["Asked", fmtWhen(r.created)], ["Usage monitor", r.monitor ? "Yes" : "No"]];
  if (mayShowAddress()) {
    rows.splice(3, 0, ["Requested address name", r.name || "chosen by SI Remote"], ["Public address", r.ip], ["Remote Desktop port", r.port]);
    if (r.hostname) rows.push(["Address", r.hostname]);
  }
  const list = h("dl", { class: "kv2", style: { gridTemplateColumns: "150px minmax(0,1fr)" } }, rows.map(([k, v]) => [h("dt", null, k), h("dd", { class: "mono" }, String(v === undefined || v === null ? "—" : v))]));
  if (r.status !== "pending") {
    openDialog({ title: "Request " + r.id, noOk: true, cancelText: "Close",
      body: h("div", null, list, h("div", { class: "hint2" + (r.error ? " bad" : ""), style: { margin: "14px 0 0" } }, "This request is " + r.status + (r.approvedBy ? " (handled by " + r.approvedBy + ")" : "") + "." + (r.error ? " " + hideAddr(r.error) : ""))) });
    return;
  }
  const code = h("input", { class: "in mono", id: "ap-code", inputmode: "numeric", autocomplete: "off", maxlength: 7, placeholder: "000 000", "aria-label": "Code shown on the server", style: { width: "150px", fontSize: "18px", letterSpacing: ".2em" } });
  const tries = h("p", { class: "note", style: { margin: "8px 0 0" } }, r.triesLeft === undefined ? "" : plural(r.triesLeft, "attempt") + " left.");
  const acct = accountFields({ client: "", serviceStart: todayIso(), billingMonths: 12 }, { optional: true });   // 2.5: who pays, since when, how often
  openDialog({ title: "Approve " + (r.label || r.id) + "?", okText: "Approve and create the connection", enterOk: true,
    body: h("div", null, list,
      h("p", { style: { margin: "14px 0 10px" } }, "A server is asking to be added to SI Remote. Approve only if you started this setup. Type the code shown in the SI Remote Server window on that server. It is never sent by e-mail."),
      h("label", { class: "lbl", for: "ap-code" }, "Code shown on the server"), code, tries,
      h("div", { class: "lbl", style: { margin: "16px 0 6px", fontWeight: "600" } }, "Account"), acct.node),
    extra: [{ text: "Reject", cls: "wbtn line", run: async () => {
      if (!(await confirmBox({ title: "Reject this request?", text: "Nothing is created. The server has to ask again.", okText: "Reject", danger: true }))) return false;
      await W.post("/approve/" + encodeURIComponent(r.id), { action: "reject", code: "" });
      say("Request rejected. Nothing was created.");
      loadServers(true);
    } }],
    onOk: async () => {
      if (!code.value.trim()) throw new Error("Type the code shown on the server.");
      try {
        const a = acct.read();
        await W.post("/approve/" + encodeURIComponent(r.id), Object.assign({ action: "approve", code: code.value, serviceStart: a.serviceStart, billingMonths: a.billingMonths }, a.client ? { client: a.client } : {}));
      } catch (e) {
        if (e && e.data && e.data.triesLeft !== undefined) mount(tries, plural(e.data.triesLeft, "attempt") + " left.");
        if (e && e.data && e.data.status) loadServers(true);
        throw e;
      }
      say("Approved. The connection was created; the server is installing now.");
      loadServers(true);
    } });
}

/* ───────── devices ───────── */
async function conLoadDevices() {
  const ok = ticket("condev");
  try {
    const [mine, all] = await Promise.all([W.get("/devices"), isSuper() ? W.get("/devices?all=1") : Promise.resolve(null)]);
    if (!ok() || !conAlive() || S.cview !== "devices") return;
    Con.devices = all || mine; Con.devAll = !!all; Con.devErr = null; consoleDraw();
  } catch (e) {
    if (!ok() || !conAlive() || (e && e.name === "AbortError")) return;
    Con.devErr = e; consoleDraw();
  }
}

function conDevices() {
  const sup = isSuper(), list = Con.devices, all = Con.devAll;
  const pairCard = h("div", { class: "card mb" }, h("div", { class: "ph2" }, h("h2", null, "Pair a new device")),
    h("div", { class: "blk" },
      h("p", { class: "muted", style: { margin: "0 0 10px", lineHeight: "1.5" } }, "Make a one-time code, then type it into the SI Remote phone app, or the Admin option of SI Remote on a PC. The code works once and expires after 15 minutes."),
      h("form", { style: { display: "flex", gap: "10px", flexWrap: "wrap", alignItems: "center" }, onsubmit: (e) => { e.preventDefault(); conPair(); } },
        sup ? h("input", { class: "in", type: "email", placeholder: "Admin's e-mail (empty = yourself)", "aria-label": "E-mail of the admin the code is for", style: { maxWidth: "280px" }, "data-fk": "pe", value: Con.pairEmail, oninput: (e) => { Con.pairEmail = e.target.value; } }) : null,
        // 2.4: the main administrator can make the code for one server: the device paired with it then sees that server alone
        sup && !ONLY ? h("label", { style: { display: "inline-flex", alignItems: "center", gap: "8px" } }, h("span", { class: "muted", style: { whiteSpace: "nowrap" } }, "This code is for:"),
          selectEl([["", "All servers"]].concat(S.servers.map((s) => [s.sub, s.label]), [["__many__", "Several servers…"]]), Con.pairSub, (v) => { Con.pairSub = v; consoleDraw(); }, { "aria-label": "This code is for", "data-fk": "ps", style: "max-width:240px" })) : null,
        h("button", { type: "submit", class: "wbtn pri", disabled: Con.busy, "data-fk": "pm" }, "Make a pairing code")),
      // 2.9: one code for several chosen servers; the device paired with it sees just those
      sup && !ONLY && Con.pairSub === "__many__" ? h("div", { class: "opicks", id: "pair-many", style: { marginTop: "10px" } },
        S.servers.map((s) => chkRow(Con.pairSubs.has(s.sub), s.label + (s.client ? "  (" + s.client + ")" : ""), (v) => { if (v) Con.pairSubs.add(s.sub); else Con.pairSubs.delete(s.sub); }, { tight: true, fk: "pm-" + s.sub }))) : null,
      ONLY ? h("p", { class: "note", style: { margin: "10px 0 0" } }, "This device is set up for " + serverLabel(ONLY) + " only, so a code made here opens that server only.") : null,
      conPairBox()));
  let body;
  if (Con.devErr && !list) body = failCard(Con.devErr, () => { Con.devErr = null; consoleDraw(); conLoadDevices(); });
  else if (!list) body = skel(3);
  else {
    const g = all ? "g-dev2" : "g-dev";
    body = h("div", { class: "card" },
      h("div", { class: "ph2" }, h("h2", null, all ? "All paired devices" : "Your paired devices"), pill(String(list.length), "gry")),
      h("div", { class: "gh " + g }, h("span", null, "Device"), all ? h("span", null, "Admin") : null, h("span", null, "Paired by"), h("span", null, "Paired"), h("span", null, "Last used"), h("span")),
      list.length ? list.map((d) => h("div", { class: "r " + g },
        h("span", { class: "nm", "data-l": "Device" }, h("span", { class: "nm1" }, d.name, d.current ? h("span", null, "  ", pill("This device", "blu")) : null),
          h("span", { class: "nm2" }, [d.platform || "", d.only ? "Server: " + serverLabel(d.only) : d.onlyList ? "Servers: " + d.onlyList.map(serverLabel).join(", ") : ""].filter(Boolean).join("  ·  "))),
        all ? h("span", { "data-l": "Admin", title: d.email }, d.email) : null,
        h("span", { class: "muted", "data-l": "Paired by" }, d.pairedBy || "—"),
        h("span", { "data-l": "Paired" }, fmtDate(d.createdAt)),
        h("span", { "data-l": "Last used" }, ago(d.lastSeen)),
        h("span", null, h("button", { type: "button", class: "wbtn" + (d.current ? " line" : ""), "data-fk": "rv-" + d.id, onclick: () => conRevoke(d) }, d.current ? "Unpair" : "Remove")))) : emptyRow("No device is paired yet."));
  }
  return [
    h("h1", { class: "h1", style: { marginBottom: "4px" } }, "Devices"),
    h("p", { class: "sub", style: { margin: "0 0 14px" } }, "Phones and PCs that are signed in to " + (sup ? "admin accounts" : "your admin account") + " without a password. Remove one and it loses access at once."),
    pairCard, body,
  ];
}

async function conPair() {
  Con.busy = true; consoleDraw();
  try {
    const body = { email: Con.pairEmail.trim() };
    if (Con.pairSub === "__many__") {
      if (!Con.pairSubs.size) throw new Error("Tick the servers this code is for.");
      body.subs = [...Con.pairSubs];
    } else if (Con.pairSub) body.sub = Con.pairSub;
    const r = await W.post("/pair/new", body);
    Con.pair = { code: r.code, email: r.email, only: r.only || (Con.pairSub && Con.pairSub !== "__many__" ? Con.pairSub : ""), onlyList: r.onlyList || null, until: Date.now() + r.expiresIn * 1000, expired: false };
    say("");
  } catch (e) { sayErr(e); }
  finally { Con.busy = false; consoleDraw(); }
}
const pairLeft = () => { const left = Math.max(0, Math.round((Con.pair.until - Date.now()) / 1000)); return Math.floor(left / 60) + ":" + pad2(left % 60); };
function conPairBox() {
  const p = Con.pair; if (!p) return null;
  if (p.expired || Date.now() >= p.until) { p.expired = true; return h("p", { class: "muted", style: { margin: "12px 0 0" } }, "That code has expired. Make a new one."); }
  return h("div", { id: "con-pair" },
    h("div", { style: { display: "flex", gap: "10px", alignItems: "center", flexWrap: "wrap" } },
      h("div", { class: "pairbox", id: "con-pair-code", "aria-label": "Pairing code", style: { flex: "1 1 200px" } }, p.code),
      h("button", { type: "button", class: "wbtn", "data-fk": "pc-copy", onclick: (e) => copyWithFeedback(e.currentTarget, p.code, $("#con-pair-code"), "code") }, "Copy")),
    h("p", { class: "muted", style: { margin: "0" } }, "For " + p.email + (p.only ? "  ·  " + serverLabel(p.only) + " only" : p.onlyList ? "  ·  " + p.onlyList.map(serverLabel).join(", ") + " only" : "") + "  ·  expires in ", h("span", { id: "con-pair-left" }, pairLeft()), "  ·  works once"));
}
function conPairTick() {
  const p = Con.pair; if (!p || p.expired) return;
  if (Date.now() >= p.until) { p.expired = true; consoleDraw(); return; }
  const el = $("#con-pair-left"); if (el) el.textContent = pairLeft();
}

async function conRevoke(d) {
  const yes = await confirmBox({ title: d.current ? "Unpair this device?" : "Remove " + d.name + "?",
    text: d.current ? "The app has to be paired again with a new code." : "It loses access at once. To use it again it has to be paired again.", okText: d.current ? "Unpair" : "Remove", danger: true });
  if (!yes) return;
  try {
    await W.post("/devices/" + encodeURIComponent(d.id) + "/revoke", {});
    if (d.current) {
      hostPost("signout"); sessionEnded = true;
      mount($("#app"), h("div", { class: "gate" }, h("div", { class: "card" }, h("h1", null, "Unpaired"), h("p", { class: "muted", style: { fontSize: "13.3px" } }, "You can close this window."))));
      return;
    }
    say("Device removed.");
    conLoadDevices();
  } catch (e) { sayErr(e); }
}

/* ───────── activity log (super-admins) ───────── */
async function conLoadAudit() {
  const ok = ticket("conaudit");
  try {
    const rows = await W.get("/audit");
    if (!ok() || !conAlive() || S.cview !== "activity") return;
    Con.audit = rows; Con.auditErr = null; consoleDraw();
  } catch (e) {
    if (!ok() || !conAlive() || (e && e.name === "AbortError")) return;
    Con.auditErr = e; consoleDraw();
  }
}

function conActivity() {
  const rows = Con.audit, label = (sub) => { const s = S.servers.find((x) => x.sub === sub); return s ? s.label : sub; };
  let body;
  if (Con.auditErr && !rows) body = failCard(Con.auditErr, () => { Con.auditErr = null; consoleDraw(); conLoadAudit(); });
  else if (!rows) body = skel(5);
  else body = h("div", { class: "card" },
    h("div", { class: "gh g-act2" }, h("span", null, "When"), h("span", null, "Who"), h("span", null, "Server"), h("span", null, "What"), h("span", null, "Detail")),
    rows.length ? rows.map((a) => h("div", { class: "r g-act2" },
      h("span", { "data-l": "When" }, fmtWhen(a.at)), h("span", { "data-l": "Who", title: hideAddr(a.actor) }, hideAddr(a.actor)),
      h("span", { "data-l": "Server" }, a.sub ? label(a.sub) : "—"), h("span", { class: "b", "data-l": "What" }, hideAddr(a.action)),
      h("span", { class: "muted", "data-l": "Detail", title: hideAddr(a.detail) }, hideAddr(a.detail)))) : emptyRow("Nothing yet."));
  return [h("h1", { class: "h1", style: { marginBottom: "4px" } }, "Activity log"), h("p", { class: "sub", style: { margin: "0 0 14px" } }, "The last 300 actions across all servers."), body];
}

/* ───────── 2.6: actions on every server of one client (the main administrator) ───────── */
/** The small menu button on a client's header: Message…, Disable all users…, Enable all — each goes to every server of the client at once. */
function clientActions(g) {
  const name = g.client, subs = g.servers.map((s) => s.sub);
  const wrap = h("span", { class: "rel lga", "data-pop": "1" });
  const btn = h("button", { type: "button", class: "lgm", "aria-haspopup": "menu", "aria-expanded": "false", "aria-label": "Actions for " + name, "data-fk": "grpa-" + g.key, title: "Actions for all servers of " + name,
    onclick: (e) => {
      e.stopPropagation();
      if (pop.owner === btn) { closePop(); return; }
      closePop();
      const items = [
        { title: "Message…", desc: "A note on every screen of " + plural(subs.length, "server") + ".", run: () => clientMessageDialog(g) },
        { title: "Disable all users…", desc: "Everyone on these servers is signed out and cannot sign in.", run: () => clientDisable(g) },
        { title: "Enable all", desc: "Everyone who was disabled can sign in again.", run: () => clientEnable(g) },
      ];
      const menu = h("div", { class: "pop", role: "menu", "aria-label": "Actions for " + name },
        items.map((it) => h("button", { type: "button", role: "menuitem", class: "mi", onclick: (ev) => { ev.stopPropagation(); closePop(); it.run(); } }, h("span", { class: "mi-t" }, it.title), h("span", { class: "mi-d" }, it.desc))));
      wrap.appendChild(menu);
      btn.setAttribute("aria-expanded", "true");
      pop.owner = btn;
      pop.close = () => { menu.remove(); btn.setAttribute("aria-expanded", "false"); };
      const first = menu.querySelector("button"); if (first) first.focus();
    } }, icon("more", 16, "currentColor", 2.2));
  wrap.appendChild(btn);
  return wrap;
}

/** Sends one action to the cloud service, which passes it to every server of the client, and tells what each server answered. */
async function clientBulk(g, body, doing) {
  say(doing + "…");
  let r;
  try { r = await W.post("/client/" + encodeURIComponent(g.client) + "/bulk", body); }
  catch (e) { sayErr(e); return null; }
  const bad = (r.results || []).filter((x) => !x.ok);
  const head = (r.done === r.total ? "Done on " : "Done on " + r.done + " of ") + plural(r.total, "server") + ".";
  say(bad.length ? head + " " + bad.map((x) => x.label + ": " + x.error).join(" ") : head, bad.length ? "err" : undefined);
  return r;
}

function clientMessageDialog(g) {
  const ta = h("textarea", { class: "ta", rows: 3, maxlength: 300, id: "cm-msg" });
  ta.value = "Please save your work. The server will restart in 10 minutes.";
  const QUICK = [["Server restarts soon", "Please save your work. The server will restart in 10 minutes."], ["Please sign out", "Please sign out now. Maintenance is starting."], ["Call the office", "Please call the office when you see this."]];
  const dlg = openDialog({
    title: "Message everyone of " + g.client, okText: "Send to " + plural(g.servers.length, "server"),
    body: h("div", null, h("label", { class: "lbl", for: "cm-msg" }, "Message"), ta,
      h("div", { class: "chips2" }, QUICK.map(([l, t]) => h("button", { type: "button", class: "chipb", onclick: () => { ta.value = t; dlg.enable(true); ta.focus(); } }, l))),
      h("p", { class: "note", style: { margin: "12px 0 0" } }, "It appears on the screen of everyone signed in to " + g.servers.map((s) => s.label).join(", ") + ". People who are disconnected do not see it.")),
    onOk: async () => {
      const t = ta.value.trim(); if (!t) throw new Error("Write a message first.");
      await clientBulk(g, { action: "message", text: t }, "Sending");
    },
  });
  ta.addEventListener("input", () => dlg.enable(ta.value.trim().length > 0));
}

async function clientDisable(g) {
  const yes = await confirmBox({ title: "Disable all users of " + g.client + "?", danger: true, okText: "Disable all users",
    text: ["Everyone on " + g.servers.map((s) => s.label).join(", ") + " is signed out within seconds and cannot sign in until you choose Enable all. Administrators are left alone.", "Unsaved work is lost."] });
  if (!yes) return;
  await clientBulk(g, { action: "disable" }, "Disabling");
}

async function clientEnable(g) {
  const yes = await confirmBox({ title: "Enable all users of " + g.client + "?", okText: "Enable all", text: "Everyone who was disabled on " + g.servers.map((s) => s.label).join(", ") + " can sign in again." });
  if (!yes) return;
  await clientBulk(g, { action: "enable" }, "Enabling");
}
