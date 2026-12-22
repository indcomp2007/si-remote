/* ───────────────────────── PCs: who may connect, and their USB drives ───────────────────────── */
const Pcs = { pg: null, host: null, sel: new Set(), q: "", busy: false, err: null, view: "list" };
/* 2.6 (DEVICE): the Device control sub-page of the PCs tab (rules, inventory, pending commands, screenshots). */
const Dvc = { sub: "", rules: null, inv: null, cmds: null, shots: null, shotsDate: "", err: null, busy: false, ed: null, loading: false };
const USB_MODES = { allow: ["Allow", "t-ok"], ro: ["Read only", "t-warn"], block: ["Block", "t-bad"] };
const pcsAlive = () => !!(Pcs.pg && document.contains(Pcs.pg));

/** What a PC does with USB drives, and whether it has caught up with the setting. */
function usbInfo(p) {
  const mode = USB_MODES[p.usb] ? p.usb : "allow";
  if (p.usbApplied === mode) return { mode, note: "" };
  const old = !p.clientVer || versionLess(p.clientVer, "1.6");
  if (old) return { mode, note: mode === "allow" ? "" : "needs the 1.6 PC program" };
  return { mode, note: "waiting for the PC" };
}
/** A second line under the PC's name: the first 8 characters of its certificate and the way it connects, when it has reported them. */
function pcTag(p) {
  const parts = ["SI Remote " + (p.clientVer || "version unknown")];   // 4.10: the PC program's version it last reported
  if (p.certFp) parts.push("Certificate " + String(p.certFp).slice(0, 8));
  if (p.linkMode === "direct") parts.push("Direct"); else if (p.linkMode) parts.push("Hosted link");
  return parts.length ? h("span", { class: "pctag", }, parts.join("  ·  ")) : null;
}
/** How many active PCs carry this computer name (any case). */
const pcsSameName = (list, p) => list.filter((x) => x.status === "active" && String(x.pc || "").toLowerCase() === String(p.pc || "").toLowerCase()).length;
/** The identity line under a PC: the duplicate warning, and (on narrow windows) the model and the short id. */
function pcIdent(list, p) {
  const out = [], hw = p.hw || null, sid = hw ? (hw.shortId || hwShort(hw.id)) : "";
  const n = p.status === "active" && p.nameDuplicate ? Math.max(2, pcsSameName(list, p)) : 0;
  if (n) out.push(h("span", { class: "pcwarn", "data-warn": "name" }, n + " PCs are called " + p.pc + "; use the ID"));
  if (hw && Array.isArray(p.hwDuplicates) && p.hwDuplicates.length) out.push(h("span", { class: "pcwarn", "data-warn": "same" }, "Set up twice: the same computer is also listed under another row"));
  if (hw && (hw.model || sid)) out.push(h("span", { class: "pchw-t" }, hw.model || null, hw.model && sid ? "  \u00b7  " : null, idChip(sid, "pc-" + p.id, pcsDraw)));
  return out;
}
const pcHotkey = (p) => hotkeyNorm(p.hotkey) || HOTKEY_DEFAULT;
const pcsWaiting = () => PCS_OF().filter((p) => p.status === "active" && usbInfo(p).note === "waiting for the PC").length;

TABS.pcs = {
  reset() { Pcs.sel = new Set(); Pcs.q = ""; IdView.rows.clear(); Pcs.busy = false; Pcs.err = null; Pcs.pg = null; Pcs.view = "list"; dvcReset(); },
  mount(c) {
    Pcs.host = c; Pcs.pg = h("div", { class: "npage" }); mount(c, Pcs.pg);
    Pcs.err = null;
    wake(true);   // the PCs report in every 15 seconds while this tab is open
    pcsDraw();
    needDetail().then(() => { if (pcsAlive()) pcsDraw(); }).catch((e) => { Pcs.err = e; if (pcsAlive()) pcsDraw(); });
  },
  refresh() { reloadDetail().catch(sayErr); },
  onDetail() { if (pcsAlive()) { Pcs.err = null; pcsDraw(); } },
  tick(due) { if (pcsAlive() && S.d && pcsWaiting() && !dialogs.open && due("pcsw", 15000)) reloadDetail().catch(() => { /* the next look tries again */ }); },
};

