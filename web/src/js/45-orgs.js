/* ───────────────────────── 2.8: organisations — the client behind servers, its local admins, its PCs & laptops ───────────────────────── */
/*
 * #/orgs                 the organisations (Solution Infotech: all of them; a local admin: theirs)
 * #/o/<id>               one organisation: big tiles for what is inside
 * #/o/<id>/servers       its servers (open one: its own tile home)
 * #/o/<id>/admins[/<e>]  local admins and their rights A (servers) and B (tags + ticks)        Solution Infotech only
 * #/o/<id>/pcs           PCs & laptops: inventory, tags, person, remote desktop, USB, commands  right B
 * #/o/<id>/rules         device rules for every PC or one tag (screenshots, inventory)         right B
 * #/o/<id>/tags          the organisation's tags                                               Solution Infotech, or an admin of every tag
 * #/o/<id>/locks         what local admins cannot change                                       Solution Infotech only
 * #/o/<id>/billing       service start, billing cycle and renewal per server                   Solution Infotech only
 * The cloud service checks every right again (orgs.part.js); the page only leaves out what would be refused.
 */
const O = { pg: null, list: null, listErr: null, q: "", id: "", page: "", arg: "", d: null, dErr: null, pcs: null, pcsErr: null,
  sel: new Set(), filter: "all", tag: "", pq: "", adm: "", busy: false, gen: 0 };
const ORG_PERM_WORDS = {
  approve: ["Approve, block and unblock PCs", ""], users: ["Assign people to PCs and give remote desktop", ""],
  programs: ["Program install and remove rules", "Used by the PC program from the next update"], websites: ["Website filter — block sites on the PCs", ""],
  devices: ["USB drives, printing, copy and paste", ""], shots: ["Screenshots", ""], location: ["Laptop location", ""],
  power: ["Message, lock, log off, restart, shut down", ""], wipe: ["Theft lock settings and forgetting saved sign-ins", ""],
  assist: ["Remote help: see a PC's screen when the person allows it", "The person is always asked first"],
};
const ORG_LOCK_TEXT = {
  usb: ["USB drives", "The USB setting of every PC stays as Solution Infotech set it."],
  screenshots: ["Screenshots", "Whether and how often screenshots are taken."],
  inventory: ["Inventory", "How often PCs report their hardware and programs."],
  hours: ["Working hours", "When PCs may be used."],
  rdp: ["Remote desktop access", "Which PCs may open the remote screen (the others are managed only)."],
  web: ["Website filter", "Which websites the PCs may open (adult sites and your own list)."],
};

/** Are organisations on for this person: the service knows them (2.8), and the person is Solution Infotech or a local admin of one. */
function orgsOn() { return MULTI && !!(S.me && S.me.features && S.me.features.orgs) && (S.role === "super" || (Array.isArray(S.me.orgs) && S.me.orgs.length > 0)); }
/** Where "home" is: the list, or for a local admin of one organisation that organisation. */
function orgsHome() { const m = (S.me && S.me.orgs) || []; return S.role === "super" || m.length !== 1 ? "#/orgs" : "#/o/" + encodeURIComponent(m[0].id); }
const orgSuper = () => S.role === "super";
const oUrl = (path) => "/org/" + encodeURIComponent(O.id) + (path || "");
const oHash = (page, arg) => "#/o/" + encodeURIComponent(O.id) + (page ? "/" + page : "") + (arg ? "/" + encodeURIComponent(arg) : "");
const oMe = () => (O.d && O.d.me) || { super: false, a: [], b: false, allTags: false, tags: [], perms: [] };
const oMay = (perm) => { const m = oMe(); return m.super || (m.b && m.perms.includes(perm)); };
const oLocked = (key) => !!(O.d && O.d.locks && O.d.locks[key]);
const oAlive = () => (S.view === "orgs" || S.view === "org") && !!(O.pg && document.contains(O.pg));
const pcOnline = (p) => !!p.lastSeen && Date.now() - p.lastSeen < 12 * 60000;
const pcRef = (p) => p.sub + "/" + p.id;
/** "i5-8250U" from "Intel(R) Core(TM) i5-8250U CPU @ 1.60GHz"; other makers keep their name, shortened. */
function cpuShort(t) {
  const s = String(t || "").replace(/\((R|TM|tm|r)\)/g, "").replace(/\s+/g, " ").trim();
  const m = /\b(i[3579]-\w+|Ultra \d \w+|Ryzen \d \w+|Celeron \w+|Pentium \w+|Xeon \w+[- ]?\w*)/i.exec(s);
  return m ? m[1] : s.replace(/ CPU.*$/, "").replace(/^(Intel|AMD) /, "").slice(0, 22);
}
/** A padlock chip: "<what> · set by Solution Infotech". */
const lockChip = (what) => h("span", { class: "lchip" }, icon("lock", 12, "currentColor", 2.4), what + " · set by Solution Infotech");

/* ───────── opening ───────── */
function orgShell() {
  closePop();
  S.gen++; O.gen++;
  mount($("#main"), h("div", { class: "obody" }, O.pg = h("div", { class: "pg opg" })));
  resetTimers();
}
function showOrgs() {
  const again = S.view === "orgs" && oAlive();
  S.view = "orgs";
  if (!again) { orgShell(); O.list = null; O.listErr = null; }
  drawHeader();
  orgsDraw();
  orgLoadList();
}
async function showOrg(id, page, arg) {
  const pages = ["", "servers", "admins", "pcs", "rules", "tags", "locks", "billing", "key", "care"];
  const p = pages.includes(page) ? page : "";
  const sameOrg = (S.view === "org" || S.view === "orgs") && O.id === id && oAlive() && O.d;
  S.view = "org";
  if (!sameOrg) { orgShell(); O.id = id; O.d = null; O.dErr = null; O.pcs = null; O.pcsErr = null; O.sel = new Set(); O.filter = "all"; O.tag = ""; O.pq = ""; O.key = null; O.pcPage = 0; }
  if (O.page !== p) { O.sel = new Set(); closePop(); }
  O.page = p; O.arg = arg || "";
  if (p === "admins") O.adm = arg || O.adm || "";
  drawHeader();
  orgDraw();
  if (!sameOrg) await orgLoad();
  if ((p === "pcs" || p === "tags" || p === "rules") && !O.pcs && oMe().b) orgLoadPcs();
}
function orgTick(back) {
  if (!oAlive()) return;
  if (S.view === "orgs") { if (back || due("orgs", 60000)) orgLoadList(true); return; }
  if (back || due("org", 60000)) { orgLoad(true); if (O.page === "pcs" && oMe().b) orgLoadPcs(true); }
}

/* ───────── loading ───────── */
async function orgLoadList(quiet) {
  const ok = ticket("orgs");
  try { const list = await W.get("/orgs"); if (!ok()) return; O.list = list; O.listErr = null; }
  catch (e) { if (!ok()) return; if (!quiet || !O.list) O.listErr = e; }
  if (S.view === "orgs") orgsDraw();
}
async function orgLoad(quiet) {
  const ok = ticket("org"), id = O.id;
  try { const d = await W.get(oUrl("")); if (!ok() || id !== O.id) return; O.d = d; O.dErr = null; }
  catch (e) { if (!ok() || id !== O.id) return; if (!quiet || !O.d) O.dErr = e; }
  if (S.view === "org") orgDraw();
}
async function orgLoadPcs(quiet) {
  const ok = ticket("orgpcs"), id = O.id;
  try {
    const d = await W.get(oUrl("/pcs"));
    if (!ok() || id !== O.id) return;
    O.pcs = d.pcs || []; O.pcsErr = null;
    const have = new Set(O.pcs.map(pcRef)); for (const k of [...O.sel]) if (!have.has(k)) O.sel.delete(k);
  } catch (e) { if (!ok() || id !== O.id) return; if (!quiet || !O.pcs) O.pcsErr = e; }
  if (S.view === "org") orgDraw();
}
/** Runs a change, then reloads what it touched. Errors go to the message line. */
async function orgDo(fn, after, okText) {
  if (O.busy) return false;
  O.busy = true; if (S.view === "org") orgDraw();
  try { const r = await fn(); if (okText) say(typeof okText === "function" ? okText(r) : okText); return r || true; }
  catch (e) { sayErr(e); return false; }
  finally {
    O.busy = false;
    if (after === "pcs") await orgLoadPcs(true); else if (after === "org") await orgLoad(true); else if (after === "both") { await orgLoad(true); await orgLoadPcs(true); }
    if (S.view === "org") orgDraw();
  }
}

