// A stand-in for the cloud service and for the usage monitor of a few servers, so the admin page can be driven in a real browser.
// It follows docs/CONTRACT-1.6-api.md. It is test code and is not shipped.
//
//   /console           the page as the browser console serves it (mode "console", API /console/api)
//   /a/                the page as the apps get it            (mode "portal",  API /a/api)
//   /local/            the page as one server's own window    (mode "local",   API relative: /local/api/…)
//
// Every state change is kept in `mock.state`, and every POST the page made is in `mock.state.calls`.
import http from "node:http";
import crypto from "node:crypto";
import fs from "node:fs";
import path from "node:path";
import url from "node:url";
import { orgsApi } from "./mock-orgs.mjs";

const here = path.dirname(url.fileURLToPath(import.meta.url));
const PORTAL = path.join(here, "..", "portal.html");
export const SUPER = "karan@solutioninfotech.in";
/** 2.5: who the monitor says is looking in the server's own window (mode "local"): the Windows administrator who opened it, as an admin of that server. */
export const LOCAL_ME = { email: "OFFICE-SRV\\Administrator", role: "admin" };
const MIN = 60000, HOUR = 3600000, DAY = 86400000;
const hex = (n, seed) => (String(seed) + "0".repeat(n)).slice(0, n).replace(/[^0-9a-f]/g, "a");

const iso = (ago) => new Date(Date.now() - ago).toISOString();

/* ─────────────────────────────── fixtures ─────────────────────────────── */
function monitorFor(sub, label, computer, version) {
  const users = [
    { user: "accounts1", domain: "SOLUTIONINFO", sessionId: 2, state: "Active", client: "ACCOUNTS-01", logonTime: iso(3 * HOUR), idleMinutes: 0, cpu: 2.1, memMb: 812, processes: 34,
      top: [{ name: "tally.exe", cpu: 1.2, memMb: 300 }, { name: "chrome.exe", cpu: 0.6, memMb: 420 }], browserMemMb: 420, via: "link", address: "", workspace: true, pc: { id: "9f3a1c7e00112233", name: "ACCOUNTS-01" } },
    { user: "reception", domain: "SOLUTIONINFO", sessionId: 4, state: "Active", client: "RECEPTION-02", logonTime: iso(5 * HOUR), idleMinutes: 9, cpu: 0.4, memMb: 310, processes: 21,
      top: [{ name: "excel.exe", cpu: 0.2, memMb: 190 }], browserMemMb: 0, via: "link", address: "", workspace: true },
    { user: "temp_user", domain: "SOLUTIONINFO", sessionId: 3, state: "Active", client: "DESKTOP-8KQ2L1M", logonTime: iso(2 * HOUR), idleMinutes: 1, cpu: 1.1, memMb: 540, processes: 30,
      top: [], browserMemMb: 0, via: "direct", address: "203.0.113.58", workspace: false },
    { user: "priya", domain: "SOLUTIONINFO", sessionId: 7, state: "Disconnected", client: "PRIYA-LAP", logonTime: iso(26 * HOUR), idleMinutes: 800, cpu: 0, memMb: 120, processes: 9,
      top: [], browserMemMb: 0, via: "link", address: "", workspace: false },
  ];
  const old = version && version.startsWith("1.5");
  if (old) for (const u of users) { delete u.via; delete u.address; delete u.workspace; delete u.pc; }
  if (version && version < "2.1") for (const u of users) delete u.pc;
  const live = {
    me: SUPER, role: "super", label, version: version || "1.6", sampleSeconds: 30,
    snapshot: {
      time: iso(20000),
      server: { computer, label, os: "Windows Server 2022 Standard", cores: 8, cpu: 12.4, cpuUsers: 9.1, memTotalGb: 32, memUsedGb: 13.1, memPct: 41, uptimeSeconds: 123 * 3600, bootTime: iso(123 * HOUR),
        disks: [{ drive: "C:", label: "Windows", totalGb: 250, freeGb: 92.5, usedPct: 63 }, { drive: "D:", label: "Data", totalGb: 1000, freeGb: 150, usedPct: 85 }], ips: ["192.168.1.10"] },
      users,
    },
    today: { Logon: 6, Reconnect: 1, Logoff: 3, Disconnect: 2, Failed: 14 },
  };
  if (!old && !(version && version < "1.9")) Object.assign(live, { network: true, seats: { max: 0, used: 0, full: false }, features: { winusers: true, backup: true } });
  if (!old) Object.assign(live, {
    peakCpuToday: 27.3,
    own: { monitor: { cpu: 0.6, memMb: 74 }, link: { cpu: 0.1, memMb: 18 }, tunnel: { cpu: 0.3, memMb: 46 }, totalCpu: 1.0, totalMemMb: 138, memPct: 0.4 },
    domain: { joined: true, name: "SOLUTIONINFO", controller: false },
  });
  const series = Array.from({ length: 96 }, (_, i) => ({ t: iso((96 - i) * 15 * MIN), cpu: 8 + 10 * Math.abs(Math.sin(i / 7)), mem: 38 + 6 * Math.abs(Math.cos(i / 11)), cpuMax: 30, users: 3 + (i % 4), active: 2 + (i % 3) }));
  const people = [
    { user: "accounts1", connectedHours: 7.5, activeHours: 6.9, avgCpu: 2.4, peakCpu: 11, avgMemMb: 800, peakMemMb: 1100, lastSeen: iso(2 * MIN), clients: ["ACCOUNTS-01"] },
    { user: "reception", connectedHours: 5.2, activeHours: 3.1, avgCpu: 0.5, peakCpu: 3, avgMemMb: 300, peakMemMb: 400, lastSeen: iso(10 * MIN), clients: ["RECEPTION-02"] },
  ];
  const kinds = ["Logon", "Logoff", "Disconnect", "Reconnect", "Failed", "Logon"];
  const logins = Array.from({ length: 140 }, (_, i) => ({ time: iso(i * 17 * MIN), kind: kinds[i % kinds.length], user: ["accounts1", "reception", "priya", "Administrator"][i % 4],
    client: ["ACCOUNTS-01", "RECEPTION-02", "PRIYA-LAP", "UNKNOWN"][i % 4], address: i % 5 === 0 ? "88.214.25.124" : i % 7 === 0 ? "203.0.113.58" : "", detail: i % 6 === 4 ? "Wrong password" : "" }));
  const net = [
    ["b07b25904ce1", computer, "This server", "192.168.1.10", "B0:7B:25:90:4C:E1", "server", "Dell", true, "server", false, true],
    ["a0b1c2d3e4f1", "Router", "", "192.168.1.1", "A0:B1:C2:D3:E4:F1", "router", "TP-Link", true, "", false, true],
    ["b07b25904c01", "ACCOUNTS-01", "", "192.168.1.21", "B0:7B:25:90:4C:01", "pc", "Dell", true, "", false, true],
    ["b07b25904c02", "RECEPTION-02", "", "192.168.1.22", "B0:7B:25:90:4C:02", "pc", "HP", true, "", false, true],
    ["b07b25904c03", "TALLY-PC", "", "192.168.1.23", "B0:7B:25:90:4C:03", "pc", "Lenovo", true, "", false, true],
    ["b07b25904c04", "OWNER-LAPTOP", "", "192.168.1.30", "B0:7B:25:90:4C:04", "pc", "Dell", false, "", false, true],
    ["c0ffee000001", "Unknown device", "No name", "192.168.1.55", "C0:FF:EE:00:00:01", "unknown", "Not listed", true, "", true, false],
    ["c0ffee000002", "HP LaserJet", "", "192.168.1.60", "C0:FF:EE:00:00:02", "printer", "HP", true, "", false, true],
    ["c0ffee000003", "Front camera", "", "192.168.1.70", "C0:FF:EE:00:00:03", "camera", "Hikvision", true, "", false, true],
    ["c0ffee000004", "Unknown device", "No name", "192.168.1.88", "C0:FF:EE:00:00:04", "phone", "Private address", true, "", true, false],
  ].map(([id, name, sub2, ip, mac, type, maker, online, si, isNew, known]) => ({ id, name, sub: sub2, ip, mac, type, maker, first: iso(30 * DAY), last: iso(online ? MIN : 3 * DAY), online, si, isNew, known }));
  return {
    sub, label, computer, version: version || "1.6", old,
    wu: winusersFixture(), pol: policyFixture(), bk: { jobs: [], runs: [], running: null, secrets: {}, sqlcmd: true, n: 0 },
    live, series, people, logins, net: { subnet: "192.168.1.0/24", scannedAt: iso(4 * MIN), scanning: false, devices: net },
    rules: {
      port: { mode: "open", allowFrom: [] },
      users: [], redirection: { copyOut: 5, pasteIn: 5, drives: true, printers: true },
      apps: [{ enabled: true, exe: "tally.exe", label: "Tally", perUser: 1, perServer: 0, action: "close" }],
      browsers: { chromeMemorySaver: true, chromeSavings: 1, edgeSleepingTabs: true, edgeTimeoutSeconds: 300, noBackgroundApps: true },
      workspace: { company: "Solution Infotech", showNotice: true, catalog: [
        { id: "tally", name: "Tally Prime", path: "C:\\Program Files\\TallyPrime\\tally.exe", args: "", ini: "TP" },
        { id: "excel", name: "Microsoft Excel", path: "C:\\Program Files\\Microsoft Office\\root\\Office16\\EXCEL.EXE", args: "", ini: "Ex" },
        { id: "notepad", name: "Notepad", path: "C:\\Windows\\System32\\notepad.exe", args: "", ini: "No" }] },
      seats: { max: 0, exemptAdmins: true },
      updatedBy: SUPER, updatedAt: iso(DAY),
    },
    accounts: [
      { id: "accounts1", account: "SOLUTIONINFO\\accounts1", user: "accounts1", isAdmin: false, now: true, pc: "ACCOUNTS-01", sessionId: 2, lastSeen: iso(2 * MIN), source: "policy",
        rule: { user: "accounts1", account: "SOLUTIONINFO\\accounts1", blocked: false, copyOut: null, pasteIn: null, apps: { "tally.exe": 2 }, mode: "workspace", style: "centre", tiles: ["tally", "excel"], openAtSignIn: "tally",
          folders: [{ name: "Accounts", path: "D:\\Tally\\Data\\Accounts", letter: "Z", access: "rw" }], hours: { on: true, days: [true, true, true, true, true, true, false], from: "09:00", to: "19:00", warnMinutes: 10 },
          pcs: { mode: "only", list: ["ACCOUNTS-01"] }, revision: 3 } },
      { id: "reception", account: "SOLUTIONINFO\\reception", user: "reception", isAdmin: false, now: true, pc: "RECEPTION-02", sessionId: 4, lastSeen: iso(10 * MIN), source: "signed-in", rule: null },
      { id: "priya", account: "SOLUTIONINFO\\priya", user: "priya", isAdmin: false, now: false, pc: "", sessionId: 0, lastSeen: iso(26 * HOUR), source: "group", rule: null },
      { id: "administrator", account: "SOLUTIONINFO\\Administrator", user: "Administrator", isAdmin: true, now: false, pc: "", sessionId: 0, lastSeen: iso(DAY), source: "signed-in", rule: null },
    ],
    suggestions: [{ account: "SOLUTIONINFO\\meena", why: "Signed in on 12 Oct", tag: "Has signed in" }, { account: "OFFICE-SRV\\backup1", why: "A local account on this server", tag: "This server" }],
    ransom: { on: false, mode: "stop", folders: [], canaries: true, sensitivity: 2, state: "off", since: null, watched: 0, canaryCount: 0, last: null, events: [
      { at: iso(2 * DAY), kind: "test", text: "A test alarm was sent by the main administrator." }], lastTest: 0 },
    harden: { exeBlock: { on: false, applied: false, patterns: ["%USERPROFILE%\\Downloads\\*", "%USERPROFILE%\\Desktop\\*", "%TEMP%\\*", "%LOCALAPPDATA%\\Temp\\*", "%USERPROFILE%\\AppData\\Roaming\\*"], exceptions: [], alwaysAllowed: ["%ProgramFiles%\\SIRemote*", "%ProgramFiles%\\SI Remote*", "%ProgramData%\\SIRemote\\*"], scripts: false, note: "Takes effect at each person's next sign-in." },
      webBlock: { on: false, adult: true, adultCount: 114, blocked: [], allowed: [], appliedCount: 0, at: "", note: "Blocks the sites for everyone who uses this server, in every browser." },
      country: { on: false, mode: "allow", countries: [], listReady: false, updatedAt: "", ranges: 0, directOnly: true, missing: [], refreshing: false, note: "" },
      badIps: [{ addr: "88.214.25.124", reason: "30 failed sign-ins", since: iso(3 * HOUR), until: iso(-21 * HOUR), auto: true }, { addr: "185.220.101.7", reason: "Added by hand", since: iso(DAY), until: null, auto: false }] },
    tuning: { on: false, applied: false, items: [{ name: "SelectTransport", value: 1, was: null, text: "Uses the fastest steady connection type" }] },
    // 2.6 RAPP: the published apps as /api/remoteapps answers them (apps, rev, allowList); the page adds and removes through POST
    rapp: { rev: 2, allowList: "enforced", apps: [
      { id: "a1b2c3d4", name: "Tally Prime", exe: "C:\\Program Files\\TallyPrime\\tally.exe", args: "", icon: RAPP_ICON, rev: 1, added: iso(3 * DAY), by: SUPER, listed: true },
      { id: "e5f6a7b8", name: "Microsoft Excel", exe: "C:\\Program Files\\Microsoft Office\\root\\Office16\\EXCEL.EXE", args: "/safe", icon: null, rev: 2, added: iso(DAY), by: SUPER, listed: true }] },
    // 2.3: wrong-password protection (BruteGuard) as /api/security carries it
    // 2.4 adds permAfter, permWindowMin, unknownOn, unknownNames, unknownTries (the permanent block of internet addresses) and per row permanent + names;
    // 2.4 (known-good) adds per row known (an address that signed in lately or is allowed: never blocked) and adminBlocked (a PC is blocked only by hand: bruteBlock)
    brute: { on: true, pauseAfter: 5, pauseWindowMin: 10, pauseMin: 15, blockAfter: 20, blockWindowMin: 1440, lockAccount: true, permAfter: 10, permWindowMin: 1440, unknownOn: true, unknownNames: 2, unknownTries: 3 },
    // 2.4.2: one session per person as /api/security carries it (a server before 2.4.2 sends no `single`)
    single: { on: true, takeover: true, applied: true },
    brutePcs: [
      { id: "9f3a1c7e00112233", name: "ACCOUNTS-01", certFp8: "9f3a1c7e", user: "accounts1", failures: 2, state: "ok", until: null, permanent: false, names: [], known: false, adminBlocked: false },
      { id: "0b22d4e855667788", name: "RECEPTION-02", certFp8: "0b22d4e8", user: "reception", failures: 6, state: "paused", until: iso(-12 * MIN), permanent: false, names: [], known: false, adminBlocked: false },
      { id: "c0ffee0011223344", name: "LAB-7", certFp8: "c0ffee00", user: "guest", failures: 23, state: "blocked", until: null, permanent: false, names: [], known: false, adminBlocked: true },
      { id: "addr:198.51.100.23", name: "198.51.100.23", certFp8: "", user: "test", failures: 3, state: "blocked", until: null, permanent: true, names: ["test", "admin"], known: false, adminBlocked: false },
      { id: "addr:203.0.113.9", name: "203.0.113.9", certFp8: "", user: "ram", failures: 7, state: "ok", until: null, permanent: false, names: [], known: true, adminBlocked: false },
    ],
    sec: {
      mode: "open", pendingUntil: null, rdpPort: 3389, allowFrom: [], failed24h: 4812, testBeforeClosing: true, watchdog: true, autoBlock: true, linkUp: true, linkSince: iso(2 * DAY),
      ruleChecked: iso(5 * MIN), emergency: { on: false, until: null, address: "" }, failClose: false,
      offenders: [{ ip: "88.214.25.124", tried: ["Administrator", "admin"], n: 4812, last: iso(2 * MIN), blocked: true }, { ip: "185.220.101.7", tried: ["user"], n: 131, last: iso(40 * MIN), blocked: false }],
      direct: [{ user: "temp_user", pc: "DESKTOP-8KQ2L1M", address: "203.0.113.58", since: iso(2 * HOUR), sessionId: 3 }],
      mail: { m1: true, m2: true, m3: true, m4: true, m5: true }, mailTo: ["admin@solutioninfotech.in"],
    },
  };
}

