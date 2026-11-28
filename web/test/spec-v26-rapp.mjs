// SI Remote 2.6 (package RAPP): Details → "Published apps": the list (icon, name, program line, Ready), Add (Start-menu picker fills the
// path, the post to /api/remoteapps, the sentence), Remove (confirm, post, sentence), the main-administrator gate, the 2.6 gate,
// a monitor that cannot answer, and the forbidden words.
import { test, open, until, assert, eq, SUPER, FORBIDDEN_WORDS } from "./harness.mjs";

const norm = (s) => String(s).replace(/\s+/g, " ").trim();
const ADMIN = { email: "manager@solutioninfotech.in", role: "admin", superAdmins: [SUPER], via: "link", version: "2.6", features: { usb: true, network: true }, device: null };
const modern = (env) => { const m = env.mock.state.monitors.office; m.version = "2.6"; m.live.version = "2.6"; env.mock.state.subs.office.version = "2.6"; return m; };
const asAdmin = (env) => { env.mock.state.me = Object.assign({}, ADMIN); env.mock.state.assigned = ["office", "tally"]; };
const openCard = async (env, o) => { const p = await open(env, Object.assign({ hash: "#/s/office/details" }, o || {})); await p.page.locator("#rapp-card .r.g-rapp, #rapp-card .empty, #rapp-old, #rapp-err").first().waitFor(); return p; };
const card = (p) => p.page.locator("#rapp-card");

test("2.6 apps: the card lists the published apps with icon, name, program line and Ready; the pill counts them", async (env) => {
  modern(env);
  const p = await openCard(env);
  const c = card(p);
  const t = norm(await c.innerText());
  assert(/Published apps/.test(t) && /Programs that open as a window on the PC/.test(t), "the heading: " + t.slice(0, 200));
  eq(await c.locator(".r.g-rapp").count(), 2, "two rows");
  const first = c.locator('.r.g-rapp[data-app="a1b2c3d4"]');
  eq(norm(await first.locator(".rappname").innerText()), "Tally Prime", "the name");
  assert(await first.locator("img.rappico").count() === 1 && /^data:image\/png;base64,/.test(await first.locator("img.rappico").getAttribute("src")), "the icon is the monitor's PNG");
  eq(norm(await first.locator(".mono").innerText()), "C:\\Program Files\\TallyPrime\\tally.exe", "the program line");
  assert(/Ready/.test(await first.innerText()), "Ready");
  const second = c.locator('.r.g-rapp[data-app="e5f6a7b8"]');
  assert(await second.locator(".rappnone").count() === 1 && norm(await second.locator(".rappnone").innerText()) === "M", "no icon: the initial instead");
  eq(norm(await second.locator(".mono").innerText()), "C:\\Program Files\\Microsoft Office\\root\\Office16\\EXCEL.EXE /safe", "the arguments follow the path");
  eq(norm(await c.locator(".ph2 .pill").innerText()), "2", "the count pill");
  assert(/Add an app…/.test(t) && /Each PC gets a Desktop shortcut “<App> - Office_Srever”/.test(t), "the Add button and the shortcut sentence");
  assert(await p.page.getByRole("button", { name: "Remove", exact: true }).count() === 2, "a Remove button per row for the main administrator");
  assert(!FORBIDDEN_WORDS.test(t), "forbidden words");
  const reads = p.reads((r) => r.path === "/api/remoteapps");
  assert(reads.length >= 1, "the list was read from the monitor");
});

test("2.6 apps: Add — the Start-menu picker fills the path, the post carries exe, name and args, the row appears, the sentence", async (env) => {
  modern(env);
  const p = await openCard(env);
  await p.btn("Add an app…").click();
  const dlg = p.dlg();
  await dlg.waitFor();
  assert(/Publish an app of Office_Srever/.test(await dlg.innerText()), "the title");
  await until(async () => (await dlg.locator("#rapp-pick option").count()) >= 5, "the Start-menu catalogue loaded");
  await dlg.locator("#rapp-pick").selectOption("chrome");
  eq(await dlg.locator("#rapp-exe").inputValue(), "C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe", "the path from the catalogue");
  eq(await dlg.locator("#rapp-name").inputValue(), "Google Chrome", "the name from the catalogue");
  eq(await dlg.locator("#rapp-args").inputValue(), "--profile-directory=Default", "the arguments from the catalogue");
  await dlg.locator("#rapp-name").fill("Browser");
  await p.btn("Publish", dlg).click();
  const c = await p.waitCall((x) => x.path === "/api/remoteapps" && x.body && x.body.action === "add", "the add post");
  eq(c.body, { action: "add", exe: "C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe", name: "Browser", args: "--profile-directory=Default" }, "the body");
  await p.waitMsg(/^Browser is published\. PCs get the shortcut within a few minutes\.$/);
  await until(async () => (await card(p).locator(".r.g-rapp").count()) === 3, "three rows");
  eq(norm(await card(p).locator(".r.g-rapp").nth(2).locator(".rappname").innerText()), "Browser", "the new row");
  eq(norm(await card(p).locator(".ph2 .pill").innerText()), "3", "the pill");
  assert(env.mock.state.monitors.office.rapp.apps.length === 3, "the monitor holds three apps");
});

