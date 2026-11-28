// SI Remote 2.1: ransomware shield, programs in user folders, country filter, blocked addresses, smooth display,
// PC identity (hardware ID) in the PCs tab, the person editor and the live list, and the Windows users hints.
import { test, open, until, sleep, assert, eq, SUPER, FORBIDDEN_WORDS } from "./harness.mjs";

const norm = (s) => String(s).replace(/\s+/g, " ").trim();
const ADMIN = { email: "manager@solutioninfotech.in", role: "admin", superAdmins: [SUPER], via: "link", version: "1.6", features: { usb: true, network: true }, device: null };
const asAdmin = (env) => { env.mock.state.me = Object.assign({}, ADMIN); env.mock.state.assigned = ["office"]; };
const mon = (p) => p.mock.state.monitors.office;
const callsTo = (p, path) => p.calls().filter((c) => c.sub === "office" && c.path === path);
const readsOf = (p, path) => p.reads((r) => r.path === path).length;
const swOf = (scope, name) => scope.getByRole("switch", { name, exact: true });
const UPDATE = "Update this server to 2.1 to use this.";
const makeOld = (env) => { env.mock.state.subs.office.version = "2.0"; env.mock.state.monitors.office.version = "2.0"; };
async function openSec(env, o) {
  const p = await open(env, Object.assign({ hash: "#/s/office/security" }, o || {}));
  await p.page.locator("#rs-card").waitFor();
  await p.page.locator("#bip-card").waitFor();
  return p;
}
const rs = (p) => p.page.locator("#rs-card");
const exe = (p) => p.page.locator("#exe-card");
const cf = (p) => p.page.locator("#cf-card");
const bip = (p) => p.page.locator("#bip-card");

test("2.1 an older server: the security cards and the smooth display ask for the update and send no requests", async (env) => {
  makeOld(env);
  const p = await open(env, { hash: "#/s/office/security" });
  await p.waitText(/Repeat offenders/, "#content");
  assert(norm(await p.text("#sec21-old")).includes(UPDATE), "the update sentence on the Security tab");
  eq(await p.page.locator("#rs-card").count(), 0, "no ransomware card");
  await sleep(200);
  eq([readsOf(p, "/api/ransom"), readsOf(p, "/api/harden"), readsOf(p, "/api/tuning")], [0, 0, 0], "requests for the new routes");
  await p.tab("details");
  await p.page.locator("#tune-card").waitFor();
  assert(norm(await p.text("#tune-card")).includes(UPDATE), "the update sentence under Smooth display");
  eq(readsOf(p, "/api/tuning"), 0, "no tuning request");
});

