// SI Remote 2.6 (packages MSG + ADMIN): the server list and the console table grouped by client (collapsible headers that remember, the
// header's actions for the main administrator: Message…, Disable all users…, Enable all — one request fanned out by the cloud service),
// Dashboard → "Message everyone…" (the monitor's /api/message), Details → "Server power" (shut down / restart / sign everyone out, with
// the double confirmation, the pending line and Cancel it), Users & access → "Disable all users…" / "Enable all" (/api/accounts/bulk),
// the 2.6 gate, the role gate, the server's own window, and the forbidden words.
import { test, open, until, sleep, assert, eq, SUPER, FORBIDDEN_WORDS } from "./harness.mjs";

const norm = (s) => String(s).replace(/\s+/g, " ").trim();
const lines = (p, sel) => p.page.locator(sel).evaluateAll((els) => els.map((e) => e.innerText.replace(/\s+/g, " ").trim()));
const ADMIN = { email: "manager@solutioninfotech.in", role: "admin", superAdmins: [SUPER], via: "link", version: "2.6", features: { usb: true, network: true }, device: null };
const modern = (env) => { const m = env.mock.state.monitors.office; m.version = "2.6"; m.live.version = "2.6"; env.mock.state.subs.office.version = "2.6"; return m; };
const asAdmin = (env) => { env.mock.state.me = Object.assign({}, ADMIN); env.mock.state.assigned = ["office", "tally"]; };
const headers = (p, scope) => p.page.locator((scope || "") + " .lgrp").evaluateAll((els) => els.map((e) => [e.querySelector(".lgn").textContent.trim(), e.querySelector(".lgk").textContent.trim(), e.classList.contains("closed"), !!e.querySelector(".lgm")]));
/** One item of a client header's menu, by its title (the menu's buttons carry a title and a description). */
const menuItem = (p, scope, title) => p.page.locator(scope + " .pop .mi", { has: p.page.locator(".mi-t", { hasText: title }) }).first();
const visibleRows = (p) => p.page.locator("#llist .lrow").evaluateAll((els) => els.filter((e) => e.offsetParent !== null).map((e) => e.querySelector(".ln1").innerText.trim()));

/* ═════════ the left list ═════════ */
test("2.6 groups: the server list is grouped by client — named clients A–Z with a count, the servers without a client last; rows stay rows", async (env) => {
  const p = await open(env, { hash: "#/s/office/dashboard" });
  eq(await headers(p, "#llist"), [["Branch & Sons", "1", false, true], ["Office Traders", "1", false, true], ["No client", "2", false, false]], "three headers: name, count, open, actions only on a named client");
  eq(await p.page.locator("#llist .lrow").count(), 4, "the four servers are still rows");
  eq(await visibleRows(p), ["Old_Branch", "Office_Srever", "Tally-SolutionInfotech_Personal", "Very_Old"], "each server under its client");
  const t = norm(await p.text("#llist"));
  assert(!FORBIDDEN_WORDS.test(t), "forbidden words in the list: " + t);
});

test("2.6 groups: a header folds its servers away (the open server stays), is remembered on this device, and a search keeps only the headers with a match", async (env) => {
  const p = await open(env, { hash: "#/s/office/dashboard" });
  await p.page.locator('#llist .lgb[data-fk="grp-"]').click();   // "No client"
  await until(async () => (await headers(p, "#llist"))[2][2] === true, "the group to close");
  eq(await visibleRows(p), ["Old_Branch", "Office_Srever"], "tally and v1 are folded away");
  eq(await p.page.locator("#llist .lrow").count(), 4, "folded rows are still in the page (phones show them all)");
  eq(await p.page.locator('#llist .lgb[data-fk="grp-"]').getAttribute("aria-expanded"), "false", "aria-expanded follows");
  await p.page.locator('#llist .lgb[data-fk="grp-Office Traders"]').click();
  await until(async () => !(await visibleRows(p)).includes("Old_Branch") || true, "redraw");
  await sleep(100);
  eq(await visibleRows(p), ["Old_Branch", "Office_Srever"], "the open server stays visible when its own group is folded");
  await p.goHash("#/s/branch/dashboard"); await sleep(300);
  eq(await visibleRows(p), ["Old_Branch"], "once another server is open, the folded Office Traders row goes too");
  eq(JSON.parse(await p.page.evaluate(() => localStorage.getItem("sir.grp"))).sort(), ["", "Office Traders"], "remembered on this device");
  await p.page.reload(); await p.ready(); await sleep(300);
  eq((await headers(p, "#llist")).map((x) => x[2]), [false, true, true], "…and still folded after a reload");
  await p.page.locator('#llist .lgb[data-fk="grp-Office Traders"]').click(); await sleep(100);
  await p.page.fill("#srvq", "tally"); await sleep(200);
  eq(await headers(p, "#llist"), [["No client", "1", true, false]], "a search shows only the headers with a match, counting the matches");
  await p.page.fill("#srvq", "zzz"); await sleep(200);
  assert(/No server matches/.test(await p.text("#llist")) && (await p.page.locator("#llist .lgrp").count()) === 0, "no match: no headers either");
});

