# SI Remote 1.9 — contract for all packages

Read first: `CONTRACT-1.6-windows.md` §0 (**the C# ground rules: nothing can be compiled here, a single compile error stops the product, plain conservative C# 12, run the static checkers, re-read every file as the compiler would, no provider words, no web addresses shown to people, no secrets in logs**) and `CONTRACT-1.6-api.md` (JSON shapes, policy model, relay). This file adds what 1.9 needs. Where the two disagree, this file wins for the 1.9 features.

Owner's request (26 October 2026), answered point by point and approved ("proceed on the roadmap"):

| # | request | what 1.9 does |
|---|---|---|
| a | no Remote Desktop password again and again | PC client keeps the person's Windows sign-in (opt-in "Remember on this PC", protected with the person's own Windows key) and hands it to Remote Desktop; the server can switch "Remember" off for everybody (`allow_remember`); Security/Password tab shows and clears Windows' "always ask for a password" setting |
| b | no Network icon (it exposes other PCs) | Network page is hidden for everybody; only the super-admin can switch it on per server (default **off**); while off, nothing is scanned and `/api/network*` answers 403 |
| c | PC name instead of 127.0.0.1 | the PC client's own window is titled with the server's name; no address, port or "Remote Desktop Connection" text anywhere (fallback `mstsc` hides its connection bar) |
| d | limit people per server | `seats.max` setting (0 = no limit), enforced by the monitor; administrators exempt by default |
| e | create / update / delete Windows users, with or without a domain | new **Windows users** tab (super-admin changes, admins read); local accounts fully; domain controller = same calls; domain member = optional stored domain login (best effort, untested) |
| f | password policy | minimum length, maximum / minimum age, history, lockout, complexity (via `secedit`), "always ask for password" |
| g | the floating panel never tells the user they are on a server | PC client's own window (embedded Remote Desktop control, title = server name, no yellow bar); the workspace of 1.6 already replaces Explorer; true RemoteApp windows need the RDS role and are **not** in 1.9 |
| h | backup of data | new **Backup** tab: scheduled jobs (folders, SQL Server databases through `sqlcmd`) → zip (optionally AES-256 encrypted) → folder/network share, FTP/FTPS or any S3-compatible store (IDrive e2, Cloudflare R2, …) |
| j | users without RDS CALs | **no code.** Microsoft's licence rules apply to TSplus too; SI Remote does not alter Windows to allow more sessions. Documented in README. |

Version: this release is built as the next `version.txt` number (1.9). New routes need a monitor of at least **1.9**.

## 0. Rules that apply to everybody

* **Roles.** The monitor sees `Caller.Role` = `"super"` or `"admin"` (`MonitorService.cs` line ~174). "Super-only" below means: when `who.Role != "super"` reply `Fail("Only the main administrator can do this.", 403)`. The Worker also blocks them (defence in depth).
* **Secrets** (passwords typed into the page, passphrases, S3 keys, domain login): never logged, never echoed back in any response (a `hasSecret`/`hasPassword` boolean instead), never written to a file or registry value unprotected (use `Dpapi.ProtectText(text, machine: true)` from `src/Shared/Dpapi.cs`, stored where only SYSTEM and Administrators can read, like `ServerConfig` does for its keys). Request bodies travel through the Worker's relay table; the Worker clears `body` and `result` of every POST as soon as they have been delivered/read (WORKER package).
* **Generated passwords** (when the page asks the server to make one): 14 characters from `ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnpqrstuvwxyz23456789` plus at least one of each class (upper, lower, digit), made with `RandomNumberGenerator`; returned **once** in the reply as `generatedPassword`, never stored or logged.
* **Never lock out the owner.** No call may disable, delete, remove from Administrators or change the password of: the built-in Administrator account, any account in the local Administrators group, an account that is signed in now, the account the monitor service runs as, or the last enabled administrator. The only group these calls change is **Remote Desktop Users** (SID `S-1-5-32-555`; look the name up with `LookupAccountSid`, it is localised).
* **Resource promise**: nothing added may use more than about 2 % of one core or 50 MB extra; loops sleep ≥ 2 s; backups run at below-normal priority (`Process.PriorityClass`/`Thread.Priority`), one job at a time.
* **Language**: plain English for office staff, short, kind. Error text = a full sentence that says what to do.
* **Times** are server local time, JSON as ISO-8601 with offset (like 1.6).

## 1. Monitor API additions (C# `SIRemote.Monitor`)

