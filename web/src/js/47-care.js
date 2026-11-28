/* ───────────────────────── 2.9: Care requests, Remote help, Permission history ───────────────────────── */

/* ───────── Care requests: one box used in Console → Care requests and in an organisation (Local → Care requests) ───────── */
const CARE_FILTERS = [["active", "Open"], ["forwarded", "Forwarded"], ["answered", "Answered"], ["closed", "Closed"], ["all", "All"]];
const careStatusPill = (x) => x.status === "closed" ? pill("Closed", "gry") : x.status === "answered" ? pill("Answered", "grn")
  : x.forwarded ? pill(isSuper() ? "Forwarded to us" : "Forwarded to Solution Infotech", "blu") : pill("Open", "amb");

function careBox(opts) {
  const o = opts || {};
  const st = { filter: isSuper() && !o.org ? "forwarded" : "active", q: "", page: 0, data: null, err: null, gen: 0 };
  const box = h("div", { class: "card", id: o.id || "care-box" });
  const load = async () => {
    const g = ++st.gen;
    try {
      const q = { status: st.filter === "forwarded" || st.filter === "all" ? "" : st.filter, forwarded: st.filter === "forwarded" ? 1 : "", q: st.q, page: st.page, org: o.org || "", r: rnd() };
      const d = await W.get("/care" + qs(q));
      if (g !== st.gen) return;
      st.data = d; st.err = null;
    } catch (e) { if (g !== st.gen) return; st.err = e; }
    draw();
  };
  const search = h("input", { class: "in", placeholder: "Search", "aria-label": "Search care requests", style: { width: "200px" }, oninput: debounce((e) => { st.q = e.target.value.trim(); st.page = 0; load(); }, 300) });
  const body = h("div");
  const head = h("div", { class: "ph2" });
  function draw() {
    const d = st.data, c = (d && d.counts) || {};
    mount(head, h("div", { class: "wucounts" }, CARE_FILTERS.map(([id, t]) => h("button", { type: "button", class: cx("wuc", st.filter === id && "on"), "aria-pressed": st.filter === id, "data-fk": "care-f-" + id,
      onclick: () => { st.filter = id; st.page = 0; load(); } }, id === "active" && c.open ? h("b", null, num(c.open)) : id === "forwarded" && c.forwarded ? h("b", null, num(c.forwarded)) : id === "answered" && c.answered ? h("b", null, num(c.answered)) : null, (id === "forwarded" && isSuper() ? " Forwarded to us" : " " + t)))),
      h("div", { class: "grow" }), search, h("button", { type: "button", class: "wbtn sm", onclick: load }, "Refresh"));
    if (st.err && !d) { mount(body, errCard(st.err, load)); return; }
    if (!d) { mount(body, h("div", { style: { padding: "14px" } }, skel(4))); return; }
    const rows = (d.items || []).map((x) => h("div", { class: "r g-care click", "data-care": x.id, onclick: () => careDialog(x, load) },
      h("span", { "data-l": "When" }, fmtWhen(x.created)),
      h("span", { "data-l": "PC" }, h("b", null, x.alias || x.pc), x.alias ? h("span", { class: "muted" }, " " + x.pc) : null, h("div", { class: "muted" }, x.server)),
      h("span", { "data-l": "Person" }, x.user || "—"),
      h("span", { "data-l": "Request", class: "brpage" }, h("b", null, x.subject), x.text ? h("span", { class: "muted" }, x.text) : null),
      h("span", { "data-l": "Status" }, careStatusPill(x))));
    mount(body, h("div", { class: "gh g-care" }, h("span", null, "When"), h("span", null, "PC"), h("span", null, "Person"), h("span", null, "Request"), h("span", null, "Status")),
      rows.length ? rows : emptyRow(st.q ? "No request matches." : "No requests here."),
      pager(d.page || 0, d.pages || 1, d.total || 0, (n) => { st.page = n; load(); }, d.pageSize || 30),
      h("p", { class: "note", style: { margin: "8px 14px 12px" } }, "People ask with “Ask for help” on the sign-in screen of SI Remote or the SI Remote Care icon on their desktop. The admins of the server and the local admins who look after the PC get an e-mail." + (isSuper() ? "" : " Forward a request to send it to Solution Infotech.")));
  }
  mount(box, head, body);
  draw(); load();
  return box;
}

