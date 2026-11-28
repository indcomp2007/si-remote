// Client key, Admins, Details, Activity, and the Console (all servers, approvals, devices, activity log).
import { test, open, until, sleep, assert, eq, FORBIDDEN_WORDS } from "./harness.mjs";

const norm = (s) => String(s).replace(/\s+/g, " ").trim();
const calls = (p, re) => p.calls().filter((c) => re.test(c.path));
const lines = (p, sel) => p.page.locator(sel).evaluateAll((els) => els.map((e) => e.innerText.replace(/\s+/g, " ").trim()));

/* ───────── client key ───────── */
test("key: the key is shown, copied, e-mailed and replaced", async (env) => {
  const p = await open(env, { hash: "#/s/office/key" });
  await p.waitText(/Key for Office_Srever/, "#content");
  eq(norm(await p.text("#keytext")), "SIR-6F2A-91C4-77B0-E1D3-5A88", "the key");
  await p.btn("Copy key").click();
  await p.waitMsg(/^Key copied\.$/);
  eq(await p.page.evaluate(() => navigator.clipboard.readText()), "SIR-6F2A-91C4-77B0-E1D3-5A88", "clipboard");
  await p.btn("E-mail it to me").click();
  await p.waitMsg(/^The key was e-mailed to .+@.+\.\w+\.$/);
  eq(calls(p, /key\/email/).length, 1, "e-mail requests");
  // Replace asks first
  await p.btn("Replace key…").click();
  let d = p.dlg(); await d.waitFor();
  eq(norm(await d.locator("h3").innerText()), "Replace the client key?", "question");
  await p.btn("Cancel", d).click(); await d.waitFor({ state: "detached" });
  eq(calls(p, /key\/rotate/).length, 0, "Cancel replaced the key");
  await p.btn("Replace key…").click(); d = p.dlg(); await d.waitFor();
  await p.btn("Replace key", d).click(); await d.waitFor({ state: "detached" });
  await p.waitMsg(/^New key created\. Give it to users who still need to set up a PC\.$/);
  await until(async () => norm(await p.text("#keytext")) === "SIR-NEW1-NEW2-NEW3-NEW4-NEW5", "the new key to be shown");
});

test("key: a failure is shown and the old key stays; version 1 servers have no key", async (env) => {
  const p = await open(env, { hash: "#/s/office/key" });
  await p.waitText(/Key for Office_Srever/, "#content");
  env.mock.state.failNext = { prefix: "/server/office/key/rotate", code: 500, error: "The key could not be replaced. Try again." };
  await p.btn("Replace key…").click();
  const d = p.dlg(); await d.waitFor();
  await p.btn("Replace key", d).click(); await d.waitFor({ state: "detached" });
  await p.waitMsg(/The key could not be replaced\. Try again\./);
  eq(norm(await p.text("#keytext")), "SIR-6F2A-91C4-77B0-E1D3-5A88", "the key after a failure");
  await p.goHash("#/s/v1/key");
  await p.waitText(/set up with version 1 and uses one shared key/, "#content");
  assert((await p.btn("Copy key").count()) === 0, "a copy button for a key that is not stored");
});

/* ───────── admins ───────── */
test("admins: the list, adding with and without the e-mail, a mail that fails", async (env) => {
  const p = await open(env, { hash: "#/s/office/admins" });
  await p.waitText(/Admins of Office_Srever/, "#content");
  const rows = await lines(p, ".r.g-adm");
  eq(rows.length, 2, "admin rows");
  assert(/^manager@solutioninfotech\.in added .+ by .+ Remove$/.test(rows[0]), "row: " + rows[0]);
  assert(/Super-admins \(.+\) can always do everything\./.test(await p.text("#content")), "super-admin sentence");
  // typing something that is not an address is stopped by the page's own form check
  await p.page.getByLabel("E-mail address of the new admin").fill("not-an-address");
  await p.btn("Add admin").click();
  await sleep(300);
  eq(calls(p, /\/admins/).length, 0, "an invalid address was sent");
  // a good one, with the mail
  await p.page.getByLabel("E-mail address of the new admin").fill("New.Person@solutioninfotech.in");
  await p.btn("Add admin").click();
  await p.waitMsg(/^New\.Person@solutioninfotech\.in is now an admin of Office_Srever\.$/);
  eq(calls(p, /\/admins$/).map((c) => c.body), [{ email: "New.Person@solutioninfotech.in", sendKey: true }], "request");
  await until(async () => (await p.page.locator(".r.g-adm").count()) === 3, "three admins");
  eq(await p.page.getByLabel("E-mail address of the new admin").inputValue(), "", "the box is emptied");
  // without the mail, and the mail failing
  await p.page.getByLabel("E-mail them how to sign in, and the client key").uncheck();
  await p.page.getByLabel("E-mail address of the new admin").fill("quiet@solutioninfotech.in");
  await p.btn("Add admin").click();
  await p.waitMsg(/^quiet@solutioninfotech\.in is now an admin/);
  eq(calls(p, /\/admins$/).slice(-1)[0].body, { email: "quiet@solutioninfotech.in", sendKey: false }, "request without the mail");
  await p.page.getByLabel("E-mail them how to sign in, and the client key").check();
  env.mock.mailFails = true;
  await p.page.getByLabel("E-mail address of the new admin").fill("lost@solutioninfotech.in");
  await p.btn("Add admin").click();
  await p.waitMsg(/lost@solutioninfotech\.in is now an admin of Office_Srever, but the e-mail could not be sent\. Tell them yourself to open SI Remote and choose Admin\./);
  // the list on the console also follows
  eq(await p.text(".ph2 .pill"), "5", "number of admins");
});

