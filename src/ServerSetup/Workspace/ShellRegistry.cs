using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32;
using SIRemote.Monitor;

namespace SIRemote.Workspace;

/// <summary>
/// Writes (and later removes exactly) the per-person registry values that make the SI Remote workspace "hide and block":
/// the shell, the drive mask and the seven always-blocked chips. It touches HKEY_USERS\&lt;sid&gt; ONLY while that hive is already
/// loaded (the person has a session); the one exception is the uninstall, which opens a signed-out person's registry file for a moment
/// to undo its own changes (<see cref="RemoveAll"/>). A ledger records every value it wrote so a switch back to Full desktop, or
/// uninstall, undoes precisely its own changes. The restriction values are in policy keys that Windows makes read-only to the person
/// themselves, so only the host (SYSTEM) or the elevated uninstall can remove them. See docs/CONTRACT-1.6-windows.md §5.2.
/// </summary>
internal static class ShellRegistry
{
    const string WinlogonKey = @"Software\Microsoft\Windows NT\CurrentVersion\Winlogon";
    const string PolExplorer = @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";
    const string PolSystem = @"Software\Microsoft\Windows\CurrentVersion\Policies\System";
    const string DisallowRunKey = PolExplorer + @"\DisallowRun";
    const string DisableCmdKey = @"Software\Policies\Microsoft\Windows\System";
    const string DriveIconsKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\DriveIcons";
    // 2.2: the left navigation pane of folder windows. Explorer keeps its width and visibility for all folder windows of one person in this binary
    // value (16 bytes: width, a visible flag 1/0 in the second DWORD, ...). See HideNavPaneNow.
    const string SizerKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Modules\GlobalSettings\Sizer";
    const string SizerValue = "PageSpaceControlSizer";
    static readonly byte[] NavPaneHidden = { 0xA0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0xEC, 0x03, 0, 0 };
    // 2.3: the "Network" shell folder, per user. Attributes 0xB0940064 = the folder's own attributes plus SFGAO_NONENUMERATED (0x00100000): it is not listed
    // in the navigation pane, "This PC" or the open/save dialogs. The person's own HKCU\Software\Classes value wins over the machine's.
    const string NetworkClsidKey = @"Software\Classes\CLSID\{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}\ShellFolder";
    const uint NetworkHiddenAttributes = 0xB0940064;

    // The twelve programs that are always blocked in a workspace (the seven chips: Task Manager, Command Prompt, PowerShell, Run, Registry Editor, Control Panel, Settings).
    static readonly string[] Disallowed =
    {
        "cmd.exe", "powershell.exe", "powershell_ise.exe", "pwsh.exe", "regedit.exe", "regedt32.exe",
        "taskmgr.exe", "mmc.exe", "control.exe", "wscript.exe", "cscript.exe", "mshta.exe",
    };

    static readonly object Gate = new();
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    static readonly string LedgerPath = Path.Combine(ServerConfig.DataDir, "workspace-applied.json");
    static RegLedger? ledger;

    // 2.6: the per-person Remote Desktop "do not allow" values (HKU\<sid>\Software\Policies\Microsoft\Windows NT\Terminal Services), kept apart from the
    // workspace values because a full-desktop person can have them too and the workspace clean-up must not take them out.
    const string TsPolicyKey = @"Software\Policies\Microsoft\Windows NT\Terminal Services";

    sealed class RegLedger { public Dictionary<string, RegSidEntry> Sids { get; set; } = new(); public Dictionary<string, RegSidEntry> Shares { get; set; } = new(); }
    sealed class RegSidEntry { public List<RegVal> Values { get; set; } = new(); public List<string> CreatedKeys { get; set; } = new(); }
    sealed class RegVal { public string Path { get; set; } = ""; public string Name { get; set; } = ""; public string Kind { get; set; } = ""; }

    static RegLedger Ledger()
    {
        if (ledger is not null) return ledger;
        try { ledger = File.Exists(LedgerPath) ? JsonSerializer.Deserialize<RegLedger>(File.ReadAllText(LedgerPath), Json) : null; }
        catch (Exception e) { Log.Write($"could not read the workspace registry ledger: {e.Message}"); }
        return ledger ??= new RegLedger();
    }

