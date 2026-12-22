using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace SIRemote.Monitor;

/// <summary>One address inside the network blocked by SI Remote (harden\lan-blocked.json).</summary>
internal sealed class LanBlockEntry
{
    public string Addr { get; set; } = "";
    public string At { get; set; } = "";
    public string Name { get; set; } = "";      // the PC name Windows gave with the failed sign-ins (WorkstationName), when any
    public string Users { get; set; } = "";     // the user names tried
    public int Count { get; set; }              // failed sign-ins in the 24 hours before the block
}

internal sealed class LanBlockFile
{
    public List<LanBlockEntry> Items { get; set; } = new();
}

/// <summary>
/// 4.10 (owner, 12 Dec 2026): an address inside the office network that makes 5 wrong user names or passwords within 24 hours is blocked on this
/// server for every inbound connection (Remote Desktop, file sharing, everything: ransomware on an office PC uses file shares as much as Remote
/// Desktop) until an admin unblocks it on the Security tab. Never blocked, only reported (<see cref="NeverBlock"/>): this computer, its default
/// gateways, DNS and DHCP servers, the domain controllers, and addresses on the Remote Desktop port's allowed list. Every other automatic path
/// (refused direct connections, country checks) still never blocks an address inside the network.
/// </summary>
internal static class LanBlock
{
    const string FileName = "lan-blocked.json";
    const int Max = 200;
    static readonly object Gate = new();

    static LanBlockFile Load()
    {
        LanBlockFile? f = null;
        try { f = HardenStore.ReadJson<LanBlockFile>(FileName); } catch (Exception) { f = null; }
        f ??= new LanBlockFile();
        f.Items = (f.Items ?? new List<LanBlockEntry>()).Where(x => x is not null && Firewall.IsLan(x.Addr)).ToList();
        return f;
    }

    public static List<LanBlockEntry> List() { lock (Gate) return Load().Items; }

    public static bool IsBlocked(string addr) => List().Any(x => x.Addr == addr);

    /// <summary>Blocks <paramref name="addr"/> (inside the network) and writes the firewall rule. False when the rule could not be written.</summary>
    public static (bool Ok, string Message) Add(string addr, string name, string users, int count)
    {
        lock (Gate)
        {
            var f = Load();
            if (f.Items.Any(x => x.Addr == addr)) return (true, "");
            if (f.Items.Count >= Max) return (false, $"Up to {Max} office PCs can be blocked. Unblock some first.");
            f.Items.Add(new LanBlockEntry { Addr = addr, At = DateTimeOffset.Now.ToString("o"), Name = Offenders.Clean(name, 63), Users = Offenders.Clean(users, 300), Count = count });
            var r = Firewall.ApplyLanBlocked(f.Items.Select(x => x.Addr).ToList());
            if (!r.Ok) return r;
            HardenStore.WriteJson(FileName, f);
            Log.Write($"office PC {addr} blocked after {count} failed sign-ins");
            return (true, "");
        }
    }

    /// <summary>Unblocks <paramref name="addr"/>; true when it was blocked. Its failed sign-ins are forgotten, so only 5 new ones block it again.</summary>
    public static bool Remove(string addr, string who)
    {
        lock (Gate)
        {
            var f = Load();
            if (f.Items.RemoveAll(x => x.Addr == addr) == 0) return false;
            HardenStore.WriteJson(FileName, f);
            Firewall.ApplyLanBlocked(f.Items.Select(x => x.Addr).ToList());
        }
        BruteGuard.ForgetAddress(addr);
        Log.Write($"office PC {addr} unblocked by {who}");
        return true;
    }

    /// <summary>Writes the firewall rule again when it is missing or differs (every pass of the monitor; netsh only runs when the list changed).</summary>
    public static void Sync()
    {
        try { Firewall.ApplyLanBlocked(List().Select(x => x.Addr).ToList()); }
        catch (Exception e) { Log.Write($"office PCs: the firewall rule could not be checked ({e.GetType().Name})"); }
    }

    static DateTime infraAt = DateTime.MinValue;
    static Dictionary<string, string> infra = new();

    /// <summary>Why <paramref name="addr"/> must never be blocked, or null. This computer, gateways, DNS/DHCP servers and domain controllers (looked up every 10 minutes), the port's allowed list.</summary>
    public static string? NeverBlock(string addr, IEnumerable<string>? allowFrom)
    {
        if (addr.StartsWith("127.", StringComparison.Ordinal) || addr == "::1") return "it is this server itself";
        if (!Firewall.TryParseAddress(addr, out _)) return "SI Remote blocks only IPv4 addresses inside the network";
        Dictionary<string, string> map;
        lock (Gate)
        {
            if (DateTime.UtcNow - infraAt > TimeSpan.FromMinutes(10)) { infra = Infrastructure(); infraAt = DateTime.UtcNow; }
            map = infra;
        }
        if (map.TryGetValue(addr, out var why)) return why;
        if (Offenders.IsAllowed(addr, allowFrom)) return "it is on the Remote Desktop port's list of allowed addresses";
        return null;
    }

    static Dictionary<string, string> Infrastructure()
    {
        var m = new Dictionary<string, string>(StringComparer.Ordinal);
        void Put(IPAddress? a, string why)
        {
            if (a is null || a.AddressFamily != AddressFamily.InterNetwork) return;
            m.TryAdd(a.ToString(), why);
        }
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                var p = ni.GetIPProperties();
                foreach (var u in p.UnicastAddresses) Put(u.Address, "it is one of this server's own addresses");
                foreach (var g in p.GatewayAddresses) Put(g.Address, "it is this server's router (default gateway): a router that forwards Remote Desktop from the internet makes outside connections look like they come from it, so blocking it could lock everyone out");
                foreach (var d in p.DnsAddresses) Put(d, "it is this server's DNS server (often the domain controller)");
                try { foreach (var d in p.DhcpServerAddresses) Put(d, "it is the network's DHCP server"); } catch (Exception) { /* not on every system */ }
            }
        }
        catch (Exception e) { Log.Write($"office PCs: the network settings could not be read ({e.GetType().Name})"); }
        try
        {
            var domain = IPGlobalProperties.GetIPGlobalProperties().DomainName;
            if (!string.IsNullOrWhiteSpace(domain))
            {
                var t = Dns.GetHostAddressesAsync(domain);
                if (t.Wait(TimeSpan.FromSeconds(5))) foreach (var a in t.Result) Put(a, "it is a domain controller of " + domain);
            }
        }
        catch (Exception) { /* no domain, or it cannot be resolved now */ }
        return m;
    }
}
