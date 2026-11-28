using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace SIRemote.Monitor;

/// <summary>One program the administrator published (CONTRACT-2.6.md RAPP), as kept in <c>harden\remoteapps.json</c> and in the TSAppAllowList registry key.</summary>
internal sealed class RemoteAppRecord
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Exe { get; set; } = "";
    public string Args { get; set; } = "";
    /// <summary>A 32-pixel PNG of the program's icon, base64 (at most 8 KB), or null when none could be read.</summary>
    public string? Icon { get; set; }
    public long Rev { get; set; }
    public string Added { get; set; } = "";
    public string By { get; set; } = "";
}

/// <summary>What SI Remote wrote for the published apps. Removing the last app puts the registry back exactly as it was.</summary>
internal sealed class RemoteAppsFile
{
    public List<RemoteAppRecord> Items { get; set; } = new();
    /// <summary>Grows with every change; the SI Remote service and the PCs use it to know when the list changed.</summary>
    public long Rev { get; set; }
    /// <summary>True when SI Remote created the TSAppAllowList key itself (deleted again when the last app goes).</summary>
    public bool CreatedRoot { get; set; }
    /// <summary>True when SI Remote created the Applications key itself.</summary>
    public bool CreatedApplications { get; set; }
    /// <summary>True when SI Remote wrote fDisabledAllowList = 0 because the value did not exist (deleted again when the last app goes).</summary>
    public bool WroteAllowListValue { get; set; }
}

/// <summary>
/// Published apps (CONTRACT-2.6.md RAPP): programs on this server that a PC can open as a single window instead of the whole desktop
/// (Windows calls it RemoteApp). Windows only starts a program that way when it is listed under
/// <c>HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Terminal Server\TSAppAllowList\Applications</c>; this class keeps that list
/// (one key per app: Name, Path, CommandLineSetting, RequiredCommandLine, IconPath, IconIndex, ShowInTSWA) and its own record of what it
/// wrote, so that removing an app removes exactly that key, and removing the last one puts the values it created back as they were.
/// The list is also sent to the SI Remote service at the heartbeat; the service hands it to the PCs at their check-in.
/// Honest limit: this works on Windows Server (Remote Desktop Session Host) and on Windows 10/11 Pro (where the list is not an official feature).
/// </summary>
internal static class RemoteApps
{
    public const string Root = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Terminal Server\TSAppAllowList";
    const string Applications = Root + @"\Applications";
    const string RecordName = "remoteapps.json";
    public const int MaxApps = 30;
    public const int MaxIconBytes = 8 * 1024;
    const int MaxArgs = 200;
    static readonly object Gate = new();
    static readonly Regex SafeId = new(@"^[a-z0-9]{8}$", RegexOptions.Compiled);
    static readonly Regex BadChars = new(@"[\x00-\x1F]", RegexOptions.Compiled);
    static volatile bool needsReport = true;
    static long reportedRev = -1;

    /// <summary>True when the SI Remote service should receive the list with the next heartbeat (at start, after a change, or when the service lost it).</summary>
    public static bool NeedsReport => needsReport;

    // ───────── stored record ─────────

    static RemoteAppsFile Load()
    {
        RemoteAppsFile? r = null;
        try { r = HardenStore.ReadJson<RemoteAppsFile>(RecordName); }
        catch (Exception) { r = null; }
        r ??= new RemoteAppsFile();
        r.Items ??= new List<RemoteAppRecord>();
        r.Items.RemoveAll(a => a is null || string.IsNullOrEmpty(a.Id) || string.IsNullOrEmpty(a.Exe));
        return r;
    }

    static void Save(RemoteAppsFile r)
    {
        HardenStore.WriteJson(RecordName, r);
        needsReport = true;
    }

    // ───────── what the page and the service see ─────────

    /// <summary>The list as GET /api/remoteapps answers it (and as the heartbeat carries it): id, name, exe, args, icon, rev.</summary>
    public static List<RemoteAppRecord> List()
    {
        lock (Gate) return Load().Items.Select(Copy).ToList();
    }

    static RemoteAppRecord Copy(RemoteAppRecord a) => new()
    {
        Id = a.Id, Name = a.Name, Exe = a.Exe, Args = a.Args, Icon = a.Icon, Rev = a.Rev, Added = a.Added, By = a.By,
    };

    public static long Rev()
    {
        lock (Gate) return Load().Rev;
    }