### 1.1 `GET /api/live` — three new top-level fields (MON-CORE, `LiveExtras.Add`)

```json
"network": false,                         // Policy.Security.ShowNetwork
"seats": { "max": 0, "used": 3, "full": false },
"features": { "winusers": true, "backup": true }
```
`used` = number of people counted by `SeatGuard` (§1.2) at the last tick (0 when no limit is set).

### 1.2 Seat limit (MON-CORE)

* `Policy.Seats` (new class `SeatPolicy`, `PolicyModel.cs`): `Max` int (0 = no limit, 0–1000), `ExemptAdmins` bool (default true). JSON `seats: { max, exemptAdmins }`; `GET /api/rules` returns it with the rest of the policy; `Policy.Upgrade()` creates it when missing.
* `POST /api/settings` accepts `"seats": { "max": 0..1000, "exemptAdmins": true|false }` — **super only**; invalid values → 400 "The number of people must be between 0 and 1000."; summary for the change log: "people at one time: 12" / "no limit on people".
* `SeatGuard` (new file, `internal static class SeatGuard { public static void Tick(Policy p, List<Native.WtsSession> sessions, Enforcer rules) }`), called from `Enforcer.Tick()` every 2 s inside try/catch:
  * counts **distinct people** with a session that is Active or Connected (not Disconnected, not session 0/services/the console listener); people who are administrators count only when `ExemptAdmins` is false (use `Identity.AdminIfKnown`; unknown ⇒ treated as an administrator, i.e. exempt, the safe choice);
  * when `Max > 0` and the count exceeds it, the people who signed in **last** (by `WTSSessionInfo.LogonTime`, falling back to the order the monitor first saw them) are over the limit: show `Notices.Info(sessionId, "This server is full", "N people are already signed in. You will be signed out in 20 seconds. Please try again in a few minutes.")`, wait ≥ 20 s (per-session deadline kept in memory), then `SessionTools.LogOff(sessionId)`; raise `ctx`-less alert through the same path other guards use (`rules` has access to alerts if `HoursGuard`-style code does; otherwise only log) of kind `"seat-full"`;
  * never signs off an exempt person, never more people than needed to get back to `Max`, never acts while `Max == 0`, never signs off someone who signed in before the limit existed unless the limit is exceeded **and** they are the newest.
* `Enforcer` exposes the last counted number for `/api/live` (`SeatGuard.Used`, `volatile int`).

### 1.3 Network page switched off by default (MON-CORE)

* `SecurityPolicy.ShowNetwork` (bool, default **false**). `POST /api/settings` accepts `"network": { "visible": true|false }` — **super only**. Summary: "Network page switched on/off".
* `NetworkApi`: every route (`GET /api/network`, `/api/network.csv`, `POST /api/network`) first checks `who.Role == "super"` **and** the flag; otherwise `Fail("The Network page is switched off.", 403)` (flag off) or the super-only text (role). The background loop does **nothing** while the flag is off (checked before every scan, every 5 minutes) and a scan that is running is cancelled when it is switched off; switching it on starts a scan within 20 s. The stored `network.json` is **deleted** when the flag goes off (so nothing about the office network stays on the server).
* The Worker additionally requires role `super` for `/api/network*` (§2).

### 1.4 Windows users and password policy (MON-WINUSERS) — new files only

New module `internal sealed class WinUsersApi : IApiModule { public WinUsersApi(MonitorContext ctx); }`, registered in `MonitorService.OnStart` by MON-CORE (`modules.Add(new WinUsersApi(ctx));`). Use **netapi32 P/Invoke only** (`NetUserEnum`, `NetUserGetInfo`, `NetUserSetInfo`, `NetUserAdd`, `NetUserDel`, `NetLocalGroupAddMembers`, `NetLocalGroupDelMembers`, `NetLocalGroupGetMembers`, `NetUserModalsGet`, `NetUserModalsSet`, `NetApiBufferFree`, `NetGetJoinInformation`, `DsRoleGetPrimaryDomainInformation` or `NetGetDCName`) and `advapi32` (`LookupAccountName/Sid`, `LogonUser`), exactly as the existing `Identity.cs` does for lookups; look at its P/Invoke style first. No NuGet packages. Type names must start with `WinUsers…`, `LocalAccounts`, `PasswordPolicy…` or `DomainLogin…` (grep first; no clashes).

