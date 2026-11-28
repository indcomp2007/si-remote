/* ───────────────────────── 2.4: Console → Program versions (automatic updates; super-admins) ─────────────────────────
   The super-admin uploads UserSetup.exe, AdminSetup.exe and ServerSetup.exe here, chooses which version of each is current, and sees how
   many PCs and servers run each version. PCs fetch the current UserSetup themselves at a check-in and install it when idle; servers fetch
   ServerSetup and install it in the night window. Everything goes through the cloud service's /releases routes. */
const Upd = { data: null, err: null, busy: false, kind: "user", version: "", file: null, up: null, window: "" };
const UPD_KINDS = [["user", "UserSetup", "PCs"], ["admin", "AdminSetup", "admin PCs"], ["localadmin", "LocalAdminSetup", "local admin PCs"], ["server", "ServerSetup", "servers"]];   // 2.8: LocalAdminSetup = SI Remote Local Admin
const updKindName = (k) => (UPD_KINDS.find((x) => x[0] === k) || [k, k])[1];
const updAlive = () => conAlive() && S.cview === "updates";
const fmtMb = (n) => (n >= 1048576 ? (n / 1048576).toFixed(1) + " MB" : Math.round((n || 0) / 1024) + " KB");

/** The console nav tab, when the person may see the page. */
function updTab() { return isSuper() ? [["updates", "Program versions"]] : []; }

async function conLoadReleases() {
  const ok = ticket("conrel");
  try {
    const d = await W.get("/releases");
    if (!ok() || !updAlive()) return;
    Upd.data = d; Upd.err = null; if (!Upd.window) Upd.window = d.window || "";
    consoleDraw();
  } catch (e) {
    if (!ok() || !updAlive() || (e && e.name === "AbortError")) return;
    Upd.err = e; consoleDraw();
  }
}

function conUpdates() {
  const d = Upd.data;
  let body;
  if (Upd.err && !d) body = failCard(Upd.err, () => { Upd.err = null; consoleDraw(); conLoadReleases(); });
  else if (!d) body = skel(4);
  else body = [updStoreNote(d), updSummaryCard(d), updUploadCard(d), updListCard(d), updServersCard(d), updWindowCard(d)];
  return [
    h("h1", { class: "h1", style: { marginBottom: "4px" } }, "Program versions"),
    h("p", { class: "sub", style: { margin: "0 0 14px" } }, "Upload a new build, make it current, and every program updates itself: PCs at a check-in when nobody is connected, SI Remote Admin when it starts (or within 6 hours, the admin chooses when to restart), servers in the night window."),
    body,
  ];
}

function updStoreNote(d) {
  if (d.store !== false) return null;
  return h("div", { class: "hint2 warn", style: { margin: "0 0 14px" }, id: "upd-nostore" }, "The file store is not set up on the service yet, so nothing can be uploaded or offered. The operator adds the FILES binding (see the README).");
}

