// ───────────────────────── Client key (AES-256-GCM) ─────────────────────────

async function makeClientKey(env, obj, tag = "SIRK1") {
  const key = await crypto.subtle.importKey("raw", b64decode(env.CLIENT_KEY), "AES-GCM", false, ["encrypt"]);
  const iv = crypto.getRandomValues(new Uint8Array(12));
  const ct = new Uint8Array(await crypto.subtle.encrypt({ name: "AES-GCM", iv, additionalData: enc(tag) }, key, enc(JSON.stringify(obj))));
  const all = new Uint8Array(iv.length + ct.length);
  all.set(iv); all.set(ct, iv.length);
  return tag + "." + b64url(all);
}

function mime(from, to, subject, bodyHtml) {
  const b64body = b64(enc(bodyHtml)).replace(/.{76}/g, "$&\r\n");
  return [
    `From: SI Remote <${from}>`,
    `To: <${to}>`,
    `Subject: =?UTF-8?B?${b64(enc(subject))}?=`,
    `Date: ${new Date().toUTCString()}`,
    `Message-ID: <${crypto.randomUUID()}@${from.split("@")[1]}>`,
    "MIME-Version: 1.0",
    "Content-Type: text/html; charset=utf-8",
    "Content-Transfer-Encoding: base64",
    "",
    b64body,
  ].join("\r\n");
}

function mailShell(inner) {
  return `<!doctype html><html><body style="margin:0;background:#F7F7F5;font-family:Segoe UI,Arial,sans-serif;color:#1C1C1A">
<div style="max-width:560px;margin:0 auto;padding:24px;background:#fff;border:1px solid #E2E2DF">${inner}
<p style="color:#5B5B57;font-size:12px;margin-top:24px">SI Remote · Solution Infotech</p></div></body></html>`;
}

function page(title, body, width = 620) {
  return `<!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>${title} · SI Remote</title>
<style>
body{margin:0;background:#F7F7F5;font-family:"Segoe UI",system-ui,sans-serif;color:#1C1C1A}
main{max-width:${width}px;margin:40px auto;padding:28px;background:#fff;border:1px solid #E2E2DF;border-radius:8px}
h1{font-size:22px;margin:0 0 12px}.muted{color:#5B5B57;font-size:13px}.bad{color:#B42318}
.actions{display:flex;gap:8px;justify-content:flex-end;margin-top:20px}
button{height:38px;padding:0 18px;border-radius:4px;font:inherit;font-size:14px;cursor:pointer}
.primary{background:#1B5E9E;color:#fff;border:1px solid #1B5E9E;font-weight:600}
.secondary{background:#fff;color:#1C1C1A;border:1px solid #C9C9C5}
.inv{border-collapse:collapse;width:100%;font-size:14px}.inv th{text-align:left;color:#5B5B57;font-weight:600;border-bottom:1px solid #E2E2DF;padding:8px}
.inv td{border-bottom:1px solid #F0F0EE;padding:10px 8px;vertical-align:top}code{font-family:Consolas,monospace}
</style></head><body><main><h1>${title}</h1>${body}</main></body></html>`;
}

// ───────────────────────── Helpers ─────────────────────────

async function cf(env, path, method = "GET", body) {
  const r = await fetch("https://api.cloudflare.com/client/v4" + path, {
    method,
    headers: { Authorization: `Bearer ${env.CF_API_TOKEN}`, "Content-Type": "application/json" },
    body: body ? JSON.stringify(body) : undefined,
  });
  const j = await r.json().catch(() => ({}));
  if (!r.ok || j.success === false) {
    throw new Error(`Provider call ${method} ${path.split("?")[0]} failed (${r.status}): ${JSON.stringify(j.errors || j).slice(0, 300)}`);
  }
  return j;
}

async function getRec(env, id) {
  const raw = await env.REQS.get(`req:${id}`);
  return raw ? JSON.parse(raw) : null;
}
async function putRec(env, rec, ttl) {
  await env.REQS.put(`req:${rec.id}`, JSON.stringify(rec), { expirationTtl: Math.max(60, ttl) });
}
async function loadAuthed(request, env, id) {
  const rec = await getRec(env, id);
  if (!rec) return null;
  const secret = request.headers.get("X-Poll-Secret") || "";
  if (!secret || (await sha256(secret)) !== rec.pollHash) return null;
  return rec;
}

function isSuper(email) {
  return SUPER_ADMINS.includes(String(email || "").toLowerCase());
}
function clientIp(request) {
  return request.headers.get("CF-Connecting-IP") || "unknown";
}
function clean(v, max) {
  return String(v ?? "").replace(/[^\p{L}\p{N} ._\-–()&,@/]/gu, "").trim().slice(0, max);
}
/** A sentence from a server: control characters removed, spaces tidied, cut to a length. Quotes and punctuation stay. */
function plainText(v, max) {
  return String(v ?? "").replace(/[\u0000-\u001f\u007f<>]/g, " ").replace(/\s+/g, " ").trim().slice(0, max);
}
function esc(v) {
  return String(v ?? "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
}
function rand(alphabet, n) {
  const bytes = crypto.getRandomValues(new Uint8Array(n));
  return Array.from(bytes, (b) => alphabet[b % alphabet.length]).join("");
}
function randHex(n) {
  return Array.from(crypto.getRandomValues(new Uint8Array(n)), (b) => b.toString(16).padStart(2, "0")).join("");
}
async function sha256(s) {
  const d = new Uint8Array(await crypto.subtle.digest("SHA-256", enc(s)));
  return Array.from(d, (b) => b.toString(16).padStart(2, "0")).join("");
}
function enc(s) { return new TextEncoder().encode(s); }
function dec(b) { return new TextDecoder().decode(b); }
function b64(bytes) { let s = ""; for (const b of bytes) s += String.fromCharCode(b); return btoa(s); }
function b64url(bytes) { return b64(bytes).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, ""); }
function b64decode(s) { const bin = atob(s); return Uint8Array.from(bin, (c) => c.charCodeAt(0)); }
function b64urlDecode(s) {
  s = s.replace(/-/g, "+").replace(/_/g, "/");
  while (s.length % 4) s += "=";
  return b64decode(s);
}
function json(obj, status = 200) {
  return new Response(JSON.stringify(obj), { status, headers: { "Content-Type": "application/json", "Cache-Control": "no-store" } });
}
function html(body, status = 200) {
  return new Response(body, { status, headers: { "Content-Type": "text/html; charset=utf-8", "Cache-Control": "no-store", "X-Frame-Options": "DENY" } });
}
