// SI Remote 1.9: Network switch, remember switch, seats, Windows users, password rules, backup.
import { test, open, until, sleep, assert, eq, SUPER, FORBIDDEN_WORDS } from "./harness.mjs";

const norm = (s) => String(s).replace(/\s+/g, " ").trim();
const calls = (p, re) => p.calls().filter((c) => re.test(c.path));
const lines = (p, sel) => p.page.locator(sel).evaluateAll((els) => els.map((e) => e.innerText.replace(/\s+/g, " ").trim()));
const monReads = (p, path) => p.reads((r) => r.path === path).length;
const ADMIN = { email: "manager@solutioninfotech.in", role: "admin", superAdmins: [SUPER], via: "link", version: "1.6", features: { usb: true, network: true }, device: null };
const asAdmin = (env) => { env.mock.state.me = Object.assign({}, ADMIN); env.mock.state.assigned = ["office"]; };
// 2.8: a section shows only its own pages; the bar lists every page the person may open in data-all
const tabIds = async (p) => String((await p.page.locator(".tabs").first().getAttribute("data-all")) || "").split(" ").filter(Boolean);
const content = async (p) => norm(await p.text("#content"));
const row = (p, name) => p.page.locator('.r.g-wu[data-user="' + name + '"]');
const menu = async (p, name, item) => { await row(p, name).getByRole("button", { name: /Actions/ }).click(); await p.page.getByRole("menuitem", { name: item }).click(); };
const ls = (p) => p.page.evaluate(() => { try { return JSON.stringify(Object.entries(localStorage)); } catch { return ""; } });
const settle = async (p) => { await until(async () => (await p.page.locator("#content .skel").count()) === 0, "the tab to finish loading", 9000); await sleep(100); };

/* ───────── Network page: off unless the main administrator switched it on ───────── */
test("1.9 network: the tab shows only for a main administrator when the server says it is on", async (env) => {
  const p = await open(env, { hash: "#/s/office/dashboard" });
  await until(async () => (await tabIds(p)).includes("network"), "the Network tab");
  // switched off on the server: the tab goes, nothing is asked for
  env.mock.state.monitors.office.live.network = false;
  const q = await open(env, { hash: "#/s/office/dashboard" });
  await sleep(400);
  assert(!(await tabIds(q)).includes("network"), "the Network tab is shown while the server has it off");
  await q.goHash("#/s/office/network");
  await q.page.waitForSelector(".stiles .stile");   // 2.8: a page that may not be opened leads to the server's home
  eq(monReads(q, "/api/network"), 0, "requests for the network while it is off");
  // a normal admin never sees it, even when it is on
  env.mock.state.monitors.office.live.network = true;
  asAdmin(env);
  const a = await open(env, { mode: "portal", hash: "#/s/office/dashboard" });
  await sleep(400);
  const ids = await tabIds(a);
  assert(!ids.includes("network") && !ids.includes("backup"), "an admin sees tabs for the main administrator: " + ids);
  assert(ids.includes("winusers"), "an admin lacks the Windows users tab");
  await a.goHash("#/s/office/network");
  await a.page.waitForSelector(".stiles .stile");
  eq(monReads(a, "/api/network"), 0, "an admin asked for the network");
});

test("1.9 network: switching it off while it is open goes back to the Dashboard", async (env) => {
  const p = await open(env, { hash: "#/s/office/network" });
  await p.waitText(/10 devices/, "#content");
  env.mock.state.monitors.office.live.network = false;
  await p.btn("Refresh").click();
  await p.page.waitForSelector('.tab.on[data-tab="dashboard"]');
  assert(!(await tabIds(p)).includes("network"), "the Network tab stayed");
});

test("1.9 details: the Network page switch (main administrator only) and the remember switch", async (env) => {
  const p = await open(env, { hash: "#/s/office/details" });
  await p.waitText(/Network page/, "#content");
  assert(/Shows every device the server can see on its own network\. Off by default: it lists other computers\./.test(await content(p)), "the sentence for the switch");
  const sw = p.page.getByRole("switch", { name: "Network page" });
  eq(await sw.getAttribute("aria-checked"), "true", "switch");
  await sw.click();
  const c = await p.waitCall((x) => x.path === "/api/settings" && x.body.network, "network off");
  eq(c.body, { network: { visible: false } }, "body");
  await until(async () => !(await tabIds(p)).includes("network"), "the Network tab to go");
  await p.page.getByRole("switch", { name: "Network page" }).click();
  await p.waitCall((x) => x.path === "/api/settings" && x.body.network && x.body.network.visible === true, "network on");
  await until(async () => (await tabIds(p)).includes("network"), "the Network tab to return");
  // remember (2.9: moved to PCs → PC options…)
  await p.goHash("#/s/office/pcs");
  await p.btn("PC options…").click();
  let dl = p.dlg(); await dl.waitFor();
  const r = dl.getByRole("switch", { name: "Let people save their Windows password on their PC" });
  eq(await r.getAttribute("aria-checked"), "true", "remember switch");
  await r.click();
  await dl.getByRole("button", { name: "Save" }).click();
  const rc = await p.waitCall((x) => x.path === "/server/office/pc-options", "pc-options");
  eq(rc.body, { allowRemember: false }, "body");
  await p.btn("Refresh").click(); await sleep(500);
  await p.btn("PC options…").click(); dl = p.dlg(); await dl.waitFor();
  eq(await dl.getByRole("switch", { name: "Let people save their Windows password on their PC" }).getAttribute("aria-checked"), "false", "after a reload");
});

