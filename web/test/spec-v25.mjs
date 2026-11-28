// SI Remote 2.5 (package C): the customer account behind each server — the four facts on Details with the Edit dialog (main administrator),
// the client's name under the server in the left list, the Client and Renews columns of the console's servers table, the approval dialog's
// account fields, and Console → Billing (every server by renewal date, the summary line, the CSV).
import { test, open, until, sleep, assert, eq, SUPER, FORBIDDEN_WORDS } from "./harness.mjs";
import { renewalOf, startDaysAhead } from "./mock-server.mjs";

const norm = (s) => String(s).replace(/\s+/g, " ").trim();
const ADMIN = { email: "manager@solutioninfotech.in", role: "admin", superAdmins: [SUPER], via: "link", version: "1.6", features: { usb: true, network: true }, device: null };
const asAdmin = (env) => { env.mock.state.me = Object.assign({}, ADMIN); env.mock.state.assigned = ["office", "tally"]; };
/** "12 Nov 2026" the way the page writes a calendar date (en-IN, 2-digit day, short month). */
const dayText = (iso) => { const [y, m, d] = iso.split("-").map(Number); return new Date(y, m - 1, d).toLocaleDateString("en-IN", { day: "2-digit", month: "short", year: "numeric" }); };
const todayIso = () => { const d = new Date(); return d.getFullYear() + "-" + String(d.getMonth() + 1).padStart(2, "0") + "-" + String(d.getDate()).padStart(2, "0"); };
/** The renewal of one of the mock's servers, as the mock itself answers it. */
const renewalFor = (env, sub) => { const a = env.mock.state.subs[sub].account; return renewalOf(a.serviceStart, a.billingMonths, todayIso()); };
const openDetails = async (env, o) => { const p = await open(env, Object.assign({ hash: "#/s/office/details" }, o || {})); await p.page.locator("#d-renews").waitFor(); return p; };

/* ═════════ Details ═════════ */
test("2.5 details: Client, Service started, Billing cycle and Renews on are the top facts, with the amber 'in N days'", async (env) => {
  const p = await openDetails(env);
  const a = env.mock.state.subs.office.account, r = renewalFor(env, "office");
  const t = norm(await p.text("#content"));
  assert(/Server name Office_Srever Computer OFFICE-SRV Client Office Traders Service started/.test(t), "the account facts follow the name and the computer: " + t.slice(0, 300));
  eq(norm(await p.text("#d-client")), "Office Traders", "client");
  eq(norm(await p.text("#d-started")), dayText(a.serviceStart), "service started");
  eq(norm(await p.text("#d-cycle")), "Every year", "billing cycle");
  eq(norm(await p.text("#d-renews")), dayText(r.renewsOn) + " · in 12 days", "renews on");
  assert(await p.page.locator("#d-renews .rnw.t-warn").count() === 1, "12 days away is amber");
  assert(await p.btn("Edit account…").isVisible(), "the main administrator has the Edit button");
  assert(!FORBIDDEN_WORDS.test(t), "forbidden words");
});

test("2.5 details: an overdue server reads 'overdue 3 days' in red; a server without a client says Not set", async (env) => {
  const p = await open(env, { hash: "#/s/tally/details" });
  await p.page.locator("#d-renews").waitFor();
  const r = renewalFor(env, "tally");
  eq(norm(await p.text("#d-client")), "Not set", "no client");
  eq(norm(await p.text("#d-cycle")), "Every month", "monthly");
  eq(norm(await p.text("#d-renews")), dayText(r.renewsOn) + " · overdue 3 days", "overdue");
  assert(await p.page.locator("#d-renews .rnw.t-bad").count() === 1, "overdue is red");
});

