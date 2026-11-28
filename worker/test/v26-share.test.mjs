// What SI Remote 2.6 (package FILES+PRINT) added to the cloud service: the sharing defaults of a server (files, printing, copy and paste) —
// reported by its monitor at the heartbeat ("share"), kept in the server's stats in a known shape, handed to every PC of that server in its
// check-in answer ("share"), and the relay of /api/share (GET both roles, POST the main administrator only, 2.6 monitors only). Called from worker.test.mjs.

export default async function run(t) {
  const { req, ok, env, SUPER, ADMIN, jsonH, form } = t;
  const agentH = (sub, key) => ({ "X-Agent-Server": sub, "X-Agent-Key": key });
  let ipc = 0, cfc = 96;
  const nextIp = () => { ipc++; return `10.26.1.${ipc}`; };
  const keyOf = async (key) => {
    const tag = key.slice(0, 5);
    const raw = Buffer.from(key.slice(6), "base64url");
    const k = await crypto.subtle.importKey("raw", Buffer.from(env.CLIENT_KEY, "base64"), "AES-GCM", false, ["decrypt"]);
    return { tag, ...JSON.parse(new TextDecoder().decode(await crypto.subtle.decrypt({ name: "AES-GCM", iv: raw.subarray(0, 12), additionalData: new TextEncoder().encode(tag) }, k, raw.subarray(12)))) };
  };
  async function makeServer(name, version = "2.6") {
    const ip = nextIp();
    const q = await (await req("/api/request", "POST", { computer: "PC-" + name, label: "Srv " + name, port: 3389, name, monitorPort: 8765, appVersion: version, mode: "direct" }, { "CF-Connecting-IP": ip })).json();
    await req("/approve/" + q.id, "POST", "action=approve&code=" + q.code, form(SUPER));
    const st = await (await req("/api/status/" + q.id, "GET", null, { "X-Poll-Secret": q.pollSecret })).json();
    await req("/api/complete/" + q.id, "POST", null, { "X-Poll-Secret": q.pollSecret });
    const sv = { sub: name, key: st.agentSecret, ip, version };
    await req("/api/agent/heartbeat", "POST", { version }, { ...agentH(sv.sub, sv.key), "CF-Connecting-IP": ip });
    return sv;
  }
  const heartbeat = (sv, body) => req("/api/agent/heartbeat", "POST", { version: sv.version, cpu: 2, ...body }, { ...agentH(sv.sub, sv.key), "CF-Connecting-IP": sv.ip });
  const detail = async (sub) => (await req(`/console/api/server/${sub}`, "GET", null, SUPER)).json();
  const enroll = async (sv, pcName) => {
    const key = await keyOf((await detail(sv.sub)).server.enrollKey);
    return (await req("/api/enroll", "POST", { s: sv.sub, e: key.e, pc: pcName, user: "ravi", certFp: (++cfc).toString(16).padStart(2, "0").repeat(32) }, { "CF-Connecting-IP": nextIp() })).json();
  };
  const ping = (pc, extra = {}) => req("/api/device/ping", "POST", { id: pc.deviceId, secret: pc.deviceSecret, ...extra });
  const row = (sub) => env.DB.prepare("SELECT * FROM servers WHERE sub = ?").bind(sub).first();
  let r, x;

  // ═════════ the check-in answer carries the server's sharing defaults ═════════
  const s = await makeServer("sh26");
  const a = await enroll(s, "SH-A");
  x = await (await ping(a)).json();
  ok(x.share && x.share.transfer === true && x.share.print === true && x.share.clipboard === "on", "a server that has not reported sharing yet: everything on (files, printing, copy and paste)");

  r = await heartbeat(s, { share: { transfer: false, print: true, clipboard: "text" } }); ok(r.status === 200, "a heartbeat with share:{…} is accepted");
  x = JSON.parse((await row(s.sub)).stats);
  ok(x.share && x.share.transfer === false && x.share.print === true && x.share.clipboard === "text", "the share part is kept in the server's stats");
  x = await (await ping(a)).json();
  ok(x.share.transfer === false && x.share.print === true && x.share.clipboard === "text", "the PC learns the defaults at its next check-in");

  await heartbeat(s, { share: { transfer: "yes", print: 0, clipboard: "files" } });
  x = await (await ping(a)).json();
  ok(x.share.transfer === true && x.share.print === true && x.share.clipboard === "on", "odd values become the open defaults (only false switches a part off; only on, text or off are clipboard words)");
  await heartbeat(s, { share: [1, 2] });
  x = await (await ping(a)).json();
  ok(x.share.transfer === true && x.share.print === true && x.share.clipboard === "on", "a share part that is not an object is the open defaults");
  await heartbeat(s, { share: { transfer: false, print: false, clipboard: "off" } });
  x = await (await ping(a)).json();
  ok(x.share.transfer === false && x.share.print === false && x.share.clipboard === "off", "all three off travel as they are");
  await heartbeat(s, { cpu: 3 });
  x = await (await ping(a)).json();
  ok(x.share.transfer === true && x.share.clipboard === "on", "a report without share (an older monitor, or one that dropped it) goes back to the open defaults");
  ok(JSON.stringify(x.share) === JSON.stringify({ transfer: true, print: true, clipboard: "on" }), "the share part has exactly the three fields");

  // ═════════ the relay of /api/share ═════════
  env.RELAY_STEP_MS = "20";
  const sleepMs = (ms) => new Promise((res) => setTimeout(res, ms));
  const dash = (sub, p) => `/console/api/server/${sub}/dash/api/${p}`;
  const takes = async (sv) => { for (let i = 0; i < 300; i++) { const q = await (await req("/api/agent/poll", "POST", { version: sv.version }, agentH(sv.sub, sv.key))).json(); if (q.reqs.length) return q; await sleepMs(10); } throw new Error("no request arrived"); };
  const answer = (sv, id, obj) => req("/api/agent/relay-result", "POST", { id, status: 200, type: "application/json; charset=utf-8", body: Buffer.from(JSON.stringify(obj)).toString("base64") }, agentH(sv.sub, sv.key));
  await req("/console/api/server/sh26/admins", "POST", { email: "owner@acme.in", sendKey: false }, jsonH(SUPER));
  const view = { share: { transfer: true, print: false, clipboard: "text" }, textSupported: true, canManage: true, people: 1, note: "PCs learn a change at their next check-in; people see it when they connect again." };
  for (const who of [SUPER, ADMIN]) {
    const pending = req(dash("sh26", "share"), "GET", null, jsonH(who));
    const got = await takes(s);
    await answer(s, got.reqs[0].id, view);
    r = await pending; x = await r.json();
    ok(r.status === 200 && got.reqs[0].path === "/api/share" && got.reqs[0].method === "GET" && x.share.clipboard === "text" && x.textSupported === true, "both roles can read /api/share of a 2.6 server");
  }
  {
    const pending = req(dash("sh26", "share"), "POST", { print: true }, jsonH(SUPER));
    const got = await takes(s);
    ok(got.reqs[0].path === "/api/share" && got.reqs[0].method === "POST" && JSON.parse(got.reqs[0].body).print === true, "the main administrator's POST reaches the monitor with its body");
    await answer(s, got.reqs[0].id, { ok: true, share: { transfer: true, print: true, clipboard: "text" }, textSupported: true, canManage: true, people: 1 });
    r = await pending; x = await r.json();
    ok(r.status === 200 && x.ok === true && x.share.print === true, "and the answer comes back");
  }
  r = await req(dash("sh26", "share"), "POST", { print: false }, jsonH(ADMIN)); x = await r.json();
  ok(r.status === 403 && x.error === "Only the main administrator can do this.", "an admin cannot change the sharing defaults");
  ok(!(await (await req("/api/agent/poll", "POST", { version: "2.6" }, agentH(s.sub, s.key))).json()).reqs.length, "(nothing was queued for that)");

  const old = await makeServer("sh25", "2.5");
  r = await req(dash("sh25", "share"), "GET", null, jsonH(SUPER)); x = await r.json();
  ok(r.status === 409 && x.error === "This server runs SI Remote 2.5. Update it to 2.6 to use this.", "a 2.5 monitor is told to update for /api/share");
  ok(!(await (await req("/api/agent/poll", "POST", { version: "2.5" }, agentH(old.sub, old.key))).json()).reqs.length, "nothing was queued for the 2.5 monitor");
  const b = await enroll(old, "SH-OLD");
  x = await (await ping(b)).json();
  ok(x.share && x.share.transfer === true && x.share.print === true && x.share.clipboard === "on", "a PC of a 2.5 server gets the open defaults (its own program shares as before)");

  // ═════════ nothing a PC or the page reads names the private connection ═════════
  ok(!/tunnel|cloudflare/i.test(JSON.stringify(x.share)), "the share part carries no forbidden words");
}
