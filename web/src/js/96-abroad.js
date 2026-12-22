/* ───────────────────────── 4.10: Console → Allowed abroad (super-admins) ─────────────────────────
   One list for the whole account: the only addresses outside India that may sign in, reach Remote Desktop or use the direct link on any server.
   Every SI Remote server's own public address is on it automatically (so the servers can reach each other). Every server receives the list at its
   next report (within about 5 minutes). Everything goes through the cloud service's /foreign-allow routes. */
const Abr = { data: null, err: null, busy: false, addr: "", note: "", lan: null, lanText: null, att: null, attQ: "" };
const abrAlive = () => conAlive() && S.cview === "abroad";

/** The console nav tab, when the person may see the page. */
function abrTab() { return isSuper() ? [["abroad", "Allowed abroad"]] : []; }

async function conLoadAbroad() {
  const ok = ticket("conabr");
  try {
    const d = await W.get("/foreign-allow");
    const lan = await W.get("/lan-alert-to").catch(() => null);   // 4.10: an older Worker has no such route
    const att = await W.get("/attack-blocks" + (Abr.attQ.trim() ? "?q=" + encodeURIComponent(Abr.attQ.trim()) : "")).catch(() => null);   // 4.13
    if (!ok() || !abrAlive()) return;
    Abr.data = d; Abr.err = null; Abr.lan = lan; Abr.lanText = null; Abr.att = att;
    consoleDraw();
  } catch (e) {
    if (!ok() || !abrAlive() || (e && e.name === "AbortError")) return;
    Abr.err = e; consoleDraw();
  }
}

function conAbroad() {
  const d = Abr.data;
  let body;
  if (Abr.err && !d) body = failCard(Abr.err, () => { Abr.err = null; consoleDraw(); conLoadAbroad(); });
  else if (!d) body = skel(4);
  else body = [abrAttackCard(), abrListCard(d), abrServersCard(d), abrLanCard()];
  return [
    h("h1", { class: "h1", style: { marginBottom: "4px" } }, "Allowed abroad"),
    h("p", { class: "sub", style: { margin: "0 0 14px" } }, "Only addresses in India may connect to the servers. The addresses here may connect from abroad to every server of the account — nothing else lets an address outside India in. A successful sign-in from any other address outside India is blocked at once, its session is signed out and the admins are e-mailed. Servers pick up a change at their next report (within about 5 minutes)."),
    body,
  ];
}

function abrListCard(d) {
  const list = Array.isArray(d.list) ? d.list : [];
  const add = h("form", { style: { display: "flex", gap: "8px", flexWrap: "wrap", alignItems: "flex-end", marginTop: "10px" }, onsubmit: (e) => { e.preventDefault(); abrAdd(); } },
    h("div", null, h("label", { class: "lbl", for: "abr-addr" }, "Address or range"),
      h("input", { class: "in mono", id: "abr-addr", placeholder: "88.214.25.124", style: { width: "180px" }, value: Abr.addr, disabled: Abr.busy, oninput: (e) => { Abr.addr = e.target.value; } })),
    h("div", { style: { flex: "1 1 220px" } }, h("label", { class: "lbl", for: "abr-note" }, "Who or what it is"),
      h("input", { class: "in", id: "abr-note", placeholder: "Ravi's office in Dubai", maxlength: "80", style: { width: "100%" }, value: Abr.note, disabled: Abr.busy, oninput: (e) => { Abr.note = e.target.value; } })),
    h("button", { type: "submit", class: "wbtn pri", id: "abr-add", disabled: Abr.busy }, "Allow"));
  return h("div", { class: "card mb", id: "abr-list" },
    h("div", { class: "ph2" }, h("h2", null, "Addresses allowed abroad"), pill(String(list.length), "gry")),
    list.length ? list.map((x) => h("div", { class: "kvr", "data-addr": x.addr },
      h("span", { class: "k" }, h("span", { class: "mono b" }, x.addr),
        h("span", { class: "muted", style: { display: "block", fontWeight: "400", fontSize: "12px" } }, [x.note, x.by, x.at ? fmtWhen(x.at) : ""].filter(Boolean).join(" · "))),
      h("span", { class: "v" }, h("button", { type: "button", class: "wbtn sm", disabled: Abr.busy, "data-fk": "abr-rm-" + x.addr, onclick: () => abrRemove(x.addr) }, "Remove"))))
      : emptyRow("No address is allowed abroad. Only the servers' own addresses (below) may connect from outside India."),
    h("div", { class: "blk" }, add,
      h("p", { class: "note", style: { margin: "10px 0 0" } }, "One address like 88.214.25.124, or a range like 88.214.25.0/24. Addresses inside a network (192.168…, 10…, 172.16–31…) are always allowed and never blocked; they do not go here.")));
}

