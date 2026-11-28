// What SI Remote 2.4 (package A) added to the cloud service: a pairing code can be made for ONE server (`sub` in POST /pair/new), the
// device paired with it carries that lock (admin_devices.only_sub), /me says so (`only`), and every console route the device calls is
// limited to that server on the service itself: /servers lists it alone, /server/<other> is "not found", the pages that are not about one
// server are refused, and codes made from such a device inherit the lock. Called from worker.test.mjs.

export default async function run(t) {
  const { req, ok, SUPER, ADMIN, jsonH, form, mails } = t;
  const bearer = (tok) => ({ Authorization: `Bearer ${tok}` });
  const ticketOf = (tk) => new URL(tk.url).searchParams.get("t");
  const decodeMail = (m) => Buffer.from(String(m.raw).split("\r\n\r\n")[1].replace(/\r\n/g, ""), "base64").toString("utf8");
  let ipc = 0;
  const nextIp = () => { ipc++; return `10.24.0.${ipc}`; };
  async function makeServer(name, version = "2.3") {
    const ip = nextIp();
    const q = await (await req("/api/request", "POST", { computer: "PC-" + name, label: "Srv " + name, port: 3389, name, monitorPort: 8765, appVersion: version, mode: "direct" }, { "CF-Connecting-IP": ip })).json();
    await req("/approve/" + q.id, "POST", "action=approve&code=" + q.code, form(SUPER));
    await req("/api/complete/" + q.id, "POST", null, { "X-Poll-Secret": q.pollSecret });
    return { sub: name };
  }
  const pair = (code, name = "Locked PC", ip = nextIp()) => req("/api/a/pair", "POST", { code, name, platform: "windows" }, { "CF-Connecting-IP": ip });
  let r, x;

  const alpha = await makeServer("v24alpha");
  const bravo = await makeServer("v24bravo");
  await req(`/console/api/server/${alpha.sub}/admins`, "POST", { email: "owner@acme.in", sendKey: false }, jsonH(SUPER));

  // ── making the code ──
  r = await req("/console/api/pair/new", "POST", { email: "owner@acme.in", sub: alpha.sub }, jsonH(SUPER)); const made = await r.json();
  ok(r.status === 200 && /^[A-Z2-9]{4}-[A-Z2-9]{4}$/.test(made.code) && made.email === "owner@acme.in" && made.only === alpha.sub, "super makes a code for one server: answer carries only");
  r = await req("/console/api/pair/new", "POST", {}, jsonH(SUPER)); ok(r.status === 200 && (await r.json()).only === null, "a code without sub is for every server (only: null)");
  r = await req("/console/api/pair/new", "POST", { sub: "" }, jsonH(SUPER)); ok(r.status === 200 && (await r.json()).only === null, "an empty sub means every server");
  r = await req("/console/api/pair/new", "POST", { email: "owner@acme.in", sub: bravo.sub }, jsonH(SUPER)); ok(r.status === 400, "the admin must be on that server");
  r = await req("/console/api/pair/new", "POST", { sub: "nosuchserver" }, jsonH(SUPER)); ok(r.status === 404, "unknown server refused");
  r = await req("/console/api/pair/new", "POST", { sub: "Bad Sub!" }, jsonH(SUPER)); ok(r.status === 400, "a sub that is not a server name is refused");
  r = await req("/console/api/pair/new", "POST", { sub: alpha.sub }, jsonH(ADMIN)); ok(r.status === 403, "an ordinary admin cannot make a locked code");
  r = await req("/console/api/pair/new", "POST", { email: "admin@solutioninfotech.in", sub: alpha.sub }, jsonH(SUPER)); ok(r.status === 200 && (await r.json()).only === alpha.sub, "a super-admin may be given a locked code without being on the server's admin list");
  r = await req("/console/api/audit", "GET", null, SUPER); x = await r.json();
  ok(x.some((a) => a.action === "Pairing code made" && a.sub === alpha.sub && /server v24alpha only/.test(a.detail)), "the audit names the server the code is for");

  // ── the device made with it ──
  r = await pair(made.code, "Owner PC"); const dev = await r.json();
  ok(r.status === 200 && dev.email === "owner@acme.in" && dev.only === alpha.sub && dev.role === "admin", "pairing answers with only");
  ok(mails.some((m) => m.to === "owner@acme.in" && /Owner PC/.test(decodeMail(m)) && /one server only/.test(decodeMail(m))), "the notice says the device can open one server only");
  r = await req("/api/a/me", "GET", null, bearer(dev.token)); const me = await r.json();
  ok(r.status === 200 && me.only === alpha.sub && me.device && me.device.name === "Owner PC", "/me carries only = the server");
  r = await req("/api/a/servers", "GET", null, bearer(dev.token)); x = await r.json();
  ok(x.length === 1 && x[0].sub === alpha.sub, "/servers lists that server alone");
  r = await req(`/api/a/server/${alpha.sub}`, "GET", null, bearer(dev.token)); ok(r.status === 200, "the device opens its server");
  r = await req(`/api/a/server/${bravo.sub}`, "GET", null, bearer(dev.token)); ok(r.status === 404, "another server is not found for the device");
  r = await req(`/api/a/server/${bravo.sub}/wake`, "POST", {}, bearer(dev.token)); ok(r.status === 404, "nor any route under another server");
  r = await req("/api/a/devices", "GET", null, bearer(dev.token)); x = await r.json();
  ok(x.length >= 1 && x.every((d) => d.email === "owner@acme.in") && x.find((d) => d.current).only === alpha.sub, "the device list shows only on the locked device");
  // a code made from the locked device inherits the lock
  r = await req("/api/a/pair/new", "POST", {}, bearer(dev.token)); x = await r.json();
  ok(r.status === 200 && x.only === alpha.sub, "a code made from a locked device is locked to the same server");
  r = await req("/api/a/pair/new", "POST", { sub: bravo.sub }, bearer(dev.token)); ok(r.status === 403, "it cannot make a code for another server");
  r = await pair(x.code, "Second PC"); const dev2 = await r.json(); ok(r.status === 200 && dev2.only === alpha.sub, "the inherited code pairs a locked device too");

  // ── a locked super-admin device: the whole-service pages are refused, the server's own pages work ──
  r = await req("/console/api/pair/new", "POST", { sub: alpha.sub }, jsonH(SUPER)); x = await r.json();
  r = await pair(x.code, "Super laptop"); const sdev = await r.json(); ok(r.status === 200 && sdev.role === "super" && sdev.only === alpha.sub, "a super-admin device can be locked");
  r = await req("/api/a/servers", "GET", null, bearer(sdev.token)); x = await r.json(); ok(x.length === 1 && x[0].sub === alpha.sub, "the super device sees one server, not all");
  for (const p of ["/pending", "/setups", "/audit"]) { r = await req("/api/a" + p, "GET", null, bearer(sdev.token)); ok(r.status === 403, `${p} is refused for a locked device`); }
  r = await req("/api/a/import-legacy", "POST", {}, bearer(sdev.token)); ok(r.status === 403, "import is refused for a locked device");
  r = await req("/api/a/approve/REQ-ABCDEF", "GET", null, bearer(sdev.token)); ok(r.status === 403, "approvals are refused for a locked device");
  r = await req("/api/a/devices?all=1", "GET", null, bearer(sdev.token)); x = await r.json(); ok(x.every((d) => d.email === "admin@solutioninfotech.in"), "a locked super device lists its own devices only");
  r = await req(`/api/a/devices/${dev2.deviceId}/revoke`, "POST", {}, bearer(sdev.token)); ok(r.status === 404, "a locked super device cannot remove another person's device");
  r = await req(`/api/a/server/${alpha.sub}/label`, "POST", { label: "Alpha renamed" }, bearer(sdev.token)); ok(r.status === 200, "the super device still manages its own server");
  r = await req(`/api/a/server/${bravo.sub}/label`, "POST", { label: "x" }, bearer(sdev.token)); ok(r.status === 404, "but not the other one");
  r = await req("/console/api/servers", "GET", null, SUPER); x = await r.json(); ok(x.length >= 2, "the lock is the device's: the same person's browser sign-in sees everything");

  // ── the admin window (portal session started from the device) carries the same lock ──
  const tk = await (await req("/api/a/ticket", "POST", { next: "/a/" }, bearer(dev.token))).json();
  r = await req("/a/login?t=" + ticketOf(tk)); const cookie = { Cookie: (r.headers.get("set-cookie") || "").split(";")[0] };
  r = await req("/a/api/me", "GET", null, cookie); x = await r.json(); ok(r.status === 200 && x.only === alpha.sub, "the portal session's /me carries only");
  r = await req("/a/api/servers", "GET", null, cookie); x = await r.json(); ok(x.length === 1 && x[0].sub === alpha.sub, "the portal's server list is limited too");
  r = await req(`/a/api/server/${bravo.sub}`, "GET", null, cookie); ok(r.status === 404, "the portal cannot open another server");

  // ── a plain device (no sub) is unchanged ──
  r = await req("/console/api/pair/new", "POST", { email: "owner@acme.in" }, jsonH(SUPER)); x = await r.json();
  r = await pair(x.code, "Free PC"); const free = await r.json(); ok(free.only === null, "a plain code gives only: null");
  r = await req("/api/a/me", "GET", null, bearer(free.token)); ok((await r.json()).only === null, "/me.only is null for a plain device");
  r = await req("/api/a/devices", "GET", null, bearer(free.token)); x = await r.json();
  ok(x.find((d) => d.name === "Free PC").only === null && x.find((d) => d.name === "Owner PC").only === alpha.sub, "the device list tells locked devices from free ones");
}
