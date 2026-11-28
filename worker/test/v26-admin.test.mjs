// What SI Remote 2.6 (packages MSG + ADMIN) added to the cloud service: the relay of /api/message (both roles), /api/power and /api/accounts/bulk
// (the main administrator only; a 2.5 monitor is told to update), GET /console/api/clients (the servers grouped by client) and
// POST /console/api/client/<name>/bulk (one request fanned out to every server of a client, answered per server). Called from worker.test.mjs.

export default async function run(t) {
  const { req, ok, env, SUPER, ADMIN, jsonH, form, calls } = t;
  const agentH = (sub, key) => ({ "X-Agent-Server": sub, "X-Agent-Key": key });
  let ipc = 0;
  const nextIp = () => { ipc++; return `10.26.0.${ipc}`; };
  async function makeServer(name, version, client) {
    const ip = nextIp();
    const q = await (await req("/api/request", "POST", { computer: "PC-" + name, label: "Srv " + name, port: 3389, name, monitorPort: 8765, appVersion: version, mode: "direct" }, { "CF-Connecting-IP": ip })).json();
    if (client) await req("/console/api/approve/" + q.id, "POST", { action: "approve", code: q.code, client }, jsonH(SUPER));
    else await req("/approve/" + q.id, "POST", "action=approve&code=" + q.code, form(SUPER));
    const st = await (await req("/api/status/" + q.id, "GET", null, { "X-Poll-Secret": q.pollSecret })).json();
    await req("/api/complete/" + q.id, "POST", null, { "X-Poll-Secret": q.pollSecret });
    const sv = { sub: name, key: st.agentSecret, ip };
    await req("/api/agent/heartbeat", "POST", { version }, { ...agentH(sv.sub, sv.key), "CF-Connecting-IP": ip });
    return sv;
  }
  env.RELAY_STEP_MS = "20";
  const sleepMs = (ms) => new Promise((res) => setTimeout(res, ms));
  const dash = (sub, p) => `/console/api/server/${sub}/dash${p}`;
  const takes = async (sv, version) => { for (let i = 0; i < 300; i++) { const q = await (await req("/api/agent/poll", "POST", { version }, agentH(sv.sub, sv.key))).json(); if (q.reqs.length) return q; await sleepMs(10); } throw new Error("no request arrived for " + sv.sub); };
  const answer = (sv, id, obj, status = 200) => req("/api/agent/relay-result", "POST", { id, status, type: "application/json; charset=utf-8", body: Buffer.from(JSON.stringify(obj)).toString("base64") }, agentH(sv.sub, sv.key));
  /** Queues `pending`, lets the monitor of `sv` take it, answers `obj`, returns [the console answer, what the monitor saw]. */
  const roundTrip = async (pending, sv, obj, status) => { const got = await takes(sv, "2.6"); await answer(sv, got.reqs[0].id, obj, status); return [await pending, got.reqs[0]]; };
  let r, x;

  // Two servers of one client (one of them still 2.5), one of another client, one with no client at all. The admin is on one of them.
  const a1 = await makeServer("v26a1", "2.6", "Acme 26");
  const a2 = await makeServer("v26a2", "2.5", "Acme 26");
  const b1 = await makeServer("v26b1", "2.6", "Beta 26");
  const n1 = await makeServer("v26n1", "2.6");
  await req(`/console/api/server/${a1.sub}/admins`, "POST", { email: "owner@acme.in", sendKey: false }, jsonH(SUPER));

  // ═════════ the relay: /api/message (both roles), /api/power and /api/accounts/bulk (super only), 2.6 monitors only ═════════
  for (const who of [SUPER, ADMIN]) {
    const [res, seen] = await roundTrip(req(dash(a1.sub, "/api/message"), "POST", { to: "all", text: "Please save your work." }, jsonH(who)), a1, { ok: true, sent: 3, message: "Message sent to 3 people." });
    x = await res.json();
    ok(res.status === 200 && x.sent === 3 && seen.path === "/api/message" && seen.method === "POST" && JSON.parse(seen.body).to === "all", `${who === SUPER ? "the main administrator" : "an administrator"} can relay a message to everyone`);
  }
  r = await req(dash(a1.sub, "/api/message"), "GET", null, jsonH(ADMIN)); ok(r.status === 404, "/api/message cannot be read, only posted");
  r = await req(dash(a1.sub, "/api/power"), "POST", { action: "restart", minutes: 5 }, jsonH(ADMIN)); x = await r.json();
  ok(r.status === 403 && x.error === "Only the main administrator can do this.", "an administrator cannot restart a server");
  r = await req(dash(a1.sub, "/api/accounts/bulk"), "POST", { action: "disable", scope: "all" }, jsonH(ADMIN)); x = await r.json();
  ok(r.status === 403 && x.error === "Only the main administrator can do this.", "an administrator cannot disable everyone");
  {
    const [res, seen] = await roundTrip(req(dash(a1.sub, "/api/power"), "POST", { action: "restart", minutes: 5, text: "Back in 10 minutes." }, jsonH(SUPER)), a1, { ok: true, message: "Restart at 6:45 pm." });
    ok(res.status === 200 && seen.path === "/api/power" && seen.role === "super" && JSON.parse(seen.body).minutes === 5, "the main administrator's restart reaches the monitor as super");
  }
  {
    const [res, seen] = await roundTrip(req(dash(a1.sub, "/api/accounts/bulk"), "POST", { action: "disable", scope: "all" }, jsonH(SUPER)), a1, { ok: true, changed: 4 });
    x = await res.json();
    ok(res.status === 200 && x.changed === 4 && seen.path === "/api/accounts/bulk" && seen.role === "super", "the main administrator's bulk disable reaches the monitor (a path with a second segment)");
  }
  for (const who of [SUPER, ADMIN]) {
    const [res, seen] = await roundTrip(req(dash(a1.sub, "/api/power"), "GET", null, jsonH(who)), a1, { ok: true, pending: null });
    ok(res.status === 200 && seen.method === "GET" && seen.path === "/api/power", `${who === SUPER ? "the main administrator" : "an administrator"} can read what is set to happen`);
    await env.DB.prepare("UPDATE relay SET ckey = NULL WHERE sub = ?").bind(a1.sub).run();   // the next role gets its own round trip
  }
  for (const [p, body] of [["/api/message", { to: "all", text: "x" }], ["/api/power", { action: "signout", minutes: 0 }], ["/api/accounts/bulk", { action: "enable", scope: "all" }]]) {
    r = await req(dash(a2.sub, p), "POST", body, jsonH(SUPER)); x = await r.json();
    ok(r.status === 409 && x.error === "This server runs SI Remote 2.5. Update it to 2.6 to use this.", `a 2.5 monitor is told to update for ${p}`);
  }
  ok(!(await (await req("/api/agent/poll", "POST", { version: "2.5" }, agentH(a2.sub, a2.key))).json()).reqs.length, "nothing was queued for the 2.5 monitor");
  r = await req(dash(a1.sub, "/api/accounts/other"), "POST", {}, jsonH(SUPER)); ok(r.status === 404, "other two-segment paths stay closed");
  r = await req(dash(a1.sub, "/api/../bulk"), "POST", {}, jsonH(SUPER)); ok(r.status === 404, "no dots in a path segment");

  // ═════════ GET /console/api/clients ═════════
  r = await req("/console/api/clients", "GET", null, SUPER); x = await r.json();
  const acme = x.find((g) => g.client === "Acme 26"), beta = x.find((g) => g.client === "Beta 26"), none = x.find((g) => g.client === null);
  ok(r.status === 200 && Array.isArray(x) && acme && beta && none, "the main administrator gets one group per client plus the servers without a client");
  ok(acme.servers.length === 2 && acme.servers.includes(a1.sub) && acme.servers.includes(a2.sub) && acme.labels.includes("Srv v26a1"), "a client's group lists its servers");
  ok(x.indexOf(acme) < x.indexOf(beta) && x[x.length - 1] === none, "named clients come first (A–Z), the servers without a client last");
  ok(/^\d{4}-\d{2}-\d{2}$/.test(acme.renewsOn) && Number.isInteger(acme.daysToRenewal) && Number.isInteger(acme.pcs), "each group carries the earliest renewal and the PC count");
  ok(none.servers.includes(n1.sub), "the group without a client holds the server approved without one");
  r = await req("/console/api/clients", "GET", null, ADMIN); x = await r.json();
  { const g = x.find((q) => q.client === "Acme 26");
    ok(r.status === 200 && g && g.servers.length === 1 && g.servers[0] === a1.sub && !x.some((q) => q.client === "Beta 26") && !x.some((q) => (q.servers || []).includes(n1.sub)), "an administrator sees only the groups of their own servers, and in them only their own servers"); }

  // ═════════ POST /console/api/client/<name>/bulk ═════════
  r = await req("/console/api/client/Acme%2026/bulk", "POST", { action: "message", text: "Hello" }, jsonH(ADMIN)); x = await r.json();
  ok(r.status === 403 && x.error === "Only super-admins can do this.", "an administrator cannot act on a whole client");
  r = await req("/console/api/client/Nobody/bulk", "POST", { action: "message", text: "Hello" }, jsonH(SUPER)); x = await r.json();
  ok(r.status === 404 && x.error === "That client is not on the list.", "a client nobody has is refused with a sentence");
  r = await req("/console/api/client/Acme%2026/bulk", "POST", { action: "message", text: "  " }, jsonH(SUPER)); x = await r.json();
  ok(r.status === 400 && x.error === "Type a message first.", "a message needs words");
  r = await req("/console/api/client/Acme%2026/bulk", "POST", { action: "message", text: "x".repeat(301) }, jsonH(SUPER)); x = await r.json();
  ok(r.status === 400 && x.error === "A message can be up to 300 characters.", "a message over 300 characters is refused");
  r = await req("/console/api/client/Acme%2026/bulk", "POST", { action: "reboot" }, jsonH(SUPER)); x = await r.json();
  ok(r.status === 400 && x.error === "Choose Disable all users, Enable all or Message.", "an unknown action is refused");

  const n0 = calls.length;
  {
    const pending = req("/console/api/client/Acme%2026/bulk", "POST", { action: "message", text: "Please save your work.\r\nThe office closes early." }, jsonH(SUPER));
    const got = await takes(a1, "2.6");
    const seen = got.reqs[0], body = JSON.parse(seen.body);
    ok(seen.path === "/api/message" && seen.method === "POST" && seen.role === "super" && body.to === "all" && body.text === "Please save your work.\nThe office closes early.", "the message goes to every server of the client as /api/message to everyone (line breaks kept)");
    await answer(a1, seen.id, { ok: true, sent: 2, message: "Message sent to 2 people." });
    r = await pending; x = await r.json();
    const r1 = x.results.find((q) => q.sub === a1.sub), r2 = x.results.find((q) => q.sub === a2.sub);
    ok(r.status === 200 && x.client === "Acme 26" && x.action === "message" && x.total === 2 && x.done === 1, "the answer counts the servers that did it");
    ok(r1 && r1.ok === true && r1.message === "Message sent to 2 people." && r1.label === "Srv v26a1", "a 2.6 server's own answer is passed on");
    ok(r2 && r2.ok === false && r2.error === "This server runs SI Remote 2.5. Update it to 2.6 to use this.", "the 2.5 server of the client answers with the update sentence and does not stop the others");
  }
  ok(calls.length === n0, "no provider call");
  {
    const pending = req("/console/api/client/Beta%2026/bulk", "POST", { action: "disable" }, jsonH(SUPER));
    const got = await takes(b1, "2.6");
    const body = JSON.parse(got.reqs[0].body);
    ok(got.reqs[0].path === "/api/accounts/bulk" && body.action === "disable" && body.scope === "all", "disable goes out as /api/accounts/bulk {action, scope: all}");
    await answer(b1, got.reqs[0].id, { ok: true, changed: 3, message: "3 people disabled." });
    r = await pending; x = await r.json();
    ok(r.status === 200 && x.done === 1 && x.results[0].message === "3 people disabled.", "the server's sentence comes back per server");
  }
  {
    const pending = req("/console/api/client/Beta%2026/bulk", "POST", { action: "enable" }, jsonH(SUPER));
    const got = await takes(b1, "2.6");
    ok(JSON.parse(got.reqs[0].body).action === "enable", "enable goes out the same way");
    await answer(b1, got.reqs[0].id, { error: "Nothing to change." }, 400);
    r = await pending; x = await r.json();
    ok(r.status === 200 && x.done === 0 && x.results[0].ok === false && x.results[0].error === "Nothing to change.", "a server's error is passed on as that server's error, the request itself still answers 200");
  }
  const log = (await (await req("/console/api/audit", "GET", null, SUPER)).json()).slice(0, 3);   // newest first
  ok(log.length === 3 && log.some((a) => a.action === "Message sent to a client's servers" && /^Acme 26: 1 of 2 servers/.test(a.detail) && /Srv v26a2: This server runs SI Remote 2\.5/.test(a.detail)), "one audit row per request, naming the servers that could not do it");
  ok(log.some((a) => a.action === "All users disabled for a client" && a.detail.startsWith("Beta 26: 1 of 1 servers")) && log.some((a) => a.action === "All users enabled for a client"), "disable and enable are audited too");
  ok(!JSON.stringify(log).match(/cloudflare|tunnel|https?:\/\//i), "the audit rows use no provider words");
  r = await req("/console/api/me", "GET", null, SUPER); x = await r.json();
  ok(x.version === "4.0", "the Worker reports version 2.7");
}
