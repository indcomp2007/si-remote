# SI Remote 1.6 — web page and phone contract

Read `CONTRACT-1.6-api.md` first. Design source of truth: `/tmp/claude-0/-home-claude/783bce21-0960-559f-af1d-6902836b216d/scratchpad/design/project/*.dc.html`.

## 1. One page for four places

`web/portal.html` (built by `web/build.mjs` from `web/src/*`) is **the** admin window. It is shown in:

| mode (`<meta name="sir-mode">`) | where | API base for company calls | API base for one server |
|---|---|---|---|
| `console` | browser, company sign-in, super-admins only (`/console`) | `/console/api` | `/console/api/server/<sub>/dash/api/` |
| `portal` | WebView2 in the Windows app, WebView in the phone app, after a one-time ticket (`/a/`) | `/a/api` | `/a/api/server/<sub>/dash/api/` |
| `own` | monitor page behind the server's own company sign-in (rarely used) | — | `api/` (relative) |
| `local` | WebView2 inside SI Remote Server on the server itself | — | `api/` (relative) |

* `console` and `portal` show **all** servers: server list → one server with tabs. `own` and `local` show exactly one server (no server list, no PCs / Client key / Admins / Activity tabs, because those belong to the SI Remote service, not to the monitor).
* The page never prints or links a web address of the console or a monitor. The only place a super-admin sees the console address is the browser's own address bar in `console` mode.
* Placeholders replaced by whoever serves the page: `__MODE__`, `__API_BASE__`, `__VERSION__` (the Worker for console/portal; the monitor for own/local, which replaces `__API_BASE__` with the empty string).
* Non-GET calls send `X-SIRemote: 1` and `Content-Type: application/json`.
* Host messaging: inside WebView2 the page may call `window.chrome.webview.postMessage({type:"signout"})`; inside the phone app `SIRemoteHost.postMessage('signout')` (Flutter JavaScript channel) when it exists. Used by the header's "Sign out". In a plain browser "Sign out" goes to `/console/api/…`'s sign-out URL for the company login (existing 1.5 behaviour).

## 2. Look and behaviour = board `Main.dc.html` (A1) and `ServerApp.dc.html` (A2)

Copy A1's tokens and structure exactly (colours, 8 px cards, Segoe UI, pills `grn amb red blu gry`, grids `g-who g-his g-net g-off g-ses g-pcs g-con`, the header, left server list, tab bar with the red dot on Security while the port is open, dialogs, save bar, footer message line). It must also work at phone width (stack the server list above the content, horizontal scrolling tab bar, tables become cards) — the page is used inside the phone app for the "Full dashboard" fallback.

Tab map (nothing from 1.5 may be lost):

| tab | content | data (per server, through the relay) |
|---|---|---|
| Dashboard | 4 KPI cards (people now, CPU with peak today, memory, fullest disk, "N without SI Remote"), **Who is using the server now** with Actions ▾ (Send message…, Disconnect, Sign out), **Sign-in history** (All / Logons / Logoffs / Disconnects / Failed, CSV), **Load** chart (1.5 `drawLine`, 24 h / 7 d / 30 d), **Time per person** (1.5 user report with CSV) | `/api/live` (8 s), `/api/server?days=`, `/api/users?days=`, `/api/logins?days=` (+ `.csv`) |
| Network | chips All / SI Remote / No SI Remote / New / Offline, search, Export CSV, Scan now, device table, drawer (Mark as known / Remove from list), footnote | `/api/network` (20 s), POST `/api/network`; "Installed / Not installed" merged with `GET /server/<sub>` `pcs[]` by PC name |
| PCs | multi-select list, **USB drives ▾** (Allow / Read only / Block), Allow / Block / Remove, "· waiting for the PC" | `GET /server/<sub>` `pcs[]`, `POST /server/<sub>/pcs/batch`, `POST /server/<sub>/wake` with `{ "pcs": true }` while the tab is open (every other page sends `{}`) |
| Users & access | domain hint, workspace header (company, "Tell users…"), person list + "Administrator — Always full access" row + Add person…, the editor of A1 (What they see, Workspace look, Apps, Open at sign-in, always-blocked chips, Folders as drives, Working hours, Allowed PCs, Copy/paste/devices, save bar with Sign out now / Discard / Save changes); below the editor a card **For everyone on this server**: *Program limits* (1.5 table: program, per user, on the server, action; add / remove), *Browser memory* (1.5), *Copy and paste defaults*, *Their PC's drives / printers* (domain-policy pill when `overridden`), *Running now* counts, *Rule actions* log (1.5, last 200) | `/api/accounts`, `/api/account`, `/api/settings`, `/api/apps`, `/api/browse`, `/api/rules`, `/api/session` |
| Security | exactly A1: port status card (open / pending / closed), Safety net rows, Repeat offenders, Signed in without SI Remote, E-mail the admins when | `/api/security` (4 s while open), POST `/api/security`, `POST /server/<sub>/link-check` first when closing with the test on (not in `local`/`own` mode) |
| Client key, Admins, Activity | the 1.5 console views for a server, restyled to A1 (cards, pills), same functions: show / replace / e-mail the client key; add / remove admins; activity log | Worker `GET /server/<sub>` + `/key…`, `/admins…`, `/audit` as in 1.5 |
| Details | A1: server facts, **SI Remote's own use**, plus Disks (1.5 disk bars) and "Remove this server" for super-admins (1.5 confirm-by-typing) | `GET /server/<sub>`, `/api/live` |

