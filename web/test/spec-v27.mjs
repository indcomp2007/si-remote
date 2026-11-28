// SI Remote 2.7 (every program updates itself, and people see it): Console → Program versions shows per kind "N PCs on <v>, M waiting
// (session open), K failed" (and the admin apps, and the servers), a server list with what each monitor reports and an "Update now" button
// per server that is behind; the Make current dialog for AdminSetup says the admin app now updates itself.
import { test, open, until, sleep, assert, eq, FORBIDDEN_WORDS } from "./harness.mjs";

const norm = (s) => String(s).replace(/\s+/g, " ").trim();
const lines = (p, sel) => p.page.locator(sel).evaluateAll((els) => els.map((e) => e.innerText.replace(/\s+/g, " ").trim()));

/** The fixture with a few reports: one PC on the current 2.3, one waiting for a session to close, one failed; an admin release; one server waiting. */
function seed(env) {
  const st = env.mock.state;
  const pcs = st.detail.office.pcs;
  pcs[0].clientVer = "2.3";
  pcs[1].upd = { state: "waiting", version: "2.3" };
  pcs[2].upd = { state: "failed", version: "2.3" };
  pcs[3].upd = { state: "waiting", version: "2.2" };   // about an older offer: not counted
  st.releases.items.push({ kind: "admin", version: "2.7", size: 41_000_000, sha256: "ef".repeat(32), uploaded: Date.now() - 86400_000, by: st.me.email });
  st.releases.current.admin = "2.7";
  st.devices.find((d) => d.platform === "Windows").appVer = "2.6";
  st.upd27 = { tally: { upd: { state: "waiting", version: "2.3" } } };
}
async function openUpdates(env, o) {
  const p = await open(env, Object.assign({ hash: "#/console/updates" }, o || {}));
  await p.page.locator("#upd-summary").waitFor();
  return p;
}

test("2.7 program versions: who runs the current version, per kind", async (env) => {
  seed(env);
  const p = await openUpdates(env);
  const rows = await lines(p, "#upd-summary .kvr");
  eq(rows.length, 3, "one line per program");
  eq(rows[0], "UserSetup.exe 1 PC on 2.3, 1 waiting (session open), 1 failed, 4 on older versions", "the PC line");
  eq(rows[1], "AdminSetup.exe 0 admin apps on 2.7, 1 on older versions", "the admin app line (phones are not counted)");
  eq(rows[2], "ServerSetup.exe 1 server on 2.3, 1 waiting (night window or people signed in), 0 failed, 2 on older versions", "the server line");
  assert(/updates when they close SI Remote/.test(norm(await p.text("#upd-summary"))), "the note says when a waiting PC updates");
  assert(/SI Remote Admin when it starts/.test(norm(await p.text(".cwrap"))), "the page's intro mentions the admin app");
  assert(!FORBIDDEN_WORDS.test(await p.text(".cwrap")), "no forbidden words on the page");

  // nothing current for a kind
  env.mock.state.releases.current = {};
  await p.page.reload(); await p.page.locator("#upd-summary").waitFor();
  const none = await lines(p, "#upd-summary .kvr");
  assert(none.every((l) => /No version is current\.$/.test(l)), "without a current version each line says so: " + JSON.stringify(none));
  assert(/Make a ServerSetup version current/.test(norm(await p.text("#upd-servers"))), "the server list says what to do");
  eq(await p.page.locator('#upd-servers [data-fk^="srv-update-"]').count(), 0, "no Update now buttons without a current version");
});