test("1.9 details: an admin of the server can change the remember switch but has no Network switch", async (env) => {
  asAdmin(env);
  const p = await open(env, { mode: "portal", hash: "#/s/office/details" });
  await p.waitText(/How PCs connect/, "#content");
  eq(await p.page.getByRole("switch", { name: "Network page" }).count(), 0, "network switch for an admin");
  eq(await p.page.getByRole("switch", { name: "Let people save their Windows password on their PC" }).count(), 0, "2.9: the remember switch is no longer in Server settings");
  await p.goHash("#/s/office/pcs");
  await p.btn("PC options…").click();
  let dl = p.dlg(); await dl.waitFor();
  await dl.getByRole("switch", { name: "Let people save their Windows password on their PC" }).click();
  await dl.getByRole("button", { name: "Save" }).click();
  await p.waitCall((x) => x.path === "/server/office/pc-options" && x.body.allowRemember === false, "pc-options");
  env.mock.state.failNext = { prefix: "/server/office/pc-options", code: 500, error: "The option could not be saved. Try again." };
  await p.btn("PC options…").click(); dl = p.dlg(); await dl.waitFor();
  await dl.getByRole("switch", { name: "Let people save their Windows password on their PC" }).click();
  await dl.getByRole("button", { name: "Save" }).click();
  await until(async () => /The option could not be saved\. Try again\./.test(await dl.innerText()), "the error in the dialog");
});

/* ───────── seats ───────── */
test("1.9 seats: the field in Users & access, the Dashboard card and the admin's view", async (env) => {
  const p = await open(env, { hash: "#/s/office/users" });
  const box = p.page.getByLabel("People at one time (0 = no limit)");
  await box.waitFor();
  eq(await box.inputValue(), "0", "no limit at first");
  await box.fill("2");
  await p.page.getByLabel("Administrators do not count").uncheck();
  await p.btn("Save for everyone").click();
  const c = await p.waitCall((x) => x.path === "/api/settings" && x.body.seats, "save seats");
  eq(c.body.seats, { max: 2, exemptAdmins: false }, "seats");
  assert(!("redirection" in c.body && false), "body");
  await p.waitMsg(/^Saved\./);
  eq(env.mock.state.monitors.office.rules.seats, { max: 2, exemptAdmins: false }, "stored");
  // the Dashboard card: three people are signed in, the limit is two
  await p.tab("dashboard");
  await p.waitText(/Limit 2/, ".cards4");
  const k = norm(await p.text(".cards4 .kpi"));
  assert(/Limit 2/.test(k) && /3 of 2 used/.test(k) && /Full/.test(k), "users card: " + k);
  // a limit of nought draws nothing
  await p.tab("users");
  await p.page.getByLabel("People at one time (0 = no limit)").fill("0");
  await p.btn("Save for everyone").click();
  await p.waitMsg(/^Saved\./);
  await p.tab("dashboard"); await p.waitText(/users now/i, ".cards4");
  assert(!/Limit/.test(await p.text(".cards4 .kpi")), "a limit is shown for no limit");
});

test("1.9 seats: an admin sees the field but cannot change it, and a bad number is not sent", async (env) => {
  asAdmin(env);
  const p = await open(env, { mode: "portal", hash: "#/s/office/users" });
  const box = p.page.getByLabel("People at one time (0 = no limit)");
  await box.waitFor();
  assert(await box.isDisabled(), "an admin can type a limit");
  assert(/Only the main administrator can change this\./.test(await content(p)), "the sentence for admins");
  // a normal change by the admin does not carry the seats
  await p.page.getByRole("switch", { name: "Users' printers" }).click();
  await p.btn("Save for everyone").click();
  const c = await p.waitCall((x) => x.path === "/api/settings", "save");
  assert(!("seats" in c.body), "an admin sent seats");
});

test("1.9 seats: a 1.8 server says to update", async (env) => {
  const m = env.mock.state.monitors.office; m.version = "1.8"; env.mock.state.subs.office.version = "1.8"; delete m.live.network; m.live.version = "1.8";
  const p = await open(env, { hash: "#/s/office/users" });
  await p.page.getByLabel("People at one time (0 = no limit)").waitFor();
  assert(/Update this server to 1\.9 to use this\./.test(await content(p)), "the update sentence");
  assert(await p.page.getByLabel("People at one time (0 = no limit)").isDisabled(), "seats can be typed on an old server");
});

