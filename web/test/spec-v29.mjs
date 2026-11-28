// SI Remote 2.9: an organisation's Server and Local sections and its organisation key, users committed, pairing codes for several servers,
// who gets a new program limit, PC aliases, Windows user counts, memory by program (and closing one), sign-in history by date, zebra rows.
import { test, open, until, sleep, assert, eq, FORBIDDEN_WORDS } from "./harness.mjs";
import { orgsOn, ORG1 } from "./mock-orgs.mjs";

const norm = (s) => String(s || "").replace(/\s+/g, " ").trim();
const v29 = (env) => { const st = env.mock.state; st.monitors.office.version = "4.0"; st.monitors.office.live.version = "4.0"; if (st.subs.office) st.subs.office.version = "4.0"; };

/* ───────── organisation: Server and Local ───────── */
test("2.9 org home: a Server and a Local section; the committed numbers are shown", async (env) => {
  orgsOn(env.mock.state);
  const st = env.mock.state;
  st.subs.office.committed = 10; st.subs.office.stats = Object.assign({}, st.subs.office.stats, { accounts: { total: 12, enabled: 11, disabled: 1, admins: 2 } });
  if (st.subs.branch) st.subs.branch.committed = 0;
  const p = await open(env, { hash: "#/o/" + ORG1, home: true });
  await p.page.waitForSelector("#org-sec-server");
  await p.page.waitForSelector("#org-sec-local");
  assert(/^Server/i.test(await p.text("#org-sec-server .osech")), "the Server heading");
  assert(/^Local/i.test(await p.text("#org-sec-local .osech")), "the Local heading");
  assert(/works with or without a server/.test(await p.text("#org-sec-local .osech")), "Local works without a server");
  eq(await p.page.locator("#org-sec-server .stile .st-t").allInnerTexts(), ["Servers", "Account & period"], "the Server tiles");
  eq(await p.page.locator("#org-sec-local .stile .st-t").allInnerTexts(), ["PCs & laptops", "Organisation key", "Care requests", "Device rules", "Tags", "Local admins", "Policies & locks"], "the Local tiles");
  const t = norm(await p.text(".opg"));
  assert(!FORBIDDEN_WORDS.test(t), "no provider name or web address on the page");
});

test("2.9 org key: made on first use, copied, replaced; local PCs committed", async (env) => {
  orgsOn(env.mock.state);
  const p = await open(env, { hash: "#/o/" + ORG1 + "/key", home: true });
  await p.page.waitForSelector("#org-key");
  const k1 = norm(await p.text("#org-key"));
  assert(/^SIRK2\./.test(k1), "the key: " + k1);
  assert(/with no server/i.test(await p.text(".opg")), "says PCs join without a server");
  assert(/0 local PCs · unlimited/.test(await p.text(".opg")), "the committed line");
  await p.btn("Replace key").click();
  const dl = p.dlg(); await dl.waitFor(); await dl.getByRole("button", { name: "Replace" }).click();
  await p.waitCall((c) => /\/localkey$/.test(c.path) && c.body && c.body.rotate === true, "replace the key");
  await until(async () => norm(await p.text("#org-key")) !== k1, "the new key");
  await p.btn("Change committed…").click();
  const d2 = p.dlg(); await d2.waitFor(); await d2.getByLabel("Local PCs committed").fill("2"); await d2.getByRole("button", { name: "Save" }).click();
  const c = await p.waitCall((x) => x.path === "/org/" + ORG1 && x.body.localCommitted === 2, "committed");
  assert(c, "sent");
  await until(async () => /0 of 2 local PCs committed/.test(await p.text(".opg")), "the new committed line");
});

test("2.9 add organisation: local PCs committed is asked and sent", async (env) => {
  orgsOn(env.mock.state);
  const p = await open(env, { hash: "#/orgs", home: true });
  await p.page.waitForSelector(".opg .otable");
  await p.page.getByRole("button", { name: /Add organisation|New organisation/ }).first().click();
  const dl = p.dlg(); await dl.waitFor();
  await dl.locator("input").first().fill("Gamma Traders");
  await dl.getByLabel(/Local PCs committed/i).fill("25");
  await dl.getByRole("button", { name: /Add|Create|Save/ }).last().click();
  const c = await p.waitCall((x) => x.path === "/orgs", "add the organisation");
  eq(c.body.localCommitted, 25, "local PCs committed");
});