function careDialog(x, reload) {
  const reply = h("textarea", { class: "in", rows: 4, placeholder: "Your answer (the person sees it in the Care window)", "aria-label": "Answer", style: { width: "100%" } });
  const act = async (action, text, okText) => {
    try { const r = await W.post("/care/" + x.id, { action, text: text || "" }); say(okText); dlg.close(true); reload(); return r; }
    catch (e) { dlg.error(errText(e)); return null; }
  };
  const log = (x.log || []).slice().reverse().map((l) => h("div", { class: "carelog" }, h("span", { class: "muted" }, fmtWhen(l.at)), " ", h("b", null, l.what), " · ", l.by || "", l.text ? h("div", { class: "carelt" }, l.text) : null));
  const body = h("div", { class: "carebox" },
    h("div", { class: "orow" }, careStatusPill(x), h("span", { class: "muted" }, [x.user, (x.alias || x.pc) + (x.alias ? " (" + x.pc + ")" : ""), x.server, fmtWhen(x.created)].filter(Boolean).join(" · "))),
    x.text ? h("p", { class: "caretext" }, x.text) : h("p", { class: "muted" }, "No details were written."),
    x.phone ? h("p", null, "Phone: ", h("b", { class: "mono" }, x.phone)) : null,
    x.shot ? h("a", { href: BASE + "/care/" + x.id + "/shot", target: "_blank", rel: "noopener", class: "careshot" }, h("img", { src: BASE + "/care/" + x.id + "/shot", alt: "Picture of the person's screen", loading: "lazy" })) : null,
    x.reply ? h("div", { class: "hint2 ok" }, h("b", null, "Answer from " + (x.repliedBy || "an admin") + ": "), x.reply) : null,
    x.status !== "closed" ? reply : null,
    log.length ? h("details", { class: "progs" }, h("summary", null, "History (" + log.length + ")"), log) : null);
  const extra = [];
  if (x.canAssist) extra.push({ text: "Remote help…", run: () => { dlg.close(true); assistStart({ sub: x.sub, pc: x.pcId, name: x.alias || x.pc, care: x.id }); return false; } });
  if (x.canForward && !x.forwarded && x.status !== "closed") extra.push({ text: "Forward to Solution Infotech", run: () => act("forward", reply.value.trim(), "Forwarded to Solution Infotech.").then(() => false) });
  extra.push(x.status === "closed" ? { text: "Open again", run: () => act("reopen", "", "Opened again.").then(() => false) } : { text: "Close request", run: () => act("close", reply.value.trim(), "Closed.").then(() => false) });
  const dlg = openDialog({ title: x.subject, wide: true, body, okText: "Send answer", noOk: x.status === "closed", cancelText: "Close", extra,
    onOk: async () => { const t = reply.value.trim(); if (!t) throw new Error("Write the answer first."); await act("reply", t, "Answer sent. The person sees it at the PC's next check-in."); return false; } });
}

/* ───────── Remote help: ask, wait for the person's OK, watch (and click and type when allowed) ───────── */
/* 4.7: Remote help on the help server (MeshCentral). The person on the PC is asked there; the screen opens in its own window
   (the Windows program), the phone app's own screen or a new browser tab. Without the help server, or before the PC has the help
   agent, the earlier way below is used. */
