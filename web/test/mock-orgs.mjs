import { historyFixture } from "./mock-server.mjs";
// 2.8: organisations in the stand-in for the cloud service (follows worker/src/orgs.part.js). Test code only.
//   orgsOn(state, who)   switches organisations on: "super" (default) or "local" (it@office.in, a local admin of Office Traders)
//   orgsApi(...)         answers /orgs and /org/<id>/… ; null for any other path
const MIN = 60000, HOUR = 3600000, DAY = 86400000;
export const ORG1 = "o0ff1ce000001", ORG2 = "ob2a2c4000002";
export const LOCAL_ADMIN = "it@office.in";
const PERMS = ["approve", "users", "programs", "websites", "devices", "shots", "location", "power", "wipe", "assist"];

function pcRow(sub, server, n, name, extra) {
  return Object.assign({ sub, server, id: (String(n).padStart(2, "0") + "a1b2c3d4").repeat(3).slice(0, 24), pc: name, user: "OFFICE\\" + name.toLowerCase().split("-")[0], assigned: null, tag: "HO",
    rdp: true, status: "active", lastSeen: Date.now() - 2 * MIN, enrolledAt: Date.now() - 30 * DAY, clientVer: "2.8", usb: "allow", kind: "desktop", os: "Windows 11 Pro",
    model: "OptiPlex 7090", cpu: "Intel(R) Core(TM) i5-10500 CPU @ 3.10GHz", ramGb: 16, diskGb: 512, serial: "SN" + n + "XK", programs: 84, invAt: Date.now() - 3 * HOUR, lock: null, shots: 0, localControl: true }, extra || {});
}

export function orgsOn(st, who = "super") {
  st.me.features = Object.assign({}, st.me.features || {}, { orgs: true });
  st.subs.office.orgId = ORG1; st.subs.office.client = "Office Traders";
  st.subs.branch.orgId = ORG2; st.subs.branch.client = "Branch & Sons";
  if (st.subs.office.account) st.subs.office.account.client = "Office Traders";
  st.orgs = {
    list: [
      { id: ORG1, name: "Office Traders", tags: ["HO", "Branch", "Godown"], createdAt: Date.now() - 90 * DAY },
      { id: ORG2, name: "Branch & Sons", tags: ["HO", "Branch"], createdAt: Date.now() - 40 * DAY },
    ],
    admins: { [ORG1]: [{ email: LOCAL_ADMIN, name: "Sunil", b: true, tags: ["HO"], perms: ["approve", "users", "power"], servers: ["office"], lastSeen: Date.now() - HOUR }], [ORG2]: [] },
    locks: { [ORG1]: { usb: { by: "admin@solutioninfotech.in", at: Date.now() - DAY } }, [ORG2]: {} },
    pcs: {
      [ORG1]: [
        pcRow("office", "Office_Srever", 1, "ACCOUNTS-01", { assigned: "Ramesh" }),
        pcRow("office", "Office_Srever", 2, "ACCOUNTS-02"),
        pcRow("office", "Office_Srever", 3, "MD-LAPTOP", { kind: "laptop", cpu: "Intel(R) Core(TM) i7-1165G7 @ 2.80GHz", model: "Latitude 5420" }),
        pcRow("office", "Office_Srever", 4, "RECEPTION", { rdp: false, cpu: "Intel(R) Core(TM) i3-10100 CPU @ 3.60GHz", ramGb: 8 }),
        pcRow("office", "Office_Srever", 5, "STORE-PC", { tag: "Branch", lastSeen: Date.now() - 2 * DAY }),
        pcRow("office", "Office_Srever", 6, "SALES-LAPTOP3", { tag: "Branch", kind: "laptop", lock: { at: Date.now() - HOUR, wifi: "JioFiber-5G", addr: "" } }),
        pcRow("office", "Office_Srever", 7, "GODOWN-PC", { tag: "Godown", status: "blocked" }),
        pcRow("office", "Office_Srever", 8, "NEW-PC-7F3A", { tag: null, kind: null, os: "", cpu: "", ramGb: null, diskGb: null, invAt: null, programs: null }),
      ],
      [ORG2]: [pcRow("branch", "Old_Branch", 9, "BR-PC-1", { localControl: false })],
    },
  };
  if (who === "local") {
    st.me = Object.assign({}, st.me, { email: LOCAL_ADMIN, role: "admin", orgs: [{ id: ORG1, name: "Office Traders" }] });
    st.assigned = ["office"];
  } else st.me.orgs = st.orgs.list.map((o) => ({ id: o.id, name: o.name }));
  return st;
}