/* ───────── pairing code for several servers ───────── */
test("2.9 pairing: a code can be made for several ticked servers", async (env) => {
  const p = await open(env, { hash: "#/console/devices" });
  const sel = p.page.getByLabel("This code is for");
  await sel.waitFor();
  await sel.selectOption({ label: "Several servers…" });
  await p.page.waitForSelector("#pair-many");
  const boxes = p.page.locator("#pair-many input[type=checkbox]");
  assert((await boxes.count()) >= 2, "a box per server");
  await boxes.nth(0).check(); await boxes.nth(1).check();
  await p.page.getByRole("button", { name: /pairing code|Make a code|New code/i }).first().click();
  const c = await p.waitCall((x) => x.path === "/pair/new", "the code");
  assert(Array.isArray(c.body.subs) && c.body.subs.length === 2, "two servers sent: " + JSON.stringify(c.body));
  await p.page.waitForSelector("#con-pair-code");
});

/* ───────── who gets a new program limit ───────── */
test("2.9 program limit for everyone: the people it reaches are ticked; an unticked person keeps the old limit", async (env) => {
  const p = await open(env, { hash: "#/s/office/users" });
  await p.waitText(/Users on this server/, "#content");
  const ev = p.page.locator("#for-everyone"); await ev.waitFor();
  await ev.locator('input[aria-label="Copies per user"]').first().fill("3");
  await p.btn("Save for everyone").click();
  const dl = p.dlg(); await dl.waitFor();
  const t = norm(await dl.innerText());
  assert(/Who gets the new limit\?/.test(t) && /reception/.test(t) && /priya/.test(t), "the people who follow the default: " + t);
  assert(!/accounts1/.test(t), "accounts1 has a limit of their own and is not asked");
  assert(!/Administrator/.test(t), "administrators are not limited");
  await dl.locator("#lim-impact label", { hasText: "priya" }).click();
  await dl.getByRole("button", { name: "Save" }).click();
  await p.waitCall((c) => c.path === "/api/settings" && c.body.limits, "save for everyone");
  const k = await p.waitCall((c) => c.path === "/api/account" && c.body.account && /priya/.test(c.body.account), "priya keeps the old limit");
  eq(k.body.rule.apps["tally.exe"], 1, "priya's own limit is the old one");
  await p.waitMsg(/1 person keeps their old limit/);
});

/* ───────── alias ───────── */
test("2.9 PCs: an alias for one PC is saved and shown with the PC's name", async (env) => {
  const p = await open(env, { hash: "#/s/office/pcs" });
  await p.page.locator(".lvr.g-pcs").first().waitFor();
  await p.page.locator(".lvr.g-pcs").first().click();
  await p.page.locator('[data-fk="alias"]').click();
  const dl = p.dlg(); await dl.waitFor();
  await dl.getByLabel("Alias").fill("Accounts desk");
  await dl.getByRole("button", { name: "Save" }).click();
  const c = await p.waitCall((x) => /\/server\/office\/pc\/[0-9a-f]{24}\/alias$/.test(x.path), "the alias");
  eq(c.body.alias, "Accounts desk", "alias");
  await p.waitText(/Accounts desk/, "#content");
});

test("2.9 PCs: the page is titled Local PCs and devices; PC options holds the remember switch", async (env) => {
  const p = await open(env, { hash: "#/s/office/pcs" });
  await p.page.locator(".lvr.g-pcs").first().waitFor();
  assert((await p.page.getByRole("button", { name: "Local PCs and devices" }).count()) === 1, "the button is renamed");
  eq(await p.page.getByRole("button", { name: "Device control" }).count(), 0, "the old name is gone");
  await p.btn("PC options…").click();
  const dl = p.dlg(); await dl.waitFor();
  assert((await dl.getByRole("switch", { name: "Let people save their Windows password on their PC" }).count()) === 1, "the remember switch");
});

