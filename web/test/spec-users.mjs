// Users & access: the person editor, adding people, programs, folders, hours, and the settings for everyone.
import { test, open, until, sleep, assert, eq } from "./harness.mjs";

const USERS = "#/s/office/users";
const row = (p, id) => p.page.locator("button.urow", { hasText: id });
const bar = (p) => p.page.locator(".ed .savebar");
const barText = async (p) => (await bar(p).locator(".sbt").innerText()).replace(/\s+/g, " ");
const app = (p, id) => p.page.locator('button.apptile[data-fk="a-' + id + '"]');
const accountCalls = (p) => p.calls().filter((c) => c.path === "/api/account");
async function openUsers(env, o) {
  const p = await open(env, Object.assign({ hash: USERS }, o || {}));
  await p.waitText(/Users on this server/, "#content");
  await until(async () => (await p.page.locator(".edh").count()) > 0 && /accounts1/.test(await p.text(".edh")), "the first person to be chosen");
  return p;
}
async function pick(p, id) { await row(p, id).click(); await until(async () => (await p.text(".edh")).toLowerCase().includes(id), "the editor to show " + id); }

test("users: the list, the first person and what they have", async (env) => {
  const p = await openUsers(env);
  eq(await p.page.locator("button.urow").count(), 4, "people in the list");
  const lines = await p.page.locator("button.urow").evaluateAll((els) => els.map((e) => e.innerText.replace(/\s+/g, " ")));
  eq(lines.map((l) => l.replace(/^\S\s/, "")), ["accounts1 Workspace · 2 apps · 1 folder", "Administrator Administrator", "priya Full desktop", "reception Full desktop"], "the list lines");
  assert(/Administrator\s+Always full access/.test(await p.text(".urow.lock")), "the locked Administrator row");
  const ed = (await p.text(".edh")).replace(/\s+/g, " ");
  assert(/accounts1/.test(ed) && /SOLUTIONINFO\\accounts1/.test(ed) && /Signed in now from ACCOUNTS-01/.test(ed), "editor header: " + ed);
  assert((await p.page.locator('button.mode[data-fk="m-ws"]').getAttribute("aria-pressed")) === "true", "workspace is chosen");
  assert((await p.page.locator('button.mode[data-fk="l-centre"]').getAttribute("aria-pressed")) === "true", "centre panel is chosen");
  eq(await app(p, "tally").getAttribute("aria-checked"), "true", "Tally on"); eq(await app(p, "excel").getAttribute("aria-checked"), "true", "Excel on"); eq(await app(p, "notepad").getAttribute("aria-checked"), "false", "Notepad off");
  assert(/Accounts \(Z:\)[\s\S]*D:\\Tally\\Data\\Accounts/.test(await p.text(".cfolders, .ed")), "the shared folder shows as a drive");
  assert(/You have unsaved changes/.test(await barText(p)) === false && /Changes apply the next time accounts1 signs in/.test(await barText(p)), "bar: " + await barText(p));
  assert(await p.btn("Save changes").isDisabled() && await p.btn("Discard", bar(p)).isDisabled(), "Save and Discard are usable with nothing changed");
  // the stored limits of the program
  assert(/Program limits for this person[\s\S]*Tally/i.test(await p.text(".ed")), "program limits of the person");
  // an administrator account
  await pick(p, "administrator");
  assert(/This account is an administrator/.test(await p.text(".ed")), "administrator hint");
});

