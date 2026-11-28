/* ───────────────────────── Backup: scheduled copies of folders and databases ───────────────────────── */
const Bk = { pg: null, host: null, data: null, wasRunning: false, busy: false, el: {} };
const BK_DB_RE = /^[A-Za-z0-9_\- ]{1,64}$/;
const BK_INST_RE = /^[A-Za-z0-9_\-\\.]{0,64}$/;
const BK_TYPES = [["folder", "A folder or network share"], ["ftp", "FTP or FTPS server"], ["s3", "S3-compatible storage"]];

const bkAlive = () => !!(Bk.pg && document.contains(Bk.pg));
/** The service address is typed without the leading "https://"; the server wants it with. */
function bkEndpoint(v) { v = String(v || "").trim(); return v && !/^https?:\/\//i.test(v) ? "https://" + v : v; }
function fmtBytes(n) {
  n = Number(n) || 0;
  return n >= 1073741824 ? (n / 1073741824).toFixed(1) + " GB" : n >= 1048576 ? Math.round(n / 1048576) + " MB" : n >= 1024 ? Math.round(n / 1024) + " KB" : n + " B";
}

TABS.backup = {
  reset() { Object.assign(Bk, { pg: null, host: null, data: null, wasRunning: false, busy: false, el: {} }); },
  mount(c, fresh) {
    Bk.host = c; Bk.pg = h("div", { class: "pg" }); mount(c, Bk.pg);
    const head = h("div", { class: "pgh" }, h("div", null, h("h1", { class: "h1" }, "Backup"), h("p", { class: "sub" }, "Copies of folders and databases, made on a schedule and kept somewhere safe.")));
    const gate = monitorGate();
    if (gate) { mount(Bk.pg, head, gate); return; }
    if (!isSuper()) { mount(Bk.pg, head, infoCard("Only the main administrator can use this", "Ask the main administrator to set up or change backups.")); return; }
    if (old19()) { mount(Bk.pg, head, need19Card()); return; }
    mount(Bk.pg, head, skel(4));
    bkLoad(!!fresh);
  },
  refresh(force) { if (bkAlive() && Bk.data) bkLoad(!!force); },
  tick(due) {
    if (!bkAlive() || !Bk.data || dialogs.open) return;
    if (Bk.data.running ? due("bk", 3000) : due("bkidle", 60000)) bkLoad(false, true);
  },
};

async function bkLoad(fresh, quiet) {
  const ok = ticket("bk"), gen = S.gen;
  try {
    const d = await M.get("/api/backup", fresh ? { r: rnd() } : null);
    if (!ok() || gen !== S.gen || !bkAlive()) return;
    const finished = Bk.wasRunning && !d.running;
    Bk.data = d; Bk.wasRunning = !!d.running;
    bkDraw();
    if (finished && d.runs && d.runs[0]) say(d.runs[0].jobName + ": " + d.runs[0].message, d.runs[0].ok ? undefined : "err");
  } catch (e) {
    if (!ok() || gen !== S.gen || !bkAlive() || (e && e.name === "AbortError")) return;
    if (quiet && Bk.data) return;
    const head = h("div", { class: "pgh" }, h("h1", { class: "h1" }, "Backup"));
    mount(Bk.pg, head, fail19(e, () => { mount(Bk.pg, head, skel(4)); bkLoad(true); }));
  }
}

/* ───────── what the page shows ───────── */
function bkWhat(j) { return (j.sources || []).map((s) => (s.type === "sql" ? "Database " + s.database : s.path)).join(", ") || "Nothing chosen"; }
function bkWhere(j) {
  const d = j.dest || {};
  if (d.type === "ftp") return (d.tls ? "FTPS " : "FTP ") + (d.host || "") + (d.directory && d.directory !== "/" ? " " + d.directory : "");
  if (d.type === "s3") return "S3 storage " + (d.bucket || "") + (d.prefix ? "/" + d.prefix.replace(/\/$/, "") : "");
  return "Folder " + (d.path || "");
}
function bkWhen(j) {
  const on = (j.days || []).map((v, i) => (v ? i : -1)).filter((i) => i >= 0);
  const days = on.length === 7 ? "Every day" : on.length === 6 && !j.days[6] ? "Monday to Saturday" : on.length === 5 && !j.days[5] && !j.days[6] ? "Monday to Friday" : on.length ? on.map((i) => DAY_NAMES[i]).join(", ") : "No days";
  return days + " at " + clock12(j.time) + "  ·  keeps the last " + (j.keep || 0);
}

function bkDraw() {
  const d = Bk.data; if (!bkAlive() || !d) return;
  const run = d.running, jobs = d.jobs || [], runs = d.runs || [];
  const head = h("div", { class: "pgh" }, h("div", null, h("h1", { class: "h1" }, "Backup"), h("p", { class: "sub" }, jobs.length ? plural(jobs.length, "backup") + " set up." : "No backup is set up yet.")),
    h("div", { class: "acts" }, h("button", { type: "button", class: "wbtn pri", "data-fk": "bk-add", onclick: () => bkEdit(null) }, "Add backup…")));
  const bar = run ? h("div", { class: "card mb bkbar", role: "status" },
    h("div", { class: "top2" }, h("span", { class: "b" }, "Backing up " + ((jobs.find((j) => j.id === run.jobId) || {}).name || "…")),
      h("span", { class: "muted" }, (run.step || "Working…") + (run.percent !== null && run.percent !== undefined ? "  ·  " + Math.round(run.percent) + "%" : ""))),
    run.percent !== null && run.percent !== undefined ? h("div", { class: "meter", role: "img", "aria-label": Math.round(run.percent) + "% done" }, h("i", { style: { width: Math.max(2, Math.min(100, run.percent)) + "%" } })) : null,
    h("div", { style: { marginTop: "10px" } }, h("button", { type: "button", class: "wbtn", "data-fk": "bk-stop", onclick: bkCancel }, "Stop"))) : null;
  const cards = jobs.map((j) => {
    const lr = j.lastRun;
    return h("div", { class: "card mb bkjob", "data-job": j.name },
      h("div", { class: "ph2" }, h("h2", null, j.name), j.enabled ? pill("On", "grn") : pill("Paused", "gry"), j.encrypt ? pill("Encrypted", "blu") : null),
      kvr("What", bkWhat(j)), kvr("Where", bkWhere(j)), kvr("When", bkWhen(j)),
      kvr("Last result", lr ? h("span", null, pill(lr.ok ? "Done" : "Failed", lr.ok ? "grn" : "red"), "  " + fmtWhen(lr.startedAt) + "  ·  " + (lr.message || "")) : h("span", { class: "muted" }, "Not run yet")),
      h("div", { class: "btns" },
        h("button", { type: "button", class: "wbtn", disabled: !!run || Bk.busy, "data-fk": "bk-run-" + j.id, onclick: () => bkRun(j) }, "Run now"),
        h("button", { type: "button", class: "wbtn", "data-fk": "bk-edit-" + j.id, onclick: () => bkEdit(j) }, "Edit…"),
        h("button", { type: "button", class: "wbtn line", "data-fk": "bk-del-" + j.id, onclick: () => bkDelete(j) }, "Delete…")));
  });
  const runsCard = h("div", { class: "card mb" }, h("div", { class: "ph2" }, h("h2", null, "Recent runs")),
    runs.length ? [h("div", { class: "gh g-bkr" }, h("span", null, "When"), h("span", null, "Backup"), h("span", null, "Result"), h("span", null, "Size"), h("span", null, "Details")),
      runs.slice(0, 15).map((r) => h("div", { class: "r g-bkr" }, h("span", { "data-l": "When" }, fmtWhen(r.startedAt)), h("span", { "data-l": "Backup", title: r.jobName }, r.jobName),
        h("span", { "data-l": "Result" }, pill(r.ok ? "Done" : "Failed", r.ok ? "grn" : "red")), h("span", { "data-l": "Size" }, r.ok ? fmtBytes(r.bytes) : "—"),
        h("span", { class: "muted", "data-l": "Details", title: r.message, style: { whiteSpace: "normal" } }, r.message)))] : emptyRow("Nothing has been backed up yet."));
  keepFocus(Bk.pg, () => mount(Bk.pg, head, bar,
    cards.length ? cards : h("div", { class: "card mb" }, emptyRow("Add a backup to copy your folders or databases to a safe place every day.")),
    runsCard,
    d.sqlcmd === false && jobs.some((j) => (j.sources || []).some((s) => s.type === "sql")) ? h("div", { class: "hint2 warn" }, "The SQL Server command line tool is not installed on this server, so database backups will fail until it is.") : null));
}

/* ───────── actions ───────── */
async function bkRun(j) {
  Bk.busy = true;
  try { await M.post("/api/backup", { action: "run", id: j.id }); say("Backup “" + j.name + "” started."); Bk.wasRunning = true; }
  catch (e) { sayErr(e); }
  finally { Bk.busy = false; await bkLoad(true); }
}
async function bkCancel() {
  try { await M.post("/api/backup", { action: "cancel" }); say("The backup stops at the next safe point."); } catch (e) { sayErr(e); }
  bkLoad(true);
}
async function bkDelete(j) {
  const yes = await confirmBox({ title: "Delete the backup “" + j.name + "”?", text: ["It stops running. Copies that were already made stay where they are."], okText: "Delete backup", danger: true });
  if (!yes) return;
  try { await M.post("/api/backup", { action: "delete", id: j.id }); say("The backup was deleted."); } catch (e) { sayErr(e); }
  bkLoad(true);
}

/* ───────── choosing a folder on the server ───────── */
function bkPickFolder() {
  return new Promise((res) => {
    const st = { path: "", parent: "", drives: [], entries: [], loading: true, error: "" };
    const body = h("div");
    let chosen = null;
    const draw = () => {
      if (!dlg.isOpen()) return;
      dlg.enable(!!st.path && !st.loading);
      const items = st.path ? st.entries.map((e) => ({ label: e.name, path: e.path, icon: "folder" })) : st.drives.map((x) => ({ label: x.path + (x.label ? "  " + x.label : ""), path: x.path, icon: "pc" }));
      mount(body,
        h("div", { style: { display: "flex", alignItems: "center", gap: "8px", marginBottom: "8px" } },
          h("button", { type: "button", class: "wbtn sm", disabled: !st.path || st.loading, onclick: () => browse(st.path ? st.parent : "") }, "Up"),
          h("span", { class: "mono", style: { minWidth: "0", overflow: "hidden", textOverflow: "ellipsis", whiteSpace: "nowrap" }, title: st.path }, st.path || "Drives on this server")),
        st.error ? h("div", { class: "hint2 bad", style: { margin: "0 0 8px" } }, st.error) : null,
        h("div", { class: "sugs", style: { maxHeight: "280px" } }, st.loading ? skel(3) : items.length ? items.map((it) => h("button", { type: "button", class: "sug", onclick: () => browse(it.path) },
          h("span", { style: { display: "flex", alignItems: "center", gap: "8px", minWidth: "0" } }, icon(it.icon, 16), h("span", { class: "un1", style: { minWidth: "0" } }, it.label)))) : h("div", { class: "empty" }, "This folder has no folders inside it.")),
        h("p", { class: "note", style: { margin: "8px 0 0" } }, "Open the folder you want to back up, then choose Use this folder."));
    };
    const browse = async (path) => {
      st.loading = true; st.error = ""; draw();
      const ok = ticket("bkbrowse");
      try {
        const d = await M.get("/api/browse", { path });
        if (!ok() || !dlg.isOpen()) return;
        st.path = d.path || ""; st.parent = d.parent || ""; st.entries = d.entries || []; st.drives = d.drives || st.drives; st.loading = false; draw();
      } catch (e) { if (!ok() || !dlg.isOpen()) return; st.loading = false; st.error = errText(e); draw(); }
    };
    const dlg = openDialog({ title: "Choose a folder", okText: "Use this folder", body,
      onOk: () => { if (!st.path) throw new Error("Open a folder first."); chosen = st.path; },
      onClose: (r) => res(r ? chosen : null) });
    draw(); browse("");
  });
}

/* ───────── add or change a backup ───────── */
function bkEdit(job) {
  const d = Bk.data || {};
  const j = job || { name: "", enabled: true, sources: [], days: [true, true, true, true, true, true, false], time: "22:00", keep: 14, encrypt: false, hasPassphrase: false, dest: { type: "folder" } };
  const dst = j.dest || { type: "folder" };
  const st = {
    folders: (j.sources || []).filter((s) => s.type === "folder").map((s) => s.path),
    dbs: (j.sources || []).filter((s) => s.type === "sql").map((s) => ({ database: s.database || "", instance: s.instance || "" })),
    days: (j.days || []).slice(0, 7).concat([false, false, false, false, false, false, false]).slice(0, 7),
    type: dst.type || "folder", encrypt: !!j.encrypt, enabled: j.enabled !== false, clearSecret: false,
  };
  const mem = { secret: "", passphrase: "" };           // typed secrets are kept here, never in the page, until they are saved
  const txt = (id, label, val, extra) => h("div", { class: "dtl" }, h("label", { for: id }, label), h("input", Object.assign({ class: "in", id, value: val === undefined || val === null ? "" : val, autocomplete: "off", "aria-label": label }, extra || {})));
  const E = {
    name: txt("bk-name", "Name", j.name, { maxlength: 40 }),
    time: h("input", { class: "in", id: "bk-time", type: "time", value: j.time || "22:00", "aria-label": "Time of day" }),
    keep: h("input", { class: "in", id: "bk-keep", type: "number", min: 1, max: 90, value: j.keep || 14, "aria-label": "How many copies to keep" }),
  };
  const f = {};      // destination inputs
  const secretBox = (id, label, hasIt) => {
    const inp = h("input", { class: "in", id, type: "password", autocomplete: "new-password", "aria-label": label, placeholder: hasIt ? "Saved. Leave empty to keep it." : "", "data-fk": id });
    return inp;
  };
  const hasSecret = !!dst.hasSecret;
  f.path = txt("bk-path", "Folder or network share", dst.type === "folder" ? dst.path : "", { placeholder: "D:\\Backups or \\\\NAS\\backups" });
  f.fuser = txt("bk-fuser", "Sign-in name (only if the share asks for one)", dst.type === "folder" ? dst.user : "");
  f.host = txt("bk-host", "Server name", dst.type === "ftp" ? dst.host : "");
  f.port = txt("bk-port", "Port", dst.type === "ftp" && dst.port ? dst.port : 21, { type: "number", min: 1, max: 65535 });
  f.dir = txt("bk-dir", "Folder on the server", dst.type === "ftp" ? dst.directory : "/backups");
  f.fuser2 = txt("bk-fuser2", "User name", dst.type === "ftp" ? dst.user : "");
  f.tls = dst.type === "ftp" ? dst.tls !== false : true;
  f.endpoint = txt("bk-endpoint", "Service address", dst.type === "s3" ? dst.endpoint : "", { placeholder: "s3.us-west-1.idrivee2.com" });
  f.region = txt("bk-region", "Region", dst.type === "s3" ? dst.region : "", { placeholder: "us-west-1, or auto" });
  f.bucket = txt("bk-bucket", "Bucket", dst.type === "s3" ? dst.bucket : "");
  f.prefix = txt("bk-prefix", "Folder inside the bucket (optional)", dst.type === "s3" ? dst.prefix : "", { placeholder: "server1/" });
  f.access = txt("bk-access", "Access key", dst.type === "s3" ? dst.accessKey : "");
  f.pathStyle = dst.type === "s3" ? dst.pathStyle !== false : true;
  f.secret = secretBox("bk-secret", "Password or secret key", hasSecret);
  const note = h("p", { class: "note", style: { margin: "6px 0 0" } });
  const pass = secretBox("bk-pass", "Password for the backup files", !!j.hasPassphrase);

  const srcHost = h("div"), destHost = h("div"), passHost = h("div");
  const drawSources = () => {
    keepFocus(srcHost, () => mount(srcHost,
      h("div", { class: "bkh", style: { marginTop: "0" } }, "Folders"),
      st.folders.map((p, i) => h("div", { class: "bksrc" },
        h("input", { class: "in mono", value: p, "aria-label": "Folder to back up", "data-fk": "bk-f-" + i, oninput: (e) => { st.folders[i] = e.target.value; } }),
        h("button", { type: "button", class: "wbtn sm", onclick: async () => { const x = await bkPickFolder(); if (x) { st.folders[i] = x; drawSources(); } } }, "Choose…"),
        h("button", { type: "button", class: "xbtn", "aria-label": "Remove this folder", onclick: () => { st.folders.splice(i, 1); drawSources(); } }, icon("close")))),
      h("div", { style: { display: "flex", gap: "8px", flexWrap: "wrap" } },
        h("button", { type: "button", class: "wbtn", "data-fk": "bk-addf", onclick: async () => { const x = await bkPickFolder(); if (x) { st.folders.push(x); drawSources(); } } }, "Add a folder…"),
        h("button", { type: "button", class: "wbtn", "data-fk": "bk-typef", onclick: () => { st.folders.push(""); drawSources(); const l = srcHost.querySelectorAll('[data-fk^="bk-f-"]'); if (l.length) l[l.length - 1].focus(); } }, "Type a path")),
      h("div", { class: "bkh" }, "SQL Server databases"),
      st.dbs.map((x, i) => h("div", { class: "bksrc" },
        h("input", { class: "in", value: x.database, placeholder: "Database name", "aria-label": "Database name", "data-fk": "bk-d-" + i, oninput: (e) => { x.database = e.target.value; } }),
        h("input", { class: "in", value: x.instance, placeholder: "Server instance (optional)", "aria-label": "Server instance", "data-fk": "bk-i-" + i, oninput: (e) => { x.instance = e.target.value; } }),
        h("button", { type: "button", class: "xbtn", "aria-label": "Remove this database", onclick: () => { st.dbs.splice(i, 1); drawSources(); } }, icon("close")))),
      h("div", null, h("button", { type: "button", class: "wbtn", "data-fk": "bk-addd", onclick: () => { st.dbs.push({ database: "", instance: "" }); drawSources(); const l = srcHost.querySelectorAll('[data-fk^="bk-d-"]'); if (l.length) l[l.length - 1].focus(); } }, "Add a database")),
      d.sqlcmd === false ? h("p", { class: "hint2 warn", style: { margin: "8px 0 0" } }, "The SQL Server command line tool was not found on this server, so databases cannot be backed up yet.") : null));
  };
  const drawDest = () => {
    const rad = BK_TYPES.map(([v, t]) => h("label", null, h("input", { type: "radio", name: "bk-dest", value: v, checked: st.type === v, onchange: () => { st.type = v; drawDest(); } }), t));
    const body = st.type === "folder" ? h("div", null, h("div", { class: "dt" }, f.path, f.fuser), h("div", { class: "dtl", style: { marginTop: "12px" } }, h("label", { for: "bk-secret" }, "Password"), f.secret),
        h("p", { class: "note", style: { margin: "6px 0 0" } }, "Leave the sign-in empty for a folder this server can already open."))
      : st.type === "ftp" ? h("div", null, h("div", { class: "dt" }, f.host, f.port, f.dir, f.fuser2), h("div", { class: "dtl", style: { marginTop: "12px" } }, h("label", { for: "bk-secret" }, "Password"), f.secret),
        chkRow(f.tls, "Use a secure connection (FTPS)", (v) => { f.tls = v; }, { tight: true }))
      : h("div", null, h("div", { class: "dt" }, f.endpoint, f.region, f.bucket, f.prefix, f.access, h("div", { class: "dtl" }, h("label", { for: "bk-secret" }, "Secret key"), f.secret)),
        chkRow(f.pathStyle, "Put the bucket name in the path (most services need this)", (v) => { f.pathStyle = v; }, { tight: true }),
        h("p", { class: "note", style: { margin: "6px 0 0" } }, "Works with any S3-compatible storage, for example IDrive e2."));
    mount(destHost, h("div", { class: "bkrad", role: "radiogroup", "aria-label": "Where the copies go" }, rad), h("div", { style: { marginTop: "12px" } }, body),
      hasSecret && st.type === (dst.type || "folder") ? chkRow(st.clearSecret, "Forget the saved password", (v) => { st.clearSecret = v; }, { tight: true }) : null, note);
  };
  const drawPass = () => mount(passHost,
    chkRow(st.encrypt, "Encrypt with a password", (v) => { st.encrypt = v; drawPass(); }, { tight: true }),
    st.encrypt ? h("div", { style: { marginTop: "6px" } }, h("div", { class: "dtl" }, h("label", { for: "bk-pass" }, "Password for the backup files"), pass),
      h("p", { class: "hint2 warn", style: { margin: "8px 0 0" } }, "Write this password down. Without it a backup cannot be opened, and nobody can get it back.")) : null);

  /* the typed secrets go into memory and out of the page as soon as they are used */
  const takeSecrets = () => {
    if (f.secret.value) { mem.secret = f.secret.value; f.secret.value = ""; f.secret.placeholder = "Typed. Kept until you save."; }
    if (pass.value) { mem.passphrase = pass.value; pass.value = ""; pass.placeholder = "Typed. Kept until you save."; }
  };
  const days = h("div", { class: "bkdays", role: "group", "aria-label": "Days" }, DAY_NAMES.map((n, i) => h("label", null, h("input", { type: "checkbox", checked: !!st.days[i], "aria-label": DAY_LONG[i], onchange: (e) => { st.days[i] = e.target.checked; } }), n)));
  const testLine = h("div", { role: "status", hidden: true, style: { marginTop: "10px" } });

  const sources = () => st.folders.map((p) => p.trim()).filter(Boolean).map((p) => ({ type: "folder", path: p }))
    .concat(st.dbs.filter((x) => x.database.trim() || x.instance.trim()).map((x) => ({ type: "sql", database: x.database.trim(), instance: x.instance.trim() })));
  const destOf = () => {
    const t = st.type;
    const o = t === "folder" ? { type: t, path: f.path.querySelector("input").value.trim(), user: f.fuser.querySelector("input").value.trim() }
      : t === "ftp" ? { type: t, host: f.host.querySelector("input").value.trim(), port: parseInt(f.port.querySelector("input").value, 10) || 21, tls: !!f.tls, directory: f.dir.querySelector("input").value.trim() || "/", user: f.fuser2.querySelector("input").value.trim() }
      : { type: t, endpoint: bkEndpoint(f.endpoint.querySelector("input").value), region: f.region.querySelector("input").value.trim(), bucket: f.bucket.querySelector("input").value.trim(), prefix: f.prefix.querySelector("input").value.trim(), accessKey: f.access.querySelector("input").value.trim(), pathStyle: !!f.pathStyle };
    if (st.clearSecret && t === (dst.type || "folder")) o.clear = true;
    return o;
  };
  const checkDest = (o) => {
    if (o.type === "folder" && !o.path) return "Enter the folder or network share to copy to.";
    if (o.type === "ftp" && (!o.host || o.port < 1 || o.port > 65535)) return "Enter the name of the FTP server and its port.";
    if (o.type === "s3" && (!o.endpoint || !o.bucket)) return "Enter the service address and the bucket name.";
    return "";
  };
  const build = (full) => {
    takeSecrets();
    const o = destOf();
    const name = E.name.querySelector("input").value.trim();
    const keep = parseInt(E.keep.value, 10);
    const srcs = sources();
    if (full) {
      if (!name || name.length > 40) throw new Error("Give the backup a name of up to 40 letters.");
      if (!srcs.length) throw new Error("Choose at least one folder or database to back up.");
      for (const s of srcs) {
        if (s.type === "folder" && !s.path) throw new Error("A folder is empty. Choose it or remove it.");
        if (s.type === "sql" && (!BK_DB_RE.test(s.database) || !BK_INST_RE.test(s.instance))) throw new Error("A database name has letters, numbers, spaces, - and _ only. A server instance has no spaces.");
      }
      if (!st.days.some(Boolean)) throw new Error("Choose at least one day.");
      if (!/^\d{2}:\d{2}$/.test(E.time.value)) throw new Error("Choose the time of day.");
      if (!Number.isInteger(keep) || keep < 1 || keep > 90) throw new Error("Keep between 1 and 90 copies.");
      if (st.encrypt && !j.hasPassphrase && mem.passphrase.length < 8) throw new Error("Choose a password of at least 8 letters for the backup files.");
      if (st.encrypt && mem.passphrase && mem.passphrase.length < 8) throw new Error("The password for the backup files needs at least 8 letters.");
    }
    const err = checkDest(o); if (err) throw new Error(err);
    const out = { name, enabled: st.enabled, sources: srcs, days: st.days.slice(), time: E.time.value, keep, encrypt: st.encrypt, dest: o };
    if (mem.secret) o.secret = mem.secret;
    if (st.encrypt && mem.passphrase) out.passphrase = mem.passphrase;
    return out;
  };

  drawSources(); drawDest(); drawPass();
  const enabledRow = chkRow(st.enabled, "Run on the schedule", (v) => { st.enabled = v; }, { tight: true });
  const dlg = openDialog({ title: job ? "Edit backup" : "Add backup", wide: true, okText: "Save backup",
    body: h("div", null,
      h("div", { class: "dt" }, E.name, h("div", { class: "dtl" }, h("span", null, "\u00a0"), enabledRow)),
      h("div", { class: "bkh" }, "What to back up"), srcHost,
      h("div", { class: "bkh" }, "When"),
      days,
      h("div", { class: "dt", style: { marginTop: "10px" } }, h("div", { class: "dtl" }, h("label", { for: "bk-time" }, "Time of day"), E.time), h("div", { class: "dtl" }, h("label", { for: "bk-keep" }, "Copies to keep"), E.keep)),
      h("div", { class: "bkh" }, "Where to copy it"), destHost, testLine,
      h("div", { class: "bkh" }, "Protection"), passHost),
    extra: [{ text: "Test destination", run: async (hd) => {
      testLine.hidden = true;
      const payload = { action: "test", job: build(false) };
      if (job) payload.id = job.id;
      const r = await M.post("/api/backup", payload);
      testLine.hidden = false;
      testLine.className = "hint2 " + (r && r.ok ? "ok" : "bad");
      testLine.textContent = (r && r.message) || (r && r.ok ? "The destination works." : "The destination did not work.");
      return false;
    } }],
    onOk: async () => {
      const body = { action: "save", job: build(true) };
      if (job) body.id = job.id;
      try { await M.post("/api/backup", body); }
      finally {
        mem.secret = ""; mem.passphrase = ""; if (body.job) { if (body.job.dest) delete body.job.dest.secret; delete body.job.passphrase; }
        f.secret.placeholder = "Type it again."; pass.placeholder = "Type it again.";
      }
      say("Backup “" + body.job.name + "” was saved.");
    },
    onClose: (ok) => { mem.secret = ""; mem.passphrase = ""; f.secret.value = ""; pass.value = ""; if (ok) bkLoad(true); } });
}
