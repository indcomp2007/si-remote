// Runs the Worker against mocked provider APIs, KV, D1 and email. Usage: sh run.sh
// Three files: this one (set-up flow, console, PCs), admin.test.mjs (paired devices, portal, relay) and v16.test.mjs (USB drives, bulk PC actions, alerts, link check, upgrade).
import w from "./worker.test-build.mjs";
import { makeD1 } from "./d1mock.mjs";
let pass = 0, fail = 0;
const ok = (cond, name) => { if (cond) pass++; else { fail++; console.log("FAIL", name); } };

const kv = new Map();
const REQS = { get: async (k) => kv.get(k) ?? null, put: async (k, v) => kv.set(k, v), delete: async (k) => kv.delete(k),
  list: async ({ prefix }) => ({ keys: [...kv.keys()].filter((k) => k.startsWith(prefix)).map((name) => ({ name })), list_complete: true }) };
const calls = []; const mails = []; let nextId = 1; let failConfig = false;
const policies = new Map(); // policyId -> body
// Things the tests change about the (pretend) provider: its list of PC keys, which addresses exist, the state of the link, calls that must fail.
const mock = { tokens: [], dns: new Set(), tunnel: { status: "healthy", connections: [1, 2] }, fail: [] };
const realFetch = globalThis.fetch;
globalThis.fetch = async (url, opt = {}) => {
  const u = String(url), method = opt.method || "GET", path = u.replace("https://api.cloudflare.com/client/v4", "");
  if (u.includes("/cdn-cgi/access/certs")) return new Response(JSON.stringify({ keys: [jwk] }));
  calls.push(`${method} ${path}`);
  const body = opt.body ? JSON.parse(opt.body) : null;
  const broken = mock.fail.find((f) => (f.method || "GET") === method && path.startsWith(f.prefix));
  if (broken) return new Response(JSON.stringify({ success: false, errors: [{ message: "nope" }] }), { status: broken.status });
  let result = {};
  if (path.includes("dns_records?name=")) result = path.includes("taken") || [...mock.dns].some((n) => path.includes("name=" + encodeURIComponent(n))) ? [{ id: "x" }] : [];
  else if (path.includes("/access/service_tokens?") && method === "GET") result = mock.tokens;
  else if (path.endsWith("/service_tokens") && method === "POST") { const n = nextId++; result = { id: "st" + n, client_id: "cid" + n + ".access", client_secret: "sec" + n }; }
  else if (path.endsWith("/access/apps") && method === "POST") result = { id: "app" + nextId++, aud: "monaud" };
  else if (/\/access\/apps\/[^/]+\/policies$/.test(path) && method === "POST") { const id = "pol" + nextId++; policies.set(id, body); result = { id }; }
  else if (/\/policies\/(pol\d+)$/.test(path)) { const id = path.match(/(pol\d+)$/)[1];
    if (method === "PUT") { if (!policies.has(id)) return new Response(JSON.stringify({ success: false }), { status: 404 }); policies.set(id, body); }
    if (method === "DELETE") policies.delete(id); }
  else if (path.endsWith("/cfd_tunnel") && method === "POST") result = { id: "tun1" };
  else if (path.endsWith("/configurations")) { if (failConfig) return new Response(JSON.stringify({ success: false, errors: [{ message: "boom" }] }), { status: 400 }); }
  else if (path.endsWith("/token")) result = "TUNNELTOKEN";
  else if (/cfd_tunnel\/tun1$/.test(path) && method === "GET") result = mock.tunnel;
  else if (path.includes("dns_records") && method === "POST") result = { id: "dns" + nextId++ };
  return new Response(JSON.stringify({ success: true, result }), { status: 200 });
};
const env = { REQS, DB: makeD1(), MAILER: { send: async (m) => mails.push(m) }, CF_API_TOKEN: "x",
  CLIENT_KEY: btoa(String.fromCharCode(...new Uint8Array(32))), ACCOUNT_ID: "A", ZONE_ID: "Z", ZONE_NAME: "shavi.in",
  ACCESS_TEAM: "team", ACCESS_AUD: "aud", MAIL_FROM: "m@shavi.in", BASE_URL: "https://provision.shavi.in" };
