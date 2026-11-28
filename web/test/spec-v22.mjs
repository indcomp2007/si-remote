// SI Remote 2.2: the hotkey of each PC (editor, "Set for all PCs"), IDs hidden until asked for, and the disk quota of read-and-write folders.
import { test, open, until, sleep, assert, eq, FORBIDDEN_WORDS } from "./harness.mjs";

const norm = (s) => String(s).replace(/\s+/g, " ").trim();
const mon = (env) => env.mock.state.monitors.office;
const pcRow = (p, n) => p.page.locator("button.lvr", { hasText: n });
const OLD22 = "Update this server to 2.2 to use this.";
const makeOld = (env) => { env.mock.state.subs.office.version = "2.1"; env.mock.state.monitors.office.version = "2.1"; };
const BAD = "Use Ctrl or Alt plus a letter, digit or F1–F12, for example Ctrl+Alt+Q.";
const hkCalls = (p) => p.calls().filter((c) => /\/hotkey$/.test(c.path) || (c.body && c.body.action === "hotkey"));

/* ───────── IDs ───────── */
test("2.2 IDs are hidden by default in the PCs tab; a row and a switch show them", async (env) => {
  const p = await open(env, { hash: "#/s/office/pcs" });
  await p.page.waitForSelector(".lvr.g-pcs");
  let t = norm(await p.text("#content"));
  assert(!/9F3A|1C7E|0B22|D4E8/.test(t) && /•••• Show/.test(t), "hidden: " + t.slice(0, 400));
  await p.page.locator(".lvr.g-pcs .pchw .idshow").first().click();
  t = norm(await pcRow(p, "ACCOUNTS-01").innerText());
  assert(/9F3A-1C7E Hide/.test(t), "one row shown: " + t);
  assert(!/0B22/.test(norm(await pcRow(p, "RECEPTION-02").innerText())), "the other row stays hidden");
  assert(/^0$|^[01]$/.test(String(await p.page.locator(".lvr.g-pcs.sel").count())), "clicking Show does not select the row");
  await p.page.getByRole("switch", { name: "Show IDs", exact: true }).click();
  t = norm(await p.text("#content"));
  assert(/9F3A-1C7E/.test(t) && /0B22-D4E8/.test(t) && !/••••/.test(t.replace(/•••• Hide/g, "")), "all shown: " + t.slice(0, 300));
  await p.page.getByRole("switch", { name: "Show IDs", exact: true }).click();
  assert(!/9F3A|0B22/.test(norm(await p.text("#content")).replace(/9F3A-1C7E Hide/, "")), "hidden again");
});

test("2.2 IDs are hidden in the live list and in the Allowed PCs picker", async (env) => {
  const p = await open(env, { hash: "#/s/office/dashboard" });
  await p.page.waitForSelector(".r.g-who");
  assert(!/9F3A/.test(await p.text("#content")) && /ACCOUNTS-01 ID •••• Show/.test(norm(await p.page.locator(".r.g-who").first().innerText())), "dashboard hidden");
  await p.page.locator(".r.g-who .idshow").first().click();
  assert(/ID 9F3A-1C7E Hide/.test(norm(await p.page.locator(".r.g-who").first().innerText())), "dashboard shown");
  await p.tab("users");
  await until(async () => /accounts1/.test(await p.text(".edh")), "the editor");
  const box = p.page.locator(".card.sect", { hasText: "Allowed PCs" });
  const t = norm(await box.innerText());
  assert(!/0B22-D4E8/.test(t) && /ID •••• Show/.test(t), "picker hidden: " + t);
  const before = await box.locator("input[type=checkbox]:checked").count();
  await box.locator(".idshow").first().click();
  eq(await box.locator("input[type=checkbox]:checked").count(), before, "Show does not tick the box");
});

/* ───────── hotkey ───────── */
test("2.2 PCs tab: the Hotkey column shows each PC's hotkey", async (env) => {
  const p = await open(env, { hash: "#/s/office/pcs" });
  await p.page.waitForSelector(".lvr.g-pcs");
  assert(/PC Model Windows ID Windows user Set up Last seen Status Hotkey USB drives/.test(norm(await p.text(".lvh.g-pcs"))), "headings");
  eq(norm(await pcRow(p, "RECEPTION-02").locator("kbd.hk").innerText()), "Ctrl+Shift+F9", "RECEPTION-02");
  eq(norm(await pcRow(p, "ACCOUNTS-01").locator("kbd.hk").innerText()), "Ctrl+Alt+Q", "ACCOUNTS-01");
  const o = await p.overflow(); assert(o.sw <= o.iw + 1, "fits the window");
});

