// What SI Remote 2.8 added to the cloud service: organisations (made from the client names servers already had), their tags, local admins
// with right A (the admins table, per server) and right B (org_admins: tags + ticks), locked rules, and the PCs & laptops routes (tag,
// assigned person, remote desktop on/off = managed only, USB, block, rules, commands) limited to the admin's tags. Called from worker.test.mjs.

export default async function run(t) {
  const { req, ok, env, SUPER, STRANGER, jsonH, form, person, mails } = t;
  const LOCAL = await person("it@mimani28.in"), LOCAL2 = await person("branch@mimani28.in");
  const agentH = (sub, key) => ({ "X-Agent-Server": sub, "X-Agent-Key": key });
  let ipc = 0, cfc = 400;
  const nextIp = () => { ipc++; return `10.28.0.${ipc}`; };
  const keyOf = async (key) => {
    const tag = key.slice(0, 5), raw = Buffer.from(key.slice(6), "base64url");
    const k = await crypto.subtle.importKey("raw", Buffer.from(env.CLIENT_KEY, "base64"), "AES-GCM", false, ["decrypt"]);
    return JSON.parse(new TextDecoder().decode(await crypto.subtle.decrypt({ name: "AES-GCM", iv: raw.subarray(0, 12), additionalData: new TextEncoder().encode(tag) }, k, raw.subarray(12))));
  };
  async function makeServer(name, client) {
    const ip = nextIp();
    const q = await (await req("/api/request", "POST", { computer: "PC-" + name, label: "Srv " + name, port: 3389, name, monitorPort: 8765, appVersion: "2.8", mode: "direct" }, { "CF-Connecting-IP": ip })).json();
    if (client) await req("/console/api/approve/" + q.id, "POST", { action: "approve", code: q.code, client }, jsonH(SUPER));
    else await req("/approve/" + q.id, "POST", "action=approve&code=" + q.code, form(SUPER));
    const st = await (await req("/api/status/" + q.id, "GET", null, { "X-Poll-Secret": q.pollSecret })).json();
    await req("/api/complete/" + q.id, "POST", null, { "X-Poll-Secret": q.pollSecret });
    const sv = { sub: name, key: st.agentSecret, ip };
    await req("/api/agent/heartbeat", "POST", { version: "2.8" }, { ...agentH(sv.sub, sv.key), "CF-Connecting-IP": ip });
    return sv;
  }
  const enroll = async (sv, pcName) => {
    const d = await (await req(`/console/api/server/${sv.sub}`, "GET", null, SUPER)).json();
    const key = await keyOf(d.server.enrollKey);
    const body = { s: sv.sub, e: key.e, pc: pcName, user: pcName.toLowerCase(), certFp: (++cfc).toString(16).padStart(3, "0").slice(-2).repeat(32) };
    const out = await (await req("/api/enroll", "POST", body, { "CF-Connecting-IP": nextIp() })).json();
    return { ...out, sub: sv.sub, name: pcName };
  };
  const ping = (pc, extra = {}) => req("/api/device/ping", "POST", { id: pc.deviceId, secret: pc.deviceSecret, ...extra });
  const api = (path, method = "GET", body, who = SUPER) => req("/console/api" + path, method, body, method === "GET" ? who : jsonH(who));
  const ref = (pc) => ({ sub: pc.sub, id: pc.deviceId });
  let r, x;

  // ═════════ organisations come from the client names servers already have ═════════
  const s1 = await makeServer("v28a", "Mimani 28");
  const s2 = await makeServer("v28b", "mimani 28");   // the same organisation, another spelling
  const s3 = await makeServer("v28c");
  r = await api("/orgs"); x = await r.json();
  const org = x.find((o) => o.name === "Mimani 28");
  ok(r.status === 200 && !!org && org.servers === 2 && org.tags.join() === "HO,Branch", "a client name becomes an organisation with the default tags (any spelling joins it)");
  ok(x.some((o) => o.id === null && o.subs.includes(s3.sub)), "super-admins also see the servers without an organisation");
  r = await api(`/server/${s2.sub}`); x = await r.json();
  ok(x.server.client === "Mimani 28" && x.server.orgId === org.id, "the server's client name is the organisation's name, and it carries the organisation's id");
  x = await (await api("/me")).json();
  ok(x.features.orgs === true && x.orgs.some((o) => o.id === org.id), "/me lists the organisations and announces them");

  const p1 = await enroll(s1, "ACC-28-1"), p2 = await enroll(s1, "ACC-28-2"), p3 = await enroll(s2, "STORE-28");

  // ═════════ local admins: right A per server (the admins table), right B per tag with ticks ═════════
  r = await api(`/org/${org.id}/admins`, "POST", { email: "it@mimani28.in", name: "Sunil", b: true, tags: ["HO"], perms: ["users", "power"], servers: [s1.sub] });
  x = await r.json();
  const me = x.admins && x.admins.find((a) => a.email === "it@mimani28.in");
  ok(r.status === 200 && me && me.b && me.tags.join() === "HO" && me.servers.join() === s1.sub && me.perms.join() === "users,power", "a super-admin adds a local admin with both rights");
  r = await api(`/server/${s1.sub}`, "GET", null, LOCAL); ok(r.status === 200 && (await r.json()).role === "admin", "right A opens that server like a server admin");
  r = await api(`/server/${s2.sub}`, "GET", null, LOCAL); ok(r.status === 404, "…and only that server");
  r = await api(`/org/${org.id}/admins`, "POST", { email: "x@y.in", b: true, tags: [] }); ok(r.status === 400, "right B needs at least one tag");
  r = await api(`/org/${org.id}/admins`, "POST", { email: "x@y.in", b: false, servers: [] }); ok(r.status === 400, "an admin needs right A or right B");
  r = await api(`/org/${org.id}/admins`, "POST", { email: "x@y.in", b: false, servers: [s3.sub] }); ok(r.status === 400, "right A only on the organisation's servers");
  r = await api(`/org/${org.id}/admins`, "POST", { email: "it@x.in" }, LOCAL); ok(r.status === 403, "a local admin cannot add admins");
  r = await api(`/org/${org.id}/admins`, "POST", { email: "admin@solutioninfotech.in", b: true, tags: ["*"] }); ok(r.status === 400, "Solution Infotech is never a local admin");

  x = await (await api("/orgs", "GET", null, LOCAL)).json();
  ok(x.length === 1 && x[0].id === org.id && x[0].me.b === true && x[0].me.tags.join() === "HO" && x[0].me.super === false, "a local admin sees their organisation and their rights");
  x = await (await api("/me", "GET", null, LOCAL)).json();
  ok(x.role === "admin" && x.orgs.length === 1, "/me lists it for them too");
  r = await api(`/org/${org.id}`, "GET", null, STRANGER); ok(r.status === 404, "someone else does not see the organisation");
  x = await (await api(`/org/${org.id}`, "GET", null, LOCAL)).json();
  ok(x.admins === null && x.servers.length === 1 && x.servers[0].sub === s1.sub, "a local admin sees only their servers and no admin list");

  // ═════════ PCs & laptops: new PCs have no tag; a local admin sees only their tags ═════════
  x = await (await api(`/org/${org.id}/pcs`)).json();
  ok(x.pcs.length === 3 && x.pcs.every((p) => p.tag === null && p.rdp === true), "Solution Infotech sees every PC; new PCs have no tag and may open the remote screen");
  x = await (await api(`/org/${org.id}/pcs`, "GET", null, LOCAL)).json();
  ok(x.pcs.length === 0, "an admin of HO does not see PCs without a tag");
  r = await api(`/org/${org.id}/pcs`, "POST", { pcs: [ref(p1), ref(p2)], tag: "HO" }); ok(r.status === 200, "a super-admin tags PCs");
  r = await api(`/org/${org.id}/pcs`, "POST", { pcs: [ref(p3)], tag: "Branch" });
  r = await api(`/org/${org.id}/pcs`, "POST", { pcs: [ref(p3)], tag: "Nowhere" }); ok(r.status === 400, "only the organisation's tags");
  x = await (await api(`/org/${org.id}/pcs`, "GET", null, LOCAL)).json();
  ok(x.pcs.length === 2 && x.pcs.every((p) => p.tag === "HO"), "the HO admin now sees the two HO PCs");
  r = await api(`/org/${org.id}/pcs`, "POST", { pcs: [ref(p1)], tag: "Branch" }, LOCAL); ok(r.status === 403, "a local admin can only use their own tags");
  r = await api(`/org/${org.id}/pcs`, "POST", { pcs: [ref(p3)], assigned: "Arjun" }, LOCAL); ok(r.status === 404, "…and cannot touch a PC of another tag");
  r = await api(`/org/${org.id}/pc/${p3.sub}/${p3.deviceId}`, "GET", null, LOCAL); ok(r.status === 404, "…or read it");
  r = await api(`/org/${org.id}/pcs`, "POST", { pcs: [ref(p1)], assigned: "Ramesh" }, LOCAL); ok(r.status === 200, "with the users tick they assign a person to a PC");

  // managed only: no remote desktop — the check-in says so, the server's allow-list marks it
  r = await api(`/org/${org.id}/pcs`, "POST", { pcs: [ref(p2)], rdp: false }, LOCAL); ok(r.status === 200, "with the users tick they take remote desktop away");
  x = await (await ping(p2)).json(); ok(x.rdp === false, "the PC's check-in says rdp:false (managed only)");
  x = await (await ping(p1)).json(); ok(x.rdp === true, "another PC still has rdp:true");
  x = await (await req("/api/agent/direct", "POST", {}, agentH(s1.sub, s1.key))).json();
  ok(x.deviceInfo.length === 2 && x.deviceInfo.filter((d) => d.rdp === false).length === 1, "the server's allow-list marks the managed-only PC with rdp:false");
  x = await (await api(`/org/${org.id}/pc/${p1.sub}/${p1.deviceId}`, "GET", null, LOCAL)).json();
  ok(x.pc.assigned === "Ramesh" && x.pc.tag === "HO" && x.rules && x.rules.v === 1, "one PC's details (assigned person, tag, rules)");

  // ticks: no USB, no screenshots for this admin
  r = await api(`/org/${org.id}/pcs`, "POST", { pcs: [ref(p1)], usb: "block" }, LOCAL); ok(r.status === 403, "without the devices tick no USB change");
  r = await api(`/org/${org.id}/rules`, "POST", { pcs: [ref(p1)], rules: { screenshots: { on: true, everyMin: 30 } } }, LOCAL); ok(r.status === 403, "without the screenshots tick no screenshots");
  r = await api(`/org/${org.id}/rules`, "POST", { pcs: "*", rules: { inventory: { everyHours: 12 } } }, LOCAL); ok(r.status === 403, "an admin of one tag cannot set the rules of every PC");
  r = await api(`/org/${org.id}/rules`, "POST", { pcs: [ref(p1)], rules: { inventory: { everyHours: 12 } } }, LOCAL); ok(r.status === 200, "…but can set the inventory of their PCs");
  r = await api(`/org/${org.id}/rules`, "POST", { pcs: "*", rules: { screenshots: { on: true, everyMin: 60 } } }); x = await r.json();
  ok(r.status === 200 && x.changed === 2, "Solution Infotech sets a rule for every PC (each server's default)");
  r = await api(`/org/${org.id}/command`, "POST", { pcs: [ref(p1)], kind: "message", text: "Please save your work" }, LOCAL); x = await r.json();
  ok(r.status === 200 && x.sent === 1 && /Device control is off/.test(x.waiting || ""), "with the power tick they send a message (and are told device control is off)");
  r = await api(`/org/${org.id}/command`, "POST", { pcs: [ref(p1)], kind: "wipe" }, LOCAL); ok(r.status === 403, "no theft wipe without its tick");
  r = await api(`/org/${org.id}/command`, "POST", { pcs: [ref(p3)], kind: "lock" }, LOCAL); ok(r.status === 404, "no command to a PC of another tag");

  // ═════════ locks: what Solution Infotech set stays set ═════════
  r = await api(`/org/${org.id}/locks`, "POST", { key: "rdp", locked: true }, LOCAL); ok(r.status === 403, "a local admin cannot lock rules");
  r = await api(`/org/${org.id}/locks`, "POST", { key: "rdp", locked: true }); x = await r.json(); ok(r.status === 200 && !!x.locks.rdp, "Solution Infotech locks remote desktop access");
  r = await api(`/org/${org.id}/pcs`, "POST", { pcs: [ref(p2)], rdp: true }, LOCAL); x = await r.json();
  ok(r.status === 403 && /set by Solution Infotech/.test(x.error), "the local admin is told it is set by Solution Infotech");
  r = await api(`/org/${org.id}/pcs`, "POST", { pcs: [ref(p2)], rdp: true }); ok(r.status === 200, "Solution Infotech can still change it");
  x = await (await api(`/org/${org.id}`, "GET", null, LOCAL)).json(); ok(!!x.locks.rdp, "the local admin sees the lock");
  await api(`/org/${org.id}/locks`, "POST", { key: "rdp", locked: false });

  // ═════════ tags ═════════
  r = await api(`/org/${org.id}/tags`, "POST", { add: "Godown" }, LOCAL); ok(r.status === 403, "an admin of one tag cannot change the tags");
  r = await api(`/org/${org.id}/tags`, "POST", { add: "Godown" }); x = await r.json(); ok(x.tags.join() === "HO,Branch,Godown", "Solution Infotech adds a tag");
  r = await api(`/org/${org.id}/tags`, "POST", { add: "godown" }); ok(r.status === 409, "no tag twice (any case)");
  r = await api(`/org/${org.id}/tags`, "POST", { rename: { from: "HO", to: "Head office" } }); x = await r.json();
  ok(x.tags[0] === "Head office", "a tag is renamed");
  x = await (await api(`/org/${org.id}/pcs`, "GET", null, LOCAL)).json();
  ok(x.pcs.length === 2 && x.pcs.every((p) => p.tag === "Head office") && x.me.tags.join() === "Head office", "its PCs and its admins follow the new name");
  r = await api(`/org/${org.id}/tags`, "POST", { remove: "Branch" }); x = await (await api(`/org/${org.id}/pcs`)).json();
  ok(x.pcs.find((p) => p.id === p3.deviceId).tag === null, "removing a tag leaves its PCs without one");

  // ═════════ an admin of every tag; pairing codes; removal ═════════
  r = await api(`/org/${org.id}/admins`, "POST", { email: "branch@mimani28.in", b: true, tags: ["*"], perms: ["approve"] }); ok(r.status === 200, "an admin of every tag, right B only");
  x = await (await api(`/org/${org.id}/pcs`, "GET", null, LOCAL2)).json(); ok(x.pcs.length === 3, "…sees every PC, also those without a tag");
  r = await api(`/org/${org.id}/tags`, "POST", { add: "Pump" }, LOCAL2); ok(r.status === 200, "…and may change the tags");
  r = await api(`/org/${org.id}/pcs`, "POST", { pcs: [ref(p3)], status: "blocked" }, LOCAL2); ok(r.status === 200, "with the approve tick they block a PC");
  r = await api(`/server/${s1.sub}`, "GET", null, LOCAL2); ok(r.status === 404, "right B alone does not open a server");
  const before = mails.length;
  r = await api(`/org/${org.id}/admins/branch%40mimani28.in/code`, "POST", { mail: true }); x = await r.json();
  ok(r.status === 200 && /^[A-Z0-9]{4}-[A-Z0-9]{4}$/.test(x.code) && x.mailed === true && mails.length === before + 1, "Solution Infotech makes and e-mails a sign-in code for a local admin");
  r = await api("/pair/new", "POST", { email: "branch@mimani28.in" }); ok(r.status === 200, "/pair/new accepts a local admin with right B only");
  r = await api(`/org/${org.id}/admins/it%40mimani28.in`, "DELETE"); x = await r.json();
  ok(r.status === 200 && !x.admins.some((a) => a.email === "it@mimani28.in"), "a local admin is removed");
  r = await api(`/server/${s1.sub}`, "GET", null, LOCAL); ok(r.status === 404, "…with their right A");
  x = await (await api("/orgs", "GET", null, LOCAL)).json(); ok(x.length === 0, "…and no longer sees the organisation");

  // ═════════ renaming, moving servers, deleting ═════════
  r = await api(`/org/${org.id}`, "POST", { name: "Mimani Traders 28" }); ok(r.status === 200, "an organisation is renamed");
  x = await (await api(`/server/${s1.sub}`)).json(); ok(x.server.client === "Mimani Traders 28", "its servers carry the new name");
  r = await api(`/server/${s2.sub}/account`, "POST", { client: "Khemka 28" }); x = await (await api("/orgs")).json();
  const k = x.find((o) => o.name === "Khemka 28");
  ok(!!k && k.servers === 1 && x.find((o) => o.id === org.id).servers === 1, "a new client name on a server moves it into that organisation");
  r = await api(`/org/${k.id}/servers`, "POST", { sub: s3.sub }); x = await (await api(`/server/${s3.sub}`)).json();
  ok(x.server.orgId === k.id && x.server.client === "Khemka 28", "Solution Infotech moves a server into an organisation");
  r = await api(`/org/${k.id}/delete`, "POST", {}); ok(r.status === 409, "an organisation with servers cannot be deleted");
  r = await api("/orgs", "POST", { name: "Empty 28" }); x = await r.json(); ok(r.status === 200 && x.org.servers === 0, "an organisation is added by name");
  r = await api("/orgs", "POST", { name: "empty 28" }); ok(r.status === 409, "…once");
  r = await api(`/org/${x.org.id}/delete`, "POST", {}); ok(r.status === 200, "an empty organisation is deleted");
  r = await api("/orgs", "POST", { name: "Nope" }, LOCAL2); ok(r.status === 403, "only Solution Infotech adds organisations");
}