const req = (path, method = "GET", body, headers = {}) => w.fetch(new Request("https://provision.shavi.in" + path, { method,
  body: body == null ? undefined : typeof body === "string" ? body : JSON.stringify(body), headers: { "CF-Connecting-IP": "1.2.3.4", ...headers } }), env, {});

// Access tokens for people
const kp = await crypto.subtle.generateKey({ name: "RSASSA-PKCS1-v1_5", modulusLength: 2048, publicExponent: new Uint8Array([1, 0, 1]), hash: "SHA-256" }, true, ["sign", "verify"]);
const jwk = { ...(await crypto.subtle.exportKey("jwk", kp.publicKey)), kid: "k1" };
const b64u = (b) => Buffer.from(b).toString("base64url");
async function person(email) {
  const h = b64u(JSON.stringify({ alg: "RS256", kid: "k1" })), p = b64u(JSON.stringify({ iss: "https://team.cloudflareaccess.com", aud: ["aud"], exp: Date.now() / 1000 + 600, email }));
  const sig = b64u(new Uint8Array(await crypto.subtle.sign("RSASSA-PKCS1-v1_5", kp.privateKey, new TextEncoder().encode(h + "." + p))));
  return { "Cf-Access-Jwt-Assertion": `${h}.${p}.${sig}` };
}
const SUPER = await person("admin@solutioninfotech.in"), MKT = await person("marketing@solutioninfotech.in");
const ADMIN = await person("owner@acme.in"), STRANGER = await person("someone@else.in");
const form = (h) => ({ ...h, "Content-Type": "application/x-www-form-urlencoded" });
const jsonH = (h) => ({ ...h, "Content-Type": "application/json", Origin: "https://provision.shavi.in", "X-SIRemote": "1" });

// 1. setup request + approval
let r = await req("/api/request", "POST", { computer: "VPS1", label: "Acme", port: 3389, name: "acme-vps1", monitorPort: 8765 });
const rq = await r.json(); ok(r.status === 200 && /^\d{6}$/.test(rq.code), "request accepted");
ok(mails.length === 2, "approval mail to both super-admins");
r = await req("/approve/" + rq.id, "GET", null, ADMIN); ok(r.status === 403, "admin cannot approve");
r = await req("/approve/" + rq.id, "POST", "action=approve&code=000000", form(SUPER)); ok((await r.text()).includes("does not match"), "wrong code refused");
r = await req("/approve/" + rq.id, "POST", "action=approve&code=" + rq.code, form(MKT)); ok(r.status === 200, "marketing@ can approve");
const ps = { "X-Poll-Secret": rq.pollSecret };
const st = await (await req("/api/status/" + rq.id, "GET", null, ps)).json();
ok(st.status === "approved" && st.agentSecret && st.monitorAud === "monaud", "status gives agent secret");
const mon = [...policies.values()].find((p) => p.include[0].everyone); ok(!!mon, "dashboard policy lets Access identify everyone");
const c = await (await req("/api/complete/" + rq.id, "POST", null, ps)).json(); ok(c.status === "completed" && c.clientKey.startsWith("SIRK1."), "completed with key");
ok(!kv.get("req:" + rq.id).includes(st.agentSecret), "agent secret not kept");