test("2.5 details: the Edit dialog is filled in, posts only what changed, and the facts follow", async (env) => {
  const p = await openDetails(env);
  const a = env.mock.state.subs.office.account;
  await p.btn("Edit account…").click();
  const dlg = p.dlg();
  await dlg.waitFor();
  assert(/Account of Office_Srever/.test(await dlg.innerText()), "the title");
  eq(await dlg.locator("#ac-client").inputValue(), "Office Traders", "client prefilled");
  eq(await dlg.locator("#ac-start").inputValue(), a.serviceStart, "start prefilled");
  eq(await dlg.locator("#ac-cycle").inputValue(), "12", "cycle prefilled");
  await dlg.locator("#ac-client").fill("Office Traders Pvt Ltd");
  await dlg.locator("#ac-cycle").selectOption("6");
  await p.btn("Save", dlg).click();
  const c = await p.waitCall((x) => x.path === "/server/office/account", "the account post");
  eq(c.body, { client: "Office Traders Pvt Ltd", billingMonths: 6 }, "only the changed fields are sent");
  const r = renewalOf(a.serviceStart, 6, todayIso());
  await p.waitMsg(new RegExp("^Saved\\. Renews on " + dayText(r.renewsOn).replace(/\s/g, "\\s") + "\\.$"));
  await until(async () => norm(await p.text("#d-client")) === "Office Traders Pvt Ltd", "the client fact");
  eq(norm(await p.text("#d-cycle")), "Every 6 months", "the cycle fact");
  assert(norm(await p.text("#d-renews")).startsWith(dayText(r.renewsOn)), "the renewal follows the new cycle");
  eq(await p.dlg().count(), 0, "the dialog closed");
});

test("2.5 details: a refused change stays in the dialog with the service's sentence; nothing changed sends nothing", async (env) => {
  const p = await openDetails(env);
  await p.btn("Edit account…").click();
  const dlg = p.dlg(); await dlg.waitFor();
  await p.btn("Save", dlg).click();
  await sleep(300);
  eq(p.calls().filter((x) => x.path === "/server/office/account").length, 0, "nothing posted when nothing changed");
  eq(await p.dlg().count(), 0, "…and the dialog simply closes");
  env.mock.state.failNext = { prefix: "/server/office/account", code: 400, error: "The client name can have up to 60 characters." };
  await p.btn("Edit account…").click();
  await p.dlg().waitFor();
  await p.dlg().locator("#ac-client").fill("Someone else");
  await p.btn("Save", p.dlg()).click();
  await until(async () => /The client name can have up to 60 characters\./.test(await p.dlg().innerText()), "the sentence in the dialog");
  eq(norm(await p.text("#d-client")), "Office Traders", "the fact did not change");
});

test("2.5 details: an ordinary admin sees the account facts but no Edit button", async (env) => {
  asAdmin(env);
  const p = await openDetails(env);
  eq(norm(await p.text("#d-client")), "Office Traders", "the client is shown");
  eq(await p.page.getByRole("button", { name: "Edit account…" }).count(), 0, "no Edit button");
});

/* ═════════ the left list ═════════ */
test("2.5 server list: the client's name sits under the server's name, muted; a server without a client has one line; hidden on a phone", async (env) => {
  const p = await open(env, { hash: "#/s/office/dashboard" });
  const rows = p.page.locator("#llist .lrow");
  const office = rows.filter({ hasText: "Office_Srever" }), tally = rows.filter({ hasText: "Tally-SolutionInfotech_Personal" });
  eq(norm(await office.locator(".ln2").innerText()), "Office Traders", "the client under the name");
  assert(/hasc/.test(await office.getAttribute("class")), "a two-line row");
  eq(await tally.locator(".ln2").count(), 0, "no second line without a client");
  const small = await p.page.evaluate(() => { const a = document.querySelector("#llist .ln2"), b = document.querySelector("#llist .ln1"); return parseFloat(getComputedStyle(a).fontSize) < parseFloat(getComputedStyle(b).fontSize); });
  assert(small, "the client line is smaller than the name");
  // searching the list by client finds the server
  await p.page.locator("#srvq").fill("office traders");
  await until(async () => (await rows.count()) === 1, "one row matches the client");
  eq(norm(await rows.first().locator(".ln1").innerText()), "Office_Srever", "the matching row");
  const q = await open(env, { hash: "#/s/office/dashboard", w: 400, h: 800 });
  assert(!(await q.page.locator("#llist .lrow", { hasText: "Office_Srever" }).locator(".ln2").isVisible()), "on a phone the client line is hidden");
  const o = await q.overflow(); assert(o.sw <= o.iw + 1, "no sideways scrolling on a phone: " + JSON.stringify(o));
});

