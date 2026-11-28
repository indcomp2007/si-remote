// What SI Remote 2.6 (package RAPP) added to the cloud service: the published apps of each server (table server_apps + servers.apps_rev),
// the heartbeat's `apps` / `appsRev` (a larger report is allowed only when it carries them), `appsRev` and `apps` in the PCs' check-in answer
// (the list only when the PC's cached revision differs), GET /console/api/server/<sub>/apps, and the relay of /api/remoteapps
// (both roles read, only super-admins change, a 2.5 monitor is told to update). Called from worker.test.mjs.

export default async function run(t) {
  const { req, ok, env, SUPER, ADMIN, jsonH, form } = t;
  const agentH = (sub, key) => ({ "X-Agent-Server": sub, "X-Agent-Key": key });
  let ipc = 0, cfc = 160;
  const nextIp = () => { ipc++; return `10.26.0.${ipc}`; };
  const keyOf = async (key) => {
    const tag = key.slice(0, 5);
    const raw = Buffer.from(key.slice(6), "base64url");
    const k = await crypto.subtle.importKey("raw", Buffer.from(env.CLIENT_KEY, "base64"), "AES-GCM", false, ["decrypt"]);
    return { tag, ...JSON.parse(new TextDecoder().decode(await crypto.subtle.decrypt({ name: "AES-GCM", iv: raw.subarray(0, 12), additionalData: new TextEncoder().encode(tag) }, k, raw.subarray(12)))) };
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
  const beat = (sv, body) => req("/api/agent/heartbeat", "POST", body, { ...agentH(sv.sub, sv.key), "CF-Connecting-IP": sv.ip });
  const detail = async (sub, who = SUPER) => (await req(`/console/api/server/${sub}`, "GET", null, who)).json();
  const enroll = async (sv, pcName) => {
    const key = await keyOf((await detail(sv.sub)).server.enrollKey);
    return (await req("/api/enroll", "POST", { s: sv.sub, e: key.e, pc: pcName, user: "ravi", certFp: (++cfc).toString(16).padStart(2, "0").repeat(32) }, { "CF-Connecting-IP": nextIp() })).json();
  };
  const ping = (pc, extra = {}) => req("/api/device/ping", "POST", { id: pc.deviceId, secret: pc.deviceSecret, ...extra });
  const sleepMs = (ms) => new Promise((res) => setTimeout(res, ms));
  env.RELAY_STEP_MS = "20";
  const dash = (sub, p) => `/console/api/server/${sub}/dash/api/${p}`;
  const takes = async (sv, tries = 300) => { for (let i = 0; i < tries; i++) { const q = await (await req("/api/agent/poll", "POST", { version: sv.version }, agentH(sv.sub, sv.key))).json(); if (q.reqs.length) return q; await sleepMs(10); } return null; };
  const answer = (sv, id, obj, status = 200) => req("/api/agent/relay-result", "POST", { id, status, type: "application/json; charset=utf-8", body: Buffer.from(JSON.stringify(obj)).toString("base64") }, agentH(sv.sub, sv.key));
  // a base64 PNG of about `bytes` bytes (the signature first, then padding)
  const png = (bytes) => Buffer.concat([Buffer.from([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]), Buffer.alloc(Math.max(0, bytes - 8), 7)]).toString("base64");
  const ICON = png(900);
  let r, x;

  const s = await makeServer("rapp26");
  await req("/console/api/server/rapp26/admins", "POST", { email: "owner@acme.in", sendKey: false }, jsonH(SUPER));
  const pc = await enroll(s, "RAPP-PC");

  // ── before any report: no apps, revision 0 ──
  x = await (await ping(pc)).json();
  ok(x.status === "active" && x.appsRev === 0 && Array.isArray(x.apps) && x.apps.length === 0, "a PC that never had the list gets appsRev 0 and an empty apps list");
  x = await (await ping(pc, { appsRev: 0 })).json();
  ok(x.appsRev === 0 && x.apps === undefined, "a PC whose cached revision matches gets appsRev only, no list");
  x = await (await req("/console/api/server/rapp26/apps", "GET", null, ADMIN)).json();
  ok(Array.isArray(x.apps) && x.apps.length === 0 && x.rev === 0, "GET /server/<sub>/apps: empty, revision 0");

  // ── the heartbeat carries the list ──
  const apps = [
    { id: "a1b2c3d4", name: "Tally", exe: "C:\\Tally\\tally.exe", args: "", icon: ICON, rev: 1 },
    { id: "e5f6a7b8", name: "Excel", exe: "C:\\Program Files\\Microsoft Office\\root\\Office16\\EXCEL.EXE", args: "/safe", icon: null, rev: 2 },
    { id: "BAD-ID", name: "Nope", exe: "C:\\x\\x.exe", args: "", icon: null, rev: 3 },                    // id not 8 lower-case hex: dropped
    { id: "c9d0e1f2", name: "Not a program", exe: "C:\\x\\notes.txt", args: "", icon: null, rev: 4 },    // not an .exe: dropped
    { id: "0a0b0c0d", name: "Net path", exe: "\\\\srv\\share\\x.exe", args: "", icon: null, rev: 5 },     // a network path: dropped
    { id: "1a1b1c1d", name: "", exe: "D:\\Apps\\Report Tool.exe", args: "x".repeat(300), icon: "not base64!", rev: 6 },   // name from the file, args cut, bad icon dropped
  ];
  r = await beat(s, { version: "2.6", cpu: 2, apps, appsRev: 7 }); x = await r.json();
  ok(r.status === 200 && x.appsRev === 7, "the heartbeat answer carries the revision the service now holds (the monitor's appsRev)");
  const rows = await env.DB.prepare("SELECT * FROM server_apps WHERE sub = ? ORDER BY rev").bind("rapp26").all();
  ok(rows.results.length === 3 && rows.results.map((a) => a.id).join() === "a1b2c3d4,e5f6a7b8,1a1b1c1d", "three rows kept; bad ids, non-programs and network paths dropped");
  ok(rows.results[0].icon === ICON && rows.results[1].icon === null && rows.results[2].icon === null, "a base64 PNG is kept; a missing or malformed icon is null");
  ok(rows.results[2].name === "Report Tool" && rows.results[2].args.length === 200, "an empty name comes from the file name; arguments are cut to 200 characters");
  const srow = await env.DB.prepare("SELECT apps_rev FROM servers WHERE sub = ?").bind("rapp26").first();
  ok(srow.apps_rev === 7, "servers.apps_rev holds the monitor's revision");
  const stats = JSON.parse((await env.DB.prepare("SELECT stats FROM servers WHERE sub = ?").bind("rapp26").first()).stats);
  ok(stats.apps === undefined && stats.appsRev === undefined && stats.cpu === 2, "the apps are not kept in the stats blob");
  const hot = await env.DB.prepare("SELECT pcs_until FROM relay_hot WHERE sub = ?").bind("rapp26").first();
  ok(hot && hot.pcs_until > Date.now(), "a changed list makes the PCs of the server check in quickly");

  // ── the PCs ──
  x = await (await ping(pc, { appsRev: 0 })).json();
  ok(x.appsRev === 7 && Array.isArray(x.apps) && x.apps.length === 3, "a PC with an older revision gets the whole list");
  ok(x.apps[0].id === "a1b2c3d4" && x.apps[0].name === "Tally" && x.apps[0].exe === "C:\\Tally\\tally.exe" && x.apps[0].args === "" && x.apps[0].icon === ICON && x.apps[0].rev === 1, "the shape of one app: id, name, exe, args, icon, rev");
  ok(x.apps[1].args === "/safe" && x.apps[1].icon === null, "the second app keeps its arguments and has no icon");
  x = await (await ping(pc, { appsRev: 7 })).json();
  ok(x.appsRev === 7 && x.apps === undefined, "the same revision: appsRev only");
  x = await (await ping(pc)).json();
  ok(x.appsRev === 7 && Array.isArray(x.apps) && x.apps.length === 3, "a check-in without appsRev (an older PC program would not send it) gets the list");

  // ── a report without `apps` changes nothing; one with an empty list clears ──
  r = await beat(s, { version: "2.6", cpu: 3 }); x = await r.json();
  ok(x.appsRev === 7 && (await env.DB.prepare("SELECT COUNT(*) AS n FROM server_apps WHERE sub = ?").bind("rapp26").first()).n === 3, "a report without apps leaves the list and the revision as they were");
  r = await beat(s, { version: "2.6", apps: [], appsRev: 8 }); x = await r.json();
  ok(x.appsRev === 8 && (await env.DB.prepare("SELECT COUNT(*) AS n FROM server_apps WHERE sub = ?").bind("rapp26").first()).n === 0, "an empty list clears the apps and keeps the monitor's revision");
  x = await (await ping(pc, { appsRev: 7 })).json();
  ok(x.appsRev === 8 && Array.isArray(x.apps) && x.apps.length === 0, "the PC then receives the empty list (and removes its shortcuts)");
  r = await beat(s, { version: "2.6", apps: apps.slice(0, 2) }); x = await r.json();
  ok(x.appsRev === 2, "a report with apps but no appsRev takes the highest row revision");

  // ── size: a big report is fine only because it carries apps ──
  const many = Array.from({ length: 30 }, (_, i) => ({ id: i.toString(16).padStart(8, "0"), name: "App " + i, exe: "C:\\Apps\\app" + i + ".exe", args: "", icon: png(8000), rev: i + 1 }));
  r = await beat(s, { version: "2.6", apps: many, appsRev: 40 }); x = await r.json();
  ok(r.status === 200 && x.appsRev === 40 && (await env.DB.prepare("SELECT COUNT(*) AS n FROM server_apps WHERE sub = ?").bind("rapp26").first()).n === 30, "30 apps with 8 KB icons (over 16 KB in all) are accepted");
  r = await beat(s, { version: "2.6", apps: many.concat([{ id: "ffffffff", name: "31st", exe: "C:\\Apps\\x.exe", args: "", icon: null, rev: 99 }]), appsRev: 41 });
  ok(r.status === 200 && (await env.DB.prepare("SELECT COUNT(*) AS n FROM server_apps WHERE sub = ?").bind("rapp26").first()).n === 30, "at most 30 apps are kept");
  r = await beat(s, { version: "2.6", pad: "x".repeat(17_000), apps: [] }); ok(r.status === 413, "a large report whose size is not the apps is still refused (stats over 4000)");
  r = await beat(s, { version: "2.6", pad: "x".repeat(17_000) }); ok(r.status === 413, "a report over 16 KB without apps is refused as before");
  r = await beat(s, { version: "2.6", apps: [{ id: "a1b2c3d4", name: "x", exe: "C:\\x.exe", args: "", icon: png(450_000), rev: 1 }] }); ok(r.status === 413, "a report over 400 KB is refused even with apps");
  r = await beat(s, { version: "2.6", apps: [{ id: "a1b2c3d4", name: "Big icon", exe: "C:\\x.exe", args: "", icon: png(9000), rev: 1 }], appsRev: 50 }); x = await r.json();
  const big = await env.DB.prepare("SELECT icon FROM server_apps WHERE sub = ? AND id = ?").bind("rapp26", "a1b2c3d4").first();
  ok(r.status === 200 && big && big.icon === null, "an icon over 8 KB is dropped (the app stays, without a picture)");

  // ── the console copy ──
  x = await (await req("/console/api/server/rapp26/apps", "GET", null, ADMIN)).json();
  ok(x.rev === 50 && x.apps.length === 1 && x.apps[0].name === "Big icon", "GET /server/<sub>/apps gives an admin the service's copy with its revision");
  r = await req("/console/api/server/rapp26/apps", "GET", null, t.STRANGER); ok(r.status === 404, "a stranger cannot read a server's apps");

  // ── a blocked PC gets no apps ──
  r = await req(`/console/api/server/rapp26/pcs/${pc.deviceId}/block`, "POST", {}, jsonH(SUPER));
  x = await (await ping(pc)).json();
  ok(x.status === "blocked" && x.apps === undefined && x.appsRev === undefined, "a blocked PC is told nothing about apps");
  await req(`/console/api/server/rapp26/pcs/${pc.deviceId}/unblock`, "POST", {}, jsonH(SUPER));

  // ── the relay of /api/remoteapps ──
  for (const who of [SUPER, ADMIN]) {
    const pending = req(dash("rapp26", "remoteapps"), "GET", null, jsonH(who));
    const got = await takes(s);
    await answer(s, got.reqs[0].id, { apps: [], rev: 0 });
    r = await pending;
    ok(r.status === 200 && got.reqs[0].path === "/api/remoteapps" && got.reqs[0].method === "GET", "both roles can read /api/remoteapps of a 2.6 server");
  }
  r = await req(dash("rapp26", "remoteapps"), "POST", { action: "add", exe: "C:\\x.exe" }, jsonH(ADMIN)); x = await r.json();
  ok(r.status === 403 && x.error === "Only the main administrator can do this.", "an administrator cannot add or remove apps");
  { const pending = req(dash("rapp26", "remoteapps"), "POST", { action: "add", exe: "C:\\Tally\\tally.exe", name: "Tally" }, jsonH(SUPER)); const got = await takes(s); await answer(s, got.reqs[0].id, { ok: true, apps: [] }); r = await pending;
    ok(r.status === 200 && got.reqs[0].method === "POST" && got.reqs[0].role === "super" && JSON.parse(got.reqs[0].body).exe === "C:\\Tally\\tally.exe", "the main administrator's add reaches the monitor with its body"); }
  const old = await makeServer("rapp25", "2.5");
  r = await req(dash("rapp25", "remoteapps"), "GET", null, jsonH(SUPER)); x = await r.json();
  ok(r.status === 409 && x.error === "This server runs SI Remote 2.5. Update it to 2.6 to use this.", "a 2.5 monitor is told to update for /api/remoteapps");
  ok(!(await (await req("/api/agent/poll", "POST", { version: "2.5" }, agentH(old.sub, old.key))).json()).reqs.length, "nothing was queued for the 2.5 monitor");

  // ── a deleted server takes its apps with it ──
  r = await req("/console/api/server/rapp26/delete", "POST", { confirm: "rapp26" }, jsonH(SUPER));
  ok(r.status === 200 && (await env.DB.prepare("SELECT COUNT(*) AS n FROM server_apps WHERE sub = ?").bind("rapp26").first()).n === 0, "deleting the server deletes its published apps");
}
