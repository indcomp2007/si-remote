/* ───────── 4.17: Console → All servers → "Find an address or user" (owner, 17 Dec 2026) ─────────
   Asks every online server (4.17 or newer) where that address is blocked or where that Windows user is held, through the same relay and the
   same permission checks as the server pages; each server searches its own lists (up to 10,000 addresses) and sends only the matches.
   The buttons call the existing unblock / unlock / enable routes of that server. Main administrator only. */
const Find = { q: "", busy: false, rows: null, gen: 0 };

function findVer(v, min) {
  const a = String(v || "0").split(".").map((x) => parseInt(x, 10) || 0), b = min.split(".").map((x) => parseInt(x, 10) || 0);
  for (let i = 0; i < Math.max(a.length, b.length); i++) { if ((a[i] || 0) !== (b[i] || 0)) return (a[i] || 0) > (b[i] || 0); }
  return true;
}

function conFind() {
  if (!isSuper() || !MULTI) return null;
  const run = () => findRun();
  const inp = h("input", { class: "in", id: "find-q", "data-fk": "find-q", "aria-label": "Find an address or user", placeholder: "An address like 192.168.0.238, or a user name like bk_user",
    value: Find.q, style: { flex: "1" }, oninput: (e) => { Find.q = e.target.value; }, onkeydown: (e) => { if (e.key === "Enter") { e.preventDefault(); run(); } } });
  return h("div", { class: "card mb", id: "find-card" },
    h("div", { class: "ph2" }, h("h2", null, "Find an address or user"), h("span", { class: "muted" }, "Where an address is blocked, or why a Windows user cannot sign in, on every server")),
    h("div", { class: "blk", style: { display: "flex", gap: "8px" } }, inp, h("button", { type: "button", class: "wbtn pri", disabled: Find.busy, "data-fk": "find-go", onclick: run }, Find.busy ? "Searching…" : "Find")),
    Find.rows ? findResults() : null);
}

async function findRun() {
  const q = Find.q.trim();
  if (q.length < 2) { say("Type at least 2 characters of an address or a user name.", "err"); return; }
  const gen = ++Find.gen;
  Find.busy = true; Find.rows = []; consoleDraw();
  const servers = S.servers.filter((s) => !s.legacy);
  const out = [];
  let i = 0;
  async function one(s) {
    if (isOffline(s)) { out.push({ s, note: "offline" }); return; }
    if (!findVer(s.version, "4.17")) { out.push({ s, note: "runs " + (s.version || "an older version") + ": update it to 4.17 to search it" }); return; }
    try {
      const r = await request(BASE + "/server/" + encodeURIComponent(s.sub) + "/dash/api/find" + qs({ q }), {});
      out.push({ s, hits: (r && r.hits) || [], refused: (r && r.refused) || [] });
    } catch (e) { out.push({ s, note: (e && e.message) || "no answer" }); }
  }
  const workers = Array.from({ length: Math.min(6, servers.length) }, async () => { while (i < servers.length) { const s = servers[i++]; await one(s); } });
  await Promise.all(workers);
  if (gen !== Find.gen) return;
  out.sort((a, b) => ((b.hits || []).length + (b.refused || []).length) - ((a.hits || []).length + (a.refused || []).length) || String(a.s.label).localeCompare(String(b.s.label)));
  Find.rows = out; Find.busy = false; consoleDraw();
}

function findResults() {
  const found = Find.rows.filter((r) => (r.hits && r.hits.length) || (r.refused && r.refused.length));
  const skipped = Find.rows.filter((r) => r.note);
  const blocks = found.map((r) => h("div", { class: "blk", style: { borderTop: "1px solid var(--line2)" } },
    h("div", { class: "b", style: { marginBottom: "6px" } }, r.s.label || r.s.sub),
    (r.hits || []).map((x) => h("div", { class: "kvr" },
      h("span", { class: "k" }, h("span", { class: "mono b" }, x.what), "  ", pill(x.list, x.list === "OK" ? "grn" : x.list === "Waiting for approval" ? "amb" : "red"),
        h("span", { class: "muted", style: { display: "block", fontWeight: "400", fontSize: "12px" } }, [x.why, x.since ? "since " + fmtWhen(x.since) : "", x.until ? "until " + fmtWhen(x.until) : ""].filter(Boolean).join(" · "))),
      h("span", { class: "v", style: { display: "flex", gap: "6px", justifyContent: "flex-end" } },
        x.act ? h("button", { type: "button", class: "wbtn sm pri", disabled: Find.busy, onclick: () => findDo(r.s, x.act, x.what) }, x.act.label) : null,
        x.actAll ? h("button", { type: "button", class: "wbtn sm", disabled: Find.busy, onclick: () => findDo(r.s, x.actAll, x.what) }, x.actAll.label) : null))),
    (r.refused || []).length ? h("div", { class: "muted", style: { fontSize: "12px", marginTop: "6px" } }, "Last refused sign-ins: ",
      r.refused.slice(0, 5).map((f) => h("div", null, fmtWhen(f.at) + " · " + (f.user || "?") + (f.addr ? " from " + f.addr : "") + " — " + f.why))) : null));
  return [
    found.length ? blocks : emptyRow("Nothing found for \"" + Find.q.trim() + "\" on the servers that answered."),
    skipped.length ? h("p", { class: "note", style: { margin: "8px 16px 12px" } }, "Not searched: " + skipped.map((r) => (r.s.label || r.s.sub) + " (" + r.note + ")").join("; ") + ".") : null,
  ];
}

async function findDo(s, act, what) {
  const yes = await confirmBox({ title: act.label + " " + what + " on " + (s.label || s.sub) + "?", text: "This is done on that server at once.", okText: act.label });
  if (!yes) return;
  Find.busy = true; consoleDraw();
  try {
    const r = await request(BASE + "/server/" + encodeURIComponent(s.sub) + "/dash" + act.path, { method: "POST", body: act.body });
    say((r && r.message) || "Done.");
  } catch (e) { sayErr(e); }
  Find.busy = false;
  await findRun();
}