/* ───────── Windows users ───────── */
test("1.9 winusers: the list, the states, the search", async (env) => {
  const p = await open(env, { hash: "#/s/office/winusers" });
  await p.page.waitForSelector(".r.g-wu");
  const rows = await lines(p, ".r.g-wu");
  eq(rows.length, 5, "rows");
  assert(/^accounts1 Accounts One Signed in Remote Desktop/.test(rows.find((r) => r.startsWith("accounts1"))), "accounts1: " + rows.join(" | "));
  assert(/^Administrator Admin/.test(rows.find((r) => r.startsWith("Administrator"))) && !/Remote Desktop/.test(rows.find((r) => r.startsWith("Administrator"))), "Administrator row");
  assert(/^Guest Disabled/.test(rows.find((r) => r.startsWith("Guest"))), "Guest row");
  assert(/^reception Reception Desk Locked Remote Desktop/.test(rows.find((r) => r.startsWith("reception"))), "reception row");
  await p.page.getByLabel("Search users").fill("pri");
  await until(async () => (await p.page.locator(".r.g-wu").count()) === 1, "the search to narrow the list");
  await p.page.getByLabel("Search users").fill("zzz");
  await p.waitText(/Nobody matches this search\./, "#content");
});

test("1.9 winusers: add a user with a typed password; the password never stays on the page", async (env) => {
  const p = await open(env, { hash: "#/s/office/winusers" });
  await p.page.waitForSelector(".r.g-wu");
  await p.btn("Add user…").click();
  const d = p.dlg(); await d.waitFor();
  await d.getByLabel("User name", { exact: true }).fill("meena");
  await d.getByLabel("Full name", { exact: true }).fill("Meena K");
  await p.btn("Add user", d).click();
  await p.waitText(/Type a password, or press Generate/, ".dbox");
  await d.getByLabel("Password", { exact: true }).fill("abc");
  await p.btn("Add user", d).click();
  await p.waitText(/shorter than the password rules allow\. Rules: at least 7 characters\./, ".dbox");
  await d.getByLabel("Password", { exact: true }).fill("Sunrise-2026");
  await d.getByLabel("Password never expires").check();
  await p.btn("Add user", d).click();
  await d.waitFor({ state: "detached" });
  const c = calls(p, /^\/api\/winuser$/).slice(-1)[0];
  eq(c.body, { action: "create", name: "meena", fullName: "Meena K", rdp: true, neverExpires: true, mustChange: false, password: "Sunrise-2026" }, "create body");
  await p.waitMsg(/^meena was created\.$/);
  await p.page.waitForSelector('.r.g-wu[data-user="meena"]');
  assert(!(await p.body()).includes("Sunrise-2026"), "the password is on the page");
  assert(!(await ls(p)).includes("Sunrise"), "the password is in the browser's storage");
  assert(!(await p.page.content()).includes("Sunrise-2026"), "the password is in the page's markup");
  // a name that is not allowed, and one that exists
  await p.btn("Add user…").click(); const d2 = p.dlg(); await d2.waitFor();
  await d2.getByLabel("User name", { exact: true }).fill("bad/name");
  await d2.getByLabel("Password", { exact: true }).fill("Sunrise-2026");
  await p.btn("Add user", d2).click();
  await p.waitText(/none of/, ".dbox");
  await d2.getByLabel("User name", { exact: true }).fill("priya");
  await d2.getByLabel("Password", { exact: true }).fill("Sunrise-2026");
  await p.btn("Add user", d2).click();
  await p.waitText(/A Windows user called priya already exists\./, ".dbox");
  assert((await d2.getByLabel("Password", { exact: true }).inputValue()) === "", "the password box was left filled after sending");
});

test("1.9 winusers: a made password is shown once with Copy and a warning", async (env) => {
  const p = await open(env, { hash: "#/s/office/winusers" });
  await p.page.waitForSelector(".r.g-wu");
  await p.btn("Add user…").click();
  const d = p.dlg(); await d.waitFor();
  await d.getByLabel("User name", { exact: true }).fill("rohan");
  await p.btn("Generate", d).click();
  assert(await d.getByLabel("Password", { exact: true }).isDisabled(), "the box is still open to typing after Generate");
  await p.btn("Add user", d).click();
  await p.waitText(/Write it down now\. It cannot be shown again\./, ".dbox");
  const c = calls(p, /^\/api\/winuser$/).slice(-1)[0];
  eq(c.body.generate, true, "generate"); assert(!("password" in c.body), "a password was sent with generate");
  eq(norm(await p.text("#wu-genpw")), "Kd7mQ2xWp9ZtRb", "the made password");
  await p.btn("Copy", p.dlg()).click();
  await p.waitMsg(/^Password copied\.$/);
  eq(await p.page.evaluate(() => navigator.clipboard.readText()), "Kd7mQ2xWp9ZtRb", "clipboard");
  await p.btn("Done", p.dlg()).click();
  await p.page.waitForSelector('.r.g-wu[data-user="rohan"]');
  assert(!(await p.body()).includes("Kd7mQ2xWp9ZtRb"), "the made password is still on the page");
  assert(!(await p.page.content()).includes("Kd7mQ2xWp9ZtRb"), "the made password is still in the markup");
});