test("2.6 groups: the header's Message… goes to every server of the client through the cloud service, and says what each server did", async (env) => {
  modern(env);
  const p = await open(env, { hash: "#/s/office/dashboard" });
  await p.page.locator('#llist .lgm[data-fk="grpa-Office Traders"]').click();
  const menu = p.page.locator("#llist .pop");
  await menu.waitFor();
  eq(await lines(p, "#llist .pop .mi-t"), ["Message…", "Disable all users…", "Enable all"], "the three actions");
  await menuItem(p, "#llist", "Message…").click();
  const dlg = p.dlg();
  await dlg.waitFor();
  assert(/Message everyone of Office Traders/.test(await dlg.innerText()), "the title names the client");
  assert(/Office_Srever/.test(await dlg.innerText()), "the note names the servers");
  await dlg.locator("#cm-msg").fill("Please save your work. Maintenance at 6 pm.");
  await p.btn("Send to 1 server", dlg).click();
  const c = await p.waitCall((x) => x.path === "/client/Office%20Traders/bulk", "the client post");
  eq(c.body, { action: "message", text: "Please save your work. Maintenance at 6 pm." }, "one post for the whole client");
  await p.waitMsg(/^Done on 1 server\.$/);
  assert(env.mock.state.monitors.office.messages.length === 1 && env.mock.state.monitors.office.messages[0].to === "all", "the server's monitor got it for everyone");
  await until(() => p.page.locator(".dbox").count().then((n) => n === 0), "the dialog to close");
});

test("2.6 groups: Disable all users… asks first, posts disable; Enable all posts enable; a server that cannot do it is named", async (env) => {
  modern(env);
  const p = await open(env, { hash: "#/s/office/dashboard" });
  await p.page.locator('#llist .lgm[data-fk="grpa-Office Traders"]').click();
  await menuItem(p, "#llist", "Disable all users…").click();
  const dlg = p.dlg(); await dlg.waitFor();
  assert(/Disable all users of Office Traders\?/.test(await dlg.innerText()) && /Unsaved work is lost/.test(await dlg.innerText()), "the question says what happens");
  await p.btn("Disable all users", dlg).click();
  const c = await p.waitCall((x) => x.path === "/client/Office%20Traders/bulk" && x.body.action === "disable", "the disable post");
  eq(c.body, { action: "disable" }, "disable, nothing else");
  await p.waitMsg(/^Done on 1 server\.$/);
  assert(env.mock.state.monitors.office.accounts.filter((a) => a.rule && a.rule.blocked).length === 3, "everyone but the administrator is blocked on the server");
  // the same client with a server that is down: the answer names it, the message line turns red
  env.mock.state.down.add("office");
  await p.page.locator('#llist .lgm[data-fk="grpa-Office Traders"]').click();
  await menuItem(p, "#llist", "Enable all").click();
  await p.btn("Enable all", p.dlg()).click();
  await p.waitCall((x) => x.path === "/client/Office%20Traders/bulk" && x.body.action === "enable", "the enable post");
  await p.waitMsg(/^Done on 0 of 1 server\. Office_Srever: The server did not answer in time/);
  assert((await p.page.locator("#msg").getAttribute("class")).includes("err"), "shown as a problem");
});

