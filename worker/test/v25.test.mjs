// What SI Remote 2.5 (package C) added to the cloud service: the customer account behind each server — client name, service start and
// billing cycle (servers.client / service_start / billing_months), the renewal date maths (renewsOn, daysToRenewal in every /servers row and
// in /server/<sub>), POST /server/<sub>/account (super only, sentences for every mistake), the account fields of the approval, and the
// renewal e-mails to the super-admins (7 days before, and once when a day overdue; billing_mail stops repeats; billing:<day> in KV makes the
// check run once a day). Called from worker.test.mjs.
import { billingMath } from "./worker.test-build.mjs";

export default async function run(t) {
  const { req, ok, SUPER, ADMIN, STRANGER, jsonH, form, mails, kv, env, makeD1 } = t;
  const { renewalOf, addMonthsIso, isoDay } = billingMath;
  const decodeMail = (m) => Buffer.from(String(m.raw).split("\r\n\r\n")[1].replace(/\r\n/g, ""), "base64").toString("utf8");
  const subjectOf = (m) => { const l = String(m.raw).split("\r\n").find((x) => x.startsWith("Subject:")) || ""; const b = /=\?UTF-8\?B\?(.+)\?=/.exec(l); return b ? Buffer.from(b[1], "base64").toString("utf8") : l; };
  let ipc = 0;
  const nextIp = () => { ipc++; return `10.25.0.${ipc}`; };
  const DAY = 86400_000;
  const today = isoDay(Date.now());
  const shiftIso = (iso, days) => new Date(Date.parse(iso + "T00:00:00Z") + days * DAY).toISOString().slice(0, 10);
  /** The start date (ms, noon in India) whose first renewal with `months` falls `daysAhead` days from today. */
  const startFor = (months, daysAhead) => { const [y, m, d] = shiftIso(today, daysAhead).split("-").map(Number); return Date.UTC(y, m - 1 - months, d, 6, 30); };
  async function makeServer(name, approveBody) {
    const ip = nextIp();
    const q = await (await req("/api/request", "POST", { computer: "PC-" + name, label: "Srv " + name, port: 3389, name, monitorPort: 8765, appVersion: "2.5", mode: "direct" }, { "CF-Connecting-IP": ip })).json();
    if (approveBody) await req("/console/api/approve/" + q.id, "POST", { action: "approve", code: q.code, ...approveBody }, jsonH(SUPER));
    else await req("/approve/" + q.id, "POST", "action=approve&code=" + q.code, form(SUPER));
    const st = await (await req("/api/status/" + q.id, "GET", null, { "X-Poll-Secret": q.pollSecret })).json();
    await req("/api/complete/" + q.id, "POST", null, { "X-Poll-Secret": q.pollSecret });
    return { sub: name, agent: st.agentSecret, q };
  }
  const row = async (sub) => env.DB.prepare("SELECT * FROM servers WHERE sub = ?").bind(sub).first();
  const listed = async (sub, who = SUPER) => (await (await req("/console/api/servers", "GET", null, who)).json()).find((s) => s.sub === sub);
  const heartbeat = (s) => req("/api/agent/heartbeat", "POST", { version: "2.5", cpu: 1 }, { "X-Agent-Server": s.sub, "X-Agent-Key": s.agent });
  let r, x;

  // ── the maths ──
  ok(addMonthsIso("2024-01-31", 1) === "2024-02-29" && addMonthsIso("2023-01-31", 1) === "2023-02-28", "31 Jan + 1 month is the last day of February (leap year or not)");
  ok(addMonthsIso("2024-01-31", 2) === "2024-03-31" && addMonthsIso("2024-01-31", 3) === "2024-04-30", "the day of the month is kept where it exists (31 Mar, 30 Apr), never pushed into the next month");
  ok(addMonthsIso("2025-11-30", 12) === "2026-11-30" && addMonthsIso("2025-12-15", 1) === "2026-01-15", "a year on, and across the turn of the year");
  x = renewalOf("2025-01-01", 12, "2025-06-01"); ok(x.renewsOn === "2026-01-01" && x.daysToRenewal === 214 && x.cycle === 1, "yearly: the first renewal a year after the start");
  x = renewalOf("2025-01-01", 12, "2026-01-01"); ok(x.renewsOn === "2026-01-01" && x.daysToRenewal === 0, "on the day itself: 0 days");
  x = renewalOf("2025-01-01", 12, "2026-01-04"); ok(x.renewsOn === "2026-01-01" && x.daysToRenewal === -3, "three days later the same renewal still counts, overdue by 3 days");
  x = renewalOf("2025-01-01", 12, "2026-01-17"); ok(x.renewsOn === "2027-01-01" && x.daysToRenewal === 349, "after 15 days of grace the next cycle counts");
  x = renewalOf("2024-01-31", 1, "2024-02-10"); ok(x.renewsOn === "2024-02-29" && x.daysToRenewal === 19, "monthly from 31 Jan: the first renewal is 29 Feb 2024");
  x = renewalOf("2024-01-31", 1, "2024-03-05"); ok(x.renewsOn === "2024-02-29" && x.daysToRenewal === -5, "5 March: the 29 Feb renewal is 5 days overdue");
  x = renewalOf("2024-01-31", 1, "2024-03-20"); ok(x.renewsOn === "2024-03-31" && x.daysToRenewal === 11, "20 March: the next one is 31 March again");
  x = renewalOf("2020-05-17", 3, "2026-02-01"); ok(x.renewsOn === "2026-02-17" && x.daysToRenewal === 16 && x.cycle === 23, "quarterly over years: start + 23 quarters");
  x = renewalOf("2026-03-01", 6, "2026-02-01"); ok(x.renewsOn === "2026-09-01" && x.daysToRenewal === 212, "a start in the future: its first renewal");
  x = renewalOf("2025-01-01", 7, "2025-02-01"); ok(x.renewsOn === "2026-01-01", "an unknown cycle is treated as yearly");

  // ── a server approved through the console with the account filled in ──
  const acme = await makeServer("v25acme", { client: "Acme Traders", serviceStart: "2024-01-31", billingMonths: 1 });
  let s = await row(acme.sub);
  ok(s.client === "Acme Traders" && s.billing_months === 1 && isoDay(s.service_start) === "2024-01-31", "the approval's client, start date and cycle are written to the server when it completes");
  x = await listed(acme.sub);
  ok(x.client === "Acme Traders" && x.serviceStart === "2024-01-31" && x.billingMonths === 1 && x.renewsOn === renewalOf("2024-01-31", 1, today).renewsOn && x.daysToRenewal === renewalOf("2024-01-31", 1, today).daysToRenewal, "/servers carries client, serviceStart, billingMonths, renewsOn and daysToRenewal");
  r = await req("/console/api/server/" + acme.sub, "GET", null, SUPER); x = await r.json();
  ok(x.server.client === "Acme Traders" && x.server.serviceStart === "2024-01-31" && x.server.billingMonths === 1 && /^\d{4}-\d{2}-\d{2}$/.test(x.server.renewsOn) && Number.isInteger(x.server.daysToRenewal), "/server/<sub> carries the same account fields");

  // ── a server approved the old way (the approval web page) gets the defaults: no client, started at approval, yearly ──
  const plain = await makeServer("v25plain");
  s = await row(plain.sub);
  ok(s.client === null && s.billing_months === 12 && Math.abs(s.service_start - Date.now()) < 60_000, "defaults: no client, service started at approval, 12 months");
  x = await listed(plain.sub);
  ok(x.client === null && x.serviceStart === today && x.billingMonths === 12 && x.renewsOn === addMonthsIso(today, 12) && x.daysToRenewal === 365 + (addMonthsIso(today, 12) > shiftIso(today, 365) ? 1 : 0), "a new server renews a year from today");

  // ── the approval refuses bad account fields before it touches the code ──
  const q2 = await (await req("/api/request", "POST", { computer: "PC-x", label: "Srv x", port: 3389, name: "v25bad", monitorPort: 8765, appVersion: "2.5", mode: "direct" }, { "CF-Connecting-IP": nextIp() })).json();
  r = await req("/console/api/approve/" + q2.id, "POST", { action: "approve", code: q2.code, serviceStart: "31-01-2024" }, jsonH(SUPER)); x = await r.json();
  ok(r.status === 400 && x.error === "Enter the start date as YYYY-MM-DD.", "approval: a start date in the wrong form is refused with a sentence");
  r = await req("/console/api/approve/" + q2.id, "POST", { action: "approve", code: q2.code, billingMonths: 5 }, jsonH(SUPER)); x = await r.json();
  ok(r.status === 400 && x.error === "Choose a billing cycle of 1, 2, 3, 4, 6, 9 or 12 months.", "approval: a cycle that is not offered is refused");
  r = await req("/console/api/approve/" + q2.id, "POST", { action: "approve", code: q2.code, client: "x".repeat(61) }, jsonH(SUPER)); x = await r.json();
  ok(r.status === 400 && x.error === "The client name can have up to 60 characters.", "approval: a client name over 60 characters is refused");
  x = await (await req("/console/api/approve/" + q2.id, "GET", null, SUPER)).json(); ok(x.status === "pending" && x.triesLeft === 5, "none of those spent a code attempt");
  r = await req("/console/api/approve/" + q2.id, "POST", { action: "approve", code: q2.code, client: "  ", serviceStart: "", billingMonths: "" }, jsonH(SUPER)); ok(r.status === 200, "empty account fields are fine: the defaults apply");

  // ── POST /server/<sub>/account ──
  r = await req(`/console/api/server/${plain.sub}/account`, "POST", { client: "Beta Mills", serviceStart: "2025-06-15", billingMonths: 6 }, jsonH(SUPER)); x = await r.json();
  ok(r.status === 200 && x.ok && x.account.client === "Beta Mills" && x.account.serviceStart === "2025-06-15" && x.account.billingMonths === 6 && x.account.renewsOn === renewalOf("2025-06-15", 6, today).renewsOn, "super sets client, start and cycle; the answer carries the new account with its renewal");
  s = await row(plain.sub); ok(s.client === "Beta Mills" && s.billing_months === 6 && isoDay(s.service_start) === "2025-06-15", "…and the row holds them");
  r = await req(`/console/api/server/${plain.sub}/account`, "POST", { client: "" }, jsonH(SUPER)); x = await r.json();
  ok(r.status === 200 && x.account.client === null && x.account.billingMonths === 6 && x.account.serviceStart === "2025-06-15", "an empty client clears the name and leaves the rest alone");
  r = await req(`/console/api/server/${plain.sub}/account`, "POST", { billingMonths: "3" }, jsonH(SUPER)); x = await r.json();
  ok(r.status === 200 && x.account.billingMonths === 3, "the cycle may arrive as text");
  r = await req(`/console/api/server/${plain.sub}/account`, "POST", {}, jsonH(SUPER)); x = await r.json(); ok(r.status === 400 && x.error === "Nothing to change.", "nothing sent: a sentence");
  r = await req(`/console/api/server/${plain.sub}/account`, "POST", { serviceStart: "2024-02-30" }, jsonH(SUPER)); x = await r.json(); ok(r.status === 400 && x.error === "Enter the start date as YYYY-MM-DD.", "30 February is not a date");
  r = await req(`/console/api/server/${plain.sub}/account`, "POST", { serviceStart: shiftIso(today, 400) }, jsonH(SUPER)); x = await r.json(); ok(r.status === 400 && x.error === "The start date must be a real date, not more than a year ahead.", "a start more than a year ahead is refused");
  r = await req(`/console/api/server/${plain.sub}/account`, "POST", { serviceStart: "1999-12-31" }, jsonH(SUPER)); ok(r.status === 400, "a start before 2000 is refused");
  r = await req(`/console/api/server/${plain.sub}/account`, "POST", { billingMonths: 0 }, jsonH(SUPER)); x = await r.json(); ok(r.status === 400 && x.error === "Choose a billing cycle of 1, 2, 3, 4, 6, 9 or 12 months.", "cycle 0 refused");
  r = await req(`/console/api/server/${plain.sub}/account`, "POST", { client: "a".repeat(61) }, jsonH(SUPER)); ok(r.status === 400, "client over 60 characters refused");
  r = await req(`/console/api/server/${plain.sub}/account`, "POST", { client: "<b>Acme</b>" }, jsonH(SUPER)); x = await r.json(); ok(r.status === 200 && x.account.client === "b Acme /b", "angle brackets never reach the name");
  await req(`/console/api/server/${plain.sub}/admins`, "POST", { email: "owner@acme.in", sendKey: false }, jsonH(SUPER));
  r = await req(`/console/api/server/${plain.sub}/account`, "POST", { client: "Mine" }, jsonH(ADMIN)); ok(r.status === 403, "an admin of the server cannot change the account");
  r = await req(`/console/api/server/${plain.sub}/account`, "POST", { client: "Mine" }, jsonH(STRANGER)); ok(r.status === 404, "a stranger does not even learn the server exists");
  x = await listed(plain.sub, ADMIN); ok(x && x.client === "b Acme /b" && typeof x.renewsOn === "string", "the admin still reads the account fields in the list");
  r = await req("/console/api/audit", "GET", null, SUPER); x = await r.json();
  ok(x.some((a) => a.action === "Account changed" && a.sub === plain.sub && /Beta Mills/.test(a.detail) && /2025-06-15/.test(a.detail) && /every 6 months/.test(a.detail)), "an audit row 'Account changed' names what changed");

  // ── a row from before 2.5 (service_start empty) counts from when the server was added ──
  await env.DB.prepare("UPDATE servers SET service_start = NULL, created_at = ? WHERE sub = ?").bind(Date.now() - 100 * DAY, plain.sub).run();
  x = await listed(plain.sub); ok(x.serviceStart === isoDay(Date.now() - 100 * DAY), "an empty service_start reads as the day the server was added");

  // ── the backfill itself: a database made by 2.4 gets the columns and service_start = created_at once, in a fresh copy of the Worker ──
  {
    const fresh = (await import("./worker.test-build.mjs?v25-fresh")).default;
    const db = makeD1();
    db.prepare(`CREATE TABLE servers (sub TEXT PRIMARY KEY, hostname TEXT, label TEXT, computer TEXT, ip TEXT, port INTEGER, tunnel_id TEXT, tunnel_name TEXT, monitor_hostname TEXT,
      rdp_app_id TEXT, monitor_app_id TEXT, device_policy_id TEXT, enroll_key TEXT, enroll_hash TEXT, agent_hash TEXT, approved_by TEXT, created_at INTEGER, last_seen INTEGER, version TEXT, stats TEXT, legacy INTEGER DEFAULT 0)`)._exec();
    const addedAt = Date.UTC(2025, 2, 10, 4, 0);   // 10 March 2025, 09:30 in India
    db.prepare("INSERT INTO servers (sub, label, created_at) VALUES ('old24', 'Old', ?)").bind(addedAt)._exec();
    db.prepare("INSERT INTO servers (sub, label, created_at) VALUES ('older', 'Older', NULL)")._exec();
    const kv2 = new Map();
    const env2 = { ...env, DB: db, REQS: { get: async (k) => kv2.get(k) ?? null, put: async (k, v) => kv2.set(k, v), delete: async (k) => kv2.delete(k), list: async () => ({ keys: [], list_complete: true }) } };
    r = await fresh.fetch(new Request("https://provision.shavi.in/console/api/servers", { headers: SUPER }), env2, {}); x = await r.json();
    const o = x.find((y) => y.sub === "old24"), oo = x.find((y) => y.sub === "older");
    ok(r.status === 200 && o && o.serviceStart === "2025-03-10" && o.billingMonths === 12 && o.client === null && o.renewsOn === renewalOf("2025-03-10", 12, today).renewsOn, "backfill: a 2.4 row starts its service on the day it was added, billed yearly");
    ok(oo && oo.serviceStart === today, "backfill: a row with no date at all starts today");
    const cols = (await db.prepare("PRAGMA table_info(servers)").all()).results.map((c) => c.name);
    ok(["client", "service_start", "billing_months"].every((c) => cols.includes(c)), "the three columns were added");
    ok((await db.prepare("SELECT service_start FROM servers WHERE sub = 'old24'").first()).service_start === addedAt, "service_start is the created_at value itself");
  }

  // ── the renewal e-mails ──
  // kv: forget today's gate so the check runs again in this test (the earlier reads and heartbeats in this run already spent it)
  const resetGate = () => { for (const k of [...kv.keys()]) if (k.startsWith("billing:")) kv.delete(k); };
  // only the mails about the four servers planted below: the servers made earlier in this file (31 Jan 2024 monthly, a start 100 days back) may be due too
  const billingMails = (from) => mails.slice(from).filter((m) => /^Renewal: .*Srv v25(soon|due|far|edge) on/.test(subjectOf(m)));
  /** Sets the start of a test server so its renewal falls about `daysAhead` days from today (exact for yearly cycles; at a month's end a
   *  shorter cycle can land up to three days later, so the checks below use bands). Returns the row as /servers lists it. */
  async function plant(sv, months, daysAhead) {
    await env.DB.prepare("UPDATE servers SET service_start = ? WHERE sub = ?").bind(startFor(months, daysAhead), sv.sub).run();
    const row = await listed(sv.sub);
    ok(row.daysToRenewal === renewalOf(row.serviceStart, months, today).daysToRenewal && row.renewsOn === renewalOf(row.serviceStart, months, today).renewsOn, "the listed renewal is the maths applied to the listed start (" + sv.sub + ")");
    return row;
  }
  const soon = await makeServer("v25soon", { client: "Gamma & Co", billingMonths: 12 });
  const due = await makeServer("v25due", { client: "Delta Ltd", billingMonths: 12 });
  const far = await makeServer("v25far", { client: "Far Away", billingMonths: 1 });
  const edge = await makeServer("v25edge", { client: "Edge", billingMonths: 12 });
  const soonRow = await plant(soon, 12, 5);    // renews in 5 days
  const dueRow = await plant(due, 12, -2);     // 2 days overdue
  const farRow = await plant(far, 1, 20);      // about 20 days: nothing yet
  const edgeRow = await plant(edge, 12, 7);    // exactly 7 days: the first mail day
  ok(soonRow.daysToRenewal === 5 && soonRow.renewsOn === shiftIso(today, 5), "the test server renews in 5 days");
  ok(dueRow.daysToRenewal === -2 && dueRow.renewsOn === shiftIso(today, -2), "the overdue test server reads -2");
  ok(farRow.daysToRenewal > 7 && farRow.daysToRenewal <= 23, "the far one is more than a week away");
  ok(edgeRow.daysToRenewal === 7, "the edge one is exactly 7 days away");

  resetGate();
  let from = mails.length;
  r = await heartbeat(soon); ok(r.status === 200, "a heartbeat runs the check");
  let got = billingMails(from);
  ok(got.length === 6, "three servers × two super-admins: 6 renewal mails (" + got.length + ")");
  const subjects = [...new Set(got.map(subjectOf))].sort();
  const dayOf = (iso) => new Date(Date.parse(iso + "T12:00:00Z")).toLocaleDateString("en-IN", { timeZone: "UTC", day: "numeric", month: "short", year: "numeric" });
  ok(subjects.includes(`Renewal: Gamma & Co / Srv v25soon on ${dayOf(soonRow.renewsOn)}`), "subject 'Renewal: <client> / <server> on <date>' for the one renewing in 5 days: " + subjects.join(" | "));
  ok(subjects.includes(`Renewal: Delta Ltd / Srv v25due on ${dayOf(dueRow.renewsOn)}`), "…and for the overdue one");
  ok(subjects.includes(`Renewal: Edge / Srv v25edge on ${dayOf(edgeRow.renewsOn)}`), "…and for the one exactly 7 days away");
  ok(!subjects.some((sj) => /Far Away/.test(sj)), "no mail for a renewal 20 days away");
  ok(got.every((m) => m.to === "admin@solutioninfotech.in" || m.to === "marketing@solutioninfotech.in"), "renewal mails go to the super-admins only");
  const body = decodeMail(got.find((m) => /Gamma/.test(subjectOf(m))));
  ok(/PERIOD/i.test(body) && /renews in 5 days/.test(body) && /Gamma &amp; Co/.test(body) && />Period</.test(body) && /every year/.test(body), "the mail is labelled Period (2.9) and says when and what: " + body.replace(/<[^>]+>/g, " ").replace(/\s+/g, " ").slice(0, 300));
  const dueBody = decodeMail(got.find((m) => /Delta/.test(subjectOf(m))));
  ok(/is 2 days overdue/.test(dueBody), "the overdue mail says by how many days");
  const bm = (await env.DB.prepare("SELECT * FROM billing_mail WHERE sub IN ('v25soon', 'v25due', 'v25far', 'v25edge') ORDER BY sub").all()).results;
  ok(bm.length === 3 && bm.some((b) => b.sub === soon.sub && b.kind === "soon" && b.renews_on === soonRow.renewsOn) && bm.some((b) => b.sub === due.sub && b.kind === "overdue") && bm.some((b) => b.sub === edge.sub && b.kind === "soon"), "billing_mail remembers (server, renewal date, kind) for each");
  r = await req("/console/api/audit", "GET", null, SUPER); x = await r.json();
  ok(x.filter((a) => a.action === "Renewal e-mailed" && /^v25(soon|due|far|edge)$/.test(a.sub)).length === 3 && x.some((a) => a.action === "Renewal e-mailed" && a.sub === due.sub && /Was due on/.test(a.detail)), "an audit row per e-mailed renewal");

  // once a day overall: the same day's second heartbeat does nothing, even for another server
  from = mails.length;
  await heartbeat(due); await heartbeat(far); await req("/console/api/servers", "GET", null, SUPER);
  ok(billingMails(from).length === 0, "the KV gate billing:<day> keeps the check to once a day");
  ok(kv.has("billing:" + today), "the gate key is billing:<today>");
  // another day (the gate forgotten): nothing is sent twice for the same renewal
  resetGate(); from = mails.length;
  await heartbeat(soon);
  ok(billingMails(from).length === 0, "the next day no renewal is e-mailed twice (billing_mail)");
  // a server that moves from "soon" to overdue gets the overdue mail once; a new cycle gets its own mail
  const late = await plant(soon, 12, -1);   // now a day overdue
  resetGate(); from = mails.length;
  await heartbeat(soon);
  got = billingMails(from);
  ok(late.daysToRenewal <= -1 && got.length === 2 && /Gamma & Co/.test(subjectOf(got[0])) && new RegExp("is " + (-late.daysToRenewal) + " day" + (late.daysToRenewal === -1 ? "" : "s") + " overdue").test(decodeMail(got[0])), "a day overdue: one mail (to both super-admins) saying so");
  resetGate(); from = mails.length; await heartbeat(soon); ok(billingMails(from).length === 0, "…and never again for that renewal");
  // the check also runs from a /servers read (lazily), not only from heartbeats
  const nearFar = await plant(far, 1, 3);
  ok(nearFar.daysToRenewal >= 0 && nearFar.daysToRenewal <= 7, "the far server now renews within the week");
  resetGate(); from = mails.length;
  await req("/console/api/servers", "GET", null, ADMIN);
  ok(billingMails(from).length === 2 && /Far Away/.test(subjectOf(billingMails(from)[0])), "a /servers read runs the day's check too");
  // a renewal mail may fail to send: the row is kept so the account is not flooded, the Worker carries on
  ok(mails.slice(from).every((m) => !/tunnel|cloudflare/i.test(decodeMail(m) + subjectOf(m))), "no forbidden word in a renewal mail");

  // tidy: the test servers of this file would otherwise be e-mailed about in every later test that forgets the gate
  for (const sv of [soon, due, far, edge]) await req(`/console/api/server/${sv.sub}/delete`, "POST", { confirm: sv.sub }, jsonH(SUPER));
}
