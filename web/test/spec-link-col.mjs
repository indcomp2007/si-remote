// SI Remote 2.5: the Direct / Hosted tag in the server list, the Link column and the link summary on Console → Servers.
// The page reads `link.mode` ("direct" | "tunnel") from the /servers rows; a row without it (a server older than 2.0) counts as the hosted link.
import { test, open, sleep, assert, eq, FORBIDDEN_WORDS } from "./harness.mjs";

const norm = (s) => String(s).replace(/\s+/g, " ").trim();
const lines = (p, sel) => p.page.locator(sel).evaluateAll((els) => els.map((e) => e.innerText.replace(/\s+/g, " ").trim()));
const tags = (p, sel) => p.page.locator(sel + " .ltag").evaluateAll((els) => els.map((e) => [e.innerText.trim(), e.className.replace("ltag", "").trim()]));
const visibleTags = (p, sel) => p.page.locator(sel + " .ltag").evaluateAll((els) => els.filter((e) => e.getClientRects().length > 0).length);

test("link tag: the server list shows Direct (blue) or Hosted (grey) after the status of every server", async (env) => {
  const p = await open(env, { hash: "#/s/office/dashboard" });
  await p.page.locator(".lrow").first().waitFor();
  const rows = await lines(p, ".lrow");
  eq(rows.length, 4, "servers");
  eq(rows.find((r) => /Office_Srever/.test(r)), "Office_Srever Office Traders Online Direct", "a Direct server");   // 2.5: the client under the name
  eq(rows.find((r) => /Tally-Solution/.test(r)), "Tally-SolutionInfotech_Personal Online Hosted", "a hosted-link server");
  eq(rows.find((r) => /Old_Branch/.test(r)), "Old_Branch Branch & Sons Online Hosted", "a 1.5 server (no link field) counts as hosted");
  eq(rows.find((r) => /Very_Old/.test(r)), "Very_Old Old version Hosted", "a version 1 server counts as hosted");
  const t = await tags(p, ".lrow");
  eq(t.filter((x) => x[0] === "Direct").map((x) => x[1]), ["dir"], "Direct uses the blue class");
  eq(t.filter((x) => x[0] === "Hosted").map((x) => x[1]), ["hos", "hos", "hos"], "Hosted uses the grey class");
  // the tag follows the status, so the order inside the row is name, status, tag
  const order = await p.page.locator(".lrow").first().evaluate((e) => Array.from(e.children).map((c) => c.className.split(" ")[0]));
  eq(order, ["ln", "lst", "ltag"], "order of the parts");
  eq(norm(await p.text(".lhd")).toLowerCase(), "server status link", "the list header names the column");
  // a Direct tag is blue, a Hosted tag grey
  const colors = await p.page.locator(".lrow .ltag").evaluateAll((els) => els.map((e) => [e.innerText.trim(), getComputedStyle(e).color]));
  const blue = colors.find((c) => c[0] === "Direct")[1], grey = colors.find((c) => c[0] === "Hosted")[1];
  assert(blue !== grey, "Direct and Hosted differ in colour: " + blue + " / " + grey);
  eq(blue, "rgb(23, 56, 122)", "Direct is blue");
  eq(grey, "rgb(71, 84, 103)", "Hosted is grey");
  assert(!FORBIDDEN_WORDS.test(await p.body()), "provider words on the page");
});

test("link tag: the list stays usable on a phone; the tag fits at 480 px and is hidden below", async (env) => {
  const p = await open(env, { hash: "#/s/office/dashboard", w: 480, h: 800 });
  await p.page.locator(".lrow").first().waitFor();
  eq(await visibleTags(p, ".lrow"), 4, "tags shown at 480 px");
  const o = await p.overflow();
  assert(o.sw <= o.iw, "no sideways scroll at 480 px: " + JSON.stringify(o));
  await p.page.setViewportSize({ width: 400, height: 800 }); await sleep(200);
  eq(await visibleTags(p, ".lrow"), 0, "tags hidden below 480 px");
  eq(await p.page.locator(".lrow").count(), 4, "the rows themselves stay");
  const o2 = await p.overflow();
  assert(o2.sw <= o2.iw, "no sideways scroll at 400 px: " + JSON.stringify(o2));
});

