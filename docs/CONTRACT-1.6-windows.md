# SI Remote 1.6 — Windows contract (server monitor, workspace, PC client, server app)

Read `CONTRACT-1.6-api.md` first (JSON shapes, policy model, security rules). This file says **who writes which C# file, what the files must offer each other, and how the Windows mechanics work.**
Design source of truth: `/tmp/claude-0/-home-claude/783bce21-0960-559f-af1d-6902836b216d/scratchpad/design/project/*.dc.html` (open the board that is named in your brief and copy its texts, sizes, colours and behaviour; the HTML files are readable, the CSS inside them is the spec).

## 0. Ground rules for everybody who writes C#

* **Nothing can be compiled here** (no dotnet, no mono). The owner builds on Windows with `build.cmd` (.NET 8, WinForms, `Nullable` enabled, `ImplicitUsings` enabled → `System`, `System.IO`, `System.Linq`, `System.Collections.Generic`, `System.Net.Http`, `System.Threading`, `System.Threading.Tasks`, `System.Windows.Forms`, `System.Drawing` are implicit). **A single compile error stops the whole product**, so write plain, conservative C# 12:
  * no APIs you are not sure exist in .NET 8 / `net8.0-windows`; prefer APIs already used in this code base; when you use a Win32 function write the `[DllImport]` yourself with exact signatures; check each `using`;
  * every `switch` expression exhaustive (`_ =>`), every code path returns, no unassigned locals, no `out` parameter left unassigned, no duplicate type names (grep first), no member named like its enclosing type, `readonly` fields not assigned outside constructors;
  * nullable warnings are not errors, but do not write code that dereferences null on a normal path; use `?`/`!` deliberately;
  * `internal` for your types unless the policy classes (they are `public` because they are serialised); no `public` member exposing an `internal` type of another assembly (there is only one assembly);
  * Windows-only APIs are fine (`Microsoft.Win32.Registry`, P/Invoke, WinForms).
