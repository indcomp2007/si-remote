// Security: closing the port with the safety net, the 5-minute confirmation, allowed addresses, emergency access,
// repeat offenders, people signed in without SI Remote, and the e-mail switches.
import { test, open, until, sleep, assert, eq } from "./harness.mjs";

const SEC = "#/s/office/security";
const norm = (s) => String(s).replace(/\s+/g, " ").trim();
const monitor = (p) => p.mock.state.monitors.office;
const secCalls = (p) => p.calls().filter((c) => c.sub === "office" && c.path === "/api/security");
const card = (p) => p.page.locator(".card.stat");
const title = async (p) => norm(await card(p).locator(".stt").innerText());
const lines = (p, sel) => p.page.locator(sel).evaluateAll((els) => els.map((e) => e.innerText.replace(/\s+/g, " ").trim()));
async function openSec(env, o) {
  const p = await open(env, Object.assign({ hash: SEC }, o || {}));
  await p.waitText(/Repeat offenders/i, "#content");
  return p;
}
const rowOf = (p, text) => p.page.locator(".r.g-off", { hasText: text });
const swOf = (p, name) => p.page.getByRole("switch", { name, exact: true });

test("security: the open port, the safety net, repeat offenders, direct sign-ins and the mail list", async (env) => {
  const p = await openSec(env);
  eq(await title(p), "Remote Desktop is open to the internet", "status title");
  eq(norm(await card(p).locator(".std").innerText()), "Port 3389 accepts connections from anywhere, around SI Remote. 4,812 failed sign-ins from outside in the last 24 hours.", "status text");
  assert(await p.btn("Close it now").isEnabled() && await p.btn("Allow some addresses…").isEnabled(), "the two buttons of an open port");
  // the safety net
  const sn = norm(await p.page.locator(".card", { hasText: "Safety net" }).first().innerText());
  for (const t of ["Test before closing", "Link watchdog", "Port rule check", "Restart the link", "Emergency access", "Link up since", "The port is open", "Check now", "Restart link", "Open for 30 minutes…"]) assert(sn.includes(t), "the safety net lacks “" + t + "”: " + sn);
  eq(await swOf(p, "Test before closing").getAttribute("aria-checked"), "true", "Test before closing"); eq(await swOf(p, "Link watchdog").getAttribute("aria-checked"), "true", "Link watchdog");
  // repeat offenders
  const off = await lines(p, ".r.g-off");
  eq(off.length, 2, "offender rows");
  assert(/^88\.214\.25\.124 Administrator, admin 4,812 .+ Blocked for 24 hours Unblock$/.test(off[0]), "first offender: " + off[0]);
  assert(/^185\.220\.101\.7 user 131 .+ Not blocked Block$/.test(off[1]), "second offender: " + off[1]);
  eq(await swOf(p, "Block automatically for 24 hours").getAttribute("aria-checked"), "true", "automatic blocking");
  // signed in without SI Remote
  const ses = await lines(p, ".r.g-ses");
  eq(ses.length, 1, "direct sessions");
  assert(/^temp_user DESKTOP-8KQ2L1M 203\.0\.113\.58 .+ Sign off Block address$/.test(ses[0]), "direct session: " + ses[0]);
  // the e-mail list
  const mail = p.page.locator(".card", { hasText: "E-mail the admins when" }).first();
  assert(/Sent to admin@solutioninfotech\.in/.test(norm(await mail.innerText())), "who is mailed");
  eq(await mail.locator("label.chk input").evaluateAll((els) => els.map((e) => e.checked)), [true, true, true, true, true], "mail switches");
  assert(/20 or more sign-ins fail within 10 minutes/.test(await mail.innerText()), "mail kinds");
});

