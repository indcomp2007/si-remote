using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Microsoft.Win32;

namespace SIRemote.Monitor;

/// <summary>
/// Windows Firewall rules for the Remote Desktop port.
/// "SI Remote - public RDP" keeps the port closed, or open only to listed addresses: it blocks every address except the allowed ones
/// and this computer itself (the SI Remote link connects from here). "SI Remote - blocked addresses" blocks single outside addresses
/// (repeat offenders, and addresses an admin blocked).
/// Every change runs under one gate, so two parts of the monitor never mix their netsh commands. While the gate is held, the only other
/// lock taken is SecurityManager's, briefly, through <see cref="Effective"/>; code that holds a lock of its own never calls in here.
/// netsh only ever gets rule names written here, numbers, and addresses this class has parsed itself.
/// </summary>
internal static class Firewall
{
    public const string RuleName = "SI Remote - public RDP";
    public const string BlockedRuleName = "SI Remote - blocked addresses";
    /// <summary>2.0: allows the direct link's port (TCP) for the link service. Remote Desktop's own port is never opened by this rule.</summary>
    public const string LinkRuleName = "SI Remote Link";
    /// <summary>4.9: blocks every address outside India (and outside the allowed lists) at the Remote Desktop port. Several rules of this one name.</summary>
    public const string ForeignRuleName = "SI Remote - outside India";
    public const string LanRuleName = "SI Remote - office PCs blocked";
    public const string OtherRuleName = "SI Remote - blocked on other servers";   // 4.13: attackers another server of the account blocked (every port), own list and cap   // 4.10: addresses inside the network blocked after 5 failed sign-ins (every port)
    public const int MaxBlocked = 10000;  // 4.9: was 400 (blocks are permanent now); written in several rules of the same name. 4.15: was 3,000 (TSTALLY filled it)
    const int RangesPerRule = 400;        // keeps one netsh command line far below Windows' 32,767 characters
    static string LegacyName(int port, string proto) => $"SI Remote - block public RDP {port} {proto}"; // made by Server Setup's "Block public RDP port"
    static readonly string[] Protocols = { "TCP", "UDP" };
    static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(2);
    const uint LoopStart = 0x7F000000u, LoopEnd = 0x7FFFFFFFu;   // 127.0.0.0/8, this computer
    const string NotApplied = "Not applied: ";
    const string RemovalText = "SI Remote is being removed from this server, so it does not change the firewall.";
    const string MarkerKey = @"SOFTWARE\SIRemoteServer";        // only administrators and SYSTEM can write here
    const string MarkerValue = "FirewallRemovedAt";

    static readonly object gate = new();
    // Everything below is changed only while holding the gate.
    static string? appliedSignature;            // the port rule in effect: mode|port|ranges (null = not known to be in effect)
    static string appliedText = "";             // LastResult of that rule
    static string? failedSignature;             // the last port rule netsh would not take; retried every 2 minutes at most
    static DateTime failedAt = DateTime.MinValue;
    static List<(uint Start, uint End)>? currentAllowed;   // who can reach the port now; null = everyone
    static bool currentKnown;                   // false until the state found after a start has been read
    static bool anyApplied;                     // false until the first apply after a start
    static List<string>? desiredBlocked;        // the blocked list SecurityManager asked for (null = not yet: that rule is left alone)
    static string? appliedBlocked, failedBlocked;
    static DateTime failedBlockedAt = DateTime.MinValue;
    static volatile string currentMode = "", wantedMode = "";
    static volatile bool upToDate = true;
    static string? appliedLink, failedLink;     // 2.0: signature of the direct-link rule in effect, and of the one netsh would not take
    static DateTime failedLinkAt = DateTime.MinValue, linkCheckedAt = DateTime.MinValue;
    static string? appliedForeign, failedForeign;   // 4.9: signature of the India-only rules in effect ("" = none; null = not known yet, so the first pass deletes any old ones), and of the ones netsh would not take
    static DateTime failedForeignAt = DateTime.MinValue;

    /// <summary>
    /// Set by SecurityManager: turns the stored port rule into the one to apply now (a closing that waits for confirmation, emergency access).
    /// <see cref="Apply"/> applies its result, so the 10-minute re-apply in Enforcer.Tick keeps those in place.
    /// </summary>
    public static Func<RdpPortPolicy, RdpPortPolicy>? Effective { get; set; }

    /// <summary>Set by SecurityManager from its link checks: true while the link service runs but has no live connection. Closing is refused then too.</summary>
    public static volatile bool LinkNotReady;

    public static string LastResult { get; private set; } = "";
    public static string BlockedResult { get; private set; } = "";

    /// <summary>open | allowlist | closed: what is in effect now as far as this monitor knows ("" until the first apply after a start).</summary>
    public static string CurrentMode => currentMode;

    /// <summary>False while the port rule asked for last is not in effect (refused because the link is down, or the firewall did not take it).</summary>
    public static bool UpToDate => upToDate;

    /// <summary>True when Server Setup's "Block public RDP port" rule exists on this server.</summary>
    public static bool LegacyBlockExists()
    {
        try { return Run($"advfirewall firewall show rule name=\"{LegacyName(RdpPort(), "TCP")}\"").Code == 0; }
        catch { return false; }
    }