test("admins: removing one asks first", async (env) => {
  const p = await open(env, { hash: "#/s/office/admins" });
  await p.waitText(/Admins of Office_Srever/, "#content");
  await p.btn("Remove", p.page.locator(".r.g-adm", { hasText: "it@solutioninfotech.in" })).click();
  let d = p.dlg(); await d.waitFor();
  eq(norm(await d.locator("h3").innerText()), "Remove it@solutioninfotech.in?", "question");
  await p.btn("Cancel", d).click(); await d.waitFor({ state: "detached" });
  eq(p.calls().filter((c) => c.method === "DELETE").length, 0, "Cancel removed the admin");
  await p.btn("Remove", p.page.locator(".r.g-adm", { hasText: "it@solutioninfotech.in" })).click();
  d = p.dlg(); await d.waitFor();
  await p.btn("Remove", d).click(); await d.waitFor({ state: "detached" });
  await p.waitMsg(/^Admin removed\.$/);
  eq(p.calls().filter((c) => c.method === "DELETE").map((c) => c.path), ["/server/office/admins/it%40solutioninfotech.in"], "request");
  await until(async () => (await p.page.locator(".r.g-adm").count()) === 1, "one admin left");
});

test("admins: a server with no admins says so", async (env) => {
  const p = await open(env, { hash: "#/s/tally/admins" });
  await p.waitText(/No admins yet\. Only super-admins can manage this server\./, "#content");
});