Console view (A1 "Console"): *Back to servers* bar; Servers / Devices / Activity log; **Waiting for approval** card (Review → the 1.5 approve flow, pairing code check); *All servers* table (Status, Server, Users now, CPU, Memory, Fullest disk, PCs, Admins, Open). Devices = the 1.5 "Devices" view (paired apps, remove). Servers with `needs16` (monitor older than 1.6) open normally but the new tabs show a card "This server needs the SI Remote 1.6 update. Run SI Remote Server on it and choose Update." instead of data (HTTP 409 from the relay is handled the same way).

Polling rules (the relay costs the customer's plan): only the **visible** tab polls; stop when the page is hidden (`document.hidden`); `/api/live` every 8 s on Dashboard, 15 s elsewhere in the header's "N people now"; Network 20 s; Security 4 s only while a close is pending or a dialog is open, else 20 s; everything else only on open and after the user's own actions; Refresh button forces a reload of the visible tab. Call `POST /server/<sub>/wake` when a server view opens and every 60 s while it stays open.

Dirty-state rule for the person editor: edits stay local until **Save changes**; switching person with unsaved changes asks "Save changes to X?" (Save / Discard / Cancel); the bar text shows what happens ("Saved. accounts1 is signed in. The change applies when they sign in again." + **Sign out now** when `now` is true and the saved change touched what the workspace shows).

## 3. Tests (not shipped)

`web/test/mock-server.mjs` serves `portal.html` and a mock of every endpoint in the API contract (console/portal/relay + monitor shapes); `web/test/portal.spec.mjs` drives it with Playwright (Chromium) at desktop (1280×800) and phone (390×844) widths: every tab renders; Network filters; PCs batch + USB; person editor save/dirty/discard; add person; Security close (steps, pending, keep), emergency, reopen, allow-list; send message; sign-out; 409 handling; no text anywhere matching `/cloudflare|\.workers\.dev|https?:\/\//i` in the visible page (except inside CSV file contents).

## 4. Phone app (PHONE package, `mobile/`, Flutter)

Boards: `PhonePair` (P1), `PhoneNetwork` (P2), `PhonePcs` (P3), `PhoneUsers` (P4), `PhoneHours` (P4b), `PhoneAddPerson` (P4c), `PhoneSecurity` (P5), `PhoneClose` (P5b), `PhonePending` (P5c). The managed-service boards (`PhoneAlerts`, `PhoneStatus`) are **out of scope**.

* Version `1.6.0+1` in `pubspec.yaml`. Same architecture as 1.5: `ApiClient` (device Bearer token, prefix `/api/a`), `Session`, `models.dart` with hand-written `fromJson`, screens under `lib/screens/`. Reuse widgets/theme; add widgets only where a board needs one. No new pub.dev packages except if a board truly cannot be built without (prefer none; `webview_flutter` is already used by `web_screen.dart`).
* Relay calls: `GET /api/a/server/<sub>/dash/api/<x>` and `POST …` as in the API contract. Handle 409 (`needs 1.6`), 502/504 (server asleep: "The server did not answer. Try again in a moment."), 401 (session ended → back to pairing).
* P1 sign-in: as in 1.5 (pairing code) — only the look changes to the board; the text must not mention any web address.
* P2 Network: list from `/api/network` merged with the PCs list (Installed / Not installed), filter chips, search, tap → bottom sheet (Mark as known / Remove from list), Scan now, pull-to-refresh.
* P3 PCs and USB: `pcs[]` list with the USB state and "waiting for the PC"; multi-select; USB sheet (Allow / Read only / Block) → `POST /server/<sub>/pcs/batch`; call `POST /server/<sub>/wake` with `{pcs:true}` while open (repeated every minute; no other page may send `pcs:true`).
* P4 Users (tap user): the same fields as the web editor in a single scrolling page (What they see, Workspace look, Apps, Open at sign-in, Folders (add via a folder browser using `/api/browse`), Working hours row and Allowed PCs row → P4b, Copy/paste/devices), save bar with Sign out now / Discard / Save. P4b: hours and PCs sub-pages. P4c: add person (account field, suggestions from `/api/accounts?suggest=1`).
* P5 Security / P5b Close / P5c Pending: same flows and texts as the web Security tab (steps list, 5-minute confirm with a live countdown, Keep it closed / Open it again, Emergency access, allow-list, offenders with Block/Unblock, signed in without SI Remote with Sign off / Block address, e-mail switches). The countdown on P5c is computed from `port.pendingUntil`.
* Everything else from 1.5 stays (servers list, approvals, devices, activity, client key, admins). The **Dashboard** of a server is shown natively (live users + sign-in history) **or** via "Full dashboard", which opens the same `portal.html` in the existing WebView screen using `POST /api/a/ticket {next:"/a/#/s/<sub>/dashboard"}` (the Worker accepts `next` values of the form `/a/` or `/a/#/…`). The WebView never shows an address bar, and the screen title is the server's name.
* `flutter analyze` cannot be run here. Use `sh /home/claude/tools/check-dart.sh` and read your Dart as the analyzer would (imports, null safety, `const` correctness, `BuildContext` after `await`, exhaustive `switch`).
