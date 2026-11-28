// SI Remote 2.8: a server's home of section tiles, organisations, local admins and rights, PCs & laptops, tags, locks, SI Remote Local Admin.
import { test, open, until, sleep, assert, eq, FORBIDDEN_WORDS } from "./harness.mjs";
import { orgsOn, ORG1, LOCAL_ADMIN } from "./mock-orgs.mjs";

const rows = (p, sel) => p.page.locator(sel).evaluateAll((els) => els.map((e) => e.innerText.replace(/\s+/g, " ").trim()));
const tiles = (p) => p.page.locator(".stiles .stile .st-t").allInnerTexts();

/* ───────── the server's home ───────── */
test("2.8 home: a server opens on its section tiles; a tile opens the section with only its pages", async (env) => {
  const p = await open(env, { home: true });
  await p.page.waitForSelector(".stiles .stile");
  eq(await tiles(p), ["Live now", "People", "Local PCs & devices", "Security", "Backups", "Server settings", "Activity"], "the tiles of a main administrator");
  assert(await p.page.locator(".tabs").first().isHidden(), "the bar of pages is hidden on the home");
  await p.page.locator('.stile[data-sec="security"]').click();
  await p.page.waitForSelector('.tab.on[data-tab="security"]');
  eq(await p.page.locator(".tabs .tab").evaluateAll((els) => els.map((e) => e.getAttribute("data-tab"))), ["security", "network"], "the pages of the Security section");
  assert(/Security/.test(await p.text(".tsec")), "the section's name is in the bar");
  await p.page.locator(".tback").click();
  await p.page.waitForFunction(() => /\/home$/.test(location.hash));
  await p.page.waitForSelector(".stiles .stile");
  for (const [w, h] of [[1280, 800], [390, 844]]) { await p.page.setViewportSize({ width: w, height: h }); await sleep(150); const o = await p.overflow(); assert(o.sw <= o.iw + 1, "the home is wider than the window at " + w); }
});

test("2.8 home: an administrator gets no Backups tile; the Security tile warns when the port is open", async (env) => {
  env.mock.state.me = Object.assign({}, env.mock.state.me, { email: "manager@solutioninfotech.in", role: "admin" }); env.mock.state.assigned = ["office"];
  env.mock.state.monitors.office.live.port = { state: "open" };
  const p = await open(env, { mode: "portal", home: true });
  await p.page.waitForSelector(".stiles .stile");
  assert(!(await tiles(p)).includes("Backups"), "an administrator has a Backups tile");
  await until(async () => /Port open/.test(await p.text('.stile[data-sec="security"]')), "the open-port badge");
});

