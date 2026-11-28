using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace SIRemote.Monitor;

/// <summary>One device the scan found, ready to be merged into the saved list. Times and "known" are added by <see cref="NetworkApi"/>.</summary>
internal sealed record ScanDevice(string Id, string Mac, string Ip, string Name, string Sub, string Type, string Maker, string Si);

/// <summary>The result of one network sweep.</summary>
internal sealed record ScanResult(string Subnet, List<ScanDevice> Devices);

/// <summary>
/// Looks for every device on this server's own office network, even PCs without SI Remote. It asks each address for its
/// MAC with ARP (works without ICMP), reads the operating system's ARP table as a cross-check, then names the devices by
/// reverse DNS and NetBIOS and guesses what each one is. Runs on a background task with below-normal priority; it does no
/// tight loops and keeps its own CPU and memory tiny (the mechanics are set out in docs/CONTRACT-1.6-windows.md §7).
/// </summary>
internal sealed class NetworkScanner
{
    const int MaxHosts = 1024;
    const int ArpParallel = 48;
    const int NameParallel = 24;
    const int MaxProbes = 8;

    static readonly string[] SkipNames = { "Loopback", "Tunnel", "Bluetooth" };
    // The virtual adapters of a host (switches, host-only networks) are skipped, but they have no gateway. The only adapter of a virtual machine
    // ("Microsoft Hyper-V Network Adapter") and the external switch of a Hyper-V host ("vEthernet") carry the office network and do have one.
    static readonly string[] SkipUnlessGateway = { "vEthernet", "VMware", "VirtualBox", "Hyper-V" };
    static readonly int[] PrinterPorts = { 9100, 515, 631 };
    static readonly int[] CameraPorts = { 554, 8000, 37777 };
    static readonly HashSet<string> PrinterMakers = new(StringComparer.OrdinalIgnoreCase)
        { "Epson", "Canon", "Brother", "Zebra", "Lexmark", "Kyocera", "Ricoh", "Xerox", "Konica Minolta" };
    static readonly HashSet<string> PcMakers = new(StringComparer.OrdinalIgnoreCase)
        { "Dell", "HP", "Lenovo", "Asus", "Acer", "Intel", "Realtek", "Microsoft" };

    // ───────── P/Invoke ─────────

    [DllImport("iphlpapi.dll")]
    static extern uint SendARP(uint destIp, uint srcIp, byte[] macAddr, ref uint physAddrLen);

    [DllImport("iphlpapi.dll")]
    static extern int GetIpNetTable(IntPtr pIpNetTable, ref int pdwSize, bool bOrder);

    [StructLayout(LayoutKind.Sequential)]
    struct MibIpNetRow
    {
        public int Index;
        public int PhysAddrLen;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public byte[] PhysAddr;
        public uint Addr;   // IPv4 in network byte order
        public int Type;    // 1 other, 2 invalid, 3 dynamic, 4 static
    }

    const int ErrorInsufficientBuffer = 122;

    // ───────── the sweep ─────────

    public async Task<ScanResult> ScanAsync(CancellationToken ct)
    {
        var nics = Nics();
        var hosts = Hosts(nics, out var subnet);
        var localIps = nics.Select(n => n.Ip.ToString()).ToHashSet(StringComparer.Ordinal);
        var gwIps = nics.SelectMany(n => n.Gateways).Select(a => a.ToString()).ToHashSet(StringComparer.Ordinal);

        var found = await ArpSweepAsync(hosts, ct);
        foreach (var kv in ArpTable())
            if (!found.ContainsKey(kv.Key) && InScope(kv.Key, nics)) found[kv.Key] = kv.Value;

        var works = new Dictionary<string, Work>(StringComparer.Ordinal);

        // This server itself (named with its computer name; may not answer its own ARP).
        var primary = nics.FirstOrDefault(n => n.Mac12.Length == 12 && n.Gateways.Count > 0)
                      ?? nics.FirstOrDefault(n => n.Mac12.Length == 12);
        if (primary is not null)
            works[primary.Mac12.ToLowerInvariant()] =
                new Work { Ip = primary.Ip.ToString(), Mac12 = primary.Mac12, Maker = Oui.Lookup(primary.Mac12), IsServer = true };

        foreach (var kv in found)
        {
            var ip = kv.Key;
            var mac = kv.Value;
            if (localIps.Contains(ip)) continue;               // the server, already added
            var id = mac.ToLowerInvariant();
            if (works.ContainsKey(id)) continue;               // same MAC seen twice
            var w = new Work { Ip = ip, Mac12 = mac, Maker = Oui.Lookup(mac), IsRouter = gwIps.Contains(ip) };
            works[id] = w;
        }

        var toName = works.Values.Where(w => !w.IsServer && !w.IsRouter).ToList();
        await ResolveNamesAsync(toName, ct);
        var nameless = toName.Where(w => string.IsNullOrEmpty(w.Name)).Take(MaxProbes).ToList();
        await ProbeAsync(nameless, ct);

        var devices = new List<ScanDevice>(works.Count);
        foreach (var w in works.Values)
        {
            string name, sub, type, si;
            if (w.IsServer) { name = Environment.MachineName; sub = "This server"; type = "server"; si = "server"; }
            else if (w.IsRouter) { name = "Router"; sub = "Gateway"; type = "router"; si = ""; }
            else
            {
                si = "";
                if (!string.IsNullOrEmpty(w.Name)) { name = w.Name!; sub = ""; }
                else { name = "Unknown device"; sub = "No name"; }
                type = GuessType(w);
            }
            devices.Add(new ScanDevice(w.Mac12.ToLowerInvariant(), Disp(w.Mac12), w.Ip, name, sub, type, w.Maker, si));
        }
        return new ScanResult(subnet, devices);
    }

