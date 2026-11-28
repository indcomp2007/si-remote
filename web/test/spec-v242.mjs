// SI Remote 2.4.2: the Security card "One session per person" (two switches, the sentence, super only, older servers) and the
// "Check from outside" button on Details → How PCs connect (a reachability probe the cloud service runs; the result under Status with a pill).
import { test, open, until, sleep, assert, eq, SUPER, FORBIDDEN_WORDS } from "./harness.mjs";

const norm = (s) => String(s).replace(/\s+/g, " ").trim();
const SEC = "#/s/office/security";
const swOf = (p, name) => p.page.getByRole("switch", { name, exact: true });
const secCalls = (p) => p.calls().filter((c) => c.sub === "office" && c.path === "/api/security");
const ADMIN = { email: "manager@solutioninfotech.in", role: "admin", superAdmins: [SUPER], via: "link", version: "1.6", features: { usb: true, network: true }, device: null };
const asAdmin = (env) => { env.mock.state.me = Object.assign({}, ADMIN); env.mock.state.assigned = ["office"]; };
/** The mock's office server is 2.3; these features need 2.4.2. */
const modern = (env) => { const m = env.mock.state.monitors.office; m.version = "2.4.2"; m.live.version = "2.4.2"; env.mock.state.subs.office.version = "2.4.2"; return m; };
async function openSec(env, o) {
  const p = await open(env, Object.assign({ hash: SEC }, o || {}));
  await p.page.locator("#single-card").waitFor();
  return p;
}
const openDetails = async (env, o) => { const p = await open(env, Object.assign({ hash: "#/s/office/details" }, o || {})); await p.page.locator("#dir-card").waitFor(); await p.waitText(/Latest connection events/, "#dir-card"); return p; };

/* ═════════ One session per person ═════════ */
test("2.4.2 one session: the card shows both switches on, the take-over sentence and the On pill", async (env) => {
  modern(env);
  const p = await openSec(env);
  const t = norm(await p.text("#single-card"));
  assert(/One session per person/.test(t) && /A person is signed in from one PC at a time/.test(t), "heading: " + t);
  eq(await swOf(p, "One session per person").getAttribute("aria-checked"), "true", "the main switch");
  eq(await swOf(p, "A new sign-in takes over the existing session").getAttribute("aria-checked"), "true", "the take-over switch");
  assert(/the new sign-in takes over: the session on the first PC is signed out/.test(norm(await p.text("#single-sentence"))), "the take-over sentence");
  eq(norm(await p.page.locator("#single-card .pill").first().innerText()), "On", "the pill");
  assert(/Administrators are not limited/.test(t), "administrators are exempt is said");
  assert(!FORBIDDEN_WORDS.test(t), "forbidden words");
});

test("2.4.2 one session: switching take-over off posts singleSave and the sentence changes to the refusal", async (env) => {
  const m = modern(env);
  const p = await openSec(env);
  await swOf(p, "A new sign-in takes over the existing session").click();
  const c = await p.waitCall((x) => x.sub === "office" && x.path === "/api/security" && x.body.action === "singleSave", "singleSave");
  eq(c.body, { action: "singleSave", single: { on: true, takeover: false } }, "the body carries both switches");
  await p.waitMsg(/^A new sign-in is now refused while the person is signed in elsewhere\.$/);
  eq(m.single.takeover, false, "the mock saved it");
  await until(async () => /the new sign-in is refused: "This account is already signed in from OFFICE-1\. Sign out there first, or ask your administrator\."/.test(norm(await p.text("#single-sentence"))), "the refusal sentence");
  eq(await swOf(p, "A new sign-in takes over the existing session").getAttribute("aria-checked"), "false", "the switch reads off");
});

test("2.4.2 one session: switching the feature off greys the take-over switch; the Off pill; on again", async (env) => {
  const m = modern(env);
  const p = await openSec(env);
  await swOf(p, "One session per person").click();
  await p.waitMsg(/^One session per person is off\. People may sign in from several PCs at once\.$/);
  eq(m.single.on, false, "saved as off");
  await until(async () => (await swOf(p, "One session per person").getAttribute("aria-checked")) === "false", "the switch reads off");
  assert(await swOf(p, "A new sign-in takes over the existing session").isDisabled(), "take-over cannot be changed while off");
  eq(norm(await p.page.locator("#single-card .pill").first().innerText()), "Off", "the pill");
  assert(/Off: a person may be signed in from several PCs at the same time/.test(norm(await p.text("#single-sentence"))), "the off sentence");
  await swOf(p, "One session per person").click();
  await p.waitMsg(/^One session per person is on\.$/);
  const last = secCalls(p).filter((c) => c.body.action === "singleSave").slice(-1)[0];
  eq(last.body.single, { on: true, takeover: true }, "on again keeps take-over as it was");
});

