using System.Diagnostics;
using System.ServiceProcess;
using System.Text.Json;
using Microsoft.Win32;

namespace SIRemote;

/// <summary>
/// 4.7: the "SI Remote Help" agent (MeshCentral) that Remote help uses. The SI Remote service answers each check-in (PCs) or heartbeat
/// (servers) with mesh:{ group, install, install32, service }; this class installs the agent once, quietly, in the background, and reports
/// mesh:{ node, group } back so the service knows which device to open. A PC with several servers gets one agent: it stays in the group it
/// was installed for and is moved only when no server has offered that group for a day. Removed again by <see cref="Remove"/> at uninstall.
/// Runs as the local system account (the PC's connector service, the server's monitor service).
/// </summary>
internal static class MeshHelp
{
    const string SettingsKey = @"SOFTWARE\SIRemote\Help";
    static readonly object Gate = new();
    static readonly Dictionary<string, DateTime> offered = new(StringComparer.Ordinal);   // group → last time a server offered it
    static readonly DateTime started = DateTime.UtcNow;
    static Task? running;
    static DateTime nextTryUtc = DateTime.MinValue;
    static string cachedNode = "";
    static DateTime nodeReadUtc = DateTime.MinValue;

    record Offer(string Group, string Install, string Install32, string Service);

    /// <summary>What goes into the next check-in / heartbeat: { node, group } once the agent is installed, otherwise null.</summary>
    public static object? Report()
    {
        try
        {
            var group = InstalledGroup();
            if (group.Length == 0 || !ServiceExists(ServiceName())) return null;
            var node = NodeId();
            return node.Length == 0 ? new { group } : new { node, group };
        }
        catch { return null; }
    }

    /// <summary>Reads mesh:{...} from a check-in or heartbeat answer and, when needed, starts the install in the background. Never throws.</summary>
    public static void Apply(JsonElement root)
    {
        try
        {
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("mesh", out var m) || m.ValueKind != JsonValueKind.Object) return;
            var o = new Offer(Str(m, "group"), Str(m, "install"), Str(m, "install32"), Str(m, "service"));
            if (o.Group.Length == 0 || !o.Install.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return;
            if (!System.Text.RegularExpressions.Regex.IsMatch(o.Service, "^[A-Za-z][A-Za-z0-9]{2,40}$")) o = o with { Service = "SIRemoteHelp" };
            lock (Gate)
            {
                offered[o.Group] = DateTime.UtcNow;
                if (running is { IsCompleted: false } || DateTime.UtcNow < nextTryUtc) return;
                if (!Needed(o)) return;
                running = Task.Run(() => InstallAsync(o));
            }
        }
        catch (Exception e) { Log.Write($"help agent: {e.Message}"); }
    }

    static bool Needed(Offer o)
    {
        var installed = InstalledGroup();
        if (installed.Length == 0 || !ServiceExists(o.Service)) return true;
        if (installed == o.Group) return false;
        // installed for another group: move only when no server has offered that group for a day (and this program has run that long)
        if (DateTime.UtcNow - started < TimeSpan.FromDays(1)) return false;
        return !offered.TryGetValue(installed, out var last) || DateTime.UtcNow - last > TimeSpan.FromDays(1);
    }

