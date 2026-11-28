// SI Remote 2.6 (package FILES+PRINT): the person editor's "Sharing" card (files from their PC, their printers, copy and paste; "Same as
// everyone" follows the server's defaults; the post carries share:{…} or null), the Details card "Sharing defaults" (the two switches and the
// copy-and-paste choice, the post to /api/share, the sentence, the main-administrator gate, the "text only not possible" wording), the 2.6
// gates on both, and the forbidden words.
import { test, open, until, assert, eq, SUPER, FORBIDDEN_WORDS } from "./harness.mjs";

const norm = (s) => String(s).replace(/\s+/g, " ").trim();
const ADMIN = { email: "manager@solutioninfotech.in", role: "admin", superAdmins: [SUPER], via: "link", version: "2.6", features: { usb: true, network: true }, device: null };
const modern = (env) => { const m = env.mock.state.monitors.office; m.version = "2.6"; m.live.version = "2.6"; env.mock.state.subs.office.version = "2.6"; return m; };
const asAdmin = (env) => { env.mock.state.me = Object.assign({}, ADMIN); env.mock.state.assigned = ["office", "tally"]; };
const openUsers = async (env, o) => { const p = await open(env, Object.assign({ hash: "#/s/office/users" }, o || {})); await p.page.locator("#share-card").waitFor(); return p; };
const openDetails = async (env, o) => { const p = await open(env, Object.assign({ hash: "#/s/office/details" }, o || {})); await p.page.locator("#share-card .dt, #share-old, #share-card .t-bad").first().waitFor(); return p; };
const barText = (p) => p.text(".savebar .sbt");

/* ═════════ the person editor ═════════ */
test("2.6 sharing: the person's card shows three choices at Same as everyone, with the server's defaults named, and the summary line", async (env) => {
  modern(env);
  const p = await openUsers(env);
  const c = p.page.locator("#share-card");
  const t = norm(await c.innerText());
  assert(/^Sharing/i.test(t), "the heading: " + t.slice(0, 80));
  assert(/Files from their PC/.test(t) && /Their printers/.test(t) && /Copy and paste/.test(t), "the three rows");
  eq(await p.page.getByLabel("Files from their PC", { exact: true }).inputValue(), "", "files: Same as everyone");
  eq(await p.page.getByLabel("Their printers", { exact: true }).inputValue(), "", "printers: Same as everyone");
  eq(await p.page.getByLabel("Copy and paste", { exact: true }).inputValue(), "", "copy and paste: Same as everyone");
  const opts = await p.page.getByLabel("Files from their PC", { exact: true }).locator("option").allInnerTexts();
  eq(opts.map(norm), ["Same as everyone (On)", "On", "Off"], "the choices name the server's default");
  const clip = await p.page.getByLabel("Copy and paste", { exact: true }).locator("option").allInnerTexts();
  eq(clip.map(norm), ["Same as everyone (On)", "On", "Text only (no files)", "Off"], "copy and paste has Text only");
  assert(/^accounts1 gets: files on, printers on, copy and paste on\. /.test(norm(await p.text("#share-sum"))), "the summary line");
  assert(/Details → Sharing defaults/.test(t), "points at the Details card");
  assert(!FORBIDDEN_WORDS.test(t), "forbidden words");
});

test("2.6 sharing: a choice is posted as share:{…}, the summary follows, and putting everything back posts share:null", async (env) => {
  modern(env);
  const p = await openUsers(env);
  await p.page.getByLabel("Files from their PC", { exact: true }).selectOption("off");
  await p.page.getByLabel("Copy and paste", { exact: true }).selectOption("text");
  await until(async () => /files off, printers on, copy and paste text only/.test(await p.text("#share-sum")), "the summary follows the choice");
  assert(/unsaved changes/.test(await barText(p)), "the bar says unsaved");
  await p.btn("Save changes").click();
  let c = await p.waitCall((x) => x.path === "/api/account", "save");
  eq(c.body.rule.share, { transfer: false, clipboard: "text" }, "only the parts that are set travel");
  eq(c.body.rule.copyOut, null, "the direction levels are untouched");
  await until(async () => /gets the change within a few seconds/.test(await barText(p)), "the note: applies at once");
  eq(await p.page.getByLabel("Files from their PC", { exact: true }).inputValue(), "off", "the choice stays after the save");
  await p.page.getByLabel("Files from their PC", { exact: true }).selectOption("");
  await p.page.getByLabel("Copy and paste", { exact: true }).selectOption("");
  await p.btn("Save changes").click();
  await until(() => p.calls().filter((x) => x.path === "/api/account").length === 2, "the second save");
  c = p.lastCall((x) => x.path === "/api/account");
  eq(c.body.rule.share, null, "back to every default: share is null");
});

test("2.6 sharing: the server's defaults change the 'Same as everyone' words; a server that cannot do Text only says so", async (env) => {
  const m = modern(env);
  m.rules.redirection.drives = false; m.rules.redirection.copyOut = 0; m.rules.redirection.pasteIn = 0; m.clipboardDirections = false;
  const p = await openUsers(env);
  const opts = await p.page.getByLabel("Files from their PC", { exact: true }).locator("option").allInnerTexts();
  eq(norm(opts[0]), "Same as everyone (Off)", "files default off");
  const clip = await p.page.getByLabel("Copy and paste", { exact: true }).locator("option").allInnerTexts();
  eq(norm(clip[0]), "Same as everyone (Off)", "copy and paste default off");
  assert(/files off, printers on, copy and paste off/.test(await p.text("#share-sum")), "the summary uses the defaults");
  assert(/Text only counts as On here/.test(await p.text("#share-card")), "the honest sentence for a Windows without clipboard levels");
});

