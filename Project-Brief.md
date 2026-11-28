# Advanced SiRemote — project brief

State of the product, **SI Remote 1.6**, as of 24 October 2026. It grows from 1.5 (`E:\SIRemote-v3`, untouched) and 1.4 (`E:\SIRemote-v2`, untouched); the 1.6 code is in the new sub-folder `E:\SIRemote-v3\SIRemote-1.6` (nothing inside `E:\SIRemote-v3` itself was changed) and in `SIRemote-1.6-source.zip`. This file names the service provider on purpose, so keep it private: nothing a customer sees does (see "Hiding the provider's name").

**1.6 compiles, but has not been run on a real server, PC or phone yet.** The workspace it was written in cannot build .NET or Flutter, so the C# and Dart were first checked with custom tools and read line by line by independent reviewers. On 26 October 2026 the C# was built on the developer PC for the first time (`BUILD-1.6.cmd`): no errors and 23 warnings (22 notices about a WindowsBase version conflict from the WebView2 package and one name-hiding notice in `ShellPanel.cs`, none serious). The Flutter phone app has not been compiled (`flutter analyze` and `flutter test` are still to do). The cloud service 1.6 is deployed and in use; the new Windows programs had not been installed on a server or PC when this was written. What *was* run: the Worker's automated tests (389 checks, all passing) and the admin window in a real browser (Chromium through Playwright, 97 checks against a mock server, all passing).

## What the product is

Solution Infotech's tool for giving customers' users Remote Desktop (RDP) access to Windows servers **without exposing the server's IP or RDP port**, plus per-server usage monitoring and control.

- Each server runs a Cloudflare Tunnel that connects **outwards** to Cloudflare. The server gets a private address such as `acme-vps1.shavi.in`. The IP can change without breaking anything. The connection program is shipped as `middleman.exe` and runs inside the Windows service `SIRemoteLink` ("SI Remote Link").
- Users' PCs run a small client that opens a local port (13389) through Cloudflare Access to that address. They press **Ctrl + Alt + Q** to open the remote desktop.
- A central **Cloudflare Worker** at `provision.shavi.in` approves new servers, creates every Cloudflare resource and runs the web console. It signs admins' devices in (pairing codes), serves the admin window (console and web portal), relays the admin window's requests to the servers, receives the PCs' check-ins and e-mails alerts.

## What 1.6 adds (the request of 23 October, and what followed)

| Request | What was built |
|---|---|
| Every device on the office network | **Network** tab. The server's usage monitor scans the networks it is connected to (ARP sweep, names, maker, type guess) at start, every 5 minutes and on **Scan now**; the list shows PCs with and without SI Remote, printers, cameras, phones, the router; new devices are flagged until marked known; CSV. |
| No web address in the apps; the whole console in an in-app view | **One admin window** (`web/` → `web/portal.html`): the same page in the web console, the web portal, the Windows **Admin** option and **Open dashboard** on the server (WebView2, no address bar, no menus, no dev tools, navigation locked), and the phone app (web view). No program, page or e-mail shows or copies a web address of the service or a monitor. Super-admins keep the browser console. |
| Pen-drive control | **PCs** tab: per PC with SI Remote, **USB drives** Allow / Read only / Block, several PCs at once. The PC applies it with Windows policy values and a small notice (`--usb-watch`). |
| Per-user control for RDP users | **Users & access**: per Windows account, *Full desktop* or the *SI Remote workspace* (only chosen programs as tiles; two looks, centre panel + right taskbar or side panel + bottom taskbar; folders shown as drives, read-write or read-only; all other drives hidden and blocked); working hours, allowed PCs, open at sign-in, sign out now; notices for the person. Administrators are never restricted. |
| (Lock-out discussion) | **Security** tab: close the RDP port only after a test and a 5-minute confirmation; link watchdog; port rule check; emergency access (30 minutes); repeat offenders blocked for 24 hours; people who signed in without SI Remote; e-mail alerts; recovery commands in Server Setup; the red **Uninstall…** button in Server Setup (and `--remove`) takes SI Remote off a server and undoes what it changed; Client Setup's start screen has the same button for a PC. |
| Cost control | PCs report every `PC_IDLE_SECONDS` (default 300), and every 15 seconds only while an admin has the **PCs tab** open or just changed a USB setting. |

Not built (drawn as a separate group "after 1.6", see `managed-server-ideas.md`): the managed-service screens (alerts, backups, user management, manager status page, monthly report; phone alerts and status).