test("2.6 groups: an administrator sees the groups but no header actions; a 2.3 server answers a client action with the update sentence", async (env) => {
  asAdmin(env);
  const p = await open(env, { hash: "#/s/office/dashboard" });
  eq(await headers(p, "#llist"), [["Office Traders", "1", false, false], ["No client", "1", false, false]], "only their servers, no actions");
  eq(await p.page.locator(".lgm").count(), 0, "no actions button anywhere");
  env.mock.reset();   // the main administrator again, office still 2.3
  const p2 = await open(env, { hash: "#/s/office/dashboard" });
  await p2.page.locator('#llist .lgm[data-fk="grpa-Office Traders"]').click();
  await menuItem(p2, "#llist", "Enable all").click();
  await p2.btn("Enable all", p2.dlg()).click();
  await p2.waitMsg(/^Done on 0 of 1 server\. Office_Srever: This server runs SI Remote 2\.3\. Update it to 2\.6 to use this\.$/);
});

/* ═════════ the console table ═════════ */
test("2.6 groups: Console → Servers has a header row per client that folds, with the same actions; the summary lines are unchanged", async (env) => {
  const p = await open(env, { hash: "#/console" });
  await p.waitText(/All servers/, ".cwrap");
  eq(await headers(p, ".cwrap"), [["Branch & Sons", "1", false, true], ["Office Traders", "1", false, true], ["No client", "2", false, false]], "the header rows");
  eq(await p.page.locator(".r.g-con").count(), 4, "the server rows");
  const names = await lines(p, ".r.g-con .nm1");
  eq(names, ["Old_Branch", "Office_Srever", "Tally-SolutionInfotech_Personal", "Very_Old"], "rows under their client");
  await p.page.locator('.cwrap .lgb[data-fk="grp-"]').click();
  await until(async () => (await p.page.locator(".r.g-con").count()) === 2, "the two servers without a client to fold away");
  eq(await headers(p, ".cwrap"), [["Branch & Sons", "1", false, true], ["Office Traders", "1", false, true], ["No client", "2", true, false]], "folded");
  await p.page.locator('.cwrap .lgm[data-fk="grpa-Branch & Sons"]').click();
  await menuItem(p, ".cwrap", "Message…").click();
  await p.dlg().waitFor();
  assert(/Message everyone of Branch & Sons/.test(await p.dlg().innerText()), "the console header's menu works the same");
  await p.page.keyboard.press("Escape");
  assert(/4 servers\s+·\s+3 online now/.test(await p.text(".cwrap .sub")), "the summary line is unchanged");
  const t = norm(await p.text(".cwrap"));
  assert(!FORBIDDEN_WORDS.test(t.replace(/Provider call[^.]*\./g, "")), "forbidden words");
});

/* ═════════ Dashboard: Message everyone… ═════════ */
test("2.6 message: Dashboard has 'Message everyone…' that posts /api/message to everyone and reports who saw it; a 2.3 server has it greyed out", async (env) => {
  const p = await open(env, { hash: "#/s/office/dashboard" });
  await p.page.locator('[data-fk="msg-all"]').waitFor();
  assert(await p.page.locator('[data-fk="msg-all"]').isDisabled(), "greyed out on a 2.3 server");
  eq(await p.page.locator('[data-fk="msg-all"]').getAttribute("title"), "Update this server to 2.6 to use this.", "…with the sentence");
  modern(env);
  await p.btn("Refresh").click();
  await until(async () => !(await p.page.locator('[data-fk="msg-all"]').isDisabled()), "the button to wake up on 2.6");
  await p.page.locator('[data-fk="msg-all"]').click();
  const dlg = p.dlg(); await dlg.waitFor();
  assert(/Message everyone on Office_Srever/.test(await dlg.innerText()), "the title");
  assert(await p.btn("Send to 3 people", dlg).isVisible(), "counts the people who are not disconnected");
  await dlg.locator("#d-msg-all").fill("Please sign out by 7 pm.");
  await p.btn("Send to 3 people", dlg).click();
  const c = await p.waitCall((x) => x.sub === "office" && x.path === "/api/message", "the monitor post");
  eq(c.body, { to: "all", text: "Please sign out by 7 pm." }, "to everyone");
  await p.waitMsg(/^Message sent to 3 people, 1 disconnected and skipped\.$/);
});

