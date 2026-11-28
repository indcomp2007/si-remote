// SI Remote 2.3: the "Wrong passwords" card (brute-force protection per PC), the Dashboard line from live.brute, network access per person,
// and the sign-in screen of the PCs (branding) on the Details tab.
import zlib from "node:zlib";
import { test, open, until, sleep, assert, eq, SUPER, FORBIDDEN_WORDS } from "./harness.mjs";

const norm = (s) => String(s).replace(/\s+/g, " ").trim();
const mon = (env) => env.mock.state.monitors.office;
const ADMIN = { email: "manager@solutioninfotech.in", role: "admin", superAdmins: [SUPER], via: "link", version: "1.6", features: { usb: true, network: true }, device: null };
const asAdmin = (env) => { env.mock.state.me = Object.assign({}, ADMIN); env.mock.state.assigned = ["office"]; };
const OLD23 = "Update this server to 2.3 to use this.";
const makeOld = (env) => { env.mock.state.subs.office.version = "2.2"; env.mock.state.monitors.office.version = "2.2"; };
const secCalls = (p) => p.calls().filter((c) => c.sub === "office" && c.path === "/api/security");
const swOf = (scope, name) => scope.getByRole("switch", { name, exact: true });
async function openSec(env, o) {
  const p = await open(env, Object.assign({ hash: "#/s/office/security" }, o || {}));
  await p.page.locator("#brute-card").waitFor();
  return p;
}
const brute = (p) => p.page.locator("#brute-card");
const rowOf = (p, name) => brute(p).locator(".r.g-brt", { hasText: name });
const lines = (p, sel) => p.page.locator(sel).evaluateAll((els) => els.map((e) => e.innerText.replace(/\s+/g, " ").trim()));

/* ───────── a small PNG writer for the logo tests (a gradient, so it is not trivially small) ───────── */
function crc32(buf) { let c, crc = 0xffffffff; for (let n = 0; n < buf.length; n++) { c = (crc ^ buf[n]) & 0xff; for (let k = 0; k < 8; k++) c = c & 1 ? 0xedb88320 ^ (c >>> 1) : c >>> 1; crc = (crc >>> 8) ^ c; } return (crc ^ 0xffffffff) >>> 0; }
function chunk(type, data) { const len = Buffer.alloc(4); len.writeUInt32BE(data.length); const td = Buffer.concat([Buffer.from(type), data]); const crc = Buffer.alloc(4); crc.writeUInt32BE(crc32(td)); return Buffer.concat([len, td, crc]); }
function makePng(w, h) {
  const ihdr = Buffer.alloc(13); ihdr.writeUInt32BE(w, 0); ihdr.writeUInt32BE(h, 4); ihdr[8] = 8; ihdr[9] = 2;
  const raw = Buffer.alloc((w * 3 + 1) * h);
  for (let y = 0; y < h; y++) for (let x = 0; x < w; x++) { const i = y * (w * 3 + 1) + 1 + x * 3; raw[i] = (x * 255 / w) | 0; raw[i + 1] = (y * 255 / h) | 0; raw[i + 2] = ((x ^ y) & 0xff); }
  return Buffer.concat([Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]), chunk("IHDR", ihdr), chunk("IDAT", zlib.deflateSync(raw)), chunk("IEND", Buffer.alloc(0))]);
}
const dataUrlBytes = (u) => { const b = u.slice(u.indexOf(",") + 1); return Math.floor(b.length * 3 / 4) - (b.endsWith("==") ? 2 : b.endsWith("=") ? 1 : 0); };