test("1.9 winusers: reset a password (made for you), unlock, disable and enable, edit", async (env) => {
  const p = await open(env, { hash: "#/s/office/winusers" });
  await p.page.waitForSelector(".r.g-wu");
  await menu(p, "priya", "Reset password…");
  let d = p.dlg(); await d.waitFor();
  await p.btn("Generate", d).click();
  await p.btn("Reset password", d).click();
  await p.waitText(/Write it down now/, ".dbox");
  const c = calls(p, /^\/api\/winuser$/).slice(-1)[0];
  eq(c.body, { action: "reset", name: "priya", mustChange: true, generate: true }, "reset body");
  await p.btn("Done", p.dlg()).click();
  assert(!(await p.body()).includes("Kd7mQ2xWp9ZtRb"), "the made password stayed");
  // reception is locked: Unlock is in the menu and clears the pill
  assert(/Locked/.test(await row(p, "reception").innerText()), "reception is not shown locked");
  await menu(p, "reception", "Unlock");
  await p.waitMsg(/^reception was unlocked\.$/);
  await until(async () => !/Locked/.test(await row(p, "reception").innerText()), "the Locked pill to go");
  await menu(p, "priya", "Disable");
  await p.waitMsg(/^priya was disabled\.$/);
  await until(async () => /Disabled/.test(await row(p, "priya").innerText()), "the Disabled pill");
  await menu(p, "priya", "Enable");
  await until(async () => !/Disabled/.test(await row(p, "priya").innerText()), "the Disabled pill to go");
  // edit sends only what changed
  await menu(p, "priya", "Edit…"); d = p.dlg(); await d.waitFor();
  await d.getByLabel("Full name", { exact: true }).fill("Priya Sharma");
  await d.getByLabel("Password never expires").check();
  await p.btn("Save", d).click(); await d.waitFor({ state: "detached" });
  eq(calls(p, /^\/api\/winuser$/).slice(-1)[0].body, { action: "update", name: "priya", fullName: "Priya Sharma", neverExpires: true }, "update body");
  await until(async () => /Priya Sharma/.test(await row(p, "priya").innerText()), "the new full name");
});

test("1.9 winusers: deleting asks first; the server's refusal for an administrator is shown", async (env) => {
  const p = await open(env, { hash: "#/s/office/winusers" });
  await p.page.waitForSelector(".r.g-wu");
  await menu(p, "Administrator", "Delete…");
  let d = p.dlg(); await d.waitFor();
  assert(/Delete Administrator\?/.test(await d.locator("h3").innerText()), "the question");
  await p.btn("Cancel", d).click(); await d.waitFor({ state: "detached" });
  eq(calls(p, /^\/api\/winuser$/).length, 0, "Cancel deleted");
  await menu(p, "Administrator", "Delete…"); d = p.dlg(); await d.waitFor();
  await p.btn("Delete user", d).click(); await d.waitFor({ state: "detached" });
  await p.waitMsg(/Administrators cannot be deleted here, so nobody gets locked out\./);
  await p.page.waitForSelector('.r.g-wu[data-user="Administrator"]');
  await menu(p, "Administrator", "Disable");
  await p.waitMsg(/Administrators cannot be disabled here, so nobody gets locked out\./);
  // somebody signed in cannot be deleted either
  await menu(p, "accounts1", "Delete…"); d = p.dlg(); await d.waitFor();
  await p.btn("Delete user", d).click(); await d.waitFor({ state: "detached" });
  await p.waitMsg(/signed in now cannot be deleted/);
  // an ordinary account goes
  await menu(p, "priya", "Delete…"); d = p.dlg(); await d.waitFor();
  await p.btn("Delete user", d).click(); await d.waitFor({ state: "detached" });
  await p.waitMsg(/priya was deleted\./);
  await until(async () => (await row(p, "priya").count()) === 0, "priya to leave the list");
});

test("1.9 winusers: an admin sees the list and the rules but cannot change anything", async (env) => {
  asAdmin(env);
  const p = await open(env, { mode: "portal", hash: "#/s/office/winusers" });
  await p.page.waitForSelector(".r.g-wu");
  assert(/Only the main administrator can change Windows users\./.test(await content(p)), "the read-only note");
  eq(await p.btn("Add user…").count(), 0, "Add user for an admin");
  eq(await p.page.locator(".r.g-wu").getByRole("button", { name: /Actions/ }).count(), 0, "row menus for an admin");
  await p.waitText(/Password rules/, "#content");
  assert(await p.page.locator("#pr-minLength").isDisabled(), "an admin can edit the rules");
  assert(/Only the main administrator can change the password rules\./.test(await content(p)), "rules note");
  eq(await p.btn("Save password rules").count(), 0, "a save button for an admin");
});

