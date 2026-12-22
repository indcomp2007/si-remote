/* ───────────────────────── talking to the cloud service and to the servers ───────────────────────── */
class ApiError extends Error {
  constructor(status, message, data) { super(message); this.name = "ApiError"; this.status = status; this.data = data || {}; }
}

let sessionEnded = false;
function endSession(message) {
  if (sessionEnded) return;
  sessionEnded = true;
  hostPost("expired");
  const app = document.getElementById("app");
  mount(app, h("div", { class: "gate" }, h("div", { class: "card" },
    h("h1", null, "Signed out"), h("p", { class: "muted", style: { fontSize: "13.3px" } }, message))));
}

function readError(status, data, isJson) {
  if (isJson && data && typeof data.error === "string" && data.error) return data.error;
  if (status === 0) return "Cannot reach SI Remote. Check the internet connection and try again.";
  if (status === 413) return "That is too large to send.";
  if (status === 429) return "Too many requests. Wait a moment and try again.";
  if (status === 502 || status === 504) return "The server did not answer. It may be switched off, offline or busy. Try again in a moment.";
  if (status >= 500) return "SI Remote had a problem. Try again in a moment.";
  return "That did not work (error " + status + ").";
}

async function rawFetch(url, opts) {
  const o = { method: opts.method || "GET", credentials: "same-origin", cache: "no-store", headers: {}, redirect: "follow" };
  if (o.method !== "GET") {
    o.headers["Content-Type"] = "application/json";
    o.headers["X-SIRemote"] = "1";
    o.body = opts.body === undefined ? "{}" : typeof opts.body === "string" ? opts.body : JSON.stringify(opts.body);
  }
  if (opts.signal) o.signal = opts.signal;
  // 4.10: a read that gets no answer in 45 seconds ends with an error (and a Retry), never an endless loading page
  let timer = null, timedOut = false;
  if (!opts.signal && o.method === "GET" && typeof AbortController === "function") {
    const ac = new AbortController(); o.signal = ac.signal;
    timer = setTimeout(() => { timedOut = true; ac.abort(); }, 45000);
  }
  let r;
  try { r = await fetch(url, o); }
  catch (e) {
    if (timedOut) throw new ApiError(0, "The service took too long to answer. Try again in a moment.");
    if (e && e.name === "AbortError") throw e;
    throw new ApiError(0, readError(0));
  }
  finally { if (timer) clearTimeout(timer); }
  if (r.status === 401 || r.status === 403) {
    // 403 from a monitor means the sign-in is no longer valid; 403 for a single action (for example "Only super-admins") carries its own sentence.
    let d = null; try { d = await r.clone().json(); } catch { /* not JSON */ }
    if (r.status === 401 || !d || !d.error) {
      if (MODE === "console") { setTimeout(() => location.reload(), 300); throw new ApiError(401, "Signing in again…"); }
      const msg = MODE === "portal" ? "Your session has ended. Open Admin again from SI Remote."
        : MODE === "local" ? "This window's sign-in has ended. Close it and open Admin again."
        : "Your sign-in has expired. Reload the page to sign in again.";
      endSession(msg);
      throw new ApiError(401, msg);
    }
  }
  return r;
}

/** JSON in, JSON out. Throws ApiError with a sentence a person can read. */
async function request(url, opts) {
  opts = opts || {};
  const r = await rawFetch(url, opts);
  const isJson = /json/i.test(r.headers.get("content-type") || "");
  let data = null;
  if (isJson) { try { data = await r.json(); } catch { data = null; } }
  if (!r.ok) throw new ApiError(r.status, readError(r.status, data, isJson), data);
  if (!isJson) {
    // a sign-in page instead of data: the sign-in has run out
    if (MODE === "console") { setTimeout(() => location.reload(), 300); throw new ApiError(401, "Signing in again…"); }
    throw new ApiError(502, readError(502));
  }
  return data;
}

/** A file (CSV): returns { text, name }. */
async function requestText(url, opts) {
  const r = await rawFetch(url, opts || {});
  if (!r.ok) {
    let d = null; try { d = await r.json(); } catch { /* not JSON */ }
    throw new ApiError(r.status, readError(r.status, d, !!d), d);
  }
  const cd = r.headers.get("content-disposition") || "";
  const m = /filename="([^"]+)"/.exec(cd);
  return { text: await r.text(), name: m ? m[1] : "" };
}

function qs(q) {
  if (!q) return "";
  const p = new URLSearchParams();
  for (const k in q) if (q[k] !== undefined && q[k] !== null && q[k] !== "") p.set(k, String(q[k]));
  const s = p.toString();
  return s ? "?" + s : "";
}

/** Cloud service: servers, PCs, admins, devices. */
const W = {
  get: (path, signal) => request(BASE + path, { signal }),
  post: (path, body) => request(BASE + path, { method: "POST", body }),
  del: (path) => request(BASE + path, { method: "DELETE" }),
  /** The path of something on the open server, for get/post/del. */
  sv: (path) => "/server/" + encodeURIComponent(S.sub) + path,
};

/** The usage monitor of the open server, reached through the cloud service (or directly on the server's own pages). */
const M = {
  url(path, q) { return (MULTI ? BASE + "/server/" + encodeURIComponent(S.sub) + "/dash" + path : path.replace(/^\//, "")) + qs(q); },
  get(path, q, signal) { return request(M.url(path, q), { signal }); },
  post(path, body) { return request(M.url(path), { method: "POST", body }); },
  text(path, q) { return requestText(M.url(path, q)); },
};

/** Ignores answers that arrive after a newer request for the same thing was started. */
const seqs = {};
function ticket(key) { const n = (seqs[key] = (seqs[key] || 0) + 1); return () => seqs[key] === n; }

/** Browsers only: saves a CSV from the server as a file. */
async function downloadCsv(path, q, fallbackName) {
  say("Preparing the file…");
  try {
    const f = await M.text(path, q);
    saveFile(f.name || fallbackName, f.text);
    say("Saved " + (f.name || fallbackName) + ".");
  } catch (e) { sayErr(e); }
}
