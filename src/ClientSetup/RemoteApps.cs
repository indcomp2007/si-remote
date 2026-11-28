using System.Text.Json;
using System.Text.RegularExpressions;

namespace SIRemote;

/// <summary>One published app of a server, as the SI Remote service sends it at the check-in (CONTRACT-2.6.md RAPP: apps:[{id,name,exe,args,icon,rev}]).</summary>
internal sealed record RemoteAppInfo(string Id, string Name, string Exe, string Args, string? Icon, long Rev)
{
    static readonly Regex SafeId = new(@"^[a-z0-9]{8}$", RegexOptions.Compiled);

    public Dictionary<string, object?> ToJson() => new()
    {
        ["id"] = Id, ["name"] = Name, ["exe"] = Exe, ["args"] = Args, ["icon"] = Icon, ["rev"] = Rev,
    };

    /// <summary>Reads one app object. Null when it is not usable (no id of the right shape, no program path).</summary>
    public static RemoteAppInfo? Parse(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object) return null;
        var id = Jx.Str(e, "id").Trim().ToLowerInvariant();
        if (!SafeId.IsMatch(id)) return null;
        var exe = Clean(Jx.Str(e, "exe"), 260);
        if (exe.Length < 5 || !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
        var name = Clean(Jx.Str(e, "name"), 60);
        if (name.Length == 0) name = Path.GetFileNameWithoutExtension(exe);
        var args = Clean(Jx.Str(e, "args"), 200);
        var icon = Jx.Str(e, "icon");
        if (icon.Length == 0 || icon.Length > 12_000 || !icon.StartsWith("iVBORw0KGgo", StringComparison.Ordinal)) icon = "";
        var rev = Jx.Long(e, "rev") ?? 0;
        return new RemoteAppInfo(id, name, exe, args, icon.Length == 0 ? null : icon, rev < 0 ? 0 : rev);
    }