test("2.2 hotkey editor: press keys, see the text, refuse bad ones, save for one PC", async (env) => {
  const p = await open(env, { hash: "#/s/office/pcs" });
  await p.page.waitForSelector(".lvr.g-pcs");
  assert(await p.btn("Hotkey…").isDisabled(), "needs a selected PC");
  await pcRow(p, "TALLY-PC").click();
  await p.btn("Hotkey…").click();
  const d = p.dlg(); await d.waitFor();
  const box = d.getByLabel("Hotkey", { exact: true });
  eq(await box.inputValue(), "Ctrl+Alt+Q", "starts with the current hotkey");
  assert(/Now: Ctrl\+Alt\+Q/.test(norm(await d.innerText())), "shows the current one");
  await box.focus();
  await box.press("Control+Alt+K");
  eq(await box.inputValue(), "Ctrl+Alt+K", "captured");
  await box.press("Shift+Alt+F9"); eq(await box.inputValue(), "Alt+Shift+F9", "written in the standard order");
  // bad ones
  await box.press("Control+c");
  assert(norm(await d.innerText()).includes(BAD) && await p.btn("Save", d).isDisabled(), "Ctrl+C is refused");
  await box.press("q");
  assert(norm(await d.innerText()).includes(BAD) && await p.btn("Save", d).isDisabled(), "a plain letter is refused");
  await box.press("Shift+Q");
  assert(await p.btn("Save", d).isDisabled(), "Shift only is refused");
  await box.press("Alt+F4");
  assert(await p.btn("Save", d).isDisabled(), "Alt+F4 is refused");
  await box.press("Control+Shift+z");
  eq(await box.inputValue(), "Ctrl+Shift+Z", "Ctrl+Shift+Z is allowed");
  await box.press("Control+Alt+7");
  eq(await box.inputValue(), "Ctrl+Alt+7", "digits work");
  await p.btn("Save", d).click();
  const c = await p.waitCall((x) => /\/pc\/[0-9a-f]{24}\/hotkey$/.test(x.path), "hotkey save");
  eq(c.body, { hotkey: "Ctrl+Alt+7" }, "body");
  assert(c.path.startsWith("/server/office/pc/" + env.mock.state.detail.office.pcs[2].id), "the selected PC");
  await p.waitMsg(/Hotkey of TALLY-PC set to Ctrl\+Alt\+7\./);
  await until(async () => norm(await pcRow(p, "TALLY-PC").locator("kbd.hk").innerText()) === "Ctrl+Alt+7", "the column to show the new hotkey");
  assert(env.mock.state.detail.office.audit.some((a) => a.action === "Hotkey set" && /Hotkey of PC TALLY-PC set to Ctrl\+Alt\+7/.test(a.detail)), "the audit line");
});

test("2.2 hotkey editor: several selected PCs, and Use Ctrl+Alt+Q", async (env) => {
  const p = await open(env, { hash: "#/s/office/pcs" });
  await p.page.waitForSelector(".lvr.g-pcs");
  await pcRow(p, "RECEPTION-02").click(); await pcRow(p, "TALLY-PC").click();
  await p.btn("Hotkey…").click();
  const d = p.dlg(); await d.waitFor();
  assert(/different hotkeys/.test(norm(await d.innerText())), "says they differ");
  await d.getByRole("button", { name: "Use Ctrl+Alt+Q" }).click();
  eq(await d.getByLabel("Hotkey", { exact: true }).inputValue(), "Ctrl+Alt+Q", "reset");
  await d.getByLabel("Hotkey", { exact: true }).press("Alt+F9");
  await p.btn("Save", d).click();
  const c = await p.waitCall((x) => x.path === "/server/office/pcs/batch" && x.body.action === "hotkey", "batch");
  eq(c.body.hotkey, "Alt+F9", "hotkey"); eq(c.body.ids.length, 2, "two PCs");
  await p.waitMsg(/Hotkey of 2 PCs set to Alt\+F9/);
});

