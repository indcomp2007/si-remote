// Dashboard, Network and PCs.
import { test, open, until, sleep, assert, eq } from "./harness.mjs";

const card = (p, title) => p.page.locator(".card.mb", { has: p.page.getByRole("heading", { name: title, exact: true }) });
const menuOf = async (p, userName, item) => {
  await p.page.locator(".r.g-who", { hasText: userName }).getByRole("button", { name: /Actions/ }).click();
  await p.page.getByRole("menuitem", { name: item }).click();
};

/* ───────────────────────── Dashboard ───────────────────────── */
test("dashboard: live numbers and who is using the server", async (env) => {
  const p = await open(env);
  await p.waitText(/Who is using the server now/, "#content");
  const k = (await p.text(".cards4")).replace(/\s+/g, " ");
  assert(/USERS NOW 4 1 without SI Remote/i.test(k), "users card: " + k);
  assert(/CPU 12% Peak today 27%/i.test(k), "cpu card: " + k);
  assert(/MEMORY 41% 13\.1 of 32 GB/i.test(k), "memory card: " + k);
  assert(/FULLEST DISK 85% D: 850 of 1000 GB/i.test(k), "disk card: " + k);
  const f = (await p.text(".facts")).replace(/\s+/g, " ");
  assert(/SIGN-INS TODAY 7/i.test(f) && /FAILED SIGN-INS TODAY 14/i.test(f) && /RUNNING FOR 5d 3h/i.test(f) && /BROWSERS 420 MB/i.test(f), "facts: " + f);
  eq(await p.page.locator(".r.g-who").count(), 4, "people in the table");
  const direct = (await p.text('.r.g-who:has-text("temp_user")')).replace(/\s+/g, " ");
  assert(/Direct · 203\.0\.113\.58/.test(direct) && /DESKTOP-8KQ2L1M/.test(direct) && !/Workspace/.test(direct), "direct row: " + direct);
  const ws = (await p.text('.r.g-who:has-text("accounts1")')).replace(/\s+/g, " ");
  assert(/SI Remote/.test(ws) && /Workspace/.test(ws) && /Active/.test(ws), "workspace row: " + ws);
  assert(/Disconnected/.test(await p.text('.r.g-who:has-text("priya")')), "disconnected state");
  assert(/Idle/.test(await p.text('.r.g-who:has-text("reception")')), "idle state");
  assert(/Updated/.test(await p.text(".live")), "an 'Updated' time is shown");
});

test("dashboard: send a message, disconnect, sign out", async (env) => {
  const p = await open(env);
  await p.waitText(/Who is using the server now/, "#content");
  // message
  await menuOf(p, "temp_user", /^Send message/);
  const d = p.dlg();
  await d.waitFor();
  assert(/Send a message to temp_user/.test(await d.innerText()), "dialog title");
  await d.locator("textarea").fill("");
  await d.locator("textarea").dispatchEvent("input");
  assert(await p.btn("Send message", d).isDisabled(), "Send is enabled with no text");
  await p.btn("Please sign out", d).click();
  assert(!(await p.btn("Send message", d).isDisabled()), "Send stays disabled after choosing a ready-made line");
  await p.btn("Send message", d).click();
  const c1 = await p.waitCall((c) => c.path === "/api/session" && c.body.action === "message", "message");
  eq(c1.body, { action: "message", sessionId: 3, user: "temp_user", text: "Please sign out now. Maintenance is starting." }, "message request");
  await p.waitMsg(/Message sent to temp_user/);
  await d.waitFor({ state: "detached" });
  // disconnect
  await menuOf(p, "reception", /^Disconnect/);
  const c2 = await p.waitCall((c) => c.path === "/api/session" && c.body.action === "disconnect", "disconnect");
  eq(c2.body, { action: "disconnect", sessionId: 4, user: "reception" }, "disconnect request");
  await p.waitMsg(/reception was disconnected/);
  // sign out asks first
  await menuOf(p, "accounts1", /^Sign out/);
  const q = p.dlg(); await q.waitFor();
  assert(/Sign out accounts1\?/.test(await q.innerText()), "confirmation title");
  await p.btn("Cancel", q).click();
  assert(!p.calls().some((c) => c.body && c.body.action === "signout"), "signed out without asking");
  await menuOf(p, "accounts1", /^Sign out/);
  await p.btn("Sign out", p.dlg()).click();
  const c3 = await p.waitCall((c) => c.path === "/api/session" && c.body.action === "signout", "sign out");
  eq(c3.body, { action: "signout", sessionId: 2, user: "accounts1", reason: "admin" }, "sign-out request");
  await p.waitMsg(/60-second warning/);
});