/* ───────── Windows users: counts by kind ───────── */
test("2.9 Windows users: counts by kind beside the total; a count filters the list", async (env) => {
  const p = await open(env, { hash: "#/s/office/winusers" });
  await p.page.waitForSelector("#wu-counts .wuc");
  const t = norm(await p.text("#wu-counts"));
  assert(/5 total/.test(t) && /1 Admins/.test(t) && /3 Users/.test(t) && /1 Disabled/.test(t) && /1 Locked/.test(t), "the counts: " + t);
  await p.page.locator("#wu-counts .wuc", { hasText: "Disabled" }).click();
  await until(async () => { const x = await p.text("#content"); return /Guest/.test(x) && !/Reception Desk/.test(x); }, "only the disabled account");
});

/* ───────── memory by program ───────── */
test("2.9 memory by program: programs added up, zoom in to people and processes, close one person's copy", async (env) => {
  v29(env);
  const p = await open(env, { hash: "#/s/office/programs" });
  await p.page.waitForSelector("table.prg tbody tr[data-prog]");
  const names = await p.page.locator("table.prg tbody tr[data-prog]").evaluateAll((els) => els.map((e) => e.getAttribute("data-prog")));
  eq(names[0], "chrome", "the biggest first");
  assert(names.includes("tally") && names.includes("excel"), "every program: " + names.join(","));
  await p.page.locator('tr[data-prog="chrome"]').click();
  await p.page.waitForSelector('tr.prgsub[data-user="accounts1"]');
  await p.page.locator('tr.prgsub[data-user="accounts1"] td').first().click();
  await p.page.waitForSelector("tr.prgsub2");
  assert(/Process 1000/.test(await p.text("table.prg")), "the process is listed");
  await p.page.locator('tr.prgsub[data-user="accounts1"]').getByRole("button", { name: "Close" }).click();
  const dl = p.dlg(); await dl.waitFor();
  assert(/Anything unsaved in it is lost/.test(await dl.innerText()), "warns about unsaved work");
  await dl.getByRole("button", { name: "Close" }).last().click();
  const c = await p.waitCall((x) => x.path === "/api/process", "close");
  eq([c.body.name, c.body.session, c.body.all], ["chrome", 2, true], "close all chrome of accounts1");
  await p.waitMsg(/Closed chrome/);
  assert(/Browser memory rules on this server/.test(await p.text("#prg-browsers")) && /HighEfficiencyModeEnabled[\s\S]*Set to 1/.test(await p.text("#prg-browsers")), "the browser rules as the server finds them");
});

test("2.9 memory by program: an older server says to update", async (env) => {
  const p = await open(env, { hash: "#/s/office/programs" });
  await p.waitText(/Update this server to 4\.0|Update it to 4\.0/, "#content");
});

/* ───────── sign-in history by date ───────── */
test("2.9 sign-in history: kinds and a date range, a page at a time", async (env) => {
  const p = await open(env, { hash: "#/s/office/dashboard" });
  await p.waitText(/Sign-in history/, "#content");
  const pg = p.page.locator(".pgr");
  if (await pg.count()) assert(/of \d+/.test(await pg.first().innerText()), "the pager says how many");
  assert((await p.page.locator(".hrange input[type=date]").count()) === 2, "from and to dates");
});

/* ───────── zebra rows ───────── */
test("2.9 tables: every other row is tinted", async (env) => {
  const p = await open(env, { hash: "#/s/office/winusers" });
  await p.page.waitForSelector("#wu-counts .wuc");
  const bg = await p.page.evaluate(() => {
    const rows = [...document.querySelectorAll("#content .r, #content tbody tr")].filter((r) => r.offsetParent);
    return rows.slice(0, 2).map((r) => getComputedStyle(r.querySelector("td") || r).backgroundColor);
  });
  assert(bg.length === 2 && bg[0] !== bg[1], "rows 1 and 2 differ: " + bg.join(" / "));
});