function access(st, org) {
  const sup = st.me.role === "super";
  const subs = Object.values(st.subs).filter((s) => s.orgId === org.id).map((s) => s.sub);
  if (sup) return { super: true, a: subs, b: true, allTags: true, tags: ["*"], perms: PERMS.slice() };
  const a = (st.orgs.admins[org.id] || []).find((x) => x.email === st.me.email);
  if (!a) return null;
  return { super: false, a: a.servers.slice(), b: a.b, allTags: a.tags.includes("*"), tags: a.tags.slice(), perms: a.b ? a.perms.slice() : [] };
}
const sees = (acc, p) => acc.super || (acc.b && (acc.allTags || (!!p.tag && acc.tags.includes(p.tag))));
const may = (acc, perm) => acc.super || (acc.b && acc.perms.includes(perm));
function summary(st, org, acc) {
  const servers = Object.values(st.subs).filter((s) => s.orgId === org.id);
  const pcs = (st.orgs.pcs[org.id] || []).filter((p) => sees(acc, p));
  return { id: org.id, name: org.name, createdAt: org.createdAt, tags: org.tags.slice(), servers: servers.length,
    online: servers.filter((s) => s.lastSeen && Date.now() - s.lastSeen < 15 * MIN).length, pcs: pcs.length,
    pcsOnline: pcs.filter((p) => Date.now() - p.lastSeen < 12 * MIN).length, pcsNew: pcs.filter((p) => !p.tag).length,
    localAdmins: (st.orgs.admins[org.id] || []).length, renewsOn: org.id === ORG1 ? "2027-01-12" : null, daysToRenewal: org.id === ORG1 ? 70 : null, billingMonths: org.id === ORG1 ? 12 : null,
    // 2.9: users committed / created per server, and local PCs (no server) against the committed number
    usersCommitted: servers.reduce((n, s) => n + (s.committed || 0), 0), usersUnlimited: servers.some((s) => !s.committed),
    usersCreated: servers.reduce((n, s) => n + ((s.stats && s.stats.accounts && s.stats.accounts.total) || 0), 0),
    localCommitted: org.localCommitted || 0, localPcs: pcs.filter((p) => p.local).length, hasLocalKey: !!org.localKey };
}