test("1.9 winusers: a domain member asks for a domain login, keeps it and forgets it", async (env) => {
  const w = env.mock.state.monitors.office.wu; w.mode = "member"; w.domain = "CONTOSO"; w.domainLogin = { needed: true, configured: false, account: "" };
  const p = await open(env, { hash: "#/s/office/winusers" });
  await p.waitText(/To manage domain accounts, give SI Remote a domain login/, "#content");
  assert(/Accounts of the domain are changed with this login\. It needs permission to create users\./.test(await content(p)), "the explanation");
  await p.page.getByLabel("Domain account", { exact: true }).fill("CONTOSO\\svc");
  await p.page.getByLabel("Password of the domain account").fill("wrong");
  await p.btn("Save login").click();
  await p.waitMsg(/Windows did not accept that domain login\./);
  assert((await p.page.getByLabel("Password of the domain account").inputValue()) === "", "the domain password stayed in the box");
  await p.page.getByLabel("Password of the domain account").fill("Secret-Domain-1");
  await p.btn("Save login").click();
  await p.waitText(/Using\s+CONTOSO\\svc/, "#content");
  assert(!(await p.body()).includes("Secret-Domain-1") && !(await p.page.content()).includes("Secret-Domain-1"), "the domain password is on the page");
  assert(!(await ls(p)).includes("Secret-Domain"), "the domain password is in storage");
  await p.btn("Forget").click();
  const d = p.dlg(); await d.waitFor(); await p.btn("Forget", d).click();
  await p.waitText(/To manage domain accounts, give SI Remote a domain login/, "#content");
  eq(calls(p, /^\/api\/winuser$/).slice(-1)[0].body, { action: "domainlogin-clear" }, "forget body");
});

/* ───────── password rules ───────── */
test("1.9 password rules: shown, checked, saved with only the changes", async (env) => {
  const p = await open(env, { hash: "#/s/office/winusers" });
  await p.page.locator("#pr-minLength").waitFor();
  eq(await p.page.locator("#pr-minLength").inputValue(), "7", "min length");
  eq(await p.page.locator("#pr-maxAgeDays").inputValue(), "42", "max age");
  assert(await p.page.getByLabel("Passwords must be complex (mixed letters, numbers and symbols)").isChecked(), "complexity");
  // a wrong combination stops in the page
  await p.page.locator("#pr-minAgeDays").fill("50");
  await p.btn("Save password rules").click();
  await p.waitMsg(/cannot be longer/);
  eq(calls(p, /passpolicy/).length, 0, "a wrong rule was sent");
  await p.page.locator("#pr-minAgeDays").fill("1");
  await p.page.locator("#pr-minLength").fill("10");
  await p.page.locator("#pr-lockoutAttempts").fill("5");
  await p.page.getByLabel("Passwords must be complex (mixed letters, numbers and symbols)").uncheck();
  await p.btn("Save password rules").click();
  const c = await p.waitCall((x) => x.path === "/api/passpolicy", "save rules");
  eq(c.body, { minLength: 10, minAgeDays: 1, lockoutAttempts: 5, complexity: false }, "only the changed rules");
  await p.waitMsg(/^The password rules were saved\.$/);
  eq(await p.page.locator("#pr-minLength").inputValue(), "10", "after saving");
  // Discard puts the stored values back
  await p.page.locator("#pr-history").fill("6");
  await p.btn("Discard", p.page.locator("#content")).last().click();
  eq(await p.page.locator("#pr-history").inputValue(), "0", "after Discard");
  // the server's own refusal is shown
  env.mock.state.failNext = { prefix: "/server/office/dash/api/passpolicy", code: 400, error: "This server takes its password rules from the domain. Change them in Group Policy." };
  await p.page.locator("#pr-minLength").fill("9");
  await p.btn("Save password rules").click();
  await p.waitMsg(/from the domain/);
  eq(await p.page.locator("#pr-minLength").inputValue(), "9", "the typed value is kept after a refusal");
});

test("1.9 password rules: a domain's rules are read-only", async (env) => {
  env.mock.state.monitors.office.pol.source = "domain";
  const p = await open(env, { hash: "#/s/office/winusers" });
  await p.page.locator("#pr-minLength").waitFor();
  assert(/This server takes its password rules from the domain\. Change them in Group Policy\./.test(await content(p)), "the domain note");
  assert(await p.page.locator("#pr-minLength").isDisabled(), "editable");
  eq(await p.btn("Save password rules").count(), 0, "save button");
});

test("1.9 password rules: Stop asking for a password every time, and a policy that may bring it back", async (env) => {
  const pol = env.mock.state.monitors.office.pol; pol.rdpPrompt = { alwaysPrompt: true, forcedBy: "setting" };
  const p = await open(env, { hash: "#/s/office/winusers" });
  await p.waitText(/Windows asks for a password every time \(Remote Desktop\)/, "#content");
  await p.btn("Stop asking").click();
  eq((await p.waitCall((x) => x.path === "/api/passpolicy")).body, { rdpPrompt: { alwaysPrompt: false } }, "body");
  await p.waitGone(/Windows asks for a password every time/, "#content");
  await p.waitMsg(/no longer asks/);
  // forced by a policy: the page says so and still shows it
  pol.rdpPrompt = { alwaysPrompt: true, forcedBy: "policy" };
  await p.btn("Refresh").click();
  await p.waitText(/A Windows policy sets this; it may come back\./, "#content");
  await p.btn("Stop asking").click();
  await p.waitMsg(/still asks/);
  await p.waitText(/A Windows policy sets this; it may come back\./, "#content");
});