/* ───────── the list of organisations ───────── */
function orgsDraw() {
  if (!oAlive() || S.view !== "orgs") return;
  const sup = orgSuper();
  if (O.listErr && !O.list) { mount(O.pg, h("div", { class: "pgh" }, h("h1", { class: "h1" }, "Organisations")), errCard(O.listErr, () => orgLoadList())); return; }
  if (!O.list) { mount(O.pg, h("div", { class: "pgh" }, h("h1", { class: "h1" }, "Organisations")), h("div", { class: "card", style: { padding: "16px" } }, skel(4))); return; }
  const orgs = O.list.filter((o) => o.id), loose = O.list.find((o) => !o.id);
  const q = O.q.trim().toLowerCase();
  const rows = orgs.filter((o) => !q || (o.name + " " + (o.tags || []).join(" ")).toLowerCase().includes(q));
  const tot = (k) => orgs.reduce((a, o) => a + (Number(o[k]) || 0), 0);
  const due = orgs.filter((o) => o.daysToRenewal !== null && o.daysToRenewal !== undefined && o.daysToRenewal <= 30).length;
  const needs = (o) => {
    if (o.servers && o.online < o.servers) return [plural(o.servers - o.online, "server") + " offline", "red"];
    if (o.pcsNew) return [plural(o.pcsNew, "new PC") + " to tag", "amb"];
    if (o.daysToRenewal !== null && o.daysToRenewal !== undefined && o.daysToRenewal <= 7) return [o.daysToRenewal < 0 ? "Renewal overdue" : "Renews soon", "amb"];
    return ["All good", "grn"];
  };
  keepFocus(O.pg, () => mount(O.pg,
    h("div", { class: "pgh" },
      h("div", null, h("h1", { class: "h1" }, "Organisations"),
        h("p", { class: "sub" }, [plural(orgs.length, "organisation"), plural(tot("servers"), "server"), plural(tot("pcs"), "PC"), sup ? plural(tot("localAdmins"), "local admin") : ""].filter(Boolean).join(" · "))),
      h("div", { class: "acts" },
        h("input", { class: "in", style: { width: "220px" }, placeholder: "Search organisation", "aria-label": "Search organisation", value: O.q, "data-fk": "oq",
          oninput: debounce((e) => { O.q = e.target.value; orgsDraw(); }, 120) }),
        h("button", { type: "button", class: "wbtn", "data-fk": "o-ref", onclick: () => orgLoadList().then(() => say("Updated.")) }, "Refresh"),
        sup ? h("button", { type: "button", class: "wbtn pri", "data-fk": "o-add", onclick: orgAddDialog }, "Add organisation") : null)),
    h("div", { class: "cards4" },
      okpi(String(orgs.length), "organisations"),
      okpi(tot("online") + " / " + tot("servers"), "servers online", tot("online") < tot("servers") ? "bad" : ""),
      okpi(String(tot("pcs")), "PCs & laptops" + (tot("pcsNew") ? " · " + tot("pcsNew") + " new" : "")),
      okpi(String(due), "renewals in 30 days", due ? "warn" : "")),
    h("div", { class: "card otw" }, h("table", { class: "otable" },
      h("thead", null, h("tr", null, h("th", null, "Organisation"), h("th", null, "Tags"), h("th", null, "Servers"), sup ? h("th", null, "Local admins") : null,
        h("th", null, "PCs & laptops"), h("th", null, "Needs you"), sup ? h("th", null, "Renews") : null, h("th", { "aria-label": "Open" }))),
      h("tbody", null,
        rows.map((o) => { const n = needs(o); return h("tr", { class: "click", onclick: () => go("#/o/" + encodeURIComponent(o.id)) },
          h("td", null, h("a", { class: "b", href: "#/o/" + encodeURIComponent(o.id), onclick: (e) => e.stopPropagation() }, o.name),
            sup && o.billingMonths ? h("div", { class: "muted" }, cycleText(o.billingMonths)) : null),
          h("td", null, h("span", { class: "chips" }, (o.tags || []).map((t) => h("span", { class: "chip" }, t)))),
          h("td", { class: "num" }, o.online + " / " + o.servers),
          sup ? h("td", { class: "num" }, String(o.localAdmins || 0)) : null,
          h("td", { class: "num" }, String(o.pcs) + (o.pcsNew ? " · " + o.pcsNew + " new" : "")),
          h("td", null, pill(n[0], n[1])),
          sup ? h("td", null, o.renewsOn ? fmtDay(o.renewsOn) : "—") : null,
          h("td", { class: "right" }, h("a", { class: "wbtn sm", href: "#/o/" + encodeURIComponent(o.id), onclick: (e) => e.stopPropagation() }, "Open"))); }),
        rows.length ? null : h("tr", null, h("td", { colspan: "8", class: "muted", style: { padding: "16px" } }, orgs.length ? "No organisation matches." : sup ? "No organisations yet. Add one, or give a server a client name." : "You are not a local admin of any organisation yet."))))),
    loose && sup ? orgLooseCard(loose, orgs) : null));
}

/** 2.8.1: the servers that belong to no organisation yet, listed with Open and "Put in organisation" (a new one or an existing one). */
function orgLooseCard(loose, orgs) {
  const rows = (loose.subs || []).map((sub) => S.servers.find((x) => x.sub === sub) || { sub, label: sub });
  return h("div", { class: "card otw", style: { marginTop: "12px" }, id: "org-loose" },
    h("div", { class: "obar" }, h("b", null, "Servers without an organisation"), h("span", { class: "muted" }, plural(rows.length, "server") + " · put each one in its client's organisation")),
    h("table", { class: "otable" },
      h("thead", null, h("tr", null, h("th", null, "Server"), h("th", null, "Status"), h("th", null, "PCs"), h("th", null, "Link"), h("th", null, "Version"), h("th", { "aria-label": "Actions" }))),
      h("tbody", null, rows.map((s) => { const st = srvState(s), open = "#/s/" + encodeURIComponent(s.sub) + "/home";
        return h("tr", { class: "click", onclick: () => go(open) },
          h("td", null, h("a", { class: "b", href: open, onclick: (e) => e.stopPropagation() }, s.label), s.computer ? h("div", { class: "muted" }, s.computer) : null),
          h("td", null, pill(st.text, st.pill)), h("td", { class: "num" }, String(s.pcs || 0)), h("td", null, s.link ? linkTag(s) : "—"), h("td", null, s.version || "—"),
          h("td", { class: "right" }, h("a", { class: "wbtn sm", href: open, onclick: (e) => e.stopPropagation() }, "Open"),
            h("button", { type: "button", class: "wbtn sm pri", style: { marginLeft: "6px" }, onclick: (e) => { e.stopPropagation(); orgPutDialog(s, orgs); } }, "Put in organisation"))); }))));
}
function orgPutDialog(s, orgs) {
  const NEW = "__new__";
  let pick = orgs.length ? orgs[0].id : NEW;
  const name = h("input", { class: "in", maxlength: 80, value: s.client || "", placeholder: "e.g. Mimani Traders", "aria-label": "New organisation's name" });
  const nameRow = h("div", { style: { marginTop: "10px" } }, h("label", { class: "lbl" }, "New organisation's name"), name);
  nameRow.hidden = pick !== NEW;
  const sel = selectEl(orgs.map((o) => [o.id, o.name]).concat([[NEW, "+ New organisation…"]]), pick, (v) => { pick = v; nameRow.hidden = v !== NEW; if (v === NEW) name.focus(); }, { "aria-label": "Organisation" });
  openDialog({ title: "Put " + s.label + " in an organisation", okText: "Save", enterOk: true,
    body: h("div", null, h("label", { class: "lbl" }, "Organisation"), sel, nameRow,
      h("p", { class: "note", style: { margin: "10px 0 0" } }, "The server's client name becomes the organisation's name. Its PCs show there as new PCs until you tag them.")),
    onOk: async () => {
      let id = pick;
      if (pick === NEW) {
        const n = name.value.trim(); if (!n) throw new Error("Enter the organisation's name.");
        const r = await W.post("/orgs", { name: n });
        id = r.org.id;
        if (S.me && Array.isArray(S.me.orgs)) S.me.orgs.push({ id: r.org.id, name: r.org.name });
      }
      await W.post("/org/" + encodeURIComponent(id) + "/servers", { sub: s.sub });
      say(s.label + " is now in " + (pick === NEW ? name.value.trim() : (orgs.find((o) => o.id === id) || {}).name) + ".");
      await Promise.all([orgLoadList(true), loadServers(true)]);
    } });
}
const okpi = (v, k, cls) => h("div", { class: "card kpi okpi" }, h("span", { class: cx("v", cls) }, v), h("span", { class: "k2" }, k));

function orgAddDialog() {
  const inp = h("input", { class: "in", maxlength: 80, "aria-label": "Name" });
  const lc = h("input", { class: "in", type: "number", min: 0, max: 100000, value: "0", "aria-label": "Local PCs committed", style: { width: "140px" } });
  openDialog({ title: "Add organisation", okText: "Add", enterOk: true,
    body: h("div", null, h("label", { class: "lbl" }, "Name"), inp,
      h("label", { class: "lbl", style: { marginTop: "10px" } }, "Local PCs committed (0 = unlimited)"), lc,
      h("p", { class: "note", style: { margin: "8px 0 0" } }, "It gets the tags HO and Branch and works with or without a server. Servers join it from its Servers page; each server has its own users committed.")),
    onOk: async () => {
      const name = inp.value.trim(); if (!name) throw new Error("Enter the organisation's name.");
      const n = Number(lc.value || 0); if (!Number.isInteger(n) || n < 0) throw new Error("Enter a whole number of local PCs (0 = unlimited).");
      const r = await W.post("/orgs", { name, localCommitted: n });
      say(name + " was added.");
      if (S.me && Array.isArray(S.me.orgs)) S.me.orgs.push({ id: r.org.id, name: r.org.name });
      go("#/o/" + encodeURIComponent(r.org.id));
    } });
}

