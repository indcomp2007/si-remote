// SI Remote 2.0: How PCs connect (Direct or the hosted link), certificate tags on the PCs tab, the Key tab explanation.
import { test, open, until, sleep, assert, eq, SUPER, FORBIDDEN_WORDS } from "./harness.mjs";

const norm = (s) => String(s).replace(/\s+/g, " ").trim();
const content = async (p) => norm(await p.text("#content"));
const ADMIN = { email: "manager@solutioninfotech.in", role: "admin", superAdmins: [SUPER], via: "link", version: "1.6", features: { usb: true, network: true }, device: null };
const asAdmin = (env) => { env.mock.state.me = Object.assign({}, ADMIN); env.mock.state.assigned = ["office"]; };
const dirReads = (p) => p.reads((r) => r.path === "/api/direct").length;
const card = (p) => p.page.locator("#dir-card");
const openDetails = async (env, o) => { const p = await open(env, Object.assign({ hash: "#/s/office/details" }, o || {})); await p.page.locator("#dir-card").waitFor(); await p.waitText(/Latest connection events/, "#dir-card"); return p; };
const HOSTED_KEY = "remove" + "Tun" + "nel";

test("2.0 how PCs connect: a Direct server shows its mode, address, port, status, blocked count and events", async (env) => {
  const p = await openDetails(env);
  const t = norm(await card(p).innerText());
  assert(/How PCs connect/.test(t) && /Direct/.test(t), "heading and mode: " + t);
  assert(/Direct: PCs connect straight to this server over one secure port\./.test(t), "the sentence for Direct");
  eq(await p.page.locator("#dir-port").inputValue(), "443", "port");
  eq(await p.page.locator("#dir-addr").inputValue(), "", "no custom name: the field is empty");
  assert(/Now 203\.0\.113\.10|now 203\.0\.113\.10/.test(t), "the address now in use is mentioned: " + t);
  eq(norm(await p.text("#dir-status")), "Listening · 2 PCs connected now", "status");
  eq(norm(await p.text("#dir-blocked")), "3", "blocked count");
  eq(await p.page.locator(".dire").count(), 3, "events");
  assert(/Connected/.test(t) && /Refused \(not an allowed PC\)/.test(t) && /Blocked after repeated failures/.test(t), "event kinds");
  assert(await p.btn("Use Direct").isDisabled(), "Use Direct is off while Direct is in use");
  assert(await p.btn("Use hosted link").isEnabled(), "Use hosted link is on");
  assert(!FORBIDDEN_WORDS.test(await p.body()), "provider words on the Details page");
});

