namespace SIRemote;

/// <summary>
/// Undoes what SI Remote 1.6 changed on this server: the workspace settings of people (registry values, folder permissions and
/// files the workspace host wrote), the firewall rules, the data files of the 1.6 features and the Start menu shortcut.
/// For "Remove SI Remote", which calls it before the services are deleted. Every step is tried on its own and logged;
/// a step that fails never stops the others or the removal.
/// </summary>
internal static class Cleanup
{
    /// <summary>Runs every clean-up step. Takes a few seconds (registry, firewall), so call it from a worker thread. Never throws.</summary>
    public static void RemoveAll()
    {
        Log.Write("clean-up: undoing what SI Remote changed on this server");
        // The workspace host reads its own records (workspace-applied.json, folder-acl.json), so it runs before they are deleted.
        Step("workspace settings of people on this server", () =>
        {
            Workspace.WorkspaceHost.RemoveAll();
            return "done";
        });
        // 2.2: the "folder is full" rules of the disk quota are read from quota.json, so this runs before the file is deleted below.
        Step("folder quota limits", () =>
        {
            Monitor.QuotaGuard.RemoveAll();
            return "done";
        });
        Step("Remote help agent", () =>
        {
            MeshHelp.Remove().GetAwaiter().GetResult();   // 4.7
            return "done";
        });
        Step("SI Remote firewall rules", () =>
        {
            Monitor.Firewall.RemoveAll();
            return "done";
        });
        Step("smooth display settings", () =>
        {
            Monitor.RdpTuning.RemoveAll();
            return "done";
        });
        Step("one session per person", () =>
        {
            Monitor.SingleSession.RemoveAll();   // 2.4.2: puts fSingleSessionPerUser back and deletes harden\single.json
            return "done";
        });
        Step("published apps", () =>
        {
            Monitor.RemoteApps.RemoveAll();   // 2.6 RAPP: the TSAppAllowList keys SI Remote wrote, and what it created around them
            return "done";
        });
        var data = ServerConfig.DataDir;
        Step("workspace files", () => DeleteFolder(Path.Combine(data, "workspace")));
        Step("screenshots", () => DeleteFolder(Path.Combine(data, "shots")));   // 2.6 DEVICE
        Step("notices", () => DeleteFolder(Path.Combine(data, "notices")));
        foreach (var name in new[] { "folder-acl.json", "quota.json", "workspace-applied.json", "security-state.json", "network.json" })
            Step(name, () => DeleteFile(Path.Combine(data, name)));
        Step("Start menu shortcut", () => DeleteFile(MonitorInstaller.ShortcutPath));
        Step("desktop shortcut", ServerShortcut.Remove);   // 2.3: "SI Remote Server" on the Public Desktop
        Log.Write("clean-up: finished");
    }

    static void Step(string what, Func<string> action)
    {
        try { Log.Write($"clean-up: {what}: {action()}"); }
        catch (Exception e) { Log.Write($"clean-up: {what}: failed ({e.GetType().Name}: {e.Message})"); }
    }

    static string DeleteFolder(string path)
    {
        if (!Directory.Exists(path)) return "nothing to remove";
        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
        {
            try { File.SetAttributes(file, FileAttributes.Normal); } catch { /* Directory.Delete reports what it cannot remove */ }
        }
        Directory.Delete(path, true);
        return "removed";
    }

    static string DeleteFile(string path)
    {
        if (!File.Exists(path)) return "nothing to remove";
        File.SetAttributes(path, FileAttributes.Normal);
        File.Delete(path);
        return "removed";
    }
}