test("users: change a person, see 'unsaved', save, and offer to sign them out", async (env) => {
  const p = await openUsers(env);
  await app(p, "notepad").click();
  assert(/You have unsaved changes/.test(await barText(p)), "the bar after a change");
  assert(/3 apps/.test(await p.text("button.urow.sel")), "the list line follows the edit: " + await p.text("button.urow.sel"));
  await p.btn("Save changes").click();
  const c = await p.waitCall((c) => c.path === "/api/account" && !c.body.create, "save");
  eq(c.body.account, "SOLUTIONINFO\\accounts1", "account");
  eq(c.body.rule.tiles, ["tally", "excel", "notepad"], "apps");
  eq(c.body.rule.mode, "workspace", "mode"); eq(c.body.rule.folders, [{ name: "Accounts", path: "D:\\Tally\\Data\\Accounts", letter: "Z", access: "rw" }], "folders");
  eq(c.body.rule.hours, { on: true, days: [true, true, true, true, true, true, false], from: "09:00", to: "19:00", warnMinutes: 10 }, "hours");
  eq(c.body.rule.pcs, { mode: "only", list: ["ACCOUNTS-01"] }, "allowed PCs");
  assert(!("blocked" in {}) && c.body.rule.blocked === false, "blocked flag");
  await p.waitMsg(/^Saved\.$/);
  await until(async () => /accounts1 is signed in\. The change applies when they sign in again/.test(await barText(p)), "the note after saving");
  assert(await p.btn("Save changes").isDisabled(), "Save stays enabled after saving");
  await p.btn("Sign out now").click();
  const o = await p.waitCall((c) => c.path === "/api/session" && c.body.action === "signout", "sign out");
  eq(o.body, { action: "signout", sessionId: 2, user: "accounts1", reason: "access" }, "sign-out request");
  await until(async () => (await p.btn("Sign out now").count()) === 0, "the Sign out now button to go");
});

test("users: a change that needs no new sign-in does not offer to sign them out", async (env) => {
  const p = await openUsers(env);
  await p.page.getByLabel("Copy from the server to their PC").selectOption({ label: "Off" });
  await p.btn("Save changes").click();
  const c = await p.waitCall((c) => c.path === "/api/account", "save");
  eq(c.body.rule.copyOut, 0, "copy out"); eq(c.body.rule.pasteIn, null, "paste in is unchanged");
  await until(async () => /gets the change within a few seconds/.test(await barText(p)), "the note");
  assert((await p.btn("Sign out now").count()) === 0, "offered to sign out for a change that applies at once");
});

test("users: Discard puts everything back; Refresh keeps what you typed", async (env) => {
  const p = await openUsers(env);
  await app(p, "notepad").click();
  await p.page.getByLabel("Open at sign-in").selectOption({ label: "Notepad" });
  await p.btn("Refresh").click(); await sleep(700);
  assert(/You have unsaved changes/.test(await barText(p)), "an unsaved change was lost by Refresh");
  eq(await app(p, "notepad").getAttribute("aria-checked"), "true", "the changed switch after Refresh");
  await p.btn("Discard", bar(p)).click();
  eq(await app(p, "notepad").getAttribute("aria-checked"), "false", "Notepad after Discard");
  eq(await p.page.getByLabel("Open at sign-in").inputValue(), "tally", "open at sign-in after Discard");
  assert(!/unsaved/.test(await barText(p)), "the bar after Discard");
  assert(!p.calls().some((c) => c.path === "/api/account"), "Discard sent something");
});

test("users: leaving a person with unsaved changes asks what to do", async (env) => {
  const p = await openUsers(env);
  await app(p, "notepad").click();
  await row(p, "reception").click();
  const d = p.dlg(); await d.waitFor();
  assert(/Save changes to accounts1\?/.test(await d.innerText()), "the question");
  await p.btn("Discard", d).click();
  await until(async () => /reception/.test(await p.text(".edh")), "reception to be chosen");
  assert(!p.calls().some((c) => c.path === "/api/account"), "Discard sent something");
  // and the Save answer
  await pick(p, "accounts1");
  await app(p, "notepad").click();
  await row(p, "priya").click();
  await p.btn("Save", p.dlg()).click();
  await p.waitCall((c) => c.path === "/api/account" && c.body.account === "SOLUTIONINFO\\accounts1", "save");
  await until(async () => /priya/.test(await p.text(".edh")), "priya to be chosen");
  await pick(p, "accounts1");
  eq(await app(p, "notepad").getAttribute("aria-checked"), "true", "the saved change");
});