* After writing, **run the static checkers** on the whole project (they only know brackets and references to this code base's own types, so they do not replace careful reading):
  `sh /home/claude/tools/check-server.sh` (server project: `src/ServerSetup` + `src/Shared`) and
  `sh /home/claude/tools/check-client.sh` (PC client project: `src/ClientSetup` + `src/Shared`).
  The checker ignores types it cannot find, so it will **not** warn about a missing class: you must verify by reading that every type and member you use exists (grep for it) or is listed in §3 as someone else's. Any error it prints for your files is yours.
* Then **re-read every file you wrote once, slowly, as the compiler would**. Missing `using System.Text.Json;` and wrong member names are the usual faults. Look at the actual definitions in the files you depend on (`Native.cs`, `Collector.cs`, `Store.cs`, `Rules.cs`, `PolicyModel.cs`, `MonitorContext.cs`, `Common.cs`).
* Only edit files your package **owns** (§2). If you need a change in someone else's file, do not make it: describe it in your final report ("Needs from others"). Never `Write` (overwrite) a file you did not create; use `Edit` only on files you own.
* Logging: `Log.Write("…")` (plain English, no secrets, no tokens). Never log passwords/tokens/secrets.
* **No provider words** in anything a person can see: never "Cloudflare", "cloudflared", "argo", "Access", "Zero Trust", "worker", "KV", "D1". The words "SI Remote", "link", "tunnel" and "usage monitor" are fine. Texts are short, kind, plain English for office staff.
* **No web addresses of the console or monitor** may ever be shown, logged for people, copied to the clipboard or placed in a shortcut that a user can read. Web pages inside the apps are shown in a WebView2 control with no address bar, no context menu, no developer tools, no pop-ups, no navigation away from the allowed origin.
* Time zone: everything on the server uses `DateTime.Now` (server local time), like 1.5.
* Resource budget (an explicit promise to the customer): everything you add to the monitor must keep SI Remote's own use under about **2 % of one core and 200 MB in total** on a 50-user server. Background loops sleep; no busy polling faster than every 2 s; one scan/enumeration at a time; large lists capped.
* Security stance: input from the web page is hostile. Validate lengths, characters and paths. Never build a command line from user text; pass arguments as separate arguments (`ProcessStartInfo.ArgumentList`). Never run anything from a path the request supplied except tiles the administrator added to the catalog (and those only inside the person's own session).

## 1. Executable modes (already wired in `Program.cs`)

`SIRemoteServer.exe` is the installed copy of `ServerSetup.exe` (`ServerConfig.ExePath`).

| argument | what it is | runs as |
|---|---|---|
| (none) | Server Setup window (`MainForm`) | administrator |
| `--monitor` | usage monitor service `SIRemoteMonitor` | SYSTEM |
| `--link` | link service `SIRemoteLink` | SYSTEM |
| `--dashboard` | opens the admin window of this server (`LocalDashboard.Open`) | administrator |
| `--remove` | takes SI Remote off this server (`RemoveApp.Run`): asks once, undoes the workspace and firewall changes, stops and deletes both services, deletes the data folder, `HKLM\SOFTWARE\SIRemoteServer` and the program folder. People who are signed out are cleaned too: `ShellRegistry.RemoveAll` opens their `NTUSER.DAT` for a moment under a temporary name, removes SI Remote's values and closes it again. **The program folder stays** only for accounts it could not clean (`ShellRegistry.LeftBehind()`, listed as `DOMAIN\name`), because their next sign-in starts `SIRemoteServer.exe --workspace` as their shell; the result window names them and says their limits stay until an administrator removes them. The red **Uninstall…** button at the bottom left of Server Setup does the same (`RemoveApp.RunFrom(owner, beforeRemoval)`: same question, "No" preselected, same removal in a window over Server Setup, then Server Setup closes; the removal window cannot be closed while it works, also not with Alt+F4); it is visible only on the two first screens and only while `RemoveApp.IsInstalled()` (settings, service or program folder present). | administrator |
| `--workspace` | the workspace shell → `SIRemote.Workspace.ShellApp.Run()` | the signed-in person |
| `--notice <file>` | one notice window → `SIRemote.Workspace.NoticeApp.Run(string file)` | the signed-in person |

**Elevation.** `app.manifest` says `asInvoker`, not `requireAdministrator`: Windows starts `--workspace` as the shell of an ordinary person and the monitor starts `--notice` in their session, and a permission prompt there would stop both. `Program.Main` therefore runs `--monitor` and `--link` (started by the service manager as SYSTEM) and `--workspace` / `--notice` (the signed-in person; log in `%LOCALAPPDATA%\SIRemote`) without any check, and for every other mode (wizard, `--dashboard`, `--remove`) starts itself again with the `runas` verb when the process is not an administrator (and shows a short message if the person says no).

`ShellApp.Run()` and `NoticeApp.Run(string)` are `internal static` methods that call `Application.Run(...)` and return when the window closes. `Program.cs` has already called `ApplicationConfiguration.Initialize()` and set `Log.FilePath` (to the person's `%LOCALAPPDATA%\SIRemote\workspace.log` / `notice.log`).

## 2. Work packages and file ownership

| package | owner files (create/modify) | board(s) |
|---|---|---|
| **MON-ACCOUNTS** | `src/ServerSetup/Monitor/AccountsApi.cs`, `Identity.cs`, `SessionOrigin.cs`, `SessionTools.cs`, `AppCatalog.cs`, `DomainInfo.cs`, `OwnUse.cs`, `LiveExtras.cs` | A1 Users & access, Dashboard, Details |
| **MON-NETWORK** | `Monitor/NetworkApi.cs`, `NetworkScanner.cs`, `Oui.cs` (+ optional `oui.csv`) | A1 Network |
| **MON-SECURITY** | `Monitor/SecurityApi.cs`, `SecurityManager.cs`, `Offenders.cs`, `Firewall.cs` | A1 Security, A2 |
| **WS-HOST** | `src/ServerSetup/Workspace/WorkspaceHost.cs`, `SessionLauncher.cs`, `ShellRegistry.cs`, `FolderAcl.cs`, `HoursGuard.cs`, `Notices.cs` | — (E5–E8 logic) |
| **WS-SHELL** | `Workspace/ShellApp.cs`, `ShellForm.cs`, `Taskbar.cs`, `NoticeApp.cs`, `NoticeForm.cs`, `TileIcons.cs`, `DriveMapper.cs` | E2, E2b, E3, E4–E8 (look) |
| **CLIENT** | everything under `src/ClientSetup/`, plus `src/Shared/WebViewRuntime.cs` | E1, A1 window, P1 behaviour |
| **SERVER-APP** | `src/ServerSetup/MainForm.cs`, `LocalLogin.cs`, `DashboardForm.cs`, `Cleanup.cs`, `Link.cs`, `ServerConfig.cs`, `ProvisionClient.cs` | A2 |
| **PHONE** | everything under `mobile/` | P1–P5c |

Already written by the integrator (do not edit; ask in your report): `Monitor/PolicyModel.cs`, `Monitor/Rules.cs` (`Policy`, `UserRule`, `Enforcer`), `Monitor/MonitorContext.cs` (`IApiModule`, `IBackground`, `MonitorContext`, `AlertQueue`), `Monitor/MonitorService.cs`, `Monitor/Agent.cs`, `Workspace/Notice.cs` (`Notice`, `WorkspaceFile`), `Program.cs`, the `.csproj` files, `Shared/Common.cs`.

`MonitorService.OnStart` already does: `modules.Add(new NetworkApi(ctx)); modules.Add(new AccountsApi(ctx)); modules.Add(new SecurityApi(ctx));` and starts every module that implements `IBackground`. `Enforcer.Tick()` already calls `Workspace.WorkspaceHost.Tick(p, sessions, this)` every 2 s inside a try/catch. `/api/live` calls `LiveExtras.Add(ctx, jsonObject)`.

## 3. What the packages offer each other (exact signatures)

```csharp
// MON-ACCOUNTS  (namespace SIRemote.Monitor)
internal sealed class AccountsApi : IApiModule, IBackground { public AccountsApi(MonitorContext ctx); … }   // /api/accounts /account /settings /apps /browse /session ; Start() runs the own-use sampler
internal static class LiveExtras { public static void Add(MonitorContext ctx, System.Text.Json.Nodes.JsonObject live); }  // peakCpuToday, own, domain, port; per snapshot.users[]: via, address, workspace
internal static class SessionOrigin { public static (string Via, string Address) Of(Store store, int sessionId, string user); } // Via "link" | "direct"
internal static class Identity
{
    public static bool TryResolve(string text, out string account, out string sid, out string shortName); // "priya", "DOM\priya", "priya@dom.local" → account "DOM\priya", SID string, short name "priya"
    public static string? SidOf(string domain, string user);                                          // null when unknown (may wait up to 2 s for a first lookup)
    internal static (bool Known, string? Sid) SidIfKnown(string domain, string user);                  // never waits: (true, sid) | (true, null) = no such account | (false, null) = no answer yet
    internal static bool? AdminIfKnown(string domain, string user);                                    // never waits: true | false | null = no answer yet (starts the check in the background)
    public static bool IsAdministrator(string domain, string user);                                   // member (direct or through groups) of the local Administrators group; unknown ⇒ true (safe)
    public static string ShortName(string anyForm);                                                  // "DOM\priya" → "priya"
}
internal static class SessionTools                                                                    // thin wrappers, all return false on failure
{
    public static bool Disconnect(int sessionId);   // WTSDisconnectSession
    public static bool LogOff(int sessionId);       // WTSLogoffSession(wait:false)
}

// MON-NETWORK
internal sealed class NetworkApi : IApiModule, IBackground { public NetworkApi(MonitorContext ctx); }

// MON-SECURITY
internal sealed class SecurityApi : IApiModule, IBackground { public SecurityApi(MonitorContext ctx); }   // owns SecurityManager; sets ctx.PortState / ctx.LinkState; raises ctx.Alerts
internal static class Firewall { /* existing members stay */  public static void RemoveAll(); }            // deletes every rule SI Remote made ("SI Remote - public RDP", "SI Remote - blocked addresses", legacy names) — used at uninstall

// WS-HOST  (namespace SIRemote.Workspace; needs `using SIRemote.Monitor;`)
internal static class WorkspaceHost
{
    public static void Tick(Policy p, List<Native.WtsSession> sessions, Enforcer rules);   // called every 2 s on a worker thread, must not throw, must be cheap when nothing changed
    public static void RemoveAll();                                                         // undo everything SI Remote added for workspace users (registry, also of people who are signed out; ACL entries; files); used at uninstall
    public static volatile string[] Overridden = Array.Empty<string>();                     // settings that Windows (domain) policy keeps changing back, e.g. "drives", "printers", "clipboard"
}
internal static class Notices
{
    public static bool Show(Notice n);                                                      // fills Id, EndsAt; writes <DataDir>\notices\<id>.json; starts "--notice <file>" in n.SessionId; false when it cannot be shown
    public static bool Message(int sessionId, string text, string company);                // E7  "Message from your administrator"
    public static bool SignOutWarning(int sessionId, int seconds, string reason);          // reason "admin" or "access": E5 look (countdown + bar + "Sign out now"); also registers the sign-out deadline in WorkspaceHost
    public static bool Info(int sessionId, string title, string text);                     // a plain notice with the "info" icon (used for the program-limit messages)
    public static bool NotAvailable(int sessionId, string? text = null);                   // E4
}

// WS-SHELL  (namespace SIRemote.Workspace)
internal static class ShellApp   { public static void Run(); }
internal static class NoticeApp  { public static void Run(string noticeFile); }

// CLIENT (shared, namespace SIRemote)
internal static class WebViewRuntime { public static bool IsInstalled(); public static Task<bool> EnsureAsync(IWin32Window? owner); }   // offers to install the WebView2 runtime when missing
```

`Enforcer.Notify` (in `Rules.cs`, integrator) already tries `Workspace.Notices.Info(...)` before the old message box.

## 4. Notices (E4–E8) — `Notice` JSON and texts

`Notices.Show` serialises `Notice` with `JsonSerializerDefaults.Web`. Folder `<DataDir>\notices` is created with an ACL that gives *Users* read/execute and SYSTEM/Administrators full control (so the notice process, which runs as the person, can read the file; it deletes nothing — the monitor deletes files older than 10 minutes). The process is started with `SessionLauncher.StartAsUser(sessionId, exePath, "--notice \"<file>\"")`. A session that is disconnected or has no interactive desktop gets no notice (return false).

| call | Kind / Icon | Title | Text | Meta | Button | Countdown |
|---|---|---|---|---|---|---|
| `Message(s, text, company)` | message / chat | Message from your administrator | the text (≤ 300) | `company + "  ·  " + h:mm tt` | OK | none |
| `SignOutWarning(s, 60, "admin")` | access-changed / signout | You are being signed out | Your administrator is signing you out. Save your work now. | — | Sign out now | 60 s, bar, label "Signing out in" |
| `SignOutWarning(s, 60, "access")` | access-changed / signout | Your access has changed | Your administrator changed what you can use. You will be signed out shortly so the change can apply. Save your work now. | — | Sign out now | 60 s, bar |
| hours warning | hours-warning / clock | Working hours end at 7:00 pm | Please save your work and close your programs. You will be signed out automatically. | — | OK | `WarnMinutes` min, label "Signed out in", `SignOutAtEnd` |
| hours over | hours-over / signout | Working hours are over | You are being signed out. Your hours are 9:00 am to 7:00 pm, Monday to Saturday. If you need to work now, ask your administrator. | — | Sign out now | 45 s, label "Signing out in", `SignOutAtEnd` |
| PC not allowed | pc-not-allowed / pc | This PC is not allowed for your account | Your administrator has allowed this account only on certain PCs. You are on **{Pc}**.\nIf you need to work from this PC, ask your administrator. | — | OK | 15 s then sign out (`SignOutAtEnd`, no visible countdown) |
| `NotAvailable(s)` | not-available / lock | Not available for your account | Your administrator has not given this account access to that. If you need it, ask your administrator. | — | OK | none |
| blocked person (1.5 rule) | blocked / lock | Access blocked | Your administrator has blocked your access to this server. You will be signed out now. | — | OK | 8 s, `SignOutAtEnd` |
| `Info(s, title, text)` | info / info | the title | the text | — | OK | none |

Hours text rules: times as `h:mm tt` lower-case "pm" ("7:00 pm"); days as "Monday to Saturday" for a run of days, otherwise "Monday, Wednesday and Friday"; the server's local time.
Whenever a countdown ends or "Sign out now" is pressed on a notice with `SignOutAtEnd`, the **notice process** signs the person out (`ExitWindowsEx(EWX_LOGOFF)`), and the **monitor** is the backup: `WorkspaceHost` keeps a table of pending sign-outs `{sessionId, logonTime, deadline}` and calls `WTSLogoffSession` at `deadline + 5 s` if that same session (same id **and** same logon time) is still there.

## 5. Workspace mechanics (WS-HOST decides, WS-SHELL displays)

**Who:** a rule with `Mode == "workspace"`, for an account that is **not** an administrator. Administrators and accounts that do not exist always get the normal desktop, even if a rule says otherwise.

**"No answer yet" never means "no workspace".** The host asks `Identity.AdminIfKnown` and `Identity.SidIfKnown`; neither waits. Right after the service starts (and while a domain controller does not answer) an account's name or administrator check may have no answer yet. Such a person is left exactly as they are, and `WorkspaceHost.Settled(policy)` is false while any workspace person's answer is missing. While it is false the host only **adds**: it does not delete workspace files, does not remove registry values of people who were switched back to Full desktop (`Cleanup`), does not make folders read-write again (`FolderAcl.ApplyDesired(…, removeUnlisted: false)`), and `EnsureShells` skips a workspace person whose administrator check has no answer (no "Restored", no new shell). An account that does not exist (the lookup answers "no such account") needs no answer and does not hold anything back; but a "no such account" right after a real answer counts as a failed lookup (`SlowLookups` keeps the real answer for up to an hour), because a domain controller that does not answer looks the same. `Identity.IsAdministrator` ("unknown ⇒ administrator") stays for the checks that restrict people, such as working hours.

**What the host keeps per workspace person** (`Tick` compares a signature and acts only on changes, plus a full re-check every 5 minutes):

1. `<DataDir>\workspace\<sid>.json` = `WorkspaceFile` (company = `Workspace.Company` or the server label; tiles resolved from the catalog in the person's order; folders; style; revision; openAtSignIn). Folder ACL: Users read/execute. Written atomically (`.tmp` + move).
2. In the person's registry hive — **only while that hive is loaded** (`HKEY_USERS\<sid>` exists, i.e. the person has a session, active or disconnected). **The monitor never loads or unloads `NTUSER.DAT`**: a hive left loaded would stop the person's next sign-in from loading their profile. (The one exception is the uninstall, see the ledger paragraph below.) People who are signed out are prepared when they sign in (see 4):
   * `Software\Microsoft\Windows NT\CurrentVersion\Winlogon` → `Shell` (REG_SZ) = `"<ExePath>" --workspace`.
   * Restrictions that make "hide and block" true (all under `Software\Microsoft\Windows\CurrentVersion\Policies\…`): `Explorer\NoViewOnDrive` = bit mask of **every** drive letter except the person's folder letters (DWORD); `Explorer\NoDrives` = the same mask (hides them in Explorer), `Explorer\NoRun`=1, `Explorer\NoControlPanel`=1, `Explorer\NoDesktop`=1, `Explorer\DisallowRun`=1 with subkey `Explorer\DisallowRun` values `"1".."n"` = `cmd.exe powershell.exe powershell_ise.exe pwsh.exe regedit.exe regedt32.exe taskmgr.exe mmc.exe control.exe wscript.exe cscript.exe mshta.exe`, `System\DisableTaskMgr`=1 and `System\DisableRegistryTools`=1 (both under `Software\Microsoft\Windows\CurrentVersion\Policies`), and `Software\Policies\Microsoft\Windows\System\DisableCMD`=1 (a different parent key). These are the seven "Always blocked in the workspace" chips: Task Manager, Command Prompt, PowerShell, Run, Registry Editor, Control Panel, Settings.
   * Drive label (best effort): `Software\Microsoft\Windows\CurrentVersion\Explorer\DriveIcons\<letter>\DefaultLabel` = folder name.
   * A ledger `<DataDir>\workspace-applied.json` lists every SID the host touched and the value names it wrote, so that switching a person back to **Full desktop** (or removing them) removes **exactly** those values and nothing else; `RemoveAll()` (uninstall) does that for everybody: for people whose hive is loaded through that hive; for people who are signed out it opens the person's `NTUSER.DAT` under the temporary name `HKU\SIRemote-<sid>` (`reg.exe load`, the path comes from `ProfileList\<sid>\ProfileImagePath`), deletes exactly the ledger's values and keys, releases every handle (`GC.Collect`) and unloads it again (`reg.exe unload`, retried for up to 5 s). Values the host did not write are never deleted. The ledger entry of a person is dropped only when every one of their values is gone afterwards (`DeleteLedgerValues` returns false when a value could not be deleted or is still there); otherwise it stays, the monitor tries again at its next clean-up (once a minute; the failure is logged once per ten minutes) and the uninstall lists the person as left behind.
   **Windows fact:** `HKCU\Software\Policies` and `HKCU\Software\Microsoft\Windows\CurrentVersion\Policies` are read-only to the person themselves (children created by SYSTEM inherit that). Only the host (SYSTEM, hive loaded) or the elevated uninstall can remove the restriction values; the person can delete only the `Winlogon\Shell` value.
   A person who is signed out when they are switched back to Full desktop keeps their values until the next sign-in. Windows starts `SIRemoteServer.exe --workspace` from the old `Shell` value; when it finds **no settings file** (the file does not exist; an unreadable file does not count) it calls `ShellRegistry.RemoveOwnTraces()`, which removes the `Shell` value (only if it names `SIRemoteServer`) and *tries* the other values (each part on its own; for a standard user those normally fail and are logged), and then starts `explorer.exe`. The host sees the fresh session (step 4), removes the restriction values from the loaded hive with `ShellRegistry.Remove` and restarts Explorer once. After an uninstall nobody is left to do that, which is why `RemoveAll()` cleans signed-out people itself.
   If the uninstall cannot open someone's file (it is in use, or the profile lives on a profile disk), or a value is still there after the delete, that person stays in the ledger and `ShellRegistry.LeftBehind()` lists them as `DOMAIN\name` (accounts with no profile on the server are not counted; an account that Windows cannot name right now is listed by its SID, because a deleted account and one whose domain controller does not answer look the same, and keeping the program is the safe choice). The uninstall then keeps the program folder (otherwise Windows would find no shell for them and show a blank screen); the result window names them and says their limits (hidden drives, blocked programs) stay in their profile until an administrator removes them. The README lists the commands.
   * If `RegistryKey` shows the value is controlled by domain policy (the machine-wide policy hive sets it), do not fight it: record it in `AccountsApi`'s `overridden` list through `WorkspaceHost.Overridden` (a `static volatile string[]` of setting names such as `"drives"`, `"printers"`, `"clipboard"`; the MON-ACCOUNTS code reads it).
3. **Folder read-only** (`Access == "ro"`): add a DENY ACE for the person's SID on the folder with inheritance to subfolders and files, rights `WriteData | AppendData | WriteExtendedAttributes | WriteAttributes | DeleteSubdirectoriesAndFiles | Delete | ChangePermissions | TakeOwnership`. Remove the ACE when the access becomes `rw`, the folder is removed from the person, or the person goes back to Full desktop. Everything it adds is in the ledger `<DataDir>\folder-acl.json` `{sid, path, addedAt}`; the host re-reads the ledger on start, so a monitor restart never loses track. Read-write folders get **no** ACL change: Windows permissions on the folder still decide, and the editor tells the admin so.
4. **Fresh-session reconcile** (the first 90 seconds of a session, i.e. `LogonTime` less than 90 s ago): make the shell that is really running match the rule, in both directions, because the registry of a signed-out person could not be prepared.
   * Rule says workspace, but `explorer.exe` is the shell: write steps 1–2 now (the hive is loaded), kill that session's `explorer.exe`, start `"<ExePath>" --workspace` in the session as the person.
   * Rule says full (or the person is a known administrator or has no rule; a workspace person whose administrator check has no answer yet is skipped until it has one), but the ledger still lists the person (their SID must be known) (so SI Remote's values may still be in their registry): **once per session**, remove the values this feature wrote (ledger), kill the `--workspace` shell if it is running, and — only if the shell was running or a value was still there (`ShellRegistry.HasValues`; the workspace program may have cleaned them already) — kill that session's `explorer.exe` (it may have started under the old restrictions) and start `explorer.exe` in the session as the person.
   For older sessions the host only updates files and registry for the **next** sign-in and does nothing visible (the admin window says "applies when they sign in again" and offers "Sign out now"). After any reconcile, write a rule event ("Workspace started for accounts1" / "Normal desktop restored for accounts1").
5. **Safety net:** if a workspace person has an active (not disconnected) session older than 20 s with no `SIRemoteServer.exe --workspace` process in it, and the rule has not changed in the last minute, the host starts the shell again (at most 3 times per 5 minutes). If it still is not there, it starts `explorer.exe` for that session instead and logs rule event "Workspace could not start — normal desktop used". Never leave a person with a blank screen.
6. **Working hours** (all non-administrators, either mode): not allowed *now* ⇒ for a new or reconnecting session: notice "hours-over" (45 s) then sign out; `WarnMinutes` before the end: notice "hours-warning" **once per session per day** with `EndsAt` = the end time; at the end sign the person out (disconnected sessions at once). Rule events: "Signed out / Working hours". The check runs every 2 s but computes in memory; no I/O.
7. **Allowed PCs:** `Pcs.Mode == "only"` and the session's client name (`WtsSession.Client`) not in the list (case-insensitive, first 15 characters, ignore an empty client name) ⇒ notice "pc-not-allowed" (15 s) and sign out. Rule event "Signed out / PC not allowed: RECEPTION-2".
8. Clean-up of stale files: delete `<DataDir>\notices\*.json` older than 10 minutes and `workspace\<sid>.json` of people who no longer have a workspace rule.

**SessionLauncher** (WS-HOST): `StartAsUser(int sessionId, string exe, string args)` uses `WTSQueryUserToken` → `DuplicateTokenEx(TokenPrimary)` → `CreateEnvironmentBlock` → `CreateProcessAsUserW` with `lpDesktop = "winsta0\\default"`, `CREATE_UNICODE_ENVIRONMENT`, working directory = the exe's folder; returns the process id or 0. `FindProcesses(int sessionId, string exeName)` returns the processes of that session by image name (use `Process.GetProcessesByName` and `SessionId`). Close handles in `finally`.

**Identity.IsAdministrator** (MON-ACCOUNTS): call `NetUserGetLocalGroups(null, username, 0, LG_INCLUDE_INDIRECT = 1, out buf, MAX_PREFERRED_LENGTH, out read, out total)` with the name in `DOMAIN\user` form for domain accounts (`user@domain` is also accepted), look for a group whose name is "Administrators" (compare the localised well-known name by resolving the SID `S-1-5-32-544` to a name with `LookupAccountSid`). Cache for 60 s per account. Failure or unknown ⇒ `true`.

## 6. Security mechanics (MON-SECURITY)

* The state machine, texts and fields are in `CONTRACT-1.6-api.md` §2.8 and §3.4. State file `<DataDir>\security-state.json` (pending close, emergency, manual blocks, offender first/last times).
* `Policy.Port` stays the single source of truth for `Firewall.Apply`. Pending-confirmation, emergency access and auto blocks are implemented by computing an **effective** `RdpPortPolicy` (mode + allow list) that `SecurityManager` passes to `Firewall.Apply`; `Enforcer.Tick` also calls `Firewall.Apply(p.Port)` every 10 minutes — change that call site only through `SecurityApi`/`Firewall` (MON-SECURITY may add a static hook `Firewall.Effective` that `Firewall.Apply` consults, so that the 10-minute call in `Enforcer` does not undo emergency access). **Do not edit `Rules.cs`**; if that is not enough, say what you need.
* Extra firewall rule `SI Remote - blocked addresses` (inbound, TCP+UDP on the RDP port, `action=block`, `remoteip=<comma list>`, ≤ 400 addresses) for auto and manual blocks; deleted when the list is empty.
* Loopback RDP handshake test: connect `TcpClient` to `127.0.0.1:<RdpPort>`, send the X.224 Connection Request `03 00 00 13 0E E0 00 00 00 00 00 01 00 08 00 03 00 00 00` (RDP negotiation request asking for SSL/TLS|CredSSP), expect a TPKT header (`03 00`) and a Connection Confirm (byte 5 = `0xD0`) within 3 s. Time it ("0.4 seconds").
* Link health: `ServerConfig.LoadLinkHealthPort()` → `http://127.0.0.1:<port>/ready` returns 200 and JSON with `readyConnections` ≥ 1 when the link is connected. Link service state: `LinkInstaller.TunnelState()` ("running" | …).
* Failed sign-ins: `Store`/event log 4625 as 1.5 does (see `Store.cs`); do not add a second event-log reader loop if `Store` already has the data — use `ctx.Store.Logins(1)` (Kind "Failed", `Address`, `User`).
* Alerts: `ctx.Alerts.Raise("port-open", "…")` etc. (the queue applies the five e-mail switches). Texts: short sentences without addresses of the console.

## 7. Network scan mechanics (MON-NETWORK)

* Subnets: every IPv4 interface that is Up, not loopback/tunnel/virtual (skip names containing "Loopback", "Tunnel", "Bluetooth" always, and "vEthernet", "VMware", "VirtualBox", "Hyper-V" only when the adapter has no IPv4 gateway: the one adapter of a virtual machine and the external switch of a Hyper-V host carry the office network and keep their gateway), address is private (10/8, 172.16/12, 192.168/16) or link-local excluded; prefix ≥ 22 (larger networks: only the /24 around the server's address). At most 1024 hosts per scan.
* Discovery (parallel, ≤ 48 at a time, ~3 s per sweep): `SendARP` (iphlpapi) for each host (works without ICMP), plus the OS ARP table (`GetIpNetTable`) as a cross-check; ICMP echo is optional.
* Names: reverse DNS (1.2 s timeout) → NetBIOS node-status query (UDP 137, 600 ms) → "Unknown device". Maker: first 3 bytes of the MAC in `Oui.cs` (a built-in table of ≥ 150 common makers: Dell, HP, Lenovo, Intel, Realtek, Apple, Samsung, TP-Link, D-Link, Netgear, Cisco, Ubiquiti, Epson, Canon, Brother, Hikvision, Dahua, Xiaomi, Realme, Oppo, Vivo, Huawei, Asus, Acer, Microsoft, VMware, … you may only include entries you are certain about; a wrong maker is worse than "Not listed") plus an optional file `<DataDir>\oui.csv` (`B07B25,Dell` per line) that overrides it. Locally administered MACs (second hex digit of the first byte in 2, 6, A, E) ⇒ maker "Private address".
* Type guess: gateway ⇒ router; this server ⇒ server; TCP 9100/515/631 open or maker in printer list ⇒ printer; TCP 554/8000/37777 open or maker Hikvision/Dahua ⇒ camera; private MAC ⇒ phone; NetBIOS answered or maker Dell/HP/Lenovo/Asus/Acer/Intel/Realtek/Microsoft ⇒ pc; else unknown. Port probes only on devices without a name, one port at a time, 250 ms, max 8 devices per scan.
* Persistence: `<DataDir>\network.json` (devices keyed by MAC, first/last seen, `known`, name history); the first scan after install marks everything `known`. A scan runs at start (after 20 s), then every 5 minutes, and on `POST {action:"scan"}`; at most one at a time (a second request waits for the running one). Devices not seen for 15 minutes are `online:false`; devices not seen for 365 days are dropped.

## 8. PC client (CLIENT)

* **USB** (`UsbPolicy`): mode strings `allow | ro | block`. Applied by the PC connector service (SYSTEM) whenever the answer of `POST /api/device/ping` carries a different `usb` than the stored `HKLM\SOFTWARE\SIRemote\Usb` value. Mechanics per mode:
  * `allow`: delete `HKLM\SOFTWARE\Policies\Microsoft\Windows\RemovableStorageDevices` values `Deny_Read`, `Deny_Write`, `Deny_Execute` in the keys `{53f5630d-b6bf-11d0-94f2-00a0c91efb8b}` (removable disks), `{6AC27878-A6FA-4155-BA85-F98F491D4F33}` and `{F33FDC04-D1AC-4E8E-9A30-19BBD4B108AE}` (portable devices); `HKLM\SYSTEM\CurrentControlSet\Control\StorageDevicePolicies\WriteProtect` = delete; `HKLM\SYSTEM\CurrentControlSet\Services\USBSTOR\Start` = 3.
  * `ro`: removable disks `Deny_Write`=1 (and `Deny_Read` deleted), `WriteProtect`=1, `USBSTOR\Start`=3.
  * `block`: `Deny_Read`=1, `Deny_Write`=1, `Deny_Execute`=1 in all three keys, `USBSTOR\Start`=4.
  Only these value names are touched. After applying, report `usb` in the next ping body so the Worker sets `usb_applied`. Never block when the connector cannot reach the Worker (keep the last applied mode).
* **Ping cadence:** `ping` answer `{status, usb, next}`; sleep `Math.Clamp(next, 10, 900)` seconds (`Registration.DefaultPingSeconds` = 300 when the answer lacks `next`); first ping at service start. The Worker answers 15 only while an admin has the PCs tab open (or just changed a USB setting) and `PC_IDLE_SECONDS` (default 300) otherwise, so a PC learns a new setting within about 15 seconds when the tab has been open for a few minutes, and within 5 minutes otherwise. A `blocked` status behaves as in 1.5.
* **E1 toast:** when a removable disk is plugged in while mode is `ro` or `block`, show the toast of `PcToast.dc.html` ("USB drive blocked" / "USB drive is read only", texts exactly as on the board) in the signed-in person's session. A small helper process `ClientSetup.exe --usb-watch` is started at sign-in (HKLM `Run` value written by the installer, per user session); it listens for `WM_DEVICECHANGE` (`DBT_DEVICEARRIVAL`, volume + device interface) in a message-only window — like `HotkeyWindow` does — reads the mode from `HKLM\SOFTWARE\SIRemote\Usb`, and shows a topmost borderless toast at the bottom right for 6 s. The toast is its own small WinForms form (no web view).
* **Admin window:** replaces the native `AdminForm`/`ServerView`/`DevicesForm` screens. `PortalForm` hosts one `WebView2` that fills the window. Flow: existing pairing/sign-in (`AdminApi`, `AdminStore` — keep) → `AdminApi.TicketAsync("/a/")` → `CoreWebView2.Navigate(ticketUrl)`. The page then runs in portal mode (`/a/`). WebView2 settings: `AreDevToolsEnabled=false`, `AreDefaultContextMenusEnabled=false`, `AreBrowserAcceleratorKeysEnabled=false`, `IsStatusBarEnabled=false`, `IsZoomControlEnabled=false`, `IsPasswordAutosaveEnabled=false`, `IsGeneralAutofillEnabled=false`; handle `NavigationStarting` (cancel unless the host equals the ticket URL's host), `NewWindowRequested` (set `Handled=true`, never open), `DownloadStarting` (allow only `*.csv` downloads to the user's Downloads folder, show "Saved to Downloads"), `WebMessageReceived`. User data folder: `%LOCALAPPDATA%\SIRemote\webview` (so the session cookie survives for 12 h only; the page itself ends it). A "Sign out" inside the page posts `{type:"signout"}` to the host, which clears the stored device pairing (existing behaviour of 1.5 "Sign out"). The window title is "SI Remote · Admin". When the runtime is missing → `WebViewRuntime.EnsureAsync`, else a plain message with the Microsoft download link text (no URL shown for SI Remote itself).
* Everything else in `ClientSetup` stays as in 1.5.

## 9. Server app (SERVER-APP)

* `LocalDashboard.Open()` now opens `DashboardForm` (WebView2, same hardening as above) pointing at the monitor's loopback page after the one-time ticket sign-in (`/local/login?t=…` → cookie → `/`). If WebView2 cannot be used, fall back to the old browser start (loopback address only). The window title "SI Remote · Admin — <server label>". The page runs in mode `local`: it shows Dashboard, Network, Users & access, Security, Details only.
* `ServerApp.dc.html` (A2) is the Server Setup window with the new rows (security status, "Close it…", "Emergency access…", recovery steps). Implement what the board shows by calling the **monitor's loopback API** through a small `MonitorClient` (cookie via the same one-time ticket) — or by opening the admin window on the Security tab (`DashboardForm` accepts `startTab`). Prefer the second when the board's controls map 1:1 onto the Security tab; copy the board's texts for anything native.
* Remove every place in `MainForm.cs`, `Link.cs`, `ServerConfig.cs`, `ProvisionClient.cs` that shows or copies the monitor's web address or the console address (labels, message boxes, log lines meant for people, clipboard). The Remote Desktop address of the server (`ServerConfig.Hostname`) may stay in Server Setup (it is the connection address, shown to administrators of this server only).
* The data folder `<DataDir>` (`C:\ProgramData\SIRemote\monitor`) is closed to ordinary users: `ServerConfig.HardenDataDir()` (called by install and update) removes inherited access and gives SYSTEM and Administrators full control; the `workspace` and `notices` subfolders keep read access for Users, because the workspace and notice windows run as the person.
* `Cleanup.RemoveAll()` (new, internal static class in `Cleanup.cs`): called by `RemoveApp` (`--remove`) after the usage monitor is stopped and before the link service and the files are deleted. It calls `WorkspaceHost.RemoveAll()`, `Firewall.RemoveAll()`, deletes `<DataDir>\workspace`, `notices`, `folder-acl.json`, `workspace-applied.json`, `security-state.json`, `network.json`, and removes the Start-menu shortcut. Each step in its own try/catch with a log line; failures never stop the uninstall.