function pcsDraw() {
  if (!pcsAlive()) return;
  keepFocus(Pcs.pg, () => {
    if (!S.d) {
      mount(Pcs.pg, h("div", { style: { padding: "20px" } }, Pcs.err ? failCard(Pcs.err, () => { Pcs.err = null; pcsDraw(); reloadDetail().catch((e) => { Pcs.err = e; pcsDraw(); }); }) : skel(4)));
      return;
    }
    const list = PCS_OF();
    if (Pcs.view === "device") { mount(Pcs.pg, dvcView(list)); dvcEnsure(); return; }
    for (const id of Array.from(Pcs.sel)) if (!list.some((p) => p.id === id)) Pcs.sel.delete(id);
    const active = list.filter((p) => p.status === "active").length, blocked = list.length - active, waiting = pcsWaiting();
    const q = Pcs.q.trim().toLowerCase();
    const rows = list.filter((p) => !q || ((p.pc || "") + " " + (p.user || "") + " " + (p.hw ? (p.hw.model || "") + (IdView.all ? " " + (p.hw.shortId || "") + " " + (p.hw.id || "") : "") : "")).toLowerCase().includes(q));
    const dupNames = Array.from(new Set(list.filter((p) => p.status === "active" && p.nameDuplicate).map((p) => p.pc)));
    const selected = list.filter((p) => Pcs.sel.has(p.id));
    const hasBlockedSel = selected.some((p) => p.status === "blocked"), hasActiveSel = selected.some((p) => p.status === "active");
    const oldPcs = list.filter((p) => usbInfo(p).note === "needs the 1.6 PC program").length;
    const none = selected.length === 0;
    // 2.6 (DEVICE): while device control is on, a PC with an older program cannot follow the rules or commands
    const devOnSrv = !!(curServer() && curServer().localControl) && !old26();
    const needs26 = (p) => devOnSrv && p.status === "active" && (!p.clientVer || versionLess(p.clientVer, "2.6"));
    const old26Pcs = list.filter(needs26).length;

    const head = h("div", { class: "nsum", style: { display: "flex", alignItems: "center", gap: "12px", flexWrap: "wrap", minHeight: "44px", paddingBottom: "6px" } },
      h("span", null, active + " allowed  ·  " + blocked + " blocked" + (waiting ? "  ·  " + waiting + " waiting for the PC" : "")),
      h("div", { class: "grow" }),
      list.length ? h("span", { class: "idsw" }, h("span", null, "Show IDs"), swb(IdView.all, "Show IDs", (v) => { IdView.all = v; pcsDraw(); })) : null,
      h("button", { type: "button", class: "wbtn", "data-fk": "pc-options", onclick: pcsOptionsDialog }, "PC options…"),
      isSuper() ? h("button", { type: "button", class: "wbtn", "data-fk": "dvc-open", onclick: () => { Pcs.view = "device"; pcsDraw(); } }, "Local PCs and devices") : null,
      list.length ? h("button", { type: "button", class: "wbtn", "data-fk": "hk-all", disabled: Pcs.busy, onclick: () => pcsHotkey(list, true) }, "Set hotkey for all PCs") : null,
      list.length > 8 ? h("input", { class: "search plain", placeholder: "Search PCs", "aria-label": "Search PCs", value: Pcs.q, style: { width: "170px" }, "data-fk": "q",
        oninput: debounce((e) => { Pcs.q = e.target.value; pcsDraw(); }, 150) }) : null,
      list.length ? h("button", { type: "button", class: "lnk", "data-fk": "all",
        onclick: () => { if (selected.length === rows.length && rows.length) Pcs.sel.clear(); else rows.forEach((p) => Pcs.sel.add(p.id)); pcsDraw(); } },
        selected.length === rows.length && rows.length ? "Clear selection" : "Select all") : null);

    const table = h("div", { class: "lvbody" }, rows.map((p) => {
      const u = usbInfo(p), on = Pcs.sel.has(p.id);
      return h("button", { type: "button", class: cx("lvr", "g-pcs", on && "sel"), "aria-pressed": on, "data-fk": "r-" + p.id,
        onclick: () => { if (on) Pcs.sel.delete(p.id); else Pcs.sel.add(p.id); closePop(); pcsDraw(); } },
        h("span", { class: "b" }, p.alias || p.pc, p.alias ? h("span", { class: "muted pcalias" }, " " + p.pc) : null, pcTag(p), pcIdent(list, p), needs26(p) ? h("span", { class: "pcwarn", "data-warn": "v26", title: "This PC runs an older SI Remote program and ignores device control. Update it to 2.6." }, "Update needed (2.6)") : null),
        h("span", { class: "pchw", "data-l": "Model", title: p.hw ? p.hw.model || "" : "" }, p.hw && p.hw.model ? p.hw.model : "—"),
        h("span", { class: "pchw", "data-l": "Windows", title: p.hw ? p.hw.os || "" : "" }, p.hw && p.hw.os ? p.hw.os : "—"),
        h("span", { class: "pchw mono", "data-l": "ID" }, p.hw && (p.hw.shortId || hwShort(p.hw.id)) ? idChip(p.hw.shortId || hwShort(p.hw.id), "pc-" + p.id, pcsDraw, true) : "\u2014"),
        h("span", { "data-l": "Windows user" }, p.user || "—"),
        h("span", { "data-l": "Set up" }, fmtDate(p.enrolledAt)),
        h("span", { "data-l": "Last seen" }, agoShort(p.lastSeen)),
        h("span", { "data-l": "Status", class: p.status === "active" ? "t-ok" : "t-bad" }, p.status === "active" ? "Allowed" : "Blocked"),
        h("span", { "data-l": "Hotkey", class: "hkc" }, h("kbd", { class: "hk" }, pcHotkey(p))),
        h("span", { "data-l": "USB drives", class: USB_MODES[u.mode][1] }, USB_MODES[u.mode][0], u.note ? h("span", { class: "muted" }, "  ·  " + u.note) : null));
    }), rows.length ? null : emptyRow(list.length ? "No PC matches the search." : "No PC has been set up yet. Give users the client key (see Client key) and each PC registers by itself."));

    const usbBtn = h("button", { type: "button", class: "btn", "aria-haspopup": "menu", "aria-expanded": "false", "data-pop": "1", "data-fk": "usb", disabled: Pcs.busy,
      onclick: () => {
        if (pop.owner === usbBtn) { closePop(); return; }
        const menu = h("div", { class: "menu", role: "menu", "aria-label": "USB drives" },
          none ? h("div", { class: "mi-n" }, "Select one or more PCs first.") : null,
          [["allow", "Allow", "USB drives work as normal."], ["ro", "Read only", "Files can be opened from a USB drive but not copied onto it."], ["block", "Block", "USB drives do not show up on the PC."]]
            .map(([mode, t, d]) => h("button", { type: "button", role: "menuitem", class: "mi", disabled: none, onclick: () => { closePop(); pcsUsb(selected, mode); } }, h("span", { class: "mi-t" }, t), h("span", { class: "mi-d" }, d))));
        showPop(usbBtn, bottom, menu, () => usbBtn.setAttribute("aria-expanded", "false"));
        usbBtn.setAttribute("aria-expanded", "true");
        const first = menu.querySelector("button:not([disabled])"); if (first) first.focus();
      } }, "USB drives  ▾");
    const devOn = isSuper() && devOnSrv;
    const devBtn = devOn ? h("button", { type: "button", class: "btn", "aria-haspopup": "menu", "aria-expanded": "false", "data-pop": "1", "data-fk": "dev", disabled: Pcs.busy,
      onclick: () => {
        if (pop.owner === devBtn) { closePop(); return; }
        const menu = h("div", { class: "menu", role: "menu", "aria-label": "Device" },
          none ? h("div", { class: "mi-n" }, "Select one or more PCs first.") : null,
          [["screenshot", "Screenshot now", "Take a screenshot (the banner is shown)."], ["lock", "Lock", "Lock the PC and show the theft-lock message."], ["unlock", "Unlock", "Unlock the PC."],
            ["inventory", "Collect inventory", "Ask the PC for its hardware and software."], ["signout", "Sign out", "Sign the person out after a one-minute countdown."], ["restart", "Restart", "Restart after a one-minute countdown."], ["shutdown", "Shut down", "Shut down after a one-minute countdown."],
            ["wipe", "Forget saved sign-ins", "Removes every saved Windows password from the PC. Nothing else."]]
            .map(([kind, t, d2]) => h("button", { type: "button", role: "menuitem", class: "mi", disabled: none, onclick: () => { closePop(); pcsDeviceCmd(selected, kind); } }, h("span", { class: "mi-t" }, t), h("span", { class: "mi-d" }, d2))));
        showPop(devBtn, bottom, menu, () => devBtn.setAttribute("aria-expanded", "false"));
        devBtn.setAttribute("aria-expanded", "true");
        const first = menu.querySelector("button:not([disabled])"); if (first) first.focus();
      } }, "Device  ▾") : null;
    const bottom = h("div", { class: "nbot" },
      h("div", { class: "nhint" }, none ? "Select one or more PCs. Click a PC again to unselect it." : plural(selected.length, "PC") + " selected."),
      h("div", { class: "nbtns" }, devBtn, usbBtn,
        h("button", { type: "button", class: "btn", "data-fk": "alias", disabled: Pcs.busy || selected.length !== 1, onclick: () => pcsAlias(selected[0]) }, "Alias…"),
        h("button", { type: "button", class: "btn", "data-fk": "brh", disabled: Pcs.busy || selected.length !== 1, title: "The pages this PC opened in Chrome and Edge (device control must be on)",
          onclick: () => { const p = selected[0]; pcHistoryDialog(p.alias || p.pc, (q) => W.get(W.sv("/device/browser") + qs(Object.assign({ pc: p.id }, q)))); } }, "Browser history…"),
        h("button", { type: "button", class: "btn", "data-fk": "assist", disabled: Pcs.busy || selected.length !== 1 || (selected[0] && selected[0].status !== "active"), title: "See this PC's screen when the person allows it",
          onclick: () => { const p = selected[0]; assistStart({ sub: S.sub, pc: p.id, name: p.alias || p.pc }); } }, "Remote help…"),
        h("button", { type: "button", class: "btn", "data-fk": "hk", disabled: Pcs.busy || none, onclick: () => pcsHotkey(selected, false) }, "Hotkey…"),
        h("button", { type: "button", class: "btn pri", disabled: Pcs.busy || !hasBlockedSel, onclick: () => pcsAllow(selected.filter((p) => p.status === "blocked")) }, "Allow"),
        h("button", { type: "button", class: "btn dng", disabled: Pcs.busy || !hasActiveSel, onclick: () => pcsBlock(selected.filter((p) => p.status === "active")) }, "Block"),
        h("button", { type: "button", class: "btn", disabled: Pcs.busy || none, onclick: () => pcsRemove(selected) }, "Remove")));

    mount(Pcs.pg, head, dupNames.length ? h("div", { class: "hint2 warn", id: "pcs-dups", style: { margin: "0 20px 8px" } }, dupNames.map((n) => pcsSameName(list, { pc: n }) + " PCs are called " + n + "; use the ID.").join(" ")) : null,
      h("div", { class: "lvh g-pcs" }, h("span", null, "PC"), h("span", { class: "pchw" }, "Model"), h("span", { class: "pchw" }, "Windows"), h("span", { class: "pchw" }, "ID"), h("span", null, "Windows user"), h("span", null, "Set up"), h("span", null, "Last seen"), h("span", null, "Status"), h("span", null, "Hotkey"), h("span", null, "USB drives")),
      table,
      oldPcs ? h("p", { class: "note", style: { margin: "0", padding: "8px 20px" } }, "PCs marked “needs the 1.6 PC program” were set up with an older version of SI Remote. Update SI Remote on them to control their USB drives.") : null,
      old26Pcs ? h("p", { class: "note", id: "pcs-old26", style: { margin: "0", padding: "8px 20px" } }, plural(old26Pcs, "PC runs", "PCs run") + " an older SI Remote program and " + (old26Pcs === 1 ? "ignores" : "ignore") + " device control (screenshots, theft lock, inventory, power). Update SI Remote on " + (old26Pcs === 1 ? "it" : "them") + " to 2.6.") : null,
      bottom);
  });
}