/* ───────── upload ───────── */
function updUploadCard(d) {
  const up = Upd.up;
  const pick = (e) => {
    const f = e.target.files && e.target.files[0];
    Upd.file = f || null;
    if (f) {
      const m = /(\d{1,3}\.\d{1,4}(?:\.\d{1,5})?)/.exec(f.name);
      if (m && !Upd.version) Upd.version = m[1];
      const k = /^localadmin/i.test(f.name) ? "localadmin" : /^admin/i.test(f.name) ? "admin" : /^server/i.test(f.name) ? "server" : /^user/i.test(f.name) ? "user" : null;
      if (k) Upd.kind = k;
    }
    consoleDraw();
  };
  const can = !!Upd.file && !Upd.busy && d.store !== false;   // the version is checked when Upload is clicked, with a sentence
  return h("div", { class: "card mb", id: "upd-upload" },
    h("div", { class: "ph2" }, h("h2", null, "Upload a new version")),
    h("div", { class: "blk" },
      h("form", { style: { display: "flex", gap: "10px", flexWrap: "wrap", alignItems: "flex-end" }, onsubmit: (e) => { e.preventDefault(); updUpload(); } },
        h("div", null, h("label", { class: "lbl", for: "upd-kind" }, "Program"),
          selectEl(UPD_KINDS.map(([v, t]) => [v, t + ".exe"]), Upd.kind, (v) => { Upd.kind = v; consoleDraw(); }, { id: "upd-kind", disabled: Upd.busy })),
        h("div", null, h("label", { class: "lbl", for: "upd-ver" }, "Version"),
          h("input", { class: "in mono", id: "upd-ver", placeholder: "2.4", style: { width: "110px" }, value: Upd.version, disabled: Upd.busy, "aria-label": "Version", oninput: (e) => { Upd.version = e.target.value; } })),
        h("div", null, h("label", { class: "lbl", for: "upd-file" }, "File"),
          h("input", { type: "file", id: "upd-file", accept: ".exe", disabled: Upd.busy, "aria-label": "Program file", onchange: pick })),
        h("button", { type: "submit", class: "wbtn pri", id: "upd-go", disabled: !can }, Upd.busy ? "Uploading…" : "Upload")),
      up ? h("div", { id: "upd-prog", style: { marginTop: "12px" } },
        h("div", { class: "muted", style: { fontSize: "12.5px" } }, up.text),
        h("div", { class: "meter", role: "progressbar", "aria-valuenow": up.pct, "aria-valuemin": 0, "aria-valuemax": 100 }, h("i", { style: { width: up.pct + "%" } }))) : null,
      h("p", { class: "note", style: { margin: "10px 0 0" } }, "The version must be the one built into the program (it shows in the program's title). Up to 100 MB. The service computes the file's fingerprint; PCs and servers check it before installing.")));
}

async function updUpload() {
  const f = Upd.file, kind = Upd.kind, version = Upd.version.trim();
  if (!f || Upd.busy) return;
  if (!/^\d{1,3}\.\d{1,4}(\.\d{1,5})?$/.test(version)) { say("Enter the version as it appears in the program, such as 2.4.", "err"); return; }
  if (f.size > 100 * 1024 * 1024) { say("A program file can be up to 100 MB.", "err"); return; }
  if (Upd.data && Upd.data.items.some((i) => i.kind === kind && i.version === version)
    && !(await confirmBox({ title: "Replace " + updKindName(kind) + " " + version + "?", text: "That version was uploaded before. The new file takes its place; a PC or server that already downloaded the old file checks the fingerprint and fetches this one instead.", okText: "Replace" }))) return;
  Upd.busy = true; Upd.up = { pct: 0, text: "Starting…" }; consoleDraw();
  const xhr = new XMLHttpRequest();
  xhr.open("POST", BASE + "/releases/upload?kind=" + encodeURIComponent(kind) + "&version=" + encodeURIComponent(version));
  xhr.setRequestHeader("X-SIRemote", "1");
  xhr.setRequestHeader("Content-Type", "application/octet-stream");
  xhr.upload.onprogress = (e) => {
    if (!e.lengthComputable || !Upd.up) return;
    Upd.up.pct = Math.round(e.loaded * 100 / e.total); Upd.up.text = "Uploading " + f.name + "  ·  " + fmtMb(e.loaded) + " of " + fmtMb(e.total);
    const el = $("#upd-prog"); if (el) { el.querySelector(".muted").textContent = Upd.up.text; el.querySelector(".meter i").style.width = Upd.up.pct + "%"; el.querySelector(".meter").setAttribute("aria-valuenow", Upd.up.pct); }
  };
  xhr.onload = () => {
    let r = null; try { r = JSON.parse(xhr.responseText); } catch { /* not JSON */ }
    Upd.busy = false; Upd.up = null;
    if (xhr.status >= 200 && xhr.status < 300 && r && r.ok) {
      Upd.file = null; Upd.version = "";
      say(updKindName(kind) + " " + version + " uploaded (" + fmtMb(r.item.size) + "). Make it current when you are ready.");
      conLoadReleases();
    } else say((r && r.error) || readError(xhr.status, r, !!r), "err");
    consoleDraw();
  };
  xhr.onerror = () => { Upd.busy = false; Upd.up = null; say(readError(0), "err"); consoleDraw(); };
  xhr.send(f);
}

