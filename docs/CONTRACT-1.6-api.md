# SI Remote 1.6 — API contract (Worker + server monitor)

Status: **binding** for everyone who writes code for 1.6. If you must deviate, change this file first and say so in your report.
Design source of truth (approved): `/tmp/claude-0/-home-claude/783bce21-0960-559f-af1d-6902836b216d/scratchpad/design/project/*.dc.html`
(A1 = `Main.dc.html`, A2 = `ServerApp.dc.html`, P1–P5c = `Phone*.dc.html`, E1–E8 = `PcToast`, `Workspace`, `WorkspaceFloat`, `Folder`, `NotAvailable`, `AccessChanged`, `OutsideHours`, `AdminMessage`, `PcNotAllowed`).
The managed-service boards (`Managed*`, `PhoneAlerts`, `PhoneStatus`) are **NOT part of 1.6**. Do not build them.

## 0. Ground rules

* Version: product **1.6** (`version.txt` = 6 → `AppInfo.Version` = "1.6"), `WORKER_VERSION = "1.6"`, mobile `1.6.0+1`.
* JSON is camelCase. Worker-originated times are epoch milliseconds (as in 1.5). Monitor-originated times are `DateTime.Now` (Kind=Local) serialised by System.Text.Json **with offset** (e.g. `2026-10-24T09:13:00.123+05:30`); browsers/Dart parse them with `new Date()` / `DateTime.parse()`.
* Errors: HTTP 4xx/5xx with `{ "error": "Human sentence." }`. Messages are plain English for office staff, no jargon, no product/provider names.
* **No web address of the console or of a server's monitor may appear in any API response, email, UI text or log meant for people** (except in the super-admin browser address bar for `/console`). Remove `monitorHostname` from every JSON the Worker sends. `hostname` (the RDP address) is returned to super-admins only.
* All new monitor routes are reached **only** through the Worker relay (`/…/server/<sub>/dash/api/<x>`) or the loopback listener (local dashboard). Every route is open to both roles `admin` and `super`.
* Security default: unknown input is rejected, lengths are capped, paths are normalised, nothing is executed from user text.
* Nothing in 1.6 may reduce what 1.5 could do. Every 1.5 dashboard feature (server load chart, disks, user report + CSV, sign-in history + CSV, program limits, running counts, rule actions, browser memory, copy/paste defaults and per-user table, port modes) stays — see the tab map in `CONTRACT-1.6-web.md`.

## 1. Worker (Cloudflare) changes

The Worker serves one API (`consoleApi`) under three prefixes: `/console/api` (company sign-in), `/a/api` (portal cookie session), `/api/a` (Bearer device token). Everything below is relative to that prefix unless it starts with `/api/` at the root.

### 1.1 Servers

`GET /servers` and `GET /server/<sub>` → `server` object = 1.5 `publicServer()` **minus `monitorHostname`**, plus:

```json
{ "sub":"office","label":"Office_Srever","computer":"OFFICE-SRV","version":"1.6","lastSeen":1761290000000,
  "hostname":"office.example.com",            // super-admins only; omitted for admins
  "hasMonitor":true, "relay":true, "legacy":false,
  "needs16":false,                            // true when the server reports a version below 1.6 (new tabs show an "Update this server" panel)
  "stats":{ "users":4,"active":3,"cpu":12,"mem":41,"disk":63,"failedToday":2,"uptimeHours":123.4,
            "port":"open|allowlist|closed|pending", "link":"up|down",
            "own":{ "monitor":{"cpu":0.6,"memMb":74}, "link":{"cpu":0.1,"memMb":18}, "tunnel":{"cpu":0.3,"memMb":46}, "totalCpu":1.0, "totalMemMb":138, "memPct":0.4 } },
  "pcs":4,"blockedPcs":0,"admins":2 }
```
`stats` is whatever the monitor last sent in its heartbeat (≤ 4000 chars, alerts stripped). `port`/`link` are new in 1.6. `stats.own` is the same object as `own` in `/api/live` (2.1); as built, no page or app reads the heartbeat copy (the Details tab reads `/api/live`), it is only stored.

### 1.2 PCs and USB