/** Sends one change for many PCs. Removing is done 30 at a time, everything else up to 300 at a time. */
async function pcsBatch(ids, action, mode) {
  const size = action === "remove" ? 30 : 300;
  Pcs.busy = true; pcsDraw();
  try {
    for (let i = 0; i < ids.length; i += size) {
      const body = { ids: ids.slice(i, i + size), action };
      if (mode) body.mode = mode;
      await W.post(W.sv("/pcs/batch"), body);
    }
    Pcs.sel.clear();
    return true;
  } catch (e) { sayErr(e); return false; }
  finally {
    Pcs.busy = false;
    try { await reloadDetail(); } catch { /* shown by the next refresh */ }
    pcsDraw();
  }
}
const pcsName = (list) => (list.length === 1 ? list[0].pc : plural(list.length, "PC"));

async function pcsUsb(list, mode) {
  if (!list.length) return;
  const ok = await pcsBatch(list.map((p) => p.id), "usb", mode);
  if (ok) say("USB drives set to " + USB_MODES[mode][0] + " on " + pcsName(list) + ". A PC applies it within about 5 minutes while it is on.");
}
async function pcsAllow(list) {
  if (!list.length) return;
  if (await pcsBatch(list.map((p) => p.id), "unblock")) say(list.length === 1 ? list[0].pc + " is allowed again." : plural(list.length, "PC") + " are allowed again.");
}
async function pcsBlock(list) {
  if (!list.length) return;
  const yes = await confirmBox({ title: "Block " + pcsName(list) + "?", text: "A blocked PC cannot connect to this server until you allow it again.", okText: "Block", danger: true });
  if (yes && await pcsBatch(list.map((p) => p.id), "block")) say(pcsName(list) + (list.length === 1 ? " is blocked. It" : " are blocked. They") + " cannot connect from now on.");
}
async function pcsRemove(list) {
  if (!list.length) return;
  const yes = await confirmBox({ title: "Remove " + pcsName(list) + "?", text: list.length === 1 ? "It loses access and must be set up again with the client key." : "They lose access and each must be set up again with the client key.", okText: "Remove", danger: true });
  if (yes && await pcsBatch(list.map((p) => p.id), "remove")) say(list.length === 1 ? "PC removed." : plural(list.length, "PC") + " removed.");
}

