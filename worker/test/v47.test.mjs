// 4.7: SI Remote's own sign-in (e-mailed code, browser session) for the console and the approval pages; older address accepted via ALSO_URLS.
export default async function ({ req, ok, env, mails, kv, form }) {
  const subj = (m) => { const l = String(m.raw).split("\r\n").find((x) => x.startsWith("Subject:")) || ""; const b = /=\?UTF-8\?B\?(.+)\?=/.exec(l); return b ? Buffer.from(b[1], "base64").toString("utf8") : l; };
  const O = { Origin: "https://provision.shavi.in" };
  const body = (o) => new URLSearchParams(o).toString();
  let r = await req("/");
  ok(r.status === 302 && r.headers.get("Location").endsWith("/console"), "47: the bare address opens the console");
  r = await req("/console");
  ok(r.status === 302 && r.headers.get("Location").endsWith("/signin?next=/console"), "47: /console without a session goes to the sign-in page");
  r = await req("/signin?next=/console"); const t = await r.text();
  ok(r.status === 200 && t.includes("Sign in to SI Remote") && !/cloudflare/i.test(t), "47: sign-in page, no provider name");
  // unknown address: same answer, no mail
  let n = mails.length;
  r = await req("/signin", "POST", body({ email: "stranger@nowhere.in", next: "/console" }), form(O));
  ok(r.status === 200 && (await r.text()).includes("6-digit code") && mails.length === n, "47: unknown address gets the same page and no mail");
  // cross-site post refused
  r = await req("/signin", "POST", body({ email: "admin@solutioninfotech.in" }), form({ Origin: "https://evil.example" }));
  ok(r.status === 403, "47: cross-site sign-in post blocked");
  r = await req("/signin", "POST", body({ email: "x@y.in" }), form({ Origin: "null", "Sec-Fetch-Site": "same-origin" }));
  ok(r.status === 200, "47: Origin null from the own page accepted");
  r = await req("/signin", "POST", body({ email: "x@y.in" }), form({ Origin: "null", "Sec-Fetch-Site": "cross-site" }));
  ok(r.status === 403, "47: Origin null from elsewhere refused");
  r = await req("/signin");
  ok(r.headers.get("Referrer-Policy") === "same-origin", "47: sign-in page lets the browser send its origin");
  // super-admin gets a code
  n = mails.length;
  r = await req("/signin", "POST", body({ email: "Admin@SolutionInfotech.in", next: "/console" }), form(O));
  ok(r.status === 200 && mails.length === n + 1, "47: code mailed to a super-admin");
  const code = (/(\d{6})/.exec(subj(mails[mails.length - 1])) || [])[1];
  ok(!!code, "47: code in the subject");
  r = await req("/signin/code", "POST", body({ email: "admin@solutioninfotech.in", code: code === "000000" ? "111111" : "000000", next: "/console" }), form(O));
  ok(r.status === 400 && (await r.text()).includes("not right"), "47: wrong code refused");
  r = await req("/signin/code", "POST", body({ email: "admin@solutioninfotech.in", code, next: "/console" }), form(O));
  const ck = (r.headers.get("Set-Cookie") || "").split(";")[0];
  ok(r.status === 303 && r.headers.get("Location") === "/console" && /^sir_s=[A-Za-z0-9_-]{43}$/.test(ck) && /HttpOnly; Secure; SameSite=Lax/.test(r.headers.get("Set-Cookie")), "47: right code starts a session");
  r = await req("/signin/code", "POST", body({ email: "admin@solutioninfotech.in", code, next: "/console" }), form(O));
  ok(r.status === 400, "47: a code works once");
  r = await req("/console", "GET", null, { Cookie: ck });
  ok(r.status === 200, "47: console opens with the session");
  r = await req("/console/api/me", "GET", null, { Cookie: ck });
  ok(r.status === 200 && (await r.json()).email === "admin@solutioninfotech.in", "47: API knows the person");
  r = await req("/console/api/me", "GET", null, { Cookie: "sir_s=" + "A".repeat(43) });
  ok(r.status === 401, "47: a made-up session is refused");
  // next only to own pages
  n = mails.length;
  await req("/signin", "POST", body({ email: "marketing@solutioninfotech.in", next: "https://evil.example/x" }), form(O));
  const c2 = (/(\d{6})/.exec(subj(mails[mails.length - 1])) || [])[1];
  r = await req("/signin/code", "POST", body({ email: "marketing@solutioninfotech.in", code: c2, next: "https://evil.example/x" }), form(O));
  ok(r.headers.get("Location") === "/console", "47: next limited to own pages");
  // five wrong codes end it
  await req("/signin", "POST", body({ email: "owner@acme.in" }), form(O));
  for (let i = 0; i < 5; i++) await req("/signin/code", "POST", body({ email: "owner@acme.in", code: "999999" }), form(O));
  const c3 = (/(\d{6})/.exec(subj(mails[mails.length - 1])) || [])[1];
  r = await req("/signin/code", "POST", body({ email: "owner@acme.in", code: c3 }), form(O));
  ok(r.status === 400 && (await r.text()).includes("Too many wrong"), "47: five wrong codes lock that code");
  // sign out
  r = await req("/signout", "GET", null, { Cookie: ck });
  ok(/Max-Age=0/.test(r.headers.get("Set-Cookie") || ""), "47: sign out clears the cookie");
  r = await req("/console/api/me", "GET", null, { Cookie: ck });
  ok(r.status === 401, "47: session gone after sign out");
  // the newer address with the older one in ALSO_URLS
  const keep = env.BASE_URL; env.BASE_URL = "https://siremote.solutioninfotech.in"; env.ALSO_URLS = "https://provision.shavi.in";
  r = await req("/signin", "POST", body({ email: "x@y.in" }), form(O));
  ok(r.status === 200, "47: older address still accepted (ALSO_URLS)");
  r = await req("/signin", "POST", body({ email: "x@y.in" }), form({ Origin: "https://siremote.solutioninfotech.in" }));
  ok(r.status === 200, "47: new address accepted");
  env.BASE_URL = keep; delete env.ALSO_URLS;
}
