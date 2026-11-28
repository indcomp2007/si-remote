// SI Remote 2.4 (package B, automatic updates): the Console → "Program versions" page (super-admins only): upload with progress, the list with
// counts of PCs and servers per version, Make current / Withdraw / Delete, the server update window; and the Details line
// "Update to X downloaded, will install tonight" from live.update.
import crypto from "node:crypto";
import { test, open, until, sleep, assert, eq, SUPER, FORBIDDEN_WORDS } from "./harness.mjs";

const norm = (s) => String(s).replace(/\s+/g, " ").trim();
const lines = (p, sel) => p.page.locator(sel).evaluateAll((els) => els.map((e) => e.innerText.replace(/\s+/g, " ").trim()));
const ADMIN = { email: "manager@solutioninfotech.in", role: "admin", superAdmins: [SUPER], via: "access", version: "1.6", features: { usb: true, network: true }, device: null };
const exe = (n, seed) => { const b = Buffer.alloc(n); for (let i = 0; i < n; i++) b[i] = (i * 7 + seed) & 0xff; return b; };
async function openUpdates(env, o) {
  const p = await open(env, Object.assign({ hash: "#/console/updates" }, o || {}));
  await p.page.locator("#upd-list").waitFor();
  return p;
}

test("2.4 program versions: the nav tab, the list with counts, the window; admins do not see the page", async (env) => {
  const p = await openUpdates(env);
  const nav = await lines(p, ".cnav .cnb");
  eq(nav, ["Servers", "Devices", "Care requests", "Activity log", "Program versions", "Periods", "Permissions"], "the console nav has Program versions after Activity log (2.5: and Billing after it)");
  assert(await p.page.locator('.cnb.on:has-text("Program versions")').count() === 1, "the tab is marked current");
  const rows = await lines(p, "#upd-list .r.g-rel");
  eq(rows.length, 2, "two uploaded versions are listed");
  assert(/^UserSetup\.exe .*2\.3 Current 88\.1 MB .* 0 PCs Withdraw Delete$/.test(rows[0]), "the user row: version, Current pill, size, 0 PCs on 2.3 (the fixture PCs run 1.6), Withdraw: " + rows[0]);
  assert(/^ServerSetup\.exe .*2\.3 Current 90\.6 MB .* 1 server Withdraw Delete$/.test(rows[1]), "the server row counts the one 2.3 server: " + rows[1]);
  const t = norm(await p.text("#upd-list"));
  assert(/PCs on other versions: 1\.6 \(5\), unknown \(2\)/.test(t), "PCs on versions that were never uploaded are summed up: " + t);
  assert(/Servers on other versions: 2\.1 \(1\), 1\.5 \(1\), unknown \(1\)/.test(t), "servers too: " + t);
  eq(await p.page.locator("#upd-win").inputValue(), "02:00-05:00", "the window field shows the current window");
  assert(await p.page.locator("#upd-win-save").isDisabled(), "Save is disabled until the window changes");
  assert(await p.page.locator("#upd-go").isDisabled(), "Upload is disabled without a file");
  assert(!FORBIDDEN_WORDS.test(await p.text(".cwrap")), "no forbidden words on the page");

  // an admin: no tab, and the route falls back to the servers list
  const q = await open(env, { hash: "#/console/updates" });
  env.mock.state.me = Object.assign({}, ADMIN); env.mock.state.assigned = ["office"];
  await q.page.reload(); await q.ready();
  await q.page.locator(".cnav").waitFor();
  const nav2 = await lines(q, ".cnav .cnb");
  eq(nav2, ["Servers", "Devices", "Care requests"], "an admin has no Program versions tab");
  assert((await q.page.locator("#upd-list").count()) === 0, "…and #/console/updates shows the servers page for them");
});