The standing rule of this project: no application code before the owner has approved both the admin and the end-user design. The designs were published on 24 October ("SI Remote 1.6 UI/UX proposal", 27 boards); the owner's message "complete full code" of 24 October 00:33 IST was taken as that approval and the instruction to build all of 1.6.

## Roles

| Role | Who | Can do |
|---|---|---|
| Super-admin | `admin@solutioninfotech.in`, `marketing@solutioninfotech.in` and `support@solutioninfotech.in` only; fixed in the Worker (`SUPER_ADMINS`) and in `Common.cs` (`AppInfo.SuperAdmins`) | Everything an admin can do, on every server, plus: approve new servers, assign or remove admins, rename or remove servers, discard unfinished setups, import v1 servers, full activity log, make pairing codes for other admins, remove any device, see a server's Remote Desktop address (Details tab) |
| Admin | An e-mail a super-admin assigns to a server | That server's whole admin window (dashboard, Network, PCs and USB, Users & access, Security), activity, client key (copy, e-mail, replace) and PCs (block, allow, remove); their own devices. Never sees the server's address or port |
| End user | A PC set up with ClientSetup | Connect to their one server; with a workspace rule, see only what the administrator allowed |

## Components

| Part | Tech | Where |
|---|---|---|
| `ServerSetup.exe` | C# .NET 8 WinForms, self-contained single file, about 90 MB. The installed copy `SIRemoteServer.exe` also runs as the monitor (`--monitor`), the link service (`--link`, from the copy `SIRemoteLink.exe`), the admin window of the server (`--dashboard`), `--remove`, the workspace shell (`--workspace`) and notice windows (`--notice <file>`). `app.manifest` is `asInvoker`; `Program.Main` asks for Windows administrator permission itself for the modes that need it | `src/ServerSetup` |
| Link service | Windows service `SIRemoteLink` runs `middleman.exe` (embedded from `bin\middleman.exe` at build time) from `C:\Program Files\SIRemote Server\link\`. The connection key is in `HKLM\SOFTWARE\SIRemoteServer\Link` and reaches the program through its environment, never a command line | `Link.cs` |
| Usage monitor | Service `SIRemoteMonitor`. Besides sampling it polls the Worker for the admin window's requests. Modules: `NetworkApi`/`NetworkScanner`, `AccountsApi`/`Identity`/`AppCatalog`, `SecurityApi`/`SecurityManager`/`Offenders`/`Firewall`, `LiveExtras`/`OwnUse`; `Enforcer` (rules every 2 s) calls `WorkspaceHost.Tick` | `src/ServerSetup/Monitor` |
| Workspace | `WorkspaceHost` (per-person shell value and restrictions in the person's hive while it is loaded, takeover of a running session, folder deny permissions, working hours, allowed PCs, ledgers `workspace-applied.json` and `folder-acl.json`), `Notices`, `SessionLauncher`; the shell programs `ShellApp`/`ShellForm`/`Taskbar`/`NoticeApp` run as the person (native WinForms, not a web page) | `src/ServerSetup/Workspace` |
| Admin window | One page built from `web/src/js/*.js` and `styles.css` by `web/build.mjs` into `web/portal.html` (modes `console`, `portal`, `local`/`own` by meta tags); embedded in `worker.js` and in the server exe | `web/` |
| `ClientSetup.exe` | C# .NET 8 WinForms. Start screen; End user installs service `SIRemote` ("SI Remote Connector", wraps `middleman.exe access rdp`; also checks in and applies USB policy) and per-user processes (`Ctrl+Alt+Q`, `--usb-watch`); Admin shows the admin window in WebView2 (`PortalForm`), key in `%LocalAppData%\SIRemote\admin.dat` (DPAPI) | `src/ClientSetup` |
| Phone app | Flutter, Material 3, Android first. Packages `http`, `flutter_secure_storage`, `webview_flutter`. Screens for servers, Network, PCs and USB, Users, Security, approvals, activity, devices; the full admin window in a web view. Version 1.6.0+1 | `mobile/` |
| Shared | Theme, widgets, logging, process and service helpers, `Env.Scrub`, `WebViewRuntime`, `Secrets.cs` (domain, Worker URL, AES key; private) | `src/Shared` |
| Worker | JavaScript, KV `REQS`, D1 `DB`, Send Email `MAILER`. `main.part.js` + `admin.part.js` + `helpers.part.js` + `web/portal.html` → `node build.mjs` → `worker/worker.js` (one file to paste) | `worker/` |
| Contracts and changelog | The binding descriptions of the service API (ending with an "As built" section), the page and the Windows programs, plus `CHANGES-1.6.md` (what changed, what the reviews found and fixed, what is unproven, rollout) | `docs/` |
| Legacy | The earlier PowerShell/IIS server-monitoring project, for reference | `legacy/` |

## How the main flows work

(Flows that did not change in 1.6 are as in 1.5: server setup with the 6-digit code, update, client key v3, admin devices and pairing codes, the relay. Short versions follow.)

**Server setup**: ServerSetup requests access → super-admins are e-mailed, the server shows a 6-digit code (never e-mailed) → a super-admin approves with the code → the Worker creates the Access apps, the tunnel, its ingress rules and two CNAMEs (rolling back on failure) → ServerSetup installs the link service and the monitor → `/api/complete` waits for a healthy connection and e-mails the client key.

**Update**: the setup program offers **Update to 1.x**; everything is kept. A 1.4 server moves to the new link service. The 1.6 update closes the monitor's data folder to ordinary users and puts nobody into a workspace.

**Client key v3**: AES-256-GCM, additional data `SIRK1`, contents `{v:3, h, n, p: 13389, s, e}`. ClientSetup calls `/api/enroll` and receives its own service token (`HKLM\SOFTWARE\SIRemote\Token`).

**Admin devices**: pairing code (`ABCD-EFGH`, 15 minutes, once) → `POST /api/a/pair` → device key `sirt_…` (hash stored); `Authorization: Bearer` on `/api/a/*`; the web portal `/a` by a 60-second ticket and a 12-hour cookie. Access covers only `/approve` and `/console`; `/api/*`, `/api/a/*` and `/a/*` are public by design and protect themselves.

**Relay**: the monitor polls `POST /api/agent/poll` (idle every `POLL_IDLE_SECONDS`, default 20; every 2 s for 3 minutes after an admin opens the server) and answers with `POST /api/agent/relay-result`. Relayed in 1.6 as well: `/api/network`, `/api/accounts`, `/api/account`, `/api/settings`, `/api/apps`, `/api/browse`, `/api/session`, `/api/security`. Answers are gzipped, stored 10 minutes, repeated GETs are served from a copy (live and rules 8 s, network 20 s, security 4 s, charts and histories 45 s, apps 120 s). The monitor must be on 1.6 for the new routes (409 "Update it to 1.6" otherwise).

**PC check-ins (new)**: `POST /api/device/ping` → `{status, usb, next}`. The PC sleeps `next` seconds (clamped 10–900): 15 while `relay_hot.pcs_until` is in the future (set by the PCs tab through `POST …/wake {pcs:true}`, and by a USB change), otherwise `PC_IDLE_SECONDS` (default 300, 60–600). The Worker writes a PC's last-seen time at most every 8 minutes. Any other page's wake only heats the monitor (`until_at`).

**USB**: `devices.usb` (allow | ro | block), `usb_applied`, `usb_at`, `client_ver`; the PC reports `usb` and `ver` in its ping and the Worker sets `usb_applied`. On the PC the service writes `HKLM\SOFTWARE\Policies\Microsoft\Windows\RemovableStorageDevices` values (`Deny_Read/Write/Execute` in the removable-disk and portable-device keys), `StorageDevicePolicies\WriteProtect` and `USBSTOR\Start`, and keeps the last mode in `HKLM\SOFTWARE\SIRemote\Usb`; it never changes the setting when it cannot reach the Worker.

**Workspace**: a rule with `mode: "workspace"` for a non-administrator makes the monitor write `Winlogon\Shell = "SIRemoteServer.exe" --workspace` and the restrictions (`NoViewOnDrive`, `NoDrives`, `NoRun`, `NoControlPanel`, `NoDesktop`, `DisallowRun`, `DisableTaskMgr`, `DisableRegistryTools`, `DisableCMD`) in that person's hive **while it is loaded**; at first sign-in Explorer is killed and the shell is started. A ledger makes switching back to Full desktop remove exactly what was written (the monitor does it while the person's hive is loaded; the person themselves can remove only the shell value). If the shell is missing for 20 s the host retries (3 times per 5 minutes), then falls back to Explorer. Read-only folders get a deny permission (ledger `folder-acl.json`).

**Security**: the state machine in `SecurityManager` (pending close, link watchdog, rule check every 10 minutes, emergency access, repeat offenders) is described in `docs/CONTRACT-1.6-api.md` §3.4. Alerts reach the Worker in the heartbeat (≤ 5 per report, e-mailed to super-admins and the server's admins, at most 12 mails per server per hour); the Worker adds a key-expiry warning 14 days ahead.

**Rules (1.5, unchanged)**: program limits, browser memory, copy and paste per direction and per user, drives and printers for everyone, can-sign-in; enforced every 2 seconds; stored in `C:\ProgramData\SIRemote\monitor\policy.json`.

## Hiding the provider's name

Done: the connection program is `middleman.exe` everywhere (bundle, install folders, process name); services, logs, e-mails, console, portal, admin window, Windows programs and the phone app use neutral words and no web address; `Env.Scrub` rewrites any provider word in child-process output; the Worker's and the page's tests check that no provider word, and not even the word "tunnel", appears in user-visible output.

Cannot be hidden (told in `README.md`):
- `middleman.exe` is the provider's program renamed: its file properties, its internal text and `--version` are unchanged.
- Outbound connections go to the provider's network, and each server's address is a DNS alias that points to a provider-owned name.
- The provider's sign-in page still appears for super-admins approving servers or using the browser console, and for anyone opening a server's own monitor address in a browser. Paired devices avoid it.
- The program needs a few settings under the provider's own names (environment variables, the `access rdp` command on PCs, the `tunnel … run` command on servers); only a Windows administrator on that machine can see them.
- Literals compiled into our own exes are visible to someone who takes the exe apart. The Worker's own source and Cloudflare dashboard obviously still name Cloudflare; this brief and the README do too.

## Cloudflare setup it depends on

- **API token permissions**: Tunnel Edit; Access: Apps and Policies Edit; Access: Service Tokens Edit; DNS Edit on `shavi.in`.
- **Access app** covering `provision.shavi.in/approve` and `/console` **only** (policy Allow · Everyone; session 1 month; audience tag in `ACCESS_AUD`).
- **Worker variables**: `ACCOUNT_ID`, `ZONE_ID`, `ZONE_NAME`, `ACCESS_TEAM`, `ACCESS_AUD`, `MAIL_FROM`, `BASE_URL`, optional `MONITOR_SESSION`, `POLL_IDLE_SECONDS`, `RELAY_WAIT_MS`, `RELAY_STEP_MS`, and new `PC_IDLE_SECONDS`. Secrets: `CF_API_TOKEN`, `CLIENT_KEY`. Bindings: `REQS` (KV), `DB` (D1), `MAILER`.
- **E-mail**: Send Email only reaches verified destination addresses. Alert e-mails go to the super-admins and the server's admins, so each admin's address must be verified in Email Routing, or they are skipped.
- D1: tables are created automatically; a 1.5 database gets the columns `devices.usb`, `usb_applied`, `usb_at`, `client_ver` and `relay_hot.pcs_until` once (tolerant of a second copy doing it at the same moment).

## Build and test

- On the developer PC the 1.6 code is a sub-folder of the 1.5 folder, so there are two `build.cmd` files: the one in `E:\SIRemote-v3` builds the **old 1.5 code** (and still names the result `1.<revision>`); build 1.6 with `E:\SIRemote-v3\BUILD-1.6.cmd` (it runs the `build.cmd` inside `SIRemote-1.6`; output in `SIRemote-1.6\out`). On 26 October 2026 the programs in `E:\SIRemote-v3\out` (`ServerSetup1.7.exe`, `ClientSetup1.7.exe`) were found to be 1.5 code (their debug files list `AdminForm.cs`, `ServerView.cs`, `DevicesForm.cs` and no `PortalForm.cs` or `RemoveApp.cs`), and `SIRemote-1.6` had no `out` folder and no `build.log`, so it had not been built. The same day it was built with `BUILD-1.6.cmd`: no errors, 23 warnings; `SIRemote-1.6\out\ServerSetup.exe` and `ClientSetup.exe` (about 90 MB each, version 1.6). The build raised `version.txt` on the PC to 7, so the next build there is labelled 1.7, the same label the old-code build in `E:\SIRemote-v3\out` already carries: the label alone does not show which code a program has (the real 1.6 has the Network tab in its admin window). Server Setup offers “Update to <its own version>” whether the installed label is lower, equal or higher, so a real-1.6 program can be installed over an old-code one.
- `build.cmd` needs the .NET 8 SDK and `bin\middleman.exe`. It also builds `web\portal.html` when Node.js 18+ is installed (otherwise it uses the one in the folder). Version is `1.<revision>` from `version.txt` (now 9, so the next build is **1.9**). The build to install is **1.8** (`E:\SIRemote-v3\INSTALL-THIS-1.8`, 26 October 2026): the same code as 1.6 plus a renamed member in `ShellPanel.cs`, numbered above the old-code 1.7 so the two cannot be confused. The old code's outputs and `build.cmd` in `E:\SIRemote-v3` were renamed `OLD-1.5-…`.
- Phone app: `mobile\setup-android.ps1`, then `flutter analyze`, `flutter test`, `flutter build apk --release`. Version 1.6.0+1.
- Worker: `node web/build.mjs`, `node worker/build.mjs`, `sh worker/test/run.sh` (needs Node 22.5+): 389 checks against mocked Cloudflare, KV, D1 and e-mail. They include the 1.5 flows, the 1.6 routes, USB and PC check-in timing, alerts, the upgrade of a 1.5 database, and the "no provider word" rule.
- Admin window: `web/test/portal.spec.mjs` (Playwright with Chromium; not shipped as a requirement): 97 checks against a mock server at desktop and phone widths, including that the PCs tab alone asks for fast check-ins.
- Static checks of the C# and Dart (`/home/claude/tools`, not shipped): brackets, references to the code base's own types, missing `using`s, duplicate type names. Several independent reviewers each read a share of the C# line by line as a compiler would; what they found and what was fixed is in `docs/CHANGES-1.6.md`.

## Status (24 October 2026, updated 26 October)

- 1.6 is written and checked as above. Since then (26 October): the C# built on the developer PC without errors; the cloud service 1.6 is deployed and in use; the new Windows programs were not yet installed on a server or PC; the phone app is not compiled.
- **Open on 26 October:** (a) a PC could not connect even with Ctrl + Alt + Q after the update to 1.6; the exact message from `mstsc /v:127.0.0.1:13389` on that PC is still needed. (b) On the server Minchem1 the Network, Users & access and Security tabs answered “That did not work (error 404)”: its usage monitor was built from the old 1.5 code and only carried a 1.6/1.7 label, so it does not know the new routes. The fix is to install the real 1.6 build (Update) and look again; not yet confirmed.
- Suggested rollout: (1) deploy `worker/worker.js` (1.5 programs keep working); (2) `BUILD-1.6.cmd` (done on 26 October, no errors), `flutter analyze`, `flutter test`; (3) update ONE server, open every tab of its admin window, test the workspace with a spare account, then the Security tab with the port still open; (4) update the other servers; (5) update PCs.
- **Observed on a live server (23 October)**: continuous RDP password-guessing from the internet (usernames such as Administrator, admin2, vendas10, monitoramento); users still connect directly by IP. Next step there: install 1.6, set the RDP port to "Only from these addresses", then close it with the Security tab's test once everyone uses SI Remote.
- Still owed by the owner: whether the server is a domain controller or a member server and whether the office PCs are domain members; `connector.log` and `client-setup.log` from the PC with the Remote Desktop "internal error" after client setup; the sign-in history CSV; where the servers live (decides whether the Network tab sees the office); the four managed-service confirmations in `managed-server-ideas.md`.

## Known limits

- The 1.6 C# compiles (built on Windows on 26 October 2026, no errors) but has not been run on a real server or PC; the Dart phone app has not been compiled or run.
- A Windows administrator on a server can stop the monitor (the console shows Offline after 15 minutes) and can change what the workspace hides; the workspace "hides and blocks" and is not a security boundary against someone who can run other programs.
- New workspace people see Explorer for a moment at their very first sign-in.
- Taking SI Remote off a server (`SIRemoteServer.exe --remove`) cleans the settings of workspace people who are signed out by opening their `NTUSER.DAT` for a moment under a temporary name (`reg load`/`reg unload`), because Windows makes the policy keys in a person's own settings read-only to that person (they can delete only the `Winlogon\Shell` value). For someone it cannot reach (file in use, profile on a profile disk) the program folder stays: their next sign-in starts the program as their shell, it finds no workspace, removes the shell value and starts the normal desktop, but the other limits stay until an administrator removes them. The result window names those people. Deleting the program folder by hand first leaves them with a missing shell (README, "Removing things", has the repair commands).
- After the monitor service starts, account answers (name, administrator check) arrive late. "No answer yet" must never mean "no workspace": `WorkspaceHost.Settled` is false while an answer is missing and then the host only adds (it deletes no files or registry values, makes no folder writable again, restores no desktop).
- Never tried on a real machine: the workspace taskbar's screen reservation with Explorer replaced, the hand-over between workspace and Explorer, folders as drives, the read-only folder permission, USB blocking on a real stick, WebView2 from the single-file exe, domain accounts. `docs/CHANGES-1.6.md` section 6 is the test list.
- USB control is a Windows policy on the PC: a local administrator can undo it (the PC puts it back at its next check-in); it covers only PCs with SI Remote; a drive already plugged in may keep working until unplugged.
- The Network tab sees only the networks the server is connected to; a server in a data centre sees no office devices.
- Windows domains (Active Directory) are untested: accounts by name, settings controlled by domain policy are shown as such.
- The admin window in the Windows programs needs the WebView2 runtime.
- Free Workers plan: 100,000 requests a day. Idle cost is about 4,600 per server and 288 per PC a day; an open admin page about 2,500 an hour (plus 240 an hour per PC while the PCs tab is open). See the README's request budget.
- Cloudflare Zero Trust free plan: 50 signed-in people per month (people using the provider sign-in page count; PC tokens and paired devices do not).
- **The provider's access service allows 50 service tokens per account** (more only on its Enterprise plans), and every PC set up with SI Remote uses one of them. So about 50 PCs can be set up in total, across all servers; the 51st setup fails with an error. The paid Workers plan does not change this. For more PCs, ask the provider about an Enterprise plan (priced by quote) or have SI Remote redesigned so that PCs share keys (blocking one PC would then work differently). The number in use is under Zero Trust › Access › Service Auth. It was taken from the provider's published limits page on 24 October 2026 and could not be tried against your account. The 50 signed-in people per month above is a different limit.
- **Cloudflare account limits cap how many servers one account can hold.** Each server uses 2 access applications (limit 500 per account, so about 249 servers; one application can cover up to 50 host names, which would lift this) and 2 DNS records in the domain's zone (a free zone created after 1 September 2024 allows 200 records, so about 100 servers; an older free zone 1,000; the Pro plan, $20 a month billed yearly, 3,500). Tunnels: 1,000 per account, then $4.50 per extra tunnel a month. Read on 24 October 2026 on the provider's limits pages.
- **Cloudflare's terms and selling SI Remote.** Its self-serve agreement (section 2.2.1) says that unless Cloudflare allows it in writing you may not sell access to the services to a third party, sign up for the services on behalf of a third party, or use them to provide a virtual private network or similar proxy service, and its Zero Trust terms (section 2.2) say Zero Trust may not be resold without written permission. Its agency programme covers only website plans and forbids hiding that Cloudflare is the provider. Get Cloudflare's permission in writing before selling SI Remote to customers (read on 24 October 2026; this is not legal advice).
- **Paid plan (prices read on 24 October 2026; check again):** $5 a month includes 10 million requests and 30 million CPU milliseconds; each extra million requests costs $0.30 and each extra million CPU milliseconds $0.02. The database and key-value store stay far inside their included amounts. 70 servers idle use about 9.7 million requests a month, so with some PCs and open admin pages the bill is about $5 to $7 a month. The free plan stops at 100,000 requests a day (21 idle servers, fewer with PCs); beyond that the service answers with an error until midnight UTC and servers, PCs and the console stop working.
- Only IPv4 allowlists for the RDP port; all IPv6 except loopback is blocked when restricted.
- CSV downloads do not work inside the phone app. The phone app has no push messages. No iOS build has been made (needs a Mac).

## Ideas after 1.6 (not built)

- The managed-service group (drawn): alerts to a manager, backups with proof, user management by request, a status page for the customer's manager, a monthly report; see `managed-server-ideas.md`.
- Self-update of the monitor and PCs; unattended PC install for many PCs; customer organisations in D1 and billing.
- An "access until" date for temporary users, viewing a session with consent, a one-time code at connect; MFA for super-admins in Access.
- Play Store release of the phone app and an iPhone build.
