# SI Remote 4.13 (13 Dec 2026): turn Windows Firewall on; attackers blocked on all servers

Owner, 12 Dec: "can't we enable firewall, if yes then make an option of enabling there. for disabling let manually admin handle that".
SOMNATH's flood e-mail (4.12) showed "Windows Firewall is OFF for the active public profile", so none of SI Remote's blocks had any effect there.
Nothing was deployed, uploaded, pushed or installed.

## What the admin sees
- Server list and console table: a red **Firewall OFF** tag beside every 4.13 server whose Windows Firewall is off for a profile in use.
- Server → Security: a red card **Windows Firewall is OFF** (profile names). It has a **Turn on Windows Firewall…** button for the main administrator only.
  If Group Policy forces the firewall off, the card says so and shows no button.
- The button opens a list of every port a program on the server listens on now: port, tcp/udp, program.
  - Ticked by default: everything except Windows file sharing/RPC (135, 137-139, 445, 5355) and dynamic ports (49152+).
  - Remote Desktop's real port (from the registry) is always ticked and cannot be unticked.
- After **Turn on**, a card **Windows Firewall was just turned on** shows who did it and when, with a **Keep firewall on** button.
- There is no button to turn the firewall off.
- E-mails go out at once (new alert kind "firewall") when it is turned on and when the safety net switches it back.
- Flood e-mails now say "turn it on in SI Remote (the server → Security → Turn on Windows Firewall)".

## What the server does (FirewallOn.cs)
1. It writes allow rules first. If any of them fails, it stops and leaves the firewall off.
   - "SI Remote - kept open (Remote Desktop N)", TCP and UDP.
   - "SI Remote - kept open (port N, program)" for each ticked port.
   - "SI Remote - office network (allowed)": everything from 10/8, 172.16/12, 192.168/16 and 169.254/16. So office PCs keep file sharing, SQL, Tally and printers.
   - SI Remote's own block rules still win over these, because block beats allow in Windows Firewall.
2. It turns the firewall on only for the profiles in use that are off, then reads the state back.
   - If Group Policy forces a profile off, it reports that instead.
   - If Windows does not switch on (another security product manages the firewall), it reports that too.
3. It rewrites SI Remote's block rules at once.
4. It writes an Activity entry (who, when, which ports) and sends an e-mail.
5. Safety net (harden\firewall-on.json, survives restarts):
   - Kept on when the admin presses Keep firewall on, or when anyone signs in over Remote Desktop (4624 logon type 10) after it was turned on.
   - Otherwise, after 10 minutes, the profiles go back to how they were. This is written to Activity and e-mailed.

