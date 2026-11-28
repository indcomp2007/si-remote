/* ───────────────────────── 2.9: Browser history — every page people opened in Chrome and Edge, kept by SI Remote (server and managed PCs) ───────────────────────── */
/**
 * One box used three times: the server's Browser history page (the monitor keeps 90 days), and a PC's history on the Local PCs and devices page
 * and in an organisation's PC (the cloud service keeps 60 days). `get(query)` answers { from, to, users, sites, total, page, pages, pageSize, items }.
 * Shows a date range (Today / 7 days / 30 days), a person, a search, the most visited sites and one page of visits at a time.
 */
function historyBox(get, opts) {
  const o = opts || {};
  const st = { from: isoDay(Date.now()), to: isoDay(Date.now()), user: "", q: "", page: 0, data: null, err: null, gen: 0 };
  const box = h("div", { class: "hbox", id: o.id || null });
  const load = async () => {
    const g = ++st.gen;
    st.err = null; draw();
    try {
      const d = await get({ from: st.from, to: st.to, user: st.user, q: st.q, page: st.page, tz: new Date().getTimezoneOffset(), r: rnd() });
      if (g !== st.gen) return;
      st.data = d;
    } catch (e) { if (g !== st.gen) return; st.err = e; }
    draw();
  };
  const set = (k, v) => { st[k] = v; if (k !== "page") st.page = 0; load(); };
  const from = h("input", { type: "date", class: "in", value: st.from, "aria-label": "From", onchange: (e) => set("from", e.target.value || isoDay(Date.now())) });
  const to = h("input", { type: "date", class: "in", value: st.to, "aria-label": "To", onchange: (e) => set("to", e.target.value || isoDay(Date.now())) });
  const quick = (label, days) => h("button", { type: "button", class: "wbtn sm", onclick: () => { st.to = isoDay(Date.now()); st.from = isoDay(Date.now() - (days - 1) * 86400000); from.value = st.from; to.value = st.to; st.page = 0; load(); } }, label);
  const search = h("input", { class: "in", placeholder: "Search site or title", "aria-label": "Search browser history", style: { width: "200px" }, oninput: debounce((e) => set("q", e.target.value.trim()), 300) });
  const who = h("span");
  const body = h("div");
  function draw() {
    const d = st.data;
    mount(who, d && d.users && d.users.length > 1 && !o.oneUser
      ? selectEl([["", "Everyone (" + num(d.users.reduce((n, u) => n + u.count, 0)) + ")"]].concat(d.users.map((u) => [u.user, u.user + " (" + num(u.count) + ")"])), st.user, (v) => set("user", v), { "aria-label": "Person" })
      : null);
    if (st.err && !d) { mount(body, st.err.status === 404 || st.err.status === 409 ? infoCard("This needs an update", o.updateText || UPDATE29_TEXT) : errCard(st.err, load)); return; }
    if (!d) { mount(body, skel(4)); return; }
    const rows = (d.items || []).map((v) => h("div", { class: "r g-brh" },
      h("span", { "data-l": "Time" }, isToday(v.at) ? fmtTime(v.at) : fmtDT(v.at)),
      h("span", { "data-l": "Person" }, v.user || "—"),
      h("span", { "data-l": "Browser" }, pill(v.browser || "—", v.browser === "Edge" ? "blu" : "gry")),
      h("span", { "data-l": "Page", class: "brpage" }, h("b", null, v.title || brHost(v.url)), h("span", { class: "muted mono", title: v.url }, String(v.url || "").replace(/^https?:\/\//i, "")))));
    const sites = (d.sites || []).length ? h("div", { class: "brsites" }, h("span", { class: "muted" }, "Most visited"),
      d.sites.map((x) => h("button", { type: "button", class: cx("wuc", st.q === x.site && "on"), onclick: () => { search.value = st.q === x.site ? "" : x.site; set("q", search.value); } }, h("b", null, num(x.count)), " " + x.site))) : null;
    mount(body, sites,
      h("div", { class: "gh g-brh" }, h("span", null, "Time"), h("span", null, "Person"), h("span", null, "Browser"), h("span", null, "Page")),
      rows.length ? rows : emptyRow(st.q || st.user ? "No visits match." : "No browser visits for these dates."),
      pager(d.page || 0, d.pages || 1, d.total || 0, (n) => set("page", n), d.pageSize || HIST_PAGE),
      h("p", { class: "note" }, (o.note || "") + " Kept " + (d.keepDays || 90) + " days" + (d.first ? ", from " + fmtDay(d.first) : "") + ". Clearing the history in the browser does not remove it here."));
  }
  mount(box, h("div", { class: "hrange" }, h("span", { class: "muted" }, "From"), from, h("span", { class: "muted" }, "to"), to, quick("Today", 1), quick("7 days", 7), quick("30 days", 30),
    h("div", { class: "grow" }), who, search, h("button", { type: "button", class: "wbtn sm", onclick: load }, "Refresh")), body);
  draw(); load();
  return box;
}
const brHost = (u) => { try { return new URL(u).hostname.replace(/^www\./, ""); } catch { return u || ""; } };

/* the server's own page (People → Browser history) */
const Brh = { pg: null };
TABS.browser = {
  reset() { Brh.pg = null; },
  mount(c) {
    Brh.pg = h("div", { class: "pg" }); mount(c, Brh.pg);
    const head = h("div", { class: "pgh" }, h("div", null, h("h1", { class: "h1" }, "Browser history"),
      h("p", { class: "sub" }, "Every page the people of this server opened in Chrome and Edge, read by SI Remote every 10 minutes.")));
    const gate = monitorGate(false);
    if (gate) { mount(Brh.pg, head, gate); return; }
    mount(Brh.pg, head, h("div", { class: "card opad" }, historyBox((q) => M.get("/api/history", q), { id: "srv-history", note: "Read from each person's Chrome and Edge on this server." })));
  },
  refresh() { /* the box has its own Refresh */ },
};

/** A PC's browser history (in a dialog): the PC must be managed (device control on) for it to send its history. */
function pcHistoryDialog(title, get) {
  openDialog({ title: "Browser history · " + title, wide: true, noOk: true, cancelText: "Close",
    body: historyBox(get, { id: "pc-history", note: "Sent by the PC every 15 minutes while device control is on.", updateText: "Update SI Remote on this PC to 4.4 to see its browser history." }) });
}
