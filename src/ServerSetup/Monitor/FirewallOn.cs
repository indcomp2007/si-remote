using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using Microsoft.Win32;

namespace SIRemote.Monitor;

/// <summary>4.13: one port a program listens on, for the "Turn on Windows Firewall" plan.</summary>
internal sealed record FwPort(string Proto, int Port, string Program, bool Keep, bool LanOnly, string Note);

/// <summary>4.13: the safety net after SI Remote switched Windows Firewall on (harden\firewall-on.json).</summary>
internal sealed class FwOnState
{
    public string At { get; set; } = "";
    public string Until { get; set; } = "";
    public string By { get; set; } = "";
    public Dictionary<string, bool> Before { get; set; } = new();   // profile name → was on
    public bool Done { get; set; }
    public string Result { get; set; } = "";
}

/// <summary>
/// 4.13 (owner, 12 Dec 2026): "can't we enable firewall … make an option of enabling there; for disabling let the admin handle that manually".
/// The main administrator can switch Windows Firewall ON for the profiles in use (never off). Switching it on means "block inbound unless allowed",
/// so first allow rules are written for: Remote Desktop (the real port, TCP and UDP), every port a program listens on that the admin keeps open
/// (default: all of them except the Windows ports 135/139/445 and dynamic RPC ports), and everything from inside the office network (10/8, 172.16/12,
/// 192.168/16, so the office works as before; SI Remote's own block rules still win). Safety net: unless the admin presses "Keep firewall on" or
/// someone signs in over Remote Desktop within 10 minutes, the profiles go back to how they were and the admins are e-mailed. Group Policy that sets
/// the firewall state is reported, not fought. Monitor process; never throws.
/// </summary>
internal static class FirewallOn
{
    const string FileName = "firewall-on.json";
    const string KeptPrefix = "SI Remote - kept open";
    const string OfficeRule = "SI Remote - office network (allowed)";
    static readonly TimeSpan Window = TimeSpan.FromMinutes(10);
    static readonly (int Bit, string Name, string Key)[] Profiles = { (1, "domain", "DomainProfile"), (2, "private", "PrivateProfile"), (4, "public", "PublicProfile") };
    static readonly HashSet<int> WindowsOnly = new() { 135, 137, 138, 139, 445, 5355 };
    static readonly object Gate = new();

    static dynamic? Policy()
    {
        var t = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
        return t is null ? null : Activator.CreateInstance(t);
    }

    static bool? Enabled(dynamic pol, int bit)
    {
        try { var v = ((object)pol).GetType().InvokeMember("FirewallEnabled", System.Reflection.BindingFlags.GetProperty, null, (object)pol, new object[] { bit }); return v is bool b ? b : null; }
        catch (Exception) { return null; }
    }

    static void SetEnabled(dynamic pol, int bit, bool on) =>
        ((object)pol).GetType().InvokeMember("FirewallEnabled", System.Reflection.BindingFlags.SetProperty, null, (object)pol, new object[] { bit, on });