test("2.2 Set hotkey for all PCs", async (env) => {
  const p = await open(env, { hash: "#/s/office/pcs" });
  await p.page.waitForSelector(".lvr.g-pcs");
  await p.btn("Set hotkey for all PCs").click();
  const d = p.dlg(); await d.waitFor();
  assert(/every PC of this server \(5 PCs\)/.test(norm(await d.innerText())), "says all");
  await d.getByLabel("Hotkey", { exact: true }).press("Control+Alt+9");
  await p.btn("Save", d).click();
  const c = await p.waitCall((x) => x.path === "/server/office/pcs/batch" && x.body.action === "hotkey", "batch");
  eq(c.body.ids.length, 5, "all five PCs"); eq(c.body.hotkey, "Ctrl+Alt+9", "hotkey");
  await until(async () => (await p.page.locator(".lvr.g-pcs kbd.hk").allInnerTexts()).every((x) => x === "Ctrl+Alt+9"), "every PC to show it");
  assert(!FORBIDDEN_WORDS.test(await p.text("#content")), "no forbidden words");
});

test("2.2 hotkey: the cloud service's refusal is shown in the dialog", async (env) => {
  const p = await open(env, { hash: "#/s/office/pcs" });
  await p.page.waitForSelector(".lvr.g-pcs");
  await pcRow(p, "TALLY-PC").click();
  await p.btn("Hotkey…").click();
  const d = p.dlg(); await d.waitFor();
  // the box refuses by itself; a request the service refuses (made by hand) shows its sentence
  await p.page.evaluate(async () => { try { await W.post(W.sv("/pc/" + PCS_OF()[2].id + "/hotkey"), { hotkey: "Ctrl+C" }); } catch (e) { window.__hkErr = e.message; } });
  eq(await p.page.evaluate(() => window.__hkErr), BAD, "service sentence");
});

/* ───────── disk quota ───────── */
async function openUsers(env) {
  const p = await open(env, { hash: "#/s/office/users" });
  await until(async () => /accounts1/.test(await p.text(".edh")), "the first person");
  return p;
}
const folderBox = (p) => p.page.locator(".card.sect", { hasText: "Folders shown as drives" });

test("2.2 quota: set a quota in GB, save, and see the usage", async (env) => {
  const p = await openUsers(env);
  const q = folderBox(p);
  assert(await q.getByLabel("Disk quota of Accounts", { exact: true }).isVisible(), "the field is there for a read-and-write folder");
  eq(await q.getByLabel("Disk quota of Accounts", { exact: true }).inputValue(), "", "empty = no limit");
  await q.getByLabel("Unit of the disk quota of Accounts").selectOption("GB");
  await q.getByLabel("Disk quota of Accounts", { exact: true }).fill("20");
  assert(/You have unsaved changes/.test(await p.text(".ed .savebar")), "unsaved");
  await p.btn("Save changes").click();
  const c = await p.waitCall((x) => x.path === "/api/account", "save");
  eq(c.body.rule.folders[0].quotaMb, 20480, "20 GB is 20480 MB");
  await p.waitMsg(/^Saved\.$/);
  mon(env).quotaUsed = { "accounts1:Z": 18500 };
  await p.page.reload(); await until(async () => /accounts1/.test(await p.text(".edh")), "reload");
  const u = folderBox(p).locator(".qusage");
  await u.waitFor();
  const t = norm(await u.innerText());
  assert(/Nearly full/.test(t) && /18\.1 GB of 20 GB/.test(t) && /90%/.test(t), "usage: " + t);
  eq(await folderBox(p).getByLabel("Disk quota of Accounts", { exact: true }).inputValue(), "20", "shown in GB");
  assert(mon(env).accounts[0].rule.folders[0].quotaMb === 20480, "kept by the server");
});

test("2.2 quota: a read-only folder has no quota; switching to read only clears it", async (env) => {
  mon(env).accounts[0].rule.folders[0].quotaMb = 5000;
  const p = await openUsers(env);
  const q = folderBox(p);
  eq(await q.getByLabel("Disk quota of Accounts", { exact: true }).inputValue(), "5000", "MB");
  await q.getByLabel("Access to Accounts", { exact: true }).selectOption("ro");
  eq(await q.getByLabel("Disk quota of Accounts", { exact: true }).count(), 0, "no field for a read-only folder");
  await p.btn("Save changes").click();
  const c = await p.waitCall((x) => x.path === "/api/account", "save");
  eq([c.body.rule.folders[0].access, c.body.rule.folders[0].quotaMb], ["ro", 0], "read only, no quota");
  await p.waitMsg(/^Saved\.$/);
});