/* ───── 2.5: the customer account of a server, as the cloud service works it out (renewsOn = the first start + k·months on or after today − 15 days of grace) ───── */
const ISO = (d) => d.toISOString().slice(0, 10);
const isoToday = () => { const d = new Date(); return d.getFullYear() + "-" + String(d.getMonth() + 1).padStart(2, "0") + "-" + String(d.getDate()).padStart(2, "0"); };
const daysBetweenIso = (a, b) => Math.round((Date.parse(b + "T00:00:00Z") - Date.parse(a + "T00:00:00Z")) / DAY);
export function addMonthsIso(startIso, n) {
  const [y, mo, d] = startIso.split("-").map(Number);
  const first = new Date(Date.UTC(y, mo - 1 + n, 1));
  const last = new Date(Date.UTC(first.getUTCFullYear(), first.getUTCMonth() + 1, 0)).getUTCDate();
  return ISO(new Date(Date.UTC(first.getUTCFullYear(), first.getUTCMonth(), Math.min(d, last))));
}
export function renewalOf(startIso, months, todayIso) {
  const floor = daysBetweenIso(startIso, todayIso) - 15;
  let k = Math.max(1, Math.floor(floor / (31 * months)));
  while (daysBetweenIso(startIso, addMonthsIso(startIso, k * months)) < floor) k++;
  const renewsOn = addMonthsIso(startIso, k * months);
  return { renewsOn, daysToRenewal: daysBetweenIso(todayIso, renewsOn) };
}
/** A start date whose renewal with `months` falls exactly `daysAhead` days from today (negative = overdue), on any day of the year.
 *  Subtracting months from a day near a month end can land on another day (31 Oct − 1 month → 1 Oct), so the naive guess is checked
 *  with the same renewal maths the cloud service uses and nearby start dates are tried until one fits. */
export function startDaysAhead(months, daysAhead) {
  const today = isoToday();
  const t = ISO(new Date(Date.parse(today + "T00:00:00Z") + daysAhead * DAY));
  const [y, m, d] = t.split("-").map(Number);
  const guess = ISO(new Date(Date.UTC(y, m - 1 - months, d)));
  for (let k = 1; k <= 3; k++) {                                   // one, two or three billing cycles back (31 Oct = 31 Aug + 2 months)
    const base = Date.UTC(y, m - 1 - months * k, Math.min(d, 28));
    for (let off = -3; off <= 3; off++) {
      const start = ISO(new Date(base + off * DAY));
      if (renewalOf(start, months, today).daysToRenewal === daysAhead) return start;
    }
  }
  return guess;
}
function withAccount(s) {
  const a = s.account || {};
  const serviceStart = a.serviceStart || ISO(new Date(s.createdAt)), billingMonths = a.billingMonths || 12;
  const r = renewalOf(serviceStart, billingMonths, isoToday());
  return Object.assign({ client: a.client || null, serviceStart, billingMonths }, r);
}

function serverRow(sub, label, computer, version, extra) {
  const hasMonitor = !(extra && extra.legacy);
  return Object.assign({
    sub, label, computer, approvedBy: SUPER, createdAt: Date.now() - 40 * DAY, lastSeen: Date.now() - MIN, version, legacy: false, relay: hasMonitor, hasMonitor, localControl: false,
    needs16: hasMonitor && !!version && version < "1.6",
    stats: { users: 4, active: 3, cpu: 12, mem: 41, disk: 63, failedToday: 2, uptimeHours: 123.4, port: "open", link: "up", own: { cpu: 1.0, memMb: 138 } },
    hostname: sub + ".example-rdp.test", ip: "203.0.113.10", port: 3389,
  }, extra || {});
}

const HW1 = { id: "9f3a1c7e00112233", os: "Windows 11 Pro 23H2 (22631)", model: "Dell Inc. OptiPlex 7090", installed: "2024-03-18", name: "ACCOUNTS-01", shortId: "9F3A-1C7E" };
const HW2 = { id: "0b22d4e855667788", os: "Windows 10 Pro 22H2 (19045)", model: "HP ProDesk 400 G7", installed: "2023-11-02", name: "RECEPTION-02", shortId: "0B22-D4E8" };
const NEW21 = new Set(["/api/ransom", "/api/harden", "/api/tuning"]);
const NEW22 = new Set(["/api/quota"]);
const NEW26_RAPP = new Set(["/api/remoteapps"]);   // 2.6 RAPP
const NEW26_ADMIN = new Set(["/api/message", "/api/power", "/api/accounts/bulk"]);   // 2.6 MSG + ADMIN (power and the bulk disable are super-only; message is for both roles)
const NEW26_SHARE = new Set(["/api/share"]);   // 2.6 FILES+PRINT (both roles read; the main administrator changes)
/** 2.6 FILES+PRINT: the sharing defaults as ShareApi derives them from the stored rules (drives, printers, the copy/paste levels). */
function shareView(st, m, ok) {
  const rd = m.rules.redirection, off = rd.copyOut === 0 && rd.pasteIn === 0, on = rd.copyOut >= 5 && rd.pasteIn >= 5;
  const textOk = m.clipboardDirections !== false;
  const out = { share: { transfer: rd.drives !== false, print: rd.printers !== false, clipboard: off ? "off" : on ? "on" : "text" }, textSupported: textOk,
    canManage: st.me.role === "super" || !!st.local, people: m.accounts.filter((a) => a.rule && a.rule.share && Object.keys(a.rule.share).length).length,
    note: textOk ? "PCs learn a change at their next check-in; people see it when they connect again." : "This Windows cannot let text through while keeping files out, so \"Text only\" counts as \"On\" here. PCs learn a change at their next check-in." };
  if (ok) out.ok = true;
  return out;
}
/** 2.6 RAPP: a tiny valid-looking PNG (the signature plus padding), base64, as the monitor sends icons. */
const RAPP_ICON = "iVBORw0KGgoAAAANSUhEUgAAAAgAAAAICAYAAADED76LAAAAEklEQVR4nGOQ95vzHx9mGBkKAK8mggGSdEMsAAAAAElFTkSuQmCC";   // a real 8×8 blue PNG: the page swaps a picture it cannot show for the app's initial
/** The same rules as validHotkey in the Worker, HotkeySpec in the PC program and hotkeyNorm in the page. */
export function mockHotkey(text) {
  if (typeof text !== "string" || text.length > 60) return null;
  const parts = text.replace(/\s+/g, "").split("+");
  if (parts.length < 2 || parts.length > 5) return null;
  const key = parts[parts.length - 1].toUpperCase();
  if (!/^([A-Z0-9]|F([1-9]|1[0-2]))$/.test(key)) return null;
  const mods = new Set();
  for (const m of parts.slice(0, -1)) {
    const name = { ctrl: "Ctrl", alt: "Alt", shift: "Shift", win: "Win" }[m.toLowerCase()];
    if (!name || mods.has(name)) return null;
    mods.add(name);
  }
  if (!mods.has("Ctrl") && !mods.has("Alt")) return null;
  if (mods.has("Win") && key === "L") return null;
  if (mods.size === 1 && mods.has("Ctrl") && "CVXZAS".includes(key) && key.length === 1) return null;
  if (mods.size === 1 && mods.has("Alt") && key === "F4") return null;
  return ["Ctrl", "Alt", "Shift", "Win"].filter((m) => mods.has(m)).concat([key]).join("+");
}
const HOTKEY_BAD = "Use Ctrl or Alt plus a letter, digit or F1\u2013F12, for example Ctrl+Alt+Q.";
/** What /api/quota answers: one item per read-and-write folder with a quota; usage comes from m.quotaUsed["user:LETTER"] (MB; null = not measured yet). */
function quotaView(st, m) {
  const items = [];
  for (const a of m.accounts) for (const f of ((a.rule && a.rule.folders) || [])) {
    if (f.access !== "rw" || !(f.quotaMb > 0)) continue;
    const key = a.user + ":" + f.letter, used = (m.quotaUsed || {})[key];
    const unknown = used === null || used === undefined && m.quotaUnknown;
    const usedMb = unknown ? 0 : Math.round((used || 0) * 10) / 10, percent = unknown ? 0 : Math.floor((used || 0) / f.quotaMb * 100);
    items.push({ user: a.user, name: f.name, path: f.path, letter: f.letter, usedMb, quotaMb: f.quotaMb, percent, state: unknown ? "unknown" : percent >= 100 ? "full" : percent >= 90 ? "warn" : "ok", checkedAt: unknown ? null : iso(2 * MIN) });
  }
  return { items, canManage: st.me.role === "super" || !!st.local };
}

function fresh() {
  const subs = {
    office: serverRow("office", "Office_Srever", "OFFICE-SRV", "2.3", { account: { client: "Office Traders", serviceStart: startDaysAhead(12, 12), billingMonths: 12 }, link: { mode: "direct", host: "203.0.113.10", hostCustom: false, port: 443, serverFp: "ab12cd34".repeat(8), listening: true, sessions: 2, reportedAt: Date.now() - MIN } }),
    tally: serverRow("tally", "Tally-SolutionInfotech_Personal", "TALLY-SRV", "2.1", { account: { client: null, serviceStart: startDaysAhead(1, -3), billingMonths: 1 }, link: { mode: "tunnel", host: null, hostCustom: false, port: null, serverFp: null, listening: null, sessions: null, reportedAt: null }, stats: { users: 0, active: 0, cpu: 3, mem: 22, disk: 48, failedToday: 0, uptimeHours: 40, port: "closed", link: "up", own: { cpu: 0.4, memMb: 120 } } }),
    branch: serverRow("branch", "Old_Branch", "BRANCH-SRV", "1.5", { account: { client: "Branch & Sons", serviceStart: startDaysAhead(3, 40), billingMonths: 3 }, stats: { users: 1, active: 1, cpu: 5, mem: 30, disk: 55, failedToday: 0, uptimeHours: 10 } }),
    v1: serverRow("v1", "Very_Old", "V1-SRV", "", { legacy: true, version: "", lastSeen: Date.now() - 2 * HOUR, stats: null, relay: false, hasMonitor: false }),
  };
  const pc = (n, i, extra) => Object.assign({ id: hex(24, "a" + i + "0000000000000000000000"), pc: n, user: n.split("-")[0].toLowerCase(), enrolledAt: Date.now() - (30 - i) * DAY, lastSeen: Date.now() - 2 * MIN, status: "active", changedBy: "",
    usb: "allow", usbApplied: "allow", usbAt: null, clientVer: "1.6", hotkey: "Ctrl+Alt+Q" }, extra || {});
  const detail = {
    office: {
      enrollKey: "SIR-6F2A-91C4-77B0-E1D3-5A88",
      admins: [{ email: "manager@solutioninfotech.in", addedBy: SUPER, addedAt: Date.now() - 10 * DAY }, { email: "it@solutioninfotech.in", addedBy: SUPER, addedAt: Date.now() - 3 * DAY }],
      pcs: [pc("ACCOUNTS-01", 1, { certFp: "9f3a1c7e".padEnd(64, "0"), linkMode: "direct", hw: HW1, hwDuplicates: [], nameDuplicate: false }), pc("RECEPTION-02", 2, { hotkey: "Ctrl+Shift+F9", certFp: "0b22d4e8".padEnd(64, "1"), linkMode: "tunnel", usb: "block", usbApplied: "block", hw: HW2, hwDuplicates: [], nameDuplicate: false }), pc("TALLY-PC", 3, { usb: "ro", usbApplied: "allow" }),
        pc("OLD-PC-5", 4, { usb: "block", usbApplied: null, clientVer: null }), pc("BLOCKED-PC", 5, { status: "blocked", changedBy: SUPER, lastSeen: Date.now() - 9 * DAY })],
      audit: [{ at: Date.now() - 5 * MIN, actor: SUPER, action: "PC blocked", detail: "BLOCKED-PC · blocked" }, { at: Date.now() - DAY, actor: "tally1 on TALLY-PC", action: "PC enrolled", detail: "TALLY-PC · tally1 · 203.0.113.77" },
        { at: Date.now() - 2 * DAY, actor: "server", action: "Alert e-mailed", detail: "Remote Desktop is open to the internet · see https://x.example-rdp.test/ for more" }],
    },
    tally: { enrollKey: "SIR-AAAA-BBBB-CCCC-DDDD-EEEE", admins: [], pcs: [pc("PERSONAL-1", 1)], audit: [] },
    branch: { enrollKey: "SIR-1111-2222-3333-4444-5555", admins: [{ email: "branch@solutioninfotech.in", addedBy: SUPER, addedAt: Date.now() - 20 * DAY }], pcs: [pc("BR-PC-1", 1, { clientVer: null, usbApplied: null })], audit: [] },
    v1: { enrollKey: null, admins: [], pcs: [], audit: [] },
  };
  const monitors = { office: monitorFor("office", "Office_Srever", "OFFICE-SRV", "2.3"), tally: monitorFor("tally", "Tally-SolutionInfotech_Personal", "TALLY-SRV", "2.1"), branch: monitorFor("branch", "Old_Branch", "BRANCH-SRV", "1.5") };
  monitors.tally.sec.mode = "closed"; monitors.tally.live.snapshot.users = [];
  return {
    me: { email: SUPER, role: "super", superAdmins: [SUPER], via: "access", version: "1.6", features: { usb: true, network: true }, device: null },
    subs, detail, monitors,
    pending: [{ id: "REQ-AB12CD", label: "Branch-Server", computer: "BRANCH-SRV2", ip: "203.0.113.99", name: "branch2", created: Date.now() - 12 * MIN }],
    setups: [{ id: "REQ-ZZ99YY", label: "Half_Server", computer: "HALF-SRV", ip: "203.0.113.5", hostname: "half.example-rdp.test", status: "failed", approvedBy: SUPER, approvedAt: Date.now() - 3 * HOUR, error: "Provider call POST /accounts/x/cfd_tunnel failed (400): Tunnel name already exists at https://api.example.test/x" }],
    devices: [{ id: hex(24, "d1"), email: SUPER, name: "Karan's phone", platform: "Android", createdAt: Date.now() - 5 * DAY, lastSeen: Date.now() - HOUR, pairedBy: SUPER, current: false, only: null },
      { id: hex(24, "d2"), email: "manager@solutioninfotech.in", name: "Manager PC", platform: "Windows", createdAt: Date.now() - 9 * DAY, lastSeen: Date.now() - 3 * HOUR, pairedBy: SUPER, current: false, only: null }],
    audit: [{ at: Date.now() - MIN, actor: SUPER, sub: "office", action: "PC blocked", detail: "BLOCKED-PC · blocked" }, { at: Date.now() - HOUR, actor: SUPER, sub: null, action: "Pairing code made", detail: "for manager@solutioninfotech.in" }],
    whoami: "49.36.112.20",
    // 2.9: the permission history, care requests and remote-help sessions
    perms: [{ id: 2, at: Date.now() - HOUR, actor: SUPER, kind: "local-admin", action: "removed", subject: "it@office.in", scope: "Office Traders", before: { name: "Sunil", rightA: ["Office_Srever"], rightB: { tags: ["HO"], may: ["users", "power"] } }, after: null },
      { id: 1, at: Date.now() - DAY, actor: SUPER, kind: "server-admin", action: "added", subject: "manager@solutioninfotech.in", scope: "Office_Srever", before: null, after: { right: "Admin of this server" } }],
    care: [{ id: "c0ffee0000000001", sub: "office", pcId: "9f3a1c7e0011223344556677", orgId: null, user: "accounts1", pc: "ACCOUNTS-01", alias: null, server: "Office_Srever", subject: "Tally will not open", text: "It says licence error.", phone: "98300 00000", shot: false, status: "open", forwarded: false, reply: "", created: Date.now() - 20 * MIN, updated: Date.now() - 20 * MIN, log: [{ at: Date.now() - 20 * MIN, by: "accounts1", what: "Asked" }] },
      { id: "c0ffee0000000002", sub: "office", pcId: "9f3a1c7e0011223344556677", orgId: null, user: "priya", pc: "ACCOUNTS-01", alias: null, server: "Office_Srever", subject: "Printer offline", text: "", phone: "", shot: false, status: "closed", forwarded: true, forwardedBy: "manager@solutioninfotech.in", reply: "Fixed.", created: Date.now() - 2 * DAY, updated: Date.now() - DAY, log: [] }],
    assists: [],
    brand: {},   // 2.3: the sign-in screen per server, as the cloud service keeps it: { name, color, welcome, logo, rev }
    // 2.4 (package B): uploaded program versions, as GET /releases answers them (items, current per kind, the window; store:false = no file store on the service)
    releases: { items: [{ kind: "user", version: "2.3", size: 92_345_678, sha256: "ab".repeat(32), uploaded: Date.now() - 9 * DAY, by: SUPER }, { kind: "server", version: "2.3", size: 95_000_000, sha256: "cd".repeat(32), uploaded: Date.now() - 9 * DAY, by: SUPER }],
      current: { user: "2.3", server: "2.3" }, window: "02:00-05:00", store: true },
    calls: [], reads: [], gets: [], probes: [], failNext: null, down: new Set(), delayMs: 0, assigned: null,
    dev: {},   // 2.6 (DEVICE): per-server { rules:{default,perPc}, commands:[], inventory:{pcId:{...}}, shots:{date:[{pc,name,at}]} }
  };
}