/* ═════════ the console's servers table ═════════ */
test("2.5 console servers: Client and Renews columns, amber within 15 days, red when overdue", async (env) => {
  const p = await open(env, { hash: "#/console" });
  await p.waitText(/All servers/, ".cwrap");
  const heads = await p.page.locator(".gh.g-con span").evaluateAll((els) => els.map((e) => e.textContent.replace(/\s+/g, " ").trim()));
  eq(heads, ["Status", "Server", "Client", "Link", "Users now", "CPU", "Memory", "Fullest disk", "PCs", "Admins", "Renews", "Dashboard"], "the column heads");
  const row = (name) => p.page.locator(".r.g-con", { hasText: name });
  eq(norm(await row("Office_Srever").locator('[data-l="Client"]').innerText()), "Office Traders", "office's client");
  eq(norm(await row("Office_Srever").locator('[data-l="Renews"]').innerText()), "in 12 days", "office renews in 12 days");
  assert(await row("Office_Srever").locator('[data-l="Renews"] .t-warn').count() === 1, "…in amber");
  eq(norm(await row("Tally-SolutionInfotech_Personal").locator('[data-l="Client"]').innerText()), "—", "no client: a dash");
  eq(norm(await row("Tally-SolutionInfotech_Personal").locator('[data-l="Renews"]').innerText()), "overdue 3 days", "tally is overdue");
  assert(await row("Tally-SolutionInfotech_Personal").locator('[data-l="Renews"] .t-bad').count() === 1, "…in red");
  const br = renewalFor(env, "branch");
  eq(norm(await row("Old_Branch").locator('[data-l="Renews"]').innerText()), "in " + br.daysToRenewal + " days", "branch is weeks away");
  eq(await row("Old_Branch").locator('[data-l="Renews"] .t-warn, [data-l="Renews"] .t-bad').count(), 0, "…in the plain colour");
  assert(!FORBIDDEN_WORDS.test((await p.page.locator(".r.g-con").allInnerTexts()).join(" ")), "forbidden words in the servers table");
});

/* ═════════ the approval dialog ═════════ */
test("2.5 approval: the dialog asks for the client, the start date (today) and the billing cycle, and sends them with the code", async (env) => {
  const p = await open(env, { hash: "#/console" });
  await p.waitText(/Waiting for approval/, ".cwrap");
  await p.page.locator('[data-fk="rv-REQ-AB12CD"]').click();
  const dlg = p.dlg(); await dlg.waitFor();
  const t = norm(await dlg.innerText());
  assert(/Account Client name \(optional\) Service started on Period/.test(t), "the three account fields under the code: " + t);
  eq(await dlg.locator("#ac-start").inputValue(), todayIso(), "the start date defaults to today");
  eq(await dlg.locator("#ac-cycle").inputValue(), "12", "yearly by default");
  await dlg.locator("#ac-client").fill("Branch Traders");
  await dlg.locator("#ac-cycle").selectOption("3");
  await dlg.locator("#ap-code").fill("123456");
  await p.btn("Approve and create the connection", dlg).click();
  const c = await p.waitCall((x) => x.path === "/approve/REQ-AB12CD", "the approval");
  eq(c.body, { action: "approve", code: "123456", serviceStart: todayIso(), billingMonths: 3, client: "Branch Traders" }, "the body carries the account");
  await p.waitMsg(/^Approved\./);
  eq(env.mock.state.approved[0].client, "Branch Traders", "the mock recorded it");
});

