// SI Remote 2.4 (package A): Copy buttons on the pairing code and the client key, a pairing code made for one server (the selector on the
// Devices page, "Server: X" on such devices), and a page locked to one server by /me.only exactly like window.__sirOnly.
import { test, open, until, sleep, assert, eq, SUPER } from "./harness.mjs";

const norm = (s) => String(s).replace(/\s+/g, " ").trim();
const calls = (p, re) => p.calls().filter((c) => re.test(c.path));
const lines = (p, sel) => p.page.locator(sel).evaluateAll((els) => els.map((e) => e.innerText.replace(/\s+/g, " ").trim()));
const clipboard = (p) => p.page.evaluate(() => navigator.clipboard.readText());
const LOCKED_DEVICE = { id: "d3" + "0".repeat(22), email: "tally@solutioninfotech.in", name: "Tally desk PC", platform: "Windows", createdAt: Date.now() - 2 * 86400000, lastSeen: Date.now() - 1200000, pairedBy: SUPER, current: false, only: "tally" };

/* ═════════ Copy buttons ═════════ */
test("2.4 pairing code: a Copy button puts the code on the clipboard and says Copied", async (env) => {
  const p = await open(env, { hash: "#/console/devices" });
  await p.waitText(/Pair a new device/, ".cwrap");
  await p.btn("Make a pairing code").click();
  await until(async () => (await p.page.locator("#con-pair-code").count()) === 1, "the code");
  eq(norm(await p.text("#con-pair-code")), "K7QX-29MD", "code");
  const copy = p.page.locator('[data-fk="pc-copy"]');
  eq(norm(await copy.innerText()), "Copy", "the button");
  await copy.click();
  await until(async () => norm(await copy.innerText()) === "Copied", "the Copied feedback");
  eq(await clipboard(p), "K7QX-29MD", "clipboard");
  await p.waitMsg(/^Code copied\.$/);
  await until(async () => norm(await copy.innerText()) === "Copy", "the button reads Copy again", 4000);
});

test("2.4 pairing code: without a clipboard the code is selected and the line says to press Ctrl+C", async (env) => {
  const p = await open(env, { hash: "#/console/devices" });
  await p.waitText(/Pair a new device/, ".cwrap");
  await p.btn("Make a pairing code").click();
  await until(async () => (await p.page.locator("#con-pair-code").count()) === 1, "the code");
  await p.page.evaluate(() => {
    Object.defineProperty(navigator, "clipboard", { value: { writeText: () => Promise.reject(new Error("no")) }, configurable: true });
    document.execCommand = () => false;
  });
  await p.page.locator('[data-fk="pc-copy"]').click();
  await p.waitMsg(/^Press Ctrl\+C to copy the selected code\.$/);
  eq(await p.page.evaluate(() => String(getSelection()).trim()), "K7QX-29MD", "the code is selected");
  eq(norm(await p.page.locator('[data-fk="pc-copy"]').innerText()), "Copy", "no Copied feedback when nothing was copied");
});

test("2.4 client key: Copy key puts the key on the clipboard and says Copied", async (env) => {
  const p = await open(env, { hash: "#/s/office/key" });
  await p.page.locator("#keytext").waitFor();
  const key = norm(await p.text("#keytext"));
  const btn = p.page.locator('[data-fk="k-copy"]');
  await btn.click();
  await until(async () => norm(await btn.innerText()) === "Copied", "the Copied feedback");
  eq(await clipboard(p), key, "clipboard");
  await p.waitMsg(/^Key copied\.$/);
  await until(async () => norm(await btn.innerText()) === "Copy key", "the button reads Copy key again", 4000);
});

/* ═════════ a code for one server ═════════ */
test("2.4 pairing code for one server: the selector, the request body and the box", async (env) => {
  const p = await open(env, { hash: "#/console/devices" });
  await p.waitText(/Pair a new device/, ".cwrap");
  const sel = p.page.getByLabel("This code is for");
  const opts = await sel.locator("option").allInnerTexts();
  eq(opts[0], "All servers", "first choice");
  assert(opts.some((o) => /Office/.test(o)) && opts.some((o) => /Tally/.test(o)), "the servers are listed: " + opts.join(" | "));
  eq(await sel.inputValue(), "", "All servers is chosen at first");
  // all servers: the body carries no sub (as before)
  await p.btn("Make a pairing code").click();
  await until(async () => (await p.page.locator("#con-pair-code").count()) === 1, "the code");
  eq(calls(p, /pair\/new/).slice(-1)[0].body, { email: "" }, "no sub when the code is for all servers");
  assert(!/only/.test(norm(await p.text("#con-pair"))), "no server named for a plain code: " + await p.text("#con-pair"));
  // one server
  await sel.selectOption("tally");
  await p.btn("Make a pairing code").click();
  await until(async () => /Tally.* only/.test(norm(await p.text("#con-pair"))), "the box names the server");
  eq(calls(p, /pair\/new/).slice(-1)[0].body, { email: "", sub: "tally" }, "the request carries sub");
  const box = norm(await p.text("#con-pair"));
  assert(/For karan@solutioninfotech\.in · Tally-SolutionInfotech_Personal only · expires in 1[45]:\d\d · works once/.test(box), "box text: " + box);
  eq(await sel.inputValue(), "tally", "the choice is kept after the redraw");
  // the mock refuses an unknown server; the sentence is shown
  env.mock.state.me = Object.assign({}, env.mock.state.me);
  await p.page.evaluate(() => { Con.pairSub = "nosuch"; });
  await p.btn("Make a pairing code").click();
  await p.waitMsg(/^That server is not on the list\.$/);
});