    static void SaveLedger()
    {
        try
        {
            File.WriteAllText(LedgerPath + ".tmp", JsonSerializer.Serialize(Ledger(), Json));
            File.Move(LedgerPath + ".tmp", LedgerPath, true);
        }
        catch (Exception e) { Log.Write($"could not write the workspace registry ledger: {e.Message}"); }
    }

    static readonly Dictionary<string, DateTime> lastLogged = new();

    /// <summary>Writes a line to the log, but the same line only once every 10 minutes: a value that cannot be deleted is tried again every minute.</summary>
    static void LogLimited(string message)
    {
        lock (Gate)
        {
            var now = DateTime.Now;
            if (lastLogged.TryGetValue(message, out var at) && now - at < TimeSpan.FromMinutes(10)) return;
            if (lastLogged.Count > 100) lastLogged.Clear();
            lastLogged[message] = now;
        }
        Log.Write(message);
    }

    /// <summary>The SIDs the ledger has values for (used by the host to clean up people switched back to Full desktop).</summary>
    public static List<string> AppliedSids()
    {
        lock (Gate) return Ledger().Sids.Keys.ToList();
    }

    /// <summary>True when the person's registry hive is loaded (they have a session, active or disconnected).</summary>
    public static bool HiveLoaded(string sid)
    {
        try { using var k = Registry.Users.OpenSubKey(sid); return k is not null; }
        catch { return false; }
    }