function abrServersCard(d) {
  const list = Array.isArray(d.servers) ? d.servers : [];
  return h("div", { class: "card", id: "abr-servers" },
    h("div", { class: "ph2" }, h("h2", null, "The servers' own addresses"), h("span", { class: "muted" }, "Allowed automatically")),
    list.length ? list.map((x) => h("div", { class: "kvr" }, h("span", { class: "k" }, x.label), h("span", { class: "v mono" }, x.ip)))
      : emptyRow("No server has reported a public address yet."),
    h("p", { class: "note", style: { margin: "10px 16px 12px" } }, "The address each server reports from, so that servers in India and abroad can connect to each other. It follows the server when its address changes."));
}

/** 4.10: who is e-mailed at once when one address inside an office network makes 5 failed sign-ins on a server (on top of each server's alert people). */
function abrLanCard() {
  if (!Abr.lan) return null;
  const val = Abr.lanText !== null ? Abr.lanText : (Abr.lan.list || []).join(", ");
  return h("div", { class: "card", id: "abr-lan", style: { marginTop: "14px" } },
    h("div", { class: "ph2" }, h("h2", null, "Failed sign-ins inside the office network")),
    h("p", { class: "note", style: { margin: "0 16px 10px" } }, "Addresses inside a network are never blocked. When one of them makes 5 wrong user names or passwords on a server within 24 hours, an e-mail goes out at once — it can be malware or ransomware on that PC. It goes to each server's alert people and to these addresses (up to 5):"),
    h("form", { style: { display: "flex", gap: "8px", flexWrap: "wrap", margin: "0 16px 14px" }, onsubmit: (e) => { e.preventDefault(); abrLanSave(); } },
      h("input", { class: "in", id: "abr-lan-to", "aria-label": "E-mail addresses", style: { flex: "1 1 320px" }, value: val, disabled: Abr.busy, oninput: (e) => { Abr.lanText = e.target.value; } }),
      h("button", { type: "submit", class: "wbtn pri", disabled: Abr.busy }, "Save")));
}

async function abrLanSave() {
  const list = String(Abr.lanText !== null ? Abr.lanText : (Abr.lan.list || []).join(" ")).split(/[\s,;]+/).filter(Boolean);
  Abr.busy = true; consoleDraw();
  try {
    const r = await W.post("/lan-alert-to", { list });
    Abr.lan = r; Abr.lanText = null;
    say(r.list.length ? "These e-mails now go to " + r.list.join(", ") + " too." : "These e-mails now go only to each server's alert people.");
  } catch (e) { sayErr(e); }
  finally { Abr.busy = false; consoleDraw(); }
}

async function abrAdd() {
  const addr = Abr.addr.trim();
  if (!addr) { say("Type the address to allow.", "err"); return; }
  Abr.busy = true; consoleDraw();
  try {
    const r = await W.post("/foreign-allow", { addr, note: Abr.note.trim() });
    if (Abr.data) Abr.data.list = r.list;
    Abr.addr = ""; Abr.note = "";
    say(addr + " may connect from abroad. The servers pick it up within about 5 minutes.");
  } catch (e) { sayErr(e); }
  finally { Abr.busy = false; consoleDraw(); }
}

async function abrRemove(addr) {
  const yes = await confirmBox({ title: "Remove " + addr + "?", text: "From the next report of each server (within about 5 minutes) a sign-in from this address is blocked at once and its session is signed out.", okText: "Remove" });
  if (!yes) return;
  Abr.busy = true; consoleDraw();
  try {
    const r = await W.post("/foreign-allow/remove", { addr });
    if (Abr.data) Abr.data.list = r.list;
    say(addr + " is no longer allowed abroad.");
  } catch (e) { sayErr(e); }
  finally { Abr.busy = false; consoleDraw(); }
}

