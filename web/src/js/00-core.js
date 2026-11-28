"use strict";
/* SI Remote 1.6 admin window: one page for the browser console, the Windows program and the phone app.
   Page text comes from the cloud service and from each server's monitor; it is only ever put on the page as text. */

/* ───────────────────────── how this page was opened ───────────────────────── */
const META = (n) => { const m = document.querySelector('meta[name="' + n + '"]'); return m ? (m.getAttribute("content") || "") : ""; };
const MODE = (() => { const m = META("sir-mode"); return m === "portal" || m === "own" || m === "local" ? m : "console"; })();
const BASE = (() => { const b = META("sir-api"); return /^\/[A-Za-z0-9/_-]*$/.test(b) ? b : ""; })();
const VERSION = META("sir-version");
const MULTI = MODE === "console" || MODE === "portal";      // many servers, cloud-service pages (PCs, client key, admins, activity)
/** A server name as the page may be locked to it (also what window.__sirOnly and /me.only must look like). */
const ONLY_RE = /^[A-Za-z0-9_-]{1,64}$/;
/**
 * The page can be locked to one server: no server list, no other servers, no console pages. Two sources, both checked the same way:
 *  - the Windows program's "SI Remote Admin - <server>" shortcut sets window.__sirOnly before the page starts;
 *  - 2.4: the cloud service says so in /me (`only`) for a device paired with a code made for one server (the service itself answers that
 *    device for that server alone; the page follows). lockTo() applies it right after /me, before anything is drawn.
 */
let ONLY = (() => { try { const v = window.__sirOnly; return typeof v === "string" && ONLY_RE.test(v) ? v : ""; } catch { return ""; } })();
/** 2.8: SI Remote Local Admin (the program for a client's own admins) sets window.__sirApp = "local" before the page starts: its own name and colour. */
const APP_LOCAL = (() => { try { return window.__sirApp === "local"; } catch { return false; } })();
if (APP_LOCAL) { try { document.documentElement.classList.add("lapp"); } catch { /* no document yet */ } }
function lockTo(sub) { if (!ONLY && typeof sub === "string" && ONLY_RE.test(sub)) ONLY = sub; return ONLY; }
const LOC = "en-IN";
/** 2.4: the company logo (src/assets/solution-infotech.png) as a data URL; web/build.mjs fills it in from the file right after this script file. */
let LOGO_PNG = "";

/* ───────────────────────── small helpers ───────────────────────── */
const $ = (s, r) => (r || document).querySelector(s);
const $$ = (s, r) => Array.from((r || document).querySelectorAll(s));
const sleep = (ms) => new Promise((res) => setTimeout(res, ms));
const pad2 = (n) => String(n).padStart(2, "0");
const cx = (...a) => a.filter(Boolean).join(" ");
const isObj = (v) => v !== null && typeof v === "object" && !Array.isArray(v);
const clone = (v) => (v === undefined ? undefined : JSON.parse(JSON.stringify(v)));
const same = (a, b) => JSON.stringify(a) === JSON.stringify(b);

/** Builds one element. Strings and numbers become text; nothing is parsed as markup except `html`, which is for fixed icon strings only. */
function h(tag, props, ...kids) {
  const el = document.createElement(tag);
  if (tag === "th" && !(props && props.scope)) el.setAttribute("scope", "col");     // every header cell here heads a column: screen readers need to be told
  if (props) {
    for (const k in props) {
      const v = props[k];
      if (k.startsWith("aria-")) { if (v !== undefined && v !== null) el.setAttribute(k, String(v)); continue; }
      if (v === undefined || v === null || v === false) continue;
      if (k === "class") el.className = v;
      else if (k === "style") { if (typeof v === "string") el.style.cssText = v; else Object.assign(el.style, v); }
      else if (k === "html") el.innerHTML = v;
      else if (k.length > 2 && k.charCodeAt(0) === 111 && k.charCodeAt(1) === 110) el.addEventListener(k.slice(2).toLowerCase(), v);
      else if (k === "value" || k === "checked" || k === "disabled" || k === "selected" || k === "readOnly" || k === "indeterminate" || k === "hidden") el[k] = v;
      else el.setAttribute(k, v === true ? "" : String(v));
    }
  }
  append(el, kids);
  return el;
}
function append(el, kids) {
  for (const k of kids) {
    if (k === null || k === undefined || k === false || k === true) continue;
    if (Array.isArray(k)) append(el, k);
    else if (k instanceof Node) el.appendChild(k);
    else el.appendChild(document.createTextNode(String(k)));
  }
  return el;
}
function mount(el, ...kids) { while (el.firstChild) el.removeChild(el.firstChild); return append(el, kids); }
function text(t) { return document.createTextNode(String(t)); }

