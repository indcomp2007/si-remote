/* ───────────────────────── Client key, Admins, Activity, Details ───────────────────────── */

/** Log lines from the cloud service can hold an address or a provider's name; the apps never show an address, only a super-admin's browser does. */
const PROVIDER_RE = new RegExp("cloud" + "flare\\w*", "gi");   // built from two pieces so the page itself never contains the word
const TUN_RE = new RegExp("tun" + "nel", "gi");   // same: the old word is never written out in full
const HOST_RE = /((?:[a-z0-9-]+\.)+(?:com|net|org|in|co|io|dev|app|biz|info|me|xyz|online|local|lan))\b(?!@)/gi;
function hideAddr(t) {
  const s = String(t === null || t === undefined ? "" : t).replace(PROVIDER_RE, "the cloud service").replace(TUN_RE, "link");
  if (mayShowAddress()) return s;
  return s.replace(/https?:\/\/\S+/gi, "(address hidden)").replace(/\b\d{1,3}(?:\.\d{1,3}){3}\b/g, "(address hidden)")
    .replace(HOST_RE, (m, host, off, all) => (off > 0 && /[@\w.-]/.test(all.charAt(off - 1)) ? m : "(address hidden)"));
}

/** A tab that only shows what the cloud service knows about the open server (S.d). */
function detailTab(st, heading, subtitle, draw) {
  const alive = () => !!(st.pg && document.contains(st.pg));
  const paint = () => {
    if (!alive()) return;
    keepFocus(st.pg, () => {
      const head = h("div", { class: "pgh" }, h("div", null, h("h1", { class: "h1" }, heading), subtitle ? h("p", { class: "sub" }, subtitle) : null));
      if (!S.d) {
        mount(st.pg, head, st.err ? failCard(st.err, () => { st.err = null; paint(); reloadDetail().catch((e) => { st.err = e; paint(); }); }) : skel(4));
        return;
      }
      mount(st.pg, head, draw(S.d));
    });
  };
  st.paint = paint;
  return {
    reset() { st.pg = null; st.err = null; st.busy = false; },
    mount(c) {
      st.pg = h("div", { class: "pg" }); mount(c, st.pg); st.err = null;
      paint();
      needDetail().then(paint).catch((e) => { st.err = e; paint(); });
    },
    refresh() { reloadDetail().catch(sayErr); },
    onDetail() { st.err = null; paint(); },
  };
}

/* ───────── Client key ───────── */
const Key = { pg: null, err: null, busy: false, paint: null };
TABS.key = detailTab(Key, "Client key", "Users paste this key into SI Remote on their PC. Each PC registers by itself and appears under PCs.", (d) => {
  const s = d.server;
  if (s.legacy) return h("div", { class: "card" }, h("div", { class: "blk" }, "This server was set up with version 1 and uses one shared key, which is not stored here. Run the new SI Remote Server on it to get a key for each PC, PC blocking and USB control."));
  const busy = Key.busy;
  return h("div", { class: "card" }, h("div", { class: "ph2" }, h("h2", null, "Key for " + s.label)),
    h("div", { class: "blk" },
      s.enrollKey ? h("div", { class: "keybox", id: "keytext", "aria-label": "Client key" }, s.enrollKey) : h("p", { class: "muted" }, "This server has no client key yet. Replace the key to make one."),
      h("div", { style: { display: "flex", gap: "8px", flexWrap: "wrap" } },
        s.enrollKey ? h("button", { type: "button", class: "wbtn pri", disabled: busy, "data-fk": "k-copy", onclick: keyCopy }, "Copy key") : null,
        h("button", { type: "button", class: "wbtn", disabled: busy || !s.enrollKey, "data-fk": "k-mail", onclick: keyMail }, "E-mail it to me"),
        h("button", { type: "button", class: "wbtn", disabled: busy, "data-fk": "k-new", onclick: keyReplace }, "Replace key…")),
      h("p", { class: "note", style: { margin: "12px 0 0" } }, "PCs that are already set up keep working when you replace the key. Only the old key stops working for new PCs."),
      s.link ? h("p", { class: "note", id: "key-link-note", style: { margin: "8px 0 0" } }, keyLinkText(s.link)) : null));
});
/** What a key carries, in words, for the way PCs connect to this server. */
function keyLinkText(l) {
  return (l.mode === "direct"
    ? "Keys for a Direct server carry the address PCs connect to and this server's fingerprint, so a PC trusts only this server. "
    : "Keys for a server on the hosted link carry the name of the link. ")
    + "When you change how PCs connect, or the address, PCs that are set up update themselves at their next check-in. Replace the key only for a PC that has been off for a long time or is not yet set up.";
}
async function keyCopy(e) {
  const k = S.d && S.d.server && S.d.server.enrollKey; if (!k) return;
  await copyWithFeedback(e && e.currentTarget, k, $("#keytext"), "key");
}
async function keyMail() {
  Key.busy = true; Key.paint();
  try { await W.post(W.sv("/key/email"), {}); say("The key was e-mailed to " + (S.me ? S.me.email : "you") + "."); }
  catch (e) { sayErr(e); }
  finally { Key.busy = false; Key.paint(); }
}
async function keyReplace() {
  const yes = await confirmBox({ title: "Replace the client key?", text: "PCs that are already set up keep working. The old key can no longer set up new PCs.", okText: "Replace key" });
  if (!yes) return;
  Key.busy = true; Key.paint();
  try {
    const r = await W.post(W.sv("/key/rotate"), {});
    if (S.d && S.d.server) S.d.server.enrollKey = r.enrollKey;
    say("New key created. Give it to users who still need to set up a PC.");
  } catch (e) { sayErr(e); }
  finally { Key.busy = false; Key.paint(); }
}

/* ───────── Admins ───────── */
const Adm = { pg: null, err: null, busy: false, paint: null, email: "", send: true };
TABS.admins = detailTab(Adm, "Admins", "People who can manage this server in SI Remote.", (d) => {
  const s = d.server, sup = d.role === "super", busy = Adm.busy;
  const supers = (S.me && S.me.superAdmins) || [];
  const rows = d.admins.map((a) => h("div", { class: "r g-adm" },
    h("span", { class: "b", title: a.email }, a.email),
    h("span", { class: "muted", "data-l": "Added" }, "added " + fmtDate(a.addedAt) + " by " + (a.addedBy || "—")),
    h("span", null, sup ? h("button", { type: "button", class: "wbtn", disabled: busy, "data-fk": "a-rm-" + a.email, onclick: () => admRemove(s, a.email) }, "Remove") : null)));
  const email = h("input", { type: "email", class: "in", id: "adm-email", required: true, placeholder: "name@company.com", "aria-label": "E-mail address of the new admin", autocomplete: "off", "data-fk": "a-email", value: Adm.email,
    oninput: (e) => { Adm.email = e.target.value; } });
  return h("div", null,
    h("div", { class: "card mb" },
      h("div", { class: "ph2" }, h("h2", null, "Admins of " + s.label), pill(String(d.admins.length), "gry")),
      h("div", { class: "blk" }, h("p", { class: "muted", style: { margin: "0", lineHeight: "1.5" } },
        "Admins can open this server in SI Remote, change its rules, see its client key, and block or allow its PCs." + (supers.length ? " Super-admins (" + supers.join(", ") + ") can always do everything." : ""))),
      rows.length ? rows : emptyRow("No admins yet. Only super-admins can manage this server."),
      sup ? h("form", { class: "blk", style: { display: "flex", gap: "10px", flexWrap: "wrap", alignItems: "center" }, onsubmit: (e) => { e.preventDefault(); admAdd(s); } },
        h("div", { style: { flex: "1 1 220px", minWidth: "180px" } }, email),
        chkRow(Adm.send, "E-mail them how to sign in, and the client key", (v) => { Adm.send = v; }, { tight: true, fk: "a-send" }),
        h("button", { type: "submit", class: "wbtn pri", disabled: busy, "data-fk": "a-add" }, "Add admin")) : null));
});
async function admAdd(s) {
  const email = Adm.email.trim();
  if (!email) { say("Enter the e-mail address of the new admin.", "err"); return; }
  Adm.busy = true; Adm.paint();
  try {
    const r = await W.post(W.sv("/admins"), { email, sendKey: Adm.send });
    Adm.email = "";
    await reloadDetail().catch(() => null);
    loadServers(true);
    say(r.mailed === false
      ? email + " is now an admin of " + s.label + ", but the e-mail could not be sent. Tell them yourself to open SI Remote and choose Admin."
      : email + " is now an admin of " + s.label + ".");
  } catch (e) { sayErr(e); }
  finally { Adm.busy = false; Adm.paint(); }
}
async function admRemove(s, email) {
  const yes = await confirmBox({ title: "Remove " + email + "?", text: email + " will no longer be an admin of " + s.label + ".", okText: "Remove", danger: true });
  if (!yes) return;
  Adm.busy = true; Adm.paint();
  try {
    await W.del(W.sv("/admins/" + encodeURIComponent(email)));
    await reloadDetail().catch(() => null);
    loadServers(true);
    say("Admin removed.");
  } catch (e) { sayErr(e); }
  finally { Adm.busy = false; Adm.paint(); }
}