/* ───── 2.6 (DEVICE): per-server device-control state (rules, commands, inventory, screenshots) ───── */
const DEVICE_DEFAULT_RULES = { screenshots: { on: false, everyMin: 15, banner: true }, lock: null, hours: null, inventory: { everyHours: 24 } };
function deviceRec(st, sub) {
  if (st.dev[sub]) return st.dev[sub];
  const todayC = isoToday().replace(/-/g, "");
  const d = st.detail[sub] || { pcs: [] };
  const first = (d.pcs[0] || {});
  const rec = {
    rules: { default: JSON.parse(JSON.stringify(DEVICE_DEFAULT_RULES)), perPc: {} },
    commands: [],
    inventory: first.id ? { [first.id]: { pc: first.pc, user: first.user, status: first.status, updated: Date.now() - 20 * MIN, shots: 3,
      inventory: { model: "Dell OptiPlex 7090", serial: "ABC123", cpu: "Intel i5-11500", ramGb: 16, os: "Windows 11 Pro 23H2 (22631)", disks: [{ drive: "C:", freeGb: 92, totalGb: 250 }], bitlocker: "on", av: "Microsoft Defender", lastUser: first.user, programs: [{ name: "Tally", version: "4.1", publisher: "Tally" }] },
      lock: null, diag: { at: Date.now() - 5 * MIN, reasons: ["The Remote Desktop port on the server is closed to this PC."], atYourEnd: false, portState: "closed", by: first.user } } } : {},
    shots: { [todayC]: first.id ? [{ pc: first.pc || first.id, name: "091500-aa1.jpg", date: todayC, at: Date.now() - 30 * MIN, thumb: "/9j/4AAQSkZJRg==" }, { pc: first.pc || first.id, name: "101500-bb2.jpg", date: todayC, at: Date.now() - 10 * MIN, thumb: "/9j/4AAQSkZJRg==" }] : [] },
  };
  st.dev[sub] = rec;
  return rec;
}
const DEVICE_CMD_KINDS = new Set(["shutdown", "restart", "signout", "lock", "unlock", "screenshot", "inventory", "message", "wipe"]);
function deviceRoute(st, s, sub, rest, method, body, q) {
  const err = (code, error) => ({ code, body: { error } });
  const ok = (b) => ({ code: 200, body: b });
  const sup = st.me.role === "super";
  const rec = deviceRec(st, sub);
  const d = st.detail[sub] || { pcs: [] };
  const rowRules = (j) => Object.assign({ screenshots: { on: false, everyMin: 15, banner: true }, lock: null, hours: null, inventory: { everyHours: 24 }, web: { on: false, adult: true, blocked: [], allowed: [] } }, j || {}, { screenshots: Object.assign({ on: false, everyMin: 15 }, (j && j.screenshots) || {}, { banner: true }) });
  if (rest === "/local-control" && method === "POST") {
    if (!sup) return err(403, "Only the main administrator can turn device control on or off.");
    if (typeof body.on !== "boolean") return err(400, "Choose on or off.");
    s.localControl = body.on; return ok({ ok: true, localControl: body.on });
  }
  if (rest === "/device/rules" && method === "GET") return ok({ localControl: !!s.localControl, default: rowRules(rec.rules.default), perPc: rec.rules.perPc });
  if (rest === "/device/rules" && method === "POST") {
    if (!sup) return err(403, "Only the main administrator can change device rules.");
    const r = body.rules || {};
    if (r.screenshots && r.screenshots.on && (!(r.screenshots.everyMin >= 1 && r.screenshots.everyMin <= 240))) return err(400, "Take a screenshot every 1 to 240 minutes.");
    const target = body.pc && body.pc !== "*" ? (rec.rules.perPc[body.pc] = rec.rules.perPc[body.pc] || {}) : rec.rules.default;
    for (const k of ["screenshots", "lock", "hours", "inventory", "web"]) if (r[k] !== undefined) target[k] = r[k];
    return ok({ ok: true, rules: rowRules(target) });
  }
  if (rest === "/device/command" && method === "POST") {
    if (!sup) return err(403, "Only the main administrator can send device commands.");
    if (!DEVICE_CMD_KINDS.has(String(body.kind || ""))) return err(400, "Choose a device command.");
    if (body.kind === "message" && !String(body.text || "").trim()) return err(400, "Write the message to show.");
    const targets = body.pc === "*" ? d.pcs.filter((p) => p.status === "active") : d.pcs.filter((p) => p.id === body.pc);
    if (!targets.length) return err(409, "No active PC to send this to.");
    for (const p of targets) rec.commands.unshift({ id: hex(12, "c" + rec.commands.length), pcId: p.id, pc: p.pc, kind: body.kind, at: body.at || null, text: body.text || null, by: st.me.email, created: Date.now() });
    return ok({ ok: true, sent: targets.length });
  }
  if (rest === "/device/commands" && method === "GET") return ok({ commands: rec.commands });
  if (rest === "/device/browser" && method === "GET") return ok(historyFixture(q, 60));   // 2.9
  if (rest === "/device/history" && method === "GET") return ok({ commands: rec.commands.map((c) => Object.assign({ acked: !!c.acked }, c)) });   // 2.9
  if (rest === "/device/inventory" && method === "GET") return ok({ localControl: !!s.localControl, pcs: Object.keys(rec.inventory).map((id) => Object.assign({ pcId: id }, rec.inventory[id])) });
  if (rest === "/device/shots" && method === "GET") { const date = String(q.get("date") || ""); return ok({ shots: rec.shots[date] || [] }); }
  if (rest === "/device/shot" && method === "GET") return ok({ jpeg: "/9j/4AAQSkZJRgABAQ==" });
  return null;
}


