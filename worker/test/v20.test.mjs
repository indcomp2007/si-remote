// What SI Remote 2.0 added to the cloud service: servers that connect directly (no provider calls at all), the certificate
// fingerprints of PCs, the allow-list for the server, the address and port, switching between the two kinds of link, and the new keys.
// Called from worker.test.mjs with that file's helpers.

export default async function run(t) {
  const { req, ok, env, SUPER, ADMIN, STRANGER, jsonH, form, calls, mock, policies, mails } = t;
  const agentH = (sub, key) => ({ "X-Agent-Server": sub, "X-Agent-Key": key });
  const sleepMs = (ms) => new Promise((res) => setTimeout(res, ms));
  const fp = (c) => c.repeat(64);
  const WORDS = /cloudflare|argo|cfd_|cfargo|zero ?trust|workers\.dev|trycloudflare|tunnel/i;
  let ipc = 0;
  const nextIp = () => { ipc++; return `10.20.0.${ipc}`; };
  const keyOf = async (key) => {
    const tag = key.slice(0, 5);
    const raw = Buffer.from(key.slice(6), "base64url");
    const k = await crypto.subtle.importKey("raw", Buffer.from(env.CLIENT_KEY, "base64"), "AES-GCM", false, ["decrypt"]);
    return { tag, ...JSON.parse(new TextDecoder().decode(await crypto.subtle.decrypt({ name: "AES-GCM", iv: raw.subarray(0, 12), additionalData: new TextEncoder().encode(tag) }, k, raw.subarray(12)))) };
  };
  async function makeServer(name, mode, version = "2.0", ip = nextIp()) {
    const body = { computer: "PC-" + name, label: "Srv " + name, port: 3389, name, monitorPort: 8765, appVersion: version };
    if (mode) body.mode = mode;
    const q = await (await req("/api/request", "POST", body, { "CF-Connecting-IP": ip })).json();
    await req("/approve/" + q.id, "POST", "action=approve&code=" + q.code, form(SUPER));
    const st = await (await req("/api/status/" + q.id, "GET", null, { "X-Poll-Secret": q.pollSecret })).json();
    const c = await (await req("/api/complete/" + q.id, "POST", null, { "X-Poll-Secret": q.pollSecret })).json();
    const sv = { sub: name, key: st.agentSecret, version, ip, status: st, done: c };
    await req("/api/agent/heartbeat", "POST", { version }, { ...agentH(sv.sub, sv.key), "CF-Connecting-IP": ip });
    await req(`/console/api/server/${name}/admins`, "POST", { email: "owner@acme.in", sendKey: false }, jsonH(SUPER));
    return sv;
  }
  const detail = async (sub, who = SUPER) => (await req(`/console/api/server/${sub}`, "GET", null, who)).json();
  const direct = (sv, body = {}, ip = sv.ip) => req("/api/agent/direct", "POST", body, { ...agentH(sv.sub, sv.key), "CF-Connecting-IP": ip });
  const row = (sub) => env.DB.prepare("SELECT * FROM servers WHERE sub = ?").bind(sub).first();
  const enrollWith = async (sv, extra) => {
    const key = await keyOf((await detail(sv.sub)).server.enrollKey);
    return req("/api/enroll", "POST", { s: sv.sub, e: key.e, pc: "PC-" + Math.random().toString(36).slice(2, 6), user: "ravi", ...extra }, { "CF-Connecting-IP": nextIp() });
  };
  const ping = (pc, extra = {}) => req("/api/device/ping", "POST", { id: pc.deviceId, secret: pc.deviceSecret, ...extra });
  let r, x, n;

  // ═════════ a direct server asks for nothing at the provider ═════════
  n = calls.length;
  const d1 = await makeServer("dir20", "direct");
  ok(calls.length === n, "setting up a direct server makes no provider call at all (" + (calls.length - n) + ")");
  ok(d1.status.mode === "direct" && d1.status.tunnelId === null && d1.status.tunnelToken === null && typeof d1.status.agentSecret === "string", "the status says direct, has no connection key, but still gives the server its agent key");
  ok(d1.done.status === "completed" && d1.done.mode === "direct" && d1.done.connections === 0, "completing a direct server needs no wait");
  let srow = await row("dir20");
  ok(srow.link_mode === "direct" && srow.direct_port === 443 && srow.tunnel_id === null && srow.rdp_app_id === null && srow.direct_rev === 0 && srow.server_fp === null, "the server row is direct on port 443 with nothing at the provider");
  ok(srow.ip === d1.ip, "the server's address is the one the request came from");
  let k = await keyOf(d1.done.clientKey);
  ok(k.tag === "SIRK2" && k.v === 4 && k.m === "direct" && k.a === d1.ip && k.q === 443 && k.f === null && k.s === "dir20" && k.n === "Srv dir20" && k.p === 13389 && /^[0-9a-f]{48}$/.test(k.e) && typeof k.h === "string",
    "a direct server's key is SIRK2 version 4 with mode, address, port and (not yet known) fingerprint");
  const mailsText = mails.slice(-2).map((m) => Buffer.from(String(m.raw).split("\r\n\r\n")[1].replace(/\r\n/g, ""), "base64").toString("utf8")).join(" ");
  ok(!WORDS.test(mailsText), "the mail with the key uses no provider words");

  // an older Server Setup sends no mode and gets the old behaviour
  n = calls.length;
  const t1 = await makeServer("tun20", undefined, "1.9");
  ok(calls.length > n + 5 && calls.some((c) => c.includes("/cfd_tunnel")), "a request without a mode still builds the private connection");
  srow = await row("tun20");
  ok(srow.link_mode === "tunnel" && srow.tunnel_id === "tun1" && srow.rdp_app_id && t1.status.mode === "tunnel" && t1.status.tunnelToken === "TUNNELTOKEN", "and the row, the status and the token are as before");
  k = await keyOf(t1.done.clientKey);
  ok(k.tag === "SIRK1" && k.v === 3 && k.m === undefined, "its key is still SIRK1 version 3");
  r = await req("/api/request", "POST", { computer: "X", label: "x", port: 3389, mode: "sideways" }, { "CF-Connecting-IP": nextIp() }); x = await r.json();
  ok(r.status === 200 && x.id, "an unknown mode is treated like none");
  const bad = await (await req("/api/status/" + x.id, "GET", null, { "X-Poll-Secret": x.pollSecret })).json();
  ok(bad.mode === "tunnel", "and gets the private connection");

  // ═════════ enrolment ═════════
  r = await enrollWith(d1, {}); x = await r.json();
  ok(r.status === 400 && x.error === "bad_cert", "a PC without its certificate cannot join a direct server");
  r = await enrollWith(d1, { certFp: "not-hex" }); ok(r.status === 400, "a malformed fingerprint is refused");
  r = await enrollWith(d1, { certFp: fp("a").slice(0, 63) }); ok(r.status === 400, "a short fingerprint is refused");
  n = calls.length;
  r = await enrollWith(d1, { certFp: fp("A") }); const pc1 = await r.json();
  ok(r.status === 200 && calls.length === n, "enrolling on a direct server makes no provider call");
  ok(/^[0-9a-f]{24}$/.test(pc1.deviceId) && /^[0-9a-f]{48}$/.test(pc1.deviceSecret) && pc1.clientId === "" && pc1.clientSecret === "" && typeof pc1.hostname === "string" && pc1.label === "Srv dir20",
    "the answer has deviceId, deviceSecret and empty clientId and clientSecret");
  ok(pc1.link.mode === "direct" && pc1.link.host === d1.ip && pc1.link.port === 443 && pc1.link.fp === null && pc1.link.hostname === null, "and the link: direct, the address, the port, the server fingerprint (not yet known)");
  let drow = await env.DB.prepare("SELECT * FROM devices WHERE id = ?").bind(pc1.deviceId).first();
  ok(drow.cert_fp === fp("a") && !drow.token_id && !drow.client_id && drow.status === "active", "the fingerprint is stored in lower case, no service key is made");
  ok((await row("dir20")).direct_rev === 1, "enrolling bumps the revision");
  r = await ping(pc1); x = await r.json();
  ok(r.status === 200 && x.status === "active" && x.link.mode === "direct" && x.tokenId === undefined && x.link.tokenId === undefined, "the PC checks in with its own secret and gets no service key");
  ok(calls.length === n, "and that needs no provider call either");
  r = await req("/api/device/ping", "POST", { id: pc1.deviceId, secret: "wrong" }); ok(r.status === 404, "a wrong secret is refused");
  const pc2 = await (await enrollWith(d1, { certFp: fp("b") })).json();
  const again = await (await enrollWith(d1, { certFp: fp("b") })).json();
  ok(again.deviceId !== pc2.deviceId && (await env.DB.prepare("SELECT COUNT(*) AS n FROM devices WHERE sub='dir20'").first()).n === 2, "a PC set up again with the same certificate replaces its earlier entry");
  const pc3 = again;

  // ═════════ the allow-list for the server ═════════
  r = await req("/api/agent/direct", "POST", {}, agentH("dir20", "wrong")); ok(r.status === 403, "the allow-list needs the server's key");
  n = calls.length;
  r = await direct(d1, { serverFp: fp("5"), port: 443, listening: true, sessions: 2, version: "2.0" }); x = await r.json();
  ok(r.status === 200 && x.mode === "direct" && x.port === 443 && x.host === d1.ip && x.revision === await (async () => (await row("dir20")).direct_rev)()
    && Array.isArray(x.devices) && x.devices.length === 2 && x.devices.includes(fp("a")) && x.devices.includes(fp("b")), "the monitor gets mode, port, address, revision and both fingerprints");
  ok(calls.length === n, "no provider call there either");
  srow = await row("dir20");
  ok(srow.server_fp === fp("5") && JSON.parse(srow.direct_state).listening === true && JSON.parse(srow.direct_state).sessions === 2, "its fingerprint and state are kept");
  k = await keyOf((await detail("dir20")).server.enrollKey);
  ok(k.tag === "SIRK2" && k.f === fp("5") && k.m === "direct", "the stored key now carries the server fingerprint");
  const revA = x.revision;
  x = await (await direct(d1, { serverFp: "zz", listening: "yes", sessions: -4 })).json();
  ok(x.revision === revA && JSON.parse((await row("dir20")).direct_state).listening === false && (await row("dir20")).server_fp === fp("5"), "garbage in a report changes nothing but the state");
  r = await direct(d1, { serverFp: fp("5") }, "10.20.9.9");
  ok((await row("dir20")).ip === "10.20.9.9", "the address follows the server's own calls");
  await direct(d1, { serverFp: fp("5") }, d1.ip);
  x = await (await ping(pc1)).json();
  ok(x.link.fp === fp("5") && x.link.host === d1.ip && x.link.port === 443, "PCs learn the fingerprint at their next check-in");
  // a blocked or removed PC leaves the list
  r = await req(`/console/api/server/dir20/pcs/${pc3.deviceId}/block`, "POST", {}, jsonH(ADMIN));
  x = await (await direct(d1, {})).json();
  ok(r.status === 200 && !x.devices.includes(fp("b")) && x.devices.includes(fp("a")) && x.revision > revA, "blocking a PC removes it from the list and bumps the revision");
  const revB = x.revision;
  await req(`/console/api/server/dir20/pcs/${pc3.deviceId}/unblock`, "POST", {}, jsonH(ADMIN));
  x = await (await direct(d1, {})).json();
  ok(x.devices.includes(fp("b")) && x.revision > revB, "unblocking puts it back");
  n = calls.length;
  const revC = x.revision;
  r = await req(`/console/api/server/dir20/pcs/${pc1.deviceId}/remove`, "POST", {}, jsonH(ADMIN));
  x = await (await direct(d1, {})).json();
  ok(r.status === 200 && x.devices.length === 1 && !x.devices.includes(fp("a")) && x.revision > revC && calls.length === n, "removing a PC takes it off the list (no provider call)");
  const revD = x.revision;
  r = await req(`/console/api/server/dir20/pcs/batch`, "POST", { ids: [pc3.deviceId], action: "block" }, jsonH(ADMIN));
  x = await (await direct(d1, {})).json();
  ok(r.status === 200 && x.devices.length === 0 && x.revision > revD, "a batch block empties the list; an empty list is sent explicitly");
  await req(`/console/api/server/dir20/pcs/batch`, "POST", { ids: [pc3.deviceId], action: "unblock" }, jsonH(ADMIN));
  r = await req("/api/device/remove", "POST", { id: pc3.deviceId, secret: pc3.deviceSecret });
  x = await (await direct(d1, {})).json();
  ok(r.status === 200 && x.devices.length === 0, "a PC that uninstalls itself leaves the list");
  x = await (await direct(d1, {})).json(); const revE = x.revision;
  x = await (await direct(d1, {})).json();
  ok(x.revision === revE, "asking again does not change the revision");

  // a PC that was set up before 2.0 adds its certificate when it checks in
  const old = await makeServer("old20", undefined, "1.9");
  const oldKey = await keyOf((await detail("old20")).server.enrollKey);
  const oe = await (await req("/api/enroll", "POST", { s: "old20", e: oldKey.e, pc: "OLD-PC", user: "meena" }, { "CF-Connecting-IP": nextIp() })).json();
  ok(oe.link.mode === "tunnel" && oe.link.hostname === "old20.shavi.in" && oe.link.host === null && oe.link.port === null && oe.link.fp === null && oe.clientId && oe.clientSecret && oe.deviceSecret === oe.clientSecret,
    "an old-style enrolment still returns the service key, plus link and deviceSecret");
  const oping = (extra = {}) => req("/api/device/ping", "POST", { id: oe.deviceId, secret: oe.clientSecret, ...extra });
  const rev0 = (await row("old20")).direct_rev;
  x = await (await oping()).json();
  ok(x.link.mode === "tunnel" && x.link.hostname === "old20.shavi.in" && x.link.tokenId === undefined && x.link.tokenSecret === undefined, "a tunnel PC with a key is told the mode and hostname, no key again");
  await oping({ certFp: fp("c"), linkMode: "tunnel" });
  drow = await env.DB.prepare("SELECT cert_fp, link_applied FROM devices WHERE id = ?").bind(oe.deviceId).first();
  ok(drow.cert_fp === fp("c") && drow.link_applied === "tunnel" && (await row("old20")).direct_rev === rev0 + 1, "a ping with a new certificate stores it, the mode the PC runs, and bumps the revision");
  await oping({ certFp: fp("c") });
  ok((await row("old20")).direct_rev === rev0 + 1, "the same certificate again changes nothing");
  await oping({ certFp: "nonsense" });
  ok((await env.DB.prepare("SELECT cert_fp FROM devices WHERE id = ?").bind(oe.deviceId).first()).cert_fp === fp("c"), "a malformed certificate in a ping is ignored");
  x = await (await oping({ hasToken: false })).json();
  ok(x.link.tokenId && x.link.tokenSecret && x.link.tokenId !== oe.clientId, "a PC that says it lost its service key gets a new one");
  const pcRows = (await detail("old20")).pcs;
  ok(pcRows[0].certFp === fp("c") && pcRows[0].linkMode === "tunnel", "the PC list shows the certificate and the link mode of each PC");

  // ═════════ address and port (main administrator) ═════════
  const lk = (sub, body, who = SUPER) => req(`/console/api/server/${sub}/link`, "POST", body, jsonH(who));
  r = await lk("dir20", { host: "pcs.acme.in" }, ADMIN); x = await r.json();
  ok(r.status === 403 && x.error === "Only the main administrator can do this.", "an administrator of the server cannot change the address");
  r = await lk("dir20", { host: "pcs.acme.in" }, STRANGER); ok(r.status === 404, "someone without access finds nothing");
  r = await lk("dir20", {}); ok(r.status === 400, "nothing to change is refused");
  for (const bad of ["http://x.in", "a b", "-x.in", "x..in", "999.1.1.1", "x.in/path", "1234", "1:2"]) {
    r = await lk("dir20", { host: bad }); ok(r.status === 400, `the address "${bad}" is refused`);
  }
  for (const badPort of [0, 70000, 3389, 80, 445, 5985, 1.5, "abc", null]) {
    r = await lk("dir20", { port: badPort }); ok(r.status === 400, `the port ${JSON.stringify(badPort)} is refused`);
  }
  const revF = (await row("dir20")).direct_rev;
  r = await lk("dir20", { host: "Pcs.Acme.in", port: 8443 }); x = await r.json();
  ok(r.status === 200 && x.ok === true && x.link.host === "Pcs.Acme.in" && x.link.hostCustom === "Pcs.Acme.in" && x.link.port === 8443 && x.link.mode === "direct" && x.link.serverFp === fp("5"), "the main administrator sets name and port; the answer shows the link");
  ok((await row("dir20")).direct_rev === revF + 1, "the revision went up by one");
  x = await (await direct(d1, {})).json();
  ok(x.host === "Pcs.Acme.in" && x.port === 8443, "the monitor gets the new address and port");
  x = await (await detail("dir20", ADMIN)).server.link;
  ok(x.mode === "direct" && x.host === "Pcs.Acme.in" && x.port === 8443 && x.serverFp === fp("5") && "listening" in x && "sessions" in x && "reportedAt" in x, "an administrator sees the link of the server (host, port, fingerprint, state)");
  const lst = await (await req("/console/api/servers", "GET", null, SUPER)).json();
  ok(lst.find((v) => v.sub === "dir20").link.port === 8443 && lst.find((v) => v.sub === "tun20").link.mode === "tunnel" && lst.find((v) => v.sub === "tun20").link.host === null, "the list shows the link of every server");
  k = await keyOf((await detail("dir20")).server.enrollKey);
  ok(k.a === "Pcs.Acme.in" && k.q === 8443 && k.f === fp("5"), "the stored client key follows the new address and port");
  r = await lk("dir20", { host: "" }); x = await r.json();
  ok(r.status === 200 && x.link.hostCustom === null && x.link.host === d1.ip, "an empty name goes back to the server's own address");
  r = await lk("dir20", { host: "203.0.113.5" }); ok(r.status === 200, "an IPv4 address is accepted");
  r = await lk("dir20", { host: "2001:db8::1" }); ok(r.status === 200, "an IPv6 address is accepted");
  r = await lk("dir20", { host: null }); ok(r.status === 200, "null clears the name too");
  // the monitor's own port change is adopted only when the console has not changed anything meanwhile
  let cur = await (await direct(d1, {})).json();
  x = await (await direct(d1, { port: 9443, revision: cur.revision })).json();
  ok(x.port === 9443 && x.revision === cur.revision + 1, "a port changed on the server itself is adopted when it knew the latest revision");
  x = await (await direct(d1, { port: 7443, revision: cur.revision })).json();
  ok(x.port === 9443, "but not when its revision is out of date");
  x = await (await direct(d1, { port: 3389, revision: x.revision })).json();
  ok(x.port === 9443, "nor a port that is not allowed");
  const aud = (await detail("dir20")).audit.filter((a) => a.action === "Direct link changed");
  ok(aud.length >= 3 && aud.every((a) => !WORDS.test(a.detail + a.action)), "the changes are in the activity log");

  // ═════════ switching ═════════
  const sw = (sub, body, who = SUPER) => req(`/console/api/server/${sub}/link-mode`, "POST", body, jsonH(who));
  r = await sw("dir20", { mode: "tunnel" }, ADMIN); x = await r.json();
  ok(r.status === 403 && x.error === "Only the main administrator can do this.", "an administrator cannot switch the mode");
  r = await sw("dir20", { mode: "both" }); ok(r.status === 400, "an unknown mode is refused");
  r = await sw("old20", { mode: "direct" }); x = await r.json();
  ok(r.status === 409 && x.error === "This server runs SI Remote 1.9. Update it to 2.0 to use this.", "a server older than 2.0 cannot switch to direct");
  ok((await row("old20")).link_mode === "tunnel", "and stays as it was");
  r = await req("/api/agent/tunnel-token", "POST", {}, agentH("dir20", d1.key)); x = await r.json();
  ok(r.status === 409 && x.error === "direct", "a direct server is not given a connection key");

  // failure: nothing changes, what was made is taken away
  const pcT = await (await enrollWith(d1, { certFp: fp("d") })).json();
  mock.fail.push({ method: "POST", prefix: "/accounts/A/cfd_tunnel", status: 500 });
  n = calls.length;
  r = await sw("dir20", { mode: "tunnel" }); x = await r.json();
  mock.fail.length = 0;
  ok(r.status === 502 && typeof x.error === "string" && !WORDS.test(x.error) && !/Provider|\/accounts/.test(x.error), "a failed switch answers a plain sentence");
  srow = await row("dir20");
  ok(srow.link_mode === "direct" && !srow.tunnel_id && !srow.rdp_app_id, "the mode and the row are unchanged");
  const made = calls.slice(n).filter((c) => c.startsWith("POST") && c.endsWith("/access/apps")).length, undone = calls.slice(n).filter((c) => c.startsWith("DELETE") && c.includes("/access/apps/")).length;
  ok(made >= 1 && undone === made, "the sign-in rules made on the way were deleted again");
  ok((await detail("dir20")).audit.every((a) => a.action !== "Connection mode changed"), "no activity entry for a switch that did not happen");

  // success
  n = calls.length;
  r = await sw("dir20", { mode: "tunnel" }); x = await r.json();
  const newCalls = calls.slice(n);
  ok(r.status === 200 && x.ok === true && x.link.mode === "tunnel" && x.link.host === null && Array.isArray(x.problems), "switching to the private connection works");
  ok(newCalls.some((c) => c.startsWith("POST") && c.endsWith("/cfd_tunnel")) && newCalls.some((c) => c.includes("/access/apps")) && newCalls.some((c) => c.includes("dns_records") && c.startsWith("POST")), "it made the connection, the sign-in rules and the addresses");
  srow = await row("dir20");
  ok(srow.link_mode === "tunnel" && srow.tunnel_id === "tun1" && srow.rdp_app_id && srow.monitor_app_id && srow.tunnel_name === "srv-dir20", "and kept their ids");
  k = await keyOf((await detail("dir20")).server.enrollKey);
  ok(k.tag === "SIRK1" && k.v === 3 && k.e, "the stored key is back to SIRK1 with the same enrolment secret");
  r = await req("/api/agent/tunnel-token", "POST", {}, agentH("dir20", d1.key)); x = await r.json();
  ok(r.status === 200 && x.token === "TUNNELTOKEN", "the server can now fetch its connection key");
  let poll = await (await req("/api/agent/poll", "POST", { version: "2.0" }, agentH("dir20", d1.key))).json();
  ok(poll.directMode === "tunnel", "the poll answer tells the monitor the mode");
  x = await (await direct(d1, {})).json();
  ok(x.mode === "tunnel", "and so does the allow-list answer");
  // the PC (set up while direct, without a service key) gets one at its next check-in
  n = calls.length;
  x = await (await ping(pcT)).json();
  ok(x.link.mode === "tunnel" && x.link.hostname === "dir20.shavi.in" && x.link.host === null && x.link.fp === null && x.link.tokenId && x.link.tokenSecret, "a PC that has no service key gets one with its answer, plus the mode and the address name");
  const inPolicy = [...policies.values()].find((p) => p.name === "Client PCs");
  ok(inPolicy && inPolicy.include.length === 1, "and is let in by the sign-in rules");
  x = await (await ping(pcT)).json();
  ok(x.link.tokenId === undefined && x.link.tokenSecret === undefined, "the key is handed over once");
  // enrolling now goes the old way
  r = await enrollWith(d1, { certFp: fp("e") }); x = await r.json();
  ok(x.clientId && x.clientSecret && x.link.mode === "tunnel", "a new PC on a server using the private connection gets a service key");
  const sameAgain = await sw("dir20", { mode: "tunnel" });
  ok(sameAgain.status === 200, "switching to what it already is succeeds");

  // back to direct
  n = calls.length;
  const revG = (await row("dir20")).direct_rev;
  r = await sw("dir20", { mode: "direct" }); x = await r.json();
  ok(r.status === 200 && x.link.mode === "direct" && (await row("dir20")).direct_rev > revG, "switching back to direct works and bumps the revision");
  ok(!calls.slice(n).some((c) => c.startsWith("DELETE")), "the connection and the sign-in rules are kept unless asked");
  srow = await row("dir20");
  ok(srow.tunnel_id === "tun1" && srow.rdp_app_id, "so they are still in the row");
  k = await keyOf((await detail("dir20")).server.enrollKey);
  ok(k.tag === "SIRK2" && k.m === "direct", "the stored key is SIRK2 again");
  poll = await (await req("/api/agent/poll", "POST", { version: "2.0" }, agentH("dir20", d1.key))).json();
  ok(poll.directMode === "direct", "the monitor learns it from the poll");
  r = await req("/api/agent/tunnel-token", "POST", {}, agentH("dir20", d1.key)); ok(r.status === 409, "no connection key while direct");
  // switching to tunnel again re-uses what exists
  n = calls.length;
  r = await sw("dir20", { mode: "tunnel" });
  ok(r.status === 200 && !calls.slice(n).some((c) => c.startsWith("POST") && (c.endsWith("/cfd_tunnel") || c.endsWith("/access/apps"))), "switching to the private connection again re-uses the existing one");
  // and removing it
  n = calls.length;
  r = await sw("dir20", { mode: "direct", removeTunnel: true }); x = await r.json();
  const del = calls.slice(n).filter((c) => c.startsWith("DELETE"));
  srow = await row("dir20");
  ok(r.status === 200 && x.problems.length === 0 && del.some((c) => c.includes("/cfd_tunnel/")) && del.some((c) => c.includes("/access/apps/")) && del.some((c) => c.includes("/service_tokens/")), "switching to direct and removing the private connection deletes it");
  ok(srow.link_mode === "direct" && !srow.tunnel_id && !srow.rdp_app_id && !srow.monitor_app_id && !srow.device_policy_id, "and clears it from the row");
  ok((await env.DB.prepare("SELECT COUNT(*) AS n FROM devices WHERE sub='dir20' AND token_id IS NOT NULL AND token_id != ''").first()).n === 0, "and the PCs' service keys");
  const swLog = (await detail("dir20")).audit.filter((a) => a.action === "Connection mode changed");
  ok(swLog.length >= 4 && swLog.every((a) => !WORDS.test(a.detail)), "every switch is in the activity log, in plain words");

  // ═════════ the relay route ═════════
  env.RELAY_STEP_MS = "20";
  const dash = (sub, p) => `/console/api/server/${sub}/dash/api/${p}`;
  const takes = async (sv) => { for (let i = 0; i < 300; i++) { const q = await (await req("/api/agent/poll", "POST", { version: sv.version }, agentH(sv.sub, sv.key))).json(); if (q.reqs.length) return q; await sleepMs(10); } throw new Error("no request arrived"); };
  const answer = (sv, id, obj) => req("/api/agent/relay-result", "POST", { id, status: 200, type: "application/json; charset=utf-8", body: Buffer.from(JSON.stringify(obj)).toString("base64") }, agentH(sv.sub, sv.key));
  for (const who of [SUPER, ADMIN]) {
    const pending = req(dash("dir20", "direct"), "GET", null, jsonH(who));
    const got = await takes(d1);
    await answer(d1, got.reqs[0].id, { mode: "direct", port: 8443 });
    r = await pending;
    ok(r.status === 200 && got.reqs[0].path === "/api/direct" && got.reqs[0].method === "GET", "both roles can read the direct link of a 2.0 server");
  }
  r = await req(dash("dir20", "direct"), "POST", { action: "port", port: 8443 }, jsonH(ADMIN)); x = await r.json();
  ok(r.status === 403 && x.error === "Only the main administrator can do this.", "an administrator cannot change it through the relay");
  { const pending = req(dash("dir20", "direct"), "POST", { action: "port", port: 8443 }, jsonH(SUPER)); const got = await takes(d1); await answer(d1, got.reqs[0].id, { ok: true }); r = await pending;
    ok(r.status === 200 && got.reqs[0].method === "POST" && got.reqs[0].role === "super", "the main administrator can"); }
  r = await req(dash("old20", "direct"), "GET", null, jsonH(SUPER)); x = await r.json();
  ok(r.status === 409 && x.error === "This server runs SI Remote 1.9. Update it to 2.0 to use this.", "a monitor older than 2.0 is told to update");
  ok(!(await (await req("/api/agent/poll", "POST", { version: "1.9" }, agentH("old20", old.key))).json()).reqs.length, "and nothing was queued for it");
  r = await req(dash("dir20", "directx"), "GET", null, jsonH(SUPER)); ok(r.status === 404, "other routes are still closed");

  // ═════════ deleting ═════════
  const d2 = await makeServer("gone20", "direct");
  await (await enrollWith(d2, { certFp: fp("f") })).json();
  n = calls.length;
  r = await req("/console/api/server/gone20/delete", "POST", { confirm: "gone20" }, jsonH(SUPER)); x = await r.json();
  ok(r.status === 200 && x.ok && x.problems.length === 0 && calls.length === n, "deleting a direct server makes no provider call");

  // ═════════ nothing readable names the provider ═════════
  const texts = JSON.stringify([(await detail("dir20")).server.link, (await detail("dir20")).pcs, (await req("/console/api/servers", "GET", null, SUPER).then((q) => q.json())).map((v) => v.link)]);
  ok(!/cloudflare|argo|cfd_|cfargo|zero ?trust|workers\.dev/i.test(texts), "the link fields shown to people use no provider words");
}