/* ───────── browser history ───────── */
test("2.9 browser history (server): People has the page; a date range, a person, a search and pages of 50", async (env) => {
  v29(env);
  const p = await open(env, { hash: "#/s/office/browser" });
  await p.page.waitForSelector("#srv-history .r.g-brh");
  eq(await p.page.locator("#srv-history .r.g-brh").count(), 50, "50 a page");
  assert(/1–50 of 60/.test(await p.text("#srv-history .pgr")), "the pager");
  assert(/Most visited[\s\S]*tally\.example/.test(await p.text("#srv-history .brsites")), "the most visited sites");
  assert((await p.page.locator("#srv-history .hrange input[type=date]").count()) === 2, "from and to");
  await p.page.getByLabel("Person").selectOption("priya");
  await until(async () => (await p.page.locator("#srv-history .r.g-brh").count()) === 20, "priya's 20 visits");
  await p.page.getByLabel("Search browser history").fill("news");
  await until(async () => (await p.page.locator("#srv-history .r.g-brh").count()) === 4, "priya's news visits");
  assert(/Clearing the history in the browser does not remove it here/.test(await p.text("#srv-history")), "says it is kept");
  eq(await p.page.locator('.tabs .tab').evaluateAll((els) => els.map((e) => e.getAttribute("data-tab"))), ["users", "winusers", "browser"], "the People section's pages");
});

test("2.9 browser history (server): an older server says to update", async (env) => {
  const p = await open(env, { hash: "#/s/office/browser" });
  await p.waitText(/Update this server to 4\.0|Update it to 4\.0/, "#content");
});

test("2.9 browser history (PC): one selected PC opens its history", async (env) => {
  env.mock.state.subs.office.localControl = true;
  const p = await open(env, { hash: "#/s/office/pcs" });
  await p.page.locator(".lvr.g-pcs").first().waitFor();
  await p.page.locator(".lvr.g-pcs").first().click();
  await p.page.locator('[data-fk="brh"]').click();
  const dl = p.dlg(); await dl.waitFor();
  await dl.locator("#pc-history .r.g-brh").first().waitFor();
  assert(/Browser history/.test(await dl.innerText()) && /Kept 60 days/.test(await dl.innerText()), "the PC's history");
  assert(env.mock.state.gets.some((x) => x.startsWith("/server/office/device/browser")), "asked the cloud service");
});

test("2.9 browser history (organisation PC): in the PC's details", async (env) => {
  orgsOn(env.mock.state);
  const p = await open(env, { hash: "#/o/" + ORG1 + "/pcs", home: true });
  await p.page.waitForSelector(".otable.pcs tbody tr");
  await p.page.locator(".otable.pcs tbody tr td").nth(1).click();
  const dl = p.dlg(); await dl.waitFor();
  await dl.locator("#opc-history summary").click();
  await dl.locator("#opc-history .r.g-brh").first().waitFor();
});

/* ───────── permission history ───────── */
test("2.9 permissions: Console → Permissions lists rights given and taken away; a row opens what the right was", async (env) => {
  const p = await open(env, { hash: "#/console/permissions" });
  await p.page.waitForSelector("#perm-card .r.g-perm");
  eq(await p.page.locator("#perm-card .r.g-perm").count(), 2, "two changes");
  assert(/Taken away[\s\S]*it@office\.in[\s\S]*Local admin/.test(await p.text("#perm-card")), "the removal is listed");
  await p.page.locator('#perm-card .r.g-perm[data-perm="2"]').click();
  await p.page.waitForSelector("#perm-card .permd");
  assert(/What it was[\s\S]*Right A \(servers\) Office_Srever[\s\S]*Right B \(PCs\) HO/.test(await p.text("#perm-card .permd")), "what the right was: " + await p.text("#perm-card .permd"));
  await p.page.locator('[data-fk="perm-added"]').click();
  await until(async () => (await p.page.locator("#perm-card .r.g-perm").count()) === 1, "only what was given");
});

