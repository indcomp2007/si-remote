/* ───────────────────────── 2.9: Memory by program — every program on the server, zoom in to people and processes, close from here ───────────────────────── */
const Prg = { pg: null, data: null, err: null, open: new Set(), openUser: new Set(), q: "", page: 0, busy: false, el: {},
  reset() { this.data = null; this.err = null; this.open = new Set(); this.openUser = new Set(); this.q = ""; this.page = 0; } };
const prgMb = (mb) => (mb >= 1024 ? (mb / 1024).toFixed(1) + " GB" : Math.round(mb || 0) + " MB");
const UPDATE29_TEXT = "Update this server to 4.4 to use this.";
const prgAlive = () => !!(Prg.pg && document.contains(Prg.pg));


TABS.programs = {
  reset() { Prg.reset(); },
  mount(c, fresh) {
    Prg.pg = h("div", { class: "pg" }); mount(c, Prg.pg);
    const gate = monitorGate(false);
    if (gate) { mount(Prg.pg, h("div", { class: "pgh" }, h("h1", { class: "h1" }, "Memory by program")), gate); return; }
    prgDraw(); prgLoad(!!fresh);
  },
  refresh(force) { if (prgAlive()) prgLoad(!!force); },
  tick(due) { if (prgAlive() && due("programs", 20000)) prgLoad(true); },
};

async function prgLoad(fresh) {
  const ok = ticket("programs"), gen = S.gen;
  try {
    const d = await M.get("/api/processes", fresh ? { r: rnd() } : null);
    if (!ok() || gen !== S.gen) return;
    Prg.data = d; Prg.err = null;
  } catch (e) { if (!ok() || gen !== S.gen) return; Prg.err = e; }
  prgDraw();
}

function prgDraw() {
  if (!prgAlive()) return;
  const head = h("div", { class: "pgh" },
    h("div", null, h("h1", { class: "h1" }, "Memory by program"),
      h("p", { class: "sub" }, "Every program on this server and the memory it uses now. Open a program to see who runs it, open a person to see each copy, and close what is too big.")),
    h("div", { class: "acts" }, h("input", { class: "in", style: { width: "200px" }, placeholder: "Search program or person", "aria-label": "Search programs", value: Prg.q, "data-fk": "prg-q",
      oninput: debounce((e) => { Prg.q = e.target.value; Prg.page = 0; prgDraw(); }, 150) }),
      h("button", { type: "button", class: "wbtn", "data-fk": "prg-ref", onclick: () => prgLoad(true) }, "Refresh")));
  if (Prg.err && !Prg.data) {
    const e = Prg.err;
    keepFocus(Prg.pg, () => mount(Prg.pg, head, e && (e.status === 404 || e.status === 409) ? infoCard("This server needs an update", UPDATE29_TEXT) : errCard(e, () => prgLoad(true))));
    return;
  }
  if (!Prg.data) { keepFocus(Prg.pg, () => mount(Prg.pg, head, h("div", { class: "card", style: { padding: "16px" } }, skel(5)))); return; }
  const d = Prg.data, q = Prg.q.trim().toLowerCase();
  const list = (d.programs || []).filter((p) => !q || p.name.toLowerCase().includes(q) || (p.users || []).some((u) => String(u.user).toLowerCase().includes(q)));
  const pages = Math.max(1, Math.ceil(list.length / HIST_PAGE)); if (Prg.page >= pages) Prg.page = pages - 1;
  const shown = list.slice(Prg.page * HIST_PAGE, (Prg.page + 1) * HIST_PAGE);
  const max = Math.max(1, ...(d.programs || []).map((p) => p.memMb));
  const used = d.memUsedMb || 0, total = d.memTotalMb || 0;
  const rows = [];
  for (const p of shown) {
    const open = Prg.open.has(p.name);
    rows.push(h("tr", { class: cx("click", open && "sel"), "data-prog": p.name, onclick: () => { if (open) Prg.open.delete(p.name); else Prg.open.add(p.name); prgDraw(); } },
      h("td", null, h("span", { class: "prgchev" + (open ? " on" : "") }, icon("chev", 12, "currentColor", 2.4)), h("b", null, p.name)),
      h("td", { class: "num" }, prgMb(p.memMb)),
      h("td", null, h("span", { class: "prgbar" }, h("i", { style: { width: Math.max(2, Math.round(p.memMb / max * 100)) + "%" } }))),
      h("td", { class: "num" }, String(p.count)),
      h("td", { class: "num" }, p.people ? plural(p.people, "person", "people") : "—")));
    if (!open) continue;
    for (const u of p.users || []) {
      const key = p.name + "|" + u.session, uo = Prg.openUser.has(key);
      rows.push(h("tr", { class: "prgsub" + (uo ? " sel" : ""), "data-user": u.user },
        h("td", { style: { paddingLeft: "34px" }, onclick: () => { if (uo) Prg.openUser.delete(key); else Prg.openUser.add(key); prgDraw(); }, class: "click" },
          h("span", { class: "prgchev" + (uo ? " on" : "") }, icon("chev", 12, "currentColor", 2.4)), u.user, u.state && u.state !== "Active" ? h("span", { class: "muted" }, "  " + u.state) : null),
        h("td", { class: "num" }, prgMb(u.memMb)),
        h("td", null, h("span", { class: "prgbar sub" }, h("i", { style: { width: Math.max(2, Math.round(u.memMb / max * 100)) + "%" } }))),
        h("td", { class: "num" }, String(u.count)),
        h("td", { class: "right" }, u.canClose ? h("button", { type: "button", class: "wbtn sm line", disabled: Prg.busy, onclick: (e) => { e.stopPropagation(); prgClose(p.name, u, null); } },
          u.count > 1 ? "Close all " + u.count : "Close") : h("span", { class: "muted" }, u.session === 0 ? "Windows" : "—"))));
      if (!uo) continue;
      for (const x of u.processes || []) rows.push(h("tr", { class: "prgsub2" },
        h("td", { style: { paddingLeft: "64px" }, class: "muted" }, "Process " + x.pid),
        h("td", { class: "num" }, prgMb(x.memMb)), h("td"), h("td"),
        h("td", { class: "right" }, u.canClose ? h("button", { type: "button", class: "wbtn sm", disabled: Prg.busy, onclick: () => prgClose(p.name, u, x.pid) }, "Close") : null)));
    }
  }
  const b = d.browsers || {};
  keepFocus(Prg.pg, () => mount(Prg.pg, head,
    h("div", { class: "cards4" },
      okpi(prgMb(used) + " / " + prgMb(total), "memory in use", total && used / total > 0.9 ? "bad" : total && used / total > 0.8 ? "warn" : ""),
      okpi(String((d.programs || []).length), "programs running"),
      okpi(prgMb(((d.programs || []).find((p) => /^chrome$/i.test(p.name)) || { memMb: 0 }).memMb), "Chrome, all people"),
      okpi(prgMb(((d.programs || []).find((p) => /^msedge$/i.test(p.name)) || { memMb: 0 }).memMb), "Edge, all people")),
    h("div", { class: "card otw" }, h("table", { class: "otable prg" },
      h("thead", null, h("tr", null, h("th", null, "Program"), h("th", { class: "num" }, "Memory"), h("th", null, ""), h("th", { class: "num" }, "Copies"), h("th", null, "People"))),
      h("tbody", null, rows.length ? rows : h("tr", null, h("td", { colspan: "5", class: "muted", style: { padding: "16px" } }, "No program matches.")))),
      pager(Prg.page, pages, list.length, (n) => { Prg.page = n; prgDraw(); })),
    prgBrowserCard(b),
    h("p", { class: "note" }, "Memory is what each program holds in memory now (as Task Manager's Details tab shows it). Closing a program loses anything unsaved in it; the person sees it close.")));
}