    /// <summary>"on" / "off" set by Group Policy for this profile, or null when the policy does not set it.</summary>
    static string? Forced(string key)
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Policies\Microsoft\WindowsFirewall\{key}");
            return k?.GetValue("EnableFirewall") is int v ? (v != 0 ? "on" : "off") : null;
        }
        catch (Exception) { return null; }
    }

    /// <summary>For the Security tab and the report: each profile (in use, on, forced by policy), whether any profile in use is off, the pending safety net.</summary>
    public static object Status()
    {
        try
        {
            var pol = Policy();
            if (pol is null) return new { known = false };
            int types = pol.CurrentProfileTypes;
            var list = Profiles.Select(p => new { name = p.Name, inUse = (types & p.Bit) != 0, on = Enabled(pol, p.Bit), forced = Forced(p.Key) }).ToList();
            FwOnState? st;
            lock (Gate) st = Load();
            var pending = st is { Done: false } ? new { at = st.At, until = st.Until, by = st.By } : null;
            return new { known = true, off = list.Any(p => p.inUse && p.on == false), profiles = list, pending, last = st is { Done: true } ? st.Result : null };
        }
        catch (Exception e) { return new { known = false, error = e.GetType().Name }; }
    }

    /// <summary>True when Windows Firewall is off for a profile in use (for the heartbeat: the console marks the server); null = unknown.</summary>
    public static bool? OffNow()
    {
        try
        {
            var pol = Policy();
            if (pol is null) return null;
            int types = pol.CurrentProfileTypes;
            return Profiles.Any(p => (types & p.Bit) != 0 && Enabled(pol, p.Bit) == false);
        }
        catch (Exception) { return null; }
    }

    /// <summary>The ports programs listen on (not only on this computer itself), with the default choice for each.</summary>
    public static List<FwPort> Plan()
    {
        var rdp = Firewall.RdpPort();
        var seen = new HashSet<string>();
        var list = new List<FwPort>();
        foreach (var proto in new[] { "TCP", "UDP" })
        {
            var (_, output) = Run("netstat.exe", $"-ano -p {proto}");
            foreach (var raw in output.Split('\n'))
            {
                var c = raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (c.Length < 4 || !c[0].Equals(proto, StringComparison.OrdinalIgnoreCase)) continue;
                if (proto == "TCP" && (c.Length < 5 || !c[3].Equals("LISTENING", StringComparison.OrdinalIgnoreCase))) continue;
                var local = c[1];
                var colon = local.LastIndexOf(':');
                if (colon <= 0 || !int.TryParse(local[(colon + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var port)) continue;
                var host = local[..colon].Trim('[', ']');
                if (host.StartsWith("127.", StringComparison.Ordinal) || host == "::1") continue;   // this computer only
                if (proto == "UDP" && port >= 49152 && port != rdp) continue;                       // client sockets, not services
                if (!seen.Add(proto + ":" + port)) continue;
                var pid = int.TryParse(c[^1], out var p) ? p : 0;
                var program = ProgramOf(pid);
                var windowsOnly = WindowsOnly.Contains(port);
                var dynamicRpc = port >= 49152 && port != rdp;
                var keep = port == rdp || (!windowsOnly && !dynamicRpc);
                var note = port == rdp ? "Remote Desktop (always kept open)"
                    : windowsOnly ? "Windows file sharing / RPC: from the office network only"
                    : dynamicRpc ? "a Windows internal port: from the office network only, unless you tick it"
                    : "";
                list.Add(new FwPort(proto, port, program, keep, windowsOnly || dynamicRpc, note));
            }
        }
        if (!list.Any(x => x.Port == rdp && x.Proto == "TCP")) list.Insert(0, new FwPort("TCP", rdp, "Remote Desktop", true, false, "Remote Desktop (always kept open)"));
        return list.OrderBy(x => x.Port).ThenBy(x => x.Proto).ToList();
    }

    static string ProgramOf(int pid)
    {
        if (pid == 4) return "System (Windows)";
        if (pid <= 0) return "";
        try { using var pr = Process.GetProcessById(pid); return pr.ProcessName + ".exe"; }
        catch (Exception) { return ""; }
    }

    /// <summary>
    /// Writes the allow rules, switches the profiles in use on, starts the 10-minute safety net. <paramref name="keep"/>: "TCP:1433"-style ports to keep open
    /// from everywhere (null = the defaults of <see cref="Plan"/>). Returns the sentence for the admin.
    /// </summary>
    public static (bool Ok, string Message) TurnOn(MonitorContext ctx, List<string>? keep, string who)
    {
        lock (Gate)
        {
            var pol = Policy();
            if (pol is null) return (false, "Windows Firewall cannot be reached on this server.");
            int types = pol.CurrentProfileTypes;
            var inUse = Profiles.Where(p => (types & p.Bit) != 0).ToList();
            var off = inUse.Where(p => Enabled(pol, p.Bit) == false).ToList();
            if (off.Count == 0) return (true, "Windows Firewall is already on.");
            var forcedOff = off.Where(p => Forced(p.Key) == "off").Select(p => p.Name).ToList();
            if (forcedOff.Count > 0)
                return (false, $"Group Policy keeps Windows Firewall off for the {string.Join(" and ", forcedOff)} profile, so SI Remote cannot turn it on. Change the policy (Computer Configuration → Windows Settings → Security Settings → Windows Defender Firewall).");

            // 1. allow rules first, so nothing that works now is cut off when the firewall starts blocking
            var rdp = Firewall.RdpPort();
            var plan = Plan();
            var wanted = keep is null
                ? plan.Where(x => x.Keep).ToList()
                : plan.Where(x => x.Port == rdp || keep.Contains($"{x.Proto}:{x.Port}", StringComparer.OrdinalIgnoreCase)).ToList();
            var errors = new List<string>();
            foreach (var proto in new[] { "TCP", "UDP" })
                AllowRule($"{KeptPrefix} (Remote Desktop {rdp})", proto, rdp, null, errors);
            foreach (var x in wanted.Where(x => x.Port != rdp))
                AllowRule($"{KeptPrefix} (port {x.Port}{(x.Program.Length > 0 ? ", " + x.Program : "")})", x.Proto, x.Port, null, errors);
            Run(Proc.Netsh, $"advfirewall firewall delete rule name=\"{OfficeRule}\"");
            var office = Run(Proc.Netsh, $"advfirewall firewall add rule name=\"{OfficeRule}\" dir=in action=allow profile=any remoteip=10.0.0.0/8,172.16.0.0/12,192.168.0.0/16,169.254.0.0/16");
            if (office.Code != 0) errors.Add("office network: " + Short(office.Output));
            if (errors.Count > 0) return (false, "The firewall was NOT turned on, because these allow rules could not be written: " + string.Join("; ", errors.Take(3)));

            // 2. on, for the profiles in use
            var before = new Dictionary<string, bool>();
            foreach (var p in inUse) { bool? was = Enabled(pol, p.Bit); before[p.Name] = was ?? false; }
            try { foreach (var p in off) SetEnabled(pol, p.Bit, true); }
            catch (Exception e) { return (false, "Windows Firewall could not be turned on: " + e.Message); }
            var still = inUse.Where(p => Enabled(pol, p.Bit) == false).Select(p => p.Name).ToList();
            if (still.Count > 0) return (false, $"Windows did not turn the firewall on for the {string.Join(" and ", still)} profile (another security product may manage it).");

            var now = DateTimeOffset.Now;
            Save(new FwOnState { At = now.ToString("o"), Until = now.Add(Window).ToString("o"), By = Offenders.Clean(who, 80), Before = before });
            Firewall.ForceRewriteBlocked();
            Firewall.ForgetOffState();
            var opened = string.Join(", ", wanted.Select(x => $"{x.Port}/{x.Proto.ToLowerInvariant()}").Distinct().Take(30));
            var text = $"{who} turned Windows Firewall ON ({string.Join(", ", off.Select(p => p.Name))} profile). Kept open from everywhere: {opened}; everything from the office network. "
                + "Unless someone confirms (Keep firewall on) or signs in over Remote Desktop within 10 minutes, it switches back by itself.";
            ctx.Enforcer.Event(who, "Windows Firewall", "Turned on", text);
            ctx.Alerts.Raise("firewall", text, TimeSpan.FromMinutes(1));
            Log.Write("firewall: " + text);
            return (true, "Windows Firewall is on. Check that you can still connect, then press Keep firewall on within 10 minutes; otherwise it switches back by itself.");
        }
    }

    /// <summary>The admin confirms: the firewall stays on.</summary>
    public static (bool Ok, string Message) Keep(MonitorContext ctx, string who)
    {
        lock (Gate)
        {
            var st = Load();
            if (st is null || st.Done) return (true, "Nothing to confirm.");
            st.Done = true;
            st.Result = $"Kept on by {who} at {DateTime.Now:HH:mm}.";
            Save(st);
        }
        ctx.Enforcer.Event(who, "Windows Firewall", "Kept on", "Windows Firewall stays on.");
        return (true, "Windows Firewall stays on.");
    }

    /// <summary>Every 30 seconds (BruteGuard's loop): confirms the safety net when someone signed in over Remote Desktop, or switches back when the time is up.</summary>
    public static void Tick(MonitorContext ctx)
    {
        try
        {
            FwOnState? st;
            lock (Gate) st = Load();
            if (st is null || st.Done) return;
            if (!DateTimeOffset.TryParse(st.At, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)) return;
            if (RemoteSignInSince(at))
            {
                lock (Gate) { st.Done = true; st.Result = $"Kept on: someone signed in over Remote Desktop after it was turned on ({DateTime.Now:HH:mm})."; Save(st); }
                ctx.Enforcer.Event("SI Remote", "Windows Firewall", "Kept on", st.Result);
                Log.Write("firewall: " + st.Result);
                return;
            }
            if (!DateTimeOffset.TryParse(st.Until, CultureInfo.InvariantCulture, DateTimeStyles.None, out var until) || DateTimeOffset.Now < until) return;
            // time is up and nobody confirmed: back to how it was
            var pol = Policy();
            if (pol is not null)
                foreach (var p in Profiles)
                    if (st.Before.TryGetValue(p.Name, out var was) && !was)
                        try { SetEnabled(pol, p.Bit, false); } catch (Exception) { /* reported below */ }
            Firewall.ForgetOffState();
            var text = $"Windows Firewall was switched back OFF: nobody confirmed within 10 minutes after {st.By} turned it on and nobody signed in over Remote Desktop. Check why, then turn it on again from Security in SI Remote.";
            lock (Gate) { st.Done = true; st.Result = text; Save(st); }
            ctx.Enforcer.Event("SI Remote", "Windows Firewall", "Switched back", text);
            ctx.Alerts.Raise("firewall", text, TimeSpan.FromMinutes(1));
            Log.Write("firewall: " + text);
        }
        catch (Exception e) { Log.Write($"firewall: the safety net check failed ({e.GetType().Name})"); }
    }

    static bool RemoteSignInSince(DateTimeOffset at)
    {
        try
        {
            var from = at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'.000Z'", CultureInfo.InvariantCulture);
            var q = new EventLogQuery("Security", PathType.LogName,
                $"*[System[EventID=4624 and TimeCreated[@SystemTime>='{from}']] and EventData[Data[@Name='LogonType']='10']]");
            using var reader = new EventLogReader(q);
            using var r = reader.ReadEvent();
            return r is not null;
        }
        catch (Exception) { return false; }
    }

    static void AllowRule(string name, string proto, int port, string? remote, List<string> errors)
    {
        Run(Proc.Netsh, $"advfirewall firewall delete rule name=\"{name}\" protocol={proto} localport={port}");
        var r = Run(Proc.Netsh, $"advfirewall firewall add rule name=\"{name}\" dir=in action=allow profile=any protocol={proto} localport={port}" + (remote is null ? "" : $" remoteip={remote}"));
        if (r.Code != 0) errors.Add($"{port}/{proto}: {Short(r.Output)}");
    }

    static string Short(string s) => s.Length <= 120 ? s.Trim() : s[..120].Trim() + "…";

    static (int Code, string Output) Run(string file, string args)
    {
        try
        {
            var psi = new ProcessStartInfo(file, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using var pr = Process.Start(psi);
            if (pr is null) return (-1, "did not start");
            var o = pr.StandardOutput.ReadToEndAsync();
            var e = pr.StandardError.ReadToEndAsync();
            if (!pr.WaitForExit(30_000)) { try { pr.Kill(true); } catch { } return (-1, "did not finish"); }
            return (pr.ExitCode, (o.Result + e.Result).Trim());
        }
        catch (Exception e) { return (-1, e.Message); }
    }

    static FwOnState? Load()
    {
        try { return HardenStore.ReadJson<FwOnState>(FileName); } catch (Exception) { return null; }
    }

    static void Save(FwOnState st)
    {
        try { HardenStore.WriteJson(FileName, st); } catch (Exception e) { Log.Write($"firewall: the safety net could not be saved ({e.GetType().Name})"); }
    }
}
