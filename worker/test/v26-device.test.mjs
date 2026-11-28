// What SI Remote 2.6 (package DEVICE) added to the cloud service: the server flag local_control (the "Local control" switch, super only),
// the device_rules / device_commands / device_inventory tables, the console routes (rules editor, command, inventory, screenshots relay),
// the rules + commands in the check-in answer and the ack + report in the check-in body, and the tunnel screenshot upload (POST /api/pc/shot
// into R2) which the monitor pulls at its heartbeat (POST /api/agent/shots) and the service deletes. Called from worker.test.mjs.

export default async function run(t) {
  const { req, ok, env, SUPER, ADMIN, jsonH, form, w } = t;
  const rawReq = (path, method, bytes, headers) => w.fetch(new Request("https://provision.shavi.in" + path, { method, body: bytes, headers: { "CF-Connecting-IP": "1.2.3.4", ...headers } }), env, {});
  const agentH = (sub, key) => ({ "X-Agent-Server": sub, "X-Agent-Key": key });
  let ipc = 0, cfc = 220;
  const nextIp = () => { ipc++; return `10.26.1.${ipc}`; };
  const keyOf = async (key) => {
    const tag = key.slice(0, 5), raw = Buffer.from(key.slice(6), "base64url");
    const k = await crypto.subtle.importKey("raw", Buffer.from(env.CLIENT_KEY, "base64"), "AES-GCM", false, ["decrypt"]);
    return JSON.parse(new TextDecoder().decode(await crypto.subtle.decrypt({ name: "AES-GCM", iv: raw.subarray(0, 12), additionalData: new TextEncoder().encode(tag) }, k, raw.subarray(12))));
  };
  async function makeServer(name, version = "2.6", mode = "direct") {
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
  const enroll = async (sv, pcName, mode = "direct") => {
    const key = await keyOf((await detail(sv.sub)).server.enrollKey);
    const body = { s: sv.sub, e: key.e, pc: pcName, user: pcName.toLowerCase() };
    if (mode === "direct") body.certFp = (++cfc).toString(16).padStart(2, "0").repeat(32);
    return (await req("/api/enroll", "POST", body, { "CF-Connecting-IP": nextIp() })).json();
  };
  const ping = (pc, extra = {}) => req("/api/device/ping", "POST", { id: pc.deviceId, secret: pc.deviceSecret, ...extra });
  const dev = (sub, path, method, body, who = SUPER) => req(`/console/api/server/${sub}${path}`, method, body, method === "GET" ? who : jsonH(who));
  let r, x;

  const s = await makeServer("dev26");
  const a = await enroll(s, "ACC-01");
  const b = await enroll(s, "ACC-02");
  await req(`/console/api/server/${s.sub}/admins`, "POST", { email: "owner@acme.in" }, jsonH(SUPER));   // owner@acme.in (ADMIN) is an ordinary admin of this server

  // ═════════ Local control is off by default; nothing is offered ═════════
  r = await req("/console/api/me", "GET", null, SUPER); x = await r.json();
  ok(x.features && x.features.device === true, "/me announces features.device");
  x = await (await detail(s.sub)).server;
  ok(x.localControl === false, "a new server has Local control off");
  x = await (await ping(a)).json();
  ok(x.status === "active" && x.rules === undefined && x.commands === undefined, "with Local control off, the check-in carries no rules and no commands");
  r = await dev(s.sub, "/device/rules", "POST", { rules: { screenshots: { on: true, everyMin: 5 } } }, ADMIN);
  ok(r.status === 403, "an ordinary admin cannot change device rules");
  r = await dev(s.sub, "/local-control", "POST", { on: true }, ADMIN); ok(r.status === 403, "an ordinary admin cannot turn Local control on");
  r = await dev(s.sub, "/local-control", "POST", { on: "yes" }); ok(r.status === 400, "Local control is on or off");

  // ═════════ turning it on, the rules editor ═════════
  r = await dev(s.sub, "/local-control", "POST", { on: true }); x = await r.json();
  ok(r.status === 200 && x.localControl === true, "the main administrator turns Local control on");
  x = await (await ping(a)).json();
  ok(x.rules && x.rules.v === 1 && x.rules.local === true && x.rules.screenshots.on === false && x.rules.screenshots.banner === true && Array.isArray(x.commands) && x.commands.length === 0,
    "now the check-in carries the default rules (banner always true) and an empty command list");
  r = await dev(s.sub, "/device/rules", "POST", { rules: { screenshots: { on: true, everyMin: 300 } } }); ok(r.status === 400, "a screenshot interval over 240 minutes is refused");
  r = await dev(s.sub, "/device/rules", "POST", { rules: { screenshots: { on: true, everyMin: 10 }, lock: { on: false, text: "Call 90000 00000" }, inventory: { everyHours: 12 } } });
  ok(r.status === 200, "the default rules are saved");
  const rev1 = (await (await ping(a)).json()).rules.rev;
  x = await (await ping(a)).json();
  ok(x.rules.screenshots.on === true && x.rules.screenshots.everyMin === 10 && x.rules.inventory.everyHours === 12 && x.rules.screenshots.banner === true, "every PC now takes a screenshot every 10 minutes");
  r = await dev(s.sub, "/device/rules", "POST", { pc: a.deviceId, rules: { screenshots: { on: false, everyMin: 10 } } }); ok(r.status === 200, "one PC gets its own rule");
  x = await (await ping(a)).json(); ok(x.rules.screenshots.on === false && x.rules.rev !== rev1, "ACC-01's own rule turns its screenshots off and moves the revision");
  x = await (await ping(b)).json(); ok(x.rules.screenshots.on === true, "ACC-02 still follows the server default");
  r = await dev(s.sub, "/device/rules", "GET"); x = await r.json();
  ok(x.localControl === true && x.default.screenshots.everyMin === 10 && x.perPc[a.deviceId] && x.perPc[a.deviceId].screenshots.on === false, "the editor reads the default and the per-PC rule");

  // ═════════ theft lock text ═════════
  r = await dev(s.sub, "/device/rules", "POST", { rules: { lock: { on: true, text: "", phone: "90000 00000" } } }); x = await r.json();
  ok(r.status === 200 && x.rules.lock.on === true && /Please contact the owner/.test(x.rules.lock.text) && x.rules.lock.phone === "90000 00000", "an empty lock message falls back to a readable default");
  await dev(s.sub, "/device/rules", "POST", { rules: { lock: null } });
  x = await (await ping(b)).json(); ok(x.rules.lock === null, "the lock can be cleared");

  // ═════════ commands: one PC, and every PC (fan-out), ack, report ═════════
  r = await dev(s.sub, "/device/command", "POST", { pc: a.deviceId, kind: "nonsense" }); ok(r.status === 400, "an unknown command is refused");
  r = await dev(s.sub, "/device/command", "POST", { pc: a.deviceId, kind: "message" }); ok(r.status === 400, "a message command needs text");
  r = await dev(s.sub, "/device/command", "POST", { pc: a.deviceId, kind: "screenshot" }, ADMIN); ok(r.status === 403, "an ordinary admin cannot send a command");
  r = await dev(s.sub, "/device/command", "POST", { pc: a.deviceId, kind: "screenshot" }); x = await r.json(); ok(r.status === 200 && x.sent === 1, "a screenshot command for one PC");
  x = await (await ping(a)).json();
  ok(x.commands.length === 1 && x.commands[0].kind === "screenshot" && /^[0-9a-f]{12}$/.test(x.commands[0].id) && x.commands[0].by === "admin@solutioninfotech.in", "the PC is told to take a screenshot, with the command id and who sent it");
  const cmdId = x.commands[0].id;
  x = await (await ping(b)).json(); ok(x.commands.length === 0, "the command was only for ACC-01");
  x = await (await ping(a, { ack: [cmdId] })).json(); ok(x.commands.length === 0, "once the PC acknowledges it, the command is gone");
  r = await dev(s.sub, "/device/command", "POST", { pc: "*", kind: "lock" }); x = await r.json(); ok(r.status === 200 && x.sent === 2, "a lock command to every PC becomes one per active PC");
  ok((await (await ping(a)).json()).commands.some((c) => c.kind === "lock") && (await (await ping(b)).json()).commands.some((c) => c.kind === "lock"), "both PCs are told to lock");
  r = await dev(s.sub, "/device/command", "POST", { pc: a.deviceId, kind: "message", text: "<b>Please save your work</b>" }); x = await r.json();
  x = await (await ping(a)).json(); const msg = x.commands.find((c) => c.kind === "message");
  ok(msg && msg.text === "b Please save your work /b", "a message command carries its text, with angle brackets taken out");

  // ═════════ the PC's report: inventory, theft-lock position, screenshot count ═════════
  const inv = { model: "Dell OptiPlex 7090", serial: "ABC123", cpu: "Intel i5-11500", ramGb: 16, os: "Windows 11 Pro 23H2 (22631)", disks: [{ drive: "C:", freeGb: 92, totalGb: 250 }], bitlocker: "on", av: "Microsoft Defender", lastUser: "acc-01", programs: [{ name: "Tally", version: "4.1", publisher: "Tally" }] };
  await ping(a, { report: { inventory: inv, shots: 7 } });
  await ping(b, { report: { lock: { addr: "203.0.113.50", wifi: "Office-WiFi" } } });
  r = await dev(s.sub, "/device/inventory", "GET"); x = await r.json();
  const ra = x.pcs.find((p) => p.pcId === a.deviceId), rb = x.pcs.find((p) => p.pcId === b.deviceId);
  ok(x.localControl === true && ra && ra.inventory && ra.inventory.model === "Dell OptiPlex 7090" && ra.shots === 7 && ra.pc === "ACC-01", "the inventory the PC reported is kept and read back with the PC's name");
  ok(rb && rb.lock && rb.lock.addr === "203.0.113.50" && rb.lock.wifi === "Office-WiFi" && Number.isFinite(rb.lock.at), "a locked PC's address and Wi-Fi are kept");

  // ═════════ a blocked PC is told nothing ═════════
  await req(`/console/api/server/${s.sub}/pcs/${b.deviceId}/block`, "POST", {}, jsonH(SUPER));
  x = await (await ping(b)).json(); ok(x.status === "blocked" && x.rules === undefined && x.commands === undefined, "a blocked PC gets no rules and no commands");

  // ═════════ the screenshots relay needs a 2.6 monitor ═════════
  const old = await makeServer("dev26old", "2.5");
  r = await dev(old.sub, "/device/shots", "GET"); ok(r.status === 409 && /2\.6/.test((await r.json()).error), "a server older than 2.6 cannot serve screenshots");

  // ═════════ a tunnel PC uploads a screenshot; the monitor pulls the batch and the service deletes it ═════════
  const objects = new Map();
  env.FILES = {
    async put(key, value) { let bytes; if (value instanceof Uint8Array) bytes = value; else bytes = new Uint8Array(await new Response(value).arrayBuffer()); objects.set(key, bytes); return { key, size: bytes.byteLength }; },
    async get(key) { const bb = objects.get(key); if (!bb) return null; return { key, size: bb.byteLength, arrayBuffer: async () => bb.buffer.slice(bb.byteOffset, bb.byteOffset + bb.byteLength), body: new Blob([bb]).stream() }; },
    async delete(key) { objects.delete(key); },
    async list({ prefix, limit }) { return { objects: [...objects.keys()].filter((k) => k.startsWith(prefix)).slice(0, limit || 1000).map((k) => ({ key: k, size: objects.get(k).byteLength })), truncated: false }; },
  };
  const tun = await makeServer("dev26tun", "2.6", "tunnel");
  const tp = await enroll(tun, "TUN-01", "tunnel");
  const jpeg = Buffer.from([0xff, 0xd8, 0xff, 0xe0, 1, 2, 3, 4, 5, 6, 7, 8]);
  const shotH = { "X-Device-Id": tp.deviceId, "X-Device-Secret": tp.deviceSecret, "Content-Type": "image/jpeg", "X-Shot-At": new Date().toISOString() };
  r = await rawReq("/api/pc/shot", "POST", jpeg, { ...shotH, "X-Device-Secret": "nope" }); ok(r.status === 404, "a wrong device secret cannot upload a screenshot");
  r = await rawReq("/api/pc/shot", "POST", jpeg, shotH); ok(r.status === 409, "a screenshot is refused while Local control is off for that server");
  await dev(tun.sub, "/local-control", "POST", { on: true });
  r = await rawReq("/api/pc/shot", "POST", jpeg, shotH); ok(r.status === 200, "with Local control on, the screenshot is accepted");
  ok([...objects.keys()].some((k) => k.startsWith(`shots/${tun.sub}/${tp.deviceId}/`) && k.endsWith(".jpg")), "it is stored at shots/<sub>/<pc>/<date>/<time>.jpg");
  r = await req("/api/agent/shots", "POST", {}, agentH(tun.sub, "wrong")); ok(r.status === 403, "a wrong agent key cannot pull screenshots");
  r = await req("/api/agent/shots", "POST", {}, agentH(tun.sub, tun.key)); x = await r.json();
  ok(x.shots.length === 1 && x.shots[0].pc === tp.deviceId && Buffer.from(x.shots[0].data, "base64").equals(jpeg), "the monitor pulls the screenshot as base64");
  ok(objects.size === 0, "the service deletes it from the store once the monitor has it");
  r = await req("/api/agent/shots", "POST", {}, agentH(tun.sub, tun.key)); ok((await r.json()).shots.length === 0, "nothing is left to pull");

  // the activity log recorded the changes
  r = await req(`/console/api/server/${s.sub}`, "GET", null, SUPER); x = await r.json();
  ok(x.audit.some((e) => e.action === "Local control changed") && x.audit.some((e) => e.action === "Device rules changed") && x.audit.some((e) => e.action === "Device command"), "Local control, rules and commands are in the activity log");

  delete env.FILES;
}