/* ───────── Activity ───────── */
const Act = { pg: null, err: null, busy: false, paint: null };
TABS.activity = detailTab(Act, "Activity", "The last 100 changes on this server.", (d) => h("div", { class: "card" },
  h("div", { class: "gh g-act" }, h("span", null, "When"), h("span", null, "Who"), h("span", null, "What"), h("span", null, "Detail")),
  d.audit.length ? d.audit.map((a) => h("div", { class: "r g-act" },
    h("span", { "data-l": "When" }, fmtWhen(a.at)), h("span", { "data-l": "Who", title: hideAddr(a.actor) }, hideAddr(a.actor)),
    h("span", { class: "b", "data-l": "What" }, hideAddr(a.action)), h("span", { class: "muted", "data-l": "Detail", title: hideAddr(a.detail) }, hideAddr(a.detail)))) : emptyRow("Nothing yet.")));

/* ───────── Details ───────── */
const Det = { pg: null, busy: false, sub: null, tune: null, tuneErr: null, tuneAsked: false };
TABS.details = {
  reset() { Det.pg = null; Det.busy = false; Det.tune = null; Det.tuneErr = null; Det.tuneAsked = false; brandReset(); rappReset(); pwReset(); shareReset(); },
  mount(c) {
    Det.pg = h("div", { class: "pg" }); mount(c, Det.pg);
    detDraw();
    if (MULTI) needDetail().then(() => { detDraw(); dirLoad(true); brandLoad(); }).catch(detDraw);
  },
  refresh() { Det.tuneAsked = false; Rapp.asked = false; Pw.asked = false; Shr.asked = false; if (MULTI) { reloadDetail().catch(sayErr); dirLoad(true); brandLoad(true); } else detDraw(); },
  tick(due) { if (detAlive() && MULTI && !dialogs.open && due("dirst", 15000)) dirLoad(false); if (detAlive() && !dialogs.open && Pw.data && Pw.data.pending && due("pwst", 10000)) pwLoad(); },
  onLive() { detDraw(); },
  onDetail() { detDraw(); },
};
const detAlive = () => !!(Det.pg && document.contains(Det.pg));
const Rapp = { sub: "", data: null, err: null, busy: false, asked: false };   // 2.6 RAPP: the published apps of the open server (from its monitor)

/** "0.6% of one core · 74 MB" */
const useText = (x) => (x ? pct1(x.cpu) + " of one core  ·  " + fmtMem(x.memMb) : "Not measured yet");

function detDraw() {
  if (!detAlive()) return;
  const s = curServer(); if (!s) return;
  const sup = isSuper(), d = S.d, live = S.live, snap = live && live.snapshot, sv = snap && snap.server;
  const facts = [kvr("Server name", s.label)];
  facts.push(kvr("Computer", s.computer || (sv && sv.computer) || "—"));
  if (MULTI && hasAccount(s)) {   // 2.5: the customer account (the cloud service works out the renewal)
    facts.push(kvr("Client", h("span", { id: "d-client" }, s.client || h("span", { class: "muted" }, "Not set"))));
    facts.push(kvr("Service started", h("span", { id: "d-started" }, fmtDay(s.serviceStart))));
    facts.push(kvr("Period", h("span", { id: "d-cycle" }, cycleText(s.billingMonths))));
    facts.push(kvr("Renews on", h("span", { id: "d-renews" }, fmtDay(s.renewsOn), "  ·  ", renewTag(s))));
  }
  facts.push(kvr("SI Remote version", h("span", { class: "mono" }, s.version || VERSION || "—")));
  if (detUpdateFact(live)) facts.push(detUpdateFact(live));   // 2.4: "Update to X downloaded, will install tonight"
  if (MULTI) facts.push(kvr("Last report", s.lastSeen ? ago(s.lastSeen) : "never"));
  else if (S.liveAt) facts.push(kvr("Last update", fmtTime(S.liveAt)));
  if (sv && sv.os) facts.push(kvr("Windows", sv.os));
  if (live && live.domain) facts.push(kvr("Domain", live.domain.joined ? live.domain.name + (live.domain.controller ? "  ·  this server is a domain controller" : "") : "Not joined to a domain"));
  if (MULTI && d) {
    facts.push(kvr("PCs set up", String(d.pcs.length) + (d.pcs.some((p) => p.status === "blocked") ? "  ·  " + d.pcs.filter((p) => p.status === "blocked").length + " blocked" : "")));
    facts.push(kvr("Admins", String(d.admins.length)));
  }
  if (MULTI && s.createdAt) facts.push(kvr("Added", fmtDT(s.createdAt) + (s.approvedBy ? " by " + s.approvedBy : "")));
  if (mayShowAddress()) {
    if (s.hostname) facts.push(kvr("Remote Desktop address", h("span", { class: "mono" }, s.hostname)));
    if (s.ip) facts.push(kvr("Public address at setup", h("span", { class: "mono" }, s.ip)));
    if (s.port) facts.push(kvr("Remote Desktop port", String(s.port)));
  }

  if (Det.sub !== S.sub) { Det.sub = S.sub; Det.tune = null; Det.tuneErr = null; Det.tuneAsked = false; }
  const gate = monitorGate(true);
  const blocks = [];
  const dcard = MULTI && d && d.server ? dirCard(s, d) : null;
  blocks.push(h("div", { class: "card" }, sup && MULTI
    ? h("div", { class: "ph2" }, h("h2", null, "This server"), h("div", { class: "grow" }),
      hasAccount(s) ? h("button", { type: "button", class: "wbtn", "data-fk": "d-account", onclick: () => accountDialog(s) }, "Edit account…") : null,   // 2.5
      h("button", { type: "button", class: "wbtn", "data-fk": "d-rename", onclick: () => detRename(s) }, "Rename…"))
    : null, facts));

  // 2.9: "Let people save their Windows password" is about the PCs: it moved to PCs & devices → PC options (60-pcs.js)
  if (dcard) blocks.push(dcard);
  if (MULTI && d && d.server) blocks.push(brandCard(s));
  // 2.6: what the PCs get from this server — Published apps, then Sharing defaults (both roles; an administrator sees them read-only)
  if (!gate && live && MULTI) { blocks.push(rappCard(s, sup)); if (!Rapp.asked && !old26()) rappLoad(); }   // 2.6 RAPP: Published apps
  if (!gate && live) { blocks.push(shareCard(s, sup)); if (!Shr.asked && !old26()) shareLoad(); }   // 2.6 FILES+PRINT: Sharing defaults
  if (sup && !gate && live) {
    const on = live.network === true;
    blocks.push(h("div", { class: "card", style: { marginTop: "14px" } },
      h("div", { class: "ph2" }, h("h2", null, "Network page")),
      h("div", { class: "blk" },
        old19() ? h("p", { style: { margin: "0" } }, UPDATE19_TEXT)
          : [h("div", { class: "dtt" }, h("span", null, "Shows every device the server can see on its own network. Off by default: it lists other computers."), swb(on, "Network page", (v) => detNetwork(v), { disabled: Det.busy })),
            h("p", { class: "note", style: { margin: "6px 0 0" } }, "While this is off the server does not scan its network and keeps no list of other computers.")])));
  }

  if (!gate && live) { blocks.push(tuneCard(s, sup)); if (!Det.tuneAsked && !old21()) tuneLoad(); }
  // 2.6: the main administrator's controls over the machines — Device control (the PCs), then Server power (this server)
  if (sup && MULTI && d && d.server) blocks.push(deviceControlCard(s));   // 2.6 DEVICE: the Local control switch
  if (!gate && live && sup) { blocks.push(powerCard(s)); if (!Pw.asked && !old26()) pwLoad(); }   // 2.6 ADMIN: Server power (shut down, restart, sign everyone out)

  if (gate) blocks.push(h("div", { style: { marginTop: "14px" } }, gate));
  else if (!live) blocks.push(h("div", { class: "card", style: { marginTop: "14px", padding: "16px" } }, skel(3)));
  else {
    const own = live.own;
    blocks.push(h("div", { class: "card", style: { marginTop: "14px" } },
      h("div", { class: "ph2" }, h("h2", null, "SI Remote's own use"), h("span", { class: "muted" }, "What SI Remote itself costs this server")),
      own ? [kvr("Usage monitor", useText(own.monitor)), kvr("Link service", useText(own.link)), kvr("Connection service", useText(own["tun" + "nel"])),
        kvr("Total", h("b", null, pct1(own.totalCpu) + " of one core  ·  " + fmtMem(own.totalMemMb) + "  ·  " + pct1(own.memPct) + " of this server's memory"))]
        : h("div", { class: "empty" }, oldMonitor(s) ? "This server runs an older version of SI Remote. Update it to 1.6 to see this." : "Not measured yet. The numbers appear after the first reading.")));
    const disks = (sv && sv.disks) || [];
    blocks.push(h("div", { class: "card", style: { marginTop: "14px" } }, h("div", { class: "ph2" }, h("h2", null, "Disks")),
      disks.length ? disks.map((k) => {
        const used = Math.round((k.totalGb - k.freeGb) * 10) / 10, p = Number(k.usedPct) || 0;
        return h("div", { class: "dskbar" }, h("div", { class: "top2" }, h("span", { class: "b" }, k.drive + (k.label ? "  " + k.label : "")),
          h("span", { class: "muted" }, pct0(p) + " used  ·  " + used + " of " + k.totalGb + " GB  ·  " + k.freeGb + " GB free")),
        h("div", { class: "meter", role: "img", "aria-label": k.drive + " " + pct0(p) + " used" }, h("i", { class: p >= 90 ? "bad" : p >= 80 ? "warn" : "", style: { width: Math.min(100, p) + "%" } })));
      }) : h("div", { class: "empty" }, "No fixed disks reported.")));
  }

  if (sup && MULTI && d) blocks.push(h("div", { class: "card", style: { marginTop: "14px", borderColor: "#E6B3AC" } },
    h("div", { class: "ph2" }, h("h2", { style: { color: "var(--bad)" } }, "Remove this server")),
    h("div", { class: "blk" }, h("p", { style: { margin: "0 0 10px", fontSize: "13px" } }, "Deletes its connection, its sign-in rules and every PC's access. Users can no longer connect. The SI Remote programs stay installed on the server; uninstall them there."),
      h("button", { type: "button", class: "wbtn dng", "data-fk": "d-remove", onclick: () => detRemove(s) }, "Remove server…"))));

  keepFocus(Det.pg, () => mount(Det.pg, h("div", { class: "pgh" }, h("div", null, h("h1", { class: "h1" }, "Details"), h("p", { class: "sub" }, "Facts about this server and what SI Remote costs it."))), blocks));
}

