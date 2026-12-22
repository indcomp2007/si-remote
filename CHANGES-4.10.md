# SI Remote 4.10 (9 Dec 2026)

Built on top of the 4.9 changes in this folder. Owner's decisions of 9 Dec 2026. Nothing was deployed, pushed, uploaded or installed.

Build: version base 4.10 (`version-base.txt`). ServerSetup, UserSetup, AdminSetup and LocalAdminSetup 4.10 were built with the same
`dotnet publish` commands as build.cmd (0 errors; the 15 warnings are all in files 4.10 did not touch) into `out\` (`out\*-4.10.exe`).
**build.cmd itself was not run**, because it uploads the programs to the service when `release-push.txt` is present (it is) — run it
yourself when you want the upload. `web\portal.html` was rebuilt (`node web\build.mjs`). **`worker\worker.js` was NOT rebuilt here**:
the build step was refused on this machine by a privacy filter (the worker source holds the super-admin addresses). Run
`node worker\build.mjs 4.10` (or build.cmd) before pasting the Worker; `worker\src\main.part.js` passes a syntax check.

## Root causes (what 4.9 still let through)
- A foreign address that guessed or knew a password and **signed in** was never acted on: 4.9 only judged *failed* sign-ins. India-only
  was a firewall rule that could be switched off, and the per-server "Allowed addresses" and the port's allowed list let any foreign
  address through, so each server had its own exceptions.
- Flood e-mails only reported: when Windows writes event 4625 without an address (NLA), the failures were counted in "N sign-ins failed"
  but never put on an address, so the normal rules (10 wrong in 24 h, foreign at once) never fired.
- A user made an administrator outside SI Remote kept full control; only new *users* were guarded (4.9 UserGuard).
- The direct link's in-memory flood block (5 failed handshakes → 10 minutes) could block a LAN address.

## Changes

### 1. A successful sign-in from abroad is blocked at once (ForeignGuard.cs, new)
- Every 30 s the monitor reads new Security event 4624, logon types 10 (Remote Desktop), 3 (network / NLA) and 7 (unlock / reconnect).
  Sign-ins through the SI Remote direct link (logged as 127.0.0.1) are placed by the link's connection record, which now carries the PC's
  public address (`DirectStore.ConnRecord.Addr`, written by DirectListener).
- A public IPv4 address outside India that is not on the account's common list → blocked at the firewall **until an admin unblocks it**
  (`BadIps.Add(..., foreign: true)` blocks even while that address is signed in and even when it is on the port's own allowed list),
  the person's session(s) from it are signed out (log off, else disconnect; sessions that appear within 5 minutes are signed out too),
  and an **immediate** e-mail (alert `foreign-signin`) says what was done. Also written to the server's activity log.
- No dependency on the India-only switch. The direct link now refuses a foreign address (not on the common list) whatever that switch says
  (CountryList.Refusal).
- Not acted on: LAN/private addresses, IPv6 (cannot be placed in a country), and anything while India's address list is not loaded yet.
  No other exception — not the per-server allowed lists and not emergency access (owner, 9 Dec 2026: "no foreign ip allowed except" the
  servers' own addresses and the common list). First pass after a start looks 15 minutes back.

### 2. One common list of addresses allowed abroad (ForeignAllow.cs new; worker; Console → Allowed abroad)
- Worker: stored in `settings` key `foreign_allow` ([{addr, note, by, at}], up to 500, single addresses or /8–/32 ranges, public only).
  Routes (super-admins, not for single-server devices): `GET /console/api/foreign-allow`, `POST /foreign-allow {addr, note}`,
  `POST /foreign-allow/remove {addr}`; every change goes to the Activity log.
- Every server's own public addresses are added automatically: `servers.ip` and the new column `servers.agent_ip` (the address its monitor
  reports from, updated at each heartbeat).
- The heartbeat answer carries `foreignAllow: [...]`; the monitor keeps it in `harden\foreign-allow.json` (read by the link service too).
- The servers apply it to: the India-only firewall rule exemptions, the direct link, the sign-in block (item 1), the wrong-password rules
  and the "known-good" check. **Per-server lists no longer let a foreign address through**: BruteGuard's "Allowed addresses" and the port's
  allowed list now count only for India/LAN (`BruteGuard.Spared/SparedBy`, `ForeignAllowed`); in the India-only rule neither the port's
  list nor emergency access opens a hole for foreign addresses any more — `Firewall.ApplyForeign(..., portListCounts)`.
- One-time migration: until it has been handed over, a server sends the foreign entries of its own two lists in the heartbeat
  (`foreignLocal`, max 50); the worker adds them to the common list ("From the allowed list of <server> (4.10 update)") and audits it.
- An address SI Remote blocked by itself that is now on the common list is unblocked (every 5 minutes), so servers that blocked each
  other recover.
- Safety for the roll-out order: until a 4.10 Worker has answered once with the list, a 4.10 server keeps the 4.9 behaviour (its own lists
  count), so updating servers before the Worker locks nobody out.
- Web: new console tab **Allowed abroad** (96-abroad.js; super-admins): list, add with a note, remove (confirmation), and the servers' own
  addresses. Security tab texts updated (4.10 servers only).

### 3. Floods are acted on (FloodTrace.cs, new)
- 4625 without an address (only those refused by Remote Desktop itself: svchost/lsass/winlogon or no process — SI Remote's own password
  check is left out) is matched with `Microsoft-Windows-RemoteDesktopServices-RdpCoreTS/Operational`:
  event 140 (wrong user name or password, with the IP) within 5 s → counted for that IP; a 140 whose 4625 already had the IP is not counted
  twice; a 140 with no 4625 at all is counted too. Still unexplained after ~40 s → event 131 (connection accepted): only if exactly one
  public IP connected in the 60 s before, it gets the failure (several → left unexplained, nobody innocent is blamed).
- Explained failures go through `BruteGuard.Record` like any other, so the normal rules apply: 10 wrong in 24 h → blocked until unblocked;
  foreign → blocked at once; names that do not exist/are disabled → blocked. LAN never.
- More than 100 failures in 10 minutes → an **immediate** e-mail (alert `flood`, at most one an hour, sent a minute after the flood
  starts so the blocks are in it): count, top address, and the action taken — "Action taken: blocked 3 addresses until you unblock them
  (…)", how many failures were traced, and "for N failures no address could be found in the Windows logs, so nothing could be blocked".
  The daily "failed-signins" line carries the same action sentence.

### 4. Administrators added outside SI Remote are taken out (UserGuard.cs)
- 4.9 guard verified: a Windows user made or enabled outside SI Remote is disabled every 30 s until it is enabled on the Windows users page
  (which approves it) or made there.
- New: members of the local Administrators group (S-1-5-32-544) are compared every 30 s with an accepted list (`harden\admins-ok.json`;
  the first run accepts everyone there now). A new member is removed from the group at once, an **immediate** e-mail is sent (alert
  `admin-group`) and it waits on the Windows users page: **Approve as administrator** (puts it back and accepts it) or **Keep out**
  (`POST /api/winuser {action: "approve-admin"|"dismiss-admin", member}`). Never removed: the account SI Remote runs as, LocalSystem, any
  RID-500 Administrator. Not on domain controllers.

### 5. LAN addresses are never blocked automatically
- New `Firewall.IsLan` (IPv4 10/8, 172.16/12, 192.168/16, 127/8, 169.254/16, 100.64/10 and the other non-internet ranges; IPv6 loopback,
  link-local fe80::/10, ULA fc00::/7, site-local). Used by: the direct link's in-memory flood block (was the one path that could block a
  LAN address), BruteGuard's "spared" check, ForeignGuard and FloodTrace. All other automatic paths (BadIps, SecurityManager, BruteGuard
  permanent blocks, the shared list, the country filter) already refused non-public addresses; IPv6 is never written to the firewall.

### 6. Not part of this
- Closing the Remote Desktop port (deferred to after Jan 2027).

### Worker / alerts
- `WORKER_VERSION` 4.10. Immediate e-mail kinds (not held for the 21:00 report): `ransomware`, `new-user`, **`foreign-signin`,
  `admin-group`, `flood`**, with labels in the e-mail.

## Files
- New: `src/ServerSetup/Monitor/ForeignAllow.cs`, `ForeignGuard.cs`, `FloodTrace.cs`; `web/src/js/96-abroad.js`; this file.
- Changed (server): `Monitor/BruteGuard.cs` (Spared/SparedBy, ForeignAllowed, India-only rule with the common list, no-address
  failures to FloodTrace, loop calls), `Monitor/UserGuard.cs` (Administrators guard, approve), `Monitor/WinUsersApi.cs` (adminPending,
  approve-admin/dismiss-admin), `Monitor/LocalAccounts.cs` (add/remove Administrators), `Monitor/Firewall.cs` (IsLan, ApplyForeign
  portListCounts), `Monitor/HardenApi.cs` (BadIps.Add foreign), `Monitor/SecurityManager.cs` (Block foreign, EmergencyAddress, LastScan,
  Spared, failed-signins action text), `Monitor/CountryList.cs`, `Monitor/DirectApi.cs`, `Monitor/Agent.cs` (foreignAllow),
  `Monitor/MonitorService.cs` (foreignLocal, apply list), `DirectListener.cs` (address in the connection record, no LAN flood block),
  `DirectStore.cs` (ConnRecord.Addr).
- Changed (worker): `worker/src/main.part.js` (agent_ip column, heartbeat foreignAllow/foreignLocal, foreign-allow routes, alert kinds),
  `worker/src/admin.part.js` (WORKER_VERSION 4.10). `worker/worker.js` still needs `node worker\build.mjs 4.10`.
- Changed (web): `web/src/js/35-console.js`, `30-app.js` (Allowed abroad tab and route), `85-winusers.js` (approve administrators),
  `80-security.js` (texts); `web/portal.html` rebuilt.
- `version-base.txt` → 4.10.

## Not done / risks
- **Not tested on a real server.** Compiled only. Test on one server first: a sign-in from a foreign test address (VPN), a flood without
  addresses, adding a user to Administrators by hand, and the Allowed abroad list reaching the server (`harden\foreign-allow.json`).
- **Deploy the Worker first**, check Console → Allowed abroad shows every server's address, add any foreign office/VPN you need, then
  update servers. A foreign admin or a server abroad not on the list will be blocked and signed out at its first sign-in once its server
  runs 4.10 and has the list.
- Country data: an Indian user whose address is registered abroad (some mobile carriers, corporate VPN exits) is treated as foreign and
  blocked on success — add such addresses/ranges to Allowed abroad. The decision relies on the same India list as 4.9.
- A server whose outgoing address differs from the address other servers see (several public IPs, IPv6-only outbound) may not have its
  real address on the list: add it by hand.
- Event 140/131 field layout is taken from Windows Server 2016–2022; on other builds the address may not be found (then the e-mail says
  no address could be found). The RdpCoreTS log must be enabled (it is by default).
- Signing out matches the person's sessions by origin address or by logon time (−2/+5 min of the sign-in): a legitimate session of the
  same Windows user that started in that window from India would be signed out too.
- Administrators guard: a domain Group Policy (Restricted Groups) that adds members will be undone every 30 s and re-added by the policy —
  an alert every 10 minutes until the member is approved. Removing someone from the group does not change an already signed-in token
  (takes effect at the next sign-in). Members removed by hand and re-added later outside SI Remote are still accepted (the accepted list
  is never pruned, to avoid locking out real admins).
- Emergency access no longer helps a foreign address (firewall and sign-in): an admin stuck abroad must be put on Allowed abroad first.
- Migration of per-server foreign entries happens once India's list is loaded on that server; entries are moved to the common list,
  they are not deleted from the server's own list (they simply no longer count for foreign addresses).

## Addresses in India: blocked after 5 wrong tries (owner, 12 Dec 2026)
- An internet address in India is now blocked for good after **5** wrong passwords in 24 hours (was 10). Outside India stays: blocked at the first wrong try (and kept out by the India-only firewall rule).
- Existing servers: once, at update, a setting above 5 (or 0 = off) is brought down to 5 (BruteSettings.Rev 410). An admin can still change it on the Security tab afterwards.
- Attempts with a user name that does not exist or is disabled still block after 3 (stricter than 5, unchanged).
- Files: src/ServerSetup/Monitor/BruteGuard.cs (PermAfter default 5, Rev 410 migration), FloodTrace.cs (comment).

## Versions shown beside every server and PC (12 Dec 2026)
- Console → Servers table: a tag beside each server's name, "Server 4.10" (or "Server version unknown" until it reports one), amber with
  "→ <current>" when it is older than the ServerSetup made current in Program versions. Same tag in the server's page heading; the
  server list on the left shows "v4.10" on the second line (amber when behind). (web/src/js/30-app.js `srvVer`/`srvVerTag`, 35-console.js)
- PCs tab: the line under each PC shows "SI Remote <version>" it last reported at check-in, or "version unknown". (60-pcs.js `pcTag`)
- Worker: `GET /console/api/servers` rows carry `latestServer` (the current ServerSetup release, null when none). The 21:00 report
  names each server as "<name> · SI Remote Server <version>". (worker/src/main.part.js)
- No server program change: these use the versions servers and PCs already report. worker.js and web/portal.html rebuilt;
  **the Worker must be redeployed** for this.

## Failed sign-ins from inside the office network: e-mailed at once (owner, 12 Dec 2026)
- Addresses inside a network are still never blocked. When one such address makes 5 or more wrong user names or passwords on a server within
  24 hours, the server raises alert `lan-attempts` (sent at once, not in the 21:00 report): the address, the PC/workstation name when Windows
  gives it, the user names tried, the count, and that it can be malware/ransomware on that PC or an old password saved in a program, mapped
  drive, service or backup job. At most once a day per address. (BruteGuard.cs `LanWatch`, `BrutePcState.Tried/LanAlertAt`)
- Recipients: each server's usual alert people plus an account-wide list, default admin@solutioninfotech.in and support@solutioninfotech.in
  (`LAN_ALERT_DEFAULT` in worker/src/main.part.js, the only place they are written). Super-admins change it on Console → Allowed abroad →
  "Failed sign-ins inside the office network" (route GET/POST /lan-alert-to, audited; settings key `lan_alert_to`).
- Needs both the new ServerSetup-4.10 and the redeployed Worker.

## Office PCs blocked after 5 failed sign-ins (owner, 12 Dec 2026: "alert after blocking that PC in lan")
- Replaces "never blocked, only e-mailed" above for this one rule. An address inside the network with 5 or more wrong user names or passwords
  within 24 hours is blocked on that server for EVERY inbound connection (all protocols and ports: Remote Desktop, file sharing 445/139,
  everything) by the firewall rule "SI Remote - office PCs blocked", until an admin unblocks it on the Security tab ("Blocked office PCs").
  Then the `lan-attempts` e-mail goes out at once, saying it was blocked (or that the firewall refused). (LanBlock.cs, harden\lan-blocked.json)
- Never blocked, only e-mailed with the reason ("not blocked because …"): this server's own addresses and loopback, its default gateways
  (a router forwarding Remote Desktop from the internet makes outside connections look like the gateway), its DNS and DHCP servers, the
  domain controllers (the domain name resolved), addresses on the Remote Desktop port's allowed list, and IPv6 addresses.
- Unblocking forgets that address's failed sign-ins; 5 new ones block it again. Other automatic paths (refused direct connections, country
  rules) still never block an address inside the network. Removing SI Remote deletes the rule.
- Not covered: the emergency-access address is not checked (it is meant for an address on the internet).

## Alert texts up to 900 characters (12 Dec 2026)
- The server (MonitorContext.cs) and the Worker (mailAlerts) cut every alert at 300 characters, which dropped the advice and the unblock steps
  from the office-PC and abroad alerts. Both now keep 900; the e-mail subject is cut at 140.

## Organisations page loads in a fixed number of queries (12 Dec 2026)
- GET /console/api/orgs made about 10 D1 queries per organisation and read every PC's full inventory JSON; with many organisations it hit
  Cloudflare's per-request limits (50 D1 queries / CPU time on the free plan) and the page stayed loading. New `orgListAll` (orgs.part.js) gives the
  same rows with about 6 queries in all. This code had not changed since 4.7; the slowness predates 4.10.
- A pending /orgs request: the Worker now answers 503 with an error after 20 s instead of staying pending, and every page read (GET) in the
  web console ends with an error and Retry after 45 s (10-api.js) instead of an endless loading skeleton.

## Floods that go on after addresses are blocked (12 Dec 2026, live flood e-mails from WIN-SC5PFMQRP3B, SOMNATH, TSTALLY …)
- Blocked addresses ("SI Remote - blocked addresses") are now blocked on EVERY port and protocol, not only the Remote Desktop port: an attacker
  blocked at 3389 could go on guessing passwords over file sharing (445) and other services, which also write failed sign-ins (4625). (Firewall.cs)
- The flood e-mail now says, per address: blocked now; blocked earlier but still trying ("the firewall is not stopping it"); not blocked and why
  (inside the network / router, on Allowed abroad or one of the servers, unblocked by hand, on the port's allowed list); below the limit so far.
  It also warns when Windows Firewall is turned off on the server (then no block has any effect). (FloodTrace.ActionSummary, BruteGuard.WhyNotBlocked,
  Firewall.IsTurnedOff)
- A permanent block the firewall refused (for example "someone is signed in from that address") left the address marked "blocked permanently"
  for good, so it was never tried again. Now it is tried again after 10 minutes. (BruteGuard.ApplyFirewall/ApplyPermanent, RetryBlockAt)