/* ───────── details ───────── */
test("details: the facts, SI Remote's own use, disks; the address only for a super-admin in the browser", async (env) => {
  const p = await open(env, { hash: "#/s/office/details" });
  await p.waitText(/SI Remote's own use/i, "#content");
  const t = norm(await p.text("#content"));
  for (const x of ["Server name Office_Srever", "Computer OFFICE-SRV", "SI Remote version 2.3", "Domain SOLUTIONINFO", "PCs set up 5 · 1 blocked", "Admins 2", "Usage monitor 0.6% of one core · 74 MB", "Link service", "Connection service", "Total", "Disks"]) assert(t.includes(x), "Details lack “" + x + "”: " + t.slice(0, 900));
  assert(/Remote Desktop address office\.example-rdp\.test/.test(t) && /Public address at setup 203\.0\.113\.10/.test(t) && /Remote Desktop port 3389/.test(t), "address facts for a super-admin in the browser");
  assert(!/tunnel|cloudflare/i.test(t), "a provider word on the page");
  // the same page inside an app shows no address
  const q = await open(env, { mode: "portal", hash: "#/s/office/details", host: "windows" });
  await q.waitText(/SI Remote's own use/i, "#content");
  const u = norm(await q.text("#content"));
  assert(!/Remote Desktop address|Public address at setup|Remote Desktop port|203\.0\.113\.10|example-rdp/.test(u), "an address is shown inside the app: " + u.slice(0, 600));
});

test("details: rename a server", async (env) => {
  const p = await open(env, { hash: "#/s/office/details" });
  await p.waitText(/SI Remote's own use/i, "#content");
  await p.btn("Rename…").click();
  let d = p.dlg(); await d.waitFor();
  eq(await d.getByLabel("New name for this server").inputValue(), "Office_Srever", "current name");
  await p.btn("Cancel", d).click(); await d.waitFor({ state: "detached" });
  eq(calls(p, /\/label/).length, 0, "Cancel renamed");
  await p.btn("Rename…").click(); d = p.dlg(); await d.waitFor();
  await d.getByLabel("New name for this server").fill("   ");
  await p.btn("Rename", d).click();
  await p.waitText(/Enter a name\./, ".dbox");
  await d.getByLabel("New name for this server").fill("Main Office");
  await p.btn("Rename", d).click(); await d.waitFor({ state: "detached" });
  await p.waitMsg(/^Renamed\.$/);
  eq(calls(p, /\/label/).map((c) => c.body), [{ label: "Main Office" }], "request");
  await until(async () => /Main Office/.test(await p.text(".top")) && /Server name Main Office/.test(norm(await p.text("#content"))), "the new name in the header and in the facts");
  assert(/Main Office/.test(await p.text(".llist")), "the server list follows");
});

test("details: removing a server needs its name typed; leftovers are listed without addresses or provider names", async (env) => {
  env.mock.state.deleteProblems = ["A record for office at https://api.example.test/zones/1 could not be deleted", "Tunnel 5f2 is still registered at 203.0.113.9"];
  const p = await open(env, { mode: "portal", hash: "#/s/office/details", host: "windows" });
  await p.waitText(/Remove this server/, "#content");
  await p.btn("Remove server…").click();
  const d = p.dlg(); await d.waitFor();
  assert(await p.btn("Remove server", d).isDisabled(), "Remove server is usable with nothing typed");
  await d.getByLabel("Type the server name to confirm").fill("Office");
  await p.btn("Remove server", d).click();
  await p.waitText(/That does not match\. Type Office_Srever exactly as shown\./, ".dbox");
  eq(calls(p, /\/delete$/).length, 0, "a wrong name removed the server");
  await d.getByLabel("Type the server name to confirm").fill("office_srever");
  await p.btn("Remove server", d).click(); await d.waitFor({ state: "detached" });
  eq(calls(p, /\/delete$/).map((c) => c.body), [{ confirm: "office" }], "request");
  const m = await p.waitMsg(/^Server removed, but some items need manual cleanup: /);
  assert(!/https?:|example\.test|203\.0\.113|tunnel/i.test(m), "the cleanup message shows an address or a provider word: " + m);
  assert(/\(address hidden\)/.test(m) && /link 5f2/.test(m), "cleanup wording: " + m);
  await until(async () => !/Office_Srever/.test(await p.text(".llist")), "the server to leave the list");
  await until(async () => !/\/s\/office\//.test(await p.page.evaluate(() => location.hash)), "the route to leave the removed server");
});

/* ───────── activity ───────── */
test("activity: the last changes on a server; addresses only in the browser console", async (env) => {
  const p = await open(env, { hash: "#/s/office/activity" });
  await p.waitText(/The last 100 changes on this server/, "#content");
  const rows = await lines(p, ".r.g-act");
  eq(rows.length, 3, "rows");
  assert(/PC blocked BLOCKED-PC · blocked/.test(rows[0]) && /PC enrolled TALLY-PC · tally1 · 203\.0\.113\.77/.test(rows[1]), "first rows: " + rows.slice(0, 2).join(" | "));
  assert(/Alert e-mailed Remote Desktop is open to the internet · see https:\/\/x\.example-rdp\.test\/ for more/.test(rows[2]), "console shows the address text of a super-admin: " + rows[2]);
  // in an app the same line is hidden
  const q = await open(env, { mode: "portal", hash: "#/s/office/activity", host: "phone" });
  await q.waitText(/The last 100 changes on this server/, "#content");
  const r2 = await lines(q, ".r.g-act");
  assert(r2.length === 3 && !/https?:|example-rdp|203\.0\.113/.test(r2.join(" ")), "an address is shown inside the app: " + r2.join(" | "));
  assert(/\(address hidden\)/.test(r2[2]) && /PC enrolled TALLY-PC · tally1 · \(address hidden\)/.test(r2[1]), "hidden wording: " + r2.slice(1).join(" | "));
  // a server with no history
  await q.goHash("#/s/tally/activity");
  await q.waitText(/Nothing yet\./, "#content");
});

/* ───────── console ───────── */
test("console: all servers, with who is waiting and what failed", async (env) => {
  const p = await open(env, { hash: "#/console" });
  await p.waitText(/All servers/, ".cwrap");
  assert(/4 servers\s+·\s+3 online now/.test(await p.text(".cwrap .sub")), "summary: " + await p.text(".cwrap .sub"));
  const rows = await lines(p, ".r.g-con");
  eq(rows.length, 4, "server rows");
  // 2.6: the table is grouped by client (Branch & Sons, Office Traders, then the servers without one), so the rows are found by name
  eq(rows.find((r) => /Office_Srever/.test(r)), "Online Office_Srever OFFICE-SRV · office.example-rdp.test Office Traders Direct 4 12% 41% 63% 4 (1 blocked) 2 in 12 days Open", "the office row");   // 2.5: Client and Renews columns
  eq(rows.find((r) => /Tally-SolutionInfotech_Personal/.test(r)), "Online Tally-SolutionInfotech_Personal TALLY-SRV · tally.example-rdp.test — Hosted 0 3% 22% 48% 1 0 overdue 3 days Open", "the tally row");
  assert(/needs the 1\.6 update/.test(rows.find((r) => /Old_Branch/.test(r))), "the old server is marked");
  const old = rows.find((r) => /Very_Old/.test(r)); assert(/Old version/.test(old) && /—/.test(old), "version 1 row: " + old);
  // approvals and failed setups
  const pend = norm(await p.text(".card:has-text('Waiting for approval')"));
  assert(/Branch-Server BRANCH-SRV2 asked 12 minutes ago Review/.test(pend), "waiting: " + pend);
  const setup = norm(await p.text(".card:has-text('Unfinished setups')"));
  assert(/Half_Server HALF-SRV · REQ-ZZ99YY Failed/.test(setup) && /Discard$/.test(setup), "setup row: " + setup);
  assert(!/tunnel/i.test(setup), "the word tunnel is shown: " + setup);
  // "Open" leads to the server's Dashboard
  await p.btn("Open", p.page.locator(".r.g-con", { hasText: "Old_Branch" })).click();
  await p.page.waitForSelector('.tab.on[data-tab="dashboard"]');
  eq(await p.page.evaluate(() => location.hash), "#/s/branch/dashboard", "hash");
  await p.btn("Console").click();
  await p.waitText(/All servers/, ".cwrap");
  await p.btn("Back to servers").click();
  await p.page.waitForSelector(".tab.on");
  assert(/^#\/s\/branch\//.test(await p.page.evaluate(() => location.hash)), "Back to servers returns to the server that was open");
});

test("console: a failed setup, inside an app, shows no address and no provider word", async (env) => {
  const p = await open(env, { mode: "portal", hash: "#/console", host: "windows" });
  await p.waitText(/Unfinished setups/, ".cwrap");
  const setup = norm(await p.text(".card:has-text('Unfinished setups')"));
  assert(!FORBIDDEN_WORDS.test(setup) && !/api\.example\.test/.test(setup), "forbidden words in the setup row: " + setup);
  assert(/\(address hidden\)/.test(setup), "address replaced: " + setup);
  await p.btn("Discard").click();
  const d = p.dlg(); await d.waitFor();
  eq(norm(await d.locator("h3").innerText()), "Discard Half_Server?", "question");
  await p.btn("Cancel", d).click(); await d.waitFor({ state: "detached" });
  eq(calls(p, /discard/).length, 0, "Cancel discarded");
  await p.btn("Discard").click();
  const d2 = p.dlg(); await d2.waitFor();
  await p.btn("Discard", d2).click(); await d2.waitFor({ state: "detached" });
  await p.waitMsg(/^Discarded\. You can run the setup on that server again\.$/);
  eq(calls(p, /\/setups\/REQ-ZZ99YY\/discard$/).length, 1, "discard request");
  await until(async () => !/Unfinished setups/.test(await p.text(".cwrap")), "the card to go");
});

test("console: approve a new server with the code from its screen", async (env) => {
  const p = await open(env, { hash: "#/console" });
  await p.waitText(/Waiting for approval/, ".cwrap");
  await p.btn("Review").click();
  const d = p.dlg(); await d.waitFor();
  eq(norm(await d.locator("h3").innerText()), "Approve Branch-Server?", "title");
  const facts = norm(await d.locator("dl").innerText());
  for (const x of ["Request REQ-AB12CD", "Server name Branch-Server", "Computer BRANCH-SRV2", "Usage monitor Yes", "Requested address name branch2", "Public address 203.0.113.99", "Remote Desktop port 3389"]) assert(facts.includes(x), "the request lacks “" + x + "”: " + facts);
  assert(/5 attempts left\./.test(await d.innerText()), "attempts");
  await p.btn("Approve and create the connection", d).click();
  await p.waitText(/Type the code shown on the server\./, ".dbox");
  await d.getByLabel("Code shown on the server").fill("000 000");
  await p.btn("Approve and create the connection", d).click();
  await p.waitText(/That code does not match the one on the server screen\./, ".dbox");
  await p.waitText(/4 attempts left\./, ".dbox");
  eq(calls(p, /\/approve\//).filter((c) => c.body && c.body.action === "approve").length, 1, "wrong code requests");
  await d.getByLabel("Code shown on the server").fill("123 456");
  await p.btn("Approve and create the connection", d).click(); await d.waitFor({ state: "detached" });
  await p.waitMsg(/^Approved\. The connection was created; the server is installing now\.$/);
  const today = (() => { const d = new Date(); return d.getFullYear() + "-" + String(d.getMonth() + 1).padStart(2, "0") + "-" + String(d.getDate()).padStart(2, "0"); })();
  eq(calls(p, /\/approve\//).slice(-1)[0].body, { action: "approve", code: "123 456", serviceStart: today, billingMonths: 12 }, "request");   // 2.5: the account fields' defaults travel with the code
  await until(async () => !/Waiting for approval/.test(await p.text(".cwrap")), "the approval card to go");
});

test("console: reject a request; the code is never asked for", async (env) => {
  const p = await open(env, { hash: "#/console" });
  await p.waitText(/Waiting for approval/, ".cwrap");
  await p.btn("Review").click();
  const d = p.dlg(); await d.waitFor();
  await p.btn("Reject", d).click();
  const c = p.dlg().last(); await c.waitFor();
  eq(norm(await c.locator("h3").innerText()), "Reject this request?", "question");
  await p.btn("Cancel", c).click();
  await sleep(200);
  eq(calls(p, /\/approve\//).length, 0, "Cancel rejected the request");
  await p.btn("Reject", d).click();
  await p.btn("Reject", p.dlg().last()).click();
  await p.waitMsg(/^Request rejected\. Nothing was created\.$/);
  eq(calls(p, /\/approve\//).map((c) => c.body), [{ action: "reject", code: "" }], "request");
  await until(async () => !/Waiting for approval/.test(await p.text(".cwrap")), "the approval card to go");
});

test("console: a request that expired meanwhile says so", async (env) => {
  const p = await open(env, { hash: "#/console" });
  await p.waitText(/Waiting for approval/, ".cwrap");
  env.mock.state.pending = [];                    // the server's request ran out while the page was open
  await p.btn("Review").click();
  await p.waitMsg(/That request has expired\./);
});

test("console: import old servers", async (env) => {
  const p = await open(env, { hash: "#/console" });
  await p.waitText(/All servers/, ".cwrap");
  await p.btn("Import old servers").click();
  await p.waitMsg(/^1 old server was added\.$/);
  eq(calls(p, /import-legacy/).length, 1, "request");
});

test("console: pair a device, see the devices, remove one", async (env) => {
  const p = await open(env, { hash: "#/console/devices" });
  await p.waitText(/Pair a new device/, ".cwrap");
  await p.waitText(/All paired devices/, ".cwrap");
  await p.btn("Make a pairing code").click();
  await until(async () => (await p.page.locator(".pairbox").count()) === 1, "the code");
  eq(norm(await p.text(".pairbox")), "K7QX-29MD", "code");
  assert(/For .+@.+ · expires in 1[45]:\d\d · works once/.test(norm(await p.text("#con-pair"))), "code text: " + await p.text("#con-pair"));
  eq(calls(p, /pair\/new/).slice(-1)[0].body, { email: "" }, "request for myself");
  await p.page.getByLabel("E-mail of the admin the code is for").fill("manager@solutioninfotech.in");
  await p.btn("Make a pairing code").click();
  await until(async () => /For manager@solutioninfotech\.in/.test(await p.text("#con-pair")), "the code for the other admin");
  eq(calls(p, /pair\/new/).slice(-1)[0].body, { email: "manager@solutioninfotech.in" }, "request for another admin");
  // the list
  const rows = await lines(p, ".r.g-dev2");
  eq(rows.length, 2, "devices");
  assert(/Karan's phone Android/.test(rows[0]) && /Manager PC Windows manager@solutioninfotech\.in/.test(rows[1]), "devices: " + rows.join(" | "));
  await p.btn("Remove", p.page.locator(".r.g-dev2", { hasText: "Manager PC" })).click();
  let d = p.dlg(); await d.waitFor();
  eq(norm(await d.locator("h3").innerText()), "Remove Manager PC?", "question");
  await p.btn("Cancel", d).click(); await d.waitFor({ state: "detached" });
  eq(calls(p, /revoke/).length, 0, "Cancel removed the device");
  await p.btn("Remove", p.page.locator(".r.g-dev2", { hasText: "Manager PC" })).click();
  d = p.dlg(); await d.waitFor();
  await p.btn("Remove", d).click(); await d.waitFor({ state: "detached" });
  await p.waitMsg(/^Device removed\.$/);
  await until(async () => (await p.page.locator(".r.g-dev2").count()) === 1, "one device left");
});

test("console: the pairing code runs out after 15 minutes", async (env) => {
  const p = await open(env, { hash: "#/console/devices", clock: true });
  await p.waitText(/Pair a new device/, ".cwrap");
  await p.btn("Make a pairing code").click();
  await until(async () => (await p.page.locator(".pairbox").count()) === 1, "the code");
  await p.page.clock.runFor(14 * 60000);
  await sleep(300);
  assert(/expires in [01]:\d\d/.test(await p.text("#con-pair")), "the countdown does not run: " + await p.text("#con-pair"));
  await p.page.clock.runFor(61000);
  await p.waitText(/That code has expired\. Make a new one\./, ".cwrap");
  assert((await p.page.locator(".pairbox").count()) === 0, "an expired code is still shown");
});

test("console: unpairing the device in use signs the app out", async (env) => {
  env.mock.state.devices[0].current = true;
  const p = await open(env, { mode: "portal", hash: "#/console/devices", host: "phone" });
  await p.waitText(/All paired devices/, ".cwrap");
  await p.btn("Unpair").click();
  const d = p.dlg(); await d.waitFor();
  eq(norm(await d.locator("h3").innerText()), "Unpair this device?", "question");
  await p.btn("Unpair", d).click(); await d.waitFor({ state: "detached" });
  await p.waitText(/Unpaired[\s\S]*You can close this window\./, "body");
  const posts = await p.page.evaluate(() => window.__posts);
  assert(posts.some((m) => m && m.type === "signout"), "the app was not told to sign out: " + JSON.stringify(posts));
});

test("console: the activity log of all servers, for super-admins only", async (env) => {
  const p = await open(env, { hash: "#/console/activity" });
  await p.waitText(/The last 300 actions across all servers\./, ".cwrap");
  const rows = await lines(p, ".r.g-act2");
  eq(rows.length, 2, "rows");
  assert(/PC blocked BLOCKED-PC · blocked/.test(rows[0]) && /Office_Srever/.test(rows[0]), "row 1: " + rows[0]);
  assert(/Pairing code made for manager@solutioninfotech\.in/.test(rows[1]) && /—/.test(rows[1]), "row 2: " + rows[1]);
  // a normal admin has neither the log nor the buttons for it
  env.mock.state.me = { email: "manager@solutioninfotech.in", role: "admin", superAdmins: [env.mock.state.me.email], via: "link", version: "1.6", features: { usb: true, network: true }, device: null };
  env.mock.state.assigned = ["office"];
  const q = await open(env, { mode: "portal", hash: "#/console/activity" });
  await q.waitText(/Your servers/, ".cwrap");
  assert((await q.btn("Activity log").count()) === 0, "a normal admin sees the activity log button");
  assert(!env.mock.state.calls.some((c) => c.path === "/audit") && !env.mock.state.reads.some((r) => r.path === "/audit"), "a normal admin asked for the log");
});

test("console: a phone-sized window fits", async (env) => {
  for (const hash of ["#/console", "#/console/devices", "#/console/activity", "#/s/office/key", "#/s/office/admins", "#/s/office/activity", "#/s/office/details"]) {
    const p = await open(env, { hash, w: 390, h: 844, touch: true });
    await sleep(700);
    const o = await p.overflow();
    assert(o.sw <= o.iw + 1, hash + " is wider than the window (" + o.sw + " > " + o.iw + ")");
    await p.ctx.close();
  }
});