/* fixed icons (24×24 outline, same as the design boards) */
const ICONS = {
  close: '<path d="M6 6l12 12 M18 6L6 18"/>',
  check: '<path d="M5 12.5l4.5 4.5L19 7.5"/>',
  search: '<path d="M11 4a7 7 0 1 0 0 14a7 7 0 0 0 0-14z M20 20l-4-4"/>',
  chev: '<path d="M6 9l6 6 6-6"/>',
  lock: '<path d="M6 11h12v9H6z M8 11V8a4 4 0 0 1 8 0v3"/>',
  shieldBad: '<path d="M12 3l8 3v6c0 5-3.5 8-8 9c-4.5-1-8-4-8-9V6z"/><path d="M12 8v5 M12 16h.01"/>',
  shieldOk: '<path d="M12 3l8 3v6c0 5-3.5 8-8 9c-4.5-1-8-4-8-9V6z"/><path d="M8.5 12l2.5 2.5 4.5-5"/>',
  clock: '<circle cx="12" cy="12" r="9"/><path d="M12 7v5l3 2"/>',
  eye: '<path d="M2 12s4-7 10-7s10 7 10 7s-4 7-10 7S2 12 2 12z"/><circle cx="12" cy="12" r="3"/>',
  restart: '<path d="M20 12a8 8 0 1 1-2.4-5.7 M20 4v5h-5"/>',
  emerg: '<circle cx="12" cy="12" r="9"/><circle cx="12" cy="12" r="3.5"/><path d="M5.6 5.6l3.9 3.9 M14.5 14.5l3.9 3.9 M18.4 5.6l-3.9 3.9 M9.5 14.5l-3.9 3.9"/>',
  pc: '<path d="M3 5h18v11H3z M9 20h6 M12 16v4"/>',
  server: '<path d="M4 4h16v6H4z M4 14h16v6H4z M8 7h.01 M8 17h.01"/>',
  router: '<path d="M4 14h16v6H4z M7 14V8 M17 14V8 M8 17h.01 M12 17h.01"/>',
  printer: '<path d="M7 9V3h10v6 M7 17H4v-7h16v7h-3 M7 14h10v7H7z"/>',
  camera: '<path d="M3 7h13v10H3z M16 11l5-3v8l-5-3z"/>',
  phone: '<path d="M8 2h8v20H8z M11 19h2"/>',
  unknown: '<path d="M12 3a9 9 0 1 0 0 18a9 9 0 0 0 0-18z M9.5 9.5a2.5 2.5 0 1 1 4 2c-.8.6-1.5 1-1.5 2 M12 17h.01"/>',
  folder: '<path d="M3 6h6l2 2h10v11H3z"/>',
  up: '<path d="M12 19V5 M6 11l6-6 6 6"/>',
  more: '<circle cx="5" cy="12" r="1.2"/><circle cx="12" cy="12" r="1.2"/><circle cx="19" cy="12" r="1.2"/>',   // 2.6: the "…" of a client's header
};
function icon(name, size, color, sw) {
  const s = size || 16;
  return h("span", { class: "ic", "aria-hidden": "true", style: { display: "inline-flex", flex: "none" },
    html: '<svg width="' + s + '" height="' + s + '" viewBox="0 0 24 24" fill="none" stroke="' + (color || "currentColor") + '" stroke-width="' + (sw || 2) +
      '" stroke-linecap="round" stroke-linejoin="round">' + (ICONS[name] || "") + "</svg>" });
}