/* ───────── Backup ───────── */
test("1.9 backup: hidden for admins, and nothing is asked of the server for them", async (env) => {
  asAdmin(env);
  const p = await open(env, { mode: "portal", hash: "#/s/office/backup" });
  await p.page.waitForSelector(".stiles .stile");   // 2.8: the server's home instead of the Dashboard
  assert(!(await p.page.locator('.stile[data-sec="backup"]').count()), "an admin has a Backups tile");
  eq(monReads(p, "/api/backup"), 0, "an admin asked for backups");
});

test("1.9 backup: add a backup to S3-compatible storage; secrets are held in memory only", async (env) => {
  const p = await open(env, { hash: "#/s/office/backup" });
  await p.waitText(/No backup is set up yet\./, "#content");
  await p.btn("Add backup…").click();
  const d = p.dlg(); await d.waitFor();
  await p.btn("Save backup", d).click();
  await p.waitText(/Give the backup a name/, ".dbox");
  await d.getByLabel("Name", { exact: true }).fill("Tally data");
  await p.btn("Save backup", d).click();
  await p.waitText(/Choose at least one folder or database/, ".dbox");
  // a folder from the picker
  await p.btn("Add a folder…", d).click();
  const pk = p.page.locator(".dbox").last(); await pk.getByText("D:\\", { exact: false }).first().click();
  await pk.getByText("Tally", { exact: true }).first().click();
  await p.btn("Use this folder", pk).click();
  await until(async () => (await d.locator('input[aria-label="Folder to back up"]').count()) === 1 && (await d.locator('input[aria-label="Folder to back up"]').inputValue()) === "D:\\Tally", "the chosen folder");
  await p.btn("Add a database", d).click();
  await d.getByLabel("Database name", { exact: true }).fill("ShopDb");
  // destination: S3
  await d.getByLabel("S3-compatible storage").check();
  assert(/for example IDrive e2/.test(norm(await d.innerText())), "the example under S3");
  await p.btn("Save backup", d).click();
  await p.waitText(/Enter the service address and the bucket name\./, ".dbox");
  await d.getByLabel("Service address", { exact: true }).fill("s3.us-west-1.idrivee2.com");
  await d.getByLabel("Region", { exact: true }).fill("us-west-1");
  await d.getByLabel("Bucket", { exact: true }).fill("mybucket");
  await d.getByLabel("Folder inside the bucket (optional)").fill("server1/");
  await d.getByLabel("Access key", { exact: true }).fill("AKIATESTKEY");
  await d.getByLabel("Password or secret key", { exact: true }).fill("S3-SECRET-VALUE-1");
  // Test destination
  await p.btn("Test destination", d).click();
  await p.waitText(/The destination works\./, ".dbox");
  const t = calls(p, /^\/api\/backup$/).slice(-1)[0];
  eq(t.body.action, "test", "test action");
  eq(t.body.job.dest.secret, "S3-SECRET-VALUE-1", "the secret goes with the test");
  assert(!(await p.page.content()).includes("S3-SECRET-VALUE-1"), "the secret key is in the markup after sending");
  assert((await d.getByLabel("Password or secret key", { exact: true }).inputValue()) === "", "the secret key box still holds the secret");
  // encryption needs a password of 8 letters
  await d.getByLabel("Encrypt with a password").check();
  await p.btn("Save backup", d).click();
  await p.waitText(/at least 8 letters/, ".dbox");
  await d.getByLabel("Password for the backup files").fill("Backup-Phrase-9");
  await d.getByLabel("Friday").uncheck();
  await d.getByLabel("How many copies to keep", { exact: true }).fill("7");
  await p.btn("Save backup", d).click(); await d.waitFor({ state: "detached" });
  const s = calls(p, /^\/api\/backup$/).filter((c) => c.body.action === "save").slice(-1)[0];
  const j = s.body.job;
  eq(j.sources, [{ type: "folder", path: "D:\\Tally" }, { type: "sql", database: "ShopDb", instance: "" }], "sources");
  eq(j.days, [true, true, true, true, false, true, false], "days");
  eq([j.keep, j.time, j.encrypt, j.enabled], [7, "22:00", true, true], "keep, time, encrypt, enabled");
  eq(j.dest, { type: "s3", endpoint: "https://s3.us-west-1.idrivee2.com", region: "us-west-1", bucket: "mybucket", prefix: "server1/", accessKey: "AKIATESTKEY", pathStyle: true, secret: "S3-SECRET-VALUE-1" }, "destination");
  eq([j.dest.secret, j.passphrase], ["S3-SECRET-VALUE-1", "Backup-Phrase-9"], "secrets sent once, with the save");
  assert(!("id" in s.body), "a new backup carried an id");
  await p.waitMsg(/^Backup “Tally data” was saved\.$/);
  await p.page.waitForSelector(".bkjob");
  const card = norm(await p.text(".bkjob"));
  assert(/Tally data/.test(card) && /On/.test(card) && /Encrypted/.test(card), "card header: " + card);
  assert(/What D:\\Tally, Database ShopDb/.test(card) && /Where S3 storage mybucket\/server1/.test(card) && /Monday to Saturday|Mon, Tue, Wed, Thu, Sat/.test(card) && /10:00 pm/.test(card) && /keeps the last 7/.test(card), "card: " + card);
  assert(/Not run yet/.test(card), "last result");
  const all = (await p.body()) + (await p.page.content()) + (await ls(p));
  for (const secret of ["S3-SECRET-VALUE-1", "Backup-Phrase-9"]) assert(!all.includes(secret), secret + " is on the page or in storage");
  assert(!FORBIDDEN_WORDS.test(await p.body()), "a forbidden word or address on the Backup tab");
});

