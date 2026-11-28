// SI Remote 2.5: the dashboard in the server's own window (mode "local", shown only inside SI Remote Server). The Windows administrator who
// opened it is the server's admin (the monitor says role "admin", main true), and may change everything the monitor holds, like the main
// administrator in the admin app: the Backup and Network pages, the security cards, smooth display, seats, Windows users. Nothing of the cloud
// service is on the page, and nothing is asked of it.
import { test, open, until, sleep, assert, eq } from "./harness.mjs";
import { LOCAL_ME } from "./mock-server.mjs";

const norm = (s) => String(s).replace(/\s+/g, " ").trim();
const ONLY_MAIN = /Only the main administrator/;
const LOCAL_TABS = ["dashboard", "network", "users", "winusers", "security", "backup", "details"];
const CLOUD_TABS = ["pcs", "key", "admins", "activity"];
const tabIds = (p) => p.page.locator(".tabs .tab").evaluateAll((els) => els.map((e) => e.getAttribute("data-tab")));
const swOf = (scope, name) => scope.getByRole("switch", { name, exact: true });
/** The mock's office server is 2.3; the one-session card needs 2.4.2. */
const modern = (env) => { const m = env.mock.state.monitors.office; m.version = "2.4.2"; m.live.version = "2.4.2"; env.mock.state.subs.office.version = "2.4.2"; return m; };
/** Every request the page made went to this server's monitor (/local/api/…): none to the cloud service, none anywhere else. */
function onlyTheMonitor(p) {
  eq(p.mock.strays, [], "requests for things that are not this server's monitor");
  assert(p.reads().every((r) => r.sub === "local") && p.calls().every((c) => c.sub === "local"), "a request went to another server");
}

test("2.5 local: the window's tabs are the server-level ones; nothing is asked of the cloud service", async (env) => {
  const p = await open(env, { mode: "local" });
  eq(await tabIds(p), LOCAL_TABS, "the tabs of the server's own window");
  for (const id of CLOUD_TABS) eq(await p.page.locator('.tab[data-tab="' + id + '"]').count(), 0, "a cloud-service tab (" + id + ") in the server's own window");
  const hd = await p.text("#hd");
  assert(hd.includes(LOCAL_ME.email), "the header names the Windows account that opened the window: " + hd);
  assert(!/Sign out/.test(hd), "a Sign out button in the server's own window");
  eq(await p.page.locator(".left").count(), 0, "a server list in the server's own window");
  // the monitor said who is looking: an admin of this server, with the main administrator's abilities
  const live = p.reads((r) => r.path === "/api/live");
  assert(live.length >= 1, "the live numbers were asked for");
  const says = await p.page.evaluate(() => fetch("api/live").then((r) => r.json()));
  eq([says.role, says.main, says.me], ["admin", true, LOCAL_ME.email], "role, main and name in /api/live");
  for (const id of LOCAL_TABS) { await p.tab(id); await sleep(400); }
  onlyTheMonitor(p);
});

test("2.5 local: the security cards are all there and can be changed, without 'Only the main administrator'", async (env) => {
  modern(env);
  const p = await open(env, { mode: "local", hash: "#/security" });
  for (const id of ["rs-card", "exe-card", "cf-card", "bip-card", "brute-card", "single-card"]) await p.page.locator("#" + id).waitFor();
  await until(async () => !/Loading|…$/.test(norm(await p.text("#brute-card"))), "the wrong-password card", 15000);
  assert(!ONLY_MAIN.test(await p.text("#content")), "a card says only the main administrator can change it");
  // wrong passwords: the switch is live and the monitor accepts the change from the local caller
  const brute = p.page.locator("#brute-card");
  assert(!(await swOf(brute, "Wrong passwords").isDisabled()), "the wrong-password switch is disabled");
  await swOf(brute, "Wrong passwords").click();
  const c = await p.waitCall((x) => x.sub === "local" && x.path === "/api/security" && x.body.action === "bruteSave", "bruteSave from the server's own window");
  eq(c.body.brute.on, false, "the switch was turned off");
  await p.waitMsg(/Wrong passwords are no longer counted/);
  // one session per person
  const single = p.page.locator("#single-card");
  assert(!(await swOf(single, "One session per person").isDisabled()), "the one-session switch is disabled");
  await swOf(single, "One session per person").click();
  await p.waitCall((x) => x.sub === "local" && x.path === "/api/security" && x.body.action === "singleSave", "singleSave from the server's own window");
  // ransomware shield
  await swOf(p.page.locator("#rs-card"), "Ransomware shield").click();
  const r = await p.waitCall((x) => x.sub === "local" && x.path === "/api/ransom", "ransom switch from the server's own window");
  eq(r.body, { action: "save", on: true }, "ransom body");
  // the Unblock buttons of blocked addresses and PCs are offered
  assert((await p.page.getByRole("button", { name: "Unblock", exact: true }).count()) > 0, "no Unblock button for the local administrator");
  onlyTheMonitor(p);
});