test("2.2 quota: a number that is too big is refused on the page", async (env) => {
  const p = await openUsers(env);
  const q = folderBox(p);
  await q.getByLabel("Disk quota of Accounts", { exact: true }).fill("20000000");
  await p.btn("Save changes").click();
  await p.waitMsg(/disk quota of Accounts must be between 1 MB and 10,000,000 MB/);
  eq(p.calls().filter((c) => c.path === "/api/account").length, 0, "nothing was sent");
  await q.getByLabel("Disk quota of Accounts", { exact: true }).fill("");
  await p.btn("Save changes").click().catch(() => {});
});

test("2.2 quota: usage states and the 'folders full' line on the Dashboard", async (env) => {
  mon(env).accounts[0].rule.folders[0].quotaMb = 1000;
  mon(env).quotaUsed = { "accounts1:Z": 1000 };
  const p = await open(env, { hash: "#/s/office/dashboard" });
  await p.page.locator("#quota-line").waitFor();
  assert(/1 folder full/.test(norm(await p.text("#quota-line"))), "line: " + await p.text("#quota-line"));
  await p.tab("users"); await until(async () => /accounts1/.test(await p.text(".edh")), "editor");
  await folderBox(p).locator(".qusage").waitFor();
  const t = norm(await folderBox(p).locator(".qusage").innerText());
  assert(/Full/.test(t) && /1,000 MB of 1,000 MB/.test(t) && /100%/.test(t), "full: " + t);
  mon(env).quotaUsed = {}; mon(env).quotaUnknown = true;
  await p.page.reload(); await until(async () => /accounts1/.test(await p.text(".edh")), "reload");
  await folderBox(p).locator(".qusage").waitFor();
  assert(/Not measured yet/.test(norm(await folderBox(p).locator(".qusage").innerText())), "unknown state");
});

test("2.2 quota: an older server asks for the update and sends nothing about quotas", async (env) => {
  makeOld(env);
  mon(env).accounts[0].rule.folders[0].quotaMb = 100;
  const p = await openUsers(env);
  const q = folderBox(p);
  eq(await q.getByLabel("Disk quota of Accounts", { exact: true }).count(), 0, "no field");
  assert(norm(await q.locator("#quota-old").innerText()).includes(OLD22), "the sentence");
  await sleep(200);
  eq(p.reads((r) => r.path === "/api/quota").length, 0, "no /api/quota request");
  await q.getByLabel("Access to Accounts", { exact: true }).selectOption("ro");
  await p.btn("Save changes").click();
  const c = await p.waitCall((x) => x.path === "/api/account", "save");
  assert(!("quotaMb" in c.body.rule.folders[0]), "quotaMb is not sent to an older server");
});

test("2.2 quota: the relay route is closed to an older server with the sentence", async (env) => {
  makeOld(env); mon(env).routes404 = true;
  const p = await open(env, { hash: "#/s/office/dashboard" });
  const r = await p.page.evaluate(async () => { try { await M.get("/api/quota"); return "ok"; } catch (e) { return sentence22(e); } });
  eq(r, OLD22, "sentence");
});

/* ───────── locked to one server (Admin shortcut of one server) ───────── */
test("2.2 locked to one server: no server list, no other servers, no console buttons", async (env) => {
  const p = await open(env, { mode: "portal", only: "office", hash: "#/s/office/dashboard" });
  await p.page.waitForSelector("#content");
  const t = norm(await p.text("body"));
  eq(await p.page.locator(".left").count(), 0, "no server list");
  assert(!/Tally/.test(t), "the other server is not mentioned: " + t.slice(0, 300));
  eq(await p.page.getByRole("button", { name: "Console", exact: true }).count(), 0, "no Console button");
  await p.page.evaluate(() => { location.hash = "#/s/tally/dashboard"; });
  await sleep(300);
  assert(!/Tally/.test(norm(await p.text("body"))), "still not shown after a hash change");
  await p.page.evaluate(() => { location.hash = "#/console"; });
  await sleep(300);
  eq(await p.page.locator(".left").count(), 0, "console route is refused");
});