test("2.7 program versions: the server list and Update now", async (env) => {
  seed(env);
  const p = await openUpdates(env);
  await p.page.locator("#upd-servers").waitFor();
  const rows = await lines(p, "#upd-servers .r.g-srvupd");
  eq(rows.length, 4, "every server is listed");
  assert(/^Office_Srever office 2\.3 On 2\.3$/.test(rows[0]), "a server on the current version has no button: " + rows[0]);
  assert(/^Old_Branch branch 1\.5 Not started Update now$/.test(rows[1]), "a server behind has Update now: " + rows[1]);
  assert(/^Tally-SolutionInfotech_Personal tally 2\.1 Downloaded, waiting Update now$/.test(rows[2]), "the monitor's report is shown: " + rows[2]);
  assert(/^Very_Old v1 unknown Not started Update now$/.test(rows[3]), "a server with no version: " + rows[3]);

  await p.page.locator('[data-fk="srv-update-tally"]').click();
  await p.dlg().waitFor();
  const dt = norm(await p.dlg().innerText());
  assert(/Update Tally-SolutionInfotech_Personal now\?/.test(dt) && /5 minutes/.test(dt) && /not interrupted/.test(dt), "the dialog says what happens: " + dt);
  await p.btn("Update now", p.dlg()).click();
  await p.waitMsg(/Tally-SolutionInfotech_Personal will update to 2\.3 within a few minutes\./);
  eq(env.mock.state.installNow, ["tally"], "the service was asked for that server");
  await until(async () => /Update requested Requested$/.test((await lines(p, "#upd-servers .r.g-srvupd"))[2]), "the row to show the request");
  assert(await p.page.locator('[data-fk="srv-update-tally"]').isDisabled(), "the button cannot be pressed twice");

  // a refusal shows the service's sentence
  env.mock.state.subs.branch.version = "2.3";   // it updated meanwhile; the page still shows the old list
  await p.page.locator('[data-fk="srv-update-branch"]').click();
  await p.dlg().waitFor();
  await p.btn("Update now", p.dlg()).click();
  await p.waitMsg(/already runs ServerSetup 2\.3/);
});

test("2.7 program versions: making an AdminSetup current says the admin app updates itself", async (env) => {
  seed(env);
  env.mock.state.releases.items.push({ kind: "admin", version: "2.8", size: 42_000_000, sha256: "aa".repeat(32), uploaded: Date.now(), by: env.mock.state.me.email });
  const p = await openUpdates(env);
  await p.page.locator('[data-fk="rel-current-admin-2.8"]').click();
  await p.dlg().waitFor();
  const t = norm(await p.dlg().innerText());
  assert(/Make AdminSetup 2\.8 current\?/.test(t) && /every 6 hours/.test(t) && /Restart now/.test(t) && !/not updated automatically/.test(t), "the dialog: " + t);
  await p.btn("Make current", p.dlg()).click();
  await p.waitMsg(/AdminSetup 2\.8 is now the current version/);
  await until(async () => /^AdminSetup\.exe 0 admin apps on 2\.8, 1 on older versions$/.test((await lines(p, "#upd-summary .kvr"))[1]), "the admin line to follow the new version");
});

test("2.7 program versions: an older service without the summary still shows the page", async (env) => {
  const p = await open(env, { hash: "#/console/updates" });
  await p.page.locator("#upd-list").waitFor();
  await sleep(200);
  // the mock always sends the new fields; take them away in the page's data and redraw, as an older service would answer
  await p.page.evaluate(() => { delete Upd.data.summary; delete Upd.data.serverList; consoleDraw(); });
  await sleep(100);
  eq(await p.page.locator("#upd-summary").count(), 0, "no summary card");
  eq(await p.page.locator("#upd-servers").count(), 0, "no server list");
  assert(await p.page.locator("#upd-list").isVisible(), "the list of uploads is still there");
});

test("2.7 program versions: a phone-sized window fits without sideways scrolling", async (env) => {
  seed(env);
  const p = await openUpdates(env, { w: 390, h: 760, touch: true });
  await p.page.locator("#upd-servers").waitFor();
  const o = await p.overflow();
  assert(o.sw <= o.iw + 1, "no horizontal overflow: " + JSON.stringify(o));
  assert(/Update now/.test(norm(await p.text("#upd-servers"))), "the buttons are there");
});