    /// <summary>
    /// Writes the workspace values into the person's hive when it is loaded. Returns whether it wrote anything and, if a machine
    /// policy already fixes the drive view so our per-user value cannot take effect, the name of the overridden setting ("drives").
    /// </summary>
    public static (bool Applied, string? Overridden) Apply(string sid, UserRule rule)
    {
        RegistryKey? hive = null;
        try
        {
            hive = Registry.Users.OpenSubKey(sid, true);
            if (hive is null) return (false, null); // signed out: prepared at next sign-in, never load the hive ourselves
        }
        catch (Exception e) { Log.Write($"registry for {rule.User}: {e.Message}"); return (false, null); }

        try
        {
            var mask = DriveMask(rule);
            var entry = new RegSidEntry();

            SetTracked(hive, WinlogonKey, "Shell", $"\"{ServerConfig.ExePath}\" --workspace", RegistryValueKind.String, entry);

            SetTracked(hive, PolExplorer, "NoViewOnDrive", (int)mask, RegistryValueKind.DWord, entry);
            SetTracked(hive, PolExplorer, "NoDrives", (int)mask, RegistryValueKind.DWord, entry);
            SetTracked(hive, PolExplorer, "NoRun", 1, RegistryValueKind.DWord, entry);
            SetTracked(hive, PolExplorer, "NoControlPanel", 1, RegistryValueKind.DWord, entry);
            SetTracked(hive, PolExplorer, "NoDesktop", 1, RegistryValueKind.DWord, entry);
            if (!rule.Network)
            {
                // 2.3: the network is blocked unless the administrator allows it for this person: no Network in the navigation pane and the dialogs,
                // no "Map network drive" / "Disconnect", and the Network shell folder itself hidden (CLSID attributes, per user). Honest limit: a program's
                // own open-file box can still type \\server when the share needs no other credentials.
                SetTracked(hive, PolExplorer, "NoNetHood", 1, RegistryValueKind.DWord, entry);
                SetTracked(hive, PolExplorer, "NoEntireNetwork", 1, RegistryValueKind.DWord, entry);
                SetTracked(hive, PolExplorer, "NoComputersNearMe", 1, RegistryValueKind.DWord, entry);
                SetTracked(hive, PolExplorer, "NoNetConnectDisconnect", 1, RegistryValueKind.DWord, entry);
                SetTracked(hive, NetworkClsidKey, "Attributes", unchecked((int)NetworkHiddenAttributes), RegistryValueKind.DWord, entry);
            }
            SetTracked(hive, PolExplorer, "NoNavPane", 1, RegistryValueKind.DWord, entry);              // 2.2, unverified policy: see HideNavPaneNow
            object? sizerNow;
            using (var sk = hive.OpenSubKey(SizerKey)) sizerNow = sk?.GetValue(SizerValue);
            SetTrackedBytes(hive, SizerKey, SizerValue, NavPaneBytes(sizerNow), entry);                    // 2.2: no navigation pane
            SetTracked(hive, PolExplorer, "DisallowRun", 1, RegistryValueKind.DWord, entry);
            for (var i = 0; i < Disallowed.Length; i++)
                SetTracked(hive, DisallowRunKey, (i + 1).ToString(), Disallowed[i], RegistryValueKind.String, entry);

            SetTracked(hive, PolSystem, "DisableTaskMgr", 1, RegistryValueKind.DWord, entry);
            SetTracked(hive, PolSystem, "DisableRegistryTools", 1, RegistryValueKind.DWord, entry);
            SetTracked(hive, DisableCmdKey, "DisableCMD", 2, RegistryValueKind.DWord, entry);

            foreach (var f in rule.Folders)
            {
                var letter = Letter(f.Letter);
                if (letter == '\0' || string.IsNullOrWhiteSpace(f.Name)) continue;
                // The drive label is the (Default) value of the ...\DriveIcons\<letter>\DefaultLabel key.
                try { SetTracked(hive, DriveIconsKey + "\\" + letter + "\\DefaultLabel", "", f.Name, RegistryValueKind.String, entry); }
                catch (Exception e) { Log.Write($"drive label {letter} for {rule.User}: {e.Message}"); } // best effort
            }

            RegSidEntry? old;
            lock (Gate) Ledger().Sids.TryGetValue(sid, out old);
            if (old is not null)
            {
                // 2.3: a value written on an earlier pass that this pass no longer writes (the network allowed now, a folder label gone) is taken out, or it
                // would stay in force with nobody tracking it.
                var stale = new RegSidEntry();
                foreach (var v in old.Values)
                    if (!entry.Values.Any(n => n.Path.Equals(v.Path, StringComparison.OrdinalIgnoreCase) && n.Name.Equals(v.Name, StringComparison.OrdinalIgnoreCase))) stale.Values.Add(v);
                if (stale.Values.Count > 0 && !DeleteLedgerValues(hive, stale))
                    foreach (var v in stale.Values) entry.Values.Add(v);   // still there: keep tracking it, the next pass tries again
            }
            lock (Gate)
            {
                // Keep the record of keys we created on an earlier pass: a re-apply does not re-create existing keys, so it would
                // otherwise forget it had created them and leave them behind on removal.
                if (old is not null)
                    foreach (var ck in old.CreatedKeys) if (!entry.CreatedKeys.Contains(ck)) entry.CreatedKeys.Add(ck);
                Ledger().Sids[sid] = entry;
                SaveLedger();
            }

            return (true, OverriddenByMachine(mask) ? "drives" : null);
        }
        catch (Exception e) { Log.Write($"writing workspace registry for {rule.User}: {e.Message}"); return (false, null); }
        finally { hive?.Dispose(); }
    }

    // ───────── 2.6: sharing values per person (files, printing, copy and paste) ─────────

    /// <summary>The SIDs that have sharing values in the ledger (the enforcer takes them out again when the person signs out or follows the default).</summary>
    public static List<string> ShareSids()
    {
        lock (Gate) return Ledger().Shares.Keys.ToList();
    }

