// What SI Remote 2.4.2 added to the cloud service: "Check from outside" — POST /server/<sub>/link-check { probe: true } opens a plain TCP connection from
// the service to a direct server's address and port (cloudflare:sockets connect; stubbed here through globalThis.__sirConnect) and says whether anything
// answered, in plain sentences, with an audit row "Link checked". Called from worker.test.mjs.

export default async function run(t) {
  const { req, ok, SUPER, ADMIN, STRANGER, jsonH, form, env } = t;
  let ipc = 0;
  const nextIp = () => { ipc++; return `10.42.0.${ipc}`; };
  async function makeServer(name, mode) {
    const ip = nextIp();
    const q = await (await req("/api/request", "POST", { computer: "PC-" + name, label: "Srv " + name, port: 3389, name, monitorPort: 8765, appVersion: "2.4.2", mode }, { "CF-Connecting-IP": ip })).json();
    await req("/approve/" + q.id, "POST", "action=approve&code=" + q.code, form(SUPER));
    await req("/api/complete/" + q.id, "POST", null, { "X-Poll-Secret": q.pollSecret });
    return { sub: name, ip };
  }
  const row = async (sub) => (await env.DB.prepare("SELECT * FROM servers WHERE sub = ?").bind(sub).first());
  let r, x;

  const dir = await makeServer("probe242", "direct");
  const hosted = await makeServer("hosted242");
  await req(`/console/api/server/${dir.sub}/admins`, "POST", { email: "owner@acme.in", sendKey: false }, jsonH(SUPER));

  // ── the stub: records what the Worker asked for and plays a reachable or an unreachable server ──
  const asked = [];
  const fakeSocket = (outcome) => {
    let closed = false;
    const opened = outcome === "ok" ? Promise.resolve() : outcome === "refused" ? Promise.reject(new Error("connection refused")) : new Promise(() => {});
    opened.catch(() => {});
    return { opened, close: async () => { closed = true; }, get closed() { return closed; } };
  };
  let outcome = "ok", lastSocket = null;
  globalThis.__sirConnect = (addr, opts) => { asked.push({ addr, opts }); lastSocket = fakeSocket(outcome); return lastSocket; };

  // ── reachable ──
  r = await req(`/console/api/server/${dir.sub}/link-check`, "POST", { probe: true }, jsonH(ADMIN)); x = await r.json();
  ok(r.status === 200 && x.ok === true && x.reachable === true && typeof x.ms === "number" && x.text === "Reachable from the internet.", "a connection that opens: reachable, with the sentence");
  ok(asked.length === 1 && asked[0].addr.hostname === dir.ip && asked[0].addr.port === 443 && asked[0].opts.secureTransport === "off", "the Worker opened a plain TCP connection to the server's address and port 443");
  ok(lastSocket.closed === true, "the connection is closed right after it opened (nothing is sent)");
  ok(x.host === dir.ip && x.port === 443, "the answer names the host and port that were tried");

  // ── the address and port an administrator set are what is probed ──
  r = await req(`/console/api/server/${dir.sub}/link`, "POST", { host: "rdp.example.test", port: 8443 }, jsonH(SUPER)); ok(r.status === 200, "address and port set");
  asked.length = 0;
  r = await req(`/console/api/server/${dir.sub}/link-check`, "POST", { probe: true }, jsonH(SUPER)); x = await r.json();
  ok(asked.length === 1 && asked[0].addr.hostname === "rdp.example.test" && asked[0].addr.port === 8443, "the custom name and port are probed");

  // ── not reachable: refused at once ──
  outcome = "refused"; asked.length = 0;
  const quiet = async (fn) => { const e = console.error; console.error = () => {}; try { return await fn(); } finally { console.error = e; } };
  x = await quiet(async () => (await req(`/console/api/server/${dir.sub}/link-check`, "POST", { probe: true }, jsonH(ADMIN))).json());
  ok(x.ok === true && x.reachable === false, "a refused connection: ok (the check ran) but not reachable");
  ok(x.text === "Not reachable: nothing answered on rdp.example.test port 8443 within 5 seconds. Allow TCP 8443 at your hosting provider or router.", "the sentence names the address, the port and what to do: " + x.text);
  ok(lastSocket.closed === true, "the failed connection is closed too");

  // ── not reachable: nothing ever answers → the 5 s timeout (shortened here by a fake clock) ──
  outcome = "hang"; asked.length = 0;
  const realSetTimeout = globalThis.setTimeout;
  globalThis.setTimeout = (fn, ms, ...a) => realSetTimeout(fn, ms >= 1000 ? 20 : ms, ...a);
  try {
    x = await quiet(async () => (await req(`/console/api/server/${dir.sub}/link-check`, "POST", { probe: true }, jsonH(ADMIN))).json());
  } finally { globalThis.setTimeout = realSetTimeout; }
  ok(x.ok === true && x.reachable === false && /^Not reachable: nothing answered on rdp\.example\.test port 8443 within 5 seconds\./.test(x.text), "a connection that never opens runs into the timeout and reads as not reachable");
  ok(lastSocket.closed === true, "the hanging connection is closed");

  // ── audit, access ──
  r = await req("/console/api/audit", "GET", null, SUPER); const log = await r.json();
  const rows = log.filter((a) => a.action === "Link checked" && a.sub === dir.sub);
  ok(rows.length === 4 && rows.some((a) => /reachable/.test(a.detail) && !/not reachable/.test(a.detail)) && rows.some((a) => /not reachable/.test(a.detail)), "every check leaves an audit row 'Link checked' with the outcome (" + rows.length + ")");
  ok(rows.every((a) => a.actor === "admin@solutioninfotech.in" || a.actor === "owner@acme.in"), "the actor is the administrator who clicked");
  r = await req(`/console/api/server/${dir.sub}/link-check`, "POST", { probe: true }, jsonH(STRANGER)); ok(r.status === 404, "a stranger cannot probe");
  r = await req(`/console/api/server/${hosted.sub}/link-check`, "POST", { probe: true }, jsonH(SUPER)); ok(r.status === 409, "a server on the hosted link has no port to probe (409)");
  outcome = "ok"; asked.length = 0;
  r = await req(`/console/api/server/${dir.sub}/link-check`, "POST", {}, jsonH(SUPER)); x = await r.json();
  ok(r.status === 200 && Array.isArray(x.steps) && asked.length === 0, "without probe the old link check answers as before and opens no connection");

  // ── a server with no address yet ──
  await env.DB.prepare("UPDATE servers SET direct_host = NULL, ip = NULL WHERE sub = ?").bind(dir.sub).run().catch(() => null);
  const after = await row(dir.sub);
  if (!after.ip && !after.direct_host) {
    x = await (await req(`/console/api/server/${dir.sub}/link-check`, "POST", { probe: true }, jsonH(SUPER))).json();
    ok(x.ok === true && x.reachable === false && /no address yet/.test(x.text) && asked.length === 0, "no address: not reachable, nothing opened");
  } else ok(true, "(the address column could not be cleared in this mock; skipped)");

  delete globalThis.__sirConnect;
}
