using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;

namespace SIRemote.Workspace;

/// <summary>
/// Makes a folder read-only for one person by adding a DENY access rule for their SID (inherited to subfolders and files), and
/// removes it again when the folder becomes read-write or is taken away. It keeps a ledger so a monitor restart never loses track,
/// and adds or removes only the difference between the ledger and what the rules ask for. ACL propagation can take seconds, so the
/// work runs on a background task, one job at a time, never on the 2-second tick thread. See docs/CONTRACT-1.6-windows.md §5.3.
/// </summary>
internal static class FolderAcl
{
    // The rights a read-only person must not have on the folder, its subfolders or its files.
    const FileSystemRights DenyRights =
        FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.WriteExtendedAttributes |
        FileSystemRights.WriteAttributes | FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.Delete |
        FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;

    static readonly object Gate = new();
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    static readonly string LedgerPath = Path.Combine(ServerConfig.DataDir, "folder-acl.json");
    static AclLedger? ledger;
    static bool jobRunning;
    static HashSet<(string Sid, string Path)> desired = new();
    static bool jobRemoves = true;                 // whether the next job also makes folders read-write again that are no longer listed

    sealed class AclLedger { public List<AclEntry> Entries { get; set; } = new(); }
    sealed class AclEntry { public string Sid { get; set; } = ""; public string Path { get; set; } = ""; public DateTime AddedAt { get; set; } }

    static AclLedger Ledger()
    {
        if (ledger is not null) return ledger;
        try { ledger = File.Exists(LedgerPath) ? JsonSerializer.Deserialize<AclLedger>(File.ReadAllText(LedgerPath), Json) : null; }
        catch (Exception e) { Log.Write($"could not read the folder-ACL ledger: {e.Message}"); }
        return ledger ??= new AclLedger();
    }

    static void SaveLedger()
    {
        try
        {
            File.WriteAllText(LedgerPath + ".tmp", JsonSerializer.Serialize(Ledger(), Json));
            File.Move(LedgerPath + ".tmp", LedgerPath, true);
        }
        catch (Exception e) { Log.Write($"could not write the folder-ACL ledger: {e.Message}"); }
    }

    static string Key(string sid, string path) => sid + "\u0000" + path.ToLowerInvariant();

    /// <summary>
    /// The read-only folders the rules want now (each as the person's SID and an existing folder path). Starts a background job when
    /// the live ACLs differ from this set; returns at once. Called every tick, but does nothing when the ledger already matches.
    /// <paramref name="removeUnlisted"/> is false while some account answers are still missing (right after the service starts): then folders
    /// are only added, never made read-write again, because a person whose name has not been answered yet is simply not in the set.
    /// </summary>
    public static void ApplyDesired(HashSet<(string Sid, string Path)> want, bool removeUnlisted = true)
    {
        lock (Gate)
        {
            desired = want;
            jobRemoves = removeUnlisted;
            var have = Ledger().Entries.Select(e => Key(e.Sid, e.Path)).ToHashSet();
            var wantKeys = want.Select(w => Key(w.Sid, w.Path)).ToHashSet();
            var toAdd = wantKeys.Any(k => !have.Contains(k));
            var toRemove = removeUnlisted && have.Any(k => !wantKeys.Contains(k));
            if (!toAdd && !toRemove) return;             // nothing to do
            if (jobRunning) return;                      // a job is already catching up
            jobRunning = true;
        }
        _ = Task.Run(RunJob);
    }

    static void RunJob()
    {
        try
        {
            HashSet<(string Sid, string Path)> want;
            List<AclEntry> current;
            bool remove;
            lock (Gate) { want = desired; current = Ledger().Entries.ToList(); remove = jobRemoves; }

            // Assigned by key, not ToDictionary: two spellings of one folder (C:\Data and c:\data) make the same key, and ToDictionary would throw
            // on the second one, so the job would fail again every tick and no folder would ever be made read-only.
            var wantKeys = new Dictionary<string, (string Sid, string Path)>();
            foreach (var wx in want) wantKeys[Key(wx.Sid, wx.Path)] = wx;
            var haveKeys = new Dictionary<string, AclEntry>();
            foreach (var hx in current) haveKeys[Key(hx.Sid, hx.Path)] = hx;

            foreach (var (key, w) in wantKeys)
                if (!haveKeys.ContainsKey(key) && AddDeny(w.Sid, w.Path))
                    lock (Gate) { if (!Ledger().Entries.Any(e => Key(e.Sid, e.Path) == key)) Ledger().Entries.Add(new AclEntry { Sid = w.Sid, Path = w.Path, AddedAt = DateTime.Now }); SaveLedger(); }

            if (remove)
                foreach (var (key, e) in haveKeys)
                    if (!wantKeys.ContainsKey(key))
                    {
                        RemoveDeny(e.Sid, e.Path);
                        lock (Gate) { Ledger().Entries.RemoveAll(x => Key(x.Sid, x.Path) == key); SaveLedger(); }
                    }
        }
        catch (Exception ex) { Log.Write($"folder-ACL job failed: {ex.Message}"); }
        finally { lock (Gate) jobRunning = false; }
    }

    // 2.2: the rights a person must not have on a folder that is over its disk quota. Adding files and subfolders is refused; reading, deleting
    // and renaming-away are not, so the person can free space. (WriteData = AddFile on a folder, AppendData = AddSubdirectory.)
    internal const FileSystemRights QuotaDenyRights = FileSystemRights.WriteData | FileSystemRights.AppendData;

    static bool AddDeny(string sid, string path) => AddDeny(sid, path, DenyRights, "read-only");

    static void RemoveDeny(string sid, string path) => RemoveDeny(sid, path, DenyRights, "read-write");

    /// <summary>Adds a DENY rule for the person on the folder (inherited to subfolders and files). False when the folder is missing or Windows refused.</summary>
    internal static bool AddDeny(string sid, string path, FileSystemRights rights, string what)
    {
        try
        {
            var di = new DirectoryInfo(path);
            if (!di.Exists) { Log.Write($"{what} folder is missing, skipped: {path}"); return false; }
            var sec = FileSystemAclExtensions.GetAccessControl(di);
            sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid), rights,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Deny));
            FileSystemAclExtensions.SetAccessControl(di, sec);
            Log.Write($"folder made {what}: {path}");
            return true;
        }
        catch (Exception e) { Log.Write($"could not make {path} {what}: {e.Message}"); return false; }
    }

    /// <summary>Takes the same DENY rule off again. True when it is gone or the folder no longer exists; false when Windows refused (try again later).</summary>
    internal static bool RemoveDeny(string sid, string path, FileSystemRights rights, string what)
    {
        try
        {
            var di = new DirectoryInfo(path);
            if (!di.Exists) { Log.Write($"{what} folder gone, nothing to restore: {path}"); return true; }
            var sec = FileSystemAclExtensions.GetAccessControl(di);
            sec.RemoveAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid), rights,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Deny));
            FileSystemAclExtensions.SetAccessControl(di, sec);
            Log.Write($"folder made {what} again: {path}");
            return true;
        }
        catch (Exception e) { Log.Write($"could not restore {what} on {path}: {e.Message}"); return false; }
    }

    /// <summary>Uninstall: remove every DENY rule in the ledger, then clear it. Runs synchronously.</summary>
    public static void RemoveAllAcls()
    {
        List<AclEntry> all;
        lock (Gate) all = Ledger().Entries.ToList();
        foreach (var e in all) RemoveDeny(e.Sid, e.Path);
        lock (Gate) { Ledger().Entries.Clear(); SaveLedger(); }
    }
}