/* ───────── care requests ───────── */
test("2.9 care: Console → Care requests; answer one, close it", async (env) => {
  const p = await open(env, { hash: "#/console/care" });
  await p.page.waitForSelector("#con-care .ph2 .wuc");
  await p.page.locator('[data-fk="care-f-active"]').click();
  await p.page.waitForSelector('#con-care .r.g-care[data-care="c0ffee0000000001"]');
  assert(/Tally will not open[\s\S]*Open/.test(await p.text("#con-care")), "the open request");
  await p.page.locator('#con-care .r.g-care[data-care="c0ffee0000000001"]').click();
  const dl = p.dlg(); await dl.waitFor();
  assert(/It says licence error[\s\S]*98300 00000/.test(await dl.innerText()), "the details and phone");
  eq(await dl.getByRole("button", { name: "Forward to Solution Infotech" }).count(), 0, "Solution Infotech does not forward to itself");
  await dl.getByLabel("Answer").fill("Restart Tally, then try again.");
  await dl.getByRole("button", { name: "Send answer" }).click();
  const c = await p.waitCall((x) => x.path === "/care/c0ffee0000000001", "the answer");
  eq(c.body, { action: "reply", text: "Restart Tally, then try again." }, "body");
  await p.waitMsg(/Answer sent/);
  await until(async () => /Answered/.test(await p.text("#con-care")), "the list shows it answered");
});

test("2.9 care: an admin forwards a request to Solution Infotech; the header has Care", async (env) => {
  env.mock.state.me = Object.assign({}, env.mock.state.me, { email: "manager@solutioninfotech.in", role: "admin" }); env.mock.state.assigned = ["office"];
  const p = await open(env, { mode: "portal", hash: "#/console/care" });
  await p.page.waitForSelector('#con-care .r.g-care[data-care="c0ffee0000000001"]');
  assert((await p.page.locator('[data-fk="hd-care"]').count()) === 1, "the Care button in the header");
  await p.page.locator('#con-care .r.g-care[data-care="c0ffee0000000001"]').click();
  const dl = p.dlg(); await dl.waitFor();
  await dl.getByRole("button", { name: "Forward to Solution Infotech" }).click();
  await p.waitCall((x) => x.path === "/care/c0ffee0000000001" && x.body.action === "forward", "forward");
  await until(async () => /Forwarded to Solution Infotech/.test(await p.text("#con-care")), "shown as forwarded");
});

test("2.9 care: an organisation has Care requests under Local", async (env) => {
  orgsOn(env.mock.state);
  env.mock.state.care[0].orgId = ORG1;
  const p = await open(env, { hash: "#/o/" + ORG1, home: true });
  await p.page.waitForSelector("#org-sec-local");
  await p.page.locator('#org-sec-local .stile[data-sec="care"]').click();
  await p.page.waitForSelector('#org-care .r.g-care[data-care="c0ffee0000000001"]');
  assert(env.mock.state.gets.includes("/care"), "asked for the requests");
});

/* ───────── remote help ───────── */
test("2.9 remote help: ask from a PC, the person allows it, the picture shows, a click and keys go to the PC", async (env) => {
  const p = await open(env, { hash: "#/s/office/pcs" });
  await p.page.locator(".lvr.g-pcs").first().waitFor();
  await p.page.locator(".lvr.g-pcs").first().click();
  await p.page.locator('[data-fk="assist"]').click();
  const dl = p.dlg(); await dl.waitFor();
  assert(/is asked first/.test(await dl.innerText()), "says the person is asked");
  await dl.getByText("Also ask to use their mouse and keyboard").click();
  await dl.getByRole("button", { name: "Ask the person" }).click();
  const c = await p.waitCall((x) => x.path === "/assist", "the request");
  eq([c.body.sub, c.body.control], ["office", true], "for this PC, with mouse and keyboard");
  await p.page.waitForSelector(".asv");
  await until(async () => /Waiting for the person/.test(await p.text("#asv-status")), "waiting");
  const a = env.mock.state.assists[0]; a.status = "live"; a.control = true; a.seq = 1;
  await until(async () => /use the mouse and keyboard/.test(await p.text("#asv-status")), "live");
  await until(async () => (await p.page.locator(".asv-img").getAttribute("src") || "").startsWith("blob:"), "the picture");
  await p.page.waitForFunction(() => { const i = document.querySelector(".asv-img"); return i && i.getBoundingClientRect().width > 0; });
  const box = await p.page.locator(".asv-img").boundingBox();
  await p.page.mouse.click(box.x + box.width / 2, box.y + box.height / 2);
  await p.page.keyboard.type("hi");
  await p.page.keyboard.press("Enter");
  await until(async () => (a.input || []).some((e) => e.t === "key" && e.k === "Enter"), "the keys arrive");
  assert(a.input.some((e) => e.t === "click" && Math.abs(e.x - 0.5) < 0.05 && Math.abs(e.y - 0.5) < 0.05), "the click, in the middle: " + JSON.stringify(a.input));
  assert(a.input.some((e) => e.t === "text" && e.s === "hi"), "the text");
  await p.page.locator('[data-fk="asv-stop"]').click();
  await p.waitCall((x) => x.path === "/assist/" + a.id + "/stop", "stop");
  eq(await p.page.locator(".asv").count(), 0, "the viewer closes");
});