// 2. console visibility
r = await req("/console/api/servers", "GET", null, SUPER); let list = await r.json(); ok(list.length === 1 && list[0].sub === "acme-vps1", "super sees server");
r = await req("/console/api/servers", "GET", null, ADMIN); ok((await r.json()).length === 0, "unassigned admin sees nothing");
r = await req("/console/api/server/acme-vps1", "GET", null, ADMIN); ok(r.status === 404, "unassigned admin cannot open server");
r = await req("/console/api/server/acme-vps1/admins", "POST", { email: "owner@acme.in", sendKey: true }, jsonH(ADMIN)); ok(r.status === 404, "admin cannot add admins");
r = await req("/console/api/server/acme-vps1/admins", "POST", { email: "owner@acme.in", sendKey: true }, { ...jsonH(SUPER), Origin: "https://evil.com" }); ok(r.status === 403, "cross-site blocked");
const before = mails.length;
r = await req("/console/api/server/acme-vps1/admins", "POST", { email: "owner@acme.in", sendKey: true }, jsonH(SUPER)); ok(r.status === 200 && mails.length === before + 1, "super adds admin + welcome mail");
r = await req("/console/api/servers", "GET", null, ADMIN); ok((await r.json()).length === 1, "admin now sees server");
r = await req("/console/api/server/acme-vps1", "GET", null, ADMIN); let det = await r.json(); ok(det.role === "admin" && det.server.enrollKey, "admin sees key");
r = await req("/console/api/server/acme-vps1/admins/owner%40acme.in", "DELETE", null, jsonH(ADMIN)); ok(r.status === 403, "admin cannot remove admins");
r = await req("/console/api/pending", "GET", null, ADMIN); ok(r.status === 403, "admin cannot see pending");
r = await req("/console/api/audit", "GET", null, STRANGER); ok(r.status === 403, "stranger blocked");

// 3. agent heartbeat
r = await req("/api/agent/heartbeat", "POST", { version: "2.0.0", cpu: 40, users: 5 }, { "X-Agent-Server": "acme-vps1", "X-Agent-Key": "wrong" }); ok(r.status === 403, "bad agent key refused");
r = await req("/api/agent/heartbeat", "POST", { version: "2.0.0", cpu: 40, users: 5 }, { "X-Agent-Server": "acme-vps1", "X-Agent-Key": st.agentSecret });
const hb = await r.json(); ok(hb.admins.includes("owner@acme.in") && hb.superAdmins.length === 2, "heartbeat returns admins");

// 4. PC enrolment (decrypt the key like UserSetup does)
const raw = Buffer.from(c.clientKey.slice(6), "base64url");
const key = await crypto.subtle.importKey("raw", Buffer.from(env.CLIENT_KEY, "base64"), "AES-GCM", false, ["decrypt"]);
const plain = JSON.parse(new TextDecoder().decode(await crypto.subtle.decrypt({ name: "AES-GCM", iv: raw.subarray(0, 12), additionalData: new TextEncoder().encode("SIRK1") }, key, raw.subarray(12))));
ok(plain.v === 3 && plain.s === "acme-vps1" && plain.e && !plain.cs, "v3 key has enrolment secret, no token");
r = await req("/api/enroll", "POST", { s: "acme-vps1", e: "nope", pc: "ACC-PC01", user: "ravi" }); ok(r.status === 403, "bad enrol secret refused");
const e1 = await (await req("/api/enroll", "POST", { s: "acme-vps1", e: plain.e, pc: "ACC-PC01", user: "ravi" })).json();
const e2 = await (await req("/api/enroll", "POST", { s: "acme-vps1", e: plain.e, pc: "ACC-PC02", user: "priya" })).json();
ok(e1.clientSecret && e2.clientSecret && e1.deviceId !== e2.deviceId, "two PCs enrolled");
const pcPolicy = () => [...policies.values()].find((p) => p.name === "Client PCs");
ok(pcPolicy()?.include.length === 2, "policy has both PCs");
r = await req("/api/device/ping", "POST", { id: e1.deviceId, secret: e1.clientSecret }); ok((await r.json()).status === "active", "ping ok");
r = await req(`/console/api/server/acme-vps1/pcs/${e1.deviceId}/block`, "POST", {}, jsonH(ADMIN)); ok(r.status === 200, "admin blocks PC");
ok(pcPolicy()?.include.length === 1 && pcPolicy().include[0].service_token.token_id !== "st" + e1.clientId, "blocked PC left the policy");
r = await req("/api/device/ping", "POST", { id: e1.deviceId, secret: e1.clientSecret }); ok((await r.json()).status === "blocked", "PC learns it is blocked");
r = await req("/api/device/remove", "POST", { id: e2.deviceId, secret: e2.clientSecret }); ok(r.status === 200, "PC unregisters itself");
ok(!pcPolicy(), "policy deleted when no active PCs");
r = await req(`/console/api/server/acme-vps1/pcs/${e1.deviceId}/unblock`, "POST", {}, jsonH(SUPER)); ok(pcPolicy()?.include.length === 1, "unblock recreates policy");
r = await req("/console/api/server/acme-vps1/key/rotate", "POST", {}, jsonH(ADMIN)); const rot = await r.json(); ok(rot.enrollKey && rot.enrollKey !== c.clientKey, "key rotated");
r = await req("/api/enroll", "POST", { s: "acme-vps1", e: plain.e, pc: "X", user: "y" }); ok(r.status === 403, "old key cannot enrol after rotate");