/* ───────── one organisation ───────── */
const ORG_PAGE_TITLES = { servers: "Servers", admins: "Local admins", pcs: "PCs & laptops", rules: "Device rules", tags: "Tags", locks: "Policies & locks", billing: "Account & period", key: "Organisation key", care: "Care requests" };
function orgHead(title) {
  const d = O.d, name = d ? d.org.name : "…";
  return h("div", { class: "ohead" },
    h("div", { class: "crumb" },
      orgSuper() || ((S.me && S.me.orgs) || []).length > 1 ? [h("a", { href: "#/orgs" }, "Organisations"), h("span", { class: "csep" }, "/")] : null,
      title ? [h("a", { href: oHash("") }, name), h("span", { class: "csep" }, "/"), h("b", null, title)] : h("b", null, name)),
    h("div", { class: "grow" }),
    h("button", { type: "button", class: "wbtn sm", "data-fk": "o-refresh", onclick: () => { orgLoad(); if (O.pcs || O.page === "pcs") orgLoadPcs(); say("Updated."); } }, "Refresh"));
}
function orgDraw() {
  if (!oAlive() || S.view !== "org") return;
  const title = ORG_PAGE_TITLES[O.page] || "";
  if (O.dErr && !O.d) { mount(O.pg, orgHead(title), errCard(O.dErr, () => orgLoad())); return; }
  if (!O.d) { mount(O.pg, orgHead(title), h("div", { class: "card", style: { padding: "16px" } }, skel(5))); return; }
  const me = oMe(), sup = me.super;
  // pages this person may not open fall back to the home
  const allowed = { "": true, servers: sup || me.a.length > 0, admins: sup, pcs: me.b, rules: me.b, tags: sup || (me.b && me.allTags), locks: sup, billing: sup, key: sup || (me.b && me.perms.includes("approve")), care: sup || me.b };
  const page = allowed[O.page] ? O.page : "";
  const body = page === "servers" ? orgServersPage() : page === "admins" ? orgAdminsPage() : page === "pcs" ? orgPcsPage() : page === "rules" ? orgRulesPage()
    : page === "tags" ? orgTagsPage() : page === "locks" ? orgLocksPage() : page === "billing" ? orgBillingPage() : page === "key" ? orgKeyPage() : page === "care" ? orgCarePage() : orgHomePage();
  keepFocus(O.pg, () => mount(O.pg, orgHead(ORG_PAGE_TITLES[page] || ""), body));
}

/** 2.9: "28 of 10 committed" with a warning when over (0 = unlimited). */
function committedText(have, committed, unlimited, noun) {
  const many = (n) => (n === 1 ? noun : noun + "s");
  if (have === null || have === undefined) return committed ? committed + " " + many(committed) + " committed" : "";
  if (!committed || unlimited) return plural(have, noun) + (committed ? " · " + committed + " committed (some unlimited)" : " · unlimited");
  return have + " of " + committed + " " + many(committed) + " committed";
}
const overCommitted = (have, committed, unlimited) => !!committed && !unlimited && have !== null && have !== undefined && have > committed;
function orgHomePage() {
  const d = O.d, o = d.org, me = oMe(), sup = me.super;
  const t = (id, title, count, inside, icon, bg, fg, extra) => Object.assign({ id, title, count, inside, icon, bg, fg, href: oHash(id) }, extra || {});
  const locks = Object.keys(d.locks || {}).length;
  const SA = { foot: "Solution Infotech only", footCls: "sa" };
  // Server: the organisation's servers and what is paid for there
  const server = [];
  if (sup || me.a.length) server.push(t("servers", "Servers", (sup ? o.online + " of " + o.servers + " online" : plural(me.a.length, "server")),
    "Open a server: who is on now, people, security, backups, settings, activity.", ICONS.server, "#E8EEF9", "#1F4E9C",
    o.servers > o.online ? { badge: (o.servers - o.online) + " offline", badgeCls: "bad" } : overCommitted(o.usersCreated, o.usersCommitted, o.usersUnlimited) ? { badge: "Over committed", badgeCls: "warn" } : null));
  if (sup) server.push(t("billing", "Account & period", o.renewsOn ? "Renews " + fmtDay(o.renewsOn) : "No renewal date", "Service start, period, renewal and users committed of each server.",
    '<path d="M3 6h18v12H3z M3 10h18 M7 15h4"/>', "#EEF1F5", "#3B4763", SA));
  // Local: the office PCs and laptops (works with no server at all)
  const local = [];
  if (me.b) local.push(t("pcs", "PCs & laptops", plural(o.pcs, "device") + (o.pcsNew ? " · " + o.pcsNew + " new" : ""),
    "Inventory, tags, who uses each PC, remote desktop or managed only, USB, lock, log off, shut down.", ICONS.pc, "#E6F4F1", "#0F6B5C",
    o.pcsNew ? { badge: plural(o.pcsNew, "new PC") + " to tag", badgeCls: "warn" } : null));
  if (sup || oMay("approve")) local.push(t("key", "Organisation key", o.hasLocalKey ? committedText(o.localPcs, o.localCommitted, false, "local PC") : "Not made yet",
    "Install SI Remote on office PCs with this key: they join this organisation without any server.", '<path d="M14 10a4 4 0 1 0-4 4l1 1h2v2h2v2h3v-3l-4-4z"/>', "#E6F4F1", "#0F6B5C",
    overCommitted(o.localPcs, o.localCommitted, false) ? { badge: "Over committed", badgeCls: "warn" } : null));
  if (me.b) local.push(t("care", "Care requests", "What people asked for", "Requests from the PCs: answer, close, remote help, or forward to Solution Infotech.",
    '<path d="M12 21s-7-4.5-7-10a4 4 0 0 1 7-2.6A4 4 0 0 1 19 11c0 5.5-7 10-7 10z"/>', "#FDECEA", "#C8102E"));
  if (me.b) local.push(t("rules", "Device rules", "Screenshots · inventory", "Rules for every PC or one tag: timed screenshots (the PC shows a notice) and how often PCs report.",
    '<path d="M4 6h16 M4 12h10 M4 18h7"/><circle cx="18" cy="15" r="3"/>', "#F1ECFA", "#5B3BA6"));
  if (sup || (me.b && me.allTags)) local.push(t("tags", "Tags", (o.tags || []).join(" · ") || "No tags", "Group PCs by site: HO, Branch or your own. Add, rename or remove tags.",
    '<path d="M3 12l9-9h9v9l-9 9z M16 8h.01"/>', "#FFF3E0", "#9A5B00"));
  if (sup) local.push(t("admins", "Local admins", plural(o.localAdmins, "admin"), "Who looks after this organisation, their rights and the tags they see; sign-in codes.",
    '<path d="M12 12a4 4 0 1 0 0-8a4 4 0 0 0 0 8z M5 21a7 7 0 0 1 14 0"/>', "#FDECEA", "#C8102E", SA));
  if (sup) local.push(t("locks", "Policies & locks", locks ? plural(locks, "rule") + " locked" : "Nothing locked", "Rules local admins see but cannot change.",
    ICONS.lock, "#FDECEA", "#C8102E", SA));
  const draw = (x) => { const el = homeTile(x); if (x.footCls) el.lastChild.classList.add(x.footCls); return el; };
  const userLine = committedText(o.usersCreated, o.usersCommitted, o.usersUnlimited, "Windows user");
  const localLine = committedText(o.localPcs, o.localCommitted, false, "local PC");
  return h("div", null,
    h("div", { class: "ohero" },
      h("h1", { class: "h1" }, o.name),
      h("span", { class: "chips" }, (o.tags || []).map((x) => h("span", { class: "chip" }, x))),
      sup && o.renewsOn ? h("span", { class: "muted" }, cycleText(o.billingMonths) + " · renews " + fmtDay(o.renewsOn)) : null,
      h("div", { class: "grow" }),
      sup ? h("button", { type: "button", class: "wbtn", "data-fk": "o-rename", onclick: orgRenameDialog }, "Rename") : null,
      sup && !o.servers ? h("button", { type: "button", class: "wbtn line", "data-fk": "o-del", onclick: orgDeleteAsk }, "Delete") : null),
    server.length ? h("div", { class: "osec", id: "org-sec-server" },
      h("div", { class: "osech" }, h("h2", null, "Server"), h("span", { class: "muted" }, o.servers ? plural(o.servers, "server") + " · " + o.online + " online" : "No server yet"),
        userLine ? h("span", { class: cx("cline", overCommitted(o.usersCreated, o.usersCommitted, o.usersUnlimited) && "over") }, userLine) : null),
      h("div", { class: "stiles" }, server.map(draw))) : null,
    local.length ? h("div", { class: "osec", id: "org-sec-local" },
      h("div", { class: "osech" }, h("h2", null, "Local"), h("span", { class: "muted" }, plural(o.pcs, "PC or laptop", "PCs and laptops") + " · " + o.pcsOnline + " online · works with or without a server"),
        o.hasLocalKey || o.localCommitted ? h("span", { class: cx("cline", overCommitted(o.localPcs, o.localCommitted, false) && "over") }, localLine) : null),
      h("div", { class: "stiles" }, local.map(draw))) : null,
    !sup && !me.b ? h("p", { class: "note" }, "You look after servers of this organisation. Ask Solution Infotech if you should also look after its PCs and laptops.") : null);
}