test("security: close the port — the link check, the test on the server, then the five-minute confirmation", async (env) => {
  const p = await openSec(env);
  env.mock.state.delayMs = 300;                                // slow enough to see each step
  await p.btn("Close it now").click();
  const d = p.dlg(); await d.waitFor();
  eq(norm(await d.locator("h3").innerText()), "Close Remote Desktop to the internet", "dialog title");
  eq((await d.locator("ul.steps li").allInnerTexts()).map(norm), ["The SI Remote link is running", "A test connection through the link worked", "Emergency access is ready. It works without the link.", "Close the port"], "planned steps");
  assert(/you have 5 minutes to connect through SI Remote/.test(await d.innerText()), "the explanation");
  await p.btn("Close the port and start the check", d).click();
  await until(async () => /Checking the connection to this server/.test(await d.innerText()), "the first check to show");
  await until(async () => (await d.locator("ul.steps li").count()) === 7, "all seven steps");
  eq((await d.locator("ul.steps li").allInnerTexts()).map(norm), [
    "The SI Remote link is connected (2 connections)", "The address of this server is in place", "The sign-in rules are in place",
    "The SI Remote link is running", "A test connection through the link worked", "Emergency access is ready. It works without the link.", "Remote Desktop is closed"], "steps shown");
  assert((await d.locator(".tick.no").count()) === 0, "a step is marked as failed");
  await d.waitFor({ state: "detached" });
  await p.waitMsg(/Remote Desktop is closed\. Confirm within 5 minutes that you can still connect/);
  const order = p.calls().map((c) => c.path);
  assert(order.indexOf("/server/office/link-check") >= 0 && order.indexOf("/server/office/link-check") < order.indexOf("/api/security"), "link check must come before the server test: " + order.join(", "));
  eq(secCalls(p).map((c) => c.body), [{ action: "close", test: true }], "request to the server");
  // the waiting state
  await until(async () => /Confirm that you can still connect/.test(await title(p)), "the waiting card");
  assert(/If you do nothing, SI Remote opens the port again at .+\. \(\d:\d\d left\)/.test(norm(await card(p).locator(".std").innerText())), "waiting text: " + norm(await card(p).locator(".std").innerText()));
  assert(/^\([45]:\d\d left\)$/.test(await p.text("#sec-left")), "countdown: " + await p.text("#sec-left"));
  assert(await p.btn("Keep it closed").isEnabled() && await p.btn("Open it again").isEnabled(), "buttons while waiting");
  eq(await rowOf(p, "88.214.25.124").locator(".pill").innerText(), "Port closed", "offenders while the port is closed");
  assert((await p.page.locator(".r.g-off button").count()) === 0, "there is nothing to block while the port is closed");
  // keep it closed
  await p.btn("Keep it closed").click();
  await p.waitMsg(/Remote Desktop stays closed\. Only SI Remote can reach this server\./);
  await until(async () => (await title(p)) === "Remote Desktop is closed to the internet", "the closed card");
  eq(secCalls(p).map((c) => c.body.action), ["close", "keep"], "requests");
  assert(/In effect/.test(await p.text(".card:has-text('Port rule check')")), "rule check pill");
  assert((await p.btn("Open it again…").count()) === 1 && (await p.btn("Close it now").count()) === 0, "buttons when closed");
});

test("security: a failed check leaves the port open and says why; trying again in the same window works", async (env) => {
  const p = await openSec(env);
  const sec = monitor(p).sec;
  // 1. the server's own test failed (answer 200 with ok:false)
  sec.failClose = "ok";
  await p.btn("Close it now").click();
  let d = p.dlg(); await d.waitFor();
  await p.btn("Close the port and start the check", d).click();
  await p.waitText(/Remote Desktop was left open because the test connection did not work\./, ".dbox");
  assert((await d.locator(".tick.no").count()) === 1, "the failed step needs a cross");
  assert(/The test connection did not work/.test(await d.locator("ul.steps").innerText()), "failed step text");
  await p.btn("Cancel", d).click(); await d.waitFor({ state: "detached" });
  eq(await title(p), "Remote Desktop is open to the internet", "the port stayed open");
  // 2. the same, answered with an error status that still carries the steps
  sec.failClose = "http";
  await p.btn("Close it now").click(); d = p.dlg(); await d.waitFor();
  await p.btn("Close the port and start the check", d).click();
  await p.waitText(/Remote Desktop was left open because the test connection did not work\./, ".dbox");
  assert((await d.locator(".tick.no").count()) === 1, "the failed step needs a cross (error status)");
  await p.btn("Cancel", d).click(); await d.waitFor({ state: "detached" });
  // 3. the check through the cloud service failed: the server is not asked to close anything
  sec.failClose = false; env.mock.linkFail = true;
  const closes = () => secCalls(p).filter((c) => c.body.action === "close").length;
  const before = closes();
  await p.btn("Close it now").click(); d = p.dlg(); await d.waitFor();
  await p.btn("Close the port and start the check", d).click();
  await p.waitText(/Remote Desktop was left open because the connection check did not pass\./, ".dbox");
  assert(/The address of this server is missing/.test(await d.locator("ul.steps").innerText()), "link check steps");
  eq(closes(), before, "the server was asked to close although the connection check failed");
  // 4. fixed: the same window tries again from the start
  env.mock.linkFail = false;
  await p.btn("Close the port and start the check", d).click();
  await d.waitFor({ state: "detached" });
  await until(async () => /Confirm that you can still connect/.test(await title(p)), "the waiting card");
  eq(closes(), before + 1, "closing requests");
});