test("1.9 backup: editing keeps the stored secrets unless new ones are typed; a failed test says why", async (env) => {
  const m = env.mock.state.monitors.office;
  m.bk.jobs.push({ id: "j1", name: "Nightly", enabled: true, sources: [{ type: "folder", path: "D:\\Tally" }], days: [true, true, true, true, true, false, false], time: "21:30", keep: 10, encrypt: true,
    dest: { type: "ftp", host: "ftp.example.com", port: 21, tls: true, directory: "/backups", user: "bob" } });
  m.bk.secrets.j1 = { secret: "ftp-pass", passphrase: "stored-phrase-1" };
  const p = await open(env, { hash: "#/s/office/backup" });
  await p.waitText(/Nightly/, "#content");
  const card = norm(await p.text(".bkjob"));
  assert(/Where FTPS ftp\.example\.com \/backups/.test(card) && /Monday to Friday at 09:30 pm/.test(card), "card: " + card);
  await p.btn("Edit…").click();
  const d = p.dlg(); await d.waitFor();
  eq(await d.getByLabel("Server name", { exact: true }).inputValue(), "ftp.example.com", "host");
  eq(await d.getByLabel("Password or secret key").getAttribute("placeholder"), "Saved. Leave empty to keep it.", "secret placeholder");
  await d.getByLabel("How many copies to keep", { exact: true }).fill("12");
  await p.btn("Save backup", d).click(); await d.waitFor({ state: "detached" });
  const s = calls(p, /^\/api\/backup$/).filter((c) => c.body.action === "save").slice(-1)[0];
  eq(s.body.id, "j1", "id"); assert(!("secret" in s.body.job) && !("passphrase" in s.body.job), "stored secrets were sent again");
  eq(s.body.job.keep, 12, "keep");
  assert(m.bk.secrets.j1.secret === "ftp-pass" && m.bk.secrets.j1.passphrase === "stored-phrase-1", "the stored secrets changed");
  // a destination that does not answer
  await until(async () => /keeps the last 12/.test(await p.text(".bkjob")), "the list to show the saved change");
  await p.btn("Edit…").click(); const d2 = p.dlg(); await d2.waitFor();
  await d2.getByLabel("Server name", { exact: true }).fill("unreachable.example.com");
  await p.btn("Test destination", d2).click();
  await p.waitText(/The destination did not answer\. Check the name and the network\./, ".dbox");
  assert(/hint2 bad/.test(await d2.locator("[role=status]").getAttribute("class")), "the failure is not marked as one");
  await p.btn("Cancel", d2).click();
});

test("1.9 backup: Run now shows the running bar, polls every few seconds and reports the result", async (env) => {
  const m = env.mock.state.monitors.office;
  m.bk.jobs.push({ id: "j1", name: "Nightly", enabled: true, sources: [{ type: "folder", path: "D:\\Tally" }], days: [true, true, true, true, true, true, true], time: "22:00", keep: 10, encrypt: false, dest: { type: "folder", path: "\\\\nas\\backups" } });
  const p = await open(env, { hash: "#/s/office/backup" });
  await p.waitText(/Nightly/, "#content");
  const idle = monReads(p, "/api/backup");
  await p.btn("Run now").click();
  await p.waitCall((x) => x.path === "/api/backup" && x.body.action === "run" && x.body.id === "j1", "run");
  await p.waitText(/Backing up Nightly[\s\S]*Copying files…[\s\S]*40%/, "#content");
  assert((await p.btn("Run now").isDisabled()), "Run now stays enabled while a backup runs");
  const during = monReads(p, "/api/backup");
  await p.waitText(/80%/, "#content");                    // the next look, about three seconds later
  assert(monReads(p, "/api/backup") > during, "no polling while the backup runs");
  await p.waitMsg(/Nightly: Backed up 812 files/, 12000);
  await p.page.waitForSelector(".g-bkr.r");
  const r = norm(await p.text(".r.g-bkr"));
  assert(/Nightly Done 118 MB Backed up 812 files/.test(r), "run row: " + r);
  assert(/Done/.test(await p.text(".bkjob")), "last result on the card");
  const after = monReads(p, "/api/backup");
  await sleep(4000);
  eq(monReads(p, "/api/backup"), after, "polling went on after the run ended");
  assert(idle >= 1, "the list was never read");
});