`GET /api/winusers` (super and admin)
```json
{ "mode": "local",                 // local | member | controller
  "domain": "WORKGROUP",           // computer's workgroup or domain name
  "canManage": true,               // role == super
  "domainLogin": { "needed": false, "configured": false, "account": "" },   // needed = mode "member"
  "users": [ { "name": "priya", "account": "SERVER\\priya", "fullName": "Priya S", "comment": "",
               "enabled": true, "locked": false, "mustChange": false, "cannotChange": false, "neverExpires": false,
               "expired": false, "lastLogon": "2026-10-26T10:00:00+05:30", "admin": false, "rdp": true,
               "builtin": false, "signedIn": false } ],
  "truncated": false }
```
Local accounts (`FILTER_NORMAL_ACCOUNT`), at most 300, sorted by name; on a domain controller the same calls without server name list **domain** accounts. `rdp` = member of Remote Desktop Users; `admin` = member of local Administrators (direct); `builtin` = Administrator, Guest, DefaultAccount, WDAGUtilityAccount and any account whose RID < 1000; `signedIn` = has a session now (`Native.Sessions()`).

`POST /api/winuser` (**super only**; every other role → 403) — body `{ "action": …, … }`:

| action | fields | does |
|---|---|---|
| `create` | `name`, `fullName?`, `comment?`, `password?` or `generate:true`, `rdp?` (default true), `neverExpires?`, `mustChange?`, `cannotChange?` | creates a standard user (flags `UF_SCRIPT | UF_NORMAL_ACCOUNT`), adds it to Remote Desktop Users when `rdp`; **rolls back** (deletes the new account) if the group step fails |
| `update` | `name`, any of `fullName`, `comment`, `rdp`, `neverExpires`, `mustChange`, `cannotChange` | changes only the fields present |
| `reset` | `name`, `password?` or `generate:true`, `mustChange?` | sets a new password (`NetUserSetInfo` level 1003), clears a lockout |
| `enable` / `disable` / `unlock` | `name` | `UF_ACCOUNTDISABLE` / `UF_LOCKOUT` flags; `disable` refused for administrators |
| `delete` | `name` | deletes the account (not its profile folder; the reply says so) |
| `domainlogin` | `account` (`DOMAIN\\user` or user@domain), `password` | stores the domain login for mode `member` (`Dpapi.ProtectText(…, machine:true)` in `<DataDir>\winusers.json` with the same restrictive ACL as other server secrets, **or** the registry key used by `ServerConfig` for secrets); verifies it with `LogonUser` type `LOGON32_LOGON_NEW_CREDENTIALS` (9) before saving |
| `domainlogin-clear` | — | forgets it |

Name rules: 1–20 characters, none of `" / \ [ ] : ; | = , + * ? < > @`, not only dots/spaces, not the computer name; the reply for an existing/unknown name is `Fail("There is no Windows user called X.", 404)` / `Fail("A Windows user called X already exists.", 409)`. The refusals of §0 ("never lock out") reply 400 with a sentence ("Administrators cannot be disabled here, so nobody gets locked out.").
Reply: `{ "ok": true, "message": "Priya was created.", "generatedPassword": "…"?, "user": <same object as in the list>? }`.
Windows' own refusals (`NERR_PasswordTooShort` 2245, `NERR_UserExists` 2224, `NERR_PasswordTooRecent` 2246 …) are translated to plain sentences ("That password is shorter than the password rules allow. Rules: at least N characters."); unknown codes: "Windows refused (error N)."

`GET /api/passpolicy` (super and admin)
```json
{ "source": "local",               // local | domain (controller: read-only)
  "editable": true,                // role == super and source == local
  "minLength": 7, "maxAgeDays": 42, "minAgeDays": 0, "history": 0,
  "lockoutAttempts": 0, "lockoutMinutes": 30, "resetCounterMinutes": 30,
  "complexity": true,              // null when it could not be read
  "rdpPrompt": { "alwaysPrompt": false, "forcedBy": "" } }     // forcedBy: "policy" | "setting" | ""
```
`maxAgeDays` 0 = never expires (`TIMEQ_FOREVER`); lockoutAttempts 0 = never locks. Read with `NetUserModalsGet` levels 0 and 3; complexity with `secedit.exe /export /cfg <tmp> /areas SECURITYPOLICY` (parse `PasswordComplexity = 1`), temp files under `<DataDir>\tmp` deleted afterwards, 60 s timeout, arguments through `ArgumentList`.
`rdpPrompt.alwaysPrompt` = DWORD `fPromptForPassword` = 1 in `HKLM\SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services` (then `forcedBy:"policy"`) or in `HKLM\SYSTEM\CurrentControlSet\Control\Terminal Server\WinStations\RDP-Tcp` (`"setting"`).

