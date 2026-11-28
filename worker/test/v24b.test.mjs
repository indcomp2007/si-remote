// What SI Remote 2.4 (package B, automatic updates) added to the cloud service: the R2 binding FILES with the tables releases /
// release_current / settings, the super-only console routes (streamed upload with a server-side SHA-256, list with counts, make current,
// withdraw, delete, the server update window), update:{ user } in the check-in answer and update:{ server, window } in the heartbeat answer,
// the device- and agent-authenticated downloads with Range, and the Activity row "Updated to X". Called from worker.test.mjs.

import { createHash } from "node:crypto";

export default async function run(t) {
  const { req, ok, env, SUPER, ADMIN, jsonH, form, w } = t;
  // the shared req() JSON-encodes every body; an upload sends the bytes themselves
  const rawReq = (path, method, bytes, headers) => w.fetch(new Request("https://provision.shavi.in" + path, { method, body: bytes, headers: { "CF-Connecting-IP": "1.2.3.4", ...headers } }), env, {});
  const agentH = (sub, key) => ({ "X-Agent-Server": sub, "X-Agent-Key": key });
  let ipc = 0, cfc = 160;
  const nextIp = () => { ipc++; return `10.24.1.${ipc}`; };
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
  const beat = (sv, body) => req("/api/agent/heartbeat", "POST", body, { ...agentH(sv.sub, sv.key), "CF-Connecting-IP": sv.ip });
  const sha = (buf) => createHash("sha256").update(buf).digest("hex");
  const file = (n, seed) => { const b = Buffer.alloc(n); for (let i = 0; i < n; i++) b[i] = (i * 31 + seed) & 0xff; return b; };
  const upload = (kind, version, buf, who = SUPER, extraHeaders = {}) => rawReq(`/console/api/releases/upload?kind=${kind}&version=${version}`, "POST", buf,
    { ...jsonH(who), "Content-Type": "application/octet-stream", "Content-Length": String(buf.length), ...extraHeaders });
  let r, x;

  // ═════════ without the binding: nothing is offered, uploads say what to set up ═════════
  const s = await makeServer("up24", "2.3");
  const a = await enroll(s, "UP-A");
  x = await (await ping(a, { ver: "2.3" })).json();
  ok(x.status === "active" && x.update === undefined, "no FILES binding: the check-in answer has no update");
  x = await (await beat(s, { version: "2.3" })).json();
  ok(x.update === undefined, "no FILES binding: the heartbeat answer has no update");
  r = await req("/console/api/me", "GET", null, SUPER); x = await r.json();
  ok(x.features && x.features.updates === false, "/me says features.updates: false without the binding");
  r = await upload("user", "2.4", file(100, 1)); ok(r.status === 503, "an upload without the binding answers 503 with a sentence");
  r = await req("/console/api/releases", "GET", null, SUPER); x = await r.json();
  ok(r.status === 200 && x.items.length === 0 && x.store === false && x.window === "02:00-05:00", "the list works without the binding (store:false, default window)");

  // ═════════ the R2 stand-in ═════════
  const objects = new Map();
  env.FILES = {
    async put(key, value, opts) {
      let bytes;
      if (value instanceof Uint8Array) bytes = value;
      else bytes = new Uint8Array(await new Response(value).arrayBuffer());
      objects.set(key, { bytes, opts });
      return { key, size: bytes.byteLength };
    },
    async get(key, opts) {
      const o = objects.get(key); if (!o) return null;
      let b = o.bytes;
      if (opts && opts.range) b = b.subarray(opts.range.offset, opts.range.offset + opts.range.length);
      return { key, size: o.bytes.byteLength, body: new Blob([b]).stream() };
    },
    async delete(key) { objects.delete(key); },
  };

  // ═════════ uploads: checks, hashing, who may ═════════
  const userExe = file(70_000, 7), serverExe = file(50_000, 9);
  r = await upload("user", "2.4", userExe, ADMIN); ok(r.status === 403, "an admin cannot upload");
  r = await upload("user", "2.4", userExe, SUPER, { Origin: "https://evil.com" }); ok(r.status === 403, "the cross-site check still applies to uploads");
  r = await upload("other", "2.4", userExe); ok(r.status === 400, "an unknown kind is refused");
  r = await upload("user", "v2.4", userExe); ok(r.status === 400, "a version that is not digits and dots is refused");
  r = await rawReq("/console/api/releases/upload?kind=user&version=2.4", "POST", userExe, { ...jsonH(SUPER), "Content-Type": "application/octet-stream" });
  ok(r.status === 411 || r.status === 200, "a body without Content-Length is refused (411) — or accepted when the test runtime adds the header");
  r = await upload("user", "2.4", userExe, SUPER, { "Content-Length": String(200 * 1024 * 1024) }); ok(r.status === 413, "a file over 100 MB is refused by its announced size");
  r = await upload("user", "2.4", userExe); x = await r.json();
  ok(r.status === 200 && x.ok && x.item.kind === "user" && x.item.version === "2.4" && x.item.size === userExe.length && x.item.sha256 === sha(userExe) && x.item.current === false && x.item.by === "admin@solutioninfotech.in",
    "an upload is stored and answered with its size and SHA-256, computed on the service");
  ok(objects.has("releases/user/2.4.exe") && objects.get("releases/user/2.4.exe").bytes.length === userExe.length && objects.get("releases/user/2.4.exe").opts.customMetadata.kind === "user", "the file sits at releases/<kind>/<version>.exe");
  r = await upload("server", "2.4", serverExe); x = await r.json(); ok(r.status === 200 && x.item.sha256 === sha(serverExe), "a server release is uploaded too");
  const userExe2 = file(70_500, 8);
  r = await upload("user", "2.4", userExe2); x = await r.json(); ok(r.status === 200 && x.item.size === 70_500 && x.item.sha256 === sha(userExe2), "uploading the same kind and version again replaces the file and its hash");
  r = await upload("user", "2.5", file(1000, 3)); ok(r.status === 200, "a second user version");
  r = await req("/console/api/audit", "GET", null, SUPER); x = await r.json();
  ok(x.some((e) => e.action === "Program version uploaded" && /UserSetup 2\.4/.test(e.detail)), "the upload is in the activity log");

  // ═════════ list, make current, counts ═════════
  r = await req("/console/api/releases", "GET", null, ADMIN); ok(r.status === 403, "an admin cannot see the list");
  r = await req("/console/api/releases", "GET", null, SUPER); x = await r.json();
  ok(r.status === 200 && x.items.length === 3 && x.items.every((i) => i.current === false) && x.store === true, "the list has the three uploads, none current");
  ok(x.pcs["2.3"] >= 1 && x.servers["2.3"] >= 1, "counts of PCs and servers per version come from devices.client_ver and servers.version: " + JSON.stringify([x.pcs, x.servers]));
  x = await (await ping(a, { ver: "2.3" })).json(); ok(x.update === undefined, "nothing is current yet: the check-in has no update");
  r = await req("/console/api/releases/current", "POST", { kind: "user", version: "9.9" }, jsonH(SUPER)); ok(r.status === 404, "a version that was not uploaded cannot be made current");
  r = await req("/console/api/releases/current", "POST", { kind: "user", version: "2.4" }, jsonH(ADMIN)); ok(r.status === 403, "an admin cannot make a version current");
  r = await req("/console/api/releases/current", "POST", { kind: "user", version: "2.4" }, jsonH(SUPER)); x = await r.json(); ok(r.status === 200 && x.current === "2.4", "user 2.4 is made current");
  r = await req("/console/api/releases/current", "POST", { kind: "server", version: "2.4" }, jsonH(SUPER)); ok(r.status === 200, "server 2.4 is made current");
  r = await req("/console/api/releases", "GET", null, SUPER); x = await r.json();
  ok(x.items.filter((i) => i.current).length === 2 && x.current.user === "2.4" && x.current.server === "2.4", "the list marks the current ones and names them in `current`");

  // ═════════ the check-in and heartbeat answers ═════════
  x = await (await ping(a, { ver: "2.3" })).json();
  ok(x.update && x.update.user && x.update.user.version === "2.4" && x.update.user.size === 70_500 && x.update.user.sha256 === sha(userExe2) && x.update.server === undefined,
    "a 2.3 PC is offered update:{ user:{ version, size, sha256 } }");
  x = await (await ping(a, { ver: "2.4" })).json(); ok(x.update === undefined, "a PC already on 2.4 is offered nothing");
  x = await (await ping(a, { ver: "2.5" })).json(); ok(x.update === undefined, "a PC on a newer version than the current release is offered nothing (no downgrade)");
  x = await (await ping(a, { ver: "2.4.1" })).json(); ok(x.update === undefined, "2.4.1 counts as at least 2.4");
  x = await (await ping(a, {})).json(); ok(x.update === undefined, "a check-in without a version is judged by the stored one (2.4.1)");
  x = await (await beat(s, { version: "2.3" })).json();
  ok(x.update && x.update.server && x.update.server.version === "2.4" && x.update.server.size === serverExe.length && x.update.server.sha256 === sha(serverExe) && x.update.window === "02:00-05:00",
    "a 2.3 server is offered update:{ server:{…}, window:'02:00-05:00' }");
  ok(x.admins !== undefined && x.shared !== undefined, "the rest of the heartbeat answer is unchanged");

  // ═════════ the window setting ═════════
  r = await req("/console/api/releases/window", "POST", { window: "2am-5am" }, jsonH(SUPER)); ok(r.status === 400, "a window that is not HH:MM-HH:MM is refused");
  r = await req("/console/api/releases/window", "POST", { window: "23:30-23:30" }, jsonH(SUPER)); ok(r.status === 400, "an empty window is refused");
  r = await req("/console/api/releases/window", "POST", { window: "22:00-01:30" }, jsonH(SUPER)); x = await r.json(); ok(r.status === 200 && x.window === "22:00-01:30", "a window past midnight is fine");
  x = await (await beat(s, { version: "2.3" })).json(); ok(x.update.window === "22:00-01:30", "the heartbeat carries the new window");
  r = await req("/console/api/releases", "GET", null, SUPER); x = await r.json(); ok(x.window === "22:00-01:30", "the list shows it too");

  // ═════════ downloads ═════════
  const dev = { "X-Device-Id": a.deviceId, "X-Device-Secret": a.deviceSecret };
  r = await req("/api/pc/release/user/2.4", "GET", null, {}); ok(r.status === 404, "a download without device headers is 404");
  r = await req("/api/pc/release/user/2.4", "GET", null, { ...dev, "X-Device-Secret": "nope" }); ok(r.status === 404, "a wrong device secret is 404");
  r = await req("/api/pc/release/server/2.4", "GET", null, dev); ok(r.status === 404, "a PC cannot download a server release");
  r = await req("/api/pc/release/user/2.9", "GET", null, dev); ok(r.status === 404, "a version that was not uploaded is 404");
  r = await req("/api/pc/release/user/2.4", "GET", null, dev);
  let body = Buffer.from(await r.arrayBuffer());
  ok(r.status === 200 && body.equals(userExe2) && r.headers.get("Content-Length") === "70500" && r.headers.get("Accept-Ranges") === "bytes" && r.headers.get("X-Sha256") === sha(userExe2)
    && r.headers.get("Content-Type") === "application/octet-stream" && /UserSetup-2\.4\.exe/.test(r.headers.get("Content-Disposition")), "a PC downloads the whole file with its hash in a header");
  r = await req("/api/pc/release/user/2.4", "GET", null, { ...dev, Range: "bytes=70000-" });
  body = Buffer.from(await r.arrayBuffer());
  ok(r.status === 206 && body.length === 500 && body.equals(userExe2.subarray(70000)) && r.headers.get("Content-Range") === "bytes 70000-70499/70500" && r.headers.get("Content-Length") === "500", "Range: bytes=70000- resumes with 206 and the right Content-Range");
  r = await req("/api/pc/release/user/2.4", "GET", null, { ...dev, Range: "bytes=10-19" });
  body = Buffer.from(await r.arrayBuffer());
  ok(r.status === 206 && body.equals(userExe2.subarray(10, 20)) && r.headers.get("Content-Range") === "bytes 10-19/70500", "a closed range works");
  r = await req("/api/pc/release/user/2.4", "GET", null, { ...dev, Range: "bytes=70500-" }); ok(r.status === 416 && r.headers.get("Content-Range") === "bytes */70500", "a range past the end is 416");
  r = await req("/api/pc/release/user/2.4", "HEAD", null, dev); ok(r.status === 200 && r.headers.get("Content-Length") === "70500", "HEAD gives the size");
  r = await req("/api/agent/release/server/2.4", "GET", null, agentH(s.sub, "wrong")); ok(r.status === 403, "a wrong agent key is 403");
  r = await req("/api/agent/release/server/2.4", "GET", null, agentH(s.sub, s.key));
  body = Buffer.from(await r.arrayBuffer());
  ok(r.status === 200 && body.equals(serverExe) && r.headers.get("X-Sha256") === sha(serverExe), "a server downloads its release with the agent key");
  r = await req("/api/agent/release/server/2.4", "GET", null, { ...agentH(s.sub, s.key), Range: "bytes=-100" });
  body = Buffer.from(await r.arrayBuffer());
  ok(r.status === 206 && body.equals(serverExe.subarray(serverExe.length - 100)), "a suffix range works for servers too");
  for (let i = 0; i < 60; i++) await req("/api/agent/release/server/2.4", "HEAD", null, agentH(s.sub, s.key));
  r = await req("/api/agent/release/server/2.4", "GET", null, agentH(s.sub, s.key)); ok(r.status === 429, "more than 60 download requests a day from one server are refused");

  // ═════════ the Activity row when a server reports the new version ═════════
  x = await (await beat(s, { version: "2.4" })).json();
  ok(x.update === undefined, "a server that reports 2.4 is offered nothing more");
  r = await req("/console/api/server/up24", "GET", null, SUPER); x = await r.json();
  const row = x.audit.find((e) => e.action === "Updated to 2.4");
  ok(row && row.actor === "server" && /2\.3 → 2\.4/.test(row.detail), "the server's activity has 'Updated to 2.4' with the old and new version: " + JSON.stringify(row));
  x = await (await beat(s, { version: "2.4" })).json();
  r = await req("/console/api/server/up24", "GET", null, SUPER); x = await r.json();
  ok(x.audit.filter((e) => e.action === "Updated to 2.4").length === 1, "the same version again adds no second row");
  await beat(s, { version: "2.3" });
  r = await req("/console/api/server/up24", "GET", null, SUPER); x = await r.json();
  ok(x.audit.some((e) => e.action === "Version changed to 2.3"), "a lower version is 'Version changed to', not 'Updated to'");
  r = await req("/console/api/releases", "GET", null, SUPER); const before = await r.json();
  await beat(s, { version: "2.4" });
  r = await req("/console/api/releases", "GET", null, SUPER); x = await r.json();
  ok(x.servers["2.4"] === (before.servers["2.4"] || 0) + 1 && x.servers["2.3"] === (before.servers["2.3"] || 1) - 1, "the server counts follow the versions the servers report");
  ok(x.pcs["2.4.1"] >= 1, "the PC counts come from devices.client_ver (this PC last reported 2.4.1)");
  await ping(a, { ver: "2.4" });
  r = await req("/console/api/releases", "GET", null, SUPER); x = await r.json(); ok(x.pcs["2.4"] === (before.pcs["2.4"] || 0) + 1 && x.pcs["2.4.1"] === undefined || x.pcs["2.4.1"] === before.pcs["2.4.1"] - 1, "…and move when the PC reports 2.4");

  // ═════════ withdraw, delete ═════════
  r = await req("/console/api/releases/user/2.4", "DELETE", null, jsonH(SUPER)); ok(r.status === 409, "the current version cannot be deleted");
  r = await req("/console/api/releases/user/2.5", "DELETE", null, jsonH(ADMIN)); ok(r.status === 403, "an admin cannot delete");
  r = await req("/console/api/releases/user/2.5", "DELETE", null, jsonH(SUPER)); ok(r.status === 200 && !objects.has("releases/user/2.5.exe"), "another version is deleted from the store and the table");
  r = await req("/console/api/releases/user/2.5", "DELETE", null, jsonH(SUPER)); ok(r.status === 404, "deleting it again is 404");
  r = await req("/console/api/releases/current", "POST", { kind: "user", version: null }, jsonH(SUPER)); x = await r.json(); ok(r.status === 200 && x.current === null, "version: null withdraws the current release");
  x = await (await ping(a, { ver: "2.3" })).json(); ok(x.update === undefined, "with no current user release a 2.3 PC is offered nothing");
  r = await req("/console/api/releases/user/2.4", "DELETE", null, jsonH(SUPER)); ok(r.status === 200, "after withdrawing it, 2.4 can be deleted");
  r = await req("/api/pc/release/user/2.4", "GET", null, dev); ok(r.status === 404, "a deleted release cannot be downloaded");
  r = await req("/console/api/releases", "GET", null, SUPER); x = await r.json();
  ok(x.items.length === 1 && x.items[0].kind === "server" && x.current.user === undefined && x.current.server === "2.4", "only the server release is left");
  r = await req("/console/api/audit", "GET", null, SUPER); x = await r.json();
  ok(x.some((e) => e.action === "Program version made current") && x.some((e) => e.action === "Program version withdrawn") && x.some((e) => e.action === "Program version deleted") && x.some((e) => e.action === "Server update window set"), "every change is in the activity log");
  delete env.FILES;
}
