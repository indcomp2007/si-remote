/* ───────────────────────── small interface parts ───────────────────────── */
const pill = (t, c) => h("span", { class: "pill " + (c || "gry") }, t);

/** An on/off switch that is a real button (role "switch"). */
function swb(on, label, onChange, opts) {
  const o = opts || {};
  const b = h("button", { type: "button", class: "swb" + (on ? " on" : ""), role: "switch", "aria-checked": !!on, "aria-label": label, disabled: o.disabled,
    onclick: () => {
      if (b.disabled) return;
      const nv = !b.classList.contains("on");
      b.classList.toggle("on", nv); b.setAttribute("aria-checked", String(nv));
      onChange(nv);
    } }, h("span", { class: "knob" }));
  return b;
}
/** The look of a switch without being one (used inside a button that is the switch). */
const swLook = (on) => h("span", { class: "sw" + (on ? " on" : "") }, h("span", { class: "knob" }));

function selectEl(options, value, onChange, attrs) {
  const sel = h("select", Object.assign({ class: "sel2" }, attrs || {}),
    options.map(([v, t]) => h("option", { value: String(v), selected: String(v) === String(value) }, t)));
  if (onChange) sel.addEventListener("change", () => onChange(sel.value));
  return sel;
}

/** A row of exclusive buttons; `pick(value)` is called when one is chosen. */
function segEl(options, value, pick, label) {
  const wrap = h("div", { class: "seg", role: "group", "aria-label": label || null });
  const draw = (cur) => mount(wrap, options.map(([v, t, n]) => h("button", { type: "button", class: "segb" + (v === cur ? " on" : ""), "aria-pressed": v === cur,
    onclick: () => { if (v === cur) return; pick(v); draw(v); } }, t, n !== undefined ? h("span", null, n) : null)));
  draw(value);
  wrap.setValue = draw;
  return wrap;
}

const skel = (n) => h("div", { "aria-busy": "true" }, Array.from({ length: n || 3 }, (_, i) => h("div", { class: "skel", style: { width: (60 + ((i * 17) % 35)) + "%" } })));
const emptyRow = (t) => h("div", { class: "empty" }, t);

function errCard(err, retry, extra) {
  return h("div", { class: "errc", role: "alert" },
    h("b", null, "This could not be loaded"), errText(err),
    retry ? h("div", null, h("button", { type: "button", class: "wbtn", onclick: retry }, "Try again")) : null, extra || null);
}
function infoCard(title, body, button) {
  return h("div", { class: "errc info" }, h("b", null, title), body, button ? h("div", null, button) : null);
}
const UPDATE_TEXT = "This server needs the SI Remote 1.6 update. Run SI Remote Server on it and choose Update.";
const needsUpdateCard = () => infoCard("This server needs an update", UPDATE_TEXT);

/** The card for a failed load; a server that is too old for the request gets the update card instead. */
const failCard = (e, retry) => (e && e.status === 409 ? needsUpdateCard() : errCard(e, retry));

/** A check box with its text (label), optionally with a second grey line. */
function chkRow(checked, label, onChange, opts) {
  const o = opts || {};
  const inp = h("input", { type: "checkbox", checked: !!checked, disabled: !!o.disabled, "data-fk": o.fk || null, onchange: () => onChange(inp.checked) });
  return h("label", { class: cx("chk", o.tight && "tight") }, inp, h("span", null, label, o.sub ? h("span", { class: "muted", style: { display: "block" } }, o.sub) : null));
}