test("dashboard: a failed action says why, inside the dialog", async (env) => {
  const p = await open(env);
  await p.waitText(/Who is using the server now/, "#content");
  env.mock.state.failNext = { prefix: "/server/office/dash/api/session", code: 502, error: "The server did not answer. It may be switched off, offline or busy. Try again in a moment." };
  await menuOf(p, "reception", /^Send message/);
  await p.btn("Send message", p.dlg()).click();
  await p.waitText(/did not answer/, ".dbox");
  assert(await p.dlg().count() === 1, "the dialog closed after a failure");
});

test("dashboard: sign-in history filters, search, paging and CSV", async (env) => {
  const p = await open(env);
  const hist = card(p, "Sign-in history");
  await p.waitText(/Sign-in history/, "#content");
  await until(async () => (await hist.locator(".r.g-his").count()) > 0, "history rows");
  // 2.9: today only at first, 25 rows a page; a date range, Success / Failed / Other
  const todays = env.mock.state.monitors.office.logins.filter((e) => new Date(e.time).toDateString() === new Date().toDateString());
  eq(await hist.locator(".r.g-his").count(), Math.min(25, todays.length), "today's rows on the first page");
  await p.btn("30 days", hist).click();
  eq(await hist.locator(".r.g-his").count(), 25, "a page of 25 rows");
  assert(/1–25 of 140/.test(await hist.innerText()), "the pager says where you are");
  await p.btn("Next", hist).click();
  assert(/26–50 of 140/.test(await hist.innerText()), "the next page");
  await p.btn("Failed", hist).click();
  assert(/of 23/.test(await hist.innerText()) || (await hist.locator(".r.g-his").count()) === 23, "failed events");
  assert((await hist.locator(".r.g-his .pill").allInnerTexts()).every((t) => t === "Failed"), "only failed events");
  await p.btn("Success", hist).click();
  assert(/of 70/.test(await hist.innerText()), "logon and reconnect events");
  await p.btn("Other", hist).click();
  assert((await hist.locator(".r.g-his .pill").allInnerTexts()).every((t) => t === "Logoff" || t === "Disconnect"), "only sign-outs and disconnects");
  await p.btn("All", hist).click();
  await hist.getByLabel("Search sign-ins").fill("priya");
  await until(async () => /of 35/.test(await hist.innerText()), "search result");
  assert((await hist.locator(".r.g-his").allInnerTexts()).every((t) => /priya/.test(t)), "search matches only priya");
  await hist.getByLabel("Search sign-ins").fill("zzz");
  await until(async () => /No matching sign-in events/.test(await hist.innerText()), "the empty-search message");
  // the file
  const [dl] = await Promise.all([p.page.waitForEvent("download"), p.btn("Export CSV", hist).click()]);
  assert(/\.csv$/i.test(dl.suggestedFilename()), "download name is not a .csv: " + dl.suggestedFilename());
  eq(dl.suggestedFilename(), "Office_Srever-signins-30d.csv", "download name");
  const q = p.reads((r) => r.path === "/api/logins.csv").slice(-1)[0];
  assert(q && /days=30/.test(q.q), "the file asks for 30 days");
  await p.waitMsg(/Saved Office_Srever-signins-30d\.csv/);
});

