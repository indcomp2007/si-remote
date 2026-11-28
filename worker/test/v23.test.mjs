// What SI Remote 2.3 added to the cloud service (WORKER+PAGE package): the sign-in screen of the PC program per server (branding table,
// console routes with their checks, brand.rev in the check-in answer, GET/POST /api/pc/branding), the password check a PC asks for before
// its remote screen (POST /api/pc/authcheck → relay path /api/authcheck with the caller role "pc", closed to administrators), and the version.
// Called from worker.test.mjs.

export default async function run(t) {
  const { req, ok, env, SUPER, ADMIN, STRANGER, jsonH, form } = t;
  const agentH = (sub, key) => ({ "X-Agent-Server": sub, "X-Agent-Key": key });
  let ipc = 0, cfc = 64;
  const nextIp = () => { ipc++; return `10.23.0.${ipc}`; };
  const keyOf = async (key) => {
    const tag = key.slice(0, 5);
    const raw = Buffer.from(key.slice(6), "base64url");
    const k = await crypto.subtle.importKey("raw", Buffer.from(env.CLIENT_KEY, "base64"), "AES-GCM", false, ["decrypt"]);
    return { tag, ...JSON.parse(new TextDecoder().decode(await crypto.subtle.decrypt({ name: "AES-GCM", iv: raw.subarray(0, 12), additionalData: new TextEncoder().encode(tag) }, k, raw.subarray(12)))) };
  };
  async function makeServer(name, version = "2.3", mode = "direct") {
    const ip = nextIp();
    const q = await (await req("/api/request", "POST", { computer: "PC-" + name, label: "Srv " + name, port: 3389, name, monitorPort: 8765, appVersion: version, mode }, { "CF-Connecting-IP": ip })).json();
    await req("/approve/" + q.id, "POST", "action=approve&code=" + q.code, form(SUPER));
    const st = await (await req("/api/status/" + q.id, "GET", null, { "X-Poll-Secret": q.pollSecret })).json();
    await req("/api/complete/" + q.id, "POST", null, { "X-Poll-Secret": q.pollSecret });
    const sv = { sub: name, key: st.agentSecret, ip, version };
    await req("/api/agent/heartbeat", "POST", { version }, { ...agentH(sv.sub, sv.key), "CF-Connecting-IP": ip });
    return sv;
  }
  const detail = async (sub, who = SUPER) => (await req(`/console/api/server/${sub}`, "GET", null, who)).json();
  const enroll = async (sv, pcName, extra = {}) => {
    const key = await keyOf((await detail(sv.sub)).server.enrollKey);
    return (await req("/api/enroll", "POST", { s: sv.sub, e: key.e, pc: pcName, user: "ravi", certFp: (++cfc).toString(16).padStart(2, "0").repeat(32), ...extra }, { "CF-Connecting-IP": nextIp() })).json();
  };
  const ping = (pc, extra = {}) => req("/api/device/ping", "POST", { id: pc.deviceId, secret: pc.deviceSecret, ...extra });
  const sleepMs = (ms) => new Promise((res) => setTimeout(res, ms));
  env.RELAY_STEP_MS = "20"; env.AUTHCHECK_WAIT_MS = "600";
  const takes = async (sv, tries = 300) => { for (let i = 0; i < tries; i++) { const q = await (await req("/api/agent/poll", "POST", { version: sv.version }, agentH(sv.sub, sv.key))).json(); if (q.reqs.length) return q; await sleepMs(10); } return null; };
  const answer = (sv, id, obj, status = 200) => req("/api/agent/relay-result", "POST", { id, status, type: "application/json; charset=utf-8", body: Buffer.from(JSON.stringify(obj)).toString("base64") }, agentH(sv.sub, sv.key));
  const png = (bytes) => "data:image/png;base64," + Buffer.concat([Buffer.from([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]), Buffer.alloc(bytes - 8, 7)]).toString("base64");
  const jpg = (bytes) => "data:image/jpeg;base64," + Buffer.concat([Buffer.from([0xFF, 0xD8, 0xFF, 0xE0]), Buffer.alloc(bytes - 4, 9)]).toString("base64");
  let r, x;

  const s = await makeServer("br23");
  await req("/console/api/server/br23/admins", "POST", { email: "owner@acme.in", sendKey: false }, jsonH(SUPER));
  const a = await enroll(s, "BR-A");
  const brand = (method = "GET", body, who = SUPER) => req("/console/api/server/br23/branding", method, body, method === "GET" ? who : jsonH(who));

  // ═════════ the defaults, and the ping answer ═════════
  r = await brand(); x = await r.json();
  ok(r.status === 200 && x.name === "Srv br23" && x.color === "#1F4E9C" && x.welcome === "Sign in to continue" && x.logo === null && x.rev === 0 && x.custom === false, "the default sign-in screen: the server's name, #1F4E9C, no logo, 'Sign in to continue', rev 0");
  x = await (await ping(a)).json();
  ok(x.brand && x.brand.rev === 0 && x.usb === "allow" && x.hotkey === "Ctrl+Alt+Q", "the check-in answer carries brand: { rev: 0 } next to usb and hotkey");
  r = await req("/api/pc/branding", "GET", null, { "X-Device-Id": a.deviceId, "X-Device-Secret": a.deviceSecret }); x = await r.json();
  ok(r.status === 200 && x.name === "Srv br23" && x.color === "#1F4E9C" && x.welcome === "Sign in to continue" && x.logo === null && x.rev === 0 && x.custom === undefined, "GET /api/pc/branding (headers) answers { name, color, welcome, logo, rev }");
  r = await req("/api/pc/branding", "POST", { id: a.deviceId, secret: a.deviceSecret, rev: 0 }); x = await r.json();
  ok(r.status === 200 && x.name === "Srv br23" && x.rev === 0, "POST /api/pc/branding with the check-in body works too");
  r = await req("/api/pc/branding", "GET", null, { "X-Device-Id": a.deviceId, "X-Device-Secret": "nope" }); ok(r.status === 404, "a wrong secret gets 404");
  r = await req("/api/pc/branding", "POST", { id: a.deviceId, secret: "nope" }); ok(r.status === 404, "a wrong secret in the body gets 404");
  r = await req("/api/pc/branding", "GET", null, {}); ok(r.status === 404, "no identity gets 404");

  // ═════════ saving: both roles, validation, rev++ ═════════
  r = await brand("POST", { name: "Acme Accounts", color: "#a0b1c2", welcome: "Welcome to Acme" }); x = await r.json();
  ok(r.status === 200 && x.ok === true && x.brand.name === "Acme Accounts" && x.brand.color === "#A0B1C2" && x.brand.welcome === "Welcome to Acme" && x.brand.rev === 1 && x.brand.custom === true, "a save answers { ok, brand } with rev 1 and the colour in upper case");
  x = await (await ping(a)).json();
  ok(x.brand.rev === 1 && x.next === 15, "the PCs learn rev 1 at their next check-in, which comes fast");
  x = await (await req("/api/pc/branding", "GET", null, { "X-Device-Id": a.deviceId, "X-Device-Secret": a.deviceSecret })).json();
  ok(x.name === "Acme Accounts" && x.color === "#A0B1C2" && x.welcome === "Welcome to Acme" && x.rev === 1, "and fetch the new screen");
  const logo = png(2000);
  r = await brand("POST", { logo }, ADMIN); x = await r.json();
  ok(r.status === 200 && x.brand.logo === logo && x.brand.rev === 2 && x.brand.name === "Acme Accounts", "an administrator of the server may set the logo; the other fields stay; rev 2");
  r = await brand("POST", { logo: jpg(3000) }); x = await r.json();
  ok(r.status === 200 && x.brand.logo.startsWith("data:image/jpeg;base64,/9j/") && x.brand.rev === 3, "a JPEG logo is accepted");
  r = await brand("POST", { name: "" }); x = await r.json();
  ok(r.status === 200 && x.brand.name === "Srv br23" && x.brand.rev === 4, "an empty name goes back to the server's name");
  r = await brand("POST", { welcome: null, logo: null }); x = await r.json();
  ok(r.status === 200 && x.brand.welcome === "Sign in to continue" && x.brand.logo === null && x.brand.rev === 5, "null clears the welcome line and the logo");
  r = await brand("POST", { welcome: "Sign in to continue" }); x = await r.json();
  ok(r.status === 200 && x.brand.rev === 6, "a value that differs from the stored one (even when it reads like the default) moves the revision on");
  r = await brand("POST", { welcome: "Sign in to continue" }); x = await r.json();
  ok(r.status === 200 && x.brand.rev === 6, "the same value again does not");
  const d1 = await detail("br23");
  ok(d1.audit.some((e) => e.action === "Sign-in screen changed"), "the audit line says: Sign-in screen changed");
  ok(!d1.audit.some((e) => e.detail && e.detail.includes("base64")), "no logo bytes in the log");
  // refusals
  for (const [body, why] of [[{ color: "red" }, "colour word"], [{ color: "#12345" }, "short colour"], [{ color: "#GGGGGG" }, "not hex"], [{ color: 5 }, "number colour"],
    [{ name: "x".repeat(61) }, "name 61"], [{ welcome: "w".repeat(201) }, "welcome 201"], [{ name: 5 }, "name number"],
    [{ logo: "data:image/gif;base64,R0lGODlh" }, "gif"], [{ logo: png(160 * 1024) }, "logo 160 KB"], [{ logo: "data:image/png;base64,AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" }, "png without its signature"],
    [{ logo: "data:image/jpeg;base64,iVBORw0KGgoAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" }, "jpeg with a png signature"], [{ logo: "http://x/logo.png" }, "a web address"], [{ logo: 7 }, "logo number"], [{}, "nothing"], [{ other: 1 }, "unknown field only"]]) {
    r = await brand("POST", body); x = await r.json();
    ok(r.status === 400 && typeof x.error === "string" && x.error.length > 5 && !/undefined/.test(x.error), `refused with a sentence: ${why} (${x.error})`);
  }
  ok((await (await brand()).json()).rev === 6, "a refused save changes nothing");
  r = await brand("POST", { logo: png(150 * 1024) }); x = await r.json();
  ok(r.status === 200 && x.brand.rev === 7, "a logo of exactly 150 KB is allowed");
  r = await brand("POST", { name: "Acme" }, STRANGER); ok(r.status === 404, "a stranger cannot change it (404, as for every route of a server they are not on)");
  r = await brand("GET", null, STRANGER); ok(r.status === 404, "nor read it");
  r = await req("/console/api/server/br23/branding", "POST", { name: "Acme" }, { ...jsonH(SUPER), Origin: "https://evil.example" }); ok(r.status === 403, "a request from another site is refused");
  r = await brand("GET", null, ADMIN); x = await r.json(); ok(r.status === 200 && x.rev === 7, "an administrator reads it");

  // ═════════ reset ═════════
  r = await brand("DELETE"); x = await r.json();
  ok(r.status === 200 && x.ok === true && x.brand.name === "Srv br23" && x.brand.color === "#1F4E9C" && x.brand.logo === null && x.brand.welcome === "Sign in to continue" && x.brand.custom === false && x.brand.rev === 8, "DELETE resets to the defaults and the revision moves on (8), so every PC fetches the defaults");
  ok((await (await ping(a)).json()).brand.rev === 8, "the check-in says rev 8");
  ok((await detail("br23")).audit.some((e) => e.action === "Sign-in screen reset"), "the audit line says: Sign-in screen reset");
  const other = await makeServer("br23b");
  r = await req("/console/api/server/br23b/branding", "DELETE", null, jsonH(SUPER)); x = await r.json();
  ok(r.status === 200 && x.brand.rev === 0, "resetting a server that was never changed stays at rev 0");
  ok((await (await req("/console/api/server/br23b/branding", "GET", null, SUPER)).json()).name === "Srv br23b", "each server has its own screen");
  r = await req("/console/api/me", "GET", null, SUPER); x = await r.json();
  ok(x.version === "4.0" && x.features.branding === true, "the Worker is 2.3 and announces branding");

  // ═════════ the password check before the remote screen ═════════
  const ts = await makeServer("ac23", "2.3", "tunnel");   // a server on the hosted link
  await req("/console/api/server/ac23/admins", "POST", { email: "owner@acme.in", sendKey: false }, jsonH(SUPER));
  const tkey = await keyOf((await detail("ac23")).server.enrollKey);
  const tpc = await (await req("/api/enroll", "POST", { s: "ac23", e: tkey.e, pc: "AC-PC", user: "ravi", hw: { v: 1, id: "23ab23ab23ab23ab", parts: {}, os: "Windows 11", installed: "2025-01-01", model: "Dell", name: "AC-PC" } }, { "CF-Connecting-IP": nextIp() })).json();
  const check = (body, extra = {}) => req("/api/pc/authcheck", "POST", { id: tpc.deviceId, secret: tpc.deviceSecret, ...body, ...extra });
  const relayRows = () => env.DB.prepare("SELECT * FROM relay WHERE sub = 'ac23' AND path = '/api/authcheck'").all().then((q) => q.results);

  r = await req("/api/pc/authcheck", "POST", { id: tpc.deviceId, secret: "nope", user: "ram", password: "Secret1!" }); ok(r.status === 404, "a wrong device secret gets 404");
  r = await check({ user: "", password: "x" }); x = await r.json();
  ok(r.status === 200 && x.ok === false && x.code === "wrong", "an empty user name is 'wrong' without asking the server");
  r = await check({ user: "ram" }); x = await r.json();
  ok(x.ok === false && x.code === "wrong", "a missing password is 'wrong' too");
  ok(!(await relayRows()).length, "nothing was queued for those");

  // the real thing: the monitor receives POST /api/authcheck with who = the PC's name and role "pc"
  let pending = check({ user: "ram", password: "Secret1!", pc: "23AB23AB23AB23AB" });
  let got = await takes(ts);
  ok(!!got, "the monitor receives the request");
  const rq = got.reqs[0];
  ok(rq.method === "POST" && rq.path === "/api/authcheck" && rq.role === "pc" && rq.who === "pc" && rq.query === "", "as POST /api/authcheck with role 'pc' and who 'pc'");
  let bodyIn = JSON.parse(rq.body);
  ok(bodyIn.user === "ram" && bodyIn.password === "Secret1!" && bodyIn.pc === "23ab23ab23ab23ab", "the body carries { user, password, pc } (the hardware id in lower case)");
  ok((await relayRows()).every((row) => row.body === null), "the password left the queue the moment the monitor took the request");
  await answer(ts, rq.id, { ok: true });
  r = await pending; x = await r.json();
  ok(r.status === 200 && JSON.stringify(x) === '{"ok":true}', "ok → { ok: true }");
  ok((await relayRows()).every((row) => row.result === null && row.body === null), "the answer was wiped once delivered");

  pending = check({ user: "ram", password: "wrong" });
  got = await takes(ts);
  await answer(ts, got.reqs[0].id, { ok: false, code: "wrong", text: "The user name or password is wrong.", extra: "dropped" });
  x = await (await pending).json();
  ok(JSON.stringify(x) === '{"ok":false,"code":"wrong","text":"The user name or password is wrong."}', "a refusal is handed back as { ok, code, text }; unknown fields are dropped");
  pending = check({ user: "ram", password: "wrong" });
  got = await takes(ts);
  await answer(ts, got.reqs[0].id, { ok: false, code: "paused", text: "Wait 15 minutes.", retryAfter: 900 });
  x = await (await pending).json();
  ok(x.ok === false && x.code === "paused" && x.retryAfter === 900 && x.text === "Wait 15 minutes.", "retryAfter comes through");
  pending = check({ user: "ram", password: "wrong" });
  got = await takes(ts);
  await answer(ts, got.reqs[0].id, { ok: false, code: "Weird Code!", text: "<b>x</b>" });
  x = await (await pending).json();
  ok(x.code === "error" && x.text === "b x /b", "an odd code becomes 'error'; the text is plain");
  pending = check({ user: "ram", password: "wrong" });
  got = await takes(ts);
  await answer(ts, got.reqs[0].id, { error: "Not found." }, 404);
  x = await (await pending).json();
  ok(x.ok === false && x.code === "error" && /could not check/.test(x.text), "a monitor answer that is not the pre-check JSON becomes a plain error");
  pending = check({ user: "ram", password: "wrong" });
  got = await takes(ts);
  ok(bodyIn = JSON.parse(got.reqs[0].body), "(taken)");
  r = await pending; x = await r.json();
  ok(r.status === 200 && JSON.stringify(x) === '{"ok":false,"code":"error","text":"The server did not answer. Try again."}', "no answer in time → the agreed error sentence");
  ok((await relayRows()).every((row) => row.body === null), "and no password is left behind");
  pending = check({ user: "ram", password: "wrong" });
  await sleepMs(700);
  r = await pending; x = await r.json();
  const left = (await relayRows()).filter((row) => row.taken_at === -1);
  ok(x.code === "error" && left.length >= 1 && left.every((row) => row.body === null), "a request nobody took is marked and its body is gone");

  // closed to administrators, however they try
  for (const who of [SUPER, ADMIN]) {
    r = await req("/console/api/server/ac23/dash/api/authcheck", "POST", { user: "ram", password: "x" }, jsonH(who)); ok(r.status === 404, "an administrator cannot relay POST /api/authcheck (404)");
    r = await req("/console/api/server/ac23/dash/api/authcheck", "GET", null, who); ok(r.status === 404, "nor GET it");
  }
  ok(!(await takes(ts, 5)), "nothing reached the monitor from those");
  const audits = (await detail("ac23")).audit;
  ok(!audits.some((e) => /Secret1!|wrong/.test(String(e.detail))), "no password in the log");

  // a server that is too old, or without a monitor, is skipped: the PC goes on as before
  const oldSrv = await makeServer("ac22", "2.2", "tunnel");
  const okey = await keyOf((await detail("ac22")).server.enrollKey);
  const opc = await (await req("/api/enroll", "POST", { s: "ac22", e: okey.e, pc: "OLD-PC", user: "ravi" }, { "CF-Connecting-IP": nextIp() })).json();
  r = await req("/api/pc/authcheck", "POST", { id: opc.deviceId, secret: opc.deviceSecret, user: "ram", password: "x" }); x = await r.json();
  ok(r.status === 200 && x.ok === true && x.skipped === true, "a 2.2 server: { ok: true, skipped: true }");
  ok(!(await takes(oldSrv, 5)), "nothing was queued for the 2.2 monitor");
  // a blocked PC
  await req(`/console/api/server/ac23/pcs/${tpc.deviceId}/block`, "POST", {}, jsonH(SUPER));
  x = await (await check({ user: "ram", password: "x" })).json();
  ok(x.ok === false && x.code === "pc", "a blocked PC is told 'pc' without asking the server");
  await req(`/console/api/server/ac23/pcs/${tpc.deviceId}/unblock`, "POST", {}, jsonH(SUPER));
  // the flood limit
  for (let i = 0; i < 25; i++) { const p = check({ user: "ram", password: "x" }); const g = await takes(ts, 50); if (g) await answer(ts, g.reqs[0].id, { ok: false, code: "wrong", text: "no" }); x = await (await p).json(); if (x.code === "paused") break; }
  ok(x.code === "paused" && x.retryAfter === 300, "more than 20 checks in 5 minutes from one PC are paused by the cloud service itself");

  // ═════════ the blocked list shared between the servers of the account (heartbeat "blocked" → answer "shared") ═════════
  const sa = await makeServer("sh23a"), sb = await makeServer("sh23b"), sc = await makeServer("sh23c");
  const beat = (sv, body) => req("/api/agent/heartbeat", "POST", body, { ...agentH(sv.sub, sv.key), "CF-Connecting-IP": sv.ip });
  const inAnHour = new Date(Date.now() + 3600_000).toISOString();
  const inADay = new Date(Date.now() + 86400_000).toISOString();
  x = await (await beat(sa, { version: "2.3" })).json();
  ok(Array.isArray(x.shared) && x.shared.length === 0, "a heartbeat answer carries shared: [] while nobody has blocked anything");
  x = await (await beat(sa, { version: "2.3", blocked: [
    { addr: "203.0.113.7", until: inAnHour, reason: "Wrong passwords at the Remote Desktop port: paused for 15 minutes" },
    { addr: "198.51.100.9", until: inADay, reason: "Wrong passwords at the Remote Desktop port: blocked for 24 hours" },
    { addr: "192.168.1.5", until: inAnHour, reason: "private: dropped" },
    { addr: "not an address", until: inAnHour, reason: "dropped" },
    { addr: "203.0.113.8", until: new Date(Date.now() - 1000).toISOString(), reason: "already over: dropped" },
    { addr: "203.0.113.9", until: "soon", reason: "no time: dropped" },
    { addr: "203.0.113.7", until: inADay, reason: "same address again: dropped" },
    "junk", null,
  ] })).json();
  ok(x.shared.length === 0, "the sender's own addresses are not in its own answer");
  const rowsA = await env.DB.prepare("SELECT addr, reason FROM blocked_shared WHERE sub = 'sh23a' ORDER BY addr").all();
  ok(rowsA.results.length === 2 && rowsA.results[0].addr === "198.51.100.9" && rowsA.results[1].addr === "203.0.113.7", "the list is stored per server: public addresses with a future end time only, one row per address");
  ok(rowsA.results[0].reason === "Wrong passwords at the Remote Desktop port: blocked for 24 hours", "the reason is kept");
  x = await (await beat(sb, { version: "2.3" })).json();
  ok(x.shared.length === 2 && x.shared.every((e) => e.from === "Srv sh23a") && x.shared.some((e) => e.addr === "203.0.113.7" && e.until === inAnHour) && x.shared.some((e) => e.addr === "198.51.100.9" && e.reason.startsWith("Wrong passwords")), "another server receives shared: [{ addr, until (ISO 8601), reason, from }] with the source server's label");
  ok(x.admins !== undefined && x.label === "Srv sh23b", "the usual heartbeat fields are still there");
  const rowsB = await env.DB.prepare("SELECT COUNT(*) AS n FROM blocked_shared WHERE sub = 'sh23b'").all();
  ok(rowsB.results[0].n === 0, "a heartbeat without a blocked list (an older monitor) stores nothing and keeps nothing");
  // the union: B blocks the same address with a longer time, C sees one row with the latest end
  x = await (await beat(sb, { version: "2.3", blocked: [{ addr: "203.0.113.7", until: inADay, reason: "Repeated failed sign-ins" }, { addr: "203.0.113.20", until: Date.now() + 1800_000, reason: "ms works too" }] })).json();
  ok(x.shared.length === 2 && x.shared.every((e) => e.from === "Srv sh23a"), "B's answer carries A's two addresses and not its own");
  x = await (await beat(sc, { version: "2.3", blocked: [] })).json();
  const seven = x.shared.find((e) => e.addr === "203.0.113.7");
  ok(x.shared.length === 3 && seven && seven.until === inADay && seven.from === "Srv sh23b", "C receives the union: one row per address, the latest end time and its server win");
  ok(x.shared.some((e) => e.addr === "203.0.113.20" && e.from === "Srv sh23b"), "a time in milliseconds is accepted too");
  // unblocked at the source: the next heartbeat of A without the address drops it for everyone
  x = await (await beat(sa, { version: "2.3", blocked: [{ addr: "198.51.100.9", until: inADay, reason: "still" }] })).json();
  ok(x.shared.length === 2 && x.shared.every((e) => e.from === "Srv sh23b"), "A's answer: B's addresses only");
  x = await (await beat(sc, { version: "2.3", blocked: [] })).json();
  ok(x.shared.length === 3 && !x.shared.some((e) => e.addr === "203.0.113.7" && e.from === "Srv sh23a") && x.shared.some((e) => e.addr === "203.0.113.7" && e.from === "Srv sh23b"), "an address A no longer sends is gone from A's share; B's copy of it stays");
  x = await (await beat(sb, { version: "2.3", blocked: [] })).json();
  x = await (await beat(sc, { version: "2.3", blocked: [] })).json();
  ok(x.shared.length === 1 && x.shared[0].addr === "198.51.100.9", "after B unblocks everything, only A's remaining address is shared");
  // a run-out row is swept
  await env.DB.prepare("UPDATE blocked_shared SET until = ? WHERE addr = '198.51.100.9'").bind(Date.now() - 1).run();
  x = await (await beat(sc, { version: "2.3", blocked: [] })).json();
  ok(x.shared.length === 0, "an address whose time ran out is no longer shared");
  // a big list is cut, not refused
  const many = []; for (let i = 0; i < 150; i++) many.push({ addr: `203.0.${Math.floor(i / 250)}.${(i % 250) + 1}`, until: inAnHour, reason: "r" + i });
  r = await beat(sa, { version: "2.3", blocked: many }); x = await r.json();
  const cnt = await env.DB.prepare("SELECT COUNT(*) AS n FROM blocked_shared WHERE sub = 'sh23a'").all();
  ok(r.status === 200 && cnt.results[0].n === 100, "at most 100 addresses are taken from one server");
  const statsA = await env.DB.prepare("SELECT stats FROM servers WHERE sub = 'sh23a'").first();
  ok(!/blocked/.test(statsA.stats), "the blocked list is not kept in the server's stats");
  r = await beat(sa, { version: "2.3", blocked: [] }); await beat(sb, { version: "2.3", blocked: [] }); await beat(sc, { version: "2.3", blocked: [] });

  // ═════════ 2.4: permanent blocks (no end) in the shared list ═════════
  const inAYear = new Date(Date.now() + 365 * 86400_000).toISOString();
  x = await (await beat(sa, { version: "2.4", blocked: [
    { addr: "203.0.113.50", until: inAYear, reason: "Wrong passwords at the Remote Desktop port: 10 in a day, blocked permanently", permanent: true },
    { addr: "203.0.113.51", until: inAYear, reason: "a year ahead without permanent: dropped (the 7-day cap)" },
    { addr: "203.0.113.52", reason: "permanent without any until", permanent: true },
    { addr: "203.0.113.53", until: inAnHour, reason: "permanent must be exactly true", permanent: "yes" },
    { addr: "192.168.9.9", reason: "private: dropped even when permanent", permanent: true },
  ] })).json();
  ok(x.shared.length === 0, "the sender's own permanent addresses are not in its own answer");
  const permRows = await env.DB.prepare("SELECT addr, until FROM blocked_shared WHERE sub = 'sh23a' ORDER BY addr").all();
  ok(permRows.results.length === 3 && permRows.results[0].addr === "203.0.113.50" && permRows.results[0].until === null && permRows.results[1].addr === "203.0.113.52" && permRows.results[1].until === null, "a permanent item is stored with until NULL whatever time it carried; a timed item beyond 7 days is still dropped");
  ok(permRows.results[2].addr === "203.0.113.53" && typeof permRows.results[2].until === "number", "permanent: 'yes' is not permanent: the item is timed");
  x = await (await beat(sb, { version: "2.4", blocked: [] })).json();
  const p50 = x.shared.find((e) => e.addr === "203.0.113.50"), p53 = x.shared.find((e) => e.addr === "203.0.113.53");
  ok(x.shared.length === 3 && p50 && p50.until === null && p50.permanent === true && p50.from === "Srv sh23a" && p50.reason.endsWith("blocked permanently"), "another server receives { addr, until: null, permanent: true, reason, from } for a permanent block");
  ok(p53 && p53.permanent === undefined && p53.until === inAnHour, "a timed item carries no permanent field");
  ok(x.shared[0].addr === "203.0.113.50" || x.shared[0].addr === "203.0.113.52", "permanent rows come first in the answer");
  // a permanent row wins over a timed one for the same address, whoever sent it
  x = await (await beat(sb, { version: "2.4", blocked: [{ addr: "203.0.113.50", until: inADay, reason: "B's timed block of the same address" }] })).json();
  x = await (await beat(sc, { version: "2.4", blocked: [] })).json();
  const win = x.shared.find((e) => e.addr === "203.0.113.50");
  ok(win && win.permanent === true && win.from === "Srv sh23a", "C sees the permanent block of A, not B's timed one, for the same address");
  // the sweep never removes a permanent row; the source stopping to send it does
  await env.DB.prepare("DELETE FROM blocked_shared WHERE until IS NOT NULL AND until <= ?").bind(Date.now() + 2 * 86400_000).run();   // as if two days passed
  x = await (await beat(sc, { version: "2.4", blocked: [] })).json();
  ok(x.shared.length === 2 && x.shared.every((e) => e.permanent === true && e.from === "Srv sh23a"), "after the timed rows ran out, the permanent ones are still shared");
  x = await (await beat(sa, { version: "2.4", blocked: [{ addr: "203.0.113.52", reason: "still", permanent: true }] })).json();
  x = await (await beat(sc, { version: "2.4", blocked: [] })).json();
  ok(x.shared.length === 1 && x.shared[0].addr === "203.0.113.52", "an address unblocked at the source (no longer sent) is gone for everyone, permanent or not");
  await beat(sa, { version: "2.4", blocked: [] }); await beat(sb, { version: "2.4", blocked: [] }); await beat(sc, { version: "2.4", blocked: [] });
  x = await (await beat(sc, { version: "2.4", blocked: [] })).json();
  ok(x.shared.length === 0, "nothing left");
}