/* ═════════ Security: Wrong passwords ═════════ */
test("2.3 wrong passwords: settings, the PCs that were paused or blocked, and Unblock", async (env) => {
  const p = await openSec(env);
  const t = norm(await brute(p).innerText());
  assert(/Wrong passwords/.test(t) && /2 PCs blocked/.test(t), "heading and pill: " + t.slice(0, 200));
  eq(await brute(p).locator("#br-pauseAfter").inputValue(), "5", "pause after");
  eq(await brute(p).locator("#br-pauseWindowMin").inputValue(), "10", "pause window");
  eq(await brute(p).locator("#br-pauseMin").inputValue(), "15", "pause minutes");
  eq(await brute(p).locator("#br-blockAfter").inputValue(), "20", "block after");
  eq(await brute(p).locator("#br-blockWindowMin").inputValue(), "1440", "block window");
  assert(await brute(p).locator('input[data-fk="br-lock"]').isChecked(), "lock the Windows account is on");
  eq(await swOf(brute(p), "Wrong passwords").getAttribute("aria-checked"), "true", "the switch is on");
  const rows = await lines(p, "#brute-card .r.g-brt");
  eq(rows.length, 5, "three PCs and two internet addresses");
  assert(/^ACCOUNTS-01 .*accounts1 2 OK — Block$/.test(rows[0]), "an OK PC row with Block (2.4: a PC is blocked only by hand): " + rows[0]);
  assert(/^RECEPTION-02 .*reception 6 Paused .+ Unblock Block$/.test(rows[1]), "a paused row with its time, Unblock and Block: " + rows[1]);
  assert(/^LAB-7 .*guest 23 Blocked You unblock it Unblock$/.test(rows[2]), "a blocked row (by the administrator): " + rows[2]);
  assert(/^203\.0\.113\.9 ram 7 Known address — not blocked —$/.test(rows[4]), "a known address: never blocked, no buttons: " + rows[4]);
  assert(!/9F3A|0B22|C0FF/.test(norm(await brute(p).innerText())) && /•••• Show/.test(rows[0]), "IDs are hidden until asked for");
  assert(await p.btn("Save", brute(p)).isDisabled(), "nothing to save yet");
  // unblock
  await rowOf(p, "LAB-7").getByRole("button", { name: "Unblock" }).click();
  const c = await p.waitCall((x) => x.sub === "office" && x.path === "/api/security" && x.body.action === "bruteUnblock", "unblock");
  eq(c.body, { action: "bruteUnblock", id: "c0ffee0011223344" }, "body");
  await p.waitMsg(/LAB-7 can try again\./);
  await until(async () => /LAB-7 .*guest 0 OK — Block$/.test((await lines(p, "#brute-card .r.g-brt"))[2]), "the row to show OK with Block");
  // 2.4: block a PC by hand
  await rowOf(p, "ACCOUNTS-01").getByRole("button", { name: "Block", exact: true }).click();
  const bl = await p.waitCall((x) => x.sub === "office" && x.path === "/api/security" && x.body.action === "bruteBlock", "block");
  eq(bl.body, { action: "bruteBlock", id: "9f3a1c7e00112233" }, "the PC id is sent");
  await p.waitMsg(/ACCOUNTS-01 is blocked until you unblock it\./);
  await until(async () => /^ACCOUNTS-01 .*accounts1 2 Blocked You unblock it Unblock$/.test((await lines(p, "#brute-card .r.g-brt"))[0]), "the row to show Blocked with Unblock only");
  eq(await rowOf(p, "198.51.100.23").getByRole("button", { name: "Block", exact: true }).count(), 0, "an address row has no Block button");
  // change the numbers and save
  await brute(p).locator("#br-pauseAfter").fill("3");
  await brute(p).locator("#br-pauseMin").fill("30");
  await brute(p).locator('input[data-fk="br-lock"]').uncheck();
  assert(await p.btn("Save", brute(p)).isEnabled(), "Save is enabled after a change");
  await p.btn("Save", brute(p)).click();
  const s = await p.waitCall((x) => x.sub === "office" && x.path === "/api/security" && x.body.action === "bruteSave", "save");
  eq(s.body.brute, { on: true, pauseAfter: 3, pauseWindowMin: 10, pauseMin: 30, blockAfter: 20, blockWindowMin: 1440, lockAccount: false, permAfter: 10, permWindowMin: 1440, unknownOn: true, unknownNames: 2, unknownTries: 3 }, "the whole brute object is sent");
  await p.waitMsg(/^Saved\.$/);
  eq(mon(env).brute.pauseAfter, 3, "kept by the server");
  await until(async () => await p.btn("Save", brute(p)).isDisabled(), "Save disabled again after saving");
  // bad numbers are refused on the page
  await brute(p).locator("#br-blockAfter").fill("2");
  await p.btn("Save", brute(p)).click();
  await p.waitMsg(/Block after more wrong passwords than pause after\./);
  await brute(p).locator("#br-blockAfter").fill("5000");
  await p.btn("Save", brute(p)).click();
  await p.waitMsg(/between 1 and 1,000/);
  eq(secCalls(p).filter((x) => x.body.action === "bruteSave").length, 1, "nothing more was sent");
  await p.btn("Discard", brute(p)).click();
  eq(await brute(p).locator("#br-blockAfter").inputValue(), "20", "discard goes back to the saved value");
  // the switch
  await swOf(brute(p), "Wrong passwords").click();
  const off = await p.waitCall((x) => x.sub === "office" && x.path === "/api/security" && x.body.action === "bruteSave" && x.body.brute.on === false, "switch off");
  eq(off.body.brute.pauseAfter, 3, "the switch sends the saved numbers with on:false");
  await p.waitMsg(/no longer counted/);
  assert(!FORBIDDEN_WORDS.test(await brute(p).innerText()), "no forbidden words");
});

