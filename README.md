# SI Remote 1.6

Hidden Remote Desktop access to Windows servers, with per-server usage monitoring, a view of every device on the office network, USB-drive control for office PCs, per-person control of what each Remote Desktop user can see and use, and a safer way to close the Remote Desktop port. Solution Infotech and each company's admins manage it from **one admin window** that opens in the web console, in the **Admin** option of the Windows program, in the **phone app** and on the server itself.

> **Keep this file private.** It names the service provider SI Remote runs on, because you need those names to operate it. The programs, e-mails, web pages and the phone app do not show them (see "What is hidden, and what is not" for the limits).

```
SIRemote/
  build.cmd                 builds web\portal.html (if Node.js is installed), then out\ServerSetup.exe, out\UserSetup.exe and out\AdminSetup.exe
  version2.txt              the revision the next build uses (0 = version 2.0)
  bin/middleman.exe         the private-connection program, bundled into both programs at build time
  src/Shared/               code used by both programs (Secrets.cs is private; its template is Secrets.cs.example)
  src/ServerSetup/          server wizard, link service ("SI Remote Link"), usage monitor, admin window of the server
    Monitor/                collector, rules, storage, network scan, accounts, security, firewall, local web server
    Workspace/              the SI Remote workspace (the Windows shell of restricted people), notices, folder rules, working hours
  src/ClientSetup/          one project, two programs (UserSetup: PC installer + connector + hotkey + USB control; AdminSetup: admin window); icons in Assets/ (made by tools/make-icons.py)
  web/src/, web/build.mjs   the admin window: ONE page, built into web/portal.html (Node.js 18+ only if you change it)
  web/portal.html           the built page (the service and the server program both carry it)
  web/test/                 browser tests of the page (Playwright; not needed to build)
  mobile/                   the phone app (Flutter) for admins and super-admins
  worker/src/               service source: main.part.js, admin.part.js, helpers.part.js
  worker/build.mjs          joins worker/src and web/portal.html into worker/worker.js (run: node build.mjs)
  worker/worker.js          the file you deploy to provision.shavi.in (generated, do not edit)
  worker/test/run.sh        service tests against mocked provider APIs (needs Node 22.5+)
  docs/                     the 1.6 contracts (service, page, Windows programs): read them before changing code
  legacy/                   the old PowerShell/IIS server-monitoring project, for reference
```

## What is new in 1.6

| | What changed |
|---|---|
| **One admin window** | The dashboard is now one page with the tabs **Dashboard, Network, PCs, Users & access, Security, Client key, Admins, Activity, Details**. The same page opens in the web console, the web portal, the Windows **Admin** option and the phone app (inside the program, with no address bar), and in SI Remote Server on the server itself (**Open dashboard**). The apps never show or copy a web address of the service or of a server's monitor, and the e-mails to admins do not contain one. |
| **Every device on the office network** | **Network** tab: the server scans its office network (every 5 minutes, and on **Scan now**) and lists every device, also PCs without SI Remote, printers, cameras, phones and the router: name, type, address, maker, first and last seen, online or not, and whether SI Remote is installed. New devices are flagged. **Mark as known**, **Remove from list**, **Export CSV**. |
| **USB drives, per office PC** | **PCs** tab: select PCs › **USB drives** › Allow, Read only or Block. The PC applies it within about 15 seconds while someone has the PCs tab open, otherwise at its next check-in (5 minutes). Until then the PC shows "waiting for the PC". The person at the PC sees a short notice when a drive is blocked or read-only. |
| **Control per person on the server** | **Users & access**: for each Windows account, *Full desktop* or the *SI Remote workspace* (only the programs you choose, shown as tiles, in a centre-panel or side-panel look, with one program opening at sign-in), folders shown as drives (all other drives hidden, read-write or read-only), working hours, allowed PCs, copy and paste, and program limits. Administrators are never restricted. |
| **Who is using the server now** | On the Dashboard: **Send message**, **Disconnect**, **Sign out**; after you change someone's access, **Sign out now** so the change applies. |
| **Safer Remote Desktop port** | **Security** tab: close the port after a test and a 5-minute confirmation, a safety net (link watchdog, rule check, emergency access), repeat offenders blocked for 24 hours, people who signed in without SI Remote, and e-mail alerts. |
| **Server program** | Asks for Windows administrator permission itself, only when it needs it (the staff workspace must start for ordinary people). The status screen has **If you are locked out** with the commands that work without SI Remote. The red **Uninstall…** button (bottom left of Server Setup, only while SI Remote is on the server) and `SIRemoteServer.exe --remove` take SI Remote off a server and undo what it changed. The usage monitor's data folder is closed to ordinary users. |
| **Phone app** | New screens for Network, PCs and USB, Users and Security (`mobile\README.md`). |
| **Service** | Version 1.6: batch PC actions, USB settings, link check, alert e-mails, key-expiry warnings, the relay routes the new tabs use, and PC check-ins (below). Deploy the new `worker.js`. |

Version 1.5 features are all still there (paired admin devices, the web portal, the relay, no provider names, the dashboard on the server). Nothing was removed.