/* ───────── 2.2: the hotkey of each PC ───────── */
/** The dialog that sets the hotkey of `list` (the selected PCs, or with `all` every PC of the server). A small box catches the keys that are pressed and writes them as text. */
function pcsHotkey(list, all) {
  if (!list.length) return;
  const cur = Array.from(new Set(list.map(pcHotkey)));
  const first = cur.length === 1 ? cur[0] : HOTKEY_DEFAULT;
  let value = first, good = first, note = "";
  const box = h("input", { class: "in hkin", id: "hk-in", readOnly: true, value: first, "aria-label": "Hotkey", "aria-describedby": "hk-msg", autocomplete: "off", spellcheck: "false", "data-fk": "hk-in" });
  const msg = h("div", { id: "hk-msg", class: "hkmsg", role: "status" });
  const show = () => {
    const bad = !hotkeyNorm(value);
    box.value = value; box.classList.toggle("bad", bad && !!value);
    mount(msg, note ? h("span", { class: "hint2 bad", style: { margin: "8px 0 0", display: "block" } }, note) : null);
    dlg.enable(!bad);
  };
  const modsOf = (e) => ["Ctrl", "Alt", "Shift", "Win"].filter((m) => ({ Ctrl: e.ctrlKey, Alt: e.altKey, Shift: e.shiftKey, Win: e.metaKey })[m]);
  box.addEventListener("keydown", (e) => {
    if (e.key === "Tab" || (e.key === "Escape" && !modsOf(e).length) || (e.key === "Enter" && !modsOf(e).length)) return;   // moving on, closing and saving keep working
    e.preventDefault();
    if (["Control", "Alt", "Shift", "Meta", "OS"].includes(e.key)) { value = modsOf(e).join("+") + "+"; note = ""; box.value = value; return; }
    const key = hotkeyKeyOf(e);
    value = modsOf(e).concat(key ? [key] : []).join("+");
    const ok = key && hotkeyNorm(value);
    if (ok) { value = ok; good = ok; }
    note = ok ? "" : HOTKEY_ERROR;
    show();
  });
  box.addEventListener("keyup", (e) => { if (!hotkeyNorm(value) && !note && ["Control", "Alt", "Shift", "Meta", "OS"].includes(e.key)) { value = good; show(); } });
  const reset = h("button", { type: "button", class: "lnk", "data-fk": "hk-reset", onclick: () => { value = good = HOTKEY_DEFAULT; note = ""; show(); box.focus(); } }, "Use " + HOTKEY_DEFAULT);
  const who = all ? "all " + list.length + (list.length === 1 ? " PC" : " PCs") : pcsName(list);
  const body = h("div", null,
    h("p", { class: "note", style: { margin: "0 0 10px" } }, all ? "This hotkey is set for every PC of this server (" + plural(list.length, "PC") + ")." : "This hotkey is set for " + who + "."),
    h("label", { class: "lbl", for: "hk-in" }, "Press the keys you want"), box, msg,
    h("p", { class: "note", style: { margin: "10px 0 0" } }, cur.length === 1 ? "Now: " + cur[0] + ". " : "The PCs have different hotkeys now (" + cur.join(", ") + "). ", reset),
    h("p", { class: "note", style: { margin: "6px 0 0" } }, "It opens SI Remote on the PC. Use Ctrl or Alt with a letter, a digit or F1\u2013F12. A PC picks up the change within about a minute while it is on. PCs that run an older SI Remote keep " + HOTKEY_DEFAULT + " until they are updated."));
  const dlg = openDialog({ title: all ? "Hotkey for all PCs" : "Hotkey for " + who, okText: "Save", enterOk: true, body,
    onOk: async () => {
      const hk = hotkeyNorm(value);
      if (!hk) throw new Error(HOTKEY_ERROR);
      if (!all && list.length === 1) { await W.post(W.sv("/pc/" + list[0].id + "/hotkey"), { hotkey: hk }); await pcsAfterHotkey(); }
      else if (!(await pcsBatchHotkey(list.map((p) => p.id), hk))) return false;
      say("Hotkey of " + (all ? "all PCs" : who) + " set to " + hk + ". A PC applies it within about a minute while it is on.");
    } });
  show();
  setTimeout(() => { try { box.focus(); } catch { /* closed */ } }, 30);
}
async function pcsAfterHotkey() { try { await reloadDetail(); } catch { /* shown by the next refresh */ } if (pcsAlive()) pcsDraw(); }
async function pcsBatchHotkey(ids, hotkey) {
  Pcs.busy = true; pcsDraw();
  try {
    for (let i = 0; i < ids.length; i += 300) await W.post(W.sv("/pcs/batch"), { ids: ids.slice(i, i + 300), action: "hotkey", hotkey });
    return true;
  } finally { Pcs.busy = false; await pcsAfterHotkey(); }
}

/* ───────────────────────── 2.6 (DEVICE): the Device control sub-page of the PCs tab ───────────────────────── */
function dvcReset() { Dvc.sub = ""; Dvc.rules = null; Dvc.inv = null; Dvc.cmds = null; Dvc.shots = null; Dvc.shotsDate = ""; Dvc.err = null; Dvc.busy = false; Dvc.ed = null; Dvc.loading = false; Dvc.loadingShots = false; Dvc.shotsErr = null; }
const dvcLocalOn = () => { const s = curServer(); return !!(s && s.localControl) || !!(Dvc.rules && Dvc.rules.localControl); };

function dvcEnsure() {
  if (Dvc.sub !== S.sub) { dvcReset(); Dvc.sub = S.sub; }
  if (Dvc.loading || Dvc.rules) return;
  dvcLoad();
}
function dvcLoad() {
  const sub = S.sub; Dvc.loading = true; Dvc.err = null;
  // 2.9: the command history (done and waiting, 7 days); an older cloud service has only the waiting ones
  Promise.all([W.get(W.sv("/device/rules")), W.get(W.sv("/device/inventory")).catch(() => ({ pcs: [] })),
    W.get(W.sv("/device/history")).catch(() => W.get(W.sv("/device/commands")).catch(() => ({ commands: [] })))])
    .then(([rules, inv, cmds]) => { if (S.sub !== sub) return; Dvc.rules = rules; Dvc.inv = inv.pcs || []; Dvc.cmds = cmds.commands || []; Dvc.ed = null; })
    .catch((e) => { if (S.sub === sub) Dvc.err = e; })
    .then(() => { if (S.sub === sub) { Dvc.loading = false; Dvc.busy = false; if (pcsAlive()) pcsDraw(); } });
}
async function dvcReload() { Dvc.rules = null; Dvc.loading = false; dvcLoad(); }

/** The rules the editor shows: the server default with any unsaved edits over it. */
function dvcRulesVal() {
  const d = (Dvc.rules && Dvc.rules.default) || { screenshots: { on: false, everyMin: 15 }, lock: null, inventory: { everyHours: 24 } };
  const e = Dvc.ed || {}, ss = d.screenshots || {}, lk = d.lock || {}, iv = d.inventory || {}, wf = d.web || {};
  return {
    webOn: e.webOn !== undefined ? e.webOn : !!wf.on,
    webAdult: e.webAdult !== undefined ? e.webAdult : wf.adult !== false,
    webBlocked: e.webBlocked !== undefined ? e.webBlocked : ((wf.blocked || []).join("\n")),
    webAllowed: e.webAllowed !== undefined ? e.webAllowed : ((wf.allowed || []).join("\n")),
    ssOn: e.ssOn !== undefined ? e.ssOn : !!ss.on,
    ssEvery: e.ssEvery !== undefined ? e.ssEvery : (ss.everyMin || 15),
    lockOn: e.lockOn !== undefined ? e.lockOn : !!lk.on,
    lockText: e.lockText !== undefined ? e.lockText : (lk.text || ""),
    lockPhone: e.lockPhone !== undefined ? e.lockPhone : (lk.phone || ""),
    invEvery: e.invEvery !== undefined ? e.invEvery : (iv.everyHours != null ? iv.everyHours : 24),
  };
}
const dvcEd = (k, v) => { Dvc.ed = Dvc.ed || {}; Dvc.ed[k] = v; };