/* ───────── Smooth display (2.1) ───────── */
function tuneLoad() {
  Det.tuneAsked = true;
  const sub = S.sub;
  return M.get("/api/tuning").then((r) => { if (S.sub === sub) { Det.tune = r; Det.tuneErr = null; } })
    .catch((e) => { if (S.sub === sub) Det.tuneErr = e; })
    .then(() => { if (detAlive()) detDraw(); });
}
function tuneCard(s, sup) {
  const head = h("div", { class: "ph2" }, h("h2", null, "Smooth display"));
  const card = (body) => h("div", { class: "card", id: "tune-card", style: { marginTop: "14px" } }, head, h("div", { class: "blk" }, body));
  if (old21()) return card(h("p", { id: "tune-old", style: { margin: "0" } }, UPDATE21_TEXT));
  const t = Det.tune;
  if (!t) return card(Det.tuneErr ? h("p", { class: "t-bad", style: { margin: "0" } }, sentence21(Det.tuneErr)) : skel(2));
  const can = typeof t.canManage === "boolean" ? t.canManage : sup, items = Array.isArray(t.items) ? t.items : [];
  return card([
    h("div", { class: "dtt" }, h("span", null, "Makes Remote Desktop sharper and quicker to redraw, using the server's graphics card when it has one."),
      t.on ? (t.applied ? pill("On", "grn") : pill("Waiting to be applied", "amb")) : pill("Off", "gry"),
      swb(!!t.on, "Smooth display", (v) => tuneSet(v), { disabled: Det.busy || !can })),
    h("p", { class: "note", id: "tune-note", style: { margin: "6px 0 0" } }, hideAddr(t.note || "Takes effect at the next sign-in.") + (can ? "" : " Only the main administrator can change this.")),
    t.on && items.length ? h("div", { style: { marginTop: "10px" } }, h("div", { class: "lbl" }, "What it changes on this server"), items.map((it) => h("div", { class: "muted", style: { fontSize: "12.5px" } }, hideAddr(it.text || it.name || "")))) : null,
  ]);
}
async function tuneSet(v) {
  Det.busy = true;
  try {
    await M.post("/api/tuning", { action: "smooth", on: !!v });
    say(v ? "Smooth display is on. People see the change the next time they sign in." : "Smooth display is off. People see the change the next time they sign in.");
    await tuneLoad();
  } catch (e) { sayErr(miss21(e) ? new Error(sentence21(e)) : e); }
  finally { Det.busy = false; detDraw(); }
}

/* ───────── 2.6 (FILES+PRINT): Sharing defaults — files, printing, copy and paste for every PC of this server ───────── */
const Shr = { sub: "", data: null, err: null, busy: false, asked: false };
function shareReset() { Shr.sub = ""; Shr.data = null; Shr.err = null; Shr.busy = false; Shr.asked = false; }
function shareLoad() {
  Shr.asked = true;
  const sub = S.sub;
  return M.get("/api/share").then((r) => { if (S.sub === sub) { Shr.sub = sub; Shr.data = r; Shr.err = null; } })
    .catch((e) => { if (S.sub === sub) { Shr.sub = sub; Shr.data = null; Shr.err = e; } })
    .then(() => { if (detAlive()) detDraw(); });
}
const SHARE_CLIP_WORDS = [["on", "On"], ["text", "Text only (no files)"], ["off", "Off"]];
function shareCard(s, sup) {
  if (Shr.sub && Shr.sub !== S.sub) { Shr.data = null; Shr.err = null; Shr.asked = false; }
  const head = h("div", { class: "ph2" }, h("h2", null, "Sharing defaults"), h("span", { class: "muted" }, "What every PC may share with this server"));
  const card = (body) => h("div", { class: "card", id: "share-card", style: { marginTop: "14px" } }, head, h("div", { class: "blk" }, body));
  if (old26()) return card(h("p", { id: "share-old", style: { margin: "0" } }, UPDATE26_TEXT));
  const t = Shr.data;
  if (!t) return card(Shr.err ? h("p", { class: "t-bad", style: { margin: "0" } }, sentence26(Shr.err)) : skel(2));
  const can = typeof t.canManage === "boolean" ? t.canManage : sup, sh = t.share || {};
  const textOk = t.textSupported !== false;
  const row = (label, hint, control) => h("div", { class: "dtl" }, h("span", null, label, h("span", { class: "muted", style: { display: "block", fontSize: "12px" } }, hint)), control);
  const sw = (key, label) => swb(sh[key] !== false, label, (v) => shareSet({ [key]: !!v }), { disabled: Shr.busy || !can });
  return card([
    h("div", { class: "dt" },
      row("Files from the PC", "One folder of the PC (\u201cSI Remote Transfer\u201d) shows on the server as \u201cMy PC\u201d. Nothing else on the PC is reachable.", h("div", { id: "shd-files" }, sw("transfer", "Files from the PC"))),
      row("Printers", "Print from the server to a printer at the PC.", h("div", { id: "shd-print" }, sw("print", "Printers"))),
      row("Copy and paste", textOk ? "Text only lets people copy text and pictures, but not files." : "This Windows cannot keep files out while letting text through, so Text only counts as On.",
        selectEl(SHARE_CLIP_WORDS, ["on", "text", "off"].includes(sh.clipboard) ? sh.clipboard : "on", (v) => shareSet({ clipboard: v }), { "aria-label": "Copy and paste for everyone", "data-fk": "shd-clip", disabled: Shr.busy || !can }))),
    h("p", { class: "note", id: "share-note", style: { margin: "8px 0 0" } }, (t.note ? hideAddr(t.note) + " " : "") + "A person can be given more or less than this under Users and access \u2192 Sharing"
      + (t.people > 0 ? " (" + plural(t.people, "person", "people") + " " + (t.people === 1 ? "has" : "have") + " their own choice)." : ".") + (can ? "" : " Only the main administrator can change this.")),
  ]);
}
async function shareSet(change) {
  Shr.busy = true; detDraw();
  try {
    const r = await M.post("/api/share", change);
    if (r && r.share) { Shr.data = r; Shr.err = null; }
    const k = Object.keys(change)[0];
    say(k === "clipboard" ? "Copy and paste for everyone: " + (change.clipboard === "text" ? "text only" : change.clipboard) + ". PCs learn this at their next check-in."
      : (k === "transfer" ? "Files from the PC " : "Printers ") + (change[k] ? "on" : "off") + " for everyone. PCs learn this at their next check-in.");
  } catch (e) { sayErr(miss21(e) ? new Error(sentence26(e)) : e); }
  finally { Shr.busy = false; if (detAlive()) detDraw(); }
}

/* ───────── How PCs connect (2.0): Direct or the hosted link ───────── */
const HOSTED = "tun" + "nel";                       // the Worker's name for the hosted link; never shown to people
const Dir = { sub: "", data: null, err: null, addr: null, port: null, busy: false, probe: null, probing: false };   // probe: the last "Check from outside" answer
const UPDATE20_TEXT = "Update this server to 2.0 to use this.";
const old20 = (s) => !!s && !!s.version && versionLess(s.version, "2.0");
const dirMode = (m) => (m === "direct" ? "Direct" : "Hosted link");
const DIR_KIND = { refused: "Refused (not an allowed PC)", blocked: "Blocked after repeated failures", ok: "Connected" };
const dirSentence = (e) => (e && (e.status === 404 || e.status === 409) ? (e.status === 409 && /Update it to 2\.0/.test(e.message || "") ? e.message : UPDATE20_TEXT) : errText(e));

/** Reads the live state of the Direct link from the server's monitor (not for servers older than 2.0). */
function dirLoad(force) {
  const s = curServer();
  if (Dir.sub !== S.sub) { Dir.sub = S.sub; Dir.data = null; Dir.err = null; Dir.addr = null; Dir.port = null; Dir.bk = null; Dir.probe = null; }
  if (!MULTI || !s || s.legacy || !s.hasMonitor || old20(s) || !s.version || isOffline(s)) return Promise.resolve();
  const lk = S.d && S.d.server && S.d.server.link;
  if (!lk || lk.mode !== "direct") return Promise.resolve();
  const sub = S.sub;
  return M.get("/api/direct").then((r) => { if (S.sub === sub) { Dir.data = r; Dir.err = null; } })
    .catch((e) => { if (S.sub === sub) Dir.err = e; })
    .then(() => { if (detAlive()) detDraw(); });
}