/** 2.9: what the browser memory rules really are on this server, so nobody has to take the switch on trust. */
function prgBrowserCard(b) {
  const row = (name, v, want) => h("div", { class: "brow" }, h("span", { class: "mono" }, name),
    v === null || v === undefined ? pill("Not set", "gry") : pill("Set to " + v, want === undefined || v === want ? "grn" : "amb"));
  const one = (title, x, names) => h("div", { class: "opad" },
    h("div", { class: "orow" }, h("b", null, title), h("span", { class: "muted" }, x && x.installed ? "version " + (x.version || "?") : "not installed")),
    x && x.rules ? names.map((n) => row(n, x.rules[n])) : null);
  return h("div", { class: "card", id: "prg-browsers", style: { marginTop: "12px" } },
    h("div", { class: "ph2" }, h("h2", null, "Browser memory rules on this server"), h("span", { class: "muted" }, "what Chrome and Edge are told (Users & access → Browser memory)")),
    h("div", { class: "ogrid2" },
      one("Google Chrome", b.chrome, ["HighEfficiencyModeEnabled", "MemorySaverModeSavings", "BackgroundModeEnabled"]),
      one("Microsoft Edge", b.edge, ["SleepingTabsEnabled", "SleepingTabsTimeout", "BackgroundModeEnabled", "StartupBoostEnabled"])),
    h("p", { class: "note", style: { margin: "0 14px 12px" } }, (b.howToCheck || "Open Chrome on the server and go to chrome://policy.") +
      " These rules let the browser put tabs nobody looks at to sleep; they do not cap memory. To free memory now, close the biggest Chrome copies above."));
}

async function prgClose(name, u, pid) {
  const what = pid ? name + " (process " + pid + ") of " + u.user : (u.count > 1 ? "all " + u.count + " copies of " + name : name) + " of " + u.user;
  if (!(await confirmBox({ title: "Close " + what + "?", text: "Anything unsaved in it is lost. " + u.user + " sees it close" + (/^(chrome|msedge)$/i.test(name) && pid ? " (that tab shows that the page crashed)." : "."), okText: "Close", danger: true }))) return;
  Prg.busy = true; prgDraw();
  try {
    const r = await M.post("/api/process", pid ? { name, session: u.session, pid } : { name, session: u.session, all: true });
    say(r.message || "Closed.");
  } catch (e) { sayErr(e && (e.status === 404 || e.status === 409) && /Update/.test(e.message || "") ? new Error(UPDATE29_TEXT) : e); }
  finally { Prg.busy = false; await prgLoad(true); }
}