// 4b. unfinished setup: approved but never completed → listed, discard frees the name
const rq3 = await (await req("/api/request", "POST", { computer: "VPS3", label: "Half", port: 3389, name: "half-done", monitorPort: 8765 }, { "CF-Connecting-IP": "7.7.7.7" })).json();
await req("/approve/" + rq3.id, "POST", "action=approve&code=" + rq3.code, form(SUPER));
r = await req("/console/api/setups", "GET", null, SUPER); let su = await r.json(); ok(su.length === 1 && su[0].hostname === "half-done.shavi.in", "unfinished setup listed");
r = await req("/console/api/setups", "GET", null, ADMIN); ok(r.status === 403, "admin cannot list setups");
calls.length = 0;
r = await req(`/console/api/setups/${rq3.id}/discard`, "POST", {}, jsonH(SUPER)); const dis = await r.json();
ok(dis.ok && calls.some((c) => c.startsWith("DELETE") && c.includes("/cfd_tunnel/")) && calls.some((c) => c.includes("/access/apps/") && c.startsWith("DELETE")), "discard deletes tunnel and apps");
r = await req("/console/api/setups", "GET", null, SUPER); ok((await r.json()).length === 0, "discarded setup gone from list");
r = await req(`/api/status/${rq3.id}`, "GET", null, { "X-Poll-Secret": rq3.pollSecret }); ok((await r.json()).status === "discarded", "server learns it was discarded");

// 5. rollback + audit + delete
failConfig = true;
const rq2 = await (await req("/api/request", "POST", { computer: "VPS2", label: "B", port: 3389 }, { "CF-Connecting-IP": "9.9.9.9" })).json();
calls.length = 0; r = await req("/approve/" + rq2.id, "POST", "action=approve&code=" + rq2.code, form(SUPER)); ok(r.status === 500, "failure reported");
ok(calls.filter((x) => x.startsWith("DELETE")).length >= 2, "rollback ran");
failConfig = false;
r = await req("/console/api/audit", "GET", null, SUPER); const log = await r.json(); ok(log.some((a) => a.action === "PC blocked") && log.some((a) => a.action === "Admin added"), "audit log filled");
r = await req("/console/api/server/acme-vps1/delete", "POST", { confirm: "wrong" }, jsonH(SUPER)); ok(r.status === 400, "delete needs confirmation");
r = await req("/console/api/server/acme-vps1/delete", "POST", { confirm: "acme-vps1" }, jsonH(ADMIN)); ok(r.status === 403, "admin cannot delete");
r = await req("/console/api/server/acme-vps1/delete", "POST", { confirm: "acme-vps1" }, jsonH(SUPER)); const del = await r.json(); ok(del.ok && del.problems.length === 0, "super deletes server");
r = await req("/console/api/servers", "GET", null, SUPER); ok((await r.json()).length === 0, "server gone");
r = await req("/console", "GET", null, ADMIN); const cpg = await r.text();
ok(r.status === 200 && cpg.includes('<meta name="sir-mode" content="console">') && cpg.includes('<meta name="sir-api" content="/console/api">') && cpg.includes('<meta name="sir-version" content="4.0">'), "console page served in console mode");
ok(!/__[A-Z_]+__/.test(cpg), "console page has no placeholders left");