test("2.4 program versions: upload with progress, then Make current, Withdraw, Delete", async (env) => {
  const p = await openUpdates(env);
  const buf = exe(300_000, 3);
  await p.page.locator("#upd-file").setInputFiles({ name: "UserSetup-2.4.exe", mimeType: "application/octet-stream", buffer: buf });
  await sleep(150);
  eq(await p.page.locator("#upd-ver").inputValue(), "2.4", "the version is read from the file name");
  eq(await p.page.locator("#upd-kind").inputValue(), "user", "the kind is read from the file name");
  assert(!(await p.page.locator("#upd-go").isDisabled()), "Upload is enabled with a file and a version");
  await p.btn("Upload").click();
  await p.waitMsg(/UserSetup 2\.4 uploaded \(293 KB\)/, 8000);
  const up = env.mock.state.uploads || [];
  eq(up.length, 1, "one upload reached the service");
  eq(up[0].size, 300_000, "with every byte");
  eq(up[0].sha256, crypto.createHash("sha256").update(buf).digest("hex"), "the bytes were not altered on the way");
  await until(async () => (await lines(p, "#upd-list .r.g-rel")).length === 3, "the list to show three versions");
  let rows = await lines(p, "#upd-list .r.g-rel");
  assert(/^UserSetup\.exe .*2\.4 293 KB .* 0 PCs Make current Delete$/.test(rows[0]), "the new version is first in its group, not current: " + rows[0]);
  assert((await p.page.locator("#upd-prog").count()) === 0, "the progress bar is gone");
  eq(await p.page.locator("#upd-ver").inputValue(), "", "the version field is cleared after the upload");

  // make current: the confirmation says what happens, then the pill moves
  await p.page.locator('[data-fk="rel-current-user-2.4"]').click();
  await p.dlg().waitFor();
  assert(/Make UserSetup 2\.4 current\?/.test(await p.dlg().innerText()) && /next check-in/.test(await p.dlg().innerText()), "the dialog explains what PCs do");
  await p.btn("Make current", p.dlg()).click();
  await p.waitMsg(/UserSetup 2\.4 is now the current version/);
  await until(async () => /2\.4 Current/.test((await lines(p, "#upd-list .r.g-rel"))[0]), "2.4 to be current");
  rows = await lines(p, "#upd-list .r.g-rel");
  assert(/2\.3 .*Make current Delete$/.test(rows[1]) && !/2\.3 Current/.test(rows[1]), "2.3 is no longer current: " + rows[1]);
  eq(env.mock.state.releases.current.user, "2.4", "the service was told");
  assert(await p.page.locator('[data-fk="rel-delete-user-2.4"]').isDisabled(), "the current version cannot be deleted");

  // delete the old one
  await p.page.locator('[data-fk="rel-delete-user-2.3"]').click();
  await p.dlg().waitFor();
  await p.btn("Delete", p.dlg()).click();
  await p.waitMsg(/Deleted\./);
  await until(async () => (await lines(p, "#upd-list .r.g-rel")).length === 2, "two versions left");
  assert(!env.mock.state.releases.items.some((i) => i.kind === "user" && i.version === "2.3"), "the service removed it");

  // withdraw
  await p.page.locator('[data-fk="rel-withdraw-user"]').click();
  await p.dlg().waitFor();
  assert(/Withdraw the current UserSetup\?/.test(await p.dlg().innerText()), "the withdraw dialog");
  await p.btn("Withdraw", p.dlg()).click();
  await p.waitMsg(/Withdrawn\./);
  await until(async () => !/Current/.test((await lines(p, "#upd-list .r.g-rel"))[0]), "no current user version");
  eq(env.mock.state.releases.current.user, undefined, "the service has no current user version");

  // a refused upload shows the service's sentence
  await p.page.locator("#upd-file").setInputFiles({ name: "ServerSetup.exe", mimeType: "application/octet-stream", buffer: exe(1000, 1) });
  await p.page.locator("#upd-ver").fill("two");
  await p.btn("Upload").click();
  await p.waitMsg(/Enter the version as it appears in the program/);
  await p.page.locator("#upd-ver").fill("2.5");
  env.mock.state.releases.store = false;
  await p.btn("Upload").click();
  await p.waitMsg(/file store is not set up/);
});

test("2.4 program versions: the server update window is saved and shown", async (env) => {
  const p = await openUpdates(env);
  await p.page.locator("#upd-win").fill("23:00-04:00");
  assert(!(await p.page.locator("#upd-win-save").isDisabled()), "Save is enabled after a change");
  await p.btn("Save").click();
  await p.waitMsg(/Servers update between 23:00-04:00/);
  eq(env.mock.state.releases.window, "23:00-04:00", "the service has the new window");
  await until(async () => /Now: 23:00-04:00/.test(norm(await p.text("#upd-window"))), "the note to show the new window");
  await p.page.locator("#upd-win").fill("11pm-4am");
  await p.btn("Save").click();
  await p.waitMsg(/Enter the window as HH:MM-HH:MM/);
});

test("2.4 program versions: without the file store the page says what the operator must do", async (env) => {
  env.mock.state.releases.store = false;
  const p = await openUpdates(env);
  assert(/file store is not set up/.test(await p.text("#upd-nostore")), "the note is shown");
  await p.page.locator("#upd-file").setInputFiles({ name: "UserSetup-2.4.exe", mimeType: "application/octet-stream", buffer: exe(10, 1) });
  await sleep(100);
  assert(await p.page.locator("#upd-go").isDisabled(), "Upload stays disabled");
  assert(await p.page.locator('[data-fk="rel-current-user-2.3"], [data-fk="rel-withdraw-user"]').first().isVisible(), "the list still shows what was uploaded before");
});

test("2.4 details: 'Update to X downloaded, will install tonight' from live.update", async (env) => {
  env.mock.state.monitors.office.update = { pending: "2.4", at: null, window: "02:00-05:00" };
  const p = await open(env, { hash: "#/s/office/details" });
  await p.page.locator("#d-update").waitFor();
  eq(norm(await p.text("#d-update")), "Update to 2.4 downloaded, will install tonight between 02:00-05:00 when nobody is signed in.", "the Details line");
  assert(!FORBIDDEN_WORDS.test(await p.text("#d-update")), "no forbidden words");
  env.mock.state.monitors.office.update = { pending: "2.4", at: new Date(Date.now() + 3 * 3600_000).toISOString(), window: "02:00-05:00" };
  const q = await open(env, { hash: "#/s/office/details" });
  await q.page.locator("#d-update").waitFor();
  assert(/^Update to 2\.4 downloaded, will install at .+\.$/.test(norm(await q.text("#d-update"))), "the line shows the time once the monitor has one: " + norm(await q.text("#d-update")));
  env.mock.state.monitors.office.update = null;
  const r = await open(env, { hash: "#/s/office/details" });
  await r.page.locator(".kvr").first().waitFor();
  await sleep(300);
  assert((await r.page.locator("#d-update").count()) === 0, "no line when the monitor reports no update");
});

test("2.4 program versions: a phone-sized window fits without sideways scrolling", async (env) => {
  const p = await openUpdates(env, { w: 390, h: 760, touch: true });
  const o = await p.overflow();
  assert(o.sw <= o.iw + 1, "no horizontal overflow: " + JSON.stringify(o));
  assert(/Current/.test(norm(await p.text("#upd-list"))), "the rows are readable");
});