test("2.4.2 one session: when Windows has not taken the setting yet, the amber pill and the sentence say so", async (env) => {
  const m = modern(env);
  m.single.applied = false;
  const p = await openSec(env);
  eq(norm(await p.page.locator("#single-card .pill").first().innerText()), "On — waiting for Windows", "the pill");
  assert(/The Windows setting for one session per person is not in place yet/.test(norm(await p.text("#single-applied"))), "the sentence");
});

test("2.4.2 one session: an ordinary admin sees the card read-only; the service refuses a change", async (env) => {
  modern(env); asAdmin(env);
  const p = await openSec(env);
  assert(await swOf(p, "One session per person").isDisabled() && await swOf(p, "A new sign-in takes over the existing session").isDisabled(), "both switches are off limits");
  assert(/Only the main administrator can change this\./.test(norm(await p.text("#single-card"))), "the hint");
  eq(secCalls(p).filter((c) => c.body.action === "singleSave").length, 0, "nothing was posted");
});

test("2.4.2 one session: a server before 2.4.2 shows the update sentence instead", async (env) => {
  const p = await open(env, { hash: SEC });
  await p.page.locator("#single-card").waitFor();
  eq(norm(await p.text("#single-old")), "Update this server to 2.4.2 to use this.", "the sentence");
  eq(await p.page.locator("#single-card [role=switch]").count(), 0, "no switches");
});

/* ═════════ Check from outside ═════════ */
test("2.4.2 check from outside: the button probes the port through the service and shows Reachable with the sentence", async (env) => {
  const p = await openDetails(env);
  const row = p.page.locator("#dir-card .kvr", { hasText: "From the internet" });
  assert(/Not checked yet\./.test(norm(await row.innerText())), "before: not checked");
  await p.btn("Check from outside").click();
  await until(() => env.mock.state.probes.length === 1, "the probe request");
  await until(async () => /Reachable from the internet\./.test(await p.text("#dir-probe-text")), "the result");
  eq(norm(await row.locator(".pill").innerText()), "Reachable", "the pill");
  assert(/Reachable from the internet\. \(48 ms\)/.test(norm(await p.text("#dir-probe-text"))), "the sentence with the time: " + norm(await p.text("#dir-probe-text")));
  await p.waitMsg(/^Reachable from the internet\.$/);
  assert(await p.btn("Check from outside").isEnabled(), "the button is back");
  // the body is what the service expects, on the link-check route
  const c = p.lastCall((x) => /\/server\/office\/link-check$/.test(x.path));
  eq(c.body, { probe: true }, "the request body");
  assert(!FORBIDDEN_WORDS.test(await p.body()), "forbidden words");
});

test("2.4.2 check from outside: nothing answers → the red pill and the sentence that names port and what to do (super sees the address)", async (env) => {
  env.mock.probeFail = true;
  const p = await openDetails(env);
  await p.btn("Check from outside").click();
  await until(async () => (await p.page.locator("#dir-probe-text").count()) === 1, "the result");
  const row = p.page.locator("#dir-card .kvr", { hasText: "From the internet" });
  eq(norm(await row.locator(".pill").innerText()), "Not reachable", "the pill");
  eq(norm(await p.text("#dir-probe-text")), "Not reachable: nothing answered on 203.0.113.10 port 443 within 5 seconds. Allow TCP 443 at your hosting provider or router.", "the sentence");
  assert(/err/.test(await p.page.locator("#msg").getAttribute("class")), "the message line is red");
});

test("2.4.2 check from outside: an ordinary admin gets the same check but never the address", async (env) => {
  env.mock.probeFail = true; asAdmin(env);
  const p = await openDetails(env);
  await p.btn("Check from outside").click();
  await until(async () => (await p.page.locator("#dir-probe-text").count()) === 1, "the result");
  const t = norm(await p.text("#dir-probe-text"));
  assert(!/203\.0\.113\.10/.test(t) && /\(address hidden\) port 443/.test(t), "the address is hidden: " + t);
  assert(!/203\.0\.113\.10/.test(await p.text("#msg")), "nor in the message line");
});

test("2.4.2 check from outside: no button on a server with the hosted link", async (env) => {
  const p = await open(env, { hash: "#/s/tally/details" });
  await p.page.locator("#dir-card").waitFor();
  await p.waitText(/Hosted link/, "#dir-card");
  eq(await p.page.locator("#dir-probe").count(), 0, "no probe button");
});