test("link column: Console → Servers has a Link column and a summary of the hosted link and Direct", async (env) => {
  const p = await open(env, { hash: "#/console" });
  await p.waitText(/All servers/, ".cwrap");
  const head = norm(await p.text(".gh.g-con")).toLowerCase();
  eq(head, "status server client link users now cpu memory fullest disk pcs admins renews dashboard", "column headings");   // 2.5: client and renews
  const cells = await p.page.locator(".r.g-con").evaluateAll((els) => els.map((e) => [e.querySelector(".nm1").innerText.trim(), e.querySelector('[data-l="Link"]').innerText.trim()]));
  eq(cells.slice().sort(), [["Office_Srever", "Direct"], ["Old_Branch", "Hosted"], ["Tally-SolutionInfotech_Personal", "Hosted"], ["Very_Old", "Hosted"]], "Link cells");   // 2.6: the table is grouped by client, so the order is not the label order any more
  // office is Direct; tally (1 PC), branch (1 PC) and v1 (0 PCs) use the hosted link
  eq(norm(await p.text("#con-links")), "Hosted link: 3 servers · 2 PCs · Direct: 1 server", "summary");
  assert(/4 servers\s+·\s+3 online now/.test(await p.text(".cwrap .sub")), "the first summary line is unchanged");
  // the mock's failed-setup card carries a provider error on purpose (spec-admin covers that); the parts added here must not
  const mine = (await p.text("#con-links")) + " " + (await p.text(".card:has(.gh.g-con)"));
  assert(!FORBIDDEN_WORDS.test(mine), "provider words in the Link column or the summary: " + norm(mine));
});

test("link column: the summary says 'not used' when no server uses the hosted link, and counts PCs only of hosted servers", async (env) => {
  for (const s of Object.values(env.mock.state.subs)) s.link = Object.assign({}, s.link || {}, { mode: "direct" });
  const p = await open(env, { hash: "#/console" });
  await p.waitText(/All servers/, ".cwrap");
  eq(norm(await p.text("#con-links")), "Hosted link: not used · Direct: 4 servers", "nothing hosted");
  eq((await tags(p, ".r.g-con")).map((x) => x[0]), ["Direct", "Direct", "Direct", "Direct"], "every Link cell says Direct");
  // one server back on the hosted link: its 4 active PCs are counted, the blocked one is not
  env.mock.state.subs.office.link.mode = "tunnel";
  await p.btn("Refresh").click();
  await p.waitText(/Hosted link: 1 server · 4 PCs · Direct: 3 servers/, "#con-links");
  eq((await tags(p, ".r.g-con")).map((x) => x[0]).sort(), ["Direct", "Direct", "Direct", "Hosted"], "the office row changed");   // 2.6: grouped by client, so sorted
});

test("link column: an administrator who sees one server gets the same column and a summary for that server only", async (env) => {
  env.mock.state.me = { email: "manager@solutioninfotech.in", role: "admin", superAdmins: ["karan@solutioninfotech.in"], via: "link", version: "1.6", features: { usb: true, network: true }, device: null };
  env.mock.state.assigned = ["tally"];
  const p = await open(env, { hash: "#/console" });
  await p.waitText(/Your servers/, ".cwrap");
  eq(norm(await p.text("#con-links")), "Hosted link: 1 server · 1 PC · Direct: 0 servers", "summary for one hosted server");
  eq((await tags(p, ".r.g-con")).map((x) => x[0]), ["Hosted"], "one row");
  // the console table on a phone keeps the Link cell with its label
  const q = await open(env, { hash: "#/console", w: 400, h: 800 });
  await q.waitText(/Your servers/, ".cwrap");
  const cell = q.page.locator('.r.g-con [data-l="Link"]').first();
  assert(await cell.isVisible(), "the Link cell is shown on a phone");
  const o = await q.overflow();
  assert(o.sw <= o.iw, "no sideways scroll on the console at 400 px: " + JSON.stringify(o));
});