test("2.5 local: Backup opens for the local administrator and asks the monitor", async (env) => {
  const p = await open(env, { mode: "local", hash: "#/backup" });
  await until(async () => p.reads((r) => r.sub === "local" && r.path === "/api/backup").length >= 1, "GET /api/backup from the server's own window");
  await until(async () => /Backup/.test(await p.text("#content")) && !/Loading/.test(await p.text("#content")), "the Backup page");
  assert(!ONLY_MAIN.test(await p.text("#content")), "Backup says only the main administrator can use it");
  onlyTheMonitor(p);
});

test("2.5 local: the Network page follows the server's switch, as for the main administrator", async (env) => {
  let p = await open(env, { mode: "local", hash: "#/network" });
  assert((await tabIds(p)).includes("network"), "the Network tab while the page is switched on");
  await until(async () => p.reads((r) => r.sub === "local" && r.path === "/api/network").length >= 1, "GET /api/network from the server's own window");
  await p.ctx.close();
  env.mock.reset();
  env.mock.state.monitors.office.live.network = false;
  p = await open(env, { mode: "local", hash: "#/network" });
  await until(async () => !(await tabIds(p)).includes("network"), "the Network tab to go when the page is switched off");
  eq(p.reads((r) => r.path === "/api/network").length, 0, "requests for the network while it is off");
  assert(await p.page.locator('.tab.on[data-tab="dashboard"]').count() === 1, "the page falls back to the Dashboard");
});

test("2.5 local: Users & access — seats, folders and quotas can be changed; Windows users can be added; smooth display is live", async (env) => {
  const p = await open(env, { mode: "local", hash: "#/users" });
  await p.page.locator("#seat-max").waitFor();
  assert(!(await p.page.locator("#seat-max").isDisabled()), "the seats field is disabled for the local administrator");
  assert(!ONLY_MAIN.test(await p.text("#content")), "Users & access says only the main administrator can change something");
  await p.tab("winusers");
  await p.page.locator(".r.g-wu").first().waitFor();
  eq(await p.page.getByRole("button", { name: "Add user…" }).count(), 1, "the Add user button");
  assert(!/Only the main administrator can change Windows users/.test(norm(await p.text("#content"))), "the Windows users page refuses the local administrator");
  await p.tab("details");
  await p.page.locator("#tune-card").waitFor();
  eq(await p.page.locator("#brand-card").count(), 0, "a sign-in screen card (cloud service) in the server's own window");
  eq(await p.page.locator("#dir-card").count(), 0, "a link card (cloud service) in the server's own window");
  const tune = p.page.locator("#tune-card");
  await until(async () => (await swOf(tune, "Smooth display").count()) === 1, "the smooth-display switch");
  assert(!(await swOf(tune, "Smooth display").isDisabled()), "the smooth-display switch is disabled");
  onlyTheMonitor(p);
});

test("2.5 local: a browser-style sign-in screen is never shown; a lost session says to open the dashboard again from the program", async (env) => {
  const p = await open(env, { mode: "local", hash: "#/security" });
  await p.page.locator("#rs-card").waitFor();
  // the monitor forgot the session (it was restarted): its API answers 401 with JSON, and the page ends the window's session in plain words
  await p.page.route("**/local/api/**", (route) => route.fulfill({ status: 401, contentType: "application/json; charset=utf-8", body: JSON.stringify({ error: "This window's sign-in has ended. Close it and open the dashboard again." }) }));
  await p.page.evaluate(() => { location.hash = "#/users"; });
  await p.waitText(/This window.s sign-in has ended/, "body", 9000);
  const body = await p.body();
  assert(!/http|browser|address/i.test(body), "the ended-session screen mentions a browser or an address: " + body.slice(0, 200));
});
