using System.Diagnostics;
using System.Reflection;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Text.RegularExpressions;

namespace SIRemote;

internal static class Log
{
    static readonly object Gate = new();
    public static string FilePath { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SIRemote", "setup.log");

    public static event Action<string>? Line;

    public static void Write(string message)
    {
        var line = $"{DateTime.Now:HH:mm:ss}  {message}";
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                if (File.Exists(FilePath) && new FileInfo(FilePath).Length > 5_000_000) File.Delete(FilePath);
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd} {line}{Environment.NewLine}");
            }
        }
        catch { /* logging must never break setup */ }
        Line?.Invoke(line);
    }
}

internal static class Proc
{
    /// <summary>Runs a process hidden and returns exit code + combined output.
    /// Pass <paramref name="secret"/> to keep it out of the log.</summary>
    public static async Task<(int Exit, string Output)> RunAsync(string file, string args, string? secret = null, int timeoutMs = 120_000)
    {
        var shown = secret is null ? args : args.Replace(secret, "<hidden>");
        Log.Write($"> {Path.GetFileName(file)} {shown}");
        var psi = new ProcessStartInfo(file, args)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start {file}");
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        using var cts = new CancellationTokenSource(timeoutMs);
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch { } throw new System.TimeoutException($"{Path.GetFileName(file)} did not finish in time"); }
        var output = ((await outTask) + (await errTask)).Trim();
        if (secret is not null) output = output.Replace(secret, "<hidden>");
        Log.Write($"  exit {p.ExitCode}{(output.Length > 0 ? ": " + Truncate(output, 600) : "")}");
        return (p.ExitCode, output);
    }

    static string Truncate(string s, int n) => s.Length <= n ? s : s[..n] + "…";

    public static string Sc => Path.Combine(Environment.SystemDirectory, "sc.exe");
    public static string Netsh => Path.Combine(Environment.SystemDirectory, "netsh.exe");
}

internal static class Svc
{
    public static ServiceController? Find(string name) =>
        ServiceController.GetServices().FirstOrDefault(s => s.ServiceName.Equals(name, StringComparison.OrdinalIgnoreCase));

    public static async Task<bool> WaitForStatusAsync(string name, ServiceControllerStatus status, int seconds)
    {
        for (var i = 0; i < seconds * 2; i++)
        {
            using var s = Find(name);
            if (s is not null)
            {
                s.Refresh();
                if (s.Status == status) return true;
            }
            await Task.Delay(500);
        }
        return false;
    }

    /// <summary>Names of services whose name or display name contains <paramref name="fragment"/>.</summary>
    public static List<string> FindLike(string fragment) =>
        ServiceController.GetServices()
            .Where(s => s.ServiceName.Contains(fragment, StringComparison.OrdinalIgnoreCase) || s.DisplayName.Contains(fragment, StringComparison.OrdinalIgnoreCase))
            .Select(s => { var n = s.ServiceName; s.Dispose(); return n; })
            .ToList();

    /// <summary>Ends every running process with this name (without ".exe"), except this program.</summary>
    public static void KillProcesses(string name)
    {
        foreach (var p in Process.GetProcessesByName(name))
        {
            using (p)
            {
                if (p.Id == Environment.ProcessId) continue;
                try { p.Kill(true); p.WaitForExit(5000); Log.Write($"ended {name}.exe (pid {p.Id})"); }
                catch (Exception e) { Log.Write($"could not end {name}.exe (pid {p.Id}): {e.Message}"); }
            }
        }
    }

    /// <summary>Removes a service's leftover Windows event-log registration, which "sc delete" leaves behind.</summary>
    public static void DeleteEventSource(string name)
    {
        try { Microsoft.Win32.Registry.LocalMachine.DeleteSubKeyTree($@"SYSTEM\CurrentControlSet\Services\EventLog\Application\{name}", false); }
        catch (Exception e) { Log.Write($"event log entry {name}: {e.Message}"); }
    }

    public static async Task StopAndDeleteAsync(string name)
    {
        using (var s = Find(name))
        {
            if (s is null) return;
            if (s.Status != ServiceControllerStatus.Stopped)
            {
                try { s.Stop(); } catch (Exception e) { Log.Write($"stop {name}: {e.Message}"); }
            }
        }
        await WaitForStatusAsync(name, ServiceControllerStatus.Stopped, 20);
        await Proc.RunAsync(Proc.Sc, $"delete \"{name}\"");
        for (var i = 0; i < 20 && Find(name) is not null; i++) await Task.Delay(500);
    }
}

internal static class Env
{
    public static bool IsAdmin()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    /// <summary>File name of the private-connection program every SI Remote install carries (embedded at build time).</summary>
    public const string TunnelFile = "middleman.exe";

    /// <summary>True when <paramref name="target"/> is byte-for-byte the connection program this program carries.</summary>
    public static bool TunnelBinaryUpToDate(string target)
    {
        try
        {
            if (!File.Exists(target)) return false;
            using var res = Assembly.GetExecutingAssembly().GetManifestResourceStream(TunnelFile);
            if (res is null) return true; // nothing newer to offer
            using var sha = System.Security.Cryptography.SHA256.Create();
            var a = sha.ComputeHash(res);
            using var f = File.OpenRead(target);
            return a.AsSpan().SequenceEqual(sha.ComputeHash(f));
        }
        catch { return false; }
    }

    /// <summary>Writes the bundled connection program to <paramref name="target"/>.
    /// Uses the copy embedded at build time, else middleman.exe next to the running exe.</summary>
    public static void ExtractTunnelBinary(string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        using var res = Assembly.GetExecutingAssembly().GetManifestResourceStream(TunnelFile);
        if (res is not null)
        {
            using var f = File.Create(target);
            res.CopyTo(f);
            Log.Write($"connection program written to {target}");
            return;
        }
        var beside = Path.Combine(AppContext.BaseDirectory, TunnelFile);
        if (!File.Exists(beside))
            throw new FileNotFoundException($"{TunnelFile} is missing. Put it next to this program and run it again.");
        if (!string.Equals(Path.GetFullPath(beside), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
            File.Copy(beside, target, true);
        Log.Write($"connection program copied to {target}");
    }

    static readonly Regex ProviderWords = new("cloudflared|cloudflare|argotunnel", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Replaces product and company names in text printed by the connection program, so logs and screens stay neutral.</summary>
    public static string Scrub(string text) =>
        ProviderWords.Replace(text, m => m.Value.StartsWith("cloudflared", StringComparison.OrdinalIgnoreCase) ? "middleman" : "provider");
}

internal static class AppInfo
{
    /// <summary>Program version, e.g. "1.2". Set by build.cmd; the revision goes up by one on every build.</summary>
    public static readonly string Version = ReadVersion();

    static string ReadVersion()
    {
        var v = typeof(AppInfo).Assembly.GetName().Version;
        return v is null ? "1.0" : $"{v.Major}.{v.Minor}";
    }

    /// <summary>Solution Infotech super-admins: full access to every server. Must match SUPER_ADMINS in the Worker.</summary>
    public static readonly string[] SuperAdmins = { "admin@solutioninfotech.in", "marketing@solutioninfotech.in", "support@solutioninfotech.in" };
}
