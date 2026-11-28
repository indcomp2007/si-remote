// A very small test runner and browser helpers for the admin page tests. Test code only; it is not shipped.
import { createRequire } from "node:module";
import { createMock, SUPER } from "./mock-server.mjs";

const require = createRequire(import.meta.url);
let pw;
try { pw = require("playwright"); }
catch { pw = createRequire((process.env.NODE_PATH || "/opt/npm-tools/node_modules").split(":")[0] + "/")("playwright"); }
export const { chromium } = pw;
export { SUPER };

export const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
export async function until(fn, what, ms = 7000) {
  const t0 = Date.now(); let last = null;
  while (Date.now() - t0 < ms) {
    try { const v = await fn(); if (v) return v; } catch (e) { last = e; }
    await sleep(40);
  }
  throw new Error("Timed out waiting for " + what + (last ? " (" + String(last.message).split("\n")[0] + ")" : ""));
}
export function assert(cond, msg) { if (!cond) throw new Error("Assertion failed: " + msg); }
export function eq(a, b, msg) { if (JSON.stringify(a) !== JSON.stringify(b)) throw new Error("Expected " + msg + " to be " + JSON.stringify(b) + " but it was " + JSON.stringify(a)); }

export const FORBIDDEN_WORDS = /cloud\s?flare|workers\.dev|tunnel|https?:\/\//i;

/* ───────── the runner ───────── */
const tests = [];
export function test(name, fn, opts) { tests.push({ name, fn, opts: opts || {} }); }

export async function run(filter) {
  const mock = createMock();
  const port = await mock.listen();
  const base = "http://127.0.0.1:" + port;
  const browser = await chromium.launch();
  let pass = 0, fail = 0; const failures = [];
  const only = filter ? new RegExp(filter, "i") : null;
  for (const t of tests) {
    if (only && !only.test(t.name)) continue;
    mock.reset();
    const ctxs = [];
    const env = { mock, base, browser, ctxs };
    const t0 = Date.now();
    try {
      await t.fn(env);
      for (const c of ctxs) if (c.errors.length) throw new Error("The page reported errors:\n  " + c.errors.join("\n  "));
      pass++; console.log("  ok    " + t.name + "  (" + (Date.now() - t0) + " ms)");
    } catch (e) {
      fail++; failures.push([t.name, e]);
      console.log("  FAIL  " + t.name + "\n        " + String(e.stack || e).split("\n").slice(0, 8).join("\n        "));
      if (process.env.SHOT) { for (const [i, c] of ctxs.entries()) { try { await c.page.screenshot({ path: process.env.SHOT + "/fail-" + t.name.replace(/\W+/g, "_") + "-" + i + ".png" }); } catch { /* the page is gone */ } } }
    } finally { for (const c of ctxs) { try { await c.ctx.close(); } catch { /* closed */ } } }
  }
  await browser.close(); await mock.close();
  console.log("\n" + pass + " passed, " + fail + " failed");
  return fail === 0;
}

/* ───────── opening the page ───────── */
/**
 * mode: "console" | "portal" | "local";  w/h: window size;  host: pretend to be inside the Windows program or the phone app
 * Returns a handle with the page, the errors the page raised, and small helpers.
 */