export function orgsApi(st, method, p, body, listRow) {
  if (p !== "/orgs" && !p.startsWith("/org/")) return null;
  const ok = (b) => ({ code: 200, body: b });
  const err = (code, error) => ({ code, body: { error } });
  if (!st.orgs) return err(404, "Not found");
  const sup = st.me.role === "super";
  let m;
  if (p === "/orgs" && method === "GET") {
    const out = st.orgs.list.map((o) => { const acc = access(st, o); return acc ? Object.assign(summary(st, o, acc), { me: acc }) : null; }).filter(Boolean);
    if (sup) { const loose = Object.values(st.subs).filter((s) => !s.orgId); if (loose.length) out.push({ id: null, name: null, servers: loose.length, subs: loose.map((s) => s.sub) }); }
    return ok(out);
  }
  if (p === "/orgs" && method === "POST") {
    if (!sup) return err(403, "Only Solution Infotech can add organisations.");
    if (st.orgs.list.some((o) => o.name.toLowerCase() === String(body.name || "").toLowerCase())) return err(409, "There is already an organisation with that name.");
    const o = { id: "o" + String(st.orgs.list.length + 1).padStart(12, "0"), name: String(body.name), tags: ["HO", "Branch"], createdAt: Date.now(), localCommitted: Number(body.localCommitted) || 0 };
    st.orgs.list.push(o); st.orgs.admins[o.id] = []; st.orgs.locks[o.id] = {}; st.orgs.pcs[o.id] = [];
    return ok({ ok: true, org: summary(st, o, access(st, o)) });
  }
  if (!(m = p.match(/^\/org\/([^/]+)(\/.*)?$/))) return err(404, "Not found");
  const org = st.orgs.list.find((o) => o.id === m[1]), rest = m[2] || "";
  const acc = org && access(st, org);
  if (!org || !acc) return err(404, "Organisation not found.");
  const pcs = st.orgs.pcs[org.id] || [];
  const pick = (list) => pcs.filter((x) => (list || []).some((r) => r.sub === x.sub && r.id === x.id) && sees(acc, x));
  if (rest === "" && method === "GET") {
    const servers = Object.values(st.subs).filter((s) => s.orgId === org.id && (acc.super || acc.a.includes(s.sub))).map((s) => Object.assign(listRow(st, s, sup), { localControl: s.sub !== "branch" }));
    return ok({ org: summary(st, org, acc), me: acc, locks: st.orgs.locks[org.id] || {}, servers, admins: sup ? st.orgs.admins[org.id] : null, perms: PERMS, lockKeys: ["usb", "screenshots", "inventory", "hours", "rdp", "web"] });
  }
  if (rest === "" && method === "POST") { if (!sup) return err(403, "Only Solution Infotech can do this.");
    if (body.localCommitted !== undefined) { const n = Number(body.localCommitted); if (!Number.isInteger(n) || n < 0) return err(400, "Type a whole number (0 = unlimited)."); org.localCommitted = n; return ok({ ok: true, localCommitted: n }); }
    org.name = String(body.name); return ok({ ok: true }); }
  if (rest === "/localkey") {   // 2.9: the organisation key (PCs with no server)
    if (!acc.super && !may(acc, "approve")) return err(403, "You may not add PCs to this organisation.");
    if (!org.localKey || (method === "POST" && body.rotate)) org.localKey = "SIRK2." + "Q".repeat(20) + (st.orgs.keyN = (st.orgs.keyN || 0) + 1);
    return ok({ key: org.localKey, pcs: pcs.filter((p) => p.local).length, localCommitted: org.localCommitted || 0 });
  }
  if (rest === "/pcs" && method === "GET") { if (!acc.b) return err(403, "You do not look after the PCs of this organisation."); return ok({ pcs: pcs.filter((x) => sees(acc, x)), tags: org.tags, locks: st.orgs.locks[org.id], me: acc }); }
  if ((m = rest.match(/^\/pc\/([^/]+)\/([0-9a-f]{24})\/browser$/)) && method === "GET") { const x = pcs.find((y) => y.sub === m[1] && y.id === m[2]); if (!x || !sees(acc, x)) return err(404, "PC not found."); return ok(historyFixture(new URLSearchParams(), 60)); }   // 2.9
  if ((m = rest.match(/^\/pc\/([^/]+)\/([0-9a-f]{24})$/)) && method === "GET") {
    const x = pcs.find((y) => y.sub === m[1] && y.id === m[2]);
    if (!x || !sees(acc, x)) return err(404, "PC not found.");
    return ok({ pc: Object.assign({ diag: { at: Date.now() - 300000, reasons: ["The server is not reporting in."], atYourEnd: false } }, x), inventory: { lastUser: x.user, disks: [{ drive: "C:", freeGb: 210.5, totalGb: 476.3 }], ips: ["192.168.1.21"], av: "Windows Defender", bitlocker: "On",
      programs: [{ name: "Tally Prime", version: "4.1", publisher: "Tally Solutions" }, { name: "Google Chrome", version: "120.0", publisher: "Google" }] },
      rules: { v: 1, rev: 1, screenshots: { on: false, everyMin: 15, banner: true }, lock: null, hours: null, inventory: { everyHours: 24 } }, commands: [] });
  }
  if (rest === "/pcs" && method === "POST") {
    const list = pick(body.pcs);
    if (!list.length) return err(404, "Those PCs were not found.");
    if (body.alias !== undefined) { if (list.length !== 1) return err(400, "Give an alias to one PC at a time."); list[0].alias = String(body.alias || "").trim() || null; return ok({ ok: true, alias: list[0].alias }); }   // 2.9
    if (body.tag !== undefined) { if (!acc.super && !acc.allTags && !acc.tags.includes(body.tag)) return err(403, "You can only use the tags you look after."); list.forEach((x) => { x.tag = body.tag; }); }
    if (body.assigned !== undefined) { if (!may(acc, "users")) return err(403, "You may not assign people to PCs."); list.forEach((x) => { x.assigned = body.assigned; }); }
    if (body.rdp !== undefined) { if (!may(acc, "users")) return err(403, "You may not change remote desktop access."); if (!acc.super && st.orgs.locks[org.id].rdp) return err(403, "Remote desktop access is set by Solution Infotech and cannot be changed here."); list.forEach((x) => { x.rdp = body.rdp; }); }
    if (body.usb !== undefined) { if (!may(acc, "devices")) return err(403, "You may not change USB drives."); if (!acc.super && st.orgs.locks[org.id].usb) return err(403, "USB drives is set by Solution Infotech and cannot be changed here."); list.forEach((x) => { x.usb = body.usb; }); }
    if (body.status !== undefined) { if (!may(acc, "approve")) return err(403, "You may not block or unblock PCs."); list.forEach((x) => { x.status = body.status; }); }
    return ok({ ok: true, changed: list.length });
  }
  if (rest === "/command" && method === "POST") { const list = pick(body.pcs); if (!list.length) return err(404, "Those PCs were not found."); return ok({ ok: true, sent: list.length, waiting: null }); }
  if (rest === "/rules" && method === "POST") { if (body.pcs === "*" && !acc.super && !acc.allTags) return err(403, "Only an admin of every tag can set the rules of every PC."); return ok({ ok: true, changed: body.pcs === "*" ? 1 : pick(body.pcs).length }); }
  if (rest === "/tags" && method === "POST") {
    if (!acc.super && !acc.allTags) return err(403, "Only an admin of every tag can change the tags.");
    if (body.add) { if (org.tags.some((t) => t.toLowerCase() === String(body.add).toLowerCase())) return err(409, "That tag is already there."); org.tags.push(String(body.add)); }
    if (body.rename) { org.tags = org.tags.map((t) => (t === body.rename.from ? body.rename.to : t)); pcs.forEach((x) => { if (x.tag === body.rename.from) x.tag = body.rename.to; }); }
    if (body.remove) { org.tags = org.tags.filter((t) => t !== body.remove); pcs.forEach((x) => { if (x.tag === body.remove) x.tag = null; }); }
    return ok({ ok: true, tags: org.tags });
  }
  if (rest === "/locks" && method === "POST") { if (!sup) return err(403, "Only Solution Infotech can do this."); if (body.locked) st.orgs.locks[org.id][body.key] = { by: st.me.email, at: Date.now() }; else delete st.orgs.locks[org.id][body.key]; return ok({ ok: true, locks: st.orgs.locks[org.id] }); }
  if (rest === "/admins" && method === "POST") {
    if (!sup) return err(403, "Only Solution Infotech can do this.");
    const list = st.orgs.admins[org.id], email = String(body.email || "").toLowerCase();
    if (!/@/.test(email)) return err(400, "Enter a valid email address.");
    if (body.b && !(body.tags || []).length) return err(400, "Choose the tags this admin looks after.");
    const row = { email, name: body.name || "", b: !!body.b, tags: body.b ? body.tags : [], perms: body.b ? body.perms : [], servers: body.servers || [], lastSeen: null };
    const i = list.findIndex((x) => x.email === email); if (i >= 0) list[i] = Object.assign(list[i], row); else list.push(row);
    return ok({ ok: true, admins: list });
  }
  if ((m = rest.match(/^\/admins\/([^/]+)\/code$/)) && method === "POST") return ok({ code: "K7QM-2XPA", expiresIn: 900, email: decodeURIComponent(m[1]), mailed: true });
  if ((m = rest.match(/^\/admins\/([^/]+)$/)) && method === "DELETE") { st.orgs.admins[org.id] = st.orgs.admins[org.id].filter((x) => x.email !== decodeURIComponent(m[1])); return ok({ ok: true, admins: st.orgs.admins[org.id] }); }
  if (rest === "/servers" && method === "POST") { const s = st.subs[body.sub]; if (!s) return err(404, "That server is not on the list."); if (body.add === false) { s.orgId = null; s.client = null; } else { s.orgId = org.id; s.client = org.name; } return ok({ ok: true }); }
  if (rest === "/delete" && method === "POST") { st.orgs.list = st.orgs.list.filter((o) => o.id !== org.id); return ok({ ok: true }); }
  return err(404, "Not found");
}