test("users: a full-desktop person becomes a workspace person with a side panel, apps, a folder", async (env) => {
  const p = await openUsers(env);
  await pick(p, "reception");
  assert(/normal Windows desktop/.test(await p.text(".ed")) || (await p.page.locator('button.mode[data-fk="m-full"]').getAttribute("aria-pressed")) === "true", "starts as full desktop");
  assert((await p.page.locator("button.apptile").count()) === 0, "apps are shown for a full-desktop person");
  await p.page.locator('button.mode[data-fk="m-ws"]').click();
  await p.page.locator('button.mode[data-fk="l-side"]').click();
  await app(p, "excel").click(); await app(p, "notepad").click();
  await p.page.getByLabel("Open at sign-in").selectOption({ label: "Microsoft Excel" });
  // choose a folder
  await p.btn("Add a folder…").click();
  const d = p.dlg(); await d.waitFor();
  await p.waitText(/Drives on this server[\s\S]*C:\\\s+Windows[\s\S]*D:\\\s+Data/, ".dbox");
  await p.btn("Up", d).isDisabled();
  await d.getByRole("button", { name: /^C:\\/ }).click();
  await p.waitText(/Windows/, ".dbox");
  await d.getByRole("button", { name: "Windows" }).click();
  await p.waitText(/That folder cannot be offered/, ".dbox");
  await p.btn("Up", d).click();
  await p.waitText(/Drives on this server/, ".dbox");
  await d.getByRole("button", { name: /^D:\\/ }).click();
  await d.getByRole("button", { name: "Tally" }).click();
  await d.getByRole("button", { name: "Data" }).click();
  await d.getByRole("button", { name: "Accounts" }).click();
  await p.waitText(/D:\\Tally\\Data\\Accounts/, ".dbox");
  await p.btn("Use this folder", d).click();
  await p.waitText(/Name shown to the user/, ".dbox");
  eq(await d.getByLabel("Name", { exact: true }).inputValue(), "Accounts", "suggested name");
  eq(await d.getByLabel("Drive letter").inputValue(), "Z", "suggested drive letter");
  const letters = await d.getByLabel("Drive letter").locator("option").allInnerTexts();
  assert(!letters.includes("C:") && !letters.includes("D:") && letters[0] === "Z:", "drive letters offered: " + letters.join(","));
  await d.getByLabel("Name", { exact: true }).fill("Accounts data");
  await d.getByLabel("Access").selectOption({ label: "Read only" });
  await p.btn("Add folder", d).click();
  await d.waitFor({ state: "detached" });
  assert(/Accounts data \(Z:\)/.test(await p.text(".ed")), "the new folder is listed");
  assert(/Workspace  ?·  2 apps  ·  1 folder/.test((await p.text("button.urow.sel")).replace(/\s+/g, " ").replace("·", "·")) || /2 apps/.test(await p.text("button.urow.sel")), "the list line follows");
  await p.btn("Save changes").click();
  const c = await p.waitCall((c) => c.path === "/api/account" && c.body.account === "SOLUTIONINFO\\reception", "save reception");
  eq(c.body.rule.mode, "workspace", "mode"); eq(c.body.rule.style, "side", "style"); eq(c.body.rule.tiles, ["excel", "notepad"], "apps");
  eq(c.body.rule.openAtSignIn, "excel", "open at sign-in");
  eq(c.body.rule.folders, [{ name: "Accounts data", path: "D:\\Tally\\Data\\Accounts", letter: "Z", access: "ro" }], "folders");
  await until(async () => /reception sees the change the next time they sign in|reception is signed in/.test(await barText(p)), "the note");
});

test("users: removing an app that is the sign-in app clears it; a folder can be removed", async (env) => {
  const p = await openUsers(env);
  await app(p, "tally").click();                             // Tally was the app that opens at sign-in
  eq(await p.page.getByLabel("Open at sign-in").inputValue(), "", "open at sign-in after the app was turned off");
  await p.page.getByRole("button", { name: "Remove Accounts" }).click();
  assert(/No folders\. This user sees no drives at all/.test(await p.text(".ed")), "no folders message");
  await p.btn("Save changes").click();
  const c = await p.waitCall((c) => c.path === "/api/account", "save");
  eq(c.body.rule.tiles, ["excel"], "apps"); eq(c.body.rule.openAtSignIn, "", "open at sign-in"); eq(c.body.rule.folders, [], "folders");
});