`POST /api/passpolicy` (**super only**, `source == local` only, otherwise 400 "This server takes its password rules from the domain. Change them in Group Policy.") — body: any subset of the fields above (`complexity` bool; `rdpPrompt: { "alwaysPrompt": false }` — only `false` is accepted: it sets the WinStation value to 0 and **deletes** the policy value). Validation: minLength 0–20; maxAgeDays 0–999; minAgeDays 0–998 and ≤ maxAgeDays when maxAgeDays > 0; history 0–24; lockoutAttempts 0–999; lockoutMinutes 1–99999; resetCounterMinutes 1–99999 and ≤ lockoutMinutes; violations → 400 with the rule in the sentence. Applies with `NetUserModalsSet` (level 0 then 3; read first, change only the given fields) and `secedit /configure` for complexity (INF written to the temp folder: `[Unicode]\nUnicode=yes\n[Version]\nsignature="$CHICAGO$"\nRevision=1\n[System Access]\nPasswordComplexity = 0|1\n`, `/db <tmp>.sdb /areas SECURITYPOLICY /quiet`). Reply = a fresh `GET` object. Changing lockout settings never touches existing accounts.

### 1.5 Backup (MON-BACKUP) — new files only

**Two packages share this section.** `src/ServerSetup/Monitor/BackupModel.cs` already exists (written by the integrator, **read-only for both**): it defines `BackupSource`, `BackupDest`, `BackupJob`, `BackupRun`, `RemoteFile`, `BackupException` and `IBackupDestination` — build on exactly those. 
* **MON-BACKUP-CORE** owns `BackupApi.cs`, `BackupStore.cs` (jobs/runs files, secret protection, atomic writes), `BackupRunner.cs` (scheduler + the run pipeline), `BackupCrypto.cs`, `RestoreApp.cs`. It calls `BackupDestinations.Create(job.Dest, secretOrNull)` where the secret is `Dpapi.UnprotectText(dest.SecretProtected)` (null when empty).
* **MON-BACKUP-DEST** owns `BackupDestinations.cs` (`internal static class BackupDestinations { public static IBackupDestination Create(BackupDest dest, string? secret); }` — returns the class for `dest.Type`, throws `BackupException("This backup destination type is not supported.")` otherwise), `BackupFolderDest.cs`, `BackupFtpDest.cs`, `BackupS3Dest.cs`. The destination classes validate their own fields in `Create`/constructor (throw `BackupException` with a plain sentence) and implement `IBackupDestination` as documented in `BackupModel.cs`.
Details of what each destination does are below (they apply to the package named in the sentence).

New module `internal sealed class BackupApi : IApiModule, IBackground { public BackupApi(MonitorContext ctx); }` (registered by MON-CORE) and `internal static class RestoreApp { public static void Run(string[] args); }` (WinForms dialog started by `SIRemoteServer.exe --restore "<file>"`; MON-CORE wires `--restore` in `Program.cs`, non-elevated, args after `--restore`). Type names start with `Backup…`, `Restore…`, `FtpDest…`, `S3Dest…`, `FolderDest…` (grep first). No NuGet packages: `System.IO.Compression`, `System.Security.Cryptography` (AES, HMAC, PBKDF2 `Rfc2898DeriveBytes.Pbkdf2`), `HttpClient` (S3 with **AWS Signature V4**, `UNSIGNED-PAYLOAD`, path-style or virtual-hosted), `FtpWebRequest` (FTP and FTPS; the SYSLIB0014 obsolete warning is fine; do not use `#pragma` tricks that could break compilation; `[Obsolete]` warnings are not errors in this project).

Data: `<DataDir>\backup\jobs.json` (jobs; secrets as `Dpapi.ProtectText(…, true)` strings in fields `secretProtected`, `passphraseProtected`; the folder has the same restrictive ACL the data folder has) and `<DataDir>\backup\runs.json` (last 60 runs). Write atomically (temp + move).

