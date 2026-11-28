// SI Remote 2.6 (package DEVICE): the Local control switch on Details, the Device control sub-page of the PCs tab (rules editor, commands,
// inventory with CSV, pending commands, screenshot gallery), the per-PC Device menu on the PCs list, and the Dashboard line when it is on.
import { test, open, until, sleep, assert, eq, SUPER, FORBIDDEN_WORDS } from "./harness.mjs";

const norm = (s) => String(s).replace(/\s+/g, " ").trim();
const ADMIN = { email: "manager@solutioninfotech.in", role: "admin", superAdmins: [SUPER], via: "link", version: "1.6", features: { usb: true, network: true, device: true }, device: null };
const asAdmin = (env) => { env.mock.state.me = Object.assign({}, ADMIN); env.mock.state.assigned = ["office", "tally"]; };
const deviceSwitch = (p, name) => p.page.getByRole("switch", { name });
/** The office server runs 2.6 (the mock's default is 2.3): device control needs the 2.6 server and PC programs. */
const modern = (env) => { const m = env.mock.state.monitors.office; m.version = "2.6"; m.live.version = "2.6"; env.mock.state.subs.office.version = "2.6"; for (const x of env.mock.state.detail.office.pcs) if (x.clientVer) x.clientVer = "2.6"; return m; };

/* ═════════ Details: the Local control switch ═════════ */
test("2.6 details: the Device control card turns Local control on and off (main administrator only)", async (env) => {
  modern(env);
  const p = await open(env, { hash: "#/s/office/details" });
  await p.page.locator("#device-card").waitFor();
  assert(/Device control/.test(await p.text("#device-card")), "the card is headed Device control");
  assert(await p.page.locator("#device-open").count() === 0, "the Open button is hidden while it is off");
  await deviceSwitch(p, "Turn device control on for this server").click();
  const c = await p.waitCall((x) => x.path === "/server/office/local-control", "the local-control post");
  eq(c.body, { on: true }, "the switch posts { on: true }");
  await p.waitMsg(/^Device control is on for this server\.$/);
  await until(async () => await p.page.locator("#device-open").count() === 1, "the Open device control button appears");
  assert(env.mock.state.subs.office.localControl === true, "the mock recorded it");
  assert(!FORBIDDEN_WORDS.test(await p.text("#device-card")), "no forbidden words");
});

test("2.6 details: an ordinary admin sees no Device control card", async (env) => {
  asAdmin(env);
  const p = await open(env, { hash: "#/s/office/details" });
  await p.page.locator("#content .card").first().waitFor();
  eq(await p.page.locator("#device-card").count(), 0, "no Device control card for an ordinary admin");
});

test("2.6 details: a 2.3 server gets the update sentence on the Device control card and on PCs → Device control; an older PC is marked", async (env) => {
  const p = await open(env, { hash: "#/s/office/details" });
  await p.page.locator("#device-old").waitFor();
  eq(norm(await p.text("#device-old")), "Update this server to 2.6 to use this.", "the sentence on Details");
  eq(await p.page.getByRole("switch", { name: "Turn device control on for this server" }).count(), 0, "no switch on an old server");
  await p.tab("pcs");
  await p.page.locator('[data-fk="dvc-open"]').click();
  await p.page.locator("#dvc-old").waitFor();
  assert(/Update this server to 2\.6 to use this\./.test(await p.text("#dvc-old")), "the sentence on the Device control page");
  // a 2.6 server with device control on marks the PCs whose program is older
  modern(env); env.mock.state.subs.office.localControl = true;
  env.mock.state.detail.office.pcs[0].clientVer = "2.5";
  const p2 = await open(env, { hash: "#/s/office/pcs" });
  await p2.page.locator('[data-warn="v26"]').first().waitFor();
  eq(await p2.page.locator('[data-warn="v26"]').count(), 2, "the 2.5 PC and the PC with no version are marked (not the blocked one)");
  assert(/2 PCs run an older SI Remote program/.test(await p2.text("#pcs-old26")), "the note under the list");
});

/* ═════════ PCs → Device control ═════════ */
async function openDevice(env) {
  modern(env);
  env.mock.state.subs.office.localControl = true;
  const p = await open(env, { hash: "#/s/office/pcs" });
  await p.page.locator('[data-fk="dvc-open"]').waitFor();
  await p.page.locator('[data-fk="dvc-open"]').click();
  await p.page.locator("#dvc-rules").waitFor();
  return p;
}

test("2.6 device page: the rules editor saves screenshots, theft lock and inventory to every PC", async (env) => {
  const p = await openDevice(env);
  assert(/Rules for every PC/.test(await p.text("#dvc-rules")), "the rules card");
  assert(/banner .This PC is monitored|There is no silent mode|no silent mode/i.test(norm(await p.text("#dvc-rules"))), "the mandatory-banner note is shown");
  await deviceSwitch(p, "Take a screenshot of every PC").click();
  await p.page.locator("#dvc-ss-min").fill("8");
  await p.page.locator("#dvc-inv-h").fill("6");
  await p.btn("Save rules").click();
  const c = await p.waitCall((x) => x.path === "/server/office/device/rules", "the rules post");
  eq(c.body.pc, "*", "sent to every PC");
  eq(c.body.rules.screenshots.on, true, "screenshots on");
  eq(c.body.rules.screenshots.everyMin, 8, "every 8 minutes");
  eq(c.body.rules.inventory.everyHours, 6, "inventory every 6 hours");
  await p.waitMsg(/Rules saved/);
  assert(!FORBIDDEN_WORDS.test(await p.body()), "no forbidden words");
});