/* ───────── 2.9: the organisation key (local PCs with no server) ───────── */
function orgKeyPage() {
  const o = O.d.org, sup = oMe().super;
  if (!O.key) { if (!O.keyLoading) { O.keyLoading = true; W.get(oUrl("/localkey")).then((r) => { O.key = r; }).catch((e) => { O.key = { error: e }; }).then(() => { O.keyLoading = false; orgDraw(); }); }
    return h("div", { class: "card", style: { padding: "16px" } }, skel(3)); }
  if (O.key.error) return errCard(O.key.error, () => { O.key = null; orgDraw(); });
  const k = O.key, codeEl = h("div", { class: "keybox mono", id: "org-key" }, k.key);
  return h("div", null,
    h("div", { class: "pgh" }, h("div", null, h("h1", { class: "h1" }, "Organisation key"),
      h("p", { class: "sub" }, "Run UserSetup on an office PC and paste this key. The PC joins " + o.name + " with no server: it reports its inventory, follows the device rules and takes commands, but never opens a remote screen."))),
    h("div", { class: "card opad" },
      codeEl,
      h("div", { class: "oacts" },
        h("button", { type: "button", class: "wbtn pri", onclick: (e) => copyWithFeedback(e.currentTarget, k.key, codeEl, "key") }, "Copy key"),
        sup ? h("button", { type: "button", class: "wbtn", disabled: O.busy, onclick: async () => {
          if (!(await confirmBox({ title: "Replace the organisation key?", text: "PCs already set up keep working. The old key can no longer add PCs.", okText: "Replace" }))) return;
          const r = await orgDo(() => W.post(oUrl("/localkey"), { rotate: true }), "org", "A new key was made."); if (r && r.key) { O.key = r; orgDraw(); } } }, "Replace key") : null,
        h("div", { class: "grow" }),
        h("span", { class: cx("cline", overCommitted(k.pcs, k.localCommitted, false) && "over") }, committedText(k.pcs, k.localCommitted, false, "local PC")),
        sup ? h("button", { type: "button", class: "wbtn", onclick: orgLocalCommittedDialog }, "Change committed…") : null),
      overCommitted(k.pcs, k.localCommitted, false) ? h("p", { class: "hint2 warn", style: { margin: 0 } }, "More local PCs are set up than the client pays for. Nothing is stopped; this is only a warning.") : null));
}
function orgLocalCommittedDialog() {
  const inp = h("input", { class: "in", type: "number", min: 0, max: 100000, value: String((O.key && O.key.localCommitted) || O.d.org.localCommitted || 0), "aria-label": "Local PCs committed", style: { width: "140px" } });
  openDialog({ title: "Local PCs committed", okText: "Save", enterOk: true,
    body: h("div", null, h("label", { class: "lbl" }, "How many local PCs the client pays for (0 = unlimited)"), inp, h("p", { class: "note", style: { margin: "8px 0 0" } }, "Going over it only shows a warning.")),
    onOk: async () => { const n = Number(inp.value); if (!Number.isInteger(n) || n < 0) throw new Error("Enter a whole number (0 = unlimited)."); await W.post(oUrl(""), { localCommitted: n }); O.key = null; say("Saved."); await orgLoad(true); } });
}
function orgUsersCommittedDialog(s) {
  const inp = h("input", { class: "in", type: "number", min: 0, max: 100000, value: String(s.committed || 0), "aria-label": "Users committed", style: { width: "140px" } });
  openDialog({ title: "Users committed on " + s.label, okText: "Save", enterOk: true,
    body: h("div", null, h("label", { class: "lbl" }, "How many Windows users the client pays for on this server (0 = unlimited)"), inp, h("p", { class: "note", style: { margin: "8px 0 0" } }, "Going over it only shows a warning; users can still be created.")),
    onOk: async () => { const n = Number(inp.value); if (!Number.isInteger(n) || n < 0) throw new Error("Enter a whole number (0 = unlimited)."); await W.post("/server/" + encodeURIComponent(s.sub) + "/committed", { users: n }); say("Saved."); await Promise.all([orgLoad(true), loadServers(true)]); } });
}
async function orgRenameDialog() {
  const name = await askText({ title: "Rename organisation", label: "Name", value: O.d.org.name, okText: "Rename", max: 80 });
  if (!name || name === O.d.org.name) return;
  if (await orgDo(() => W.post(oUrl(""), { name }), "org", "Renamed to " + name + ".")) {
    if (S.me && Array.isArray(S.me.orgs)) { const m = S.me.orgs.find((x) => x.id === O.id); if (m) m.name = name; }
    drawHeader(); loadServers(true);
  }
}
async function orgDeleteAsk() {
  if (!(await confirmBox({ title: "Delete " + O.d.org.name + "?", text: "Its tags, local admins and locks are deleted too. It has no servers.", okText: "Delete", danger: true }))) return;
  try { await W.post(oUrl("/delete"), {}); say(O.d.org.name + " was deleted."); if (S.me && Array.isArray(S.me.orgs)) S.me.orgs = S.me.orgs.filter((x) => x.id !== O.id); go("#/orgs"); }
  catch (e) { sayErr(e); }
}

/* ───────── servers ───────── */
function orgServersPage() {
  const d = O.d, sup = oMe().super;
  const rows = d.servers || [];
  const others = sup ? S.servers.filter((s) => s.orgId !== O.id) : [];
  return h("div", null,
    h("div", { class: "pgh" }, h("div", null, h("h1", { class: "h1" }, "Servers"), h("p", { class: "sub" }, plural(rows.length, "server") + " of " + d.org.name)),
      sup && others.length ? h("div", { class: "acts" }, h("button", { type: "button", class: "wbtn pri", "data-fk": "o-srv-add", onclick: () => orgMoveDialog(others) }, "Move a server here")) : null),
    h("div", { class: "card otw" }, h("table", { class: "otable" },
      h("thead", null, h("tr", null, h("th", null, "Server"), h("th", null, "Status"), h("th", null, "Windows users"), h("th", null, "PCs"), h("th", null, "Link"), h("th", null, "Version"), sup ? h("th", null, "Renews") : null, h("th", { "aria-label": "Actions" }))),
      h("tbody", null, rows.map((s) => { const st = srvState(s), open = "#/s/" + encodeURIComponent(s.sub) + "/home";
        return h("tr", { class: "click", onclick: () => go(open) },
          h("td", null, h("a", { class: "b", href: open, onclick: (e) => e.stopPropagation() }, s.label), s.computer ? h("div", { class: "muted" }, s.computer) : null),
          h("td", null, pill(st.text, st.pill)),
          h("td", { class: cx("num", overCommitted(s.stats && s.stats.accounts ? s.stats.accounts.total : null, s.committed, false) && "overt") },
            committedText(s.stats && s.stats.accounts ? s.stats.accounts.total : null, s.committed, false, "user") || "—"),
          h("td", { class: "num" }, String(s.pcs || 0)), h("td", null, linkTag(s)), h("td", null, s.version || "—"),
          sup ? h("td", null, s.renewsOn ? fmtDay(s.renewsOn) : "—") : null,
          h("td", { class: "right" }, h("a", { class: "wbtn sm", href: open, onclick: (e) => e.stopPropagation() }, "Open"),
            sup ? h("button", { type: "button", class: "wbtn sm", style: { marginLeft: "6px" }, onclick: (e) => { e.stopPropagation(); orgMoveOut(s); } }, "Move out") : null)); }),
        rows.length ? null : h("tr", null, h("td", { colspan: "7", class: "muted", style: { padding: "16px" } }, "No server in this organisation yet."))))));
}
function orgMoveDialog(others) {
  const sel = selectEl(others.map((s) => [s.sub, s.label + (s.client ? "  (" + s.client + ")" : "  (no organisation)")]), others[0].sub, null, { "aria-label": "Server" });
  openDialog({ title: "Move a server into " + O.d.org.name, okText: "Move",
    body: h("div", null, h("label", { class: "lbl" }, "Server"), sel, h("p", { class: "note", style: { margin: "8px 0 0" } }, "Its client name becomes " + O.d.org.name + ". Its PCs keep their tags only if this organisation has them.")),
    onOk: async () => { await W.post(oUrl("/servers"), { sub: sel.value }); say("Moved."); await Promise.all([orgLoad(true), loadServers(true)]); orgDraw(); } });
}
async function orgMoveOut(s) {
  if (!(await confirmBox({ title: "Move " + s.label + " out of " + O.d.org.name + "?", text: "It will have no organisation and no client name. Its local admins with right A lose it.", okText: "Move out", danger: true }))) return;
  await orgDo(() => W.post(oUrl("/servers"), { sub: s.sub, add: false }), "org", s.label + " was moved out.");
  loadServers(true);
}