test("2.9 remote help: the person says no", async (env) => {
  const p = await open(env, { hash: "#/s/office/pcs" });
  await p.page.locator(".lvr.g-pcs").first().waitFor();
  await p.page.locator(".lvr.g-pcs").first().click();
  await p.page.locator('[data-fk="assist"]').click();
  const dl = p.dlg(); await dl.waitFor();
  await dl.getByRole("button", { name: "Ask the person" }).click();
  await p.page.waitForSelector(".asv");
  env.mock.state.assists[0].status = "denied";
  await until(async () => /did not allow it/.test(await p.text(".asv")), "the answer is shown");
});

/* ───────── wrong passwords: outside India, exceptions ───────── */
test("2.9 security: block addresses outside India at the first try; exceptions can be added and removed", async (env) => {
  v29(env);
  env.mock.state.monitors.office.bruteExc = [{ addr: "88.214.25.124", at: new Date().toISOString(), by: "karan@solutioninfotech.in" }];
  const p = await open(env, { hash: "#/s/office/security" });
  await p.page.waitForSelector("#brute-foreign");
  assert(/outside India permanently at its first wrong password/.test(await p.text("#brute-foreign")), "the switch");
  assert(/one e-mail a day/.test(await p.text("#brute-card")), "says one e-mail a day");
  assert(/88\.214\.25\.124/.test(await p.text("#brute-exceptions")), "the exception is listed");
  await p.page.locator("#brute-exceptions").getByRole("button", { name: "Remove" }).click();
  const c = await p.waitCall((x) => x.path === "/api/security" && x.body.action === "bruteException", "remove");
  eq([c.body.addr, c.body.remove], ["88.214.25.124", true], "remove that address");
  await p.page.locator("#brute-exceptions").getByLabel("Address to add as an exception").fill("49.36.1.2");
  await p.page.locator("#brute-exceptions").getByRole("button", { name: "Add exception" }).click();
  await p.waitCall((x) => x.path === "/api/security" && x.body.action === "bruteException" && x.body.addr === "49.36.1.2", "add");
  await p.page.locator('[data-fk="br-for"]').click();
  await p.page.locator("#br-save").click();
  const s = await p.waitCall((x) => x.path === "/api/security" && x.body.action === "bruteSave", "save");
  eq(s.body.brute.foreignBlock, false, "switched off");
});

