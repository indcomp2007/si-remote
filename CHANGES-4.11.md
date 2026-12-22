# SI Remote 4.11 (12 Dec 2026)

4.10 plus fixes for floods that went on after addresses were blocked (flood e-mails of 12 Dec from WIN-SC5PFMQRP3B, SOMNATH, TSTALLY,
SOFTWARE-S-2019 and others, all already on 4.10). Numbered 4.11 because servers that installed 4.10 do not reinstall a file with the same version.
Nothing was deployed, uploaded, pushed or installed.

## Changes (server program only)
- **Blocks on every port.** The rule "SI Remote - blocked addresses" now blocks the listed addresses on every protocol and port, not only the
  Remote Desktop port: attackers blocked at 3389 went on guessing passwords over file sharing (445) and other services, which also write failed
  sign-ins. On the first pass after the update (within seconds) the existing rule is rewritten from the stored block list, so every address
  blocked before stays blocked, now on every port. (Firewall.cs: AddChunked everyPort, BlockedResult text)
- **Flood e-mail explains every address**: blocked now; blocked earlier but still trying ("the firewall is not stopping it"); not blocked and why
  (inside the network / router, on Allowed abroad or one of the servers, unblocked by hand, on the port's allowed list); below the limit so far.
  (FloodTrace.ActionSummary, BruteGuard.WhyNotBlocked)
- **Windows Firewall off**: the flood e-mail warns when the firewall is turned off for the active profile (then no block has any effect).
  (Firewall.IsTurnedOff, checked at most every 5 minutes)
- **Failed blocks are retried**: a permanent block the firewall refused left the address marked "blocked permanently" for good and it was never
  tried again; now it is tried again after 10 minutes. (BruteGuard.ApplyFirewall / ApplyPermanent, BrutePcState.RetryBlockAt)

## Update path
- A 4.10 server accepts 4.11 as newer (UpdateAgent `ServerUpdateOffer.Newer`: 4 = 4, 11 > 10). 4.4 servers too (11 > 4).
- Worker and web console: unchanged since the 10:48 worker.js (4.10), which is already deployed. No redeploy needed. The Worker reports
  WORKER_VERSION 4.10; that is only its own version.
- UserSetup, AdminSetup and LocalAdminSetup 4.11 are the same code as 4.10 with the new number.

## Files
out\ServerSetup-4.11.exe, out\UserSetup-4.11.exe, out\AdminSetup-4.11.exe, out\LocalAdminSetup-4.11.exe; version-base.txt = 4.11.
