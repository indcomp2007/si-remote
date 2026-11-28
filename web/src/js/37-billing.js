/* ───────────────────────── 2.5: the customer account behind a server — client, service start, billing cycle, renewal ─────────────────────────
   The cloud service keeps three facts per server (client, serviceStart, billingMonths) and works out renewsOn and daysToRenewal for every
   /servers row and /server/<sub>. The page shows them on Details (with an Edit dialog for the main administrator), under the server's name
   in the left list, in two columns of the console's servers table, and on Console → Billing (every server by renewal date, with a CSV). */
const BILLING_CYCLES = [1, 2, 3, 4, 6, 9, 12];
const BILLING_SOON = 15;   // renewals this close are shown in amber

/** "31 Jan 2026" from "2026-01-31" (read as a calendar date, whatever the zone of the browser). */
function fmtDay(iso) {
  const m = /^(\d{4})-(\d{2})-(\d{2})$/.exec(String(iso || ""));
  return m ? new Date(+m[1], +m[2] - 1, +m[3]).toLocaleDateString(LOC, { day: "2-digit", month: "short", year: "numeric" }) : "—";
}
/** "Every month", "Every year", "Every 3 months". */
const cycleText = (n) => (n === 1 ? "Every month" : n === 12 ? "Every year" : "Every " + n + " months");
/** "in 12 days", "today", "overdue 3 days" with the colour it should carry: "" | "warn" | "bad". */
function renewText(days) {
  if (!Number.isInteger(days)) return { text: "—", cls: "" };
  if (days < 0) return { text: "overdue " + plural(-days, "day"), cls: "bad" };
  if (days === 0) return { text: "today", cls: "warn" };
  return { text: "in " + plural(days, "day"), cls: days <= BILLING_SOON ? "warn" : "" };
}
/** The "in 12 days" part as a coloured span. */
const renewTag = (s, extra) => { const r = renewText(s.daysToRenewal); return h("span", { class: cx("rnw", r.cls && "t-" + r.cls, extra) }, r.text); };
/** Is the account known for this server row? Rows from an older service have none of the fields. */
const hasAccount = (s) => !!s && typeof s.renewsOn === "string";

/** Today as YYYY-MM-DD in the browser's zone (the default of the start date in the dialogs). */
function todayIso() { const d = new Date(); return d.getFullYear() + "-" + pad2(d.getMonth() + 1) + "-" + pad2(d.getDate()); }

/** The three inputs of an account form. Returns { node, read() → { client, serviceStart, billingMonths } }. */
function accountFields(cur, opts) {
  const o = opts || {};
  const client = h("input", { class: "in", id: "ac-client", type: "text", maxlength: 60, autocomplete: "off", placeholder: "Who pays for this server", "aria-label": "Client name", value: cur.client || "", "data-fk": "ac-client" });
  const start = h("input", { class: "in", id: "ac-start", type: "date", "aria-label": "Service started on", value: cur.serviceStart || todayIso(), style: { maxWidth: "190px" }, "data-fk": "ac-start" });
  const cycle = selectEl(BILLING_CYCLES.map((n) => [n, cycleText(n)]), cur.billingMonths || 12, null, { id: "ac-cycle", "aria-label": "Period", "data-fk": "ac-cycle" });
  const node = h("div", { class: "acf" },
    h("label", { class: "lbl", for: "ac-client" }, "Client name" + (o.optional ? " (optional)" : "")), client,
    h("div", { class: "acf2" },
      h("div", null, h("label", { class: "lbl", for: "ac-start" }, "Service started on"), start),
      h("div", null, h("label", { class: "lbl", for: "ac-cycle" }, "Period"), cycle)));
  return { node, read: () => ({ client: client.value.trim(), serviceStart: start.value, billingMonths: Number(cycle.value) }) };
}