    static async Task InstallAsync(Offer o)
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SIRemote", "help");
        var file = Path.Combine(dir, "siremotehelp-setup.exe");
        try
        {
            Directory.CreateDirectory(dir);
            var url = Environment.Is64BitOperatingSystem || o.Install32.Length == 0 ? o.Install : o.Install32;
            using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) })
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd($"SIRemote/{AppInfo.Version}");
                var bytes = await http.GetByteArrayAsync(url);
                if (bytes.Length < 100_000 || bytes[0] != (byte)'M' || bytes[1] != (byte)'Z') throw new InvalidOperationException($"the download is not a program ({bytes.Length} bytes)");
                await File.WriteAllBytesAsync(file, bytes);
            }
            if (ServiceExists(o.Service)) await UninstallAgentAsync(o.Service);   // moving to another group
            var (exit, output) = await Proc.RunAsync(file, "-fullinstall", timeoutMs: 180_000);
            for (var i = 0; i < 30 && !ServiceExists(o.Service); i++) await Task.Delay(1000);
            if (!ServiceExists(o.Service)) throw new InvalidOperationException($"the help service did not appear (exit {exit}) {Short(output)}");
            using (var k = Registry.LocalMachine.CreateSubKey(SettingsKey))
            {
                k.SetValue("Group", o.Group);
                k.SetValue("Service", o.Service);
            }
            nodeReadUtc = DateTime.MinValue;
            Log.Write($"help agent installed (group {o.Group[..Math.Min(8, o.Group.Length)]}...)");
            nextTryUtc = DateTime.MinValue;
        }
        catch (Exception e)
        {
            Log.Write($"help agent: not installed, tries again in an hour ({e.Message})");
            nextTryUtc = DateTime.UtcNow.AddHours(1);
        }
        finally { try { File.Delete(file); } catch { /* in use or gone */ } }
    }

    /// <summary>Uninstall: removes the help agent and its settings. Safe to call when it was never installed.</summary>
    public static async Task Remove()
    {
        try
        {
            var svc = ServiceName();
            if (ServiceExists(svc)) await UninstallAgentAsync(svc);
            Registry.LocalMachine.DeleteSubKeyTree(SettingsKey, false);
        }
        catch (Exception e) { Log.Write($"help agent: not removed ({e.Message})"); }
    }

    static async Task UninstallAgentAsync(string service)
    {
        var exe = ServiceExe(service);
        if (exe.Length > 0 && File.Exists(exe)) await Proc.RunAsync(exe, "-fulluninstall", timeoutMs: 120_000);
        if (ServiceExists(service))
        {
            await Proc.RunAsync("sc.exe", $"stop {service}", timeoutMs: 30_000);
            await Proc.RunAsync("sc.exe", $"delete {service}", timeoutMs: 30_000);
        }
        Log.Write("help agent removed");
    }

    // ───────── what is installed ─────────

    static string InstalledGroup()
    {
        using var k = Registry.LocalMachine.OpenSubKey(SettingsKey);
        return k?.GetValue("Group") as string ?? "";
    }

    static string ServiceName()
    {
        using var k = Registry.LocalMachine.OpenSubKey(SettingsKey);
        return k?.GetValue("Service") as string is { Length: > 0 } s ? s : "SIRemoteHelp";
    }

    static bool ServiceExists(string name)
    {
        try { return ServiceController.GetServices().Any(s => s.ServiceName.Equals(name, StringComparison.OrdinalIgnoreCase)); }
        catch { return false; }
    }

    static string ServiceExe(string service)
    {
        using var k = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{service}");
        var p = (k?.GetValue("ImagePath") as string ?? "").Trim();
        if (p.StartsWith('"')) { var end = p.IndexOf('"', 1); return end > 1 ? p[1..end] : ""; }
        var exe = p.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exe > 0 ? p[..(exe + 4)] : p;
    }

    /// <summary>The agent's node id, as the agent stores it in the registry (HKLM\SOFTWARE\Open Source\&lt;service&gt;, value NodeId). Read at most every 10 minutes.</summary>
    static string NodeId()
    {
        if (cachedNode.Length > 0 && DateTime.UtcNow - nodeReadUtc < TimeSpan.FromMinutes(10)) return cachedNode;
        nodeReadUtc = DateTime.UtcNow;
        try
        {
            using var root = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Open Source");
            if (root is null) return cachedNode = "";
            var names = root.GetSubKeyNames().OrderBy(n => n.Equals(ServiceName(), StringComparison.OrdinalIgnoreCase) ? 0 : 1);
            foreach (var name in names)
            {
                using var k = root.OpenSubKey(name);
                var v = k?.GetValue("NodeId");
                var id = v switch
                {
                    string s => s.Trim(),
                    byte[] b when b.Length is >= 32 and <= 64 => Convert.ToBase64String(b),
                    _ => "",
                };
                if (id.Length == 96 && id.All(Uri.IsHexDigit)) id = Convert.ToBase64String(Convert.FromHexString(id));
                if (id.Length >= 20) return cachedNode = id.Replace('+', '@').Replace('/', '$');
            }
        }
        catch { /* not readable yet */ }
        return cachedNode = "";
    }

    static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? (v.GetString() ?? "").Trim() : "";

    static string Short(string s) { s = (s ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim(); return s.Length > 200 ? s[..200] : s; }
}