    /// <summary>
    /// Writes the "do not allow" values a person needs when their sharing differs from the server's default, into their loaded hive, tracked like the
    /// workspace values: fDisableClip (clipboard; Windows reads this one per user), fDisableCpm (printers) and fDisableCdm (drives). The last two are
    /// documented by Microsoft for the machine only, so they may have no effect on their own; the "text" clipboard choice is carried by the SCClipLevel /
    /// CSClipLevel values the enforcer already writes. A part that is allowed, or that the machine-wide value already forbids, gets no value.
    /// </summary>
    public static void ApplyShare(string sid, string user, ShareSettings want, ShareSettings machine)
    {
        RegistryKey? hive = null;
        try
        {
            hive = Registry.Users.OpenSubKey(sid, true);
            if (hive is null) return;
            var entry = new RegSidEntry();
            if (!want.Transfer && machine.Transfer) SetTracked(hive, TsPolicyKey, "fDisableCdm", 1, RegistryValueKind.DWord, entry);
            if (!want.Print && machine.Print) SetTracked(hive, TsPolicyKey, "fDisableCpm", 1, RegistryValueKind.DWord, entry);
            if (want.Clipboard == "off" && machine.Clipboard != "off") SetTracked(hive, TsPolicyKey, "fDisableClip", 1, RegistryValueKind.DWord, entry);
            RegSidEntry? old;
            lock (Gate) Ledger().Shares.TryGetValue(sid, out old);
            if (old is not null)
            {
                var stale = new RegSidEntry();
                foreach (var v in old.Values)
                    if (!entry.Values.Any(n => n.Path.Equals(v.Path, StringComparison.OrdinalIgnoreCase) && n.Name.Equals(v.Name, StringComparison.OrdinalIgnoreCase))) stale.Values.Add(v);
                if (stale.Values.Count > 0 && !DeleteLedgerValues(hive, stale))
                    foreach (var v in stale.Values) entry.Values.Add(v);
                foreach (var ck in old.CreatedKeys) if (!entry.CreatedKeys.Contains(ck)) entry.CreatedKeys.Add(ck);
            }
            lock (Gate)
            {
                if (entry.Values.Count == 0 && entry.CreatedKeys.Count == 0) Ledger().Shares.Remove(sid);
                else Ledger().Shares[sid] = entry;
                SaveLedger();
            }
            Log.Write($"sharing for {user}: files {(want.Transfer ? "on" : "off")}, printing {(want.Print ? "on" : "off")}, copy and paste {want.Clipboard}");
        }
        catch (Exception e) { Log.Write($"writing sharing registry for {user}: {e.Message}"); }
        finally { hive?.Dispose(); }
    }

    /// <summary>Takes a person's sharing values out again (when their hive is loaded). The ledger entry stays while a value could not be removed.</summary>
    public static void RemoveShare(string sid)
    {
        RegSidEntry? entry;
        lock (Gate) { if (!Ledger().Shares.TryGetValue(sid, out entry)) return; }
        if (!HiveLoaded(sid)) return;
        try
        {
            using (var hive = Registry.Users.OpenSubKey(sid, true))
            {
                if (hive is null) return;
                if (!DeleteLedgerValues(hive, entry)) return;
            }
            lock (Gate) { Ledger().Shares.Remove(sid); SaveLedger(); }
        }
        catch (Exception e) { LogLimited($"removing sharing registry for {sid}: {e.Message}"); }
    }

    /// <summary>Removes exactly the values this feature wrote for one person (and the keys it created, only if empty), when the hive is loaded.</summary>
    public static void Remove(string sid)
    {
        RegSidEntry? entry;
        lock (Gate) { if (!Ledger().Sids.TryGetValue(sid, out entry)) return; }
        if (!HiveLoaded(sid)) return; // left for next sign-in; harmless (the shell falls back to Explorer with no workspace file)

        try
        {
            using (var hive = Registry.Users.OpenSubKey(sid, true))
            {
                if (hive is null) return;
                // A value that is still there afterwards keeps the entry in the ledger: the next clean-up (once a minute) tries again, and the
                // uninstall still lists the person. Dropping the entry would make SI Remote forget limits that are still in force.
                if (!DeleteLedgerValues(hive, entry)) return;
            }
            lock (Gate) { Ledger().Sids.Remove(sid); SaveLedger(); }
        }
        catch (Exception e) { LogLimited($"removing workspace registry for {sid}: {e.Message}"); }
    }

