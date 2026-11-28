using System.Security.AccessControl;
using System.Text.Json;
using SIRemote.Monitor;

namespace SIRemote.Workspace;

/// <summary>
/// The SYSTEM-side half of the SI Remote workspace. Every 2 seconds <see cref="Enforcer"/> calls <see cref="Tick"/> on a worker
/// thread (inside its own try/catch); Tick must never throw and must cost almost nothing when nothing changed. It writes each
/// workspace person's file and registry (only while their hive is loaded), keeps folders read-only, applies working hours and
/// allowed PCs, makes the running shell match the rule, and runs the sign-out backup for notices. See docs/CONTRACT-1.6-windows.md §5.
/// </summary>
internal static class WorkspaceHost
{
    /// <summary>Settings a machine (domain) policy keeps changing back after SI Remote wrote them (read by AccountsApi).</summary>
    public static volatile string[] Overridden = Array.Empty<string>();

    sealed record Pending(int SessionId, DateTime? Logon, DateTime Deadline);

    static readonly object Gate = new();
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    static readonly string ExplorerPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

    static List<Native.WtsSession> lastSessions = new();
    static readonly Dictionary<int, Pending> pending = new();                                  // sign-outs the monitor must finish as a backup
    static readonly Dictionary<int, DateTime> noticePids = new();                              // notice processes we started (so they are not mistaken for the shell)
    static readonly Dictionary<string, (string Sig, DateTime At, DateTime Changed)> appliedSig = new(); // by SID
    static readonly Dictionary<string, string[]> overBySid = new();
    static readonly Dictionary<string, List<DateTime>> restartAttempts = new();                // by session key
    static readonly HashSet<string> fallbackLogged = new();
    static readonly HashSet<string> restoredKeys = new();                                      // sessions where the normal desktop was already restored once
    static readonly Dictionary<string, DateTime> logThrottle = new();

    static bool wsDirReady;
    static string? serverLabel;
    static DateTime lastCleanup = DateTime.MinValue;
    static bool wasSettled = true;                                                             // for the log line when the answers go missing and come back

    static string WsDir => Path.Combine(ServerConfig.DataDir, "workspace");
    static string NoticeDir => Path.Combine(ServerConfig.DataDir, "notices");

    // ───────── the 2-second tick ─────────

    public static void Tick(Policy p, List<Native.WtsSession> sessions, Enforcer rules)
    {
        lock (Gate) lastSessions = sessions;
        var settled = false;                                      // stays false when the check itself fails: then nothing is removed
        Run("account answers", () => settled = Settled(p));
        Run("prune notices", PruneNoticePids);
        Run("prepare people", () => PrepareWorkspacePeople(p, rules));
        Run("folder read-only", () => ScheduleFolderAcls(p, settled));
        Run("hours and PCs", () => HoursGuard.Tick(p, sessions, rules));
        Run("shells", () => EnsureShells(p, sessions, rules));
        Run("sign-out backup", () => ProcessPending(sessions));
        Run("clean up", () => Cleanup(p, settled));
    }

    static void Run(string what, Action a)
    {
        try { a(); }
        catch (Exception e) { LogOnce($"workspace {what}: {e.Message}"); }
    }

    /// <summary>
    /// True when every workspace person's account name and administrator check has an answer (an account that does not exist needs none).
    /// Right after the service starts, and while a domain controller does not answer, answers are missing. A missing answer must never look
    /// like "this person has no workspace", so while it lasts the host only adds things and removes nothing: no folder is made read-write
    /// again, no workspace file or registry value is deleted, and a person is not switched back to the normal desktop. Nothing waits here.
    /// </summary>
    static bool Settled(Policy p)
    {
        string? waiting = null;
        foreach (var rule in p.Users)
        {
            if (rule.Mode != "workspace") continue;
            var (domain, user) = Split(rule);
            var (known, sid) = Identity.SidIfKnown(domain, user);
            if (!known || (sid is not null && Identity.AdminIfKnown(domain, user) is null)) { waiting = user; break; }
        }
        var settled = waiting is null;
        if (settled != wasSettled)
        {
            wasSettled = settled;
            Log.Write(settled
                ? "workspace: the account answers are complete again"
                : $"workspace: no answer yet for {waiting}; nothing is removed until it comes");
        }
        return settled;
    }

    // ───────── 1-2. workspace file and registry per person ─────────