test("security: without the test, the port closes at once and stays closed", async (env) => {
  const p = await openSec(env);
  await swOf(p, "Test before closing").click();
  await p.waitMsg(/^Saved\.$/);
  eq(secCalls(p).map((c) => c.body), [{ action: "settings", testBeforeClosing: false }], "request");
  await until(async () => (await swOf(p, "Test before closing").getAttribute("aria-checked")) === "false", "the switch to stay off");
  await p.btn("Close it now").click();
  const d = p.dlg(); await d.waitFor();
  assert(/Test before closing is off\. The port closes at once and stays closed\./.test(await d.innerText()), "warning");
  assert((await d.locator("ul.steps").count()) === 0, "steps are shown although the test is off");
  await p.btn("Close the port", d).click();
  await d.waitFor({ state: "detached" });
  await p.waitMsg(/^Remote Desktop is closed to the internet\.$/);
  await until(async () => (await title(p)) === "Remote Desktop is closed to the internet", "the closed card");
  eq(secCalls(p).slice(-1)[0].body, { action: "close", test: false }, "close request");
  assert((await p.page.locator("#sec-left").count()) === 0, "a countdown is shown although nothing is waiting");
});

test("security: a waiting port opens again by itself, or when you ask", async (env) => {
  env.mock.state.monitors.office.sec.mode = "closed";
  env.mock.state.monitors.office.sec.pendingUntil = new Date(Date.now() + 2500).toISOString();
  const p = await openSec(env);
  assert(/Confirm that you can still connect/.test(await title(p)), "starts waiting");
  assert(/^\(\d:\d\d left\)$|^\(opening again now\)$/.test(await p.text("#sec-left")), "countdown text");
  await until(async () => (await title(p)) === "Remote Desktop is open to the internet", "the port to open again by itself", 12000);
  // and by hand
  env.mock.state.monitors.office.sec.mode = "closed";
  env.mock.state.monitors.office.sec.pendingUntil = new Date(Date.now() + 5 * 60000).toISOString();
  await p.btn("Refresh").click();
  await until(async () => /Confirm that you can still connect/.test(await title(p)), "the waiting card again");
  await p.btn("Open it again").click();
  await p.waitMsg(/^Remote Desktop is open to the internet again\.$/);
  await until(async () => (await title(p)) === "Remote Desktop is open to the internet", "the open card");
  eq(secCalls(p).slice(-1)[0].body, { action: "reopen" }, "reopen request");
});

test("security: the countdown runs down on the page's clock", async (env) => {
  env.mock.state.monitors.office.sec.mode = "closed";
  env.mock.state.monitors.office.sec.pendingUntil = new Date(Date.now() + 5 * 60000).toISOString();
  const p = await openSec(env, { clock: true });
  const t0 = await p.text("#sec-left");
  assert(/^\(([45]):\d\d left\)$/.test(t0), "countdown at the start: " + t0);
  await p.page.clock.runFor(61000);
  await sleep(200);
  const t1 = await p.text("#sec-left");
  assert(/^\(([34]):\d\d left\)$/.test(t1) && t1 !== t0, "countdown a minute later: " + t1);
});

