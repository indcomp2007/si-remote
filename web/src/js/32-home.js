/* ───────────────────────── 2.8: a server's home — big section tiles instead of a long row of tabs ───────────────────────── */
/**
 * Every page of a server belongs to one section. The home shows one tile per section the person may open (title, one line saying what is
 * inside, its key number, a badge when something needs them). Inside a section only that section's pages are offered, with the way back.
 */
const SECTIONS = [
  { id: "live", title: "Live now", tabs: ["dashboard", "programs"], icon: '<path d="M3 12h4l3 8 4-16 3 8h4"/>', bg: "#E8EEF9", fg: "#1F4E9C",
    inside: "Who is signed in now, load, memory by program (close the big ones), sign-ins; send a message or sign people out." },
  { id: "people", title: "People", tabs: ["users", "defaults", "winusers", "browser"], icon: '<path d="M16 11a4 4 0 1 0-8 0a4 4 0 0 0 8 0z M4 21a8 8 0 0 1 16 0"/>', bg: "#E8EEF9", fg: "#1F4E9C",
    inside: "Who may sign in, their folders, working hours, allowed PCs and programs; the settings for everyone; Windows accounts; browser history." },
  { id: "pcs", title: "Local PCs & devices", tabs: ["pcs", "key"], icon: '<path d="M3 5h18v11H3z M8 20h8 M12 16v4"/>', bg: "#E6F4F1", fg: "#0F6B5C",
    inside: "PCs set up for this server, USB drives, hotkey, device control; the client key for new PCs." },
  { id: "security", title: "Security", tabs: ["security", "network"], icon: '<path d="M12 3l8 3v6c0 5-3.5 8-8 9c-4.5-1-8-4-8-9V6z"/>', bg: "#FDECEA", fg: "#A4231B",
    inside: "Remote Desktop port, wrong passwords and blocked addresses, ransomware shield, program block, the office network." },
  { id: "backup", title: "Backups", tabs: ["backup"], icon: '<path d="M4 7h16v13H4z M8 7V4h8v3 M9 13h6"/>', bg: "#FFF3E0", fg: "#9A5B00",
    inside: "Backup jobs, where they go, when they run, and restoring." },
  { id: "settings", title: "Server settings", tabs: ["details", "admins"], icon: '<circle cx="12" cy="12" r="3"/><path d="M19 12h2 M3 12h2 M12 3v2 M12 19v2 M17 7l1.5-1.5 M5.5 18.5L7 17 M17 17l1.5 1.5 M5.5 5.5L7 7"/>', bg: "#EEF1F5", fg: "#3B4763",
    inside: "How PCs connect, the sign-in screen, published apps and sharing, account, admins of this server." },
  { id: "activity", title: "Activity", tabs: ["activity"], icon: '<path d="M5 3h10l4 4v14H5z M9 13h6 M9 17h6"/>', bg: "#EEF1F5", fg: "#3B4763",
    inside: "Everything done on this server: who changed what, and when." },
];
/** The section a page belongs to (the server's own window has none: it keeps its row of tabs). */
const sectionOf = (tab) => (MULTI ? SECTIONS.find((x) => x.tabs.includes(tab)) || null : null);
/** The pages shown in the bar: the open section's pages, or every page in the server's own window. */
function secTabs() {
  const sec = sectionOf(S.tab), all = tabsFor();
  return sec ? sec.tabs.map((id) => all.find((t) => t.id === id)).filter(Boolean) : all;   // in the section's own order (Security before Network)
}
/** The sections this person may open on the open server (a section whose pages are all hidden is left out). */
const sectionsFor = () => SECTIONS.filter((x) => tabsFor().some((t) => x.tabs.includes(t.id)));

/** "Organisations › Mimani Traders ›" above a server's name, when it belongs to an organisation (2.8). */
function orgCrumb(s) {
  if (!MULTI || ONLY || !s || !s.orgId || !orgsOn()) return null;
  return h("div", { class: "crumb" },
    isSuper() ? [h("a", { href: "#/orgs" }, "Organisations"), h("span", { class: "csep" }, "/")] : null,
    h("a", { href: "#/o/" + encodeURIComponent(s.orgId) }, s.client || "Organisation"), h("span", { class: "csep" }, "/"));
}

/** A tile: a real link to the section's first page. */
function homeTile(t) {
  return h("a", { class: "stile", href: t.href, "data-sec": t.id || null },
    h("div", { class: "st-h" },
      h("span", { class: "st-ic", style: { background: t.bg }, "aria-hidden": "true",
        html: '<svg width="22" height="22" viewBox="0 0 24 24" fill="none" stroke="' + t.fg + '" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">' + t.icon + "</svg>" }),
      h("span", { class: "st-tt" }, h("span", { class: "st-t" }, t.title), t.count ? h("span", { class: "st-c" }, t.count) : null),
      t.badge ? h("span", { class: cx("st-b", t.badgeCls) }, t.badge) : null),
    h("span", { class: "st-i" }, t.inside),
    t.foot ? h("span", { class: "st-f" }, t.foot) : null);
}

/** What each tile says about the open server right now (from the live numbers and the service's detail, when they are there). */
function sectionStatus(sec) {
  const s = curServer() || {}, live = S.live || {}, n = liveCount();
  const pcs = PCS_OF();
  switch (sec.id) {
    case "live": return { count: n === null ? (liveOk(s) ? "Loading…" : "No live numbers") : plural(n, "person", "people") + " signed in" };
    case "people": return { count: n === null ? "" : plural(n, "person", "people") + " now" };
    case "pcs": {
      const blocked = pcs.filter((p) => p.status === "blocked").length;
      return { count: S.d ? plural(pcs.length - blocked, "PC") + (blocked ? " · " + blocked + " blocked" : "") : "", badge: s.localControl ? "Device control on" : null, badgeCls: "ok" };
    }
    case "security": return portIsOpen() ? { count: "Remote Desktop port is open", badge: "Port open", badgeCls: "bad" } : { count: live.port ? "Remote Desktop port is closed" : "" };
    case "settings": return { count: [linkKind(s).text + " link", s.version ? "version " + s.version : ""].filter(Boolean).join(" · ") };
    case "activity": { const a = S.d && S.d.audit && S.d.audit[0]; return { count: a ? "Last change " + ago(a.at) : "" }; }
    default: return {};
  }
}

const Home = { pg: null, grid: null };
TABS.home = {
  reset() { Home.pg = null; },
  mount(c) {
    Home.pg = h("div", { class: "pg" });
    Home.grid = h("div", { class: "stiles" });
    mount(c, Home.pg);
    mount(Home.pg, Home.grid);
    homeDraw();
  },
  onLive() { homeDraw(); },
  onDetail() { homeDraw(); },
  refresh() { homeDraw(); },
};
function homeDraw() {
  if (!Home.grid || !document.contains(Home.grid)) return;
  const sub = encodeURIComponent(S.sub);
  mount(Home.grid, sectionsFor().map((sec) => {
    const first = { id: sec.tabs.find((id) => tabsFor().some((t) => t.id === id)) };
    return homeTile(Object.assign({ id: sec.id, title: sec.title, inside: sec.inside, icon: sec.icon, bg: sec.bg, fg: sec.fg, href: "#/s/" + sub + "/" + first.id }, sectionStatus(sec)));
  }));
}