test("dashboard: the load chart, time per person and one person's details", async (env) => {
  const p = await open(env);
  const load = card(p, "Load");
  await until(async () => (await load.locator("svg path").count()) >= 2, "chart lines");
  await p.btn("7 days", load).click();
  await until(() => p.reads((r) => r.path === "/api/server" && /days=7/.test(r.q)).length > 0, "a 7-day request");
  await load.locator("svg").hover({ position: { x: 300, y: 100 } });
  assert(/CPU \d/.test(await load.locator(".tip").innerText()), "the tooltip shows numbers");
  const rep = card(p, "Time per person");
  await until(async () => (await rep.locator("tbody tr").count()) === 2, "the report rows");
  await rep.getByRole("columnheader", { name: /^Avg CPU/ }).click();
  assert(/accounts1/.test(await rep.locator("tbody tr").first().innerText()), "sorted by average CPU (high first)");
  await rep.getByRole("columnheader", { name: /^User/ }).click();
  assert(/accounts1/.test(await rep.locator("tbody tr").first().innerText()), "sorted by name");
  const [dl] = await Promise.all([p.page.waitForEvent("download"), p.btn("Export CSV", rep).click()]);
  assert(/\.csv$/i.test(dl.suggestedFilename()), "report download name: " + dl.suggestedFilename());
  await rep.locator("tbody tr").first().click();
  const dr = p.page.locator(".drawer.userdrawer");
  await dr.waitFor();
  await p.waitText(/Last 30 days[\s\S]*CPU by hour today[\s\S]*Per day/i, ".drawer.userdrawer");
  assert(/Signed in now from ACCOUNTS-01/.test(await dr.innerText()), "the drawer says where they are signed in from");
  await p.page.keyboard.press("Escape");
  await dr.waitFor({ state: "detached" });
});

test("dashboard: clicking a person on the live list opens the same details", async (env) => {
  const p = await open(env);
  await p.waitText(/Who is using the server now/, "#content");
  await p.page.locator(".r.g-who", { hasText: "priya" }).locator(".nm1").click();
  await p.page.locator(".drawer.userdrawer").waitFor();
  assert(/priya/.test(await p.text(".drawer.userdrawer h3")), "drawer title");
  await p.btn("Close details").click();
  await p.page.locator(".drawer.userdrawer").waitFor({ state: "detached" });
});

test("dashboard: a new sign-in makes the history refresh by itself", async (env) => {
  const p = await open(env, { clock: true });
  await p.waitText(/Who is using the server now/, "#content");
  const before = p.reads((r) => r.path === "/api/logins").length;
  env.mock.state.monitors.office.live.today.Failed = 15;
  await p.page.clock.runFor(30000); await sleep(600);
  assert(p.reads((r) => r.path === "/api/logins").length > before, "history was not reloaded after the day's counts changed");
});

/* ───────────────────────── Network ───────────────────────── */
test("network: every device, the filters and the search", async (env) => {
  const p = await open(env, { hash: "#/s/office/network" });
  await p.waitText(/10 devices on 192\.168\.1\.0\/24/, "#content");
  const chips = async () => (await p.page.locator(".seg .segb").allInnerTexts()).map((t) => t.replace(/\s+/g, " "));
  eq(await chips(), ["All 10", "SI Remote 4", "No SI Remote 1", "New 2", "Offline 1"], "filter chips");
  eq(await p.page.locator("button.row").count(), 10, "rows");
  const row = (n) => p.page.locator("button.row", { hasText: n });
  assert(/Installed/.test(await row("ACCOUNTS-01").innerText()), "a PC with SI Remote");
  assert(/Not installed/.test(await row("OWNER-LAPTOP").innerText()), "a PC without SI Remote");
  assert(/This server/.test(await row("OFFICE-SRV").innerText()), "the server itself");
  assert(/Printer/.test(await row("HP LaserJet").innerText()) && /Camera/.test(await row("Front camera").innerText()), "types");
  await p.btn("No SI Remote 1").click();
  eq(await p.page.locator("button.row").count(), 1, "rows with no SI Remote");
  await p.btn("New 2").click();
  eq(await p.page.locator("button.row").count(), 2, "new rows");
  await p.btn("Offline 1").click();
  assert(/OWNER-LAPTOP/.test(await p.text("button.row")) && /3 days ago/.test(await p.text("button.row")), "offline row");
  await p.btn("All 10").click();
  await p.page.getByLabel("Search devices").fill("hp");
  await until(async () => (await p.page.locator("button.row").count()) === 2, "search 'hp'");
  assert((await p.page.locator("button.row").allInnerTexts()).join().includes("RECEPTION-02"), "maker is searched");
  await p.page.getByLabel("Search devices").fill("192.168.1.2");
  await until(async () => (await p.page.locator("button.row").count()) === 3, "search by address");
  await p.page.getByLabel("Search devices").fill("nothing like this");
  await p.waitText(/Nothing matches this filter/, "#content");
});