test("2.3 wrong passwords: an administrator sees the card but cannot change it", async (env) => {
  asAdmin(env);
  const p = await openSec(env, { mode: "portal" });
  const t = norm(await brute(p).innerText());
  assert(/Only the main administrator can change this/.test(t), "the sentence");
  assert(await brute(p).locator("#br-pauseAfter").isDisabled() && await swOf(brute(p), "Wrong passwords").isDisabled(), "inputs and switch disabled");
  eq(await brute(p).getByRole("button", { name: "Unblock" }).count(), 0, "no Unblock button");
  eq(await brute(p).getByRole("button", { name: "Block", exact: true }).count(), 0, "no Block button");
  assert(/RECEPTION-02 .*Paused/.test(t) && /LAB-7 .*Blocked/.test(t), "the list is still shown");
});

test("2.3 wrong passwords: an older server asks for the update and sends nothing", async (env) => {
  makeOld(env);
  const p = await openSec(env);
  eq(norm(await brute(p).locator("#brute-old").innerText()), OLD23, "the sentence");
  eq(await brute(p).locator("#br-pauseAfter").count(), 0, "no inputs");
  eq(secCalls(p).length, 0, "nothing was sent");
});

test("2.4 wrong passwords: the permanent block of internet addresses — settings, the Permanent pill and the names that do not exist", async (env) => {
  const p = await openSec(env);
  const perm = brute(p).locator("#brute-perm");
  const t = norm(await perm.innerText());
  assert(/Block permanently after .*wrong passwords within .*minutes \(0 = never\)\./.test(t), "the first sentence: " + t);
  assert(/Block permanently when user names that do not exist are tried/.test(t) && /after .*different names or .*attempts within 24 hours\./.test(t), "the second sentence: " + t);
  eq(await perm.locator("#br-permAfter").inputValue(), "10", "permanent after");
  eq(await perm.locator("#br-permWindowMin").inputValue(), "1440", "its window");
  eq(await perm.locator("#br-unknownNames").inputValue(), "2", "different names");
  eq(await perm.locator("#br-unknownTries").inputValue(), "3", "attempts");
  assert(await perm.locator('input[data-fk="br-unk"]').isChecked(), "unknown names is on");
  // the row of the permanently blocked address
  const row = norm(await rowOf(p, "198.51.100.23").innerText());
  assert(/^198\.51\.100\.23 test Names that do not exist: test, admin 3 Permanent You unblock it Unblock$/.test(row), "the address row shows Permanent and the names: " + row);
  assert(/LAB-7 .*guest 23 Blocked You unblock it Unblock$/.test(norm(await rowOf(p, "LAB-7").innerText())), "an ordinary block still says Blocked");
  assert(/2 PCs blocked/.test(norm(await brute(p).innerText())), "the pill counts both");
  // save the new numbers; 0 means never
  await perm.locator("#br-permAfter").fill("0");
  await perm.locator("#br-unknownTries").fill("5");
  await perm.locator('input[data-fk="br-unk"]').uncheck();
  await p.btn("Save", brute(p)).click();
  const s = await p.waitCall((x) => x.sub === "office" && x.path === "/api/security" && x.body.action === "bruteSave", "save");
  eq(s.body.brute, { on: true, pauseAfter: 5, pauseWindowMin: 10, pauseMin: 15, blockAfter: 20, blockWindowMin: 1440, lockAccount: true, permAfter: 0, permWindowMin: 1440, unknownOn: false, unknownNames: 2, unknownTries: 5 }, "the new fields go with the rest");
  await p.waitMsg(/Saved\./);
  eq(mon(env).brute.permAfter, 0, "kept by the server");
  eq(mon(env).brute.unknownOn, false, "the switch too");
  // out of range is refused on the page
  await perm.locator("#br-unknownNames").fill("50");
  await p.btn("Save", brute(p)).click();
  await p.waitMsg(/Use whole numbers: different user names that do not exist between 1 and 20\./);
  await perm.locator("#br-unknownNames").fill("2");
  await perm.locator("#br-permAfter").fill("5000");
  await p.btn("Save", brute(p)).click();
  await p.waitMsg(/Use whole numbers: wrong passwords before a permanent block \(0 = never\) between 0 and 1,000\./);
  eq(secCalls(p).filter((x) => x.body.action === "bruteSave").length, 1, "nothing more was sent");
  // unblock the address
  await rowOf(p, "198.51.100.23").getByRole("button", { name: "Unblock" }).click();
  const c = await p.waitCall((x) => x.sub === "office" && x.path === "/api/security" && x.body.action === "bruteUnblock", "unblock");
  eq(c.body, { action: "bruteUnblock", id: "addr:198.51.100.23" }, "the address key is sent as the id");
  await until(async () => /198\.51\.100\.23 test 0 OK —$/.test(norm(await rowOf(p, "198.51.100.23").innerText())), "the row to show OK without the names");
  assert(!FORBIDDEN_WORDS.test(await brute(p).innerText()), "no forbidden words");
});