test("security: only allowed addresses — choose them, change them, open the port again", async (env) => {
  const p = await openSec(env);
  await p.btn("Allow some addresses…").click();
  const d = p.dlg(); await d.waitFor();
  eq(norm(await d.locator("h3").innerText()), "Allow some addresses", "title");
  await p.btn("Only allow these addresses", d).click();
  await p.waitText(/Add at least one address\./, ".dbox");
  await d.getByLabel("Allowed addresses").fill("999.1.1.1");
  await p.btn("Only allow these addresses", d).click();
  await p.waitText(/“999\.1\.1\.1” is not an address like 45\.249\.164\.12 or a range like 45\.249\.164\.0\/24\./, ".dbox");
  await d.getByLabel("Allowed addresses").fill("");
  await p.btn("Add addresses users signed in from", d).click();
  await p.waitText(/Added 2 addresses your users signed in from\. Check them, then save\./, ".dbox");
  eq((await d.getByLabel("Allowed addresses").inputValue()).split("\n"), ["88.214.25.124", "203.0.113.58"], "addresses taken from the sign-ins");
  await p.btn("Add addresses users signed in from", d).click();
  await p.waitText(/No other public addresses were found in the last 30 days of sign-ins\./, ".dbox");
  await d.getByLabel("Allowed addresses").fill("88.214.25.124\n203.0.113.58, 45.249.164.0/24\n88.214.25.124");
  await p.btn("Only allow these addresses", d).click();
  await d.waitFor({ state: "detached" });
  await p.waitMsg(/^Remote Desktop now accepts direct connections only from 3 addresses\.$/);
  eq(secCalls(p).slice(-1)[0].body, { action: "allowlist", addresses: ["88.214.25.124", "203.0.113.58", "45.249.164.0/24"] }, "request (no duplicates)");
  await until(async () => (await title(p)) === "Remote Desktop only accepts allowed addresses", "the allow-list card");
  eq(norm(await card(p).locator(".std").innerText()), "Port 3389 accepts connections only from 88.214.25.124, 203.0.113.58, 45.249.164.0/24. Everyone else is refused before they can try a password. 4,812 failed sign-ins from outside in the last 24 hours.", "text");
  eq(await card(p).locator("button").allInnerTexts(), ["Close it now", "Change addresses…", "Open it again…"], "buttons");
  // change: long lists are shortened
  await p.btn("Change addresses…").click();
  const d2 = p.dlg(); await d2.waitFor();
  eq(norm(await d2.locator("h3").innerText()), "Change the allowed addresses", "title of the change dialog");
  eq((await d2.getByLabel("Allowed addresses").inputValue()).split("\n").length, 3, "current addresses are filled in");
  await d2.getByLabel("Allowed addresses").fill("1.1.1.1\n2.2.2.2\n3.3.3.3\n4.4.4.4\n5.5.5.5");
  await p.btn("Only allow these addresses", d2).click();
  await d2.waitFor({ state: "detached" });
  await until(async () => /only from 1\.1\.1\.1, 2\.2\.2\.2, 3\.3\.3\.3 and 2 more\./.test(norm(await card(p).locator(".std").innerText())), "the shortened list");
  // open again, with a warning
  await p.btn("Open it again…").click();
  const d3 = p.dlg(); await d3.waitFor();
  assert(/4,812 sign-ins failed from outside in the last 24 hours/.test(await d3.innerText()), "the open-again warning");
  await p.btn("Open it again", d3).click();
  await d3.waitFor({ state: "detached" });
  await p.waitMsg(/^Remote Desktop is open to the internet again\.$/);
  await until(async () => (await title(p)) === "Remote Desktop is open to the internet", "the open card");
});