    static void PrepareWorkspacePeople(Policy p, Enforcer rules)
    {
        var label = ServerLabel();
        var seen = new HashSet<string>();
        foreach (var rule in p.Users)
        {
            if (rule.Mode != "workspace") continue;
            var (domain, user) = Split(rule);
            if (Identity.AdminIfKnown(domain, user) != false) continue;      // administrators never get a workspace; no answer yet: next tick looks again
            var sid = ResolveSid(domain, user);
            if (sid is null) { LogOnce($"workspace: account {user} has no SID yet; will prepare it when the name resolves"); continue; }
            seen.Add(sid);

            var sig = Signature(rule, p, label);
            bool have; (string Sig, DateTime At, DateTime Changed) prev;
            lock (Gate) have = appliedSig.TryGetValue(sid, out prev);
            var changed = !have || prev.Sig != sig;
            var due = changed || (DateTime.Now - prev.At).TotalMinutes >= 5;   // act on a change, else re-check every 5 minutes
            if (!due) continue;

            WriteWorkspaceFile(sid, rule, p, label);
            var (_, overridden) = ShellRegistry.Apply(sid, rule);             // only writes while the hive is loaded
            lock (Gate)
            {
                appliedSig[sid] = (sig, DateTime.Now, changed ? DateTime.Now : prev.Changed);
                overBySid[sid] = overridden is null ? Array.Empty<string>() : new[] { overridden };
            }
            if (changed) Log.Write($"workspace prepared for {user} (revision {rule.Revision})");
        }
        lock (Gate)
        {
            foreach (var k in overBySid.Keys.Where(k => !seen.Contains(k)).ToList()) overBySid.Remove(k);
            Overridden = overBySid.Values.SelectMany(x => x).Distinct().ToArray();
        }
    }

    static string Signature(UserRule rule, Policy p, string label) =>
        string.Join("|", rule.WorkspaceSignature(), label, p.Workspace.Company, p.Workspace.ShowNotice, rule.Revision, p.ShareFor(rule.User).Transfer ? "xfer" : "");   // 2.6: the file is rewritten when file sharing changes, without a new revision