function dvcView() {
  if (Dvc.sub !== S.sub) { dvcReset(); Dvc.sub = S.sub; }
  const head = h("div", { class: "nsum", style: { display: "flex", alignItems: "center", gap: "12px", flexWrap: "wrap", minHeight: "44px", padding: "0 20px 6px" } },
    h("button", { type: "button", class: "lnk", "data-fk": "dvc-back", onclick: () => { Pcs.view = "list"; pcsDraw(); } }, "← All PCs"),
    h("span", { class: "b", style: { fontSize: "16px" } }, "Local PCs and devices"),
    h("div", { class: "grow" }),
    h("button", { type: "button", class: "wbtn", "data-fk": "dvc-refresh", disabled: Dvc.busy, onclick: () => dvcReload() }, "Refresh"));
  if (old26()) return h("div", { class: "dvcpg", style: { padding: "0 20px 24px" } }, head,
    h("div", { class: "card", id: "dvc-old" }, h("div", { class: "ph2" }, h("h2", null, "Device control")), h("div", { class: "blk" }, h("p", { style: { margin: "0" } }, UPDATE26_TEXT))));
  if (Dvc.err) return h("div", null, head, h("div", { style: { padding: "0 20px" } }, failCard(Dvc.err, () => dvcReload())));
  if (!Dvc.rules) return h("div", null, head, h("div", { style: { padding: "0 20px" } }, skel(4)));
  const on = dvcLocalOn();
  const body = [dvcSwitchCard(on)];
  if (on) { body.push(dvcRulesCard(), dvcDiagCard(), dvcCommandsCard(), dvcGalleryCard(), dvcInventoryCard(), dvcPendingCard()); }
  return h("div", { class: "dvcpg", style: { padding: "0 20px 24px" } }, head, body);
}

function dvcSwitchCard(on) {
  return h("div", { class: "card", id: "dvc-switch", style: { marginBottom: "14px" } },
    h("div", { class: "ph2" }, h("h2", null, "Device control"), h("span", { class: "muted" }, "The same switch as on Details")),
    h("div", { class: "blk" },
      h("div", { class: "dtt" }, h("span", null, "Turn device control on for this server"), swb(on, "Turn device control on for this server", (v) => dvcSetLocal(v), { disabled: Dvc.busy })),
      h("p", { class: "note", style: { margin: "6px 0 0" } }, on
        ? "On. The rules below reach every PC within a few minutes. A screenshot is only ever taken while the banner “This PC is monitored” is on the PC — there is no hidden mode."
        : "Off. PCs ignore every rule and command. Turn it on only with the people who use these PCs told.")));
}
async function dvcSetLocal(v) {
  Dvc.busy = true; pcsDraw();
  try {
    const r = await W.post(W.sv("/local-control"), { on: !!v });
    if (Dvc.rules) Dvc.rules.localControl = !!r.localControl;
    const s = curServer(); if (s) s.localControl = !!r.localControl;
    if (S.d && S.d.server) S.d.server.localControl = !!r.localControl;
    say(v ? "Device control is on for this server." : "Device control is off.");
  } catch (e) { sayErr(e); }
  finally { Dvc.busy = false; if (pcsAlive()) pcsDraw(); }
}

function dvcRulesCard() {
  const v = dvcRulesVal(), busy = Dvc.busy;
  const num = (id, val, min, max, k) => h("input", { class: "in", id, type: "number", min, max, step: 1, value: String(val), style: { width: "90px" }, "data-fk": id, disabled: busy,
    oninput: (e) => dvcEd(k, e.target.value) });
  return h("div", { class: "card", id: "dvc-rules", style: { marginBottom: "14px" } },
    h("div", { class: "ph2" }, h("h2", null, "Rules for every PC")),
    h("div", { class: "blk" },
      h("div", { class: "dtt" }, h("span", null, "Take a screenshot of every PC"), swb(v.ssOn, "Take a screenshot of every PC", (x) => { dvcEd("ssOn", x); pcsDraw(); }, { disabled: busy })),
      h("div", { class: "lbl", style: { marginTop: "6px" } }, "Every how many minutes"), num("dvc-ss-min", v.ssEvery, 1, 240, "ssEvery"),
      h("p", { class: "note", style: { margin: "6px 0 10px" } }, "A clear banner “This PC is monitored” is always shown while screenshots are on. There is no silent mode."),
      h("div", { class: "dtt" }, h("span", null, "Theft lock (lock the PC and show a message)"), swb(v.lockOn, "Theft lock", (x) => { dvcEd("lockOn", x); pcsDraw(); }, { disabled: busy })),
      h("div", { class: "lbl", style: { marginTop: "6px" } }, "Message shown on the locked PC"),
      h("input", { class: "in", id: "dvc-lock-text", value: v.lockText, maxlength: 300, "data-fk": "dvc-lock-text", disabled: busy, placeholder: "This PC has been locked. Please contact the owner.", oninput: (e) => dvcEd("lockText", e.target.value) }),
      h("div", { class: "lbl", style: { marginTop: "6px" } }, "Phone to show (optional)"),
      h("input", { class: "in", id: "dvc-lock-phone", value: v.lockPhone, maxlength: 40, style: { width: "200px" }, "data-fk": "dvc-lock-phone", disabled: busy, oninput: (e) => dvcEd("lockPhone", e.target.value) }),
      h("p", { class: "note", style: { margin: "6px 0 0" } }, "Turning the theft lock on here locks every PC. To lock one PC, use its row on the PCs list. A theft lock cannot stop a thief who reinstalls Windows."),
      h("div", { class: "lbl", style: { marginTop: "10px" } }, "Collect the inventory every how many hours (0 = only when asked)"), num("dvc-inv-h", v.invEvery, 0, 168, "invEvery"),
      h("div", { class: "dtt", style: { marginTop: "12px", borderTop: "1px solid var(--line2)", paddingTop: "12px" } }, h("span", null, "Filter websites on every PC"), swb(v.webOn, "Filter websites on every PC", (x) => { dvcEd("webOn", x); pcsDraw(); }, { disabled: busy })),
      v.webOn ? h("div", null,
        chkRow(v.webAdult, "Block adult sites (built-in list)", (x) => { dvcEd("webAdult", x); pcsDraw(); }, { disabled: busy, fk: "dvc-web-adult", sub: "Well-known pornographic sites. Add your own below." }),
        h("div", { class: "lbl", style: { marginTop: "8px" } }, "Also block these sites (one per line)"),
        h("textarea", { class: "ta mono", id: "dvc-web-blk", rows: 3, spellcheck: "false", "aria-label": "Sites to block on PCs", disabled: busy, placeholder: "facebook.com", oninput: (e) => dvcEd("webBlocked", e.target.value), value: v.webBlocked }),
        h("div", { class: "lbl", style: { marginTop: "6px" } }, "Never block these sites (one per line)"),
        h("textarea", { class: "ta mono", id: "dvc-web-allow", rows: 2, spellcheck: "false", "aria-label": "Sites to allow on PCs", disabled: busy, placeholder: "example.com", oninput: (e) => dvcEd("webAllowed", e.target.value), value: v.webAllowed }),
        h("p", { class: "note", style: { margin: "6px 0 0" } }, "Works in every browser on the PC (the Windows hosts file). Takes a few minutes to reach the PCs.")) : null,
      h("div", { style: { marginTop: "12px", display: "flex", gap: "8px" } },
        h("button", { type: "button", class: "wbtn pri", id: "dvc-save", disabled: busy, "data-fk": "dvc-save", onclick: dvcSaveRules }, busy ? "Saving…" : "Save rules"))));
}
async function dvcSaveRules() {
  const v = dvcRulesVal();
  const everyMin = Math.round(Number(v.ssEvery));
  if (v.ssOn && (!Number.isFinite(everyMin) || everyMin < 1 || everyMin > 240)) { say("Take a screenshot every 1 to 240 minutes.", "err"); return; }
  const hours = Math.round(Number(v.invEvery));
  if (!Number.isFinite(hours) || hours < 0 || hours > 168) { say("Collect the inventory every 0 to 168 hours.", "err"); return; }
  const lines = (t) => String(t || "").split(/\r?\n/).map((l) => l.trim()).filter(Boolean);
  const rules = {
    screenshots: { on: !!v.ssOn, everyMin: Number.isFinite(everyMin) ? everyMin : 15 },
    lock: { on: !!v.lockOn, text: String(v.lockText || ""), phone: String(v.lockPhone || "") },
    inventory: { everyHours: hours },
    web: { on: !!v.webOn, adult: !!v.webAdult, blocked: lines(v.webBlocked), allowed: lines(v.webAllowed) },
  };
  Dvc.busy = true; pcsDraw();
  try { await W.post(W.sv("/device/rules"), { pc: "*", rules }); Dvc.rules = null; Dvc.loading = false; say("Rules saved. PCs apply them within a few minutes."); dvcLoad(); }
  catch (e) { sayErr(e); Dvc.busy = false; pcsDraw(); }
}