```json
Job  = { "id": "a1b2c3d4", "name": "Tally data", "enabled": true,
         "sources": [ { "type": "folder", "path": "D:\\TallyData" },
                      { "type": "sql", "database": "ShopDb", "instance": "" } ],
         "days": [true,true,true,true,true,true,false], "time": "22:00", "keep": 14,
         "encrypt": true, "hasPassphrase": true,
         "dest": { "type": "folder|ftp|s3",
                   "path": "\\\\nas\\backups", "user": "", "hasSecret": false,                    // folder (UNC login optional)
                   "host": "ftp.example.com", "port": 21, "tls": true, "directory": "/backups",  // ftp (user/hasSecret above)
                   "endpoint": "https://s3.us-west-1.idrivee2.com", "region": "us-west-1", "bucket": "mybucket",
                   "prefix": "server1/", "accessKey": "AKIA…", "pathStyle": true },              // s3 (secret key = secret/hasSecret)
         "lastRun": <Run>|null }
Run  = { "id": "…", "jobId": "…", "jobName": "Tally data", "startedAt": "…", "endedAt": "…",
         "ok": true, "bytes": 123456, "files": 812, "file": "tally-data-20261026-220000.zip", "message": "Backed up 812 files (118 MB)." }
```
`GET /api/backup` (**super only**) → `{ "jobs": [Job], "runs": [Run] (newest first, max 30), "running": { "jobId": "…", "startedAt": "…", "step": "Copying files…", "percent": 40 | null } | null, "sqlcmd": true|false, "now": "…" }`.
`POST /api/backup` (**super only**) `{ "action": "save"|"delete"|"run"|"test"|"cancel", "id"?, "job"? }`:
* `save`: `job` = the Job shape plus write-only `secret`, `passphrase` (omitted/empty = keep the stored one; `"clear": true` inside `dest` or job removes it); no `id` = new job; validates: name 1–40 chars; ≥ 1 source; folder source must exist and not be inside the backup destination; SQL database name `^[A-Za-z0-9_\- ]{1,64}$`, instance `^[A-Za-z0-9_\-\\.]{0,64}$`; `keep` 1–90; `time` `HH:mm`; at least one day; destination fields per type (host/endpoint/bucket required, `path` for folder); encrypted job needs a passphrase of ≥ 8 characters on first save. Max 20 jobs. Reply `{ ok:true, job: <Job> }`.
* `delete`: removes the job (not the files already stored). `run`: starts it now (409 "A backup is already running." if one is). `cancel`: stops the running one at the next safe point. `test`: with `job` (unsaved) or `id`: connects to the destination, writes and deletes a 1-byte file, reply `{ ok, message }` ("The destination works." / the reason in plain words).
* Scheduler (`IBackground.Start`): wakes every 30 s; starts a job when `enabled`, today's weekday is on, local time ≥ `time`, no run for this job today yet (compare with `runs.json`, so a restart does not repeat it), and no other job is running (otherwise it waits, up to 2 hours late). Runs on a worker thread at `ThreadPriority.BelowNormal`.
* A run: (1) for each SQL source run `sqlcmd.exe -S <instance or .> -E -b -Q "BACKUP DATABASE [name] TO DISK=N'<tmp>\name.bak' WITH INIT, COMPRESSION, COPY_ONLY"` through `ProcessStartInfo.ArgumentList` after the name check (SYSTEM must be allowed by SQL Server; on failure the message says so); (2) zip all sources into `<DataDir>\backup\tmp\<slug>-yyyyMMdd-HHmmss.zip` (open files are read with `FileShare.ReadWrite | FileShare.Delete`; a file that cannot be read is skipped and counted, the run is reported as ok only when nothing was skipped, else `ok:true` with the count in the message; symbolic links not followed; paths stored relative with the source name as top folder); (3) if `encrypt`: container `.sirbak` = magic `SIRBAK1\0`, 16-byte salt, 12-byte nonce… (any sound scheme using AES-256-GCM in 1 MiB chunks with PBKDF2-SHA256 ≥ 200 000 iterations; the format is documented in a comment at the top of `BackupCrypto.cs` and implemented by `RestoreApp`); (4) upload to the destination; (5) delete the temp file; (6) apply `keep`: list the destination's files that match the job's slug pattern, delete the oldest beyond `keep`; (7) record the run; on failure raise `ctx.Alerts.Raise("backup-failed", "Backup \"<name>\" failed: <reason>")`. Never put secrets or full local paths in `message`.
* S3: single `PUT` for files up to 4.5 GiB (bigger → fails with a plain sentence suggesting a smaller job); `x-amz-content-sha256: UNSIGNED-PAYLOAD`; works with IDrive e2 and Cloudflare R2 (region `auto`); retention uses `ListObjectsV2` + `DeleteObject`. FTP: passive mode, optional TLS, creates the directory when missing. Folder: copy; with `user`+secret on a UNC path connect with `WNetAddConnection2` first and cancel the connection afterwards.
* **Restore** (`RestoreApp.Run(args)`): args[0] = the file; shows a small window: file, destination folder chooser (default `<Desktop>\SI Remote restore`), passphrase box (only for `.sirbak`), **Restore** button, progress, result message. Never overwrites: extracts into a new sub-folder named after the file.
* No elevation needed for restore. The README documents the restore steps.