test("2.4 pairing code for one server: an ordinary admin has no selector", async (env) => {
  env.mock.state.me = { email: "manager@solutioninfotech.in", role: "admin", superAdmins: [SUPER], via: "link", version: "1.6", features: { usb: true, network: true }, device: null };
  env.mock.state.assigned = ["office"];
  const p = await open(env, { hash: "#/console/devices" });
  await p.waitText(/Pair a new device/, ".cwrap");
  eq(await p.page.getByLabel("This code is for").count(), 0, "no selector");
  await p.btn("Make a pairing code").click();
  await until(async () => (await p.page.locator("#con-pair-code").count()) === 1, "the code");
  eq(calls(p, /pair\/new/).slice(-1)[0].body, { email: "" }, "body");
});

test("2.4 devices page: a device locked to one server shows Server: <name>", async (env) => {
  env.mock.state.devices.push(LOCKED_DEVICE);
  const p = await open(env, { hash: "#/console/devices" });
  await p.waitText(/All paired devices/, ".cwrap");
  const rows = await lines(p, ".r.g-dev2");
  eq(rows.length, 3, "devices");
  const locked = rows.find((r) => /Tally desk PC/.test(r));
  assert(locked && /Windows · Server: Tally-SolutionInfotech_Personal/.test(locked), "the locked row names its server: " + locked);
  assert(!/Server:/.test(rows.find((r) => /Karan's phone/.test(r))), "a plain device has no Server line");
});

/* ═════════ /me.only locks the page like window.__sirOnly ═════════ */
test("2.4 /me.only: the page is locked to that server (no list, no other servers, no console)", async (env) => {
  env.mock.state.me = Object.assign({}, env.mock.state.me, { only: "office" });
  const p = await open(env, { mode: "portal", hash: "#/s/office/dashboard" });
  await p.page.waitForSelector("#content");
  const t = norm(await p.text("body"));
  eq(await p.page.locator(".left").count(), 0, "no server list");
  assert(!/Tally/.test(t), "the other server is not mentioned: " + t.slice(0, 300));
  eq(await p.page.getByRole("button", { name: "Console", exact: true }).count(), 0, "no Console button");
  eq(await p.page.getByRole("button", { name: "Devices", exact: true }).count(), 0, "no Devices button");
  assert(/Office_Srever/.test(norm(await p.text(".hd .hd-w"))), "the header names the one server: " + await p.text(".hd .hd-w"));
  eq(await p.page.evaluate(() => ONLY), "office", "ONLY comes from /me");
  // no whole-service lists are asked for
  assert(!env.mock.state.gets.some((g) => /^\/pending|^\/setups/.test(g)), "pending and setups are not requested");
  await p.page.evaluate(() => { location.hash = "#/s/tally/dashboard"; });
  await sleep(300);
  assert(!/Tally/.test(norm(await p.text("body"))), "still not shown after a hash change");
  assert(!env.mock.state.gets.some((g) => /^\/server\/tally/.test(g)), "the other server is never requested");
  await p.page.evaluate(() => { location.hash = "#/console/devices"; });
  await sleep(300);
  eq(await p.page.locator(".cbody").count(), 0, "the console route is refused");
  eq(await p.page.locator("#content").count(), 1, "the server stays open");
});

test("2.4 /me.only: a wrong-looking value is ignored; the shortcut's lock still works on its own", async (env) => {
  env.mock.state.me = Object.assign({}, env.mock.state.me, { only: "not a server name!" });
  const p = await open(env, { mode: "portal", hash: "#/s/office/dashboard" });
  await p.page.waitForSelector("#content");
  eq(await p.page.evaluate(() => ONLY), "", "a bad value does not lock the page");
  eq(await p.page.locator(".left").count(), 1, "the server list is there");
  env.mock.state.me = Object.assign({}, env.mock.state.me, { only: null });
  const q = await open(env, { mode: "portal", only: "tally", hash: "#/s/tally/dashboard" });
  await q.page.waitForSelector("#content");
  eq(await q.page.evaluate(() => ONLY), "tally", "the shortcut's server is kept");
  eq(await q.page.locator(".left").count(), 0, "no server list");
});
