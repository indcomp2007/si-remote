// ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
// 4.7: SI Remote's own sign-in for the browser console and the server approval pages (replaces the provider's sign-in page).
//   /signin: the person types their e-mail; if it belongs to someone who may use the console (a super-admin, a server admin or a local admin)
//   a 6-digit code is e-mailed (valid 10 minutes, 5 tries). The answer is the same whether or not the address is known.
//   The right code starts a 12-hour browser session (cookie sir_s, HttpOnly, Secure, SameSite=Lax so links in e-mails work; POSTs still need the own Origin; only its hash is stored).
//   /signout ends it. Limits: 5 codes per address and 20 per network address per hour.
//   The codes are e-mailed through the same mail service as the alerts, so each address must be a verified destination address.
// ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

const WEB_COOKIE = "sir_s";
const WEB_SESSION_MS = 12 * 3600_000;
const OTP_TTL_S = 600, OTP_TRIES = 5, OTP_PER_EMAIL_HOUR = 5, OTP_PER_IP_HOUR = 20;

function signinSchema(env) {
  return [env.DB.prepare(`CREATE TABLE IF NOT EXISTS web_sessions (hash TEXT PRIMARY KEY, email TEXT, created_at INTEGER, expires_at INTEGER, ip TEXT)`)];
}

/** The signed-in e-mail of a browser: SI Remote's own session first; the provider's sign-in token while it is still in place. */
async function webUser(request, env) {
  const sid = cookieValue(request, WEB_COOKIE);
  if (sid && SESSION_RE.test(sid)) {
    const r = await one(env, "SELECT email FROM web_sessions WHERE hash = ? AND expires_at > ?", await sha256("ws:" + sid), Date.now());
    if (r && r.email) return r.email;
  }
  return await verifyAccess(request, env);
}

function signinNext(v) {
  const s = String(v || "");
  return /^\/(console|approve\/[A-Za-z0-9_-]{1,64})$/.test(s) ? s : "/console";
}

async function mayUseConsole(env, email) {
  if (isSuper(email)) return true;
  if (await one(env, "SELECT 1 AS x FROM admins WHERE email = ? LIMIT 1", email)) return true;
  return !!(await one(env, "SELECT 1 AS x FROM org_admins WHERE email = ? LIMIT 1", email));
}

async function bump(env, key, ttl) {
  const n = parseInt((await env.REQS.get(key)) || "0", 10) + 1;
  await env.REQS.put(key, String(n), { expirationTtl: ttl });
  return n;
}

function signinPage(step, { email = "", next = "/console", error = "" } = {}) {
  const e = esc(email), n = esc(next);
  const err = error ? `<p class="bad">${esc(error)}</p>` : "";
  const css = `<style>label{display:block;font-size:13px;font-weight:600;margin:14px 0 6px}input{width:100%;box-sizing:border-box;height:40px;padding:0 12px;border:1px solid #C9C9C5;border-radius:4px;font:inherit;font-size:15px}
.code{letter-spacing:.4em;font-family:Consolas,monospace;font-size:20px;text-align:center}form .actions{justify-content:stretch}form .actions button{flex:1}</style>`;
  const body = step === "code"
    ? `${css}<p class="muted">If <b>${e}</b> may sign in, a 6-digit code was sent to it. It is valid for 10 minutes.</p>${err}
<form method="post" action="/signin/code"><input type="hidden" name="email" value="${e}"><input type="hidden" name="next" value="${n}">
<label for="c">Code</label><input id="c" class="code" name="code" inputmode="numeric" autocomplete="one-time-code" maxlength="6" pattern="[0-9]{6}" required autofocus>
<div class="actions"><button class="primary" type="submit">Sign in</button></div></form>
<p class="muted"><a href="/signin?next=${encodeURIComponent(next)}">Use another address or send a new code</a></p>`
    : `${css}<p class="muted">Solution Infotech and the admins of your servers.</p>${err}
<form method="post" action="/signin"><input type="hidden" name="next" value="${n}">
<label for="m">E-mail</label><input id="m" name="email" type="email" autocomplete="email" maxlength="200" value="${e}" required autofocus>
<div class="actions"><button class="primary" type="submit">Send sign-in code</button></div></form>`;
  return new Response(page("Sign in to SI Remote", body, 440), { status: error ? 400 : 200, headers: pageHeaders({ "Referrer-Policy": "same-origin" }) });
}

function goto(location, cookie) {
  const h = { Location: location, "Cache-Control": "no-store", "Referrer-Policy": "no-referrer" };
  if (cookie) h["Set-Cookie"] = cookie;
  return new Response(null, { status: 303, headers: h });
}

