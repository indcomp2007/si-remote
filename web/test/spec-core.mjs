// Window, tabs, routing, sign-out, polling and the "no address, no provider name" rules.
import { test, open, until, sleep, assert, eq, SUPER, FORBIDDEN_WORDS } from "./harness.mjs";

const ALL_TABS = ["dashboard", "network", "pcs", "users", "winusers", "security", "backup", "key", "admins", "activity", "details"];
const LOCAL_TABS = ["dashboard", "network", "users", "winusers", "security", "backup", "details"];

async function settle(p) {
  await until(async () => (await p.page.locator("#content .skel").count()) === 0, "the tab to finish loading", 9000);
  await sleep(120);
}

for (const [label, w, h] of [["desktop", 1280, 800], ["phone", 390, 844]]) {
  for (const mode of ["console", "portal"]) {
    test(`${mode} ${label}: every tab opens and fits the window`, async (env) => {
      const p = await open(env, { mode, w, h, touch: label === "phone" });
      for (const id of ALL_TABS) {
        await p.tab(id); await settle(p);
        const o = await p.overflow();
        assert(o.sw <= o.iw + 1, `${id}: the page is wider than the window (${o.sw} > ${o.iw})`);
        const txt = await p.text("#content");
        assert(txt.trim().length > 20, `${id}: the tab is empty`);
      }
      for (const v of ["#/console", "#/console/devices", "#/console/activity"]) {
        await p.goHash(v); await sleep(500);
        const o = await p.overflow();
        assert(o.sw <= o.iw + 1, `${v}: the page is wider than the window (${o.sw} > ${o.iw})`);
      }
    });
  }
  test(`local ${label}: the one-server window has only its own tabs`, async (env) => {
    const p = await open(env, { mode: "local", w, h, touch: label === "phone" });
    const ids = await p.page.locator(".tabs .tab").evaluateAll((els) => els.map((e) => e.getAttribute("data-tab")));
    eq(ids, LOCAL_TABS, "the tabs of the one-server window");
    assert((await p.page.locator(".left").count()) === 0, "there is a server list in the one-server window");
    assert((await p.text("#hd")).indexOf("Sign out") < 0, "the one-server window has a Sign out button");
    for (const id of LOCAL_TABS) {
      await p.tab(id); await settle(p);
      const o = await p.overflow();
      assert(o.sw <= o.iw + 1, `${id}: the page is wider than the window (${o.sw} > ${o.iw})`);
    }
  });
}

test("console: header, server list, tabs and the first requests", async (env) => {
  const p = await open(env);
  const hd = await p.text("#hd");
  assert(hd.includes(SUPER) && /Super-admin/.test(hd) && /4 servers/.test(hd), "header says who and how many servers: " + hd);
  eq(await p.page.locator(".lrow").count(), 4, "servers in the list");
  // 2.8: the server's home has one tile per section (Network sits in Security), and a section offers only its own pages
  await p.goHash("#/s/office/home");
  await until(async () => (await p.page.locator(".stiles .stile").count()) === 7, "the seven section tiles");
  await p.tab("security");
  await until(async () => (await p.page.locator(".tabs .tab").count()) === 2, "Security and Network in the Security section (Network appears once the server says it is on)");
  await p.tab("dashboard");
  assert(/Office_Srever/.test(await p.text(".top")), "the open server is named");
  await p.waitCall((c) => c.path === "/server/office/wake", "the wake-up nudge");
  // a search narrows the list
  await p.page.fill("#srvq", "tally");
  eq(await p.page.locator(".lrow").count(), 1, "servers after searching for 'tally'");
  await p.page.fill("#srvq", "zzz");
  assert(/No server matches/.test(await p.text("#llist")), "empty search says so");
  await p.page.fill("#srvq", "");
  // choosing another server keeps the tab
  await p.tab("security");
  await p.page.locator(".lrow", { hasText: "Tally-SolutionInfotech_Personal" }).click();
  await p.page.waitForFunction(() => location.hash === "#/s/tally/security");
  await p.waitText(/closed to the internet/, "#content");
});

