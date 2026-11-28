# SI Remote 2.7 – what changed (written and checked, NOT yet run on real machines)

Every program now updates itself from the files on Console → Program versions, and the people concerned see it happen. Needs the 2.7 `worker/worker.js` (WORKER_VERSION "2.7"); the R2 binding `FILES` from 2.4 is unchanged. An older PC, server or admin app keeps working as before; it simply sends none of the new reports.

## SI Remote Admin updates itself
* At start (after the saved sign-in was checked) and every 6 hours the admin window asks the service whether a newer AdminSetup is current. If so it downloads it in the background (resumed after a break), checks the fingerprint (SHA-256), and shows a bar across the top of the window: **"SI Remote Admin 2.7 is ready. [Restart now] [Later]"**. It never covers or interrupts a pairing or sign-in: the bar waits until that is done.
* **Restart now**: the window closes; the new file waits for it to end, copies itself over the installed copy (`%LocalAppData%\Programs\SI Remote Admin`, 10 tries a second apart), updates the Apps entry and opens SI Remote Admin again (at the same server when the window was locked to one).
* **Later**: nothing happens now; the next time SI Remote Admin starts it installs the update first, before the window opens.
* If the copy fails the update is forgotten and the old copy opens, so the admin is never left without the window; the next check offers it again.
* Phones are never offered the Windows program.

## PCs: a visible "blink"
* The connector service still installs only when no remote screen is open. 2.7 announces it first: "**SI Remote is updating to 2.7…**" bottom-right in every signed-in session (white card, company logo, 8 seconds), and after the installer "**SI Remote was updated to 2.7**" (or "could not be updated … keeps working as before").
* The next time someone opens the sign-in window it shows a thin bar "**Updated to 2.7**" once (per Windows user).
* While an update is downloaded but waits because a remote screen is open, the sign-in window's bottom line says "**An update is ready; it installs when you close SI Remote.**"

## Servers
* As before, the program window and the dashboard (Details → SI Remote version) show the pending update.
* New: ten minutes before the night window opens, **Windows administrators** signed in on the server get a message box (closes by itself after 60 seconds): "The SI Remote service on this server will update at 02:00; sessions are not interrupted." On a night when the update still waits for everyone to sign out it says "… at 02:00 once nobody is signed in …". Nobody else is told; with no administrator signed in nothing is shown. Each window start is announced once.

## Console → Program versions
* **Who runs the current version**: one line per program, e.g. "12 PCs on 2.7, 3 waiting (session open), 1 failed, 2 on older versions"; servers "… waiting (night window or people signed in) …"; admin apps "4 admin apps on 2.7, 1 on older versions" (by the version each sent with its last update check).
* **Servers**: every server with its version and what its monitor says (Downloading 2.7 / Downloaded, waiting / Updating now / Update failed / Not started / On 2.7) and **Update now** (super-admins) for a server that is behind. The server installs within a minute or two, outside the window: straight away when nobody is signed in, otherwise after a 5-minute message to everyone signed in ("… will update in 5 minutes (at 14:35); sessions are not interrupted."). "Update now" also gives a server that gave up after three failed nights three new attempts.
* The Make current dialog for AdminSetup now says what admin apps do.

## Contract

### Service (Worker)
* Schema (added once by ensureSchema): `devices.upd_state`, `devices.upd_ver`, `devices.upd_at`; `servers.install_now INTEGER NOT NULL DEFAULT 0`; `admin_devices.app_ver`.
* `upd` = `{ state: "downloading"|"ready"|"waiting"|"updating"|"failed", version }` (anything else → null).
  * Check-in body (`POST /api/device/ping`): `upd` object or null. Stored in `devices.upd_*` when it changed; a body without `upd` (a PC before 2.7) leaves them alone.
  * Heartbeat body: `upd` object or null, kept (cleaned) in `servers.stats`.
* `GET /api/a/release/check` (bearer of a paired admin device; version in header `X-App-Version` or query `v`): 400 without a valid version; stores `admin_devices.app_ver`; answers `{version, size, sha256}` of the current `admin` release when it is newer than the app's version, else `{}` (also `{}` without the `FILES` binding and for a device whose platform is not "windows"). Only for bearer devices: `/console/api/release/check` and `/a/api/release/check` are 404.
* `GET|HEAD /api/a/release/admin/<version>` (same auth, Windows devices only): like `/api/pc/release` — 200/206 with `Range`, 416, `X-Sha256`, `X-Release-Version`, `Content-Disposition: AdminSetup-<v>.exe`; 60 requests a day per device (KV `rld:a:<deviceId>`).
* `GET /releases` (super) gains `admins: {<version|"unknown">: n}` (Windows admin devices not revoked), `summary: {user|admin|server: {version, total, on, behind, waiting, failed, updating}}` (on = running the current version or newer; waiting/failed/updating count only reports about the current version; `version: null` and zeros when none is current) and `serverList: [{sub, label, version, lastSeen, installNow, upd, behind}]` ordered by label.
* `POST /releases/install-now {sub}` (super; cross-site check as usual): 404 unknown server, 503 no store, 409 "No ServerSetup version is current…" / "This server already runs ServerSetup X." → `{ok, version}`; sets `servers.install_now = 1`; audit "Server update requested".
* Poll answer (`POST /api/agent/poll`) gains `report: true` while `install_now = 1`; heartbeat answer gains `update.installNow: true` once (cleared when sent, and also when nothing is offered).
* `WORKER_VERSION` "2.7" (`/me.version`, `<meta name="sir-version">`).