/** /signin, /signin/code, /signout. null for any other path. */
async function signinRoute(request, env, url) {
  const path = url.pathname, method = request.method;
  if (path === "/signout") {
    const sid = cookieValue(request, WEB_COOKIE);
    if (sid && SESSION_RE.test(sid)) await run(env, "DELETE FROM web_sessions WHERE hash = ?", await sha256("ws:" + sid));
    return new Response(page("Signed out", `<p>You are signed out. <a href="/signin">Sign in again</a></p>`, 440), {
      headers: pageHeaders({ "Set-Cookie": `${WEB_COOKIE}=; Path=/; Max-Age=0; HttpOnly; Secure; SameSite=Strict` }) });
  }
  if (path !== "/signin" && path !== "/signin/code") return null;
  if (method === "GET" && path === "/signin") return signinPage("email", { next: signinNext(url.searchParams.get("next")) });
  if (method !== "POST") return new Response("Not found", { status: 404 });
  // A page sent with "Referrer-Policy: no-referrer" makes browsers post with Origin: null; the sign-in pages use "same-origin", and
  // Sec-Fetch-Site (sent by every current browser) is accepted as well.
  const origin = request.headers.get("Origin");
  if (!ownOrigin(env, origin) && !(origin === "null" && request.headers.get("Sec-Fetch-Site") === "same-origin"))
    return htmlPage("Blocked", "<p>Cross-site request blocked. Open the sign-in page again and retry.</p>", 403);
  const form = await request.formData();
  const email = String(form.get("email") || "").trim().toLowerCase().slice(0, 200);
  const next = signinNext(form.get("next"));
  const ip = request.headers.get("CF-Connecting-IP") || "";
  if (!EMAIL_RE.test(email)) return signinPage("email", { email, next, error: "Type a valid e-mail address." });
  const okey = `otp:${await sha256(email)}`;

  if (path === "/signin") {
    if ((await bump(env, `otpip:${ip}`, 3600)) > OTP_PER_IP_HOUR || (await bump(env, `otpm:${okey}`, 3600)) > OTP_PER_EMAIL_HOUR)
      return signinPage("email", { email, next, error: "Too many codes were asked for. Wait an hour and try again." });
    if (await mayUseConsole(env, email)) {
      const code = String(crypto.getRandomValues(new Uint32Array(1))[0] % 1_000_000).padStart(6, "0");
      await env.REQS.put(okey, JSON.stringify({ h: await sha256(okey + ":" + code), tries: 0 }), { expirationTtl: OTP_TTL_S });
      try {
        await sendMail(env, [email], `Your SI Remote sign-in code: ${code}`, mailShell(`
          <h2 style="margin:0 0 12px;font-size:20px">Your sign-in code</h2>
          <p style="font-size:28px;letter-spacing:.3em;font-family:Consolas,monospace;margin:12px 0"><b>${code}</b></p>
          <p>Type it on the SI Remote sign-in page. It is valid for 10 minutes.</p>
          <p style="color:#5B5B57;font-size:12px">If you did not ask for it, ignore this e-mail. Nobody can sign in without the code.</p>`));
      } catch (e) { console.error("otp mail", e && e.message); }
      await audit(env, email, null, "Sign-in code sent", ip ? "from " + ip : "");
    }
    return signinPage("code", { email, next });
  }

  // /signin/code
  const code = String(form.get("code") || "").replace(/\D/g, "");
  const raw = await env.REQS.get(okey);
  const rec = raw ? JSON.parse(raw) : null;
  if (!rec) return signinPage("code", { email, next, error: "The code has expired. Ask for a new one." });
  if (rec.tries >= OTP_TRIES) { await env.REQS.delete(okey); return signinPage("code", { email, next, error: "Too many wrong codes. Ask for a new one." }); }
  if (code.length !== 6 || (await sha256(okey + ":" + code)) !== rec.h) {
    rec.tries++;
    await env.REQS.put(okey, JSON.stringify(rec), { expirationTtl: OTP_TTL_S });
    await audit(env, email, null, "Wrong sign-in code", ip ? "from " + ip : "");
    return signinPage("code", { email, next, error: "That code is not right." });
  }
  await env.REQS.delete(okey);
  const sid = b64url(crypto.getRandomValues(new Uint8Array(32)));
  const now = Date.now();
  await run(env, "DELETE FROM web_sessions WHERE expires_at < ?", now);
  await run(env, "INSERT INTO web_sessions (hash, email, created_at, expires_at, ip) VALUES (?, ?, ?, ?, ?)", await sha256("ws:" + sid), email, now, now + WEB_SESSION_MS, ip);
  await audit(env, email, null, "Signed in to the console", ip ? "from " + ip : "");
  return goto(next, `${WEB_COOKIE}=${sid}; Path=/; Max-Age=${WEB_SESSION_MS / 1000}; HttpOnly; Secure; SameSite=Lax`);
}