## 2. Cloud service (Worker) — WORKER package

Files: `worker/src/*.js` and `worker/test/*` only (never `worker/worker.js`; the integrator rebuilds it).
1. `admin.part.js` relay lists: `RELAY_GET` gets `"/api/winusers": 0, "/api/passpolicy": 0, "/api/backup": 0`; `RELAY_POST` gets `"/api/winuser", "/api/passpolicy", "/api/backup"`; a new set `RELAY_ONLY_19` = those three plus nothing else, gated by `versionAtLeast(s.version, "1.9")` with the same 409 sentence as `RELAY_ONLY_16` ("This server runs SI Remote X. Update it to 1.9 to use this.").
2. **Role gates in `relayCall`** (it already receives `role`): `/api/network`, `/api/network.csv` → role must be `"super"` else `HttpError(403, "Only the main administrator can see this.")`; `/api/backup` GET/POST, `/api/winuser` POST, `/api/passpolicy` POST → `"super"` else 403 "Only the main administrator can do this.".
3. **Nothing sensitive stays in the relay table**: when `agentPoll` hands rows to the monitor, set `body = NULL` for the rows it returned; after `relayCall` has read an answer for a **POST** (or any path in `/api/winuser`, `/api/passpolicy`, `/api/backup`), run `UPDATE relay SET body = NULL, result = NULL WHERE id = ?`. The existing 10-minute `DELETE` stays. Never cache (`ttl` 0) the three new GET routes (`ckey` stays null). The audit/activity log must not contain request bodies of these routes (check what is logged now; log only "action + path" if anything).
4. **Remember switch**: `servers.allow_remember INTEGER NOT NULL DEFAULT 1` added the way other columns are added (the `SERVER_COLUMNS`-style migration list in `main.part.js`). `POST /server/<sub>/pc-options` (admin of that server or super) body `{ "allowRemember": true|false }` → `{ ok: true }`; the server detail object (`GET /server/<sub>`) gets `allowRemember: boolean` (inside the `server` object next to `label`/`version`); the PC check-in answer (the object built near `usb: …, next: …`, `main.part.js` ~654) gets `"remember": true|false` (the server's `allow_remember`). Admins who may see the server may read it; changing needs the same rights as the existing per-server changes (follow the pattern of the neighbouring routes, e.g. renaming a server). Add an audit line "PC options changed" without values secrets (there are none).
5. Tests: extend `worker/test` (keep all 389 existing passing; add checks for each rule above: version gate, role gates 403, body/result cleared after read, `allow_remember` default/changes/ping answer, network super-only). Run with `sh worker/test/run.sh` **after** `node worker/build.mjs` only in your own scratch copy if the harness needs worker.js — if the test runner needs the built file, build it, run the tests, and tell the integrator in your report (it is regenerated anyway).

## 3. Admin page — PAGE package

Files: `web/src/js/*.js`, `web/src/*` (css/html fragments as the build expects), `web/test/*`, `web/build.mjs` only if a new file needs registering. Produces `web/portal.html` with `node web/build.mjs` and runs the page tests (`web/test`, Playwright; see how the existing specs run). Never edits `worker/`. Read `CONTRACT-1.6-web.md`, then the existing tab modules for the patterns (cards, pills, dialogs, `M.get/M.post`, `say/sayErr`, the save bar). Look and feel = the existing tabs; no new colours.

1. **Network tab**: stays in `TAB_LIST` but is shown only when `isSuper()` **and** `S.live && S.live.network === true` (`tabsFor()` filters; if the open tab disappears, go to Dashboard). Never request `/api/network*` otherwise. In **Details** (super only, monitor present) a card "Network page": text "Shows every device the server can see on its own network. Off by default: it lists other computers." + switch → `M.post("/api/settings", { network: { visible: bool } })`, then reload live.
2. **Seats**: Users & access → the server-wide settings area ("Everyone"): a field "People at one time" (0 = no limit) + checkbox "Administrators do not count" → `M.post("/api/settings", { seats: { max, exemptAdmins } })` (super only; disabled with the text "Only the main administrator can change this." for admins). Show `used of max` from `S.live.seats` on the Dashboard KPI card "people now" (small text "limit N", pill red when `full`).
3. **Windows users** — new tab `{ id: "winusers", label: "Windows users", mon: true }` after Users & access, new file `web/src/js/85-winusers.js`: list from `GET /api/winusers` (search box, columns: name + full name, state pills `Signed in` `Disabled` `Locked` `Admin` `Remote Desktop`, last sign-in), per-row menu: Edit…, Reset password…, Disable/Enable, Unlock, Delete…; button "Add user…" (dialog: user name, full name, password with **Generate** button, checkboxes "Allow Remote Desktop", "Password never expires", "Must change password at next sign-in"). A generated or reset password is shown **once** in a dialog with a Copy button and the sentence "Write it down now. It cannot be shown again." Admins (role not super) see the list read-only with the note "Only the main administrator can change Windows users." Domain: when `mode === "member"` and no login is configured, a card "To manage domain accounts, give SI Remote a domain login" with a form (account + password → `domainlogin`), and when configured a line "Using CONTOSO\\svc" with "Forget"; texts: "Accounts of the domain are changed with this login. It needs permission to create users." Below the list a card **Password rules** (`GET/POST /api/passpolicy`): fields as the contract; checkbox "Windows asks for a password every time (Remote Desktop)" shown only when `rdpPrompt.alwaysPrompt` with a "Stop asking" button (explain: the PC remembers the password; `forcedBy:"policy"` → "A Windows policy sets this; it may come back"); read-only with a note when `!editable`.
4. **Backup** — new tab `{ id: "backup", label: "Backup", mon: true }` (super only; hidden for admins), file `web/src/js/87-backup.js`: job cards (name, what, where, schedule, last result pill, buttons Run now / Edit / Delete), "Add backup…" wizard-like dialog (name; what to back up: list of folders typed or picked with the existing folder picker `/api/browse`, SQL databases text list; when: days + time; keep N; destination type radio with the fields of §1.5; "Encrypt with a password" + passphrase; **Test destination** button before Save), a "Recent runs" list, and a running bar (percent/step) polling `/api/backup` every 3 s only while a run is going. Wording: the destination choices are "A folder or network share", "FTP or FTPS server" and "S3-compatible storage"; the helper text under the last one may say "for example IDrive e2". The 1.6 rule stays: the words Cloudflare, Access, Zero Trust, Worker, KV and D1 appear nowhere in the page.
5. **Details** tab (admins of that server and super): switch "Let people save their Windows password on their PC" → `W.post(W.sv("/pc-options"), { allowRemember })`; initial value from the server detail `allowRemember`.
6. Mock server (`web/test/mock-server.mjs`) and specs updated for every new route; the existing 97 checks keep passing.

## 4. PC client — CLIENT package

Files: everything under `src/ClientSetup/` (and nothing else; `src/Shared/Dpapi.cs` exists, do not edit it; `Theme`/`Widgets` are read-only).
1. **Own connection window** `internal sealed class RdpWindow : Form` (new file `RdpWindow.cs`), used by `Launcher.Open()` (hotkey Ctrl+Alt+Q, "Open now" buttons). Embeds the Windows Remote Desktop ActiveX control without any generated wrapper: `class RdpHost : AxHost { public RdpHost() : base("8B918B82-7985-4C24-89DF-C33AD2BBFBCD") { } }` (MsRdpClient9NotSafeForScripting, Windows 8.1+/Server 2012 R2+), `((System.ComponentModel.ISupportInitialize)host).BeginInit()` → add to the form with `Dock = Fill` → `EndInit()` → `dynamic ocx = host.GetOcx()`. Configure through `dynamic` (no trimming is used; `Microsoft.CSharp` is part of .NET 8): `Server = "127.0.0.1"`, `AdvancedSettings9.RDPPort = <LocalPort>`, `UserName`, `Domain` (when the saved sign-in has `DOMAIN\user`), password through `IMsTscNonScriptable` (declare `[ComImport, Guid("C1E6743A-41C1-4A74-832A-0DD06C1C7A0E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface IMsTscNonScriptableNative { string ClearTextPassword { set; } }` — only the first vtable slot is used; `Marshal.GetIUnknownForObject`/cast; if the cast or the call throws, continue without a password so the control shows its own logon), `AdvancedSettings9.EnableCredSspSupport = true`, `AuthenticationLevel = 0` (the tunnel has already authenticated both ends; document this in a comment), `RedirectClipboard = true`, `RedirectPrinters = true`, `RedirectDrives = false`, `SmartSizing = true`, `EnableAutoReconnect = true`, `MaxReconnectAttempts = 20`, `DesktopWidth/DesktopHeight` = the host's size, `ocx.Connect()`. A 1-second `System.Windows.Forms.Timer` reads `ocx.Connected` (short: 0 no, 1 yes, 2 connecting): after having been connected and then 0 for 3 seconds → close the window; never connected within 45 s → show a panel "Could not connect." with **Try again** and **Open with Remote Desktop** (fallback below). **Everything is wrapped so that any exception on the way (control not registered, `GetOcx` fails, property missing) falls back to the old `mstsc` path** instead of showing an error.
   Window: title = the server's name (`ClientConfig` has it or can get it; never the tunnel host name, `127.0.0.1` or a port), same icon as the program, maximised, F11 toggles borderless full screen, one window at a time (a second Ctrl+Alt+Q brings it forward: named `Mutex` + `FindWindow`/`SetForegroundWindow`), minimum size 800×600, closing it asks nothing (Remote Desktop keeps the session; the server decides what happens to it). No toolbar, no menu, no address anywhere. The WinForms threading model: the window runs on an STA thread (`[STAThread]` main already; if `Launcher.Open()` can be called from a hotkey thread, create the form on a new STA thread with `Application.Run`).
2. **Saved sign-in** (new file `SavedSignIn.cs`, internal static class): before connecting, when no sign-in is saved the window shows a small panel (user name, password, checkbox "Remember on this PC" shown only when allowed) instead of the desktop; with **Connect** it proceeds. Stored in `%LOCALAPPDATA%\SIRemote\signin.dat` = `Dpapi.Protect(json, machine:false)` where json = `{ "user": "…", "password": "…" }` (only when the box is ticked, written atomically; never logged). `Forget` link in the panel and automatic deletion when remembering is not allowed. When Windows rejects the saved password (the control stays unconnected and then `Connected==0` within 20 s), delete it and show the panel again with "The saved password was not accepted."
   `AllowRemember`: DWORD `AllowRemember` in the client's HKLM key (same key as `LocalPort`; missing = 1). The connector **service** writes it whenever a check-in answer contains `remember` (bool); `Registration.PingAsync`'s answer type gets `Remember` (bool?).
3. **Fallback `mstsc.exe`**: `Launcher.RdpContent` gains `displayconnectionbar:i:0`, `pinconnectionbar:i:0`, `use multimon:i:0`, keeps everything else; used when the window cannot start or the person clicks **Open with Remote Desktop**.
4. Setup/Update/Uninstall screens and the End user / Admin start screen are unchanged except texts that mention "Remote Desktop" windows. Uninstall (`ClientInstaller.UninstallAsync`) also deletes `%LOCALAPPDATA%\SIRemote\signin.dat` of the **current** user (other users' files are left; mention in a log line).

## 5. Phone app — PHONE package

Files under `mobile/` only. The native Network tab is shown only when the person is a super-admin **and** the live data says `network: true` (parse `network` and `seats` in the live model; missing = false); the full admin window in the web view already shows every new tab, so no native screens are added for Windows users, Backup or password rules. Update `mobile/test` accordingly. (`flutter` cannot run here; use `/home/claude/tools/check-dart.sh`.)

## 6. Integrator (MON-CORE package, files listed there)

`MON-CORE` owns: `Monitor/PolicyModel.cs`, `Monitor/Rules.cs`, `Monitor/MonitorService.cs`, `Monitor/NetworkApi.cs`, `Monitor/LiveExtras.cs`, `Monitor/AccountsApi.cs` (only the `/api/settings` additions), new `Monitor/SeatGuard.cs`, `src/ServerSetup/Program.cs` (the `--restore` mode: `case "--restore": RestoreApp.Run(args.Skip(1).ToArray())` in the same style as the other modes; no elevation) and `src/ServerSetup/RemoveApp.cs` (uninstall also deletes `<DataDir>\backup` — it is inside the data folder that is deleted already; just verify) and registers `new WinUsersApi(ctx)` and `new BackupApi(ctx)` next to the other modules.

## 7. What every package reports back

A short report: files created/changed, any deviation from this contract (with the reason), "Needs from others", things that could not be checked here, and the output of the static checkers (`check-server.sh`, `check-client.sh`, `check-dart.sh`, the page and Worker tests that apply). Do **not** edit this contract; do not touch files another package owns.