function dvcCommandsCard() {
  const busy = Dvc.busy;
  const btn = (label, fk, fn, cls) => h("button", { type: "button", class: cx("wbtn", cls), "data-fk": fk, disabled: busy, onclick: fn }, label);
  return h("div", { class: "card", id: "dvc-cmds", style: { marginBottom: "14px" } },
    h("div", { class: "ph2" }, h("h2", null, "Send to every PC")),
    h("div", { class: "blk", style: { display: "flex", gap: "8px", flexWrap: "wrap" } },
      btn("Screenshot now", "dvc-cmd-screenshot", () => dvcCommandAll("screenshot", "A screenshot was asked for on every PC.")),
      btn("Collect inventory", "dvc-cmd-inventory", () => dvcCommandAll("inventory", "Every PC was asked for its inventory.")),
      btn("Lock all PCs…", "dvc-cmd-lock", () => dvcConfirmAll("lock", "Lock every PC?", "Each PC is locked and shows the theft-lock message until you unlock it.", "Lock all"), "dng"),
      btn("Unlock all PCs", "dvc-cmd-unlock", () => dvcCommandAll("unlock", "Every PC was unlocked.")),
      btn("Message everyone…", "dvc-cmd-message", dvcMessageAll),
      btn("Shut down…", "dvc-cmd-shutdown", () => dvcPowerAll("shutdown", "Shut down every PC?", "shut down"), "dng"),
      btn("Restart…", "dvc-cmd-restart", () => dvcPowerAll("restart", "Restart every PC?", "restart"), "dng"),
      btn("Sign everyone out…", "dvc-cmd-signout", () => dvcPowerAll("signout", "Sign everyone out of every PC?", "sign the person out"), "dng")));
}
async function dvcCommandAll(kind, okMsg, text) {
  Dvc.busy = true; pcsDraw();
  try { const r = await W.post(W.sv("/device/command"), text ? { pc: "*", kind, text } : { pc: "*", kind }); say(okMsg + " (" + plural(r.sent || 0, "PC") + ")"); dvcReload(); }
  catch (e) { sayErr(e); Dvc.busy = false; pcsDraw(); }
}
async function dvcConfirmAll(kind, title, textBody, okText) {
  const yes = await confirmBox({ title, text: textBody, okText, danger: true });
  if (yes) dvcCommandAll(kind, okText + " sent.");
}
function dvcMessageAll() {
  const inp = h("textarea", { class: "in", id: "dvc-msg", rows: 3, maxlength: 300, "aria-label": "Message", placeholder: "Message to show on every PC" });
  openDialog({ title: "Message everyone", okText: "Send", body: h("div", null, h("label", { class: "lbl", for: "dvc-msg" }, "This message pops up on every PC."), inp),
    onOk: async () => { const t = inp.value.trim(); if (!t) throw new Error("Write the message first."); await dvcCommandAll("message", "Message sent to every PC.", t); } });
}
function dvcPowerAll(kind, title, verb) {
  const inp = h("input", { class: "in", id: "dvc-power-msg", maxlength: 300, "aria-label": "Message", placeholder: "Optional message shown during the countdown" });
  openDialog({ title, okText: title.replace("?", ""), okClass: "wbtn dng", body: h("div", null,
      h("p", { style: { margin: "0 0 10px" } }, "Every PC shows a one-minute countdown, then SI Remote will " + verb + ". Tell people first."),
      h("label", { class: "lbl", for: "dvc-power-msg" }, "Message (optional)"), inp),
    onOk: async () => { const t = inp.value.trim(); await dvcCommandAll(kind, title.replace("?", "") + " sent.", t || undefined); } });
}

function dvcInvDisks(inv) { const d = (inv && inv.disks) || []; return d.map((x) => (x.drive || "") + " " + (Math.round(x.freeGb) || 0) + "/" + (Math.round(x.totalGb) || 0) + " GB").join("  ·  "); }
/* 2.9: PCs that reported "Why can't I connect?" — the admin's view of the end-user diagnosis. */
function dvcDiagCard() {
  const rows = (Dvc.inv || []).filter((r) => r.diag && Array.isArray(r.diag.reasons) && r.diag.reasons.length).sort((a, b) => (b.diag.at || 0) - (a.diag.at || 0));
  if (!rows.length) return null;
  return h("div", { class: "card", id: "dvc-diag", style: { marginBottom: "14px" } },
    h("div", { class: "ph2" }, h("h2", null, "Connection problems"), h("span", { class: "muted" }, "What people saw when they pressed “Why can't I connect?”")),
    h("div", { class: "lvbody" }, rows.map((r) => h("div", { class: "r g-ddiag" },
      h("span", { class: "b", "data-l": "PC" }, r.pc || r.pcId, r.diag.by ? h("span", { class: "muted" }, "  ·  " + r.diag.by) : null),
      h("span", { "data-l": "Likely reason" }, r.diag.reasons[0], h("div", { class: "muted" }, r.diag.atYourEnd ? "At the PC's end" : "At the server's end")),
      h("span", { "data-l": "When" }, r.diag.at ? agoShort(r.diag.at) : "—")))));
}