test("network: the details of a device, mark as known, remove from the list", async (env) => {
  const p = await open(env, { hash: "#/s/office/network" });
  await p.waitText(/10 devices/, "#content");
  await p.page.locator("button.row", { hasText: "192.168.1.55" }).click();
  const dr = p.page.locator(".drawer.netdrawer");
  await dr.waitFor();
  const t = (await dr.innerText()).replace(/\s+/g, " ");
  assert(/C0:FF:EE:00:00:01/.test(t) && /Not listed/.test(t) && /If you know this device, mark it as known/.test(t), "drawer: " + t);
  await p.btn("Mark as known", dr).click();
  const c = await p.waitCall((c) => c.path === "/api/network" && c.body.action === "known", "known");
  eq(c.body, { action: "known", id: "c0ffee000001" }, "known request");
  await p.waitMsg(/marked as known/);
  assert((await p.page.locator(".seg .segb", { hasText: "New" }).innerText()).replace(/\s+/g, " ") === "New 1", "the New count falls to 1");
  assert((await p.btn("Mark as known", dr).count()) === 0, "Mark as known is still offered");
  await p.page.keyboard.press("Escape");
  await dr.waitFor({ state: "detached" });
  // a PC that is not set up
  await p.page.locator("button.row", { hasText: "OWNER-LAPTOP" }).click();
  await p.page.locator(".drawer.netdrawer").waitFor();
  assert(/Set this PC up with the client key/.test(await p.text(".drawer.netdrawer")), "hint for a PC without SI Remote");
  await p.btn("Remove from list", p.page.locator(".drawer.netdrawer")).click();
  const q = p.dlg(); await q.waitFor();
  await p.btn("Remove", q).click();
  const c2 = await p.waitCall((c) => c.path === "/api/network" && c.body.action === "forget", "forget");
  eq(c2.body, { action: "forget", id: "b07b25904c04" }, "forget request");
  await p.waitText(/9 devices/, "#content");
  // the server itself cannot be removed
  await p.page.locator("button.row", { hasText: "OFFICE-SRV" }).click();
  assert((await p.btn("Remove from list", p.page.locator(".drawer.netdrawer")).count()) === 0, "the server itself can be removed from the list");
});

test("network: Scan now, and the CSV", async (env) => {
  const p = await open(env, { hash: "#/s/office/network" });
  await p.waitText(/10 devices/, "#content");
  await p.btn("Scan now").click();
  const c = await p.waitCall((c) => c.path === "/api/network" && c.body.action === "scan", "scan");
  eq(c.body, { action: "scan" }, "scan request");
  await p.waitMsg(/Scan finished: 11 devices found, 3 new\./);
  await p.waitText(/11 devices/, "#content");
  assert(await p.btn("Scan now").isEnabled(), "the button is usable again");
  const [dl] = await Promise.all([p.page.waitForEvent("download"), p.btn("Export CSV").click()]);
  eq(dl.suggestedFilename(), "network-20261024.csv", "download name");
});

test("network: a scan in progress is shown and polled quickly", async (env) => {
  env.mock.state.monitors.office.net.scanning = true;
  const p = await open(env, { hash: "#/s/office/network", clock: true });
  await p.waitText(/scanning now/, "#content");
  assert(await p.btn("Scanning…").isDisabled(), "Scan now is available during a scan");
  env.mock.state.monitors.office.net.scanning = false;
  await p.page.clock.runFor(10000);
  await p.waitText(/scanned/, "#content");
});

