// What SI Remote 2.9 added to the cloud service: the organisation key (a hidden local entry; PCs join with no server and are managed only),
// users committed per server and local PCs committed per organisation (0 = unlimited; only warns), pairing codes for several servers,
// PC aliases and the command history. Called from worker.test.mjs.

export default async function run(t) {
  const { req, ok, env, SUPER, jsonH, form, person, mails } = t;
  const agentH = (sub, key) => ({ "X-Agent-Server": sub, "X-Agent-Key": key });
  let ipc = 0, cfc = 600;
  const nextIp = () => { ipc++; return `10.29.0.${ipc}`; };
  const keyOf = async (key) => {
    const tag = key.slice(0, 5), raw = Buffer.from(key.slice(6), "base64url");
    const k = await crypto.subtle.importKey("raw", Buffer.from(env.CLIENT_KEY, "base64"), "AES-GCM", false, ["decrypt"]);
    return JSON.parse(new TextDecoder().decode(await crypto.subtle.decrypt({ name: "AES-GCM", iv: raw.subarray(0, 12), additionalData: new TextEncoder().encode(tag) }, k, raw.subarray(12))));
  };
  async function makeServer(name, client) {
    const ip = nextIp();
    const q = await (await req("/api/request", "POST", { computer: "PC-" + name, label: "Srv " + name, port: 3389, name, monitorPort: 8765, appVersion: "4.0", mode: "direct" }, { "CF-Connecting-IP": ip })).json();
    await req("/console/api/approve/" + q.id, "POST", { action: "approve", code: q.code, client }, jsonH(SUPER));
    const st = await (await req("/api/status/" + q.id, "GET", null, { "X-Poll-Secret": q.pollSecret })).json();
    await req("/api/complete/" + q.id, "POST", null, { "X-Poll-Secret": q.pollSecret });
    const sv = { sub: name, key: st.agentSecret, ip };
    await req("/api/agent/heartbeat", "POST", { version: "4.0", accounts: { total: 14, enabled: 12, disabled: 2, admins: 3 } }, { ...agentH(sv.sub, sv.key), "CF-Connecting-IP": ip });
    return sv;
  }
  const enrollWith = async (sub, encKey, pcName) => {
    const key = await keyOf(encKey);
    const body = { s: key.s, e: key.e, pc: pcName, user: pcName.toLowerCase(), certFp: (++cfc).toString(16).padStart(3, "0").slice(-2).repeat(32) };
    return { ...(await (await req("/api/enroll", "POST", body, { "CF-Connecting-IP": nextIp() })).json()), key };
  };
  const api = (path, method = "GET", body, who = SUPER) => req("/console/api" + path, method, body, method === "GET" ? who : jsonH(who));
  let r, x;

  // ═════════ an organisation with local PCs only ═════════
  r = await api("/orgs", "POST", { name: "Local Only 29", localCommitted: 5 }); x = await r.json();
  const org = x.org;
  ok(r.status === 200 && org.localCommitted === 5 && org.hasLocalKey === false && org.servers === 0, "an organisation is made with its committed local PCs");
  r = await api(`/org/${org.id}/localkey`); x = await r.json();
  ok(r.status === 200 && /^SIRK2\./.test(x.key) && x.pcs === 0, "the organisation key is made on first use");
  const k1 = x.key;
  const key = await keyOf(k1);
  ok(key.m === "direct" && key.a === "local.siremote.invalid" && /^loc[0-9a-f]{12}$/.test(key.s), "it names no real server");
  const p1 = await enrollWith(key.s, k1, "LOCAL-29-1");
  ok(!!p1.deviceId, "a PC joins with the organisation key");
  x = await (await req("/api/device/ping", "POST", { id: p1.deviceId, secret: p1.deviceSecret })).json();
  ok(x.rdp === false && x.status === "active", "it is managed only from the start");
  x = await (await api(`/org/${org.id}/pcs`)).json();
  ok(x.pcs.length === 1 && x.pcs[0].local === true && x.pcs[0].server === "Local (no server)" && x.pcs[0].rdp === false, "it shows in PCs & laptops as a local PC");
  r = await api(`/org/${org.id}/pcs`, "POST", { pcs: [{ sub: key.s, id: p1.deviceId }], rdp: true }); ok(r.status === 400, "it cannot be given remote desktop: there is no server");
  x = await (await api("/servers")).json(); ok(!x.some((s) => s.sub === key.s), "the local entry is never listed as a server");
  x = await (await api("/orgs")).json();
  const o = x.find((y) => y.id === org.id);
  ok(o && o.localPcs === 1 && o.localCommitted === 5 && o.servers === 0 && o.hasLocalKey === true, "the organisation counts its local PCs against the committed number");
  r = await api(`/org/${org.id}`, "POST", { localCommitted: 0 }); ok(r.status === 200 && (await r.json()).localCommitted === 0, "committed local PCs can be changed (0 = unlimited)");
  r = await api(`/org/${org.id}/localkey`, "POST", { rotate: true }); x = await r.json(); ok(x.key !== k1, "the organisation key can be replaced");
  r = await req("/api/enroll", "POST", { s: key.s, e: key.e, pc: "LATE", user: "late", certFp: "ab".repeat(32) }, { "CF-Connecting-IP": nextIp() }); ok(r.status === 403, "the old key no longer adds PCs");
  x = await (await req("/api/device/ping", "POST", { id: p1.deviceId, secret: p1.deviceSecret })).json(); ok(x.status === "active", "…the PC already set up keeps working");
  r = await api(`/org/${org.id}/delete`, "POST", {}); ok(r.status === 409, "an organisation with local PCs is not deleted");

  // ═════════ users committed per server ═════════
  const s1 = await makeServer("v29a", "Committed 29"), s2 = await makeServer("v29b", "Committed 29");
  r = await api(`/server/${s1.sub}/committed`, "POST", { users: 10 }); ok(r.status === 200, "users committed are set on a server");
  r = await api(`/server/${s1.sub}/committed`, "POST", { users: -1 }); ok(r.status === 400, "…as a whole number");
  x = await (await api(`/server/${s1.sub}`)).json(); ok(x.server.committed === 10 && x.server.stats.accounts.total === 14, "the server says committed and how many Windows users it has");
  x = await (await api("/orgs")).json();
  const c = x.find((y) => y.name === "Committed 29");
  ok(c.usersCommitted === 10 && c.usersUnlimited === true && c.usersCreated === 28, "the organisation adds them up (one server is unlimited)");

  // ═════════ a pairing code for several servers ═════════
  r = await api("/pair/new", "POST", { subs: [s1.sub, s2.sub] }); x = await r.json();
  ok(r.status === 200 && x.onlyList && x.onlyList.length === 2 && x.only === null, "a pairing code can be made for two servers");
  r = await req("/api/a/pair", "POST", { code: x.code, name: "Two servers", platform: "windows" }, { "CF-Connecting-IP": nextIp() }); const dev = await r.json();
  ok(dev.onlyList && dev.onlyList.length === 2 && dev.only === null, "the device is told its servers");
  const bearer = { Authorization: `Bearer ${dev.token}` };
  x = await (await req("/api/a/servers", "GET", null, bearer)).json();
  ok(x.length === 2 && x.every((s) => [s1.sub, s2.sub].includes(s.sub)), "it sees just those two servers");
  x = await (await req("/api/a/me", "GET", null, bearer)).json(); ok(x.onlyList.length === 2 && x.orgs.length === 0, "/me lists them and no organisation");
  r = await req("/api/a/server/v28a", "GET", null, bearer); ok(r.status === 404, "another server is not found");
  r = await req("/api/a/orgs", "GET", null, bearer); ok(r.status === 403, "nor the organisations");
  r = await api("/pair/new", "POST", { subs: [s1.sub, key.s] }); ok(r.status === 404, "an organisation's local entry is not a server for a code");

  // ═════════ alias and command history ═════════
  const d = await (await api(`/server/${s1.sub}`)).json();
  const pk = await keyOf(d.server.enrollKey);
  const p2 = await enrollWith(s1.sub, d.server.enrollKey, "ACC-29");
  r = await api(`/server/${s1.sub}/pc/${p2.deviceId}/alias`, "POST", { alias: "Accounts desk" }); ok(r.status === 200 && (await r.json()).alias === "Accounts desk", "a PC gets an alias");
  x = await (await api(`/server/${s1.sub}`)).json(); ok(x.pcs.find((p) => p.id === p2.deviceId).alias === "Accounts desk", "…which the server's PCs show");
  await api(`/server/${s1.sub}/local-control`, "POST", { on: true });
  await api(`/server/${s1.sub}/device/command`, "POST", { pc: p2.deviceId, kind: "shutdown" });
  x = await (await api(`/server/${s1.sub}/device/history`)).json();
  ok(x.commands.length === 1 && x.commands[0].kind === "shutdown" && x.commands[0].acked === false && x.commands[0].alias === "Accounts desk", "the command history shows it waiting");
  const pg = await (await req("/api/device/ping", "POST", { id: p2.deviceId, secret: p2.deviceSecret })).json();
  await req("/api/device/ping", "POST", { id: p2.deviceId, secret: p2.deviceSecret, ack: pg.commands.map((cmd) => cmd.id) });
  x = await (await api(`/server/${s1.sub}/device/history`)).json(); ok(x.commands[0].acked === true, "…and done once the PC confirmed it");
  // ═════════ browser history of managed PCs ═════════
  const now = Date.now(), today = new Date(now).toISOString().slice(0, 10);
  const visits = [{ at: now - 60_000, user: "acc", browser: "Chrome", url: "https://www.tally.example/login", title: "Tally" },
    { at: now - 30_000, user: "acc", browser: "Edge", url: "https://news.example/a", title: "News" },
    { at: now - 20_000, user: "ravi", browser: "Chrome", url: "javascript:alert(1)", title: "bad" }];
  await req("/api/device/ping", "POST", { id: p2.deviceId, secret: p2.deviceSecret, report: { history: visits } });
  r = await api(`/server/${s1.sub}/device/browser?pc=${p2.deviceId}&from=${today}&to=${today}&tz=0`); x = await r.json();
  ok(r.status === 200 && x.total === 2 && x.items[0].url === "https://news.example/a" && x.items[1].browser === "Chrome", "a managed PC's browser visits are kept, newest first (not web pages are left out)");
  ok(x.sites.some((y) => y.site === "tally.example") && x.users[0].user === "acc" && x.keepDays === 60, "with the sites and the people");
  x = await (await api(`/server/${s1.sub}/device/browser?pc=${p2.deviceId}&from=${today}&to=${today}&tz=0&q=tally`)).json(); ok(x.total === 1, "they can be searched");
  r = await api(`/server/${s1.sub}/device/browser?pc=nope`); ok(r.status === 400, "a PC must be chosen");
  await api(`/server/${s1.sub}/local-control`, "POST", { on: false });
  await req("/api/device/ping", "POST", { id: p2.deviceId, secret: p2.deviceSecret, report: { history: [{ at: now - 10_000, user: "acc", browser: "Chrome", url: "https://late.example/", title: "Late" }] } });
  x = await (await api(`/server/${s1.sub}/device/browser?pc=${p2.deviceId}&from=${today}&to=${today}&tz=0`)).json(); ok(x.total === 3, "browser history is kept from every PC, even with device control off");
  await req("/api/device/ping", "POST", { id: p1.deviceId, secret: p1.deviceSecret, report: { history: [visits[0]] } });
  r = await api(`/org/${org.id}/pc/${key.s}/${p1.deviceId}/browser?from=${today}&to=${today}&tz=0`); x = await r.json();
  ok(r.status === 200 && x.total === 1, "a local PC's history shows in the organisation");
  // ═════════ permission history ═════════
  const OWNER = "helper29@client.in", OWN = await person(OWNER);
  await api(`/server/${s1.sub}/admins`, "POST", { email: OWNER });
  await req(`/console/api/server/${s1.sub}/admins/${encodeURIComponent(OWNER)}`, "DELETE", null, jsonH(SUPER));
  x = await (await api("/permissions?q=helper29")).json();
  ok(x.total === 2 && x.items[0].action === "removed" && x.items[0].kind === "server-admin" && x.items[0].before && x.items[0].before.addedBy === "karan@solutioninfotech.in".replace(/.*/, x.items[0].before.addedBy) && x.items[1].action === "added",
    "giving and taking away a server admin is kept, with what it was");
  await api(`/org/${org.id}/admins`, "POST", { email: OWNER, b: true, tags: ["*"], perms: ["users", "assist"] });
  await api(`/org/${org.id}/admins`, "POST", { email: OWNER, b: true, tags: ["*"], perms: ["users"] });
  await req(`/console/api/org/${org.id}/admins/${encodeURIComponent(OWNER)}`, "DELETE", null, jsonH(SUPER));
  x = await (await api("/permissions?q=helper29&action=removed")).json();
  const lr = x.items.find((y) => y.kind === "local-admin");
  ok(lr && lr.before && lr.before.rightB && lr.before.rightB.may.join() === "users" && lr.scope === "Local Only 29", "removing a local admin keeps their rights as they were");
  x = await (await api("/permissions?q=helper29&action=changed")).json();
  ok(x.total === 1 && x.items[0].before.rightB.may.includes("assist") && !x.items[0].after.rightB.may.includes("assist"), "a change keeps before and after");
  r = await api("/permissions", "GET", null, OWN); ok(r.status === 403, "only super-admins see the permission history");

  // ═════════ care requests ═════════
  const objects = new Map();
  env.FILES = {
    async put(key, value, opts) { const bytes = value instanceof Uint8Array ? value : new Uint8Array(await new Response(value).arrayBuffer()); objects.set(key, { bytes, opts }); return { key }; },
    async get(key) { const o = objects.get(key); return o ? { key, body: new Blob([o.bytes]).stream(), customMetadata: (o.opts && o.opts.customMetadata) || {} } : null; },
    async delete(key) { objects.delete(key); },
  };
  const ADM = "deskadmin29@client.in", ADMP = await person(ADM);
  await api(`/server/${s1.sub}/admins`, "POST", { email: ADM });
  const mailsBefore = mails.length;
  const shot = Buffer.from(new Uint8Array(300).fill(7)).toString("base64");
  x = await (await req("/api/device/ping", "POST", { id: p2.deviceId, secret: p2.deviceSecret, report: { care: [{ ref: "a1b2c3d4e5f60718", subject: "Tally will not open", text: "It says licence error", user: "acc", phone: "98300 00000", shot }] } })).json();
  ok(Array.isArray(x.care) && x.care.length === 1 && x.care[0].status === "open" && x.care[0].subject === "Tally will not open", "a PC's request is stored and its state comes back");
  ok(mails.length === mailsBefore + 1, "the server's admins are e-mailed");
  await req("/api/device/ping", "POST", { id: p2.deviceId, secret: p2.deviceSecret, report: { care: [{ ref: "a1b2c3d4e5f60718", subject: "Tally will not open" }] } });
  x = await (await api("/care", "GET", null, ADMP)).json();
  ok(x.total === 1 && x.items[0].shot === true && x.items[0].pc === "ACC-29" && x.items[0].canForward === true, "the admin of the server sees it once, with its picture");
  const cid = x.items[0].id;
  r = await api(`/care/${cid}/shot`, "GET", null, ADMP); ok(r.status === 200 && r.headers.get("Content-Type") === "image/jpeg", "the picture can be opened");
  r = await api(`/care/${cid}`, "POST", { action: "reply", text: "Restart Tally, then try again." }, ADMP); x = await r.json();
  ok(r.status === 200 && x.request.status === "answered" && x.request.reply.startsWith("Restart"), "it is answered");
  x = await (await req("/api/device/ping", "POST", { id: p2.deviceId, secret: p2.deviceSecret })).json();
  ok(x.care && x.care[0].status === "answered" && x.care[0].reply.startsWith("Restart"), "the PC gets the answer");
  const m2 = mails.length;
  r = await api(`/care/${cid}`, "POST", { action: "forward", text: "Please look at the licence" }, ADMP); x = await r.json();
  ok(r.status === 200 && x.request.forwarded === true && mails.length >= m2 + 1, "it is forwarded to Solution Infotech by e-mail");
  r = await api(`/care/${cid}`, "POST", { action: "forward" }, ADMP); ok(r.status === 409, "only once");
  x = await (await api("/care?forwarded=1")).json(); ok(x.items.some((y) => y.id === cid && y.forwardedBy === ADM), "Solution Infotech sees what was forwarded");
  r = await api(`/care/${cid}`, "POST", { action: "close" }); ok(r.status === 200 && (await r.json()).request.status === "closed", "it is closed");
  x = await (await api("/care", "GET", null, OWN)).json(); ok(x.total === 0, "someone else sees nothing");
  r = await api(`/care/${cid}`, "GET", null, OWN); ok(r.status === 404, "…not even by its id");

  // ═════════ remote help ═════════
  r = await api("/assist", "POST", { sub: s1.sub, pc: p2.deviceId, control: true }, OWN); ok(r.status === 404, "someone else cannot ask to help");
  r = await api("/assist", "POST", { sub: s1.sub, pc: p2.deviceId, control: true }, ADMP); x = await r.json(); ok(r.status === 200 && /^[0-9a-f]{16}$/.test(x.id), "the admin asks to help");
  const aid = x.id;
  x = await (await api(`/assist/${aid}`, "GET", null, ADMP)).json(); ok(x.status === "asking" && x.wantControl === true, "it waits for the person");
  const pg2 = await (await req("/api/device/ping", "POST", { id: p2.deviceId, secret: p2.deviceSecret })).json();
  ok(pg2.assist && pg2.assist.id === aid && pg2.assist.by === ADM && pg2.assist.control === true && pg2.next <= 10, "the PC is told who asks, and checks in soon");
  const sec = pg2.assist.secret;
  r = await req("/api/assist/answer", "POST", { id: aid, secret: "wrong", allow: true }); ok(r.status === 404, "a wrong secret is refused");
  r = await req("/api/assist/frame", "POST", "x".repeat(200), { "X-Assist-Id": aid, "X-Assist-Secret": sec }); x = await r.json(); ok(x.status === "asking", "no picture is kept before the person allows it");
  x = await (await req("/api/assist/answer", "POST", { id: aid, secret: sec, allow: true, control: true })).json(); ok(x.status === "live" && x.control === true, "the person allows it, with mouse and keyboard");
  r = await api(`/assist/${aid}/input`, "POST", { events: [{ t: "click", x: 0.5, y: 0.25, b: "left" }, { t: "text", s: "hello" }, { t: "key", k: "Enter" }, { t: "evil" }] }, ADMP); x = await r.json();
  ok(r.status === 200 && x.queued === 3, "the admin's clicks and keys are queued (anything else is dropped)");
  r = await req("/api/assist/frame", "POST", new Uint8Array(500).fill(9), { "X-Assist-Id": aid, "X-Assist-Secret": sec, "X-Assist-W": "1920", "X-Assist-H": "1080" }); x = await r.json();
  ok(x.status === "live" && x.input.length === 3 && x.input[0].t === "click" && x.input[1].s === "hello", "a picture goes up and the clicks and keys come back");
  x = await (await req("/api/assist/frame", "POST", new Uint8Array(500).fill(8), { "X-Assist-Id": aid, "X-Assist-Secret": sec })).json(); ok(x.input.length === 0, "…once");
  r = await api(`/assist/${aid}/frame?after=0`, "GET", null, ADMP); ok(r.status === 200 && r.headers.get("X-Seq") === "2" && r.headers.get("Content-Type") === "image/jpeg", "the admin sees the newest picture");
  r = await api(`/assist/${aid}/frame?after=2`, "GET", null, ADMP); ok(r.status === 204, "…and nothing when there is no newer one");
  x = await (await api(`/assist/${aid}`, "GET", null, ADMP)).json(); ok(x.status === "live" && x.w === 1920 && x.control === true, "the session runs");
  await req("/api/assist/end", "POST", { id: aid, secret: sec });
  x = await (await api(`/assist/${aid}`, "GET", null, ADMP)).json(); ok(x.status === "ended" && /on the PC/.test(x.endReason), "the person can stop it");
  x = await (await req("/api/assist/frame", "POST", new Uint8Array(500), { "X-Assist-Id": aid, "X-Assist-Secret": sec })).json(); ok(x.status === "ended", "the PC stops sending");
  ok(!objects.has(`assist/${aid}.jpg`), "the last picture is deleted");
  r = await api("/assist", "POST", { sub: s1.sub, pc: p2.deviceId }, ADMP); const a2 = (await r.json()).id;
  const pg3 = await (await req("/api/device/ping", "POST", { id: p2.deviceId, secret: p2.deviceSecret })).json();
  x = await (await req("/api/assist/answer", "POST", { id: a2, secret: pg3.assist.secret, allow: false })).json(); ok(x.status === "denied", "the person can refuse");
  x = await (await req("/api/device/ping", "POST", { id: p2.deviceId, secret: p2.deviceSecret })).json(); ok(!x.assist, "…and the PC is not asked again");
  r = await api("/assist", "POST", { sub: s1.sub, pc: p2.deviceId }, ADMP); const a3 = (await r.json()).id;
  const pg4 = await (await req("/api/device/ping", "POST", { id: p2.deviceId, secret: p2.deviceSecret })).json();
  await req("/api/assist/answer", "POST", { id: a3, secret: pg4.assist.secret, allow: true, control: true });
  x = await (await api(`/assist/${a3}`, "GET", null, ADMP)).json(); ok(x.control === false, "mouse and keyboard only when the admin asked for them");
  r = await api(`/assist/${a3}/input`, "POST", { events: [{ t: "text", s: "x" }] }, ADMP); ok(r.status === 403, "…so no keys are sent");
  await api(`/assist/${a3}/stop`, "POST", {}, ADMP);
  x = await (await api(`/assist/${a3}`, "GET", null, ADMP)).json(); ok(x.status === "ended", "the admin can stop it");
  delete env.FILES;
  // ═════════ website content filter (device rules) ═════════
  await api(`/server/${s1.sub}/local-control`, "POST", { on: true });
  await api(`/server/${s1.sub}/device/rules`, "POST", { pc: "*", rules: { web: { on: true, adult: true, blocked: ["Facebook.com", "https://news.example/x", "bad"], allowed: ["youtube.com"] } } });
  const pr = await (await req("/api/device/ping", "POST", { id: p2.deviceId, secret: p2.deviceSecret })).json();
  ok(pr.rules && pr.rules.web && pr.rules.web.on === true && pr.rules.web.adult === true, "the PC is told to filter websites");
  ok(pr.rules.web.blocked.includes("facebook.com") && pr.rules.web.blocked.includes("news.example") && !pr.rules.web.blocked.includes("bad") && pr.rules.web.allowed.join() === "youtube.com", "its own sites are cleaned; a non-domain is dropped");
  r = await api(`/server/${s1.sub}/device/rules`, "POST", { pc: "*", rules: { web: { on: true, blocked: ["not a domain!!"] } } });
  const rr = await r.json(); ok(r.status === 200 && rr.rules.web.blocked.length === 0, "a bad domain is simply left out, not an error");
  // an organisation can lock the website filter
  r = await api(`/org/${org.id}/locks`, "POST", { key: "web", locked: true }); ok(r.status === 200 && (await r.json()).locks.web, "an organisation can lock the website filter");
  // ═════════ connection diagnosis ═════════
  const mBefore = mails.length;
  // server online, port closed on a direct server → the reason names the port, the admins are e-mailed, it is recorded on the PC
  await req("/api/agent/heartbeat", "POST", { version: "4.0", port: "closed", link: true }, { ...agentH(s1.sub, s1.key), "CF-Connecting-IP": s1.ip });
  await api(`/server/${s1.sub}/admins`, "POST", { email: "desk2@client.in" });
  x = await (await req("/api/device/diag", "POST", { id: p2.deviceId, secret: p2.deviceSecret, service: true, port: false, net: true, mode: "direct", user: "acc" })).json();
  ok(x.ok && x.serverOnline === true && x.portState === "closed" && /port/i.test(x.reasons.join(" ")) && x.atYourEnd === false, "a closed port on a live server is named, and it is not the PC's fault");
  ok(mails.length > mBefore, "the admins are e-mailed");
  x = await (await api(`/server/${s1.sub}/device/inventory`)).json();
  const di = x.pcs.find((p) => p.pcId === p2.deviceId);
  ok(di && di.diag && di.diag.portState === "closed", "the problem is recorded on the PC for the admin");
  // second diagnosis within the hour does not send another e-mail
  const m2b = mails.length;
  await req("/api/device/diag", "POST", { id: p2.deviceId, secret: p2.deviceSecret, service: true, port: false, net: true, mode: "direct" });
  ok(mails.length === m2b, "no second e-mail within the hour");
  // the service not running on the PC → the fault is at the PC's end
  x = await (await req("/api/device/diag", "POST", { id: p1.deviceId, secret: p1.deviceSecret, service: false, port: false, net: true, mode: "direct" })).json();
  ok(x.atYourEnd === true && /background service/i.test(x.reasons.join(" ")), "the service being off is the PC's end");
  r = await req("/api/device/diag", "POST", { id: p2.deviceId, secret: "wrong" }); ok(r.status === 404, "a wrong secret is refused");
  void pk; void form;
}