test("2.4 wrong passwords: a 2.3 server without the permanent block shows the card without those lines", async (env) => {
  const b = mon(env).brute;
  for (const k of ["permAfter", "permWindowMin", "unknownOn", "unknownNames", "unknownTries"]) delete b[k];
  for (const x of mon(env).brutePcs) { delete x.permanent; delete x.names; delete x.known; delete x.adminBlocked; }
  const p = await openSec(env);
  eq(await brute(p).locator("#brute-perm").count(), 0, "no permanent lines");
  eq(await brute(p).getByRole("button", { name: "Block", exact: true }).count(), 0, "no Block button for a server that blocks PCs by the count");
  assert(/Pauses, then blocks|one that keeps going is blocked until you unblock it/.test(norm(await brute(p).innerText())), "the older sentence");
  eq(await brute(p).locator("#br-pauseAfter").inputValue(), "5", "the rest is there");
  await brute(p).locator("#br-pauseAfter").fill("4");
  await p.btn("Save", brute(p)).click();
  const s = await p.waitCall((x) => x.sub === "office" && x.path === "/api/security" && x.body.action === "bruteSave", "save");
  eq(s.body.brute, { on: true, pauseAfter: 4, pauseWindowMin: 10, pauseMin: 15, blockAfter: 20, blockWindowMin: 1440, lockAccount: true }, "no 2.4 fields are sent to a 2.3 server");
});

test("2.3 blocked addresses: an address shared from another server shows 'Shared from <server>'", async (env) => {
  mon(env).harden.badIps.push({ addr: "203.0.113.77", reason: "Blocked on Srv Branch", since: new Date(Date.now() - 600_000).toISOString(), until: new Date(Date.now() + 22 * 3600_000).toISOString(), auto: false, from: "Srv Branch" });
  const p = await openSec(env);
  await p.page.locator('#bip-card .r[data-addr="203.0.113.77"]').waitFor();
  const row = norm(await p.page.locator('#bip-card .r[data-addr="203.0.113.77"]').innerText());
  assert(/^203\.0\.113\.77 Blocked on Srv Branch/.test(row) && /Shared from Srv Branch/.test(row) && !/By hand/.test(row), "shared row: " + row);
  const rows = await lines(p, "#bip-card .r.g-bip");
  assert(rows.some((r) => /Automatic/.test(r)) && rows.some((r) => /By hand/.test(r)), "the other rows keep their tags");
});