export async function open(env, o) {
  o = o || {};
  const ctx = await env.browser.newContext({ viewport: { width: o.w || 1280, height: o.h || 800 }, acceptDownloads: true, hasTouch: !!o.touch, serviceWorkers: "block" });
  await ctx.grantPermissions(["clipboard-read", "clipboard-write"], { origin: env.base }).catch(() => {});
  const page = await ctx.newPage();
  const errors = [];
  page.on("pageerror", (e) => errors.push("pageerror: " + e.message));
  page.on("console", (m) => {
    if (m.type() !== "error") return;
    const t = m.text();
    if (/Failed to load resource/i.test(t) && !o.strictConsole) return;     // an API answer such as 409 or 403 is expected in some tests
    errors.push("console: " + t);
  });
  page.on("dialog", (d) => { errors.push("browser dialog: " + d.message()); d.dismiss().catch(() => {}); });
  if (o.host === "windows" || o.host === "phone") {
    await page.addInitScript((kind) => {
      window.__posts = [];
      if (kind === "windows") window.chrome = Object.assign(window.chrome || {}, { webview: { postMessage: (m) => window.__posts.push(m) } });
      else window.SIRemoteHost = { postMessage: (m) => window.__posts.push({ type: m }) };
    }, o.host);
  }
  if (o.only) await page.addInitScript((v) => { window.__sirOnly = v; }, o.only);
  if (o.init) await page.addInitScript(o.init);   // 2.8: e.g. window.__sirApp = "local" (SI Remote Local Admin)
  if (o.clock) await page.clock.install({ time: new Date() });
  const path = { console: "/console", portal: "/a/", local: "/local/" }[o.mode || "console"];
  await page.goto(env.base + path + (o.hash || ""));
  const h = mk(env, ctx, page, errors, o);
  env.ctxs.push(h);
  if (o.wait !== false) await h.ready();
  // 2.8: a server opens on its home of section tiles. Tests written for the Dashboard-first window go to the Dashboard, unless they ask for the home.
  if (o.wait !== false && !o.hash && !o.home && (o.mode || "console") !== "local" && await page.locator(".stiles .stile").count()) await h.tab("dashboard");
  return h;
}

function mk(env, ctx, page, errors, o) {
  const h = {
    ctx, page, errors, mock: env.mock, mode: o.mode || "console", base: env.base,
    async ready() { await page.waitForSelector(".hd .hd-t", { timeout: 8000 }); await page.waitForFunction(() => document.querySelector(".tabs .tab, .stiles, .cbody, .opg, .gate .card"), null, { timeout: 8000 }); await sleep(250); },
    body: () => page.evaluate(() => document.body.innerText),
    /** innerText of one element */
    text: (sel) => page.locator(sel).first().innerText(),
    msg: () => page.locator("#msg").innerText(),
    async waitMsg(re, ms) { await until(async () => re.test(await h.msg()), "the message line to match " + re, ms); return h.msg(); },
    async waitText(re, scope, ms) { await until(async () => re.test(await page.locator(scope || "body").first().innerText()), "text " + re + " in " + (scope || "body"), ms); },
    async waitGone(re, scope, ms) { await until(async () => !re.test(await page.locator(scope || "body").first().innerText()), "text " + re + " to disappear from " + (scope || "body"), ms); },
    btn: (name, scope) => (scope || page).getByRole("button", { name, exact: true }),
    link: (name, scope) => (scope || page).getByRole("link", { name, exact: true }),
    dlg: () => page.locator(".dbox"),
    /** the POSTs the page has made so far (cloud service and monitor), newest last */
    calls: () => env.mock.state.calls,
    async waitCall(pred, what, ms) { return until(() => env.mock.state.calls.find(pred), "a request: " + what, ms); },
    lastCall: (pred) => env.mock.state.calls.filter(pred).slice(-1)[0],
    reads: (pred) => env.mock.state.reads.filter(pred || (() => true)),
    /** opens a tab of the server that is open now (or of `sub`) */
    async tab(id, sub) {
      await page.evaluate(([x, s]) => { const m = /^#\/s\/([^/]+)/.exec(location.hash); location.hash = (document.querySelector('meta[name="sir-mode"]').content === "local" ? "#/" : "#/s/" + (s || (m ? m[1] : "office")) + "/") + x; }, [id, sub || ""]);
      await page.waitForSelector('.tab.on[data-tab="' + id + '"]'); await sleep(150);
    },
    async goHash(x) { await page.evaluate((v) => { location.hash = v; }, x); await sleep(200); },
    async shot(name) { if (process.env.SHOT) await page.screenshot({ path: process.env.SHOT + "/" + name + ".png", fullPage: false }); },
    /** sw is the widest thing the page lays out (the page itself or the frame that holds it), iw the window's width */
    async overflow() { return page.evaluate(() => { const a = document.getElementById("app"); return { sw: Math.max(document.documentElement.scrollWidth, a ? a.scrollWidth : 0), iw: window.innerWidth, bw: document.body.scrollWidth }; }); },
  };
  return h;
}