test("2.1 ransomware shield: switch, reaction, how easily, folders, decoy files, test and clear", async (env) => {
  const p = await openSec(env);
  let t = norm(await rs(p).innerText());
  assert(/Ransomware shield/.test(t) && /Off/.test(t), "starts off: " + t);
  assert(/Every drive of this server, except the Windows and program folders\./.test(t), "all drives by default");
  assert(await p.btn("Send a test alarm", rs(p)).isDisabled() && await p.btn("Clear alarm", rs(p)).isDisabled(), "test and clear are off while it is off");
  await swOf(rs(p), "Ransomware shield").click();
  let c = await p.waitCall((x) => x.path === "/api/ransom" && x.body.on === true, "switch on");
  eq(c.body, { action: "save", on: true }, "body of the switch");
  await p.waitText(/Watching/, "#rs-card"); await p.waitMsg(/The ransomware shield is on\./);
  assert(/Watching 2 folders with 12 decoy files\./.test(norm(await rs(p).innerText())), "watching line");
  // reaction
  await p.btn("Lock down", rs(p)).click();
  c = await p.waitCall((x) => x.path === "/api/ransom" && x.body.mode === "lockdown", "lock down");
  eq(c.body, { action: "save", mode: "lockdown" }, "mode body");
  await until(async () => (await p.btn("Lock down", rs(p)).getAttribute("aria-pressed")) === "true", "lock down to be chosen");
  assert(/signs out everybody who is not an administrator/.test(norm(await rs(p).innerText())), "the lockdown sentence");
  // sensitivity
  await rs(p).getByLabel("How easily it reacts").selectOption("3");
  c = await p.waitCall((x) => x.path === "/api/ransom" && x.body.sensitivity === 3, "sensitivity");
  eq(c.body, { action: "save", sensitivity: 3 }, "sensitivity body");
  // decoy files
  await swOf(rs(p), "Decoy files").click();
  c = await p.waitCall((x) => x.path === "/api/ransom" && x.body.canaries === false, "decoys off");
  eq(c.body, { action: "save", canaries: false }, "decoy body");
  // folders
  await rs(p).getByLabel("Folder to watch").fill("not a folder");
  await p.btn("Add folder", rs(p)).click();
  await p.waitMsg(/Type a folder like D:\\Data\./);
  eq(callsTo(p, "/api/ransom").filter((x) => x.body.folders).length, 0, "nothing sent for a bad folder");
  await rs(p).getByLabel("Folder to watch").fill("D:\\Tally");
  await p.btn("Add folder", rs(p)).click();
  c = await p.waitCall((x) => x.path === "/api/ransom" && x.body.folders, "folder added");
  eq(c.body, { action: "save", folders: ["D:\\Tally"] }, "folder body");
  await p.waitText(/D:\\Tally/, "#rs-card");
  assert(!/Every drive of this server/.test(norm(await rs(p).innerText())), "the all-drives line goes");
  await rs(p).getByLabel("Folder to watch").fill("D:\\nofolder");
  await p.btn("Add folder", rs(p)).click();
  await p.waitMsg(/That folder was not found on this server\./);
  await rs(p).getByRole("button", { name: "Stop watching D:\\Tally" }).click();
  c = await p.waitCall((x) => x.path === "/api/ransom" && Array.isArray(x.body.folders) && x.body.folders.length === 0, "folder removed");
  // test: the second one within 30 seconds is refused with the server's sentence
  await p.btn("Send a test alarm", rs(p)).click();
  await p.waitMsg(/A test alarm was sent\. Nothing was stopped\./);
  await p.waitText(/A test alarm was sent\. Nothing was stopped\./, "#rs-card");
  await p.btn("Send a test alarm", rs(p)).click();
  await p.waitMsg(/Wait 30 seconds and try again\./);
  eq(callsTo(p, "/api/ransom").filter((x) => x.body.action === "test").length, 2, "two tests were sent");
  assert(!FORBIDDEN_WORDS.test(await p.body()), "provider words on the Security tab");
});

test("2.1 ransomware shield: an alarm is shown and cleared", async (env) => {
  const m = mon({ mock: env.mock });
  Object.assign(m.ransom, { on: true, state: "alarm", since: new Date(Date.now() - 60000).toISOString(), last: { at: new Date().toISOString(), text: "Possible ransomware: reception changed 412 files in 10 seconds." },
    events: [{ at: new Date().toISOString(), kind: "alarm", text: "Possible ransomware: reception changed 412 files in 10 seconds." }] });
  const p = await openSec(env);
  const t = norm(await p.text("#rs-alarm"));
  assert(/Possible ransomware\. Possible ransomware: reception changed 412 files in 10 seconds\./.test(t), "alarm text: " + t);
  assert(/Alarm/.test(norm(await rs(p).innerText())) && (await p.page.locator("#rs-card .pill.red").count()) >= 1, "red pill");
  assert(await p.btn("Clear alarm", rs(p)).isEnabled(), "clear is usable");
  await p.btn("Clear alarm", rs(p)).click();
  const c = await p.waitCall((x) => x.path === "/api/ransom" && x.body.action === "clear", "clear");
  eq(c.body, { action: "clear" }, "clear body");
  await until(async () => (await p.page.locator("#rs-alarm").count()) === 0, "the alarm to go");
  await p.waitText(/The alarm was cleared\./, "#rs-card");
});

test("2.1 an administrator sees the security cards but cannot change them", async (env) => {
  asAdmin(env);
  const p = await openSec(env);
  for (const sel of ["#rs-card", "#exe-card", "#cf-card", "#bip-card"]) assert(/Only the main administrator can change this\./.test(norm(await p.text(sel))), "the sentence in " + sel);
  assert(await swOf(rs(p), "Ransomware shield").isDisabled() && await swOf(exe(p), "Block programs in user folders").isDisabled() && await swOf(cf(p), "Country filter").isDisabled(), "switches are off");
  assert(await p.btn("Add folder", rs(p)).isDisabled() && await p.btn("Send a test alarm", rs(p)).isDisabled(), "buttons are off");
  eq(await bip(p).locator("button", { hasText: "Unblock" }).count(), 0, "no Unblock buttons");
  eq(await bip(p).locator("#bip-addr").count(), 0, "no add form");
  assert(/88\.214\.25\.124/.test(norm(await bip(p).innerText())), "the list can be read");
  eq(callsTo(p, "/api/ransom").length + callsTo(p, "/api/harden").length, 0, "no change was sent");
});

