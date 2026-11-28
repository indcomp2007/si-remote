using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SIRemote.Monitor;

/// <summary>
/// What SI Remote itself costs this server: the usage monitor (this process), the link service (SIRemoteLink.exe) and the tunnel program
/// (middleman.exe). CPU is a percentage of ONE core averaged since the previous sample; memory is the working set in MB.
/// The processes are kept between samples, so a sample costs a few system calls and no full process listing while they keep running.
/// </summary>
internal sealed class OwnUse : IDisposable
{
    sealed class Part
    {
        public Part(string image) { Image = image; }
        public string Image { get; }                                    // process name without ".exe"
        public List<Process> Processes { get; } = new();
        public Dictionary<int, TimeSpan> LastCpu { get; } = new();      // by process id
    }

    readonly Process self = Process.GetCurrentProcess();
    readonly Part link = new(Path.GetFileNameWithoutExtension(LinkInstaller.HostPath));   // SIRemoteLink
    readonly Part tunnel = new(Path.GetFileNameWithoutExtension(Env.TunnelFile));          // middleman
    TimeSpan selfCpu;
    long lastTicks;
    string? lastProblem;

    /// <summary>Measures again. Returns the "own" object of /api/live and the heartbeat, or null on the first call (there is nothing to compare with yet).</summary>
    public object? Sample()
    {
        var now = Stopwatch.GetTimestamp();
        var seconds = lastTicks == 0 ? 0.0 : (now - lastTicks) / (double)Stopwatch.Frequency;
        lastTicks = now;

        var (monitorCpu, monitorMb) = MeasureSelf(seconds);
        var (linkCpu, linkMb) = Measure(link, seconds);
        var (tunnelCpu, tunnelMb) = Measure(tunnel, seconds);
        if (seconds <= 0) return null;

        var totalMb = monitorMb + linkMb + tunnelMb;
        double serverMb = 0;
        try { serverMb = Native.Memory().TotalPhys / 1048576.0; }
        catch (Exception e) { Problem($"server memory could not be read: {e.Message}"); }
        return new
        {
            monitor = new { cpu = Math.Round(monitorCpu, 1), memMb = Math.Round(monitorMb) },
            link = new { cpu = Math.Round(linkCpu, 1), memMb = Math.Round(linkMb) },
            tunnel = new { cpu = Math.Round(tunnelCpu, 1), memMb = Math.Round(tunnelMb) },
            totalCpu = Math.Round(monitorCpu + linkCpu + tunnelCpu, 1),
            totalMemMb = Math.Round(totalMb),
            memPct = serverMb > 0 ? Math.Round(totalMb * 100 / serverMb, 1) : 0.0,
        };
    }

    (double Cpu, double MemMb) MeasureSelf(double seconds)
    {
        try
        {
            var used = self.TotalProcessorTime;
            var pct = seconds > 0 && used >= selfCpu ? (used - selfCpu).TotalSeconds / seconds * 100 : 0;
            selfCpu = used;
            return (pct, Environment.WorkingSet / 1048576.0);
        }
        catch (Exception e)
        {
            Problem($"own use of the usage monitor could not be measured: {e.Message}");
            return (0, 0);
        }
    }

    (double Cpu, double MemMb) Measure(Part part, double seconds)
    {
        Find(part);
        double cpu = 0, mb = 0;
        foreach (var p in part.Processes)
        {
            try
            {
                var used = p.TotalProcessorTime;
                if (seconds > 0 && part.LastCpu.TryGetValue(p.Id, out var before) && used >= before)
                    cpu += (used - before).TotalSeconds / seconds * 100;
                part.LastCpu[p.Id] = used;
                mb += WorkingSetMb(p);
            }
            catch (Exception) { /* it ended between two checks; the next sample finds the new one */ }
        }
        return (cpu, mb);
    }

    /// <summary>Keeps the processes found last time while they all run; otherwise looks for them again by name.</summary>
    void Find(Part part)
    {
        var running = part.Processes.Count > 0;
        foreach (var p in part.Processes)
        {
            try
            {
                if (p.HasExited) { running = false; break; }
            }
            catch (Exception) { running = false; break; }
        }
        if (running) return;

        foreach (var p in part.Processes) p.Dispose();
        part.Processes.Clear();
        try { part.Processes.AddRange(Process.GetProcessesByName(part.Image)); }
        catch (Exception e) { Problem($"{part.Image} could not be found: {e.Message}"); }
        var ids = part.Processes.Select(p => p.Id).ToHashSet();
        foreach (var id in part.LastCpu.Keys.Where(k => !ids.Contains(k)).ToList()) part.LastCpu.Remove(id);
    }

    static double WorkingSetMb(Process p)
    {
        try
        {
            if (K32GetProcessMemoryInfo(p.Handle, out var counters, Marshal.SizeOf<ProcessMemoryCounters>()))
                return counters.WorkingSetSize.ToUInt64() / 1048576.0;
        }
        catch (Exception) { /* use the slower way below */ }
        p.Refresh();
        return p.WorkingSet64 / 1048576.0;
    }

    void Problem(string message)
    {
        if (message == lastProblem) return;
        lastProblem = message;
        Log.Write(message);
    }

    public void Dispose()
    {
        self.Dispose();
        foreach (var p in link.Processes.Concat(tunnel.Processes)) p.Dispose();
        link.Processes.Clear();
        tunnel.Processes.Clear();
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ProcessMemoryCounters
    {
        public int Cb;
        public int PageFaultCount;
        public UIntPtr PeakWorkingSetSize;
        public UIntPtr WorkingSetSize;
        public UIntPtr QuotaPeakPagedPoolUsage;
        public UIntPtr QuotaPagedPoolUsage;
        public UIntPtr QuotaPeakNonPagedPoolUsage;
        public UIntPtr QuotaNonPagedPoolUsage;
        public UIntPtr PagefileUsage;
        public UIntPtr PeakPagefileUsage;
    }

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    static extern bool K32GetProcessMemoryInfo(IntPtr process, out ProcessMemoryCounters counters, int size);
}