## What is new in 4.0 (not yet run on real machines)
See docs/CHANGES-4.0.md. Every organisation now has Server and Local sections and its own organisation key, so it works with no server. You can set users committed per server and local PCs committed per organisation (going over only warns). Billing is now called Period. Also new: remote help (see a PC's screen once the person allows it), Care requests from the PCs (local admins can forward them to Solution Infotech), a permission history, a website content filter (block adult and other sites on servers and PCs), an end-user "Why can't I connect?" diagnosis that alerts the admin, permanent blocking of addresses outside India with one e-mail a day, pairing codes for several servers; picking who gets a new program limit; PC aliases; Windows user counts; memory by program, with Close; browser history on servers and managed PCs; the PC power commands fixed.

## What is new in 2.8 (not yet run on real machines)
See docs/CHANGES-2.8.md: organisations (client → servers, local admins, PCs & laptops, tags), the new program **SI Remote Local Admin** (LocalAdminSetup.exe) for a client's own admins with right A (servers) and/or right B (PCs, laptops and people per tag, with ticks), rules Solution Infotech locks, managed-only PCs (no Connect), the server program as a connector only, and a compact admin window of big tiles.

## What is new in 2.7 (not yet run on real machines)
See docs/CHANGES-2.7.md: every program updates itself — SI Remote Admin now too ("SI Remote Admin 2.7 is ready. Restart now / Later") — and people see it: a toast on the PC while it updates and after, "Updated to 2.7" on the sign-in window, a 10-minute notice to administrators on a server, and on Program versions how many run the current version, how many wait or failed, and "Update now" per server. Details under "Automatic updates" below.

## What is new in 2.6 (not yet run on real machines)
See docs/CHANGES-2.6.md: published apps (one program as a window on the PC, from a Desktop shortcut), sharing of files, printers and copy and paste per server and per person, Message everyone, server power (shut down, restart, sign everyone out), Disable all users, servers grouped by client, and device control for the PCs (screenshots with a banner, theft lock, inventory, power commands). The how-to is under "Published apps" and "Device control" below.

## What is new in 2.5 (not yet run on real machines)
See docs/CHANGES-2.5.md: server dashboard inside the program only (with full server-level abilities), redesigned admin pairing screen, client name / service start / billing cycle per server with a Billing page and renewal e-mails.

## What is new in 2.4 (not yet run on real machines)
See docs/CHANGES-2.4.md: automatic updates (R2), centred sign-in window, Copy buttons, admin app locked to one server by pairing code.

## What is new in 2.3 (not yet run on real machines)
See docs/CHANGES-2.3.md: own file window (no Explorer), Network blocked by default, brute-force guard per person/PC, password check before the remote screen, HTML sign-in screens with per-server branding, server desktop shortcut.

## What is new in 2.2 (not yet run on real machines)
See docs/CHANGES-2.2.md: UserSetup.exe + AdminSetup.exe with icons and shortcuts, several servers per PC, hotkey set by the administrator, hidden PC IDs, new sign-in screen, smooth maximise/restore, folder disk quota, no left pane in folders.

## What is new in 2.1 (not yet run on real machines)
See docs/CHANGES-2.1.md: ransomware shield, program block, country filter, bad-IP list, PC hardware ID binding, smoother Remote Desktop, Windows-user fixes, new look.

## What is new in 2.0: Direct link (not yet run on real machines)
* New default for new servers: **Direct link**. PCs connect to the server's address over one TCP port (default 443, or another if 443 is busy) using TLS with certificates on both sides. The server only completes a handshake with a PC whose certificate it knows (the list comes from the console); everyone else gets a failed handshake and nothing else. The PC checks the server's certificate by its fingerprint (no public certificate authority).
* Remote Desktop's own port (3389) stays closed to the network; the link forwards to it on the server itself.
* **Hosted link** (the older private connection through a hosting service) stays available. A main administrator can switch a server either way in Details → "How PCs connect". PCs switch themselves at their next check-in; no new key is needed (a new key still works, and carries the address for new PCs).
* Existing servers stay on the hosted link until switched. Update every server to 2.0 first, then paste the new `worker/worker.js` into the Worker, then update PCs.
* Address: a name or IP the PCs use (Details → address); empty = the server's public address.
* Protection on the open port: handshake limit and timeout, address blocking after repeated failures (with an e-mail alert), "only allowed addresses" scopes the firewall rule, every PC listed by certificate tag in the PCs tab, revoking a PC cuts its open connection.

## Limits
* One port is open on the server's address. Without a valid PC certificate nothing answers, but a flood of traffic is not absorbed by anyone.
* The console, keys, alerts, e-mails and phone app still run on the hosting service (Worker). Only the Remote Desktop path is independent.
* TLS 1.2 and 1.3 are both accepted (Windows 10 has no TLS 1.3 server/client in .NET 8 on all builds).
* Needs a static address (or name) and a router/firewall port forward for the direct port.
* Not tested on real machines: certificate use by Windows (SChannel), the firewall rule, mode switching, the Worker against the real provider API.

Full notes: `docs/CHANGES-2.0.md`.

## What is new in 1.9 (built; not yet run)
 (answers to the 19:10 list)
a. **No repeated Windows password.** PC client: "Remember on this PC" saves the sign-in encrypted for that Windows user only (`%LOCALAPPDATA%\SIRemote\signin.dat`). The main administrator can switch this off for a whole server (Details → "Remote Desktop sign-in"). Shift while opening the window shows the sign-in again; "Forget the saved sign-in" removes it.
b. **Network page hidden.** Off for everybody by default. Only the main administrator can switch it on per server (Details → "Network page"). While off the server does no scanning and `/api/network*` answers 403.
c. **Server name, not 127.0.0.1.** The connection opens in SI Remote's own window titled with the server name. If that window cannot start, Windows' own Remote Desktop opens with its address bar hidden.
d. **People at one time (seats).** Users & access → "People at one time" (0 = no limit); administrators do not count by default. The newest person over the limit is signed off with the message "This server is full". Dashboard shows "N of M".
e. **Windows users tab.** Create, update, delete, reset password, enable/disable, unlock. Local accounts fully; on a domain controller the same calls act on domain accounts; on a domain member server a stored domain login is used (best effort, untested). Administrators can look, only the main administrator can change. Group Policy editing is **not** included (password policy only).
f. **Password rules.** Minimum length, maximum/minimum age, history, lockout, complexity, and "always ask for password" (shown and can be cleared).
g. **Own connection window.** Embedded Remote Desktop control: no yellow bar, no address shown. Real RemoteApp (single programs) needs the Remote Desktop Services role and is not part of 1.9.
h. **Backup tab** (main administrator). Scheduled jobs: folders and SQL Server databases (needs `sqlcmd`) → zip, optionally AES-256 encrypted (`.sirbak`) → folder / network share, FTP/FTPS, or S3-compatible storage (IDrive e2, Cloudflare R2). Keep N copies. Test destination button. Failed run raises an alert.
   **Restore:** double-click is not registered; run `SIRemoteServer.exe --restore "<file>"` (or without the file) – a small window asks for the file, the password if encrypted, and a folder; it never overwrites.
j. **Licences.** SI Remote does not remove the need for Remote Desktop Services client access licences (CALs) and does not change Windows to allow extra sessions. Use licences that match your use.


Full notes: `docs/CHANGES-1.9.md`.

## Roles and how each signs in

| Role | Who | Signs in with | Can do |
|---|---|---|---|
| **Super-admin** | `admin@solutioninfotech.in`, `marketing@solutioninfotech.in`, `support@solutioninfotech.in` only (fixed in the service and in `Common.cs`) | A browser (the provider's sign-in page, remembered for a month) **or** a paired device | Everything an admin can do, on every server, plus: approve new servers (with the code on the server screen), assign and remove admins, rename and remove servers, discard unfinished setups, import old servers, read the full activity log, make pairing codes for other admins, remove any device, and see a server's Remote Desktop address, internal address and port (Details tab) |
| **Admin** | Any e-mail a super-admin assigns to a server | A paired device (Windows Admin option, phone app, web portal) or a browser | On their own servers: the whole admin window (dashboard, Network, PCs and USB drives, Users & access, Security), the server's activity, copy, e-mail to themselves or replace the client key, block / allow / remove PCs, and manage their own devices. They never see the server's Remote Desktop address, internal address or port |
| **End user** | A PC set up with UserSetup | Ctrl + Alt + Q on their PC | Connect to their one server; each PC is registered and can be blocked on its own |

People who are not super-admins or assigned admins see nothing: the console shows no servers, and a dashboard says "No access to this server".

### Pairing codes (how phones, the Windows Admin option and the portal sign in)

- A code looks like `ABCD-EFGH`, works **once** and expires after **15 minutes**. Wrong codes are limited to 10 per hour per address.
- Make one in the console › **Devices** › *Make a pairing code*, or in **Devices** of the phone app or the Windows Admin option. A super-admin can make a code for another admin by typing that admin's e-mail (it must already be an admin of a server). This lets an admin start without ever seeing the provider's sign-in page.
- The device sends the code once and receives its own long random key. The service keeps only a hash of it. The key lives in the phone's secure storage, or on the PC encrypted for the current Windows user (`%LocalAppData%\SIRemote\admin.dat`).
- Each person can have up to 8 devices. A device not used for 90 days signs out. Admins remove their own devices; super-admins remove any. A removed device loses access at once.
- The person gets an e-mail when a device is paired, so a stolen code is noticed.
- No password is stored anywhere, and nobody types an e-mail address to sign in to the apps.

## The parts

**Console**: `https://provision.shavi.in/console`
- The admin window in a browser. Company sign-in, remembered for a month. The server list shows live status (online / offline after 15 minutes without a report), people now, CPU, memory, fullest disk, PCs and admins; super-admins also see the waiting-for-approval list and unfinished setups.
- Per server: the tabs of the admin window (see "The admin window"). **Devices** (make pairing codes, list and remove devices) and the **Activity log** of all servers (super-admins) are in the header. "Import old servers" lists servers set up with version 1.

**Web portal**: `https://provision.shavi.in/a/` is the same page for paired devices. A device gets in with a one-time link (valid 60 seconds) that the apps make for it; the browser then holds a 12-hour session cookie (`HttpOnly`, `Secure`, `SameSite=Strict`, limited to `/a`). Unpairing a device ends its browser sessions. Version 1.5's separate page `/a/dash/<server>/` is gone: the dashboard is part of the page now.

**Server**: `ServerSetup.exe`, run once per server. It asks for Windows administrator permission when it starts. Installs the link service, the `SIRemoteMonitor` service and a Start-menu shortcut. **Open dashboard** opens the admin window of this server inside SI Remote Server. It needs the Microsoft WebView2 runtime (Windows 11 and current Windows 10 have it); where it is missing the program offers to install it, and otherwise opens the page in the default browser on this server only. A monitor's own address (`https://<name>-mon.shavi.in/`) still answers behind the company sign-in as in 1.5, but no program, page or e-mail shows or links it.

**User PC**: `UserSetup.exe`, paste the key; Ctrl + Alt + Q then opens the server. From 1.6 the PC also checks in with the service every 5 minutes (every 15 seconds while an admin has the PCs tab open) to learn its USB-drive setting, and starts a small helper at sign-in (`SIRemote.exe --usb-watch`) that shows the USB notice.

**Admin** (`AdminSetup.exe`: installs itself for the Windows user to `%LocalAppData%\Programs\SI Remote Admin`, with a Desktop shortcut, a Start menu entry and an Apps entry; `"SI Remote Admin.exe" --server <id>` opens a server directly, `--remove` removes it)
- Sign in once with a pairing code. The PC appears in the device list as "<computer name> (Windows)".
- The whole admin window opens inside the program (no address bar, no pop-ups, no developer tools): a server list on the left, then the tabs for the chosen server. **Sign out** forgets this PC. Needs the Microsoft WebView2 runtime; the program offers to install it when it is missing.
- It never needs Windows administrator permission and keeps its log in `%LocalAppData%\SIRemote\admin.log`.

**Phone app** (`mobile/`): see `mobile\README.md` for setup and the APK build.
- **Admin**: Servers (status, usage), and per server Overview, Network, PCs (with USB drives), Users, Security, client key, admins and activity. **Full dashboard** opens the admin window page inside the app.
- **Super-admin**: everything above for all servers, plus **Requests** (approve or reject a new server with the 6-digit code from its screen, and discard setups that never finished), the full activity log, adding and removing admins, renaming and removing servers. Importing old servers is in the web console only.
- **Devices** on both: make pairing codes, remove devices.
- No push messages: the Requests count refreshes when the app opens or comes back to the front, and the list of servers every minute.

## The admin window

One page, built from `web/src` into `web/portal.html`. Only the tab that is on the screen asks for data, and only while the page is visible.

| Tab | What it shows and does |
|---|---|
| **Dashboard** | People now, CPU (with today's peak), memory, fullest disk and "N without SI Remote". **Who is using the server now** with Send message, Disconnect, Sign out. **Sign-in history** (All, Logons, Logoffs, Disconnects, Failed; CSV). **Load** chart (24 h / 7 d / 30 d) and **Time per person** (CSV). |
| **Network** | Every device on the office network (see below). |
| **PCs** | The PCs set up with SI Remote: select several, **USB drives** (Allow / Read only / Block), Allow, Block, Remove. |
| **Users & access** | Per-person control (see below), and **For everyone on this server**: program limits, browser memory, copy and paste defaults, users' PC drives and printers, what is running now, and the log of rule actions. |
| **Security** | The Remote Desktop port (see below). A red dot on the tab while the port is open to the internet. |
| **Client key**, **Admins**, **Activity** | As in 1.5 (service functions; not shown inside SI Remote Server). |
| **Details** | Server facts, **SI Remote's own use** (what the monitor, the link and the connection program cost this server), disks, and (super-admins) Remove this server. |

An older server (monitor below 1.6) opens normally; the new tabs then say "This server needs the SI Remote 1.6 update. Run SI Remote Server on it and choose Update.".

The page never prints or links a web address of the service or of a monitor. Only in the browser console does a super-admin see the console address, in the browser's own address bar.

### Network: every device on the office network

- The usage monitor scans the networks the server is connected to (private IPv4 networks up to /22; for a larger one only the /24 around the server's own address; at most 1,024 addresses) at start, every 5 minutes, and on **Scan now**. It asks for each address's hardware (ARP), so PCs that do not answer a ping are found too.
- Each device shows a name (from DNS, else the Windows name, else "Unknown device"), a type (PC, server, router, printer, camera, phone, unknown: a best guess), its address, the maker (read from the hardware address, from a built-in list that is deliberately short; "Not listed" when unsure, "Private address" when the device hides its hardware address), when it was first and last seen, whether it is online (seen within 15 minutes) and whether **SI Remote** is installed (matched by PC name against the PCs set up with SI Remote).
- The first scan after the monitor is installed marks everything it finds as known. After that, a device first seen in the last 24 hours and not marked is flagged **New**. **Mark as known**, **Remove from list** (a device that is still on the network returns, flagged New, at the next scan) and **Export CSV** work from the list. A device not seen for a year drops off by itself.
- `oui.csv` in the monitor's data folder (`B07B25,Dell` per line) adds or overrides makers.
- It sees only what the server itself can see. See "Limits to know".

### PCs and USB drives

- The **PCs** tab lists the PCs set up with SI Remote: PC, Windows user, when it was set up, last seen, status (Active / Blocked) and **USB drives** (Allow, Read only, Block). Tick several PCs, then **USB drives**, **Allow**, **Block** or **Remove**. Up to 300 PCs per action; removing asks first and takes at most 30 at a time.
- A new setting is stored at once and the PC shows **waiting for the PC** until it has applied it and said so. The PC learns it at its next check-in: within about 15 seconds when an admin has had the PCs tab open for a few minutes (the PCs then check in every 15 seconds), otherwise within 5 minutes. A PC that is switched off applies it when it starts.
- What a PC does: **Allow** removes SI Remote's USB settings. **Read only** makes removable disks write-protected. **Block** denies reading, writing and running from removable disks and from portable devices (phones as media devices) and stops the USB storage driver from loading. Only these Windows policy values are touched, and **Allow** puts them back. If the PC cannot reach the service it keeps the last setting.
- The person at the PC sees a short notice at the bottom right when a drive is blocked or read only ("USB drive blocked" / "USB drive is read only"). This is done by a small helper that starts at sign-in (`SIRemote.exe --usb-watch`).
- It applies to **office PCs that have SI Remote** (End user setup). It cannot control a PC without SI Remote, and a Windows administrator on that PC can undo the setting; the PC puts it back at its next check-in.
- A PC with the 1.5 program shows "needs the 1.6 PC program" for Read only and Block until it is updated.

### Device control: screenshots, theft lock, inventory and power for the PCs (2.6)

1. On the server's **Details** tab, in the **Device control** card, turn the switch on. Tell the people who use the PCs first: while it is on, the PCs follow the rules below, and a banner appears on every PC whenever screenshots are on. An older server shows "Update this server to 2.6 to use this." instead of the switch; a PC with an older program is marked **Update needed (2.6)** in the PCs list and ignores device control until it is updated.
2. Open **PCs → Device control** (the button at the top of the PCs tab, or **Open device control** on Details). **Rules for every PC**: screenshots on and every how many minutes (1–240); the theft lock with the message and the phone number to show; the inventory every how many hours (0 = only when asked). **Save rules**: the PCs apply them within a few minutes.
3. **Send to every PC**: Screenshot now, Collect inventory, Lock all PCs…, Unlock all PCs, Message everyone…, Shut down…, Restart…, Sign everyone out…. Power commands show a one-minute countdown on the PC. For one PC, tick it in the PCs list and use the **Device** menu (the same commands, plus **Forget saved sign-ins**).
4. **Screenshots**: pick a day and **Load**. The pictures are kept on the server for 30 days and are only ever taken while the banner "This PC is monitored by <client>" is on the PC's screen; there is no hidden mode. **Inventory**: one row per PC with **Export CSV**. **Commands waiting to run** lists what the PCs have not picked up yet.
5. The main administrator can do all of this; an ordinary administrator does not see the card or the page. Turning the switch off stops everything at once: the PCs ignore the rules and the pending commands.

Limits: the theft lock cannot stop a thief who reinstalls Windows or removes the disk; the position is a public address and a Wi-Fi name, not GPS; inventory and commands need the PC's SI Remote service to be running; nothing of this is enforced on a PC without SI Remote.

### Published apps: one program as a window on the PC (2.6)

1. On the server's **Details** tab, **Published apps → Add an app…**. Choose the program from the server's Start menu (the path fills in) or type the full path of its .exe on the server; give it a name for the PC and, if needed, arguments. **Publish**.
2. Every PC set up on that server gets a Desktop shortcut "<App> - <server>" within a few minutes. Opening it signs the person in exactly as the normal shortcut does (same sign-in screen, saved password, hotkey) and then shows only that program as a window on the PC. Closing the program ends the session.
3. **Remove** takes the shortcut off every PC at its next check-in. The program itself stays on the server. An ordinary administrator sees the list but cannot change it; an older server shows "Update this server to 2.6 to use this."

Limits: this is Windows' RemoteApp. It needs Windows Server with the Remote Desktop Session Host role, or Windows 10/11 Pro (where the same list works but is not supported by Microsoft); Windows Home cannot do it. Up to 30 apps per server.

### Users & access: what each person sees

For each Windows account that connects to the server you choose:

| | |
|---|---|
| **Full desktop** | The normal Windows desktop, Start menu and drives. Program limits, copy and paste rules, working hours and allowed PCs still apply. |
| **SI Remote workspace** | Windows Explorer is replaced by the SI Remote workspace for this person: only the programs you add as tiles (picked from the server's Start menu programs; **Programs on this server** is the server-wide catalog), in one of two looks, **Centre panel** (large tiles in the middle, running programs on a taskbar at the right) or **Side panel** (a slim panel at the left that can shrink to icons, taskbar at the bottom). One program can open at sign-in. |
| **Folders shown as drives** | In a workspace you can give up to 8 folders, each as its own drive letter (Z: and down), **read and write** or **read only**. All other drives are hidden and blocked for that person. |
| **Working hours** | Days, from and to, with a warning 5, 10 or 15 minutes before the end. The person is signed out at the end. Outside the hours a new sign-in is refused with a notice. The server's clock decides. |
| **Allowed PCs** | Only certain PCs (by name) may connect as this account. Others get a notice and are signed out after 15 seconds. |
| **Sign out now** | After you change someone's access, the change applies at their next sign-in. **Sign out now** gives a 60-second warning and signs them out so it applies at once. |

- **Always blocked in the workspace** (these cannot be added as tiles): Task Manager, Command Prompt, PowerShell, Run, Registry Editor, Control Panel and Settings (also `mmc.exe`, `wscript.exe`, `cscript.exe`, `mshta.exe`).
- **Administrators are never restricted.** An account that is a member of the server's Administrators group, directly or through a group, always gets the normal desktop, and no working hours or allowed PCs apply. An account SI Remote cannot look up is treated as an administrator.
- A new person added with **Add person** starts as an SI Remote workspace with no programs and no folders.
- **Read only** folders are made read only with a deny permission on the folder for that person, which SI Remote removes again when you change it. **Read and write** folders get no change: Windows permissions on the folder still decide what the person may do there.
- Copy and paste, program limits and **Can sign in** are as in 1.5 (see "Rules"). Since 2.6 the person editor has a **Sharing** card (files from their PC, their printers, copy and paste: On / Text only / Off, each "Same as everyone" by default) and Details has the server's **Sharing defaults**. Files from the PC means one folder only, "SI Remote Transfer" in the person's profile, shown on the server as "My PC". Windows documents the drive and printer switches for the whole machine, so a per-person Off for those two may not take effect; copy and paste per person does. "Text only" needs a recent Windows (Server 2022 with the July 2024 update, Windows 11 22H2 with the June 2024 update, or newer); older ones treat it as On and the page says so.
- People see short notices (message from the administrator, sign-out warning with a countdown, working hours, "not available for your account", "this PC is not allowed") in the same look as the workspace.
- Where a Windows (domain) policy keeps changing a setting back, the tab says which settings Windows policy overrides, so you know why it did not stick.

How the workspace is switched on: SI Remote writes the person's own `Shell` value under `HKEY_USERS\<their SID>\Software\Microsoft\Windows NT\CurrentVersion\Winlogon` while they have a session, so their next sign-in starts `SIRemoteServer.exe --workspace`; the restrictions are written under the same hive. For somebody who is signed in, or signing in for the first time, SI Remote switches the running shell over within seconds: Windows Explorer may show for a moment at that first sign-in. Switching a person back to **Full desktop** removes exactly the values SI Remote wrote (it keeps a list, `workspace-applied.json`) and nothing else. Windows keeps the restriction part of a person's own settings read-only to the person, so only SI Remote's service (which runs as the system) can take it out; for somebody who is signed out at that moment it does so within seconds of their next sign-in and restarts their desktop once. If the workspace cannot start for someone, SI Remote starts the normal desktop for them instead of leaving a blank screen, and writes it in the rule actions.

### Security: the Remote Desktop port, the safety net and alerts

The **Security** tab replaces the old port setting in "Users and permissions".
- **Open to the internet**, **Only from these addresses** or **Closed: SI Remote only**. A red dot on the tab while the port is open to the internet.
- **Close it now** first runs a test (the SI Remote link is running, a test connection through it works, emergency access is ready, then the port closes). Then you have **5 minutes** to connect through SI Remote from a PC and click **Keep it closed**; if you do not, SI Remote opens the port again by itself and says so. The test can be switched off in the settings.
- **Safety net.** *Link watchdog*: if the link has been down for 10 minutes while the port is closed, the port goes back to "only from the allowed addresses" (or open when there are none) and an alert is sent; it never closes the port again by itself. *Rule check*: every 10 minutes SI Remote checks that the firewall rule is really in place and puts it back if it was removed. *Emergency access*: opens the port to one address you type (your own, filled in for you) for 30 minutes, then closes by itself; it works through the usage monitor, which does not need the link.
- **Repeat offenders**: outside addresses with 10 or more failed sign-ins in 24 hours are listed with the account names they tried. With **Block automatically for 24 hours** on, they are blocked for 24 hours (never your own allowed addresses, private addresses, the emergency address, or any address that signed in successfully in the last 24 hours). **Block** / **Unblock** do it by hand (a manual block lasts until you unblock).
- **Signed in without SI Remote**: people who are connected straight to the server's port, with the PC name and address, and **Block address**.
- **E-mail the admins when** (five switches): Remote Desktop is open to the internet (or is put back), someone signs in without SI Remote, 20 or more sign-ins fail within 10 minutes, the SI Remote link is down for 5 minutes, a PC key is about to expire (14 days before). They go to the super-admins and the server's admins, at most 12 alert e-mails per server per hour. Opening **Emergency access** can also e-mail the other admins when it opens and when it ends.
- **If you are locked out**: Server Setup's status screen lists the commands that work without SI Remote: *Open the door again* (stop the usage monitor, delete the two SI Remote firewall rules), *Restart the link*, and *Unlock a Windows account*. Run them in Command Prompt as administrator, for example from your provider's console.

## Dashboard on the server itself

Start menu › **SI Remote Dashboard**, or **Open dashboard** in SI Remote Server (`SIRemoteServer.exe --dashboard`). It works for a Windows administrator of that server and opens the dashboard **inside the SI Remote Server program** (a window with the SI Remote band, no address bar; `src/ServerSetup/DashboardForm.cs`). 2.5: it never opens in a web browser.
- SI Remote Server makes a link that is valid for 60 seconds and works once, signed with a key stored where only SYSTEM and Administrators can read it (`HKLM\SOFTWARE\SIRemoteServer\Local`). The monitor accepts it, and starts a session of 12 hours held in its memory only (restarting the monitor ends it).
- 2.5: the monitor answers its own address (`127.0.0.1:<port>`) only to the program: every request from the window carries the header `X-SIRemote-App: server` (and a user agent containing `SIRemoteServer/`). A browser on the server, the one-time link included, gets a 403 page "Use SI Remote Server (Start menu › SI Remote Server › Open dashboard)." (JSON for `/api/…`). The private address through the hosting service is not affected.
- The page shows the Windows account that opened it, signed in as an **Admin** of this server. 2.5: for everything the monitor itself holds, that administrator has the main administrator's abilities (the monitor's `Caller.Main`: ransomware shield, program block, country filter, blocked addresses, wrong-password guard, one session per person, smooth display, backups, the Network page, seats, Windows users, folders and quotas). The tabs are Dashboard, Network (when switched on), Users & access, Windows users, Security, Backup and Details; the cloud-service pages (PCs, client key, admins, activity, sign-in screen, link mode) are not on this page and are not asked for.
- Without Microsoft Edge WebView2 Runtime the window offers to install it (Microsoft's small installer), and otherwise says it is needed. The window remembers its size (`HKCU\SOFTWARE\SIRemoteServer\Dashboard`).
- If the monitor is not installed, not running or older than this program, the button says what to do first.

## One-time service setup (operator only)

1. **D1 database**: Workers & Pages › D1 › Create (for example `siremote`). In the Worker › Settings › Bindings add it as **`DB`**. Tables are created automatically on first use, and a database made by 1.5 gets its new columns (USB settings, the PC program's version, the PCs' fast check-in) once, on the first request after you deploy 1.6. Nothing is lost.
2. **API token** (`CF_API_TOKEN`) permissions:
   - Account › Cloudflare Tunnel › Edit
   - Account › Access: Apps and Policies › Edit
   - Account › Access: Service Tokens › Edit
   - Zone `shavi.in` › DNS › Edit
3. **Access app**: Zero Trust › Access › Applications › the app that protects `provision.shavi.in/approve`:
   - second path `provision.shavi.in/console`
   - policy **Allow · Everyone** (the service decides who is a super-admin or admin)
   - session duration **1 month**; its Audience tag stays in `ACCESS_AUD`
   - **Only these two paths.** `/api/*`, `/api/a/*` and `/a/*` must stay outside Access: the programs, phones and portal use them, and they protect themselves (device keys, one-time codes, same-site checks).
4. **Worker variables**: `ACCOUNT_ID`, `ZONE_ID`, `ZONE_NAME` (`shavi.in`), `ACCESS_TEAM`, `ACCESS_AUD`, `MAIL_FROM`, `BASE_URL` (`https://provision.shavi.in`), optional `MONITOR_SESSION` (default `720h`). Secrets: `CF_API_TOKEN`, `CLIENT_KEY`. Bindings: `REQS` (KV), `DB` (D1), `MAILER` (Send Email).
   Optional, new in 1.5: `POLL_IDLE_SECONDS` (default 20, between 5 and 300), `RELAY_WAIT_MS` (default 28000), `RELAY_STEP_MS` (default 700). New in 1.6: `PC_IDLE_SECONDS` (how often PCs check in when nobody is watching: default 300, between 60 and 600). See "Request budget" below before changing them.
5. **E-mail**: the Send Email binding only delivers to addresses verified in Email Routing › Destination addresses. The two super-admin addresses already are. To e-mail a new admin their welcome mail, add their address there first (they click a confirmation link); otherwise the console adds them anyway and says the mail was not sent. Pairing codes are shown on screen and never e-mailed.
6. Deploy `worker/worker.js`.

To change the service: edit files in `worker/src`, run `node build.mjs` in `worker`, run `sh test/run.sh`, deploy `worker.js`.

### Request budget (free plan)

What costs requests (the free plan allows 100,000 a day; these figures come from how the programs are built, not from a measurement, so look at the account's usage page after the first week):

| What | Requests |
|---|---|
| One server, idle | about **4,600 a day**: its usage monitor asks for dashboard requests every `POLL_IDLE_SECONDS` (default 20 s: 4,320 a day) and reports health every 5 minutes (288) |
| One PC with SI Remote | **288 a day**: it checks in every `PC_IDLE_SECONDS` (default 5 minutes) to learn its USB setting and whether it is blocked |
| An admin with a server's page open | about **2,300 to 2,800 an hour**: the server's monitor asks every 2 seconds while a page is open and for 3 minutes after (1,800), the page asks for fresh figures every 8 to 15 seconds and the monitor answers each one, and the page sends a nudge every minute |
| …and the PCs tab open | **plus 240 an hour for every PC of that server** (the PCs then check in every 15 seconds, for the 3 minutes after the tab closes too). Other pages do not do this |

- **Rule of thumb:** servers × 4,600 + PCs × 288 + (hours a page is open) × 2,500 must stay under 100,000 a day. For example 10 servers and 60 PCs use about 63,000 a day idle, which leaves room for about 14 hours of open pages a day. 20 servers alone use about 92,000.
- **More servers or PCs:** move the service to the paid Workers plan (check the current price). Or raise `POLL_IDLE_SECONDS`: 60 serves about 60 servers, but the first dashboard open after a quiet spell can then fail once with "The server did not answer in time"; the second try usually works. Or raise `PC_IDLE_SECONDS` (up to 600): a USB change then reaches a PC within 10 minutes instead of 5 when nobody has the PCs tab open. Keep `RELAY_WAIT_MS` near 28000 on the free plan: a waiting request makes about 35 database reads, and the free plan allows 50 per request.
- Idle polls only read the database. A PC's last-seen time is written at most every 8 minutes.
- Answers relayed from a server are kept for at most 10 minutes (cleaned on its next report). To save requests, a repeated request is answered from a short-lived copy: 8 seconds for the live view and the rules, Network 20, Security 4, charts and histories 45, the list of programs 120.
- The database also has daily limits (rows read and written); nothing here comes near them, but they are on the same usage page.
- **Paid plan (prices read on 24 October 2026; check again):** $5 a month includes 10 million requests and 30 million CPU milliseconds; each extra million requests costs $0.30 and each extra million CPU milliseconds $0.02. The database and key-value store stay far inside their included amounts. 70 servers idle use about 9.7 million requests a month, so with some PCs and open admin pages the bill is about $5 to $7 a month. The free plan stops at 100,000 requests a day (21 idle servers, fewer with PCs); beyond that the service answers with an error until midnight UTC and servers, PCs and the console stop working.

## Build and version numbers

Run `build.cmd`. It deletes old output first, then builds `out\ServerSetup.exe`, `out\UserSetup.exe` and `out\AdminSetup.exe` (about 90 MB each, AdminSetup less; .NET is included, nothing else to install). `UserSetup.exe` and `AdminSetup.exe` are the same project (`src\ClientSetup`) published twice with `-p:AppMode=User` / `-p:AppMode=Admin` (compile constants `APP_USER` / `APP_ADMIN`, own icon, own obj folder `obj\user` / `obj\admin`); `ClientSetup.exe` is no longer made. The icons are made by `python3 tools/make-icons.py` (Pillow) into `src\ClientSetup\Assets` and are committed. `bin\middleman.exe` must exist (a leftover `bin\cloudflared.exe` is renamed once). Copy the exes to the server or PC and check the size matches: a partial copy will not start.

**Which `build.cmd`?** This folder has its own `build.cmd`. If it sits inside an older SI Remote folder (as `E:\SIRemote-v3\SIRemote-1.6` does), the `build.cmd` of that outer folder builds the **old code** (1.5), not this one, and gives it a 1.x number too. Run `BUILD-1.6.cmd` in the outer folder, or `build.cmd` in this folder. A program built from this folder has the **Network** tab in its admin window; one built from the old code does not.

Versions are `2.<revision>`: `version2.txt` holds the revision the **next** build uses (0 = 2.0; earlier builds 1.6, 1.8 and 1.9 used `version.txt`); every successful build adds one. A failed build does not use it up. `out\version.txt` shows the version just built. The version appears in each program's title, in the exe's Properties › Details, in the logs, in the console's server details and in the dashboard footer. To jump to another number, edit `version2.txt`.

`build.cmd` also builds `web\portal.html` from `web\src` when Node.js 18 or newer is installed; without Node.js it uses the `web\portal.html` that came with this folder (the page is already built), and stops with a message only if that file is missing. Node.js is therefore needed only if you change the page.

Phone app: see `mobile\README.md` (`setup-android.ps1`, `flutter analyze`, `flutter test`, `flutter build apk --release`). Its version is 1.6 and is set in `mobile\pubspec.yaml` and `mobile\lib\config.dart`.

## Updating

Run the newer `ServerSetup.exe` or `UserSetup.exe` where SI Remote is already installed. It shows the installed version and this program's version.

**Order for 1.6**
1. Deploy the new `worker/worker.js` first. Programs of version 1.5 keep working with it; the database gets its new columns on the first request.
2. Update **one** server and look at its admin window (all tabs), the Security tab and Network. Test the workspace with a spare account before you put real people in it.
3. Update the other servers.
4. Update the PCs when convenient. A PC still on 1.5 keeps working; its USB setting shows "needs the 1.6 PC program" for Read only and Block until it is updated.

**What the 1.6 update does to a server**: nobody is moved into a workspace (every existing person stays on the normal desktop until you choose otherwise), all 1.5 rules are kept, the monitor's data folder is closed to ordinary users, and the program now asks for Windows administrator permission when it starts a mode that needs it (setup, **Open dashboard**, remove) instead of the moment the file is opened, because the workspace and the notice windows run as ordinary people.

- **Server: Update to 1.x** replaces the usage monitor and the link service program and keeps the address, users' keys and PCs, admins, rules and history. No approval is needed and nothing changes at the provider.
  - A server still on **1.4 moves to the new link service**: the new service starts next to the old one, and only after it is connected are the old service (`Cloudflared`), its folder and its event-log entry removed. If the new one cannot connect, the old one stays and nothing changes.
  - After this update, admins can open the server's dashboard from the phone app, the Windows Admin option and the portal.
  - The connection restarts only if the bundled connection program changed or the link service itself changed (open Remote Desktop sessions may drop for a moment). **Set up again…** gives the server a new address (needs approval; users need a new key).
- **PC: Update to 1.x** keeps the PC's registration, so no key is needed. **Use another key** moves the PC to a different server.
- A failed step shows **Retry**.

## Setting up a server

1. Run `ServerSetup.exe` as administrator.
2. Enter a label, optionally an address name (`acme-vps1` → `acme-vps1.shavi.in`, empty = random), keep **Install usage monitor** ticked, click **Request access**.
3. The screen shows a 6-digit code. Give it to a super-admin by phone or in person; it is never e-mailed.
4. A super-admin approves: from the e-mail link or **Review** in the console, from the phone app (Requests), or in the web portal. They type the code. Five wrong codes reject the request.
5. Setup installs the link service and the monitor. When the connection is healthy, the client key is e-mailed to the super-admins.
6. In the console (or the apps), open the server and add its admins; make each admin's first pairing code if they should never see the provider's sign-in page.

Installed on the server:

| What | Where |
|---|---|
| link service | `C:\Program Files\SIRemote Server\link\` (`SIRemoteLink.exe` and `middleman.exe`), service `SIRemoteLink` ("SI Remote Link"), log `C:\ProgramData\SIRemote\monitor\link.log` |
| usage monitor | `C:\Program Files\SIRemote Server\SIRemoteServer.exe --monitor`, service `SIRemoteMonitor` ("SI Remote Usage Monitor") |
| Start menu | **SI Remote Dashboard** (all users) |
| settings | `HKLM\SOFTWARE\SIRemoteServer`; `\Agent` (report secret), `\Link` (connection key) and `\Local` (dashboard sign-in key) are readable by SYSTEM and Administrators only |
| data | `C:\ProgramData\SIRemote\monitor` (daily usage 90 days, sign-ins and rule actions 31 days, `policy.json`, `monitor.log`). Closed to ordinary users. Since 1.6 also `network.json` (the device list), `security-state.json`, `workspace-applied.json` and `folder-acl.json` (what SI Remote changed, so it can be undone exactly), and the folders `workspace` and `notices` that people's workspace and notice windows read |
| firewall rules | `SI Remote - public RDP` (when the Remote Desktop port is restricted) and `SI Remote - blocked addresses` (while addresses are blocked) |
| workspace log | `%LOCALAPPDATA%\SIRemote\workspace.log` and `notice.log` in each workspace person's own profile |
| setup log | `C:\ProgramData\SIRemote\server-setup.log` |

Every 5 minutes the monitor reports health to the service and receives the list of admins allowed on its dashboard. From 1.5 it also asks the service for dashboard requests from paired devices. An admin added in the console can use the dashboard within 5 minutes.

The link service runs from its own copy of the program, so updating `SIRemoteServer.exe` never interrupts the connection. The connection key is kept in the registry and handed to the connection program through its environment, so it never appears on a command line, in `sc qc` or in Task Manager.

## Setting up user PCs

Run `UserSetup.exe`, allow the administrator prompt and paste the key. The PC registers itself with the service and receives its own access token, stored in `HKLM\SOFTWARE\SIRemote\Token` (SYSTEM and Administrators only) and passed to the connection program through environment variables. The PC appears in the console with its name and the Windows user who set it up. Files go to `C:\Program Files\SIRemote` (`SIRemote.exe`, `middleman.exe`); the service is `SIRemote` ("SI Remote Connector").

- **Block** a PC: new connections from it are refused within seconds. A Remote Desktop session it already has open continues until it disconnects; to end it at once, also turn off **Can sign in** for that user on the dashboard. **Allow** reverses the block.
- **Remove** a PC: its token is deleted; it must be set up again with the key.
- **Replace key**: PCs already set up keep working; the old key can no longer set up new PCs. Use it when a key has been shared too widely.
- Uninstalling SI Remote on a PC unregisters it (see Removing things for where the Uninstall button is).
- **USB drives (1.6):** the service checks in with the cloud service (every 5 minutes, every 15 seconds while an admin has the PCs tab open) and applies the setting it receives to the PC's Windows policy (`HKLM\SOFTWARE\Policies\Microsoft\Windows\RemovableStorageDevices`, `StorageDevicePolicies`, `USBSTOR`); the last setting is kept in `HKLM\SOFTWARE\SIRemote\Usb`. A helper started at sign-in (`SIRemote.exe --usb-watch`, from an `HKLM` Run value) shows the short notice when a drive is blocked or read only. The PC's logs are `C:\ProgramData\SIRemote\client-setup.log` (setup) and `connector.log` (the service).

## Usage dashboard

Samples every 30 seconds: each Remote Desktop user's state, PC name, idle time, logon time, CPU share, memory, browser memory and busiest apps; server CPU, memory, disks and uptime; sign-ins, sign-outs, disconnects and failed sign-ins.

Shows live users, a 24 h / 7 d / 30 d load chart, disks, a user report and sign-in history (both exportable to CSV), and a per-user history.

Three ways to open it, all showing the same page:

| From | How | Who may |
|---|---|---|
| a browser, anywhere | `https://<name>-mon.shavi.in/`, the provider's sign-in page | super-admins and the server's admins |
| a paired device | **Open dashboard** in the phone app, the Windows Admin option or the portal; the page is relayed through the service (footer says "opened remotely") | the same people, once paired; needs the monitor on 1.5 |
| the server itself | Start menu › SI Remote Dashboard (footer says "opened on this server") | a Windows administrator of that server |

Downloading CSV files works in a normal browser and in the portal, not inside the phone app.

### Rules (enforced by the monitor every 2 seconds)

**Program limits**, for example `tally.exe`, 1 copy per user (the default for everyone), with an optional whole-server limit such as the Tally licence count.
- *Close the new copy*: an extra copy is closed within its first 60 seconds and the user gets a message. A copy running longer is never closed; its user is warned instead, so no work is lost.
- *Warn only*: message only.
- New servers start with Tally limited to 1 copy per user.
- **Per user**: in *Users and permissions* each program has its own column. Choose *Default*, *Not allowed*, 1–5 copies or *No limit* for any user. Users with *No limit* are also never closed for the whole-server limit.

**Browser memory**, written as machine policies under `HKLM\SOFTWARE\Policies`, re-applied every 10 minutes:

| Setting | Registry values |
|---|---|
| Chrome Memory Saver (moderate / balanced / maximum) | `Google\Chrome` `HighEfficiencyModeEnabled=1`, `MemorySaverModeSavings=0/1/2` |
| Edge sleeping tabs (30 s to 12 h) | `Microsoft\Edge` `SleepingTabsEnabled=1`, `SleepingTabsTimeout=<seconds>` |
| Close browsers fully | Chrome and Edge `BackgroundModeEnabled=0`, Edge `StartupBoostEnabled=0` |

Users see these after restarting the browser.

**Users and permissions** (the 1.6 workspace, folders, working hours and allowed PCs are described under "Users & access: what each person sees" above)
- For everyone (defaults):
  - **Copy from the server to users' PCs** and **Paste from users' PCs into the server**, each set separately: *Off*, *Text only*, *Text and images* or *Everything* (Everything also allows copying files through the clipboard).
  - Users' PC drives, i.e. copying files from their PC (`fDisableCdm`), and users' printers (`fDisableCpm`).
- Per Windows user, each overriding the default:
  - **Can sign in** off: the user is warned and signed out a few seconds after signing in; a disconnected session of theirs is closed.
  - **Copy to PC** and **Paste into server**, separately. For example: nobody may copy data out, but one user may paste text in.
  - One column per limited program (see above).
- How it is applied:
  - Machine-wide: `SCClipLevel` (server → PC) and `CSClipLevel` (PC → server) under `HKLM\SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services`, set to the most permissive level any user needs.
  - Each signed-in user gets their own stricter level in their profile (the same value names under their `HKEY_USERS\<SID>`). Windows uses the stricter of the two, from the user's next sign-in or reconnect.
  - *Off* in both columns also stops that user's clipboard program (`rdpclip`) at once.
- **Separate copy and paste need Windows Server 2022 with the July 2024 update or newer** (build 20348.2582+), Windows 11 22H2/23H2 with the June 2024 update, or Windows 11 24H2 / Server 2025. On older Windows the dashboard shows a notice, and any *Off* acts as off in both directions.
- Do not block the Windows account you use to manage the server.

**Remote Desktop port** (the server's RDP port, read from the registry; set on the **Security** tab, with the safety net described above)
- *Open to the internet*: as Windows leaves it. Anyone can try passwords; failed attempts show in the sign-in history with the attacker's address.
- *Only from these addresses*: IPv4 addresses or ranges (e.g. `45.249.164.0/24`). **Add addresses users signed in from** fills in the public addresses from the last 30 days of sign-ins.
- *Closed: SI Remote only*: recommended once every user connects through SI Remote.
- Done with a Windows Firewall block rule `SI Remote - public RDP` (TCP and UDP) covering every address except the allowed ones and the server itself, so the private connection keeps working. It is not applied while the link service is stopped, so the server cannot be locked out by mistake. Blocked repeat offenders use a second rule, `SI Remote - blocked addresses`.

Every closed program, warning, sign-out and rule change is listed under **Rule actions** with who did it, including changes made from a phone or the portal.

Security of the dashboard:
- The monitor listens on `127.0.0.1` only.
- A request must come from one of the three ways above: a valid provider token for that dashboard (browser), a request the service relayed for a signed-in device, or a one-time link made on the server itself (only a Windows administrator of that server can make one). For the first two the person must be a super-admin or an admin of that server; the relayed request carries their e-mail and role, which the monitor checks again.
- Changing rules also requires the request to come from the dashboard page itself (same-site checks, both directly and through the service).

Users arrive through the private connection, so Windows records their address as `127.0.0.1`; the dashboard shows the PC name each session came from instead.

## What is hidden, and what is not

SI Remote no longer shows the name of the company that provides the private connection:
- The connection program is shipped and installed as `middleman.exe` and runs inside the services **SI Remote Link** (server) and **SI Remote Connector** (PC).
- Text the connection program prints is cleaned before SI Remote logs it or shows it. Setup screens, errors, logs, e-mails, the console, the portal, the dashboard, the Windows Admin option and the phone app use neutral words ("private connection", "link service", "the service").
- Version 1.4's service `Cloudflared` and its `C:\Program Files\cloudflared` folder are removed when a server is updated.

What cannot be hidden, so you can tell customers the truth:
- `middleman.exe` is the provider's own program with a new file name. Its file properties and the text inside it are unchanged, and running it with `--version` identifies it. Editing a third-party executable is not reliable and is not done.
- The provider's network is visible from outside: a server's outbound connections go there, and each server's address is a DNS alias that points to a provider-owned name.
- The provider's sign-in page appears for super-admins who approve a server or use the browser console, and for anyone who opens a server's own dashboard address in a browser. Admins who use paired devices do not see it.
- The program that SI Remote starts needs a few settings under the provider's own names (for example the environment variables that carry the keys, the `access rdp` command on user PCs and the `tunnel … run` command on servers). They are visible to a Windows administrator on that PC or server, not to ordinary users.
- Words stored inside the compiled programs (for example the sign-in token issuer address the monitor checks) are visible to someone who takes the exe apart.

## Limits to know

- A Windows administrator on a server can stop the monitor service or edit its files. The console then shows the server as **Offline** after 15 minutes, which is the signal to check it.
- Blocking a user in the dashboard works on their Windows account on that server. Blocking a PC in the console works on that PC everywhere. Use both when someone leaves.
- Copy and paste control covers Remote Desktop's own clipboard and drive sharing. It cannot stop someone photographing the screen or retyping text.
- A device pairing code is as strong as the person it is given to: it works once for 15 minutes and the owner is e-mailed when it is used. A lost phone or PC is removed from **Devices** at once.
- The remote dashboard needs the server online and its monitor on 1.5; the 1.6 tabs (Network, PCs and USB, Users & access, Security) need it on 1.6. Offline servers show "The server did not answer in time"; the dashboard of a server still on 1.4 says to update it.
- The provider's free access plan allows 50 signed-in people per month. PCs and paired devices do not count; people who use the provider's sign-in page do.
- **The provider's access service allows 50 service tokens per account** (more only on its Enterprise plans), and every PC set up with SI Remote uses one of them. So about 50 PCs can be set up in total, across all servers; the 51st setup fails with an error. The paid Workers plan does not change this. For more PCs, ask the provider about an Enterprise plan (priced by quote) or have SI Remote redesigned so that PCs share keys (blocking one PC would then work differently). The number in use is under Zero Trust › Access › Service Auth. It was taken from the provider's published limits page on 24 October 2026 and could not be tried against your account. The 50 signed-in people per month above is a different limit.
- **Cloudflare account limits cap how many servers one account can hold.** Each server uses 2 access applications (limit 500 per account, so about 249 servers; one application can cover up to 50 host names, which would lift this) and 2 DNS records in the domain's zone (a free zone created after 1 September 2024 allows 200 records, so about 100 servers; an older free zone 1,000; the Pro plan, $20 a month billed yearly, 3,500). Tunnels: 1,000 per account, then $4.50 per extra tunnel a month. Read on 24 October 2026 on the provider's limits pages.
- **Cloudflare's terms and selling SI Remote.** Its self-serve agreement (section 2.2.1) says that unless Cloudflare allows it in writing you may not sell access to the services to a third party, sign up for the services on behalf of a third party, or use them to provide a virtual private network or similar proxy service, and its Zero Trust terms (section 2.2) say Zero Trust may not be resold without written permission. Its agency programme covers only website plans and forbids hiding that Cloudflare is the provider. Get Cloudflare's permission in writing before selling SI Remote to customers (read on 24 October 2026; this is not legal advice).

**New in 1.6**
- **1.6 compiles, but has not been run on a real server, PC or phone yet.** The Windows programs were built on the developer PC on 26 October 2026 with `BUILD-1.6.cmd`: no errors and 23 warnings (22 notices about a WindowsBase version conflict from the WebView2 package and one name-hiding notice, none serious). The phone app (Dart) has not been compiled: run `flutter analyze` and `flutter test` in `mobile` first and expect to paste back a few errors. What has run: the cloud service's tests (all passing) and the admin window in a real browser against a mock server (all passing). Nothing was tried on a real server, a real domain or a real phone.
- **The Network tab sees only what the server sees.** It scans the networks the server itself is connected to. A server in a data centre, or on another network than the office PCs, lists only itself (and what is around it). Showing the office from there needs SI Remote on a machine inside the office, which 1.6 does not offer.
- **The workspace "hides and blocks"; it is not a security boundary.** It removes the desktop, the Start menu and other drives, and blocks Task Manager, Command Prompt, PowerShell, Run, Registry Editor and Control Panel. A program you offer in the workspace can still open files and start things of its own (for example through a file dialog or a "run" feature in that program), so offer only programs you trust and use Windows permissions on folders for anything that must be strict. The same applies to the people who use a server through SI Remote's workspace as to those on the normal desktop: they are still limited by what Windows permissions allow.
- **A new workspace person sees Windows Explorer for a moment at their very first sign-in**, until SI Remote switches the running shell over (a few seconds). From then on the workspace starts straight away.
- **Things that need a real server to prove.** The workspace taskbar reserves its screen edge with Windows' app-bar calls and the work-area setting, and was never tried with Explorer replaced; the hand-over between workspace and Explorer (including the fall-back to Explorer when the workspace cannot start), folders shown as drives, the read-only folder permission, USB blocking on a real stick, the start of the admin window (WebView2) from the single-file program, and sign-in names on a domain were all written from documentation and never run. Test every one with a spare account before relying on it, and keep a way in that does not depend on SI Remote (the status screen's **If you are locked out** steps).
- **The admin windows are not sharp on high-resolution screens.** The Windows programs are not DPI-aware, so the admin window is scaled as a picture and text looks slightly soft. Use the browser or the phone app for a crisp view.
- **USB control is a Windows setting on the PC.** A Windows administrator on that PC can undo it; the PC puts it back at its next check-in (5 minutes). A drive that is already plugged in when you change the setting may keep working until it is unplugged. It controls only PCs that have SI Remote.
- **WebView2.** The admin window inside the Windows programs (Admin option, **Open dashboard** on the server) needs the Microsoft WebView2 runtime. Current Windows 10 and 11 have it; on a server without it the program offers to install it, which needs internet access. The phone app has its own web view.
- **Windows domains are untested.** Accounts are looked up by name, domain accounts and the domain's Administrators group are handled, and settings that domain policy keeps changing back are shown as controlled by domain policy, but this was never tried on a real domain controller or member server. Test with one spare account first. On a domain controller there are no local accounts: people are domain accounts.
- **Working hours use the server's clock and time zone.**
- **SI Remote's own use** is designed to stay under about 2% of one core and 200 MB on a 50-user server (the scan, the samplers and the web page all sleep between short jobs). The Details tab shows the real figures for each server; check them on the first server.
- **Not in 1.6**: the managed-service screens that were drawn (per-company overview, tickets, reports) are a separate group of work and were not built.

## Old servers (version 1)

They keep working with their existing shared key. "Import old servers" in the console lists them (marked *Old version*). To get monitoring, rules and per-PC control, run the new `ServerSetup.exe` on the server, tick **Replace the existing connection service**, and give users the new key. The server gets a new entry; remove the old entry in the console to delete its old connection and address.

## Removing things

- **A server**: console › server › Remove server (type its address name to confirm), or the same in the phone app. This deletes its connection, addresses, access settings and every PC's token. Then take SI Remote off the server itself: open Server Setup and click **Uninstall…** (red, bottom left of the first screen; it shows while SI Remote is on the server and is hidden while a request waits for approval or a setup or update runs), or run `SIRemoteServer.exe --remove` (in `C:\Program Files\SIRemote Server\`). Both ask once, with **No** as the pre-selected answer, and then:
  - gives people in the SI Remote workspace the normal Windows desktop again (it undoes exactly what SI Remote wrote for them, also for people who are signed out right now: it opens their Windows settings file for a moment, takes SI Remote's entries out and closes it again), and removes the read-only permissions it added to folders;
  - deletes SI Remote's firewall rules, so the Remote Desktop port is open the way Windows has it set: check the firewall afterwards if you want it closed;
  - stops and deletes the usage monitor and the link service, and the Start-menu shortcut;
  - deletes the data folder, the registry settings and the program folder. A file that is still in use is deleted when Windows restarts; the window lists anything left, and `C:\ProgramData\SIRemote\server-setup.log` has the details.
  - **The program folder stays only when someone could not be cleaned.** If SI Remote cannot open the settings file of a signed-out person (it is in use, or their profile lives on a separate profile disk), the window names that person (by name, or by the account's SID when Windows cannot name it) and the program folder stays in `C:\Program Files\SIRemote Server\`. Windows still starts SI Remote's program as their shell: at their next sign-in it finds no workspace, removes the shell entry and starts the normal desktop. Windows keeps the other entries (hidden drives, blocked programs) read-only to that person, so an administrator has to take them out with the commands below. Delete the program folder after each of these people has signed in once.

  When the removal is done, Server Setup closes. If the program will not start, do it by hand in Command Prompt as administrator. Run the removal (**Uninstall…** or `--remove`) first when you can: if you delete the program folder by hand, every workspace person who is signed out has a Windows shell that no longer exists, and what they get at the next sign-in is up to Windows (often a blank screen). To repair one such account, sign in as an administrator and, with that person signed out, run (replace the profile folder; `SIR` is just a temporary name):
  ```
  reg load HKU\SIR C:\Users\NAME\NTUSER.DAT
  reg delete "HKU\SIR\Software\Microsoft\Windows NT\CurrentVersion\Winlogon" /v Shell /f
  reg delete "HKU\SIR\Software\Microsoft\Windows\CurrentVersion\Policies\Explorer" /v NoViewOnDrive /f
  reg delete "HKU\SIR\Software\Microsoft\Windows\CurrentVersion\Policies\Explorer" /v NoDrives /f
  reg delete "HKU\SIR\Software\Microsoft\Windows\CurrentVersion\Policies\Explorer" /v NoRun /f
  reg delete "HKU\SIR\Software\Microsoft\Windows\CurrentVersion\Policies\Explorer" /v NoControlPanel /f
  reg delete "HKU\SIR\Software\Microsoft\Windows\CurrentVersion\Policies\Explorer" /v NoDesktop /f
  reg delete "HKU\SIR\Software\Microsoft\Windows\CurrentVersion\Policies\Explorer" /v DisallowRun /f
  reg delete "HKU\SIR\Software\Microsoft\Windows\CurrentVersion\Policies\Explorer\DisallowRun" /f
  reg delete "HKU\SIR\Software\Microsoft\Windows\CurrentVersion\Policies\System" /v DisableTaskMgr /f
  reg delete "HKU\SIR\Software\Microsoft\Windows\CurrentVersion\Policies\System" /v DisableRegistryTools /f
  reg delete "HKU\SIR\Software\Policies\Microsoft\Windows\System" /v DisableCMD /f
  reg unload HKU\SIR
  ```
  The `Shell` line makes Windows start the normal desktop again; the other lines take out the hidden drives, the blocked programs and the Task Manager, Command Prompt and Registry Editor limits (deleting the whole `DisallowRun` key also removes blocked-program entries that a Group Policy added; Group Policy puts them back at the next sign-in). The full list of what SI Remote writes for a person is in `docs\CONTRACT-1.6-windows.md` §5.2. The removal commands:
  ```
  sc stop SIRemoteMonitor & sc delete SIRemoteMonitor
  sc stop SIRemoteLink & sc delete SIRemoteLink
  netsh advfirewall firewall delete rule name="SI Remote - public RDP"
  netsh advfirewall firewall delete rule name="SI Remote - blocked addresses"
  rmdir /s /q "C:\Program Files\SIRemote Server"
  reg delete HKLM\SOFTWARE\SIRemoteServer /f
  del "%ProgramData%\Microsoft\Windows\Start Menu\Programs\SI Remote Dashboard.lnk"
  ```
  A server still on 1.4 has the service `Cloudflared` instead of `SIRemoteLink`: `sc stop Cloudflared & sc delete Cloudflared`. Remove the server in the console as well, or it stays on the list as Offline.
- **An admin**: console › server › Admins › Remove. Their dashboard access ends within 5 minutes. Also remove their paired devices under **Devices** (super-admins see everyone's) so the phone or PC stops working at once.
- **A device**: **Devices** in the console, the phone app or the Windows Admin option › Remove.
- **A PC**: console › server › PCs › Remove, or uninstall SI Remote on the PC. On the PC, run `UserSetup.exe` and click the red **Uninstall** (or run `UserSetup.exe --uninstall` for the Uninstall screen directly). Both ask for the administrator prompt. The PC unregisters itself, and its service, hotkey, USB helper, settings and program folder are deleted.

## Automatic updates (2.4, 2.7)

PCs, servers and (since 2.7) SI Remote Admin update themselves from files you upload in the console. Nothing is pushed: each PC asks at its check-in, each server at its heartbeat, SI Remote Admin when it starts and every 6 hours.

**One-time setup (operator):**
1. **R2 bucket**: R2 › Create bucket › name `siremote-files` (any location). Do not make it public and do not give it a custom domain: the Worker serves the files only to PCs and servers that prove who they are.
2. **Binding**: Worker › Settings › Bindings › Add › **R2 bucket** › variable name **`FILES`** › bucket `siremote-files` (see `worker/wrangler.toml`). Deploy the 2.4 `worker/worker.js`. The tables `releases`, `release_current` and `settings` are created on the first request.
3. Without the binding everything else keeps working; the **Program versions** page says the store is missing and no PC or server is offered anything.

**Using it (super-admins):** console › **Program versions** (`#/console/updates`). Upload `UserSetup.exe` (kind *user*), `ServerSetup.exe` (*server*) or `AdminSetup.exe` (*admin*) with the version built into the program (`out\version.txt`). The service computes the file's SHA-256 while it streams into the bucket. Click **Make current**. The page counts the PCs and servers on each version (from their last check-in or heartbeat). 2.7: the card **Who runs the current version** says per program "12 PCs on 2.7, 3 waiting (session open), 1 failed" (servers: waiting = for the night window or for people to sign out; admin apps: by the version they sent with their last update check), and the **Servers** card lists every server with what its monitor says (Downloading, Downloaded, waiting, Updating now, Update failed) and an **Update now** button for each server that is behind. **Withdraw** stops offering it; **Delete** removes a file that is not current. The **server update window** (default `02:00-05:00`, server local time) is a setting in D1 (`settings.update_window`).

**What a PC does** (`src/ClientSetup/ClientUpdate.cs`): the check-in answer carries `update:{user:{version,size,sha256}}` when the current *user* release is newer than the version the PC reported. The connector service downloads `GET /api/pc/release/user/<version>` (device headers, resumed with `Range` after a break) to `%ProgramData%\SIRemote\update\UserSetup-<version>.exe.part`, checks the SHA-256, renames it to `.exe`, and — once no remote screen is open on the PC (no live connection to any server's local port; checked every 10 minutes) — starts `UserSetup-<version>.exe --update-silent` as SYSTEM. That installs over `SIRemote.exe`, restarts the service and starts the hotkey and USB helpers again in every signed-in session. The folder is open to SYSTEM and administrators only, and the file is hashed again right before it is started. Everything is in `connector.log`; the installer of the version that is now installed is deleted at the next service start.

**What a server does** (`src/ServerSetup/Monitor/UpdateAgent.cs`): the heartbeat answer carries `update:{server:{version,size,sha256},window:"02:00-05:00"}`. The monitor downloads `GET /api/agent/release/server/<version>` (agent headers, `Range`) to `<DataDir>\update\ServerSetup-<version>.exe`, verifies it, and inside the window, when every session is disconnected (or on the fourth night regardless), starts `ServerSetup-<version>.exe --update-silent`: the monitor is updated and restarted and the link service refreshed, so people connected at that moment reconnect by themselves. One attempt per night, three at most; then the admins get an alert e-mail. The Details tab shows "Update to X downloaded, will install at …" (`/api/live` → `update:{pending,at,window}`), and the server's Activity gets "Updated to X" when it reports the new version.

**Limits and costs:** a Worker accepts request bodies up to 100 MB on the free plan (200 MB on the paid plan), so an upload is capped at 100 MB — the programs are about 90 MB, so keep an eye on the size; a build above 100 MB cannot be uploaded until the service is on the paid plan and the cap in `updates.part.js` is raised. R2's free tier is 10 GB stored, 1 million writes and 10 million reads a month, with no charge for data leaving the bucket; one release of each program is about 270 MB, and a PC's download costs one or a few reads (a resumed download is more), so hundreds of PCs cost nothing extra. Each download request is still a Worker request (the 100,000-a-day budget). A PC or server may make at most 60 download requests a day. Uploads use the Workers `crypto.DigestStream` (native hashing) and `FixedLengthStream`; the free plan's 10 ms CPU limit per request is not expected to be hit by streaming, but if an upload of a 90 MB file fails with an error from the platform, move the service to the paid plan ($5 a month) first.

**What people see (2.7):**
* **On a PC.** When the connector service is about to install, it writes `%ProgramData%\SIRemote\update\notice.json` (`{state, version, at}`; this one file is readable by Users) and waits 12 seconds. The per-user device helper (`SIRemote.exe --device`, running in every signed-in session) reads it every 10 seconds and shows a small notice bottom-right with the company logo, "SI Remote is updating to 2.7…", for 8 seconds; after the update the restarted helper shows "SI Remote was updated to 2.7" (or "could not be updated … keeps working as before"). Each state is shown once, and only while it is less than 30 minutes old. The next time the person opens the sign-in window it shows a thin green bar "Updated to 2.7" once. While a downloaded update waits because a remote screen is open, the sign-in window's bottom line says "An update is ready; it installs when you close SI Remote." The PC also reports `upd:{state, version}` in every check-in (downloading, ready, waiting, updating, failed) for the counts on Program versions.
* **In SI Remote Admin.** At start (once the saved sign-in is checked) and every 6 hours it asks `GET /api/a/release/check` and, when a newer AdminSetup is current, downloads it in the background to `%LocalAppData%\SIRemote\update\AdminSetup-<v>.exe`, checks the SHA-256 and shows a bar across the top: "SI Remote Admin 2.7 is ready. **Restart now** **Later**". Restart now closes the window and starts the new file with `--update`: it waits for the old window to end, copies itself over `%LocalAppData%\Programs\SI Remote Admin\SI Remote Admin.exe` and opens it again (same server, if the window was locked to one). Later: it is installed the next time SI Remote Admin starts, before the window opens. The bar never appears while a pairing or sign-in is under way. No Windows administrator permission is needed. Phones are never offered the Windows program.
* **On a server.** The program window and the dashboard's Details show "Update to X downloaded, will install at …" as before. Ten minutes before the night window opens, Windows administrators signed in get a message box (it closes by itself after a minute): "The SI Remote service on this server will update at 02:00; sessions are not interrupted." (on nights when it waits for everyone to sign out, it says "… at 02:00 once nobody is signed in …"). Nobody else is told; with no administrator signed in nothing is shown. **Update now** (super-admins, Program versions → Servers): the server picks it up within a minute or two (the poll answer asks for an early heartbeat; the heartbeat answer carries `installNow` once); with nobody signed in it installs straight away, outside the window; with people signed in each of them gets "… will update in 5 minutes …" and it installs 5 minutes later.