/* ═════════ Console → Billing ═════════ */
test("2.5 billing page: the nav button follows Program versions; the table is sorted by renewal date with the summary line", async (env) => {
  const p = await open(env, { hash: "#/console" });
  await p.waitText(/All servers/, ".cwrap");
  const tabs = (await p.page.locator(".cnav .cnb").allInnerTexts()).map(norm);
  eq(tabs, ["Servers", "Devices", "Care requests", "Activity log", "Program versions", "Periods", "Permissions"], "the console tabs");
  await p.page.locator('[data-fk="cn-billing"]').click();
  await p.waitText(/Renewals/, "#bill-card");
  eq(p.page.url().split("#")[1], "/console/billing", "the route");
  eq(norm(await p.text("#bill-sum")), "1 renew within 15 days · 1 overdue", "the summary");
  const heads = await p.page.locator("#bill-card .gh span").evaluateAll((els) => els.map((e) => e.textContent.replace(/\s+/g, " ").trim()));
  eq(heads, ["Client", "Server", "Started", "Period", "Renews on", "Days"], "the columns");
  const names = (await p.page.locator("#bill-card .r.g-bill .nm1").allInnerTexts()).map(norm);
  eq(names, ["Tally-SolutionInfotech_Personal", "Office_Srever", "Old_Branch", "Very_Old"], "sorted by renewal date: overdue first, then the nearest");
  const first = p.page.locator("#bill-card .r.g-bill").first();
  const a = env.mock.state.subs.tally.account, r = renewalFor(env, "tally");
  eq((await first.locator("span[data-l]").allInnerTexts()).map(norm), ["—", "Tally-SolutionInfotech_Personal TALLY-SRV", dayText(a.serviceStart), "Every month", dayText(r.renewsOn), "overdue 3 days"], "the overdue row");
  assert(/late/.test(await first.getAttribute("class")), "the overdue row is marked");
  const second = p.page.locator("#bill-card .r.g-bill").nth(1);
  assert(/Office Traders/.test(await second.innerText()) && /in 12 days/.test(await second.innerText()), "office's row");
  await second.click();
  await until(() => /#\/s\/office\/details$/.test(p.page.url()), "a row opens the server's Details");
  assert(!FORBIDDEN_WORDS.test(await p.body()), "forbidden words");
});

test("2.5 billing page: Export CSV saves siremote-billing.csv with one row per server in the same order", async (env) => {
  const p = await open(env, { hash: "#/console/billing" });
  await p.waitText(/Renewals/, "#bill-card");
  const [dl] = await Promise.all([p.page.waitForEvent("download"), p.btn("Export CSV").click()]);
  eq(dl.suggestedFilename(), "siremote-periods.csv", "the file name");
  const text = await (await import("node:fs/promises")).readFile(await dl.path(), "utf8");
  const lines = text.trim().split(/\r?\n/);
  eq(lines[0], "Client,Server,Computer,Service started,Period (months),Renews on,Days to renewal", "the heading row");
  const a = env.mock.state.subs.tally.account, r = renewalFor(env, "tally");
  eq(lines[1], ",Tally-SolutionInfotech_Personal,TALLY-SRV," + a.serviceStart + ",1," + r.renewsOn + "," + r.daysToRenewal, "the first row (overdue tally)");
  assert(lines[2].startsWith("Office Traders,Office_Srever,OFFICE-SRV,"), "office second");
  assert(lines[3].startsWith('"Branch & Sons",Old_Branch,') || lines[3].startsWith("Branch & Sons,Old_Branch,"), "branch third: " + lines[3]);
  eq(lines.length, 5, "four servers");
  await p.waitMsg(/^Saved siremote-periods\.csv\.$/);
});

test("2.5 billing page: an ordinary admin has no Billing tab and #/console/billing shows the servers", async (env) => {
  asAdmin(env);
  const p = await open(env, { hash: "#/console/billing" });
  await p.waitText(/Your servers/, ".cwrap");
  eq(await p.page.locator('[data-fk="cn-billing"]').count(), 0, "no Billing tab");
  eq(await p.page.locator("#bill-card").count(), 0, "no billing table");
});

test("2.5 billing page: refresh re-reads the servers; a server whose account changed moves", async (env) => {
  const p = await open(env, { hash: "#/console/billing" });
  await p.waitText(/Renewals/, "#bill-card");
  env.mock.state.subs.branch.account = { client: "Branch & Sons", serviceStart: startDaysAhead(1, 2), billingMonths: 1 };
  await p.page.locator('[data-fk="cn-refresh"]').click();
  await until(async () => (await p.page.locator("#bill-card .r.g-bill .nm1").allInnerTexts()).map(norm)[1] === "Old_Branch", "branch moved up to second");
  eq(norm(await p.text("#bill-sum")), "2 renew within 15 days · 1 overdue", "the summary follows");
});
