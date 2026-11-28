// Paired devices, the web portal and the relay to (simulated) server monitors, as they work in SI Remote 1.6.
// Called from worker.test.mjs with that file's helpers.
import zlib from "node:zlib";

export default async function run(t) {
  const { req, ok, env, SUPER, MKT, ADMIN, jsonH, form, mails, calls, kv } = t;
  const sleepMs = (ms) => new Promise((res) => setTimeout(res, ms));
  const vendor = (text) => /cloudflare|argo|cfd_|cfargo/i.test(text);
  const decodeMail = (m) => Buffer.from(String(m.raw).split("\r\n\r\n")[1].replace(/\r\n/g, ""), "base64").toString("utf8");
  const agentH = (sub, key) => ({ "X-Agent-Server": sub, "X-Agent-Key": key });
  const bearer = (tok) => ({ Authorization: `Bearer ${tok}` });
  const same = { Origin: "https://provision.shavi.in", "X-SIRemote": "1", "Content-Type": "application/json" };
  const ticketOf = (tk) => new URL(tk.url).searchParams.get("t");
  const dash = (sub, x, q = "") => `/a/api/server/${sub}/dash/api/${x}${q}`;      // a browser session started from an app
  const bdash = (sub, x, q = "") => `/api/a/server/${sub}/dash/api/${x}${q}`;     // an app with its device token
  env.RELAY_STEP_MS = "20";   // the real wait between looks at the database is 0.7 s; tests need not be that slow

  async function makeServer(name, ip, appVersion = "1.6") {
    const q = await (await req("/api/request", "POST", { computer: "PC-" + name, label: "Srv " + name, port: 3389, name, monitorPort: 8765, appVersion }, { "CF-Connecting-IP": ip })).json();
    await req("/approve/" + q.id, "POST", "action=approve&code=" + q.code, form(SUPER));
    const stx = await (await req("/api/status/" + q.id, "GET", null, { "X-Poll-Secret": q.pollSecret })).json();
    await req("/api/complete/" + q.id, "POST", null, { "X-Poll-Secret": q.pollSecret });
    await req("/api/agent/heartbeat", "POST", { version: appVersion }, agentH(name, stx.agentSecret));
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
  const answer = (sv, id, obj, extra = {}) => req("/api/agent/relay-result", "POST",
    { id, status: 200, type: "application/json; charset=utf-8", body: Buffer.from(JSON.stringify(obj)).toString("base64"), ...extra }, agentH(sv.sub, sv.key));
  /** One relayed call, start to finish: an admin asks, the (simulated) monitor takes it and answers. Returns { got, res }. */
  async function relayed(sv, askWith, reply, extra = {}) {
    const pending = askWith();
    const got = await agentTakes(sv);
    await answer(sv, got.reqs[0].id, reply, extra);
    return { got: got.reqs[0], res: await pending };
  }
  async function pairDevice(asWho, name = "Test phone", platform = "android", ip = "2.2.2.2", forEmail) {
    const mk = await (await req("/console/api/pair/new", "POST", forEmail ? { email: forEmail } : {}, jsonH(asWho))).json();
    const r = await req("/api/a/pair", "POST", { code: mk.code, name, platform }, { "CF-Connecting-IP": ip });
    return { res: r, code: mk.code, body: await r.clone().json() };
  }
  const mkTicket = async (tok, next = "/a/#/s/beta") => await (await req("/api/a/ticket", "POST", { next }, bearer(tok))).json();
  const openPortal = async (tok, next = "/a/") => {
    const tk = await mkTicket(tok, next);
    const r = await req("/a/login?t=" + ticketOf(tk));
    return { Cookie: (r.headers.get("set-cookie") || "").split(";")[0] };
  };

  let r, pending, got;
  const beta = await makeServer("beta", "5.5.5.5");
  await req("/console/api/server/beta/admins", "POST", { email: "owner@acme.in", sendKey: false }, jsonH(SUPER));
  const oldie = await makeServer("oldie", "5.5.5.6", "1.4");
  const mid = await makeServer("mid", "5.5.5.7", "1.5");

  // ── pairing ──
  r = await req("/console/api/pair/new", "POST", {}, jsonH(ADMIN)); const code1 = await r.json();
  ok(r.status === 200 && /^[A-Z2-9]{4}-[A-Z2-9]{4}$/.test(code1.code) && code1.email === "owner@acme.in", "admin makes a pairing code for self");
  r = await req("/console/api/pair/new", "POST", { email: "someone@else.in" }, jsonH(ADMIN)); ok(r.status === 403, "admin cannot make a code for another person");
  r = await req("/console/api/pair/new", "POST", { email: "nobody@nowhere.in" }, jsonH(SUPER)); ok(r.status === 400, "code only for existing admins");
  r = await req("/console/api/pair/new", "POST", {}, { ...jsonH(ADMIN), Origin: "https://evil.com" }); ok(r.status === 403, "pairing code needs a same-site request");
  r = await req("/api/a/pair", "POST", { code: "AAAA-AAAA", name: "x" }, { "CF-Connecting-IP": "2.2.2.2" }); ok(r.status === 403, "wrong code refused");
  r = await req("/api/a/pair", "POST", { code: code1.code.toLowerCase().replace("-", " "), name: "Pixel 8", platform: "android" }, { "CF-Connecting-IP": "2.2.2.2" });
  const dev1 = await r.json();
  ok(r.status === 200 && /^sirt_[A-Za-z0-9_-]{43}$/.test(dev1.token) && dev1.role === "admin" && dev1.email === "owner@acme.in", "code (typed loosely) becomes a device token");
  r = await req("/api/a/pair", "POST", { code: code1.code, name: "again" }, { "CF-Connecting-IP": "2.2.2.2" }); ok(r.status === 403, "a code works only once");
  ok(mails.some((m) => m.to === "owner@acme.in" && decodeMail(m).includes("Pixel 8")), "owner is told a device was paired");
  r = await req("/api/a/me", "GET", null, bearer(dev1.token)); const me1 = await r.json();
  ok(r.status === 200 && me1.email === "owner@acme.in" && me1.via === "bearer" && me1.device.name === "Pixel 8", "token signs in as the admin");
  ok(me1.version === "4.0" && me1.features && me1.features.usb === true && me1.features.network === true && me1.role === "admin", "the app is told this is 2.3 with USB drives and the network list");
  r = await req("/api/a/me", "GET", null, bearer("sirt_" + "A".repeat(43))); ok(r.status === 401, "unknown token refused");
  r = await req("/api/a/me", "GET", null, bearer("garbage")); ok(r.status === 401, "malformed token refused");
  r = await req("/api/a/me"); ok(r.status === 401, "no token refused");
  r = await req("/api/a/servers", "GET", null, bearer(dev1.token)); const sl = await r.json();
  ok(sl.length === 1 && sl[0].sub === "beta" && sl[0].relay === true && sl[0].hasMonitor === true && sl[0].needs16 === false, "device sees only its server, remote dashboard available");
  ok(!("hostname" in sl[0]) && !("ip" in sl[0]) && !("port" in sl[0]) && !("monitorHostname" in sl[0]), "an admin's server list holds no address, IP or port");
  r = await req("/api/a/server/beta", "GET", null, bearer(dev1.token)); const bd = await r.json(); ok(r.status === 200 && bd.role === "admin", "device opens its server");
  ok(!("hostname" in bd.server) && !("ip" in bd.server) && !("port" in bd.server) && !JSON.stringify(bd).includes("-mon."), "an admin's server detail holds no address and no monitor address");
  r = await req("/api/a/server/oldie", "GET", null, bearer(dev1.token)); ok(r.status === 404, "device cannot open an unassigned server");
  r = await req("/api/a/server/beta/label", "POST", { label: "x" }, bearer(dev1.token)); ok(r.status === 403, "admin device cannot rename");
  r = await req("/api/a/server/beta/key/rotate", "POST", {}, bearer(dev1.token)); ok(r.status === 200 && (await r.json()).enrollKey, "device POST needs no Origin header");
  r = await req("/api/a/pending", "GET", null, bearer(dev1.token)); ok(r.status === 403, "admin device cannot see setup requests");
  r = await req("/api/a/audit", "GET", null, bearer(dev1.token)); ok(r.status === 403, "admin device cannot read the full log");
  r = await req("/api/a/devices", "GET", null, bearer(dev1.token)); const dl = await r.json();
  ok(dl.length === 1 && dl[0].current === true && !("token_hash" in dl[0]), "device lists itself, no secrets");
  r = await req("/api/a/devices?all=1", "GET", null, bearer(dev1.token)); ok((await r.json()).length === 1, "admin cannot list everyone's devices");

  const sdev = (await pairDevice(SUPER, "Admin laptop", "windows", "2.2.3.3")).body;
  ok(sdev.role === "super" && !!sdev.token, "super-admin device");
  r = await req("/api/a/servers", "GET", null, bearer(sdev.token)); const supList = await r.json();
  ok(supList.length === 3, "super device sees all servers");
  ok(supList.every((x) => typeof x.hostname === "string" && x.ip && x.port === 3389 && !("monitorHostname" in x)), "super sees each server's address, IP and port, but never a monitor address");
  r = await req("/api/a/devices?all=1", "GET", null, bearer(sdev.token)); ok((await r.json()).length === 2, "super lists all devices");
  const forOwner = await (await req("/api/a/pair/new", "POST", { email: "owner@acme.in" }, bearer(sdev.token))).json();
  ok(/^[A-Z2-9]{4}-[A-Z2-9]{4}$/.test(forOwner.code), "super device makes a code for an admin");
  r = await req("/api/a/pair", "POST", { code: forOwner.code, name: "Owner PC", platform: "windows" }, { "CF-Connecting-IP": "2.2.4.4" }); const dev2 = await r.json();
  ok(dev2.email === "owner@acme.in", "code made for an admin pairs that admin");

  r = await req(`/api/a/devices/${dev2.deviceId}/revoke`, "POST", {}, bearer(dev1.token)); ok(r.status === 200, "admin removes their own other device");
  r = await req("/api/a/me", "GET", null, bearer(dev2.token)); ok(r.status === 401, "removed device is signed out");
  r = await req(`/api/a/devices/${dev1.deviceId}/revoke`, "POST", {}, bearer(sdev.token)); ok(r.status === 200, "super removes any device");
  r = await req("/api/a/me", "GET", null, bearer(dev1.token)); ok(r.status === 401, "device removed by super is signed out");
  r = await req("/console/api/devices", "GET", null, SUPER); ok(r.status === 200 && (await r.json()).length === 1, "browser sign-in lists devices too");

  const limitIp = "2.9.9.9";
  for (let i = 0; i < 10; i++) await req("/api/a/pair", "POST", { code: "ZZZZ-ZZZZ" }, { "CF-Connecting-IP": limitIp });
  r = await req("/api/a/pair", "POST", { code: "ZZZZ-ZZZZ" }, { "CF-Connecting-IP": limitIp }); ok(r.status === 429, "wrong codes are rate limited");
  let made = 0;
  for (let i = 0; i < 8; i++) { const x = await pairDevice(MKT, "Dev " + i, "android", `2.8.${i}.1`); if (x.res.status === 200) made++; }
  ok(made === 8, "up to 8 devices per admin");
  r = await req("/console/api/pair/new", "POST", {}, jsonH(MKT)); ok(r.status === 409, "9th device refused");

  // ── web portal (the same page as the browser console, opened from an app) ──
  const dev3 = (await pairDevice(ADMIN, "Pixel again", "android", "2.2.5.1")).body;
  let tk = await mkTicket(dev3.token);
  ok(/^https:\/\/provision\.shavi\.in\/a\/login\?t=[\w-]{32}$/.test(tk.url), "ticket link made");
  r = await req("/console/api/ticket", "POST", {}, jsonH(ADMIN)); ok(r.status === 400, "tickets only for paired devices");
  r = await req("/a/api/servers"); ok(r.status === 401, "portal API needs a session");
  r = await req("/a/"); ok(r.status === 403, "portal page needs a session");
  r = await req("/a/login?t=" + ticketOf(tk)); const setCookie = r.headers.get("set-cookie") || "";
  ok(r.status === 302 && r.headers.get("location") === "/a/#/s/beta" && /^sirp=[\w-]{43}; Path=\/a; Max-Age=\d+; HttpOnly; Secure; SameSite=Strict$/.test(setCookie), "ticket starts a hardened session");
  r = await req("/a/login?t=" + ticketOf(tk)); ok(r.status === 403, "ticket works once");
  r = await req("/a/login?t=nonsense"); ok(r.status === 403, "bad ticket refused");
  const cookie = { Cookie: setCookie.split(";")[0] };
  r = await req("/a/", "GET", null, cookie); let pg = await r.text();
  ok(r.status === 200 && pg.includes('<meta name="sir-mode" content="portal">') && pg.includes('<meta name="sir-api" content="/a/api">') && pg.includes('<meta name="sir-version" content="4.0">'), "portal page served for the session");
  ok(!/__[A-Z_]+__/.test(pg), "portal page has no placeholders left");
  const csp = r.headers.get("content-security-policy") || "";
  ok(csp.includes("frame-ancestors 'none'") && csp.includes("default-src 'self'") && csp.includes("connect-src 'self'") && r.headers.get("x-frame-options") === "DENY" && r.headers.get("cache-control") === "no-store", "portal page has a strict policy and is never kept");
  ok(!vendor(pg), "portal page has no provider names");
  r = await req("/a/api/servers", "GET", null, cookie); ok(r.status === 200 && (await r.json()).length === 1, "portal API works with the session");
  r = await req("/a/api/me", "GET", null, cookie); const pme = await r.json(); ok(pme.via === "portal" && pme.device.name === "Pixel again" && pme.features.usb === true, "portal session knows it is a portal session");
  r = await req("/a/api/server/beta/key/rotate", "POST", {}, cookie); ok(r.status === 403, "portal POST without same-site headers refused");
  r = await req("/a/api/server/beta/key/rotate", "POST", {}, { ...cookie, ...same }); ok(r.status === 200, "portal POST with same-site headers works");
  r = await req("/a/api/server/beta/key/rotate", "POST", {}, { ...cookie, ...same, Origin: "https://evil.com" }); ok(r.status === 403, "portal POST from another site refused");
  tk = await mkTicket(dev3.token, "https://evil.example/");
  r = await req("/a/login?t=" + ticketOf(tk)); ok(r.headers.get("location") === "/a/", "ticket cannot redirect off-site");
  tk = await mkTicket(dev3.token, "/a//evil.example");
  r = await req("/a/login?t=" + ticketOf(tk)); ok(r.headers.get("location") === "/a/", "ticket cannot use a protocol-relative redirect");
  tk = await mkTicket(dev3.token, "/a/\r\nSet-Cookie: x=1");
  r = await req("/a/login?t=" + ticketOf(tk)); ok(r.headers.get("location") === "/a/" && !r.headers.get("set-cookie").includes("x=1"), "ticket cannot inject a header");
  tk = await mkTicket(dev3.token, "/a/#/s/beta/dashboard");
  r = await req("/a/login?t=" + ticketOf(tk)); ok(r.headers.get("location") === "/a/#/s/beta/dashboard", "ticket can open a server's dashboard page");
  tk = await mkTicket(dev3.token, 42);
  r = await req("/a/login?t=" + ticketOf(tk)); ok(r.headers.get("location") === "/a/", "ticket without a usable destination opens the front page");
  r = await req("/a/api/logout", "POST", {}, { ...cookie, ...same }); ok(r.status === 200, "portal sign-out");
  r = await req("/a/api/me", "GET", null, cookie); ok(r.status === 401, "ended session is refused");
  r = await req("/api/a/me", "GET", null, bearer(dev3.token)); ok(r.status === 200, "ending a browser session keeps the app paired");
  const cookie2 = await openPortal(dev3.token);
  r = await req("/a/api/me", "GET", null, cookie2); ok(r.status === 200, "second session works");
  await req("/api/a/logout", "POST", {}, bearer(dev3.token));
  r = await req("/a/api/me", "GET", null, cookie2); ok(r.status === 401, "unpairing the app ends its browser sessions");
  r = await req("/console", "GET", null, ADMIN); pg = await r.text();
  ok(r.status === 200 && pg.includes('<meta name="sir-mode" content="console">') && pg.includes('<meta name="sir-api" content="/console/api">') && !vendor(pg), "console page keeps its own mode");
  const dev3b = (await pairDevice(ADMIN, "Pixel third", "android", "2.2.5.2")).body;
  r = await req("/a/dash/beta/", "GET", null, await openPortal(dev3b.token));
  ok(r.status === 404, "the 1.5 dashboard paths under /a/dash no longer exist");
  r = await req("/a/dash/beta/"); ok(r.status === 403, "and without a session they only say sign in");

  // ── relay: a server's dashboard through the service ──
  const dev4 = (await pairDevice(ADMIN, "Relay phone", "android", "2.2.6.1")).body;
  const ck = await openPortal(dev4.token, "/a/");
  r = await req(dash("beta", "live")); ok(r.status === 401, "dashboard data needs a session");
  r = await req(dash("beta", "secrets"), "GET", null, ck); ok(r.status === 404, "only known dashboard calls are relayed");
  r = await req(dash("oldie", "live"), "GET", null, ck); ok(r.status === 404, "dashboard of an unassigned server refused");
  r = await req(dash("beta", "live", "?x={a}"), "GET", null, ck); ok(r.status === 400, "odd query strings refused");
  r = await req(dash("beta", "live", "?x=" + "a".repeat(400)), "GET", null, ck); ok(r.status === 400, "long query strings refused");
  r = await req(dash("beta", "live"), "PUT", {}, { ...ck, ...same }); ok(r.status === 404, "only GET and POST are relayed (PUT)");
  r = await req(dash("beta", "live"), "DELETE", null, { ...ck, ...same }); ok(r.status === 404, "only GET and POST are relayed (DELETE)");
  r = await req(dash("beta", "ACCOUNT"), "GET", null, ck); ok(r.status === 404, "dashboard call names are lower case only");

  pending = req(dash("beta", "live"), "GET", null, ck);
  got = await agentTakes(beta);
  ok(got.reqs.length === 1 && got.reqs[0].path === "/api/live" && got.reqs[0].method === "GET" && got.reqs[0].who === "owner@acme.in" && got.reqs[0].role === "admin", "server receives the request with who and role");
  ok(got.next === 2, "server polls fast while someone is looking");
  r = await answer(beta, got.reqs[0].id, { snapshot: { users: [] }, label: "Srv beta" }); ok(r.status === 200, "server answers");
  r = await pending; ok(r.status === 200 && (await r.json()).label === "Srv beta", "admin gets the server's answer");
  r = await req(dash("beta", "live"), "GET", null, ck); ok(r.status === 200 && (await r.json()).label === "Srv beta", "repeat read is answered from the short-lived copy");
  r = await req(bdash("beta", "live"), "GET", null, bearer(dev4.token)); ok(r.status === 200 && (await r.json()).label === "Srv beta", "apps can read dashboard data directly");

  pending = req(dash("beta", "users", "?days=7"), "GET", null, ck);
  got = await agentTakes(beta);
  ok(got.reqs[0].path === "/api/users" && got.reqs[0].query === "days=7", "query string is passed on");
  await req("/api/agent/relay-result", "POST", { id: got.reqs[0].id, status: 200, type: "application/json; charset=utf-8", enc: "gzip",
    body: zlib.gzipSync(JSON.stringify([{ user: "ravi", connectedHours: 3 }])).toString("base64") }, agentH(beta.sub, beta.key));
  r = await pending; const users = await r.json(); ok(r.status === 200 && users[0].user === "ravi", "compressed answers are unpacked");

  pending = req(dash("beta", "users.csv", "?days=1"), "GET", null, ck);
  got = await agentTakes(beta);
  await req("/api/agent/relay-result", "POST", { id: got.reqs[0].id, status: 200, type: "text/csv; charset=utf-8", cd: 'attachment; filename="Srv-beta-users-1d.csv"', body: Buffer.from("User,Hours\r\nravi,3\r\n").toString("base64") }, agentH(beta.sub, beta.key));
  r = await pending; ok(r.headers.get("content-disposition") === 'attachment; filename="Srv-beta-users-1d.csv"' && (await r.text()).startsWith("User,Hours"), "csv export passes through with its file name");
  pending = req(dash("beta", "users.csv", "?days=1"), "GET", null, ck);
  got = await agentTakes(beta); ok(got.reqs[0].path === "/api/users.csv", "csv exports are never reused");
  await answer(beta, got.reqs[0].id, {}, { type: "text/csv; charset=utf-8", body: "" }); await pending;
  pending = req(dash("beta", "live", "?days=1"), "GET", null, ck);
  got = await agentTakes(beta);
  await req("/api/agent/relay-result", "POST", { id: got.reqs[0].id, status: 200, type: "text/csv; charset=utf-8", cd: 'attachment; filename="a/b\\"x.csv"', body: "" }, agentH(beta.sub, beta.key));
  r = await pending; ok(r.headers.get("content-disposition") === null, "an odd file name from a server is not passed on");

  r = await req(dash("beta", "policy"), "POST", { b: 1 }, ck); ok(r.status === 403, "rule change without same-site headers refused");
  pending = req(dash("beta", "policy"), "POST", { policy: { rdp: 1 } }, { ...ck, ...same });
  got = await agentTakes(beta);
  ok(got.reqs[0].method === "POST" && got.reqs[0].path === "/api/policy" && JSON.parse(got.reqs[0].body).policy.rdp === 1, "rule change is delivered to the server");
  await answer(beta, got.reqs[0].id, { policy: { rdp: 1 } });
  r = await pending; ok(r.status === 200, "rule change answered");
  pending = req(dash("beta", "live"), "GET", null, ck);
  got = await agentTakes(beta); ok(got.reqs[0].path === "/api/live", "a rule change makes stored answers stale");
  await answer(beta, got.reqs[0].id, { label: "fresh" }); await pending;

  pending = req(dash("beta", "rules"), "GET", null, ck);
  got = await agentTakes(beta);
  await answer(beta, got.reqs[0].id, { error: "boom" }, { status: 500 });
  r = await pending; ok(r.status === 500 && (await r.json()).error === "boom", "server errors pass through");
  pending = req(dash("beta", "rules"), "GET", null, ck);
  got = await agentTakes(beta); ok(got.reqs[0].path === "/api/rules", "errors are not reused");
  await answer(beta, got.reqs[0].id, { ok: 1 }); await pending;

  const sck = await openPortal(sdev.token, "/a/");
  pending = req(dash("beta", "server", "?days=1"), "GET", null, sck);
  got = await agentTakes(beta); ok(got.reqs[0].role === "super" && got.reqs[0].who === "admin@solutioninfotech.in", "super-admin is relayed as super");
  const lastId = got.reqs[0].id;
  await answer(beta, lastId, []); await pending;

  r = await req("/api/agent/relay-result", "POST", { id: "nope", status: 200, body: "" }, agentH(beta.sub, beta.key)); ok(r.status === 404, "answer to an unknown request refused");
  r = await req("/api/agent/relay-result", "POST", { id: lastId, status: 200, body: "" }, agentH(beta.sub, beta.key)); ok(r.status === 404, "a request can be answered only once");
  r = await req("/api/agent/relay-result", "POST", { id: lastId, status: 200, body: "" }, agentH(beta.sub, "wrong")); ok(r.status === 403, "answer with a wrong key refused");
  r = await req("/api/agent/poll", "POST", {}, agentH(beta.sub, "wrong")); ok(r.status === 403, "poll with a wrong key refused");

  pending = req(dash("beta", "logins", "?days=1"), "GET", null, ck);
  got = await agentTakes(beta);
  r = await req("/api/agent/relay-result", "POST", { id: got.reqs[0].id, status: 200, body: "A".repeat(1_500_000) }, agentH(beta.sub, beta.key)); ok(r.status === 413, "oversized answer refused");
  r = await req("/api/agent/relay-result", "POST", { id: got.reqs[0].id, status: 200, body: "" }, agentH(oldie.sub, oldie.key)); ok(r.status === 404, "another server cannot answer it");
  await answer(beta, got.reqs[0].id, []); await pending;

  pending = req(bdash("beta", "logins"), "GET", null, bearer(dev4.token));
  const none = await (await req("/api/agent/poll", "POST", {}, agentH(oldie.sub, oldie.key))).json(); ok(none.reqs.length === 0, "requests go only to their own server");
  got = await agentTakes(beta); await answer(beta, got.reqs[0].id, []); await pending;

  env.RELAY_WAIT_MS = "250";
  r = await req(dash("beta", "logins", "?days=3"), "GET", null, ck); const to = await r.json();
  ok(r.status === 504 && /did not answer/.test(to.error), "no answer in time gives a clear message");
  const late = await (await req("/api/agent/poll", "POST", { version: "1.6" }, agentH(beta.sub, beta.key))).json(); ok(late.reqs.length === 0, "a request that timed out is not run later");
  env.RELAY_WAIT_MS = "4000";

  await env.DB.prepare("UPDATE relay_hot SET until_at = 1 WHERE sub = ?").bind("beta").run();
  let pace = await (await req("/api/agent/poll", "POST", { version: "1.6" }, agentH(beta.sub, beta.key))).json(); ok(pace.next === 20, "idle pace is 20 s");
  env.POLL_IDLE_SECONDS = "45"; pace = await (await req("/api/agent/poll", "POST", { version: "1.6" }, agentH(beta.sub, beta.key))).json(); ok(pace.next === 45, "idle pace can be set");
  env.POLL_IDLE_SECONDS = "1"; pace = await (await req("/api/agent/poll", "POST", { version: "1.6" }, agentH(beta.sub, beta.key))).json(); ok(pace.next === 5, "idle pace has a floor");
  env.POLL_IDLE_SECONDS = "9999"; pace = await (await req("/api/agent/poll", "POST", { version: "1.6" }, agentH(beta.sub, beta.key))).json(); ok(pace.next === 300, "idle pace has a ceiling");
  delete env.POLL_IDLE_SECONDS;
  r = await req("/api/a/server/beta/wake", "POST", {}, bearer(dev4.token)); ok((await r.json()).relay === true, "opening a server wakes its connection");
  pace = await (await req("/api/agent/poll", "POST", { version: "1.6" }, agentH(beta.sub, beta.key))).json(); ok(pace.next === 2, "woken server polls fast");

  // ── the 1.6 dashboard calls: network list, people, programs, folders, security ──
  const net = { devices: [{ id: "aabbccddeeff", name: "FRONT-DESK", type: "pc", address: "192.168.1.20", online: true, si: "" }], scan: { state: "idle" } };
  ({ got, res: r } = await relayed(beta, () => req(dash("beta", "network"), "GET", null, sck), net));
  ok(got.path === "/api/network" && got.method === "GET" && got.role === "super" && (await r.json()).devices[0].name === "FRONT-DESK", "the network list is relayed");
  r = await req(dash("beta", "network"), "GET", null, sck); ok(r.status === 200 && (await r.json()).devices.length === 1, "the main administrator's network list is shared for 20 seconds");
  r = await req(dash("beta", "network"), "GET", null, ck); ok(r.status === 403, "an administrator of the server cannot see the network list");
  ({ got, res: r } = await relayed(beta, () => req(dash("beta", "network.csv"), "GET", null, sck), {}, { type: "text/csv; charset=utf-8", body: Buffer.from("Name,Type\r\nFRONT-DESK,pc\r\n").toString("base64"), cd: 'attachment; filename="Srv-beta-network.csv"' }));
  ok(got.path === "/api/network.csv" && (await r.text()).startsWith("Name,Type") && r.headers.get("content-disposition") === 'attachment; filename="Srv-beta-network.csv"', "the network list can be downloaded");
  ({ got, res: r } = await relayed(beta, () => req(dash("beta", "network"), "POST", { action: "known", id: "aabbccddeeff" }, { ...sck, ...same }), net));
  ok(got.method === "POST" && got.path === "/api/network" && JSON.parse(got.body).action === "known", "marking a device as known is delivered");
  ({ got, res: r } = await relayed(beta, () => req(dash("beta", "accounts"), "GET", null, ck), { accounts: [{ user: "ravi", rule: {} }] }));
  ok(got.path === "/api/accounts" && (await r.json()).accounts[0].user === "ravi", "the people list is relayed");
  ({ got, res: r } = await relayed(beta, () => req(dash("beta", "account"), "POST", { user: "ravi", rule: { mode: "workspace" } }, { ...ck, ...same }), { ok: true }));
  ok(got.method === "POST" && got.path === "/api/account" && JSON.parse(got.body).rule.mode === "workspace", "a person's rule is delivered");
  ({ got, res: r } = await relayed(beta, () => req(dash("beta", "apps"), "GET", null, ck), { apps: [{ id: "chrome", name: "Chrome" }] }));
  ok(got.path === "/api/apps", "the program list is relayed");
  r = await req(dash("beta", "apps"), "GET", null, ck); ok(r.status === 200, "the program list is shared for two minutes");
  ({ got, res: r } = await relayed(beta, () => req(dash("beta", "browse", "?path=C%3A%5C"), "GET", null, ck), { folders: ["Data"] }));
  ok(got.path === "/api/browse" && got.query === "path=C%3A%5C", "the folder list is relayed with its path");
  ({ got, res: r } = await relayed(beta, () => req(dash("beta", "browse", "?path=C%3A%5C"), "GET", null, ck), { folders: ["Data"] }));
  ok(got.path === "/api/browse", "the folder list is never reused");
  ({ got, res: r } = await relayed(beta, () => req(dash("beta", "settings"), "POST", { drives: "hide" }, { ...ck, ...same }), { ok: true }));
  ok(got.method === "POST" && got.path === "/api/settings", "for-everyone settings are delivered");
  ({ got, res: r } = await relayed(beta, () => req(dash("beta", "session"), "POST", { action: "message", sessionId: 2, user: "ravi", text: "Please save your work" }, { ...ck, ...same }), { ok: true }));
  ok(got.method === "POST" && got.path === "/api/session" && JSON.parse(got.body).action === "message", "a message to a signed-in person is delivered");
  ({ got, res: r } = await relayed(beta, () => req(dash("beta", "security"), "GET", null, ck), { port: { mode: "open" } }));
  ok(got.path === "/api/security", "the security state is relayed");
  ({ got, res: r } = await relayed(beta, () => req(dash("beta", "security"), "POST", { action: "close" }, { ...ck, ...same }), { ok: true, port: { mode: "pending" } }));
  ok(got.method === "POST" && got.path === "/api/security" && JSON.parse(got.body).action === "close", "closing Remote Desktop is delivered");
  pending = req(dash("beta", "security"), "GET", null, ck);
  got = await agentTakes(beta); ok(got.reqs[0].path === "/api/security", "a change makes the security state stale");
  await answer(beta, got.reqs[0].id, { port: { mode: "pending" } }); await pending;
  r = await req(dash("beta", "account"), "POST", { pad: "x".repeat(70_000) }, { ...ck, ...same }); ok(r.status === 413, "a request body over 64 KB is refused");
  r = await req(dash("beta", "account"), "POST", { user: "ravi" }, ck); ok(r.status === 403, "a person's rule needs the same-site headers too");
  pending = req(bdash("beta", "account"), "POST", { user: "ravi" }, bearer(dev4.token));
  got = await agentTakes(beta); await answer(beta, got.reqs[0].id, { ok: true });
  r = await pending; ok(r.status === 200 && got.reqs[0].path === "/api/account", "an app with its device token needs no same-site headers");

  // ── servers that cannot do everything yet ──
  r = await req("/api/a/servers", "GET", null, bearer(sdev.token)); const allSrv = await r.json();
  const byName = (n) => allSrv.find((x) => x.sub === n);
  ok(byName("oldie").relay === false && byName("beta").relay === true && byName("mid").relay === true, "servers still on 1.4 are marked as not ready");
  ok(byName("oldie").needs16 === true && byName("mid").needs16 === true && byName("beta").needs16 === false, "servers below 1.6 are marked as needing the update");
  await req("/console/api/server/oldie/admins", "POST", { email: "owner@acme.in", sendKey: false }, jsonH(SUPER));
  r = await req(dash("oldie", "live"), "GET", null, ck); const old1 = await r.json();
  ok(r.status === 409 && /Update/.test(old1.error) && /1\.4/.test(old1.error), "dashboard data of a 1.4 server explains what to do");
  await req("/console/api/server/mid/admins", "POST", { email: "owner@acme.in", sendKey: false }, jsonH(SUPER));
  ({ got, res: r } = await relayed(mid, () => req(dash("mid", "live"), "GET", null, ck), { label: "Srv mid" }));
  ok(r.status === 200 && got.path === "/api/live", "a 1.5 server still answers the 1.5 dashboard calls");
  ({ got, res: r } = await relayed(mid, () => req(dash("mid", "policy"), "POST", { policy: {} }, { ...ck, ...same }), { ok: 1 }));
  ok(r.status === 200 && got.path === "/api/policy", "a 1.5 server still accepts rule changes");
  for (const [m, x] of [["GET", "network"], ["GET", "network.csv"], ["GET", "accounts"], ["GET", "apps"], ["GET", "browse"], ["GET", "security"],
    ["POST", "account"], ["POST", "settings"], ["POST", "session"], ["POST", "security"], ["POST", "network"]]) {
    r = await req(dash("mid", x), m, m === "POST" ? {} : null, m === "POST" ? { ...ck, ...same } : ck); const e = await r.json();
    ok(r.status === 409 && e.error === "This server runs SI Remote 1.5. Update it to 1.6 to use this.", `a 1.5 server says to update for ${m} ${x}`);
  }
  const quiet = await (await req("/api/agent/poll", "POST", { version: "1.5" }, agentH(mid.sub, mid.key))).json(); ok(quiet.reqs.length === 0, "nothing was queued for the 1.5 server by those refusals");
  kv.set("srv:legacy1", JSON.stringify({ subdomain: "legacy1", hostname: "legacy1.shavi.in", label: "Old one", computer: "X", ip: "1.1.1.1", port: 3389, tunnelId: "t", tunnelName: "srv-legacy1", approvedBy: "a" }));
  r = await req("/console/api/import-legacy", "POST", {}, jsonH(SUPER)); ok((await r.json()).added === 1, "an old server is imported");
  r = await req("/api/a/server/legacy1/dash/api/live", "GET", null, bearer(sdev.token)); ok(r.status === 409, "imported old servers have no remote dashboard");
  r = await req("/api/a/server/legacy1/wake", "POST", {}, bearer(sdev.token)); ok((await r.json()).relay === false, "waking an old server says it is not ready");
  r = await req("/api/a/servers", "GET", null, bearer(sdev.token)); const withLegacy = (await r.json()).find((x) => x.sub === "legacy1");
  ok(withLegacy.legacy === true && withLegacy.hasMonitor === false && withLegacy.needs16 === false && withLegacy.relay === false, "an imported old server is flagged as old, not as waiting for the 1.6 update");

  // ── approving a new server from an app ──
  const g = await (await req("/api/request", "POST", { computer: "VPS9", label: "Gamma", port: 3389, name: "gamma", monitorPort: 8765 }, { "CF-Connecting-IP": "6.6.6.6" })).json();
  r = await req("/api/a/pending", "GET", null, bearer(sdev.token)); ok((await r.json()).some((p) => p.id === g.id), "app lists requests waiting for approval");
  r = await req(`/api/a/approve/${g.id}`, "GET", null, bearer(dev4.token)); ok(r.status === 403, "admin device cannot approve");
  r = await req(`/api/a/approve/${g.id}`, "GET", null, bearer(sdev.token)); const ap = await r.json(); ok(ap.status === "pending" && ap.label === "Gamma" && ap.triesLeft === 5 && !("codeHash" in ap), "super device sees the request");
  r = await req(`/api/a/approve/${g.id}`, "POST", { action: "approve", code: "000000" }, bearer(sdev.token)); const bad = await r.json();
  ok(r.status === 403 && bad.triesLeft === 4, "wrong code from an app is counted");
  r = await req(`/api/a/approve/${g.id}`, "POST", { action: "approve", code: g.code }, bearer(sdev.token)); const good = await r.json();
  ok(r.status === 200 && good.status === "approved" && good.hostname === "gamma.shavi.in", "right code approves from an app");
  r = await req(`/api/a/approve/${g.id}`, "POST", { action: "approve", code: g.code }, bearer(sdev.token)); ok(r.status === 409, "cannot approve twice");
  const h = await (await req("/api/request", "POST", { computer: "VPS10", label: "Delta", port: 3389 }, { "CF-Connecting-IP": "6.6.6.7" })).json();
  r = await req(`/api/a/approve/${h.id}`, "POST", { action: "reject" }, bearer(sdev.token)); ok((await r.json()).status === "rejected", "reject from an app");
  r = await req(`/api/status/${h.id}`, "GET", null, { "X-Poll-Secret": h.pollSecret }); ok((await r.json()).status === "rejected", "server learns it was rejected");

  // ── a server fetches its own link key while updating ──
  r = await req("/api/agent/tunnel-token", "POST", {}, agentH(beta.sub, beta.key)); ok(r.status === 200 && (await r.json()).token === "TUNNELTOKEN", "updating server can fetch its link key");
  r = await req("/api/agent/tunnel-token", "POST", {}, agentH(beta.sub, "wrong")); ok(r.status === 403, "link key needs the server's secret");
  r = await req("/api/agent/tunnel-token", "POST", {}, agentH("legacy1", "x")); ok(r.status === 403, "old servers cannot ask for a link key");

  // ── cleanup, heartbeat sweep and removal ──
  await env.DB.prepare("UPDATE relay SET created_at = 1").run();
  await req("/api/agent/heartbeat", "POST", { version: "1.6" }, agentH(beta.sub, beta.key));
  const left = await env.DB.prepare("SELECT COUNT(*) AS n FROM relay").first(); ok(left.n === 0, "old relay rows are swept on heartbeat");
  r = await req("/console/api/server/beta/delete", "POST", { confirm: "beta" }, jsonH(SUPER)); ok((await r.json()).ok, "server removed");
  const rest = await env.DB.prepare("SELECT (SELECT COUNT(*) FROM relay_hot WHERE sub = 'beta') AS a, (SELECT COUNT(*) FROM relay WHERE sub = 'beta') AS b").first();
  ok(rest.a === 0 && rest.b === 0, "removing a server removes its relay state");
  r = await req("/a/api/servers", "GET", null, ck); ok(r.status === 200 && (await r.json()).every((x) => x.sub !== "beta"), "removed server disappears from the portal");
  r = await req(dash("beta", "live"), "GET", null, ck); ok(r.status === 404, "its dashboard is gone with it");
}