test("users: add a program to the list of programs, with its start options", async (env) => {
  const p = await openUsers(env);
  await p.btn("Add a program…").click();
  const d = p.dlg(); await d.waitFor();
  await p.waitText(/Google Chrome/, ".dbox");
  assert(/Tally Prime[\s\S]*Offered/.test(await d.locator(".sug", { hasText: "Tally Prime" }).first().innerText()), "an already offered program says so");
  await d.getByLabel("Search programs").fill("calc");
  await until(async () => (await d.locator(".sugs").first().locator(".sug").count()) === 1, "search result");
  await d.getByLabel("Search programs").fill("chrome");
  await d.locator(".sug", { hasText: "Google Chrome" }).first().getByRole("button", { name: "Add" }).click();
  const c = await p.waitCall((c) => c.path === "/api/settings" && c.body.workspace, "catalog save");
  const chrome = c.body.workspace.catalog.find((x) => x.id === "chrome");
  eq(chrome, { id: "chrome", name: "Google Chrome", path: "C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe", args: "--profile-directory=Default", ini: "Go" }, "the new program");
  eq(c.body.workspace.catalog.length, 4, "programs offered");
  await until(async () => /Offered in workspaces[\s\S]*Google Chrome/i.test(await d.innerText()), "Google Chrome in the list of offered programs");
  // it is on for this person, but only in the unsaved copy
  await p.btn("Remove", d.locator(".sug", { hasText: "Google Chrome" }).last()).click();
  await p.waitText(/Save or discard your changes first/, ".dbox");
  await p.btn("Done", d).click();
  assert(/You have unsaved changes/.test(await barText(p)), "adding a program should leave the person's change unsaved");
  eq(await app(p, "chrome").getAttribute("aria-checked"), "true", "the new program is on for this person");
  await p.btn("Discard", bar(p)).click();
  // removing an offered program works when nothing is unsaved
  await p.btn("Add a program…").click();
  const d2 = p.dlg(); await d2.waitFor();
  await p.btn("Remove", d2.locator(".sug", { hasText: "Google Chrome" }).last()).click();
  const c2 = await p.waitCall((c) => c.path === "/api/settings" && c.body.workspace && !c.body.workspace.catalog.some((x) => x.id === "chrome"), "catalog without Chrome");
  assert(c2.body.workspace.catalog.length === 3, "programs left");
  await p.btn("Done", d2).click();
  await until(async () => (await app(p, "chrome").count()) === 0, "the removed program to leave the person's list");
});