    /// <summary>
    /// Deletes the values the ledger lists for one person from their (loaded) hive, then the keys that were created for them, if they are empty.
    /// False when a value could not be deleted or is still there afterwards. An empty key that cannot be deleted is harmless and does not count.
    /// </summary>
    static bool DeleteLedgerValues(RegistryKey hive, RegSidEntry entry)
    {
        var clean = true;
        foreach (var g in entry.Values.GroupBy(v => v.Path))
        {
            try
            {
                using var k = hive.OpenSubKey(g.Key, true);
                if (k is null) continue;                          // no such key, so none of its values is there
                foreach (var v in g)
                {
                    k.DeleteValue(v.Name, false);
                    if (k.GetValue(v.Name) is not null) clean = false;
                }
            }
            catch (Exception e)
            {
                clean = false;
                LogLimited($"removing workspace values under {g.Key}: {e.Message}");
            }
        }
        foreach (var path in entry.CreatedKeys.OrderByDescending(p => p.Length))
        {
            try
            {
                using (var k = hive.OpenSubKey(path)) { if (k is null || k.SubKeyCount > 0 || k.ValueCount > 0) continue; }
                hive.DeleteSubKey(path, false);
            }
            catch (Exception e) { LogLimited($"removing workspace key {path}: {e.Message}"); }
        }
        return clean;
    }

    /// <summary>
    /// Uninstall: removes the values for every person. Those who are signed in are cleaned through their loaded hive. For people who are signed out,
    /// the registry file of their account (NTUSER.DAT) is opened under a temporary name for a moment, cleaned and closed again: Windows makes the
    /// policy keys read-only to the person themselves, so nobody else could do it later. If that fails for someone, they stay in the ledger and
    /// <see cref="LeftBehind"/> lists them. Needs the administrator rights the uninstall runs with.
    /// </summary>
    public static void RemoveAll()
    {
        List<string> sids;
        lock (Gate) sids = Ledger().Sids.Keys.ToList();
        foreach (var sid in sids)
        {
            if (HiveLoaded(sid)) { Remove(sid); continue; }

            RegSidEntry? entry;
            lock (Gate) { if (!Ledger().Sids.TryGetValue(sid, out entry)) continue; }
            if (RemoveOffline(sid, entry))
            {
                lock (Gate) { Ledger().Sids.Remove(sid); SaveLedger(); }
                Log.Write($"workspace registry cleaned for {sid} (not signed in)");
            }
            else Log.Write($"workspace registry left for {sid}: not signed in and the registry file of the account could not be opened");
        }
        // 2.6: the per-person sharing values, the same way
        List<string> shareSids;
        lock (Gate) shareSids = Ledger().Shares.Keys.ToList();
        foreach (var sid in shareSids)
        {
            if (HiveLoaded(sid)) { RemoveShare(sid); continue; }
            RegSidEntry? entry;
            lock (Gate) { if (!Ledger().Shares.TryGetValue(sid, out entry)) continue; }
            if (RemoveOffline(sid, entry)) { lock (Gate) { Ledger().Shares.Remove(sid); SaveLedger(); } }
            else Log.Write($"sharing registry left for {sid}: not signed in and the registry file of the account could not be opened");
        }
    }

    /// <summary>
    /// Opens the registry file of a signed-out account under a temporary name, removes the values the ledger lists for it and closes the file
    /// again. False when that could not be done: the account has no profile on this server, the file is in use, or the profile lives somewhere
    /// else (a profile disk, for example).
    /// </summary>
    static bool RemoveOffline(string sid, RegSidEntry entry)
    {
        string? profile = null;
        try
        {
            using var pk = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\" + sid);
            profile = pk?.GetValue("ProfileImagePath") as string;
        }
        catch { /* no entry in the profile list */ }
        if (string.IsNullOrWhiteSpace(profile)) return false;
        var file = Path.Combine(Environment.ExpandEnvironmentVariables(profile), "NTUSER.DAT");
        if (!File.Exists(file)) return false;

        var temp = @"HKU\SIRemote-" + sid;
        RunReg("unload", temp);                               // an earlier attempt may have left it open: failing here is the normal case
        var load = RunReg("load", temp, file);
        if (!load.Ok) { Log.Write($"workspace registry of {sid}: its registry file could not be opened ({load.Text})"); return false; }

        var cleaned = false;
        try
        {
            using var hive = Registry.Users.OpenSubKey(temp.Substring(4), true);
            if (hive is not null) cleaned = DeleteLedgerValues(hive, entry);   // false when a value is still there: the ledger entry stays
        }
        catch (Exception e) { Log.Write($"workspace registry of {sid} (not signed in): {e.Message}"); }
        finally
        {
            GC.Collect();                                      // let go of every handle into the file, or Windows refuses to close it
            GC.WaitForPendingFinalizers();
            var closed = false;
            for (var i = 0; i < 10 && !closed; i++)
            {
                closed = RunReg("unload", temp).Ok;
                if (!closed) Thread.Sleep(500);
            }
            if (!closed) Log.Write($"the registry file of {sid} could not be closed again; Windows closes it when the server restarts");
        }
        return cleaned;
    }