D1 `devices` gets columns (added by `ensureSchema`, tolerant of "duplicate column"):
`usb TEXT NOT NULL DEFAULT 'allow'` (allow | ro | block), `usb_applied TEXT`, `usb_at INTEGER`, `client_ver TEXT`.
`relay_hot` gets `pcs_until INTEGER` the same way (the moment until which the server's PCs report quickly; `until_at` keeps meaning "the monitor answers quickly").

`GET /server/<sub>` → `pcs[]` rows: `{ id, pc, user, enrolledAt, lastSeen, status:"active|blocked", changedBy, usb, usbApplied, usbAt, clientVer }`.
A PC is "waiting for the PC" when `usb !== usbApplied`.

`POST /server/<sub>/pcs/batch` body `{ ids:["<24hex>",…], action:"block|unblock|remove|usb", mode?:"allow|ro|block" }` → `{ ok:true, changed:n }`. Max 300 ids (30 for `remove`: each removed PC is a call to the access service). `usb` requires `mode`. Audit one line per call. A `usb` change heats the server's PCs (below). `POST /server/<sub>/wake` body `{ pcs?: true }` → `{ ok:true, relay:boolean }`: always heats the monitor (`relay_hot.until_at = now + 3 min`); only with `pcs: true` (sent by the PCs tab, nothing else) it also sets `relay_hot.pcs_until`. Other pages must not ask for it: with many PCs a 15-second check-in costs about 240 requests an hour per PC.
Old single routes `/pcs/<id>/(block|unblock|remove)` stay.

`POST /api/device/ping` (PC → Worker, unchanged auth `{id, secret}`) now also accepts `{ usb?: "allow|ro|block", ver?: "1.6" }` and answers
`{ status:"active|blocked", usb:"allow|ro|block", next:<seconds> }`. `next` = 15 while the server's PCs are "hot" (`relay_hot.pcs_until > now`, set by a USB change or by `/wake` with `pcs: true`), else the Worker variable `PC_IDLE_SECONDS` (default 300, limited to 60…600). The PC clamps to 10…900. Worker writes `last_seen` only if older than 8 minutes (the PCs tab shows a PC as online when it was seen within 12 minutes); writes `usb_applied`/`client_ver` only when they changed.

### 1.3 Link check (Worker side half of "Close it now")

`POST /server/<sub>/link-check` → `{ ok:boolean, steps:[ { ok:boolean, text:string } ] }` using the Cloudflare API (`cf()`): tunnel exists and `status` healthy with ≥1 connection ("The SI Remote link is connected (2 connections)"), DNS record for the RDP hostname present ("The address of this server is in place"), RDP Access app present ("The sign-in rules are in place"). Never mentions provider names; texts exactly like the examples. `ok` = all steps ok.

### 1.4 Heartbeat (monitor → Worker, `POST /api/agent/heartbeat`)

Body (≤ 16 KB) = 1.5 stats plus `port`, `link`, `own`, and `alerts:[{ id:"<12hex>", kind:"port-open|direct-signin|failed-signins|link-down", text:"…", at:<epoch ms> }]` (max 5 per call). The Worker stores `stats` without `alerts`, then for every alert not yet seen (KV `al:<id>`, 1 day) e-mails the super-admins + that server's admins using `mailShell`; subject = alert text. Heartbeat answer unchanged.
Worker itself raises mail kind `key-expiry` (PC key about to expire, 14 days before; at most once per token, KV `exp:<token_id>`), checked at most once a day per server inside heartbeat via `GET /accounts/{id}/access/service_tokens`.

### 1.5 Relay

`RELAY_MIN_VERSION` stays "1.5" (old monitors keep working for old routes). New routes need a monitor ≥ 1.6: the Worker answers `409 {error:"This server runs SI Remote 1.x. Update it to 1.6 to use this."}` otherwise.

```
RELAY_GET  (path → cache seconds): /api/live 8, /api/rules 8, /api/server 45, /api/users 45, /api/user 45, /api/logins 45,
           /api/users.csv 0, /api/logins.csv 0,                              (1.5)
           /api/network 20, /api/network.csv 0, /api/accounts 10, /api/apps 120, /api/browse 0, /api/security 4   (1.6)
RELAY_POST: /api/policy (1.5)  /api/network, /api/account, /api/settings, /api/session, /api/security          (1.6)
```
Cache key for GET already includes the query string. `POST` still clears cached rows of that server.
`/api/browse` and `/api/security` are never served from another viewer's cached copy: TTL 0 / 4 s respectively.

### 1.6 Pages

* `CONSOLE_HTML` is replaced by `PORTAL_HTML` (built from `web/`). `consolePage(mode)` serves it for `/console` (mode `console`) and `/a/` (mode `portal`). Placeholders replaced by the Worker: `__API_BASE__`, `__MODE__`, `__VERSION__`. `DASH_HTML`, `dashRoute` and the `/a/dash/<sub>/` page are **removed** (the SPA calls the relay API directly). `/a/dash/…` now answers 404.
* The portal and its API never contain `https://<monitorHostname>/…` links. `clientKeyEmail`, `adminWelcomeEmail`, `detailsTable` no longer print the monitor address; the e-mails tell admins to open **SI Remote → Admin** on their PC or phone instead.

### 1.7 Misc

`GET /api/whoami` (public, exists) → `{ip}`; the portal uses it as the default "emergency address".
`/me` → adds `"version":"1.6"` (exists) and `"features":{"usb":true,"network":true}`.

## 2. Monitor HTTP API (C# `SIRemote.Monitor`)

Reached as `GET/POST <prefix>/server/<sub>/dash/api/<x>` (relay) or `http://127.0.0.1:<port>/api/<x>` (local). Same JSON both ways. POST bodies ≤ 64 000 bytes. Role/who come from `Caller`.

### 2.1 `GET /api/live` (extended)

1.5 shape, plus:
```json
{ "peakCpuToday": 27.3,
  "own": { "monitor":{"cpu":0.6,"memMb":74}, "link":{"cpu":0.1,"memMb":18}, "tunnel":{"cpu":0.3,"memMb":46},
           "totalCpu":1.0, "totalMemMb":138, "memPct":0.4 },
  "domain": { "joined":true, "name":"SOLUTIONINFO", "controller":false },
  "port": { "state":"open|allowlist|closed|pending" },
  "snapshot": { "users":[ { …1.5 fields…, "via":"link|direct", "address":"203.0.113.58", "workspace":true } ] } }
```
`via` = "link" when the session's last Logon/Reconnect address is empty, `::1`, `127.0.0.1`, `LOCAL` or `-`; otherwise "direct" and `address` is that address. `workspace` = the account's rule `mode == "workspace"` (and the account is not an administrator). `own.*.cpu` is percent of ONE core averaged over the last sample interval; `memPct` is of total server memory.

### 2.2 `GET /api/network`, `GET /api/network.csv`, `POST /api/network`

```json
GET → { "subnet":"192.168.1.0/24", "scannedAt":"…", "scanning":false,
        "devices":[ { "id":"b07b25904ce1", "name":"ACCOUNTS-01", "sub":"", "ip":"192.168.1.21", "mac":"B0:7B:25:90:4C:E1",
                      "type":"pc|server|router|printer|camera|phone|unknown", "maker":"Dell",
                      "first":"…", "last":"…", "online":true, "si":"server|\"\"", "isNew":false, "known":true } ] }
POST { "action":"scan" }              → scans now (waits ≤ 25 s), answers like GET
POST { "action":"known",  "id":"…" }  → marks known; answers like GET
POST { "action":"forget", "id":"…" }  → removes the device from the list; answers like GET
```
`id` = MAC without separators, lower case. `name` = reverse DNS short name, else NetBIOS name, else "Unknown device" (then `sub` = "No name"); the router is named "Router", this server is its computer name with `sub:"This server"` and `si:"server"`. `si` is **only** "server" or "" — the portal and phone merge "Installed / Not installed / —" from the Worker's PC list by PC name (case-insensitive, first 15 characters, domain suffix removed). `isNew` = first seen within 24 h and not `known`; devices found by the very first scan are `known` (baseline). Maker unknown → "Not listed"; randomised (locally administered) MAC → maker "Private address", type "phone" unless something else identifies it. CSV columns: `Name,Type,Address,MAC,Maker,First seen,Last seen,Online`.

### 2.3 `GET /api/accounts[?suggest=1]`

```json
{ "domain":{"joined":true,"name":"SOLUTIONINFO","controller":false}, "serverName":"OFFICE-SRV",
  "workspace":{ "company":"Solution Infotech", "showNotice":true,
                "catalog":[ {"id":"tally","name":"Tally Prime","path":"C:\\Program Files\\TallyPrime\\tally.exe","args":"","ini":"Ty"} ] },
  "accounts":[ { "id":"accounts1", "account":"SOLUTIONINFO\\accounts1", "user":"accounts1", "isAdmin":false,
                 "now":true, "pc":"ACCOUNTS-01", "sessionId":2, "lastSeen":"…",
                 "source":"policy|signed-in|group|local", "rule":{ …see 3.2… } } ],
  "overridden":["drives","printers","clipboard"],
  "clipboardDirections":true, "os":"Windows Server 2022, build 20348.2582",
  "suggestions":[ {"account":"SOLUTIONINFO\\priya","why":"Signed in on 12 Oct","tag":"Has signed in"} ] }   // only with suggest=1
```
`accounts` = union of: accounts that have a rule, accounts seen signing in (the monitor's sign-in history, which keeps 31 days, plus the daily usage files, 90 days, read in the background and cached 10 minutes), current sessions, direct members of the local group *Remote Desktop Users* (found by its well-known SID, so it works on any Windows language; groups inside the group are not opened). `source` is "policy" (has a rule), "signed-in", "group", and "local" only for a person known from no source at all. At most 300 are listed. Never the whole directory. Local well-known accounts (Administrator, Guest, DefaultAccount, WDAGUtilityAccount, `*$`) are excluded. `rule` is always the full rule with defaults filled (3.2). Administrators (`isAdmin`) are listed but the UI shows "These limits do not apply to administrators". `overridden` = settings Windows policy (e.g. domain GPO) keeps changing back after SI Remote wrote them.
`suggestions.tag` ∈ "Has signed in" | "Remote Desktop Users" | "This server"; excludes accounts already in `accounts`; at most 20.

### 2.4 `POST /api/account` — save one person

```json
{ "account":"SOLUTIONINFO\\priya", "rule":{ …3.2… } }       → { "ok":true, "account":{…as in 2.3…} }
{ "account":"SOLUTIONINFO\\priya", "remove":true }           → { "ok":true }   (back to defaults: full desktop, no limits)
{ "account":"priya", "rule":{…}, "create":true }              → add person; the account must resolve (NTAccount → SID) else 400 "That account was not found on this server or its domain."
```
Validation (400 + sentence): ≤ 40 tiles, ≤ 8 folders, folder paths must exist, be directories, not be a drive root of the system drive, not under `C:\Windows`, `C:\Program Files*`, `C:\ProgramData\SIRemote`, letters unique, from "D"–"Z" not in use by a real drive, `access` rw|ro; hours `from < to`, HH:mm, `warnMinutes` ∈ {5,10,15}, `days` length 7; `pcs.list` ≤ 200 names (1–63 chars, `[A-Za-z0-9_.-]`); `mode` full|workspace; `style` centre|side; tiles must exist in catalog; `openAtSignIn` empty or in tiles. A new person created with `create:true` and no `rule` gets `mode:"workspace"`, no tiles, no folders. Saving bumps `rule.revision` when anything the workspace shows changed (mode, style, tiles, open, folders, company, showNotice).

### 2.5 `POST /api/settings` — server-wide

```json
{ "workspace":{ "company":"…", "showNotice":true, "catalog":[…] },
  "redirection":{ "copyOut":5, "pasteIn":5, "drives":true, "printers":true },
  "limits":[ {"enabled":true,"exe":"tally.exe","label":"Tally","perUser":1,"perServer":0,"action":"close"} ],
  "browsers":{ "chromeMemorySaver":true,"chromeSavings":1,"edgeSleepingTabs":true,"edgeTimeoutSeconds":300,"noBackgroundApps":true } }   → { "ok":true }
```
Any key may be omitted; only the keys present are replaced. Validation of `limits` and `browsers` is the 1.5 validation (`Enforcer.Update`: up to 20 programs, unique `exe` that looks like `name.exe`, per-user 0–20, per-server 0–500, action close|warn; Chrome savings 0–2; Edge timeouts from `edgeTimeouts`). Catalog ≤ 40 entries; each `path` must be an existing `.exe` (the page resolves a `.lnk` to its target before sending — it sends what `/api/apps` returned), `id` `[a-z0-9_-]{1,24}` and unique, `name` ≤ 40, `args` ≤ 200, `ini` 1–2 chars (the page computes it from the name). Programs that are always blocked in a workspace (`cmd.exe`, `powershell.exe`, `powershell_ise.exe`, `pwsh.exe`, `regedit.exe`, `regedt32.exe`, `taskmgr.exe`, `mmc.exe`, `control.exe`, `wscript.exe`, `cscript.exe`, `mshta.exe`) are refused with "That program cannot be offered in a workspace." Removing a catalog item removes it from every person's tiles and `openAtSignIn`; a changed catalog entry bumps `revision` of the people who use it. The program limits per person (1.5 `apps`, `blocked`, `copyOut`, `pasteIn`) are saved with the person (2.4).

### 2.6 `GET /api/apps` , `GET /api/browse`

```json
GET /api/apps   → { "apps":[ {"id":"tally","name":"Tally Prime","sub":"C:\\Program Files\\TallyPrime","path":"C:\\…\\tally.exe","ini":"Ty"} ] }
GET /api/browse?path= → { "path":"D:\\Tally","parent":"D:\\","drives":[{"path":"C:\\","label":"Windows"}],"entries":[{"name":"Data","path":"D:\\Tally\\Data"}] }
```
`/api/apps`: Start Menu programs of all users (shortcut targets that are `.exe`, not uninstallers/help/readme), de-duplicated by path, sorted by name, max 300; plus Notepad and Calculator. `/api/browse`: directories only (no files), sorted, ≤ 500 entries, empty `path` → `entries` empty and `drives` lists the fixed drives; paths under `C:\Windows` and `C:\ProgramData\SIRemote` are refused (403).

### 2.7 `POST /api/session` — act on a signed-in person

```json
{ "action":"message",    "sessionId":2, "user":"accounts1", "text":"Please save your work…" }   // text ≤ 300; shown as E7
{ "action":"disconnect", "sessionId":2, "user":"accounts1" }                                    // WTSDisconnectSession
{ "action":"signout",    "sessionId":2, "user":"accounts1", "reason":"admin|access" }            // 60 s warning notice (E5), then log off. reason "access" is used by "Sign out now" after saving access changes
{ "action":"signoff",    "sessionId":2, "user":"temp_user" }                                    // immediate log off ("Sign off")
→ { "ok":true, "message":"accounts1 gets a 60-second warning, then is signed out." }
```
`user` is re-checked against the session; the account running the request's own session cannot be signed out. Audit through the rule-events log.

### 2.8 `GET /api/security`, `POST /api/security`

```json
GET → { "port":{ "mode":"open|allowlist|closed", "state":"open|allowlist|closed|pending",
                 "rdpPort":3389, "allowFrom":["45.249.164.0/24"], "pendingUntil":"…|null", "applied":"Port 3389 is …" },
        "failed24h":4812,
        "safety":{ "testBeforeClosing":true,
                   "watchdog":{ "on":true, "linkUp":true, "since":"…|null", "downSince":"…|null" },
                   "ruleCheck":{ "inEffect":true, "checkedAt":"…|null" },
                   "emergency":{ "on":false, "until":null, "address":"" } },
        "autoBlock":true,
        "offenders":[ {"ip":"88.214.25.124","tried":["Administrator"],"n":4812,"last":"…","status":"blocked|not-blocked|port-closed"} ],
        "direct":[ {"user":"temp_user","pc":"DESKTOP-8KQ2L1M","address":"203.0.113.58","since":"…","sessionId":3} ],
        "mail":{ "m1":true,"m2":true,"m3":true,"m4":true,"m5":true },
        "mailTo":["admin@solutioninfotech.in"] }
```
`mailTo` is filled by the monitor from the admin list it received in the last heartbeat answer (super-admins + admins).
`state` is `pending` while a closing awaits confirmation (`pendingUntil` set).

```json
POST { "action":"close", "test":true }       → { "ok":true,  "steps":[{"ok":true,"text":"The SI Remote link is running"}, …], "port":{…as GET…} }
                                             or { "ok":false, "steps":[…, {"ok":false,"text":"…"}], "error":"Remote Desktop was left open because …" }
POST { "action":"keep" }                     → confirms; state closed
POST { "action":"reopen" }                   → mode open (clears pending)
POST { "action":"allowlist", "addresses":["1.2.3.4","5.6.7.0/24"] } → mode allowlist (≥1 valid address)
POST { "action":"emergency", "on":true, "address":"49.36.112.20", "minutes":30, "notify":true } / { "action":"emergency", "on":false }
                                              // notify:true e-mails the admins when it opens and when it ends (alert kinds "emergency-open", "emergency-end")
POST { "action":"check" }                    → re-verifies the firewall rule now; answers { "ok":true, "inEffect":true, "checkedAt":"…" }
POST { "action":"restart-link" }             → restarts the link service; { "ok":true }
POST { "action":"settings", "testBeforeClosing":true, "watchdog":true, "autoBlock":true, "mail":{"m1":true,…} }
POST { "action":"block", "ip":"88.214.25.124" } / { "action":"unblock", "ip":"…" }
```
Every POST answers `{ok, …, port:{…as in GET…}}` unless it is `check`/`restart-link`. Rules of the state machine (3.4) apply.

As built: a `close` whose test fails answers **HTTP 200** `{ok:false, steps, error, port}`; every other refusal answers **HTTP 400** `{ok:false, error, port}`; the monitor never answers 409 here (the page reads a 409 on a card as "this server needs the 1.6 update"; the phone does so only for a message that begins "This server ", the Worker's own sentences). The emergency `address` may also be `"any"` (the server's own window offers "Any address"); `offenders` lists every currently blocked address even with `n:0` so it can be lifted; `failed24h` counts every failure (office, link and internet) and tops out at 5000 because the sign-in history returns the newest 5000 events. `port.state` says `open` whenever a closed or allow-list rule is not really in effect. The close test's step texts follow the brief ("A test connection to Remote Desktop worked (0.4 seconds)").

### 2.9 `POST /api/policy` (1.5) and `GET /api/rules`

Unchanged paths. `GET /api/rules` returns `Enforcer.State()` as in 1.5 (`policy` now also contains the 1.6 sections; the page uses `counts`, `events`, `edgeTimeouts`, `graceSeconds`, `clipboardDirections`, `os`, `rdpPort`, `portApplied`). The 1.6 pages **never** post a whole policy: they use `/api/settings`, `/api/account` and `/api/security`, which change one thing atomically (no lost updates when two admins work at once). `POST /api/policy` stays only for older pages; it keeps the 1.6 parts such a page cannot send (`Enforcer.UpdateFromBody`).

## 3. Policy model (`policy.json`, C# `Policy`)

### 3.1 Shape (PascalCase in C#, camelCase in JSON)

```
Policy { Port{Mode,AllowFrom}, Users[UserRule], Redirection{CopyOut,PasteIn,Drives,Printers}, Apps[AppLimit], Browsers,
         Workspace{Company,ShowNotice,Catalog[WorkspaceApp]}, Security{TestBeforeClosing,LinkWatchdog,AutoBlock,Mail{m1..m5}},
         UpdatedBy, UpdatedAt }
WorkspaceApp { Id, Name, Path, Args, Ini }
```

### 3.2 `UserRule` (the `rule` object of 2.3/2.4)

```json
{ "user":"accounts1", "account":"SOLUTIONINFO\\accounts1",
  "blocked":false, "copyOut":null, "pasteIn":null, "apps":{ "tally.exe":2 },            // 1.5 fields, unchanged
  "mode":"full|workspace", "style":"centre|side",
  "tiles":["tally","excel"], "openAtSignIn":"tally",
  "folders":[ {"name":"Accounts","path":"D:\\Tally\\Data\\Accounts","letter":"Z","access":"rw|ro"} ],
  "hours":{ "on":true, "days":[true,true,true,true,true,true,false], "from":"09:00", "to":"19:00", "warnMinutes":10 },
  "pcs":{ "mode":"any|only", "list":["ACCOUNTS-01"] },
  "revision":3 }
```
Defaults for an existing 1.5 rule or an account without a rule: `mode:"full"`, `style:"centre"`, empty tiles/folders, `hours.on:false` (days Mon–Sat, 09:00–19:00, warn 10), `pcs.mode:"any"`. Accounts are matched by **short user name** (case-insensitive) as in 1.5; `account` is for display, SID lookup and the workspace file name.
A rule with only defaults is not stored.

### 3.3 Enforcement semantics (monitor, every 2 s unless noted)

* **Administrators** (member of local *Administrators*, directly or through groups; unknown ⇒ treated as administrator) are never put in a workspace, never limited by hours or allowed PCs. `blocked` still applies to them exactly as in 1.5 (that is an explicit admin action).
* **Workspace users**: the per-user shell (`SIRemoteServer.exe --workspace`) replaces Explorer for that account (registry value in the account's hive, or takeover when the session is already running). Switching back to `full` removes every registry value, drive mapping and ACL entry SI Remote added for that account.
* **Working hours**: outside `days`/`from`–`to` (server clock) a new session is refused: notice "Working hours are over" (45 s countdown), then log off. Inside the hours, `warnMinutes` before `to` the person gets the warning "Working hours end at 7:00 pm" with a live countdown; at `to` they are signed off (disconnected sessions are logged off at once). Administrators exempt. Rule event "Signed out / Working hours". Texts: `CONTRACT-1.6-windows.md` §4.
* **Allowed PCs**: with `pcs.mode:"only"` the session's client name must be in `list` (case-insensitive, compared on the first 15 characters). Otherwise notice E8, then log off after 15 s. Empty client name ⇒ allowed (cannot judge).
* **Copy/paste, program limits, blocked**: exactly as 1.5.
* **Drives/printers** stay server-wide (`Redirection.Drives/Printers`); Windows has no per-user switch. The portal shows them under "For everyone on this server".

### 3.4 Security state machine (monitor, `SecurityManager`)

* `Port.Mode` ∈ open | allowlist | closed. `pendingUntil` (state file `security-state.json`) is set when a **tested** close succeeds: state shows `pending` for 5 minutes. Not confirmed (`keep`) by then ⇒ the monitor sets `Port.Mode = "open"`, raises alert `port-open` ("The port was opened again because the closing was not confirmed"), logs a rule event.
* `close` with `test:true`: refuse unless every step passes: link service running, link health port `/ready` answers 200, loopback RDP handshake to `127.0.0.1:<rdpPort>` gets an X.224 Connection Confirm within 3 s, emergency access can be set up (firewall available). Then apply `closed`, set pending. With `test:false`: apply `closed` at once, no pending (still refused if the link service is not running — 1.5 rule).
* **Link watchdog** (when `Security.LinkWatchdog`): link not running/ready for 10 continuous minutes while `Port.Mode != open` ⇒ mode becomes `allowlist` if `AllowFrom` is not empty, otherwise `open` ("only allowed addresses", as the Security tab says); it never closes the port again by itself. Alert `link-down` ("The SI Remote link has been down for 5 minutes") is raised after **5** minutes of the link being down (whatever the port mode), and again with the text "…the port was switched to …" when the watchdog acts.
* **Port rule check** every 10 minutes (and on `check`): the firewall rule exists and is enabled; if not and mode != open ⇒ re-apply, alert `port-open` ("The Remote Desktop rule had been removed and was put back"). `ruleCheck.checkedAt` updates.
* **Emergency access**: `{on:true,address,minutes}` (address a public IPv4; minutes 30 max 60) adds that address to the allowed list for the rule computation until `until`; ends by itself; `{on:false}` ends it now. Survives monitor restart (state file). Raises no alert (the UI e-mail checkbox "E-mail the other admins" maps to alert kind `port-open` with text "Emergency access opened for … until …").
* **Repeat offenders**: from Security events (4625, logon type 3/10, source IPv4 public): ≥ 10 failures in 24 h from one address ⇒ listed. With `AutoBlock` they get a firewall block for 24 h in rule `SI Remote - blocked addresses` (inbound, RDP port TCP+UDP, ≤ 400 addresses). Never blocked: private/loopback addresses, addresses in `AllowFrom`, the emergency address, any address with a successful logon in the last 24 h. Manual `block`/`unblock` work the same way (manual block lasts until `unblock`).
* **Direct sessions** = live sessions with `via:"direct"`. Alert `direct-signin` once per session.
* Alert `failed-signins` when ≥ 20 failures within 10 minutes (at most once per hour).

## 4. Other contracts

### 4.1 Notices and workspace file → see `CONTRACT-1.6-windows.md` §3.
### 4.2 Portal modules and Flutter mapping → see `CONTRACT-1.6-web.md`.

## 5. As built — where the code differs from the text above

Written after the build, from the builders' reports and the reviewers' findings. Where this section and an earlier one disagree, this section describes the code.

**Network (2.2)**
* Name order is reverse DNS first, then NetBIOS (as 2.2 and §7 of the Windows contract say). Type guessing uses the maker and, for nameless devices only, at most 8 port probes of 250 ms.
* The CSV shows Type in title case (PC, Router …) and Online as Yes/No; the JSON keeps the lowercase enum. The first scan marks everything it finds as known (the baseline); devices not seen for 365 days are forgotten; "online" means seen in the last 15 minutes.
* The maker table is built into `Oui.cs` (about 270 prefixes, 24 makers) and can be extended with `<DataDir>\oui.csv`. Lenovo and Acer are not in the built-in table, so their devices show "Not listed" until their prefixes are added to that file. Part of the table was written from memory and should be compared with the IEEE list once.

**Accounts (2.3–2.7)**
* Extra checks in `POST /api/account`: a folder must be on a fixed local disk and no part of its path may be a junction or link; `pcs.mode:"only"` needs at least one PC; working hours that are on need at least one day; `style` "" or "center" becomes "centre"; "9:00" becomes "09:00"; a group name gets its own sentence ("That is a group, not a person's account…"); Administrator, Guest and the other built-in accounts are refused; a workspace rule always stores the full `DOMAIN\name`; if Windows cannot say whether the person is an administrator the save is refused with **503** "SI Remote could not check whether this account is an administrator. Try again in a minute."; `revision` is set by the monitor and anything the page sends is ignored.
* `POST /api/settings`: program paths must be local `X:\…\*.exe` (network paths are refused so a dead share cannot block the rules lock); SI Remote's own programs are refused with the same sentence as the always-blocked ones; the company name is at most 60 characters; a missing `ini` is computed.
* `GET /api/apps` also returns `args`; a program already in the catalog keeps its id; explorer.exe, Windows Installer icon files and shortcuts in the Startup, Administrative Tools, System Tools, Windows System, Windows PowerShell and Maintenance folders are not offered; Windows-Installer "advertised" shortcuts are resolved.
* `GET /api/browse`: `parent` is `null` at a drive root and for an empty path; `drives` is in every answer; hidden, system, link and protected folders are not listed; a path through a link or an access-denied folder answers 403, a missing one 404.
* `POST /api/session`: a disconnected session answers 409 for `message` (with the sentence of the contract), signs out at once for `signout`, and answers "already disconnected" for `disconnect`; if the notice cannot be shown the 1.5 message box is used; an administrator on the server's own window cannot sign out or disconnect their own account; a session id that is no longer that person's answers 409 "… is no longer signed in on that session. Refresh the page."
* `suggestions` are people beyond the list cap, then enabled non-administrator local accounts tagged "This server" (not on a domain controller); "Has signed in" therefore rarely appears because those people are already in `accounts`.
* `isAdmin` shows `true` for accounts that have not been checked yet or cannot be checked (the same rule enforcement uses: unknown means administrator). Name, administrator and group answers are cached (10 min, 60 s, 2 min) and refreshed in the background; only the very first lookup of an account waits (up to 2–3 s).

**Phone**
* A 409 means "this server needs the 1.6 update" only when its message begins "This server " (the Worker's sentences, for example "This server runs SI Remote 1.x. Update it to 1.6 to use this." and "This server has no usage monitor installed."). The monitor's own 409 answers ("… is no longer signed in on that session. Refresh the page.", a message to a disconnected session) are shown as they are.
* `POST /server/<sub>/pcs/batch`: the phone sends at most 300 ids per call, and at most 30 per call for `remove` (the Worker refuses more); a longer selection goes in several calls.

**Alerts (1.3)**: the monitor also sends the kinds `emergency-open` and `emergency-end`; the Worker accepts any kind matching `^[a-z][a-z-]{1,23}$` and sends at most 12 alert mails per server per hour.