/* ═════════ Dashboard ═════════ */
test("2.3 Dashboard: the line from live.brute, and the link to Security", async (env) => {
  const p = await open(env, { hash: "#/s/office/dashboard" });
  await p.page.locator("#brute-line").waitFor();
  eq(norm(await p.text("#brute-line")), "2 PCs blocked · 1 PC paused after wrong passwords · See Security", "the line");
  await p.page.locator("#brute-line").getByRole("button", { name: "See Security" }).click();
  await p.page.waitForSelector('.tab.on[data-tab="security"]');
  await p.page.locator("#brute-card").waitFor();
  // none → no line
  for (const x of mon(env).brutePcs) { x.state = "ok"; x.until = null; }
  await p.tab("dashboard");
  await p.page.locator(".r.g-who").first().waitFor();
  await p.btn("Refresh").click();
  await sleep(400);
  eq(await p.page.locator("#brute-line").count(), 0, "no line when nothing is paused or blocked");
  makeOld(env);
  await p.page.reload(); await p.page.locator(".r.g-who").first().waitFor();
  eq(await p.page.locator("#brute-line").count(), 0, "no line for an older server");
});

/* ═════════ Users & access: network ═════════ */
async function openUsers(env) {
  const p = await open(env, { hash: "#/s/office/users" });
  await until(async () => /accounts1/.test(await p.text(".edh")), "the first person");
  return p;
}
const folderBox = (p) => p.page.locator(".card.sect", { hasText: "Folders shown as drives" });

test("2.3 network access per person: off by default, switch on, saved as network:true", async (env) => {
  const p = await openUsers(env);
  const sw = swOf(folderBox(p), "Allow network access");
  eq(await sw.getAttribute("aria-checked"), "false", "off by default (the saved rule has no network field)");
  assert(/the network is hidden and blocked/.test(norm(await folderBox(p).locator("#net-row").innerText())), "the off wording");
  await sw.click();
  assert(/You have unsaved changes/.test(await p.text(".ed .savebar")), "unsaved");
  assert(/can open other computers on the network/.test(norm(await folderBox(p).locator("#net-row").innerText())), "the on wording");
  await p.btn("Save changes").click();
  const c = await p.waitCall((x) => x.path === "/api/account", "save");
  eq(c.body.rule.network, true, "network: true");
  await p.waitMsg(/^Saved\.$/);
  eq(mon(env).accounts[0].rule.network, true, "kept by the server");
  await p.page.reload(); await until(async () => /accounts1/.test(await p.text(".edh")), "reload");
  eq(await swOf(folderBox(p), "Allow network access").getAttribute("aria-checked"), "true", "read back");
  await swOf(folderBox(p), "Allow network access").click();
  await p.btn("Save changes").click();
  const c2 = await p.waitCall((x) => x.path === "/api/account" && x.body.rule.network === false, "save off");
  eq(c2.body.rule.network, false, "network: false is sent as false, not left out");
});

test("2.3 network access: an older server shows the sentence and sends no network field", async (env) => {
  makeOld(env);
  const p = await openUsers(env);
  eq(await swOf(folderBox(p), "Allow network access").count(), 0, "no switch");
  assert(norm(await folderBox(p).locator("#net-old").innerText()).includes(OLD23), "the sentence");
  await folderBox(p).getByLabel("Access to Accounts", { exact: true }).selectOption("ro");
  await p.btn("Save changes").click();
  const c = await p.waitCall((x) => x.path === "/api/account", "save");
  assert(!("network" in c.body.rule), "no network field for an older server");
});