### PC (UserSetup)
* `ClientUpdater.Report()` → check-in `upd`. `Tick`: busy → notice `waiting`; idle → notice `updating`, the installer starts 12 s later (`AnnounceDelay`), after one more idle check (a screen opened meanwhile puts it back to waiting, the attempt is not counted). `RunSilent` writes `updated` (success) or `failed` (and then starts the helpers again in every session). Service start (`UpdateNotice.AtServiceStart`): `updating` for the running version → `updated`; for another version older than 30 min → `failed`; a `waiting` for a version not newer than the running one is removed.
* `UpdateNotice` (`src/ClientSetup/UpdateNotice.cs`): `%ProgramData%\SIRemote\update\notice.json` `{state:"waiting"|"updating"|"updated"|"failed", version, at (ISO UTC)}`, written via a temp file, own ACL (SYSTEM + Administrators full, Users read; the folder stays SYSTEM + Administrators). Written only when state or version changes.
* The device helper (`--device`, every session) polls every 10 s; `ToastText`: `updating` for a newer version, `updated` for its own version, `failed` for a newer version, each notice once and only while ≤ 30 min old → `UpdateToast` (borderless, top-most, no focus, bottom-right, logo, 8 s, click closes).
* Sign-in window state message gains `updatedTo` (string, once per Windows user per notice, remembered in `%LocalAppData%\SIRemote\update-seen.txt`, update ≤ 7 days old) and `updatePending` (bool). Page: `#upd-bar` (stays until closed or 12 s) and `#upd-foot`.

### Admin app (AdminSetup)
* `src/ClientSetup/AdminUpdate.cs` `AdminUpdater`: `CheckAndFetchAsync` (one at a time) → `%LocalAppData%\SIRemote\update\AdminSetup-<v>.exe(.part)` + `admin-ready.json {version, path, sha256}`; `Pending()` re-hashes; `StartInstaller` → `AdminSetup-<v>.exe --update --parent <pid> [--server <id>]`; `InstallPendingAtStart` (installed copy only, before the window); `CleanUp`.
* `AdminInstaller.RunUpdate` (`--update`, handled in `Program.AdminMain` before anything else): waits ≤ 60 s for the parent, copies over `ExePath` (10 × 1 s), `MakeStartMenu` + `Register` (Apps entry version), starts the installed copy with the remaining arguments; on failure forgets the update and starts the old copy. Exit 0/1. Log: `%LocalAppData%\SIRemote\admin.log`.
* `PortalForm`: bar `updBar` (Dock Top), checks start after `/me` succeeds, timer 6 h; the bar is shown only when no sign-in is under way (`signInDepth`, `ticketPending`, `renewing`, `signingOut`); Restart now is ignored during one.

### Server (monitor)
* Heartbeat body `upd = UpdateAgent.Report()`: `updating` (installer started), `waiting` (state file, attempts < 3 or Update now pending), `failed` (3 attempts), `downloading`, or null.
* `Agent`: `update.installNow` → `TakeInstallNow()`; `PollResult.Report` → `ctx.ReportSoon`.
* `UpdateState` gains `installNow`, `installNowAt`, `warnedFor`. Update now: attempts reset; nobody signed in (no Active/Connected session) → install at the next 60-s tick; else `SessionTools.ShowMessage` (60 s) to every signed-in session and install 5 minutes later. `/api/live` `update.at` shows that time.
* `WarnAdmins`: outside the window, when the window starts in ≤ 10 min and that start was not announced (`warnedFor`): message (60 s) to the Active sessions of known members of Administrators (`Identity.WarmAdmins` + `AdminPeek == true`; an unknown answer tells nobody).

## Tests
* `worker/test/v27.test.mjs` (62 checks; the suite is 1161), `web/test/spec-v27.mjs` (5 tests; the suite is 269). Version assertions moved to 2.7.

## Honest limits
* Not run on Windows yet: the C# was checked with the static checkers only (`check-client.sh`, `check-server.sh`: 0 problems).
* The PC toast relies on Windows letting a standard user open `notice.json` by its full path inside a folder they cannot list ("bypass traverse checking", granted to Everyone by default). Where a policy removed that right, nobody sees the toasts or the sign-in lines; the update itself is unaffected.
* The "updating" toast comes from the old helper, which the installer ends a few seconds later; the "updated" toast comes from the restarted helper. A session where the helpers do not run (e.g. signed in before 2.6 and never signed out) sees neither.
* The connector service still forgets its attempt count when it restarts (as in 2.4), so a PC whose installer keeps failing can try again after each service restart; each failed try is now visible ("could not be updated").
* "Update now" reaches a server at its next poll (seconds to 20 s while idle) and heartbeat (the next 30-second sample); a server whose monitor is down never sees it, and the flag is cleared at the first heartbeat even if the file is not yet downloaded (the monitor keeps it in memory and in its state file once downloaded; a monitor restart before the download completes loses the request).
* The admin window's checks need a working sign-in; a PC that is not paired never checks. A copy that cannot be replaced (e.g. a second SI Remote Admin window still open) is reported in admin.log and the old copy keeps running.