/* ───────── the list ───────── */
function updListCard(d) {
  const order = (k) => UPD_KINDS.findIndex((x) => x[0] === k);
  const items = d.items.slice().sort((a, b) => order(a.kind) - order(b.kind) || (b.uploaded || 0) - (a.uploaded || 0));
  const countFor = (i) => {
    const map = i.kind === "server" ? d.servers : i.kind === "user" ? d.pcs : null;
    if (!map) return "—";
    const n = map[i.version] || 0;
    return plural(n, i.kind === "server" ? "server" : "PC");
  };
  const row = (i) => h("div", { class: "r g-rel", "data-rel": i.kind + "/" + i.version },
    h("span", { class: "nm", "data-l": "Program" }, h("span", { class: "nm1" }, updKindName(i.kind) + ".exe"), h("span", { class: "nm2" }, i.by || "")),
    h("span", { class: "mono", "data-l": "Version" }, i.version, i.current ? h("span", null, "  ", pill("Current", "grn")) : null),
    h("span", { "data-l": "Size" }, fmtMb(i.size)),
    h("span", { "data-l": "Uploaded" }, fmtWhen(i.uploaded)),
    h("span", { "data-l": "Running it" }, countFor(i)),
    h("span", null,
      h("a", { class: "wbtn", href: BASE + "/releases/file/" + i.kind + "/" + i.version, download: updKindName(i.kind) + "-" + i.version + ".exe", title: "Download this installer" }, "Download"),
      " ",
      i.current ? h("button", { type: "button", class: "wbtn", disabled: Upd.busy, "data-fk": "rel-withdraw-" + i.kind, onclick: () => updCurrent(i.kind, null) }, "Withdraw")
        : h("button", { type: "button", class: "wbtn pri", disabled: Upd.busy || d.store === false, "data-fk": "rel-current-" + i.kind + "-" + i.version, onclick: () => updCurrent(i.kind, i.version) }, "Make current"),
      " ",
      h("button", { type: "button", class: "wbtn", disabled: Upd.busy || i.current, title: i.current ? "Withdraw it first" : null, "data-fk": "rel-delete-" + i.kind + "-" + i.version, onclick: () => updDelete(i) }, "Delete")));
  const others = (map, label) => {
    const known = new Set(d.items.map((i) => i.version));
    const rest = Object.keys(map || {}).filter((v) => !known.has(v)).sort((a, b) => (versionLess(a, b) ? 1 : -1));
    return rest.length ? h("p", { class: "note", style: { margin: "10px 14px 12px" } }, label + " on other versions: " + rest.map((v) => v + " (" + map[v] + ")").join(", ")) : null;
  };
  return h("div", { class: "card mb", id: "upd-list" },
    h("div", { class: "ph2" }, h("h2", null, "Uploaded versions"), pill(String(items.length), "gry")),
    h("div", { class: "gh g-rel" }, h("span", null, "Program"), h("span", null, "Version"), h("span", null, "Size"), h("span", null, "Uploaded"), h("span", null, "Running it"), h("span")),
    items.length ? items.map(row) : emptyRow("Nothing uploaded yet."),
    others(d.pcs, "PCs"), others(d.servers, "Servers"));
}