    /// <summary>The list in an answer or a cached file: the "apps" array. Null when there is none (an older service: nothing changes).</summary>
    public static List<RemoteAppInfo>? ParseList(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("apps", out var arr) || arr.ValueKind != JsonValueKind.Array) return null;
        var list = new List<RemoteAppInfo>();
        foreach (var item in arr.EnumerateArray())
        {
            if (Parse(item) is { } a && list.All(x => x.Id != a.Id)) list.Add(a);
            if (list.Count >= 30) break;
        }
        return list;
    }

    static string Clean(string s, int max)
    {
        var t = new string((s ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        return t.Length > max ? t.Substring(0, max) : t;
    }
}

/// <summary>
/// 2.6 RAPP: the published apps of every server, cached in %ProgramData%\SIRemote\apps-&lt;server id&gt;.json by the connector service after a check-in
/// carried the list, and read by the sign-in window when a Desktop shortcut "&lt;App&gt; - &lt;server&gt;" (SIRemote.exe --open &lt;serverId&gt; --app &lt;appId&gt;)
/// is opened. The service also keeps the shortcuts in step with the list (one per app; the icon the server extracted is written as a small .ico file).
/// </summary>
internal static class RemoteAppCache
{
    public static string PathFor(string serverId) => Path.Combine(ClientConfig.DataDir, "apps-" + SafeId(serverId) + ".json");
    static string IconDir => Path.Combine(ClientConfig.DataDir, "icons");
    static string IconPathFor(string serverId, string appId) => Path.Combine(IconDir, SafeId(serverId) + "-" + appId + ".ico");

    static string SafeId(string id)
    {
        var chars = (id ?? "").Select(c => char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_' ? c : '_').ToArray();
        var s = new string(chars);
        return s.Length == 0 ? "x" : (s.Length > 64 ? s.Substring(0, 64) : s);
    }

    /// <summary>The cached revision of a server's list: -1 when nothing was ever cached (the service then sends the list), 0 or more otherwise.</summary>
    public static long CachedRev(string serverId)
    {
        try
        {
            var path = PathFor(serverId);
            if (!File.Exists(path)) return -1;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return Jx.Long(doc.RootElement, "rev") ?? -1;
        }
        catch { return -1; }
    }

    /// <summary>The cached apps of a server (empty when there is no cache or it cannot be read).</summary>
    public static List<RemoteAppInfo> Load(string serverId)
    {
        try
        {
            var path = PathFor(serverId);
            if (!File.Exists(path)) return new List<RemoteAppInfo>();
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return RemoteAppInfo.ParseList(doc.RootElement) ?? new List<RemoteAppInfo>();
        }
        catch { return new List<RemoteAppInfo>(); }
    }

    /// <summary>One cached app by id (null when the server has no such app any more).</summary>
    public static RemoteAppInfo? Find(string serverId, string appId) =>
        Load(serverId).FirstOrDefault(a => string.Equals(a.Id, appId, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The check-in carried the list (service only): the cache is written and the Desktop shortcuts are brought in step — one per app, named
    /// "&lt;App&gt; - &lt;server&gt;", with the app's own icon when the server sent one. Shortcuts of apps that are gone are removed. Returns what changed, for the log.
    /// </summary>
    public static string Apply(ClientConfig cfg, List<RemoteAppInfo> apps, long rev)
    {
        var id = cfg.ServerId;
        var before = Load(id);
        var beforeRev = CachedRev(id);
        try
        {
            Directory.CreateDirectory(ClientConfig.DataDir);
            var path = PathFor(id);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(new Dictionary<string, object?> { ["rev"] = rev, ["server"] = id, ["apps"] = apps.Select(a => a.ToJson()).ToList() }));
            File.Move(tmp, path, true);
        }
        catch (Exception e)
        {
            Log.Write($"[{id}] the published apps could not be stored ({e.GetType().Name})");
            return "";
        }
        var added = 0;
        var removed = 0;
        var changed = 0;
        // shortcuts of apps that are gone (or whose name changed: the file name is the name)
        foreach (var old in before)
        {
            var now = apps.FirstOrDefault(a => a.Id == old.Id);
            if (now is not null && now.Name == old.Name && now.Icon == old.Icon) continue;
            Shortcuts.RemoveApp(id, old.Id);
            try { File.Delete(IconPathFor(id, old.Id)); } catch { }
            if (now is null) removed++; else changed++;
        }
        foreach (var a in apps)
        {
            var old = before.FirstOrDefault(x => x.Id == a.Id);
            if (old is not null && old.Name == a.Name && old.Icon == a.Icon && Shortcuts.AppShortcutExists(id, a.Id)) continue;
            string? icon = null;
            if (a.Icon is not null) icon = WriteIcon(id, a.Id, a.Icon);
            Shortcuts.CreateApp(id, cfg.ShownName, a.Id, a.Name, icon);
            if (old is null) added++;
        }
        if (beforeRev == rev && added == 0 && removed == 0 && changed == 0) return "";
        return $"{apps.Count} published app(s), revision {rev}: {added} shortcut(s) made, {changed} renewed, {removed} removed";
    }

    /// <summary>Removes the cache, the icons and the shortcuts of a server (when the server is removed from this PC).</summary>
    public static void Forget(string serverId)
    {
        foreach (var a in Load(serverId)) Shortcuts.RemoveApp(serverId, a.Id);
        Shortcuts.RemoveApps(serverId);
        try { File.Delete(PathFor(serverId)); } catch { }
        try
        {
            if (Directory.Exists(IconDir))
                foreach (var f in Directory.GetFiles(IconDir, SafeId(serverId) + "-*.ico")) { try { File.Delete(f); } catch { } }
        }
        catch { }
    }

    /// <summary>Removes every cache and icon (uninstall; the shortcuts go with Shortcuts.RemoveAllUser).</summary>
    public static void ForgetAll()
    {
        try
        {
            if (Directory.Exists(ClientConfig.DataDir))
                foreach (var f in Directory.GetFiles(ClientConfig.DataDir, "apps-*.json*")) { try { File.Delete(f); } catch { } }
            if (Directory.Exists(IconDir)) Directory.Delete(IconDir, true);
        }
        catch { }
    }

    /// <summary>
    /// Writes the server's 32-pixel PNG as an .ico file (an icon file may hold a PNG as it is, since Windows Vista), for the shortcut's icon.
    /// Null when it could not be written (the shortcut then shows SI Remote's own icon).
    /// </summary>
    static string? WriteIcon(string serverId, string appId, string base64Png)
    {
        try
        {
            var png = Convert.FromBase64String(base64Png);
            if (png.Length < 24 || png.Length > 8 * 1024) return null;
            var w = ReadBigEndian(png, 16);
            var h = ReadBigEndian(png, 20);
            if (w < 1 || w > 256 || h < 1 || h > 256) return null;
            Directory.CreateDirectory(IconDir);
            var path = IconPathFor(serverId, appId);
            using var ms = new MemoryStream();
            using (var bw = new BinaryWriter(ms))
            {
                bw.Write((ushort)0);            // reserved
                bw.Write((ushort)1);            // 1 = icon
                bw.Write((ushort)1);            // one picture
                bw.Write((byte)(w == 256 ? 0 : w));
                bw.Write((byte)(h == 256 ? 0 : h));
                bw.Write((byte)0);              // colours in palette (0 = none)
                bw.Write((byte)0);              // reserved
                bw.Write((ushort)1);            // colour planes
                bw.Write((ushort)32);           // bits per pixel
                bw.Write(png.Length);           // size of the picture data
                bw.Write(22);                   // offset of the picture data (6 + 16)
                bw.Write(png);
            }
            File.WriteAllBytes(path, ms.ToArray());
            return path;
        }
        catch (Exception e)
        {
            Log.Write($"the icon of a published app could not be written ({e.GetType().Name})");
            return null;
        }
    }

    static int ReadBigEndian(byte[] b, int at) => (b[at] << 24) | (b[at + 1] << 16) | (b[at + 2] << 8) | b[at + 3];
}