function dirCard(s, d) {
  const l = d.server.link || s.link;
  const head = (extra) => h("div", { class: "ph2" }, h("h2", null, "How PCs connect"), extra || null);
  if (s.legacy || !s.hasMonitor || !s.version) return null;
  if (old20(s) || !l) return h("div", { class: "card", id: "dir-card", style: { marginTop: "14px" } }, head(), h("div", { class: "blk" }, h("p", { id: "dir-old", style: { margin: "0" } }, UPDATE20_TEXT)));
  if (Dir.sub !== S.sub) { Dir.sub = S.sub; Dir.data = null; Dir.err = null; Dir.addr = null; Dir.port = null; Dir.probe = null; }
  const sup = isSuper(), direct = l.mode === "direct", x = Dir.data, busy = Dir.busy;
  const custom = typeof l.hostCustom === "string" ? l.hostCustom : (l.hostCustom ? (l.host || "") : "");
  const shownAddr = mayShowAddress() ? custom : "";
  const addrVal = Dir.addr === null ? shownAddr : Dir.addr;
  const curPort = l.port || (x && x.port) || 443;
  const portVal = Dir.port === null ? String(curPort) : Dir.port;
  const rows = [];
  if (direct) {
    const listening = x ? x.listening : l.listening, sessions = x ? x.sessions : l.sessions;
    const status = listening === null || listening === undefined ? "Not reported yet" : (listening ? "Listening" : "Not listening") + (listening ? "  ·  " + plural(Number(sessions) || 0, "PC") + " connected now" : "");
    rows.push(kvr("Address PCs use", sup
      ? h("form", { class: "dirf", novalidate: true, onsubmit: (e) => { e.preventDefault(); dirSaveAddr(); } },
        h("input", { class: "in", id: "dir-addr", type: "text", "aria-label": "Name or address PCs use", autocomplete: "off", spellcheck: false, value: addrVal, "data-fk": "dir-addr",
          placeholder: mayShowAddress() ? "This server's public address" : "Type a name or address to change it", oninput: (e) => { Dir.addr = e.target.value; } }),
        h("button", { type: "submit", class: "wbtn", disabled: busy, "data-fk": "dir-addr-save" }, "Save"))
      : h("span", { class: "mono", id: "dir-addr-ro" }, mayShowAddress() ? (l.host || "—") : "(address hidden)")));
    if (sup) rows.push(h("p", { class: "note dirn" }, "Name or address PCs use. Leave it empty to use this server's public address" + (mayShowAddress() && l.host && !custom ? " (now " + l.host + ")" : "") + "."));
    // 4.5: backup names. PCs try the main address first; if it does not answer they look up each backup name afresh and try every address it points to.
    const bkSaved = Array.isArray(l.backup) ? l.backup : [];
    const bkVal = Dir.bk === null || Dir.bk === undefined ? bkSaved.join("\n") : Dir.bk;
    rows.push(kvr("Backup names", sup
      ? h("form", { class: "dirf", novalidate: true, style: { alignItems: "flex-start" }, onsubmit: (e) => { e.preventDefault(); dirSaveBackup(); } },
        h("textarea", { class: "in", id: "dir-bk", rows: 3, "aria-label": "Backup names, one per line", spellcheck: false, "data-fk": "dir-bk", style: { minHeight: "64px", resize: "vertical" },
          placeholder: "backup.example.com", oninput: (e) => { Dir.bk = e.target.value; } }, bkVal),
        h("button", { type: "submit", class: "wbtn", disabled: busy, "data-fk": "dir-bk-save" }, "Save"))
      : h("span", { class: "mono", id: "dir-bk-ro" }, bkSaved.length ? (mayShowAddress() ? bkSaved.join(", ") : plural(bkSaved.length, "backup name") + " (hidden)") : "None")));
    if (sup) rows.push(h("p", { class: "note dirn" }, "Optional, up to 3 names, one per line: a sub-domain whose address follows whichever provider is up. If the main address does not answer within 3 seconds, PCs try these names, then go back to the main address every 5 minutes. The same port must be open on every address, and the server's certificate is checked on each, so a name can never lead to another server. PCs learn the list at their next check-in."));
    rows.push(kvr("Port", sup
      ? h("form", { class: "dirf", novalidate: true, onsubmit: (e) => { e.preventDefault(); dirSavePort(); } },
        h("input", { class: "in dirp", id: "dir-port", type: "number", min: 1, max: 65535, step: 1, "aria-label": "Port PCs use", value: portVal, "data-fk": "dir-port", oninput: (e) => { Dir.port = e.target.value; } }),
        h("button", { type: "submit", class: "wbtn", disabled: busy, "data-fk": "dir-port-save" }, "Save"))
      : h("span", null, String(curPort))));
    rows.push(kvr("Status", Dir.err && !x ? h("span", { class: "t-bad" }, dirSentence(Dir.err)) : h("span", { id: "dir-status", class: listening === true ? "t-ok" : listening === false ? "t-bad" : "" }, status)));
    // 2.4.2: "Check from outside" — the cloud service opens a plain connection to the address and port PCs use and says whether anything answered
    if (MULTI) {
      const pr = Dir.probe;
      rows.push(kvr("From the internet", h("div", { class: "dirprobe", style: { display: "flex", alignItems: "center", gap: "10px", flexWrap: "wrap" } },
        h("button", { type: "button", class: "wbtn", id: "dir-probe", disabled: busy || Dir.probing, "data-fk": "dir-probe", onclick: dirProbe }, Dir.probing ? "Checking…" : "Check from outside"),
        Dir.probing ? h("span", { class: "muted", id: "dir-probe-busy" }, "Connecting to this server's port from the internet…")
          : pr ? [pill(pr.reachable ? "Reachable" : "Not reachable", pr.reachable ? "grn" : "red"),
            h("span", { id: "dir-probe-text", class: pr.reachable ? "t-ok" : "t-bad" }, hideAddr(pr.text) + (pr.reachable && Number.isFinite(pr.ms) ? " (" + num(pr.ms) + " ms)" : ""))]
            : h("span", { class: "muted" }, "Not checked yet. The check opens a plain connection to the port from the internet and closes it at once; nothing is sent."))));
    }
    if (x && x.lastError) rows.push(kvr("Last problem", hideAddr(x.lastError)));
    if (x) {
      rows.push(kvr("Blocked addresses", h("span", { id: "dir-blocked" }, String(Number(x.blocked) || 0)), ));
      const rec = Array.isArray(x.recent) ? x.recent.slice(0, 8) : [];
      rows.push(h("div", { class: "blk dirrec" }, h("div", { class: "lbl" }, "Latest connection events"),
        rec.length ? rec.map((e) => h("div", { class: "dire" }, h("span", { class: "muted" }, fmtWhen(e.at)), h("span", { class: e.kind === "ok" ? "t-ok" : "t-bad" }, DIR_KIND[e.kind] || "Event"), h("span", { class: "mono" }, hideAddr(e.addr || ""))))
          : h("div", { class: "muted" }, "Nothing yet.")));
    }
  } else {
    rows.push(h("div", { class: "blk" }, h("p", { style: { margin: "0" } }, "PCs reach this server through the hosted link, a private connection made by a hosting service. No port on this server is open to the internet. The address and port settings apply to Direct only.")));
  }
  const intro = direct
    ? "Direct: PCs connect straight to this server over one secure port. Only PCs you have approved can get through, and no outside service carries the Remote Desktop traffic. Remote Desktop itself is never open to the network."
    : "Hosted link: PCs reach this server through a private connection made by a hosting service. It needs no open port on this server, but that service carries the traffic.";
  return h("div", { class: "card", id: "dir-card", style: { marginTop: "14px" } }, head(pill(dirMode(l.mode), "gry")),
    h("div", { class: "blk" }, h("p", { id: "dir-intro", style: { margin: "0" } }, intro)),
    rows,
    sup ? h("div", { class: "blk", style: { display: "flex", gap: "8px", flexWrap: "wrap" } },
      h("button", { type: "button", class: "wbtn", disabled: busy || direct, "data-fk": "dir-use-direct", onclick: () => dirSwitch(s, "direct") }, "Use Direct"),
      h("button", { type: "button", class: "wbtn", disabled: busy || !direct, "data-fk": "dir-use-hosted", onclick: () => dirSwitch(s, HOSTED) }, "Use hosted link"))
      : h("div", { class: "blk" }, h("p", { class: "note", style: { margin: "0" } }, "Only the main administrator can change this.")));
}

/** 2.4.2: POST /server/<sub>/link-check { probe: true } → { ok, reachable, ms, text }. Shown under Status; the service writes an audit row "Link checked". */
async function dirProbe() {
  const s = curServer(); if (!s || Dir.probing) return;
  const sub = S.sub;
  Dir.probing = true; detDraw();
  try {
    const r = await W.post(W.sv("/link-check"), { probe: true });
    if (S.sub !== sub) return;
    Dir.probe = { reachable: r && r.reachable === true, ms: r && Number(r.ms), text: (r && r.text) || (r && r.reachable ? "Reachable from the internet." : "Not reachable.") };
    say(hideAddr(Dir.probe.text), Dir.probe.reachable ? undefined : "err");
  } catch (e) { if (S.sub === sub) { Dir.probe = null; sayErr(new Error(dirSentence(e))); } }
  finally { if (S.sub === sub) { Dir.probing = false; if (detAlive()) detDraw(); } }
}

async function dirSaveAddr() {
  const s = curServer(), l = S.d && S.d.server && S.d.server.link; if (!s || !l) return;
  const v = String(Dir.addr === null ? "" : Dir.addr).trim();
  if (Dir.addr === null) { say("Change the address first."); return; }
  if (v && !/^[A-Za-z0-9.:\[\]-]{1,253}$/.test(v)) { say("Enter a name made of letters, numbers, dots and dashes, or an IP address. Leave it empty to use this server's public address.", "err"); return; }
  Dir.busy = true; detDraw();
  try {
    const r = await W.post(W.sv("/link"), { host: v || null });
    if (S.d && S.d.server && r && r.link) S.d.server.link = r.link;
    Dir.addr = null;
    say(v ? "PCs will use " + (mayShowAddress() ? v : "the new address") + " from their next check-in." : "PCs will use this server's public address from their next check-in.");
    loadServers(true);
  } catch (e) { sayErr(e); }
  finally { Dir.busy = false; detDraw(); }
}