test("2.6 message: an administrator can message everyone too; nobody signed in greys the button", async (env) => {
  modern(env); asAdmin(env);
  const p = await open(env, { hash: "#/s/office/dashboard" });
  await p.page.locator('[data-fk="msg-all"]').waitFor();
  assert(!(await p.page.locator('[data-fk="msg-all"]').isDisabled()), "an administrator may send");
  env.mock.state.monitors.office.live.snapshot.users = [];
  await p.btn("Refresh").click();
  await until(async () => p.page.locator('[data-fk="msg-all"]').isDisabled(), "greyed out when nobody is there");
});

/* ═════════ Details: Server power ═════════ */
test("2.6 power: the card asks twice, posts action, minutes and text, shows what is pending and can call it off", async (env) => {
  modern(env);
  const p = await open(env, { hash: "#/s/office/details" });
  const card = p.page.locator("#power-card");
  await card.locator(".pwbtns").waitFor();
  const t = norm(await card.innerText());
  assert(/Server power/.test(t) && /Each action asks twice/.test(t), "the card: " + t.slice(0, 200));
  eq(await lines(p, "#power-card .pwbtns button"), ["Shut down…", "Restart…", "Sign everyone out…"], "the three buttons");
  await p.btn("Restart…", card).click();
  const dlg = p.dlg(); await dlg.waitFor();
  assert(/Restart Office_Srever\?/.test(await dlg.innerText()) && /comes back in a few minutes/.test(await dlg.innerText()), "the first question");
  eq(await dlg.locator("#pw-min").inputValue(), "5", "5 minutes by default");
  await dlg.locator("#pw-text").fill("Back by 6:15.");
  await p.btn("Restart the server", dlg).click();
  const second = p.page.locator(".dbox").nth(1);
  await second.waitFor();
  assert(/Really restart Office_Srever in 5 minutes\?/.test(await second.innerText()) && /no undo/.test(await second.innerText()), "the second question");
  await p.btn("Cancel", second).click();
  await until(async () => (await p.page.locator(".dbox").count()) === 1, "back to the first dialog");
  assert(!p.calls().some((x) => x.path === "/api/power"), "nothing was posted yet");
  await p.btn("Restart the server", dlg).click();
  await p.page.locator(".dbox").nth(1).waitFor();
  await p.btn("Yes, restart", p.page.locator(".dbox").nth(1)).click();
  const c = await p.waitCall((x) => x.sub === "office" && x.path === "/api/power", "the power post");
  eq(c.body, { action: "restart", minutes: 5, text: "Back by 6:15." }, "action, minutes, text");
  await p.waitMsg(/^Restart at \d{1,2}:\d{2} [ap]m\. 4 of 4 people saw the warning\.$/);
  await until(() => p.page.locator("#pw-pending").count().then((n) => n === 1), "the pending line");
  const pend = norm(await p.page.locator("#pw-pending").innerText());
  assert(/^Restart at \d{1,2}:\d{2} [ap]m, asked for by karan@solutioninfotech\.in\. “Back by 6:15\.” Cancel it$/.test(pend), "what is pending: " + pend);
  assert(await p.btn("Restart…", card).isDisabled() && await p.btn("Shut down…", card).isDisabled(), "nothing else can be started meanwhile");
  await p.btn("Cancel it", card).click();
  await p.dlg().waitFor();
  await p.btn("Call it off", p.dlg()).click();
  await p.waitCall((x) => x.path === "/api/power" && x.body.action === "cancel", "the cancel post");
  await p.waitMsg(/^Restart was called off\.$/);
  await until(() => p.page.locator("#pw-pending").count().then((n) => n === 0), "the pending line to go");
  assert(!(await p.btn("Restart…", card).isDisabled()), "the buttons are back");
  assert(!FORBIDDEN_WORDS.test(t), "forbidden words");
});

