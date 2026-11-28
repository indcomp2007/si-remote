// What SI Remote 1.9 added to the cloud service: the new relay routes and their version gate, who may use them, wiping of
// passwords from the relay table, and the switch that lets people save their Windows password on their PC.
// Called from worker.test.mjs with that file's helpers.

export default async function run(t) {
  const { req, ok, env, SUPER, ADMIN, STRANGER, jsonH, form } = t;
  const agentH = (sub, key) => ({ "X-Agent-Server": sub, "X-Agent-Key": key });
  const sleepMs = (ms) => new Promise((res) => setTimeout(res, ms));
  const dash = (sub, x) => `/console/api/server/${sub}/dash/api/${x}`;
  let ipc = 0;
  async function makeServer(name, appVersion) {
    ipc++;
    const q = await (await req("/api/request", "POST", { computer: "PC-" + name, label: "Srv " + name, port: 3389, name, monitorPort: 8765, appVersion }, { "CF-Connecting-IP": `10.19.0.${ipc}` })).json();
    await req("/approve/" + q.id, "POST", "action=approve&code=" + q.code, form(SUPER));
    const stx = await (await req("/api/status/" + q.id, "GET", null, { "X-Poll-Secret": q.pollSecret })).json();
    await req("/api/complete/" + q.id, "POST", null, { "X-Poll-Secret": q.pollSecret });
    await req("/api/agent/heartbeat", "POST", { version: appVersion }, agentH(name, stx.agentSecret));
    await req(`/console/api/server/${name}/admins`, "POST", { email: "owner@acme.in", sendKey: false }, jsonH(SUPER));
    return { sub: name, key: stx.agentSecret, version: appVersion };
  }
  async function agentTakes(sv, tries = 300) {
    for (let i = 0; i < tries; i++) {
      const r = await (await req("/api/agent/poll", "POST", { version: sv.version }, agentH(sv.sub, sv.key))).json();
      if (r.reqs && r.reqs.length) return r;
      await sleepMs(10);
    }
    throw new Error("the simulated server never received a request");
  }
  const answer = (sv, id, obj) => req("/api/agent/relay-result", "POST",
    { id, status: 200, type: "application/json; charset=utf-8", body: Buffer.from(JSON.stringify(obj)).toString("base64") }, agentH(sv.sub, sv.key));
  async function relayed(sv, askWith, reply) {
    const pending = askWith();
    const got = await agentTakes(sv);
    await answer(sv, got.reqs[0].id, reply);
    return { got: got.reqs[0], res: await pending };
  }
  env.RELAY_STEP_MS = "20";
  let r, x, got;
  const old = await makeServer("old19", "1.6");
  const mon = await makeServer("new19", "1.9");

  // version gate
  for (const [m, p] of [["GET", "winusers"], ["GET", "passpolicy"], ["GET", "backup"], ["POST", "winuser"], ["POST", "passpolicy"], ["POST", "backup"]]) {
    r = await req(dash("old19", p), m, m === "POST" ? {} : null, jsonH(SUPER)); x = await r.json();
    ok(r.status === 409 && x.error === "This server runs SI Remote 1.6. Update it to 1.9 to use this.", `a 1.6 server says to update for ${m} ${p}`);
  }
  const none = await (await req("/api/agent/poll", "POST", { version: "1.6" }, agentH(old.sub, old.key))).json();
  ok(none.reqs.length === 0, "nothing was queued by those refusals");

  // role gates (admin of the server is refused before anything is queued)
  for (const [m, p] of [["GET", "network"], ["GET", "network.csv"]]) {
    r = await req(dash("new19", p), m, null, jsonH(ADMIN)); x = await r.json();
    ok(r.status === 403 && x.error === "Only the main administrator can see this.", `an administrator cannot ${m} ${p}`);
  }
  for (const [m, p] of [["GET", "backup"], ["POST", "backup"], ["POST", "winuser"], ["POST", "passpolicy"]]) {
    r = await req(dash("new19", p), m, m === "POST" ? { action: "x" } : null, jsonH(ADMIN)); x = await r.json();
    ok(r.status === 403 && x.error === "Only the main administrator can do this.", `an administrator cannot ${m} ${p}`);
  }
  const quiet = await (await req("/api/agent/poll", "POST", { version: "1.9" }, agentH(mon.sub, mon.key))).json();
  ok(quiet.reqs.length === 0 || quiet.reqs.every((q) => q.path === "/api/network"), "no refused request reached the server");
  await sleepMs(50);
  // administrators may read the two lists
  for (const p of ["winusers", "passpolicy"]) {
    ({ got, res: r } = await relayed(mon, () => req(dash("new19", p), "GET", null, jsonH(ADMIN)), { users: [] }));
    ok(r.status === 200 && got.path === "/api/" + p && got.role === "admin", `an administrator can read ${p}`);
  }
  ({ got, res: r } = await relayed(mon, () => req(dash("new19", "network"), "GET", null, jsonH(SUPER)), { devices: [] }));
  ok(r.status === 200 && got.path === "/api/network", "the main administrator can see the network");

  // body is wiped when the server takes the request; the answer is wiped once read
  const secretBody = { action: "create", name: "priya", password: "Sup3r-Secret!" };
  const pending = req(dash("new19", "winuser"), "POST", secretBody, jsonH(SUPER));
  await sleepMs(60);
  const queued = await env.DB.prepare("SELECT body FROM relay WHERE sub = 'new19' AND path = '/api/winuser'").first();
  ok(queued && /Sup3r-Secret/.test(queued.body || ""), "the request waits in the table until the server takes it");
  got = await agentTakes(mon);
  ok(got.reqs[0].path === "/api/winuser" && JSON.parse(got.reqs[0].body).password === "Sup3r-Secret!", "the server receives the full request");
  const taken = await env.DB.prepare("SELECT body FROM relay WHERE id = ?").bind(got.reqs[0].id).first();
  ok(taken && taken.body === null, "the request body is wiped as soon as it is handed over");
  await answer(mon, got.reqs[0].id, { ok: true, generatedPassword: "Abc123xyz" });
  r = await pending; x = await r.json();
  ok(r.status === 200 && x.generatedPassword === "Abc123xyz", "the admin gets the answer");
  const done = await env.DB.prepare("SELECT body, result FROM relay WHERE id = ?").bind(got.reqs[0].id).first();
  ok(done && done.body === null && done.result === null, "body and answer are both wiped after the answer was read");
  ({ got, res: r } = await relayed(mon, () => req(dash("new19", "backup"), "GET", null, jsonH(SUPER)), { jobs: [] }));
  const bk = await env.DB.prepare("SELECT result, ckey FROM relay WHERE id = ?").bind(got.id).first();
  ok(r.status === 200 && bk.result === null && bk.ckey === null, "the backup list is not kept or shared");
  ({ got, res: r } = await relayed(mon, () => req(dash("new19", "winusers"), "GET", null, jsonH(SUPER)), { users: [{ name: "a" }] }));
  const wu = await env.DB.prepare("SELECT result, ckey FROM relay WHERE id = ?").bind(got.id).first();
  ok(r.status === 200 && wu.result === null && wu.ckey === null, "the Windows users list is wiped and never cached");
  const again = req(dash("new19", "winusers"), "GET", null, jsonH(SUPER));
  const got2 = await agentTakes(mon);
  ok(got2.reqs.length === 1, "a second read asks the server again");
  await answer(mon, got2.reqs[0].id, { users: [] }); await again;
  const audits = await env.DB.prepare("SELECT detail, action FROM audit").all();
  ok(!audits.results.some((a) => /Sup3r-Secret|Abc123xyz/.test(a.detail + a.action)), "no password appears in the activity log");

  // remember switch
  x = await (await req("/console/api/server/new19", "GET", null, jsonH(SUPER))).json();
  ok(x.server.allowRemember === true, "people may save their Windows password by default");
  const enrollKeyOf = async () => {
    const key = (await (await req("/console/api/server/new19", "GET", null, jsonH(SUPER))).json()).server.enrollKey;
    const raw = Buffer.from(key.slice(6), "base64url");
    const k = await crypto.subtle.importKey("raw", Buffer.from(env.CLIENT_KEY, "base64"), "AES-GCM", false, ["decrypt"]);
    return JSON.parse(new TextDecoder().decode(await crypto.subtle.decrypt({ name: "AES-GCM", iv: raw.subarray(0, 12), additionalData: new TextEncoder().encode("SIRK1") }, k, raw.subarray(12)))).e;
  };
  const e = await (await req("/api/enroll", "POST", { s: "new19", e: await enrollKeyOf(), pc: "PC19", user: "ravi" }, { "CF-Connecting-IP": "10.19.9.9" })).json();
  const ping = async () => (await req("/api/device/ping", "POST", { id: e.deviceId, secret: e.clientSecret })).json();
  x = await ping(); ok(x.remember === true, "the PC is told it may remember");
  r = await req("/console/api/server/new19/pc-options", "POST", { allowRemember: "no" }, jsonH(SUPER)); ok(r.status === 400, "only on or off is accepted");
  r = await req("/console/api/server/new19/pc-options", "POST", { allowRemember: false }, jsonH(ADMIN)); x = await r.json();
  ok(r.status === 200 && x.ok === true, "an administrator of the server switches it off");
  x = await (await req("/console/api/server/new19", "GET", null, jsonH(SUPER))).json();
  ok(x.server.allowRemember === false, "the server detail shows it off");
  x = await ping(); ok(x.remember === false, "the PC is told it may not remember");
  const aud = x2 => x2.audit.filter((a) => a.action === "PC options changed");
  ok(aud(await (await req("/console/api/server/new19", "GET", null, jsonH(SUPER))).json()).length === 1, "the change is in the activity log");
  r = await req("/console/api/server/old19/pc-options", "POST", { allowRemember: false }, jsonH(STRANGER));
  ok(r.status === 404 || r.status === 403, "someone without access to the server cannot change it");
  r = await req("/console/api/server/new19/pc-options", "POST", { allowRemember: true }, jsonH(SUPER));
  x = await ping(); ok(x.remember === true, "and back on");
}