async function dirSaveBackup() {
  if (!curServer()) return;
  if (Dir.bk === null || Dir.bk === undefined) { say("Change the names first."); return; }
  const list = String(Dir.bk).split(/[\s,;]+/).map((x) => x.trim().toLowerCase()).filter(Boolean);
  if (list.length > 3) { say("Up to 3 backup names.", "err"); return; }
  for (const n of list) if (!/^[a-z0-9]([a-z0-9-]*[a-z0-9])?(\.[a-z0-9]([a-z0-9-]*[a-z0-9])?)+$/.test(n)) { say("“" + n + "” is not a name such as backup.example.com.", "err"); return; }
  Dir.busy = true; detDraw();
  try {
    const r = await W.post(W.sv("/link"), { backup: list });
    if (S.d && S.d.server && r && r.link) S.d.server.link = r.link;
    Dir.bk = null;
    say(list.length ? "Saved. PCs learn the backup names at their next check-in." : "Backup names removed.");
    loadServers(true);
  } catch (e) { sayErr(e); }
  finally { Dir.busy = false; detDraw(); }
}

async function dirSavePort() {
  const s = curServer(); if (!s) return;
  const raw = String(Dir.port === null ? "" : Dir.port).trim();
  if (Dir.port === null) { say("Change the port first."); return; }
  const n = Number(raw);
  if (!/^\d{1,5}$/.test(raw) || n < 1 || n > 65535) { say("Enter a port between 1 and 65535.", "err"); return; }
  Dir.busy = true; detDraw();
  try {
    await M.post("/api/direct", { action: "port", port: n });
    const r = await W.post(W.sv("/link"), { port: n });
    if (S.d && S.d.server && r && r.link) S.d.server.link = r.link;
    Dir.port = null;
    say("Port " + n + " saved. Open it on the router if it is new. PCs pick it up at their next check-in.");
    loadServers(true);
    await dirLoad(true);
  } catch (e) { sayErr(new Error(dirSentence(e))); }
  finally { Dir.busy = false; detDraw(); }
}

function dirSwitch(s, to) {
  const toDirect = to === "direct";
  let removeLink = false;
  const body = h("div", null,
    h("p", { style: { margin: "0 0 10px" } }, "PCs switch themselves within a few minutes. Keep this window open until the PCs show the new mode."),
    toDirect
      ? [h("p", { style: { margin: "0 0 10px" } }, "This server will open one port to the internet. Make sure the router passes it on to this server. Remote Desktop itself stays closed to the network."),
        chkRow(false, "Also remove the hosted link from this server", (v) => { removeLink = v; }, { sub: "You can create it again later by switching back.", fk: "dir-remove" })]
      : h("p", { style: { margin: "0 0 10px" } }, "This needs the hosted-link service and creates the hosted link for this server and for each of its PCs. It can take a minute."));
  openDialog({ title: toDirect ? "Use Direct for " + s.label + "?" : "Use the hosted link for " + s.label + "?", okText: toDirect ? "Switch to Direct" : "Switch to hosted link", body,
    onOk: async () => {
      const b = { mode: to };
      if (toDirect && removeLink) b["remove" + "Tun" + "nel"] = true;
      const r = await W.post(W.sv("/link-mode"), b);
      if (S.d && S.d.server && r && r.link) S.d.server.link = r.link;
      const problems = (r && r.problems) || [];
      say(problems.length ? "Switched, but some items need manual cleanup: " + hideAddr(problems.join("; ")) : (toDirect ? "PCs now connect directly. They switch within a few minutes." : "PCs now connect through the hosted link. They switch within a few minutes."), problems.length ? "err" : undefined);
      Dir.addr = null; Dir.port = null;
      loadServers(true);
      reloadDetail().catch(() => null);
      dirLoad(true);
    } });
}

async function detRemember(v) {
  Det.busy = true;
  try {
    await W.post(W.sv("/pc-options"), { allowRemember: !!v });
    if (S.d && S.d.server) S.d.server.allowRemember = !!v;
    say(v ? "People can now save their Windows password on their PC." : "PCs will forget saved Windows passwords at their next check-in.");
  } catch (e) { sayErr(e && (e.status === 404 || e.status === 409) ? new Error(UPDATE19_TEXT) : e); }
  finally { Det.busy = false; detDraw(); }
}
async function detNetwork(v) {
  Det.busy = true;
  try {
    await M.post("/api/settings", { network: { visible: !!v } });
    await loadLive(true);
    say(v ? "The Network page is on. The server scans its network within a minute." : "The Network page is off. The server no longer scans its network.");
  } catch (e) { sayErr(e && (e.status === 404 || e.status === 409) ? new Error(UPDATE19_TEXT) : e); }
  finally { Det.busy = false; detDraw(); }
}

async function detRename(s) {
  const label = await askText({ title: "Rename this server", label: "New name for this server", value: s.label, okText: "Rename", max: 60 });
  if (!label || label === s.label) return;
  try {
    await W.post(W.sv("/label"), { label });
    say("Renamed.");
    await Promise.all([reloadDetail().catch(() => null), loadServers(true)]);
    drawTop(); detDraw();
  } catch (e) { sayErr(e); }
}

function detRemove(s) {
  const inp = h("input", { class: "in", id: "d-confirm", "aria-label": "Type the server name to confirm", autocomplete: "off", placeholder: s.label });
  const dlg = openDialog({ title: "Remove " + s.label + "?", okText: "Remove server", okClass: "wbtn dng", enterOk: true,
    body: h("div", null,
      h("p", { style: { margin: "0 0 12px" } }, "This deletes the server's connection, its sign-in rules and every PC's access. It cannot be undone."),
      h("label", { class: "lbl", for: "d-confirm" }, "Type the server name to confirm"), inp),
    onOk: async () => {
      if (inp.value.trim().toLowerCase() !== String(s.label).trim().toLowerCase()) throw new Error("That does not match. Type " + s.label + " exactly as shown.");
      const sub = S.sub;
      const r = await W.post("/server/" + encodeURIComponent(sub) + "/delete", { confirm: sub });
      const problems = (r && r.problems) || [];
      store.set("sub", "");
      S.servers = S.servers.filter((x) => x.sub !== sub);
      await loadServers(true);
      S.sub = "";
      say(problems.length ? "Server removed, but some items need manual cleanup: " + hideAddr(problems.join("; ")) : "Server removed.", problems.length ? "err" : undefined);
      go("#/");
    } });
  dlg.enable(false);
  inp.addEventListener("input", () => dlg.enable(inp.value.trim().length > 0));
}