async function assistStart(t) {
  if (S.me && S.me.features && S.me.features.mesh) {
    try {
      const r = await W.post("/mesh/open", { sub: t.sub, pc: t.pc });
      if (r && r.url) { helpOpen(r.url, t.name); return; }
    } catch (e) {
      if (!(e && e.status === 409 && e.data && e.data.fallback)) { sayErr(e); return; }
      // not installed on that PC yet: the earlier way
    }
  }
  assistStartOld(t);
}
function helpOpen(url, name) {
  if (inHost()) { hostPostData({ type: "help", url, name }); say("Remote help is opening for " + name + ". The person is asked first."); return; }
  const w = window.open(url, "_blank");   // not "noopener": with it every browser returns null even when the tab opened
  if (w) { try { w.opener = null; } catch { /* already separate */ } say("Remote help opened in a new tab for " + name + ". The person is asked first."); return; }
  openDialog({ title: "Remote help · " + name, okText: "Close", body: h("div", null,
    h("p", { style: { margin: "0 0 10px" } }, "The browser blocked the new tab."),
    h("p", null, h("a", { href: url, target: "_blank", rel: "noopener" }, "Open Remote help for " + name))) });
}

function assistStartOld(t) {
  let control = false;
  openDialog({ title: "Remote help · " + t.name, okText: "Ask the person",
    body: h("div", null,
      h("p", { style: { margin: "0 0 10px" } }, "The person at " + t.name + " is asked first and sees who is asking. Nothing is shown until they allow it, and they can stop it at any time."),
      chkRow(false, "Also ask to use their mouse and keyboard", (v) => { control = v; }, { tight: true, sub: "They can still allow watching only." }),
      h("p", { class: "note", style: { margin: "10px 0 0" } }, "The PC must be on and signed in. It hears of the request within about 15 seconds.")),
    onOk: async () => {
      const r = await W.post("/assist", { sub: t.sub, pc: t.pc, control, care: t.care || "" });
      setTimeout(() => assistViewer(r.id, t.name), 0);
    } });
}

const ASV = { id: "", el: null, img: null, status: null, seq: 0, timer: null, frameTimer: null, info: null, q: [], sendTimer: null, url: "", control: false, live: false };
function assistViewer(id, name) {
  assistClose(true);
  ASV.id = id; ASV.seq = 0; ASV.control = false; ASV.live = false; ASV.q = [];
  ASV.status = h("span", { class: "asv-st", id: "asv-status" }, "Waiting for the person at " + name + " to allow it…");
  ASV.img = h("img", { class: "asv-img", alt: "The screen of " + name, draggable: "false" });
  const stage = h("div", { class: "asv-stage", tabindex: "0" }, ASV.img, h("div", { class: "asv-wait", id: "asv-wait" }, h("div", { class: "spinner" }), "Asking " + name + "…"));
  ASV.el = h("div", { class: "asv", role: "dialog", "aria-label": "Remote help · " + name },
    h("div", { class: "asv-bar" }, h("b", null, "Remote help · " + name), ASV.status, h("div", { class: "grow" }),
      h("button", { type: "button", class: "wbtn sm", "data-fk": "asv-full", onclick: () => { try { ASV.el.requestFullscreen(); } catch { /* not allowed */ } } }, "Full screen"),
      h("button", { type: "button", class: "wbtn sm dng", "data-fk": "asv-stop", onclick: () => assistClose(false) }, "Stop")),
    stage);
  document.body.appendChild(ASV.el);
  assistWire(stage);
  ASV.timer = setInterval(assistPoll, 1500);
  ASV.frameTimer = setInterval(assistFrame, 400);
  assistPoll();
}