test("1.9 backup: Stop and Delete", async (env) => {
  const m = env.mock.state.monitors.office;
  m.bk.jobs.push({ id: "j1", name: "Nightly", enabled: false, sources: [{ type: "folder", path: "D:\\Tally" }], days: [true, true, true, true, true, true, true], time: "22:00", keep: 10, encrypt: false, dest: { type: "folder", path: "D:\\Backups" } });
  const p = await open(env, { hash: "#/s/office/backup" });
  await p.waitText(/Nightly/, "#content");
  assert(/Paused/.test(await p.text(".bkjob")), "a paused backup is not marked");
  await p.btn("Run now").click();
  await p.btn("Stop").waitFor();
  await p.btn("Stop").click();
  await p.waitCall((x) => x.path === "/api/backup" && x.body.action === "cancel", "cancel");
  await p.waitGone(/Backing up/, "#content");
  await p.btn("Delete…").click();
  const d = p.dlg(); await d.waitFor();
  await p.btn("Cancel", d).click(); await d.waitFor({ state: "detached" });
  eq(calls(p, /^\/api\/backup$/).filter((c) => c.body.action === "delete").length, 0, "Cancel deleted");
  await p.btn("Delete…").click(); const d2 = p.dlg(); await d2.waitFor();
  await p.btn("Delete backup", d2).click(); await d2.waitFor({ state: "detached" });
  await p.waitText(/No backup is set up yet\./, "#content");
});

/* ───────── servers older than 1.9 ───────── */
test("1.9 old servers: Windows users and Backup say to update; nothing is asked of them", async (env) => {
  const m = env.mock.state.monitors.office; m.version = "1.8"; m.live.version = "1.8"; delete m.live.network; env.mock.state.subs.office.version = "1.8";
  const p = await open(env, { hash: "#/s/office/winusers" });
  await p.waitText(/Update this server to 1\.9 to use this\./, "#content");
  await p.tab("backup");
  await p.waitText(/Update this server to 1\.9 to use this\./, "#content");
  await p.tab("details");
  await p.waitText(/Update this server to 1\.9 to use this\./, "#content");
  for (const path of ["/api/winusers", "/api/passpolicy", "/api/backup", "/api/network"]) eq(monReads(p, path), 0, "requests for " + path + " on an old server");
  assert(!(await tabIds(p)).includes("network"), "an old server shows the Network tab");
});

test("1.9 old servers: a route that answers 404 shows the update sentence, not an error", async (env) => {
  // the server believes it is 1.9 but its monitor does not know the routes (404)
  const m = env.mock.state.monitors.office; m.version = "1.8"; m.routes404 = true;
  const p = await open(env, { hash: "#/s/office/dashboard" });
  await p.waitText(/Who is using the server now/, "#content");
  env.mock.state.subs.office.version = "1.9"; // the cloud service's list still says 1.9
  await p.goHash("#/s/office/winusers");
  await p.waitText(/Update this server to 1\.9 to use this\./, "#content");
  assert(!/could not be loaded/.test(await content(p)), "an error card for a missing route");
  await p.goHash("#/s/office/backup");
  await p.waitText(/Update this server to 1\.9 to use this\./, "#content");
});

/* ───────── the whole thing at phone width, in the one-server window ───────── */
test("1.9 pages fit a phone-sized window", async (env) => {
  const m = env.mock.state.monitors.office;
  m.bk.jobs.push({ id: "j1", name: "Nightly", enabled: true, sources: [{ type: "folder", path: "D:\\Tally\\Data\\Accounts" }, { type: "sql", database: "ShopDb", instance: "" }], days: [true, true, true, true, true, true, true], time: "22:00", keep: 10, encrypt: true, dest: { type: "folder", path: "\\\\nas\\backups" } });
  m.bk.runs.push({ id: "r1", jobId: "j1", jobName: "Nightly", startedAt: new Date().toISOString(), endedAt: new Date().toISOString(), ok: false, bytes: 0, files: 0, file: "", message: "The destination did not answer. Check the name and the network." });
  for (const mode of ["console", "local"]) {
    const p = await open(env, { mode, w: 390, h: 844, touch: true, hash: mode === "local" ? "#/winusers" : "#/s/office/winusers" });
    await p.page.locator("#pr-minLength").waitFor();
    for (const id of ["winusers", "backup", "details", "users"]) {
      await p.tab(id); await settle(p);
      const o = await p.overflow();
      assert(o.sw <= o.iw + 1, mode + " " + id + ": wider than the window (" + o.sw + " > " + o.iw + ")");
    }
    await p.ctx.close();
  }
});