test("security: emergency access for 30 minutes", async (env) => {
  const p = await openSec(env);
  await p.btn("Open for 30 minutes…").click();
  const d = p.dlg(); await d.waitFor();
  eq(norm(await d.locator("h3").innerText()), "Emergency access", "title");
  await until(async () => (await d.getByLabel("Allow this address").inputValue()) === "49.36.112.20", "the address of this PC to be filled in");
  assert(/This is the address you are using now\./.test(await d.innerText()), "note");
  assert(await d.getByLabel("E-mail the other admins when it opens and when it ends").isChecked(), "mail default");
  await d.getByLabel("Allow this address").fill("192.168.1.5");
  await p.btn("Open for 30 minutes", d).click();
  await p.waitText(/Enter the public address you will connect from, like 49\.36\.112\.20\./, ".dbox");
  assert(!secCalls(p).some((c) => c.body.action === "emergency"), "a private address was sent");
  await d.getByLabel("Allow this address").fill("49.36.112.20");
  await d.getByLabel("E-mail the other admins when it opens and when it ends").uncheck();
  await p.btn("Open for 30 minutes", d).click();
  await d.waitFor({ state: "detached" });
  await p.waitMsg(/^Emergency access is open to 49\.36\.112\.20 for 30 minutes\.$/);
  eq(secCalls(p).slice(-1)[0].body, { action: "emergency", on: true, address: "49.36.112.20", minutes: 30, notify: false }, "request");
  const emText = async () => norm(await p.page.locator(".sn", { hasText: "Emergency access" }).innerText());
  await until(async () => /Open until .+ · 49\.36\.112\.20/.test(await emText()) && /End now$/.test(await emText()), "the open emergency pill");
  await p.btn("End now").click();
  await p.waitMsg(/^Emergency access ended\.$/);
  eq(secCalls(p).slice(-1)[0].body, { action: "emergency", on: false }, "end request");
  await until(async () => (await p.btn("Open for 30 minutes…").count()) === 1, "the open button to come back");
});

test("security: emergency access when the address of this PC is not known, and for any address", async (env) => {
  env.mock.state.whoami = "";
  const p = await openSec(env);
  await p.btn("Open for 30 minutes…").click();
  const d = p.dlg(); await d.waitFor();
  await p.waitText(/Type the public address you will connect from\./, ".dbox");
  eq(await d.getByLabel("Allow this address").inputValue(), "", "address field");
  await p.btn("Cancel", d).click();
  // the server's own window can open it for any address; the page shows that in words
  monitor(p).sec.emergency = { on: true, until: new Date(Date.now() + 20 * 60000).toISOString(), address: "any" };
  await p.btn("Refresh").click();
  await until(async () => /Open until .+ · any address/.test(norm(await p.page.locator(".sn", { hasText: "Emergency access" }).innerText())), "the pill for any address");
});

test("security: the safety switches, Check now and Restart link", async (env) => {
  const p = await openSec(env);
  await swOf(p, "Link watchdog").click();
  await p.waitMsg(/^Saved\.$/);
  eq(secCalls(p).slice(-1)[0].body, { action: "settings", watchdog: false }, "watchdog request");
  await until(async () => (await swOf(p, "Link watchdog").getAttribute("aria-checked")) === "false", "watchdog switch to stay off");
  await swOf(p, "Link watchdog").click();
  await until(async () => (await swOf(p, "Link watchdog").getAttribute("aria-checked")) === "true", "watchdog switch to go on");
  // open port: nothing to check
  const before = secCalls(p).length;
  await p.btn("Check now").click();
  await p.waitMsg(/^The port is open, so there is no rule to check\.$/);
  eq(secCalls(p).length, before, "a request was made although there is no rule to check");
  // closed port
  monitor(p).sec.mode = "closed";
  await p.btn("Refresh").click();
  await until(async () => (await title(p)) === "Remote Desktop is closed to the internet", "the closed card");
  await p.btn("Check now").click();
  await p.waitMsg(/^The port rule is in effect\.$/);
  eq(secCalls(p).slice(-1)[0].body, { action: "check" }, "check request");
  // restart the link: asks first
  await p.btn("Restart link").click();
  let d = p.dlg(); await d.waitFor();
  eq(norm(await d.locator("h3").innerText()), "Restart the SI Remote link?", "question");
  await p.btn("Cancel", d).click(); await d.waitFor({ state: "detached" });
  assert(!secCalls(p).some((c) => c.body.action === "restart-link"), "Cancel restarted the link");
  await p.btn("Restart link").click(); d = p.dlg(); await d.waitFor();
  await p.btn("Restart link", d).click();
  await p.waitMsg(/^SI Remote link restarted\. PCs reconnect within a minute\.$/);
  eq(secCalls(p).slice(-1)[0].body, { action: "restart-link" }, "restart request");
});