    /// <summary>Runs reg.exe with the arguments and returns (it worked, what it said). Never throws.</summary>
    static (bool Ok, string Text) RunReg(params string[] args)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "reg.exe"))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var proc = System.Diagnostics.Process.Start(psi);
            if (proc is null) return (false, "reg.exe did not start");
            if (!proc.WaitForExit(20000))
            {
                try { proc.Kill(); } catch { /* it ended by itself */ }
                return (false, "reg.exe did not finish in time");
            }
            var text = (proc.StandardError.ReadToEnd() + " " + proc.StandardOutput.ReadToEnd()).Trim();
            return (proc.ExitCode == 0, text);
        }
        catch (Exception e) { return (false, e.Message); }
    }

    /// <summary>
    /// After <see cref="RemoveAll"/>: the accounts (as DOMAIN\name) whose registry still holds SI Remote's values because it could not be cleaned
    /// (the registry file of a signed-out account could not be opened, or a value could not be deleted). Accounts with no profile on this server are
    /// not counted. While this list is not empty the uninstall keeps the program file, because the person's next sign-in starts it as their shell
    /// and a missing program would leave them with a blank screen.
    /// </summary>
    public static List<string> LeftBehind()
    {
        List<string> sids;
        lock (Gate) sids = Ledger().Sids.Keys.ToList();
        var names = new List<string>();
        foreach (var sid in sids)
            if (HasProfile(sid)) names.Add(AccountName(sid));
        return names;
    }

    /// <summary>
    /// "DOMAIN\name" for a SID; the SID itself when Windows cannot name it. That is the case for an account that was deleted and also for one whose
    /// domain controller does not answer right now, and the two cannot be told apart: keeping the program for a deleted account only leaves a folder
    /// behind, deleting it for a live one leaves that person with a blank screen.
    /// </summary>
    static string AccountName(string sid)
    {
        try { return new SecurityIdentifier(sid).Translate(typeof(NTAccount)).Value; }
        catch { return sid; }
    }

    static bool HasProfile(string sid)
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\" + sid);
            return k is not null;
        }
        catch { return true; }   // cannot tell: assume there is one (the safe side)
    }

    /// <summary>True when the person's loaded hive still holds a value this feature wrote; false when it is clean already (the workspace
    /// program removes its own values when it finds no workspace) or when there is no ledger entry.</summary>
    public static bool HasValues(string sid)
    {
        RegSidEntry? entry;
        lock (Gate) { if (!Ledger().Sids.TryGetValue(sid, out entry)) return false; }
        try
        {
            using var hive = Registry.Users.OpenSubKey(sid);
            if (hive is null) return false;
            foreach (var g in entry.Values.GroupBy(v => v.Path))
            {
                using var k = hive.OpenSubKey(g.Key);
                if (k is null) continue;
                foreach (var v in g) if (k.GetValue(v.Name) is not null) return true;
            }
            return false;
        }
        catch { return true; }   // cannot tell: treat it as still in force
    }

    /// <summary>
    /// Run by the workspace program itself, in the person's own session, when it finds that this account has no workspace (the settings file is
    /// gone: the person was switched back to the full desktop while signed out, or SI Remote was removed from the server). It deletes the
    /// shell value from the person's OWN registry, so the next sign-in does not look for this program again, and tries the restriction values
    /// too. Windows makes the policy keys read-only to a standard user, so those usually cannot be removed from here; the SI Remote service
    /// (running as the system) removes them while the session is loaded (WorkspaceHost, "Restored"), and the uninstall removes them for everybody.
    /// Only SI Remote's values are touched: the shell value only when it names this program, the program list only for the names SI Remote
    /// writes. Each part on its own, so one refusal does not stop the others. Best effort, never throws.
    /// </summary>
    public static void RemoveOwnTraces()
    {
        var shellDone = Attempt("the shell", () =>
        {
            using var k = Registry.CurrentUser.OpenSubKey(WinlogonKey, true);
            if (k?.GetValue("Shell") is string shell && shell.Contains("SIRemoteServer", StringComparison.OrdinalIgnoreCase))
                k.DeleteValue("Shell", false);
        });
        var refused = 0;

        if (!Attempt("the blocked-program list", () =>
        {
            using var k = Registry.CurrentUser.OpenSubKey(DisallowRunKey, true);
            if (k is null) return;
            foreach (var name in k.GetValueNames())
                if (k.GetValue(name) is string exe && Disallowed.Contains(exe, StringComparer.OrdinalIgnoreCase)) k.DeleteValue(name, false);
        })) refused++;

        if (!Attempt("the desktop limits", () =>
        {
            using var k = Registry.CurrentUser.OpenSubKey(PolExplorer, true);
            if (k is null) return;
            foreach (var name in new[] { "NoViewOnDrive", "NoDrives", "NoRun", "NoControlPanel", "NoDesktop", "DisallowRun", "NoNetHood", "NoEntireNetwork", "NoComputersNearMe", "NoNavPane", "NoNetConnectDisconnect" })
                k.DeleteValue(name, false);
            bool emptyList;
            using (var list = k.OpenSubKey("DisallowRun")) emptyList = list is not null && list.SubKeyCount == 0 && list.ValueCount == 0;
            if (emptyList) k.DeleteSubKey("DisallowRun", false);
        })) refused++;

        if (!Attempt("the Task Manager and Registry Editor limits", () =>
        {
            using var k = Registry.CurrentUser.OpenSubKey(PolSystem, true);
            if (k is null) return;
            k.DeleteValue("DisableTaskMgr", false);
            k.DeleteValue("DisableRegistryTools", false);
        })) refused++;

        if (!Attempt("the Command Prompt limit", () =>
        {
            using var k = Registry.CurrentUser.OpenSubKey(DisableCmdKey, true);
            k?.DeleteValue("DisableCMD", false);
        })) refused++;

        // The navigation-pane value is not in a policy key, so the person's own account can always remove it.
        Attempt("the folder window layout", () =>
        {
            using var k = Registry.CurrentUser.OpenSubKey(SizerKey, true);
            k?.DeleteValue(SizerValue, false);
        });

        // 2.3: the hidden Network folder (the person's own Classes key, so their own account can remove it)
        Attempt("the Network folder setting", () =>
        {
            using var k = Registry.CurrentUser.OpenSubKey(NetworkClsidKey, true);
            k?.DeleteValue("Attributes", false);
        });

        Log.Write(!shellDone ? "workspace: the shell setting could not be removed from this account's registry"
            : refused == 0 ? "workspace: removed SI Remote's own settings from this account's registry"
            : "workspace: the shell setting is removed; Windows keeps some limits read-only for this account, the SI Remote service removes them");
    }

    /// <summary>Runs one part of <see cref="RemoveOwnTraces"/>; false (and a log line) when Windows refused or anything else went wrong.</summary>
    static bool Attempt(string what, Action action)
    {
        try { action(); return true; }
        catch (Exception e) { Log.Write($"workspace: could not remove {what} from this account's registry: {e.Message}"); return false; }
    }

    // ───────── helpers ─────────

    /// <summary>The NoDrives / NoViewOnDrive mask: a bit for every drive letter except the person's folder letters (bit 0 = A … bit 25 = Z).</summary>
    static uint DriveMask(UserRule rule)
    {
        const uint all = 0x03FFFFFF; // bits 0..25
        uint allow = 0;
        foreach (var f in rule.Folders)
        {
            var letter = Letter(f.Letter);
            if (letter != '\0') allow |= 1u << (letter - 'A');
        }
        return all & ~allow;
    }

    static char Letter(string? s)
    {
        if (string.IsNullOrEmpty(s)) return '\0';
        var c = char.ToUpperInvariant(s[0]);
        return c is >= 'A' and <= 'Z' ? c : '\0';
    }

    /// <summary>True when a machine policy fixes NoViewOnDrive differently from what we want, so our per-user value cannot take effect.</summary>
    static bool OverriddenByMachine(uint want)
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer");
            if (k?.GetValue("NoViewOnDrive") is int machine && (uint)machine != want)
            {
                Log.Write("a machine policy already sets which drives are hidden; the per-person drive setting cannot take effect (\"drives\" overridden)");
                return true;
            }
        }
        catch { /* best effort */ }
        return false;
    }

    static void SetTracked(RegistryKey hive, string keyPath, string name, object value, RegistryValueKind kind, RegSidEntry entry)
    {
        using var k = OpenOrCreateTracked(hive, keyPath, entry);
        var cur = k.GetValue(name);
        var same = kind == RegistryValueKind.DWord
            ? cur is int ci && ci == (int)value
            : cur is string cs && cs == (string)value;
        if (!same) k.SetValue(name, value, kind);
        entry.Values.Add(new RegVal { Path = keyPath, Name = name, Kind = kind == RegistryValueKind.DWord ? "dword" : "string" });
    }

    /// <summary>
    /// 2.2: the PageSpaceControlSizer bytes with the navigation pane switched off. Keeps what Explorer wrote (width and the other fields) and only
    /// clears the visible flag (bytes 4-7); starts from a known 16-byte value when there is none or it is too short.
    /// </summary>
    static byte[] NavPaneBytes(object? current)
    {
        if (current is byte[] now && now.Length >= 8)
        {
            var copy = (byte[])now.Clone();
            copy[4] = copy[5] = copy[6] = copy[7] = 0;
            return copy;
        }
        return (byte[])NavPaneHidden.Clone();
    }

    /// <summary>
    /// 2.2: hides the left navigation pane for folder windows that open from now on, in the CURRENT person's own registry (called by the workspace
    /// program right before it opens a folder; the value is not in a policy key, so the person's own account may write it). Explorer reads it when
    /// a folder window is created. Best effort, never throws.
    /// </summary>
    public static void HideNavPaneNow()
    {
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(SizerKey, true);
            var wanted = NavPaneBytes(k.GetValue(SizerValue));
            if (k.GetValue(SizerValue) is byte[] cur && cur.AsSpan().SequenceEqual(wanted)) return;
            k.SetValue(SizerValue, wanted, RegistryValueKind.Binary);
        }
        catch (Exception e) { LogLimited($"workspace: could not hide the navigation pane for folder windows: {e.Message}"); }
    }

    static void SetTrackedBytes(RegistryKey hive, string keyPath, string name, byte[] value, RegSidEntry entry)
    {
        using var k = OpenOrCreateTracked(hive, keyPath, entry);
        if (!(k.GetValue(name) is byte[] cur && cur.AsSpan().SequenceEqual(value))) k.SetValue(name, value, RegistryValueKind.Binary);
        entry.Values.Add(new RegVal { Path = keyPath, Name = name, Kind = "binary" });
    }

    /// <summary>Opens the key, creating any missing levels and recording each one it created, then returns the writable leaf (caller disposes).</summary>
    static RegistryKey OpenOrCreateTracked(RegistryKey hive, string path, RegSidEntry entry)
    {
        var segments = path.Split('\\');
        var cumulative = "";
        for (var i = 0; i < segments.Length; i++)
        {
            cumulative = i == 0 ? segments[0] : cumulative + "\\" + segments[i];
            using var existing = hive.OpenSubKey(cumulative, true);
            if (existing is null)
            {
                using var created = hive.CreateSubKey(cumulative, true);
                if (!entry.CreatedKeys.Contains(cumulative)) entry.CreatedKeys.Add(cumulative);
            }
        }
        return hive.OpenSubKey(path, true)!;
    }
}