async function assistPoll() {
  if (!ASV.id) return;
  try {
    const s = await W.get("/assist/" + ASV.id + "?r=" + rnd());
    if (!ASV.id) return;
    ASV.control = !!s.control;
    if (s.status === "asking") ASV.status.textContent = "Waiting for the person to allow it…";
    else if (s.status === "live") {
      ASV.live = true;
      ASV.status.textContent = s.control ? "You can see the screen and use the mouse and keyboard. Click the picture first to type." : "You can see the screen (watching only).";
      const w = $("#asv-wait"); if (w && ASV.seq > 0) w.remove();
    } else {
      const why = s.status === "denied" ? "The person did not allow it." : s.status === "expired" ? "Nobody answered on the PC." : (s.endReason || "The session ended.");
      assistEnded(why);
    }
  } catch (e) { if (ASV.id) ASV.status.textContent = errText(e); }
}

async function assistFrame() {
  if (!ASV.id || !ASV.live || ASV.busy) return;
  ASV.busy = true;
  try {
    const r = await rawFetch(BASE + "/assist/" + ASV.id + "/frame?after=" + ASV.seq + "&r=" + rnd(), {});
    if (r.status === 200) {
      const seq = parseInt(r.headers.get("X-Seq") || "0", 10) || ASV.seq + 1;
      const blob = await r.blob();
      if (!ASV.id) return;
      const url = URL.createObjectURL(blob);
      ASV.img.src = url;
      if (ASV.url) URL.revokeObjectURL(ASV.url);
      ASV.url = url; ASV.seq = seq;
      const w = $("#asv-wait"); if (w) w.remove();
    }
  } catch { /* the next try */ }
  finally { ASV.busy = false; }
}

function assistWire(stage) {
  const pos = (e) => { const r = ASV.img.getBoundingClientRect(); return { x: (e.clientX - r.left) / r.width, y: (e.clientY - r.top) / r.height, inside: e.clientX >= r.left && e.clientX <= r.right && e.clientY >= r.top && e.clientY <= r.bottom }; };
  let down = null;
  const btn = (e) => (e.button === 2 ? "right" : e.button === 1 ? "middle" : "left");
  ASV.img.addEventListener("mousedown", (e) => { if (!ASV.control) return; e.preventDefault(); stage.focus(); down = Object.assign(pos(e), { b: btn(e), cx: e.clientX, cy: e.clientY }); });
  ASV.img.addEventListener("mouseup", (e) => {
    if (!ASV.control || !down) return;
    e.preventDefault();
    const p = pos(e), moved = Math.abs(e.clientX - down.cx) + Math.abs(e.clientY - down.cy) > 6;
    if (moved) assistQueue([{ t: "down", x: down.x, y: down.y, b: down.b }, { t: "move", x: p.x, y: p.y }, { t: "up", x: p.x, y: p.y, b: down.b }]);
    else assistQueue([{ t: "click", x: down.x, y: down.y, b: down.b }]);
    down = null;
  });
  ASV.img.addEventListener("contextmenu", (e) => e.preventDefault());
  ASV.img.addEventListener("wheel", (e) => { if (!ASV.control) return; e.preventDefault(); const p = pos(e); assistQueue([{ t: "wheel", d: e.deltaY > 0 ? 1 : -1, x: p.x, y: p.y }]); }, { passive: false });
  stage.addEventListener("keydown", (e) => {
    if (!ASV.control) return;
    const mods = e.ctrlKey || e.altKey || e.metaKey;
    if (e.key.length === 1 && !mods) { e.preventDefault(); const last = ASV.q[ASV.q.length - 1]; if (last && last.t === "text") last.s += e.key; else assistQueue([{ t: "text", s: e.key }]); return; }
    const named = ["Enter", "Tab", "Escape", "Backspace", "Delete", "Home", "End", "PageUp", "PageDown", "ArrowUp", "ArrowDown", "ArrowLeft", "ArrowRight", "Insert"].includes(e.key) || /^F([1-9]|1[0-2])$/.test(e.key);
    const k = named ? e.key : e.key.length === 1 && /[A-Za-z0-9]/.test(e.key) ? e.key.toLowerCase() : e.key === " " ? " " : null;
    if (!k) return;
    e.preventDefault();
    assistQueue([{ t: "key", k, ctrl: e.ctrlKey, alt: e.altKey, shift: e.shiftKey && named, win: e.metaKey }]);
  });
}