/* ───────── website content filter ───────── */
test("2.9 websites (server): the Security tab blocks adult sites and custom domains", async (env) => {
  const p = await open(env, { hash: "#/s/office/security" });
  await p.page.waitForSelector("#web-card");
  assert(/Block adult sites/.test(await p.text("#web-card")), "the adult toggle");
  await p.page.getByRole("switch", { name: "Filter websites" }).click();
  let c = await p.waitCall((x) => x.path === "/api/harden" && x.body.action === "webblock" && x.body.on === true, "turn on");
  assert(c, "filter turned on");
  await until(async () => /blocked/.test(await p.text("#web-card")), "the status shows blocked");
  await p.page.locator("#web-blk").fill("facebook.com\nhttps://news.example/x");
  await p.page.locator("#web-save").click();
  c = await p.waitCall((x) => x.path === "/api/harden" && x.body.action === "webblock" && Array.isArray(x.body.blocked), "save sites");
  eq(c.body.blocked, ["facebook.com", "https://news.example/x"], "the lines are sent as typed (the server cleans them)");
  env.mock.state.monitors.office.harden.webBlock.on = true;
  env.mock.state.monitors.office.harden.webBlock.blocked = ["notadomain!!"];
  // a bad domain in the custom list is refused
  await p.page.locator("#web-blk").fill("good.com\nnotadomain!!");
  await p.page.locator("#web-save").click();
  await p.waitMsg(/not a website address/);
});

test("2.9 websites (server): an older server says to update", async (env) => {
  env.mock.state.monitors.office.version = "2.3";
  delete env.mock.state.monitors.office.harden.webBlock;
  const p = await open(env, { hash: "#/s/office/security" });
  await p.page.waitForSelector("#web-card");
  assert(/Update this server to 4\.0/.test(await p.text("#web-card")), "the update note");
});

test("2.9 websites (PCs): the device-rules editor sends a web filter", async (env) => {
  v29(env);
  env.mock.state.subs.office.localControl = true;
  env.mock.state.monitors.office.localControl = true;
  const p = await open(env, { hash: "#/s/office/pcs" });
  await p.btn("Local PCs and devices").click();
  await p.page.waitForSelector("#dvc-rules");
  await p.page.getByRole("switch", { name: "Filter websites on every PC" }).click();
  await p.page.waitForSelector("#dvc-web-blk");
  await p.page.locator("#dvc-web-blk").fill("tiktok.com");
  await p.page.locator("#dvc-save").click();
  const c = await p.waitCall((x) => /\/device\/rules$/.test(x.path) && x.body.rules && x.body.rules.web, "save web rule");
  eq([c.body.rules.web.on, c.body.rules.web.adult, c.body.rules.web.blocked.join()], [true, true, "tiktok.com"], "the web rule");
});

test("2.9 websites (organisation): a Websites card under Device rules, and a lock", async (env) => {
  orgsOn(env.mock.state);
  const p = await open(env, { hash: "#/o/" + ORG1 + "/rules", home: true });
  await p.page.waitForSelector(".ogrid2");
  assert(/Websites/.test(await p.text(".ogrid2")), "the Websites card");
  await p.goHash("#/o/" + ORG1 + "/locks");
  await p.page.waitForSelector(".olock");
  assert((await p.page.locator(".olock").allInnerTexts()).some((t) => /Website filter/.test(t)), "the lock is listed");
});

/* ───────── connection diagnosis (admin view) ───────── */
test("2.9 diagnosis: a PC's connection problem shows under Local PCs and devices", async (env) => {
  v29(env);
  env.mock.state.subs.office.localControl = true;
  env.mock.state.monitors.office.localControl = true;
  const p = await open(env, { hash: "#/s/office/pcs" });
  await p.btn("Local PCs and devices").click();
  await p.page.waitForSelector("#dvc-diag");
  assert(/Connection problems[\s\S]*Remote Desktop port[\s\S]*At the server's end/.test(await p.text("#dvc-diag")), "the recorded problem is shown: " + await p.text("#dvc-diag"));
});

test("2.9 diagnosis: an organisation PC shows its last connection problem", async (env) => {
  orgsOn(env.mock.state);
  const p = await open(env, { hash: "#/o/" + ORG1 + "/pcs", home: true });
  await p.page.waitForSelector(".otable.pcs tbody tr");
  await p.page.locator(".otable.pcs tbody tr td").nth(1).click();
  const dl = p.dlg(); await dl.waitFor();
  await dl.locator(".kvgrid").first().waitFor();
  await until(async () => /Last connection problem/.test(await dl.innerText()), "the PC detail shows the last problem");
});