async function updCurrent(kind, version) {
  const text = version
    ? (kind === "user" ? "Every PC fetches it at its next check-in and installs it when nobody is connected to a server from it." : kind === "server" ? "Every server fetches it and installs it in the night window (" + (Upd.data.window || "02:00-05:00") + " server time) when nobody is signed in, or after 3 days regardless." : (kind === "localadmin" ? "SI Remote Local Admin" : "SI Remote Admin") + " fetches it when it starts and every 6 hours, then offers \u201cRestart now\u201d; if the admin chooses Later, it installs at the next start.")
    : "No version of " + updKindName(kind) + " is offered any more. " + (kind === "server" ? "Servers" : "PCs") + " that have not installed it yet keep what they have.";
  const yes = await confirmBox({ title: version ? "Make " + updKindName(kind) + " " + version + " current?" : "Withdraw the current " + updKindName(kind) + "?", text, okText: version ? "Make current" : "Withdraw" });
  if (!yes) return;
  Upd.busy = true; consoleDraw();
  try {
    await W.post("/releases/current", { kind, version });
    say(version ? updKindName(kind) + " " + version + " is now the current version." : "Withdrawn.");
    await conLoadReleases();
  } catch (e) { sayErr(e); }
  finally { Upd.busy = false; consoleDraw(); }
}

async function updDelete(i) {
  const yes = await confirmBox({ title: "Delete " + updKindName(i.kind) + " " + i.version + "?", text: "The file is removed from the service. Nothing changes on PCs or servers.", okText: "Delete", danger: true });
  if (!yes) return;
  Upd.busy = true; consoleDraw();
  try {
    await W.del("/releases/" + encodeURIComponent(i.kind) + "/" + encodeURIComponent(i.version));
    say("Deleted.");
    await conLoadReleases();
  } catch (e) { sayErr(e); }
  finally { Upd.busy = false; consoleDraw(); }
}

/* ───────── 2.7: who runs what (per kind), and "Update now" per server ───────── */
const UPD_NOUN = { user: ["PC", "PCs"], admin: ["admin app", "admin apps"], localadmin: ["local admin app", "local admin apps"], server: ["server", "servers"] };
/** "12 PCs on 2.7, 3 waiting (session open), 1 failed" — or what is missing for the sentence. */
function updSummaryLine(kind, s) {
  const [one, many] = UPD_NOUN[kind];
  if (!s || !s.version) return "No version is current.";
  const bits = [plural(s.on, one, many) + " on " + s.version];
  if (kind !== "admin" && kind !== "localadmin") {
    bits.push(s.waiting + " waiting" + (kind === "user" ? " (session open)" : " (night window or people signed in)"));
    bits.push(s.failed + " failed");
    if (s.updating) bits.push(s.updating + " updating now");
  }
  const rest = s.behind - (kind === "admin" || kind === "localadmin" ? 0 : s.waiting + s.failed + (s.updating || 0));
  if (rest > 0) bits.push(rest + " on older versions");
  return bits.join(", ");
}
function updSummaryCard(d) {
  const sm = d.summary;
  if (!sm) return null;   // an older service
  const row = (kind) => h("div", { class: "kvr", "data-kind": kind },
    h("span", { class: "k" }, updKindName(kind) + ".exe"),
    h("span", { class: "v" }, updSummaryLine(kind, sm[kind])));
  return h("div", { class: "card mb", id: "upd-summary" },
    h("div", { class: "ph2" }, h("h2", null, "Who runs the current version")),
    h("div", { class: "blk" }, row("user"), row("admin"), sm.localadmin ? row("localadmin") : null, row("server"),
      h("p", { class: "note", style: { margin: "10px 0 0" } }, "PCs tell the service at every check-in, servers at every report and SI Remote Admin when it checks for an update. A PC waits while someone has a remote screen open; it updates when they close SI Remote.")));
}

