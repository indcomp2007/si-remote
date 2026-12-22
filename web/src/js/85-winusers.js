/* ───────────────────────── Windows users: the accounts on the server, and its password rules ───────────────────────── */
const Wu = { pg: null, host: null, data: null, err: null, q: "", kind: "", pol: null, polErr: null, work: null, base: "", polSaving: false, busy: false, el: {} };
const WU_NAME_BAD = /["/\\[\]:;|=,+*?<>@]/;

const wuAlive = () => !!(Wu.pg && document.contains(Wu.pg));
const wuCan = () => !!(Wu.data ? Wu.data.canManage : isSuper());
/** 2.1: what the server says about creating users (GET diag), or null for an older server. */
const wuDiag = () => (Wu.data && isObj(Wu.data.diag) ? Wu.data.diag : null);
const wuCanCreate = () => { const d = wuDiag(); return wuCan() && !(d && d.canCreate === false); };
/** The password rules in one sentence, from the diag (or the rules card), or "". */
function wuRuleHint() {
  const d = wuDiag(), pr = (d && isObj(d.passwordRules) ? d.passwordRules : null) || Wu.pol || null; if (!pr) return "";
  const min = Number(pr.minLength) || 0, parts = [];
  if (min > 0) parts.push("at least " + plural(min, "character"));
  if (pr.complexity === true) parts.push("a mix of upper and lower case letters, numbers and symbols");
  return parts.length ? "This server asks for passwords with " + parts.join(" and ") + "." : "";
}

TABS.winusers = {
  reset() { Object.assign(Wu, { pg: null, host: null, data: null, err: null, q: "", pol: null, polErr: null, work: null, base: "", polSaving: false, busy: false, el: {} }); },
  mount(c, fresh) {
    Wu.host = c; Wu.pg = h("div", { class: "pg" }); mount(c, Wu.pg);
    const head = h("div", { class: "pgh" }, h("div", null, h("h1", { class: "h1" }, "Windows users"), h("p", { class: "sub" }, "The accounts people sign in to this server with, and the password rules.")));
    const gate = monitorGate();
    if (gate) { mount(Wu.pg, head, gate); return; }
    if (old19()) { mount(Wu.pg, head, need19Card()); return; }
    mount(Wu.pg, head, skel(5));
    wuLoad(!!fresh);
  },
  refresh(force) { if (wuAlive() && Wu.data) wuLoad(!!force); },
  tick(due) { if (wuAlive() && Wu.data && !dialogs.open && due("wu", 30000)) wuLoad(false, true); },
};

async function wuLoad(fresh, quiet) {
  const ok = ticket("wu"), gen = S.gen, q = fresh ? { r: rnd() } : null;
  try {
    const [list, pol] = await Promise.all([
      M.get("/api/winusers", q),
      M.get("/api/passpolicy", q).then((x) => ({ x }), (e) => ({ e })),
    ]);
    if (!ok() || gen !== S.gen || !wuAlive()) return;
    Wu.data = list; Wu.err = null;
    if (pol.x) { Wu.pol = pol.x; Wu.polErr = null; wuStartPolicy(false); } else if (!Wu.pol) Wu.polErr = pol.e;
    const sig = JSON.stringify(list.domainLogin || {}) + list.mode;
    if (!Wu.el.list || !document.contains(Wu.el.list)) { Wu.domSig = sig; wuBuild(); }
    else {                                   // a later look: redraw only what nobody may be typing into
      if (sig !== Wu.domSig) { Wu.domSig = sig; wuDrawDomain(); }
      wuDrawList();
      if (!wuPolDirty() && !(document.activeElement && Wu.el.pol && Wu.el.pol.contains(document.activeElement))) wuDrawPolicy();
    }
  } catch (e) {
    if (!ok() || gen !== S.gen || !wuAlive() || (e && e.name === "AbortError")) return;
    if (quiet && Wu.data) return;
    const head = h("div", { class: "pgh" }, h("h1", { class: "h1" }, "Windows users"));
    mount(Wu.pg, head, fail19(e, () => { mount(Wu.pg, head, skel(5)); wuLoad(true); }));
  }
}

/* ───────── the page ───────── */
function wuBuild() {
  if (!wuAlive() || !Wu.data) return;
  const d = Wu.data, E = Wu.el = {};
  E.list = h("div", { class: "card mb" });
  E.dom = h("div");
  E.pol = h("div");
  E.search = h("input", { class: "search", placeholder: "Search users", "aria-label": "Search users", value: Wu.q, "data-fk": "wu-q",
    oninput: debounce((e) => { Wu.q = e.target.value; wuDrawList(); }, 120) });
  const where = d.mode === "controller" ? "This server is a domain controller, so these are accounts of the domain " + (d.domain || "") + "."
    : d.mode === "member" ? "These are accounts on this server. It is a member of the domain " + (d.domain || "") + "." : "These are accounts on this server.";
  mount(Wu.pg,
    h("div", { class: "pgh" }, h("div", null, h("h1", { class: "h1" }, "Windows users"), h("p", { class: "sub" }, where)),
      h("div", { class: "acts" }, wuCan() ? h("button", { type: "button", class: "wbtn pri", "data-fk": "wu-add", disabled: !wuCanCreate(), onclick: wuAdd }, "Add user…") : null)),
    wuCan() ? null : h("div", { class: "hint2", style: { margin: "0 0 12px" } }, MULTI ? "Only the main administrator can change Windows users." : "Only the main administrator can change Windows users. This window cannot change them; open SI Remote as the main administrator."),
    wuDiagBanner(),
    wuCan() && !MULTI ? h("p", { class: "note", id: "wu-local", style: { margin: "0 0 12px" } }, "You are in this server's own window. Changes made here apply to this server at once, and the same changes can be made from the SI Remote console.") : null,
    E.dom,
    h("div", { class: "bar" }, h("div", { class: "sbox" }, icon("search", 14), E.search), E.counts = h("div", { class: "wucounts", id: "wu-counts" })),
    E.list,
    E.pol);
  wuDrawDomain(); wuDrawList(); wuDrawPolicy();
}

/** "This server cannot create users because …", before anybody tries. */
function wuDiagBanner() {
  const d = wuDiag(); if (!d) return null;
  const notes = (Array.isArray(d.notes) ? d.notes : []).filter(Boolean);
  if (d.canCreate !== false && !notes.length) return null;
  return h("div", { id: "wu-diag" },
    d.canCreate === false ? h("div", { class: "hint2 warn", id: "wu-diag-reason", style: { margin: "0 0 12px" } },
      hideAddr(d.reason || "This server cannot create users. SI Remote must run as the SYSTEM account on it.")) : null,
    notes.map((n) => h("div", { class: "hint2", style: { margin: "0 0 12px" } }, hideAddr(n))));
}

function wuStates(u) {
  const out = [];
  if (u.signedIn) out.push(pill("Signed in", "grn"));
  if (u.enabled === false) out.push(pill("Disabled", "gry"));
  if (u.locked) out.push(pill("Locked", "red"));
  if (u.admin) out.push(pill("Admin", "blu"));
  if (u.rdp) out.push(pill("Remote Desktop", "gry"));
  return out;
}

/** 2.9: the users counted by kind next to the search; a count is a filter (click it again for everyone). */
const WU_KINDS = [{ id: "admin", label: "Admins", f: (u) => !!u.admin }, { id: "user", label: "Users", f: (u) => !u.admin && u.enabled !== false },
  { id: "disabled", label: "Disabled", f: (u) => u.enabled === false }, { id: "locked", label: "Locked", f: (u) => !!u.locked },
  { id: "signedin", label: "Signed in", f: (u) => !!u.signedIn }, { id: "never", label: "Never signed in", f: (u) => !u.lastLogon }];
function wuDrawCounts() {
  const E = Wu.el, list = (Wu.data && Wu.data.users) || []; if (!E.counts) return;
  mount(E.counts, h("button", { type: "button", class: cx("wuc", !Wu.kind && "on"), onclick: () => { Wu.kind = ""; wuDrawList(); } }, h("b", null, String(list.length)), " total"),
    WU_KINDS.map(({ id, label, f }) => { const n = list.filter(f).length; return n || Wu.kind === id ? h("button", { type: "button", class: cx("wuc", Wu.kind === id && "on"), "aria-pressed": Wu.kind === id,
      onclick: () => { Wu.kind = Wu.kind === id ? "" : id; wuDrawList(); } }, h("b", null, String(n)), " " + label) : null; }));
}
function wuDrawList() {
  const E = Wu.el, d = Wu.data; if (!E.list || !d) return;
  wuDrawCounts();
  const q = Wu.q.trim().toLowerCase();
  const kf = (WU_KINDS.find((k) => k.id === Wu.kind) || { f: null }).f;
  const rows = (d.users || []).filter((u) => (!kf || kf(u)) && (!q || (u.name + " " + (u.fullName || "") + " " + (u.comment || "")).toLowerCase().includes(q)));
  const can = wuCan();
  const gcls = can ? "g-wu" : "g-wu ro";
  const body = rows.map((u) => h("div", { class: "r " + gcls, "data-user": u.name },
    h("span", { class: "c-dev" }, h("span", { class: "nm" }, h("span", { class: "nm1" }, u.name), h("span", { class: "nm2" }, u.fullName || ""))),
    h("span", { "data-l": "State", style: { display: "flex", gap: "4px", flexWrap: "wrap", whiteSpace: "normal" } }, wuStates(u)),
    h("span", { "data-l": "Last sign-in" }, u.lastLogon ? fmtWhen(u.lastLogon) : "Never"),
    can ? h("span", { style: { textAlign: "right", overflow: "visible" } }, actionsMenu("Actions for " + u.name, [
      { title: "Edit…", run: () => wuEdit(u) },
      { title: "Reset password…", run: () => wuReset(u) },
      u.enabled === false ? { title: "Enable", run: () => wuSimple(u, "enable") } : { title: "Disable", run: () => wuSimple(u, "disable") },
    ].concat(u.locked ? [{ title: "Unlock", run: () => wuSimple(u, "unlock") }] : [], [{ title: "Delete…", run: () => wuDelete(u) }]), "wu-" + u.name)) : null));
  const head = h("div", { class: "gh " + gcls }, h("span", null, "User"), h("span", null, "State"), h("span", null, "Last sign-in"), can ? h("span") : null);
  keepFocus(E.list, () => mount(E.list,
    wuUserPending(d, can),   // 4.17
    wuAdminPending(d, can),
    h("div", { class: "ph2" }, h("h2", null, "Users"), pill(String((d.users || []).length), "gry")),
    head,
    body.length ? body : emptyRow((d.users || []).length ? "Nobody matches this search." : "There are no users to show."),
    d.truncated ? h("p", { class: "note", style: { margin: "8px 16px 12px" } }, "Only the first 300 users are shown. Use the search to narrow the list.") : null));
}

/** 4.17: Windows users made outside SI Remote (for example in Computer Management over Remote Desktop), which SI Remote disabled, waiting for approval;
 *  and the last sign-ins the server refused, with the real reason. */
function wuUserPending(d, can) {
  const users = d.users || [];
  const list = (Array.isArray(d.userPending) ? d.userPending : []).filter((x) => { const u = users.find((v) => String(v.name).toLowerCase() === String(x.name).toLowerCase()); return !u || u.enabled === false; });
  const refused = Array.isArray(d.refused) ? d.refused : [];
  if (!list.length && !refused.length) return null;
  return h("div", { class: "blk", id: "wu-user-pending", style: { borderBottom: "1px solid var(--line2)" } },
    list.length ? [
      h("div", { class: "hint2 warn", style: { margin: "0 0 8px" } }, h("b", null, "Waiting for approval. "), "These Windows users were made outside SI Remote, so SI Remote disabled them. Approve one to enable it; it is never disabled again."),
      list.map((x) => h("div", { class: "kvr", "data-held": x.name },
        h("span", { class: "k mono" }, x.name, h("span", { class: "muted", style: { display: "block", fontWeight: "400", fontSize: "12px", fontFamily: "inherit" } }, "Disabled " + (x.at ? fmtWhen(x.at) : ""))),
        h("span", { class: "v" }, can ? h("button", { type: "button", class: "wbtn sm pri", disabled: Wu.busy, "data-fk": "wu-held-" + x.name, onclick: () => wuSimple({ name: x.name }, "enable") }, "Approve and enable") : null))),
    ] : null,
    refused.length ? h("details", { style: { marginTop: list.length ? "10px" : "0" } }, h("summary", { class: "muted" }, "Last refused sign-ins (" + refused.length + ")"),
      refused.map((f) => h("div", { class: "muted", style: { fontSize: "12px", padding: "2px 0" } }, fmtWhen(f.at) + " · " + (f.user || "?") + (f.addr ? " from " + f.addr : "") + " — " + f.why))) : null);
}

/** 4.10: accounts SI Remote took out of Administrators because they were added outside SI Remote; approving one puts it back. */
function wuAdminPending(d, can) {
  const list = Array.isArray(d.adminPending) ? d.adminPending : [];
  if (!list.length) return null;
  return h("div", { class: "blk", id: "wu-admin-pending", style: { borderBottom: "1px solid var(--line2)" } },
    h("div", { class: "hint2 warn", style: { margin: "0 0 8px" } }, "These accounts were added to the Administrators group outside SI Remote, so SI Remote took them out again. Approve one to make it an administrator."),
    list.map((x) => h("div", { class: "kvr", "data-member": x.member },
      h("span", { class: "k mono" }, x.member, h("span", { class: "muted", style: { display: "block", fontWeight: "400", fontSize: "12px", fontFamily: "inherit" } },
        (x.failed ? "Could not be taken out — check the server. " : "Taken out ") + (x.at ? fmtWhen(x.at) : ""))),
      h("span", { class: "v", style: { display: "flex", gap: "6px", justifyContent: "flex-end" } },
        can ? h("button", { type: "button", class: "wbtn sm pri", disabled: Wu.busy, "data-fk": "wu-apr-" + x.member, onclick: () => wuAdminDecide(x.member, true) }, "Approve as administrator") : null,
        can ? h("button", { type: "button", class: "wbtn sm", disabled: Wu.busy, "data-fk": "wu-dis-" + x.member, onclick: () => wuAdminDecide(x.member, false) }, "Keep out") : null))));
}

async function wuAdminDecide(member, approve) {
  if (approve) {
    const yes = await confirmBox({ title: "Make " + member + " an administrator?", text: member + " gets full control of this server again. Approve it only if you know who added it and why.", okText: "Approve" });
    if (!yes) return;
  }
  Wu.busy = true; wuDrawList();
  try {
    const r = await M.post("/api/winuser", { action: approve ? "approve-admin" : "dismiss-admin", member });
    say((r && r.message) || (approve ? member + " is an administrator again." : member + " stays out of Administrators."));
  } catch (e) { sayErr(e); }
  finally { Wu.busy = false; await wuLoad(true); }
}

/* ───────── domain login ───────── */
function wuDrawDomain() {
  const E = Wu.el, d = Wu.data; if (!E.dom || !d) return;
  const dl = d.domainLogin || {};
  if (d.mode !== "member" || !dl.needed) { mount(E.dom); return; }
  if (dl.configured) {
    mount(E.dom, h("div", { class: "card mb" }, h("div", { class: "ph2" }, h("h2", null, "Domain login")),
      h("div", { class: "blk", style: { display: "flex", alignItems: "center", gap: "12px", flexWrap: "wrap", justifyContent: "space-between" } },
        h("span", null, "Using ", h("b", null, dl.account || "a domain login")),
        wuCan() ? h("button", { type: "button", class: "wbtn", "data-fk": "wu-dl-forget", onclick: wuForgetDomain }, "Forget") : null),
      h("div", { class: "blk" }, h("p", { class: "note", style: { margin: "0" } }, "Accounts of the domain are changed with this login. It needs permission to create users."))));
    return;
  }
  const acct = h("input", { class: "in", id: "wu-dl-a", autocomplete: "off", placeholder: "DOMAIN\\name", "aria-label": "Domain account", disabled: !wuCan(), "data-fk": "wu-dl-a" });
  const pw = h("input", { class: "in", id: "wu-dl-p", type: "password", autocomplete: "new-password", "aria-label": "Password of the domain account", disabled: !wuCan(), "data-fk": "wu-dl-p" });
  const btn = h("button", { type: "submit", class: "wbtn pri", disabled: !wuCan(), "data-fk": "wu-dl-save" }, "Save login");
  mount(E.dom, h("div", { class: "card mb" }, h("div", { class: "ph2" }, h("h2", null, "To manage domain accounts, give SI Remote a domain login")),
    h("form", { class: "blk", onsubmit: async (ev) => {
      ev.preventDefault();
      const a = acct.value.trim(), p = pw.value;
      if (!a || !p) { say("Enter the domain account and its password.", "err"); return; }
      btn.disabled = true;
      const body = { action: "domainlogin", account: a, password: p };
      pw.value = "";                                              // the password is held only for this one request
      try { await M.post("/api/winuser", body); body.password = ""; say("The domain login was saved."); await wuLoad(true); }
      catch (e) { body.password = ""; sayErr(e); if (wuAlive()) btn.disabled = false; }
    } },
      h("div", { class: "dt" },
        h("div", { class: "dtl" }, h("label", { for: "wu-dl-a" }, "Account"), acct),
        h("div", { class: "dtl" }, h("label", { for: "wu-dl-p" }, "Password"), pw)),
      h("div", { style: { marginTop: "10px" } }, btn),
      h("p", { class: "note", style: { margin: "10px 0 0" } }, "Accounts of the domain are changed with this login. It needs permission to create users."))));
}
async function wuForgetDomain() {
  const yes = await confirmBox({ title: "Forget the domain login?", text: "SI Remote can then no longer change accounts of the domain.", okText: "Forget" });
  if (!yes) return;
  try { await M.post("/api/winuser", { action: "domainlogin-clear" }); say("The domain login was forgotten."); await wuLoad(true); } catch (e) { sayErr(e); }
}

/* ───────── password fields: typed or made by the server ───────── */
/** A password box with a Generate switch. `get()` gives { password } or { generate: true }; `wipe()` empties the box. */
function wuPasswordField(label) {
  let gen = false;
  const inp = h("input", { class: "in", id: "wu-pw", type: "password", autocomplete: "new-password", "aria-label": label || "Password", "data-fk": "wu-pw" });
  const gbtn = h("button", { type: "button", class: "wbtn", "data-fk": "wu-gen", "aria-pressed": "false", onclick: () => {
    gen = !gen; inp.disabled = gen; inp.value = "";
    inp.placeholder = gen ? "A password will be made for you" : "";
    gbtn.textContent = gen ? "Type my own" : "Generate"; gbtn.setAttribute("aria-pressed", String(gen));
    if (!gen) inp.focus();
  } }, "Generate");
  return {
    node: h("div", { style: { display: "flex", gap: "8px" } }, h("div", { style: { flex: "1", minWidth: "0" } }, inp), gbtn),
    inp,
    get: () => (gen ? { generate: true } : { password: inp.value }),
    isGen: () => gen,
    isEmpty: () => !gen && !inp.value,
    wipe: () => { inp.value = ""; },
  };
}

/** The made password is shown once. Closing the box drops it. */
function wuShowPassword(user, pass) {
  let secret = pass;
  const box = h("div", { class: "keybox", id: "wu-genpw", "aria-label": "New password" }, secret);
  const dlg = openDialog({ title: "Password for " + user, okText: "Done", noCancel: true,
    body: h("div", null, h("p", { style: { margin: "0" } }, "Give this password to " + user + "."), box,
      h("p", { class: "hint2 warn", style: { margin: "0" } }, "Write it down now. It cannot be shown again.")),
    extra: [{ text: "Copy", run: async () => { if (await copyText(secret)) say("Password copied."); else say("Select the password and press Ctrl+C to copy it.", "err"); return false; } }],
    onClose: () => { secret = ""; box.textContent = ""; } });
  return dlg;
}

/* ───────── add, edit, reset, enable/disable, delete ───────── */
function wuAdd() {
  const name = h("input", { class: "in", id: "wu-n", maxlength: 20, autocomplete: "off", "aria-label": "User name" });
  const full = h("input", { class: "in", id: "wu-f", maxlength: 60, autocomplete: "off", "aria-label": "Full name" });
  const pf = wuPasswordField("Password");
  const o = { rdp: true, neverExpires: false, mustChange: false };
  let made = null;
  openDialog({ title: "Add a Windows user", okText: "Add user", wide: true,
    body: h("div", null,
      h("div", { class: "dt" }, h("div", { class: "dtl" }, h("label", { for: "wu-n" }, "User name"), name), h("div", { class: "dtl" }, h("label", { for: "wu-f" }, "Full name (optional)"), full)),
      h("div", { class: "dtl", style: { marginTop: "12px" } }, h("label", { for: "wu-pw" }, "Password"), pf.node),
      wuRuleHint() ? h("p", { class: "note", id: "wu-rule-hint", style: { margin: "6px 0 0" } }, wuRuleHint()) : null,
      h("div", { style: { marginTop: "6px" } },
        chkRow(o.rdp, "Allow Remote Desktop", (v) => { o.rdp = v; }, { tight: true }),
        chkRow(o.neverExpires, "Password never expires", (v) => { o.neverExpires = v; }, { tight: true }),
        chkRow(o.mustChange, "Must change password at next sign-in", (v) => { o.mustChange = v; }, { tight: true }))),
    onOk: async () => {
      const n = name.value.trim();
      if (!n) throw new Error("Enter a user name.");
      if (n.length > 20 || WU_NAME_BAD.test(n)) throw new Error("A user name has 1 to 20 letters or numbers and none of  \" / \\ [ ] : ; | = , + * ? < > @");
      if (pf.isEmpty()) throw new Error("Type a password, or press Generate to have one made.");
      const body = Object.assign({ action: "create", name: n, fullName: full.value.trim(), rdp: o.rdp, neverExpires: o.neverExpires, mustChange: o.mustChange }, pf.get());
      pf.wipe();                                                  // sent once; the page keeps nothing
      let r;
      try { r = await M.post("/api/winuser", body); } finally { body.password = ""; }
      made = r && r.generatedPassword ? { user: n, pass: r.generatedPassword } : null;
      if (r && r.warning) say(hideAddr(r.warning), "err");
      else say((r && r.message) || n + " was created.");
    },
    onClose: (ok) => { if (!ok) return; if (made) { const m = made; made = null; wuShowPassword(m.user, m.pass); } wuLoad(true); } });
}

function wuEdit(u) {
  const full = h("input", { class: "in", id: "wu-f", maxlength: 60, value: u.fullName || "", autocomplete: "off", "aria-label": "Full name" });
  const note = h("input", { class: "in", id: "wu-c", maxlength: 120, value: u.comment || "", autocomplete: "off", "aria-label": "Note" });
  const o = { rdp: !!u.rdp, neverExpires: !!u.neverExpires, mustChange: !!u.mustChange, cannotChange: !!u.cannotChange };
  openDialog({ title: "Edit " + u.name, okText: "Save", wide: true,
    body: h("div", null,
      h("div", { class: "dt" }, h("div", { class: "dtl" }, h("label", { for: "wu-f" }, "Full name"), full), h("div", { class: "dtl" }, h("label", { for: "wu-c" }, "Note"), note)),
      h("div", { style: { marginTop: "10px" } },
        chkRow(o.rdp, "Allow Remote Desktop", (v) => { o.rdp = v; }, { tight: true }),
        chkRow(o.neverExpires, "Password never expires", (v) => { o.neverExpires = v; }, { tight: true }),
        chkRow(o.mustChange, "Must change password at next sign-in", (v) => { o.mustChange = v; }, { tight: true }),
        chkRow(o.cannotChange, "The user cannot change the password", (v) => { o.cannotChange = v; }, { tight: true }))),
    onOk: async () => {
      const body = { action: "update", name: u.name };
      if (full.value.trim() !== (u.fullName || "")) body.fullName = full.value.trim();
      if (note.value.trim() !== (u.comment || "")) body.comment = note.value.trim();
      for (const k of ["rdp", "neverExpires", "mustChange", "cannotChange"]) if (o[k] !== !!u[k]) body[k] = o[k];
      if (Object.keys(body).length === 2) return true;
      const r = await M.post("/api/winuser", body);
      say((r && r.message) || u.name + " was updated.");
    },
    onClose: (ok) => { if (ok) wuLoad(true); } });
}

function wuReset(u) {
  const pf = wuPasswordField("New password");
  const o = { mustChange: true };
  let made = null;
  openDialog({ title: "Reset the password of " + u.name, okText: "Reset password",
    body: h("div", null,
      h("div", { class: "dtl" }, h("label", { for: "wu-pw" }, "New password"), pf.node),
      h("div", { style: { marginTop: "6px" } }, chkRow(o.mustChange, "Must change password at next sign-in", (v) => { o.mustChange = v; }, { tight: true })),
      h("p", { class: "note", style: { margin: "6px 0 0" } }, "This also unlocks the account if it was locked.")),
    onOk: async () => {
      if (pf.isEmpty()) throw new Error("Type a password, or press Generate to have one made.");
      const body = Object.assign({ action: "reset", name: u.name, mustChange: o.mustChange }, pf.get());
      pf.wipe();
      let r;
      try { r = await M.post("/api/winuser", body); } finally { body.password = ""; }
      made = r && r.generatedPassword ? { user: u.name, pass: r.generatedPassword } : null;
      say((r && r.message) || "The password of " + u.name + " was changed.");
    },
    onClose: (ok) => { if (!ok) return; if (made) { const m = made; made = null; wuShowPassword(m.user, m.pass); } wuLoad(true); } });
}

async function wuSimple(u, action) {
  try {
    const r = await M.post("/api/winuser", { action, name: u.name });
    say((r && r.message) || (action === "enable" ? u.name + " was enabled." : action === "disable" ? u.name + " was disabled." : u.name + " was unlocked."));
    await wuLoad(true);
  } catch (e) { sayErr(e); }
}

async function wuDelete(u) {
  const yes = await confirmBox({ title: "Delete " + u.name + "?", text: ["The account is deleted and " + u.name + " can no longer sign in.", "Their files stay on the server's disk; this does not delete them."], okText: "Delete user", danger: true });
  if (!yes) return;
  try {
    const r = await M.post("/api/winuser", { action: "delete", name: u.name });
    say((r && r.message) || u.name + " was deleted.");
    await wuLoad(true);
  } catch (e) { sayErr(e); }
}

/* ───────── password rules ───────── */
const WU_RULES = [
  ["minLength", "Shortest password", "letters", 0, 20, "0 means no minimum"],
  ["maxAgeDays", "Change after", "days", 0, 999, "0 means never"],
  ["minAgeDays", "Keep at least", "days", 0, 998, "before it can be changed again"],
  ["history", "Remember the last", "passwords", 0, 24, "so they cannot be used again"],
  ["lockoutAttempts", "Lock after", "wrong tries", 0, 999, "0 means never lock"],
  ["lockoutMinutes", "Locked for", "minutes", 1, 99999, ""],
  ["resetCounterMinutes", "Count wrong tries for", "minutes", 1, 99999, ""],
];
function wuStartPolicy(force) {
  const p = Wu.pol; if (!p) return;
  if (force || !Wu.work || JSON.stringify(Wu.work) === Wu.base) {
    Wu.work = {}; for (const r of WU_RULES) Wu.work[r[0]] = p[r[0]] === undefined || p[r[0]] === null ? 0 : p[r[0]];
    Wu.work.complexity = p.complexity === null || p.complexity === undefined ? null : !!p.complexity;
    Wu.base = JSON.stringify(Wu.work);
  }
}
const wuPolDirty = () => !!Wu.work && JSON.stringify(Wu.work) !== Wu.base;

function wuDrawPolicy() {
  const E = Wu.el; if (!E.pol) return;
  const p = Wu.pol;
  const head = h("div", { class: "ph2" }, h("h2", null, "Password rules"), h("span", { class: "muted" }, "Apply to every account on this server"));
  if (!p) {
    mount(E.pol, h("div", { class: "card mb" }, head, Wu.polErr ? h("div", { style: { padding: "12px 16px" } }, fail19(Wu.polErr, () => wuLoad(true))) : skel(3)));
    return;
  }
  if (!Wu.work) wuStartPolicy(true);
  const w = Wu.work, edit = !!p.editable;
  const fields = WU_RULES.map(([k, label, unit, lo, hi, hint]) => h("div", { class: "dtl" },
    h("label", { for: "pr-" + k }, label + " (" + unit + ")"),
    h("input", { class: "in", id: "pr-" + k, type: "number", min: lo, max: hi, step: 1, value: w[k], disabled: !edit, "data-fk": "pr-" + k,
      oninput: (e) => { const n = parseInt(e.target.value, 10); w[k] = Number.isFinite(n) ? n : lo; wuDrawPolBar(); } }),
    hint ? h("span", { class: "muted", style: { fontSize: "11.5px" } }, hint) : null));
  E.polBar = h("div", { class: "savebar flat" });
  const notes = [];
  if (p.source === "domain") notes.push(h("div", { class: "hint2", style: { margin: "0 0 12px" } }, "This server takes its password rules from the domain. Change them in Group Policy."));
  else if (!edit) notes.push(h("div", { class: "hint2", style: { margin: "0 0 12px" } }, "Only the main administrator can change the password rules."));
  const prompt = p.rdpPrompt && p.rdpPrompt.alwaysPrompt ? h("div", { class: "blk" },
    chkRow(true, "Windows asks for a password every time (Remote Desktop)", () => {}, { disabled: true, sub: "While this is on, a PC cannot remember the password, so people type it at every connection." + (p.rdpPrompt.forcedBy === "policy" ? " A Windows policy sets this; it may come back." : "") }),
    edit ? h("div", { style: { padding: "4px 0 0 26px" } }, h("button", { type: "button", class: "wbtn", "data-fk": "pr-stop", onclick: wuStopAsking }, "Stop asking")) : null) : null;
  mount(E.pol, h("div", { class: "card mb" }, head,
    h("div", { class: "blk" }, notes, h("div", { class: "dt" }, fields),
      h("div", { style: { marginTop: "10px" } },
        w.complexity === null ? h("p", { class: "muted", style: { margin: "0" } }, "Whether passwords must be complex could not be read from this server.")
          : chkRow(w.complexity, "Passwords must be complex (mixed letters, numbers and symbols)", (v) => { w.complexity = v; wuDrawPolBar(); }, { tight: true, disabled: !edit, fk: "pr-cx" })),
      p.source === "local" && edit ? h("p", { class: "note", style: { margin: "8px 0 0" } }, "Changing the lockout rules does not touch accounts that are already locked.") : null),
    prompt,
    edit ? E.polBar : null));
  wuDrawPolBar();
}

function wuDrawPolBar() {
  const bar = Wu.el.polBar; if (!bar) return;
  const dirty = wuPolDirty(), p = Wu.pol || {};
  keepFocus(bar, () => mount(bar, h("span", { class: "sbt", role: "status" }, dirty ? "You have unsaved changes to the password rules." : "These rules apply to new passwords."),
    h("div", { class: "sbb" },
      h("button", { type: "button", class: "wbtn", "data-fk": "pr-discard", disabled: !dirty || Wu.polSaving, onclick: () => { Wu.work = null; wuStartPolicy(true); wuDrawPolicy(); } }, "Discard"),
      h("button", { type: "button", class: "wbtn pri", "data-fk": "pr-save", disabled: !dirty || Wu.polSaving || !p.editable, onclick: wuSavePolicy }, Wu.polSaving ? "Saving…" : "Save password rules"))));
}

function wuCheckRules(w) {
  for (const [k, label, , lo, hi] of WU_RULES) {
    if (!Number.isInteger(w[k]) || w[k] < lo || w[k] > hi) return label + " must be between " + lo + " and " + hi + ".";
  }
  if (w.maxAgeDays > 0 && w.minAgeDays > w.maxAgeDays) return "“Keep at least” cannot be longer than “Change after”.";
  if (w.resetCounterMinutes > w.lockoutMinutes) return "Counting wrong tries cannot take longer than the time an account stays locked.";
  return "";
}

async function wuSavePolicy() {
  const w = Wu.work, base = JSON.parse(Wu.base); if (!w) return;
  const bad = wuCheckRules(w); if (bad) { say(bad, "err"); return; }
  const body = {};
  for (const k of Object.keys(w)) if (w[k] !== base[k] && w[k] !== null) body[k] = w[k];
  if (!Object.keys(body).length) return;
  Wu.polSaving = true; wuDrawPolBar();
  try {
    Wu.pol = await M.post("/api/passpolicy", body);
    Wu.work = null; wuStartPolicy(true);
    say("The password rules were saved.");
  } catch (e) { sayErr(e); }
  finally { Wu.polSaving = false; if (wuAlive()) wuDrawPolicy(); }
}

async function wuStopAsking() {
  try {
    Wu.pol = await M.post("/api/passpolicy", { rdpPrompt: { alwaysPrompt: false } });
    if (Wu.work && !wuPolDirty()) { Wu.work = null; wuStartPolicy(true); }
    say(Wu.pol.rdpPrompt && Wu.pol.rdpPrompt.alwaysPrompt ? "Windows still asks for a password. A Windows policy sets this." : "Windows no longer asks for a password every time.", Wu.pol.rdpPrompt && Wu.pol.rdpPrompt.alwaysPrompt ? "err" : undefined);
    if (wuAlive()) wuDrawPolicy();
  } catch (e) { sayErr(e); }
}