/* ───────── local admins (Solution Infotech) ───────── */
function orgAdminsPage() {
  const d = O.d, list = d.admins || [], servers = d.servers || [], tags = d.org.tags || [];
  const cur = O.adm === "new" ? null : list.find((a) => a.email === O.adm) || (O.adm ? null : list[0]) || null;
  const isNew = O.adm === "new" || (!cur && !list.length);
  const a = cur || { email: "", name: "", b: true, tags: ["*"], perms: ORG_PERMS_DEFAULT_PAGE.slice(), servers: [] };
  const ed = O.edit && O.edit.key === (isNew ? "new" : a.email) ? O.edit : (O.edit = { key: isNew ? "new" : a.email, name: a.name || "", email: a.email,
    aOn: a.servers.length > 0, servers: new Set(a.servers), b: a.b, all: a.tags.includes("*"), tags: new Set(a.tags.filter((x) => x !== "*")), perms: new Set(a.perms.length || !a.b ? a.perms : ORG_PERMS_DEFAULT_PAGE) });
  const redraw = () => orgDraw();
  const box = (on) => h("span", { class: cx("cbx", on && "on"), "aria-hidden": "true" }, on ? icon("check", 12, "#fff", 3) : null);
  const pick = (on, label, flip, disabled) => h("button", { type: "button", class: cx("opick", on && "on"), "aria-pressed": !!on, disabled: !!disabled, onclick: () => { flip(); redraw(); } }, box(on), label);
  const left = h("div", { class: "card oside" },
    list.map((x) => h("button", { type: "button", class: cx("oitem", !isNew && cur && cur.email === x.email && "on"), onclick: () => go(oHash("admins", x.email)) },
      h("b", null, x.name || x.email), h("span", { class: "muted" },
        [x.servers.length ? "A: " + plural(x.servers.length, "server") : "", x.b ? "B: " + (x.tags.includes("*") ? "all tags" : x.tags.join(", ")) : ""].filter(Boolean).join(" · ") || "No rights"))),
    h("button", { type: "button", class: cx("oitem add", isNew && "on"), onclick: () => go(oHash("admins", "new")) }, "+ Add local admin"));
  const right = h("div", { class: "card oedit" },
    h("div", { class: "ofields" },
      h("label", null, h("span", { class: "lbl" }, "Name"), h("input", { class: "in", value: ed.name, maxlength: 60, "data-fk": "adm-name", oninput: (e) => { ed.name = e.target.value; } })),
      h("label", null, h("span", { class: "lbl" }, "Email (the sign-in code goes here)"), h("input", { class: "in", type: "email", value: ed.email, maxlength: 120, "data-fk": "adm-email", readOnly: !isNew, oninput: (e) => { ed.email = e.target.value; } })),
      cur && cur.lastSeen ? h("span", { class: "muted", style: { alignSelf: "end", paddingBottom: "8px" } }, "Last used " + ago(cur.lastSeen)) : null),
    h("div", { class: "orights" },
      h("div", { class: cx("oright", ed.aOn && "on") },
        pick(ed.aOn, h("b", null, "A · Server monitoring & changes"), () => { ed.aOn = !ed.aOn; if (ed.aOn && !ed.servers.size && servers.length === 1) ed.servers.add(servers[0].sub); }),
        h("p", { class: "note" }, "The server tiles: people, security, backups, apps, activity — for the servers ticked here."),
        h("div", { class: "opicks" }, servers.length ? servers.map((s) => pick(ed.servers.has(s.sub), s.label, () => { if (ed.servers.has(s.sub)) ed.servers.delete(s.sub); else ed.servers.add(s.sub); ed.aOn = ed.servers.size > 0; })) : h("span", { class: "muted" }, "This organisation has no server yet."))),
      h("div", { class: cx("oright", ed.b && "on") },
        pick(ed.b, h("b", null, "B · Local network & users"), () => { ed.b = !ed.b; }),
        h("p", { class: "note" }, "PCs & laptops, people, device rules and commands — for the PCs with the tags ticked here."),
        h("div", { class: "opicks" },
          pick(ed.all, "All tags (also new PCs)", () => { ed.all = !ed.all; }, !ed.b),
          tags.map((t) => pick(!ed.all && ed.tags.has(t), t, () => { ed.all = false; if (ed.tags.has(t)) ed.tags.delete(t); else ed.tags.add(t); }, !ed.b))))),
    h("div", { class: cx("operms", !ed.b && "off") },
      h("b", null, "Inside right B, this admin may"),
      h("div", { class: "opgrid" }, ORG_PERMS_PAGE.map((p) => chkRow(ed.perms.has(p), ORG_PERM_WORDS[p][0], (v) => { if (v) ed.perms.add(p); else ed.perms.delete(p); }, { disabled: !ed.b, sub: ORG_PERM_WORDS[p][1] || null, tight: true })))),
    h("div", { class: "oacts" },
      !isNew ? h("button", { type: "button", class: "wbtn line", disabled: O.busy, onclick: () => orgAdminRemove(cur) }, "Remove admin") : null,
      !isNew ? h("button", { type: "button", class: "wbtn", disabled: O.busy, onclick: () => orgAdminCode(cur) }, "Send sign-in code") : null,
      h("div", { class: "grow" }),
      h("button", { type: "button", class: "wbtn pri", disabled: O.busy, onclick: () => orgAdminSave(ed, isNew) }, isNew ? "Add" : "Save")));
  return h("div", null,
    h("div", { class: "pgh" }, h("div", null, h("h1", { class: "h1" }, "Local admins"),
      h("p", { class: "sub" }, "Right A opens servers; right B looks after PCs, laptops and people. Give either or both."))),
    h("div", { class: "osplit" }, left, right),
    h("p", { class: "note", style: { marginTop: "10px" } }, "Local admins use SI Remote Local Admin on their PC. Send them a sign-in code; it works once, for 15 minutes."));
}
const ORG_PERMS_PAGE = ["approve", "users", "programs", "websites", "devices", "shots", "location", "power", "wipe", "assist"];
const ORG_PERMS_DEFAULT_PAGE = ["approve", "users", "programs", "websites", "location", "power"];
async function orgAdminSave(ed, isNew) {
  const email = String(ed.email || "").trim().toLowerCase();
  if (!email) { say("Enter the admin's email address.", "err"); return; }
  const body = { email, name: ed.name.trim(), b: !!ed.b, tags: ed.all ? ["*"] : [...ed.tags], perms: [...ed.perms], servers: ed.aOn ? [...ed.servers] : [] };
  const r = await orgDo(() => W.post(oUrl("/admins"), body), "org", isNew ? email + " was added." : "Saved.");
  if (r) { O.edit = null; if (isNew) go(oHash("admins", email)); }
}
async function orgAdminRemove(a) {
  if (!(await confirmBox({ title: "Remove " + (a.name || a.email) + "?", text: "They lose both rights in " + O.d.org.name + ". Their paired programs stop showing it.", okText: "Remove", danger: true }))) return;
  if (await orgDo(() => W.del(oUrl("/admins/" + encodeURIComponent(a.email))), "org", (a.name || a.email) + " was removed.")) { O.edit = null; go(oHash("admins")); }
}
async function orgAdminCode(a) {
  try {
    const r = await W.post(oUrl("/admins/" + encodeURIComponent(a.email) + "/code"), { mail: true });
    const codeEl = h("div", { class: "bigcode" }, r.code);
    openDialog({ title: "Sign-in code for " + (a.name || a.email), noCancel: true, okText: "Done",
      body: h("div", null, h("p", { style: { margin: "0 0 10px" } }, r.mailed ? "It was e-mailed to " + a.email + ". You can also read it out:" : "Give " + a.email + " this code:"), codeEl,
        h("p", { class: "note" }, "They open SI Remote Local Admin and enter it within 15 minutes. It works once."),
        h("button", { type: "button", class: "wbtn", onclick: (e) => copyWithFeedback(e.currentTarget, r.code, codeEl, "code") }, "Copy")) });
  } catch (e) { sayErr(e); }
}

