# SI Remote 4.15 (14 Dec 2026): India rule never written, attackers left unblocked (TSTALLY)

On TSTALLY (4.14):
- monitor.log showed `add rule name="SI Remote - outside India" … → 1` and "A specified IP address or address keyword is not valid" every 2 minutes;
- the flood e-mail listed addresses abroad with 1,000 recorded wrong passwords as "blocked at the next pass", with no new block in 15 minutes.

Nothing was deployed, uploaded, pushed or installed.

## Bug 1: the "outside India" rule could never be written (certain)
- **Cause:** netsh cuts the `remoteip=` value at about 8,000 characters. The last address is then cut in half, and netsh rejects the whole command with exactly that message.
- **How I tested it:** on this PC (not elevated, so no rule was created) netsh accepted 8,059 characters and refused 10,759 with that message.
- **Why it hit this rule:** it holds every range outside India, about 7,000 ranges. It was written 400 ranges per command, about 11,000 characters, so the first piece always failed. Single-address rules (blocked addresses) stayed under the limit, which is why they worked.
- **Fix:**
  - Rules are now written through the Windows Firewall API (HNetCfg.FwPolicy2) in pieces of 1,000 addresses, with no command line involved. On this PC the API accepted 10,000 ranges in one rule.
  - netsh stays as the fallback, now in pieces under 6,000 characters.
  - After writing, the India rule is read back.
  - The exact error is written to monitor.log and shown on the red Security card ("Windows refused it: …").
  - This applies to all rules: blocked addresses, blocked on other servers, and outside India.

## Bug 2: attackers abroad not blocked (cause suspected; fixed both ways)
- **Certain:**
  - The failed India rule does not stop or delay per-address blocking. Each address is blocked by its own step, before the India rule.
  - The list of blocked addresses held at most 3,000 addresses.
  - When it was full, the oldest entries were silently dropped from the list file, but the wrong-password guard still had them marked "blocked permanently". So a returning attacker was never blocked again, and the e-mail called it "blocked at the next pass".
  - Also, once 3,000 were blocked by SI Remote, every new automatic block was refused, and retried every 10 minutes.
- **Suspected for TSTALLY**, where there are 19,000 failures a day: the list was full. The log lines "firewall block of 210.96.229.133" would confirm it.
- **Fixes:**
  - The limit is raised to 10,000 addresses, now that rules are written in pieces through the API.
  - When the list is full, the 200 oldest blocks made by SI Remote make room. Blocks made by hand are never dropped.
  - Once a minute, any address marked blocked but missing from the list is blocked again, up to 50 per pass. Addresses unblocked by hand are exceptions and are never re-blocked.
  - The e-mail now gives the true reason for each address: "marked blocked but missing from the list", "on an allowed list", "refused (reason)", or "due to be blocked".

## The three cards with "Something went wrong" (fixed defensively)
- **Certain:**
  - "Programs in user folders", "Website filter" and "Country filter" come from one request, `/api/harden`, so one failing part took all three down.
  - The error text comes from the server itself (its catch-all), so this was not the service and not a timeout.
  - The old log line gave only the error type.
- **Not known:** which part failed. It was probably a passing failure during start-up after the update, since the page worked a few minutes later.
- **Fix:**
  - Each part is now read on its own, and only the failing card shows an error.
  - The full error, with where it happened, goes to monitor.log.

## Not tested
- Writing rules through the API on a real server (this PC's session is not elevated).
- A full India list: I did not download it.
- The format of the generated ranges was checked against Windows' own parser through the API object, using ranges of the same form.

## Files
- out\ServerSetup-4.15.exe (14 Dec 00:19)
- worker/worker.js 4.15 and web/portal.html (00:19)
- Changed: Firewall.cs, BruteGuard.cs, SecurityManager.cs, HardenApi.cs; web 80-security.js; worker admin.part.js (version only).