/** Redraws part of a page without losing the keyboard position: controls carry data-fk keys. */
function keepFocus(container, redraw) {
  const a = document.activeElement;
  const key = a && container.contains(a) ? a.getAttribute("data-fk") : null;
  let s0 = null, s1 = null;
  if (key && (a.tagName === "INPUT" || a.tagName === "TEXTAREA")) { try { s0 = a.selectionStart; s1 = a.selectionEnd; } catch { /* this kind of box has no caret */ } }
  redraw();
  if (key) {
    const el = container.querySelector('[data-fk="' + String(key).replace(/"/g, '\\"') + '"]');
    if (el) { try { el.focus(); if (s0 !== null && s1 !== null && el.setSelectionRange) el.setSelectionRange(s0, s1); } catch { /* hidden, or no caret */ } }
  }
}

const kvr = (k, v) => h("div", { class: "kvr" }, h("span", { class: "kk" }, k), h("span", null, v));

function sectionCard(title, subtitle, body, right) {
  return h("div", { class: "card mb" }, h("div", { class: "ph2" }, h("h2", null, title), subtitle ? h("span", { class: "muted" }, subtitle) : null, h("div", { class: "grow" }), right || null), body);
}

/* ───────────────────────── pop-up menus (the Actions button) ───────────────────────── */
const pop = { close: null, owner: null };
function closePop() { if (pop.close) { const c = pop.close; pop.close = null; pop.owner = null; c(); } }
document.addEventListener("click", (e) => { if (pop.close && !(e.target.closest && e.target.closest("[data-pop]"))) closePop(); }, true);
document.addEventListener("keydown", (e) => { if (e.key === "Escape" && pop.close) { e.preventDefault(); const o = pop.owner; closePop(); if (o && o.focus) o.focus(); } });
/** A side panel opens: the keyboard moves into it. The returned function puts the keyboard back where it was. */
function drawerFocus(dr) {
  const prev = document.activeElement;
  const x = dr.querySelector(".xbtn"); if (x) { try { x.focus(); } catch { /* hidden */ } }
  return () => { if (prev && prev.focus && document.contains(prev)) { try { prev.focus(); } catch { /* gone */ } } };
}
/** Side panels: Escape closes the open one unless a menu or a dialog is open (they handle Escape first). */
document.addEventListener("keydown", (e) => {
  if (e.key !== "Escape" || e.defaultPrevented || dialogs.open || pop.close) return;
  const x = document.querySelector(".drawer .xbtn"); if (x) x.click();
});

/** Shows a menu node under `parent`; it closes on an outside click or Escape. Clicks inside `owner` or the node do not close it. */
function showPop(owner, parent, node, onClose) {
  closePop();
  node.setAttribute("data-pop", "1");
  parent.appendChild(node);
  pop.owner = owner;
  pop.close = () => { node.remove(); if (onClose) onClose(); };
}

/** items: [{ title, desc, run }]. Returns the element to place in a table cell. */
function actionsMenu(label, items, ownerKey) {
  const wrap = h("span", { class: "rel", "data-pop": "1", style: { overflow: "visible", textAlign: "right" } });
  const btn = h("button", { type: "button", class: "wbtn", "aria-haspopup": "menu", "aria-expanded": "false", style: { display: "inline-flex", alignItems: "center", gap: "6px" },
    onclick: (e) => {
      e.stopPropagation();
      if (pop.owner === btn) { closePop(); return; }
      closePop();
      const menu = h("div", { class: "pop", role: "menu", "aria-label": label },
        items.map((it) => h("button", { type: "button", role: "menuitem", class: "mi", onclick: (e) => { e.stopPropagation(); closePop(); it.run(); } }, h("span", { class: "mi-t" }, it.title), it.desc ? h("span", { class: "mi-d" }, it.desc) : null)));
      wrap.appendChild(menu);
      const r = btn.getBoundingClientRect();
      if (window.innerHeight - r.bottom < 220) menu.classList.add("up");
      btn.setAttribute("aria-expanded", "true");
      pop.owner = btn; pop.key = ownerKey || "";
      pop.close = () => { menu.remove(); btn.setAttribute("aria-expanded", "false"); };
      const first = menu.querySelector("button"); if (first) first.focus();
    } }, h("span", null, "Actions"), icon("chev", 12, "currentColor", 2.4));
  wrap.appendChild(btn);
  return wrap;
}

/* ───────────────────────── dialogs ───────────────────────── */
const dialogs = { open: 0, stack: [] };
const FOCUSABLE = 'button:not([disabled]),input:not([disabled]),select:not([disabled]),textarea:not([disabled]),a[href],[tabindex]:not([tabindex="-1"])';

/**
 * opts: { title, body (Node), okText, okClass, cancelText, noCancel, wide, onOk(handle) → false keeps it open, onClose(result) }
 * The handle: { close(result), error(text), busy(bool), ok (the OK button), body, el }
 */
function openDialog(opts) {
  const prev = document.activeElement;
  const errBox = h("div", { class: "hint2 bad", role: "alert", hidden: true, style: { margin: "12px 0 0" } });
  const okBtn = opts.noOk ? null : h("button", { type: "button", class: opts.okClass || "wbtn pri", onclick: run }, opts.okText || "OK");
  const cancelBtn = opts.noCancel ? null : h("button", { type: "button", class: "wbtn", onclick: () => close(false) }, opts.cancelText || "Cancel");
  const extraBtns = (opts.extra || []).map((x) => h("button", { type: "button", class: x.cls || "wbtn",
    onclick: async () => {
      if (working) return;
      handle.error(""); handle.busy(true);
      try { const r = x.run ? await x.run(handle) : undefined; handle.busy(false); if (r !== false) close(x.result || "extra"); }
      catch (e) { handle.busy(false); if (!(e && e.name === "AbortError")) handle.error(errText(e)); }
    } }, x.text));
  const xBtn = h("button", { type: "button", class: "xbtn", "aria-label": "Close", onclick: () => close(false) }, icon("close"));
  const bodyWrap = h("div", { class: "dbb" }, opts.body, errBox);
  const box = h("div", { class: "dbox" + (opts.wide ? " wide" : ""), role: "dialog", "aria-modal": "true", "aria-label": opts.title, tabindex: "-1" },
    h("div", { class: "dbh" }, h("h3", null, opts.title), xBtn), bodyWrap, h("div", { class: "dbf" }, extraBtns, cancelBtn, okBtn));
  const ov = h("div", { class: "ov" }, box);
  let working = false, closed = false;
  const handle = {
    el: box, ok: okBtn, body: bodyWrap,
    error(t) { errBox.textContent = t || ""; errBox.hidden = !t; },
    busy(b) { working = b; if (okBtn) okBtn.disabled = b || okBtn.dataset.off === "1"; if (cancelBtn) cancelBtn.disabled = b; extraBtns.forEach((x) => { x.disabled = b; }); xBtn.disabled = b; },
    enable(on) { if (okBtn) { okBtn.dataset.off = on ? "0" : "1"; okBtn.disabled = !on || working; } },
    setOk(t, cls) { if (okBtn) { okBtn.textContent = t; if (cls) okBtn.className = cls; } },
    close,
    isOpen: () => !closed,
  };
  async function run() {
    if (working || (okBtn && okBtn.disabled)) return;
    handle.error(""); handle.busy(true);
    try {
      const r = opts.onOk ? await opts.onOk(handle) : true;
      handle.busy(false);
      if (r !== false) close(true);
    } catch (e) {
      handle.busy(false);
      if (!(e && e.name === "AbortError")) handle.error(errText(e));
    }
  }
  function close(result) {
    if (closed || (working && !result)) return;
    closed = true; ov.remove();
    dialogs.open = Math.max(0, dialogs.open - 1);
    dialogs.stack = dialogs.stack.filter((x) => x !== handle);
    if (prev && prev.focus && document.contains(prev)) { try { prev.focus(); } catch { /* gone */ } }
    if (opts.onClose) opts.onClose(result);
  }
  ov.addEventListener("keydown", (e) => {
    if (e.key === "Escape") { e.stopPropagation(); if (!working) close(false); return; }
    if (e.key === "Enter" && opts.enterOk && e.target.tagName === "INPUT") { e.preventDefault(); run(); return; }
    if (e.key !== "Tab") return;
    const f = $$(FOCUSABLE, box).filter((x) => x.offsetParent !== null);
    if (!f.length) return;
    const first = f[0], last = f[f.length - 1];
    if (e.shiftKey && document.activeElement === first) { e.preventDefault(); last.focus(); }
    else if (!e.shiftKey && document.activeElement === last) { e.preventDefault(); first.focus(); }
  });
  document.body.appendChild(ov);
  dialogs.open++; dialogs.stack.push(handle);
  const focusTarget = (opts.focus && $(opts.focus, box)) || $("textarea,input:not([type=checkbox]),select", bodyWrap) || okBtn || box;
  setTimeout(() => { try { focusTarget.focus(); } catch { /* hidden */ } }, 0);
  return handle;
}

/** Yes/no question. Resolves true when the person agreed. */
function confirmBox(opts) {
  return new Promise((res) => {
    openDialog({
      title: opts.title, okText: opts.okText || "OK", okClass: opts.danger ? "wbtn dng" : "wbtn pri", cancelText: opts.cancelText || "Cancel",
      body: h("div", null, [].concat(opts.text || []).map((t, i) => h("p", { style: { margin: i ? "10px 0 0" : "0" } }, t))),
      onClose: (r) => res(!!r),
    });
  });
}

/** One line of text asked for. Resolves with the text, or null. */
function askText(opts) {
  return new Promise((res) => {
    const inp = h("input", { class: "in", value: opts.value || "", maxlength: opts.max || 80, "aria-label": opts.label });
    let value = null;
    openDialog({
      title: opts.title, okText: opts.okText || "OK", enterOk: true,
      body: h("div", null, h("label", { class: "lbl" }, opts.label), inp),
      onOk: () => { const v = inp.value.trim(); if (!v) throw new Error("Enter a name."); value = v; },
      onClose: (r) => res(r ? value : null),
    });
  });
}