/* ───────────────────────── PCs ───────────────────────── */
const pcRow = (p, n) => p.page.locator("button.lvr", { hasText: n });
const pcsHead = async (p) => (await p.text(".nsum")).replace(/\s+/g, " ");

test("pcs: the list, the USB column and what is waiting", async (env) => {
  const p = await open(env, { hash: "#/s/office/pcs" });
  await p.waitText(/ACCOUNTS-01/, "#content");
  assert(/4 allowed · 1 blocked · 1 waiting for the PC/.test(await pcsHead(p)), "summary: " + await pcsHead(p));
  const cell = async (n) => (await pcRow(p, n).innerText()).replace(/\s+/g, " ");
  assert(/Allowed\s*Ctrl\+Alt\+Q\s*Allow$/.test(await cell("ACCOUNTS-01")), "allow: " + await cell("ACCOUNTS-01"));
  assert(/Read only · waiting for the PC$/.test(await cell("TALLY-PC")), "read only waiting: " + await cell("TALLY-PC"));
  assert(/Block · needs the 1\.6 PC program$/.test(await cell("OLD-PC-5")), "old program: " + await cell("OLD-PC-5"));
  assert(/Blocked\s*Ctrl\+Alt\+Q\s*Allow$/.test(await cell("BLOCKED-PC")), "blocked PC: " + await cell("BLOCKED-PC"));
  assert(/older version of SI Remote/.test(await p.text("#content")), "note about older PC programs");
  assert((await p.btn("Allow", p.page.locator(".nbot")).isDisabled()) && (await p.btn("Block", p.page.locator(".nbot")).isDisabled()) && (await p.btn("Remove", p.page.locator(".nbot")).isDisabled()), "actions are enabled with nothing selected");
});

test("pcs: choose several PCs and set their USB drives in one go", async (env) => {
  const p = await open(env, { hash: "#/s/office/pcs" });
  await p.waitText(/ACCOUNTS-01/, "#content");
  await pcRow(p, "ACCOUNTS-01").click();
  await pcRow(p, "TALLY-PC").click();
  await pcRow(p, "RECEPTION-02").click();
  assert(/3 PCs selected/.test(await p.text(".nbot")), "selection count");
  await pcRow(p, "RECEPTION-02").click();                       // click again to unselect
  assert(/2 PCs selected/.test(await p.text(".nbot")), "unselect");
  await p.btn("USB drives ▾").click();
  const menu = p.page.getByRole("menu", { name: "USB drives" });
  await menu.waitFor();
  await menu.getByRole("menuitem", { name: /^Read only/ }).click();
  const c = await p.waitCall((c) => c.path === "/server/office/pcs/batch", "batch");
  eq(c.body.action, "usb", "batch action"); eq(c.body.mode, "ro", "batch mode");
  eq(c.body.ids.length, 2, "PCs in the batch");
  await p.waitMsg(/USB drives set to Read only on 2 PCs\. A PC applies it within about 5 minutes/);
  await p.waitText(/2 waiting for the PC/, ".nsum");
  assert(/Read only · waiting for the PC/.test(await pcRow(p, "ACCOUNTS-01").innerText()), "the row shows the new setting as waiting");
  assert(/PCs? selected|Select one/.test(await p.text(".nbot")) && /Select one or more PCs/.test(await p.text(".nbot")), "the selection is cleared after the change");
  // with nothing selected the menu explains itself
  await p.btn("USB drives ▾").click();
  assert(/Select one or more PCs first/.test(await p.text(".menu")), "menu with nothing selected");
  await p.page.keyboard.press("Escape");
});