test("2.6 apps: Add — the server's sentences stay in the dialog (empty path, not a program, a file that is not there, already published)", async (env) => {
  modern(env);
  const p = await openCard(env);
  await p.btn("Add an app…").click();
  const dlg = p.dlg();
  await dlg.waitFor();
  await p.btn("Publish", dlg).click();
  await until(async () => /Type the full path of the program, or choose one from the Start menu\./.test(await dlg.innerText()), "the empty-path sentence");
  await dlg.locator("#rapp-exe").fill("C:\\Tally\\readme.txt");
  await p.btn("Publish", dlg).click();
  await until(async () => /Only programs \(\.exe files\) can be published\./.test(await dlg.innerText()), "the .exe sentence (checked on the page, no post)");
  assert(!p.calls().some((x) => x.path === "/api/remoteapps"), "nothing was posted yet");
  await dlg.locator("#rapp-exe").fill("D:\\Apps\\missing.exe");
  await p.btn("Publish", dlg).click();
  await until(async () => /That file is not on this server\. Check the path and try again\./.test(await dlg.innerText()), "the server's sentence for a missing file");
  await dlg.locator("#rapp-exe").fill("C:\\Program Files\\TallyPrime\\tally.exe");
  await p.btn("Publish", dlg).click();
  await until(async () => /That program is already published\./.test(await dlg.innerText()), "already published");
  await dlg.locator("#rapp-exe").fill("C:\\Windows\\System32\\cmd.exe");
  await p.btn("Publish", dlg).click();
  await until(async () => /That program cannot be published: it would give people a way out of their session\./.test(await dlg.innerText()), "a blocked program");
  assert(await dlg.isVisible(), "the dialog stays open");
  eq(await card(p).locator(".r.g-rapp").count(), 2, "still two rows");
});

test("2.6 apps: Remove asks first, posts the id, the row goes and the sentence names the app", async (env) => {
  modern(env);
  const p = await openCard(env);
  await p.page.locator('[data-fk="rapp-rm-e5f6a7b8"]').click();
  const dlg = p.dlg();
  await dlg.waitFor();
  assert(/Remove Microsoft Excel\?/.test(await dlg.innerText()) && /The shortcut disappears from every PC at its next check-in/.test(await dlg.innerText()), "the question");
  await p.btn("Cancel", dlg).click();
  eq(await card(p).locator(".r.g-rapp").count(), 2, "cancel keeps it");
  assert(!p.calls().some((x) => x.path === "/api/remoteapps"), "nothing posted on cancel");
  await p.page.locator('[data-fk="rapp-rm-e5f6a7b8"]').click();
  await p.dlg().waitFor();
  await p.btn("Remove", p.dlg()).click();
  const c = await p.waitCall((x) => x.path === "/api/remoteapps" && x.body && x.body.action === "remove", "the remove post");
  eq(c.body, { action: "remove", id: "e5f6a7b8" }, "the body");
  await p.waitMsg(/^Microsoft Excel is no longer published\.$/);
  await until(async () => (await card(p).locator(".r.g-rapp").count()) === 1, "one row left");
  eq(norm(await card(p).locator(".ph2 .pill").innerText()), "1", "the pill");
});

test("2.6 apps: an administrator sees the list but cannot add or remove", async (env) => {
  modern(env); asAdmin(env);
  const p = await openCard(env);
  const t = norm(await card(p).innerText());
  eq(await card(p).locator(".r.g-rapp").count(), 2, "the two rows");
  assert(await p.btn("Add an app…").count() === 0 && await p.page.getByRole("button", { name: "Remove", exact: true }).count() === 0, "no Add, no Remove");
  assert(/Only the main administrator can add or remove apps\./.test(t), "the sentence");
  assert(!FORBIDDEN_WORDS.test(t), "forbidden words");
});

test("2.6 apps: a 2.5 server is asked to update; nothing is read from it", async (env) => {
  const m = env.mock.state.monitors.office; m.version = "2.5"; m.live.version = "2.5"; env.mock.state.subs.office.version = "2.5";
  const p = await openCard(env);
  eq(norm(await p.text("#rapp-old")), "Update this server to 2.6 to use this.", "the gate");
  assert(await p.btn("Add an app…").count() === 0, "no Add button");
  assert(!p.reads((r) => r.path === "/api/remoteapps").length, "the route was not asked");
});

test("2.6 apps: the empty list, and a monitor that cannot answer shows a sentence, not an error", async (env) => {
  const m = modern(env);
  m.rapp.apps = []; m.rapp.rev = 0;
  let p = await openCard(env);
  assert(/No apps are published yet\. Add one with the button below\./.test(norm(await card(p).innerText())), "the empty sentence for the main administrator");
  eq(norm(await card(p).locator(".ph2 .pill").innerText()), "0", "the pill says 0");
  await p.ctx.close();
  env.mock.reset(); modern(env);
  env.mock.state.failNext = { prefix: "/server/office/dash/api/remoteapps", code: 504, error: "The server did not answer in time. It may be switched off, offline or busy. Try again in a moment." };
  p = await openCard(env);
  eq(norm(await p.text("#rapp-err")), "The server did not answer in time. It may be switched off, offline or busy. Try again in a moment.", "the monitor's failure as a sentence");
});

test("2.6 apps: narrow screen — the card fits without sideways scrolling", async (env) => {
  modern(env);
  const p = await openCard(env, { w: 390, h: 800 });
  const o = await p.overflow();
  assert(o.sw <= o.iw + 1, "no horizontal overflow: " + JSON.stringify(o));
  eq(await card(p).locator(".r.g-rapp").count(), 2, "the rows are there");
});