test("2.6 power: 'now' says nobody is warned; sign everyone out is the plain button; a 2.3 server gets the update sentence; an administrator has no card", async (env) => {
  modern(env);
  const p = await open(env, { hash: "#/s/office/details" });
  const card = p.page.locator("#power-card");
  await card.locator(".pwbtns").waitFor();
  await p.btn("Sign everyone out…", card).click();
  await p.dlg().locator("#pw-min").selectOption("0");
  await p.btn("Sign everyone out", p.dlg()).click();
  const second = p.page.locator(".dbox").nth(1);
  await second.waitFor();
  assert(/Really sign everyone out Office_Srever now\?/.test(await second.innerText()) && /Nobody is warned first/.test(await second.innerText()), "now: nobody is warned");
  await p.btn("Yes, sign everyone out", second).click();
  const c = await p.waitCall((x) => x.path === "/api/power", "the post");
  eq(c.body, { action: "signout", minutes: 0, text: "" }, "sign out now");
  await p.waitMsg(/^Everyone is being signed out \(4 sessions\)\.$/);
  // a 2.3 server
  env.mock.reset();
  const p2 = await open(env, { hash: "#/s/office/details" });
  await p2.page.locator("#pw-old").waitFor();
  eq(norm(await p2.text("#pw-old")), "Update this server to 2.6 to use this.", "the update sentence");
  // an administrator
  env.mock.reset(); modern(env); asAdmin(env);
  const p3 = await open(env, { hash: "#/s/office/details" });
  await p3.page.locator("#rapp-card, .card").first().waitFor();
  await sleep(400);
  eq(await p3.page.locator("#power-card").count(), 0, "no Server power card for an administrator");
});

/* ═════════ Users & access: Disable all users / Enable all ═════════ */
test("2.6 bulk: Users & access has Disable all users… and Enable all for the main administrator; they ask, post, and the list follows", async (env) => {
  modern(env);
  const p = await open(env, { hash: "#/s/office/users" });
  await p.page.locator('[data-fk="u-disable-all"]').waitFor();
  assert(await p.btn("Enable all").isVisible(), "Enable all (nobody blocked yet, no count)");
  await p.btn("Disable all users…").click();
  const dlg = p.dlg(); await dlg.waitFor();
  assert(/Disable all users of Office_Srever\?/.test(await dlg.innerText()) && /Administrators are left alone/.test(await dlg.innerText()), "the question");
  await p.btn("Disable all users", dlg).click();
  const c = await p.waitCall((x) => x.sub === "office" && x.path === "/api/accounts/bulk", "the bulk post");
  eq(c.body, { action: "disable", scope: "all" }, "disable everyone");
  await p.waitMsg(/^3 people disabled\. They are signed out now and cannot sign in until you enable them again\. 1 administrator left alone\.$/);
  await until(async () => /Enable all \(3\)/.test(await p.text(".ubulk")), "the Enable all button counts the blocked people");
  await p.btn("Enable all (3)").click();
  await p.btn("Enable all", p.dlg()).click();
  await p.waitCall((x) => x.path === "/api/accounts/bulk" && x.body.action === "enable", "the enable post");
  await p.waitMsg(/^3 people enabled\. They can sign in again\.$/);
  await until(async () => !/\(3\)/.test(await p.text(".ubulk")), "the count goes");
});

test("2.6 bulk: a 2.3 server has the buttons greyed out with the sentence; an administrator has no buttons; the server's own window has them", async (env) => {
  const p = await open(env, { hash: "#/s/office/users" });
  await p.page.locator('[data-fk="u-disable-all"]').waitFor();
  assert(await p.page.locator('[data-fk="u-disable-all"]').isDisabled() && await p.page.locator('[data-fk="u-enable-all"]').isDisabled(), "greyed out");
  eq(await p.page.locator(".ubulk").getAttribute("title"), "Update this server to 2.6 to use this.", "the sentence");
  env.mock.reset(); modern(env); asAdmin(env);
  const p2 = await open(env, { hash: "#/s/office/users" });
  await p2.waitText(/Users on this server/, "#content");
  eq(await p2.page.locator(".ubulk").count(), 0, "no buttons for an administrator");
  // the server's own window: the Windows administrator is the main administrator there (Caller.Main)
  env.mock.reset(); modern(env);
  const p3 = await open(env, { mode: "local", hash: "#/users" });
  await p3.page.locator('[data-fk="u-disable-all"]').waitFor();
  assert(!(await p3.page.locator('[data-fk="u-disable-all"]').isDisabled()), "the local administrator may disable everyone");
  await p3.goHash("#/details");
  await p3.page.locator("#power-card .pwbtns").waitFor();
  assert(await p3.btn("Shut down…", p3.page.locator("#power-card")).isVisible(), "…and has the Server power card");
  eq(env.mock.strays.length, 0, "nothing was asked of the cloud service: " + env.mock.strays.join(", "));
});
