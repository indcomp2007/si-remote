// What SI Remote 1.6 added to the cloud service: USB-drive settings and PC reports, several PCs at once, alerts that are e-mailed,
// warnings before a PC's key runs out, the check before Remote Desktop is closed, and upgrading a database made by 1.5.
// Called from worker.test.mjs with that file's helpers.

export default async function run(t) {
  const { req, ok, env, SUPER, MKT, ADMIN, STRANGER, jsonH, form, mails, calls, kv, mock, policies, makeD1 } = t;
  const decodeMail = (m) => Buffer.from(String(m.raw).split("\r\n\r\n")[1].replace(/\r\n/g, ""), "base64").toString("utf8");
  const subjectOf = (m) => { const l = String(m.raw).split("\r\n").find((x) => x.startsWith("Subject:")) || ""; const b = /=\?UTF-8\?B\?(.+)\?=/.exec(l); return b ? Buffer.from(b[1], "base64").toString("utf8") : l; };
  const agentH = (sub, key) => ({ "X-Agent-Server": sub, "X-Agent-Key": key });
  const sleepMs = (ms) => new Promise((res) => setTimeout(res, ms));
  const DAY = 86400_000;
  let ipc = 0;
  const nextIp = () => { ipc++; return `10.16.${(ipc >> 8) & 255}.${ipc & 255}`; };
  /** Runs fn with console.error held back; returns what it returned and what was logged. */
  async function quiet(fn) {
    const logged = [], real = console.error;
    console.error = (...a) => logged.push(a.map(String).join(" "));
    try { return { value: await fn(), logged }; } finally { console.error = real; }
  }

  // A server that has been set up and has reported in once (like Server Setup + the monitor would do).
  async function makeServer(name, appVersion = "1.6", admins = []) {
    const ip = nextIp();
    const q = await (await req("/api/request", "POST", { computer: "PC-" + name, label: "Srv " + name, port: 3389, name, monitorPort: 8765, appVersion }, { "CF-Connecting-IP": ip })).json();
    await req("/approve/" + q.id, "POST", "action=approve&code=" + q.code, form(SUPER));
    const stx = await (await req("/api/status/" + q.id, "GET", null, { "X-Poll-Secret": q.pollSecret })).json();
    await req("/api/complete/" + q.id, "POST", null, { "X-Poll-Secret": q.pollSecret });
    const sv = { sub: name, key: stx.agentSecret, version: appVersion, label: "Srv " + name };
    await req("/api/agent/heartbeat", "POST", { version: appVersion }, agentH(sv.sub, sv.key));
    for (const email of admins) await req(`/console/api/server/${name}/admins`, "POST", { email, sendKey: false }, jsonH(SUPER));
    return sv;
  }
  const beat = (sv, body) => req("/api/agent/heartbeat", "POST", body, agentH(sv.sub, sv.key));
  const detail = async (sub, who = SUPER) => (await req(`/console/api/server/${sub}`, "GET", null, who)).json();
  async function enrollSecret(sv) {
    const key = (await detail(sv.sub)).server.enrollKey;
    const raw = Buffer.from(key.slice(6), "base64url");
    const k = await crypto.subtle.importKey("raw", Buffer.from(env.CLIENT_KEY, "base64"), "AES-GCM", false, ["decrypt"]);
    return JSON.parse(new TextDecoder().decode(await crypto.subtle.decrypt({ name: "AES-GCM", iv: raw.subarray(0, 12), additionalData: new TextEncoder().encode("SIRK1") }, k, raw.subarray(12)))).e;
  }
  async function enrollPc(sv, pc, user = "ravi") {
    sv.e = sv.e || await enrollSecret(sv);
    const e = await (await req("/api/enroll", "POST", { s: sv.sub, e: sv.e, pc, user }, { "CF-Connecting-IP": nextIp() })).json();
    const row = await env.DB.prepare("SELECT token_id FROM devices WHERE id = ?").bind(e.deviceId).first();
    return { id: e.deviceId, secret: e.clientSecret, pc, tokenId: row.token_id };
  }
  const ping = (pc, extra = {}) => req("/api/device/ping", "POST", { id: pc.id, secret: pc.secret, ...extra });
  const pcRow = async (sub, pc) => (await detail(sub)).pcs.find((p) => p.id === pc.id);
  const dbRow = (pc) => env.DB.prepare("SELECT * FROM devices WHERE id = ?").bind(pc.id).first();
  const batch = (sub, body, who = ADMIN, extra = {}) => req(`/console/api/server/${sub}/pcs/batch`, "POST", body, { ...jsonH(who), ...extra });
  const policyOf = async (sub) => { const s = await env.DB.prepare("SELECT device_policy_id AS p FROM servers WHERE sub = ?").bind(sub).first(); return s && s.p ? policies.get(s.p) || null : null; };
  const auditOf = async (sub, action) => (await detail(sub)).audit.filter((a) => a.action === action);
  const hex24 = (i, lead = "0") => lead.repeat(12) + i.toString(16).padStart(12, "0");   // 24 hex digits that belong to no PC when lead is 0
  let r, x;

  // ── small things ──
  r = await req("/api/whoami", "GET", null, { "CF-Connecting-IP": "8.8.4.4" }); ok(r.status === 200 && (await r.json()).ip === "8.8.4.4", "a program can ask which network address it comes from");
  r = await req("/console/api/me", "GET", null, ADMIN); x = await r.json();
  ok(x.version === "4.0" && x.via === "access" && x.device === null && x.role === "admin" && x.features.usb === true && x.features.network === true, "the browser sign-in is told about 2.3 and its features");
  r = await req("/console/api/me", "GET", null, SUPER); ok((await r.json()).role === "super", "a super-admin is told so");

  // ═════════════════════ USB-drive settings and the PC's report ═════════════════════
  const pcs = await makeServer("pcs16", "1.6", ["owner@acme.in"]);
  const pcA = await enrollPc(pcs, "ACC-PC01", "ravi"), pcB = await enrollPc(pcs, "ACC-PC02", "priya"), pcC = await enrollPc(pcs, "ACC-PC03", "meena"), pcD = await enrollPc(pcs, "ACC-PC04", "sunil");
  let row = await pcRow("pcs16", pcA);
  ok(row.usb === "allow" && row.usbApplied === null && row.usbAt === null && row.clientVer === null && row.status === "active", "a new PC starts with USB drives allowed, nothing reported yet");

  r = await ping(pcA); x = await r.json();
  ok(r.status === 200 && x.status === "active" && x.usb === "allow" && x.next === 300, "a PC that reports in is told its status, its USB setting and when to report again");
  r = await ping(pcA, { usb: "ro", ver: "1.6" });
  row = await pcRow("pcs16", pcA);
  ok(row.usbApplied === "ro" && row.clientVer === "1.6" && row.usb === "allow" && Math.abs(row.usbAt - Date.now()) < 10_000, "the PC's report of what it applied and which version it runs is kept");
  ok(row.usb !== row.usbApplied, "a PC that applied something else than wanted counts as waiting for the PC");
  const usbAt1 = (await dbRow(pcA)).usb_at;
  await sleepMs(15);
  r = await batch("pcs16", { ids: [pcA.id], action: "usb", mode: "ro" }); x = await r.json();
  ok(r.status === 200 && x.ok === true && x.changed === 1, "an admin sets one PC to read-only USB drives");
  r = await ping(pcA, { usb: "ro", ver: "1.6" }); x = await r.json();
  ok(x.usb === "ro", "the PC is told to apply read only");
  ok((await dbRow(pcA)).usb_at === usbAt1, "a report that changes nothing writes nothing");
  row = await pcRow("pcs16", pcA); ok(row.usb === row.usbApplied, "once reported, the PC no longer waits");
  await ping(pcA, { usb: "weird", ver: "<b>9.9</b> ".repeat(8) });
  row = await dbRow(pcA);
  ok(row.usb_applied === "ro", "an unknown USB value in a report is ignored");
  ok(!/[<>]/.test(row.client_ver) && row.client_ver.length <= 20, "an odd version text is cleaned and shortened");
  await ping(pcA, { usb: "ro", ver: "1.6" });
  await env.DB.prepare("UPDATE devices SET usb = 'zzz' WHERE id = ?").bind(pcA.id).run();
  x = await (await ping(pcA)).json(); ok(x.usb === "allow", "a damaged USB value is answered as allow, never passed on");
  await env.DB.prepare("UPDATE devices SET usb = 'ro' WHERE id = ?").bind(pcA.id).run();
  r = await ping({ id: pcA.id, secret: "wrong" }); ok(r.status === 404 && (await r.json()).status === "unknown", "a PC with a wrong secret is not known");
  r = await ping({ id: "0".repeat(24), secret: "x" }); ok(r.status === 404, "an unknown PC is not known");
  r = await req("/api/device/ping", "POST", "not json"); ok(r.status === 404, "a report that is not JSON is not known");
  r = await req("/api/device/ping", "POST", [1, 2]); ok(r.status === 404, "a report that is not an object is not known");

  // last_seen is written at most every 8 minutes
  await env.DB.prepare("UPDATE devices SET last_seen = ? WHERE id = ?").bind(Date.now() - 60_000, pcA.id).run();
  const seenBefore = (await dbRow(pcA)).last_seen; await ping(pcA);
  ok((await dbRow(pcA)).last_seen === seenBefore, "a PC seen a minute ago is not written again");
  await env.DB.prepare("UPDATE devices SET last_seen = ? WHERE id = ?").bind(Date.now() - 9 * 60_000, pcA.id).run();
  await ping(pcA); ok(Date.now() - (await dbRow(pcA)).last_seen < 10_000, "a PC not written for 9 minutes is");
  await env.DB.prepare("UPDATE devices SET last_seen = NULL WHERE id = ?").bind(pcA.id).run();
  await ping(pcA); ok((await dbRow(pcA)).last_seen > 0, "a PC never written before is");

  // how soon the PC reports again
  await env.DB.prepare("UPDATE relay_hot SET until_at = 1, pcs_until = NULL WHERE sub = 'pcs16'").run().catch(() => {});
  x = await (await ping(pcA)).json(); ok(x.next === 300, "an idle server's PCs report every 5 minutes");
  r = await req("/console/api/server/pcs16/wake", "POST", {}, jsonH(ADMIN)); x = await r.json();
  ok(r.status === 200 && x.ok === true && x.relay === true, "an admin opening a server wakes its connection");
  x = await (await ping(pcA)).json(); ok(x.next === 300, "but that alone does not make its PCs report faster");
  const hotRow = await env.DB.prepare("SELECT until_at, pcs_until FROM relay_hot WHERE sub = 'pcs16'").first();
  ok(hotRow && hotRow.until_at > Date.now() && hotRow.pcs_until === null, "the monitor's fast window is open, the PCs' is not");
  r = await req("/console/api/server/pcs16/wake", "POST", { pcs: true }, jsonH(ADMIN)); x = await r.json();
  ok(r.status === 200 && x.ok === true, "opening the PCs tab wakes the PCs too");
  x = await (await ping(pcA)).json(); ok(x.next === 15, "then its PCs report every 15 seconds");
  r = await req("/console/api/server/pcs16/wake", "POST", {}, jsonH(ADMIN));
  x = await (await ping(pcA)).json(); ok(x.next === 15, "another page opening the server does not shorten that");
  r = await req("/console/api/server/pcs16/wake", "POST", { pcs: "yes" }, jsonH(ADMIN));
  await env.DB.prepare("UPDATE relay_hot SET pcs_until = ? WHERE sub = 'pcs16'").bind(Date.now() - 1000).run();
  x = await (await ping(pcA)).json(); ok(x.next === 300, "and the PCs go back to every 5 minutes afterwards");
  const mon = await (await req("/api/agent/poll", "POST", { version: "1.6" }, agentH(pcs.sub, pcs.key))).json();
  ok(mon.next === 2, "while the monitor itself still answers every 2 seconds");
  for (const [setting, want] of [["120", 120], ["10", 60], ["9999", 600], ["soon", 300], ["", 300]]) {
    env.PC_IDLE_SECONDS = setting;
    x = await (await ping(pcA)).json(); ok(x.next === want, `the Worker variable PC_IDLE_SECONDS "${setting}" gives ${want} seconds`);
  }
  delete env.PC_IDLE_SECONDS;
  r = await req("/console/api/server/pcs16/wake", "POST", {}, jsonH(STRANGER)); ok(r.status === 404, "a stranger cannot wake a server");
  r = await req("/console/api/server/pcs16/wake", "POST", {}, { ...jsonH(ADMIN), Origin: "https://evil.com" }); ok(r.status === 403, "waking needs a same-site request");

  // ═════════════════════ several PCs at once ═════════════════════
  r = await batch("pcs16", { ids: [pcB.id, pcC.id], action: "block" }); x = await r.json();
  ok(r.status === 200 && x.changed === 2, "two PCs are blocked in one go");
  let pol = await policyOf("pcs16");
  ok(pol && pol.include.length === 2, "the sign-in rules now list only the two PCs that remain");
  ok((await ping(pcB).then((p) => p.json())).status === "blocked", "a blocked PC learns it is blocked");
  r = await batch("pcs16", { ids: [pcB.id, pcC.id], action: "block" }); x = await r.json();
  ok(x.changed === 0 && (await auditOf("pcs16", "PCs blocked")).length === 1, "blocking them again changes and logs nothing");
  const blockLine = (await auditOf("pcs16", "PCs blocked"))[0];
  ok(blockLine.actor === "owner@acme.in" && blockLine.detail === "ACC-PC02, ACC-PC03", "the log says who blocked which PCs");
  r = await batch("pcs16", { ids: [pcB.id, pcC.id, pcB.id, pcB.id], action: "unblock" }); x = await r.json();
  ok(x.changed === 2 && (await policyOf("pcs16")).include.length === 4, "listing a PC twice counts it once; unblocking puts both back");
  r = await batch("pcs16", { ids: [pcB.id, pcC.id, pcD.id], action: "usb", mode: "block" }); x = await r.json();
  ok(x.changed === 3, "three PCs get USB drives blocked");
  x = await (await ping(pcB)).json(); ok(x.usb === "block" && x.next === 15, "they are told, and report quickly for a while");
  const usbLines = await auditOf("pcs16", "USB drives set");
  ok(usbLines.length === 2 && usbLines[0].detail === "Block: ACC-PC02, ACC-PC03, ACC-PC04" && usbLines[1].detail === "Read only: ACC-PC01", "the log names the setting and the PCs");
  r = await batch("pcs16", { ids: [pcB.id, pcC.id, pcD.id], action: "usb", mode: "block" }); ok((await r.json()).changed === 0, "the same USB setting again changes nothing");
  r = await batch("pcs16", { ids: [pcB.id], action: "usb", mode: "allow" }); ok((await r.json()).changed === 1 && (await pcRow("pcs16", pcB)).usb === "allow", "back to allow");
  for (const mode of ["", "deny", "ALLOW", undefined, 5]) {
    r = await batch("pcs16", { ids: [pcB.id], action: "usb", mode }); ok(r.status === 400, `USB drives need a valid setting (${JSON.stringify(mode)})`);
  }
  for (const [what, body] of [["no action", { ids: [pcB.id] }], ["an unknown action", { ids: [pcB.id], action: "wipe" }], ["no ids", { ids: [], action: "block" }],
    ["ids that are not a list", { ids: pcB.id, action: "block" }], ["an id that is not 24 hex digits", { ids: ["abc"], action: "block" }],
    ["an id with SQL in it", { ids: ["0123456789abcdef0123456' OR 1=1 --"], action: "block" }], ["an upper-case id", { ids: ["ABCDEF" + pcB.id.slice(6)], action: "block" }]]) {
    r = await batch("pcs16", body); ok(r.status === 400, `batch refuses ${what}`);
  }
  r = await batch("pcs16", { ids: Array.from({ length: 301 }, (_, i) => hex24(i)), action: "block" }); ok(r.status === 400, "batch refuses more than 300 PCs");
  r = await batch("pcs16", { ids: Array.from({ length: 300 }, (_, i) => hex24(i)), action: "block" }); ok(r.status === 404 && /not found/.test((await r.json()).error), "300 PCs that are not on this server are not found");
  r = await batch("pcs16", { ids: Array.from({ length: 31 }, (_, i) => hex24(i)), action: "remove" }); x = await r.json(); ok(r.status === 400 && /30/.test(x.error), "removing is limited to 30 PCs at a time");
  r = await batch("pcs16", { ids: [pcB.id], action: "block" }, STRANGER); ok(r.status === 404, "a stranger cannot change PCs");
  r = await batch("pcs16", { ids: [pcB.id], action: "block" }, ADMIN, { Origin: "https://evil.com" }); ok(r.status === 403, "changing PCs needs a same-site request");
  r = await req("/console/api/server/pcs16/pcs/batch", "POST", { ids: [pcB.id], action: "block" }, { ...jsonH(ADMIN), "X-SIRemote": "" }); ok(r.status === 403, "and the program's own header");

  // PCs of another server are never touched
  const other = await makeServer("other16", "1.6", ["owner@acme.in"]);
  const foreign = await enrollPc(other, "OTHER-PC01", "asha");
  r = await batch("pcs16", { ids: [foreign.id], action: "block" }); ok(r.status === 404, "PCs of another server are not found");
  r = await batch("pcs16", { ids: [foreign.id, pcB.id], action: "block" }); x = await r.json();
  ok(r.status === 200 && x.changed === 1 && (await dbRow(foreign)).status === "active" && (await dbRow(pcB)).status === "blocked", "in a mixed list only this server's PCs change");
  r = await batch("pcs16", { ids: [foreign.id, pcB.id], action: "unblock" });
  r = await batch("pcs16", { ids: [foreign.id], action: "remove" }); ok(r.status === 404 && (await dbRow(foreign)), "PCs of another server cannot be removed from here");
  r = await batch("pcs16", { ids: [foreign.id], action: "usb", mode: "block" }); ok(r.status === 404 && (await dbRow(foreign)).usb === "allow", "or have their USB drives changed");
  r = await batch("other16", { ids: [foreign.id], action: "usb", mode: "block" }, MKT); ok((await r.json()).changed === 1, "a super-admin can change any server's PCs");

  // removing
  calls.length = 0;
  r = await batch("pcs16", { ids: [pcD.id, pcC.id], action: "remove" }); x = await r.json();
  ok(r.status === 200 && x.changed === 2 && !(await dbRow(pcD)) && !(await dbRow(pcC)), "two PCs are removed in one go");
  ok(calls.filter((c) => c.startsWith("DELETE") && c.includes("/access/service_tokens/")).length === 2, "and their keys are deleted");
  ok((await policyOf("pcs16")).include.length === 2, "the sign-in rules list the two that remain");
  const rem = (await auditOf("pcs16", "PCs removed"))[0]; ok(rem && rem.detail.includes("ACC-PC03") && rem.detail.includes("ACC-PC04"), "the log names the removed PCs");
  r = await batch("pcs16", { ids: [pcA.id, pcB.id], action: "remove" }); ok((await r.json()).changed === 2 && !(await policyOf("pcs16")), "removing the last PCs removes the sign-in rule too");
  ok((await ping(pcA).then((p) => p.status)) === 404, "a removed PC is no longer known");

  // the old single-PC routes still work
  const solo = await enrollPc(pcs, "ACC-PC09", "kiran");
  r = await req(`/console/api/server/pcs16/pcs/${solo.id}/block`, "POST", {}, jsonH(ADMIN)); ok(r.status === 200 && (await dbRow(solo)).status === "blocked", "the 1.5 route for one PC still blocks");
  r = await req(`/console/api/server/pcs16/pcs/${solo.id}/unblock`, "POST", {}, jsonH(ADMIN)); ok(r.status === 200 && (await dbRow(solo)).status === "active", "and unblocks");
  r = await req(`/console/api/server/pcs16/pcs/${solo.id}/remove`, "POST", {}, jsonH(ADMIN)); ok(r.status === 200 && !(await dbRow(solo)), "and removes");

  // ═════════════════════ a server with 300 PCs ═════════════════════
  const bulk = await makeServer("bulk16", "1.6", ["owner@acme.in"]);
  bulk.e = await enrollSecret(bulk);
  const ids = Array.from({ length: 300 }, (_, i) => hex24(i, "5"));
  await env.DB.batch(ids.map((id, i) => env.DB.prepare(`INSERT INTO devices (id, sub, pc_name, win_user, token_id, client_id, secret_hash, enrolled_at, last_seen, status, changed_by)
      VALUES (?, 'bulk16', ?, 'user', ?, ?, 'x', ?, ?, 'active', NULL)`).bind(id, "BULK-" + String(i + 1).padStart(3, "0"), "tok" + i, "cid" + i, Date.now(), Date.now())));
  r = await req("/api/enroll", "POST", { s: "bulk16", e: bulk.e, pc: "ONE-MORE", user: "x" }, { "CF-Connecting-IP": nextIp() }); x = await r.json();
  ok(r.status === 409 && x.error === "too_many", "a server cannot have more than 300 PCs");
  const bulkRows = async (col, val) => (await env.DB.prepare(`SELECT COUNT(*) AS n FROM devices WHERE sub = 'bulk16' AND ${col} = ?`).bind(val).first()).n;
  r = await batch("bulk16", { ids, action: "block" }); x = await r.json();
  ok(r.status === 200 && x.changed === 300 && (await bulkRows("status", "blocked")) === 300, "300 PCs are blocked in one request");
  const bl = (await auditOf("bulk16", "PCs blocked"))[0]; ok(bl.detail.startsWith("BULK-001, BULK-002") && bl.detail.endsWith("and 288 more"), "the log line stays short for many PCs");
  r = await batch("bulk16", { ids: ids.slice(0, 90), action: "unblock" }); ok((await r.json()).changed === 90 && (await bulkRows("status", "active")) === 90, "90 are unblocked (more than one batch of 80)");
  r = await batch("bulk16", { ids: ids.slice(0, 250), action: "usb", mode: "ro" }); ok((await r.json()).changed === 250 && (await bulkRows("usb", "ro")) === 250, "250 get read-only USB drives");
  r = await batch("bulk16", { ids: ids.slice(0, 250), action: "usb", mode: "ro" }); ok((await r.json()).changed === 0, "the same again changes nothing");
  r = await batch("bulk16", { ids: ids.slice(200, 300), action: "usb", mode: "allow" }); ok((await r.json()).changed === 50 && (await bulkRows("usb", "ro")) === 200, "of 100 PCs only the 50 that were different change");
  calls.length = 0;
  r = await batch("bulk16", { ids: ids.slice(0, 30), action: "remove" }); x = await r.json();
  ok(r.status === 200 && x.changed === 30 && (await bulkRows("id", ids[0])) === 0, "30 PCs are removed in one request");
  ok(calls.filter((c) => c.startsWith("DELETE") && c.includes("/access/service_tokens/")).length === 30, "each key is deleted");
  ok((await env.DB.prepare("SELECT COUNT(*) AS n FROM devices WHERE sub = 'bulk16'").first()).n === 270, "270 PCs remain");

  // ═════════════════════ the check before Remote Desktop is closed ═════════════════════
  mock.dns.add("pcs16.shavi.in");
  r = await req("/console/api/server/pcs16/link-check", "POST", {}, jsonH(ADMIN)); x = await r.json();
  ok(r.status === 200 && x.ok === true && x.steps.length === 3 && x.steps.every((s) => s.ok), "all three checks pass");
  ok(x.steps[0].text === "The SI Remote link is connected (2 connections)" && x.steps[1].text === "The address of this server is in place" && x.steps[2].text === "The sign-in rules are in place", "and say so in plain words");
  mock.tunnel = { status: "degraded", connections: [1] };
  x = await (await req("/console/api/server/pcs16/link-check", "POST", {}, jsonH(SUPER))).json(); ok(x.ok === true && x.steps[0].text === "The SI Remote link is connected (1 connection)", "one connection is counted in the singular");
  mock.tunnel = { status: "inactive", connections: [] };
  x = await (await req("/console/api/server/pcs16/link-check", "POST", {}, jsonH(ADMIN))).json();
  ok(x.ok === false && x.steps[0].ok === false && x.steps[0].text === "The SI Remote link is not connected" && x.steps[1].ok && x.steps[2].ok, "a link that is down fails only its own step");
  mock.tunnel = { status: "healthy", connections: [] };
  x = await (await req("/console/api/server/pcs16/link-check", "POST", {}, jsonH(ADMIN))).json(); ok(x.steps[0].ok === false, "a healthy link with no connection is not connected");
  mock.tunnel = { status: "healthy", connections: [1, 2] };
  mock.dns.delete("pcs16.shavi.in");
  x = await (await req("/console/api/server/pcs16/link-check", "POST", {}, jsonH(ADMIN))).json(); ok(x.ok === false && x.steps[1].text === "The address of this server is missing" && x.steps[0].ok, "a missing address fails only its own step");
  mock.dns.add("pcs16.shavi.in");
  mock.fail.push({ prefix: "/accounts/A/access/apps/", status: 404 });
  const noRules = await quiet(async () => (await req("/console/api/server/pcs16/link-check", "POST", {}, jsonH(ADMIN))).json());
  x = noRules.value; ok(x.ok === false && x.steps[2].text === "The sign-in rules are missing" && x.steps[0].ok && x.steps[1].ok, "missing sign-in rules fail only their own step");
  mock.fail.length = 0;
  mock.fail.push({ prefix: "/accounts/A/cfd_tunnel/tun1", status: 500 }, { prefix: "/zones/Z/dns_records", status: 500 }, { prefix: "/accounts/A/access/apps/", status: 500 });
  const failed = await quiet(async () => (await req("/console/api/server/pcs16/link-check", "POST", {}, jsonH(ADMIN))).json());
  x = failed.value;
  ok(x.ok === false && x.steps.map((s) => s.text).join("|") === "The SI Remote link could not be checked just now|The address of this server could not be checked just now|The sign-in rules could not be checked just now", "when the provider is unreachable every step says it could not be checked");
  ok(failed.logged.length === 3, "and the reasons are logged for the owner");
  ok(!/cloudflare|argo|tunnel|provider call|500|nope/i.test(JSON.stringify(x)), "none of it names the provider or shows its error");
  mock.fail.length = 0;
  x = await (await req("/console/api/server/pcs16/link-check", "POST", {}, jsonH(ADMIN))).json(); ok(x.ok === true, "everything is fine again");
  r = await req("/console/api/server/pcs16/link-check", "POST", {}, jsonH(STRANGER)); ok(r.status === 404, "a stranger cannot run the check");
  r = await req("/console/api/server/pcs16/link-check", "POST", {}, { ...jsonH(ADMIN), Origin: "https://evil.com" }); ok(r.status === 403, "running it needs a same-site request");
  await env.DB.prepare("INSERT INTO servers (sub, hostname, label, computer, ip, port, tunnel_id, rdp_app_id, created_at, legacy) VALUES ('bare16', 'bare16.shavi.in', 'Bare', 'X', '1.1.1.1', 3389, NULL, NULL, 1, 0)").run();
  x = await (await req("/console/api/server/bare16/link-check", "POST", {}, jsonH(SUPER))).json();
  ok(x.ok === false && x.steps[0].text === "The SI Remote link is not connected" && x.steps[2].text === "The sign-in rules are missing", "a server with no link and no rules recorded fails those steps");

  // ═════════════════════ alerts sent with the server's report ═════════════════════
  const al = await makeServer("alert16", "1.6", ["owner@acme.in"]);
  const body = (alerts, more = {}) => ({ version: "1.6", cpu: 12, mem: 41, users: 3, active: 2, disk: 63, failedToday: 4, uptimeHours: 12.5, port: "open", link: "up", own: { cpu: 0.6, memMb: 138 }, ...more, alerts });
  const alertId = (n) => "a1b2c3d4" + n.toString(16).padStart(4, "0");
  const mailsSince = (n) => mails.slice(n);
  let m0 = mails.length;
  r = await beat(al, body([{ id: alertId(1), kind: "port-open", text: "Remote Desktop is open to the whole internet", at: Date.now() }])); x = await r.json();
  ok(r.status === 200 && x.admins.join() === "owner@acme.in" && x.superAdmins.length === 2 && x.label === "Srv alert16", "the report is answered as before");
  let got = mailsSince(m0);
  ok(got.length === 3 && got.map((m) => m.to).sort().join() === "admin@solutioninfotech.in,marketing@solutioninfotech.in,owner@acme.in", "an alert is e-mailed to the super-admins and the server's admins");
  ok(got.every((m) => subjectOf(m) === "Srv alert16: Remote Desktop is open to the whole internet"), "the subject is the server and what happened");
  const mailBody = decodeMail(got[0]);
  ok(mailBody.includes("Remote Desktop is open to the whole internet") && mailBody.includes("Srv alert16") && mailBody.includes("Security") && !/https?:\/\//.test(mailBody), "the mail says what happened, where to look, and holds no web address");
  ok((await auditOf("alert16", "Alert e-mailed")).length === 1, "the log records that the alert was mailed");
  m0 = mails.length;
  await beat(al, body([{ id: alertId(1), kind: "port-open", text: "Remote Desktop is open to the whole internet", at: Date.now() }]));
  ok(mails.length === m0, "the same alert sent again is not mailed again");
  await beat(al, body([{ id: alertId(2), kind: "failed-signins", text: "60 failed sign-ins in 10 minutes" }, { id: alertId(3), kind: "direct-signin", text: "ravi signed in without the SI Remote link from 203.0.113.9" }]));
  got = mailsSince(m0);
  ok(got.length === 3 && subjectOf(got[0]) === "Srv alert16: 2 alerts", "two new alerts make one mail per person, not two");
  ok(decodeMail(got[0]).includes("60 failed sign-ins in 10 minutes") && decodeMail(got[0]).includes("203.0.113.9"), "the mail lists both");
  m0 = mails.length;
  const junk = [null, 5, "text", [], {}, { id: "xyz", kind: "link-down", text: "short id" }, { id: "A1B2C3D4E5F6", kind: "link-down", text: "upper-case id" }, { id: "a1b2c3d4e5f7", kind: "Link-Down", text: "upper-case kind" },
    { id: "a1b2c3d4e5f8", kind: "x", text: "one-letter kind" }, { id: "a1b2c3d4e5f9", kind: "k".repeat(25), text: "long kind" }, { id: "a1b2c3d4e5fa", kind: "9lives", text: "kind starts with a digit" },
    { id: "a1b2c3d4e5fb", kind: "link-down", text: "" }, { id: "a1b2c3d4e5fc", kind: "link-down", text: " \u0001\u0002 <> " }, { kind: "link-down", text: "no id" }];
  for (let i = 0; i < junk.length; i += 5) await beat(al, body(junk.slice(i, i + 5)));   // a report is read five alerts at a time, so send them in fives
  ok(mails.length === m0, "alerts with a bad id, kind or text are ignored");
  ok(![...kv.keys()].some((k) => /^al:(xyz|A1B2C3D4E5F6|a1b2c3d4e5f[7-9a-c])$/.test(k)), "and are not remembered");
  for (const [i, kind] of ["port-open", "direct-signin", "failed-signins", "link-down", "emergency-open", "emergency-end"].entries()) {
    m0 = mails.length;
    await beat(al, body([{ id: alertId(0x20 + i), kind, text: `Alert of kind ${kind}` }]));
    ok(mails.length === m0 + 3, `an alert of kind ${kind} is mailed`);
  }
  m0 = mails.length;
  await beat(al, body([{ id: alertId(0x30), kind: "link-down", text: "<script>alert(1)</script> The SI Remote link has been down for 5 minutes &amp; counting" }]));
  got = mailsSince(m0); x = decodeMail(got[0]);
  ok(!x.includes("<script>") && x.includes("The SI Remote link has been down for 5 minutes"), "an alert's text cannot carry markup into the mail");
  ok(subjectOf(got[0]).length < 340 && !subjectOf(got[0]).includes("<"), "nor into the subject");
  m0 = mails.length;
  await beat(al, body([{ id: alertId(0x31), kind: "link-down", text: "L".repeat(1000) }]));
  ok(decodeMail(mails[m0]).includes("L".repeat(300)) && !decodeMail(mails[m0]).includes("L".repeat(301)), "a long alert text is cut to 300 characters");
  m0 = mails.length;
  const seven = Array.from({ length: 7 }, (_, i) => ({ id: alertId(0x40 + i), kind: "failed-signins", text: `Alert number ${i + 1}` }));
  await beat(al, body(seven));
  ok(subjectOf(mails[m0]) === "Srv alert16: 5 alerts" && kv.has("al:" + alertId(0x44)) && !kv.has("al:" + alertId(0x45)), "no more than 5 alerts are taken from one report");
  m0 = mails.length;
  await beat(al, body([{ id: alertId(0x50), kind: "link-down", text: "Odd time", at: "yesterday" }, { id: alertId(0x51), kind: "link-down", text: "Far future", at: Date.now() + 400 * DAY }]));
  ok(mails.length === m0 + 3 && decodeMail(mails[m0]).includes("Odd time") && decodeMail(mails[m0]).includes("Far future"), "an alert with an odd time is still mailed");

  // mail trouble must never stop the report
  const mailer = env.MAILER;
  env.MAILER = { send: async () => { throw new Error("mail is down"); } };
  const bad = await quiet(() => beat(al, body([{ id: alertId(0x60), kind: "link-down", text: "While the mail is down" }])));
  env.MAILER = mailer;
  x = await bad.value.json();
  ok(bad.value.status === 200 && x.label === "Srv alert16" && bad.logged.some((l) => /mail/i.test(l)), "if the mail cannot be sent the report is still accepted");

  // what is kept from a report
  await beat(al, body([], { address: "203.0.113.9", monitorHostname: "alert16-mon.shavi.in" }));
  r = await req("/console/api/servers", "GET", null, SUPER); const s2 = (await r.json()).find((s) => s.sub === "alert16");
  r = await req("/console/api/servers", "GET", null, ADMIN); const a2 = (await r.json()).find((s) => s.sub === "alert16");
  ok(s2.stats.port === "open" && s2.stats.link === "up" && s2.stats.own.cpu === 0.6 && s2.stats.own.memMb === 138 && s2.stats.users === 3 && s2.stats.failedToday === 4, "the server's figures, port and link state are kept");
  ok(!("alerts" in s2.stats) && !("address" in s2.stats) && !("monitorHostname" in s2.stats) && !("alerts" in a2.stats) && !("address" in a2.stats) && !("monitorHostname" in a2.stats), "alerts and addresses are never passed on");
  ok(!JSON.stringify(s2).includes("-mon.") && !JSON.stringify(a2).includes("-mon.") && !JSON.stringify(await detail("alert16")).includes("-mon.") && !JSON.stringify(await detail("alert16", ADMIN)).includes("-mon."), "no monitor address in any server list or detail");
  ok(s2.hostname === "alert16.shavi.in" && s2.ip && s2.port === 3389 && !("hostname" in a2) && !("ip" in a2) && !("port" in a2), "the Remote Desktop address, IP and port go to super-admins only");
  ok(s2.pcs === 0 && s2.blockedPcs === 0 && s2.admins === 1 && s2.hasMonitor === true && s2.relay === true && s2.needs16 === false && s2.legacy === false && s2.version === "1.6", "the list shows the counts, the monitor, relay and update flags");
  const dbStats = await env.DB.prepare("SELECT stats FROM servers WHERE sub = 'alert16'").first(); ok(!dbStats.stats.includes("alerts"), "alerts are not stored with the figures");
  await beat(al, { cpu: 1 });
  ok((await env.DB.prepare("SELECT version FROM servers WHERE sub = 'alert16'").first()).version === "1.6", "a report without a version keeps the known one");
  r = await beat(al, "this is not JSON"); ok(r.status === 200, "a report that is not JSON is accepted as empty");
  r = await beat(al, "x".repeat(17_000)); ok(r.status === 413, "a report over 16 KB is refused, whatever it holds");
  r = await beat(al, JSON.stringify({ pad: "x".repeat(17_000) })); ok(r.status === 413, "a report over 16 KB is refused");
  r = await beat(al, { version: "1.6", pad: "x".repeat(4500) }); ok(r.status === 413, "figures over 4000 characters are refused");
  r = await beat(al, [1, 2, 3]); ok(r.status === 200, "a report that is a list is treated as empty");
  r = await beat(al, null); ok(r.status === 200, "a report of null is treated as empty");
  r = await req("/api/agent/heartbeat", "POST", {}, agentH("alert16", "wrong")); ok(r.status === 403, "a report with a wrong key is refused");

  // no more than 12 mails an hour per server
  const cap = await makeServer("cap16", "1.6");
  m0 = mails.length;
  for (let i = 0; i < 12; i++) await beat(cap, body([{ id: alertId(0x100 + i), kind: "link-down", text: `Flap ${i}` }]));
  ok(mails.length === m0 + 24, "twelve reports with alerts are mailed (two super-admins each)");
  const capped = await quiet(() => beat(cap, body([{ id: alertId(0x120), kind: "link-down", text: "One too many" }])));
  ok(capped.value.status === 200 && mails.length === m0 + 24 && capped.logged.some((l) => /limit/i.test(l)), "the thirteenth in the same hour is not mailed, and the owner's log says why");
  ok(kv.has("al:" + alertId(0x120)), "and it is not retried later");
  kv.delete("alc:cap16");
  await beat(cap, body([{ id: alertId(0x121), kind: "link-down", text: "An hour later" }]));
  ok(mails.length === m0 + 26, "an hour later alerts are mailed again");

  // ═════════════════════ warning before a PC's key runs out ═════════════════════
  const exp = await makeServer("exp16", "1.6", ["owner@acme.in"]);
  const pX = await enrollPc(exp, "KEY-SOON", "a"), pY = await enrollPc(exp, "KEY-LATER", "b"), pZ = await enrollPc(exp, "KEY-GONE", "c"), pW = await enrollPc(exp, "KEY-BLOCKED", "d"), pV = await enrollPc(exp, "KEY-FOREVER", "e");
  await batch("exp16", { ids: [pW.id], action: "block" }, SUPER);
  const iso = (ms) => new Date(Date.now() + ms).toISOString();
  mock.tokens = [{ id: pX.tokenId, expires_at: iso(5 * DAY) }, { id: pY.tokenId, expires_at: iso(400 * DAY) }, { id: pZ.tokenId, expires_at: iso(-1 * DAY) }, { id: pW.tokenId, expires_at: iso(2 * DAY) }, { id: pV.tokenId }];
  kv.delete("expchk:exp16");
  m0 = mails.length;
  r = await beat(exp, { version: "1.6" }); ok(r.status === 200, "the report is accepted");
  got = mailsSince(m0);
  ok(got.length === 3 && subjectOf(got[0]) === "Srv exp16: 2 PC keys are about to run out", "the admins hear that two PC keys are about to run out");
  x = decodeMail(got[0]);
  ok(x.includes("KEY-SOON") && x.includes("runs out on") && x.includes("KEY-GONE") && x.includes("ran out on"), "the mail names the PCs and says which key has already run out");
  ok(!x.includes("KEY-LATER") && !x.includes("KEY-BLOCKED") && !x.includes("KEY-FOREVER"), "but not a key that lasts long, a blocked PC, or a key that never runs out");
  ok(!/https?:\/\//.test(x) && x.includes("Admin"), "it holds no web address and says where to fix it");
  ok((await auditOf("exp16", "PC keys running out"))[0].detail === "KEY-GONE, KEY-SOON", "the log records the warning");
  m0 = mails.length;
  await beat(exp, { version: "1.6" }); ok(mails.length === m0, "the check runs once a day, not on every report");
  kv.delete("expchk:exp16");
  await beat(exp, { version: "1.6" }); ok(mails.length === m0, "a PC already warned about is not warned about again");
  mock.tokens = [{ id: pY.tokenId, expires_at: iso(3 * DAY) }];
  kv.delete("expchk:exp16");
  await beat(exp, { version: "1.6" });
  ok(mails.length === m0 + 3 && subjectOf(mails[m0]) === "Srv exp16: a PC's key is about to run out" && decodeMail(mails[m0]).includes("KEY-LATER"), "a different PC is warned about on its own");
  m0 = mails.length;
  mock.tokens = [{ id: pV.tokenId, expires_at: iso(DAY) }];
  mock.fail.push({ prefix: "/accounts/A/access/service_tokens", status: 500 });
  kv.delete("expchk:exp16");
  const brokenCheck = await quiet(() => beat(exp, { version: "1.6" }));
  ok(brokenCheck.value.status === 200 && mails.length === m0 && brokenCheck.logged.some((l) => /key expiry/.test(l)), "if the list of keys cannot be read the report is still accepted");
  mock.fail.length = 0; mock.tokens = [];
  kv.delete("expchk:alert16");
  m0 = mails.length; await beat(al, { version: "1.6" }); ok(mails.length === m0, "a server with no PC keys has nothing to warn about");
  mock.tokens = [{ id: "st-legacy", expires_at: iso(DAY) }];
  await env.DB.prepare("UPDATE servers SET legacy = 1 WHERE sub = 'cap16'").run();
  kv.delete("expchk:cap16"); m0 = mails.length; await beat(cap, { version: "1.6" }); ok(mails.length === m0 && !kv.has("expchk:cap16"), "old servers are not checked");
  mock.tokens = [];

  // ═════════════════════ a database made by SI Remote 1.5 ═════════════════════
  const fresh = (suffix) => import("./worker.test-build.mjs?" + suffix).then((mod) => mod.default);
  const db15 = makeD1();
  await db15.prepare(`CREATE TABLE devices (id TEXT PRIMARY KEY, sub TEXT, pc_name TEXT, win_user TEXT, token_id TEXT, client_id TEXT, secret_hash TEXT,
      enrolled_at INTEGER, last_seen INTEGER, status TEXT, changed_by TEXT)`).run();
  await db15.prepare("INSERT INTO devices (id, sub, pc_name, win_user, status) VALUES ('0123456789abcdef01234567', 'old', 'OLD-PC', 'ravi', 'active')").run();
  await db15.prepare("CREATE TABLE relay_hot (sub TEXT PRIMARY KEY, until_at INTEGER)").run();
  await db15.prepare("INSERT INTO relay_hot (sub, until_at) VALUES ('old', 5)").run();
  const columns = async (db) => (await db.prepare("PRAGMA table_info(devices)").all()).results.map((c) => c.name);
  ok(!(await columns(db15)).includes("usb"), "(the test database starts without the USB columns)");
  const env2 = { ...env, DB: db15 };
  const ask = (worker, e = env2) => worker.fetch(new Request("https://provision.shavi.in/api/whoami", { headers: { "CF-Connecting-IP": "9.9.9.1" } }), e, {});
  r = await ask(await fresh("v15a")); ok(r.status === 200, "the 1.6 service starts on a 1.5 database");
  const cols = await columns(db15);
  ok(["usb", "usb_applied", "usb_at", "client_ver"].every((c) => cols.includes(c)), "and adds the four new columns");
  const old = await db15.prepare("SELECT * FROM devices WHERE id = '0123456789abcdef01234567'").first();
  ok(old.usb === "allow" && old.usb_applied === null && old.pc_name === "OLD-PC", "the PC from before is kept, with USB drives allowed");
  const hotCols = (await db15.prepare("PRAGMA table_info(relay_hot)").all()).results.map((c) => c.name);
  const oldHot = await db15.prepare("SELECT * FROM relay_hot WHERE sub = 'old'").first();
  ok(hotCols.includes("pcs_until") && oldHot.until_at === 5 && oldHot.pcs_until === null, "the table of fast windows gets its new column and keeps its row");
  const tables = (await db15.prepare("SELECT name FROM sqlite_master WHERE type = 'table'").all()).results.map((c) => c.name);
  ok(["servers", "admins", "audit", "admin_devices", "pairing", "portal_tickets", "portal_sessions", "relay", "relay_hot"].every((n) => tables.includes(n)), "every other table is created");
  r = await ask(await fresh("v15b")); ok(r.status === 200 && (await columns(db15)).length === cols.length, "starting again changes nothing");
  // another copy of the service was faster: the column list read is out of date, so adding the columns fails with "duplicate column"
  const staleList = { prepare: (sql) => /PRAGMA table_info\(devices\)/.test(sql) ? { bind: () => ({ all: async () => ({ results: [{ name: "id" }, { name: "sub" }] }) }) } : db15.prepare(sql), batch: (l) => db15.batch(l) };
  r = await ask(await fresh("v15c"), { ...env, DB: staleList }); ok(r.status === 200, "a second copy adding the same columns at the same moment is not an error");
  const brokenAlter = { prepare: (sql) => /ALTER TABLE/.test(sql) ? { run: async () => { throw new Error("D1_ERROR: disk I/O error"); } } : staleList.prepare(sql), batch: (l) => db15.batch(l) };
  const stuck = await quiet(async () => ask(await fresh("v15d"), { ...env, DB: brokenAlter }));
  ok(stuck.value.status === 500 && (await stuck.value.json()).error === "server_error" && stuck.logged.length === 1, "any other failure while upgrading is reported, not hidden");
}