/* ═════════ Details: the sign-in screen ═════════ */
async function openDetails(env, o) {
  const p = await open(env, Object.assign({ hash: "#/s/office/details" }, o || {}));
  await p.page.locator("#brand-card #brand-name").waitFor();
  return p;
}
const brand = (p) => p.page.locator("#brand-card");
const brandCalls = (p) => p.calls().filter((c) => c.path === "/server/office/branding");

test("2.3 sign-in screen: the defaults, the live preview, save and reset", async (env) => {
  const p = await openDetails(env);
  const t = norm(await brand(p).innerText());
  assert(/Sign-in screen/.test(t) && /Default/.test(t) && /No logo/.test(t), "the card: " + t.slice(0, 200));
  eq(await brand(p).locator("#brand-name").inputValue(), "Office_Srever", "name = the server's name");
  eq(await brand(p).locator("#brand-hex").inputValue(), "#1F4E9C", "the default colour");
  eq(await brand(p).locator("#brand-welcome").inputValue(), "Sign in to continue", "the default welcome line");
  const prev = p.page.locator("#brand-preview");
  assert(/Office_Srever Sign in to continue/i.test(norm(await prev.innerText())) && /user name password connect/i.test(norm(await prev.innerText())), "the preview: " + norm(await prev.innerText()));
  eq(await prev.locator(".bpanel").evaluate((e) => getComputedStyle(e).backgroundColor), "rgb(31, 78, 156)", "the panel has the colour");
  assert(await p.btn("Save", brand(p)).isDisabled(), "nothing to save yet");
  // type and watch the preview
  await brand(p).locator("#brand-name").fill("Acme Accounts");
  await brand(p).locator("#brand-welcome").fill("Welcome to Acme");
  await brand(p).locator("#brand-hex").fill("#a0b1c2");
  await until(async () => /Acme Accounts Welcome to Acme/.test(norm(await prev.innerText())), "the preview to follow the typing");
  eq(await prev.locator(".bpanel").evaluate((e) => getComputedStyle(e).backgroundColor), "rgb(160, 177, 194)", "the preview colour follows the hex box");
  eq(await brand(p).locator("#brand-color").inputValue(), "#a0b1c2", "the colour picker follows the hex box");
  assert(await p.btn("Save", brand(p)).isEnabled(), "Save enabled");
  await p.btn("Save", brand(p)).click();
  const c = await p.waitCall((x) => x.path === "/server/office/branding", "save");
  eq(c.body, { name: "Acme Accounts", color: "#A0B1C2", welcome: "Welcome to Acme" }, "only the changed fields, the colour in upper case");
  await p.waitMsg(/Sign-in screen saved/);
  await until(async () => /Custom/.test(norm(await brand(p).innerText())), "the Custom pill");
  eq(env.mock.state.brand.office.rev, 1, "rev 1 on the service");
  assert(env.mock.state.detail.office.audit.some((a) => a.action === "Sign-in screen changed"), "the audit line");
  // reset
  await p.btn("Reset to default", brand(p)).click();
  const d = p.dlg(); await d.waitFor();
  assert(/Reset the sign-in screen\?/.test(await d.innerText()), "asks first");
  await p.btn("Reset", d).click();
  await p.waitCall((x) => x.path === "/server/office/branding" && x.method === "DELETE", "reset");
  await p.waitMsg(/back to the default/);
  await until(async () => (await brand(p).locator("#brand-name").inputValue()) === "Office_Srever", "the name back to the server's");
  eq(await brand(p).locator("#brand-hex").inputValue(), "#1F4E9C", "the colour back");
  eq(env.mock.state.brand.office.rev, 2, "the revision moved on");
  assert(!FORBIDDEN_WORDS.test(await brand(p).innerText()), "no forbidden words");
});