test("2.1 programs in user folders: warning, switch, scripts and exceptions", async (env) => {
  const p = await openSec(env);
  let t = norm(await exe(p).innerText());
  assert(/Blocked folders: Downloads, Desktop, Temporary files, Each person's application data\./.test(t), "the folders in words: " + t);
  assert(/may stop working until you add their folder as an exception/.test(t) && /next sign-in/.test(t), "the warning and the sign-in note");
  await swOf(exe(p), "Block programs in user folders").click();
  let d = p.dlg(); await d.waitFor();
  assert(/Block programs in user folders\?/.test(await d.innerText()), "the question");
  await p.btn("Cancel", d).click(); await d.waitFor({ state: "detached" });
  eq(callsTo(p, "/api/harden").length, 0, "cancel sends nothing");
  assert((await swOf(exe(p), "Block programs in user folders").getAttribute("aria-checked")) === "false", "the switch went back");
  await swOf(exe(p), "Block programs in user folders").click();
  d = p.dlg(); await d.waitFor(); await p.btn("Turn it on", d).click();
  let c = await p.waitCall((x) => x.path === "/api/harden" && x.body.action === "exeblock", "switch on");
  eq(c.body, { action: "exeblock", on: true }, "switch body");
  await p.waitText(/On/, "#exe-card");
  await exe(p).getByLabel("Also block scripts", { exact: false }).check();
  c = await p.waitCall((x) => x.path === "/api/harden" && x.body.scripts === true, "scripts");
  eq(c.body, { action: "exeblock", on: true, scripts: true }, "scripts body");
  assert(await p.btn("Save exceptions", exe(p)).isDisabled(), "nothing to save yet");
  await exe(p).getByLabel("Folders where programs may still run").fill("some words");
  await p.btn("Save exceptions", exe(p)).click();
  await p.waitMsg(/is not a folder/);
  await exe(p).getByLabel("Folders where programs may still run").fill("C:\\Tools\n\nD:\\Apps\\Teams\n");
  await p.btn("Save exceptions", exe(p)).click();
  c = await p.waitCall((x) => x.path === "/api/harden" && x.body.exceptions, "exceptions");
  eq(c.body, { action: "exeblock", on: true, exceptions: ["C:\\Tools", "D:\\Apps\\Teams"] }, "exceptions body");
  await until(async () => (await exe(p).getByLabel("Folders where programs may still run").inputValue()) === "C:\\Tools\nD:\\Apps\\Teams", "saved exceptions to show");
  await swOf(exe(p), "Block programs in user folders").click();
  c = await p.waitCall((x) => x.path === "/api/harden" && x.body.action === "exeblock" && x.body.on === false, "switch off");
  eq(c.body, { action: "exeblock", on: false }, "off body");
});

test("2.1 country filter: Direct link only, countries, rule, list state and refresh", async (env) => {
  const p = await openSec(env);
  let t = norm(await cf(p).innerText());
  assert(/It applies to PCs that connect with the Direct link only\./.test(t), "Direct link only: " + t);
  await swOf(cf(p), "Country filter").click();
  await p.waitMsg(/Choose at least one country first\./);
  eq(callsTo(p, "/api/harden").length, 0, "nothing sent without a country");
  assert((await swOf(cf(p), "Country filter").getAttribute("aria-checked")) === "false", "the switch stays off");
  await cf(p).getByLabel("Add a country").fill("India (IN)");
  await p.btn("Add country", cf(p)).click();
  await p.waitText(/India \(IN\)/, "#cf-chips");
  await cf(p).getByLabel("Add a country").fill("qq1");
  await p.btn("Add country", cf(p)).click();
  await p.waitMsg(/Choose a country from the list, or type its two-letter code/);
  await cf(p).getByLabel("Add a country").fill("ae");
  await p.btn("Add country", cf(p)).click();
  await p.waitText(/United Arab Emirates \(AE\)/, "#cf-chips");
  await cf(p).getByLabel("Remove United Arab Emirates (AE)").click();
  await until(async () => !/United Arab Emirates/.test(await p.text("#cf-chips")), "AE to go");
  assert(await p.btn("Save", cf(p)).isEnabled(), "Save is usable after an edit");
  await swOf(cf(p), "Country filter").click();
  let c = await p.waitCall((x) => x.path === "/api/harden" && x.body.action === "country", "country on");
  eq(c.body, { action: "country", on: true, mode: "allow", countries: ["IN"] }, "country body");
  await p.waitText(/The list of addresses is ready \(1,200 ranges/, "#cf-card");
  await p.btn("Refresh the list now", cf(p)).click();
  c = await p.waitCall((x) => x.path === "/api/harden" && x.body.action === "countryrefresh", "refresh");
  eq(c.body, { action: "countryrefresh" }, "refresh body");
  await p.btn("All except these countries", cf(p)).click();
  await p.btn("Save", cf(p)).click();
  c = await p.waitCall((x) => x.path === "/api/harden" && x.body.action === "country" && x.body.mode === "block", "block mode");
  eq(c.body, { action: "country", on: true, mode: "block", countries: ["IN"] }, "block body");
  // a country without a list yet
  await cf(p).getByLabel("Add a country").fill("XX");
  await p.btn("Add country", cf(p)).click();
  await p.btn("Save", cf(p)).click();
  await p.waitText(/No list yet for XX\./, "#cf-card");
  assert(/not ready yet, so the filter is not working yet/.test(norm(await p.text("#cf-state"))), "list not ready sentence");
  await swOf(cf(p), "Country filter").click();
  await p.waitCall((x) => x.path === "/api/harden" && x.body.action === "country" && x.body.on === false, "country off");
});

test("2.1 blocked addresses: the list, block with minutes, unblock", async (env) => {
  const p = await openSec(env);
  let rows = await p.page.locator("#bip-card .r.g-bip").evaluateAll((els) => els.map((e) => e.innerText.replace(/\s+/g, " ").trim()));
  eq(rows.length, 2, "rows");
  assert(/^88\.214\.25\.124 30 failed sign-ins/.test(rows[0]) && /Automatic/.test(rows[0]), "automatic row: " + rows[0]);
  assert(/^185\.220\.101\.7 Added by hand/.test(rows[1]) && /Until you unblock it/.test(rows[1]) && /By hand/.test(rows[1]), "manual row: " + rows[1]);
  await bip(p).getByLabel("Address to block").fill("999.1.1.1");
  await p.btn("Block address", bip(p)).click();
  await p.waitMsg(/Type one address like 203\.0\.113\.7\./);
  await bip(p).getByLabel("Address to block").fill("203.0.113.7");
  await bip(p).getByLabel("Minutes to block for").fill("0");
  await p.btn("Block address", bip(p)).click();
  await p.waitMsg(/Minutes must be a number from 1 to 525600/);
  eq(callsTo(p, "/api/harden").length, 0, "nothing sent for bad input");
  await bip(p).getByLabel("Minutes to block for").fill("90");
  await p.btn("Block address", bip(p)).click();
  let c = await p.waitCall((x) => x.path === "/api/harden" && x.body.action === "ipblock", "block");
  eq(c.body, { action: "ipblock", addr: "203.0.113.7", minutes: 90 }, "block body");
  await p.waitMsg(/203\.0\.113\.7 is blocked for 90 minutes\./);
  await p.page.locator('#bip-card .r[data-addr="203.0.113.7"]').waitFor();
  // without minutes: until unblocked
  await bip(p).getByLabel("Address to block").fill("203.0.113.8");
  await p.btn("Block address", bip(p)).click();
  c = await until(() => callsTo(p, "/api/harden").filter((x) => x.body.addr === "203.0.113.8")[0], "second block");
  eq(c.body, { action: "ipblock", addr: "203.0.113.8" }, "no minutes in the body");
  // the server refuses the caller's own address and the page shows its sentence
  await bip(p).getByLabel("Address to block").fill("49.36.112.20");
  await p.btn("Block address", bip(p)).click();
  await p.waitMsg(/That is the address you are using now/);
  // unblock
  await p.page.locator('#bip-card .r[data-addr="185.220.101.7"]').getByRole("button", { name: "Unblock" }).click();
  c = await p.waitCall((x) => x.path === "/api/harden" && x.body.action === "ipunblock", "unblock");
  eq(c.body, { action: "ipunblock", addr: "185.220.101.7" }, "unblock body");
  await p.waitMsg(/185\.220\.101\.7 is no longer blocked\./);
  await until(async () => (await p.page.locator('#bip-card .r[data-addr="185.220.101.7"]').count()) === 0, "the row to go");
});

test("2.1 smooth display on the Details tab", async (env) => {
  const p = await open(env, { hash: "#/s/office/details" });
  await p.page.locator("#tune-card").waitFor();
  await p.waitText(/Takes effect at the next sign-in\./, "#tune-card");
  eq(await swOf(p.page.locator("#tune-card"), "Smooth display").getAttribute("aria-checked"), "false", "off at first");
  await swOf(p.page.locator("#tune-card"), "Smooth display").click();
  const c = await p.waitCall((x) => x.path === "/api/tuning", "switch");
  eq(c.body, { action: "smooth", on: true }, "body");
  await p.waitMsg(/Smooth display is on\./);
  await p.waitText(/What it changes on this server/, "#tune-card");
  await p.waitText(/Uses the fastest steady connection type/, "#tune-card");
  eq(await swOf(p.page.locator("#tune-card"), "Smooth display").getAttribute("aria-checked"), "true", "on afterwards");
  assert(!FORBIDDEN_WORDS.test(await p.body()), "provider words on Details");
});

test("2.1 smooth display: an administrator can read it, not change it", async (env) => {
  asAdmin(env);
  const p = await open(env, { hash: "#/s/office/details" });
  await p.page.locator("#tune-card").waitFor();
  await p.waitText(/Only the main administrator can change this\./, "#tune-card");
  assert(await swOf(p.page.locator("#tune-card"), "Smooth display").isDisabled(), "switch is off");
});

test("2.1 PCs tab: model, Windows and ID; two PCs with one name get the warning", async (env) => {
  const d = env.mock.state.detail.office;
  d.pcs[2].pc = "ACCOUNTS-01"; d.pcs[2].nameDuplicate = true; d.pcs[0].nameDuplicate = true;
  d.pcs[2].hw = { id: "aaaa5555bbbb6666", os: "Windows 10 Pro 22H2 (19045)", model: "Lenovo ThinkCentre M70", installed: "2022-05-01", name: "ACCOUNTS-01", shortId: "AAAA-5555" };
  const p = await open(env, { hash: "#/s/office/pcs" });
  await p.page.waitForSelector(".lvr.g-pcs");
  const head = norm(await p.text(".lvh.g-pcs"));
  assert(/PC Model Windows ID Windows user/.test(head), "headings: " + head);
  await p.page.getByRole("switch", { name: "Show IDs", exact: true }).click();          // 2.2: IDs are hidden until asked for
  const lines = await p.page.locator(".lvr.g-pcs").evaluateAll((els) => els.map((e) => e.innerText.replace(/\s+/g, " ").trim()));
  assert(/Dell Inc\. OptiPlex 7090/.test(lines[0]) && /Windows 11 Pro 23H2 \(22631\)/.test(lines[0]) && /9F3A-1C7E/.test(lines[0]), "first PC: " + lines[0]);
  assert(/HP ProDesk 400 G7/.test(lines[1]) && /0B22-D4E8/.test(lines[1]), "second PC: " + lines[1]);
  assert(/AAAA-5555/.test(lines[2]) && /Lenovo ThinkCentre M70/.test(lines[2]), "the PC with the same name has its own ID: " + lines[2]);
  const warn = norm(await p.text("#pcs-dups"));
  eq(warn, "2 PCs are called ACCOUNTS-01; use the ID.", "the banner");
  eq(await p.page.locator(".lvr .pcwarn[data-warn=name]").count(), 2, "the warning under both PCs");
  assert(/2 PCs are called ACCOUNTS-01; use the ID/.test(lines[0]) && /2 PCs are called ACCOUNTS-01; use the ID/.test(lines[2]), "the warning in the rows");
  assert(!/PCs are called/.test(lines[1]), "no warning on a PC with a name of its own");
  // a PC that has not reported hardware shows a dash
  assert(/ — — — /.test(" " + lines[3] + " ") || /—/.test(lines[3]), "dashes for a PC without hardware: " + lines[3]);
});

test("2.1 PCs tab: the same machine listed twice", async (env) => {
  const d = env.mock.state.detail.office;
  d.pcs[0].hwDuplicates = [d.pcs[1].id]; d.pcs[1].hwDuplicates = [d.pcs[0].id];
  const p = await open(env, { hash: "#/s/office/pcs" });
  await p.page.waitForSelector(".lvr.g-pcs");
  eq(await p.page.locator(".lvr .pcwarn[data-warn=same]").count(), 2, "warnings for the same machine");
});

test("2.1 Users & access: Allowed PCs are chosen by hardware ID and saved in pcs.ids", async (env) => {
  const p = await open(env, { hash: "#/s/office/users" });
  await until(async () => /accounts1/.test(await p.text(".edh")), "the first person");
  const box = p.page.locator(".card.sect", { hasText: "Allowed PCs" });
  for (const b of await box.locator(".idshow").all()) await b.click();                // 2.2: IDs are hidden until asked for
  const rows = norm(await box.innerText());
  assert(/ACCOUNTS-01/.test(rows) && /Dell Inc\. OptiPlex 7090/.test(rows) && /ID 9F3A-1C7E/.test(rows), "name, model and ID: " + rows);
  assert(/RECEPTION-02[\s\S]*HP ProDesk 400 G7[\s\S]*ID 0B22-D4E8/.test(rows), "second PC");
  assert(/ID not reported yet, so it is allowed by name/.test(rows), "a PC without an ID is allowed by name");
  // ACCOUNTS-01 was allowed by name in the stored rule: it shows as chosen
  eq(await box.getByLabel("ACCOUNTS-01", { exact: false }).first().isChecked(), true, "chosen by its old name entry");
  await box.getByLabel("RECEPTION-02", { exact: false }).first().check();
  await p.btn("Save changes").click();
  const c = await p.waitCall((x) => x.path === "/api/account" && !x.body.create, "save");
  eq(c.body.rule.pcs.mode, "only", "mode");
  eq(c.body.rule.pcs.ids, [{ id: "0b22d4e855667788", name: "RECEPTION-02" }], "ids");
  eq(c.body.rule.pcs.list, ["ACCOUNTS-01"], "the old name entry stays");
  await p.waitMsg(/^Saved\.$/);
  // choosing the other way round: remove the old name entry by unchecking, the identity stays out
  await box.getByLabel("ACCOUNTS-01", { exact: false }).first().uncheck();
  await p.btn("Save changes").click();
  await until(() => callsTo(p, "/api/account").filter((x) => !x.body.create).length === 2, "second save");
  const c2 = callsTo(p, "/api/account").filter((x) => !x.body.create)[1];
  eq(c2.body.rule.pcs.list, [], "name entry removed"); eq(c2.body.rule.pcs.ids.length, 1, "one ID left");
  // nothing chosen at all is refused
  await box.getByLabel("RECEPTION-02", { exact: false }).first().uncheck();
  await p.btn("Save changes").click();
  await p.waitMsg(/Choose at least one PC, or choose Any PC\./);
});

test("2.1 Users & access on an older server keeps choosing PCs by name", async (env) => {
  makeOld(env);
  const p = await open(env, { hash: "#/s/office/users" });
  await until(async () => /accounts1/.test(await p.text(".edh")), "the first person");
  const box = p.page.locator(".card.sect", { hasText: "Allowed PCs" });
  assert(!/ID 9F3A/.test(norm(await box.innerText())), "no IDs on an older server");
  await box.getByLabel("RECEPTION-02", { exact: false }).first().check();
  await p.btn("Save changes").click();
  const c = await p.waitCall((x) => x.path === "/api/account" && !x.body.create, "save");
  eq(c.body.rule.pcs, { mode: "only", list: ["ACCOUNTS-01", "RECEPTION-02"] }, "names only, no ids");
});

test("2.1 Dashboard: the live list shows the PC's ID", async (env) => {
  const p = await open(env, { hash: "#/s/office/dashboard" });
  await p.page.waitForSelector(".r.g-who");
  await p.page.locator(".r.g-who .idshow").first().click();                           // 2.2: IDs are hidden until asked for
  const rows = await p.page.locator(".r.g-who").evaluateAll((els) => els.map((e) => e.innerText.replace(/\s+/g, " ").trim()));
  assert(/ACCOUNTS-01 ID 9F3A-1C7E/.test(rows[0]), "identity next to the PC name: " + rows[0]);
  assert(!/ID /.test(rows[1]), "a session without identity shows nothing extra: " + rows[1]);
  // the name the PC reports differs from the name the session shows
  env.mock.state.monitors.office.live.snapshot.users[1].pc = { id: "1234567890abcdef", name: "FRONT-DESK" };
  const q = await open(env, { hash: "#/s/office/dashboard" });
  await q.page.waitForSelector(".r.g-who");
  await q.page.locator(".r.g-who .idshow").nth(1).click();
  await until(async () => (await q.page.locator(".r.g-who").evaluateAll((els) => els.map((e) => e.innerText.replace(/\s+/g, " "))))[1].includes("ID 1234-5678 Hide · registered as FRONT-DESK"), "the registered name");
});

test("2.1 Windows users: the server's diagnosis, the password hint and a warning after creating", async (env) => {
  const m = mon({ mock: env.mock });
  m.diag = { mode: "workspace", scope: "local", runsAs: "user", runsAsName: "OFFICE-SRV\\karan", canCreate: false, reason: "This server cannot create users because SI Remote is running as OFFICE-SRV\\karan, which Windows does not allow to manage users. SI Remote must run as the SYSTEM account.",
    rdpGroup: "Remote Desktop Users", passwordRules: { minLength: 8, complexity: true }, notes: ["The Windows group for Remote Desktop could not be found on this server."] };
  const p = await open(env, { hash: "#/s/office/winusers" });
  await p.page.waitForSelector(".r.g-wu");
  assert(/This server cannot create users because SI Remote is running as OFFICE-SRV\\karan/.test(norm(await p.text("#wu-diag-reason"))), "the reason");
  assert(/The Windows group for Remote Desktop could not be found/.test(norm(await p.text("#wu-diag"))), "the note");
  assert(await p.btn("Add user…").isDisabled(), "Add user is off while the server cannot create users");
  // a server that can
  m.diag = { mode: "workspace", scope: "local", runsAs: "system", runsAsName: "NT AUTHORITY\\SYSTEM", canCreate: true, reason: "", rdpGroup: "Remote Desktop Users", passwordRules: { minLength: 10, complexity: true }, notes: [] };
  const q = await open(env, { hash: "#/s/office/winusers" });
  await q.page.waitForSelector(".r.g-wu");
  eq(await q.page.locator("#wu-diag").count(), 0, "no banner");
  await q.btn("Add user…").click();
  const d = q.dlg(); await d.waitFor();
  eq(norm(await d.locator("#wu-rule-hint").innerText()), "This server asks for passwords with at least 10 characters and a mix of upper and lower case letters, numbers and symbols.", "the hint");
  await d.getByLabel("User name", { exact: true }).fill("warnme1");
  await d.getByLabel("Password", { exact: true }).fill("Sunrise-2026!");
  await q.btn("Add user", d).click();
  await d.waitFor({ state: "detached" });
  await q.waitMsg(/warnme1 was created, but could not be added to the group "Remote Desktop Users"/);
  await q.page.waitForSelector('.r.g-wu[data-user="warnme1"]');
});

test("2.1 Windows users: an administrator is told that only the main administrator can change users", async (env) => {
  asAdmin(env);
  const p = await open(env, { hash: "#/s/office/winusers" });
  await p.page.waitForSelector(".r.g-wu");
  assert(/Only the main administrator can change Windows users\./.test(norm(await p.text("#content"))), "the sentence");
  eq(await p.page.getByRole("button", { name: "Add user…" }).count(), 0, "no Add user button");
});

test("2.1 the one-server window has the same security cards", async (env) => {
  const p = await open(env, { mode: "local", hash: "#/security" });
  await p.page.locator("#rs-card").waitFor();
  await p.page.locator("#exe-card").waitFor();
  await swOf(rs(p), "Ransomware shield").click();
  const c = await p.waitCall((x) => x.sub === "local" && x.path === "/api/ransom", "switch in the local window");
  eq(c.body, { action: "save", on: true }, "body");
});