    static void WriteWorkspaceFile(string sid, UserRule rule, Policy p, string label)
    {
        EnsureWorkspaceDir();
        var tiles = new List<WorkspaceApp>();
        foreach (var id in rule.Tiles)
        {
            var app = p.Workspace.Catalog.FirstOrDefault(a => a.Id == id);
            if (app is not null) tiles.Add(app);
        }
        var (domain, user) = Split(rule);
        var file = new WorkspaceFile
        {
            Sid = sid,
            Account = string.IsNullOrEmpty(rule.Account) ? $"{domain}\\{user}" : rule.Account,
            User = string.IsNullOrEmpty(rule.User) ? user : rule.User,
            Company = string.IsNullOrWhiteSpace(p.Workspace.Company) ? label : p.Workspace.Company,
            ShowNotice = p.Workspace.ShowNotice,
            Style = rule.Style,
            Revision = rule.Revision,
            OpenAtSignIn = rule.OpenAtSignIn,
            Tiles = tiles,
            Folders = rule.Folders,
            Transfer = p.ShareFor(rule.User).Transfer,   // 2.6 (FILES+PRINT)
        };
        var path = Path.Combine(WsDir, sid + ".json");
        try
        {
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(file, Json));
            File.Move(path + ".tmp", path, true);
        }
        catch (Exception e) { LogOnce($"workspace file for {user}: {e.Message}"); }
    }

    static void EnsureWorkspaceDir()
    {
        if (wsDirReady && Directory.Exists(WsDir)) return;
        var di = new DirectoryInfo(WsDir);
        if (!di.Exists) di.Create();
        try { FileSystemAclExtensions.SetAccessControl(di, Notices.FolderSecurity()); }
        catch (Exception e) { LogOnce($"workspace folder permissions: {e.Message}"); }
        wsDirReady = true;
    }

    // ───────── 3. read-only folders ─────────

    static void ScheduleFolderAcls(Policy p, bool settled)
    {
        var desired = new HashSet<(string Sid, string Path)>();
        foreach (var rule in p.Users)
        {
            if (rule.Mode != "workspace") continue;
            var (domain, user) = Split(rule);
            if (Identity.AdminIfKnown(domain, user) != false) continue;
            var sid = ResolveSid(domain, user);
            if (sid is null) continue;
            foreach (var f in rule.Folders)
            {
                if (!string.Equals(f.Access, "ro", StringComparison.OrdinalIgnoreCase)) continue;
                string full;
                try { full = Path.GetFullPath(f.Path); } catch { continue; }
                if (Directory.Exists(full)) desired.Add((sid, full));
            }
        }
        // While an answer is missing, people without one are simply not in the set; folders are then only added, never made read-write again.
        FolderAcl.ApplyDesired(desired, removeUnlisted: settled);
    }

    // ───────── 4-5. make the running shell match the rule ─────────

    static void EnsureShells(Policy p, List<Native.WtsSession> sessions, Enforcer rules)
    {
        if (!sessions.Any(s => s.State == Native.ConnectState.Active)) return;   // nothing on screen to fix

        var bySession = SessionLauncher.ProcessesBySession("SIRemoteServer");
        var alive = bySession.Values.SelectMany(x => x).ToHashSet();
        HashSet<int> notices;
        lock (Gate)
        {
            foreach (var pid in noticePids.Keys.Where(pid => !alive.Contains(pid)).ToList()) noticePids.Remove(pid);
            notices = noticePids.Keys.ToHashSet();
        }

        foreach (var s in sessions)
        {
            if (s.State != Native.ConnectState.Active) continue;
            var rule = p.RuleFor(s.User);
            // Administrators never get a workspace. While the administrator check has no answer yet (just after the service starts, or while
            // a domain controller does not answer) a workspace person is left exactly as they are: a missing answer must not look like
            // "no workspace" and undo theirs. The next tick looks again.
            var wantsWorkspace = rule is { Mode: "workspace" };
            bool? admin = wantsWorkspace ? AdminOf(s) : false;
            if (admin is null) continue;
            var isWorkspace = wantsWorkspace && admin == false;
            var shellPids = (bySession.GetValueOrDefault(s.Id) ?? new List<int>()).Where(pid => !notices.Contains(pid) && !IsNotShell(pid)).ToList();   // 2.3: file windows etc. are not the shell
            EnsureShell(s, rule, isWorkspace, shellPids, rules);
        }
    }

    static void EnsureShell(Native.WtsSession s, UserRule? rule, bool isWorkspace, List<int> shellPids, Enforcer rules)
    {
        var key = KeyOf(s);
        var shellRunning = shellPids.Count > 0;

        string domain, user;
        if (rule is not null && !string.IsNullOrEmpty(rule.Account)) (domain, user) = Split(rule);
        else { domain = string.IsNullOrEmpty(s.Domain) ? Environment.MachineName : s.Domain; user = s.User; }

        var age = s.LogonTime is { } lt ? (DateTime.Now - lt).TotalSeconds : 999;

        if (isWorkspace)
        {
            // A shell that is up clears the "gave up" mark. The attempts are not cleared when a shell is seen: only the 5-minute window
            // forgets them, so a shell that starts and dies again and again is stopped after three tries instead of cycling for ever.
            if (shellRunning) { lock (Gate) fallbackLogged.Remove(key); return; }

            var explorer = SessionLauncher.FindProcesses(s.Id, "explorer");
            var explorerRunning = explorer.Count > 0;
            foreach (var e in explorer) e.Dispose();

            bool gaveUp;
            lock (Gate) gaveUp = fallbackLogged.Contains(key);
            if (gaveUp)
            {
                // The workspace could not start in this session: the person keeps the normal desktop until they sign in again.
                if (!explorerRunning && age > 20) StartExplorerIfDue(s, key);
                return;
            }

            if (!explorerRunning && age <= 20) return;   // Windows may still be starting our shell from the registry

            var sid = ResolveSid(domain, user);
            // An older session keeps the desktop it has (§5.4): only a missing shell is started again (§5.5), a running Explorer is never taken away.
            if (age > 90 && (explorerRunning || RuleChangedWithin(sid, 60))) return;

            if (AttemptsInWindow(key) < 3)
            {
                if (sid is not null && ShellRegistry.HiveLoaded(sid)) ShellRegistry.Apply(sid, rule!); // ensure prepared (hive is loaded now)
                SessionLauncher.KillInSession(s.Id, "explorer");                                       // Explorer came up as the shell → remove it
                var pid = SessionLauncher.StartAsUser(s.Id, ServerConfig.ExePath, "--workspace");
                var first = RecordAttempt(key);
                if (first && pid != 0) rules.Event(user, "Workspace", "Started", "SI Remote workspace replaced the normal desktop.");
                else if (pid == 0) LogOnce($"workspace shell could not start for {user} in session {s.Id}");
            }
            else
            {
                if (!explorerRunning) StartExplorerIfDue(s, key);             // never leave a blank screen
                bool note; lock (Gate) note = fallbackLogged.Add(key);        // and do not try again in this session
                if (note) rules.Event(user, "Workspace", "Fallback", "Workspace could not start — normal desktop used.");
            }
            return;
        }

        // Not a workspace person. In the first 90 seconds of a session, whatever SI Remote wrote for the person earlier is undone and the normal
        // desktop is made to match (§5.4): a workspace shell that Windows started from the old value is replaced, and an Explorer that started
        // while the old restrictions were still in the registry is started again so it reads the clean settings. This happens once per session.
        // Older sessions are left alone: their registry is cleaned for the next sign-in. Any other SIRemoteServer.exe in the session is the
        // person's own admin window, a notice or the remove step, never a shell, so only a person whose registry SI Remote has written to
        // (the ledger) is touched here. Only reached when it is certain that the person has no workspace: EnsureShells skips a workspace person
        // whose administrator check has no answer yet, and a name with no answer (sid is null) is skipped below, so a restart of the service
        // can never switch someone back to the normal desktop by mistake.
        if (age <= 90)
        {
            var sid = ResolveSid(domain, user);
            if (sid is null || !ShellRegistry.AppliedSids().Contains(sid, StringComparer.OrdinalIgnoreCase)) return;
            bool firstTime; lock (Gate) firstTime = restoredKeys.Add(key);
            if (!firstTime) return;
            var stillSet = ShellRegistry.HasValues(sid);   // false when the workspace program already removed its values from the person's own registry
            ShellRegistry.Remove(sid);
            if (!shellRunning && !stillSet) return;        // nothing was in force: the record is tidy now
            foreach (var pid in shellPids) SessionLauncher.KillPid(pid);
            SessionLauncher.KillInSession(s.Id, "explorer");                 // one that started under the old restrictions (or hosts only folder windows)
            SessionLauncher.StartAsUser(s.Id, ExplorerPath, "");
            rules.Event(user, "Workspace", "Restored", "Normal desktop restored.");
        }
    }

    /// <summary>Starts Explorer in the session, at most once every 30 seconds, so a desktop that will not stay up cannot start a storm of programs.</summary>
    static void StartExplorerIfDue(Native.WtsSession s, string key)
    {
        lock (Gate)
        {
            var k = "explorer:" + key;
            if (logThrottle.TryGetValue(k, out var at) && (DateTime.Now - at).TotalSeconds < 30) return;
            logThrottle[k] = DateTime.Now;
        }
        SessionLauncher.StartAsUser(s.Id, ExplorerPath, "");
    }

    // ───────── sign-out backup (for notices that carry SignOutAtEnd) ─────────

    /// <summary>Notices calls this so the monitor finishes a sign-out if the person's own notice window does not. Keeps the earliest deadline per session.</summary>
    internal static void RegisterSignOut(int sessionId, DateTime deadline)
    {
        lock (Gate)
        {
            var logon = lastSessions.FirstOrDefault(x => x.Id == sessionId)?.LogonTime;
            if (pending.TryGetValue(sessionId, out var existing) && existing.Deadline <= deadline)
            {
                if (existing.Logon is null && logon is not null) pending[sessionId] = existing with { Logon = logon };
                return;
            }
            pending[sessionId] = new Pending(sessionId, logon, deadline);
        }
    }

    /// <summary>Notices calls this with the process id of each notice window it starts, so the shell detection does not count it as a shell.</summary>
    internal static void NoteNoticePid(int pid)
    {
        lock (Gate) noticePids[pid] = DateTime.Now;
    }

    // 2.3: copies of this program that are not the shell (--files windows, which the shell itself starts; also --notice and --restore) hold a
    // named mutex "Global\SIRemoteNotShell-<pid>" for as long as they run. The shell detection above opens it by name: no WMI, no command
    // line reading. "Global\" because the monitor runs in session 0 and "Local\" names are per session. Named mutexes (unlike file mappings)
    // need no privilege in the global namespace, and the default DACL of an object a person makes lets SYSTEM open it.
    const string NotShellPrefix = @"Global\SIRemoteNotShell-";

    /// <summary>Called by a copy of this program that is not the shell. Keep the result alive while the window runs; null when the mark could not be made.</summary>
    internal static Mutex? MarkNotShell()
    {
        try { return new Mutex(false, NotShellPrefix + Environment.ProcessId); }
        catch (Exception e)
        {
            try { Log.Write($"not-shell mark could not be made: {e.GetType().Name}"); } catch { }
            return null;
        }
    }

    /// <summary>True when the process holds the not-shell mark (a file window, a notice, a restore).</summary>
    static bool IsNotShell(int pid)
    {
        try
        {
            if (Mutex.TryOpenExisting(NotShellPrefix + pid, out var m)) { m.Dispose(); return true; }
        }
        catch (Exception) { /* no such mark, or it cannot be opened: counted as a shell as before */ }
        return false;
    }

    static void ProcessPending(List<Native.WtsSession> sessions)
    {
        List<Pending> items;
        lock (Gate) items = pending.Values.ToList();
        if (items.Count == 0) return;
        var now = DateTime.Now;
        foreach (var pe in items)
        {
            var s = sessions.FirstOrDefault(x => x.Id == pe.SessionId);
            if (s is null) { lock (Gate) pending.Remove(pe.SessionId); continue; }        // the session is already gone
            if (!SameLogon(pe.Logon, s.LogonTime)) { lock (Gate) pending.Remove(pe.SessionId); continue; }   // a new session reused the id

            if (s.State == Native.ConnectState.Disconnected)
            {
                SessionLauncher.LogOff(pe.SessionId);
                lock (Gate) pending.Remove(pe.SessionId);
                Log.Write($"signed out session {pe.SessionId} (it disconnected before its countdown ended)");
            }
            else if (now >= pe.Deadline.AddSeconds(5))
            {
                SessionLauncher.LogOff(pe.SessionId);
                lock (Gate) pending.Remove(pe.SessionId);
                Log.Write($"signed out session {pe.SessionId} (notice countdown ended, backup sign-out)");
            }
        }
    }

    // ───────── clean-up (at most once a minute) ─────────

    static void Cleanup(Policy p, bool settled)
    {
        if ((DateTime.Now - lastCleanup).TotalSeconds < 60) return;
        lastCleanup = DateTime.Now;

        if (Directory.Exists(NoticeDir))
            foreach (var f in Directory.EnumerateFiles(NoticeDir, "*.json"))
                try { if ((DateTime.Now - File.GetLastWriteTime(f)).TotalMinutes > 10) File.Delete(f); }
                catch (Exception e) { LogOnce($"deleting an old notice: {e.Message}"); }

        // Only when every account answer is in (see Settled): otherwise a person whose name has not been answered yet looks like
        // "no workspace", and their file and registry values would be deleted while they are working. The next minute tries again.
        var wsSids = WorkspaceSids(p);
        if (settled)
        {
            if (Directory.Exists(WsDir))
                foreach (var f in Directory.EnumerateFiles(WsDir, "*.json"))
                {
                    if (wsSids.Contains(Path.GetFileNameWithoutExtension(f))) continue;
                    try { File.Delete(f); } catch (Exception e) { LogOnce($"deleting an old workspace file: {e.Message}"); }
                }

            // Someone switched back to full while signed in: remove the registry values now, while their hive is loaded.
            foreach (var sid in ShellRegistry.AppliedSids())
                if (!wsSids.Contains(sid) && ShellRegistry.HiveLoaded(sid)) ShellRegistry.Remove(sid);
        }

        HashSet<string> liveKeys;
        lock (Gate) liveKeys = lastSessions.Select(KeyOf).ToHashSet();
        lock (Gate)
        {
            if (settled) foreach (var k in appliedSig.Keys.Where(k => !wsSids.Contains(k)).ToList()) appliedSig.Remove(k);
            foreach (var k in restartAttempts.Keys.Where(k => !liveKeys.Contains(k)).ToList()) restartAttempts.Remove(k);
            fallbackLogged.RemoveWhere(k => !liveKeys.Contains(k));
            restoredKeys.RemoveWhere(k => !liveKeys.Contains(k));
            foreach (var m in logThrottle.Where(x => (DateTime.Now - x.Value).TotalMinutes > 5).Select(x => x.Key).ToList()) logThrottle.Remove(m);
        }
    }

    // ───────── uninstall ─────────

    public static void RemoveAll()
    {
        try { ShellRegistry.RemoveAll(); } catch (Exception e) { Log.Write($"workspace registry cleanup: {e.Message}"); }
        try { FolderAcl.RemoveAllAcls(); } catch (Exception e) { Log.Write($"folder read-only cleanup: {e.Message}"); }
        try { if (Directory.Exists(WsDir)) Directory.Delete(WsDir, true); } catch (Exception e) { Log.Write($"removing workspace files: {e.Message}"); }
        try { if (Directory.Exists(NoticeDir)) Directory.Delete(NoticeDir, true); } catch (Exception e) { Log.Write($"removing notice files: {e.Message}"); }
        lock (Gate) { appliedSig.Clear(); overBySid.Clear(); pending.Clear(); }
        Overridden = Array.Empty<string>();
        Log.Write("SI Remote workspace removed for all accounts");
    }

    // ───────── helpers ─────────

    /// <summary>
    /// The SIDs of the people the host keeps a workspace for. Someone whose administrator check has no answer yet is included (what belongs
    /// to them is kept); only a known administrator is left out, and so is anyone whose name has no answer (<see cref="Settled"/> covers that).
    /// </summary>
    static HashSet<string> WorkspaceSids(Policy p)
    {
        var set = new HashSet<string>();
        foreach (var rule in p.Users)
        {
            if (rule.Mode != "workspace") continue;
            var (domain, user) = Split(rule);
            if (Identity.AdminIfKnown(domain, user) == true) continue;
            var sid = ResolveSid(domain, user);
            if (sid is not null) set.Add(sid);
        }
        return set;
    }

    static (string Domain, string User) Split(UserRule rule)
    {
        var account = rule.Account ?? "";
        var i = account.IndexOf('\\');
        if (i > 0) return (account[..i], account[(i + 1)..]);
        return (Environment.MachineName, string.IsNullOrEmpty(rule.User) ? account : rule.User);
    }

    /// <summary>The person's SID as far as it is known now: null while no answer has come, or when there is no such account. Never waits.</summary>
    static string? ResolveSid(string domain, string user) => Identity.SidIfKnown(domain, user).Sid;

    /// <summary>True or false when the administrator check has answered for the person of this session; null while it has not. Never waits.</summary>
    static bool? AdminOf(Native.WtsSession s) =>
        Identity.AdminIfKnown(string.IsNullOrEmpty(s.Domain) ? Environment.MachineName : s.Domain, s.User);

    static bool RuleChangedWithin(string? sid, int seconds)
    {
        if (sid is null) return false;
        lock (Gate) return appliedSig.TryGetValue(sid, out var a) && (DateTime.Now - a.Changed).TotalSeconds < seconds;
    }

    static int AttemptsInWindow(string key)
    {
        lock (Gate)
        {
            if (!restartAttempts.TryGetValue(key, out var list)) return 0;
            list.RemoveAll(t => t < DateTime.Now.AddMinutes(-5));
            return list.Count;
        }
    }

    static bool RecordAttempt(string key)
    {
        lock (Gate)
        {
            if (!restartAttempts.TryGetValue(key, out var list)) restartAttempts[key] = list = new List<DateTime>();
            list.RemoveAll(t => t < DateTime.Now.AddMinutes(-5));
            var first = list.Count == 0;
            list.Add(DateTime.Now);
            return first;
        }
    }

    static void PruneNoticePids()
    {
        lock (Gate)
            foreach (var pid in noticePids.Where(x => x.Value < DateTime.Now.AddMinutes(-60)).Select(x => x.Key).ToList())
                noticePids.Remove(pid);
    }

    static bool SameLogon(DateTime? a, DateTime? b)
    {
        if (a is null || b is null) return true;                    // cannot tell them apart → treat as the same session
        return Math.Abs((a.Value - b.Value).TotalSeconds) <= 2;
    }

    static string KeyOf(Native.WtsSession s) => $"{s.Id}:{s.LogonTime?.Ticks ?? 0}";

    static string ServerLabel()
    {
        if (serverLabel is not null) return serverLabel;
        string? label = null;
        try { label = ServerConfig.Load()?.Label; } catch { /* registry unavailable */ }
        serverLabel = string.IsNullOrEmpty(label) ? Environment.MachineName : label;
        return serverLabel;
    }

    static void LogOnce(string message)
    {
        lock (Gate)
        {
            if (logThrottle.TryGetValue(message, out var at) && (DateTime.Now - at).TotalMinutes < 1) return;
            logThrottle[message] = DateTime.Now;
        }
        Log.Write(message);
    }
}