    public static int RdpPort()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Terminal Server\WinStations\RDP-Tcp");
            return k?.GetValue("PortNumber") is int p && p is > 0 and < 65536 ? p : 3389;
        }
        catch { return 3389; }
    }

    // ───────── applying ─────────

    /// <summary>
    /// Applies the rules if they changed (called by Enforcer.Tick every 10 minutes and after every rules change, and by SecurityManager).
    /// Returns a message for the log of rule actions, or null when there is nothing new to say.
    /// </summary>
    public static (bool Ok, string Message)? Apply(RdpPortPolicy p)
    {
        lock (gate)
        {
            if (RemovalUnderway()) return null;
            var main = MainLocked(p, false);
            var blocked = BlockedLocked();
            if (!main.Report && !blocked.Report) return null;
            if (!blocked.Report) return (main.Ok, main.Message);
            if (!main.Report) return (blocked.Ok, blocked.Message);
            return (main.Ok && blocked.Ok, main.Message + " " + blocked.Message);
        }
    }

    /// <summary>
    /// For an admin's action: applies the port rule now (also retrying a recent failure). Ok = the rule asked for is in effect;
    /// Changed = something happened that belongs in the log of rule actions.
    /// </summary>
    public static (bool Ok, bool Changed, string Message) ApplyNow(RdpPortPolicy p)
    {
        lock (gate)
        {
            if (RemovalUnderway()) return (false, false, RemovalText);
            var main = MainLocked(p, true);
            BlockedLocked();
            return (main.Ok, main.Report, main.Message);
        }
    }

    /// <summary>
    /// Sets the addresses of the rule "SI Remote - blocked addresses" (inbound, the Remote Desktop port, TCP and UDP) and writes it when the list changed.
    /// Only single outside IPv4 addresses are taken, at most 400; an empty list deletes the rule.
    /// </summary>
    public static (bool Ok, string Message) ApplyBlocked(IReadOnlyCollection<string> addresses)
    {
        var seen = new HashSet<uint>();
        var numbers = new List<uint>();
        foreach (var a in addresses)
            if (TryParseAddress(a, out var v) && IsPublic(v) && seen.Add(v)) numbers.Add(v);
        var list = numbers.Take(MaxBlocked).OrderBy(x => x).Select(FormatV4).ToList();   // the caller lists the most important first
        lock (gate)
        {
            if (RemovalUnderway()) return (false, RemovalText);
            desiredBlocked = list;
            var r = BlockedLocked();
            return (r.Ok, r.Message);
        }
    }

    /// <summary>
    /// True when the port rule asked for last is really in effect: nothing is needed while the port is open; otherwise the rule
    /// "SI Remote - public RDP" exists and is enabled. When netsh's answer cannot be read (another language), it is assumed to be in effect.
    /// </summary>
    public static bool RuleInEffect()
    {
        lock (gate)
        {
            if (wantedMode is "" or "open" || RemovalUnderway()) return true;   // nothing of ours should be there
            if (!upToDate) return false;
            var s = StatusOf(RuleName);
            if (s == RuleShape.Unknown)
            {
                Log.Write("could not read whether the Remote Desktop rule is enabled; assuming it is");
                return true;
            }
            return s == RuleShape.On;
        }
    }

    /// <summary>The port rule was found removed or switched off: the port is open now. Writes it again (closing still needs the link).</summary>
    public static (bool Ok, string Message) Repair(RdpPortPolicy p)
    {
        lock (gate)
        {
            if (RemovalUnderway()) return (false, RemovalText);
            appliedSignature = null;
            failedSignature = null;
            currentAllowed = null;
            currentKnown = true;
            currentMode = "open";
            var r = MainLocked(p, true);
            return (r.Ok, r.Message);
        }
    }

    /// <summary>Writes the blocked-addresses rule again when addresses should be blocked but the rule is gone or switched off. True when it had to.</summary>
    public static bool RepairBlocked()
    {
        lock (gate)
        {
            if (RemovalUnderway() || desiredBlocked is null || desiredBlocked.Count == 0 || appliedBlocked is null) return false;
            var s = StatusOf(BlockedRuleName);
            if (s is RuleShape.On or RuleShape.Unknown) return false;
            appliedBlocked = null;
            failedBlocked = null;
            BlockedLocked();
            return true;
        }
    }

    /// <summary>
    /// Part of the test before closing: the firewall tool is there, Windows Firewall answers and is on, and SI Remote's rule can be read
    /// (that is all emergency access needs: it works through the usage monitor, not through the link).
    /// Step = the line for the list of checks; Reason = the end of "Remote Desktop was left open because …".
    /// </summary>
    public static (bool Ok, string Step, string Reason) CheckReady()
    {
        try
        {
            if (!File.Exists(Proc.Netsh))
                return (false, "The firewall tool of Windows is missing on this server", "the firewall tool of Windows is missing on this server");
            var (code, output) = Run("advfirewall show currentprofile state");
            if (code != 0)
                return (false, "Windows Firewall does not answer", "Windows Firewall does not answer on this server");
            if (TurnedOff(output))
                return (false, "Windows Firewall is turned off", "Windows Firewall is turned off on this server, so closing the port would have no effect");
            var (show, _) = Run($"advfirewall firewall show rule name=\"{RuleName}\"");   // 0: the rule is there, 1: not there yet; both mean it can be written
            if (show is not (0 or 1))
                return (false, "The firewall rule of SI Remote could not be read", "the firewall rule of SI Remote could not be read");
            return (true, "Emergency access is ready. It works without the link.", "");
        }
        catch (Exception e)
        {
            Log.Write($"firewall check failed: {e.Message}");
            return (false, "The firewall could not be checked", "the firewall could not be checked");
        }
    }

    /// <summary>
    /// Deletes every firewall rule SI Remote made (used when SI Remote is removed from the server). For 30 minutes afterwards no SI Remote
    /// monitor adds a rule again, so a monitor that still runs during the removal cannot close the port behind it.
    /// </summary>
    public static void RemoveAll()
    {
        try
        {
            using var k = Registry.LocalMachine.CreateSubKey(MarkerKey);
            k.SetValue(MarkerValue, DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture));
        }
        catch (Exception e) { Log.Write($"could not note the removal of the firewall rules: {e.Message}"); }
        lock (gate)
        {
            var port = RdpPort();
            Run($"advfirewall firewall delete rule name=\"{RuleName}\"");
            Run($"advfirewall firewall delete rule name=\"{BlockedRuleName}\"");
            Run($"advfirewall firewall delete rule name=\"{LinkRuleName}\"");
            Run($"advfirewall firewall delete rule name=\"{ForeignRuleName}\"");
            Run($"advfirewall firewall delete rule name=\"{LanRuleName}\"");
            appliedLan = "";
            Run($"advfirewall firewall delete rule name=\"{OtherRuleName}\"");
            appliedOther = "";
            appliedForeign = "";
            appliedLink = null;
            failedLink = null;
            foreach (var p in port == 3389 ? new[] { 3389 } : new[] { port, 3389 })
                foreach (var proto in Protocols) Run($"advfirewall firewall delete rule name=\"{LegacyName(p, proto)}\"");
            appliedSignature = null;
            failedSignature = null;
            appliedBlocked = null;
            failedBlocked = null;
            desiredBlocked = null;
            currentAllowed = null;
            currentKnown = true;
            currentMode = "open";
            wantedMode = "";
            upToDate = true;
            LastResult = "SI Remote's firewall rules were removed.";
            BlockedResult = "";
        }
        Log.Write("every SI Remote firewall rule was removed");
    }

    /// <summary>
    /// 2.0: keeps the inbound rule "SI Remote Link" in step with the direct link. <paramref name="wanted"/> false removes it (tunnel mode).
    /// When the Security tab's "only allowed addresses" list is on, the rule is limited to those addresses; otherwise any address may reach the port.
    /// The Remote Desktop port is not touched. Cheap when nothing changed (checked again every 10 minutes). Returns the sentence for the log, or "" when nothing happened.
    /// </summary>
    public static (bool Ok, string Message) ApplyLink(bool wanted, int port, RdpPortPolicy p, string program)
    {
        lock (gate)
        {
            if (RemovalUnderway()) return (false, RemovalText);
            string? remote = null;
            if (wanted && p.Mode == "allowlist")
            {
                var ranges = new List<(uint Start, uint End)>();
                foreach (var a in p.AllowFrom ?? new List<string>())
                    if (ParseV4(a) is { } r) ranges.Add(r);
                if (ranges.Count > 0) remote = string.Join(",", Merge(ranges).Select(FormatRange));
            }
            var sig = wanted ? $"on|{port}|{remote ?? "any"}|{program}" : "off";
            var now = DateTime.Now;
            if (sig == appliedLink)
            {
                if (!wanted || now - linkCheckedAt < TimeSpan.FromMinutes(10)) return (true, "");
                linkCheckedAt = now;
                var shape = StatusOf(LinkRuleName);
                if (shape != RuleShape.Missing && shape != RuleShape.Off) return (true, "");
            }
            else if (sig == failedLink && now - failedLinkAt < RetryAfter) return (false, "");

            Run($"advfirewall firewall delete rule name=\"{LinkRuleName}\"");
            if (!wanted)
            {
                appliedLink = sig;
                failedLink = null;
                return (true, "The direct link's firewall rule was removed.");
            }
            var args = $"advfirewall firewall add rule name=\"{LinkRuleName}\" dir=in action=allow protocol=TCP localport={port} profile=any program=\"{program}\" enable=yes";
            if (remote is not null) args += $" remoteip={remote}";
            var (code, output) = Run(args);
            if (code != 0)
            {
                failedLink = sig;
                failedLinkAt = now;
                appliedLink = null;
                return (false, $"Could not open port {port} in the firewall: {Short(output, 200)}");
            }
            appliedLink = sig;
            failedLink = null;
            linkCheckedAt = now;
            return (true, remote is null ? $"Port {port} is open for the direct link." : $"Port {port} is open for the direct link, only to the allowed addresses.");
        }
    }

    // ───────── inside the gate ─────────

    static (bool Ok, bool Report, string Message) MainLocked(RdpPortPolicy p, bool now)
    {
        var port = RdpPort();
        var eff = EffectiveOf(p);
        var allowed = AllowedSet(eff);
        var mode = allowed is null ? "open" : eff.Mode;
        var sig = Signature(mode, port, allowed);
        wantedMode = mode;
        if (sig == appliedSignature)
        {
            upToDate = true;
            if (appliedText.Length > 0) LastResult = appliedText;   // e.g. after a refused change was taken back
            return (true, false, LastResult);
        }
        upToDate = false;
        if (!now && sig == failedSignature && DateTime.Now - failedAt < RetryAfter) return (false, false, LastResult);
        var first = !anyApplied;
        var before = LastResult;
        var (ok, message) = WriteMain(mode, eff, allowed, port, sig);
        anyApplied = true;
        upToDate = ok;
        // the first check after a start of a port that is open is not news (as in 1.5)
        var quietStart = first && allowed is null && ok;
        var report = !quietStart && (ok || message != before);
        return (ok, report, message);
    }

    static (bool Ok, string Message) WriteMain(string mode, RdpPortPolicy eff, List<(uint Start, uint End)>? allowed, int port, string sig)
    {
        LearnCurrent(allowed, mode);
        if (allowed is not null && Tightens(currentAllowed, allowed))
        {
            // Closing or narrowing the port is only safe while SI Remote's own link is up: it is then the way in.
            // Opening or widening (emergency access, the link watchdog, "Open it again") is always allowed.
            var link = LinkInstaller.TunnelState();
            string? refusal = link switch
            {
                "running" => LinkNotReady ? NotApplied + "the SI Remote link is not connected, so closing the port could lock everyone out." : null,
                "missing" => NotApplied + "the SI Remote link service is not installed.",
                _ => NotApplied + "the SI Remote link service is not running, so closing the port could lock everyone out.",
            };
            if (refusal is not null)
            {
                LastResult = refusal;
                return (false, refusal);
            }
        }

        Run($"advfirewall firewall delete rule name=\"{RuleName}\"");
        foreach (var proto in Protocols) Run($"advfirewall firewall delete rule name=\"{LegacyName(port, proto)}\"");
        if (allowed is null)
        {
            appliedSignature = sig;
            failedSignature = null;
            currentAllowed = null;
            currentMode = "open";
            LastResult = appliedText = $"Port {port} is open to the internet.";
            return (true, LastResult);
        }

        var remote = BlockList(allowed);
        foreach (var proto in Protocols)
        {
            var (code, output) = Run($"advfirewall firewall add rule name=\"{RuleName}\" dir=in action=block protocol={proto} localport={port} remoteip={remote}");
            if (code != 0)
            {
                // never leave half a rule behind: the port is open again, so everyone can still connect
                Run($"advfirewall firewall delete rule name=\"{RuleName}\"");
                appliedSignature = null;
                currentAllowed = null;
                currentMode = "open";
                failedSignature = sig;
                failedAt = DateTime.Now;
                LastResult = $"Could not add the firewall rule: {Short(output, 200)}";
                return (false, LastResult);
            }
        }
        appliedSignature = sig;
        failedSignature = null;
        currentAllowed = allowed;
        currentMode = mode;
        var shown = (eff.AllowFrom ?? new List<string>()).Where(a => ParseV4(a) is not null).ToList();
        LastResult = appliedText = mode == "allowlist" && shown.Count > 0
            ? $"Port {port} is open only to {string.Join(", ", shown)}."
            : $"Port {port} is closed to the internet. Only SI Remote can reach Remote Desktop.";
        return (true, LastResult);
    }

    /// <summary>After a start this monitor does not know which rule is in effect. A rule of ours that is there is taken to be the stored one.</summary>
    static void LearnCurrent(List<(uint Start, uint End)>? next, string mode)
    {
        if (currentKnown) return;
        currentKnown = true;
        if (next is null) { currentAllowed = null; return; }   // opening needs no knowledge
        var main = StatusOf(RuleName);
        if (main is RuleShape.On or RuleShape.Unknown)
        {
            currentAllowed = next;
            currentMode = mode;
            return;
        }
        if (Run($"advfirewall firewall show rule name=\"{LegacyName(RdpPort(), "TCP")}\"").Code == 0)
        {
            currentAllowed = new List<(uint Start, uint End)> { (LoopStart, LoopEnd) };   // Server Setup's old rule: closed
            currentMode = "closed";
            return;
        }
        currentAllowed = null;   // no rule of ours: the port is open now
        currentMode = "open";
    }

    static (bool Ok, bool Report, string Message) BlockedLocked()
    {
        if (desiredBlocked is null) return (true, false, BlockedResult);
        var port = RdpPort();
        var sig = $"{port}|{string.Join(",", desiredBlocked)}";
        if (sig == appliedBlocked) return (true, false, BlockedResult);
        if (sig == failedBlocked && DateTime.Now - failedBlockedAt < RetryAfter) return (false, false, BlockedResult);
        var before = BlockedResult;
        var (ok, message) = WriteBlocked(port, desiredBlocked, sig);
        return (ok, ok || message != before, message);
    }

    static (bool Ok, string Message) WriteBlocked(int port, List<string> list, string sig)
    {
        DeleteRule(BlockedRuleName);
        if (list.Count > 0)
        {
            var (code, output) = AddChunked(BlockedRuleName, port, list, everyPort: true);   // addresses written by FormatV4 from parsed numbers
            if (code != 0)
            {
                appliedBlocked = null;
                failedBlocked = sig;
                failedBlockedAt = DateTime.Now;
                BlockedResult = $"Could not block the addresses: {Short(output, 200)}";
                return (false, BlockedResult);
            }
        }
        appliedBlocked = sig;
        failedBlocked = null;
        BlockedResult = list.Count switch
        {
            0 => "No addresses are blocked.",
            1 => "1 address is blocked (every port).",
            _ => $"{list.Count} addresses are blocked (every port).",
        };
        return (true, BlockedResult);
    }

    /// <summary>4.9: "add rule" of one name, block, inbound, the given port, TCP and UDP, in pieces of <see cref="RangesPerRule"/> entries. The first failure is returned.</summary>
    static string? appliedLan;
    static string? appliedOther;   // 4.13: the "blocked on other servers" list in effect (null = rewrite at the next pass)

    /// <summary>
    /// 4.13: the rule "SI Remote - blocked on other servers": every inbound connection from attackers that another server of the account blocked. Its own rule
    /// and its own cap (<see cref="SharedBlocks.Max"/>), so shared blocks can never crowd out this server's own. Written only when the list changed.
    /// </summary>
    public static (bool Ok, string Message) ApplyOtherServers(IReadOnlyCollection<string> addresses)
    {
        var list = addresses.Where(a => TryParseAddress(a, out var v) && IsPublic(v)).Select(a => { TryParseAddress(a, out var v); return FormatV4(v); })
            .Distinct().OrderBy(x => x, StringComparer.Ordinal).Take(SharedBlocks.Max).ToList();
        var sig = string.Join(",", list);
        lock (gate)
        {
            if (RemovalUnderway()) return (false, RemovalText);
            if (appliedOther == sig) return (true, "");
            DeleteRule(OtherRuleName);
            if (list.Count > 0)
            {
                var r = AddChunked(OtherRuleName, 0, list, everyPort: true);
                if (r.Code != 0) { appliedOther = null; return (false, "The firewall rule for addresses blocked on other servers could not be written: " + Short(r.Output, 200)); }
            }
            appliedOther = sig;
            return (true, "");
        }
    }   // 4.10: the LAN block list in effect (null = not known yet, so the first pass rewrites it)

    /// <summary>
    /// 4.10 (owner, 12 Dec 2026): the rule "SI Remote - office PCs blocked": every inbound connection (all protocols and ports: Remote Desktop, file
    /// sharing, everything) from the listed IPv4 addresses inside the network. Written only when the list changed; an empty list deletes the rule.
    /// </summary>
    public static (bool Ok, string Message) ApplyLanBlocked(IReadOnlyCollection<string> addresses)
    {
        var list = addresses.Where(a => TryParseAddress(a, out var v) && !IsPublic(v) && (v >> 24) != 127).Select(a => { TryParseAddress(a, out var v); return FormatV4(v); })
            .Distinct().OrderBy(x => x, StringComparer.Ordinal).Take(200).ToList();
        var sig = string.Join(",", list);
        lock (gate)
        {
            if (RemovalUnderway()) return (false, RemovalText);
            if (appliedLan == sig) return (true, "");
            Run($"advfirewall firewall delete rule name=\"{LanRuleName}\"");
            if (list.Count > 0)
            {
                var r = Run($"advfirewall firewall add rule name=\"{LanRuleName}\" dir=in action=block profile=any remoteip={sig}");
                if (r.Code != 0) { appliedLan = null; return (false, "The firewall rule for office PCs could not be written: " + Short(r.Output, 200)); }
            }
            appliedLan = sig;
            return (true, "");
        }
    }

    /// 4.10 (12 Dec 2026): <paramref name="everyPort"/> (the blocked addresses): every protocol and port, not only Remote Desktop. Floods went on after the
    /// attackers were "blocked" because they also guess passwords over file sharing (445), which a Remote Desktop-only rule leaves open.
    /// <summary>4.15: why the "outside India" rule could not be written the last time ("" = it was written), for the Security tab.</summary>
    public static string ForeignNote { get; private set; } = "";

    /// <summary>
    /// 4.15 (TSTALLY, 13 Dec 2026: the "outside India" rule, about 7,000 ranges, was missing): rules are written through the Windows Firewall API
    /// (HNetCfg.FwPolicy2) — one call per piece of 1,000 addresses, no command line and no 20-second netsh limit, which large lists hit on busy servers.
    /// netsh stays as the fallback. Returns null when done, else the error.
    /// </summary>
    static string? ComAdd(string name, int port, List<string> remote, bool everyPort)
    {
        try
        {
            var pt = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
            var rt = Type.GetTypeFromProgID("HNetCfg.FWRule");
            if (pt is null || rt is null) return "the Windows Firewall API is not available";
            dynamic pol = Activator.CreateInstance(pt)!;
            const int Piece = 1000;
            for (var i = 0; i < remote.Count; i += Piece)
            {
                var part = string.Join(",", remote.Skip(i).Take(Piece));
                foreach (var proto in everyPort ? new[] { 256 } : new[] { 6, 17 })
                {
                    dynamic r = Activator.CreateInstance(rt)!;
                    r.Name = name;
                    r.Description = "SI Remote";
                    r.Direction = 1;          // inbound
                    r.Action = 0;             // block
                    r.Protocol = proto;       // before the ports
                    if (!everyPort) r.LocalPorts = port.ToString(CultureInfo.InvariantCulture);
                    r.RemoteAddresses = part;
                    r.Profiles = 0x7FFFFFFF;  // all
                    r.Enabled = true;
                    pol.Rules.Add(r);
                }
            }
            return null;
        }
        catch (Exception e) { return e.Message; }
    }

    /// <summary>4.15: deletes every rule of this name (Windows Firewall API, netsh as the fallback).</summary>
    static void DeleteRule(string name)
    {
        try
        {
            var pt = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
            if (pt is not null)
            {
                dynamic pol = Activator.CreateInstance(pt)!;
                for (var n = 0; n < 500; n++)
                {
                    var any = false;
                    foreach (var item in (System.Collections.IEnumerable)pol.Rules)
                    {
                        dynamic r = item;
                        if ((string)(r.Name ?? "") == name) { any = true; break; }
                    }
                    if (!any) return;
                    pol.Rules.Remove(name);
                }
                return;
            }
        }
        catch (Exception e) { Log.Write($"firewall: rule \"{name}\" could not be deleted through the API ({e.Message}); trying netsh"); }
        Run($"advfirewall firewall delete rule name=\"{name}\"");
    }

    static (int Code, string Output) AddChunked(string name, int port, List<string> remote, bool everyPort = false)
    {
        var err = ComAdd(name, port, remote, everyPort);
        if (err is null) { Log.Write($"firewall: rule \"{name}\" written ({remote.Count} addresses)"); return (0, ""); }
        Log.Write($"firewall: rule \"{name}\" could not be written through the API ({err}); trying netsh");
        DeleteRule(name);
        return AddChunkedNetsh(name, port, remote, everyPort);
    }

    /// <summary>4.15: netsh cuts remoteip= at about 8,000 characters and then says "A specified IP address or address keyword is not valid" (tested 14 Dec 2026:
    /// 8,059 characters accepted, 10,759 refused). The India rule's 400 ranges were about 11,000. Pieces now stay under 6,000 characters.</summary>
    const int MaxNetshChars = 6000;

    static List<string> NetshPieces(List<string> remote)
    {
        var pieces = new List<string>();
        var sb = new System.Text.StringBuilder();
        var n = 0;
        foreach (var r in remote)
        {
            if (n > 0 && (sb.Length + 1 + r.Length > MaxNetshChars || n >= RangesPerRule)) { pieces.Add(sb.ToString()); sb.Clear(); n = 0; }
            if (n > 0) sb.Append(',');
            sb.Append(r); n++;
        }
        if (n > 0) pieces.Add(sb.ToString());
        return pieces;
    }

    static (int Code, string Output) AddChunkedNetsh(string name, int port, List<string> remote, bool everyPort = false)
    {
        foreach (var part in NetshPieces(remote))
        {
            if (everyPort)
            {
                var all = Run($"advfirewall firewall add rule name=\"{name}\" dir=in action=block profile=any remoteip={part}");
                if (all.Code != 0) return all;
                continue;
            }
            foreach (var proto in Protocols)
            {
                var r = Run($"advfirewall firewall add rule name=\"{name}\" dir=in action=block protocol={proto} localport={port} remoteip={part}");
                if (r.Code != 0) return r;
            }
        }
        return (0, "");
    }

    /// <summary>
    /// 4.9: India only. <paramref name="allowed"/> = India's ranges plus the addresses allowed by hand; null = no such rule. Every other public IPv4 address
    /// is blocked at the Remote Desktop port, except the port's own allowed list (and emergency access, through <see cref="Effective"/>). Private addresses,
    /// this computer and IPv6 are never touched (IPv6 cannot be placed in a country). Written only when it changed; a refused write is retried after 2 minutes.
    /// </summary>
    /// 4.10: <paramref name="portListCounts"/> false (the account's common list of allowed foreign addresses is known): the port's own stored allowed list no
    /// longer lets an address outside India through, and neither does emergency access (owner, 9 Dec 2026).
    public static (bool Ok, string Message) ApplyForeign(List<(uint Start, uint End)>? allowed, RdpPortPolicy port, bool portListCounts = true)
    {
        lock (gate)
        {
            if (RemovalUnderway()) return (false, RemovalText);
            var rdp = RdpPort();
            List<string> blocks = new();
            if (allowed is not null)
            {
                var keep = new List<(uint Start, uint End)>(allowed);
                foreach (var a in EffectiveOf(port).AllowFrom ?? new List<string>())
                    if (portListCounts && ParseV4(a) is { } r) keep.Add(r);   // 4.10: with the common list known, nothing per server (not even emergency access) opens a hole for a foreign address
                foreach (var (net, bits) in NotPublic) keep.Add((net, net | (uint.MaxValue >> bits)));
                ulong next = 0;
                foreach (var (start, end) in Merge(keep))
                {
                    if (start > next) blocks.Add(FormatRange(((uint)next, start - 1)));
                    next = Math.Max(next, (ulong)end + 1);
                }
                if (next <= uint.MaxValue) blocks.Add(FormatRange(((uint)next, uint.MaxValue)));
            }
            var sig = allowed is null ? "" : $"{rdp}|{string.Join(",", blocks)}";
            if (sig == appliedForeign) return (true, sig.Length == 0 ? "off" : $"{blocks.Count} ranges outside India are blocked at port {rdp}.");
            if (sig == failedForeign && DateTime.Now - failedForeignAt < RetryAfter) return (false, "waiting to try again");
            DeleteRule(ForeignRuleName);
            var (code, output) = AddChunked(ForeignRuleName, rdp, blocks);
            if (code == 0 && blocks.Count > 0 && RuleEnabled(ForeignRuleName) != true) { code = -1; output = "the rule was written but cannot be found in the firewall afterwards"; }   // 4.15: read back
            ForeignNote = code == 0 ? "" : Short(output, 200);
            if (code != 0)
            {
                appliedForeign = null;
                failedForeign = sig;
                failedForeignAt = DateTime.Now;
                return (false, $"Could not block the addresses outside India: {Short(output, 200)}");
            }
            appliedForeign = sig;
            failedForeign = null;
            return (true, sig.Length == 0 ? "off" : $"{blocks.Count} ranges outside India are blocked at port {rdp}.");
        }
    }

    static RdpPortPolicy EffectiveOf(RdpPortPolicy p)
    {
        var hook = Effective;
        if (hook is null) return p;
        try { return hook(p) ?? p; }
        catch (Exception e)
        {
            Log.Write($"working out the port rule failed, using the stored one: {e.Message}");
            return p;
        }
    }

    /// <summary>Who may reach the port under this rule, sorted and merged; null = everyone (open, or anything unexpected: never restrict by mistake).</summary>
    static List<(uint Start, uint End)>? AllowedSet(RdpPortPolicy eff)
    {
        if (eff.Mode is not ("closed" or "allowlist")) return null;
        var list = new List<(uint Start, uint End)> { (LoopStart, LoopEnd) };
        if (eff.Mode == "allowlist")
            foreach (var a in eff.AllowFrom ?? new List<string>())
                if (ParseV4(a) is { } r) list.Add(r);
        return Merge(list);
    }

    static List<(uint Start, uint End)> Merge(List<(uint Start, uint End)> ranges)
    {
        var merged = new List<(uint Start, uint End)>();
        foreach (var r in ranges.OrderBy(x => x.Start).ThenBy(x => x.End))
        {
            if (merged.Count > 0)
            {
                var last = merged[merged.Count - 1];
                if ((ulong)r.Start <= (ulong)last.End + 1)
                {
                    if (r.End > last.End) merged[merged.Count - 1] = (last.Start, r.End);
                    continue;
                }
            }
            merged.Add(r);
        }
        return merged;
    }

    /// <summary>True when the new rule keeps out someone the current one lets in (both lists merged; null = everyone).</summary>
    static bool Tightens(List<(uint Start, uint End)>? from, List<(uint Start, uint End)> to)
    {
        if (from is null) return true;
        foreach (var r in from)
            if (!to.Any(t => t.Start <= r.Start && r.End <= t.End)) return true;
        return false;
    }

    static string Signature(string mode, int port, List<(uint Start, uint End)>? allowed) =>
        allowed is null ? $"open|{port}" : $"{mode}|{port}|{string.Join(",", allowed.Select(FormatRange))}";

    /// <summary>Every address except the allowed ones (which include this computer: the link connects from 127.0.0.1 / ::1).</summary>
    static string BlockList(List<(uint Start, uint End)> allowed)
    {
        var ranges = new List<string>();
        ulong next = 0;
        foreach (var (start, end) in allowed)   // sorted and merged
        {
            if (start > next) ranges.Add(FormatRange(((uint)next, start - 1)));
            next = Math.Max(next, (ulong)end + 1);
        }
        if (next <= uint.MaxValue) ranges.Add(FormatRange(((uint)next, uint.MaxValue)));
        ranges.Add("::2-ffff:ffff:ffff:ffff:ffff:ffff:ffff:ffff");   // IPv6: everything except :: and ::1
        return string.Join(",", ranges);
    }

    /// <summary>Called when the monitor starts: a monitor that starts after <see cref="RemoveAll"/> means the removal is over (or SI Remote was set up again).</summary>
    public static void ForgetRemovalNote()
    {
        try
        {
            using var w = Registry.LocalMachine.OpenSubKey(MarkerKey, true);
            if (w?.GetValue(MarkerValue) is null) return;
            w.DeleteValue(MarkerValue, false);
            Log.Write("a note about removing SI Remote's firewall rules was cleared; firewall rules apply again");
        }
        catch (Exception e) { Log.Write($"could not clear the note about removing the firewall rules: {e.Message}"); }
    }

    /// <summary>A note left by <see cref="RemoveAll"/> in the last 30 minutes (in HKLM, where only administrators can write).</summary>
    static bool RemovalUnderway()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(MarkerKey);
            if (k?.GetValue(MarkerValue) is not string s || !long.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)) return false;
            var age = DateTime.UtcNow - new DateTime(ticks, DateTimeKind.Utc);
            if (age >= TimeSpan.Zero && age < TimeSpan.FromMinutes(30)) return true;
            using var w = Registry.LocalMachine.OpenSubKey(MarkerKey, true);
            w?.DeleteValue(MarkerValue, false);
            Log.Write("an old note about removing SI Remote's firewall rules was deleted");
        }
        catch { /* unreadable: carry on as normal */ }
        return false;
    }

    // ───────── netsh ─────────

    enum RuleShape { Missing, On, Off, Unknown }

    /// <summary>Exit code 0 = the rule exists (other codes: missing). "Enabled:" is read in English only; any other language gives Unknown.</summary>
    static RuleShape StatusOf(string name)
    {
        var (code, output) = Run($"advfirewall firewall show rule name=\"{name}\"");
        if (code < 0) return RuleShape.Unknown;   // netsh did not run
        if (code != 0) return RuleShape.Missing;
        var seen = false;
        var off = false;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (!line.StartsWith("Enabled:", StringComparison.OrdinalIgnoreCase)) continue;
            seen = true;
            if (line.Substring("Enabled:".Length).Trim().StartsWith("No", StringComparison.OrdinalIgnoreCase)) off = true;
        }
        if (!seen) return RuleShape.Unknown;
        return off ? RuleShape.Off : RuleShape.On;
    }

    /// <summary>
    /// 4.12 (12 Dec 2026): reads the firewall back through the Windows Firewall API (the policy that is in effect): whether <paramref name="addr"/> is in an
    /// enabled inbound block rule of SI Remote ("blocked addresses" or "office PCs blocked"), and anything that makes local rules useless: Group Policy that
    /// ignores local rules (LocalPolicyModifyState 1), the firewall off for an active profile. InRule null = could not be read. Never throws.
    /// </summary>
    public static (bool? InRule, string Note) Verify(string addr)
    {
        try
        {
            var t = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
            if (t is null) return (null, "");
            dynamic pol = Activator.CreateInstance(t)!;
            var notes = new List<string>();
            int types = pol.CurrentProfileTypes;
            foreach (var (bit, name) in new[] { (1, "domain"), (2, "private"), (4, "public") })
            {
                if ((types & bit) == 0) continue;
                try
                {
                    var on = t.InvokeMember("FirewallEnabled", System.Reflection.BindingFlags.GetProperty, null, (object)pol, new object[] { bit });
                    if (on is bool b && !b) notes.Add($"Windows Firewall is OFF for the active {name} profile — turn it on in SI Remote (the server → Security → Turn on Windows Firewall)");
                }
                catch (Exception) { /* left to IsTurnedOff */ }
            }
            try
            {
                int state = pol.LocalPolicyModifyState;
                if (state == 1) notes.Add("Group Policy tells Windows to IGNORE firewall rules made on this server (\"Apply local firewall rules: No\"), so SI Remote's blocks have no effect — change the policy or block the address there");
            }
            catch (Exception) { /* older Windows */ }
            bool? found = false;
            var want = addr + "/";
            try
            {
                foreach (var item in (System.Collections.IEnumerable)pol.Rules)
                {
                    dynamic r = item;
                    string name = r.Name ?? "";
                    if (name != BlockedRuleName && name != LanRuleName && name != OtherRuleName) continue;
                    if (!(bool)r.Enabled || (int)r.Direction != 1 || (int)r.Action != 0) continue;   // in = 1, block = 0
                    string remote = r.RemoteAddresses ?? "";
                    var list = "," + remote + ",";
                    if (remote == "*" || list.Contains("," + want, StringComparison.Ordinal) || list.Contains("," + addr + ",", StringComparison.Ordinal)) { found = true; break; }
                }
            }
            catch (Exception e) { found = null; Log.Write($"firewall rules could not be listed ({e.GetType().Name})"); }
            return (found, string.Join("; ", notes));
        }
        catch (Exception e)
        {
            Log.Write($"firewall check of {addr} could not be read ({e.GetType().Name})");
            return (null, "");
        }
    }

    /// <summary>4.14: whether an inbound rule of this name exists and is enabled in the policy in effect; null = cannot be read.</summary>
    public static bool? RuleEnabled(string ruleName)
    {
        try
        {
            var t = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
            if (t is null) return null;
            dynamic pol = Activator.CreateInstance(t)!;
            foreach (var item in (System.Collections.IEnumerable)pol.Rules)
            {
                dynamic r = item;
                if ((string)(r.Name ?? "") == ruleName && (bool)r.Enabled) return true;
            }
            return false;
        }
        catch (Exception) { return null; }
    }

    /// <summary>4.12: writes the blocked-addresses rule again at the next pass (a read-back found an address missing).</summary>
    public static void ForceRewriteBlocked()
    {
        lock (gate) { appliedBlocked = null; failedBlocked = null; BlockedLocked(); }
    }

    /// <summary>4.13: the firewall was switched on or off by SI Remote: the next <see cref="IsTurnedOff"/> asks Windows again.</summary>
    public static void ForgetOffState() { lock (gate) offCheckedAt = DateTime.MinValue; }

    static DateTime offCheckedAt = DateTime.MinValue;
    static bool? offCached;

    /// <summary>4.10: true when Windows Firewall is turned off for the active network profile (then no block of SI Remote has any effect); null = unknown. Checked at most every 5 minutes.</summary>
    public static bool? IsTurnedOff()
    {
        lock (gate)
        {
            if (DateTime.UtcNow - offCheckedAt < TimeSpan.FromMinutes(5)) return offCached;
            offCheckedAt = DateTime.UtcNow;
            var (code, output) = Run("advfirewall show currentprofile state");
            offCached = code != 0 ? null : TurnedOff(output);
            return offCached;
        }
    }

    static bool TurnedOff(string output)
    {
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("State", StringComparison.OrdinalIgnoreCase) && line.EndsWith("OFF", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>Runs netsh hidden, at most 20 seconds. Code -1 = it did not run or did not finish.</summary>
    static (int Code, string Output) Run(string args)
    {
        var shown = Short(args, 160);
        try
        {
            var psi = new ProcessStartInfo(Proc.Netsh, args)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            using var pr = Process.Start(psi);
            if (pr is null)
            {
                Log.Write($"> netsh {shown} did not start");
                return (-1, "netsh did not start");
            }
            var stdout = pr.StandardOutput.ReadToEndAsync();
            var stderr = pr.StandardError.ReadToEndAsync();
            if (!pr.WaitForExit(20_000))
            {
                try { pr.Kill(true); } catch { }
                Log.Write($"> netsh {shown} did not finish in 20 seconds");
                return (-1, "netsh did not finish in time");
            }
            var output = "";
            try
            {
                if (Task.WaitAll(new Task[] { stdout, stderr }, 5000)) output = (stdout.Result + stderr.Result).Trim();
            }
            catch { /* output is only used for messages */ }
            Log.Write($"> netsh {shown} → {pr.ExitCode}");
            return (pr.ExitCode, output);
        }
        catch (Exception e)
        {
            Log.Write($"> netsh {shown} failed: {e.Message}");
            return (-1, e.Message);
        }
    }

    static string Short(string s, int n) => s.Length <= n ? s : s[..n] + "…";

    // ───────── addresses ─────────

    /// <summary>"45.249.164.48" or "45.249.164.0/24" → inclusive IPv4 range.</summary>
    public static (uint Start, uint End)? ParseV4(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var parts = text.Split('/');
        if (parts.Length > 2 || !IPAddress.TryParse(parts[0], out var ip) || ip.AddressFamily != AddressFamily.InterNetwork) return null;
        var b = ip.GetAddressBytes();
        var v = (uint)b[0] << 24 | (uint)b[1] << 16 | (uint)b[2] << 8 | b[3];
        if (parts.Length == 1) return (v, v);
        if (!int.TryParse(parts[1], out var bits) || bits is < 8 or > 32) return null;
        var mask = bits == 32 ? uint.MaxValue : ~(uint.MaxValue >> bits);
        return (v & mask, (v & mask) | ~mask);
    }

    /// <summary>Strict IPv4: exactly four plain decimal numbers 0–255, no leading zeros, nothing else (no "1.2.3", no hex or octal forms).</summary>
    public static bool TryParseAddress(string? text, out uint value)
    {
        value = 0;
        if (string.IsNullOrEmpty(text) || text.Length > 15) return false;
        var parts = text.Split('.');
        if (parts.Length != 4) return false;
        uint v = 0;
        foreach (var part in parts)
        {
            if (part.Length is < 1 or > 3 || (part.Length > 1 && part[0] == '0')) return false;
            var n = 0;
            foreach (var c in part)
            {
                if (c < '0' || c > '9') return false;
                n = n * 10 + (c - '0');
            }
            if (n > 255) return false;
            v = (v << 8) | (uint)n;
        }
        value = v;
        return true;
    }

    /// <summary>Strict address or range "address/bits" (bits 8–32). Canonical text: the first address of the range, "/bits" unless 32.</summary>
    public static bool TryParseRange(string? text, out (uint Start, uint End) range, out string canonical)
    {
        range = (0, 0);
        canonical = "";
        var t = (text ?? "").Trim();
        var slash = t.IndexOf('/');
        if (!TryParseAddress(slash < 0 ? t : t[..slash], out var v)) return false;
        var bits = 32;
        if (slash >= 0)
        {
            var b = t[(slash + 1)..];
            if (b.Length is < 1 or > 2) return false;
            bits = 0;
            foreach (var c in b)
            {
                if (c < '0' || c > '9') return false;
                bits = bits * 10 + (c - '0');
            }
            if (bits is < 8 or > 32) return false;
        }
        var mask = bits == 32 ? uint.MaxValue : ~(uint.MaxValue >> bits);
        var start = v & mask;
        range = (start, start | ~mask);
        canonical = bits == 32 ? FormatV4(start) : $"{FormatV4(start)}/{bits}";
        return true;
    }

    static readonly (uint Net, int Bits)[] NotPublic =
    {
        (0x00000000u, 8),    // 0.0.0.0/8
        (0x0A000000u, 8),    // 10.0.0.0/8 private
        (0x64400000u, 10),   // 100.64.0.0/10 shared (carrier-grade NAT)
        (0x7F000000u, 8),    // 127.0.0.0/8 this computer
        (0xA9FE0000u, 16),   // 169.254.0.0/16 link-local
        (0xAC100000u, 12),   // 172.16.0.0/12 private
        (0xC0000000u, 24),   // 192.0.0.0/24 protocol assignments
        (0xC0A80000u, 16),   // 192.168.0.0/16 private
        (0xC6120000u, 15),   // 198.18.0.0/15 network tests
        (0xE0000000u, 4),    // 224.0.0.0/4 multicast
        (0xF0000000u, 4),    // 240.0.0.0/4 reserved, and 255.255.255.255
    };

    /// <summary>True for an address on the internet: not private, loopback, link-local, 0.0.0.0, multicast or reserved.</summary>
    public static bool IsPublic(uint v)
    {
        foreach (var (net, bits) in NotPublic)
            if ((v & ~(uint.MaxValue >> bits)) == net) return false;
        return true;
    }

    /// <summary>
    /// 4.10: true for an address inside a network or of this computer, which no automatic rule may ever block: IPv4 10/8, 172.16/12, 192.168/16, 127/8,
    /// 169.254/16, 100.64/10 (and the other ranges that are not on the internet, see <see cref="IsPublic"/>); IPv6 loopback, link-local (fe80::/10),
    /// unique local (fc00::/7) and site-local. Text that is not an address is false.
    /// </summary>
    public static bool IsLan(string? text)
    {
        var t = (text ?? "").Trim();
        if (t.Length == 0 || !IPAddress.TryParse(t, out var ip)) return false;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            return !IsPublic((uint)b[0] << 24 | (uint)b[1] << 16 | (uint)b[2] << 8 | b[3]);
        }
        if (IPAddress.IsLoopback(ip) || ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal) return true;
        var v6 = ip.GetAddressBytes();
        return v6.Length == 16 && (v6[0] & 0xFE) == 0xFC;
    }

    public static string FormatV4(uint v) => $"{v >> 24}.{(v >> 16) & 255}.{(v >> 8) & 255}.{v & 255}";

    static string FormatRange((uint Start, uint End) r) => r.Start == r.End ? FormatV4(r.Start) : $"{FormatV4(r.Start)}-{FormatV4(r.End)}";
}
