// What SI Remote 2.2 added to the cloud service (PAGE package): the hotkey of each PC (column, ping answer, console route, batch, server
// detail, audit), the relay of /api/quota behind a 2.2 monitor, the alert label and the Worker version. Called from worker.test.mjs.

export default async function run(t) {
  const { req, ok, env, SUPER, ADMIN, jsonH, form, mails } = t;
  const agentH = (sub, key) => ({ "X-Agent-Server": sub, "X-Agent-Key": key });
  let ipc = 0, cfc = 16;
  const nextIp = () => { ipc++; return `10.22.0.${ipc}`; };
  const keyOf = async (key) => {
    const tag = key.slice(0, 5);
    const raw = Buffer.from(key.slice(6), "base64url");
    const k = await crypto.subtle.importKey("raw", Buffer.from(env.CLIENT_KEY, "base64"), "AES-GCM", false, ["decrypt"]);
    return { tag, ...JSON.parse(new TextDecoder().decode(await crypto.subtle.decrypt({ name: "AES-GCM", iv: raw.subarray(0, 12), additionalData: new TextEncoder().encode(tag) }, k, raw.subarray(12)))) };
  };
  async function makeServer(name, version = "2.2") {
    const ip = nextIp();
    const q = await (await req("/api/request", "POST", { computer: "PC-" + name, label: "Srv " + name, port: 3389, name, monitorPort: 8765, appVersion: version, mode: "direct" }, { "CF-Connecting-IP": ip })).json();
    await req("/approve/" + q.id, "POST", "action=approve&code=" + q.code, form(SUPER));
    const st = await (await req("/api/status/" + q.id, "GET", null, { "X-Poll-Secret": q.pollSecret })).json();
    await req("/api/complete/" + q.id, "POST", null, { "X-Poll-Secret": q.pollSecret });
    const sv = { sub: name, key: st.agentSecret, ip, version };
    await req("/api/agent/heartbeat", "POST", { version }, { ...agentH(sv.sub, sv.key), "CF-Connecting-IP": ip });
    return sv;
  }
  const detail = async (sub) => (await req(`/console/api/server/${sub}`, "GET", null, SUPER)).json();
  const enroll = async (sv, pcName, extra = {}) => {
    const key = await keyOf((await detail(sv.sub)).server.enrollKey);
    return (await req("/api/enroll", "POST", { s: sv.sub, e: key.e, pc: pcName, user: "ravi", certFp: (++cfc).toString(16).padStart(2, "0").repeat(32), ...extra }, { "CF-Connecting-IP": nextIp() })).json();
  };
  const ping = (pc, extra = {}) => req("/api/device/ping", "POST", { id: pc.deviceId, secret: pc.deviceSecret, ...extra });
  const dev = (id) => env.DB.prepare("SELECT * FROM devices WHERE id = ?").bind(id).first();
  const BAD = "Use Ctrl or Alt plus a letter, digit or F1\u2013F12, for example Ctrl+Alt+Q.";
  let r, x;

  const s = await makeServer("hk22");
  await req("/console/api/server/hk22/admins", "POST", { email: "owner@acme.in", sendKey: false }, jsonH(SUPER));
  const a = await enroll(s, "HK-A"), b = await enroll(s, "HK-B"), c = await enroll(s, "HK-C");

  // ═════════ column, ping answer, server detail ═════════
  ok((await dev(a.deviceId)).hotkey === "Ctrl+Alt+Q", "a new PC has the default hotkey Ctrl+Alt+Q in its row");
  x = await (await ping(a)).json();
  ok(x.hotkey === "Ctrl+Alt+Q" && x.usb === "allow" && x.status === "active", "the ping answer carries hotkey next to usb");
  let d = await detail("hk22");
  ok(d.pcs.every((p) => p.hotkey === "Ctrl+Alt+Q"), "the server detail rows carry hotkey");

  // ═════════ the per-PC route ═════════
  const route = (id, body, who = SUPER) => req(`/console/api/server/hk22/pc/${id}/hotkey`, "POST", body, jsonH(who));
  r = await route(a.deviceId, { hotkey: "Ctrl+Shift+F9" }); x = await r.json();
  ok(r.status === 200 && x.ok === true && x.hotkey === "Ctrl+Shift+F9", "a hotkey is set");
  ok((await dev(a.deviceId)).hotkey === "Ctrl+Shift+F9", "and stored");
  ok((await (await ping(a)).json()).hotkey === "Ctrl+Shift+F9", "the PC learns it with its next ping");
  ok((await dev(b.deviceId)).hotkey === "Ctrl+Alt+Q", "other PCs are not touched");
  d = await detail("hk22");
  ok(d.pcs.find((p) => p.id === a.deviceId).hotkey === "Ctrl+Shift+F9", "the server detail shows it");
  ok(d.audit.some((e) => e.action === "Hotkey set" && e.detail === "Hotkey of PC HK-A set to Ctrl+Shift+F9"), "the audit line says: Hotkey of PC X set to Y");
  const hot = await env.DB.prepare("SELECT pcs_until FROM relay_hot WHERE sub = 'hk22'").first();
  ok(hot && hot.pcs_until > Date.now(), "the PCs of the server check in fast afterwards, like after a USB change");
  x = await (await ping(a)).json();
  ok(x.next === 15, "(the fast check-in is 15 seconds)");

  r = await route(b.deviceId, { hotkey: " alt + shift+f9 " }); x = await r.json();
  ok(r.status === 200 && x.hotkey === "Alt+Shift+F9" && (await dev(b.deviceId)).hotkey === "Alt+Shift+F9", "case and spaces are ignored; the canonical form is stored");
  r = await route(b.deviceId, { hotkey: "win+alt+ctrl+q" }); x = await r.json();
  ok(x.hotkey === "Ctrl+Alt+Win+Q", "modifiers are written in the order Ctrl, Alt, Shift, Win");
  const lines = (await detail("hk22")).audit.filter((e) => e.action === "Hotkey set").length;
  await route(b.deviceId, { hotkey: "Ctrl+Alt+Win+Q" });
  ok((await detail("hk22")).audit.filter((e) => e.action === "Hotkey set").length === lines, "setting the same value again writes no new line");

  // refusals
  for (const bad of ["Q", "Shift+Q", "Win+Q", "Ctrl+C", "Ctrl+V", "Ctrl+X", "Ctrl+Z", "Ctrl+A", "Ctrl+S", "Alt+F4", "Win+L", "Ctrl+Win+L", "Ctrl+Alt+Delete", "Ctrl+Shift+Esc", "Alt+Tab",
    "Ctrl+Ctrl+Q", "Ctrl+Alt+Q+W", "Ctrl+Alt+", "Ctrl+Alt+F13", "Ctrl+Alt+F0", "Ctrl+Alt+AB", "Ctrl+Alt+-", "Ctrl+Fn+Q", "", "Ctrl+Alt+Q;", "Control+Alt+Q+"]) {
    r = await route(c.deviceId, { hotkey: bad }); x = await r.json();
    ok(r.status === 400 && x.error === BAD, `"${bad}" is refused with the agreed sentence`);
  }
  for (const odd of [undefined, null, 5, ["Ctrl+Alt+Q"], {}]) { r = await route(c.deviceId, { hotkey: odd }); ok(r.status === 400, "a value that is not text is refused: " + JSON.stringify(odd)); }
  ok((await dev(c.deviceId)).hotkey === "Ctrl+Alt+Q", "a refused value changes nothing");
  // allowed ones that look close to refused ones
  for (const good of ["Ctrl+Shift+Z", "Ctrl+Alt+C", "Alt+Shift+F4", "Ctrl+Alt+F12", "Alt+1", "Ctrl+0", "Ctrl+Shift+S", "Alt+Win+Q", "Ctrl+Win+Shift+Alt+9"]) {
    r = await route(c.deviceId, { hotkey: good }); ok(r.status === 200, `"${good}" is allowed`);
  }
  r = await route("f".repeat(24), { hotkey: "Ctrl+Alt+Q" }); ok(r.status === 404, "an unknown PC is 404");
  r = await route(c.deviceId, { hotkey: "Ctrl+Alt+Q" }, ADMIN); ok(r.status === 200 || r.status === 404, "an administrator of the server may use the route (or does not see it)");
  r = await req(`/console/api/server/hk22/pc/${c.deviceId}/hotkey`, "POST", { hotkey: "Ctrl+Alt+Q" }, { ...jsonH(SUPER), Origin: "https://evil.example" }); ok(r.status === 403, "a request from another site is refused");
  r = await req(`/console/api/server/hk22/pc/${c.deviceId}/hotkey`, "POST", { hotkey: "Ctrl+Alt+Q" }, jsonH(t.STRANGER)); ok(r.status === 403 || r.status === 404, "a stranger is refused");
  r = await req(`/console/api/server/nope22/pc/${c.deviceId}/hotkey`, "POST", { hotkey: "Ctrl+Alt+Q" }, jsonH(SUPER)); ok(r.status === 404, "an unknown server is 404");
  const other = await makeServer("hk22b"); const oc = await enroll(other, "OTHER-PC");
  r = await route(oc.deviceId, { hotkey: "Ctrl+Alt+Q" }); ok(r.status === 404, "a PC of another server is 404 on this one");

  // ═════════ the batch (Set for all PCs) ═════════
  const ids = [a.deviceId, b.deviceId, c.deviceId];
  r = await req("/console/api/server/hk22/pcs/batch", "POST", { ids, action: "hotkey", hotkey: "alt + f9" }, jsonH(SUPER)); x = await r.json();
  ok(r.status === 200 && x.changed === 3 && x.hotkey === "Alt+F9", "the batch sets the hotkey of every PC");
  for (const id of ids) ok((await dev(id)).hotkey === "Alt+F9", "stored for " + id.slice(0, 4));
  ok((await dev(oc.deviceId)).hotkey === "Ctrl+Alt+Q", "PCs of other servers are not touched");
  const dl = (await detail("hk22")).audit.filter((e) => e.action === "Hotkey set" && /set to Alt\+F9$/.test(e.detail));
  ok(dl.length === 3 && dl.some((e) => e.detail === "Hotkey of PC HK-B set to Alt+F9"), "one audit line per changed PC");
  r = await req("/console/api/server/hk22/pcs/batch", "POST", { ids, action: "hotkey", hotkey: "Alt+F9" }, jsonH(SUPER)); x = await r.json();
  ok(x.changed === 0, "nothing changes the second time");
  r = await req("/console/api/server/hk22/pcs/batch", "POST", { ids, action: "hotkey", hotkey: "Ctrl+C" }, jsonH(SUPER)); x = await r.json();
  ok(r.status === 400 && x.error === BAD, "the batch refuses a bad hotkey");
  r = await req("/console/api/server/hk22/pcs/batch", "POST", { ids, action: "hotkey" }, jsonH(SUPER)); ok(r.status === 400, "and a missing one");
  r = await req("/console/api/server/hk22/pcs/batch", "POST", { ids, action: "hotkeys", hotkey: "Alt+F9" }, jsonH(SUPER)); ok(r.status === 400, "an unknown action is still refused");

  // ═════════ a bad stored value never reaches the PC; a PC set up again keeps its hotkey ═════════
  await env.DB.prepare("UPDATE devices SET hotkey = 'rubbish' WHERE id = ?").bind(c.deviceId).run();
  ok((await (await ping(c)).json()).hotkey === "Ctrl+Alt+Q", "a damaged stored value is answered as the default");
  await env.DB.prepare("UPDATE devices SET hotkey = 'Ctrl+Alt+Q' WHERE id = ?").bind(c.deviceId).run();
  const hwx = { v: 1, id: "22334455aabbccdd", parts: { uuid: "a".repeat(24), board: "b".repeat(24), disk: "c".repeat(24), mac: "d".repeat(24), mguid: "e".repeat(24) }, os: "Windows 11", installed: "2024-03-18", model: "Dell", name: "HW-PC" };
  const h1 = await enroll(s, "HW-PC", { hw: hwx });
  await route(h1.deviceId, { hotkey: "Ctrl+Alt+J" });
  const h2 = await enroll(s, "HW-PC", { hw: hwx, certFp: "cd".repeat(32) });
  ok(!(await dev(h1.deviceId)) && (await dev(h2.deviceId)).hotkey === "Ctrl+Alt+J", "the same machine set up again keeps its hotkey");

  // ═════════ relay of /api/quota ═════════
  env.RELAY_STEP_MS = "20";
  const sleepMs = (ms) => new Promise((res) => setTimeout(res, ms));
  const dash = (sub, p) => `/console/api/server/${sub}/dash/api/${p}`;
  const takes = async (sv) => { for (let i = 0; i < 300; i++) { const q = await (await req("/api/agent/poll", "POST", { version: sv.version }, agentH(sv.sub, sv.key))).json(); if (q.reqs.length) return q; await sleepMs(10); } throw new Error("no request arrived"); };
  const answer = (sv, id, obj) => req("/api/agent/relay-result", "POST", { id, status: 200, type: "application/json; charset=utf-8", body: Buffer.from(JSON.stringify(obj)).toString("base64") }, agentH(sv.sub, sv.key));
  const old = await makeServer("old22", "2.1");
  await req("/console/api/server/hk22/admins", "POST", { email: "owner@acme.in", sendKey: false }, jsonH(SUPER));
  const quota = { items: [{ user: "accounts1", name: "Accounts", path: "D:\\Data", letter: "Z", usedMb: 18500.5, quotaMb: 20480, percent: 90, state: "warn", checkedAt: "2026-10-27T10:00:00Z" }], canManage: true };
  for (const who of [SUPER, ADMIN]) {
    const pending = req(dash("hk22", "quota"), "GET", null, jsonH(who));
    const got = await takes(s);
    await answer(s, got.reqs[0].id, quota);
    r = await pending; x = await r.json();
    ok(r.status === 200 && got.reqs[0].path === "/api/quota" && got.reqs[0].method === "GET" && x.items[0].letter === "Z", "both roles can read /api/quota of a 2.2 server");
  }
  r = await req(dash("hk22", "quota"), "POST", {}, jsonH(SUPER)); ok(r.status === 404, "/api/quota cannot be posted to");
  r = await req(dash("old22", "quota"), "GET", null, jsonH(SUPER)); x = await r.json();
  ok(r.status === 409 && x.error === "This server runs SI Remote 2.1. Update it to 2.2 to use this.", "a 2.1 monitor is told to update for /api/quota");
  ok(!(await (await req("/api/agent/poll", "POST", { version: "2.1" }, agentH(old.sub, old.key))).json()).reqs.length, "nothing was queued for the 2.1 monitor");

  // ═════════ the alert label and the version ═════════
  const before = mails.length;
  await req("/api/agent/heartbeat", "POST", { version: "2.2", alerts: [{ id: "0123456789ab", kind: "quota", text: "Accounts (Z:) of accounts1 is 92% full.", at: Date.now() }] }, { ...agentH(s.sub, s.key), "CF-Connecting-IP": s.ip });
  const m = mails.slice(before).find((q) => /92% full/.test(Buffer.from(String(q.raw).split("\r\n\r\n")[1].replace(/\r\n/g, ""), "base64").toString("utf8")));
  ok(!!m, "a quota alert is e-mailed");
  ok(m && Buffer.from(String(m.raw).split("\r\n\r\n")[1].replace(/\r\n/g, ""), "base64").toString("utf8").includes("Folder quota"), "and labelled Folder quota");
  const pg = await (await req("/console", "GET", null, SUPER)).text();
  ok(pg.includes('<meta name="sir-version" content="4.0">') && /Show IDs/.test(pg) && /Set hotkey for all PCs/.test(pg), "the page served is the 2.3 page with the 2.2 parts");
  ok(!/tunnel|cloudflare|https?:\/\//i.test(pg.slice(pg.indexOf("<body"), pg.indexOf("<script")) ), "no forbidden words in the page's visible markup");
}