function assistQueue(events) {
  ASV.q.push(...events);
  if (!ASV.sendTimer) ASV.sendTimer = setTimeout(assistSend, 120);
}
async function assistSend() {
  ASV.sendTimer = null;
  if (!ASV.id || !ASV.q.length) return;
  const events = ASV.q.splice(0, 60);
  try { await W.post("/assist/" + ASV.id + "/input", { events }); } catch (e) { ASV.status.textContent = errText(e); }
  if (ASV.q.length) ASV.sendTimer = setTimeout(assistSend, 120);
}

function assistEnded(why) {
  clearInterval(ASV.timer); clearInterval(ASV.frameTimer); ASV.timer = null; ASV.frameTimer = null;
  ASV.id = ""; ASV.live = false;
  if (ASV.status) ASV.status.textContent = why;
  const w = $("#asv-wait"); if (w) mount(w, why);
}

function assistClose(quiet) {
  const id = ASV.id;
  clearInterval(ASV.timer); clearInterval(ASV.frameTimer); if (ASV.sendTimer) clearTimeout(ASV.sendTimer);
  ASV.timer = null; ASV.frameTimer = null; ASV.sendTimer = null; ASV.id = ""; ASV.live = false;
  if (id) W.post("/assist/" + id + "/stop", {}).catch(() => { /* it ends by itself within a minute */ });
  if (ASV.url) { URL.revokeObjectURL(ASV.url); ASV.url = ""; }
  if (ASV.el) { ASV.el.remove(); ASV.el = null; }
  if (!quiet && id) say("Remote help ended.");
}
document.addEventListener("keydown", (e) => { if (e.key === "Escape" && ASV.el && !ASV.control) assistClose(false); });