## Risks / what can still go wrong
- **Ports opened on demand.** A program that is not listening at the moment of the check is not in the list: a stopped service, a licence server started later, FTP passive ranges. From outside the office it is blocked until someone adds a rule. From the office network it still works.
- **Safety net can be fooled by a local sign-in.** A Remote Desktop sign-in through SI Remote's hosted link arrives from the server itself, so it counts as confirmation even if direct access from outside is broken.
  Check direct access (the users' own Remote Desktop / SQL / Tally clients) before pressing Keep.
- **Other machines in a 10.x/172.16.x/192.168.x network count as office**, for example a hosting provider's private network. On a cloud server those neighbours can reach every port, as they already could while the firewall was off.
- **Turning off is manual on purpose.** If a business program breaks after the 10 minutes, the admin must add an allow rule, or turn the firewall off on the server itself (wf.msc).
- **Firewall managed by another product** (some antivirus suites): Windows may refuse or undo the change. The answer says so; nothing is forced.

## Files
- out\ServerSetup-4.13.exe (server program only; PC/admin programs are unchanged at 4.11)
- web/portal.html and worker/worker.js 4.13: the button, banner, tags, and the immediate "firewall" e-mail. Rebuilt; not deployed.
- Code: src/ServerSetup/Monitor/FirewallOn.cs (new); Firewall.cs, SecurityApi.cs, SecurityManager.cs, BruteGuard.cs, MonitorService.cs, FloodTrace.cs;
  web/src/js/80-security.js, 30-app.js, 35-console.js; worker/src/main.part.js.

---

# Part 2: attackers blocked on all servers (owner, 13 Dec: "Attackers only")

Owner: "if an IP is attacking and is blocked for one server, it must be blocked for all servers". On the decision card the owner chose **Attackers only**.

## What is shared (one setting for the whole account: Console → Allowed abroad → "Share blocks")
- **Attackers only** (default). Shared kinds:
  - foreign: wrong password from outside India, or a successful sign-in from abroad;
  - names: user names that do not exist or are disabled;
  - flood: wrong passwords with 3+ different user names, or 20+ in an hour;
  - direct: a direct-link refused-connection flood;
  - manual: blocked by hand with "Block it on all servers too".
  - Not shared: a real user name's 5 wrong passwords from India (kind "wrong"). That address stays blocked on its own server only.
- **Every block**: kind "wrong" is shared too.
- **Off**: nothing is shared.
- Changing the setting makes every server take the whole list again.
- Never shared and never applied:
  - addresses inside a network;
  - the Allowed abroad list, which includes every server's own public address.
- Each server also skips:
  - its own allowed addresses and exceptions;
  - emergency access;
  - addresses unblocked there "on this server only".
- An address that signed in successfully on a server within 24 hours is not blocked there. That server reports it, and the service flags it in the console instead of blocking it everywhere. A super-admin can "Block on all servers anyway".

## How
- **Server (SharedBlocks.cs):**
  - Each report sends at most 40 new own blocks, plus unblocks "on all servers" and flagged sign-ins, as `attackers`.
  - The answer is a delta after the server's last rev, or the whole list when the epoch differs (first time, or the scope changed).
  - Its own list (harden\shared-blocked.json) is capped at 5,000, newest first.
  - Its own firewall rule "SI Remote - blocked on other servers" covers every port, in chunks of 400 addresses.
  - It can never crowd out the server's own blocks: those stay in "SI Remote - blocked addresses", with their own cap.
  - The read-back check (4.12) and Remove-all cover the new rule too.
- **Worker:**
  - Table attack_blocks (ip, kind, reason, first server, time, updated, unblocked, flagged, force, servers).
  - Duplicates are merged into one row.
  - At most 500 new addresses per server per hour.
  - Deltas are capped at 1,000 rows per heartbeat; a full list at 5,000.
  - Servers up to 4.12 send no `attackers` and keep receiving `shared: []`. Their old list was capped at 200 and went into their own blocked rule, so sending it to them would squeeze out their own blocks.
- **Security tab (4.13 server):**
  - Card "Blocked on other servers": address, first server, reason, when, and "NOT blocked here: why".
  - Search, with "Unblock here" and "Unblock on all servers" buttons (main administrator).
  - Blocking an address by hand asks "Block it on all servers too".
- **Console → Allowed abroad:**
  - Card "Blocked on all servers": the scope, search, flagged addresses first, "Unblock everywhere" and "Block on all servers anyway".
  - Super-admins only. Every change is in the audit log.

## Limits / risks
- **Only 4.13 servers take part.** Older servers neither share nor receive.
- **Existing blocks go to the service slowly**, 40 per report (about every 5 minutes), within the 500-per-hour cap. A server with hundreds of old blocks takes a few hours.
- **The kind is fixed when a block is first reported.** A "wrong" block that later turns into a flood is not reported again.
- **A rate-limited report is lost.** If a server goes over 500 an hour, the extra addresses are dropped from the shared list (they stay blocked on that server).
- **The first full list is large.** Up to 5,000 addresses (about 0.6 MB) per server, once, and again after a scope change.
- **"Unblock on all servers" from a server's Security tab** reaches the service at that server's next report, then the other servers at theirs, so it takes up to about 10 minutes.
- **Safe in either upload order.** A 4.13 server sends only an empty `attackers` report until the service has answered with `attackers` once, so a server updated before the 4.13 Worker is deployed doesn't make its heartbeat too large. Deploy the Worker first anyway.

---

# Part 3: blocks written at once (owner: "I hope blocked IPs are implemented in the firewall as soon as detected")

## Before 4.13 (measured in the code)
- Failed and successful sign-ins (4625 and 4624) and the Remote Desktop log (131/140) were read by a **polling pass every 30 seconds**.
- The block decision and the firewall write happened in the same pass, so own blocks took **typically about 15 s, at most about 30 s**.
- Failures with no address in the log wait up to 20 s more to be traced, so those took **up to about 50 s**.
- Direct-link refusals: a pass every 5 s.
- Shared blocks (Part 2 before this change) waited for the 5-minute report on both sides: **up to about 10 minutes**.

## 4.13
- **The logs are watched, not polled.** EventLogWatcher on Security 4624/4625 and on RdpCoreTS 131/140. Each new event starts a fast pass about 1 s later: successful sign-ins, the foreign-sign-in guard, failed sign-ins, flood tracing, permanent blocks, firewall write.
  - At most one fast pass per second, so a flood is handled in batches and cannot make the server rewrite its rules hundreds of times a minute.
  - The full pass (users, admins, lockout policy, exposure) still runs every 30 s.
  - **Own blocks now reach the firewall in about 1–2 s after the event.** Exception: failures with no address, which still wait up to 20 s to be traced.
- **Shared blocks go straight to the service.** A new block wakes a sender: about 1 s later the server posts it to `/api/agent/attackers`, the service stores it, and the answer carries any changes.
  - Other servers learn of a change on their next fast poll (`attRev` in the poll answer), which comes every ~20 s while idle and every few seconds while someone is looking. They then fetch the delta and write their rule at once.
  - **Shared blocks reach the other servers in about 2–25 s.**
  - The 5-minute report is only a fallback, used while the service has no quick route (older than 4.13).
- **Existing connections are not dropped.** A blocked address that is still trying sign-ins makes a new connection each time, so it is stopped. A successful sign-in from abroad is already signed out by the foreign-sign-in guard (4.10).
- Each server shares at most 400 of its own blocks an hour (the service accepts 500), so a backlog of old blocks goes over a few hours and nothing is dropped.

# Part 4: ransomware shield on by default
- New servers: on. Existing servers: **switched on once** by the update to 4.13 wherever it was off (marker `Rev = 413` in harden\ransom.json). If an admin switches it off afterwards, that choice is kept.
- The stored mode is kept. The default mode is **"stop"**:
  - When it triggers, it finds the program writing the most in a **non-administrator's** Remote Desktop session, stops it, and signs that person out.
  - It blocks the address the person came from for 24 hours.
  - It e-mails the admins and writes the event to Activity.
- It never stops services (session 0, which covers SQL Server, backups and antivirus), administrators' programs, Windows or SI Remote.
- "Lockdown" (also signing everyone else out and making shared folders read-only) is not switched on by the update.
- **What triggers it:**
  - A burst: 150+ different files changed within 10 s (sensitivity 2), at least half of them with ransomware endings (.locked, .crypt, …), a new ending added to the name (report.docx → report.docx.xyz), or a document ending replaced; or ransom notes in 5+ folders.
  - A change to one of the shield's decoy files.
- **What it watches:** the chosen folders, or, when none are chosen, the top folders of every fixed drive (Windows, Program Files and system folders skipped). It places small decoy files there.
- **False-positive risk:**
  - Normal copying, backups, Tally/SQL data files, zip/7z archives and antivirus scans do not change file names in that pattern, so they do not trigger it.
  - It can trigger when a user in their own session bulk-renames 150+ documents by adding an ending (e.g. ".bak"), or when a program run by that user deletes or rewrites the decoy files (some "clean folder" or sync tools).
  - Programs run under an administrator account or as a service are never stopped, only reported.
  - **No exclusions are needed for backup programs or SQL**, because they run as services. If a business program run by ordinary users renames files in bulk, choose the folders to watch, or set the mode to "alert".