test("pcs: allow, block and remove ask first where it matters", async (env) => {
  const p = await open(env, { hash: "#/s/office/pcs" });
  await p.waitText(/ACCOUNTS-01/, "#content");
  const bar = p.page.locator(".nbot");
  // allow a blocked PC
  await pcRow(p, "BLOCKED-PC").click();
  await p.btn("Allow", bar).click();
  const a = await p.waitCall((c) => c.path === "/server/office/pcs/batch" && c.body.action === "unblock", "unblock");
  eq(a.body.ids.length, 1, "ids"); await p.waitMsg(/BLOCKED-PC is allowed again/);
  await p.waitText(/5 allowed · 0 blocked/, ".nsum");
  // block asks first
  await pcRow(p, "TALLY-PC").click();
  await p.btn("Block", bar).click();
  const q = p.dlg(); await q.waitFor();
  assert(/Block TALLY-PC\?/.test(await q.innerText()), "block question");
  await p.btn("Cancel", q).click();
  assert(!p.calls().some((c) => c.body && c.body.action === "block"), "blocked without asking");
  await p.btn("Block", bar).click();
  await p.btn("Block", p.dlg()).click();
  await p.waitCall((c) => c.body && c.body.action === "block", "block");
  await p.waitText(/4 allowed · 1 blocked/, ".nsum");
  assert(/Blocked/.test(await pcRow(p, "TALLY-PC").innerText()), "status after blocking");
  // remove asks first and takes the PC off the list
  await pcRow(p, "OLD-PC-5").click();
  await p.btn("Remove", bar).click();
  const r = p.dlg(); await r.waitFor();
  assert(/Remove OLD-PC-5\?/.test(await r.innerText()), "remove question");
  await p.btn("Remove", r).click();
  await p.waitCall((c) => c.body && c.body.action === "remove", "remove");
  await until(async () => (await pcRow(p, "OLD-PC-5").count()) === 0, "the removed PC to leave the list");
  await p.waitMsg(/PC removed/);
});

test("pcs: Select all and Clear selection; a failed change says why", async (env) => {
  const p = await open(env, { hash: "#/s/office/pcs" });
  await p.waitText(/ACCOUNTS-01/, "#content");
  await p.btn("Select all").click();
  assert(/5 PCs selected/.test(await p.text(".nbot")), "all selected");
  await p.btn("Clear selection").click();
  assert(/Select one or more PCs/.test(await p.text(".nbot")), "cleared");
  env.mock.state.failNext = { prefix: "/server/office/pcs/batch", code: 400, error: "Choose Allow, Read only or Block." };
  await pcRow(p, "ACCOUNTS-01").click();
  await p.btn("USB drives ▾").click();
  await p.page.getByRole("menuitem", { name: /^Block/ }).click();
  await p.waitMsg(/Choose Allow, Read only or Block/);
});

test("pcs: a long list can be searched and removed 30 at a time", async (env) => {
  const pcs = env.mock.state.detail.office.pcs;
  for (let i = 0; i < 70; i++) pcs.push({ id: ("b" + String(i).padStart(23, "0")), pc: "LAB-" + String(i).padStart(2, "0"), user: "lab", enrolledAt: Date.now() - 5 * 86400000, lastSeen: Date.now() - 60000, status: "active", changedBy: "", usb: "allow", usbApplied: "allow", usbAt: null, clientVer: "1.6" });
  const p = await open(env, { hash: "#/s/office/pcs" });
  await p.waitText(/LAB-69/, "#content");
  await p.page.getByLabel("Search PCs").fill("LAB-0");
  await until(async () => (await p.page.locator("button.lvr").count()) === 10, "search result");
  await p.page.getByLabel("Search PCs").fill("LAB-");
  await until(async () => (await p.page.locator("button.lvr").count()) === 70, "all lab PCs");
  await p.btn("Select all").click();
  await p.btn("Remove", p.page.locator(".nbot")).click();
  await p.btn("Remove", p.dlg()).click();
  await until(() => p.calls().filter((c) => c.body && c.body.action === "remove").length === 3, "three remove requests");
  eq(p.calls().filter((c) => c.body && c.body.action === "remove").map((c) => c.body.ids.length), [30, 30, 10], "PCs per remove request");
});

test("pcs: while the detail has not loaded there is a skeleton, and a failure has a retry", async (env) => {
  env.mock.state.failNext = { prefix: "/server/office", exact: true, code: 502, error: "The server did not answer. It may be switched off, offline or busy. Try again in a moment." };
  const p = await open(env, { hash: "#/s/office/pcs" });
  await p.waitText(/This could not be loaded/, "#content");
  await p.btn("Try again").click();
  await p.waitText(/ACCOUNTS-01/, "#content");
});