test("2.6 sharing: a person already with their own choice shows it; a page on a 2.5 server shows the update sentence and posts no share", async (env) => {
  const m = modern(env);
  m.accounts[0].rule.share = { print: false, clipboard: "off" };
  let p = await openUsers(env);
  eq(await p.page.getByLabel("Their printers", { exact: true }).inputValue(), "off", "printers off is shown");
  eq(await p.page.getByLabel("Copy and paste", { exact: true }).inputValue(), "off", "copy and paste off is shown");
  assert(!/unsaved changes/.test(await barText(p)), "nothing is dirty just from opening");
  await p.ctx.close();

  env.mock.reset();
  const p2 = await open(env, { hash: "#/s/office/users" });
  await p2.page.locator("#share-old").waitFor();
  eq(norm(await p2.text("#share-old")), "Update this server to 2.6 to use this.", "the 2.6 sentence on a 2.3 server");
  await p2.page.getByLabel("Copy from the server to their PC").selectOption({ label: "Off" });
  await p2.btn("Save changes").click();
  const c = await p2.waitCall((x) => x.path === "/api/account", "save");
  assert(!("share" in c.body.rule), "no share part is sent to an older server");
});

/* ═════════ Details → Sharing defaults ═════════ */
test("2.6 sharing defaults: the card shows the two switches on and copy and paste On, with the note; a switch posts and the sentence says PCs learn it", async (env) => {
  modern(env);
  const p = await openDetails(env);
  const c = p.page.locator("#share-card");
  const t = norm(await c.innerText());
  assert(/Sharing defaults/.test(t) && /What every PC may share with this server/.test(t), "the heading: " + t.slice(0, 120));
  assert(/Files from the PC/.test(t) && /Printers/.test(t) && /Copy and paste/.test(t), "the three rows");
  assert(/shows on the server as “My PC”/.test(t), "the files hint");
  eq(await c.locator('#shd-files [role="switch"]').getAttribute("aria-checked"), "true", "files on");
  eq(await c.locator('#shd-print [role="switch"]').getAttribute("aria-checked"), "true", "printers on");
  eq(await c.locator('[data-fk="shd-clip"]').inputValue(), "on", "copy and paste On");
  assert(/PCs learn a change at their next check-in/.test(t) && /Users and access → Sharing/.test(t), "the note");
  assert(!FORBIDDEN_WORDS.test(t), "forbidden words");
  await c.locator('#shd-print [role="switch"]').click();
  const call = await p.waitCall((x) => x.path === "/api/share", "the post");
  eq(call.body, { print: false }, "only the one part is posted");
  await p.waitMsg(/^Printers off for everyone\. PCs learn this at their next check-in\.$/);
  await until(async () => (await c.locator('#shd-print [role="switch"]').getAttribute("aria-checked")) === "false", "the switch follows the answer");
  eq(env.mock.state.monitors.office.rules.redirection.printers, false, "the monitor's stored rules changed (the same value the Users page shows)");
  await c.locator('[data-fk="shd-clip"]').selectOption("text");
  await until(() => p.calls().filter((x) => x.path === "/api/share").length === 2, "the second post");
  eq(p.lastCall((x) => x.path === "/api/share").body, { clipboard: "text" }, "the clipboard word is posted");
  await p.waitMsg(/^Copy and paste for everyone: text only\. PCs learn this at their next check-in\.$/);
  eq(env.mock.state.monitors.office.rules.redirection.copyOut, 4, "text only = level 4 (no files) in the stored rules");
});

test("2.6 sharing defaults: an admin sees the card but cannot change it; a person with their own choice is counted", async (env) => {
  const m = modern(env); asAdmin(env);
  m.accounts[0].rule.share = { transfer: false };
  const p = await openDetails(env);
  const c = p.page.locator("#share-card");
  assert(/Only the main administrator can change this/.test(await c.innerText()), "the gate sentence");
  assert(await c.locator('#shd-files [role="switch"]').isDisabled(), "the switch is disabled");
  assert(await c.locator('[data-fk="shd-clip"]').isDisabled(), "the choice is disabled");
  assert(/1 person has their own choice/.test(norm(await c.innerText())), "the count of people with their own choice");
});

test("2.6 sharing defaults: a Windows without clipboard levels says Text only counts as On; a 2.5 server gets the update sentence", async (env) => {
  const m = modern(env); m.clipboardDirections = false;
  let p = await openDetails(env);
  assert(/so Text only counts as On/.test(norm(await p.text("#share-card"))), "the honest wording from the monitor's note");
  await p.ctx.close();
  env.mock.reset();
  env.mock.state.subs.office.version = "2.5"; env.mock.state.monitors.office.version = "2.5";
  p = await openDetails(env);
  eq(norm(await p.text("#share-old")), "Update this server to 2.6 to use this.", "the update sentence");
  assert(!p.reads((r) => r.path === "/api/share").length, "nothing was asked of the old monitor");
});