// 6. paired devices, web portal, relay (admin.test.mjs) and the 1.6 additions (v16.test.mjs)
const shared = { req, ok, env, SUPER, MKT, ADMIN, STRANGER, jsonH, form, mails, calls, kv, mock, policies, person, w, makeD1, b64u };
await (await import("./admin.test.mjs")).default(shared);
await (await import("./v16.test.mjs")).default(shared);
await (await import("./v19.test.mjs")).default(shared);
await (await import("./v20.test.mjs")).default(shared);
await (await import("./v21.test.mjs")).default(shared);
await (await import("./v22.test.mjs")).default(shared);
await (await import("./v23.test.mjs")).default(shared);
await (await import("./v24.test.mjs")).default(shared);
await (await import("./v24b.test.mjs")).default(shared);   // 2.4 package B: automatic updates
await (await import("./v242.test.mjs")).default(shared);   // 2.4.2: "Check from outside" (TCP probe of a direct server)
await (await import("./v25.test.mjs")).default(shared);    // 2.5 package C: client, service start, billing cycle, renewal e-mails
await (await import("./v26-device.test.mjs")).default(shared);   // 2.6 package DEVICE: local control, rules, commands, inventory, screenshots
await (await import("./v26-admin.test.mjs")).default(shared);   // 2.6 packages MSG + ADMIN: relay of /api/message, /api/power, /api/accounts/bulk; client groups and the client bulk fan-out
await (await import("./v26-rapp.test.mjs")).default(shared);   // 2.6 package RAPP: published apps (server_apps, heartbeat apps, check-in apps, relay /api/remoteapps)
await (await import("./v26-share.test.mjs")).default(shared);   // 2.6 package FILES+PRINT: sharing defaults (heartbeat share, check-in share, relay /api/share)
await (await import("./v27.test.mjs")).default(shared);   // 2.7: admin app self-update, upd reports, Program versions summary, "Update now"
await (await import("./v28.test.mjs")).default(shared);   // 2.8: organisations, tags, local admins (rights A and B), locks, PCs & laptops
await (await import("./v29.test.mjs")).default(shared);   // 2.9: organisation key, committed users, codes for several servers, alias, command history
await (await import("./v47.test.mjs")).default(shared);   // 4.7: own sign-in, two addresses

// 7. nothing a person can read names the provider, the word "tunnel" or a server's monitor address — across every mail sent in all the tests above
const mailText = (m) => Buffer.from(String(m.raw).split("\r\n\r\n")[1].replace(/\r\n/g, ""), "base64").toString("utf8");
const subjectOf = (m) => { const l = String(m.raw).split("\r\n").find((x) => x.startsWith("Subject:")) || ""; const b = /=\?UTF-8\?B\?(.+)\?=/.exec(l); return b ? Buffer.from(b[1], "base64").toString("utf8") : l; };
const readable = [];
for (const m of mails) readable.push(mailText(m), subjectOf(m));
ok(mails.length > 20, "plenty of mails were checked (" + mails.length + ")");
const WORDS = /cloudflare|argo|cfd_|cfargo|zero ?trust|workers\.dev|trycloudflare/i;
ok(readable.every((x) => !WORDS.test(x)), "no mail names the provider");
ok(readable.every((x) => !/tunnel/i.test(x)), "no mail uses the word tunnel");
ok(readable.every((x) => !/-mon\./i.test(x)), "no mail contains a monitor address");
for (const path of ["/", "/approve/REQ-ZZZZZZ", "/a/", "/a/login?t=x", "/console"]) {
  const x = await req(path, "GET", null, path === "/console" || path.startsWith("/approve") ? SUPER : {}); const t = await x.text();
  const visible = t.replace(/<script[\s\S]*?<\/script>/gi, " ").replace(/<style[\s\S]*?<\/style>/gi, " ").replace(/<[^>]+>/g, " ");
  ok(!WORDS.test(t) && !/tunnel/i.test(visible) && !/-mon\./i.test(t), `${path} shows no provider name, tunnel or monitor address`);
}
ok(calls.length > 0, "provider calls were made through the mock");
console.log(`${pass} passed, ${fail} failed`);
process.exit(fail ? 1 : 0);