/* ───────── 4.13: attackers blocked on all servers (owner, 13 Dec 2026: "if an IP is attacking and is blocked for one server, it must be blocked for all servers") ───────── */
const ABR_SCOPE = { attackers: "Attackers only", all: "Every block", off: "Off (each server blocks only for itself)" };
function abrAttackCard() {
  const a = Abr.att;
  if (!a) return null;   // a Worker older than 4.13
  const kinds = a.kinds || {};
  const flaggedNow = (x) => x.flagged && !x.force && !x.unblocked;
  const rows = (a.list || []).map((x) => h("div", { class: "kvr", "data-att": x.ip, style: flaggedNow(x) ? { background: "#FFF7E6" } : null },
    h("span", { class: "k" }, h("span", { class: "mono b" }, x.ip),
      h("span", { class: "muted", style: { display: "block", fontWeight: "400", fontSize: "12px" } },
        [kinds[x.kind] || x.kind, "first on " + (x.first_label || "?"), x.servers > 1 ? x.servers + " servers" : "", x.reason, x.at ? fmtWhen(x.at) : "",
          x.unblocked ? "UNBLOCKED everywhere" : flaggedNow(x) ? "FLAGGED, not blocked: " + x.flagged : x.flagged ? "blocked anyway (" + x.flagged + ")" : "",
          !x.unblocked && x.kind === "wrong" && a.scope !== "all" ? "this server only (scope)" : ""].filter(Boolean).join(" · "))),
    h("span", { class: "v" },
      flaggedNow(x) ? h("button", { type: "button", class: "wbtn sm dng", disabled: Abr.busy, onclick: () => abrAttack("force", x.ip) }, "Block on all servers anyway") : null,
      x.unblocked ? null : h("button", { type: "button", class: "wbtn sm", style: { marginLeft: "6px" }, disabled: Abr.busy, onclick: () => abrAttack("unblock", x.ip) }, "Unblock everywhere"))));
  const scopeSel = h("select", { class: "in", id: "abr-scope", disabled: Abr.busy, onchange: (e) => abrScope(e.target.value) },
    (a.scopes || ["attackers", "all", "off"]).map((v) => h("option", { value: v, selected: v === a.scope }, ABR_SCOPE[v] || v)));
  return h("div", { class: "card mb", id: "abr-att" },
    h("div", { class: "ph2" }, h("h2", null, "Blocked on all servers"),
      h("span", { class: "muted" }, a.live + " blocked everywhere" + (a.flagged ? " · " + a.flagged + " flagged" : "") + " · up to " + a.max + " per server")),
    h("div", { style: { display: "flex", gap: "8px", flexWrap: "wrap", alignItems: "flex-end", margin: "0 16px 10px" } },
      h("div", null, h("label", { class: "lbl", for: "abr-scope" }, "Share blocks"), scopeSel),
      h("form", { style: { flex: "1 1 260px", display: "flex", gap: "8px" }, onsubmit: (e) => { e.preventDefault(); conLoadAbroad(); } },
        h("input", { class: "in", id: "abr-att-q", "data-fk": "abr-att-q", "aria-label": "Search", placeholder: "Search address, server or reason", style: { flex: "1" }, value: Abr.attQ, oninput: (e) => { Abr.attQ = e.target.value; } }),
        h("button", { type: "submit", class: "wbtn" }, "Search"))),
    rows.length ? rows : emptyRow("No address is blocked on all servers yet."),
    h("p", { class: "note", style: { margin: "10px 16px 12px" } }, "Attackers only: an address one server blocked for a sign-in or wrong password from outside India, fake or disabled user names, a flood (many user names or 20+ wrong passwords in an hour), a direct-link flood, or a block by hand marked \"all servers\" is blocked on every server (SI Remote 4.13 and newer), for every port, in its own firewall rule. A real user name's 5 wrong passwords from India block only that server. Never blocked anywhere: addresses inside a network and the addresses allowed abroad above. An address a server saw sign in successfully within 24 hours is flagged here instead of blocked. A server shares at most 500 addresses an hour. Servers pick up changes at their next report (within about 5 minutes)."));
}
async function abrScope(scope) {
  Abr.busy = true; consoleDraw();
  try { await W.post("/attack-blocks", { action: "scope", scope }); say("Sharing of blocks: " + (ABR_SCOPE[scope] || scope) + ". Every server takes the new list within about 5 minutes."); }
  catch (e) { sayErr(e); }
  finally { Abr.busy = false; await conLoadAbroad(); }
}
async function abrAttack(action, ip) {
  const unblock = action === "unblock";
  const yes = await confirmBox({ title: unblock ? "Unblock " + ip + " on all servers?" : "Block " + ip + " on all servers?",
    text: unblock ? "Every server lifts the block within about 5 minutes. If it attacks again, it is blocked again." : "A server saw this address sign in successfully. Blocking it everywhere can lock out a real user.",
    okText: unblock ? "Unblock everywhere" : "Block everywhere", danger: !unblock });
  if (!yes) return;
  Abr.busy = true; consoleDraw();
  try { await W.post("/attack-blocks", { action, ip }); say(unblock ? ip + " is unblocked on all servers within about 5 minutes." : ip + " is blocked on all servers within about 5 minutes."); }
  catch (e) { sayErr(e); }
  finally { Abr.busy = false; await conLoadAbroad(); }
}