    /// <summary>The "apps" part of the heartbeat: the full list when the service needs it, null otherwise (nothing changed since the last accepted report).</summary>
    public static object? ForHeartbeat()
    {
        if (!needsReport) return null;
        try
        {
            return List().Select(a => new { id = a.Id, name = a.Name, exe = a.Exe, args = a.Args, icon = a.Icon, rev = a.Rev }).ToList();
        }
        catch (Exception e)
        {
            Log.Write($"published apps could not be listed for the report: {e.Message}");
            return null;
        }
    }

    /// <summary>
    /// The service accepted a report and said which revision it holds (<paramref name="serviceRev"/>; -1 when it did not say, an older service).
    /// When it differs from this server's, the list goes again with the next report.
    /// </summary>
    public static void Reported(long serviceRev)
    {
        long mine;
        try { mine = Rev(); }
        catch (Exception) { return; }
        reportedRev = serviceRev;
        needsReport = serviceRev >= 0 && serviceRev != mine;
    }

    /// <summary>The object GET /api/remoteapps answers.</summary>
    public static JsonObject Describe(bool canManage)
    {
        RemoteAppsFile r;
        lock (Gate) r = Load();
        var apps = new JsonArray();
        foreach (var a in r.Items)
        {
            apps.Add(new JsonObject
            {
                ["id"] = a.Id, ["name"] = a.Name, ["exe"] = a.Exe, ["args"] = a.Args, ["icon"] = a.Icon, ["rev"] = a.Rev,
                ["added"] = a.Added, ["by"] = a.By, ["listed"] = IsListed(a.Id),
            });
        }
        var allowList = AllowListState();
        return new JsonObject
        {
            ["apps"] = apps,
            ["rev"] = r.Rev,
            ["canManage"] = canManage,
            ["max"] = MaxApps,
            ["allowList"] = allowList,
            ["reported"] = !needsReport,
            ["note"] = allowList == "open"
                ? "This server lets any program open as a published app (its own setting). The apps below get a shortcut on each PC."
                : "People open these as single windows from a shortcut on their PC. The program must be installed on this server.",
        };
    }