/* ───── 1.9: Windows users, password rules, backup ───── */
/** 2.9: a 1×1 JPEG for the remote-help viewer. */
const TINY_JPEG = Buffer.from("/9j/4AAQSkZJRgABAQEASABIAAD/2wBDAP//////////////////////////////////////////////////////////////////////////////////////wgALCAABAAEBAREA/8QAFBABAAAAAAAAAAAAAAAAAAAAAP/aAAgBAQABPxA=", "base64");
/** 2.9: 60 browser visits today (two people, Chrome and Edge), filtered and paged as the server and the cloud service do it. */
export function historyFixture(q, keepDays) {
  const now = Date.now(), all = [];
  for (let i = 0; i < 60; i++) all.push({ at: now - i * 60_000, user: i % 3 ? "accounts1" : "priya", browser: i % 4 ? "Chrome" : "Edge",
    url: i % 5 ? "https://www.tally.example/page" + i : "https://news.example/story" + i, title: i % 5 ? "Tally page " + i : "News " + i });
  const user = q.get("user") || "", text = (q.get("q") || "").toLowerCase(), page = parseInt(q.get("page") || "0", 10) || 0;
  const users = ["accounts1", "priya"].map((u) => ({ user: u, count: all.filter((v) => v.user === u).length }));
  const list = all.filter((v) => (!user || v.user === user) && (!text || (v.url + " " + v.title).toLowerCase().includes(text)));
  const hosts = new Map(); for (const v of list) { const hh = new URL(v.url).hostname.replace(/^www\./, ""); hosts.set(hh, (hosts.get(hh) || 0) + 1); }
  const pages = Math.max(1, Math.ceil(list.length / 50));
  return { from: q.get("from"), to: q.get("to"), first: null, keepDays, users, sites: [...hosts].map(([site, count]) => ({ site, count })).sort((a, b) => b.count - a.count),
    total: list.length, page: Math.min(page, pages - 1), pages, pageSize: 50, items: list.slice(Math.min(page, pages - 1) * 50, Math.min(page, pages - 1) * 50 + 50) };
}
function winusersFixture() {
  const u = (name, fullName, extra) => Object.assign({ name, account: "OFFICE-SRV\\" + name, fullName, comment: "", enabled: true, locked: false, mustChange: false, cannotChange: false, neverExpires: false,
    expired: false, lastLogon: iso(3 * HOUR), admin: false, rdp: true, builtin: false, signedIn: false }, extra || {});
  return { mode: "local", domain: "WORKGROUP", domainLogin: { needed: false, configured: false, account: "" }, domainPassword: "", users: [
    u("Administrator", "", { admin: true, rdp: false, builtin: true, neverExpires: true }),
    u("accounts1", "Accounts One", { signedIn: true }),
    u("Guest", "", { enabled: false, rdp: false, builtin: true, lastLogon: null }),
    u("priya", "Priya S", { lastLogon: iso(26 * HOUR) }),
    u("reception", "Reception Desk", { locked: true }),
  ] };
}
function policyFixture() {
  return { source: "local", minLength: 7, maxAgeDays: 42, minAgeDays: 0, history: 0, lockoutAttempts: 0, lockoutMinutes: 30, resetCounterMinutes: 30, complexity: true, rdpPrompt: { alwaysPrompt: false, forcedBy: "" } };
}
const NEW20 = new Set(["/api/direct"]);
const NEW19 = new Set(["/api/winusers", "/api/winuser", "/api/passpolicy", "/api/backup"]);
const SUPER_ONLY_GET = new Set(["/api/network", "/api/network.csv", "/api/backup"]);
const SUPER_ONLY_POST = new Set(["/api/network", "/api/winuser", "/api/passpolicy", "/api/backup", "/api/settings"]);
const WU_BAD = /["/\\[\]:;|=,+*?<>@]/;
const verLess = (a, b) => { const x = String(a).split(".").map(Number), y = String(b).split(".").map(Number); for (let i = 0; i < 3; i++) { const p = x[i] || 0, q = y[i] || 0; if (p !== q) return p < q; } return false; };
const GEN_PW = "Kd7mQ2xWp9ZtRb";

function backupJobOut(m, j) {
  const o = JSON.parse(JSON.stringify(j));
  delete o.secret; delete o.passphrase;
  o.dest.hasSecret = !!(m.bk.secrets[j.id] && m.bk.secrets[j.id].secret);
  o.hasPassphrase = !!(m.bk.secrets[j.id] && m.bk.secrets[j.id].passphrase);
  o.lastRun = m.bk.runs.find((r) => r.jobId === j.id) || null;
  return o;
}
function backupView(m) {
  const b = m.bk;
  if (b.running) {                                   // each look moves the run along
    b.running.percent = Math.min(100, (b.running.percent || 0) + 40);
    b.running.step = b.running.percent >= 80 ? "Sending to the destination…" : "Copying files…";
    if (b.running.percent >= 100) {
      const j = b.jobs.find((x) => x.id === b.running.jobId);
      b.runs.unshift({ id: "r" + (b.runs.length + 1), jobId: b.running.jobId, jobName: j ? j.name : "?", startedAt: b.running.startedAt, endedAt: iso(0), ok: true, bytes: 123456789, files: 812, file: "backup.zip", message: "Backed up 812 files (118 MB)." });
      b.running = null;
    }
  }
  return { jobs: b.jobs.map((j) => backupJobOut(m, j)), runs: b.runs.slice(0, 30), running: b.running ? Object.assign({}, b.running) : null, sqlcmd: b.sqlcmd, now: iso(0) };
}
function wuOut(m) {
  const w = m.wu;
  return { mode: w.mode, domain: w.domain, domainLogin: w.domainLogin, users: w.users, truncated: false, diag: m.diag || { mode: w.mode, scope: "local", runsAs: "system", runsAsName: "NT AUTHORITY\\SYSTEM", canCreate: true, reason: "", rdpGroup: "Remote Desktop Users", passwordRules: { minLength: m.pol.minLength, complexity: true }, notes: [] } };
}

/* ─────────────────────────────── the monitor ─────────────────────────────── */
const NEW_ROUTES = new Set(["/api/network", "/api/network.csv", "/api/accounts", "/api/account", "/api/settings", "/api/apps", "/api/browse", "/api/session", "/api/security"]);
const FS = { "": null, "C:\\": ["Users", "Tally", "Temp", "Windows"], "D:\\": ["Tally", "Backup"], "D:\\Tally": ["Data", "Reports"], "D:\\Tally\\Data": ["Accounts", "Stock"], "D:\\Tally\\Data\\Accounts": [], "D:\\Backup": [], "D:\\Tally\\Reports": [], "D:\\Tally\\Data\\Stock": [], "C:\\Users": [], "C:\\Tally": [], "C:\\Temp": [] };

function secView(m) {
  const s = m.sec;
  if (s.mode === "closed" && s.pendingUntil && Date.now() >= Date.parse(s.pendingUntil)) { s.mode = "open"; s.pendingUntil = null; }
  const pending = s.mode === "closed" && s.pendingUntil;
  const state = pending ? "pending" : s.mode;
  const status = (o) => (s.mode === "closed" ? "port-closed" : o.blocked ? "blocked" : "not-blocked");
  const out = {
    port: { mode: s.mode, state, rdpPort: s.rdpPort, allowFrom: s.allowFrom, pendingUntil: s.pendingUntil, applied: "Port " + s.rdpPort + " is " + state },
    failed24h: s.failed24h,
    safety: { testBeforeClosing: s.testBeforeClosing, watchdog: { on: s.watchdog, linkUp: s.linkUp, since: s.linkSince, downSince: null }, ruleCheck: { inEffect: true, checkedAt: s.ruleChecked }, emergency: s.emergency },
    autoBlock: s.autoBlock,
    offenders: s.offenders.map((o) => ({ ip: o.ip, tried: o.tried, n: o.n, last: o.last, status: status(o) })),
    direct: s.direct, mail: s.mail, mailTo: s.mailTo,
  };
  if (!verLess(m.version, "2.3")) { out.brute = Object.assign({}, m.brute); out.brutePcs = m.brutePcs.map((x) => Object.assign({}, x)); }
  if (!verLess(m.version, "4.0")) {   // 2.9: outside India blocked at the first try; exceptions
    out.brute.foreignBlock = m.brute.foreignBlock !== false; out.brute.homeCountry = "India"; out.brute.homeListReady = true;
    out.bruteExceptions = (m.bruteExc || []).map((x) => Object.assign({}, x));
  }
  if (!verLess(m.version, "2.4.2")) out.single = Object.assign({}, m.single);
  return out;
}
const BRUTE_RANGES = { pauseAfter: [1, 100], pauseWindowMin: [1, 1440], pauseMin: [1, 1440], blockAfter: [1, 1000], blockWindowMin: [1, 1440], permAfter: [0, 1000], permWindowMin: [1, 10080], unknownNames: [1, 20], unknownTries: [1, 100] };

function monitorRoute(st, m, route, method, q, body) {
  const bad = (code, error, extra) => ({ code, body: Object.assign({ error }, extra || {}) });
  const ok = (b) => ({ code: 200, body: b });
  if (m.old && NEW_ROUTES.has(route)) return bad(409, "This server runs SI Remote 1.x. Update it to 1.6 to use this.");
  const role = st.me.role, isSuperRole = role === "super" || !!st.local;   // 2.5: in the server's own window the Windows administrator may change everything the monitor holds (Caller.Main)
  if (NEW19.has(route) && verLess(m.version, "1.9")) return m.routes404 ? bad(404, "Not found.") : bad(409, "This server runs SI Remote " + m.version + ". Update it to 1.9 to use this.");
  if (NEW20.has(route) && verLess(m.version, "2.0")) return m.routes404 ? bad(404, "Not found.") : bad(409, "This server runs SI Remote " + m.version + ". Update it to 2.0 to use this.");
  if (NEW21.has(route) && verLess(m.version, "2.1")) return m.routes404 ? bad(404, "Not found.") : bad(409, "This server runs SI Remote " + m.version + ". Update it to 2.1 to use this.");
  if (NEW22.has(route) && verLess(m.version, "2.2")) return m.routes404 ? bad(404, "Not found.") : bad(409, "This server runs SI Remote " + m.version + ". Update it to 2.2 to use this.");
  if (NEW26_RAPP.has(route) && verLess(m.version, "2.6")) return m.routes404 ? bad(404, "Not found.") : bad(409, "This server runs SI Remote " + m.version + ". Update it to 2.6 to use this.");
  if (NEW26_RAPP.has(route) && method === "POST" && !isSuperRole) return bad(403, "Only the main administrator can do this.");
  if (NEW26_ADMIN.has(route) && verLess(m.version, "2.6")) return m.routes404 ? bad(404, "Not found.") : bad(409, "This server runs SI Remote " + m.version + ". Update it to 2.6 to use this.");
  if (NEW26_SHARE.has(route) && verLess(m.version, "2.6")) return m.routes404 ? bad(404, "Not found.") : bad(409, "This server runs SI Remote " + m.version + ". Update it to 2.6 to use this.");
  if (NEW26_SHARE.has(route) && method === "POST" && !isSuperRole) return bad(403, "Only the main administrator can do this.");
  if ((route === "/api/power" || route === "/api/accounts/bulk") && method === "POST" && !isSuperRole) return bad(403, "Only the main administrator can do this.");
  if (NEW21.has(route) && method === "POST" && !isSuperRole) return bad(403, "Only the main administrator can do this.");
  if (route.startsWith("/api/network") && !isSuperRole) return bad(403, "Only the main administrator can see this.");
  if (route === "/api/backup" && !isSuperRole) return bad(403, "Only the main administrator can do this.");
  if (method === "POST" && ["/api/winuser", "/api/passpolicy"].includes(route) && !isSuperRole) return bad(403, "Only the main administrator can do this.");
  if (route.startsWith("/api/network") && m.live.network !== true) return bad(403, "The Network page is switched off.");
  const days = Math.max(1, parseInt(q.get("days") || "1", 10));
  switch (route) {
    case "/api/live": {
      const l = JSON.parse(JSON.stringify(m.live));
      l.role = st.me.role; l.me = st.me.email; l.main = isSuperRole;   // 2.5: main = Caller.Main
      if (l.seats) { l.seats.used = l.seats.max > 0 ? l.snapshot.users.filter((u) => u.state !== "Disconnected").length : 0; l.seats.full = l.seats.max > 0 && l.seats.used >= l.seats.max; }
      if (!m.old) l.port = { state: secView(m).port.state };
      if (!verLess(m.version, "2.2")) { const qs = quotaView(st, m).items; l.quota = { full: qs.filter((i) => i.state === "full").length, warn: qs.filter((i) => i.state === "warn").length }; }
      if (!verLess(m.version, "2.3")) l.brute = { paused: m.brutePcs.filter((x) => x.state === "paused").length, blocked: m.brutePcs.filter((x) => x.state === "blocked").length };
      if (m.update) l.update = m.update;   // 2.4: { pending: version, at, window } when the monitor has downloaded an update
      return ok(l);
    }
    case "/api/quota": { if (method !== "GET") return bad(405, "Use GET."); return ok(quotaView(st, m)); }
    case "/api/direct": {
      const dr = m.dir = m.dir || { mode: "direct", port: 443, rdpPort: 3389, listening: true, sessions: 2, serverFp: "ab12cd34".repeat(8), address: "203.0.113.10", lastError: "", blocked: 3,
        recent: [{ at: iso(2 * MIN), addr: "203.0.113.58", kind: "ok" }, { at: iso(9 * MIN), addr: "198.51.100.7", kind: "refused" }, { at: iso(40 * MIN), addr: "198.51.100.9", kind: "blocked" }] };
      if (method === "POST") {
        if (!isSuperRole) return bad(403, "Only the main administrator can do this.");
        if (body.action !== "port") return bad(400, "Unknown action.");
        const n = body.port;
        if (!Number.isInteger(n) || n < 1 || n > 65535) return bad(400, "Enter a port between 1 and 65535.");
        if ([80, 135, 139, 445, 3389, 5985, 5986].includes(n)) return bad(400, "That port cannot be used. Choose another one.");
        dr.port = n; return ok({ ok: true });
      }
      return ok(Object.assign({}, dr, { canManage: isSuperRole }));
    }
    case "/api/ransom": {
      const r = m.ransom, view = () => ({ on: r.on, mode: r.mode, folders: r.folders, canaries: r.canaries, sensitivity: r.sensitivity, state: !r.on ? "off" : r.state === "alarm" ? "alarm" : "watching", since: r.since, watched: r.on ? Math.max(1, r.folders.length || 2) : 0,
        canaryCount: r.on && r.canaries ? 12 : 0, last: r.last, events: r.events.slice(0, 30), canManage: isSuperRole });
      if (method !== "POST") return ok(view());
      switch (body.action) {
        case "save": {
          if (body.mode !== undefined && !["stop", "alert", "lockdown"].includes(body.mode)) return bad(400, "Choose Stop, Alert or Lock down.");
          if (body.sensitivity !== undefined && ![1, 2, 3].includes(body.sensitivity)) return bad(400, "Choose a sensitivity from 1 to 3.");
          if (body.folders !== undefined && (!Array.isArray(body.folders) || body.folders.length > 20 || body.folders.some((f) => /nofolder/i.test(f)))) return bad(400, "That folder was not found on this server.");
          for (const k of ["on", "mode", "folders", "canaries", "sensitivity"]) if (body[k] !== undefined) r[k] = body[k];
          return ok(Object.assign({ ok: true }, view()));
        }
        case "clear": r.state = "watching"; r.since = null; r.events.unshift({ at: iso(0), kind: "clear", text: "The alarm was cleared." }); return ok(Object.assign({ ok: true }, view()));
        case "test": {
          if (Date.now() - r.lastTest < 30000) return bad(400, "A test was sent a moment ago. Wait 30 seconds and try again.");
          r.lastTest = Date.now(); r.events.unshift({ at: iso(0), kind: "test", text: "A test alarm was sent. Nothing was stopped." });
          return ok(Object.assign({ ok: true }, view()));
        }
        default: return bad(400, "Unknown action.");
      }
    }
    case "/api/harden": {
      const hd = m.harden, view = () => Object.assign(JSON.parse(JSON.stringify(hd)), { canManage: isSuperRole });
      if (method !== "POST") return ok(view());
      switch (body.action) {
        case "exeblock": {
          const x = hd.exeBlock; x.on = !!body.on; x.applied = x.on;
          if (body.exceptions !== undefined) x.exceptions = body.exceptions;
          if (body.scripts !== undefined) x.scripts = !!body.scripts;
          return ok(Object.assign({ ok: true }, view()));
        }
        case "webblock": {
          const w = hd.webBlock;
          const clean = (a) => (Array.isArray(a) ? a : []).map((x) => String(x).trim().toLowerCase().replace(/^https?:\/\//, "").replace(/^www\./, "").split("/")[0]).filter((x) => /^[a-z0-9.-]+\.[a-z]{2,}$/.test(x));
          if (body.blocked !== undefined) { const bad1 = (Array.isArray(body.blocked) ? body.blocked : []).find((x) => x && !/^[a-z0-9.\-:/*?]+$/i.test(String(x)) && !/\./.test(String(x))); if (bad1) return bad(400, "\"" + bad1 + "\" is not a website address like youtube.com."); w.blocked = clean(body.blocked); }
          if (body.allowed !== undefined) w.allowed = clean(body.allowed);
          if (body.adult !== undefined) w.adult = !!body.adult;
          if (body.on !== undefined) w.on = !!body.on;
          w.appliedCount = w.on ? (w.adult ? w.adultCount : 0) + w.blocked.length : 0;
          return ok(Object.assign({ ok: true }, view()));
        }
        case "country": {
          if (body.on && (!Array.isArray(body.countries) || !body.countries.length)) return bad(400, "Choose at least one country.");
          if (!["allow", "block"].includes(body.mode)) return bad(400, "Choose allow or block.");
          const c = hd.country; Object.assign(c, { on: !!body.on, mode: body.mode, countries: body.countries || [] });
          c.listReady = c.on && c.countries.length > 0 && !c.countries.includes("XX"); c.ranges = c.listReady ? 1200 * c.countries.length : 0; c.updatedAt = c.listReady ? iso(0) : ""; c.missing = c.countries.includes("XX") ? ["XX"] : [];
          return ok(Object.assign({ ok: true }, view()));
        }
        case "countryrefresh": { hd.country.updatedAt = hd.country.listReady ? iso(0) : ""; return ok(Object.assign({ ok: true }, view())); }
        case "ipblock": {
          if (!/^\d{1,3}(\.\d{1,3}){3}$/.test(String(body.addr || ""))) return bad(400, "Type one address like 203.0.113.7.");
          if (body.addr === "49.36.112.20") return bad(400, "That is the address you are using now, so it cannot be blocked.");
          if (body.minutes !== undefined && (!Number.isInteger(body.minutes) || body.minutes < 1 || body.minutes > 525600)) return bad(400, "Minutes must be from 1 to 525600.");
          hd.badIps = hd.badIps.filter((b) => b.addr !== body.addr);
          hd.badIps.push({ addr: body.addr, reason: "Added by hand", since: iso(0), until: body.minutes ? new Date(Date.now() + body.minutes * MIN).toISOString() : null, auto: false });
          return ok(Object.assign({ ok: true }, view()));
        }
        case "ipunblock": hd.badIps = hd.badIps.filter((b) => b.addr !== body.addr); return ok(Object.assign({ ok: true }, view()));
        default: return bad(400, "Unknown action.");
      }
    }
    case "/api/share": {   // 2.6 FILES+PRINT (the same checks as ShareApi.Change on the server)
      if (method !== "POST") return ok(shareView(st, m, false));
      const rd = m.rules.redirection;
      if (body.transfer !== undefined) { if (typeof body.transfer !== "boolean") return bad(400, "Files from the PC is on or off."); rd.drives = body.transfer; }
      if (body.print !== undefined) { if (typeof body.print !== "boolean") return bad(400, "Printing is on or off."); rd.printers = body.print; }
      if (body.clipboard !== undefined) {
        if (!["on", "text", "off"].includes(body.clipboard)) return bad(400, "Choose On, Text only or Off for copy and paste.");
        const lvl = body.clipboard === "off" ? 0 : body.clipboard === "text" && m.clipboardDirections !== false ? 4 : 5;
        rd.copyOut = lvl; rd.pasteIn = lvl;
      }
      return ok(shareView(st, m, true));
    }
    case "/api/remoteapps": {   // 2.6 RAPP (same checks as RemoteApps.Add / Remove on the server)
      const ra = m.rapp;
      const view = (extra) => Object.assign({ apps: ra.apps.map((a) => Object.assign({}, a)), rev: ra.rev, canManage: isSuperRole, max: 30, allowList: ra.allowList, reported: true,
        note: "People open these as single windows from a shortcut on their PC. The program must be installed on this server." }, extra || {});
      if (method !== "POST") return ok(view());
      if (body.action === "add") {
        const exe = String(body.exe || "").trim().replace(/^"|"$/g, ""), name = String(body.name || "").trim(), args = String(body.args || "").trim();
        if (!exe) return bad(400, "Type the full path of the program on this server, for example C:\\Program Files\\Tally\\tally.exe.");
        if (!/^[A-Za-z]:\\/.test(exe)) return bad(400, "Type the full path of a program on this server, starting with a drive letter (not a network path).");
        if (!/\.exe$/i.test(exe)) return bad(400, "Only programs (.exe files) can be published.");
        if (/missing/i.test(exe)) return bad(400, "That file is not on this server. Check the path and try again.");
        if (/\\(cmd|powershell|regedit|taskmgr|mmc)\.exe$/i.test(exe)) return bad(400, "That program cannot be published: it would give people a way out of their session.");
        if (args.length > 200) return bad(400, "The arguments can have up to 200 characters.");
        if (name.length > 60) return bad(400, "The name can have up to 60 characters.");
        if (ra.apps.length >= 30) return bad(400, "Up to 30 apps can be published. Remove one first.");
        if (ra.apps.some((a) => a.exe.toLowerCase() === exe.toLowerCase() && a.args === args)) return bad(400, "That program is already published.");
        ra.rev++;
        const app = { id: hex(8, "f" + ra.rev), name: name || exe.split("\\").pop().replace(/\.exe$/i, ""), exe, args, icon: /tally/i.test(exe) ? RAPP_ICON : null, rev: ra.rev, added: iso(0), by: st.me.email, listed: true };
        ra.apps.push(app);
        return ok(view({ ok: true, app: { id: app.id, name: app.name, exe: app.exe, args: app.args, icon: app.icon, rev: app.rev } }));
      }
      if (body.action === "remove") {
        const i = ra.apps.findIndex((a) => a.id === body.id);
        if (i < 0) return bad(400, "That app is not on the list any more. Reload the page.");
        ra.apps.splice(i, 1); ra.rev++;
        return ok(view({ ok: true }));
      }
      return bad(400, "This request is not supported here.");
    }
    case "/api/tuning": {
      const t = m.tuning, view = () => ({ ok: true, on: t.on, applied: t.on, items: t.on ? t.items : [], canManage: isSuperRole, note: "Takes effect at the next sign-in." });
      if (method !== "POST") return ok(view());
      if (body.action !== "smooth" || typeof body.on !== "boolean") return bad(400, "Unknown action.");
      t.on = body.on; return ok(view());
    }
    case "/api/server": return ok(m.series.slice(-Math.min(m.series.length, days * 96)));
    case "/api/users": return ok(m.people);
    case "/api/user": return ok({ perDay: [{ date: iso(DAY), connectedHours: 7.5, activeHours: 6.9, avgCpu: 2.4, peakMemMb: 1100, first: iso(DAY + 8 * HOUR), last: iso(DAY) }], hourlyCpuToday: Array.from({ length: 24 }, (_, i) => (i > 8 && i < 18 ? 3 + (i % 5) : 0)), events: m.logins.slice(0, 5) });
    case "/api/logins": return ok(m.logins);
    case "/api/logins.csv": return { code: 200, csv: "Time,Event,User\n" + m.logins.slice(0, 3).map((e) => [e.time, e.kind, e.user].join(",")).join("\n") + "\n", name: m.label + "-signins-30d.csv" };
    case "/api/users.csv": return { code: 200, csv: "User,Hours\naccounts1,7.5\n", name: m.label + "-users-1d.csv" };
    case "/api/rules": return ok({ policy: m.rules, counts: [{ app: "Tally", exe: "tally.exe", user: "accounts1", count: 1, limit: 1 }], events: [{ time: iso(5 * MIN), user: "accounts1", app: "Tally", action: "Closed", detail: "Second copy closed" }],
      edgeTimeouts: [60, 300, 900, 1800, 3600], graceSeconds: 60, clipboardDirections: m.clipboardDirections !== false, os: "Windows Server 2022", rdpPort: 3389, portApplied: "Port 3389 is " + m.sec.mode });
    case "/api/network": {
      if (method === "POST") {
        if (body.action === "scan") {
          m.net.scannedAt = iso(0);
          if (!m.net.devices.some((d) => d.id === "c0ffee000099")) m.net.devices.push({ id: "c0ffee000099", name: "NEW-LAPTOP", sub: "", ip: "192.168.1.99", mac: "C0:FF:EE:00:00:99", type: "pc", maker: "Acer", first: iso(0), last: iso(0), online: true, si: "", isNew: true, known: false });
        } else if (body.action === "known") { const d = m.net.devices.find((x) => x.id === body.id); if (!d) return bad(404, "That device is not on the list."); d.known = true; d.isNew = false; }
        else if (body.action === "forget") m.net.devices = m.net.devices.filter((x) => x.id !== body.id);
        else return bad(400, "Unknown action.");
      }
      return ok(m.net);
    }
    case "/api/network.csv": return { code: 200, csv: "Name,Type,Address\nACCOUNTS-01,pc,192.168.1.21\n", name: "network-20261024.csv" };
    case "/api/accounts": {
      const out = { domain: { joined: true, name: "SOLUTIONINFO", controller: false }, serverName: m.computer, workspace: { company: m.rules.workspace.company, showNotice: m.rules.workspace.showNotice, catalog: m.rules.workspace.catalog },
        accounts: m.accounts, overridden: m.overridden || [], clipboardDirections: m.clipboardDirections !== false, os: "Windows Server 2022, build 20348.2582" };
      if (q.get("suggest") === "1") out.suggestions = m.suggestions.filter((s) => !m.accounts.some((a) => a.account.toLowerCase() === s.account.toLowerCase()));
      return ok(out);
    }
    case "/api/account": {
      if (method !== "POST") return bad(405, "Use POST.");
      const key = String(body.account || "").split("\\").pop().toLowerCase();
      let a = m.accounts.find((x) => x.id === key);
      if (body.remove) { if (a) a.rule = null; return ok({ ok: true }); }
      if (body.create) {
        if (a) return bad(400, "That person is already on the list.");
        if (/nobody/i.test(key)) return bad(400, "That account was not found on this server or its domain.");
        a = { id: key, account: body.account.includes("\\") ? body.account : "SOLUTIONINFO\\" + body.account, user: key, isAdmin: false, now: false, pc: "", sessionId: 0, lastSeen: iso(0), source: "policy", rule: null };
        m.accounts.push(a);
      }
      if (!a) return bad(404, "That person is not on this server.");
      const r = body.rule || (body.create ? { user: key, account: a.account, mode: "workspace", style: "centre", tiles: [], openAtSignIn: "", folders: [] } : {});
      if (r.mode && r.mode !== "full" && r.mode !== "workspace") return bad(400, "Choose full desktop or workspace.");
      if ((r.tiles || []).length > 40) return bad(400, "A workspace can have at most 40 programs.");
      if (/bad-folder/.test(JSON.stringify(r.folders || []))) return bad(400, "That folder was not found on this server.");
      for (const f of (r.folders || [])) {
        if (f.quotaMb === undefined || f.quotaMb === null) continue;
        if (verLess(m.version, "2.2")) { delete f.quotaMb; continue; }
        if (f.access !== "rw" && f.quotaMb !== 0) return bad(400, "A quota applies only to read-and-write folders.");
        if (!Number.isInteger(f.quotaMb) || f.quotaMb < 0 || f.quotaMb > 10000000) return bad(400, "The quota must be between 1 MB and 10,000,000 MB.");
      }
      if (verLess(m.version, "2.3")) delete r.network;
      else if (r.network !== undefined && typeof r.network !== "boolean") return bad(400, "Network access is on or off.");
      // 2.6 FILES+PRINT: share:{ transfer?, print?, clipboard? } (null = follows every default); a page older than 2.6 sends none and the stored one stays
      if (verLess(m.version, "2.6")) delete r.share;
      else if (r.share === undefined) { if (a.rule && a.rule.share) r.share = a.rule.share; }
      else if (r.share !== null) {
        if (!r.share || typeof r.share !== "object" || Array.isArray(r.share)) return bad(400, "The sharing choice could not be read.");
        for (const k of ["transfer", "print"]) if (r.share[k] !== undefined && r.share[k] !== null && typeof r.share[k] !== "boolean") return bad(400, "Files and printing are on or off.");
        if (r.share.clipboard !== undefined && r.share.clipboard !== null && !["on", "text", "off"].includes(r.share.clipboard)) return bad(400, "Choose Same as everyone, On, Text only or Off for copy and paste.");
        const kept = {}; for (const k of ["transfer", "print", "clipboard"]) if (r.share[k] !== undefined && r.share[k] !== null) kept[k] = r.share[k];
        r.share = Object.keys(kept).length ? kept : null;
      }
      const before = a.rule || {};
      const sig = (x) => JSON.stringify([x.mode, x.style, x.tiles, x.openAtSignIn, (x.folders || []).map((f) => [f.name, f.path, f.letter, f.access])]);
      const rev = (before.revision || 0) + (sig(before) !== sig(r) ? 1 : 0);
      a.rule = Object.assign({}, r, { user: a.user, account: a.account, revision: rev });
      return ok({ ok: true, account: a });
    }
    case "/api/settings": {
      if (method !== "POST") return bad(405, "Use POST.");
      if (body.workspace) {
        if (body.workspace.company !== undefined) m.rules.workspace.company = body.workspace.company;
        if (body.workspace.showNotice !== undefined) m.rules.workspace.showNotice = body.workspace.showNotice;
        if (body.workspace.catalog) {
          for (const c of body.workspace.catalog) if (/cmd\.exe$/i.test(c.path)) return bad(400, "That program cannot be offered in a workspace.");
          m.rules.workspace.catalog = body.workspace.catalog;
        }
      }
      if ((body.network || body.seats) && !isSuperRole) return bad(403, "Only the main administrator can do this.");
      if (body.network) { if (typeof body.network.visible !== "boolean") return bad(400, "Choose on or off."); m.live.network = body.network.visible; }
      if (body.seats) {
        const n = body.seats.max;
        if (!Number.isInteger(n) || n < 0 || n > 1000) return bad(400, "The number of people must be between 0 and 1000.");
        m.rules.seats = { max: n, exemptAdmins: body.seats.exemptAdmins !== false }; m.live.seats.max = n;
      }
      if (body.redirection) Object.assign(m.rules.redirection, body.redirection);
      if (body.limits) m.rules.apps = body.limits;
      if (body.browsers) Object.assign(m.rules.browsers, body.browsers);
      return ok({ ok: true });
    }
    case "/api/apps": return ok({ apps: [
      { id: "tally", name: "Tally Prime", sub: "C:\\Program Files\\TallyPrime", path: "C:\\Program Files\\TallyPrime\\tally.exe", ini: "TP", args: "" },
      { id: "excel", name: "Microsoft Excel", sub: "C:\\Program Files\\Microsoft Office", path: "C:\\Program Files\\Microsoft Office\\root\\Office16\\EXCEL.EXE", ini: "Ex", args: "" },
      { id: "chrome", name: "Google Chrome", sub: "C:\\Program Files\\Google\\Chrome", path: "C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe", ini: "Go", args: "--profile-directory=Default" },
      { id: "notepad", name: "Notepad", sub: "C:\\Windows\\System32", path: "C:\\Windows\\System32\\notepad.exe", ini: "No", args: "" },
      { id: "calc", name: "Calculator", sub: "C:\\Windows\\System32", path: "C:\\Windows\\System32\\calc.exe", ini: "Ca", args: "" }] });
    case "/api/browse": {
      const p = (q.get("path") || "").replace(/\\+$/, (x) => (/^[A-Z]:$/i.test(q.get("path").replace(/\\+$/, "")) ? "\\" : ""));
      const drives = [{ path: "C:\\", label: "Windows" }, { path: "D:\\", label: "Data" }];
      if (!p) return ok({ path: "", parent: null, drives, entries: [] });
      if (/windows/i.test(p)) return bad(403, "That folder cannot be offered.");
      const kids = FS[p]; if (!kids) return bad(404, "That folder was not found.");
      const parent = /^[A-Z]:\\$/.test(p) ? null : p.slice(0, p.lastIndexOf("\\")).replace(/^([A-Z]:)$/, "$1\\");
      return ok({ path: p, parent, drives, entries: kids.map((n) => ({ name: n, path: (p.endsWith("\\") ? p : p + "\\") + n })) });
    }
    case "/api/message": {   // 2.6 MSG: everyone, one person or one session; disconnected sessions are skipped (as MessageApi does)
      if (method !== "POST") return bad(405, "This request is not supported here.");
      const text = String(body.text || "").trim();
      if (!text) return bad(400, "Type a message first.");
      if (text.length > 300) return bad(400, "A message can be up to 300 characters.");
      const to = String(body.to || "all"), users = m.live.snapshot.users;
      const targets = to === "all" ? users : to.startsWith("user:") ? users.filter((u) => u.user.toLowerCase() === to.slice(5).toLowerCase()) : to.startsWith("session:") ? users.filter((u) => String(u.sessionId) === to.slice(8)) : null;
      if (!targets) return bad(400, "Say who the message is for: everyone, a person or a session.");
      const sent = targets.filter((u) => u.state !== "Disconnected").length, skipped = targets.length - sent;
      if (!targets.length) return bad(409, to === "all" ? "Nobody is signed in right now." : to.slice(to.indexOf(":") + 1) + " is not signed in right now. Refresh the page.");
      if (!sent) return bad(409, "nobody could see the message (disconnected). Nothing was sent.");
      m.messages = (m.messages || []).concat([{ to, text, sent }]);
      const summary = to === "all" ? "Message sent to " + (sent === 1 ? "1 person" : sent + " people") + (skipped ? ", " + skipped + " disconnected and skipped" : "") : "Message sent to " + targets[0].user;
      return ok({ ok: true, sent, skipped, total: targets.length, users: targets.filter((u) => u.state !== "Disconnected").map((u) => u.user), message: summary + "." });
    }
    case "/api/processes": {   // 2.9: memory by program
      if (verLess(m.version, "4.0")) return m.routes404 ? bad(404, "Not found.") : bad(409, "This server runs SI Remote " + m.version + ". Update it to 4.0 to use this.");
      const users = m.live.snapshot.users;
      const progs = {};
      users.forEach((u, i) => { for (const t0 of u.top || []) { const t = Object.assign({}, t0, { name: t0.name.replace(/\.exe$/i, "") }); const p = progs[t.name] || (progs[t.name] = { name: t.name, memMb: 0, count: 0, people: 0, users: [] }); p.memMb += t.memMb; p.count += 1; p.people += 1;
        p.users.push({ user: u.user, session: u.sessionId, state: u.state, memMb: t.memMb, count: 1, canClose: true, processes: [{ pid: 1000 + i, memMb: t.memMb }] }); } });
      return ok({ at: new Date().toISOString(), memTotalMb: 32768, memUsedMb: 13400, programsMb: 9000, programs: Object.values(progs).sort((a, b) => b.memMb - a.memMb),
        browsers: { chrome: { installed: true, version: "130.0.6723.92", rules: { HighEfficiencyModeEnabled: 1, MemorySaverModeSavings: 1, BackgroundModeEnabled: 0 } }, edge: { installed: true, version: "130.0", rules: { SleepingTabsEnabled: 1, SleepingTabsTimeout: 300, BackgroundModeEnabled: 0, StartupBoostEnabled: 0 } }, howToCheck: "Open the browser on this server and go to chrome://policy." } });
    }
    case "/api/history": {   // 2.9: browser history
      if (verLess(m.version, "4.0")) return m.routes404 ? bad(404, "Not found.") : bad(409, "This server runs SI Remote " + m.version + ". Update it to 4.0 to use this.");
      return ok(historyFixture(q, 90));
    }
    case "/api/process": {   // 2.9: close a program
      if (method !== "POST") return bad(405, "Not supported.");
      if (!body.name || !(body.session > 0)) return bad(400, "Choose a program of a person who is signed in.");
      return ok({ ok: true, closed: 1, freedMb: 420, message: "Closed " + body.name + ". About 420 MB freed." });
    }
    case "/api/power": {   // 2.6 ADMIN: what is pending (GET), shut down / restart / sign out / cancel (POST, super only)
      const pendingOf = () => (m.power && Date.now() <= Date.parse(m.power.at) + 2 * 60000 ? m.power : null);
      if (method === "GET") return ok({ ok: true, pending: pendingOf() });
      const action = String(body.action || "");
      if (action === "cancel") { if (!pendingOf()) return bad(409, "Nothing is set to happen."); const was = m.power; m.power = null; return ok({ ok: true, message: (({ restart: "Restart", shutdown: "Shut down" })[was.action] || "Sign everyone out") + " was called off.", pending: null }); }
      if (!["shutdown", "restart", "signout"].includes(action)) return bad(400, "Choose Shut down, Restart or Sign everyone out.");
      const minutes = Number(body.minutes || 0);
      if (!Number.isInteger(minutes) || minutes < 0 || minutes > 30) return bad(400, "Choose between 0 and 30 minutes.");
      const text = String(body.text || "").trim();
      if (text.length > 300) return bad(400, "A message can be up to 300 characters.");
      if (pendingOf()) return bad(409, "Something is already set. Cancel it first.");
      const at = new Date(Date.now() + minutes * 60000);
      const word = { restart: "Restart", shutdown: "Shut down", signout: "Sign everyone out" }[action];
      const clock = at.toLocaleTimeString("en-US", { hour: "numeric", minute: "2-digit" }).toLowerCase();
      m.power = minutes === 0 && action === "signout" ? null : { action, at: at.toISOString(), by: st.me.email, text, minutes };
      m.powerLog = (m.powerLog || []).concat([{ action, minutes, text }]);
      const n = m.live.snapshot.users.length;
      return ok({ ok: true, message: minutes === 0 ? (action === "signout" ? "Everyone is being signed out (" + n + " sessions)." : "The server " + (action === "restart" ? "restarts" : "shuts down") + " now.") : word + " at " + clock + ". " + n + " of " + n + " people saw the warning.", pending: m.power });
    }
    case "/api/accounts/bulk": {   // 2.6 ADMIN: Blocked on every non-admin person's rule (as AccountsApi.Bulk does), super only
      if (method !== "POST") return bad(405, "This request is not supported here.");
      const action = String(body.action || "");
      if (!["disable", "enable"].includes(action)) return bad(400, "Choose Disable all users or Enable all.");
      let changed = 0, admins = 0;
      for (const a of m.accounts) {
        if (a.isAdmin) { admins++; continue; }
        if (action === "disable") { if (!a.rule) { a.rule = { user: a.user, account: a.account, blocked: false, copyOut: null, pasteIn: null, apps: {}, mode: "full", style: "centre", tiles: [], openAtSignIn: "", folders: [], hours: { on: false, days: [true, true, true, true, true, true, false], from: "09:00", to: "19:00", warnMinutes: 10 }, pcs: { mode: "any", list: [] }, revision: 0 }; a.source = "policy"; } if (!a.rule.blocked) { a.rule.blocked = true; changed++; } }
        else if (a.rule && a.rule.blocked) { a.rule.blocked = false; changed++; }
      }
      const people = (k) => (k === 1 ? "1 person" : k + " people");
      const message = action === "disable"
        ? (changed === 0 ? "Nobody needed disabling." : people(changed) + " disabled. They are signed out now and cannot sign in until you enable them again.") + (admins ? " " + (admins === 1 ? "1 administrator" : admins + " administrators") + " left alone." : "")
        : (changed === 0 ? "Nobody was disabled." : people(changed) + " enabled. They can sign in again.");
      return ok({ ok: true, action, changed, admins, unknown: 0, total: m.accounts.length, message });
    }
    case "/api/session": {
      if (method !== "POST") return bad(405, "Use POST.");
      const who = body.user;
      if (body.action === "message") { if (!body.text) return bad(400, "Write a message first."); return ok({ ok: true, message: "Message sent to " + who + "." }); }
      if (body.action === "disconnect") return ok({ ok: true, message: who + " was disconnected." });
      if (body.action === "signout") return ok({ ok: true, message: who + " gets a 60-second warning, then is signed out." });
      if (body.action === "signoff") { m.sec.direct = m.sec.direct.filter((x) => x.user !== who); return ok({ ok: true, message: who + " was signed off." }); }
      return bad(400, "Unknown action.");
    }
    case "/api/security": {
      const s = m.sec;
      if (method === "POST") {
        switch (body.action) {
          case "close": {
            const steps = [{ ok: true, text: "The SI Remote link is running" }, { ok: true, text: "A test connection through the link worked" }, { ok: true, text: "Emergency access is ready. It works without the link." }];
            if (body.test === false) { s.mode = "closed"; s.pendingUntil = null; return ok(Object.assign({ ok: true }, secView(m))); }
            if (s.failClose === "http") { steps[1] = { ok: false, text: "The test connection did not work" }; return { code: 409, body: { ok: false, steps: steps.slice(0, 2), error: "Remote Desktop was left open because the test connection did not work." } }; }
            if (s.failClose === "ok") { steps[1] = { ok: false, text: "The test connection did not work" }; return ok({ ok: false, steps: steps.slice(0, 2), error: "Remote Desktop was left open because the test connection did not work." }); }
            s.mode = "closed"; s.pendingUntil = new Date(Date.now() + 5 * MIN).toISOString();
            return ok(Object.assign({ ok: true, steps }, secView(m)));
          }
          case "keep": s.pendingUntil = null; return ok(Object.assign({ ok: true }, secView(m)));
          case "reopen": s.mode = "open"; s.pendingUntil = null; s.allowFrom = []; return ok(Object.assign({ ok: true }, secView(m)));
          case "allowlist": {
            if (!Array.isArray(body.addresses) || !body.addresses.length) return bad(400, "Add at least one address.");
            s.mode = "allowlist"; s.allowFrom = body.addresses.slice(); s.pendingUntil = null; return ok(Object.assign({ ok: true }, secView(m)));
          }
          case "emergency":
            if (body.on) { if (!/^\d+\.\d+\.\d+\.\d+$/.test(body.address || "")) return bad(400, "Enter a public address."); s.emergency = { on: true, until: new Date(Date.now() + (body.minutes || 30) * MIN).toISOString(), address: body.address }; }
            else s.emergency = { on: false, until: null, address: "" };
            return ok(Object.assign({ ok: true }, secView(m)));
          case "check": s.ruleChecked = iso(0); return ok({ ok: true, inEffect: true, checkedAt: s.ruleChecked });
          case "restart-link": return ok({ ok: true });
          case "settings":
            for (const k of ["testBeforeClosing", "watchdog", "autoBlock"]) if (typeof body[k] === "boolean") s[k] = body[k];
            if (body.mail) Object.assign(s.mail, body.mail);
            return ok(Object.assign({ ok: true }, secView(m)));
          case "bruteSave": {
            if (!isSuperRole) return bad(403, "Only the main administrator can do this.");
            if (verLess(m.version, "2.3")) return bad(400, "Unknown action.");
            const b = body.brute; if (!b || typeof b !== "object") return bad(400, "Send the settings.");
            for (const k in BRUTE_RANGES) if (b[k] !== undefined && (!Number.isInteger(b[k]) || b[k] < BRUTE_RANGES[k][0] || b[k] > BRUTE_RANGES[k][1])) return bad(400, k + " must be between " + BRUTE_RANGES[k][0] + " and " + BRUTE_RANGES[k][1] + ".");
            for (const k in BRUTE_RANGES) if (b[k] !== undefined) m.brute[k] = b[k];
            for (const k of ["on", "lockAccount", "unknownOn", "foreignBlock"]) if (typeof b[k] === "boolean") m.brute[k] = b[k];
            return ok(Object.assign({ ok: true }, secView(m)));
          }
          case "bruteUnblock": {
            if (!isSuperRole) return bad(403, "Only the main administrator can do this.");
            const x = m.brutePcs.find((p) => p.id === body.id); if (!x) return bad(404, "That PC is not on the list.");
            x.state = "ok"; x.until = null; x.failures = 0; x.permanent = false; x.names = []; x.adminBlocked = false;
            return ok(Object.assign({ ok: true }, secView(m)));
          }
          case "bruteException": {   // 2.9
            if (!isSuperRole) return bad(403, "Only the main administrator can do this.");
            m.bruteExc = m.bruteExc || [];
            if (body.remove === true) { const n = m.bruteExc.length; m.bruteExc = m.bruteExc.filter((x) => x.addr !== body.addr); if (n === m.bruteExc.length) return bad(400, "That address is not on the list any more. Reload the page."); }
            else { if (!/^\d{1,3}(\.\d{1,3}){3}$/.test(String(body.addr || ""))) return bad(400, "Type an internet address like 88.214.25.124."); m.bruteExc.push({ addr: body.addr, at: iso(0), by: st.me.email }); }
            return ok(Object.assign({ ok: true }, secView(m)));
          }
          case "bruteBlock": {   // 2.4: a PC (never an address) blocked by hand
            if (!isSuperRole) return bad(403, "Only the main administrator can do this.");
            if (typeof body.id !== "string" || !body.id) return bad(400, "Say which PC to block.");
            if (/^addr:/.test(body.id)) return bad(400, "Addresses are blocked on the list of blocked addresses, not here.");
            const x = m.brutePcs.find((p) => p.id === body.id); if (!x) return bad(400, "That is not a PC on the list.");
            x.state = "blocked"; x.until = null; x.permanent = false; x.adminBlocked = true;
            return ok(Object.assign({ ok: true }, secView(m)));
          }
          case "singleSave": {   // 2.4.2: one session per person
            if (!isSuperRole) return bad(403, "Only the main administrator can do this.");
            if (verLess(m.version, "2.4.2")) return bad(400, "Unknown action.");
            const x = body.single; if (!x || typeof x !== "object") return bad(400, "Send the settings as \"single\".");
            for (const k of ["on", "takeover"]) if (typeof x[k] === "boolean") m.single[k] = x[k];
            m.single.applied = m.single.on && !m.singleRefused;
            return ok({ ok: true, single: Object.assign({}, m.single) });
          }
          case "block": case "unblock": {
            let o = s.offenders.find((x) => x.ip === body.ip);
            if (!o) { o = { ip: body.ip, tried: [], n: 0, last: iso(0), blocked: false }; s.offenders.push(o); }
            o.blocked = body.action === "block"; return ok(Object.assign({ ok: true }, secView(m)));
          }
          default: return bad(400, "Unknown action.");
        }
      }
      return ok(secView(m));
    }
    case "/api/winusers": return ok(Object.assign(wuOut(m), { canManage: isSuperRole }));
    case "/api/winuser": {
      if (method !== "POST") return bad(405, "Use POST.");
      const w = m.wu, name = String(body.name || "").trim();
      const find = () => w.users.find((x) => x.name.toLowerCase() === name.toLowerCase());
      const pwOf = () => {
        if (body.generate) return { pw: GEN_PW, gen: true };
        if (typeof body.password !== "string" || !body.password) return { err: bad(400, "Type a password, or let SI Remote make one.") };
        if (body.password.length < m.pol.minLength) return { err: bad(400, "That password is shorter than the password rules allow. Rules: at least " + m.pol.minLength + " characters.") };
        return { pw: body.password };
      };
      const done = (message, u, gen) => ok(Object.assign({ ok: true, message }, gen ? { generatedPassword: GEN_PW } : {}, u ? { user: u } : {}));
      switch (body.action) {
        case "create": {
          if (!name || name.length > 20 || WU_BAD.test(name)) return bad(400, "That user name is not allowed. Use 1 to 20 letters or numbers.");
          if (find()) return bad(409, "A Windows user called " + name + " already exists.");
          const pw = pwOf(); if (pw.err) return pw.err;
          const u = { name, account: m.computer + "\\" + name, fullName: body.fullName || "", comment: body.comment || "", enabled: true, locked: false, mustChange: !!body.mustChange, cannotChange: !!body.cannotChange,
            neverExpires: !!body.neverExpires, expired: false, lastLogon: null, admin: false, rdp: body.rdp !== false, builtin: false, signedIn: false };
          w.users.push(u); w.users.sort((a, b) => a.name.localeCompare(b.name));
          const dn = done(name + " was created.", u, pw.gen);
          if (/warnme/i.test(name)) { dn.body.warning = name + " was created, but could not be added to the group \"Remote Desktop Users\", so " + name + " cannot sign in with Remote Desktop yet."; dn.body.message += " " + dn.body.warning; }
          return dn;
        }
        case "update": {
          const u = find(); if (!u) return bad(404, "There is no Windows user called " + name + ".");
          for (const k of ["fullName", "comment", "rdp", "neverExpires", "mustChange", "cannotChange"]) if (body[k] !== undefined) u[k] = body[k];
          return done(name + " was updated.", u);
        }
        case "reset": {
          const u = find(); if (!u) return bad(404, "There is no Windows user called " + name + ".");
          if (u.signedIn || u.admin || u.builtin) return bad(400, "The password of " + name + " cannot be changed here, so nobody gets locked out.");
          const pw = pwOf(); if (pw.err) return pw.err;
          u.locked = false; u.mustChange = body.mustChange === undefined ? u.mustChange : !!body.mustChange;
          return done("The password of " + name + " was changed.", u, pw.gen);
        }
        case "enable": case "disable": case "unlock": {
          const u = find(); if (!u) return bad(404, "There is no Windows user called " + name + ".");
          if (body.action === "disable") { if (u.admin || u.builtin || u.signedIn) return bad(400, "Administrators cannot be disabled here, so nobody gets locked out."); u.enabled = false; }
          else if (body.action === "enable") u.enabled = true; else u.locked = false;
          return done(name + (body.action === "unlock" ? " was unlocked." : body.action === "enable" ? " was enabled." : " was disabled."), u);
        }
        case "delete": {
          const u = find(); if (!u) return bad(404, "There is no Windows user called " + name + ".");
          if (u.admin || u.builtin) return bad(400, "Administrators cannot be deleted here, so nobody gets locked out.");
          if (u.signedIn) return bad(400, "Someone who is signed in now cannot be deleted. Sign them off first.");
          w.users = w.users.filter((x) => x !== u);
          return done(name + " was deleted. Their profile folder was left on the disk.");
        }
        case "domainlogin": {
          if (w.mode !== "member") return bad(400, "This server is not a member of a domain.");
          if (!/\\|@/.test(String(body.account || "")) || !body.password) return bad(400, "Enter the account as DOMAIN\\name and its password.");
          if (body.password === "wrong") return bad(400, "Windows did not accept that domain login.");
          w.domainLogin = { needed: true, configured: true, account: body.account }; w.domainPassword = body.password;
          return done("The domain login was saved.");
        }
        case "domainlogin-clear": w.domainLogin = { needed: w.mode === "member", configured: false, account: "" }; w.domainPassword = ""; return done("The domain login was forgotten.");
        default: return bad(400, "Unknown action.");
      }
    }
    case "/api/passpolicy": {
      const out = () => Object.assign({}, m.pol, { editable: isSuperRole && m.pol.source === "local" });
      if (method === "POST") {
        if (m.pol.source !== "local") return bad(400, "This server takes its password rules from the domain. Change them in Group Policy.");
        const b2 = Object.assign({}, m.pol, body);
        const rng = { minLength: [0, 20], maxAgeDays: [0, 999], minAgeDays: [0, 998], history: [0, 24], lockoutAttempts: [0, 999], lockoutMinutes: [1, 99999], resetCounterMinutes: [1, 99999] };
        for (const k in rng) if (body[k] !== undefined && (!Number.isInteger(body[k]) || body[k] < rng[k][0] || body[k] > rng[k][1])) return bad(400, k + " must be between " + rng[k][0] + " and " + rng[k][1] + ".");
        if (b2.maxAgeDays > 0 && b2.minAgeDays > b2.maxAgeDays) return bad(400, "The minimum age cannot be longer than the maximum age.");
        if (b2.resetCounterMinutes > b2.lockoutMinutes) return bad(400, "The counting time cannot be longer than the lockout time.");
        if (body.rdpPrompt) { if (body.rdpPrompt.alwaysPrompt !== false) return bad(400, "Only switching this off is possible."); if (m.pol.rdpPrompt.forcedBy !== "policy") m.pol.rdpPrompt = { alwaysPrompt: false, forcedBy: "" }; }
        for (const k in rng) if (body[k] !== undefined) m.pol[k] = body[k];
        if (typeof body.complexity === "boolean") m.pol.complexity = body.complexity;
      }
      return ok(out());
    }
    case "/api/backup": {
      const b = m.bk;
      if (method !== "POST") return ok(backupView(m));
      const find = () => b.jobs.find((x) => x.id === body.id);
      const check = (j) => {
        if (!j || typeof j.name !== "string" || j.name.trim().length < 1 || j.name.length > 40) return "Give the backup a name of up to 40 letters.";
        if (!Array.isArray(j.sources) || !j.sources.length) return "Choose at least one folder or database to back up.";
        for (const x of j.sources) if (x.type === "sql" && !/^[A-Za-z0-9_\- ]{1,64}$/.test(x.database || "")) return "That database name is not allowed.";
        if (!Number.isInteger(j.keep) || j.keep < 1 || j.keep > 90) return "Keep between 1 and 90 copies.";
        if (!/^\d\d:\d\d$/.test(j.time || "")) return "Choose the time of day.";
        if (!Array.isArray(j.days) || !j.days.some(Boolean)) return "Choose at least one day.";
        const d = j.dest || {};
        if (d.type === "folder" && !d.path) return "Enter the folder to copy to.";
        if (d.type === "ftp" && !d.host) return "Enter the FTP server.";
        if (d.type === "s3" && (!d.endpoint || !d.bucket)) return "Enter the service address and the bucket.";
        if (!["folder", "ftp", "s3"].includes(d.type)) return "Choose where the copies go.";
        return "";
      };
      switch (body.action) {
        case "save": {
          const j = body.job, prev = body.id ? find() : null;
          if (body.id && !prev) return bad(404, "That backup was not found.");
          const e = check(j); if (e) return bad(400, e);
          const sec = body.id ? (b.secrets[body.id] || {}) : {};
          if (j.encrypt && !sec.passphrase && !(j.passphrase && j.passphrase.length >= 8)) return bad(400, "The password for the backup files needs at least 8 characters.");
          if (!prev && b.jobs.length >= 20) return bad(400, "Up to 20 backups can be set up.");
          const id = prev ? prev.id : "j" + (++b.n);
          const clean = JSON.parse(JSON.stringify(j)); delete clean.passphrase; delete clean.lastRun; delete clean.hasPassphrase; if (clean.dest) { delete clean.dest.secret; delete clean.dest.hasSecret; delete clean.dest.clear; }
          clean.id = id;
          b.secrets[id] = { secret: j.dest && j.dest.clear ? "" : (j.dest && j.dest.secret) || sec.secret || "", passphrase: j.passphrase || sec.passphrase || "" };
          if (prev) b.jobs[b.jobs.indexOf(prev)] = clean; else b.jobs.push(clean);
          return ok({ ok: true, job: backupJobOut(m, clean) });
        }
        case "delete": { const j = find(); if (!j) return bad(404, "That backup was not found."); b.jobs = b.jobs.filter((x) => x !== j); delete b.secrets[j.id]; return ok({ ok: true }); }
        case "run": {
          const j = find(); if (!j) return bad(404, "That backup was not found.");
          if (b.running) return bad(409, "A backup is already running.");
          b.running = { jobId: j.id, startedAt: iso(0), step: "Starting…", percent: 0 }; return ok({ ok: true });
        }
        case "cancel": b.running = null; return ok({ ok: true });
        case "test": {
          const j = body.job || find(); if (!j) return bad(404, "That backup was not found.");
          const d = j.dest || {};
          if (JSON.stringify(d).includes("unreachable")) return ok({ ok: false, message: "The destination did not answer. Check the name and the network." });
          return ok({ ok: true, message: "The destination works." });
        }
        default: return bad(400, "Unknown action.");
      }
    }
    default: return bad(404, "Not found.");
  }
}

/* ─────────────────────────────── the cloud service ─────────────────────────────── */
function listRow(st, s, superAdmin) {
  const d = st.detail[s.sub] || { pcs: [], admins: [] };
  const o = JSON.parse(JSON.stringify(s));
  if (!superAdmin) { delete o.hostname; delete o.ip; delete o.port; }
  delete o.account;
  Object.assign(o, withAccount(s));   // 2.5
  return Object.assign(o, { pcs: d.pcs.filter((p) => p.status === "active").length, blockedPcs: d.pcs.filter((p) => p.status === "blocked").length, admins: d.admins.length });
}

function api(st, method, p, q, body, headers, mock) {
  const err = (code, error, extra) => ({ code, body: Object.assign({ error }, extra || {}) });
  const ok = (b) => ({ code: 200, body: b });
  if (method !== "GET") {
    if (headers["x-siremote"] !== "1") return err(403, "Cross-site request blocked.");
    if (headers.origin !== "http://" + headers.host) return err(403, "Cross-site request blocked.");
  }
  // failNext: { prefix, code, error, exact?, method? } — the next matching request fails once (method limits it, so a background poll cannot use it up)
  if (st.failNext && (!st.failNext.method || st.failNext.method === method) && (st.failNext.exact ? p === st.failNext.prefix : p.startsWith(st.failNext.prefix))) { const f = st.failNext; st.failNext = null; return err(f.code, f.error); }
  if (method === "POST") st.calls.push({ path: p, body });
  if (method === "DELETE") st.calls.push({ path: p, method: "DELETE" });
  if (method === "GET") st.gets.push(p);          // every cloud-service read, by path (the server detail and monitor reads are in st.reads too)
  let m;
  if (p === "/me") return ok(st.me);
  { const o = orgsApi(st, method, p, body, listRow); if (o) return o; }   // 2.8 (mock-orgs.mjs)
  const isSup = st.me.role === "super";
  // 2.4: a device locked to one server (me.only) is answered for that server alone, like the cloud service does
  const only = typeof st.me.only === "string" && /^[a-z][a-z0-9-]{1,29}$/.test(st.me.only) ? st.me.only : null;   // the service only ever stores a real server name
  if (only && (p === "/pending" || p === "/setups" || p === "/audit" || p === "/import-legacy")) return err(403, "This device is set up for one server only.");
  if (only && (m = p.match(/^\/server\/([^/]+)/)) && m[1] !== only) return err(404, "Server not found.");
  if (p === "/servers") return ok(Object.values(st.subs).filter((s) => (isSup || (st.assigned || Object.keys(st.subs)).includes(s.sub)) && (!only || s.sub === only)).map((s) => listRow(st, s, isSup)));
  // 2.6 ADMIN: the servers grouped by client, and one action for every server of a client (fanned out to each monitor, answered per server)
  if (p === "/clients") {
    const rows = Object.values(st.subs).filter((s) => (isSup || (st.assigned || Object.keys(st.subs)).includes(s.sub)) && (!only || s.sub === only));
    const groups = new Map();
    for (const s of rows) {
      const key = (s.account && s.account.client) || "";
      if (!groups.has(key)) groups.set(key, { client: key || null, servers: [], labels: [], pcs: 0, renewsOn: null, daysToRenewal: null });
      const g = groups.get(key), a = withAccount(s), d = st.detail[s.sub] || { pcs: [] };
      g.servers.push(s.sub); g.labels.push(s.label); g.pcs += d.pcs.filter((x) => x.status === "active").length;
      if (g.daysToRenewal === null || a.daysToRenewal < g.daysToRenewal) { g.daysToRenewal = a.daysToRenewal; g.renewsOn = a.renewsOn; }
    }
    return ok([...groups.values()].sort((x, y) => (x.client === null) - (y.client === null) || String(x.client).localeCompare(String(y.client), undefined, { sensitivity: "base" })));
  }
  if ((m = p.match(/^\/client\/([^/]+)\/bulk$/)) && method === "POST") {
    if (!isSup) return err(403, "Only super-admins can do this.");
    const name = decodeURIComponent(m[1]);
    const servers = Object.values(st.subs).filter((s) => s.account && s.account.client === name);
    if (!servers.length) return err(404, "That client is not on the list.");
    const action = String(body.action || "");
    if (!["disable", "enable", "message"].includes(action)) return err(400, "Choose Disable all users, Enable all or Message.");
    const text = String(body.text || "").trim();
    if (action === "message" && !text) return err(400, "Type a message first.");
    if (text.length > 300) return err(400, "A message can be up to 300 characters.");
    const results = servers.map((s) => {
      const row = { sub: s.sub, label: s.label, ok: false }, mon = st.monitors[s.sub];
      if (!mon || s.legacy) { row.error = "This server has no usage monitor installed."; return row; }
      if (st.down.has(s.sub)) { row.error = "The server did not answer in time. It may be switched off, offline or busy. Try again in a moment."; return row; }
      const r = monitorRoute(st, mon, action === "message" ? "/api/message" : "/api/accounts/bulk", "POST", new URLSearchParams(""), action === "message" ? { to: "all", text } : { action, scope: "all" });
      st.calls.push({ sub: s.sub, path: action === "message" ? "/api/message" : "/api/accounts/bulk", body: action === "message" ? { to: "all", text } : { action, scope: "all" }, via: "client" });
      if (r.code === 200) { row.ok = true; row.message = r.body.message || "Done."; } else row.error = r.body.error;
      return row;
    });
    st.audit.unshift({ at: Date.now(), actor: st.me.email, sub: null, action: action === "message" ? "Message sent to a client's servers" : action === "disable" ? "All users disabled for a client" : "All users enabled for a client", detail: name });
    return ok({ client: name, action, results, done: results.filter((r) => r.ok).length, total: servers.length });
  }
  if (p === "/pending") return isSup ? ok(st.pending) : err(403, "Only super-admins can do this.");
  if (p === "/setups") return isSup ? ok(st.setups) : err(403, "Only super-admins can do this.");
  if (p === "/audit") return isSup ? ok(st.audit) : err(403, "Only super-admins can do this.");
  // 2.9: the permission history, care requests and remote help
  if (p === "/permissions" && method === "GET") {
    if (!isSup) return err(403, "Only super-admins can see the permission history.");
    const sp = new URLSearchParams(q || ""), qq = (sp.get("q") || "").toLowerCase(), act = sp.get("action") || "";
    const list = st.perms.filter((x) => (!act || x.action === act) && (!qq || (x.subject + " " + x.scope + " " + x.actor).toLowerCase().includes(qq)));
    return ok({ total: list.length, page: 0, pages: 1, pageSize: 50, items: list });
  }
  if (p === "/care" && method === "GET") {
    const sp = new URLSearchParams(q || ""), status = sp.get("status") || "", fw = sp.get("forwarded") === "1", org = sp.get("org") || "";
    const vis = st.care.filter((c) => isSup || (st.assigned || []).includes(c.sub) || (org && c.orgId === org));
    const list = vis.filter((c) => (status === "active" ? c.status !== "closed" : !status || c.status === status) && (!fw || c.forwarded) && (!org || c.orgId === org))
      .map((c) => Object.assign({}, c, { canAssist: true, canForward: !isSup }));
    return ok({ total: list.length, page: 0, pages: 1, pageSize: 30, counts: { open: vis.filter((c) => c.status === "open").length, answered: vis.filter((c) => c.status === "answered").length, forwarded: vis.filter((c) => c.forwarded && c.status !== "closed").length }, items: list });
  }
  if ((m = p.match(/^\/care\/([0-9a-f]{16})$/)) && method === "POST") {
    const c = st.care.find((x) => x.id === m[1]); if (!c) return err(404, "That request was not found.");
    if (body.action === "reply") { if (!body.text) return err(400, "Write the answer."); c.status = "answered"; c.reply = body.text; c.repliedBy = st.me.email; }
    else if (body.action === "close") c.status = "closed";
    else if (body.action === "reopen") c.status = "open";
    else if (body.action === "forward") { if (isSup) return err(400, "Solution Infotech already sees every request."); c.forwarded = true; c.forwardedBy = st.me.email; }
    else return err(400, "Choose reply, close, reopen or forward.");
    return ok({ ok: true, request: c });
  }
  if (p === "/assist" && method === "POST") {
    const id = "a".repeat(15) + String(st.assists.length);
    st.assists.push({ id, sub: body.sub, pc: body.pc, control: false, wantControl: !!body.control, status: "asking", seq: 0 });
    return ok({ ok: true, id });
  }
  if ((m = p.match(/^\/assist\/([0-9a-f]{16})(\/frame|\/input|\/stop)?$/))) {
    const a = st.assists.find((x) => x.id === m[1]); if (!a) return err(404, "That session was not found.");
    if (!m[2] && method === "GET") return ok({ id: a.id, status: a.status, control: a.control, wantControl: a.wantControl, seq: a.seq, w: 1920, h: 1080, pc: "PC", endReason: a.endReason || "" });
    if (m[2] === "/frame") return a.status === "live" && a.seq > Number(new URLSearchParams(q || "").get("after") || -1)
      ? { code: 200, raw: TINY_JPEG, type: "image/jpeg", headers: { "X-Seq": String(a.seq) } } : { code: 204, raw: Buffer.alloc(0), type: "text/plain", headers: { "X-Seq": String(a.seq) } };
    if (m[2] === "/input") { if (!a.control) return err(403, "The person allowed watching only."); a.input = (a.input || []).concat(body.events || []); return ok({ ok: true, queued: (body.events || []).length }); }
    if (m[2] === "/stop") { a.status = "ended"; a.endReason = "Stopped"; return ok({ ok: true }); }
  }
  if (p === "/logout" && method === "POST") return ok({ ok: true });
  if (p === "/import-legacy" && method === "POST") return ok({ added: 1 });
  if (p === "/devices") return ok(isSup && q.includes("all=1") ? st.devices : st.devices.filter((d) => d.email === st.me.email));
  if (p === "/releases" || p.startsWith("/releases/")) return releasesApi(st, method, p, body);   // 2.4 (package B)
  if (p === "/pair/new" && method === "POST") {
    if (body.sub && !st.subs[body.sub]) return err(404, "That server is not on the list.");
    if (Array.isArray(body.subs)) { if (body.subs.some((x) => !st.subs[x])) return err(404, "That server is not on the list."); if (body.subs.length === 1) body.sub = body.subs[0]; }   // 2.9
    const list = Array.isArray(body.subs) && body.subs.length > 1 ? body.subs.slice() : null;
    return ok({ code: "K7QX-29MD", expiresIn: 900, email: body.email || st.me.email, only: list ? null : body.sub || null, onlyList: list });
  }
  if ((m = p.match(/^\/devices\/([0-9a-f]+)\/revoke$/)) && method === "POST") { st.devices = st.devices.filter((d) => d.id !== m[1]); return ok({ ok: true }); }
  if ((m = p.match(/^\/setups\/([A-Za-z0-9-]+)\/discard$/)) && method === "POST") { st.setups = st.setups.filter((x) => x.id !== m[1]); return ok({ ok: true, problems: [] }); }
  if ((m = p.match(/^\/approve\/([A-Za-z0-9-]+)$/))) {
    const r = st.pending.find((x) => x.id === m[1]);
    if (!r) return err(404, "That request has expired.");
    if (method === "GET") return ok({ id: r.id, status: "pending", label: r.label, computer: r.computer, ip: r.ip, port: 3389, name: r.name, monitor: true, created: r.created, triesLeft: st.triesLeft ?? 5, approvedBy: null, hostname: null, error: null });
    if (body.action === "reject") { st.pending = st.pending.filter((x) => x.id !== r.id); return ok({ ok: true, status: "rejected" }); }
    if (body.serviceStart && !/^\d{4}-\d{2}-\d{2}$/.test(String(body.serviceStart))) return err(400, "Enter the start date as YYYY-MM-DD.");   // 2.5
    if (body.billingMonths !== undefined && body.billingMonths !== "" && body.billingMonths !== null && ![1, 2, 3, 4, 6, 9, 12].includes(Number(body.billingMonths))) return err(400, "Choose a billing cycle of 1, 2, 3, 4, 6, 9 or 12 months.");
    if (String(body.code || "").replace(/\s/g, "") !== "123456") { st.triesLeft = (st.triesLeft ?? 5) - 1; return err(403, "That code does not match the one on the server screen.", { triesLeft: st.triesLeft }); }
    st.approved = (st.approved || []).concat([{ id: r.id, client: body.client, serviceStart: body.serviceStart, billingMonths: body.billingMonths }]);
    st.pending = st.pending.filter((x) => x.id !== r.id);
    return ok({ ok: true, status: "approved", hostname: "branch2.example-rdp.test" });
  }
  if ((m = p.match(/^\/server\/([a-z0-9-]+)(\/.*)?$/))) {
    const sub = m[1], rest = m[2] || "";
    const s = st.subs[sub]; if (!s) return err(404, "Server not found.");
    if (st.me.role !== "super" && !(st.assigned || Object.keys(st.subs)).includes(sub)) return err(403, "You are not an admin of this server.");
    const d = st.detail[sub];
    const sup = st.me.role === "super";
    if (rest === "" && method === "GET") st.reads.push({ sub, path: "(detail)", q, at: Date.now() });
    if (rest === "" && method === "GET") return ok({ server: Object.assign(listRow(st, s, sup), { enrollKey: d.enrollKey, allowRemember: s.allowRemember !== false }), role: st.me.role, admins: d.admins, pcs: d.pcs, audit: d.audit });
    if (rest === "/wake" && method === "POST") return ok({ ok: true });
    if (rest === "/link-check" && method === "POST") {
      if (body.probe === true) {   // 2.4.2: "Check from outside" (a TCP probe of a direct server from the service)
        if (!s.link || s.link.mode !== "direct") return err(409, "This server uses the hosted link; there is no port to check.");
        st.probes.push({ sub, at: Date.now() });
        const host = s.link.host || "203.0.113.10", port = s.link.port || 443;
        if (mock.probeFail) return ok({ ok: true, reachable: false, ms: 5002, host, port, text: "Not reachable: nothing answered on " + host + " port " + port + " within 5 seconds. Allow TCP " + port + " at your hosting provider or router." });
        return ok({ ok: true, reachable: true, ms: 48, host, port, text: "Reachable from the internet." });
      }
      if (mock.linkFail) return ok({ ok: false, steps: [{ ok: true, text: "The SI Remote link is connected (2 connections)" }, { ok: false, text: "The address of this server is missing" }] });
      return ok({ ok: true, steps: [{ ok: true, text: "The SI Remote link is connected (2 connections)" }, { ok: true, text: "The address of this server is in place" }, { ok: true, text: "The sign-in rules are in place" }] });
    }
    if (rest === "/link" && method === "POST") {
      if (!sup) return err(403, "Only the main administrator can do this.");
      if (body.host !== undefined && body.host !== null && !/^[A-Za-z0-9.:\[\]-]{1,253}$/.test(String(body.host).trim()) && String(body.host).trim() !== "") return err(400, "That name or address is not valid.");
      if (body.port !== undefined && (!Number.isInteger(body.port) || body.port < 1 || body.port > 65535)) return err(400, "Enter a port between 1 and 65535.");
      const l = s.link; if (!l) return err(409, "This server runs SI Remote " + s.version + ". Update it to 2.0 to use this.");
      if (body.host !== undefined) { const hh = body.host ? String(body.host).trim() : ""; l.hostCustom = hh || false; l.host = hh || "203.0.113.10"; }
      if (body.port !== undefined) l.port = body.port;
      return ok({ ok: true, link: l });
    }
    if (rest === "/link-mode" && method === "POST") {
      if (!sup) return err(403, "Only the main administrator can do this.");
      const l = s.link; if (!l || st.monitors[sub].version < "2.0") return err(409, "This server runs SI Remote " + s.version + ". Update it to 2.0 to use this.");
      if (!["direct", "tunnel"].includes(body.mode)) return err(400, "Choose Direct or the hosted link.");
      if (mock.switchFail && body.mode === "tunnel") return err(502, "The hosted link could not be set up just now. Nothing was changed. Try again in a few minutes.");
      if (body.mode === "direct") { Object.assign(l, { mode: "direct", host: l.hostCustom || "203.0.113.10", port: l.port || 443, serverFp: "ab12cd34".repeat(8) }); }
      else Object.assign(l, { mode: "tunnel", host: null, port: null });
      return ok({ ok: true, link: l, problems: mock.switchProblems || [] });
    }
    if (rest === "/pcs/batch" && method === "POST") {
      const ids = body.ids; if (!Array.isArray(ids) || !ids.length) return err(400, "Choose at least one PC.");
      if (ids.length > 300) return err(400, "Too many PCs at once.");
      if (body.action === "remove" && ids.length > 30) return err(400, "Remove at most 30 PCs at a time.");
      let n = 0;
      for (const id of ids) {
        const pcx = d.pcs.find((x) => x.id === id); if (!pcx) continue; n++;
        if (body.action === "block") { pcx.status = "blocked"; pcx.changedBy = st.me.email; }
        else if (body.action === "unblock") { pcx.status = "active"; pcx.changedBy = st.me.email; }
        else if (body.action === "usb") { if (!["allow", "ro", "block"].includes(body.mode)) return err(400, "Choose Allow, Read only or Block."); pcx.usb = body.mode; pcx.usbAt = Date.now(); }
        else if (body.action === "hotkey") { const hk = mockHotkey(body.hotkey); if (!hk) return err(400, HOTKEY_BAD); pcx.hotkey = hk; }
        else if (body.action === "remove") d.pcs = d.pcs.filter((x) => x.id !== id);
        else return err(400, "Unknown action.");
      }
      return ok({ ok: true, changed: n });
    }
    if ((m = rest.match(/^\/pc\/([0-9a-f]{24})\/hotkey$/)) && method === "POST") {
      const pcx = d.pcs.find((x) => x.id === m[1]); if (!pcx) return err(404, "PC not found.");
      const hk = mockHotkey(body.hotkey); if (!hk) return err(400, HOTKEY_BAD);
      pcx.hotkey = hk; d.audit.unshift({ at: Date.now(), actor: st.me.email, action: "Hotkey set", detail: "Hotkey of PC " + pcx.pc + " set to " + hk });
      return ok({ ok: true, hotkey: hk });
    }
    if (rest === "/key/rotate" && method === "POST") { d.enrollKey = "SIR-NEW1-NEW2-NEW3-NEW4-NEW5"; return ok({ enrollKey: d.enrollKey }); }
    if (rest === "/key/email" && method === "POST") return ok({ ok: true });
    if (rest === "/admins" && method === "POST") {
      const email = String(body.email || "").trim().toLowerCase();
      if (!/^[^@\s]+@[^@\s]+\.[^@\s]+$/.test(email)) return err(400, "Enter a valid email address.");
      d.admins.push({ email, addedBy: st.me.email, addedAt: Date.now() });
      return ok({ ok: true, mailed: mock.mailFails ? false : body.sendKey ? true : null });
    }
    if ((m = rest.match(/^\/admins\/(.+)$/)) && method === "DELETE") { const e = decodeURIComponent(m[1]); d.admins = d.admins.filter((a) => a.email !== e); return ok({ ok: true }); }
    if ((m = rest.match(/^\/pc\/([0-9a-f]{24})\/alias$/)) && method === "POST") { const pc = d.pcs.find((x) => x.id === m[1]); if (!pc) return err(404, "PC not found."); pc.alias = String(body.alias || "").trim() || null; return ok({ ok: true, alias: pc.alias }); }   // 2.9
    if (rest === "/committed" && method === "POST") { if (!isSup) return err(403, "Only super-admins can do this."); s.committed = Number(body.users) || 0; return ok({ ok: true, committed: s.committed }); }   // 2.9
    if (rest === "/pc-options" && method === "POST") { if (typeof body.allowRemember !== "boolean") return err(400, "Choose on or off."); s.allowRemember = body.allowRemember; return ok({ ok: true }); }
    if (rest === "/apps" && method === "GET") {   // 2.6 RAPP: the service's copy of the published apps (what the PCs receive)
      const mm = st.monitors[sub], ra = mm && mm.rapp;
      return ok({ apps: ra ? ra.apps.map((a) => ({ id: a.id, name: a.name, exe: a.exe, args: a.args, icon: a.icon, rev: a.rev })) : [], rev: ra ? ra.rev : 0 });
    }
    if (rest === "/branding") {   // 2.3: the sign-in screen of the PCs (same checks as the cloud service)
      const b = st.brand[sub] || (st.brand[sub] = { name: null, color: null, welcome: null, logo: null, rev: 0 });
      const view = () => ({ name: b.name || s.label, color: b.color || "#1F4E9C", welcome: b.welcome || "Sign in to continue", logo: b.logo || null, rev: b.rev, custom: !!(b.name || b.color || b.welcome || b.logo) });
      if (method === "GET") return ok(view());
      if (method === "DELETE") { if (b.rev) { Object.assign(b, { name: null, color: null, welcome: null, logo: null, rev: b.rev + 1 }); d.audit.unshift({ at: Date.now(), actor: st.me.email, action: "Sign-in screen reset", detail: "Back to the defaults" }); } return ok({ ok: true, brand: view() }); }
      if (method !== "POST") return err(404, "Not found.");
      const next = Object.assign({}, b); let touched = false;
      if (body.name !== undefined) { if (body.name !== null && typeof body.name !== "string") return err(400, "The name can have up to 60 characters."); const t = String(body.name || "").trim(); if (t.length > 60) return err(400, "The name can have up to 60 characters."); next.name = t || null; touched = true; }
      if (body.color !== undefined) { if (body.color === null || body.color === "") next.color = null; else if (typeof body.color === "string" && /^#[0-9a-f]{6}$/i.test(body.color.trim())) next.color = body.color.trim().toUpperCase(); else return err(400, "Choose a colour such as #1F4E9C."); touched = true; }
      if (body.welcome !== undefined) { if (body.welcome !== null && typeof body.welcome !== "string") return err(400, "The welcome line can have up to 200 characters."); const t = String(body.welcome || "").trim(); if (t.length > 200) return err(400, "The welcome line can have up to 200 characters."); next.welcome = t || null; touched = true; }
      if (body.logo !== undefined) {
        if (body.logo === null || body.logo === "") next.logo = null;
        else {
          const mm = /^data:image\/(png|jpeg);base64,([A-Za-z0-9+/]+={0,2})$/.exec(String(body.logo));
          const bytes = mm ? Math.floor(mm[2].length * 3 / 4) - (mm[2].endsWith("==") ? 2 : mm[2].endsWith("=") ? 1 : 0) : 0;
          if (!mm || bytes > 150 * 1024 || (mm[1] === "png" && !mm[2].startsWith("iVBORw0KGgo")) || (mm[1] === "jpeg" && !mm[2].startsWith("/9j/"))) return err(400, "The logo must be a PNG or JPEG picture of up to 150 KB.");
          next.logo = body.logo;
        }
        touched = true;
      }
      if (!touched) return err(400, "Nothing to change.");
      if (["name", "color", "welcome", "logo"].some((k) => (next[k] || null) !== (b[k] || null))) { Object.assign(b, next, { rev: b.rev + 1 }); d.audit.unshift({ at: Date.now(), actor: st.me.email, action: "Sign-in screen changed", detail: Object.keys(body).join(", ") }); }
      return ok({ ok: true, brand: view() });
    }
    if (rest === "/label" && method === "POST") { s.label = String(body.label || "").trim(); return ok({ ok: true }); }
    if (rest === "/account" && method === "POST") {   // 2.5: the same checks and sentences as the cloud service
      if (!sup) return err(403, "Only super-admins can do this.");
      const a = s.account || (s.account = {}); const next = Object.assign({}, a); let touched = false;
      if (body.client !== undefined) { const t = String(body.client || "").replace(/[<>]/g, " ").replace(/\s+/g, " ").trim(); if (t.length > 60) return err(400, "The client name can have up to 60 characters."); next.client = t || null; touched = true; }
      if (body.serviceStart !== undefined && body.serviceStart !== null && body.serviceStart !== "") { if (!/^\d{4}-\d{2}-\d{2}$/.test(String(body.serviceStart))) return err(400, "Enter the start date as YYYY-MM-DD."); next.serviceStart = body.serviceStart; touched = true; }
      if (body.billingMonths !== undefined && body.billingMonths !== null && body.billingMonths !== "") { const n = Number(body.billingMonths); if (![1, 2, 3, 4, 6, 9, 12].includes(n)) return err(400, "Choose a billing cycle of 1, 2, 3, 4, 6, 9 or 12 months."); next.billingMonths = n; touched = true; }
      if (!touched) return err(400, "Nothing to change.");
      Object.assign(a, next);
      d.audit.unshift({ at: Date.now(), actor: st.me.email, action: "Account changed", detail: Object.keys(body).join(", ") });
      return ok({ ok: true, account: withAccount(s) });
    }
    if (rest === "/delete" && method === "POST") {
      if (body.confirm !== sub) return err(400, "Type the server name exactly to confirm.");
      delete st.subs[sub]; delete st.detail[sub]; delete st.monitors[sub];
      return ok({ ok: true, problems: st.deleteProblems || [] });
    }
    {
      const dv = deviceRoute(st, s, sub, rest, method, body, new URLSearchParams(q));   // 2.6 (DEVICE)
      if (dv) return dv;
    }
    if ((m = rest.match(/^\/dash(\/api\/[a-z.]+(?:\/[a-z.]+)?)$/))) {   // 2.6: one more segment for /api/accounts/bulk
      const mon = st.monitors[sub];
      if (!mon || s.legacy) return err(404, "This server has no usage monitor.");
      if (st.down.has(sub)) return err(504, "The server did not answer. It may be switched off, offline or busy. Try again in a moment.");
      const r = monitorRoute(st, mon, m[1], method, new URLSearchParams(q), body);
      if (method === "POST") st.calls.push({ sub, path: m[1], body });
      else st.reads.push({ sub, path: m[1], q, at: Date.now() });
      return r;
    }
  }
  return err(404, "Not found.");
}

/* ───── 2.4 (package B): program versions, as the cloud service answers ───── */
const REL_KINDS = ["user", "admin", "server"];
const REL_VER = /^\d{1,3}\.\d{1,4}(?:\.\d{1,5})?$/;
function releasesView(st) {
  const r = st.releases;
  const pcs = {}, servers = {};
  for (const d of Object.values(st.detail)) for (const x of d.pcs) pcs[x.clientVer || "unknown"] = (pcs[x.clientVer || "unknown"] || 0) + 1;
  for (const s of Object.values(st.subs)) servers[s.version || "unknown"] = (servers[s.version || "unknown"] || 0) + 1;
  // 2.7: per-kind summary, the admin apps by version, the server list with each monitor's update report (state.upd27 overrides per sub: { upd, installNow })
  const atLeast = (v, min) => !!v && !versionLessMock(v, min);
  const summ = (cur, rows) => {
    const o = { version: cur || null, total: rows.length, on: 0, behind: 0, waiting: 0, failed: 0, updating: 0 };
    if (!cur) return o;
    for (const x of rows) {
      if (atLeast(x.v, cur)) { o.on++; continue; }
      o.behind++;
      if (x.sv !== cur) continue;
      if (x.state === "waiting" || x.state === "ready") o.waiting++; else if (x.state === "failed") o.failed++; else if (x.state === "updating") o.updating++;
    }
    return o;
  };
  const pcRows = [];
  for (const d of Object.values(st.detail)) for (const x of d.pcs) pcRows.push({ v: x.clientVer, state: x.upd && x.upd.state, sv: x.upd && x.upd.version });
  const admins = {};
  const adminRows = st.devices.filter((x) => String(x.platform).toLowerCase() === "windows").map((x) => ({ v: x.appVer || null }));
  for (const x of adminRows) admins[x.v || "unknown"] = (admins[x.v || "unknown"] || 0) + 1;
  const u27 = st.upd27 || {};
  const curS = r.current.server || null;
  const serverList = Object.values(st.subs).slice().sort((a, b) => String(a.label).localeCompare(String(b.label))).map((x) => ({
    sub: x.sub, label: x.label, version: x.version || null, lastSeen: Date.now() - 60_000, installNow: !!(u27[x.sub] && u27[x.sub].installNow),
    upd: (u27[x.sub] && u27[x.sub].upd) || null, behind: !!curS && !atLeast(x.version, curS) }));
  const summary = { user: summ(r.current.user, pcRows), admin: summ(r.current.admin, adminRows), server: summ(curS, serverList.map((x) => ({ v: x.version, state: x.upd && x.upd.state, sv: x.upd && x.upd.version }))) };
  return { items: r.items.map((i) => Object.assign({}, i, { current: r.current[i.kind] === i.version })), current: Object.assign({}, r.current), pcs, servers, admins, summary, serverList, window: r.window, store: r.store !== false };
}
function versionLessMock(v, min) {
  const a = String(v || "").split(".").map((x) => parseInt(x, 10) || 0), b = String(min).split(".").map((x) => parseInt(x, 10) || 0);
  for (let i = 0; i < Math.max(a.length, b.length); i++) { const x = a[i] || 0, y = b[i] || 0; if (x !== y) return x < y; }
  return false;
}
function releasesApi(st, method, p, body) {
  const err = (code, error) => ({ code, body: { error } });
  const ok = (b) => ({ code: 200, body: b });
  if (st.me.role !== "super") return err(403, "Only super-admins can manage program versions.");
  const r = st.releases;
  let m;
  if (p === "/releases" && method === "GET") return ok(releasesView(st));
  if (p === "/releases/current" && method === "POST") {
    if (!REL_KINDS.includes(body.kind)) return err(400, "Choose UserSetup, AdminSetup or ServerSetup.");
    if (body.version === null || body.version === "") { delete r.current[body.kind]; return ok({ ok: true, current: null }); }
    if (!r.items.some((i) => i.kind === body.kind && i.version === body.version)) return err(404, "That version has not been uploaded.");
    r.current[body.kind] = body.version; return ok({ ok: true, current: body.version });
  }
  if (p === "/releases/install-now" && method === "POST") {   // 2.7
    const srv = st.subs[body.sub];
    if (!srv) return err(404, "That server was not found.");
    if (r.store === false) return err(503, "The file store is not set up. Add the R2 binding FILES to the service.");
    const cur = r.current.server;
    if (!cur) return err(409, "No ServerSetup version is current. Make one current first.");
    if (srv.version && !versionLessMock(srv.version, cur)) return err(409, "This server already runs ServerSetup " + srv.version + ".");
    st.upd27 = st.upd27 || {}; st.upd27[body.sub] = Object.assign({}, st.upd27[body.sub] || {}, { installNow: true });
    st.installNow = (st.installNow || []).concat([body.sub]);
    return ok({ ok: true, version: cur });
  }
  if (p === "/releases/window" && method === "POST") {
    const w = String(body.window || "");
    if (!/^([01]\d|2[0-3]):[0-5]\d-([01]\d|2[0-3]):[0-5]\d$/.test(w)) return err(400, "Enter the window as HH:MM-HH:MM, for example 02:00-05:00.");
    r.window = w; return ok({ ok: true, window: w });
  }
  if ((m = p.match(/^\/releases\/(user|admin|server)\/([0-9.]+)$/)) && method === "DELETE") {
    if (r.current[m[1]] === m[2]) return err(409, "That version is the current one. Make another version current first.");
    const n = r.items.length; r.items = r.items.filter((i) => !(i.kind === m[1] && i.version === m[2]));
    return n === r.items.length ? err(404, "That version was not found.") : ok({ ok: true });
  }
  return err(404, "Not found.");
}
/** POST /releases/upload?kind=&version= with the file as the body. */
function releaseUploadMock(st, headers, q, bytes) {
  const err = (code, error) => ({ code, body: { error } });
  if (headers["x-siremote"] !== "1" || headers.origin !== "http://" + headers.host) return err(403, "Cross-site request blocked.");
  if (st.me.role !== "super") return err(403, "Only super-admins can upload program versions.");
  if (st.releases.store === false) return err(503, "The file store is not set up. Add the R2 binding FILES to the service.");
  const kind = q.get("kind") || "", version = q.get("version") || "";
  if (!REL_KINDS.includes(kind)) return err(400, "Choose UserSetup, AdminSetup or ServerSetup.");
  if (!REL_VER.test(version)) return err(400, "Enter the version as it appears in the program, such as 2.4.");
  if (!bytes.length) return err(400, "The file is missing.");
  if (bytes.length > 100 * 1024 * 1024) return err(413, "A program file can be up to 100 MB.");
  const sha256 = crypto.createHash("sha256").update(bytes).digest("hex");
  const item = { kind, version, size: bytes.length, sha256, uploaded: Date.now(), by: st.me.email };
  st.releases.items = st.releases.items.filter((i) => !(i.kind === kind && i.version === version)).concat([item]);
  st.uploads = (st.uploads || []).concat([{ kind, version, size: bytes.length, sha256 }]);
  return { code: 200, body: { ok: true, item: Object.assign({}, item, { current: st.releases.current[kind] === version }) } };
}

/* ─────────────────────────────── the web server ─────────────────────────────── */
export function createMock() {
  const mock = { state: fresh(), linkFail: false, mailFails: false, strays: [] };
  const render = (mode, base) => fs.readFileSync(PORTAL, "utf8").replaceAll("__MODE__", mode).replaceAll("__API_BASE__", base).replaceAll("__VERSION__", "1.6");
  const server = http.createServer((req, res) => {
    const u = new URL(req.url, "http://x");
    const p = u.pathname;
    const send = (code, ctype, text, headers) => { res.writeHead(code, Object.assign({ "Content-Type": ctype, "Cache-Control": "no-store" }, headers || {})); res.end(text); };
    const sendJson = (r) => {
      if (r.csv !== undefined) return send(r.code, "text/csv; charset=utf-8", r.csv, { "Content-Disposition": `attachment; filename="${r.name}"` });
      if (r.image !== undefined) return send(r.code, "image/jpeg", r.image);   // 2.6: a screenshot's bytes
      if (r.raw !== undefined) return send(r.code, r.type || "application/octet-stream", r.raw, r.headers);   // 2.9: a remote-help picture (or 204) with its headers
      return send(r.code, "application/json; charset=utf-8", JSON.stringify(r.body));
    };
    const chunks = [];
    req.on("data", (c) => { chunks.push(c); });
    req.on("end", () => {
      const rawBuf = Buffer.concat(chunks), raw = rawBuf.toString("utf8");
      const run = () => {
        let body = {};
        let mu;
        if (req.method === "POST" && (mu = p.match(/^\/(console|a)\/api\/releases\/upload$/))) return sendJson(releaseUploadMock(mock.state, req.headers, u.searchParams, rawBuf));   // 2.4: the body is the file
        if (raw) { try { body = JSON.parse(raw); } catch { return send(400, "application/json", JSON.stringify({ error: "Bad request." })); } }
        const headers = req.headers;
        const finish = (r) => (mock.state.delayMs ? setTimeout(() => sendJson(r), mock.state.delayMs) : sendJson(r));
        if (req.method === "GET" && (p === "/console" || p === "/console/")) return send(200, "text/html; charset=utf-8", render("console", "/console/api"));
        if (req.method === "GET" && p === "/a/") return send(200, "text/html; charset=utf-8", render("portal", "/a/api"));
        if (req.method === "GET" && p === "/local/") return send(200, "text/html; charset=utf-8", render("local", ""));
        if (req.method === "GET" && p === "/api/whoami") return send(200, "application/json", JSON.stringify({ ip: mock.state.whoami }));
        let m;
        if ((m = p.match(/^\/(console|a)\/api(\/.*)$/))) return finish(api(mock.state, req.method, m[2], u.searchParams.toString(), body, headers, mock));
        if ((m = p.match(/^\/local(\/api\/[a-z.]+(?:\/[a-z.]+)?)$/))) {
          const mon = mock.state.monitors.office;
          if (req.method !== "GET" && (headers["x-siremote"] !== "1" || headers.origin !== "http://" + headers.host)) return sendJson({ code: 403, body: { error: "Cross-site request blocked." } });
          // 2.5: like the real monitor, the one-server window's caller is the Windows administrator who opened it: role "admin", via "local" (st.local)
          const r = monitorRoute(Object.assign({}, mock.state, { local: true, me: LOCAL_ME }), mon, m[1], req.method, u.searchParams, body);
          if (req.method === "POST") mock.state.calls.push({ sub: "local", path: m[1], body });
          else mock.state.reads.push({ sub: "local", path: m[1], q: u.search.slice(1), at: Date.now() });
          return finish(r);
        }
        mock.strays.push(req.method + " " + p);   // 2.5: a request for something the mock does not serve (a cloud-service call in the one-server window, say); tests may assert there are none
        return send(404, "text/plain", "Not found");
      };
      run();
    });
  });
  mock.server = server;
  mock.reset = () => { mock.state = fresh(); mock.strays = []; mock.linkFail = false; mock.probeFail = false; mock.mailFails = false; mock.switchFail = false; mock.switchProblems = null; };
  mock.listen = () => new Promise((res) => server.listen(0, "127.0.0.1", () => res(server.address().port)));
  mock.close = () => new Promise((res) => server.close(() => res()));
  return mock;
}

if (process.argv[1] && path.resolve(process.argv[1]) === url.fileURLToPath(import.meta.url)) {
  const mock = createMock();
  const port = await mock.listen();
  console.log("mock on http://127.0.0.1:" + port + "/console  (also /a/ and /local/)");
}