/* ───────── Console → Permissions (super-admins): every right given, changed or taken away, with what it was ───────── */
const Perm = { data: null, err: null, q: "", action: "", page: 0, open: new Set() };
const PERM_KIND = { "server-admin": "Server admin", "local-admin": "Local admin", "admin-device": "Signed-in device", server: "Server deleted", organisation: "Organisation deleted" };
async function conLoadPermissions() {
  const ok = ticket("perm");
  try {
    const d = await W.get("/permissions" + qs({ q: Perm.q, action: Perm.action, page: Perm.page, tz: new Date().getTimezoneOffset(), r: rnd() }));
    if (!ok() || !conAlive() || S.cview !== "permissions") return;
    Perm.data = d; Perm.err = null;
  } catch (e) { if (!ok()) return; Perm.err = e; }
  consoleDraw();
}
function permWhat(v) {
  if (!v) return null;
  const line = (k, val) => h("div", { class: "kvl" }, h("span", { class: "muted" }, k), " ", val);
  const parts = [];
  if (v.right) parts.push(line("Right", v.right));
  if (Array.isArray(v.rightA)) parts.push(line("Right A (servers)", v.rightA.length ? v.rightA.join(", ") : "none"));
  if (v.rightB !== undefined) parts.push(line("Right B (PCs)", v.rightB ? (v.rightB.tags || []).join(", ") + " — " + ((v.rightB.may || []).map((p) => (ORG_PERM_WORDS[p] || [p])[0]).join("; ") || "nothing") : "none"));
  if (v.name) parts.push(line("Name", v.name));
  if (v.device) parts.push(line("Device", v.device + (v.platform ? " (" + v.platform + ")" : "")));
  if (v.servers) parts.push(line("Servers", Array.isArray(v.servers) ? v.servers.join(", ") : "all"));
  if (v.addedBy || v.pairedBy) parts.push(line("Given by", (v.addedBy || v.pairedBy) + (v.addedAt || v.since ? ", " + fmtWhen(v.addedAt || v.since) : "")));
  if (Array.isArray(v.admins)) parts.push(line("Admins", v.admins.map((a) => a.email).join(", ")));
  return parts;
}
function conPermissions() {
  const d = Perm.data;
  const head = h("div", { class: "ph2" },
    h("div", { class: "wucounts" }, [["", "All"], ["added", "Given"], ["changed", "Changed"], ["removed", "Taken away"]].map(([id, t]) => h("button", { type: "button", class: cx("wuc", Perm.action === id && "on"), "data-fk": "perm-" + (id || "all"),
      onclick: () => { Perm.action = id; Perm.page = 0; conLoadPermissions(); } }, t))),
    h("div", { class: "grow" }),
    h("input", { class: "in", placeholder: "Search e-mail, server, organisation", "aria-label": "Search permissions", value: Perm.q, "data-fk": "perm-q", style: { width: "240px" },
      oninput: debounce((e) => { Perm.q = e.target.value.trim(); Perm.page = 0; conLoadPermissions(); }, 300) }));
  let body;
  if (Perm.err && !d) body = errCard(Perm.err, conLoadPermissions);
  else if (!d) body = h("div", { style: { padding: "14px" } }, skel(5));
  else {
    const rows = [];
    for (const x of d.items || []) {
      const open = Perm.open.has(x.id);
      rows.push(h("div", { class: "r g-perm click", "data-perm": x.id, onclick: () => { if (open) Perm.open.delete(x.id); else Perm.open.add(x.id); consoleDraw(); } },
        h("span", { "data-l": "When" }, fmtWhen(x.at)),
        h("span", { "data-l": "What" }, x.action === "removed" ? pill("Taken away", "red") : x.action === "added" ? pill("Given", "grn") : pill("Changed", "amb")),
        h("span", { "data-l": "Who", class: "b" }, x.subject),
        h("span", { "data-l": "Right" }, PERM_KIND[x.kind] || x.kind, h("div", { class: "muted" }, x.scope)),
        h("span", { "data-l": "By" }, x.actor)));
      if (open) rows.push(h("div", { class: "permd" },
        x.before ? h("div", null, h("b", null, x.action === "changed" ? "Before" : "What it was"), permWhat(x.before)) : null,
        x.after ? h("div", null, h("b", null, x.action === "changed" ? "After" : "What was given"), permWhat(x.after)) : null));
    }
    body = [h("div", { class: "gh g-perm" }, h("span", null, "When"), h("span", null, "What"), h("span", null, "Who"), h("span", null, "Right"), h("span", null, "By")),
      rows.length ? rows : emptyRow(Perm.q || Perm.action ? "Nothing matches." : "No rights have been given or taken away since SI Remote 2.9."),
      pager(d.page || 0, d.pages || 1, d.total || 0, (n) => { Perm.page = n; conLoadPermissions(); }, d.pageSize || 50)];
  }
  return [h("h1", { class: "h1", style: { marginBottom: "4px" } }, "Permissions"),
    h("p", { class: "sub", style: { margin: "0 0 14px" } }, "Every right given, changed or taken away: server admins, local admins and their rights, signed-in devices. Open a row to see what the right was. Nothing here is ever deleted."),
    h("div", { class: "card", id: "perm-card" }, head, body)];
}

/* Console → Care requests */
const ConCare = { box: null };
function conCare() {
  if (!ConCare.box || !document.contains(ConCare.box)) ConCare.box = careBox({ id: "con-care" });
  return [h("h1", { class: "h1", style: { marginBottom: "4px" } }, "Care requests"),
    h("p", { class: "sub", style: { margin: "0 0 14px" } }, isSuper() ? "What people on the PCs asked for. Requests that local admins forwarded to Solution Infotech are shown first." : "What people on your PCs asked for. Answer, close, start remote help, or forward to Solution Infotech."),
    ConCare.box];
}