    /// <summary>"enforced" (only listed apps may open as a window), "open" (any program may: the server's own setting) or "missing" (nothing written yet).</summary>
    static string AllowListState()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(Root);
            if (k is null) return "missing";
            var v = k.GetValue("fDisabledAllowList");
            if (v is int n) return n == 0 ? "enforced" : "open";
            return "missing";
        }
        catch (Exception) { return "missing"; }
    }

    static bool IsListed(string id)
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(Applications + @"\" + id);
            return k is not null;
        }
        catch (Exception) { return false; }
    }

    // ───────── changes ─────────

    /// <summary>Adds a program. Returns the new record, or an error sentence in <paramref name="error"/>.</summary>
    public static RemoteAppRecord? Add(string? exe, string? name, string? args, string who, out string? error)
    {
        error = null;
        var path = (exe ?? "").Trim().Trim('"');
        if (path.Length == 0) { error = "Type the full path of the program on this server, for example C:\\Program Files\\Tally\\tally.exe."; return null; }
        if (path.Length > 260 || BadChars.IsMatch(path) || !Path.IsPathRooted(path) || path.Contains("..") || path.StartsWith(@"\\", StringComparison.Ordinal))
        {
            error = "Type the full path of a program on this server, starting with a drive letter (not a network path).";
            return null;
        }
        if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) { error = "Only programs (.exe files) can be published."; return null; }
        if (!File.Exists(path)) { error = "That file is not on this server. Check the path and try again."; return null; }
        var file = Path.GetFileName(path);
        if (AppCatalog.AlwaysBlocked.Contains(file, StringComparer.OrdinalIgnoreCase)) { error = "That program cannot be published: it would give people a way out of their session."; return null; }
        var cleanArgs = (args ?? "").Trim();
        if (cleanArgs.Length > MaxArgs) { error = $"The arguments can have up to {MaxArgs} characters."; return null; }
        if (BadChars.IsMatch(cleanArgs)) { error = "The arguments hold characters that cannot be used."; return null; }
        var cleanName = (name ?? "").Trim();
        if (BadChars.IsMatch(cleanName)) { error = "The name holds characters that cannot be used."; return null; }
        if (cleanName.Length > 60) { error = "The name can have up to 60 characters."; return null; }
        if (cleanName.Length == 0) cleanName = DefaultName(path);

        lock (Gate)
        {
            var r = Load();
            if (r.Items.Count >= MaxApps) { error = $"Up to {MaxApps} apps can be published. Remove one first."; return null; }
            if (r.Items.Any(a => string.Equals(a.Exe, path, StringComparison.OrdinalIgnoreCase) && string.Equals(a.Args, cleanArgs, StringComparison.Ordinal)))
            {
                error = "That program is already published.";
                return null;
            }
            var id = NewId(r.Items);
            var rec = new RemoteAppRecord
            {
                Id = id, Name = cleanName, Exe = path, Args = cleanArgs, Icon = IconOf(path), Rev = r.Rev + 1,
                Added = HardenStore.Now(), By = who,
            };
            try
            {
                EnsureAllowList(r);
                WriteApp(rec);
            }
            catch (Exception e)
            {
                Log.Write($"published app {cleanName} could not be written to the registry: {e.GetType().Name}: {e.Message}");
                error = "The app could not be registered on this server. Try again, or contact Solution Infotech.";
                return null;
            }
            r.Items.Add(rec);
            r.Rev++;
            Save(r);
            Log.Write($"published app added by {who}: {cleanName} ({path}{(cleanArgs.Length > 0 ? " " + cleanArgs : "")})");
            return Copy(rec);
        }
    }

    /// <summary>Removes a published app. False (with a sentence) when there is none with that id.</summary>
    public static bool Remove(string? id, string who, out string? error)
    {
        error = null;
        var key = (id ?? "").Trim().ToLowerInvariant();
        if (!SafeId.IsMatch(key)) { error = "That app is not on the list any more. Reload the page."; return false; }
        lock (Gate)
        {
            var r = Load();
            var rec = r.Items.FirstOrDefault(a => a.Id == key);
            if (rec is null) { error = "That app is not on the list any more. Reload the page."; return false; }
            try { Registry.LocalMachine.DeleteSubKeyTree(Applications + @"\" + key, false); }
            catch (Exception e) { Log.Write($"published app {rec.Name}: its registry key could not be removed: {e.Message}"); }
            r.Items.Remove(rec);
            r.Rev++;
            if (r.Items.Count == 0) RevertAllowList(r);
            Save(r);
            Log.Write($"published app removed by {who}: {rec.Name}");
            return true;
        }
    }

    /// <summary>Uninstall: every app key SI Remote wrote goes, and what it created around them is put back (the record file is deleted with the data folder).</summary>
    public static void RemoveAll()
    {
        lock (Gate)
        {
            var r = Load();
            foreach (var a in r.Items)
            {
                try { Registry.LocalMachine.DeleteSubKeyTree(Applications + @"\" + a.Id, false); }
                catch (Exception e) { Log.Write($"published app {a.Name}: its registry key could not be removed: {e.Message}"); }
            }
            r.Items.Clear();
            RevertAllowList(r);
            try { HardenStore.DeleteFile(RecordName); } catch (Exception) { /* the data folder goes anyway */ }
        }
    }

    /// <summary>Writes again, at start, any app whose key is missing (a Windows update or a cleanup tool may have removed it).</summary>
    public static void Reapply()
    {
        lock (Gate)
        {
            var r = Load();
            if (r.Items.Count == 0) return;
            try
            {
                EnsureAllowList(r);
                var fixedCount = 0;
                foreach (var a in r.Items)
                {
                    if (IsListed(a.Id)) continue;
                    WriteApp(a);
                    fixedCount++;
                }
                if (fixedCount > 0)
                {
                    Save(r);
                    Log.Write($"published apps: {fixedCount} missing registry key(s) written again");
                }
            }
            catch (Exception e) { Log.Write($"published apps could not be checked: {e.Message}"); }
        }
    }

    // ───────── registry ─────────

    /// <summary>Makes sure the TSAppAllowList key, its Applications key and fDisabledAllowList exist, noting what was created.</summary>
    static void EnsureAllowList(RemoteAppsFile r)
    {
        using (var root = Registry.LocalMachine.OpenSubKey(Root, true))
        {
            if (root is null)
            {
                using var made = Registry.LocalMachine.CreateSubKey(Root, true) ?? throw new InvalidOperationException("the key could not be created");
                r.CreatedRoot = true;
                made.SetValue("fDisabledAllowList", 0, RegistryValueKind.DWord);
                r.WroteAllowListValue = true;
            }
            else if (root.GetValue("fDisabledAllowList") is null)
            {
                // 0 = only the listed programs may open as a window. A server where the administrator set 1 (any program may) is left alone: ours work there too.
                root.SetValue("fDisabledAllowList", 0, RegistryValueKind.DWord);
                r.WroteAllowListValue = true;
            }
        }
        using var apps = Registry.LocalMachine.OpenSubKey(Applications, true);
        if (apps is null)
        {
            using var madeApps = Registry.LocalMachine.CreateSubKey(Applications, true) ?? throw new InvalidOperationException("the Applications key could not be created");
            r.CreatedApplications = true;
        }
    }

    static void WriteApp(RemoteAppRecord a)
    {
        using var k = Registry.LocalMachine.CreateSubKey(Applications + @"\" + a.Id, true) ?? throw new InvalidOperationException("the app key could not be created");
        k.SetValue("Name", a.Name, RegistryValueKind.String);
        k.SetValue("Path", a.Exe, RegistryValueKind.String);
        k.SetValue("ShortPath", a.Exe, RegistryValueKind.String);
        // CommandLineSetting: 0 = no arguments allowed, 1 = any arguments allowed, 2 = always exactly RequiredCommandLine. The server, not the PC,
        // decides the arguments: a PC (even a tampered one) cannot start the program with arguments of its own.
        k.SetValue("CommandLineSetting", a.Args.Length > 0 ? 2 : 0, RegistryValueKind.DWord);
        k.SetValue("RequiredCommandLine", a.Args, RegistryValueKind.String);
        k.SetValue("IconPath", a.Exe, RegistryValueKind.String);
        k.SetValue("IconIndex", 0, RegistryValueKind.DWord);
        k.SetValue("ShowInTSWA", 0, RegistryValueKind.DWord);
        k.SetValue("SecurityDescriptor", "", RegistryValueKind.String);
    }

    /// <summary>The last app is gone: what SI Remote created goes too; what existed before stays.</summary>
    static void RevertAllowList(RemoteAppsFile r)
    {
        try
        {
            if (r.CreatedRoot)
            {
                Registry.LocalMachine.DeleteSubKeyTree(Root, false);
            }
            else
            {
                if (r.WroteAllowListValue)
                {
                    using var root = Registry.LocalMachine.OpenSubKey(Root, true);
                    root?.DeleteValue("fDisabledAllowList", false);
                }
                if (r.CreatedApplications)
                {
                    using var apps = Registry.LocalMachine.OpenSubKey(Applications);
                    var empty = apps is not null && apps.SubKeyCount == 0 && apps.ValueCount == 0;
                    if (empty) Registry.LocalMachine.DeleteSubKey(Applications, false);
                }
            }
        }
        catch (Exception e) { Log.Write($"published apps: the registry could not be put back: {e.Message}"); }
        r.CreatedRoot = false;
        r.CreatedApplications = false;
        r.WroteAllowListValue = false;
    }

    // ───────── helpers ─────────

    static string NewId(List<RemoteAppRecord> taken)
    {
        for (var i = 0; i < 20; i++)
        {
            var id = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();
            if (!taken.Any(a => a.Id == id)) return id;
        }
        throw new InvalidOperationException("no free id");
    }

    /// <summary>The program's own description (Tally.ERP 9, Microsoft Excel …), or its file name without .exe.</summary>
    static string DefaultName(string path)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            var d = (info.FileDescription ?? "").Trim();
            if (d.Length == 0) d = (info.ProductName ?? "").Trim();
            d = BadChars.Replace(d, "");
            if (d.Length > 60) d = d[..60].TrimEnd();
            if (d.Length > 0) return d;
        }
        catch (Exception) { /* no version block */ }
        return Path.GetFileNameWithoutExtension(path);
    }

    /// <summary>The program's icon as a 32-pixel PNG, base64; null when it has none or the picture is over 8 KB.</summary>
    public static string? IconOf(string path)
    {
        try
        {
            using var icon = Icon.ExtractAssociatedIcon(path);
            if (icon is null) return null;
            using var src = icon.ToBitmap();
            using var bmp = new Bitmap(32, 32, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.Clear(Color.Transparent);
                g.DrawImage(src, new Rectangle(0, 0, 32, 32));
            }
            using var ms = new MemoryStream();
            bmp.Save(ms, ImageFormat.Png);
            var bytes = ms.ToArray();
            if (bytes.Length == 0 || bytes.Length > MaxIconBytes) return null;
            return Convert.ToBase64String(bytes);
        }
        catch (Exception e)
        {
            Log.Write($"the icon of {Path.GetFileName(path)} could not be read: {e.GetType().Name}");
            return null;
        }
    }
}