test("deep links: unknown server falls back, tabs are remembered", async (env) => {
  const p = await open(env, { hash: "#/s/nope/dashboard" });
  await p.waitMsg(/not on your list/);
  await p.waitText(/Who is using the server now/, "#content");
  await p.goHash("#/s/tally/pcs");
  await p.waitText(/1 allowed/, "#content");
  // reload keeps the place
  await p.page.reload(); await p.ready();
  assert(/#\/s\/tally\/pcs/.test(p.page.url()), "the address in the bar is kept after a reload");
  await p.waitText(/PERSONAL-1/, "#content");
});

test("ArrowRight and ArrowLeft move between tabs", async (env) => {
  const p = await open(env, { hash: "#/s/office/security" });   // 2.8: the arrows move between the pages of one section
  await p.page.waitForSelector('.tab[data-tab="network"]');      // the Network tab appears when the server's live numbers say it is on
  await p.page.locator('.tab[data-tab="security"]').focus();
  await p.page.keyboard.press("ArrowRight");
  await p.page.waitForSelector('.tab.on[data-tab="network"]');
  await p.page.keyboard.press("ArrowLeft");
  await p.page.waitForSelector('.tab.on[data-tab="security"]');
});

test("what a monitor sends is only ever shown as text", async (env) => {
  const evil = '<img src=x onerror="window.__xss=1">';
  env.mock.state.subs.office.label = evil + " server";
  const m = env.mock.state.monitors.office;
  m.live.snapshot.users[0].user = evil;
  m.live.snapshot.users[0].client = "<b>PC</b>";
  m.net.devices[2].name = '"><script>window.__xss=2</script>';
  const p = await open(env);
  await p.waitText(/Who is using the server now/, "#content");
  await p.waitText(/<img src=x/, "#content");
  await p.tab("network"); await settle(p);
  await p.waitText(/<script>window.__xss=2/, "#content");
  eq(await p.page.evaluate(() => window.__xss), undefined, "window.__xss (script ran)");
  assert((await p.page.locator("#content img").count()) === 0, "an <img> was created from text");
});

/* ───────── sign-out, ended sessions, the app that shows the page ───────── */
test("console: Sign out leaves through the access page", async (env) => {
  const p = await open(env);
  let hit = "";
  await p.page.route("**/cdn-cgi/access/logout", (r) => { hit = r.request().url(); r.fulfill({ status: 200, contentType: "text/html", body: "<p>bye</p>" }); });
  await p.btn("Sign out", p.page.locator("#hd")).click();
  await until(() => /cdn-cgi\/access\/logout/.test(hit), "the sign-out request");
});

test("app: Sign out asks the app and does not sign out by itself", async (env) => {
  for (const host of ["windows", "phone"]) {
    const p = await open(env, { mode: "portal", host });
    await p.btn("Sign out", p.page.locator("#hd")).click();
    await until(async () => (await p.page.evaluate(() => window.__posts)).length > 0, "the message to the app");
    eq(await p.page.evaluate(() => window.__posts), [{ type: "signout" }], "messages to the " + host + " app");
    assert(!p.calls().some((c) => c.path === "/logout"), "the page called /logout itself in the " + host + " app");
    assert((await p.page.locator(".tabs .tab").count()) >= 1, "the page stayed open until the app decides");
  }
});

test("portal in a browser: Sign out ends the session and says so", async (env) => {
  const p = await open(env, { mode: "portal" });
  await p.btn("Sign out", p.page.locator("#hd")).click();
  await p.waitCall((c) => c.path === "/logout", "POST /logout");
  await p.waitText(/Signed out[\s\S]*close this page/i, "#app");
});

test("app: a session that ended shows a plain sentence and tells the app", async (env) => {
  env.mock.state.failNext = { prefix: "/servers", code: 401, error: "x" };
  const p = await open(env, { mode: "portal", host: "windows", wait: false });
  await p.page.waitForSelector(".gate .card h1");
  await p.waitText(/Signed out[\s\S]*Your session has ended\. Open Admin again from SI Remote\./, "#app");
  eq(await p.page.evaluate(() => window.__posts), [{ type: "expired" }], "messages to the app");
});

/* ───────── polling: how often the page asks the servers ───────── */
async function liveReads(p) { return p.reads((r) => r.path === "/api/live").length; }

test("wake-up: the PCs are asked to report quickly only while the PCs tab is open", async (env) => {
  const p = await open(env, { clock: true });
  const wakes = () => p.calls().filter((c) => c.path === "/server/office/wake");
  await p.waitCall((c) => c.path === "/server/office/wake", "the wake-up nudge");
  await p.waitText(/Who is using the server now/, "#content");
  assert(wakes().length >= 1 && wakes().every((c) => !(c.body && c.body.pcs)), "a page other than the PCs tab asked the PCs to report quickly");
  await p.tab("pcs"); await sleep(400);
  assert(wakes().some((c) => c.body && c.body.pcs === true), "the PCs tab did not ask the PCs to report quickly");
  let n = wakes().length;
  await p.page.clock.runFor(61000); await sleep(500);
  assert(wakes().length > n && wakes().slice(n).every((c) => c.body && c.body.pcs === true), "while the PCs tab stays open the request is repeated each minute");
  await p.tab("security"); await settle(p); await sleep(300);
  n = wakes().length;
  await p.page.clock.runFor(61000); await sleep(500);
  assert(wakes().length > n && wakes().slice(n).every((c) => !(c.body && c.body.pcs)), "on another tab the repeated request no longer asks for it");
});

test("polling: the Dashboard about every 8 seconds, other tabs every 15, nothing while hidden", async (env) => {
  const p = await open(env, { clock: true });
  await p.waitText(/Who is using the server now/, "#content");
  await sleep(300);
  let before = await liveReads(p);
  await p.page.clock.runFor(60000); await sleep(600);
  let n = (await liveReads(p)) - before;
  assert(n >= 6 && n <= 9, `Dashboard asked ${n} times in 60 s (expected 6 to 9)`);
  // another tab: slower
  await p.tab("pcs"); await sleep(400);
  before = await liveReads(p);
  await p.page.clock.runFor(60000); await sleep(600);
  n = (await liveReads(p)) - before;
  assert(n >= 3 && n <= 5, `PCs tab asked ${n} times in 60 s (expected 3 to 5)`);
  // nothing for tabs that are not open
  assert(p.reads((r) => r.path === "/api/security").length === 0, "Security was asked about while another tab was open");
  assert(p.reads((r) => r.path === "/api/network").length === 0, "Network was asked about while another tab was open");
  // a hidden window stays quiet
  await p.page.evaluate(() => { Object.defineProperty(document, "hidden", { configurable: true, get: () => true }); });
  before = p.reads().length;
  await p.page.clock.runFor(120000); await sleep(500);
  eq(p.reads().length - before, 0, "requests made by a hidden window");
  // and wakes up when shown again
  await p.page.evaluate(() => { Object.defineProperty(document, "hidden", { configurable: true, get: () => false }); document.dispatchEvent(new Event("visibilitychange")); });
  await until(() => p.reads().length > before, "a refresh when the window is shown again");
});

test("polling: Network 20 s, Security 20 s, PCs tab only while a PC is waiting", async (env) => {
  const p = await open(env, { clock: true });
  await p.tab("network"); await settle(p); await sleep(300);
  let before = p.reads((r) => r.path === "/api/network").length;
  await p.page.clock.runFor(60000); await sleep(600);
  let n = p.reads((r) => r.path === "/api/network").length - before;
  assert(n >= 2 && n <= 4, `Network asked ${n} times in 60 s (expected 2 to 4)`);
  await p.tab("security"); await settle(p); await sleep(300);
  before = p.reads((r) => r.path === "/api/security").length;
  await p.page.clock.runFor(60000); await sleep(600);
  n = p.reads((r) => r.path === "/api/security").length - before;
  assert(n >= 2 && n <= 4, `Security asked ${n} times in 60 s (expected 2 to 4)`);
  // the PC list is refreshed every 15 s only while a PC has not caught up
  const details = async () => p.reads((r) => r.path === "(detail)").length;
  await p.tab("pcs"); await sleep(400);
  before = await details();
  await p.page.clock.runFor(60000); await sleep(600);
  n = (await details()) - before;
  assert(n >= 3 && n <= 5, `PCs tab reloaded the PC list ${n} times in 60 s while two PCs were waiting (expected 3 to 5)`);
  // when nobody is waiting, it stops
  for (const pc of env.mock.state.detail.office.pcs) pc.usbApplied = pc.usb;
  await p.btn("Refresh", p.page.locator(".top")).click(); await sleep(600);
  before = await details();
  await p.page.clock.runFor(60000); await sleep(600);
  n = (await details()) - before;
  assert(n <= 1, `PCs tab kept reloading the PC list (${n} times) with no PC waiting`);
});

/* ───────── no address and no provider name in the apps ───────── */
test("app: no web address, provider name, server address or 'tunnel' anywhere, for a super-admin", async (env) => {
  const p = await open(env, { mode: "portal" });
  const seen = [];
  const scan = async (where) => { const t = await p.body(); seen.push(where); const bad = t.match(FORBIDDEN_WORDS) || t.match(/example-rdp\.test/i) || t.match(/203\.0\.113\.(10|99|5|77)\b/); assert(!bad, `${where} shows "${bad && bad[0]}"`); };
  for (const id of ALL_TABS) { await p.tab(id); await settle(p); await scan("tab " + id); }
  await p.goHash("#/console"); await sleep(500); await scan("console");
  await p.btn("Review").click(); await p.dlg().waitFor(); await scan("approve dialog"); await p.btn("Cancel", p.dlg()).click();
  await p.goHash("#/console/devices"); await sleep(500); await scan("devices");
  await p.goHash("#/console/activity"); await sleep(500); await scan("activity log");
  eq(seen.length, ALL_TABS.length + 4, "views scanned");
  // the e-mail-free parts of what the page itself contains
  const html = await p.page.content();
  assert(!/cloud\s?flare/i.test(html.replace(/<script[\s\S]*?<\/script>/g, "")), "the markup names a provider");
});

test("app: a normal admin sees no address, no console tools and no super-admin buttons", async (env) => {
  env.mock.state.me = { email: "manager@solutioninfotech.in", role: "admin", superAdmins: [SUPER], via: "link", version: "1.6", features: { usb: true, network: true }, device: null };
  env.mock.state.assigned = ["office"];
  const p = await open(env, { mode: "portal" });
  const hd = await p.text("#hd");
  assert(/manager@solutioninfotech\.in/.test(hd) && /\bAdmin\b/.test(hd) && !/Super-admin/.test(hd) && /1 server\b/.test(hd), "header: " + hd);
  eq(await p.page.locator(".lrow").count(), 1, "servers in the list");
  assert(!p.calls().some(() => false), "n/a");
  assert(!env.mock.state.reads.some((r) => false), "n/a");
  await p.tab("details"); await settle(p);
  const det = await p.text("#content");
  assert(!/Rename/.test(det) && !/Remove server/.test(det), "a normal admin sees Rename or Remove server");
  assert(!/Remote Desktop address|Public address at setup|Remote Desktop port/.test(det), "address facts: " + det);
  assert(!/203\.0\.113\.10|example-rdp/i.test(det), "details show the server address");
  await p.tab("admins"); await settle(p);
  assert((await p.page.getByRole("button", { name: "Add admin" }).count()) === 0, "a normal admin can add admins");
  assert((await p.page.getByRole("button", { name: "Remove", exact: true }).count()) === 0, "a normal admin can remove admins");
  await p.goHash("#/console"); await sleep(500);
  const con = await p.text(".cwrap");
  assert(/Your servers/.test(con) && !/Waiting for approval|Import old servers|Activity log|example-rdp/i.test(con), "console for a normal admin: " + con.slice(0, 300));
  assert(!env.mock.state.calls.some((c) => /\/pending|\/setups/.test(c.path)), "a normal admin's page asked for super-admin lists");
});

/* ───────── servers that cannot answer ───────── */
test("a server on version 1.5 keeps its Dashboard and says what needs the update", async (env) => {
  const p = await open(env, { hash: "#/s/branch/dashboard" });
  await p.waitText(/Who is using the server now/, "#content");
  await p.waitText(/older version of SI Remote/, "#content");
  const who = await p.text(".r.g-who");
  assert(/Not known/.test(await p.text("#content")), "an old monitor's connection type must not be guessed");
  assert((await p.page.locator('.tabs .tab[data-tab="network"]').count()) === 0, "an old server shows a Network tab");
  for (const id of ["users", "security", "winusers"]) {
    await p.tab(id); await sleep(500);
    assert(/needs an update[\s\S]*(1\.6 update|1\.9)/.test(await p.text("#content")), id + " does not show the update card");
  }
  // the message dialog reports what the old monitor said
  await p.tab("dashboard"); await p.waitText(/Who is using the server now/, "#content");
  await p.page.locator(".r.g-who").first().getByRole("button", { name: /Actions/ }).click();
  await p.page.getByRole("menuitem", { name: /^Send message/ }).click();
  await p.btn("Send message", p.dlg()).click();
  await p.waitText(/Update it to 1\.6/, ".dbox");
});

test("a server whose monitor is older than the cloud service believes shows the update card", async (env) => {
  env.mock.state.monitors.office.old = true;
  const p = await open(env, { hash: "#/s/office/network" });
  await p.waitText(/needs an update/, "#content");
});

test("a server version 1 (no monitor) says why there is nothing to show", async (env) => {
  const p = await open(env, { hash: "#/s/v1/dashboard" });
  await p.waitText(/uses version 1/, "#content");
  await p.tab("key"); await p.waitText(/one shared key/, "#content");
});

test("a server that has not reported for a while offers 'Try anyway'", async (env) => {
  env.mock.state.subs.office.lastSeen = Date.now() - 3 * 3600000;
  const p = await open(env);
  await p.waitText(/not reporting/, "#content");
  const before = await liveReads(p);
  await p.btn("Try anyway").click();
  await p.waitText(/Who is using the server now/, "#content");
  assert((await liveReads(p)) > before, "Try anyway did not ask the server");
});

test("a server that does not answer shows a sentence and a way to try again", async (env) => {
  env.mock.state.down.add("office");
  const p = await open(env);
  await p.waitText(/Not updated: The server did not answer/, "#content");
  await p.goHash("#/s/office/network");
  await p.waitText(/This could not be loaded[\s\S]*did not answer/, "#content");
  env.mock.state.down.clear();
  await p.btn("Try again").click();
  await p.waitText(/10 devices/, "#content");
});

test("the Refresh button asks again and keeps the tab", async (env) => {
  const p = await open(env, { hash: "#/s/office/network" });
  await p.waitText(/10 devices/, "#content");
  const before = p.reads((r) => r.path === "/api/network").length;
  await p.btn("Refresh").click();
  await until(() => p.reads((r) => r.path === "/api/network").length > before, "a new network request");
  assert(/r=\d+/.test(p.reads((r) => r.path === "/api/network").slice(-1)[0].q), "Refresh must bypass any cache");
});
