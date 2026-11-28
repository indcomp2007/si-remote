// What SI Remote 2.7 (every program updates itself, and people see it) added to the cloud service: SI Remote Admin's own update check and
// download (GET /api/a/release/check, GET|HEAD /api/a/release/admin/<v>, bearer of a paired Windows admin device), the PCs' and servers' upd
// reports, the per-kind summary and the server list on Program versions, and "Update now" (POST /releases/install-now → installNow in the next
// heartbeat answer, once; the poll answer asks the monitor to report soon). Called from worker.test.mjs.

import { createHash } from "node:crypto";

export default async function run(t) {
  const { req, ok, env, SUPER, ADMIN, jsonH, form, w } = t;
  const rawReq = (path, method, bytes, headers) => w.fetch(new Request("https://provision.shavi.in" + path, { method, body: bytes, headers: { "CF-Connecting-IP": "1.2.3.4", ...headers } }), env, {});
  const agentH = (sub, key) => ({ "X-Agent-Server": sub, "X-Agent-Key": key });
  const bearer = (tok) => ({ Authorization: "Bearer " + tok });
  let ipc = 0, cfc = 230;
  const nextIp = () => { ipc++; return `10.27.1.${ipc}`; };
  const keyOf = async (key) => {
    const tag = key.slice(0, 5);
    const raw = Buffer.from(key.slice(6), "base64url");
    const k = await crypto.subtle.importKey("raw", Buffer.from(env.CLIENT_KEY, "base64"), "AES-GCM", false, ["decrypt"]);
    return { tag, ...JSON.parse(new TextDecoder().decode(await crypto.subtle.decrypt({ name: "AES-GCM", iv: raw.subarray(0, 12), additionalData: new TextEncoder().encode(tag) }, k, raw.subarray(12)))) };
  };
  async function makeServer(name, version = "2.6", label = "Srv " + name) {
    const ip = nextIp();
    const q = await (await req("/api/request", "POST", { computer: "PC-" + name, label, port: 3389, name, monitorPort: 8765, appVersion: version, mode: "direct" }, { "CF-Connecting-IP": ip })).json();
    await req("/approve/" + q.id, "POST", "action=approve&code=" + q.code, form(SUPER));
    const st = await (await req("/api/status/" + q.id, "GET", null, { "X-Poll-Secret": q.pollSecret })).json();
    await req("/api/complete/" + q.id, "POST", null, { "X-Poll-Secret": q.pollSecret });
    const sv = { sub: name, key: st.agentSecret, ip, version };
    await req("/api/agent/heartbeat", "POST", { version }, { ...agentH(sv.sub, sv.key), "CF-Connecting-IP": ip });
    return sv;
  }
  const detail = async (sub) => (await req(`/console/api/server/${sub}`, "GET", null, SUPER)).json();
  const enroll = async (sv, pcName) => {
    const key = await keyOf((await detail(sv.sub)).server.enrollKey);
    return (await req("/api/enroll", "POST", { s: sv.sub, e: key.e, pc: pcName, user: "ravi", certFp: (++cfc).toString(16).padStart(2, "0").repeat(32) }, { "CF-Connecting-IP": nextIp() })).json();
  };
  const ping = (pc, extra = {}) => req("/api/device/ping", "POST", { id: pc.deviceId, secret: pc.deviceSecret, ...extra });
  const beat = (sv, body) => req("/api/agent/heartbeat", "POST", body, { ...agentH(sv.sub, sv.key), "CF-Connecting-IP": sv.ip });
  const poll = (sv) => req("/api/agent/poll", "POST", { version: sv.version }, { ...agentH(sv.sub, sv.key), "CF-Connecting-IP": sv.ip });
  const sha = (buf) => createHash("sha256").update(buf).digest("hex");
  const file = (n, seed) => { const b = Buffer.alloc(n); for (let i = 0; i < n; i++) b[i] = (i * 13 + seed) & 0xff; return b; };
  const upload = (kind, version, buf) => rawReq(`/console/api/releases/upload?kind=${kind}&version=${version}`, "POST", buf,
    { ...jsonH(SUPER), "Content-Type": "application/octet-stream", "Content-Length": String(buf.length) });
  const pair = async (platform, name, ip) => {
    const mk = await (await req("/console/api/pair/new", "POST", {}, jsonH(SUPER))).json();
    return (await req("/api/a/pair", "POST", { code: mk.code, name, platform }, { "CF-Connecting-IP": ip })).json();
  };
  const releases = async () => (await req("/console/api/releases", "GET", null, SUPER)).json();
  let r, x;

  // ═════════ the version ═════════
  x = await (await req("/console/api/me", "GET", null, SUPER)).json();
  ok(x.version === "4.0", "the Worker reports version 2.7");

  // ═════════ admin app: without the file store ═════════
  const winDev = await pair("windows", "OFFICE-PC (Windows)", "2.7.0.1");
  const phone = await pair("android", "Pixel", "2.7.0.2");
  ok(/^sirt_/.test(winDev.token) && /^sirt_/.test(phone.token), "a Windows admin device and a phone are paired");
  const savedFiles = env.FILES; delete env.FILES;
  r = await req("/api/a/release/check?v=2.6", "GET", null, bearer(winDev.token)); x = await r.json();
  ok(r.status === 200 && Object.keys(x).length === 0, "no file store: the check answers {}");

  // ═════════ the R2 stand-in ═════════
  const objects = new Map();
  env.FILES = {
    async put(key, value) { const bytes = value instanceof Uint8Array ? value : new Uint8Array(await new Response(value).arrayBuffer()); objects.set(key, bytes); return { key, size: bytes.byteLength }; },
    async get(key, opts) {
      const o = objects.get(key); if (!o) return null;
      const b = opts && opts.range ? o.subarray(opts.range.offset, opts.range.offset + opts.range.length) : o;
      return { key, size: o.byteLength, body: new Blob([b]).stream() };
    },
    async delete(key) { objects.delete(key); },
    async list({ prefix }) { return { objects: [...objects.keys()].filter((k) => k.startsWith(prefix)).map((key) => ({ key })) }; },
  };

  // ═════════ admin app: the check ═════════
  const adminExe = file(40_000, 5);
  r = await upload("admin", "2.7", adminExe); ok(r.status === 200, "AdminSetup 2.7 is uploaded");
  r = await req("/api/a/release/check?v=2.6", "GET", null, bearer(winDev.token)); x = await r.json();
  ok(r.status === 200 && Object.keys(x).length === 0, "nothing current yet: {}");
  r = await req("/console/api/releases/current", "POST", { kind: "admin", version: "2.7" }, jsonH(SUPER)); ok(r.status === 200, "AdminSetup 2.7 is made current");
  r = await req("/console/api/audit", "GET", null, SUPER); x = await r.json();
  ok(x.some((e) => e.action === "Program version made current" && /AdminSetup 2\.7 — SI Remote Admin offers it/.test(e.detail)), "the activity row says what admin apps do: " + JSON.stringify(x.find((e) => e.action === "Program version made current")));
  r = await req("/api/a/release/check", "GET", null, { ...bearer(winDev.token), "X-App-Version": "2.6" }); x = await r.json();
  ok(r.status === 200 && x.version === "2.7" && x.size === adminExe.length && x.sha256 === sha(adminExe), "a 2.6 admin app (version in a header) is offered { version, size, sha256 }");
  r = await req("/api/a/release/check?v=2.6", "GET", null, bearer(winDev.token)); x = await r.json();
  ok(x.version === "2.7", "…and with the version as ?v=");
  r = await req("/api/a/release/check?v=2.7", "GET", null, bearer(winDev.token)); x = await r.json(); ok(Object.keys(x).length === 0, "an app on 2.7 gets {}");
  r = await req("/api/a/release/check?v=2.8", "GET", null, bearer(winDev.token)); x = await r.json(); ok(Object.keys(x).length === 0, "a newer app gets {} (no downgrade)");
  r = await req("/api/a/release/check", "GET", null, bearer(winDev.token)); ok(r.status === 400, "a check without a version is refused with a sentence");
  r = await req("/api/a/release/check?v=x<y", "GET", null, bearer(winDev.token)); ok(r.status === 400, "an odd version is refused");
  r = await req("/api/a/release/check?v=2.6", "GET", null, bearer(phone.token)); x = await r.json(); ok(r.status === 200 && Object.keys(x).length === 0, "a phone is never offered the Windows program");
  r = await req("/api/a/release/check?v=2.6", "GET", null, bearer("sirt_" + "B".repeat(43))); ok(r.status === 401, "an unknown token is refused");
  r = await req("/api/a/release/check?v=2.6"); ok(r.status === 401, "no token is refused");
  r = await req("/console/api/release/check?v=2.6", "GET", null, SUPER); ok(r.status === 404, "the browser console has no such route (only paired devices)");
  r = await req("/api/a/release/check?v=2.6", "POST", {}, bearer(winDev.token)); ok(r.status === 404, "the check is GET only");

  // ═════════ admin app: the download ═════════
  r = await req("/api/a/release/admin/2.7", "GET", null, bearer(winDev.token));
  let body = Buffer.from(await r.arrayBuffer());
  ok(r.status === 200 && body.equals(adminExe) && r.headers.get("X-Sha256") === sha(adminExe) && r.headers.get("Accept-Ranges") === "bytes" && /AdminSetup-2\.7\.exe/.test(r.headers.get("Content-Disposition")),
    "the admin app downloads the whole file with its hash");
  r = await req("/api/a/release/admin/2.7", "GET", null, { ...bearer(winDev.token), Range: "bytes=39000-" });
  body = Buffer.from(await r.arrayBuffer());
  ok(r.status === 206 && body.equals(adminExe.subarray(39000)) && r.headers.get("Content-Range") === "bytes 39000-39999/40000", "a Range request resumes with 206");
  r = await req("/api/a/release/admin/2.7", "GET", null, { ...bearer(winDev.token), Range: "bytes=40000-" }); ok(r.status === 416, "a range past the end is 416");
  r = await req("/api/a/release/admin/2.7", "HEAD", null, bearer(winDev.token)); ok(r.status === 200 && r.headers.get("Content-Length") === "40000", "HEAD gives the size");
  r = await req("/api/a/release/admin/2.9", "GET", null, bearer(winDev.token)); ok(r.status === 404, "a version that was not uploaded is 404");
  r = await req("/api/a/release/admin/2.7", "GET", null, bearer(phone.token)); ok(r.status === 404, "a phone cannot download it");
  r = await req("/api/a/release/admin/2.7"); ok(r.status === 401, "a download without a token is refused");
  r = await req("/api/a/release/user/2.7", "GET", null, bearer(winDev.token)); ok(r.status === 404, "the admin route serves AdminSetup only");
  t.kv.set("rld:a:" + winDev.deviceId, "60");
  r = await req("/api/a/release/admin/2.7", "GET", null, bearer(winDev.token)); ok(r.status === 429, "60 requests a day per admin device");
  t.kv.delete("rld:a:" + winDev.deviceId);

  // ═════════ the PCs' and servers' reports, the summary ═════════
  const userExe = file(30_000, 2), serverExe = file(20_000, 3);
  await upload("user", "2.7", userExe); await upload("server", "2.7", serverExe);
  await req("/console/api/releases/current", "POST", { kind: "user", version: "2.7" }, jsonH(SUPER));
  await req("/console/api/releases/current", "POST", { kind: "server", version: "2.7" }, jsonH(SUPER));
  const s1 = await makeServer("upd27a", "2.6", "Alpha 27");
  const s2 = await makeServer("upd27b", "2.6", "Beta 27");
  const s3 = await makeServer("upd27c", "2.7", "Gamma 27");
  const pcs = [];
  for (const n of ["U27-1", "U27-2", "U27-3", "U27-4"]) pcs.push(await enroll(s1, n));
  let base = await releases();
  ok(base.summary && base.summary.user && base.summary.server && base.summary.admin, "the list has a summary per kind");
  const u0 = base.summary.user;

  x = await (await ping(pcs[0], { ver: "2.7", upd: null })).json(); ok(x.update === undefined, "a PC on 2.7 is offered nothing");
  x = await (await ping(pcs[1], { ver: "2.6", upd: { state: "waiting", version: "2.7" } })).json(); ok(x.update && x.update.user.version === "2.7", "a waiting PC still gets the offer");
  await ping(pcs[2], { ver: "2.6", upd: { state: "failed", version: "2.7" } });
  await ping(pcs[3], { ver: "2.6", upd: { state: "downloading", version: "2.7" } });
  let row = await env.DB.prepare("SELECT upd_state, upd_ver, upd_at FROM devices WHERE id = ?").bind(pcs[1].deviceId).first();
  ok(row.upd_state === "waiting" && row.upd_ver === "2.7" && Math.abs(row.upd_at - Date.now()) < 10_000, "the PC's upd report is kept (upd_state, upd_ver, upd_at)");
  let sum = (await releases()).summary.user;
  ok(sum.version === "2.7" && sum.on === u0.on + 1 && sum.waiting === u0.waiting + 1 && sum.failed === u0.failed + 1 && sum.behind === u0.behind - 1,
    "the summary counts 1 more on 2.7, 1 waiting, 1 failed: " + JSON.stringify([u0, sum]));
  await ping(pcs[2], { ver: "2.6", upd: { state: "bogus", version: "2.7" } });
  row = await env.DB.prepare("SELECT upd_state, upd_ver FROM devices WHERE id = ?").bind(pcs[2].deviceId).first();
  ok(row.upd_state === null && row.upd_ver === null, "a report in another form clears the state");
  await ping(pcs[1], { ver: "2.6" });
  row = await env.DB.prepare("SELECT upd_state FROM devices WHERE id = ?").bind(pcs[1].deviceId).first();
  ok(row.upd_state === "waiting", "a check-in without upd (an older PC) leaves the state alone");
  await ping(pcs[1], { ver: "2.6", upd: { state: "waiting", version: "2.6.9" } });
  sum = (await releases()).summary.user;
  ok(sum.waiting === u0.waiting, "a state about another version than the current one is not counted as waiting");
  await ping(pcs[1], { ver: "2.7", upd: null });
  row = await env.DB.prepare("SELECT upd_state, client_ver FROM devices WHERE id = ?").bind(pcs[1].deviceId).first();
  ok(row.upd_state === null && row.client_ver === "2.7", "upd:null clears it once the PC runs the new version");

  // servers
  x = await (await beat(s1, { version: "2.6", upd: { state: "waiting", version: "2.7" } })).json();
  ok(x.update && x.update.server.version === "2.7" && x.update.installNow === undefined, "a 2.6 server is offered 2.7, without installNow");
  await beat(s2, { version: "2.6", upd: { state: "failed", version: "2.7", extra: "x".repeat(50) } });
  let list = await releases();
  const ss = list.summary.server;
  const a1 = list.serverList.find((s) => s.sub === "upd27a"), b1 = list.serverList.find((s) => s.sub === "upd27b"), c1 = list.serverList.find((s) => s.sub === "upd27c");
  ok(a1 && a1.label === "Alpha 27" && a1.version === "2.6" && a1.behind === true && a1.installNow === false && a1.upd && a1.upd.state === "waiting" && a1.upd.version === "2.7" && a1.lastSeen > 0,
    "the server list has the label, version, behind, installNow and the monitor's report: " + JSON.stringify(a1));
  ok(b1.upd.state === "failed" && b1.upd.extra === undefined, "the report is kept in its agreed form only");
  ok(c1.behind === false && c1.upd === null, "a server on 2.7 is not behind");
  ok(ss.version === "2.7" && ss.waiting >= 1 && ss.failed >= 1 && ss.on >= 1, "the server summary counts waiting and failed: " + JSON.stringify(ss));
  const st = JSON.parse((await env.DB.prepare("SELECT stats FROM servers WHERE sub = 'upd27b'").first()).stats);
  ok(st.upd && st.upd.state === "failed" && st.upd.extra === undefined, "the heartbeat keeps upd in its stats, cleaned");

  // admin apps by the version they sent with their last check
  await req("/api/a/release/check?v=2.6", "GET", null, bearer(winDev.token));
  list = await releases();
  ok(list.admins && list.admins["2.6"] >= 1 && list.summary.admin.version === "2.7", "admin apps are counted by the version of their last check: " + JSON.stringify([list.admins, list.summary.admin]));
  await req("/api/a/release/check?v=2.7", "GET", null, bearer(winDev.token));
  list = await releases();
  ok(list.summary.admin.on >= 1 && list.admins["2.7"] >= 1, "…and move when the app reports 2.7");
  const winCount = (await env.DB.prepare("SELECT COUNT(*) AS n FROM admin_devices WHERE revoked = 0 AND lower(platform) = 'windows'").first()).n;
  ok(Object.values(list.admins).reduce((a, n) => a + n, 0) === winCount && list.summary.admin.total === winCount, "only Windows admin devices are counted (phones are not)");

  // ═════════ "Update now" ═════════
  r = await req("/console/api/releases/install-now", "POST", { sub: "upd27a" }, jsonH(ADMIN)); ok(r.status === 403, "an admin cannot press Update now");
  r = await req("/console/api/releases/install-now", "POST", { sub: "nope27" }, jsonH(SUPER)); ok(r.status === 404, "an unknown server is 404");
  r = await req("/console/api/releases/install-now", "POST", { sub: "upd27c" }, jsonH(SUPER)); x = await r.json();
  ok(r.status === 409 && /already runs ServerSetup 2\.7/.test(x.error), "a server on the current version: 409 with a sentence");
  r = await req("/console/api/releases/install-now", "POST", { sub: "upd27a" }, { ...jsonH(SUPER), Origin: "https://evil.com" }); ok(r.status === 403, "the cross-site check applies");
  x = await (await poll(s1)).json(); ok(x.report === undefined, "before: the poll answer does not ask for a report");
  r = await req("/console/api/releases/install-now", "POST", { sub: "upd27a" }, jsonH(SUPER)); x = await r.json();
  ok(r.status === 200 && x.ok && x.version === "2.7", "Update now is accepted");
  list = await releases(); ok(list.serverList.find((s) => s.sub === "upd27a").installNow === true, "the list shows it is waiting for the server");
  x = await (await poll(s1)).json(); ok(x.report === true && Array.isArray(x.reqs), "the poll answer asks the monitor to report soon");
  x = await (await poll(s2)).json(); ok(x.report === undefined, "…only that server's");
  x = await (await beat(s1, { version: "2.6" })).json();
  ok(x.update && x.update.server.version === "2.7" && x.update.installNow === true, "the next heartbeat answer carries update.installNow:true");
  x = await (await beat(s1, { version: "2.6" })).json(); ok(x.update && x.update.installNow === undefined, "…once");
  x = await (await poll(s1)).json(); ok(x.report === undefined, "the poll stops asking");
  r = await req("/console/api/audit", "GET", null, SUPER); x = await r.json();
  ok(x.some((e) => e.action === "Server update requested" && /Alpha 27: install ServerSetup 2\.7 now/.test(e.detail)), "the request is in the activity log");
  // a flag with nothing to offer is cleared too
  await req("/console/api/releases/install-now", "POST", { sub: "upd27b" }, jsonH(SUPER));
  await req("/console/api/releases/current", "POST", { kind: "server", version: null }, jsonH(SUPER));
  x = await (await beat(s2, { version: "2.6" })).json(); ok(x.update === undefined, "with nothing current there is no offer");
  ok((await env.DB.prepare("SELECT install_now FROM servers WHERE sub = 'upd27b'").first()).install_now === 0, "…and the flag is cleared anyway");
  r = await req("/console/api/releases/install-now", "POST", { sub: "upd27b" }, jsonH(SUPER)); x = await r.json();
  ok(r.status === 409 && /No ServerSetup version is current/.test(x.error), "Update now without a current version: 409");
  list = await releases(); ok(list.summary.server.version === null && list.summary.server.on === 0 && list.serverList.every((s) => s.behind === false), "no current server version: nothing is behind");

  // clean up for the tests after this one
  await req("/console/api/releases/current", "POST", { kind: "user", version: null }, jsonH(SUPER));
  await req("/console/api/releases/current", "POST", { kind: "admin", version: null }, jsonH(SUPER));
  if (savedFiles) env.FILES = savedFiles; else delete env.FILES;
}
