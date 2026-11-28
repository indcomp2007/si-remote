# SI Remote 2.3 – what changed (written and reviewed, NOT yet run on real machines)

## Folder window
* Folders from the workspace tile now open in **SI Remote's own file window** instead of Explorer: no navigation pane, no address bar, no menu bar. Drive tiles, breadcrumb (never above the drive), Back/Up, New folder, Rename, Delete, Copy/Cut/Paste (between SI Remote windows only), search, sort, shell icons; programs cannot be started from it. Read-only drives hide the editing tools.
* **Network blocked by default** for workspace people (hidden from Explorer and dialogs, no Map network drive). Per person switch "Allow network access" in the person editor. Limit: a program's own Open box can still type a `\\server` path.

## Wrong passwords (brute force)
* Security tab card "Wrong passwords": per person and per PC: default 5 wrong in 10 min → PC paused 15 min + alert; 20 in 24 h → PC blocked until unblocked (Direct PCs refused at the handshake; tunnel PCs refused at the check); optional Windows account lockout written and reverted. List of paused/blocked PCs with Unblock; Dashboard shows counts.
* The PC program checks the password with the server **before** opening the remote screen (Direct: in-band on the same secure link; tunnel: through the control service). Clean sentences: wrong password, locked, must change password, outside hours, PC not allowed, paused. A local limiter on the PC (30 s / 60 s / 300 s after repeated wrong passwords). Older servers: no check, the PC connects as in 2.2.

## New sign-in screens
* HTML screens inside the PC program (same engine as the admin window): server tiles when a PC has several servers, branded sign-in panel, show/hide password, remember, Connect, smooth transitions, countdown while paused. Falls back to the plain screens when the WebView2 runtime is missing.
* **Branding per server** (Details → "Sign-in screen"): logo (PNG/JPEG ≤150 KB, downscaled on the page), colour, name, welcome text; PCs fetch it at check-in and cache it.

## Server
* Desktop shortcut "SI Remote Server" with its own icon, created at setup/update, removed at uninstall.
* Ransomware "switch on" chain audited: no defect found in monitor, Worker relay or page. If switching on fails, check the server version (≥2.1), the Worker version, and that the signed-in person is the main administrator.

## Worker 2.3
Branding table and routes, `/api/pc/branding`, `/api/pc/authcheck` (flood guard 20 per 5 min per PC), relay role "pc" limited to `/api/authcheck`, WORKER_VERSION 2.3.

## Unverified on Windows
WebView2 screens inside the connection window; in-band pre-check timing; named-pipe ACL; `Global\` mutex markers; Explorer CLSID attribute for hiding Network; account-lockout writes; the file window's shell icons and drag/drop; branding fetch.

## 2.3.1 (urgent, after the first live run)
* Wrong-password offenders from the internet are now **blocked in Windows Firewall** automatically (15 min when paused, 24 h when blocked; removed on Unblock). Before, only an alert was sent.
* **Shared blocklist**: every server reports its automatic blocks at its check-in and receives the union from all other servers ("Shared from <server>" on the Security tab).
* Alert "exposed" when 3+ internet addresses fail within 10 minutes while the Remote Desktop port is open, with the sentence to close the port.

## 2.3.2
* **Permanent firewall blocks** for internet addresses: after N wrong passwords (default 10 in 24 h) or when user names that do not exist are tried (default 2 different names or 3 attempts). Exceptions: allowed addresses and addresses with a successful sign-in in the last 30 days (normal pause only). Permanent blocks are shared to all servers and stay until you unblock them on the Security tab. Settings on the "Wrong passwords" card.

## 2.3.3 (fix: legitimate PCs refused)
* Addresses with a successful sign-in in the last 30 days, or on the allowed list, are never paused, blocked or firewalled: only an alert. Existing blocks on such addresses are lifted automatically after the update.
* PCs are never refused at the handshake automatically; only an admin "Block" on the Security tab does that. Automatic state for a PC is a pause only.
* Loopback failures count against a PC only for wrong passwords; a right password clears pause and failures.