/* ───────── PCs & laptops ───────── */
const PC_FILTERS = [["all", "All devices"], ["new", "New (no tag)"], ["laptop", "Laptops"], ["desktop", "Desktops"], ["offline", "Offline"], ["managed", "Managed only"], ["blocked", "Blocked"], ["locked", "Theft-locked"]];
function pcMatches(p, f) {
  switch (f) {
    case "new": return !p.tag;
    case "laptop": return p.kind === "laptop";
    case "desktop": return p.kind === "desktop";
    case "offline": return !pcOnline(p);
    case "managed": return !p.rdp;
    case "blocked": return p.status === "blocked";
    case "locked": return !!(p.lock && p.lock.at);
    default: return true;
  }
}
function orgPcsPage() {
  const tags = O.d.org.tags || [], me = oMe();
  if (O.pcsErr && !O.pcs) return h("div", null, errCard(O.pcsErr, () => orgLoadPcs()));
  if (!O.pcs) return h("div", { class: "card", style: { padding: "16px" } }, skel(6));
  const all = O.pcs, q = O.pq.trim().toLowerCase();
  const rows = all.filter((p) => pcMatches(p, O.filter) && (!O.tag || p.tag === O.tag) &&
    (!q || [p.pc, p.alias, p.user, p.assigned, p.serial, p.model, p.server, p.tag].join(" ").toLowerCase().includes(q)));
  const picked = all.filter((p) => O.sel.has(pcRef(p)));
  const locks = Object.keys(O.d.locks || {});
  const left = h("div", { class: "card oside" },
    PC_FILTERS.map(([id, t]) => h("button", { type: "button", class: cx("oitem row", O.filter === id && !O.tag && "on"), onclick: () => { O.filter = id; O.tag = ""; O.pcPage = 0; orgDraw(); } },
      h("span", null, t), h("span", { class: "cnt" }, String(all.filter((p) => pcMatches(p, id)).length)))),
    h("div", { class: "olh" }, "TAGS"),
    tags.filter((t) => me.super || me.allTags || me.tags.includes(t)).map((t) => h("button", { type: "button", class: cx("oitem row", O.tag === t && "on"), onclick: () => { O.tag = O.tag === t ? "" : t; O.filter = "all"; O.pcPage = 0; orgDraw(); } },
      h("span", null, t), h("span", { class: "cnt" }, String(all.filter((p) => p.tag === t).length)))),
    me.super || me.allTags ? h("a", { class: "oitem row add", href: oHash("tags") }, "+ Manage tags") : null);
  // 2.9: 25 devices a page instead of a long scrolling list
  const pages = Math.max(1, Math.ceil(rows.length / HIST_PAGE));
  if ((O.pcPage || 0) >= pages) O.pcPage = pages - 1;
  const shown = rows.slice((O.pcPage || 0) * HIST_PAGE, ((O.pcPage || 0) + 1) * HIST_PAGE);
  const allSel = shown.length > 0 && shown.every((p) => O.sel.has(pcRef(p)));
  const flipAll = () => { if (allSel) shown.forEach((p) => O.sel.delete(pcRef(p))); else shown.forEach((p) => O.sel.add(pcRef(p))); orgDraw(); };
  const table = h("table", { class: "otable pcs" },
    h("thead", null, h("tr", null,
      h("th", { class: "ck" }, h("input", { type: "checkbox", checked: allSel, "aria-label": "Select every device shown", onchange: flipAll })),
      h("th", null, "Device"), h("th", null, "Tag"), h("th", null, "Person"), h("th", null, "Hardware"), h("th", null, "Remote desktop"), h("th", null, "Server"), h("th", null, "Last seen"), h("th", null, "Status"))),
    h("tbody", null, shown.map((p) => {
      const on = O.sel.has(pcRef(p));
      const hw = [cpuShort(p.cpu), p.ramGb ? p.ramGb + " GB" : "", p.diskGb ? Math.round(p.diskGb) + " GB disk" : ""].filter(Boolean).join(" · ");
      const st = p.status === "blocked" ? ["Blocked", "red"] : p.lock && p.lock.at ? ["Theft-locked", "red"] : pcOnline(p) ? ["Online", "grn"] : ["Offline", "gry"];
      return h("tr", { class: cx("click", on && "sel"), onclick: () => orgPcDetail(p) },
        h("td", { class: "ck", onclick: (e) => e.stopPropagation() }, h("input", { type: "checkbox", checked: on, "aria-label": "Select " + p.pc, onchange: () => { if (on) O.sel.delete(pcRef(p)); else O.sel.add(pcRef(p)); orgDraw(); } })),
        h("td", null, h("b", null, p.alias || p.pc), p.alias ? h("span", { class: "muted pcalias" }, " " + p.pc) : null, h("div", { class: "muted" }, [p.kind === "laptop" ? "Laptop" : p.kind === "desktop" ? "Desktop" : "", p.os].filter(Boolean).join(" · ") || "Waiting for its inventory")),
        h("td", null, p.tag ? h("span", { class: "chip" }, p.tag) : pill("New", "amb")),
        h("td", null, p.assigned || shortName(p.user) || "—", p.assigned && p.user ? h("div", { class: "muted" }, shortName(p.user)) : null),
        h("td", { class: "muted" }, hw || "—"),
        h("td", null, p.rdp ? h("span", { class: "okt" }, "Yes") : h("span", { class: "muted" }, "Managed only")),
        h("td", { class: "muted" }, p.server),
        h("td", { class: "muted" }, pcOnline(p) ? "Now" : agoShort(p.lastSeen)),
        h("td", null, pill(st[0], st[1])));
    }), rows.length ? null : h("tr", null, h("td", { colspan: "9", class: "muted", style: { padding: "16px" } }, all.length ? "No device matches." : "No PC or laptop yet. Install SI Remote (UserSetup) on them with a server's client key."))));
  return h("div", null,
    locks.length ? h("div", { class: "lchips" }, locks.map((k) => lockChip((ORG_LOCK_TEXT[k] || [k])[0]))) : null,
    h("div", { class: "osplit" }, left,
      h("div", { class: "card otw" },
        h("div", { class: "obar" },
          picked.length ? orgPcActions(picked) : [h("b", null, O.tag ? "Tag " + O.tag : (PC_FILTERS.find((x) => x[0] === O.filter) || PC_FILTERS[0])[1]), h("span", { class: "muted" }, plural(rows.length, "device") + " · tick rows for actions")],
          h("div", { class: "grow" }),
          h("input", { class: "in", style: { width: "200px" }, placeholder: "Search PC, person, serial", "aria-label": "Search devices", value: O.pq, "data-fk": "opq",
            oninput: debounce((e) => { O.pq = e.target.value; orgDraw(); }, 150) }),
          h("button", { type: "button", class: "wbtn sm", onclick: () => orgPcsCsv(rows) }, "Export")),
        table, pager(O.pcPage || 0, pages, rows.length, (n) => { O.pcPage = n; orgDraw(); }))));
}
function orgPcActions(picked) {
  const me = oMe(), tags = (O.d.org.tags || []).filter((t) => me.super || me.allTags || me.tags.includes(t));
  const n = picked.length, who = n === 1 ? picked[0].pc : plural(n, "device");
  const cmd = (kind, title, text, danger) => ({ title, desc: text, run: () => orgCommand(picked, kind, title, text, danger) });
  const items = [];
  if (oMay("power")) items.push(cmd("message", "Send a message", "Shows a message on the screen."), cmd("lock", "Theft lock", "Locks the PC and shows the theft-lock message.", true),
    cmd("unlock", "Unlock", "Ends the theft lock."), cmd("signout", "Log off", "Signs the person out of Windows.", true), cmd("restart", "Restart", "Restarts the PC.", true), cmd("shutdown", "Shut down", "Shuts the PC down.", true));
  if (oMay("shots")) items.push(cmd("screenshot", "Screenshot now", "Takes a screenshot (the PC shows the notice)."));
  items.push(cmd("inventory", "Collect inventory", "Asks the PC for its hardware and programs now."));
  if (oMay("wipe")) items.push(cmd("wipe", "Forget saved sign-ins", "Removes every saved Windows password from the PC. Nothing else.", true));
  return [
    h("b", null, n + " selected"),
    n === 1 ? h("button", { type: "button", class: "wbtn sm", disabled: O.busy, onclick: () => orgAliasDialog(picked[0]) }, "Alias…") : null,
    tags.length ? selectEl([["", "Set tag…"]].concat(tags.map((t) => [t, t])), "", (v) => { if (v) orgPcSet(picked, { tag: v }, "Tag " + v + " set on " + who + "."); }, { "aria-label": "Set tag", class: "sel2 sm", disabled: O.busy }) : null,
    oMay("users") ? h("button", { type: "button", class: "wbtn sm", disabled: O.busy, onclick: () => orgAssignDialog(picked) }, "Person…") : null,
    oMay("users") ? h("button", { type: "button", class: "wbtn sm", disabled: O.busy || (oLocked("rdp") && !me.super), title: oLocked("rdp") && !me.super ? "Set by Solution Infotech" : null,
      onclick: () => orgRdpDialog(picked) }, "Remote desktop…") : null,
    oMay("devices") ? selectEl([["", "USB drives…"], ["allow", "Allow"], ["ro", "Read only"], ["block", "Block"]], "", (v) => { if (v) orgPcSet(picked, { usb: v }, "USB drives set on " + who + "."); },
      { "aria-label": "USB drives", class: "sel2 sm", disabled: O.busy || (oLocked("usb") && !me.super) }) : null,
    oMay("approve") ? h("button", { type: "button", class: "wbtn sm", disabled: O.busy, onclick: () => orgBlockAsk(picked) }, picked.every((p) => p.status === "blocked") ? "Unblock" : "Block…") : null,
    items.length ? actionsMenu("Commands", items, "orgcmd") : null,
    h("button", { type: "button", class: "lnk", onclick: () => { O.sel.clear(); orgDraw(); } }, "Clear"),
  ];
}
const orgRefs = (list) => list.map((p) => ({ sub: p.sub, id: p.id }));
function orgPcSet(list, change, okText) { return orgDo(() => W.post(oUrl("/pcs"), Object.assign({ pcs: orgRefs(list) }, change)), "pcs", okText); }
function orgAliasDialog(p) {
  const inp = h("input", { class: "in", maxlength: 60, value: p.alias || "", placeholder: "e.g. Accounts desk", "aria-label": "Alias" });
  openDialog({ title: "Alias for " + p.pc, okText: "Save", enterOk: true,
    body: h("div", null, h("label", { class: "lbl" }, "Alias"), inp, h("p", { class: "note", style: { margin: "8px 0 0" } }, "Shown instead of the PC's Windows name everywhere. Leave it empty to show the Windows name again.")),
    onOk: async () => { await W.post(oUrl("/pcs"), { pcs: orgRefs([p]), alias: inp.value.trim() || null }); say("Saved."); await orgLoadPcs(true); } });
}
function orgAssignDialog(list) {
  const inp = h("input", { class: "in", maxlength: 60, value: list.length === 1 ? list[0].assigned || "" : "", "aria-label": "Person" });
  openDialog({ title: "Who uses " + (list.length === 1 ? list[0].pc : plural(list.length, "device")) + "?", okText: "Save", enterOk: true,
    body: h("div", null, h("label", { class: "lbl" }, "Name"), inp, h("p", { class: "note", style: { margin: "8px 0 0" } }, "Leave empty to show the Windows user instead.")),
    onOk: async () => { await W.post(oUrl("/pcs"), { pcs: orgRefs(list), assigned: inp.value.trim() || null }); say("Saved."); await orgLoadPcs(true); } });
}
function orgRdpDialog(list) {
  let on = list.some((p) => !p.rdp);
  const seg = segEl([[true, "May open the remote screen"], [false, "Managed only"]], on, (v) => { on = v; }, "Remote desktop");
  openDialog({ title: "Remote desktop on " + (list.length === 1 ? list[0].pc : plural(list.length, "device")), okText: "Save",
    body: h("div", null, seg, h("p", { class: "note", style: { margin: "10px 0 0", lineHeight: "1.5" } },
      "Managed only: the PC keeps reporting, follows the rules and takes commands, but SI Remote shows no Connect button on it and the server does not accept its remote screen.")),
    onOk: async () => { await W.post(oUrl("/pcs"), { pcs: orgRefs(list), rdp: on }); say(on ? "Remote desktop allowed." : "Set to managed only."); await orgLoadPcs(true); } });
}
async function orgBlockAsk(list) {
  const unblock = list.every((p) => p.status === "blocked");
  if (!unblock && !(await confirmBox({ title: "Block " + (list.length === 1 ? list[0].pc : plural(list.length, "device")) + "?", text: "A blocked PC cannot connect to any server until it is unblocked.", okText: "Block", danger: true }))) return;
  orgPcSet(list, { status: unblock ? "active" : "blocked" }, unblock ? "Unblocked." : "Blocked.");
}
function orgCommand(list, kind, title, text, danger) {
  const who = list.length === 1 ? list[0].pc : plural(list.length, "device");
  const needText = kind === "message";
  const inp = needText || kind === "signout" || kind === "restart" || kind === "shutdown" ? h("input", { class: "in", maxlength: 300, placeholder: needText ? "Please save your work." : "Optional message shown first", "aria-label": "Message" }) : null;
  openDialog({ title: title + " — " + who, okText: title, okClass: danger ? "wbtn dng" : "wbtn pri", enterOk: true,
    body: h("div", null, h("p", { style: { margin: "0 0 10px" } }, text), inp ? [h("label", { class: "lbl" }, needText ? "Message" : "Message (optional)"), inp] : null),
    onOk: async () => {
      const t = inp ? inp.value.trim() : "";
      if (needText && !t) throw new Error("Write the message to show.");
      const r = await W.post(oUrl("/command"), { pcs: orgRefs(list), kind, text: t || undefined });
      say("Sent to " + plural(r.sent, "device") + "." + (r.waiting ? " " + r.waiting : ""), r.waiting ? "err" : undefined);
    } });
}
async function orgPcDetail(p) {
  const body = h("div", null, skel(5));
  const dlg = openDialog({ title: p.pc, noCancel: true, okText: "Close", wide: true, body });
  let d;
  try { d = await W.get(oUrl("/pc/" + encodeURIComponent(p.sub) + "/" + p.id)); }
  catch (e) { mount(body, errCard(e)); return; }
  if (!dlg.isOpen()) return;
  const i = d.inventory || {}, x = d.pc;
  const disks = Array.isArray(i.disks) ? i.disks : [], progs = Array.isArray(i.programs) ? i.programs : [];
  const r = d.rules || {};
  const meNow = oMe();
  mount(body,
    meNow.super || (meNow.perms || []).includes("assist") || (meNow.perms || []).includes("shots") ? h("div", { class: "oacts", style: { marginBottom: "10px" } },
      h("button", { type: "button", class: "wbtn pri", "data-fk": "opc-assist", disabled: x.status === "blocked", onclick: () => { dlg.close(true); assistStart({ sub: p.sub, pc: p.id, name: x.alias || x.pc || p.pc }); } }, "Remote help…"),
      h("span", { class: "muted" }, "The person at the PC is asked first.")) : null,
    h("div", { class: "kvgrid" },
      kvr("Tag", x.tag || "None (new)"), kvr("Person", x.assigned || shortName(x.user) || "—"), kvr("Windows user", shortName(i.lastUser || x.user) || "—"),
      kvr("Server", x.server), kvr("Remote desktop", x.rdp ? "Yes" : "Managed only"), kvr("USB drives", { allow: "Allow", ro: "Read only", block: "Block" }[x.usb] || "Allow"),
      kvr("Model", x.model || "—"), kvr("Serial", x.serial || "—"), kvr("Windows", x.os || "—"), kvr("Processor", x.cpu || "—"), kvr("Memory", x.ramGb ? x.ramGb + " GB" : "—"),
      kvr("Disks", disks.length ? disks.map((k) => k.drive + " " + k.freeGb + " of " + k.totalGb + " GB free").join(", ") : "—"),
      kvr("Addresses", Array.isArray(i.ips) && i.ips.length ? i.ips.join(", ") : "—"), kvr("Antivirus", i.av || "—"), kvr("BitLocker", i.bitlocker || "—"),
      kvr("Last seen", pcOnline(x) ? "Now" : fmtWhen(x.lastSeen)), kvr("SI Remote", x.clientVer || "—"), kvr("Inventory from", x.invAt ? fmtWhen(x.invAt) : "Not yet"),
      kvr("Screenshots", r.screenshots && r.screenshots.on ? "Every " + r.screenshots.everyMin + " min" : "Off"),
      x.lock && x.lock.at ? kvr("Theft lock", "Locked " + fmtWhen(x.lock.at) + (x.lock.wifi ? " · Wi-Fi " + x.lock.wifi : "") + (x.lock.addr ? " · " + x.lock.addr : "")) : null,
      x.diag && Array.isArray(x.diag.reasons) && x.diag.reasons.length ? kvr("Last connection problem", x.diag.reasons[0] + " (" + (x.diag.atYourEnd ? "at the PC" : "at the server") + ", " + fmtWhen(x.diag.at) + ")") : null),
    !x.localControl ? h("p", { class: "hint2 warn", style: { margin: "12px 0 0" } }, "Device control is off on " + x.server + ": this PC ignores rules and commands until Solution Infotech turns it on.") : null,
    d.commands && d.commands.length ? h("p", { class: "note" }, "Waiting for the PC: " + d.commands.map((c) => c.kind).join(", ")) : null,
    (() => {   // 2.9: the PC's browser history, loaded when opened
      const holder = h("div");
      return h("details", { class: "progs", id: "opc-history", ontoggle: (e) => { if (e.target.open && !holder.firstChild) mount(holder, historyBox((q) => W.get(oUrl("/pc/" + encodeURIComponent(p.sub) + "/" + p.id + "/browser") + qs(q)),
        { note: "Sent by the PC every 15 minutes while device control is on." })); } }, h("summary", null, "Browser history"), holder);
    })(),
    progs.length ? h("details", { class: "progs" }, h("summary", null, plural(progs.length, "program") + " installed"),
      h("div", { class: "plist" }, progs.slice(0, 400).map((g) => h("div", null, h("span", null, g.name), h("span", { class: "muted" }, [g.version, g.publisher].filter(Boolean).join(" · ")))))) : null);
}
function orgPcsCsv(rows) {
  const esc = (v) => { const s = String(v === null || v === undefined ? "" : v); return /[",\n]/.test(s) ? '"' + s.replace(/"/g, '""') + '"' : s; };
  const head = ["Device", "Kind", "Tag", "Person", "Windows user", "Windows", "Model", "Serial", "Processor", "Memory GB", "Disk GB", "Remote desktop", "Server", "Last seen", "Status"];
  const lines = rows.map((p) => [p.pc, p.kind || "", p.tag || "", p.assigned || "", shortName(p.user), p.os, p.model, p.serial, p.cpu, p.ramGb || "", p.diskGb ? Math.round(p.diskGb) : "",
    p.rdp ? "Yes" : "Managed only", p.server, p.lastSeen ? new Date(p.lastSeen).toISOString() : "", p.status].map(esc).join(","));
  saveFile((O.d.org.name || "pcs").replace(/[^A-Za-z0-9 _-]+/g, "") + " PCs.csv", [head.join(",")].concat(lines).join("\r\n"));
}

/* ───────── device rules ───────── */
function orgRulesPage() {
  const me = oMe(), tags = (O.d.org.tags || []).filter((t) => me.super || me.allTags || me.tags.includes(t));
  const scopes = (me.super || me.allTags ? [["*", "Every PC"]] : []).concat(tags.map((t) => ["tag:" + t, "Tag " + t]));
  if (!O.rules || !scopes.some((s) => s[0] === O.rules.scope)) O.rules = { scope: scopes.length ? scopes[0][0] : "", shotsOn: false, every: 30, invHours: 24, webOn: false, webAdult: true, webBlocked: "", webAllowed: "" };
  const R = O.rules, redraw = () => orgDraw();
  const lockedShots = oLocked("screenshots") && !me.super, lockedInv = oLocked("inventory") && !me.super, lockedWeb = oLocked("web") && !me.super;
  const targets = () => {
    if (R.scope === "*") return "*";
    const t = R.scope.slice(4), list = (O.pcs || []).filter((p) => p.tag === t);
    if (!list.length) throw new Error("No PC has the tag " + t + " yet.");
    return orgRefs(list);
  };
  const apply = (rules, okText) => orgDo(() => W.post(oUrl("/rules"), { pcs: targets(), rules }), "pcs", okText);
  const offServers = (O.d.servers || []).filter((s) => !s.localControl);
  return h("div", null,
    h("div", { class: "pgh" }, h("div", null, h("h1", { class: "h1" }, "Device rules"), h("p", { class: "sub" }, "Set a rule for every PC or for the PCs of one tag. A PC's own setting is replaced.")),
      h("div", { class: "acts" }, h("span", { class: "lbl", style: { margin: 0, alignSelf: "center" } }, "Apply to"), selectEl(scopes, R.scope, (v) => { R.scope = v; redraw(); }, { "aria-label": "Apply to" }))),
    offServers.length ? h("div", { class: "hint2 warn", style: { margin: "0 0 12px" } }, "Device control is off on " + offServers.map((s) => s.label).join(", ") + ". Their PCs ignore these rules until ",
      me.super ? "you turn it on in the server's PCs page." : "Solution Infotech turns it on.") : null,
    h("div", { class: "ogrid2" },
      h("div", { class: "card opad" },
        h("div", { class: "orow" }, h("b", null, "Screenshots"), h("div", { class: "grow" }), lockedShots ? lockChip("Screenshots") : null),
        h("p", { class: "note" }, "The PC shows “This PC is monitored by " + O.d.org.name + "” while screenshots are on. They are kept on the server."),
        h("div", { class: "orow" }, chkRow(R.shotsOn, "Take screenshots", (v) => { R.shotsOn = v; redraw(); }, { disabled: lockedShots || !oMay("shots") }),
          h("span", { class: "muted" }, "every"), h("input", { class: "in", type: "number", min: 1, max: 240, value: R.every, style: { width: "80px" }, disabled: !R.shotsOn || lockedShots || !oMay("shots"), "aria-label": "Minutes between screenshots",
            oninput: (e) => { R.every = Number(e.target.value) || 30; } }), h("span", { class: "muted" }, "minutes")),
        h("div", { class: "oacts" }, h("div", { class: "grow" }), h("button", { type: "button", class: "wbtn pri", disabled: O.busy || lockedShots || !oMay("shots") || !R.scope,
          onclick: () => apply({ screenshots: { on: R.shotsOn, everyMin: R.every } }, "Screenshot rule saved.") }, "Save")),
        !oMay("shots") ? h("p", { class: "note" }, "Ask Solution Infotech for the Screenshots tick to change this.") : null),
      h("div", { class: "card opad" },
        h("div", { class: "orow" }, h("b", null, "Inventory"), h("div", { class: "grow" }), lockedInv ? lockChip("Inventory") : null),
        h("p", { class: "note" }, "How often each PC reports its hardware and installed programs (0 = only when asked)."),
        h("div", { class: "orow" }, h("span", { class: "muted" }, "Every"), h("input", { class: "in", type: "number", min: 0, max: 168, value: R.invHours, style: { width: "80px" }, disabled: lockedInv, "aria-label": "Hours between inventories",
          oninput: (e) => { R.invHours = Math.max(0, Number(e.target.value) || 0); } }), h("span", { class: "muted" }, "hours")),
        h("div", { class: "oacts" }, h("div", { class: "grow" }), h("button", { type: "button", class: "wbtn pri", disabled: O.busy || lockedInv || !R.scope,
          onclick: () => apply({ inventory: { everyHours: R.invHours } }, "Inventory rule saved.") }, "Save"))),
      h("div", { class: "card opad" },
        h("div", { class: "orow" }, h("b", null, "Websites"), h("div", { class: "grow" }), lockedWeb ? lockChip("Website filter") : null),
        h("p", { class: "note" }, "Block websites on the PCs, in every browser. Uses the Windows hosts file; nothing is installed."),
        h("div", { class: "orow" }, chkRow(R.webOn, "Filter websites", (v) => { R.webOn = v; redraw(); }, { disabled: lockedWeb || !oMay("websites") })),
        R.webOn ? h("div", null,
          h("div", { class: "orow" }, chkRow(R.webAdult, "Block adult sites (built-in list)", (v) => { R.webAdult = v; }, { disabled: lockedWeb || !oMay("websites") })),
          h("div", { class: "lbl", style: { marginTop: "6px" } }, "Also block (one per line)"),
          h("textarea", { class: "ta mono", rows: 3, spellcheck: "false", "aria-label": "Sites to block", disabled: lockedWeb || !oMay("websites"), placeholder: "facebook.com", oninput: (e) => { R.webBlocked = e.target.value; }, value: R.webBlocked }),
          h("div", { class: "lbl", style: { marginTop: "6px" } }, "Never block (one per line)"),
          h("textarea", { class: "ta mono", rows: 2, spellcheck: "false", "aria-label": "Sites to allow", disabled: lockedWeb || !oMay("websites"), placeholder: "example.com", oninput: (e) => { R.webAllowed = e.target.value; }, value: R.webAllowed })) : null,
        h("div", { class: "oacts" }, h("div", { class: "grow" }), h("button", { type: "button", class: "wbtn pri", disabled: O.busy || lockedWeb || !oMay("websites") || !R.scope,
          onclick: () => { const lines = (t) => String(t || "").split(/\r?\n/).map((l) => l.trim()).filter(Boolean); apply({ web: { on: R.webOn, adult: R.webAdult, blocked: lines(R.webBlocked), allowed: lines(R.webAllowed) } }, "Website rule saved."); } }, "Save")),
        !oMay("websites") ? h("p", { class: "note" }, "Ask Solution Infotech for the Website rules tick to change this.") : null)));
}

/* ───────── tags ───────── */
function orgTagsPage() {
  const tags = O.d.org.tags || [], pcs = O.pcs || [];
  const add = h("input", { class: "in", maxlength: 24, placeholder: "New tag, e.g. Godown", style: { width: "220px" }, "aria-label": "New tag", "data-fk": "tag-add",
    onkeydown: (e) => { if (e.key === "Enter") doAdd(); } });
  const doAdd = () => { const t = add.value.trim(); if (!t) return; orgDo(() => W.post(oUrl("/tags"), { add: t }), "both", "Tag " + t + " added."); };
  return h("div", null,
    h("div", { class: "pgh" }, h("div", null, h("h1", { class: "h1" }, "Tags"), h("p", { class: "sub" }, "Tags group PCs by site or department. A local admin of a tag sees only its PCs.")),
      h("div", { class: "acts" }, add, h("button", { type: "button", class: "wbtn pri", disabled: O.busy, onclick: doAdd }, "Add tag"))),
    h("div", { class: "card otw" }, h("table", { class: "otable" },
      h("thead", null, h("tr", null, h("th", null, "Tag"), h("th", null, "PCs & laptops"), h("th", { "aria-label": "Actions" }))),
      h("tbody", null, tags.map((t) => h("tr", null, h("td", null, h("span", { class: "chip" }, t)), h("td", { class: "num" }, O.pcs ? String(pcs.filter((p) => p.tag === t).length) : "…"),
        h("td", { class: "right" },
          h("button", { type: "button", class: "wbtn sm", disabled: O.busy, onclick: async () => { const to = await askText({ title: "Rename tag " + t, label: "Name", value: t, okText: "Rename", max: 24 }); if (to && to !== t) orgDo(() => W.post(oUrl("/tags"), { rename: { from: t, to } }), "both", "Renamed to " + to + "."); } }, "Rename"),
          h("button", { type: "button", class: "wbtn sm line", style: { marginLeft: "6px" }, disabled: O.busy, onclick: async () => { if (await confirmBox({ title: "Remove tag " + t + "?", text: "Its PCs become new PCs without a tag. Admins of only this tag no longer see them.", okText: "Remove", danger: true })) orgDo(() => W.post(oUrl("/tags"), { remove: t }), "both", "Tag " + t + " removed."); } }, "Remove")))),
        tags.length ? null : h("tr", null, h("td", { colspan: "3", class: "muted", style: { padding: "16px" } }, "No tags yet."))))),
    O.pcs ? h("p", { class: "note", style: { marginTop: "10px" } }, plural(pcs.filter((p) => !p.tag).length, "PC has", "PCs have") + " no tag yet.") : null);
}

/* ───────── locks (Solution Infotech) ───────── */
function orgLocksPage() {
  const locks = O.d.locks || {};
  return h("div", null,
    h("div", { class: "pgh" }, h("div", null, h("h1", { class: "h1" }, "Policies & locks"), h("p", { class: "sub" }, "A locked rule is shown to local admins with a padlock. Only Solution Infotech can change it."))),
    h("div", { class: "card" }, (O.d.lockKeys || Object.keys(ORG_LOCK_TEXT)).map((k) => h("div", { class: "olock" },
      h("div", null, h("b", null, (ORG_LOCK_TEXT[k] || [k])[0]), h("div", { class: "muted" }, (ORG_LOCK_TEXT[k] || ["", ""])[1]),
        locks[k] ? h("div", { class: "muted" }, "Locked by " + locks[k].by + " " + ago(locks[k].at)) : null),
      h("div", { class: "grow" }),
      swb(!!locks[k], "Lock " + (ORG_LOCK_TEXT[k] || [k])[0], (v) => orgDo(() => W.post(oUrl("/locks"), { key: k, locked: v }), "org", v ? "Locked." : "Unlocked."), { disabled: O.busy })))));
}

/* ───────── account & billing (Solution Infotech) ───────── */
function orgBillingPage() {
  const rows = O.d.servers || [];
  return h("div", null,
    h("div", { class: "pgh" }, h("div", null, h("h1", { class: "h1" }, "Account & period"), h("p", { class: "sub" }, "Each server has its own start date and period; renewal e-mails go to Solution Infotech."))),
    h("div", { class: "card otw" }, h("table", { class: "otable" },
      h("thead", null, h("tr", null, h("th", null, "Server"), h("th", null, "Service started"), h("th", null, "Period"), h("th", null, "Renews"), h("th", null, "Users committed"), h("th", { "aria-label": "Actions" }))),
      h("tbody", null, rows.map((s) => h("tr", null, h("td", { class: "b" }, s.label), h("td", null, s.serviceStart ? fmtDay(s.serviceStart) : "—"),
        h("td", null, s.billingMonths ? cycleText(s.billingMonths) : "—"), h("td", null, s.renewsOn ? renewTag(s) : "—"),
        h("td", { class: cx(overCommitted(s.stats && s.stats.accounts ? s.stats.accounts.total : null, s.committed, false) && "overt") }, committedText(s.stats && s.stats.accounts ? s.stats.accounts.total : null, s.committed, false, "user") || "—"),
        h("td", { class: "right" }, h("button", { type: "button", class: "wbtn sm", onclick: () => orgAccountDialog(s) }, "Change"),
          h("button", { type: "button", class: "wbtn sm", style: { marginLeft: "6px" }, onclick: () => orgUsersCommittedDialog(s) }, "Users committed…")))),
        rows.length ? null : h("tr", null, h("td", { colspan: "5", class: "muted", style: { padding: "16px" } }, "No server in this organisation yet."))))));
}
function orgAccountDialog(s) {
  const f = accountFields(s);
  openDialog({ title: "Account of " + s.label, okText: "Save", enterOk: true,
    body: h("div", null, h("p", { class: "muted", style: { margin: "0 0 12px", lineHeight: "1.5" } }, "Changing the client name moves the server into the organisation of that name."), f.node),
    onOk: async () => {
      const v = f.read();
      if (!v.serviceStart) throw new Error("Choose the date the service started.");
      const body = {};
      if (v.client !== (s.client || "")) body.client = v.client;
      if (v.serviceStart !== s.serviceStart) body.serviceStart = v.serviceStart;
      if (v.billingMonths !== s.billingMonths) body.billingMonths = v.billingMonths;
      if (!Object.keys(body).length) return;
      await W.post("/server/" + encodeURIComponent(s.sub) + "/account", body);
      say("Saved.");
      await Promise.all([orgLoad(true), loadServers(true)]);
    } });
}

/* 2.9: Local → Care requests of this organisation */
function orgCarePage() {
  if (!O.careBox || O.careBoxOrg !== O.id || !document.contains(O.careBox)) { O.careBox = careBox({ org: O.id, id: "org-care" }); O.careBoxOrg = O.id; }
  return h("div", null, h("div", { class: "pgh" }, h("div", null, h("h1", { class: "h1" }, "Care requests"),
    h("p", { class: "sub" }, "What people on the PCs of " + O.d.org.name + " asked for."))), O.careBox);
}