/** The monitor's own words about the update, for the server list. */
function updServerState(s, cur) {
  if (!cur) return "—";
  if (!s.behind) return "On " + (s.version || cur);
  if (s.installNow) return "Update requested";
  const u = s.upd && s.upd.version === cur ? s.upd.state : null;
  return u === "downloading" ? "Downloading " + cur : u === "ready" || u === "waiting" ? "Downloaded, waiting" : u === "updating" ? "Updating now" : u === "failed" ? "Update failed" : "Not started";
}
function updServersCard(d) {
  const list = d.serverList;
  if (!Array.isArray(list)) return null;   // an older service
  const cur = d.current && d.current.server;
  const row = (s) => h("div", { class: "r g-srvupd", "data-srv": s.sub },
    h("span", { class: "nm", "data-l": "Server" }, h("span", { class: "nm1" }, s.label), h("span", { class: "nm2 mono" }, s.sub)),
    h("span", { class: "mono", "data-l": "Version" }, s.version || "unknown"),
    h("span", { "data-l": "Update" }, updServerState(s, cur)),
    h("span", null, s.behind ? h("button", { type: "button", class: "wbtn", disabled: Upd.busy || s.installNow || d.store === false, "data-fk": "srv-update-" + s.sub, onclick: () => updInstallNow(s, cur) }, s.installNow ? "Requested" : "Update now") : null));
  return h("div", { class: "card mb", id: "upd-servers" },
    h("div", { class: "ph2" }, h("h2", null, "Servers"), pill(String(list.length), "gry")),
    h("div", { class: "gh g-srvupd" }, h("span", null, "Server"), h("span", null, "Version"), h("span", null, "Update"), h("span")),
    list.length ? list.map(row) : emptyRow("No servers yet."),
    h("p", { class: "note", style: { margin: "10px 14px 12px" } }, cur
      ? "Update now installs ServerSetup " + cur + " within a few minutes, outside the night window. People signed in on that server get a 5-minute notice first; their sessions are not interrupted."
      : "Make a ServerSetup version current to update servers."));
}

async function updInstallNow(s, cur) {
  const yes = await confirmBox({ title: "Update " + s.label + " now?", text: "The server installs ServerSetup " + cur + " within a few minutes instead of waiting for the night window. If people are signed in, they see a notice 5 minutes before; their sessions are not interrupted.", okText: "Update now" });
  if (!yes) return;
  Upd.busy = true; consoleDraw();
  try {
    await W.post("/releases/install-now", { sub: s.sub });
    say(s.label + " will update to " + cur + " within a few minutes.");
    await conLoadReleases();
  } catch (e) { sayErr(e); }
  finally { Upd.busy = false; consoleDraw(); }
}

/* ───────── the server update window ───────── */
function updWindowCard(d) {
  return h("div", { class: "card", id: "upd-window" },
    h("div", { class: "ph2" }, h("h2", null, "Server update window")),
    h("div", { class: "blk" },
      h("form", { style: { display: "flex", gap: "10px", flexWrap: "wrap", alignItems: "flex-end" }, onsubmit: (e) => { e.preventDefault(); updSaveWindow(); } },
        h("div", null, h("label", { class: "lbl", for: "upd-win" }, "Window (server local time)"),
          h("input", { class: "in mono", id: "upd-win", placeholder: "02:00-05:00", style: { width: "140px" }, value: Upd.window, disabled: Upd.busy, oninput: (e) => { Upd.window = e.target.value; const b = $("#upd-win-save"); if (b) b.disabled = Upd.busy || Upd.window.trim() === (d.window || ""); } })),
        h("button", { type: "submit", class: "wbtn", id: "upd-win-save", disabled: Upd.busy || Upd.window.trim() === (d.window || "") }, "Save")),
      h("p", { class: "note", style: { margin: "10px 0 0" } }, "A server installs a new ServerSetup only inside this window, and only when nobody is signed in. If people are signed in every night, it installs on the fourth night anyway. The usage monitor and the link restart; people connected at that moment reconnect by themselves. Now: " + (d.window || "02:00-05:00") + ".")));
}

async function updSaveWindow() {
  const w = Upd.window.trim();
  if (!/^([01]\d|2[0-3]):[0-5]\d-([01]\d|2[0-3]):[0-5]\d$/.test(w)) { say("Enter the window as HH:MM-HH:MM, for example 02:00-05:00.", "err"); return; }
  Upd.busy = true; consoleDraw();
  try {
    const r = await W.post("/releases/window", { window: w });
    if (Upd.data) Upd.data.window = r.window;
    Upd.window = r.window;
    say("Servers update between " + r.window + " (their local time).");
  } catch (e) { sayErr(e); }
  finally { Upd.busy = false; consoleDraw(); }
}