test("2.0 how PCs connect: saving the address and the port", async (env) => {
  const p = await openDetails(env);
  await p.page.locator("#dir-addr").fill("office.example-co.test");
  await p.btn("Save", p.page.locator("#dir-addr").locator("xpath=..")).click();
  let c = await p.waitCall((x) => x.path === "/console/api/server/office/link".replace("/console/api", "") && x.body.host, "address saved");
  eq(c.body, { host: "office.example-co.test" }, "address body");
  await p.waitMsg(/PCs will use office\.example-co\.test from their next check-in\./);
  eq(await p.page.locator("#dir-addr").inputValue(), "office.example-co.test", "the saved name stays in the field");
  // clearing goes back to the public address
  await p.page.locator("#dir-addr").fill("");
  await p.btn("Save", p.page.locator("#dir-addr").locator("xpath=..")).click();
  await until(() => p.calls().filter((x) => x.path === "/server/office/link").length === 2, "second save");
  eq(p.lastCall((x) => x.path === "/server/office/link").body, { host: null }, "clearing sends null");
  await p.waitMsg(/PCs will use this server's public address from their next check-in\./);   // the page has finished with the answer
  // a name with a space is refused by the page, nothing is sent
  await p.page.locator("#dir-addr").fill("bad name");
  await p.btn("Save", p.page.locator("#dir-addr").locator("xpath=..")).click();
  await p.waitMsg(/Enter a name made of letters, numbers, dots and dashes/);
  eq(p.calls().filter((x) => x.path === "/server/office/link").length, 2, "calls after a bad name");
  // port
  await p.page.locator("#dir-port").fill("8443");
  await p.btn("Save", p.page.locator("#dir-port").locator("xpath=..")).click();
  const m = await p.waitCall((x) => x.path === "/api/direct" && x.body.action === "port", "port sent to the server");
  eq(m.body, { action: "port", port: 8443 }, "monitor body");
  await until(() => p.calls().some((x) => x.path === "/server/office/link" && x.body.port === 8443), "port sent to the cloud service");
  await p.waitMsg(/Port 8443 saved\./);
  eq(env.mock.state.subs.office.link.port, 8443, "stored");
  // invalid ports
  await p.page.locator("#dir-port").fill("70000");
  await p.btn("Save", p.page.locator("#dir-port").locator("xpath=..")).click();
  await p.waitMsg(/Enter a port between 1 and 65535\./);
  eq(p.calls().filter((x) => x.path === "/api/direct").length, 1, "no call for a bad port");
  // the server refuses a reserved port: its sentence is shown, the cloud service is not told
  await p.page.locator("#dir-port").fill("445");
  await p.btn("Save", p.page.locator("#dir-port").locator("xpath=..")).click();
  await p.waitMsg(/That port cannot be used\. Choose another one\./);
  eq(p.calls().filter((x) => x.path === "/server/office/link" && x.body.port).length, 1, "the cloud service was told about 445");
});

test("2.0 how PCs connect: switching to the hosted link asks first and then follows the answer", async (env) => {
  const p = await openDetails(env);
  await p.btn("Use hosted link").click();
  const d = p.dlg();
  const t = norm(await d.innerText());
  assert(/PCs switch themselves within a few minutes\. Keep this window open until the PCs show the new mode\./.test(t), "dialog sentence: " + t);
  assert(/hosted-link service/.test(t), "needs the service: " + t);
  await p.btn("Cancel", d).click();
  eq(p.calls().filter((x) => /link-mode/.test(x.path)).length, 0, "nothing sent after Cancel");
  // a failure leaves the mode alone and shows the sentence in the dialog
  env.mock.switchFail = true;
  await p.btn("Use hosted link").click();
  await p.btn("Switch to hosted link", p.dlg()).click();
  await p.waitText(/The hosted link could not be set up just now\. Nothing was changed\./, ".dbox");
  assert(/Direct/.test(await card(p).locator(".pill").innerText()), "mode unchanged after a failure");
  env.mock.switchFail = false;
  await p.btn("Switch to hosted link", p.dlg()).click();
  const c = await p.waitCall((x) => /\/link-mode$/.test(x.path) && x.body.mode === "tunnel", "mode switch");
  eq(c.body, { mode: "tunnel" }, "body");
  await p.waitText(/Hosted link: PCs reach this server through a private connection/, "#dir-card");
  assert(!(await p.page.locator("#dir-addr").count()), "no address field in hosted mode");
  assert(await p.btn("Use hosted link").isDisabled() && await p.btn("Use Direct").isEnabled(), "buttons follow the mode");
  assert(!FORBIDDEN_WORDS.test(await p.body()), "provider words after the switch");
  // back to Direct, also removing the hosted link
  await p.btn("Use Direct").click();
  const t2 = norm(await p.dlg().innerText());
  assert(/PCs switch themselves within a few minutes/.test(t2) && /one port to the internet/.test(t2), "Direct dialog: " + t2);
  await p.page.getByLabel("Also remove the hosted link from this server").check();
  await p.btn("Switch to Direct", p.dlg()).click();
  const c2 = await p.waitCall((x) => /\/link-mode$/.test(x.path) && x.body.mode === "direct", "switch back");
  eq(c2.body, { mode: "direct", [HOSTED_KEY]: true }, "body with removal");
  await p.page.locator("#dir-addr").waitFor();
});

test("2.0 how PCs connect: problems reported by the switch are shown plainly", async (env) => {
  env.mock.switchProblems = ["could not delete the old connection"];
  const p = await openDetails(env);
  await p.btn("Use hosted link").click();
  await p.btn("Switch to hosted link", p.dlg()).click();
  await p.waitMsg(/Switched, but some items need manual cleanup: could not delete the old connection/);
});

test("2.0 how PCs connect: a server on the hosted link shows no address or port settings", async (env) => {
  const p = await open(env, { hash: "#/s/tally/details" });
  await p.waitText(/Hosted link/, "#dir-card");
  assert(!(await p.page.locator("#dir-addr, #dir-port").count()), "address or port fields on a hosted server");
  await sleep(300);
  eq(dirReads(p), 0, "requests for the Direct status of a hosted server");
  assert(await p.btn("Use hosted link").isDisabled() && await p.btn("Use Direct").isEnabled(), "buttons");
});

test("2.0 how PCs connect: an admin sees the facts but cannot change anything", async (env) => {
  asAdmin(env);
  const p = await open(env, { mode: "portal", hash: "#/s/office/details" });
  await p.waitText(/Latest connection events/, "#dir-card");
  assert(!(await p.page.locator("#dir-addr, #dir-port").count()), "inputs for an admin");
  assert(!(await p.page.getByRole("button", { name: "Use Direct" }).count()), "switch buttons for an admin");
  assert(/Only the main administrator can change this\./.test(await content(p)), "the sentence");
  assert(/Listening/.test(await content(p)), "status is still shown");
  assert(!/203\.0\.113\.10/.test(await card(p).innerText()), "the address is not shown in the app view");
});

test("2.0 how PCs connect: a server older than 2.0 says to update and is not asked", async (env) => {
  env.mock.state.subs.office.version = "1.9"; env.mock.state.monitors.office.version = "1.9"; delete env.mock.state.subs.office.link;
  const p = await open(env, { hash: "#/s/office/details" });
  await p.waitText(/Update this server to 2\.0 to use this\./, "#dir-card");
  await sleep(300);
  eq(dirReads(p), 0, "requests for /api/direct on an old server");
  assert(!(await p.page.locator("#dir-addr").count()), "fields on an old server");
});

test("2.0 how PCs connect: a monitor that does not know the route (404) gets the update sentence in the status", async (env) => {
  env.mock.state.monitors.office.version = "1.9"; env.mock.state.monitors.office.routes404 = true;
  const p = await open(env, { hash: "#/s/office/details" });
  await p.page.locator("#dir-card").waitFor();
  await p.waitText(/Update this server to 2\.0 to use this\./, "#dir-card");
  assert(!/could not be loaded/.test(await content(p)), "an error card");
});

test("2.0 PCs tab: certificate tag and way of connecting", async (env) => {
  const p = await open(env, { hash: "#/s/office/pcs" });
  await p.waitText(/ACCOUNTS-01/, "#content");
  const a = norm(await p.page.locator('[data-fk="r-' + env.mock.state.detail.office.pcs[0].id + '"]').innerText());
  assert(/Certificate 9f3a1c7e/.test(a) && /Direct/.test(a), "first PC: " + a);
  const b = norm(await p.page.locator('[data-fk="r-' + env.mock.state.detail.office.pcs[1].id + '"]').innerText());
  assert(/Certificate 0b22d4e8/.test(b) && /Hosted link/.test(b), "second PC: " + b);
  const c = norm(await p.page.locator('[data-fk="r-' + env.mock.state.detail.office.pcs[2].id + '"]').innerText());
  assert(!/Certificate|Hosted link/.test(c), "a PC that reported nothing has no tag: " + c);
  assert(!/9f3a1c7e0{10}/.test(await content(p)), "only 8 characters of the certificate are shown");
  // selecting and blocking still work
  await p.page.locator('[data-fk="r-' + env.mock.state.detail.office.pcs[0].id + '"]').click();
  await p.btn("Block").click();
  await p.btn("Block", p.dlg()).click();
  await p.waitCall((x) => /pcs\/batch/.test(x.path) && x.body.action === "block", "block");
});

test("2.0 Key tab: explains what a key carries and that PCs update themselves", async (env) => {
  const p = await open(env, { hash: "#/s/office/key" });
  await p.waitText(/SIR-6F2A/, "#content");
  const t = norm(await p.text("#key-link-note"));
  assert(/carry the address PCs connect to and this server's fingerprint/.test(t) && /update themselves at their next check-in/.test(t) && /off for a long time/.test(t), t);
  assert(/SIR-6F2A-91C4-77B0-E1D3-5A88/.test(await p.text("#keytext")), "the key is shown as before");
  const q = await open(env, { hash: "#/s/tally/key" });
  await q.waitText(/name of the link/, "#key-link-note");
  assert(!FORBIDDEN_WORDS.test(await q.body()), "provider words on the Key tab");
});

test("2.0 pages fit a phone-sized window", async (env) => {
  for (const mode of ["console"]) {
    const p = await open(env, { mode, w: 390, h: 844, touch: true, hash: "#/s/office/details" });
    await p.page.locator("#dir-card").waitFor(); await p.waitText(/Latest connection events/, "#dir-card");
    for (const id of ["details", "pcs", "key"]) {
      await p.tab(id); await until(async () => (await p.page.locator("#content .skel").count()) === 0, "load", 9000); await sleep(150);
      const o = await p.overflow();
      assert(o.sw <= o.iw + 1, mode + " " + id + ": wider than the window (" + o.sw + " > " + o.iw + ")");
    }
    await p.ctx.close();
  }
});