/* ───────────────────────── formatting ───────────────────────── */
const ms = (t) => (t === null || t === undefined || t === "" ? 0 : typeof t === "number" ? t : Date.parse(t) || 0);
const fmtTime = (t) => (ms(t) ? new Date(ms(t)).toLocaleTimeString(LOC, { hour: "2-digit", minute: "2-digit", hour12: true }) : "—");
const fmtDT = (t) => (ms(t) ? new Date(ms(t)).toLocaleString(LOC, { day: "numeric", month: "short", hour: "2-digit", minute: "2-digit", hour12: true }) : "—");
const fmtDate = (t) => (ms(t) ? new Date(ms(t)).toLocaleDateString(LOC, { day: "2-digit", month: "short", year: "numeric" }) : "—");
const isToday = (t) => { const d = new Date(ms(t)), n = new Date(); return d.getFullYear() === n.getFullYear() && d.getMonth() === n.getMonth() && d.getDate() === n.getDate(); };
const fmtWhen = (t) => (!ms(t) ? "—" : isToday(t) ? "Today, " + fmtTime(t) : new Date(ms(t)).getFullYear() === new Date().getFullYear() ? fmtDT(t) : fmtDate(t) + ", " + fmtTime(t));
function ago(t) {
  const v = ms(t); if (!v) return "never";
  const m = (Date.now() - v) / 60000;
  if (m < 1) return "just now";
  if (m < 60) return Math.round(m) + (Math.round(m) === 1 ? " minute ago" : " minutes ago");
  if (m < 1440) return Math.round(m / 60) + (Math.round(m / 60) === 1 ? " hour ago" : " hours ago");
  const d = Math.round(m / 1440); return d === 1 ? "yesterday" : d + " days ago";
}
const agoShort = (t) => { const v = ms(t); if (!v) return "never"; const m = (Date.now() - v) / 60000; return m < 1 ? "just now" : m < 60 ? Math.round(m) + " min ago" : m < 1440 ? Math.round(m / 60) + " h ago" : Math.round(m / 1440) + " days ago"; };
const num = (n) => Number(n || 0).toLocaleString(LOC);
const pct0 = (v) => Math.round(Number(v) || 0) + "%";
const pct1 = (v) => (Math.round((Number(v) || 0) * 10) / 10).toFixed(1) + "%";
const fmtMem = (mb) => (mb >= 1024 ? (mb / 1024).toFixed(1) + " GB" : Math.round(mb || 0) + " MB");
const fmtIdle = (m) => (!m || m < 1 ? "—" : m < 60 ? Math.round(m) + " min" : (m / 60).toFixed(1) + " h");
const plural = (n, one, many) => n + " " + (n === 1 ? one : many || one + "s");
function clock12(hhmm) { const m = /^(\d{1,2}):(\d{2})$/.exec(hhmm || ""); if (!m) return hhmm || ""; let hr = +m[1]; const ap = hr >= 12 ? "pm" : "am"; hr = hr % 12 || 12; return pad2(hr) + ":" + m[2] + " " + ap; }
const DAY_NAMES = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];
const DAY_LONG = ["Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday"];
const ipKey = (ip) => { const p = String(ip || "").split("."); return p.length === 4 ? p.reduce((a, x) => a * 256 + (+x || 0), 0) : Infinity; };
const initialOf = (s) => (String(s || "?").trim().charAt(0) || "?").toUpperCase();
const shortName = (n) => String(n || "").replace(/^.*\\/, "");
/** "TALLY-PC.office.local" and "tally-pc" are the same PC; Windows keeps the first 15 letters of a name. */
const pcKey = (n) => String(n || "").split(".")[0].trim().toUpperCase().slice(0, 15);
function versionLess(v, min) {
  const a = String(v || "").split(".").map((x) => parseInt(x, 10) || 0), b = String(min).split(".").map((x) => parseInt(x, 10) || 0);
  for (let i = 0; i < Math.max(a.length, b.length); i++) { const x = a[i] || 0, y = b[i] || 0; if (x !== y) return x < y; }
  return false;
}