test("security: block and unblock an address, and the automatic block", async (env) => {
  const p = await openSec(env);
  await p.btn("Block", rowOf(p, "185.220.101.7")).click();
  await p.waitMsg(/^185\.220\.101\.7 is blocked\.$/);
  eq(secCalls(p).slice(-1)[0].body, { action: "block", ip: "185.220.101.7" }, "block request");
  await until(async () => /Blocked for 24 hours Unblock$/.test(norm(await rowOf(p, "185.220.101.7").innerText())), "the row to say blocked");
  await p.btn("Unblock", rowOf(p, "88.214.25.124")).click();
  await p.waitMsg(/^88\.214\.25\.124 is no longer blocked\.$/);
  eq(secCalls(p).slice(-1)[0].body, { action: "unblock", ip: "88.214.25.124" }, "unblock request");
  await until(async () => /Not blocked Block$/.test(norm(await rowOf(p, "88.214.25.124").innerText())), "the row to say not blocked");
  await swOf(p, "Block automatically for 24 hours").click();
  await p.waitMsg(/^Saved\.$/);
  eq(secCalls(p).slice(-1)[0].body, { action: "settings", autoBlock: false }, "auto-block request");
  // a very large count is only known to be at least that much
  monitor(p).sec.failed24h = 20000; monitor(p).sec.offenders[0].n = 20000;
  await p.btn("Refresh").click();
  await until(async () => /20,000 or more failed sign-ins from outside/.test(norm(await card(p).locator(".std").innerText())), "the lower-bound wording");
  assert(/^88\.214\.25\.124 .* 20,000 or more /.test(norm(await rowOf(p, "88.214.25.124").innerText())), "offender count wording");
});

test("security: people signed in without SI Remote — sign off, block the address", async (env) => {
  const p = await openSec(env);
  await p.btn("Sign off").click();
  let d = p.dlg(); await d.waitFor();
  eq(norm(await d.locator("h3").innerText()), "Sign off temp_user?", "question");
  await p.btn("Cancel", d).click(); await d.waitFor({ state: "detached" });
  assert(!p.calls().some((c) => c.path === "/api/session"), "Cancel signed someone off");
  await p.btn("Sign off").click(); d = p.dlg(); await d.waitFor();
  await p.btn("Sign off", d).click(); await d.waitFor({ state: "detached" });
  await p.waitMsg(/^temp_user was signed off\.$/);
  eq(p.calls().filter((c) => c.path === "/api/session").map((c) => c.body), [{ action: "signoff", sessionId: 3, user: "temp_user" }], "sign-off request");
  // the row stays, now saying so, even though the server no longer lists the session
  await until(async () => /^temp_user .* Signed off at .+$/.test(norm(await p.page.locator(".r.g-ses").first().innerText())), "the signed-off row");
  assert((await p.page.locator(".r.g-ses button").count()) === 0, "buttons stay on a signed-off row");
  // block the address of a new one
  monitor(p).sec.direct = [{ user: "guest2", pc: "LAPTOP-X", address: "198.51.100.23", since: new Date().toISOString(), sessionId: 9 }, { user: "ghost", pc: "", address: "", since: new Date().toISOString(), sessionId: 10 }];
  await p.btn("Refresh").click();
  await until(async () => /guest2/.test(await p.text(".card:has-text('Signed in without SI Remote')")), "the new sessions");
  assert(await p.btn("Block address", p.page.locator(".r.g-ses", { hasText: "ghost" })).isDisabled(), "Block address is usable without an address");
  await p.btn("Block address", p.page.locator(".r.g-ses", { hasText: "guest2" })).click();
  d = p.dlg(); await d.waitFor();
  eq(norm(await d.locator("h3").innerText()), "Block 198.51.100.23?", "question");
  await p.btn("Block address", d).click(); await d.waitFor({ state: "detached" });
  await p.waitMsg(/^198\.51\.100\.23 is blocked\.$/);
  eq(secCalls(p).slice(-1)[0].body, { action: "block", ip: "198.51.100.23" }, "block request");
  await until(async () => /^198\.51\.100\.23 .* 0 .* Blocked for 24 hours Unblock$/.test(norm(await rowOf(p, "198.51.100.23").innerText())), "a blocked address with no failed attempts");
});