function dvcInventoryCard() {
  const rows = Dvc.inv || [];
  const table = h("div", { class: "lvbody" }, rows.length ? rows.map((r) => { const inv = r.inventory || {};
    return h("div", { class: "r g-dinv" },
      h("span", { class: "b", "data-l": "PC" }, r.pc || r.pcId, r.status === "blocked" ? h("span", { class: "muted" }, "  ·  blocked") : null,
        r.lock ? h("span", { class: "dlock" }, "Locked · " + hideAddr(r.lock.addr || "") + (r.lock.wifi ? "  ·  " + r.lock.wifi : "")) : null),
      h("span", { "data-l": "Model", title: inv.model || "" }, inv.model || "—"),
      h("span", { "data-l": "Windows", title: inv.os || "" }, inv.os || "—"),
      h("span", { "data-l": "RAM" }, inv.ramGb ? inv.ramGb + " GB" : "—"),
      h("span", { "data-l": "Disks", title: dvcInvDisks(inv) }, dvcInvDisks(inv) || "—"),
      h("span", { "data-l": "BitLocker" }, inv.bitlocker || "—"),
      h("span", { "data-l": "Antivirus", title: inv.av || "" }, inv.av || "—"),
      h("span", { "data-l": "Screenshots" }, String(r.shots || 0)),
      h("span", { "data-l": "Updated" }, r.updated ? agoShort(r.updated) : "never"));
  }) : emptyRow("No PC has reported its inventory yet. Use “Collect inventory”, or wait for the schedule."));
  return h("div", { class: "card", id: "dvc-inv", style: { marginBottom: "14px" } },
    h("div", { class: "ph2" }, h("h2", null, "Inventory"), h("div", { class: "grow" }),
      rows.length ? h("button", { type: "button", class: "wbtn", "data-fk": "dvc-inv-csv", onclick: dvcInvCsv }, "Export CSV") : null),
    h("div", { class: "lvh g-dinv" }, h("span", null, "PC"), h("span", null, "Model"), h("span", null, "Windows"), h("span", null, "RAM"), h("span", null, "Disks free"), h("span", null, "BitLocker"), h("span", null, "Antivirus"), h("span", null, "Shots"), h("span", null, "Updated")),
    table);
}
function dvcInvCsv() {
  const rows = Dvc.inv || [];
  const cell = (x) => { const v = String(x == null ? "" : x); return /[",\n]/.test(v) ? '"' + v.replace(/"/g, '""') + '"' : v; };
  const lines = ["PC,Windows user,Model,Windows,RAM GB,Disks,BitLocker,Antivirus,Last user,Serial,Lock address,Lock Wi-Fi,Screenshots,Updated"];
  for (const r of rows) { const i = r.inventory || {};
    lines.push([r.pc || r.pcId, r.user || "", i.model || "", i.os || "", i.ramGb || "", dvcInvDisks(i), i.bitlocker || "", i.av || "", i.lastUser || "", i.serial || "", r.lock ? r.lock.addr || "" : "", r.lock ? r.lock.wifi || "" : "", r.shots || 0, r.updated ? new Date(r.updated).toISOString() : ""].map(cell).join(",")); }
  saveFile("siremote-inventory.csv", lines.join("\r\n") + "\r\n");
  say("Saved siremote-inventory.csv.");
}

function dvcPendingCard() {
  const rows = Dvc.cmds || [];
  const kindText = { shutdown: "Shut down", restart: "Restart", signout: "Sign out", lock: "Lock", unlock: "Unlock", screenshot: "Screenshot", inventory: "Inventory", message: "Message", wipe: "Forget saved sign-ins" };
  return h("div", { class: "card", id: "dvc-pending", style: { marginBottom: "14px" } },
    h("div", { class: "ph2" }, h("h2", null, "Command history"), pill(rows.filter((c) => !c.acked).length + " waiting", rows.some((c) => !c.acked) ? "amb" : "gry"),
      h("span", { class: "muted" }, "the last 7 days")),
    h("div", { class: "lvh g-dcmd" }, h("span", null, "PC"), h("span", null, "Command"), h("span", null, "Sent"), h("span", null, "By")),
    h("div", { class: "lvbody" }, rows.length ? rows.slice(0, 50).map((c) => h("div", { class: "r g-dcmd" },
      h("span", { class: "b", "data-l": "PC" }, c.alias || c.pc || c.pcId),
      h("span", { "data-l": "Command" }, kindText[c.kind] || c.kind, " ", c.acked === true ? pill("Done", "grn") : pill("Waiting", "amb"), c.text ? h("span", { class: "muted" }, "  ·  " + c.text) : null),
      h("span", { "data-l": "Sent" }, fmtWhen(c.created)),
      h("span", { "data-l": "By", class: "muted" }, c.by || "—"))) : emptyRow("No command in the last 7 days. A PC runs a command within a few minutes and it shows as Done here.")));
}

/** 2.9: a PC's alias, the friendly name shown instead of its Windows name (empty = none). Both roles. */
async function pcsAlias(p) {
  if (!p) return;
  const inp = h("input", { class: "in", maxlength: 60, value: p.alias || "", placeholder: "e.g. Accounts desk", "aria-label": "Alias" });
  openDialog({ title: "Alias for " + p.pc, okText: "Save", enterOk: true,
    body: h("div", null, h("label", { class: "lbl" }, "Alias"), inp, h("p", { class: "note", style: { margin: "8px 0 0" } }, "Shown instead of the PC's Windows name. Leave it empty to show the Windows name again.")),
    onOk: async () => { const r = await W.post(W.sv("/pc/" + p.id + "/alias"), { alias: inp.value.trim() }); p.alias = r.alias || null; say(r.alias ? p.pc + " is now shown as " + r.alias + "." : p.pc + " has no alias now."); await reloadDetail().catch(() => null); if (pcsAlive()) pcsDraw(); } });
}

/** 2.9: PC options — what every PC of this server may do (moved here from Details: it is about the PCs). Both roles. */
function pcsOptionsDialog() {
  const s = (S.d && S.d.server) || {};
  let allow = s.allowRemember !== false;
  openDialog({ title: "PC options", okText: "Save", noOk: false,
    body: h("div", null,
      h("div", { class: "dtt" }, h("span", { id: "d-rem-l" }, "Let people save their Windows password on their PC"), swb(allow, "Let people save their Windows password on their PC", (v) => { allow = v; })),
      h("p", { class: "note", style: { margin: "6px 0 0" } }, "When this is on, a PC can keep the person's Windows password (protected by their own Windows sign-in) so they are not asked every time. Switch it off and every PC forgets it at its next check-in.")),
    onOk: async () => {
      if (allow === (s.allowRemember !== false)) return;
      try { await W.post(W.sv("/pc-options"), { allowRemember: !!allow }); }
      catch (e) { throw e && (e.status === 404 || e.status === 409) ? new Error(UPDATE19_TEXT) : e; }
      if (S.d && S.d.server) S.d.server.allowRemember = !!allow;
      say(allow ? "People can now save their Windows password on their PC." : "PCs will forget saved Windows passwords at their next check-in.");
    } });
}

/* 2.6 (DEVICE): the screenshots a server kept (through the relay as small base64 thumbnails; the full picture is fetched when opened). */
const dvcToday = () => { const d = new Date(); return d.getFullYear() + "-" + String(d.getMonth() + 1).padStart(2, "0") + "-" + String(d.getDate()).padStart(2, "0"); };
const dvcDateCompact = (iso) => String(iso || "").replace(/-/g, "");
function dvcGalleryCard() {
  const date = Dvc.shotsDate || dvcToday();
  const shots = Dvc.shots;
  const grid = Dvc.loadingShots ? skel(2)
    : Dvc.shotsErr ? h("p", { class: "t-bad", style: { margin: "0" } }, sentence26(Dvc.shotsErr))
      : shots === null ? h("p", { class: "muted", style: { margin: "0" } }, "Choose a date and load the screenshots this server kept.")
        : shots.length ? h("div", { class: "dvcgrid", style: { display: "flex", flexWrap: "wrap", gap: "10px" } }, shots.map((sh) => h("button", { type: "button", class: "dvcshot", title: (sh.pc || "") + "  " + fmtWhen(sh.at), style: { display: "block", padding: "0", border: "none", background: "none", cursor: "pointer" }, onclick: () => dvcOpenShot(sh) },
          h("img", { src: "data:image/jpeg;base64," + (sh.thumb || ""), alt: "Screenshot of " + (sh.pc || "a PC"), loading: "lazy", style: { width: "160px", height: "100px", objectFit: "cover", border: "1px solid var(--line, #d2d2ce)", borderRadius: "4px" } }),
          h("div", { class: "muted", style: { fontSize: "11px", maxWidth: "160px", overflow: "hidden", textOverflow: "ellipsis", whiteSpace: "nowrap" } }, (sh.pc || "") + "  ·  " + fmtTime(sh.at)))))
          : emptyRow("No screenshots for that day.");
  return h("div", { class: "card", id: "dvc-gallery", style: { marginBottom: "14px" } },
    h("div", { class: "ph2" }, h("h2", null, "Screenshots"), h("span", { class: "muted" }, "Kept on the server for 30 days")),
    h("div", { class: "blk", style: { display: "flex", gap: "8px", alignItems: "center", flexWrap: "wrap" } },
      h("label", { class: "lbl", for: "dvc-date", style: { margin: "0" } }, "Day"),
      h("input", { class: "in dvc-date", id: "dvc-date", type: "date", value: date, max: dvcToday(), "data-fk": "dvc-date", onchange: (e) => { Dvc.shotsDate = e.target.value; } }),
      h("button", { type: "button", class: "wbtn", id: "dvc-shots-load", "data-fk": "dvc-shots-load", disabled: Dvc.loadingShots, onclick: () => dvcLoadShots($("#dvc-date") ? $("#dvc-date").value : date) }, "Load")),
    h("div", { class: "blk", style: { paddingTop: "0" } }, grid));
}
function dvcLoadShots(date) {
  const sub = S.sub; Dvc.shotsDate = date; Dvc.loadingShots = true; Dvc.shotsErr = null; pcsDraw();
  W.get(W.sv("/device/shots") + qs({ date: dvcDateCompact(date) })).then((r) => { if (S.sub === sub) { Dvc.shots = (r && r.shots) || []; Dvc.shotsErr = null; } })
    .catch((e) => { if (S.sub === sub) { Dvc.shots = []; Dvc.shotsErr = e; } })
    .then(() => { if (S.sub === sub) { Dvc.loadingShots = false; if (pcsAlive()) pcsDraw(); } });
}
/** Opens one screenshot full size: the full picture is fetched as base64 and shown in a new tab. */
async function dvcOpenShot(sh) {
  try {
    const r = await W.get(W.sv("/device/shot") + qs({ pc: sh.pc, date: sh.date, name: sh.name }));
    const b64 = (r && r.jpeg) || sh.thumb; if (!b64) { say("That screenshot could not be opened.", "err"); return; }
    const bytes = Uint8Array.from(atob(b64), (c) => c.charCodeAt(0));
    const url = URL.createObjectURL(new Blob([bytes], { type: "image/jpeg" }));
    const w = window.open(url, "_blank", "noopener"); if (!w) saveFile((sh.pc || "screenshot") + "-" + (sh.name || "shot.jpg"), bytes, "image/jpeg");
    setTimeout(() => URL.revokeObjectURL(url), 60000);
  } catch (e) { sayErr(e); }
}

/** 2.6 (DEVICE): sends one device command to each of the selected PCs (power commands confirm first). */
async function pcsDeviceCmd(list, kind) {
  if (!list.length) { say("Select one or more PCs first.", "err"); return; }
  const names = pcsName(list);
  if (kind === "shutdown" || kind === "restart" || kind === "signout" || kind === "lock" || kind === "wipe") {
    const verb = { shutdown: "shut down", restart: "restart", signout: "sign everyone out of", lock: "lock", wipe: "forget the saved sign-ins on" }[kind];
    const text = kind === "lock" ? "The PC is locked and shows the theft-lock message until you unlock it."
      : kind === "wipe" ? "Every Windows password saved on the PC is removed; people are asked for it again. Files, programs and the PC's set-up are not touched."
        : "The PC shows a one-minute countdown, then SI Remote will " + verb + ". Tell people first.";
    const yes = await confirmBox({ title: verb.charAt(0).toUpperCase() + verb.slice(1) + " " + names + "?", text, okText: "Yes", danger: true });
    if (!yes) return;
  }
  Pcs.busy = true; pcsDraw();
  try {
    for (const p of list) await W.post(W.sv("/device/command"), { pc: p.id, kind });
    const word = { screenshot: "A screenshot was asked for on", lock: "Locked", unlock: "Unlocked", inventory: "Asked for the inventory of", signout: "Signing out", restart: "Restarting", shutdown: "Shutting down", wipe: "Forgetting the saved sign-ins on" }[kind] || "Sent to";
    say(word + " " + names + ".");
  } catch (e) { sayErr(e); }
  finally { Pcs.busy = false; Pcs.sel.clear(); pcsDraw(); }
}
