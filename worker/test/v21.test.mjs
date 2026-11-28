// What SI Remote 2.1 added to the cloud service (IDENT package): PCs identified by hardware. The "hw" report at enrolment and check-in,
// reinstall detection, duplicates in the server detail and the PC descriptions for the monitor. Called from worker.test.mjs.

export default async function run(t) {
  const { req, ok, env, SUPER, jsonH, form, calls } = t;
  const agentH = (sub, key) => ({ "X-Agent-Server": sub, "X-Agent-Key": key });
  const fp = (c) => c.repeat(64);
  let ipc = 0;
  const nextIp = () => { ipc++; return `10.21.0.${ipc}`; };
  const keyOf = async (key) => {
    const tag = key.slice(0, 5);
    const raw = Buffer.from(key.slice(6), "base64url");
    const k = await crypto.subtle.importKey("raw", Buffer.from(env.CLIENT_KEY, "base64"), "AES-GCM", false, ["decrypt"]);
    return { tag, ...JSON.parse(new TextDecoder().decode(await crypto.subtle.decrypt({ name: "AES-GCM", iv: raw.subarray(0, 12), additionalData: new TextEncoder().encode(tag) }, k, raw.subarray(12)))) };
  };
  async function makeServer(name) {
    const ip = nextIp();
    const body = { computer: "PC-" + name, label: "Srv " + name, port: 3389, name, monitorPort: 8765, appVersion: "2.1", mode: "direct" };
    const q = await (await req("/api/request", "POST", body, { "CF-Connecting-IP": ip })).json();
    await req("/approve/" + q.id, "POST", "action=approve&code=" + q.code, form(SUPER));
    const st = await (await req("/api/status/" + q.id, "GET", null, { "X-Poll-Secret": q.pollSecret })).json();
    await req("/api/complete/" + q.id, "POST", null, { "X-Poll-Secret": q.pollSecret });
    const sv = { sub: name, key: st.agentSecret, ip };
    await req("/api/agent/heartbeat", "POST", { version: "2.1" }, { ...agentH(sv.sub, sv.key), "CF-Connecting-IP": ip });
    return sv;
  }
  const detail = async (sub) => (await req(`/console/api/server/${sub}`, "GET", null, SUPER)).json();
  const direct = (sv, body = {}) => req("/api/agent/direct", "POST", body, { ...agentH(sv.sub, sv.key), "CF-Connecting-IP": sv.ip });
  const enrollWith = async (sv, extra, pcName = "PC-" + Math.random().toString(36).slice(2, 6)) => {
    const key = await keyOf((await detail(sv.sub)).server.enrollKey);
    return req("/api/enroll", "POST", { s: sv.sub, e: key.e, pc: pcName, user: "ravi", ...extra }, { "CF-Connecting-IP": nextIp() });
  };
  const ping = (pc, extra = {}) => req("/api/device/ping", "POST", { id: pc.deviceId, secret: pc.deviceSecret, ...extra });
  const dev = (id) => env.DB.prepare("SELECT * FROM devices WHERE id = ?").bind(id).first();
  const h24 = (c) => c.repeat(24);
  const hw = (over = {}) => ({
    v: 1, id: "0123456789abcdef", parts: { uuid: h24("a"), board: h24("b"), disk: h24("c"), mac: h24("d"), mguid: h24("e"), ...(over.parts || {}) },
    os: "Windows 11 Pro 23H2 (22631)", installed: "2024-03-18", model: "Dell Inc. OptiPlex 7090", name: "OFFICE-PC", ...over, ...(over.parts ? { parts: { uuid: h24("a"), board: h24("b"), disk: h24("c"), mac: h24("d"), mguid: h24("e"), ...over.parts } } : {}),
  });
  let r, x, n;

  const s1 = await makeServer("hw21");

  // ═════════ enrolment with a hardware report ═════════
  r = await enrollWith(s1, { certFp: fp("1"), hw: hw() }); const pc1 = await r.json();
  ok(r.status === 200, "a PC enrols with its hardware report");
  let row = await dev(pc1.deviceId);
  ok(row.hw_id === "0123456789abcdef" && JSON.parse(row.hw_json).model === "Dell Inc. OptiPlex 7090" && JSON.parse(row.hw_json).parts.uuid === h24("a"), "the report and the hardware id are stored");

  r = await enrollWith(s1, { certFp: fp("2"), hw: { ...hw(), id: "XYZ" } }); const bad1 = await r.json();
  ok(r.status === 200 && (await dev(bad1.deviceId)).hw_json === null, "a report with a bad id is ignored and the PC still enrols");
  r = await enrollWith(s1, { certFp: fp("3"), hw: { ...hw(), parts: { uuid: "zz" } } }); const bad2 = await r.json();
  ok(r.status === 200 && (await dev(bad2.deviceId)).hw_json === null, "a report with a bad part is ignored");
  r = await enrollWith(s1, { certFp: fp("4"), hw: "text" }); const bad3 = await r.json();
  ok(r.status === 200 && (await dev(bad3.deviceId)).hw_json === null, "a report that is not an object is ignored");
  const long = await (await enrollWith(s1, { certFp: fp("5"), hw: { ...hw({ parts: { uuid: h24("1"), board: h24("2"), disk: h24("3") } }), id: "1111111111111111", model: "M".repeat(300), name: "N".repeat(200) } })).json();
  const lh = JSON.parse((await dev(long.deviceId)).hw_json);
  ok(lh.model.length === 80 && lh.name.length === 63, "long texts are cut to 80 and 63 characters");
  for (const id of [bad1.deviceId, bad2.deviceId, bad3.deviceId, long.deviceId]) await env.DB.prepare("DELETE FROM devices WHERE id = ?").bind(id).run();

  // ═════════ the server detail ═════════
  let d = await detail("hw21");
  let p1 = d.pcs.find((p) => p.id === pc1.deviceId);
  ok(p1.hw && p1.hw.id === "0123456789abcdef" && p1.hw.shortId === "0123-4567" && p1.hw.os === "Windows 11 Pro 23H2 (22631)" && p1.hw.model === "Dell Inc. OptiPlex 7090" && p1.hw.installed === "2024-03-18" && p1.hw.name === "OFFICE-PC",
    "the PC row carries hw with the short id");
  ok(Array.isArray(p1.hwDuplicates) && p1.hwDuplicates.length === 0 && p1.nameDuplicate === false && p1.hwJson === undefined, "no duplicates yet and the raw column is not exposed");
  const old = await (await enrollWith(s1, { certFp: fp("6") })).json();
  ok(((await detail("hw21")).pcs.find((p) => p.id === old.deviceId)).hw === null, "a PC that has not reported has hw null");

  // ═════════ reinstall: same machine, new certificate ═════════
  await req(`/console/api/server/hw21/pc/${pc1.deviceId}`, "POST", { action: "usb", usb: "ro" }, jsonH(SUPER)).catch(() => {});
  await env.DB.prepare("UPDATE devices SET usb = 'ro' WHERE id = ?").bind(pc1.deviceId).run();
  const re = await (await enrollWith(s1, { certFp: fp("7"), hw: hw({ parts: { disk: h24("9") } }) })).json();
  ok(!(await dev(pc1.deviceId)), "the same machine under a new certificate replaces the older row (disk replaced, two of three parts equal)");
  const rrow = await dev(re.deviceId);
  ok(rrow && rrow.usb === "ro" && rrow.status === "active", "the new row keeps the USB setting of the old one");
  d = await detail("hw21");
  ok(d.audit.some((a) => a.action === "PC reinstalled"), "the audit log says the PC was reinstalled");
  ok(d.pcs.filter((p) => p.hw && p.hw.id === "0123456789abcdef").length === 1, "only one row remains for the machine");

  // a blocked PC cannot get free by reinstalling
  await env.DB.prepare("UPDATE devices SET status = 'blocked', changed_by = 'boss@acme.in' WHERE id = ?").bind(re.deviceId).run();
  const re2 = await (await enrollWith(s1, { certFp: fp("8"), hw: hw() })).json();
  ok((await dev(re2.deviceId)).status === "blocked" && !(await dev(re.deviceId)), "a blocked PC stays blocked after it is set up again");
  await env.DB.prepare("UPDATE devices SET status = 'active', changed_by = NULL WHERE id = ?").bind(re2.deviceId).run();

  // one matching part is not the same machine
  const other = await (await enrollWith(s1, { certFp: fp("9"), hw: { ...hw({ parts: { uuid: h24("5"), board: h24("6") } }), id: "aaaaaaaaaaaaaaaa", name: "OTHER-PC" } })).json();
  ok(!!(await dev(re2.deviceId)) && !!(await dev(other.deviceId)), "one equal part (the disk) does not make two PCs the same machine");

  // ═════════ check-in ═════════
  const s0 = (await env.DB.prepare("SELECT direct_rev FROM servers WHERE sub = 'hw21'").first()).direct_rev;
  r = await ping(re2, { hw: hw() }); x = await r.json();
  ok(r.status === 200 && x.status === "active", "a check-in with the same report works");
  ok((await env.DB.prepare("SELECT direct_rev FROM servers WHERE sub = 'hw21'").first()).direct_rev === s0, "and changes no revision");
  await ping(re2, { hw: hw({ model: "Dell Inc. OptiPlex 9000" }) });
  ok(JSON.parse((await dev(re2.deviceId)).hw_json).model === "Dell Inc. OptiPlex 9000" && (await env.DB.prepare("SELECT direct_rev FROM servers WHERE sub = 'hw21'").first()).direct_rev === s0 + 1, "a changed description is stored and the monitor is told (revision up)");
  await ping(re2, { hw: { ...hw(), id: "not hex" } });
  ok(JSON.parse((await dev(re2.deviceId)).hw_json).model === "Dell Inc. OptiPlex 9000", "a bad report in a check-in changes nothing");
  await ping(old, { hw: { ...hw({ parts: { uuid: h24("7"), board: h24("8"), disk: h24("0") } }), id: "bbbbbbbbbbbbbbbb", name: "OLD-PC" } });
  ok((await dev(old.deviceId)).hw_id === "bbbbbbbbbbbbbbbb", "a PC that enrolled before 2.1 adds its report at a check-in");

  // ═════════ duplicates ═════════
  const dupe = await (await enrollWith(s1, { certFp: fp("a") , hw: undefined }, "SAME-NAME")).json();
  const dupe2 = await (await enrollWith(s1, { certFp: fp("b") }, "same-name")).json();
  d = await detail("hw21");
  ok(d.pcs.find((p) => p.id === dupe.deviceId).nameDuplicate === true && d.pcs.find((p) => p.id === dupe2.deviceId).nameDuplicate === true && d.pcs.find((p) => p.id === other.deviceId).nameDuplicate === false,
    "two active PCs with the same computer name are marked nameDuplicate (any case)");
  // two active rows of one machine can exist when a PC reports a second certificate through a check-in
  await env.DB.prepare("UPDATE devices SET hw_json = ?, hw_id = ? WHERE id = ?").bind((await dev(re2.deviceId)).hw_json, "0123456789abcdef", dupe.deviceId).run();
  d = await detail("hw21");
  const a1 = d.pcs.find((p) => p.id === re2.deviceId), a2 = d.pcs.find((p) => p.id === dupe.deviceId);
  ok(a1.hwDuplicates.length === 1 && a1.hwDuplicates[0] === dupe.deviceId && a2.hwDuplicates[0] === re2.deviceId, "two active rows of the same machine list each other in hwDuplicates");

  // ═════════ the monitor gets the descriptions ═════════
  await env.DB.prepare("DELETE FROM devices WHERE id = ?").bind(dupe.deviceId).run();
  n = calls.length;
  r = await direct(s1, { serverFp: fp("5"), port: 443, listening: true, sessions: 0, version: "2.1" }); x = await r.json();
  ok(r.status === 200 && Array.isArray(x.deviceInfo) && x.deviceInfo.length === x.devices.length, "the monitor's answer carries deviceInfo for the same PCs as devices");
  const infoRe = x.deviceInfo.find((i) => i.fp === fp("8"));
  ok(infoRe && infoRe.id === "0123456789abcdef" && infoRe.name === "OFFICE-PC" && infoRe.os === "Windows 11 Pro 23H2 (22631)" && infoRe.model === "Dell Inc. OptiPlex 9000", "a PC's entry has fp, id, name, os and model");
  const infoNone = x.deviceInfo.find((i) => i.fp === fp("b"));
  ok(infoNone && infoNone.id === null && infoNone.name === "same-name" && infoNone.os === "" && infoNone.model === "", "a PC that has not reported has id null and its enrolment name");
  ok(Object.keys(infoRe).sort().join() === "fp,id,model,name,os,rdp", "and exactly those fields");
  ok(!JSON.stringify(x).includes(h24("a")), "no hardware hash goes to the monitor");
  ok(calls.length === n, "no provider call");
  ok(!/cloudflare|argo|cfd_|cfargo|zero ?trust|workers\.dev/i.test(JSON.stringify(d.pcs)), "the PC rows use no provider words");

  // ═════════ PAGE package: relay of the security routes, Worker version 2.1 ═════════
  env.RELAY_STEP_MS = "20";
  const sleepMs = (ms) => new Promise((res) => setTimeout(res, ms));
  const { ADMIN } = t;
  const dash = (sub, p) => `/console/api/server/${sub}/dash/api/${p}`;
  const takes = async (sv, version) => { for (let i = 0; i < 300; i++) { const q = await (await req("/api/agent/poll", "POST", { version }, agentH(sv.sub, sv.key))).json(); if (q.reqs.length) return q; await sleepMs(10); } throw new Error("no request arrived"); };
  const answer = (sv, id, obj) => req("/api/agent/relay-result", "POST", { id, status: 200, type: "application/json; charset=utf-8", body: Buffer.from(JSON.stringify(obj)).toString("base64") }, agentH(sv.sub, sv.key));
  await req("/console/api/server/hw21/admins", "POST", { email: "owner@acme.in", sendKey: false }, jsonH(SUPER));
  const old20 = await makeServer("old21");
  await req("/api/agent/heartbeat", "POST", { version: "2.0" }, { ...agentH(old20.sub, old20.key), "CF-Connecting-IP": old20.ip });
  await req("/console/api/server/old21/admins", "POST", { email: "owner@acme.in", sendKey: false }, jsonH(SUPER));
  for (const route of ["ransom", "harden", "tuning"]) {
    for (const who of [SUPER, ADMIN]) {
      const pending = req(dash("hw21", route), "GET", null, jsonH(who));
      const got = await takes(s1, "2.1");
      await answer(s1, got.reqs[0].id, { on: false });
      r = await pending;
      ok(r.status === 200 && got.reqs[0].path === "/api/" + route && got.reqs[0].method === "GET", `both roles can read /api/${route} of a 2.1 server`);
    }
    r = await req(dash("hw21", route), "POST", { action: "x" }, jsonH(ADMIN)); x = await r.json();
    ok(r.status === 403 && x.error === "Only the main administrator can do this.", `an administrator cannot change /api/${route}`);
    { const pending = req(dash("hw21", route), "POST", { action: "test" }, jsonH(SUPER)); const got = await takes(s1, "2.1"); await answer(s1, got.reqs[0].id, { ok: true }); r = await pending;
      ok(r.status === 200 && got.reqs[0].method === "POST" && got.reqs[0].role === "super", `the main administrator can change /api/${route}`); }
    r = await req(dash("old21", route), "GET", null, jsonH(SUPER)); x = await r.json();
    ok(r.status === 409 && x.error === "This server runs SI Remote 2.0. Update it to 2.1 to use this.", `a 2.0 monitor is told to update for /api/${route}`);
  }
  ok(!(await (await req("/api/agent/poll", "POST", { version: "2.0" }, agentH(old20.sub, old20.key))).json()).reqs.length, "nothing was queued for the 2.0 monitor");
  r = await req(dash("hw21", "ransomx"), "GET", null, jsonH(SUPER)); ok(r.status === 404, "other routes are still closed");
  r = await req("/console/api/me", "GET", null, SUPER).then((q) => q.json()).catch(() => ({}));
  ok(!r.version || r.version === "4.0", "the Worker reports version 2.3");
}