    sealed class Work
    {
        public string Ip = "";
        public string Mac12 = "";
        public string Maker = Oui.Unknown;
        public string? Name;
        public bool Netbios;
        public bool IsServer;
        public bool IsRouter;
        public bool PrinterOpen;
        public bool CameraOpen;
    }

    static string GuessType(Work w)
    {
        if (w.PrinterOpen || PrinterMakers.Contains(w.Maker)) return "printer";
        if (w.CameraOpen || w.Maker is "Hikvision" or "Dahua") return "camera";
        if (w.Maker == Oui.Private) return "phone";
        if (w.Netbios || PcMakers.Contains(w.Maker)) return "pc";
        return "unknown";
    }

    // ───────── interfaces and host list ─────────

    sealed record Nic(IPAddress Ip, uint IpU, int Prefix, string Mac12, List<IPAddress> Gateways);

    static List<Nic> Nics()
    {
        var list = new List<Nic>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                try
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                    var tag = ni.Name + " " + ni.Description;
                    if (SkipNames.Any(s => tag.Contains(s, StringComparison.OrdinalIgnoreCase))) continue;

                    var props = ni.GetIPProperties();
                    var mac = Hex12(ni.GetPhysicalAddress().GetAddressBytes());
                    var gws = props.GatewayAddresses
                        .Select(g => g.Address)
                        .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any))
                        .ToList();
                    if (gws.Count == 0 && SkipUnlessGateway.Any(s => tag.Contains(s, StringComparison.OrdinalIgnoreCase))) continue;

                    foreach (var ua in props.UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        var u = ToUint(ua.Address);
                        if (!IsPrivate(u)) continue;
                        int prefix;
                        try { prefix = ua.PrefixLength; } catch { prefix = 24; }
                        if (prefix is <= 0 or > 32) prefix = 24;
                        list.Add(new Nic(ua.Address, u, prefix, mac, gws));
                    }
                }
                catch { /* skip an interface we cannot read */ }
            }
        }
        catch (Exception e) { Log.Write($"network interfaces: {e.Message}"); }
        return list;
    }

    static List<IPAddress> Hosts(List<Nic> nics, out string primarySubnet)
    {
        primarySubnet = "";
        var primary = nics.FirstOrDefault(n => n.Gateways.Count > 0) ?? nics.FirstOrDefault();
        if (primary is not null)
        {
            var pfx = primary.Prefix >= 22 ? primary.Prefix : 24;
            var net = primary.IpU & Mask(pfx);
            primarySubnet = ToIp(net) + "/" + pfx;
        }

        var seen = new HashSet<uint>();
        var hosts = new List<IPAddress>();
        foreach (var n in nics)
        {
            var pfx = n.Prefix >= 22 ? n.Prefix : 24;   // only the /24 around the address on a larger network
            var mask = Mask(pfx);
            var net = n.IpU & mask;
            var bc = net | ~mask;
            for (var h = net + 1; h < bc && h > net; h++)
            {
                if (hosts.Count >= MaxHosts) break;
                if (seen.Add(h)) hosts.Add(ToIp(h));
            }
            if (hosts.Count >= MaxHosts) break;
        }
        return hosts;
    }

    static bool InScope(string ip, List<Nic> nics)
    {
        if (!IPAddress.TryParse(ip, out var a) || a.AddressFamily != AddressFamily.InterNetwork) return false;
        var u = ToUint(a);
        foreach (var n in nics)
        {
            var pfx = n.Prefix >= 22 ? n.Prefix : 24;
            var mask = Mask(pfx);
            if ((u & mask) == (n.IpU & mask)) return true;
        }
        return false;
    }

    // ───────── ARP ─────────

    async Task<Dictionary<string, string>> ArpSweepAsync(List<IPAddress> hosts, CancellationToken ct)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var locker = new object();
        using var sem = new SemaphoreSlim(ArpParallel);
        var tasks = hosts.Select(async ip =>
        {
            try { await sem.WaitAsync(ct); }
            catch (OperationCanceledException) { return; }
            try
            {
                // A thread of its own for each lookup: SendARP waits until the host answers or gives up, and up to 48 of these at once
                // must not use up the thread pool that the rules and the web requests of the monitor run on.
                var mac = await Task.Factory.StartNew(() =>
                {
                    Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
                    return Arp(ip);
                }, ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                if (mac is not null) lock (locker) result[ip.ToString()] = mac;
            }
            catch { /* one dead host must not fail the sweep */ }
            finally { sem.Release(); }
        }).ToList();
        try { await Task.WhenAll(tasks); } catch { }
        return result;
    }

    static string? Arp(IPAddress ip)
    {
        var bytes = ip.GetAddressBytes();
        if (bytes.Length != 4) return null;
        var dest = BitConverter.ToUInt32(bytes, 0);   // already network byte order in memory
        var mac = new byte[6];
        var len = (uint)mac.Length;
        try
        {
            if (SendARP(dest, 0, mac, ref len) == 0 && len >= 6 && IsUsableMac(mac)) return Hex12(mac);
        }
        catch { /* iphlpapi unavailable */ }
        return null;
    }

    /// <summary>The operating system's current ARP cache, as a cross-check for devices that did not answer our own ARP.</summary>
    static Dictionary<string, string> ArpTable()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        int size = 0;
        int r;
        try { r = GetIpNetTable(IntPtr.Zero, ref size, false); }
        catch { return map; }
        if (r != ErrorInsufficientBuffer || size <= 0) return map;

        var buf = Marshal.AllocHGlobal(size);
        try
        {
            if (GetIpNetTable(buf, ref size, false) != 0) return map;
            var count = Marshal.ReadInt32(buf);
            var stride = Marshal.SizeOf<MibIpNetRow>();
            for (var i = 0; i < count; i++)
            {
                var row = Marshal.PtrToStructure<MibIpNetRow>(buf + 4 + i * stride);
                if (row.PhysAddrLen < 6 || row.Type == 2 || row.PhysAddr is null) continue;
                var mac = new byte[6];
                Array.Copy(row.PhysAddr, mac, 6);
                if (!IsUsableMac(mac)) continue;
                var ip = new IPAddress(BitConverter.GetBytes(row.Addr)).ToString();
                map[ip] = Hex12(mac);
            }
        }
        catch (Exception e) { Log.Write($"ARP table: {e.Message}"); }
        finally { Marshal.FreeHGlobal(buf); }
        return map;
    }

    static bool IsUsableMac(byte[] mac)
    {
        if (mac.Length < 6) return false;
        if ((mac[0] & 1) != 0) return false;   // multicast / broadcast, not a device address
        var allZero = true;
        var allFf = true;
        for (var i = 0; i < 6; i++) { if (mac[i] != 0) allZero = false; if (mac[i] != 0xFF) allFf = false; }
        return !allZero && !allFf;
    }

    // ───────── names ─────────

    async Task ResolveNamesAsync(List<Work> items, CancellationToken ct)
    {
        using var sem = new SemaphoreSlim(NameParallel);
        var tasks = items.Select(async w =>
        {
            try { await sem.WaitAsync(ct); }
            catch (OperationCanceledException) { return; }
            try
            {
                var dns = await ReverseDnsAsync(w.Ip, ct);
                if (dns is not null) { w.Name = dns; return; }
                var nb = await NetbiosAsync(w.Ip, ct);
                if (nb is not null) { w.Name = nb; w.Netbios = true; }
            }
            catch { /* leave the device unnamed */ }
            finally { sem.Release(); }
        }).ToList();
        try { await Task.WhenAll(tasks); } catch { }
    }

    static async Task<string?> ReverseDnsAsync(string ip, CancellationToken ct)
    {
        try
        {
            var lookup = Dns.GetHostEntryAsync(ip);
            var done = await Task.WhenAny(lookup, Task.Delay(1200, ct));
            if (done == lookup && lookup.Status == TaskStatus.RanToCompletion)
                return ShortName(lookup.Result.HostName, ip);
        }
        catch { /* no reverse name */ }
        return null;
    }

    static string? ShortName(string? host, string ip)
    {
        if (string.IsNullOrWhiteSpace(host) || host == ip) return null;
        var dot = host.IndexOf('.');
        var s = (dot > 0 ? host[..dot] : host).Trim();
        return s.Length > 0 ? s : null;
    }

    static async Task<string?> NetbiosAsync(string ip, CancellationToken ct)
    {
        using var udp = new UdpClient(AddressFamily.InterNetwork);
        try
        {
            var request = BuildNbstat();
            await udp.SendAsync(request, request.Length, new IPEndPoint(IPAddress.Parse(ip), 137));
            var recv = udp.ReceiveAsync(ct).AsTask();
            var done = await Task.WhenAny(recv, Task.Delay(600, ct));
            if (done == recv && recv.Status == TaskStatus.RanToCompletion)
                return ParseNbstat(recv.Result.Buffer);
        }
        catch { /* no NetBIOS answer */ }
        return null;
    }

    /// <summary>A 50-byte NetBIOS node-status request for the wildcard name "*".</summary>
    static byte[] BuildNbstat()
    {
        var p = new byte[50];
        // header: transaction id (0), flags (0 = query), QDCOUNT = 1, AN/NS/AR = 0
        p[5] = 0x01;
        // question: encoded name "*" (0x2A → "CK") padded with 15 NUL bytes (each → "AA")
        p[12] = 0x20;                 // length of the encoded name (32)
        p[13] = (byte)'C';
        p[14] = (byte)'K';
        for (var i = 15; i < 45; i++) p[i] = (byte)'A';
        p[45] = 0x00;                 // end of name
        p[47] = 0x21;                 // QTYPE = NBSTAT (0x0021)
        p[49] = 0x01;                 // QCLASS = IN (0x0001)
        return p;
    }

    /// <summary>Returns the first unique name with suffix 0x00 (the computer name), or null.</summary>
    static string? ParseNbstat(byte[] b)
    {
        // 12-byte header, then the answer's encoded name (1 + 32 + 1 = 34) and the resource record
        // header (TYPE 2 + CLASS 2 + TTL 4 + RDLENGTH 2 = 10): the name count is at offset 56, entries at 57.
        if (b.Length < 57) return null;
        var numNames = b[56];
        var off = 57;
        for (var i = 0; i < numNames; i++)
        {
            if (off + 18 > b.Length) break;
            var suffix = b[off + 15];
            var group = (b[off + 16] & 0x80) != 0;
            if (suffix == 0x00 && !group)
            {
                var name = Ascii(b, off, 15);
                if (name.Length > 0) return name;
            }
            off += 18;
        }
        return null;
    }

    static string Ascii(byte[] b, int start, int len)
    {
        var sb = new StringBuilder(len);
        for (var i = 0; i < len && start + i < b.Length; i++)
        {
            var c = b[start + i];
            if (c is >= 32 and < 127) sb.Append((char)c);
        }
        return sb.ToString().Trim();
    }

    // ───────── port probes ─────────

    static async Task ProbeAsync(List<Work> items, CancellationToken ct)
    {
        var tasks = items.Select(async w =>
        {
            try
            {
                foreach (var port in PrinterPorts)
                    if (await PortOpenAsync(w.Ip, port, 250, ct)) { w.PrinterOpen = true; break; }
                if (!w.PrinterOpen)
                    foreach (var port in CameraPorts)
                        if (await PortOpenAsync(w.Ip, port, 250, ct)) { w.CameraOpen = true; break; }
            }
            catch { /* a closed port is the normal case */ }
        }).ToList();
        try { await Task.WhenAll(tasks); } catch { }
    }

    static async Task<bool> PortOpenAsync(string ip, int port, int ms, CancellationToken ct)
    {
        using var client = new TcpClient();
        try
        {
            var connect = client.ConnectAsync(IPAddress.Parse(ip), port);
            var done = await Task.WhenAny(connect, Task.Delay(ms, ct));
            return done == connect && connect.Status == TaskStatus.RanToCompletion && client.Connected;
        }
        catch { return false; }
    }

    // ───────── small helpers ─────────

    static uint ToUint(IPAddress a)
    {
        var b = a.GetAddressBytes();
        return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
    }

    static IPAddress ToIp(uint u) =>
        new(new byte[] { (byte)(u >> 24), (byte)(u >> 16), (byte)(u >> 8), (byte)u });

    static uint Mask(int prefix) => prefix <= 0 ? 0u : prefix >= 32 ? 0xFFFFFFFFu : 0xFFFFFFFFu << (32 - prefix);

    static bool IsPrivate(uint u) =>
        (u & 0xFF000000) == 0x0A000000 ||    // 10.0.0.0/8
        (u & 0xFFF00000) == 0xAC100000 ||    // 172.16.0.0/12
        (u & 0xFFFF0000) == 0xC0A80000;      // 192.168.0.0/16

    static string Hex12(byte[] mac) => mac.Length < 6 ? "" : Convert.ToHexString(mac.AsSpan(0, 6));

    static string Disp(string hex12)
    {
        if (hex12.Length < 12) return hex12;
        var sb = new StringBuilder(17);
        for (var i = 0; i < 12; i += 2)
        {
            if (i > 0) sb.Append(':');
            sb.Append(hex12[i]).Append(hex12[i + 1]);
        }
        return sb.ToString();
    }
}