/* ───────── organisations (Solution Infotech) ───────── */
test("2.8 orgs: Solution Infotech opens on the organisations; one opens on its tiles", async (env) => {
  orgsOn(env.mock.state);
  const p = await open(env, { home: true });
  await p.page.waitForSelector(".opg .otable");
  assert(/#\/orgs$/.test(p.page.url()), "the window opens on the organisations: " + p.page.url());
  const list = await rows(p, ".otable:not(#org-loose .otable) tbody tr");
  assert(list.length === 2 && /Office Traders/.test(list[0]) && /HO Branch Godown/.test(list[0]), "one row per organisation with its tags: " + list.join(" | "));
  assert(/1 new PC to tag/.test(list[0]), "what needs attention is said");
  assert(/Servers without an organisation/.test(await p.text(".opg")), "the servers without an organisation are listed");
  await p.page.locator(".otable tbody tr", { hasText: "Office Traders" }).click();
  await p.page.waitForSelector(".stiles .stile");
  eq(await tiles(p), ["Servers", "Account & period", "PCs & laptops", "Organisation key", "Care requests", "Device rules", "Tags", "Local admins", "Policies & locks"], "the organisation's tiles for Solution Infotech");
  assert(/Solution Infotech only/.test(await p.text('.stile[data-sec="admins"]')), "super-admin tiles say so");
  const t = await p.body();
  assert(!FORBIDDEN_WORDS.test(t), "no provider name or web address on the page");
});

test("2.8 orgs: a server inside an organisation shows the way back to it", async (env) => {
  orgsOn(env.mock.state);
  const p = await open(env, { hash: "#/s/office/home" });
  await p.page.waitForSelector(".stiles .stile");
  await until(async () => /Organisations\s*\/\s*Office Traders/.test(await p.text(".top")), "the path above the server's name");
  await p.page.locator(".top .crumb a", { hasText: "Office Traders" }).click();
  await p.page.waitForFunction((id) => location.hash === "#/o/" + id, ORG1);
  await p.page.waitForSelector('.stile[data-sec="servers"]');
});

test("2.8 local admins: rights A and B with servers, tags and ticks are saved; a sign-in code is shown", async (env) => {
  orgsOn(env.mock.state);
  const p = await open(env, { hash: "#/o/" + ORG1 + "/admins" });
  await p.page.waitForSelector(".oedit");
  assert(/Sunil/.test(await p.text(".oside")), "the local admin is listed");
  // add one: right B on Branch only, with the screenshots tick
  await p.page.locator(".oitem.add").click();
  await p.page.waitForSelector('input[data-fk="adm-email"]:not([readonly])');
  await p.page.fill('input[data-fk="adm-name"]', "Branch manager");
  await p.page.fill('input[data-fk="adm-email"]', "branch@office.in");
  await p.page.locator(".oright").nth(1).locator(".opick", { hasText: "Branch" }).click();
  await p.page.getByLabel("Screenshots").check();
  await p.btn("Add").click();
  const c = await p.waitCall((x) => x.path === "/org/" + ORG1 + "/admins", "the new admin");
  eq([c.body.email, c.body.b, c.body.tags, c.body.servers], ["branch@office.in", true, ["Branch"], []], "what was sent");
  assert(c.body.perms.includes("shots") && c.body.perms.includes("approve"), "the ticks were sent: " + c.body.perms);
  await p.page.waitForFunction(() => /admins\/branch%40office\.in$|admins\/branch@office\.in$/.test(location.hash));
  // give Sunil right A on no server any more
  await p.page.locator(".oitem", { hasText: "Sunil" }).click();
  await p.page.waitForSelector('input[data-fk="adm-email"][readonly]');
  await p.page.locator(".oright").first().locator(".opick", { hasText: "Office_Srever" }).click();
  await p.btn("Save").click();
  const c2 = await p.waitCall((x) => x.path === "/org/" + ORG1 + "/admins" && x.body.email === LOCAL_ADMIN, "Sunil saved");
  eq(c2.body.servers, [], "right A taken away");
  await p.btn("Send sign-in code").click();
  await p.waitText(/K7QM-2XPA/, ".dbox");
  assert(/e-mailed/.test(await p.text(".dbox")), "it says the code was e-mailed");
});

test("2.8 PCs & laptops: filters, tags, bulk actions and one PC's details", async (env) => {
  orgsOn(env.mock.state);
  const p = await open(env, { hash: "#/o/" + ORG1 + "/pcs" });
  await p.page.waitForSelector(".otable.pcs tbody tr");
  eq((await rows(p, ".otable.pcs tbody tr")).length, 8, "every device");
  assert(/USB drives · set by Solution Infotech/.test(await p.text(".lchips")), "the locked rule is shown with its padlock");
  await p.page.locator(".oitem", { hasText: "New (no tag)" }).click();
  eq((await rows(p, ".otable.pcs tbody tr")).length, 1, "the new PC");
  await p.page.locator(".oitem", { hasText: "Managed only" }).click();
  assert(/RECEPTION/.test((await rows(p, ".otable.pcs tbody tr")).join(" ")), "the managed-only PC");
  await p.page.locator(".oitem", { hasText: "All devices" }).click();
  await p.page.getByLabel("Select ACCOUNTS-02").check();
  await p.page.getByLabel("Select MD-LAPTOP").check();
  await p.page.waitForSelector(".obar >> text=2 selected");
  await p.page.getByLabel("Set tag").selectOption("Godown");
  const c = await p.waitCall((x) => x.path === "/org/" + ORG1 + "/pcs" && x.body.tag === "Godown", "the tag change");
  eq(c.body.pcs.length, 2, "two PCs tagged");
  await p.waitMsg(/Tag Godown set/);
  await p.page.getByLabel("Select ACCOUNTS-02").check();
  await p.btn("Remote desktop…").click();
  await p.btn("Managed only", p.dlg()).click();
  await p.btn("Save", p.dlg()).click();
  await p.waitCall((x) => x.path === "/org/" + ORG1 + "/pcs" && x.body.rdp === false, "managed only");
  await p.page.getByLabel("Select ACCOUNTS-02").check();
  await p.page.getByRole("button", { name: "Actions" }).click();
  await p.page.getByRole("menuitem", { name: /Send a message/ }).click();
  await p.page.fill(".dbox input", "Please save your work.");
  await p.btn("Send a message", p.dlg()).click();
  const cm = await p.waitCall((x) => x.path === "/org/" + ORG1 + "/command", "the message");
  eq([cm.body.kind, cm.body.text], ["message", "Please save your work."], "the command");
  await p.page.locator(".otable.pcs tbody tr", { hasText: "ACCOUNTS-01" }).locator("td").nth(1).click();
  await p.waitText(/2 programs installed/, ".dbox");
  assert(/Ramesh/.test(await p.text(".dbox")) && /Windows Defender/.test(await p.text(".dbox")), "the PC's details");
  for (const [w, h] of [[1280, 800], [390, 844]]) { await p.page.keyboard.press("Escape"); await p.page.setViewportSize({ width: w, height: h }); await sleep(150); const o = await p.overflow(); assert(o.sw <= o.iw + 1, "PCs & laptops is wider than the window at " + w); }
});

test("2.8 tags and locks: add, rename and remove a tag; lock a rule", async (env) => {
  orgsOn(env.mock.state);
  const p = await open(env, { hash: "#/o/" + ORG1 + "/tags" });
  await p.page.waitForSelector(".otable tbody tr");
  await p.page.fill('input[data-fk="tag-add"]', "Pump");
  await p.btn("Add tag").click();
  await p.waitCall((x) => x.path === "/org/" + ORG1 + "/tags" && x.body.add === "Pump", "the new tag");
  await p.waitText(/Pump/, ".otable");
  await p.goHash("#/o/" + ORG1 + "/locks");
  await p.page.waitForSelector(".olock");
  await p.page.getByRole("switch", { name: "Lock Remote desktop access" }).click();
  const c = await p.waitCall((x) => x.path === "/org/" + ORG1 + "/locks", "the lock");
  eq(c.body, { key: "rdp", locked: true }, "what was locked");
});

/* ───────── a local admin ───────── */
test("2.8 local admin: opens on their organisation and sees only what their rights allow", async (env) => {
  orgsOn(env.mock.state, "local");
  const p = await open(env, { mode: "portal", home: true });
  await p.page.waitForSelector(".stiles .stile");
  assert(new RegExp("#/o/" + ORG1 + "$").test(p.page.url()), "a local admin of one organisation opens on it: " + p.page.url());
  eq(await tiles(p), ["Servers", "PCs & laptops", "Organisation key", "Care requests", "Device rules"], "the tiles of a local admin of HO with right A (2.9: may approve, so has the key)");
  assert(/Local admin/.test(await p.text("#hd")) && /Office Traders/.test(await p.text("#hd")), "the header says who they are and names the organisation");
  await p.goHash("#/o/" + ORG1 + "/pcs");
  await p.page.waitForSelector(".otable.pcs tbody tr");
  const list = (await rows(p, ".otable.pcs tbody tr")).join(" | ");
  assert(!/STORE-PC|GODOWN|NEW-PC/.test(list) && /ACCOUNTS-01/.test(list), "only the PCs of their tag: " + list);
  await p.page.getByLabel("Select ACCOUNTS-01").check();
  assert(!(await p.page.getByLabel("USB drives").count()), "no USB choice without the devices tick");
  await p.page.getByRole("button", { name: "Actions" }).click();
  const items = await p.page.getByRole("menuitem").allInnerTexts();
  assert(!items.some((x) => /Screenshot now|Forget saved/.test(x)), "commands without their tick are offered: " + items.join(", "));
  await p.goHash("#/o/" + ORG1 + "/admins");
  await p.page.waitForSelector(".stiles .stile");   // not theirs: back to the organisation's home
});

test("2.8 SI Remote Local Admin: its own name and colour", async (env) => {
  orgsOn(env.mock.state, "local");
  const p = await open(env, { mode: "portal", home: true, init: () => { window.__sirApp = "local"; } });
  await p.page.waitForSelector(".stiles .stile");
  assert(/SI Remote · Local Admin/.test(await p.text(".hd-t")), "the program's name");
  eq(await p.page.evaluate(() => document.documentElement.classList.contains("lapp")), true, "its colours");
});

test("2.8.1 orgs: servers without an organisation are listed and can be put in a new one", async (env) => {
  orgsOn(env.mock.state);
  const p = await open(env, { hash: "#/orgs" });
  await p.page.waitForSelector("#org-loose tbody tr");
  const list = await rows(p, "#org-loose tbody tr");
  assert(list.length === 2 && list.some((x) => /Tally-SolutionInfotech_Personal/.test(x)), "the two loose servers: " + list.join(" | "));
  await p.page.locator("#org-loose tbody tr", { hasText: "Tally" }).getByRole("button", { name: "Put in organisation" }).click();
  await p.dlg().getByLabel("Organisation", { exact: true }).selectOption("__new__");
  await p.page.fill('input[aria-label="New organisation\'s name"]', "Tally Clients");
  await p.btn("Save", p.dlg()).click();
  await p.waitCall((x) => x.path === "/orgs" && x.body.name === "Tally Clients", "the new organisation");
  const c = await p.waitCall((x) => /^\/org\/[^/]+\/servers$/.test(x.path) && x.body.sub === "tally", "the server moved into it");
  assert(!!c, "moved");
  await p.waitMsg(/is now in Tally Clients/);
  await until(async () => (await rows(p, "#org-loose tbody tr")).length === 1, "one loose server left");
});
