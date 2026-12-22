# SI Remote 4.17 (17 Dec 2026): users made over Remote Desktop, the reason behind a refused sign-in, and a search across servers

The owner reported three problems:
1. new users made by hand over Remote Desktop are locked at once;
2. UserSetup sign-in fails (bk_user: "Windows did not accept that user name or password, or the office server could not be reached");
3. there is no way to search where an address or a user is blocked.

Nothing was deployed, uploaded, pushed or installed.

## 1. New users locked at once (by design since 4.9)
- **What happens:** every 30 seconds, the monitor disables any enabled local Windows user that was not made or enabled through SI Remote. The admins get an e-mail ("new-user").
- **How to approve, before 4.17:** server → Windows users → the user's "…" → Enable. Enabling approves the user for good; it is never disabled again. Users made through SI Remote are approved automatically.
- **The problem:** nothing on the page told a guard-disabled user apart from any other disabled user.
- **New:**
  - A "Waiting for approval" list at the top of Windows users, with an "Approve and enable" button.
  - The e-mail names that place.
  - The sign-in check tells such a user "made outside SI Remote and is waiting for your administrator's approval". This is shown only when Windows itself answered "disabled", never for a wrong password.
- **Bugs found:** none that disable approved users. A user renamed in Windows counts as new and is disabled again.

## 2. "Windows did not accept that user name or password…" (bk_user)
- **When the PC program shows this:** only after the server's own sign-in check let the sign-in through, or could not answer, and Remote Desktop then ended the attempt early. The check already gives its own clear text for wrong, locked, disabled, must change, hours, PC rule, one session per person, and PC paused or blocked.
- **The gap:** the check signs in the way file sharing does. That kind of sign-in does not look at the right to sign in by Remote Desktop ("Allow log on through Remote Desktop Services": Administrators and Remote Desktop Users). So a user who is not a Remote Desktop user passed the check, and Remote Desktop then refused them with no reason.
- **Fix:**
  - After the password is accepted, the check reads that right (and the "deny" right) and answers "This user may not sign in by Remote Desktop on this server. Ask your administrator to add it to the Remote Desktop users."
  - This is told only to someone who typed the right password.
  - If the right cannot be read, the sign-in is not refused.
  - It works with the PC program as it is, because the server's sentence is shown as sent.
- **Every refused sign-in is now noted on the server** (time, user, address, reason), and shown:
  - under Windows users → "Last refused sign-ins";
  - in the new Find box.
- **Other causes of that same message:** the server or its link cannot be reached (the PC shows "Could not connect" if it never connects), and the session limits of Remote Desktop.

## 3. Search
- **Console → All servers → "Find an address or user"** (main administrator only):
  - Asks every online 4.17 server. Each server searches its own lists, so lists of 10,000 addresses never travel to the page.
  - For an address it shows: Blocked addresses (own or shared from another server, since when, why), Blocked on other servers, Blocked office PCs.
  - For a user it shows: Waiting for approval, Locked, Disabled or OK.
  - It also shows the last refused sign-ins.
  - Buttons: Unblock, "Unblock here" or "Unblock on all servers", Unlock, "Approve and enable". They call the existing routes of that server, with their usual permission checks.
  - Servers that are offline or older than 4.17 are listed as not searched.
- **Server → Security → Blocked addresses:** a "Find an address" box. At most 200 rows are drawn.

## Files
- out\ServerSetup-4.17.exe (17 Dec 19:55)
- worker/worker.js 4.17 (new relay route /api/find, main administrator only, servers 4.17+) and web/portal.html. The Worker must be redeployed.
- PC and Admin programs: no rebuild needed.
- Server: new FindApi.cs, SignInFacts.cs (RdpRight, Refusals); changed UserGuard.cs, AuthCheckApi.cs, WinUsersApi.cs, SharedBlocks.cs, MonitorService.cs.
- Web: 97-find.js (new), 35-console.js, 85-winusers.js, 80-security.js.
- Worker: admin.part.js.
- out\check-who-signs-in-as.ps1: a read-only check for ARASPL (hr1).

## Tested / not tested
- Compiled (dotnet publish rc=0); syntax-checked the web JS and the worker part.
- Not tested on a server:
  - the Remote Desktop right check (needs the service's SYSTEM rights; on a failure it lets the sign-in through);
  - the Find route through the service;
  - the new lists on the page.