/** Details → Edit: changes the client, the start date and the billing cycle of the open server (main administrator). */
function accountDialog(s) {
  const f = accountFields(s);
  openDialog({ title: "Account of " + s.label, okText: "Save", enterOk: true,
    body: h("div", null, h("p", { class: "muted", style: { margin: "0 0 12px", lineHeight: "1.5" } }, "The renewal date is worked out from the start date and the period: the next date on or after today."), f.node),
    onOk: async () => {
      const v = f.read();
      if (!v.serviceStart) throw new Error("Choose the date the service started.");
      const body = {};
      if (v.client !== (s.client || "")) body.client = v.client;
      if (v.serviceStart !== s.serviceStart) body.serviceStart = v.serviceStart;
      if (v.billingMonths !== s.billingMonths) body.billingMonths = v.billingMonths;
      if (!Object.keys(body).length) return;
      const r = await W.post(W.sv("/account"), body);
      if (S.d && S.d.server && r && r.account) Object.assign(S.d.server, r.account);
      say("Saved. " + (r && r.account ? "Renews on " + fmtDay(r.account.renewsOn) + "." : ""));
      await Promise.all([reloadDetail().catch(() => null), loadServers(true)]);
      drawTop(); if (typeof detDraw === "function") detDraw();
    } });
}

/* ───────── Console → Billing (super-admins) ───────── */
/** The console nav tab, when the person may see the page (after Program versions). */
function billingTab() { return isSuper() && MULTI ? [["billing", "Periods"]] : []; }

const billingSorted = (list) => list.filter(hasAccount).slice().sort((a, b) => (a.renewsOn < b.renewsOn ? -1 : a.renewsOn > b.renewsOn ? 1 : String(a.label).localeCompare(String(b.label))));

function conBilling() {
  const list = billingSorted(S.servers);
  const soon = list.filter((s) => s.daysToRenewal >= 0 && s.daysToRenewal <= BILLING_SOON).length, over = list.filter((s) => s.daysToRenewal < 0).length;
  return [
    h("h1", { class: "h1", style: { marginBottom: "4px" } }, "Periods"),
    h("p", { class: "sub", style: { margin: "0 0 4px" } }, "Every server by its renewal date. Change a server's client, start date or period on its Details page."),
    h("p", { class: "sub", id: "bill-sum", style: { margin: "0 0 14px" } }, h("span", { class: cx(soon && "t-warn") }, soon + " renew within " + BILLING_SOON + " days"), "  ·  ", h("span", { class: cx(over && "t-bad") }, over + " overdue")),
    h("div", { class: "card", id: "bill-card" },
      h("div", { class: "ph2" }, h("h2", null, "Renewals"), pill(String(list.length), "gry"), h("div", { class: "grow" }),
        h("button", { type: "button", class: "wbtn", "data-fk": "bill-csv", disabled: !list.length, onclick: () => billingCsv(list) }, "Export CSV")),
      h("div", { class: "gh g-bill" }, h("span", null, "Client"), h("span", null, "Server"), h("span", null, "Started"), h("span", null, "Period"), h("span", null, "Renews on"), h("span", null, "Days")),
      list.length ? list.map((s) => h("div", { class: cx("r g-bill click", s.daysToRenewal < 0 && "late"), onclick: () => go("#/s/" + encodeURIComponent(s.sub) + "/details") },
        h("span", { class: "b", "data-l": "Client" }, s.client || h("span", { class: "muted" }, "—")),
        h("span", { class: "nm", "data-l": "Server" }, h("span", { class: "nm1" }, s.label), h("span", { class: "nm2" }, s.computer || "")),
        h("span", { "data-l": "Started" }, fmtDay(s.serviceStart)),
        h("span", { "data-l": "Period" }, cycleText(s.billingMonths)),
        h("span", { "data-l": "Renews on" }, fmtDay(s.renewsOn)),
        h("span", { "data-l": "Days" }, renewTag(s)))) : emptyRow("No servers yet.")),
  ];
}

/** siremote-billing.csv: one row per server, in the order shown. Made here in the browser from the list. */
function billingCsv(list) {
  const q = (v) => { const t = String(v === null || v === undefined ? "" : v); return /[",\n\r]/.test(t) ? '"' + t.replace(/"/g, '""') + '"' : t; };
  const rows = [["Client", "Server", "Computer", "Service started", "Period (months)", "Renews on", "Days to renewal"]]
    .concat(list.map((s) => [s.client || "", s.label, s.computer || "", s.serviceStart, s.billingMonths, s.renewsOn, s.daysToRenewal]));
  saveFile("siremote-periods.csv", rows.map((r) => r.map(q).join(",")).join("\r\n") + "\r\n");
  say("Saved siremote-periods.csv.");
}