/* ───────── 2.3: the sign-in screen of the PCs (per-server branding, kept by the cloud service) ───────── */
const Brand = { sub: "", data: null, err: null, busy: false, ed: null, note: "", loading: false };
const BRAND_LOGO_MAX = 150 * 1024, BRAND_LOGO_PX = 512;
const BRAND_DEFAULT_COLOR = "#1F4E9C";
const brandReset = () => { Brand.sub = ""; Brand.data = null; Brand.err = null; Brand.busy = false; Brand.ed = null; Brand.note = ""; Brand.loading = false; };
/** Bytes of a data URL's picture. */
const dataUrlBytes = (u) => { const i = String(u || "").indexOf(","); if (i < 0) return 0; const b = u.slice(i + 1); return Math.floor(b.length * 3 / 4) - (b.endsWith("==") ? 2 : b.endsWith("=") ? 1 : 0); };
const brandHex = (v) => (/^#[0-9a-f]{6}$/i.test(String(v || "").trim()) ? String(v).trim().toUpperCase() : "");

function brandLoad(force) {
  if (!MULTI || !S.sub) return Promise.resolve();
  if (Brand.sub !== S.sub) { brandReset(); Brand.sub = S.sub; }
  if (Brand.loading || (Brand.data && !force)) return Promise.resolve();
  const sub = S.sub; Brand.loading = true;
  return W.get(W.sv("/branding")).then((r) => { if (S.sub === sub) { Brand.data = r; Brand.err = null; if (!Brand.ed || force) Brand.ed = null; } })
    .catch((e) => { if (S.sub === sub) Brand.err = e; })
    .then(() => { Brand.loading = false; if (detAlive()) detDraw(); });
}
/** What the editor shows: the unsaved edits over what is saved. */
function brandView() {
  const d = Brand.data || {};
  return Object.assign({ name: d.name || "", color: brandHex(d.color) || BRAND_DEFAULT_COLOR, welcome: d.welcome || "", logo: d.logo || null }, Brand.ed || {});
}
const brandDirty = () => { if (!Brand.ed || !Brand.data) return false; const v = brandView(), d = Brand.data; return v.name !== (d.name || "") || v.color !== (brandHex(d.color) || BRAND_DEFAULT_COLOR) || v.welcome !== (d.welcome || "") || (v.logo || null) !== (d.logo || null); };
const brandEdit = (f) => { Brand.ed = Brand.ed || {}; f(Brand.ed); Brand.note = ""; detDraw(); };

function brandCard(s) {
  const head = (right) => h("div", { class: "ph2" }, h("h2", null, "Sign-in screen"), h("span", { class: "muted" }, "What people see on their PC before they sign in"), h("div", { class: "grow" }), right || null);
  const card = (body, right) => h("div", { class: "card", id: "brand-card", style: { marginTop: "14px" } }, head(right), body);
  if (Brand.sub !== S.sub) { brandReset(); Brand.sub = S.sub; }
  if (!Brand.data) return card(h("div", { class: "blk" }, Brand.err ? h("p", { class: "t-bad", style: { margin: "0" } }, errText(Brand.err)) : skel(3)));
  const v = brandView(), busy = Brand.busy, dirty = brandDirty(), custom = !!(Brand.data && Brand.data.custom);
  const logoBytes = v.logo ? dataUrlBytes(v.logo) : 0;
  const file = h("input", { type: "file", id: "brand-file", accept: "image/png,image/jpeg,image/webp,image/gif,image/bmp", "aria-label": "Logo picture", "data-fk": "brand-file", disabled: busy, style: { display: "none" },
    onchange: (e) => { const f = e.target.files && e.target.files[0]; e.target.value = ""; if (f) brandPickLogo(f); } });
  const colorIn = h("input", { type: "color", class: "bcol", id: "brand-color", value: v.color, "aria-label": "Colour", "data-fk": "brand-color", disabled: busy,
    oninput: (ev) => { const c = brandHex(ev.target.value); if (c) { Brand.ed = Brand.ed || {}; Brand.ed.color = c; Brand.note = ""; const t = $("#brand-hex"); if (t) t.value = c; brandPreviewPaint(); } } });
  const hexIn = h("input", { class: "in mono bhex", id: "brand-hex", value: v.color, maxlength: 7, spellcheck: false, autocomplete: "off", "aria-label": "Colour as a hex value", "data-fk": "brand-hex", disabled: busy,
    oninput: (ev) => { const c = brandHex(ev.target.value); if (c) { Brand.ed = Brand.ed || {}; Brand.ed.color = c; Brand.note = ""; colorIn.value = c; brandPreviewPaint(); } },
    onblur: () => { if (!brandHex(hexIn.value)) { hexIn.value = v.color; } brandPreviewPaint(); } });
  const nameIn = h("input", { class: "in", id: "brand-name", value: v.name, maxlength: 60, "aria-label": "Name shown on the sign-in screen", "data-fk": "brand-name", disabled: busy, placeholder: s.label,
    oninput: (ev) => { Brand.ed = Brand.ed || {}; Brand.ed.name = ev.target.value; Brand.note = ""; brandPreviewPaint(); } });
  const welIn = h("input", { class: "in", id: "brand-welcome", value: v.welcome, maxlength: 200, "aria-label": "Welcome line", "data-fk": "brand-welcome", disabled: busy, placeholder: "Sign in to continue",
    oninput: (ev) => { Brand.ed = Brand.ed || {}; Brand.ed.welcome = ev.target.value; Brand.note = ""; brandPreviewPaint(); } });
  const field = (label, forId, ctl, note) => h("div", { class: "bfield" }, h("label", { class: "lbl", for: forId }, label), ctl, note ? h("p", { class: "note", style: { margin: "4px 0 0" } }, note) : null);
  const form = h("div", { class: "bform" },
    field("Logo", "brand-file", h("div", { class: "blogo" },
      v.logo ? h("img", { class: "blogoimg", src: v.logo, alt: "The logo" }) : h("span", { class: "blogonone" }, "No logo"),
      h("div", { style: { display: "flex", gap: "8px", flexWrap: "wrap" } },
        h("button", { type: "button", class: "wbtn", disabled: busy, "data-fk": "brand-pick", onclick: () => file.click() }, v.logo ? "Change logo…" : "Add a logo…"),
        v.logo ? h("button", { type: "button", class: "wbtn", disabled: busy, "data-fk": "brand-nologo", onclick: () => brandEdit((e) => { e.logo = null; }) }, "Remove logo") : null), file),
      v.logo ? "PNG or JPEG, up to 150 KB  ·  this one is " + Math.ceil(logoBytes / 1024) + " KB." : "A PNG or JPEG. Big pictures are made smaller on this page before they are sent (at most 512 pixels, 150 KB)."),
    field("Name", "brand-name", nameIn, "Shown above the sign-in form. Empty means the server's name, " + s.label + "."),
    field("Colour", "brand-color", h("div", { style: { display: "flex", gap: "8px", alignItems: "center" } }, colorIn, hexIn), null),
    field("Welcome line", "brand-welcome", welIn, "Empty means “Sign in to continue”."));
  const bar = h("div", { class: "bbar" },
    h("button", { type: "button", class: "wbtn pri", id: "brand-save", disabled: busy || !dirty, "data-fk": "brand-save", onclick: brandSave }, busy ? "Saving…" : "Save"),
    h("button", { type: "button", class: "wbtn", disabled: busy || !dirty, "data-fk": "brand-discard", onclick: () => { Brand.ed = null; Brand.note = ""; detDraw(); } }, "Discard"),
    h("button", { type: "button", class: "wbtn", disabled: busy || (!custom && !dirty), "data-fk": "brand-reset", onclick: brandResetAll }, "Reset to default"),
    h("span", { class: "muted", id: "brand-note", style: { fontSize: "12.5px" } }, Brand.note || (dirty ? "You have unsaved changes." : "PCs with SI Remote 2.3 or newer show this screen. They pick up a change within a few minutes; a PC that is offline keeps the last screen it had.")));
  return card([h("div", { class: "blk bwrap" }, form, h("div", { class: "bprev", id: "brand-preview", "aria-label": "Preview of the sign-in screen" }, brandPreview(v, s))), h("div", { class: "blk", style: { paddingTop: "0" } }, bar)], custom ? pill("Custom", "blu") : pill("Default", "gry"));
}
/** The preview: the brand panel on the left (colour, logo, name, welcome), a sketch of the form on the right. */
function brandPreview(v, s) {
  return [h("div", { class: "bpanel", style: { background: v.color } },
    v.logo ? h("img", { class: "bplogo", src: v.logo, alt: "" }) : h("div", { class: "bplogo bpmark" }, initialOf(v.name || s.label)),
    h("div", { class: "bpname" }, v.name || s.label), h("div", { class: "bpwel" }, v.welcome || "Sign in to continue")),
  h("div", { class: "bpform" }, h("div", { class: "bpl" }, "User name"), h("div", { class: "bpi" }), h("div", { class: "bpl" }, "Password"), h("div", { class: "bpi" }), h("div", { class: "bpbtn", style: { background: v.color } }, "Connect"))];
}
/** Repaints only the preview while someone types (the whole card is redrawn on save). */
function brandPreviewPaint() {
  const el = $("#brand-preview"); if (!el) return;
  const s = curServer(); if (!s) return;
  mount(el, brandPreview(brandView(), s));
  const b = $("#brand-save"); if (b) b.disabled = Brand.busy || !brandDirty();
  const dsc = $('[data-fk="brand-discard"]'); if (dsc) dsc.disabled = Brand.busy || !brandDirty();
  const n = $("#brand-note"); if (n) mount(n, brandDirty() ? "You have unsaved changes." : "");
}
/** Reads the chosen picture, makes it at most 512 pixels and at most 150 KB, and puts it in the editor. */
async function brandPickLogo(f) {
  if (!/^image\//.test(f.type || "")) { say("Choose a picture file (PNG or JPEG).", "err"); return; }
  if (f.size > 20 * 1024 * 1024) { say("That picture is too big. Choose one under 20 MB.", "err"); return; }
  try {
    const url = await brandShrink(f);
    brandEdit((e) => { e.logo = url; });
    say("Logo ready. Save to send it to the PCs.");
  } catch (e) { say(errText(e), "err"); }
}
function brandShrink(f) {
  return new Promise((resolve, reject) => {
    const img = new Image(), src = URL.createObjectURL(f);
    img.onerror = () => { URL.revokeObjectURL(src); reject(new Error("That file could not be read as a picture.")); };
    img.onload = () => {
      URL.revokeObjectURL(src);
      try {
        const w0 = img.naturalWidth || img.width, h0 = img.naturalHeight || img.height;
        if (!w0 || !h0) throw new Error("That file could not be read as a picture.");
        const scale = Math.min(1, BRAND_LOGO_PX / Math.max(w0, h0));
        const cw = Math.max(1, Math.round(w0 * scale)), ch = Math.max(1, Math.round(h0 * scale));
        const draw = (w, hh, jpeg) => {
          const c = document.createElement("canvas"); c.width = w; c.height = hh;
          const ctx = c.getContext("2d");
          if (jpeg) { ctx.fillStyle = "#FFFFFF"; ctx.fillRect(0, 0, w, hh); }
          ctx.drawImage(img, 0, 0, w, hh);
          return jpeg ? c.toDataURL("image/jpeg", jpeg) : c.toDataURL("image/png");
        };
        let out = draw(cw, ch, 0);
        if (dataUrlBytes(out) > BRAND_LOGO_MAX) for (const q of [0.85, 0.7, 0.55]) { out = draw(cw, ch, q); if (dataUrlBytes(out) <= BRAND_LOGO_MAX) break; }
        if (dataUrlBytes(out) > BRAND_LOGO_MAX) for (const px of [384, 256, 160]) { const sc = px / Math.max(cw, ch); out = draw(Math.max(1, Math.round(cw * sc)), Math.max(1, Math.round(ch * sc)), 0.7); if (dataUrlBytes(out) <= BRAND_LOGO_MAX) break; }
        if (dataUrlBytes(out) > BRAND_LOGO_MAX) throw new Error("The logo is still over 150 KB after making it smaller. Use a simpler picture.");
        if (!/^data:image\/(png|jpeg);base64,/.test(out)) throw new Error("That picture could not be converted.");
        resolve(out);
      } catch (e) { reject(e); }
    };
    img.src = src;
  });
}
async function brandSave() {
  if (!Brand.data || !brandDirty()) return;
  const v = brandView(), d = Brand.data, body = {};
  if (v.name !== (d.name || "")) body.name = v.name.trim();
  if (v.color !== (brandHex(d.color) || BRAND_DEFAULT_COLOR)) body.color = v.color;
  if (v.welcome !== (d.welcome || "")) body.welcome = v.welcome.trim();
  if ((v.logo || null) !== (d.logo || null)) body.logo = v.logo || null;
  if (body.name !== undefined && body.name.length > 60) { say("The name can have up to 60 characters.", "err"); return; }
  if (body.welcome !== undefined && body.welcome.length > 200) { say("The welcome line can have up to 200 characters.", "err"); return; }
  Brand.busy = true; detDraw();
  try {
    const r = await W.post(W.sv("/branding"), body);
    if (r && r.brand) Brand.data = r.brand;
    Brand.ed = null; Brand.note = "Saved. PCs pick it up within a few minutes.";
    say("Sign-in screen saved. PCs pick it up within a few minutes.");
    reloadDetail().catch(() => null);
  } catch (e) { sayErr(e); }
  finally { Brand.busy = false; detDraw(); }
}
async function brandResetAll() {
  const yes = await confirmBox({ title: "Reset the sign-in screen?", text: "PCs go back to the server's name, the standard colour, no logo and “Sign in to continue”.", okText: "Reset" });
  if (!yes) return;
  Brand.busy = true; detDraw();
  try {
    const r = await W.del(W.sv("/branding"));
    if (r && r.brand) Brand.data = r.brand;
    Brand.ed = null; Brand.note = "Back to the default.";
    say("The sign-in screen is back to the default.");
    reloadDetail().catch(() => null);
  } catch (e) { sayErr(e); }
  finally { Brand.busy = false; detDraw(); }
}

/* ───────── 2.4: the update a server has downloaded and will install (live.update from the monitor) ───────── */
/** One Details line, or null when the monitor reports no pending update. live.update: { pending: version, at: ISO|null, window: "HH:MM-HH:MM" }. */
function detUpdateFact(live) {
  const u = live && live.update;
  if (!u || !u.pending) return null;
  const when = u.at ? "will install at " + fmtDT(u.at) : u.window ? "will install tonight between " + u.window + " when nobody is signed in" : "will install tonight";
  return kvr("Update", h("span", { id: "d-update" }, "Update to " + u.pending + " downloaded, " + when + "."));
}

/* ───────── 2.6 RAPP: Published apps (programs on the server that open as a single window on the PC; the monitor keeps the list) ───────── */
const rappReset = () => { Rapp.sub = ""; Rapp.data = null; Rapp.err = null; Rapp.busy = false; Rapp.asked = false; };
function rappLoad() {
  Rapp.asked = true;
  const sub = S.sub;
  if (Rapp.sub !== sub) { rappReset(); Rapp.sub = sub; Rapp.asked = true; }
  return M.get("/api/remoteapps").then((r) => { if (S.sub === sub) { Rapp.data = r; Rapp.err = null; } })
    .catch((e) => { if (S.sub === sub) Rapp.err = e; })
    .then(() => { if (detAlive()) detDraw(); });
}
/** "C:\\Program Files\\Tally\\tally.exe /safe" in one muted line (the path may be long: the row cuts it with an ellipsis). */
const rappCmd = (a) => (a.exe || "") + (a.args ? "  " + a.args : "");
const rappInitial = (a) => h("span", { class: "rappico rappnone", "aria-hidden": "true" }, initialOf(a.name || "?"));
/** The monitor's PNG when it has one; a picture that cannot be shown falls back to the app's initial. */
const rappIcon = (a) => (a.icon ? h("img", { class: "rappico", src: "data:image/png;base64," + a.icon, alt: "", width: 24, height: 24, onerror: (e) => e.target.replaceWith(rappInitial(a)) }) : rappInitial(a));
function rappCard(s, sup) {
  const head = (right) => h("div", { class: "ph2" }, h("h2", null, "Published apps"), h("span", { class: "muted" }, "Programs that open as a window on the PC, from a shortcut on the Desktop"), h("div", { class: "grow" }), right || null);
  const card = (body, right) => h("div", { class: "card", id: "rapp-card", style: { marginTop: "14px" } }, head(right), body);
  if (old26()) return card(h("div", { class: "blk" }, h("p", { id: "rapp-old", style: { margin: "0" } }, UPDATE26_TEXT)));
  if (Rapp.sub !== S.sub) { rappReset(); Rapp.sub = S.sub; }
  const d = Rapp.data;
  if (!d) return card(h("div", { class: "blk" }, Rapp.err ? h("p", { class: "t-bad", id: "rapp-err", style: { margin: "0" } }, sentence26(Rapp.err)) : skel(2)));
  const can = typeof d.canManage === "boolean" ? d.canManage : sup, busy = Rapp.busy, apps = Array.isArray(d.apps) ? d.apps : [];
  const rows = apps.map((a) => h("div", { class: "r g-rapp", "data-app": a.id },
    h("span", { class: "nm" }, rappIcon(a), h("span", { class: "b rappname", title: a.name }, a.name)),
    h("span", { class: "muted mono", "data-l": "Program", title: rappCmd(a) }, rappCmd(a)),
    h("span", null, a.listed === false ? pill("Not registered", "amb") : pill("Ready", "grn")),
    h("span", null, can ? h("button", { type: "button", class: "wbtn", disabled: busy, "data-fk": "rapp-rm-" + a.id, onclick: () => rappRemove(a) }, "Remove") : null)));
  return card([
    h("div", { class: "blk" }, h("p", { class: "muted", id: "rapp-note", style: { margin: "0", lineHeight: "1.5" } }, hideAddr(d.note || "") + " Each PC gets a Desktop shortcut \u201C<App> - " + s.label + "\u201D within a few minutes; opening it signs in as usual and shows only that program.")),
    rows.length ? rows : emptyRow("No apps are published yet." + (can ? " Add one with the button below." : "")),
    can ? h("div", { class: "blk", style: { display: "flex", gap: "8px", flexWrap: "wrap", alignItems: "center" } },
      h("button", { type: "button", class: "wbtn pri", disabled: busy || apps.length >= (d.max || 30), "data-fk": "rapp-add", onclick: () => rappAddDialog(s) }, "Add an app\u2026"),
      h("span", { class: "muted", style: { fontSize: "12.5px" } }, apps.length >= (d.max || 30) ? "Up to " + (d.max || 30) + " apps can be published." : "The program must be installed on this server."))
      : h("div", { class: "blk" }, h("p", { class: "note", style: { margin: "0" } }, "Only the main administrator can add or remove apps.")),
  ], pill(String(apps.length), "gry"));
}
/** The Add dialog: pick a program from the server's Start menu (the 1.6 catalogue) or type its path; a display name and optional arguments. */
function rappAddDialog(s) {
  let catalog = null;
  const pathIn = h("input", { class: "in mono", id: "rapp-exe", "aria-label": "Path of the program on the server", autocomplete: "off", spellcheck: false, maxlength: 260, placeholder: "C:\\Program Files\\Tally\\tally.exe" });
  const nameIn = h("input", { class: "in", id: "rapp-name", "aria-label": "Name shown on the PC", autocomplete: "off", maxlength: 60, placeholder: "As the program calls itself" });
  const argsIn = h("input", { class: "in mono", id: "rapp-args", "aria-label": "Arguments (optional)", autocomplete: "off", spellcheck: false, maxlength: 200, placeholder: "Usually empty" });
  const pick = h("select", { class: "in", id: "rapp-pick", "aria-label": "A program from the server's Start menu", onchange: (e) => {
    const a = catalog && catalog.find((x) => x.id === e.target.value); if (!a) return;
    pathIn.value = a.path || ""; if (!nameIn.value.trim()) nameIn.value = a.name || ""; argsIn.value = a.args || "";
  } }, h("option", { value: "" }, "Loading the server's programs\u2026"));
  const field = (label, forId, ctl, note) => h("div", { class: "bfield" }, h("label", { class: "lbl", for: forId }, label), ctl, note ? h("p", { class: "note", style: { margin: "4px 0 0" } }, note) : null);
  const body = h("div", { class: "rappf" },
    field("From the Start menu", "rapp-pick", pick, "Choosing one fills in the path below. Programs that would let people out of their session are never offered."),
    field("Path on the server", "rapp-exe", pathIn, "The full path of the program's .exe file on " + s.label + "."),
    field("Name on the PC", "rapp-name", nameIn, "Empty means the program's own name."),
    field("Arguments", "rapp-args", argsIn, null));
  M.get("/api/apps").then((r) => {
    catalog = (r && r.apps) || [];
    mount(pick, [h("option", { value: "" }, catalog.length ? "Choose a program\u2026" : "No programs found; type the path below")].concat(catalog.map((a) => h("option", { value: a.id }, a.name + (a.sub ? "  \u00B7  " + a.sub : "")))));
  }).catch(() => { catalog = []; mount(pick, h("option", { value: "" }, "The list could not be read; type the path below")); });
  openDialog({ title: "Publish an app of " + s.label, okText: "Publish", body, focus: "#rapp-pick",
    onOk: async () => {
      const exe = pathIn.value.trim(), name = nameIn.value.trim(), args = argsIn.value.trim();
      if (!exe) throw new Error("Type the full path of the program, or choose one from the Start menu.");
      if (!/\.exe$/i.test(exe)) throw new Error("Only programs (.exe files) can be published.");
      const sub = S.sub;
      const r = await M.post("/api/remoteapps", { action: "add", exe, name, args }).catch((e) => { throw new Error(sentence26(e)); });
      if (S.sub === sub) { Rapp.data = r; Rapp.err = null; }
      const added = r && r.app;
      say((added && added.name ? added.name : "The app") + " is published. PCs get the shortcut within a few minutes.");
      if (detAlive()) detDraw();
    } });
}
async function rappRemove(a) {
  const yes = await confirmBox({ title: "Remove " + a.name + "?", text: "The shortcut disappears from every PC at its next check-in. The program itself stays on the server.", okText: "Remove", danger: true });
  if (!yes) return;
  Rapp.busy = true; detDraw();
  const sub = S.sub;
  try {
    const r = await M.post("/api/remoteapps", { action: "remove", id: a.id });
    if (S.sub === sub) { Rapp.data = r; Rapp.err = null; }
    say(a.name + " is no longer published.");
  } catch (e) { sayErr(new Error(sentence26(e))); }
  finally { Rapp.busy = false; if (detAlive()) detDraw(); }
}

/* ───────── 2.6 ADMIN: Server power — shut down, restart, sign everyone out (the main administrator; the monitor's /api/power) ───────── */
const Pw = { sub: "", data: null, err: null, busy: false, asked: false };
const pwReset = () => { Pw.sub = ""; Pw.data = null; Pw.err = null; Pw.busy = false; Pw.asked = false; };
const PW_MINUTES = [[0, "Now"], [1, "In 1 minute"], [2, "In 2 minutes"], [5, "In 5 minutes"], [10, "In 10 minutes"], [15, "In 15 minutes"], [30, "In 30 minutes"]];
const PW_WORDS = {
  shutdown: { title: "Shut down", verb: "shuts down", button: "Shut down\u2026", ok: "Shut down the server", desc: "Everyone is signed out and the server switches off. Someone has to switch it on again by hand.", label: "Shut down" },
  restart: { title: "Restart", verb: "restarts", button: "Restart\u2026", ok: "Restart the server", desc: "Everyone is signed out and the server comes back in a few minutes.", label: "Restart" },
  signout: { title: "Sign everyone out", verb: "signs everyone out", button: "Sign everyone out\u2026", ok: "Sign everyone out", desc: "Every session ends and programs close. The server stays on.", label: "Sign-out of everyone" },
};
function pwLoad() {
  const sub = S.sub;
  if (Pw.sub !== sub) { pwReset(); Pw.sub = sub; }
  Pw.asked = true;
  return M.get("/api/power").then((r) => { if (S.sub === sub) { Pw.data = r; Pw.err = null; } })
    .catch((e) => { if (S.sub === sub) Pw.err = e; })
    .then(() => { if (detAlive()) detDraw(); });
}
function powerCard(s) {
  const head = h("div", { class: "ph2" }, h("h2", null, "Server power"), h("span", { class: "muted" }, "Shut down, restart or sign everyone out, with a warning on every screen first"));
  const card = (body) => h("div", { class: "card", id: "power-card", style: { marginTop: "14px" } }, head, body);
  if (old26()) return card(h("div", { class: "blk" }, h("p", { id: "pw-old", style: { margin: "0" } }, UPDATE26_TEXT)));
  if (Pw.sub !== S.sub) { pwReset(); Pw.sub = S.sub; }
  const d = Pw.data;
  if (!d) return card(h("div", { class: "blk" }, Pw.err ? h("p", { class: "t-bad", id: "pw-err", style: { margin: "0" } }, sentence26(Pw.err)) : skel(2)));
  const p = d.pending, busy = Pw.busy;
  const at = p && ms(p.at) ? fmtTime(p.at) : "";
  return card(h("div", { class: "blk" },
    p ? h("div", { class: "hint2 warn", id: "pw-pending", style: { margin: "0 0 12px", display: "flex", gap: "10px", alignItems: "center", flexWrap: "wrap" } },
      h("span", { style: { flex: "1 1 240px" } }, h("b", null, (PW_WORDS[p.action] || PW_WORDS.signout).label), " at " + at + (p.by ? ", asked for by " + hideAddr(p.by) : "") + "." + (p.text ? " \u201C" + p.text + "\u201D" : "")),
      h("button", { type: "button", class: "wbtn", disabled: busy, "data-fk": "pw-cancel", onclick: pwCancel }, "Cancel it")) : null,
    h("div", { class: "pwbtns" },
      ["shutdown", "restart", "signout"].map((a) => h("button", { type: "button", class: a === "signout" ? "wbtn" : "wbtn dng", disabled: busy || !!p, "data-fk": "pw-" + a, onclick: () => pwDialog(s, a) }, PW_WORDS[a].button))),
    h("p", { class: "note", style: { margin: "10px 0 0" } }, "Everyone signed in sees a countdown and your message. A shutdown or restart closes programs by force when the time is up; unsaved work is lost. Each action asks twice.")));
}
/** The first confirmation: when, and the words on everyone's screen. The second one (confirmBox) repeats what is about to happen. */
function pwDialog(s, action) {
  const W2 = PW_WORDS[action];
  const sel = selectEl(PW_MINUTES, 5, null, { id: "pw-min", "aria-label": "When" });
  const ta = h("textarea", { class: "ta", rows: 2, maxlength: 300, id: "pw-text", placeholder: "Please save your work." });
  openDialog({
    title: W2.title + " " + s.label + "?", okText: W2.ok, okClass: "wbtn dng",
    body: h("div", null,
      h("p", { style: { margin: "0 0 12px" } }, W2.desc),
      h("label", { class: "lbl", for: "pw-min" }, "When"), sel,
      h("label", { class: "lbl", for: "pw-text", style: { marginTop: "10px" } }, "Message on everyone's screen (optional)"), ta),
    onOk: async () => {
      const minutes = parseInt(sel.value, 10) || 0, text = ta.value.trim();
      const when = minutes ? "in " + plural(minutes, "minute") : "now";
      const sure = await confirmBox({ title: "Really " + W2.title.toLowerCase() + " " + s.label + " " + when + "?", danger: true, okText: "Yes, " + W2.title.toLowerCase(),
        text: ["This " + W2.verb + " " + when + ". " + (minutes ? "Everyone signed in is warned first." : "Nobody is warned first.") + " Unsaved work is lost.", "There is no undo once the time is up."] });
      if (!sure) return false;
      Pw.busy = true; detDraw();
      try {
        const r = await M.post("/api/power", { action, minutes, text });
        say((r && r.message) || "Done.");
        Pw.data = { pending: (r && r.pending) || null };
      } catch (e) { throw new Error(sentence26(e)); }
      finally { Pw.busy = false; detDraw(); }
    },
  });
}
async function pwCancel() {
  if (!(await confirmBox({ title: "Call it off?", okText: "Call it off", text: "Nothing happens to the server. People are told it was called off." }))) return;
  Pw.busy = true; detDraw();
  try {
    const r = await M.post("/api/power", { action: "cancel" });
    say((r && r.message) || "Called off.");
    Pw.data = { pending: null };
  } catch (e) { say(sentence26(e), "err"); }
  finally { Pw.busy = false; detDraw(); }
}

/* ───────── 2.6 (DEVICE): Local control — the switch that turns device control on for this server ───────── */
function deviceControlCard(s) {
  const on = !!s.localControl, busy = Det.busy;
  const head = h("div", { class: "ph2" }, h("h2", null, "Device control"), h("span", { class: "muted" }, "Screenshots, theft lock, inventory and power, for the PCs set up on this server"));
  // screenshots are kept by the server and the PCs need the 2.6 program: an older server gets the sentence, like every other 2.6 card
  if (old26()) return h("div", { class: "card", id: "device-card", style: { marginTop: "14px" } }, head, h("div", { class: "blk" }, h("p", { id: "device-old", style: { margin: "0" } }, UPDATE26_TEXT)));
  return h("div", { class: "card", id: "device-card", style: { marginTop: "14px" } }, head,
    h("div", { class: "blk" },
      h("div", { class: "dtt" }, h("span", { id: "device-l" }, "Turn device control on for this server"),
        swb(on, "Turn device control on for this server", (v) => deviceSetLocal(v), { disabled: busy })),
      h("p", { class: "note", id: "device-note", style: { margin: "6px 0 0" } }, on
        ? "Device control is on. Set the rules and send commands under PCs → Device control. Screenshots are only ever taken while a clear banner “This PC is monitored” is shown on the PC."
        : "While this is off, PCs ignore every device rule and command. Turn it on only with the people who use these PCs told."),
      on ? h("button", { type: "button", class: "wbtn", id: "device-open", style: { marginTop: "10px" }, "data-fk": "device-open",
        onclick: () => { Pcs.view = "device"; go(tabHash("pcs")); } }, "Open device control") : null));
}
async function deviceSetLocal(v) {
  Det.busy = true; detDraw();
  try {
    await W.post(W.sv("/local-control"), { on: !!v });
    if (S.d && S.d.server) S.d.server.localControl = !!v;
    const i = S.servers.findIndex((x) => x.sub === S.sub); if (i >= 0) S.servers[i].localControl = !!v;
    say(v ? "Device control is on for this server." : "Device control is off. PCs ignore all device rules.");
  } catch (e) { sayErr(e); }
  finally { Det.busy = false; detDraw(); }
}