test("security: the e-mail switches", async (env) => {
  const p = await openSec(env);
  const box = (n) => p.page.locator(".card", { hasText: "E-mail the admins when" }).first().locator("label.chk input").nth(n);
  await box(1).uncheck();
  await p.waitMsg(/^Saved\.$/);
  eq(secCalls(p).slice(-1)[0].body, { action: "settings", mail: { m1: true, m2: false, m3: true, m4: true, m5: true } }, "request");
  await until(async () => !(await box(1).isChecked()), "the box to stay unchecked");
  await box(4).uncheck();
  await p.waitMsg(/^Saved\.$/);
  eq(secCalls(p).slice(-1)[0].body.mail, { m1: true, m2: false, m3: true, m4: true, m5: false }, "second request");
  await box(1).check();
  await until(async () => secCalls(p).slice(-1)[0].body.mail && secCalls(p).slice(-1)[0].body.mail.m2 === true, "the box to be saved again");
});

test("security: a failed action says why and the page stays usable", async (env) => {
  const p = await openSec(env);
  monitor(p).sec.mode = "closed";
  await p.btn("Refresh").click();
  await until(async () => (await title(p)) === "Remote Desktop is closed to the internet", "the closed card");
  // only the POST of the button fails: the page's own 20-second refresh of this card must not use the failure up first
  env.mock.state.failNext = { prefix: "/server/office/dash/api/security", method: "POST", code: 503, error: "SI Remote could not check the port rule just now." };
  await p.btn("Check now").click();
  await p.waitMsg(/could not check the port rule just now/, 12000);
  await until(() => p.btn("Check now").isEnabled(), "the button to be enabled again after a failure");
  await p.btn("Check now").click();
  await p.waitMsg(/^The port rule is in effect\.$/, 12000);
});

test("security: a normal admin can use the page and sees no address of the server", async (env) => {
  env.mock.state.me = { email: "manager@solutioninfotech.in", role: "admin", superAdmins: [env.mock.state.me.email], via: "link", version: "1.6", features: { usb: true, network: true }, device: null };
  env.mock.state.assigned = ["office"];
  const p = await open(env, { mode: "portal", hash: SEC });
  await p.waitText(/Repeat offenders/i, "#content");
  await p.btn("Close it now").click();
  const d = p.dlg(); await d.waitFor();
  await p.btn("Cancel", d).click();
  const txt = await p.body();
  assert(!/203\.0\.113\.10|example-rdp|tunnel|cloudflare|https?:\/\//i.test(txt), "the page shows an address or a forbidden word");
});

test("security: a phone-sized window shows the same page without sideways scrolling", async (env) => {
  const p = await openSec(env, { w: 390, h: 844, touch: true });
  let o = await p.overflow(); assert(o.sw <= o.iw + 1, "page is wider than the window");
  assert((await p.page.locator(".r.g-off").first().evaluate((e) => e.getBoundingClientRect().right <= window.innerWidth)), "an offender row sticks out");
  await p.btn("Close it now").tap();
  const d = p.dlg(); await d.waitFor();
  const r = await d.evaluate((e) => { const b = e.getBoundingClientRect(); return [b.left >= 0, b.right <= window.innerWidth]; });
  eq(r, [true, true], "the dialog fits the window");
  await p.btn("Close the port and start the check", d).tap();
  await d.waitFor({ state: "detached" });
  await until(async () => /Confirm that you can still connect/.test(await title(p)), "the waiting card");
  o = await p.overflow(); assert(o.sw <= o.iw + 1, "page is wider than the window after closing");
});