test("2.6 device page: interval checks are made before sending", async (env) => {
  const p = await openDevice(env);
  await deviceSwitch(p, "Take a screenshot of every PC").click();
  await p.page.locator("#dvc-ss-min").fill("999");
  await p.btn("Save rules").click();
  await p.waitMsg(/screenshot every 1 to 240 minutes/);
  eq(p.calls().filter((x) => x.path === "/server/office/device/rules").length, 0, "nothing was sent");
});

test("2.6 device page: commands go to every PC", async (env) => {
  const p = await openDevice(env);
  await p.page.locator('[data-fk="dvc-cmd-screenshot"]').click();
  let c = await p.waitCall((x) => x.path === "/server/office/device/command", "the screenshot command");
  eq(c.body, { pc: "*", kind: "screenshot" }, "a screenshot command for every PC");
  await p.waitMsg(/screenshot was asked for on every PC/i);
  // a power command confirms first
  await p.page.locator('[data-fk="dvc-cmd-shutdown"]').click();
  const dlg = p.dlg(); await dlg.waitFor();
  assert(/countdown/i.test(await dlg.innerText()), "the shutdown dialog warns about the countdown");
  await p.btn("Shut down every PC", dlg).click();
  c = await until(() => p.calls().find((x) => x.path === "/server/office/device/command" && x.body.kind === "shutdown"), "the shutdown command");
  eq(c.body.pc, "*", "shutdown goes to every PC");
});

test("2.6 device page: the inventory table shows a PC and exports a CSV", async (env) => {
  const p = await openDevice(env);
  await p.page.locator("#dvc-inv").waitFor();
  const row = p.page.locator("#dvc-inv .r.g-dinv").first();
  await row.waitFor();
  assert(/ACCOUNTS-01/.test(await row.innerText()), "the first PC is listed");
  assert(/Dell OptiPlex 7090/.test(await row.innerText()), "with its model");
  const [dl] = await Promise.all([p.page.waitForEvent("download"), p.btn("Export CSV").click()]);
  eq(dl.suggestedFilename(), "siremote-inventory.csv", "the CSV file name");
  const text = await (await import("node:fs/promises")).readFile(await dl.path(), "utf8");
  assert(/^PC,Windows user,Model/.test(text), "the CSV heading");
  assert(/ACCOUNTS-01/.test(text) && /Dell OptiPlex 7090/.test(text), "the CSV holds the PC");
});

test("2.6 device page: the screenshot gallery loads a day's pictures", async (env) => {
  const p = await openDevice(env);
  await p.page.locator("#dvc-gallery").waitFor();
  await p.page.locator('[data-fk="dvc-shots-load"]').click();
  await until(async () => (await p.page.locator("#dvc-gallery .dvcshot img").count()) >= 1, "the thumbnails appear");
  assert(await p.page.locator("#dvc-gallery .dvcshot img").count() === 2, "two screenshots for today");
});

test("2.6 device page: the pending-commands list fills after a command is sent", async (env) => {
  const p = await openDevice(env);
  await p.page.locator('[data-fk="dvc-cmd-inventory"]').click();
  await p.waitMsg(/asked for its inventory/i);
  await until(async () => (await p.page.locator("#dvc-pending .r.g-dcmd").count()) >= 1, "a pending command row");
  assert(/Inventory/.test(await p.text("#dvc-pending")), "the inventory command is waiting");
});

/* ═════════ the per-PC Device menu on the PCs list ═════════ */
test("2.6 PCs list: a selected PC has a Device menu that sends one command", async (env) => {
  modern(env);
  env.mock.state.subs.office.localControl = true;
  const p = await open(env, { hash: "#/s/office/pcs" });
  await p.page.locator(".lvr.g-pcs").first().waitFor();
  await p.page.locator(".lvr.g-pcs").first().click();
  await p.page.locator('[data-fk="dev"]').click();
  await p.page.getByRole("menuitem", { name: /Screenshot now/ }).click();
  const c = await p.waitCall((x) => x.path === "/server/office/device/command", "the per-PC command");
  assert(c.body.pc && c.body.pc !== "*" && c.body.kind === "screenshot", "the command names one PC");
});

/* ═════════ the Dashboard line ═════════ */
test("2.6 dashboard: a line says device control is on, with no silent mode", async (env) => {
  modern(env);
  env.mock.state.subs.office.localControl = true;
  const p = await open(env, { hash: "#/s/office/dashboard" });
  await until(async () => await p.page.locator("#dash-device").count() === 1, "the device line");
  assert(/monitored/.test(await p.text("#dash-device")), "it mentions the banner");
  assert(!FORBIDDEN_WORDS.test(await p.text("#dash-device")), "no forbidden words");
});