test("users: working hours, with checks before saving", async (env) => {
  const p = await openUsers(env);
  await pick(p, "reception");
  await p.page.getByRole("switch", { name: "Working hours" }).click();
  const days = p.page.locator(".dchip");
  eq(await days.count(), 7, "day buttons");
  eq(await days.evaluateAll((els) => els.map((e) => e.getAttribute("aria-pressed"))), ["true", "true", "true", "true", "true", "true", "false"], "days chosen first");
  await p.page.getByLabel("From", { exact: true }).selectOption({ label: "02:00 pm" });
  await p.page.getByLabel("Until", { exact: true }).selectOption({ label: "12:00 pm" });
  await p.btn("Save changes").click();
  await p.waitMsg(/“Until” must be later than “From”/);
  await p.page.getByLabel("Until", { exact: true }).selectOption({ label: "06:00 pm" });
  await p.page.getByLabel("Warn them").selectOption({ label: "15 minutes before" });
  for (let i = 0; i < 7; i++) if ((await days.nth(i).getAttribute("aria-pressed")) === "true") await days.nth(i).click();
  await p.btn("Save changes").click();
  await p.waitMsg(/Choose at least one day/);
  await days.nth(0).click(); await days.nth(4).click();
  await p.btn("Save changes").click();
  const c = await p.waitCall((c) => c.path === "/api/account" && c.body.account === "SOLUTIONINFO\\reception", "save");
  eq(c.body.rule.hours, { on: true, days: [true, false, false, false, true, false, false], from: "14:00", to: "18:00", warnMinutes: 15 }, "hours");
  assert(/working hours/i.test(await p.text(".ed")) && /server's clock decides/.test(await p.text(".ed")), "explanation shown");
});

test("users: allowed PCs, by choice and by name", async (env) => {
  const p = await openUsers(env);
  await pick(p, "reception");
  await p.page.locator('.segb[data-fk="p-only"]').click();
  await p.btn("Save changes").click();
  await p.waitMsg(/Choose at least one PC, or choose Any PC/);
  assert(/RECEPTION-02[\s\S]*set up for reception/.test(await p.text(".ed")), "PCs known to the cloud service are listed");
  await p.page.locator("label.chk", { hasText: "RECEPTION-02" }).locator("input").check();
  await p.page.getByLabel("Add a PC by its name").fill("bad name!");
  await p.btn("Add", p.page.locator(".ed")).click();
  await p.waitMsg(/letters, numbers, dots, dashes and underscores/);
  await p.page.getByLabel("Add a PC by its name").fill("LAB-7");
  await p.page.getByLabel("Add a PC by its name").press("Enter");
  assert(/LAB-7[\s\S]*added by name/.test(await p.text(".ed")), "the PC added by name");
  await p.btn("Save changes").click();
  const c = await p.waitCall((c) => c.path === "/api/account" && c.body.account === "SOLUTIONINFO\\reception", "save");
  eq(c.body.rule.pcs, { mode: "only", list: ["LAB-7"], ids: [{ id: "0b22d4e855667788", name: "RECEPTION-02" }] }, "allowed PCs: a PC that reported its hardware is saved by ID (2.1), a PC added by name stays a name");
  // back to any PC
  await p.page.locator('.segb[data-fk="p-any"]').click();
  assert(/sign in from any PC/.test(await p.text(".ed")), "any PC text");
});

test("users: stop a person signing in; reset to the defaults", async (env) => {
  const p = await openUsers(env);
  await pick(p, "priya");
  await p.page.getByRole("switch", { name: "Can sign in" }).click();
  await p.btn("Save changes").click();
  const c = await p.waitCall((c) => c.path === "/api/account" && c.body.account === "SOLUTIONINFO\\priya", "save");
  eq(c.body.rule.blocked, true, "blocked");
  await pick(p, "accounts1");
  await p.btn("Reset to defaults…").click();
  const d = p.dlg(); await d.waitFor();
  assert(/Reset accounts1 to the defaults\?/.test(await d.innerText()), "the question");
  await p.btn("Reset", d).click();
  const r = await p.waitCall((c) => c.path === "/api/account" && c.body.remove, "reset");
  eq(r.body, { account: "SOLUTIONINFO\\accounts1", remove: true }, "reset request");
  await until(async () => /accounts1\s+Full desktop/.test((await p.text("button.urow", {})).replace(/\s+/g, " ") + " " + (await p.page.locator("button.urow").allInnerTexts()).join(" ").replace(/\s+/g, " ")), "accounts1 to be a full-desktop person");
});

test("users: add a person, with suggestions and an error from the server", async (env) => {
  const p = await openUsers(env);
  await p.btn("Add person…").click();
  const d = p.dlg(); await d.waitFor();
  assert(await p.btn("Add person", d).isDisabled(), "Add person is usable with nothing typed");
  await p.waitText(/SOLUTIONINFO\\meena[\s\S]*Has signed in/, ".dbox");
  assert(/OFFICE-SRV\\backup1[\s\S]*This server/.test(await d.innerText()), "second suggestion");
  assert(!/SOLUTIONINFO\\accounts1/.test(await d.locator(".sugs").innerText()), "someone already listed is suggested");
  await d.locator("#d-acc").fill("nobody");
  await p.btn("Add person", d).click();
  await p.waitText(/That account was not found on this server or its domain/, ".dbox");
  assert((await p.dlg().count()) === 1, "the dialog closed on an error");
  await d.locator(".sug", { hasText: "SOLUTIONINFO\\meena" }).click();
  eq(await d.locator("#d-acc").inputValue(), "SOLUTIONINFO\\meena", "typed from the suggestion");
  await p.btn("Add person", d).click();
  const c = await p.waitCall((c) => c.path === "/api/account" && c.body.create && c.body.account === "SOLUTIONINFO\\meena", "create");
  eq(c.body, { account: "SOLUTIONINFO\\meena", create: true }, "create request");
  await d.waitFor({ state: "detached" });
  await p.waitMsg(/meena was added as an SI Remote workspace with no apps and no folders/);
  await until(async () => /meena/.test(await p.text(".edh")), "the new person to be chosen");
  assert(/Workspace\s+·\s+0 apps\s+·\s+0 folders/.test((await p.text("button.urow.sel")).replace(/\s+/g, " ")), "the new person's line");
  assert((await p.page.locator("button.urow").count()) === 5, "people in the list");
});

test("users: the workspace header shown to everyone", async (env) => {
  const p = await openUsers(env);
  const hdr = p.page.locator(".card.sect", { hasText: "Workspace header" });
  const save = p.btn("Save", hdr);
  assert(await save.isDisabled(), "Save is usable with nothing changed");
  assert(/SI\s+Solution Infotech\s+Welcome, accounts1/.test((await hdr.innerText()).replace(/\n+/g, " ")), "preview");
  await p.page.getByLabel("Company name").fill("Acme Accounts");
  assert(/AA\s+Acme Accounts\s+Welcome, accounts1/.test((await hdr.locator(".hp").innerText()).replace(/\n+/g, " ")), "preview follows typing");
  await save.click();
  const c = await p.waitCall((c) => c.path === "/api/settings" && c.body.workspace && c.body.workspace.company === "Acme Accounts", "save header");
  eq(c.body.workspace.showNotice, true, "show notice"); eq(c.body.workspace.catalog.length, 3, "programs kept");
  await p.waitMsg(/Saved\. People see the new header the next time they sign in/);
  assert(await save.isDisabled(), "Save stays usable after saving");
  await p.page.getByLabel("Tell users their use of the server is recorded (a line at the bottom of the workspace)").uncheck();
  await save.click();
  const c2 = await p.waitCall((c) => c.path === "/api/settings" && c.body.workspace && c.body.workspace.showNotice === false, "save notice");
  eq(c2.body.workspace.company, "Acme Accounts", "company kept");
});

test("users: settings for everyone — program limits, browsers, copy and paste", async (env) => {
  const p = await openUsers(env);
  const ev = p.page.locator("#for-everyone");
  assert(/tally\.exe/.test(await ev.innerText()) || (await ev.locator('input[aria-label="Program file"]').first().inputValue()) === "tally.exe", "the stored limit is shown");
  assert(/Running now[\s\S]*Tally[\s\S]*accounts1[\s\S]*1[\s\S]*1/i.test(await ev.innerText()), "running copies");
  assert(/Rule actions[\s\S]*Second copy closed/i.test(await ev.innerText()), "rule actions log");
  assert(await p.btn("Save for everyone").isDisabled(), "Save for everyone is usable with nothing changed");
  await p.btn("Add a program limit").click();
  await p.btn("Save for everyone").click();
  await p.waitMsg(/is not a program file name like tally\.exe/);
  const exes = ev.locator('input[aria-label="Program file"]');
  await exes.last().fill("tally.exe");
  await p.btn("Save for everyone").click();
  await p.waitMsg(/Each program can be listed only once/);
  await exes.last().fill("excel.exe");
  await ev.locator('input[aria-label="Name"]').last().fill("Excel");
  await ev.locator('input[aria-label="Copies per user"]').last().fill("2");
  await ev.getByLabel("Copy from the server to users' PCs").selectOption({ label: "Text only" });
  await ev.getByRole("switch", { name: "Users' printers" }).click();
  await ev.getByLabel("Chrome Memory Saver level").selectOption({ label: "Maximum: tabs sleep soon" });
  assert(/You have unsaved changes for everyone/.test(await ev.innerText()), "the bar");
  await p.btn("Save for everyone").click();
  { const dl = p.dlg(); await dl.waitFor(); assert(/Who gets the new limit\?[\s\S]*Excel: no limit → /.test(await dl.innerText()), "2.9: who gets the new limit is asked"); await dl.getByRole("button", { name: "Save" }).click(); }
  const c = await p.waitCall((c) => c.path === "/api/settings" && c.body.limits, "save for everyone");
  eq(c.body.redirection, { copyOut: 1, pasteIn: 5, drives: true, printers: false }, "redirection");
  eq(c.body.limits.map((l) => [l.exe, l.label, l.perUser, l.perServer, l.action, l.enabled]), [["tally.exe", "Tally", 1, 0, "close", true], ["excel.exe", "Excel", 2, 0, "close", true]], "limits");
  eq(c.body.browsers.chromeSavings, 2, "Chrome savings");
  await p.waitMsg(/Saved\. The rules apply on this server within a few seconds/);
  // the person's own limits now list both programs
  assert(/Excel[\s\S]*excel\.exe/.test(await p.text(".ed")), "the person's program limits follow");
  assert(await p.btn("Save for everyone").isDisabled(), "Save for everyone stays usable");
});

test("users: a person's own limit for a program", async (env) => {
  const p = await openUsers(env);
  const sel = p.page.getByLabel("Tally for accounts1");
  eq(await sel.inputValue(), "2", "the stored limit for accounts1");
  await sel.selectOption({ label: "Not allowed" });
  await p.btn("Save changes").click();
  const c = await p.waitCall((c) => c.path === "/api/account", "save");
  eq(c.body.rule.apps, { "tally.exe": -1 }, "apps");
  await p.waitMsg(/^Saved\./);                                  // the page redraws when the save is done; change the box after that
  await sel.selectOption({ label: "Same as everyone (1 copy)" });
  await p.btn("Save changes").click();
  const c2 = await p.waitCall((c) => c.path === "/api/account" && Object.keys(c.body.rule.apps).length === 0, "save without the limit");
  assert(c2, "limit removed");
});

test("users: what the domain controls cannot be changed here", async (env) => {
  env.mock.state.monitors.office.overridden = ["clipboard", "printers", "drives"];
  const p = await openUsers(env);
  assert((await p.page.locator("#for-everyone").getByText("Controlled by domain policy").count()) >= 2, "the domain notice is missing");
  assert(await p.page.getByLabel("Copy from the server to their PC").isDisabled(), "the person's copy setting can be changed");
  assert(await p.page.locator("#for-everyone").getByLabel("Copy from the server to users' PCs").isDisabled(), "the server copy setting can be changed");
  assert((await p.page.locator("#for-everyone").getByRole("switch", { name: "Users' printers" }).count()) === 0, "a switch is offered for a setting the domain controls");
});

test("users: a server that cannot do separate copy and paste says so", async (env) => {
  env.mock.state.monitors.office.clipboardDirections = false;
  const p = await openUsers(env);
  assert(/can only turn copy and paste fully on or off/.test(await p.text("#for-everyone")), "hint in the settings for everyone");
  assert(/Off” here also stops the other direction/.test(await p.text(".ed")), "hint in the person's settings");
});

test("users: a failed save is reported and the change is kept", async (env) => {
  const p = await openUsers(env);
  await app(p, "notepad").click();
  env.mock.state.failNext = { prefix: "/server/office/dash/api/account", code: 503, error: "SI Remote could not check whether this account is an administrator." };
  await p.btn("Save changes").click();
  await p.waitMsg(/could not check whether this account is an administrator/);
  assert(/You have unsaved changes/.test(await barText(p)) && (await p.btn("Save changes").isEnabled()), "the change must stay and be savable again");
  await p.btn("Save changes").click();
  await p.waitMsg(/^Saved\.$/);
});

test("users: a phone-sized window can choose, edit and save", async (env) => {
  const p = await openUsers(env, { w: 390, h: 844, touch: true });
  const o = await p.overflow(); assert(o.sw <= o.iw + 1, "page is wider than the window");
  await app(p, "notepad").tap();
  await p.btn("Save changes").scrollIntoViewIfNeeded();
  await p.btn("Save changes").tap();
  await p.waitCall((c) => c.path === "/api/account", "save");
  await row(p, "reception").tap();
  await p.waitText(/reception/, ".edh");
  const o2 = await p.overflow(); assert(o2.sw <= o2.iw + 1, "page is wider than the window after choosing a person");
});
