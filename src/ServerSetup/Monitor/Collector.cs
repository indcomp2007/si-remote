using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.Win32;

namespace SIRemote.Monitor;

internal sealed record ProcUsage(string Name, double Cpu, double MemMb);

internal sealed record UserNow(
    string User, string Domain, int SessionId, string State, string Client,
    DateTime? LogonTime, double IdleMinutes, double Cpu, double MemMb, int Processes, List<ProcUsage> Top, double BrowserMemMb = 0);

internal sealed record DiskNow(string Drive, string Label, double TotalGb, double FreeGb, double UsedPct);

internal sealed record ServerNow(
    string Computer, string Label, string Os, int Cores, double Cpu, double CpuUsers, double MemTotalGb, double MemUsedGb, double MemPct,
    long UptimeSeconds, DateTime BootTime, List<DiskNow> Disks, List<string> Ips);

internal sealed record Snapshot(DateTime Time, ServerNow Server, List<UserNow> Users);

/// <summary>Takes a sample of the machine and its Remote Desktop users. Call every ~30 s; CPU figures are averages since the last call.</summary>
internal sealed class Collector
{
    static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase) { "chrome", "msedge", "firefox", "brave", "opera" };
    long lastIdle, lastKernel, lastUser;
    DateTime lastAt = DateTime.MinValue;
    Dictionary<int, (DateTime Start, TimeSpan Cpu)> lastProc = new();
    readonly int cores = Environment.ProcessorCount;
    readonly string os = ReadOs();

    public Snapshot Sample(string label)
    {
        var now = DateTime.Now;
        var elapsed = lastAt == DateTime.MinValue ? 0 : (now - lastAt).TotalSeconds;

        // whole machine CPU
        double cpu = 0;
        if (Native.GetSystemTimes(out var idle, out var kernel, out var user))
        {
            var di = idle - lastIdle; var dk = kernel - lastKernel; var du = user - lastUser;
            var total = dk + du; // kernel time includes idle
            if (lastAt != DateTime.MinValue && total > 0) cpu = Math.Clamp((total - di) * 100.0 / total, 0, 100);
            lastIdle = idle; lastKernel = kernel; lastUser = user;
        }

        // processes grouped by session
        var bySession = new Dictionary<int, List<ProcUsage>>();
        var seen = new Dictionary<int, (DateTime, TimeSpan)>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    var sid = p.SessionId;
                    if (sid == 0) continue; // services
                    var start = p.StartTime;
                    var t = p.TotalProcessorTime;
                    seen[p.Id] = (start, t);
                    double pc = 0;
                    if (elapsed > 0 && lastProc.TryGetValue(p.Id, out var prev) && prev.Start == start)
                        pc = Math.Max(0, (t - prev.Cpu).TotalSeconds / (elapsed * cores) * 100);
                    if (!bySession.TryGetValue(sid, out var list)) bySession[sid] = list = new();
                    list.Add(new ProcUsage(p.ProcessName, pc, p.WorkingSet64 / 1048576.0));
                }
                catch { /* exited or access denied */ }
            }
        }
        lastProc = seen;
        lastAt = now;

        var users = new List<UserNow>();
        foreach (var s in Native.Sessions())
        {
            var procs = bySession.GetValueOrDefault(s.Id) ?? new();
            var idleMin = s.State == Native.ConnectState.Disconnected
                ? (s.DisconnectTime is { } d ? (now - d).TotalMinutes : 0)
                : (s.LastInput is { } li ? Math.Max(0, (now - li).TotalMinutes) : 0);
            var top = procs
                .GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .Select(g => new ProcUsage(g.Key, Math.Round(g.Sum(x => x.Cpu), 1), Math.Round(g.Sum(x => x.MemMb))))
                .OrderByDescending(x => x.Cpu).ThenByDescending(x => x.MemMb).Take(6).ToList();
            users.Add(new UserNow(
                s.User, s.Domain, s.Id, s.State switch
                {
                    Native.ConnectState.Active => "Active",
                    Native.ConnectState.Disconnected => "Disconnected",
                    _ => s.State.ToString(),
                },
                s.Client, s.LogonTime, Math.Round(idleMin, 1),
                Math.Round(procs.Sum(x => x.Cpu), 1), Math.Round(procs.Sum(x => x.MemMb)), procs.Count, top,
                Math.Round(procs.Where(x => Browsers.Contains(x.Name)).Sum(x => x.MemMb))));
        }

        var mem = Native.Memory();
        var totalGb = mem.TotalPhys / 1073741824.0;
        var usedGb = (mem.TotalPhys - mem.AvailPhys) / 1073741824.0;
        var uptime = Environment.TickCount64 / 1000;

        var disks = DriveInfo.GetDrives()
            .Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
            .Select(d => new DiskNow(d.Name.TrimEnd('\\'), SafeLabel(d), Math.Round(d.TotalSize / 1073741824.0, 1),
                Math.Round(d.AvailableFreeSpace / 1073741824.0, 1),
                Math.Round((d.TotalSize - d.TotalFreeSpace) * 100.0 / Math.Max(1, d.TotalSize), 1)))
            .ToList();

        var server = new ServerNow(
            Environment.MachineName, label, os, cores, Math.Round(cpu, 1),
            Math.Round(Math.Min(cpu, users.Sum(u => u.Cpu)), 1),
            Math.Round(totalGb, 1), Math.Round(usedGb, 1), Math.Round(usedGb * 100 / Math.Max(0.1, totalGb), 1),
            uptime, now.AddSeconds(-uptime), disks, Ips());
        return new Snapshot(now, server, users.OrderByDescending(u => u.Cpu).ToList());
    }

    static string SafeLabel(DriveInfo d) { try { return d.VolumeLabel; } catch { return ""; } }

    static List<string> Ips()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                .Select(a => a.Address.ToString()).Distinct().ToList();
        }
        catch { return new(); }
    }

    static string ReadOs()
    {
        using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        var name = k?.GetValue("ProductName") as string ?? "Windows";
        var build = k?.GetValue("CurrentBuild") as string;
        return build is null ? name : $"{name} (build {build})";
    }
}