test("2.3 sign-in screen: a logo is made small on the page, shown in the preview, sent as a data URL and can be removed", async (env) => {
  const p = await openDetails(env);
  await brand(p).locator("#brand-file").setInputFiles({ name: "logo.png", mimeType: "image/png", buffer: makePng(1024, 640) });
  await p.waitMsg(/Logo ready/);
  const img = p.page.locator("#brand-preview img.bplogo");
  await img.waitFor();
  const w = await img.evaluate((e) => e.naturalWidth), h = await img.evaluate((e) => e.naturalHeight);
  assert(w === 512 && h === 320, "made 512 pixels wide, keeping the shape: " + w + "x" + h);
  assert(/this one is \d+ KB/.test(norm(await brand(p).innerText())), "the size is shown");
  await p.btn("Save", brand(p)).click();
  const c = await p.waitCall((x) => x.path === "/server/office/branding" && x.body.logo, "save with the logo");
  assert(/^data:image\/(png|jpeg);base64,/.test(c.body.logo) && dataUrlBytes(c.body.logo) <= 150 * 1024, "a PNG or JPEG data URL of at most 150 KB (" + dataUrlBytes(c.body.logo) + " bytes)");
  eq(Object.keys(c.body), ["logo"], "only the logo was sent");
  await p.waitMsg(/Sign-in screen saved/);
  await until(async () => /Custom/.test(norm(await brand(p).innerText())), "Custom");
  assert(await brand(p).locator("img.blogoimg").isVisible(), "the saved logo is shown in the form");
  // a file that is not a picture
  await brand(p).locator("#brand-file").setInputFiles({ name: "x.txt", mimeType: "text/plain", buffer: Buffer.from("hello") });
  await p.waitMsg(/Choose a picture file/);
  // remove
  await p.btn("Remove logo", brand(p)).click();
  await until(async () => (await p.page.locator("#brand-preview img.bplogo").count()) === 0, "the preview without a logo");
  await p.btn("Save", brand(p)).click();
  const r = await p.waitCall((x) => x.path === "/server/office/branding" && x.body.logo === null, "save without the logo");
  eq(r.body, { logo: null }, "logo: null removes it");
  await p.waitMsg(/Sign-in screen saved/);
  eq(env.mock.state.brand.office.logo, null, "gone on the service");
});

test("2.3 sign-in screen: the service's refusal is shown and the edits stay", async (env) => {
  const p = await openDetails(env);
  env.mock.state.failNext = { prefix: "/server/office/branding", exact: true, code: 400, error: "The name can have up to 60 characters." };
  await brand(p).locator("#brand-name").fill("Acme");
  await p.btn("Save", brand(p)).click();
  await p.waitMsg(/The name can have up to 60 characters\./);
  eq(await brand(p).locator("#brand-name").inputValue(), "Acme", "the edit is still there");
  assert(await p.btn("Save", brand(p)).isEnabled(), "and can be sent again");
  await p.btn("Discard", brand(p)).click();
  eq(await brand(p).locator("#brand-name").inputValue(), "Office_Srever", "Discard goes back to what is saved");
});

test("2.3 sign-in screen: an administrator of the server may change it too", async (env) => {
  asAdmin(env);
  const p = await openDetails(env, { mode: "portal" });
  await brand(p).locator("#brand-welcome").fill("Hello");
  await p.btn("Save", brand(p)).click();
  const c = await p.waitCall((x) => x.path === "/server/office/branding", "save");
  eq(c.body, { welcome: "Hello" }, "sent");
  await p.waitMsg(/Sign-in screen saved/);
});

test("2.3 the one-server window has no sign-in screen card (the screen lives in the cloud service)", async (env) => {
  const p = await open(env, { mode: "local", hash: "#/details" });
  await p.page.locator("#tune-card").waitFor();
  eq(await p.page.locator("#brand-card").count(), 0, "no card");
});

test("2.3 a phone-sized window: the new cards fit without sideways scrolling", async (env) => {
  const p = await openSec(env, { w: 390, h: 760 });
  let o = await p.overflow(); assert(o.sw <= o.iw + 1, "security fits: " + JSON.stringify(o));
  await p.tab("details");
  await p.page.locator("#brand-card #brand-name").waitFor();
  o = await p.overflow(); assert(o.sw <= o.iw + 1, "details fits: " + JSON.stringify(o));
  await p.tab("users");
  await until(async () => /accounts1/.test(await p.text(".edh")), "editor");
  o = await p.overflow(); assert(o.sw <= o.iw + 1, "users fits: " + JSON.stringify(o));
});