/* ───────────────────────── storage that may be missing ───────────────────────── */
const store = {
  get(k) { try { return window.localStorage.getItem("sir." + k); } catch { return null; } },
  set(k, v) { try { window.localStorage.setItem("sir." + k, v); } catch { /* private window */ } },
};

/* ───────────────────────── the message line at the bottom ───────────────────────── */
let msgTimer = 0;
function say(t, kind) {
  const el = document.getElementById("msg"); if (!el) return;
  el.textContent = t || "";
  el.className = "msg" + (kind === "err" ? " err" : "");
  clearTimeout(msgTimer);
  if (t) msgTimer = setTimeout(() => say(""), kind === "err" ? 40000 : 15000);
}
const errText = (e) => (e && e.message) || String(e || "Something went wrong.");
const sayErr = (e) => { if (e && e.name === "AbortError") return; say(errText(e), "err"); };

/* ───────────────────────── talking to the app that shows this page ───────────────────────── */
function hostPost(type) {
  try { if (window.chrome && window.chrome.webview && window.chrome.webview.postMessage) window.chrome.webview.postMessage({ type }); } catch { /* not in the Windows program */ }
  try { if (window.SIRemoteHost && window.SIRemoteHost.postMessage) window.SIRemoteHost.postMessage(type); } catch { /* not in the phone app */ }
}
/** 4.7: a message with data for the app that shows this page (the Windows program: an object; the phone app: JSON text). */
function hostPostData(obj) {
  try { if (window.chrome && window.chrome.webview && window.chrome.webview.postMessage) { window.chrome.webview.postMessage(obj); return; } } catch { /* not in the Windows program */ }
  try { if (window.SIRemoteHost && window.SIRemoteHost.postMessage) window.SIRemoteHost.postMessage(JSON.stringify(obj)); } catch { /* not in the phone app */ }
}
const inHost = () => !!((window.chrome && window.chrome.webview) || window.SIRemoteHost);

/* ───────────────────────── files and clipboard ───────────────────────── */
function saveFile(name, content, type) {
  if (!type && !/\.csv$/i.test(name)) name += ".csv";      // the Windows program only accepts .csv downloads
  const blob = new Blob([content], { type: type || "text/csv;charset=utf-8" });
  const url = URL.createObjectURL(blob);
  const a = h("a", { href: url, download: name, style: { display: "none" } });
  document.body.appendChild(a); a.click();
  setTimeout(() => { URL.revokeObjectURL(url); a.remove(); }, 4000);
}
async function copyText(t) {
  try { await navigator.clipboard.writeText(t); return true; } catch { /* fall through */ }
  try {
    const ta = h("textarea", { style: { position: "fixed", left: "-1000px", top: "0" }, readOnly: true }); ta.value = t;
    document.body.appendChild(ta); ta.select(); const ok = document.execCommand("copy"); ta.remove(); return ok;
  } catch { return false; }
}
/**
 * A Copy button's click (2.4): copies `value`; the button reads "Copied" for a moment and the message line confirms. When the clipboard is
 * not available (an old runtime, a page without permission) the text in `el` is selected so Ctrl+C does it, and the line says so.
 * `what` names the thing in the sentences ("code", "key").
 */
async function copyWithFeedback(btn, value, el, what) {
  if (!value) return false;
  if (await copyText(value)) {
    if (btn && !btn.dataset.copyLabel) btn.dataset.copyLabel = btn.textContent;
    if (btn) { btn.textContent = "Copied"; btn.classList.add("copied"); clearTimeout(btn._copyT); btn._copyT = setTimeout(() => { btn.textContent = btn.dataset.copyLabel; btn.classList.remove("copied"); }, 1800); }
    say((what ? what.charAt(0).toUpperCase() + what.slice(1) : "Text") + " copied.");
    return true;
  }
  try {
    if (el) { const r = document.createRange(); r.selectNodeContents(el); const sel = getSelection(); sel.removeAllRanges(); sel.addRange(r); }
  } catch { /* nothing to select */ }
  say("Press Ctrl+C to copy the selected " + (what || "text") + ".", "err");
  return false;
}
const debounce = (fn, wait) => { let t = 0; return (...a) => { clearTimeout(t); t = setTimeout(() => fn(...a), wait); }; };
