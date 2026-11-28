using System.Diagnostics;
using System.IO.Pipes;
using System.Net.Http.Json;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Security.Cryptography;
using System.ServiceProcess;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace SIRemote;

/// <summary>Contents of a decrypted connection key.</summary>
/// v1 = address only; v2 = shared service token (ci / cs);
/// v3 = server id (s) + enrolment secret (e): each PC registers and gets its own token.
/// v4 (SIRK2) = v3 plus the connection mode (m = "direct" or "tunnel"), and for direct the server's address (a), port (q) and
/// certificate fingerprint (f).
internal sealed record ClientKey(int v, string h, string n, int p, string? ci = null, string? cs = null, string? s = null, string? e = null,
    string? m = null, string? a = null, int? q = null, string? f = null);

internal static class KeyCrypto
{
    static readonly Regex HostRe = new(@"^[a-z0-9-]{1,30}\." + Regex.Escape(Secrets.Domain) + "$", RegexOptions.Compiled);

    public static ClientKey Decrypt(string input)
    {
        var s = new string(input.Where(c => !char.IsWhiteSpace(c)).ToArray());
        string aad;
        if (s.StartsWith("SIRK1.", StringComparison.Ordinal)) aad = "SIRK1";
        else if (s.StartsWith("SIRK2.", StringComparison.Ordinal)) aad = "SIRK2";
        else throw new FormatException("Not an SI Remote key.");
        var data = B64Url(s[6..]);
        if (data.Length < 12 + 16 + 10) throw new FormatException("Key is too short.");
        var nonce = data[..12];
        var tag = data[^16..];
        var cipher = data[12..^16];
        var plain = new byte[cipher.Length];
        using (var aes = new AesGcm(Secrets.ClientKey, 16))
            aes.Decrypt(nonce, cipher, tag, plain, Encoding.UTF8.GetBytes(aad));
        var key = JsonSerializer.Deserialize<ClientKey>(plain) ?? throw new FormatException("Empty key.");
        if (aad == "SIRK1")
        {
            if (key.v is not (1 or 2 or 3) || !HostRe.IsMatch(key.h ?? "")) throw new FormatException("Key is not for this app.");
            if (key.v == 2 && (string.IsNullOrEmpty(key.ci) || string.IsNullOrEmpty(key.cs))) throw new FormatException("Key is incomplete.");
            if (key.v == 3 && (string.IsNullOrEmpty(key.s) || string.IsNullOrEmpty(key.e))) throw new FormatException("Key is incomplete.");
        }
        else
        {
            if (key.v != 4) throw new FormatException("Key is not for this app.");
            if (string.IsNullOrEmpty(key.s) || string.IsNullOrEmpty(key.e)) throw new FormatException("Key is incomplete.");
            if (key.m == "direct")
            {
                var address = (key.a ?? "").Trim();
                // address, port and fingerprint may be missing (null) when the server had not reported them yet: the registration answer then supplies them
                if ((key.a is not null && !IsValidAddress(address)) || (key.q is not null && key.q is not (>= 1 and <= 65535))
                    || (key.f is not null && !LinkInfo.IsFp(key.f))) throw new FormatException("Key is incomplete.");
                // the host name in a direct key is only a placeholder; keep a valid one so the rest of the program can rely on it
                var placeholder = HostRe.IsMatch(key.h ?? "") ? key.h! : "direct." + Secrets.Domain;
                key = key with { h = placeholder, a = key.a is null ? null : address, f = key.f?.Trim().ToLowerInvariant() };
            }
            else if (key.m == "tunnel")
            {
                if (!HostRe.IsMatch(key.h ?? "")) throw new FormatException("Key is not for this app.");
            }
            else throw new FormatException("Key is not for this app.");
        }
        var port = key.p is >= 1024 and <= 65000 ? key.p : 13389;
        var label = string.IsNullOrWhiteSpace(key.n) ? key.h! : key.n.Trim();
        return key with { p = port, n = label.Length > 80 ? label[..80] : label };
    }

    /// <summary>A DNS name or an IP address (no scheme, no path, no port, no spaces).</summary>
    /// <summary>4.4.1: an organisation key (Local → Organisation key) points at a placeholder address under the reserved .invalid domain:
    /// there is no server; the PC is managed only (reports, rules and commands, never a remote screen).</summary>
    public static bool IsLocalOnlyHost(string? text) =>
        !string.IsNullOrEmpty(text) && text.EndsWith(".invalid", StringComparison.OrdinalIgnoreCase);

    public static bool IsValidAddress(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Length > 253) return false;
        if (System.Net.IPAddress.TryParse(text, out _)) return !text.Contains('%') && !text.Contains(' ');
        return DnsName.IsMatch(text);
    }

    static readonly Regex DnsName = new(@"^[A-Za-z0-9]([A-Za-z0-9.-]*[A-Za-z0-9])?$", RegexOptions.Compiled);

    public static bool IsValidHost(string? h) => h is not null && HostRe.IsMatch(h);

    static byte[] B64Url(string s)
    {
        s = s.Replace('-', '+').Replace('_', '/');
        s += (s.Length % 4) switch { 2 => "==", 3 => "=", _ => "" };
        return Convert.FromBase64String(s);
    }
}


/// <summary>One server this PC connects to, as the list in the setup program and in the sign-in window shows it.</summary>
/// <param name="Id">The server id of the key (letters, digits, "-" and "_"); "legacy" for the server of a PC set up before 2.2 until it is added again with its key.</param>
/// <param name="Name">The name a person sees (never an address).</param>
/// <param name="LocalPort">The loopback port this server's connector listens on (13389, 13390, ... each server keeps its own).</param>
/// <param name="LinkMode">"direct" or "tunnel".</param>
/// <param name="LastUsed">When the current Windows user last opened this server (ISO 8601); only known for the server used last, else null.</param>
internal sealed record ServerEntry(string Id, string Name, int LocalPort, string LinkMode, string? LastUsed = null);

/// <summary>
/// Installed configuration of ONE server of this PC. Stored in the registry:
///   HKLM\SOFTWARE\SIRemote\Servers\&lt;id&gt;   Hostname, Label, LocalPort, InstalledOn, LinkMode, LinkHost, LinkPort, ServerFp, KeyId, Hotkey, AllowRemember
///   HKLM\SOFTWARE\SIRemote\Token\&lt;id&gt;     ClientId, ClientSecret, DeviceId, DeviceSecret   (readable only by SYSTEM and Administrators)
/// A PC set up before 2.2 has the same values directly under HKLM\SOFTWARE\SIRemote (and Token); <see cref="MigrateIfNeeded"/> moves
/// them into Servers\legacy / Token\legacy, and until that has happened they are read as if they were already there.
/// </summary>
internal sealed record ClientConfig(string Hostname, string Label, int LocalPort, string InstalledOn)
{
    const string KeyPath = @"SOFTWARE\SIRemote";
    const string ServersPath = KeyPath + @"\Servers";
    const string TokenPath = KeyPath + @"\Token"; // readable only by SYSTEM and Administrators
    public const string ServiceName = "SIRemote";
    /// <summary>The id of the one server of a PC set up before 2.2.</summary>
    public const string LegacyId = "legacy";
    /// <summary>First loopback port; every server gets the next free one.</summary>
    public const int FirstPort = 13389;

    public static string InstallDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "SIRemote");
    public static string ExePath => Path.Combine(InstallDir, "SIRemote.exe");
    /// <summary>The private-connection program (embedded in this setup program and written here).</summary>
    public static string TunnelPath => Path.Combine(InstallDir, Env.TunnelFile);
    public static string DataDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SIRemote");
    /// <summary>The .rdp file of 2.1 (one server). Only removed at uninstall now; see <see cref="RdpPathFor"/>.</summary>
    public static string RdpPath => Path.Combine(DataDir, "connect.rdp");
    public static string RdpPathFor(string serverId) => Path.Combine(DataDir, "connect-" + serverId + ".rdp");
    /// <summary>The hotkey the administrators chose, written by the connector service, read by the hotkey helper.</summary>
    public static string HotkeyPath => Path.Combine(DataDir, "hotkey.txt");

    static readonly Regex IdRe = new("^[A-Za-z0-9_-]{1,64}$", RegexOptions.Compiled);
    public static bool IsValidId(string? id) => id is not null && IdRe.IsMatch(id);

    /// <summary>This server's id (see <see cref="ServerEntry.Id"/>).</summary>
    public string ServerId { get; init; } = LegacyId;
    /// <summary>The server id of the key this server was last added with (differs from <see cref="ServerId"/> only for "legacy").</summary>
    public string KeyId { get; init; } = "";
    /// <summary>The hotkey this server's service asked for ("" = none yet).</summary>
    public string Hotkey { get; init; } = "";

    /// <summary>"direct" or "tunnel" (the default, also for PCs set up before the direct link existed).</summary>
    public string LinkMode { get; init; } = "tunnel";
    /// <summary>Direct mode: the server's address (DNS name or IP), port and the fingerprint of its certificate.</summary>
    public string LinkHost { get; init; } = "";
    public int LinkPort { get; init; }
    public string ServerFp { get; init; } = "";
    /// <summary>4.5: up to 3 backup names tried when the main address does not answer (stored comma-separated).</summary>
    public string[] LinkBackup { get; init; } = Array.Empty<string>();

    public bool IsDirect => LinkMode == "direct";
    /// <summary>4.4.1: the entry a PC gets from an organisation key: no server behind it, nothing to connect to.</summary>
    public bool IsLocalOnly => IsDirect && KeyCrypto.IsLocalOnlyHost(LinkHost);
    public string ConnectionMode => IsDirect ? "direct" : "tunnel";
    public bool LinkValid => KeyCrypto.IsValidAddress(LinkHost) && LinkPort >= 1 && LinkPort <= 65535 && LinkInfo.IsFp(ServerFp);
    /// <summary>How this PC reaches the server, in plain words.</summary>
    public string ConnectionText => IsDirect ? "Direct" : "Private tunnel";

    // ----- reading -----

    static ClientConfig? ReadServer(RegistryKey k, string id)
    {
        if (k.GetValue("Hostname") is not string h || !KeyCrypto.IsValidHost(h)) return null;
        var direct = k.GetValue("LinkMode") as string == "direct";
        var hotkey = HotkeySpec.Normalize(k.GetValue("Hotkey") as string) ?? "";
        return new ClientConfig(h, k.GetValue("Label") as string ?? h,
            k.GetValue("LocalPort") is int p && p > 0 ? p : FirstPort, k.GetValue("InstalledOn") as string ?? "")
        {
            ServerId = id,
            KeyId = k.GetValue("KeyId") as string ?? "",
            Hotkey = hotkey,
            LinkMode = direct ? "direct" : "tunnel",
            LinkHost = k.GetValue("LinkHost") as string ?? "",
            LinkPort = k.GetValue("LinkPort") is int q ? q : 0,
            ServerFp = k.GetValue("ServerFp") as string ?? "",
            LinkBackup = SplitBackup(k.GetValue("LinkBackup") as string),
        };
    }

    static string[] SplitBackup(string? text) =>
        (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(KeyCrypto.IsValidAddress).Distinct(StringComparer.OrdinalIgnoreCase).Take(3).ToArray();
    static void WriteBackup(RegistryKey k, string[]? list)
    {
        if (list is { Length: > 0 }) k.SetValue("LinkBackup", string.Join(",", list));
        else k.DeleteValue("LinkBackup", false);
    }

    /// <summary>Every server of this PC, the first one added first (ports go up in the order servers were added).</summary>
    public static List<ClientConfig> LoadAll()
    {
        var list = new List<ClientConfig>();
        try
        {
            using var root = Registry.LocalMachine.OpenSubKey(KeyPath);
            if (root is null) return list;
            using var servers = root.OpenSubKey("Servers");
            if (servers is not null)
            {
                foreach (var name in servers.GetSubKeyNames())
                {
                    if (!IsValidId(name)) continue;
                    using var sk = servers.OpenSubKey(name);
                    if (sk is not null && ReadServer(sk, name) is { } c) list.Add(c);
                }
            }
            else if (ReadServer(root, LegacyId) is { } old) list.Add(old);   // set up before 2.2, not migrated yet
        }
        catch { /* an unreadable configuration is the same as none */ }
        return list.OrderBy(c => c.LocalPort).ToList();
    }

    /// <summary>The server with this id; with no id the one the current Windows user opened last, else the first. Null when there is none.</summary>
    public static ClientConfig? Load(string? serverId = null)
    {
        var all = LoadAll();
        if (all.Count == 0) return null;
        if (serverId is not null) return all.FirstOrDefault(c => string.Equals(c.ServerId, serverId, StringComparison.OrdinalIgnoreCase));
        var last = LastServerId;
        return all.FirstOrDefault(c => c.ServerId == last) ?? all[0];
    }

    /// <summary>The servers of this PC for lists (the setup program, shortcuts).</summary>
    public static IReadOnlyList<ServerEntry> Servers
    {
        get
        {
            var last = LastServerId;
            var stamp = last is null ? null : LastUsedStamp();
            return LoadAll().Select(c => new ServerEntry(c.ServerId, c.ShownName, c.LocalPort, c.IsLocalOnly ? "local" : c.ConnectionMode,
                c.ServerId == last ? stamp : null)).ToList();
        }
    }

    // ----- the server the current Windows user opened last (per user, not per PC) -----

    static string LastServerFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SIRemote", "last-server.txt");

    /// <summary>The id of the server the current Windows user opened last, when it is still set up on this PC; else null.</summary>
    public static string? LastServerId
    {
        get
        {
            try
            {
                if (!File.Exists(LastServerFile)) return null;
                var id = File.ReadLines(LastServerFile).FirstOrDefault()?.Trim();
                if (!IsValidId(id)) return null;
                return LoadAll().Any(c => c.ServerId == id) ? id : null;
            }
            catch { return null; }
        }
    }

    static string? LastUsedStamp()
    {
        try { return File.Exists(LastServerFile) ? File.ReadLines(LastServerFile).Skip(1).FirstOrDefault()?.Trim() : null; }
        catch { return null; }
    }

    /// <summary>Remembers (for the current Windows user) that this server was opened last. Best effort.</summary>
    public static void SetLastServer(string serverId)
    {
        try
        {
            if (!IsValidId(serverId)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(LastServerFile)!);
            File.WriteAllText(LastServerFile, serverId + "\r\n" + DateTime.Now.ToString("o") + "\r\n");
        }
        catch { /* only the "last used" choice is lost */ }
    }

    // ----- hotkey -----

    /// <summary>
    /// The hotkey of this PC in the "Ctrl+Alt+Q" form: the one the administrator of the server this Windows user opened last chose,
    /// else the first server's; Ctrl+Alt+Q when none is known yet. hotkey.txt: first line = first server's hotkey, then "id=hotkey" lines.
    /// </summary>
    public static string HotkeyText
    {
        get
        {
            try
            {
                if (!File.Exists(HotkeyPath)) return HotkeySpec.Default;
                var last = LastServerId;
                string? first = null;
                foreach (var raw in File.ReadAllLines(HotkeyPath))
                {
                    var line = raw.Trim();
                    if (line.Length == 0) continue;
                    var eq = line.IndexOf('=');
                    if (eq < 0) { first ??= HotkeySpec.Normalize(line); continue; }
                    if (last is not null && line.Substring(0, eq).Trim() == last && HotkeySpec.Normalize(line.Substring(eq + 1)) is { } mine) return mine;
                }
                return first ?? HotkeySpec.Default;
            }
            catch { return HotkeySpec.Default; }
        }
    }

    /// <summary>Writes hotkey.txt from the hotkeys the servers asked for. True when the file changed. Service/installer only.</summary>
    public static bool WriteHotkeyFile()
    {
        try
        {
            var all = LoadAll().Where(c => c.Hotkey.Length > 0).ToList();
            if (all.Count == 0)
            {
                if (!File.Exists(HotkeyPath)) return false;
                File.Delete(HotkeyPath);
                return true;
            }
            var text = all[0].Hotkey + "\r\n" + string.Concat(all.Select(c => c.ServerId + "=" + c.Hotkey + "\r\n"));
            if (File.Exists(HotkeyPath) && File.ReadAllText(HotkeyPath) == text) return false;
            Directory.CreateDirectory(DataDir);
            var tmp = HotkeyPath + ".tmp";
            File.WriteAllText(tmp, text);
            File.Move(tmp, HotkeyPath, true);
            return true;
        }
        catch (Exception e)
        {
            Log.Write($"the hotkey could not be stored ({e.GetType().Name})");
            return false;
        }
    }

    /// <summary>Stores the hotkey a server's service asked for (already checked with <see cref="HotkeySpec"/>).</summary>
    public static void SaveHotkey(string serverId, string hotkey)
    {
        using var k = OpenServerKey(serverId, true);
        k?.SetValue("Hotkey", hotkey);
    }

    // ----- writing -----

    static RegistryKey? OpenServerKey(string serverId, bool write)
    {
        if (!IsValidId(serverId)) return null;
        var k = Registry.LocalMachine.OpenSubKey(ServersPath + "\\" + serverId, write);
        if (k is not null) return k;
        using var servers = Registry.LocalMachine.OpenSubKey(ServersPath);
        if (servers is null && serverId == LegacyId) return Registry.LocalMachine.OpenSubKey(KeyPath, write);   // not migrated yet
        return null;
    }

    /// <summary>
    /// Moves the one server of a PC set up before 2.2 (values directly under HKLM\SOFTWARE\SIRemote, token under Token) to Servers\legacy
    /// and Token\legacy, port and everything else unchanged. Safe to call again; does nothing without administrator rights.
    /// </summary>
    public static void MigrateIfNeeded()
    {
        try
        {
            using var root = Registry.LocalMachine.OpenSubKey(KeyPath, true);
            if (root is null) return;
            var names = new[] { "Hostname", "Label", "LocalPort", "InstalledOn", "LinkMode", "LinkHost", "LinkPort", "ServerFp" };
            var hasNew = false;
            using (var probe = root.OpenSubKey("Servers")) hasNew = probe is not null;
            if (!hasNew)
            {
                if (root.GetValue("Hostname") is not string h || !KeyCrypto.IsValidHost(h)) return;
                using (var dst = root.CreateSubKey("Servers\\" + LegacyId))
                {
                    CopyValues(root, dst, names);
                    CopyValues(root, dst, "AllowRemember");
                }
                Log.Write("the settings of this PC were moved to the multi-server layout");
            }
            // the token of the one server (idempotent: a leftover from an interrupted move is finished here)
            using (var oldTok = root.OpenSubKey("Token", true))
            {
                if (oldTok is not null && (oldTok.GetValue("DeviceId") is not null || oldTok.GetValue("ClientId") is not null))
                {
                    var vals = new[] { "ClientId", "ClientSecret", "DeviceId", "DeviceSecret" };
                    using (var dst = oldTok.CreateSubKey(LegacyId)) CopyValues(oldTok, dst, vals);
                    foreach (var v in vals) oldTok.DeleteValue(v, false);
                }
            }
            if (root.GetValue("Hostname") is not null)
            {
                foreach (var v in names) root.DeleteValue(v, false);
                root.DeleteValue("AllowRemember", false);
            }
        }
        catch (Exception e)
        {
            Log.Write($"the settings could not be moved to the multi-server layout ({e.GetType().Name}); they are read as they are");
        }
    }

    static void CopyValues(RegistryKey from, RegistryKey to, params string[] names)
    {
        foreach (var n in names)
        {
            var v = from.GetValue(n);
            if (v is not null) to.SetValue(n, v, from.GetValueKind(n));
        }
    }

    /// <summary>Stores this server's settings (creates or replaces its entry).</summary>
    public void Save()
    {
        if (!IsValidId(ServerId)) throw new InvalidOperationException("The server id is not valid.");
        MigrateIfNeeded();
        using var k = Registry.LocalMachine.CreateSubKey(ServersPath + "\\" + ServerId);
        k.SetValue("Hostname", Hostname);
        k.SetValue("Label", Label);
        k.SetValue("LocalPort", LocalPort, RegistryValueKind.DWord);
        k.SetValue("InstalledOn", InstalledOn);
        if (KeyId.Length > 0) k.SetValue("KeyId", KeyId);
        k.SetValue("LinkMode", IsDirect ? "direct" : "tunnel");
        if (IsDirect)
        {
            k.SetValue("LinkHost", LinkHost);
            k.SetValue("LinkPort", LinkPort, RegistryValueKind.DWord);
            k.SetValue("ServerFp", ServerFp);
            WriteBackup(k, LinkBackup);
        }
        else
        {
            k.DeleteValue("LinkHost", false);
            k.DeleteValue("LinkPort", false);
            k.DeleteValue("ServerFp", false);
            k.DeleteValue("LinkBackup", false);
        }
    }

    /// <summary>
    /// Stores how this PC should reach a server (from a key, the registration or a check-in). Direct: address, port and the
    /// pinned fingerprint. Tunnel: the mode, and the private connection's address when the answer carries a valid one.
    /// </summary>
    public static void SaveLink(string serverId, LinkInfo link)
    {
        using var k = OpenServerKey(serverId, true) ?? throw new InvalidOperationException("That server is not set up on this computer.");
        if (link.IsDirect)
        {
            k.SetValue("LinkMode", "direct");
            k.SetValue("LinkHost", link.Host ?? "");
            k.SetValue("LinkPort", link.Port, RegistryValueKind.DWord);
            k.SetValue("ServerFp", link.Fp ?? "");
            WriteBackup(k, link.Backup);
            return;
        }
        k.SetValue("LinkMode", "tunnel");
        k.DeleteValue("LinkHost", false);
        k.DeleteValue("LinkPort", false);
        k.DeleteValue("ServerFp", false);
        k.DeleteValue("LinkBackup", false);
        if (KeyCrypto.IsValidHost(link.Hostname)) k.SetValue("Hostname", link.Hostname!);
    }

    /// <summary>Removes one server: its settings and its token. (The connector service stops its connector within a few seconds.)</summary>
    public static void DeleteServer(string serverId)
    {
        if (!IsValidId(serverId)) return;
        MigrateIfNeeded();
        Registry.LocalMachine.DeleteSubKeyTree(ServersPath + "\\" + serverId, false);
        Registry.LocalMachine.DeleteSubKeyTree(TokenPath + "\\" + serverId, false);
    }

    /// <summary>Removes every server (settings and tokens) but keeps the other values of the SI Remote key.</summary>
    public static void DeleteAllServers()
    {
        Registry.LocalMachine.DeleteSubKeyTree(ServersPath, false);
        Registry.LocalMachine.DeleteSubKeyTree(TokenPath, false);
        using var root = Registry.LocalMachine.OpenSubKey(KeyPath, true);
        if (root is null) return;
        foreach (var v in new[] { "Hostname", "Label", "LocalPort", "InstalledOn", "LinkMode", "LinkHost", "LinkPort", "ServerFp", "LinkBackup", "AllowRemember" })
            root.DeleteValue(v, false);
    }

    /// <summary>Removes everything SI Remote keeps in the registry.</summary>
    public static void Delete() => Registry.LocalMachine.DeleteSubKeyTree(KeyPath, false);

    // ----- ports -----

    /// <summary>
    /// The loopback port for a server: the one it already has; else the first free port from 13389 up that no other server of this PC
    /// uses and nothing else is listening on. A port is never given to a second server while the first one exists.
    /// </summary>
    public static int AssignPort(string serverId, int preferred = FirstPort)
    {
        var all = LoadAll();
        if (all.FirstOrDefault(c => c.ServerId == serverId) is { } mine) return mine.LocalPort;
        var taken = all.Select(c => c.LocalPort).ToHashSet();
        var used = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Select(e => e.Port).ToHashSet();
        var start = preferred is >= 1024 and <= 65000 ? preferred : FirstPort;
        for (var p = start; p < start + 200; p++)
            if (!taken.Contains(p) && !used.Contains(p)) return p;
        throw new InvalidOperationException($"No free local port near {start}.");
    }

    // ----- names -----

    static readonly Regex HostLike = new(@"^[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)+(:\d+)?$|:\d{2,5}$", RegexOptions.Compiled);

    /// <summary>
    /// The server's name as a person sees it (window title). The label of the connection key; "SI Remote" when the label is
    /// empty or is really an address (the tunnel host name, 127.0.0.1, a host:port) so no address is ever shown.
    /// </summary>
    public string ShownName
    {
        get
        {
            var t = (Label ?? "").Trim();
            if (t.Length == 0) return "SI Remote";
            if (string.Equals(t, Hostname, StringComparison.OrdinalIgnoreCase)) return "SI Remote";
            if (t.Contains("127.0.0.1", StringComparison.Ordinal) || t.Contains("localhost", StringComparison.OrdinalIgnoreCase)) return "SI Remote";
            if (t.Contains(Secrets.Domain, StringComparison.OrdinalIgnoreCase)) return "SI Remote";
            if (HostLike.IsMatch(t)) return "SI Remote";
            return t;
        }
    }

    // ----- "Remember on this PC" (per server; null = all servers) -----

    /// <summary>True unless the SI Remote service switched "Remember on this PC" off (DWORD AllowRemember = 0; missing = allowed). Without an id: only when every server allows it.</summary>
    public static bool AllowRemember(string? serverId = null)
    {
        try
        {
            if (serverId is not null)
            {
                using var k = OpenServerKey(serverId, false);
                return !(k?.GetValue("AllowRemember") is int v && v == 0);
            }
            var all = LoadAll();
            return all.Count == 0 || all.All(c => AllowRemember(c.ServerId));
        }
        catch { return true; }
    }

    /// <summary>Writes AllowRemember of a server (service only). True when the stored value changed. Does nothing when the server is not set up.</summary>
    public static bool SetAllowRemember(string serverId, bool allow)
    {
        try
        {
            if (AllowRemember(serverId) == allow) return false;
            using var k = OpenServerKey(serverId, true);
            if (k is null) return false;
            k.SetValue("AllowRemember", allow ? 1 : 0, RegistryValueKind.DWord);
            return true;
        }
        catch { return false; }
    }

    // ----- 2.8: managed only (DWORD RdpAllowed = 0): an admin took remote desktop away; the PC keeps reporting and following the rules -----

    /// <summary>False when the SI Remote service said this PC is managed only for that server (no Connect, no remote screen). Missing = allowed.</summary>
    public static bool RdpAllowed(string serverId)
    {
        try
        {
            using var k = OpenServerKey(serverId, false);
            return !(k?.GetValue("RdpAllowed") is int v && v == 0);
        }
        catch { return true; }
    }

    /// <summary>Writes RdpAllowed of a server (service only). True when the stored value changed.</summary>
    public static bool SetRdpAllowed(string serverId, bool allow)
    {
        try
        {
            if (RdpAllowed(serverId) == allow) return false;
            using var k = OpenServerKey(serverId, true);
            if (k is null) return false;
            k.SetValue("RdpAllowed", allow ? 1 : 0, RegistryValueKind.DWord);
            return true;
        }
        catch { return false; }
    }

    // ----- 2.6 (FILES+PRINT): what this PC may share with a server (ShareTransfer, SharePrint = DWORD 0/1; ShareClipboard = on | text | off) -----

    /// <summary>The server's sharing defaults as last heard at a check-in; everything on when the server never said (a server older than 2.6).</summary>
    public static ShareInfo ShareOf(string serverId)
    {
        try
        {
            using var k = OpenServerKey(serverId, false);
            if (k is null) return ShareInfo.Default;
            var transfer = !(k.GetValue("ShareTransfer") is int t && t == 0);
            var print = !(k.GetValue("SharePrint") is int p && p == 0);
            var clip = (k.GetValue("ShareClipboard") as string ?? "on").Trim().ToLowerInvariant();
            return new ShareInfo(transfer, print, ShareInfo.IsClipboardWord(clip) ? clip : "on");
        }
        catch { return ShareInfo.Default; }
    }

    /// <summary>Writes a server's sharing defaults (service only). True when something changed. Does nothing when the server is not set up.</summary>
    public static bool SetShare(string serverId, ShareInfo share)
    {
        try
        {
            if (ShareOf(serverId) == share) return false;
            using var k = OpenServerKey(serverId, true);
            if (k is null) return false;
            k.SetValue("ShareTransfer", share.Transfer ? 1 : 0, RegistryValueKind.DWord);
            k.SetValue("SharePrint", share.Print ? 1 : 0, RegistryValueKind.DWord);
            k.SetValue("ShareClipboard", share.Clipboard);
            return true;
        }
        catch { return false; }
    }

    // ----- tokens and device registrations (one set per server) -----

    static RegistrySecurity ProtectedSecurity()
    {
        var sec = new RegistrySecurity();
        sec.SetAccessRuleProtection(true, false); // no inherited "Users: Read"
        sec.AddAccessRule(new RegistryAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            RegistryRights.FullControl, InheritanceFlags.ContainerInherit, PropagationFlags.None, AccessControlType.Allow));
        sec.AddAccessRule(new RegistryAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            RegistryRights.FullControl, InheritanceFlags.ContainerInherit, PropagationFlags.None, AccessControlType.Allow));
        return sec;
    }

    /// <summary>The (re)created protected key of a server's token; the Token key itself is created once with the protected permissions and its sub keys inherit them.</summary>
    static RegistryKey CreateTokenKey(string serverId)
    {
        if (!IsValidId(serverId)) throw new InvalidOperationException("The server id is not valid.");
        MigrateIfNeeded();
        using (Registry.LocalMachine.CreateSubKey(TokenPath, RegistryKeyPermissionCheck.ReadWriteSubTree, ProtectedSecurity())) { }
        Registry.LocalMachine.DeleteSubKeyTree(TokenPath + "\\" + serverId, false);
        return Registry.LocalMachine.CreateSubKey(TokenPath + "\\" + serverId, RegistryKeyPermissionCheck.ReadWriteSubTree);
    }

    /// <summary>A server's token key; for "legacy" before the move the old Token key itself.</summary>
    static RegistryKey? OpenTokenKey(string serverId, bool write)
    {
        if (!IsValidId(serverId)) return null;
        var k = Registry.LocalMachine.OpenSubKey(TokenPath + "\\" + serverId, write);
        if (k is not null) return k;
        if (serverId != LegacyId) return null;
        var old = Registry.LocalMachine.OpenSubKey(TokenPath, write);
        if (old is not null && (old.GetValue("DeviceId") is not null || old.GetValue("ClientId") is not null)) return old;
        old?.Dispose();
        return null;
    }

    /// <summary>Stores a server's service token where standard users on this PC cannot read it.</summary>
    public static void SaveToken(string serverId, string? clientId, string? secret, string? deviceId = null)
    {
        using var k = CreateTokenKey(serverId);
        if (!string.IsNullOrEmpty(clientId) && !string.IsNullOrEmpty(secret))
        {
            k.SetValue("ClientId", clientId);
            k.SetValue("ClientSecret", secret);
        }
        if (deviceId is not null) k.SetValue("DeviceId", deviceId);
    }

    /// <summary>
    /// Stores a server's registration of this PC (and, for the private tunnel, its service token) where standard users cannot read it.
    /// <paramref name="clientId"/> and <paramref name="clientSecret"/> are empty for a direct server.
    /// </summary>
    public static void SaveDevice(string serverId, string deviceId, string deviceSecret, string? clientId, string? clientSecret)
    {
        using var k = CreateTokenKey(serverId);
        if (!string.IsNullOrEmpty(clientId) && !string.IsNullOrEmpty(clientSecret))
        {
            k.SetValue("ClientId", clientId);
            k.SetValue("ClientSecret", clientSecret);
        }
        k.SetValue("DeviceId", deviceId);
        k.SetValue("DeviceSecret", deviceSecret);
    }

    /// <summary>Adds a service token to the protected key of a server that is already registered (switch from direct to the tunnel).</summary>
    public static bool StoreToken(string serverId, string clientId, string clientSecret)
    {
        try
        {
            using var k = OpenTokenKey(serverId, true);
            if (k is null) return false;
            k.SetValue("ClientId", clientId);
            k.SetValue("ClientSecret", clientSecret);
            return true;
        }
        catch { return false; }
    }

    /// <summary>This PC's registration with a server's SI Remote service (v3 keys and later).</summary>
    public static (string Id, string Secret)? LoadDevice(string serverId)
    {
        try
        {
            using var k = OpenTokenKey(serverId, false);
            if (k?.GetValue("DeviceId") is not string id) return null;
            // PCs set up before 2.0 kept the registration secret as the token's secret
            var secret = k.GetValue("DeviceSecret") as string ?? k.GetValue("ClientSecret") as string;
            return string.IsNullOrEmpty(secret) ? null : (id, secret);
        }
        catch { return null; }
    }

    public static (string Id, string Secret)? LoadToken(string serverId)
    {
        try
        {
            using var k = OpenTokenKey(serverId, false);
            return k?.GetValue("ClientId") is string id && k.GetValue("ClientSecret") is string s ? (id, s) : null;
        }
        catch { return null; }
    }
}

/// <summary>Opens the remote desktop (used by the hotkey, the desktop shortcuts and the “Open now” button).</summary>
internal static class Launcher
{
    public static bool PortListening(int port) =>
        IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e => e.Port == port);

    public static string RdpContent(int port) => RdpContent(port, ShareInfo.Default, null);

    /// <summary>
    /// 2.6 (FILES+PRINT): the .rdp lines with the server's sharing defaults: redirectclipboard / redirectprinters per the settings and, when files are
    /// allowed and the transfer drive is mapped (<paramref name="transferDrive"/> = "T:"), only that drive (drivestoredirect:s:T:); else no drives.
    /// All three are settings Microsoft documents for .rdp files.
    /// </summary>
    public static string RdpContent(int port, ShareInfo share, string? transferDrive) => string.Join("\r\n",
        $"full address:s:127.0.0.1:{port}",
        "gatewayusagemethod:i:0",
        "gatewayprofileusagemethod:i:1",
        "authentication level:i:2",
        "prompt for credentials:i:0",
        "screen mode id:i:2",
        "redirectclipboard:i:" + (share.ClipboardOn ? "1" : "0"),
        "redirectprinters:i:" + (share.Print ? "1" : "0"),
        "drivestoredirect:s:" + (share.Transfer && transferDrive is { Length: > 0 } ? transferDrive : ""),
        "autoreconnection enabled:i:1",
        "displayconnectionbar:i:0",
        "pinconnectionbar:i:0",
        "use multimon:i:0",
        // Only settings that Microsoft documents for .rdp files: no network/bandwidth measuring phase at the start, bulk compression,
        // no sound over the link, efficient video, a sharp picture (the session follows the window size instead of being stretched), CredSSP.
        "networkautodetect:i:0",
        "bandwidthautodetect:i:0",
        "compression:i:1",
        "audiomode:i:2",
        "videoplaybackmode:i:1",
        "smart sizing:i:0",
        "dynamic resolution:i:1",
        "enablecredsspsupport:i:1",
        "");

    /// <summary>
    /// Opens the remote desktop in SI Remote's own window (it runs on a thread of its own, so this can be called from a button or --open);
    /// falls back to mstsc.exe when that window cannot start. With a server id that server opens (an unknown id is treated as none).
    /// With no id: one server on this PC opens as before; with several, the window opens on the one used last and shows the sign-in
    /// screen with the server list so the person can pick (a saved sign-in is then one click, not automatic).
    /// </summary>
    public static void Open(string? serverId = null) => OpenCore(serverId, false);

    /// <summary>The hotkey: the server used last, connecting with the saved sign-in at once when there is one.</summary>
    public static void OpenLast() => OpenCore(null, true);

    /// <summary>
    /// 2.6 RAPP: a Desktop shortcut "&lt;App&gt; - &lt;server&gt;" was opened: the sign-in window of that server, which then shows only that program as a
    /// window of its own (RemoteApp). The app comes from the cache the connector service keeps (apps-&lt;server&gt;.json); when the server no longer
    /// publishes it, the person is told and the shortcut is left for the service to remove at the next check-in.
    /// </summary>
    public static void OpenApp(string serverId, string appId)
    {
        var all = ClientConfig.LoadAll();
        var cfg = all.FirstOrDefault(c => string.Equals(c.ServerId, serverId, StringComparison.OrdinalIgnoreCase));
        if (cfg is null)
        {
            MessageBox.Show("That server is no longer set up on this computer.", "SI Remote", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (!ClientConfig.RdpAllowed(cfg.ServerId)) { ManagedOnlyNotice(cfg); return; }
        var app = RemoteAppCache.Find(cfg.ServerId, appId);
        if (app is null)
        {
            MessageBox.Show($"This app is no longer published on {cfg.ShownName}. Ask your administrator, or open the whole desktop with the SI Remote shortcut.",
                "SI Remote", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        ClientConfig.SetLastServer(cfg.ServerId);
        if (RdpWindow.BringForward(cfg))
        {
            // one connection per server at a time: a second session from the same PC would take over the first (Windows allows one session per person)
            MessageBox.Show($"SI Remote is already connected to {cfg.ShownName}. Close that window first, then open {app.Name} again.",
                "SI Remote", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        try
        {
            RdpWindow.Launch(cfg, false, app);
        }
        catch (Exception e)
        {
            Log.Write($"the window for a published app did not start ({e.GetType().Name})");
            MessageBox.Show($"SI Remote could not open {app.Name}. Please restart this computer or contact your IT team.", "SI Remote", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    static void OpenCore(string? serverId, bool quick)
    {
        var all = ClientConfig.LoadAll();
        if (all.Count == 0)
        {
            MessageBox.Show("SI Remote is not set up on this computer.", "SI Remote", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var cfg = serverId is null ? null : all.FirstOrDefault(c => string.Equals(c.ServerId, serverId, StringComparison.OrdinalIgnoreCase));
        // 2.8: servers for which this PC is managed only are not opened (no remote screen); the others still are
        var open = all.Where(c => ClientConfig.RdpAllowed(c.ServerId)).ToList();
        if (cfg is not null && !ClientConfig.RdpAllowed(cfg.ServerId)) { ManagedOnlyNotice(cfg); return; }
        if (cfg is null && open.Count == 0) { ManagedOnlyNotice(all[0]); return; }
        var choose = false;
        if (cfg is null)
        {
            var last = ClientConfig.LastServerId;
            cfg = open.FirstOrDefault(c => c.ServerId == last) ?? open[0];
            choose = !quick && open.Count > 1;
        }
        ClientConfig.SetLastServer(cfg.ServerId);
        if (RdpWindow.BringForward(cfg)) return;
        // The window opens at once and shows "Connecting..."; starting the connector service and waiting for its local port is done
        // inside the window, in the background (it says so itself when the connector does not come up).
        try
        {
            RdpWindow.Launch(cfg, choose);
            return;
        }
        catch (Exception e)
        {
            Log.Write($"SI Remote's own window did not start ({e.GetType().Name})");
        }
        if (!StartMstsc(cfg))
            MessageBox.Show("SI Remote could not open the remote desktop. Please restart this computer or contact your IT team.",
                "SI Remote", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    /// <summary>2.8: said when a managed-only PC is asked to open the remote screen (hotkey, an old shortcut).</summary>
    static void ManagedOnlyNotice(ClientConfig cfg) =>
        MessageBox.Show($"This PC is looked after by your administrator through SI Remote, but it does not open the remote screen of {cfg.ShownName}. " +
            "Ask your administrator if you need it.", "SI Remote", MessageBoxButtons.OK, MessageBoxIcon.Information);

    /// <summary>
    /// The old way: mstsc.exe with a .rdp file for the given server (its own local port). The file is written fresh every time (in this
    /// person's temp folder, so it works for standard users and always has the current lines; it holds no password). False when it could not be started.
    /// </summary>
    public static bool StartMstsc(ClientConfig cfg)
    {
        try
        {
            var rdp = Path.Combine(Path.GetTempPath(), "SIRemote-" + cfg.ServerId + ".rdp");
            var share = ClientConfig.ShareOf(cfg.ServerId);   // 2.6: the same sharing as SI Remote's own window would use
            File.WriteAllText(rdp, RdpContent(cfg.LocalPort, share, share.Transfer ? Transfer.Prepare() : null));
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "mstsc.exe"), $"\"{rdp}\"") { UseShellExecute = false })?.Dispose();
            return true;
        }
        catch (Exception e)
        {
            Log.Write($"mstsc did not start ({e.GetType().Name})");
            return false;
        }
    }
}

/// <summary>Windows service that keeps the connections to the office servers open (one connector per server, each on its own local port).</summary>
internal sealed class ConnectorService : ServiceBase
{
    Thread? worker;
    volatile bool stopping;
    /// <summary>Set to make the supervisor look at the stored settings at once instead of at its next round.</summary>
    readonly AutoResetEvent wake = new(false);
    readonly Dictionary<string, Runner> runners = new();
    readonly object runnersGate = new();
    static readonly object TunnelFileGate = new();

    // state of the check-in loop
    readonly Dictionary<string, string> lastStatus = new();
    readonly Dictionary<string, string> usbWanted = new();   // the USB setting each server last asked for
    string? failedUsb;
    bool certProblemLogged;
    bool noServersLogged;
    /// <summary>Ends the sign-in pipe (<see cref="SignInBridge"/>) when the service stops.</summary>
    readonly CancellationTokenSource bridgeCts = new();
    /// <summary>Servers whose sign-in screen brand is being fetched right now (one fetch at a time per server).</summary>
    readonly HashSet<string> brandFetching = new();

    public ConnectorService()
    {
        ServiceName = ClientConfig.ServiceName;
        CanStop = true;
        CanShutdown = true;
    }

    protected override void OnStart(string[] args)
    {
        Log.FilePath = Path.Combine(ClientConfig.DataDir, "connector.log");
        try { ClientConfig.MigrateIfNeeded(); }
        catch (Exception e) { Log.Write($"settings: {e.GetType().Name}"); }
        ClientUpdater.CleanUp();   // 2.4: installers of this version or older are removed
        UpdateNotice.AtServiceStart();   // 2.7: "updating" → "updated" (this is the new version) or "failed"; a stale "waiting" goes
        worker = new Thread(Run) { IsBackground = true, Name = "connector supervisor" };
        worker.Start();
        // the pipe the sign-in window uses for what needs this PC's registration (the password pre-check of tunnel servers)
        _ = Task.Run(() => SignInBridge.RunAsync(bridgeCts.Token));
    }

    /// <summary>Looks at the stored servers every few seconds: starts a connector for each, restarts the one whose settings changed, stops the ones removed.</summary>
    void Run()
    {
        _ = Task.Run(PingLoop);
        while (!stopping)
        {
            try { Reconcile(); }
            catch (Exception e) { Log.Write($"connector supervisor: {e.GetType().Name}"); }
            wake.WaitOne(3000);
        }
    }

    static string Signature(ClientConfig c)
    {
        var tok = c.IsDirect ? null : ClientConfig.LoadToken(c.ServerId);
        var tokenHash = tok is { } t ? (t.Id + "/" + t.Secret).GetHashCode() : 0;
        return $"{c.ConnectionMode}|{c.Hostname}|{c.LocalPort}|{c.LinkHost}|{c.LinkPort}|{c.ServerFp}|{string.Join(",", c.LinkBackup)}|{tokenHash}";
    }

    void Reconcile()
    {
        var servers = ClientConfig.LoadAll();
        lock (runnersGate)
        {
            if (stopping) return;
            if (servers.Count == 0)
            {
                if (!noServersLogged) Log.Write("no configuration found; waiting");
                noServersLogged = true;
            }
            else noServersLogged = false;
            var wanted = servers.Select(s => s.ServerId).ToHashSet();
            foreach (var gone in runners.Keys.Where(id => !wanted.Contains(id)).ToList())
            {
                Log.Write($"[{gone}] server removed; its connector is stopped");
                runners[gone].Stop();
                runners.Remove(gone);
            }
            foreach (var cfg in servers)
            {
                var sig = Signature(cfg);
                if (runners.TryGetValue(cfg.ServerId, out var running))
                {
                    if (running.Signature == sig && running.IsAlive) continue;
                    Log.Write($"[{cfg.ServerId}] settings changed; its connector is restarted");
                    running.Stop();
                    runners.Remove(cfg.ServerId);
                }
                var next = new Runner(cfg, sig);
                runners[cfg.ServerId] = next;
                next.Start();
            }
        }
    }

    void StopAll()
    {
        lock (runnersGate)
        {
            foreach (var r in runners.Values) r.Stop();
            runners.Clear();
        }
    }

    /// <summary>The connector of one server (direct link or private tunnel) on its own thread, until stopped.</summary>
    sealed class Runner
    {
        public readonly ClientConfig Cfg;
        public readonly string Signature;
        readonly CancellationTokenSource cts = new();
        Thread? thread;
        Process? child;

        public Runner(ClientConfig cfg, string signature)
        {
            Cfg = cfg;
            Signature = signature;
        }

        public bool IsAlive => thread is not null && thread.IsAlive;

        string Tag => $"[{Cfg.ServerId}] ";

        public void Start()
        {
            thread = new Thread(Loop) { IsBackground = true, Name = "connector " + Cfg.ServerId };
            thread.Start();
        }

        public void Stop()
        {
            try { cts.Cancel(); } catch { }
            try { child?.Kill(true); } catch { }
            try { thread?.Join(4000); } catch { }
        }

        void Loop()
        {
            while (!cts.IsCancellationRequested)
            {
                if (Cfg.IsLocalOnly) { Pause(60_000); continue; }   // 4.4.1: an organisation entry has no server; check-ins run elsewhere
                if (Cfg.IsDirect)
                {
                    if (!Cfg.LinkValid) { Log.Write(Tag + "the direct connection settings are incomplete; waiting for the next check-in"); Pause(30_000); continue; }
                    RunDirect();
                }
                else RunTunnel();
                Pause(5000);
            }
        }

        void Pause(int ms)
        {
            for (var i = 0; i < ms / 250 && !cts.IsCancellationRequested; i++) Thread.Sleep(250);
        }

        /// <summary>The direct link, in this process, until stopped.</summary>
        void RunDirect()
        {
            try
            {
                if (cts.IsCancellationRequested) return;
                Log.Write(Tag + "connector started: direct link");
                DirectConnector.RunAsync(Cfg, cts.Token).GetAwaiter().GetResult();
                Log.Write(Tag + "connector stopped");
            }
            catch (Exception e) { Log.Write(Tag + $"connector error: {e.Message}"); }
        }

        /// <summary>The private tunnel: the connection program runs as a child process.</summary>
        void RunTunnel()
        {
            try
            {
                lock (TunnelFileGate)
                {
                    if (!File.Exists(ClientConfig.TunnelPath)) Env.ExtractTunnelBinary(ClientConfig.TunnelPath);
                }
                var psi = new ProcessStartInfo(ClientConfig.TunnelPath,
                    $"access rdp --hostname {Cfg.Hostname} --url rdp://127.0.0.1:{Cfg.LocalPort} --loglevel info")
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                };
                // Passed through the environment so the secret never shows on a command line.
                if (ClientConfig.LoadToken(Cfg.ServerId) is { } tok)
                {
                    psi.Environment["TUNNEL_SERVICE_TOKEN_ID"] = tok.Id;
                    psi.Environment["TUNNEL_SERVICE_TOKEN_SECRET"] = tok.Secret;
                }
                var p = Process.Start(psi) ?? throw new InvalidOperationException("The connection program did not start");
                child = p;
                // Product and company names in the program's own messages are replaced, so the log stays neutral.
                var tag = Tag;
                p.OutputDataReceived += (_, e) => { if (e.Data is not null) Log.Write(tag + Env.Scrub(e.Data)); };
                p.ErrorDataReceived += (_, e) => { if (e.Data is not null) Log.Write(tag + Env.Scrub(e.Data)); };
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                Log.Write(Tag + $"connector started (pid {p.Id}) for {Cfg.Hostname} on 127.0.0.1:{Cfg.LocalPort}");
                if (cts.IsCancellationRequested) { try { p.Kill(true); } catch { } }
                p.WaitForExit();
                Log.Write(Tag + $"connector exited ({p.ExitCode})");
            }
            catch (Exception e) { Log.Write(Tag + $"connector error: {e.Message}"); }
        }
    }

    /// <summary>
    /// The SI Remote service says how this PC should reach the server. When that differs from what is stored, store it and switch
    /// to the other connection without a restart. A PC that is told to use the tunnel but has no token yet waits for the next check-in.
    /// </summary>
    void ApplyLink(ClientConfig cfg, LinkInfo link)
    {
        var id = cfg.ServerId;
        var tag = $"[{id}] ";
        if (link.IsDirect)
        {
            var same = cfg.IsDirect && string.Equals(cfg.LinkHost, link.Host, StringComparison.OrdinalIgnoreCase)
                && cfg.LinkPort == link.Port && string.Equals(cfg.ServerFp, link.Fp ?? "", StringComparison.OrdinalIgnoreCase)
                && string.Join(",", cfg.LinkBackup).Equals(string.Join(",", link.Backup ?? Array.Empty<string>()), StringComparison.OrdinalIgnoreCase);   // 4.4.1: a missing fingerprint is stored as ""
            if (same) return;
            ClientConfig.SaveLink(id, link);
            Log.Write(tag + (cfg.IsDirect ? "the direct link details changed; using the new ones" : "switching to the direct link"));
            wake.Set();
            return;
        }

        var hasToken = ClientConfig.LoadToken(id) is not null;
        var offered = !string.IsNullOrEmpty(link.TokenId) && !string.IsNullOrEmpty(link.TokenSecret);
        var newHostname = link.Hostname is not null && !string.Equals(link.Hostname, cfg.Hostname, StringComparison.OrdinalIgnoreCase);
        var needsSwitch = cfg.IsDirect;
        var needsToken = !hasToken && offered;
        if (!needsSwitch && !needsToken && !newHostname) return;

        if (needsSwitch && link.Hostname is null)
        {
            Log.Write(tag + "asked to use the private tunnel, but its address is not known yet; trying again at the next check-in");
            return;
        }
        if (needsSwitch && !hasToken && !offered)
        {
            Log.Write(tag + "asked to use the private tunnel, but this PC has no access yet; trying again at the next check-in");
            return;
        }
        if (needsSwitch)
        {
            try
            {
                lock (TunnelFileGate)
                {
                    if (!File.Exists(ClientConfig.TunnelPath)) Env.ExtractTunnelBinary(ClientConfig.TunnelPath);
                }
            }
            catch (Exception e)
            {
                Log.Write(tag + $"the private connection program is not available; staying on the direct link ({e.GetType().Name})");
                return;
            }
        }
        if (offered && !ClientConfig.StoreToken(id, link.TokenId!, link.TokenSecret!))
        {
            Log.Write(tag + "this PC's access could not be stored; trying again at the next check-in");
            return;
        }
        ClientConfig.SaveLink(id, link);
        Log.Write(tag + (needsSwitch ? "switching to the private tunnel" : "the private tunnel details changed; using the new ones"));
        wake.Set();
    }

    /// <summary>USB drive setting rank: block is stricter than read only, which is stricter than allow.</summary>
    static int UsbRank(string mode) => mode == UsbPolicy.Block ? 2 : mode == UsbPolicy.ReadOnly ? 1 : 0;

    /// <summary>The strictest of the given USB settings (the PC has one setting, so with several servers the most restrictive wins).</summary>
    public static string MostRestrictiveUsb(IEnumerable<string> modes)
    {
        var best = UsbPolicy.Allow;
        foreach (var m in modes)
            if (UsbPolicy.IsMode(m) && UsbRank(m) > UsbRank(best)) best = m;
        return best;
    }

    /// <summary>
    /// Tells every SI Remote service this PC is still in use (shown as "last seen" in the admin window), and applies what the services
    /// answer with: the USB drive setting (the most restrictive of all servers' answers), the hotkey, "Remember on this PC", and how
    /// each server is reached. A service also says when to check in again (sooner while an admin is changing things).
    /// When a service cannot be reached nothing changes for it: its last USB answer still counts and the hotkey keeps its last value.
    /// </summary>
    async Task PingLoop()
    {
        while (!stopping)
        {
            var wait = Registration.DefaultPingSeconds;
            try
            {
                var servers = ClientConfig.LoadAll();
                var ids = servers.Select(s => s.ServerId).ToHashSet();
                foreach (var gone in usbWanted.Keys.Where(k => !ids.Contains(k)).ToList()) usbWanted.Remove(gone);
                foreach (var gone in lastStatus.Keys.Where(k => !ids.Contains(k)).ToList()) lastStatus.Remove(gone);

                string? certFp = null;
                var certTried = false;
                int? shortest = null;
                var hurry = false;
                foreach (var cfg in servers)
                {
                    if (stopping) break;
                    try
                    {
                        if (ClientConfig.LoadDevice(cfg.ServerId) is not { } d) continue;
                        if (!certTried)
                        {
                            certTried = true;
                            try { certFp = DirectIdentity.EnsureCertificate(); }
                            catch (Exception e)
                            {
                                if (!certProblemLogged) Log.Write($"this PC's certificate could not be prepared ({e.GetType().Name})");
                                certProblemLogged = true;
                            }
                        }
                        bool? hasToken = !cfg.IsDirect && ClientConfig.LoadToken(cfg.ServerId) is null ? false : null;
                        var (devReport, devAck) = DeviceState.Outgoing(cfg.ServerId);   // 2.6 DEVICE: the inventory/lock/shots report and the commands run since last time
                        var answer = await Registration.PingAsync(d.Id, d.Secret, UsbPolicy.Current(), AppInfo.Version, certFp, cfg.ConnectionMode, hasToken,
                            appsRev: RemoteAppCache.CachedRev(cfg.ServerId), deviceReport: devReport, deviceAck: devAck);
                        if (answer is null) continue;
                        DeviceHistory.Delivered(cfg.ServerId);   // 2.9: the browser visits this check-in carried have arrived
                        CareSpool.Delivered(cfg.ServerId);       // 2.9: and the care requests
                        if (HandleAnswer(cfg, answer) is { } next) shortest = shortest is null ? next : Math.Min(shortest.Value, next);
                        if (answer.Update is { } offer && answer.Status != "unknown") ClientUpdater.Offer(offer, d);   // 2.4
                        try { DeviceState.Apply(cfg, answer); } catch (Exception de) { Log.Write($"[{cfg.ServerId}] device rules: {de.GetType().Name}"); }   // 2.6
                    }
                    catch (Exception e)
                    {
                        Log.Write($"[{cfg.ServerId}] check-in error: {Redact.Text(e.Message)}");
                    }
                }

                if (ClientConfig.WriteHotkeyFile()) Log.Write($"hotkey is now {ClientConfig.HotkeyText} (as the administrator chose)");

                if (usbWanted.Count > 0)
                {
                    var usb = MostRestrictiveUsb(usbWanted.Values);
                    if (usb != UsbPolicy.Current())
                    {
                        if (UsbPolicy.Apply(usb))
                        {
                            Log.Write($"USB drives set to {usb} as the administrator chose");
                            failedUsb = null;
                            hurry = true; // report the new setting back soon, so the admin window stops waiting for this PC
                        }
                        else if (failedUsb != usb)
                        {
                            Log.Write($"USB drives could not be fully set to {usb}; trying again at the next check-in");
                            failedUsb = usb;
                        }
                    }
                }
                if (shortest is { } secs) wait = Math.Clamp(secs, 10, 900);
                if (hurry) wait = 10;
                try { if (DeviceState.WriteDirective()) Log.Write("device rules changed; the helper will pick them up"); }   // 2.6: one directive for the per-user helper
                catch (Exception e) { Log.Write($"device directive: {e.GetType().Name}"); }
                try { DeviceState.ApplyWebFilter(); }   // 2.9: the website content filter (the SYSTEM service writes the hosts file)
                catch (Exception e) { Log.Write($"website filter: {e.GetType().Name}"); }
                try { DeviceHistory.Tick(servers.Select(c => c.ServerId).ToList()); }   // 2.9: new browser visits, every 15 minutes, for every server this PC is set up with
                catch (Exception e) { Log.Write($"browser history: {e.GetType().Name}"); }
                try { await DeviceState.FlushSpoolAsync(servers, CancellationToken.None); }   // 2.6: upload the screenshots the helper spooled
                catch (Exception e) { Log.Write($"screenshots upload: {e.GetType().Name}"); }
                try { ClientUpdater.Tick(servers); }   // 2.4: installs a downloaded update when no remote screen is open
                catch (Exception e) { Log.Write($"update check: {e.GetType().Name}"); }
            }
            catch (Exception e)
            {
                Log.Write($"check-in error: {Redact.Text(e.Message)}");
            }
            for (var i = 0; i < wait && !stopping; i++) await Task.Delay(1000);
        }
    }

    /// <summary>Applies one server's check-in answer. Returns the number of seconds it asked to wait, if it said.</summary>
    int? HandleAnswer(ClientConfig cfg, PingAnswer answer)
    {
        var id = cfg.ServerId;
        var tag = $"[{id}] ";
        lastStatus.TryGetValue(id, out var before);
        if (answer.Status != before)
        {
            if (answer.Status == "blocked") Log.Write(tag + "this PC has been blocked by the administrator; connections will be refused");
            else if (answer.Status == "active" && before == "blocked") Log.Write(tag + "this PC has been allowed again by the administrator");
            else if (answer.Status == "unknown") Log.Write(tag + "the SI Remote service no longer knows this PC; its USB setting keeps its last value");
            lastStatus[id] = answer.Status;
        }
        // 2.8: managed only — no Connect: the Desktop shortcuts of this server go (and come back when remote desktop is allowed again)
        if (answer.Rdp is { } rdp && answer.Status != "unknown" && ClientConfig.SetRdpAllowed(id, rdp))
        {
            Log.Write(tag + (rdp ? "remote desktop is allowed again by the administrator" : "this PC is now managed only: it reports and follows the rules, but does not open the remote screen"));
            try
            {
                if (!rdp)
                {
                    Shortcuts.RemoveUser(id);
                    RemoteAppCache.Forget(id);
                    if (ClientConfig.LoadAll().All(c => !ClientConfig.RdpAllowed(c.ServerId))) Shortcuts.RemoveUser(null);
                }
                else Shortcuts.CreateUser(null, null);
            }
            catch (Exception e) { Log.Write(tag + $"shortcuts: {e.GetType().Name}"); }
        }
        if (answer.Remember is { } remember && ClientConfig.SetAllowRemember(id, remember))
            Log.Write(tag + (remember ? "people may save their Windows sign-in on this PC again" : "saving a Windows sign-in on this PC is switched off by the administrator"));
        if (answer.Link is { } link)
        {
            try { ApplyLink(cfg, link); }
            catch (Exception e) { Log.Write(tag + $"connection settings: {Redact.Text(e.Message)}"); }
        }
        if (answer.Hotkey is { } hotkey && hotkey != cfg.Hotkey)
        {
            try { ClientConfig.SaveHotkey(id, hotkey); }
            catch (Exception e) { Log.Write(tag + $"the hotkey could not be stored ({e.GetType().Name})"); }
        }
        // 2.6 (FILES+PRINT): the server's sharing defaults, kept per server for the remote-screen window
        if (answer.Share is { } share && answer.Status != "unknown" && ClientConfig.SetShare(id, share))
            Log.Write(tag + $"sharing: files {(share.Transfer ? "on" : "off")}, printing {(share.Print ? "on" : "off")}, copy and paste {share.Clipboard}");
        if (answer.Usb is { } usbMode && answer.Status != "unknown") usbWanted[id] = usbMode;
        if (answer.BrandRev is { } brandRev && answer.Status != "unknown") RefreshBrand(cfg, brandRev);
        // 2.6 RAPP: the published apps came with the answer (the cached revision differed): cache them and bring the Desktop shortcuts in step
        if (answer.Apps is { } apps && answer.Status == "active" && ClientConfig.RdpAllowed(id))   // 2.8: a managed-only PC gets no app shortcuts
        {
            try
            {
                var note = RemoteAppCache.Apply(cfg, apps, answer.AppsRev ?? apps.Select(a => a.Rev).DefaultIfEmpty(0).Max());
                if (note.Length > 0) Log.Write(tag + note);
            }
            catch (Exception e) { Log.Write(tag + $"published apps: {e.GetType().Name}"); }
        }
        return answer.Next is { } next ? Math.Clamp(next, 10, 900) : null;
    }

    /// <summary>
    /// 2.3: the check-in said which revision of the sign-in screen brand the server has. When the cached one differs, the brand is fetched in
    /// the background and cached in %ProgramData%\SIRemote\brand-&lt;id&gt;.json for the sign-in window (shown from the cache when offline).
    /// </summary>
    void RefreshBrand(ClientConfig cfg, int rev)
    {
        var id = cfg.ServerId;
        if (BrandCache.CachedRev(id) == rev && (rev != 0 || File.Exists(BrandCache.PathFor(id)))) return;
        lock (brandFetching)
        {
            if (!brandFetching.Add(id)) return;
        }
        _ = Task.Run(async () =>
        {
            try
            {
                if (ClientConfig.LoadDevice(id) is not { } d) return;
                var brand = await Registration.FetchBrandingAsync(d.Id, d.Secret, rev, cfg.ShownName);
                if (brand is null) return;
                if (BrandCache.Save(id, brand)) Log.Write($"[{id}] the sign-in screen brand was updated (revision {brand.Rev})");
                else Log.Write($"[{id}] the sign-in screen brand could not be stored");
            }
            catch (Exception e)
            {
                Log.Write($"[{id}] sign-in screen brand: {e.GetType().Name}");
            }
            finally
            {
                lock (brandFetching) brandFetching.Remove(id);
            }
        });
    }

    protected override void OnStop()
    {
        stopping = true;
        wake.Set();
        try { bridgeCts.Cancel(); } catch { }
        worker?.Join(8000);
        StopAll();
    }

    protected override void OnShutdown() => OnStop();
}

/// <summary>Hidden per-user process that listens for the hotkey the administrator chose (Ctrl+Alt+Q until one is set).</summary>
internal sealed class HotkeyWindow : NativeWindow, IDisposable
{
    const int WmHotkey = 0x0312;
    const int HotkeyId = 0x5152;
    const uint ModNoRepeat = 0x4000;

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    readonly System.Windows.Forms.Timer reload = new() { Interval = 30_000 };
    string registeredText = "";
    string refusedText = "";

    /// <summary>True while a hotkey is registered.</summary>
    public bool Registered { get; private set; }
    /// <summary>The hotkey that is registered now ("" = none).</summary>
    public string Current => Registered ? registeredText : "";

    public HotkeyWindow()
    {
        CreateHandle(new CreateParams { Parent = new IntPtr(-3) }); // message-only window
        Refresh();
        reload.Tick += (_, _) => Refresh();
        reload.Start();
    }

    /// <summary>
    /// Reads the hotkey text again and registers it when it changed. When another program already uses the new key the old one stays
    /// registered (and the refusal is logged once).
    /// </summary>
    public void Refresh()
    {
        string text;
        try { text = ClientConfig.HotkeyText; }
        catch { return; }
        if (Registered && text == registeredText) return;
        if (!HotkeySpec.TryParse(text, out var mods, out var vk))
        {
            if (text != refusedText) Log.Write($"the hotkey {text} is not allowed; keeping the old one");
            refusedText = text;
            return;
        }
        var hadOld = Registered;
        var oldText = registeredText;
        if (hadOld) UnregisterHotKey(Handle, HotkeyId);
        if (RegisterHotKey(Handle, HotkeyId, mods | ModNoRepeat, vk))
        {
            Registered = true;
            registeredText = text;
            refusedText = "";
            Log.Write($"hotkey {text} registered");
            return;
        }
        if (text != refusedText) Log.Write($"the hotkey {text} is used by another program; {(hadOld ? "keeping " + oldText : "none is registered yet")}");
        refusedText = text;
        Registered = false;
        registeredText = "";
        if (hadOld && HotkeySpec.TryParse(oldText, out var oldMods, out var oldVk) && RegisterHotKey(Handle, HotkeyId, oldMods | ModNoRepeat, oldVk))
        {
            Registered = true;
            registeredText = oldText;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmHotkey && m.WParam == (IntPtr)HotkeyId)
        {
            try { Launcher.OpenLast(); } catch (Exception e) { MessageBox.Show(e.Message, "SI Remote"); }
        }
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        reload.Stop();
        reload.Dispose();
        UnregisterHotKey(Handle, HotkeyId);
        DestroyHandle();
    }

    public static void RunLoop()
    {
        using var mutex = new Mutex(true, @"Local\SIRemoteHotkey", out var first);
        if (!first || ClientConfig.Load() is null) return;
        using var w = new HotkeyWindow();
        if (!w.Registered)
        {
            // keeps running: the administrator may choose another key, which is picked up within 30 seconds
            MessageBox.Show($"{ClientConfig.HotkeyText.Replace("+", " + ")} is already used by another program, so SI Remote cannot use it. " +
                "Ask your administrator to choose another key.", "SI Remote", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        Application.Run();
    }
}

internal static class ClientInstaller
{
    const string RunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    const string RunValue = "SIRemoteHotkey";
    /// <summary>Starts the USB drive notice helper (--usb-watch) at every sign-in, for every person who uses this PC.</summary>
    const string UsbRunValue = "SIRemoteUsb";
    /// <summary>2.6: starts the device-control helper (--device) at every sign-in (banner, screenshots, theft lock, countdown).</summary>
    const string DeviceRunValue = "SIRemoteDevice";

    /// <summary>
    /// First setup of this PC with a key: replaces whatever SI Remote setup was here (all servers are unregistered and removed) and
    /// installs with this one server. Reports 1 = files, 2 = service, 3 = hotkey, 4 = done. To keep the servers already set up use <see cref="AddServer"/>.
    /// </summary>
    public static Task<ClientConfig> InstallAsync(ClientKey key, IProgress<int> step) =>
        SetUpAsync(key, true, (s, _) => step.Report(s));

    /// <summary>
    /// Adds a server with its key, or replaces the entry of the same server (same id, or the "legacy" entry of the same address): this PC
    /// is registered with that server, the entry gets its own local port (an existing entry keeps its port), and the connector service
    /// starts its connector within a few seconds. Other servers keep working: the service is NOT restarted, running sessions stay up
    /// (a stopped service is started). When SI Remote is not installed yet this does the full first installation.
    /// Progress: 1 = registering, 2 = service, 3 = hotkey, 4 = done, with a short text. Needs administrator rights.
    /// </summary>
    public static Task<ClientConfig> AddServer(ClientKey key, Action<int, string>? progress) => SetUpAsync(key, false, progress);

    /// <summary>The id a key's server gets on this PC: the server id of the key (if it is made of letters, digits, "-" and "_"), else a short fingerprint of the key's address.</summary>
    static string ServerIdOf(ClientKey key)
    {
        if (ClientConfig.IsValidId(key.s)) return key.s!;
        var basis = key.m == "direct" ? (key.a ?? "") + ":" + key.q : key.h;
        return "k" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(basis ?? ""))).Substring(0, 12).ToLowerInvariant();
    }

    /// <summary>The existing entry a key belongs to: same id; or the one server set up before 2.2 ("legacy") when the key points to the same server address.</summary>
    static ClientConfig? FindExisting(List<ClientConfig> all, ClientKey key, string id)
    {
        var same = all.FirstOrDefault(c => string.Equals(c.ServerId, id, StringComparison.OrdinalIgnoreCase)
            || (c.KeyId.Length > 0 && string.Equals(c.KeyId, id, StringComparison.OrdinalIgnoreCase)));
        if (same is not null) return same;
        var old = all.FirstOrDefault(c => c.ServerId == ClientConfig.LegacyId && c.KeyId.Length == 0);
        if (old is null) return null;
        if (key.m == "direct")
            return old.IsDirect && key.a is not null && string.Equals(old.LinkHost, key.a, StringComparison.OrdinalIgnoreCase) ? old : null;
        return !old.IsDirect && string.Equals(old.Hostname, key.h, StringComparison.OrdinalIgnoreCase) ? old : null;
    }

    static async Task<ClientConfig> SetUpAsync(ClientKey key, bool replaceAll, Action<int, string>? progress)
    {
        void Report(int step, string text) { try { progress?.Invoke(step, text); } catch { /* a progress display must not stop the setup */ } }

        Report(1, "Registering this PC");
        var id = ServerIdOf(key);
        Log.Write($"{(replaceAll ? "installing" : "adding a server")} {id} for {key.h} ({key.n})");
        try { ClientConfig.MigrateIfNeeded(); } catch (Exception e) { Log.Write($"settings: {e.GetType().Name}"); }
        var existing = ClientConfig.LoadAll();
        var replaced = replaceAll ? null : FindExisting(existing, key, id);
        // the installed program and service are kept only when they are this version (an older one does not know several servers)
        bool installedBefore;
        using (var sc = Svc.Find(ClientConfig.ServiceName))
            installedBefore = !replaceAll && sc is not null && File.Exists(ClientConfig.ExePath) && ClientInstaller.InstalledVersion() == AppInfo.Version;

        EnrollResult? reg = null;
        if (key.v >= 3)
        {
            // replacing an earlier setup: this PC's registrations with the servers that are going away
            foreach (var old in replaceAll ? existing : (replaced is null ? new List<ClientConfig>() : new List<ClientConfig> { replaced }))
                if (ClientConfig.LoadDevice(old.ServerId) is { } oldDevice) await Registration.RemoveAsync(oldDevice.Id, oldDevice.Secret);
            string? certFp = null;
            try { certFp = await Task.Run(() => DirectIdentity.EnsureCertificate()); }
            catch (Exception ex)
            {
                // a PC that uses the private tunnel works without it; a direct PC cannot
                if (key.m == "direct") throw new InvalidOperationException("Could not prepare this PC's secure identity. Run the setup as an administrator and try again.");
                Log.Write($"this PC's certificate could not be prepared ({ex.GetType().Name})");
            }
            reg = await Registration.EnrollAsync(key.s!, key.e!, certFp);
            Log.Write($"this PC is registered as {reg.DeviceId}");
        }

        // How this PC will connect: what the key says, refined by what the SI Remote service answered at registration.
        var mode = key.m == "direct" ? "direct" : "tunnel";
        var linkHost = key.a ?? "";
        var linkPort = key.q ?? 0;
        var linkFp = key.f ?? "";
        var hostname = key.h;
        if (reg?.Link is { } answered)
        {
            if (answered.IsDirect) { mode = "direct"; linkHost = answered.Host ?? ""; linkPort = answered.Port; linkFp = answered.Fp ?? ""; }
            else { mode = "tunnel"; if (answered.Hostname is not null) hostname = answered.Hostname; }
        }
        var direct = mode == "direct";
        // 4.4.1: an organisation key joins the PC with no server (managed only); its placeholder address has no certificate to check
        var localOnly = direct && KeyCrypto.IsLocalOnlyHost(linkHost);
        if (localOnly) Log.Write("this key is an organisation key: the PC joins as managed only, with no server to connect to");
        if (direct && !localOnly && (!KeyCrypto.IsValidAddress(linkHost) || linkPort < 1 || linkPort > 65535 || !LinkInfo.IsFp(linkFp)))
            throw new InvalidOperationException("The key does not say where the server is. Ask for a new key.");

        var full = replaceAll || !installedBefore;   // the program files and the service are (re)installed
        if (full)
        {
            await Svc.StopAndDeleteAsync(ClientConfig.ServiceName);
            KillOtherInstances();
            KillOurTunnel(); // a copy left running would lock the file we are about to replace
        }
        var cfg = await Task.Run(() =>
        {
            Directory.CreateDirectory(ClientConfig.InstallDir);
            Directory.CreateDirectory(ClientConfig.DataDir);
            if (full)
            {
                var self = Environment.ProcessPath!;
                if (!string.Equals(Path.GetFullPath(self), Path.GetFullPath(ClientConfig.ExePath), StringComparison.OrdinalIgnoreCase))
                    File.Copy(self, ClientConfig.ExePath, true);
                RemoveOldPrograms();
            }
            // a direct server needs no connection program; one that is already there is left alone (other tunnels may be using it)
            if (!direct && (full || !File.Exists(ClientConfig.TunnelPath))) Env.ExtractTunnelBinary(ClientConfig.TunnelPath);
            if (replaceAll)
            {
                ClientConfig.DeleteAllServers();
            }
            var port = replaced is not null ? replaced.LocalPort : ClientConfig.AssignPort(id, key.p);
            var entryId = replaced?.ServerId ?? id;
            var c = new ClientConfig(hostname, key.n, port, DateTime.Now.ToString("d MMM yyyy"))
            {
                ServerId = entryId,
                KeyId = replaced is not null && entryId != id ? id : "",
                LinkMode = mode, LinkHost = direct ? linkHost : "", LinkPort = direct ? linkPort : 0, ServerFp = direct ? linkFp : "",
            };
            c.Save();
            if (reg is not null)
            {
                if (reg.Link is { } stored) ClientConfig.SaveLink(entryId, stored);
                // a direct server has no service token
                if (direct) ClientConfig.SaveDevice(entryId, reg.DeviceId, reg.DeviceSecret, null, null);
                else ClientConfig.SaveDevice(entryId, reg.DeviceId, reg.DeviceSecret, reg.ClientId, reg.ClientSecret);
            }
            else ClientConfig.SaveToken(entryId, key.ci, key.cs);
            try { File.WriteAllText(ClientConfig.RdpPathFor(entryId), Launcher.RdpContent(port)); } catch { /* the window does not need the file */ }
            if (localOnly) ClientConfig.SetRdpAllowed(entryId, false);   // 4.4.1: no Connect button, no shortcut, before the first check-in says so
            Log.Write($"server {entryId} saved; local port {port}; {(localOnly ? "managed only (organisation key)" : direct ? "direct link" : "private tunnel")}");
            return ClientConfig.Load(entryId) ?? c;
        });

        Report(2, "Starting the connection");
        if (full)
        {
            var (code, output) = await Proc.RunAsync(Proc.Sc,
                $"create {ClientConfig.ServiceName} binPath= \"\\\"{ClientConfig.ExePath}\\\" --service\" start= auto DisplayName= \"SI Remote Connector\"");
            if (code != 0) throw new InvalidOperationException($"Could not create the background service:\n{output}");
            await Proc.RunAsync(Proc.Sc, $"description {ClientConfig.ServiceName} \"Keeps the SI Remote connection to the office server open.\"");
            await Proc.RunAsync(Proc.Sc, $"failure {ClientConfig.ServiceName} reset= 86400 actions= restart/5000/restart/5000/restart/30000");
        }
        using (var s = Svc.Find(ClientConfig.ServiceName) ?? throw new InvalidOperationException("Service was not created."))
        {
            if (s.Status != ServiceControllerStatus.Running && s.Status != ServiceControllerStatus.StartPending) s.Start();
        }
        if (!await Svc.WaitForStatusAsync(ClientConfig.ServiceName, ServiceControllerStatus.Running, 30))
            throw new InvalidOperationException("The SI Remote Connector service did not start.");
        // a running service looks at its settings every few seconds and starts (or restarts) this server's connector by itself
        // (4.4.1: a managed-only entry has no connector and opens no port)
        for (var i = 0; i < 60 && !localOnly && !Launcher.PortListening(cfg.LocalPort); i++) await Task.Delay(500);
        if (!localOnly && !Launcher.PortListening(cfg.LocalPort))
            throw new InvalidOperationException($"The connector did not open local port {cfg.LocalPort}. See {Path.Combine(ClientConfig.DataDir, "connector.log")}.");

        Report(3, "Setting up the hotkey");
        if (full)
        {
            using (var k = Registry.LocalMachine.CreateSubKey(RunKey))
            {
                k.SetValue(RunValue, $"\"{ClientConfig.ExePath}\" --hotkey");
                k.SetValue(UsbRunValue, $"\"{ClientConfig.ExePath}\" --usb-watch");
                k.SetValue(DeviceRunValue, $"\"{ClientConfig.ExePath}\" --device");
            }
            DeviceSpool.EnsureDir();   // 2.6: the per-user helper may drop screenshots here
            Shortcuts.EnsureCare();    // 2.9: "SI Remote Care" on the desktop
            Process.Start(new ProcessStartInfo(ClientConfig.ExePath, "--hotkey") { UseShellExecute = false })?.Dispose();
            StartUsbWatch();
            StartDevice();
            Log.Write("hotkey registered");
        }
        ClientConfig.WriteHotkeyFile();
        Report(4, "Done");
        return cfg;
    }

    /// <summary>
    /// Removes one server from this PC: this PC is unregistered from it, its entry and token are deleted (its connector stops within a
    /// few seconds, the other servers keep running) and its saved sign-in of the current Windows user is forgotten. Desktop shortcuts are
    /// the caller's (Shortcuts.RemoveUser). When it is the last server, SI Remote is uninstalled from this PC completely.
    /// </summary>
    public static async Task RemoveServer(string serverId)
    {
        var all = ClientConfig.LoadAll();
        var target = all.FirstOrDefault(c => string.Equals(c.ServerId, serverId, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("That server is not set up on this computer.");
        if (all.Count == 1)
        {
            await UninstallAsync();
            return;
        }
        Log.Write($"removing server {target.ServerId}");
        if (ClientConfig.LoadDevice(target.ServerId) is { } dev) await Registration.RemoveAsync(dev.Id, dev.Secret);
        SavedSignIn.Forget(target.ServerId);
        BrandCache.Forget(target.ServerId);
        RemoteAppCache.Forget(target.ServerId);   // 2.6 RAPP: its cache, icons and app shortcuts
        ClientConfig.DeleteServer(target.ServerId);
        ClientConfig.WriteHotkeyFile();
        try { File.Delete(ClientConfig.RdpPathFor(target.ServerId)); } catch { }
        for (var i = 0; i < 20 && Launcher.PortListening(target.LocalPort); i++) await Task.Delay(500);
        Log.Write($"server {target.ServerId} removed");
    }

    /// <summary>Starts the USB drive notice helper in this session now (after this it starts at every sign-in).</summary>
    static void StartUsbWatch()
    {
        try
        {
            Process.Start(new ProcessStartInfo(ClientConfig.ExePath, "--usb-watch") { UseShellExecute = false })?.Dispose();
        }
        catch (Exception e)
        {
            Log.Write($"the USB drive notice helper did not start: {e.Message}");
        }
    }

    /// <summary>2.6: starts the device-control helper in this session now (after this it starts at every sign-in).</summary>
    static void StartDevice()
    {
        try { Process.Start(new ProcessStartInfo(ClientConfig.ExePath, "--device") { UseShellExecute = false })?.Dispose(); }
        catch (Exception e) { Log.Write($"the device-control helper did not start: {e.Message}"); }
    }

    /// <summary>Version of SI Remote installed on this PC, read from the installed program.</summary>
    public static string? InstalledVersion()
    {
        try
        {
            if (!File.Exists(ClientConfig.ExePath)) return null;
            var v = FileVersionInfo.GetVersionInfo(ClientConfig.ExePath);
            return $"{v.FileMajorPart}.{v.FileMinorPart}";
        }
        catch { return null; }
    }

    /// <summary>
    /// True when something of SI Remote is on this PC: its settings, its service or its program folder. The Uninstall… button of the
    /// first screen shows only then, so a PC that never had SI Remote (or has been cleaned) has no button that does nothing.
    /// </summary>
    public static bool IsPresent()
    {
        try
        {
            if (ClientConfig.Load() is not null || Directory.Exists(ClientConfig.InstallDir)) return true;
            using var s = Svc.Find(ClientConfig.ServiceName);
            return s is not null;
        }
        catch { return false; }
    }

    /// <summary>
    /// Installs this version over the existing one. Keeps every server, this PC's registrations and their access tokens.
    /// <paramref name="silent"/> (2.4, <c>--update-silent</c> started by the connector service as SYSTEM): the per-user helpers are started again
    /// in every signed-in session instead of in this one, which has no desktop.
    /// </summary>
    public static async Task UpdateAsync(bool silent = false)
    {
        if (ClientConfig.LoadAll().Count == 0) throw new InvalidOperationException("SI Remote is not set up on this computer.");
        Log.Write($"updating to {AppInfo.Version}");
        using (var s = Svc.Find(ClientConfig.ServiceName))
        {
            if (s is null) throw new InvalidOperationException("The SI Remote Connector service is missing. Uninstall, then set up again with the key.");
            if (s.Status != ServiceControllerStatus.Stopped) try { s.Stop(); } catch (Exception e) { Log.Write($"stop: {e.Message}"); }
        }
        await Svc.WaitForStatusAsync(ClientConfig.ServiceName, ServiceControllerStatus.Stopped, 30);
        KillOtherInstances();
        KillOurTunnel();
        // a PC set up before 2.2: its one server moves to the multi-server layout while the service is stopped
        try { ClientConfig.MigrateIfNeeded(); } catch (Exception e) { Log.Write($"settings: {e.GetType().Name}"); }
        var servers = ClientConfig.LoadAll();
        var anyTunnel = servers.Any(c => !c.IsDirect);
        await Task.Run(() =>
        {
            var self = Environment.ProcessPath!;
            if (!string.Equals(Path.GetFullPath(self), Path.GetFullPath(ClientConfig.ExePath), StringComparison.OrdinalIgnoreCase))
            {
                for (var i = 0; ; i++)
                {
                    try { File.Copy(self, ClientConfig.ExePath, true); break; }
                    catch (IOException) when (i < 20) { Thread.Sleep(500); }
                }
            }
            // only a PC that uses the private tunnel somewhere needs the connection program (a direct PC gets it later, if it is switched)
            if (anyTunnel && !Env.TunnelBinaryUpToDate(ClientConfig.TunnelPath)) Env.ExtractTunnelBinary(ClientConfig.TunnelPath);
            else if (!anyTunnel && File.Exists(ClientConfig.TunnelPath) && !Env.TunnelBinaryUpToDate(ClientConfig.TunnelPath)) Env.ExtractTunnelBinary(ClientConfig.TunnelPath);
            RemoveOldPrograms(); // earlier versions kept the connection program under another name
        });
        using (var s = Svc.Find(ClientConfig.ServiceName)!) s.Start();
        if (!await Svc.WaitForStatusAsync(ClientConfig.ServiceName, ServiceControllerStatus.Running, 30))
            throw new InvalidOperationException("The SI Remote Connector did not start again.");
        for (var i = 0; i < 60 && servers.Any(c => !c.IsLocalOnly && !Launcher.PortListening(c.LocalPort)); i++) await Task.Delay(500);   // 4.4.1: a managed-only entry opens no port
        // Versions before 1.6 had no USB drive notice helper: register it, so it starts at every sign-in from now on. 2.6 registers the device helper too.
        using (var k = Registry.LocalMachine.CreateSubKey(RunKey))
        {
            k.SetValue(UsbRunValue, $"\"{ClientConfig.ExePath}\" --usb-watch");
            k.SetValue(DeviceRunValue, $"\"{ClientConfig.ExePath}\" --device");
        }
        DeviceSpool.EnsureDir();
        Shortcuts.EnsureCare();   // 2.9
        if (silent) ClientUpdater.RestartHelpersInSessions();
        else
        {
            Process.Start(new ProcessStartInfo(ClientConfig.ExePath, "--hotkey") { UseShellExecute = false })?.Dispose();
            StartUsbWatch();
            StartDevice();
        }
        Log.Write("update complete");
    }

    public static async Task UninstallAsync()
    {
        Log.Write("uninstalling");
        foreach (var server in ClientConfig.LoadAll())
            if (ClientConfig.LoadDevice(server.ServerId) is { } dev) await Registration.RemoveAsync(dev.Id, dev.Secret);
        using (var k = Registry.LocalMachine.OpenSubKey(RunKey, true))
        {
            k?.DeleteValue(RunValue, false);
            k?.DeleteValue(UsbRunValue, false);
            k?.DeleteValue(DeviceRunValue, false);
        }
        KillOtherInstances();
        await Svc.StopAndDeleteAsync(ClientConfig.ServiceName);
        await MeshHelp.Remove();   // 4.7: the Remote help agent
        // After the service has stopped (so it cannot apply a setting again) and before the settings key is deleted (it holds the mode).
        UsbPolicy.Reset();
        KillOurTunnel();
        DirectIdentity.RemoveAll();   // this PC's certificate and key
        ClientConfig.Delete();
        try { File.Delete(ClientConfig.RdpPath); } catch { }
        try { File.Delete(ClientConfig.HotkeyPath); } catch { }
        BrandCache.ForgetAll();
        DeviceDirective.Clear();   // 2.6: the device directive, the screenshot spool and the helper's report
        try { WebFilter.Clear(); } catch (Exception e) { Log.Write($"website filter: not removed at uninstall ({e.GetType().Name})"); }   // 2.9: the website filter comes out of the hosts file
        RemoteAppCache.ForgetAll();   // 2.6 RAPP
        try { if (Directory.Exists(ClientUpdater.Dir)) Directory.Delete(ClientUpdater.Dir, true); } catch { }   // 2.4: downloaded installers
        try
        {
            foreach (var f in Directory.GetFiles(ClientConfig.DataDir, "connect-*.rdp")) { try { File.Delete(f); } catch { } }
        }
        catch { }
        try { Shortcuts.RemoveAllUser(); }
        catch (Exception e) { Log.Write($"desktop shortcuts: {e.GetType().Name}"); }
        try { File.Delete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SIRemote", "last-server.txt")); } catch { }
        Log.Write(SavedSignIn.ForgetAll()
            ? "removed the saved sign-ins of the current Windows user; saved sign-ins of other users on this PC are left"
            : "the current Windows user has no saved sign-in; saved sign-ins of other users on this PC are left");

        var self = Environment.ProcessPath!;
        if (self.StartsWith(ClientConfig.InstallDir, StringComparison.OrdinalIgnoreCase))
        {
            try { File.Delete(ClientConfig.TunnelPath); } catch { }
            Process.Start(new ProcessStartInfo("cmd.exe", $"/c ping 127.0.0.1 -n 3 >nul & rmdir /s /q \"{ClientConfig.InstallDir}\"")
            { UseShellExecute = false, CreateNoWindow = true });
        }
        else
        {
            for (var i = 0; i < 10; i++)
            {
                try { if (Directory.Exists(ClientConfig.InstallDir)) Directory.Delete(ClientConfig.InstallDir, true); break; }
                catch { await Task.Delay(500); }
            }
        }
        Log.Write("uninstalled");
    }

    static bool IsOurExe(string file) =>
        Path.GetFileName(file).Equals(Path.GetFileName(ClientConfig.ExePath), StringComparison.OrdinalIgnoreCase);

    /// <summary>Ends the connection program started from this install, under any file name an earlier version used.
    /// A copy left running would lock the file that is about to be replaced.</summary>
    static void KillOurTunnel()
    {
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    if (p.Id == Environment.ProcessId) continue;
                    if (p.MainModule?.FileName is not { } f) continue;
                    if (!f.StartsWith(ClientConfig.InstallDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || IsOurExe(f)) continue;
                    p.Kill(true);
                    p.WaitForExit(5000);
                    Log.Write($"ended {Path.GetFileName(f)} (pid {p.Id})");
                }
                catch { /* protected or already gone */ }
            }
        }
    }

    /// <summary>Deletes connection programs left in the install folder by earlier versions (any .exe that is not ours).</summary>
    static void RemoveOldPrograms()
    {
        try
        {
            foreach (var f in Directory.GetFiles(ClientConfig.InstallDir, "*.exe"))
            {
                if (IsOurExe(f) || Path.GetFileName(f).Equals(Env.TunnelFile, StringComparison.OrdinalIgnoreCase)) continue;
                try { File.Delete(f); Log.Write($"removed old program {Path.GetFileName(f)}"); }
                catch (Exception e) { Log.Write($"could not remove {Path.GetFileName(f)}: {e.Message}"); }
            }
        }
        catch (Exception e) { Log.Write($"old programs: {e.Message}"); }
    }

    static void KillOtherInstances()
    {
        foreach (var p in Process.GetProcessesByName("SIRemote"))
        {
            if (p.Id == Environment.ProcessId) continue;
            try { p.Kill(); p.WaitForExit(3000); } catch { }
        }
    }
}

/// <summary>What the SI Remote service answered to a check-in. <see cref="Usb"/>, <see cref="Next"/>, <see cref="Hotkey"/> and <see cref="BrandRev"/> are null when it did not say.</summary>
internal sealed record PingAnswer(string Status, string? Usb, int? Next, bool? Remember = null, LinkInfo? Link = null, string? Hotkey = null, int? BrandRev = null, UpdateOffer? Update = null)
{
    /// <summary>2.6 (FILES+PRINT): share:{transfer,print,clipboard} — the server's sharing defaults for every PC; null when the service did not say.</summary>
    public ShareInfo? Share { get; init; }
    /// <summary>2.8: rdp:false = managed only (no Connect for this server); null from a service older than 2.8.</summary>
    public bool? Rdp { get; init; }
    /// <summary>2.6 (RAPP): the published apps of the server, sent only when this PC's cached revision differs; null when the answer carried no list.</summary>
    public List<RemoteAppInfo>? Apps { get; init; }
    /// <summary>2.6 (RAPP): the revision of that list as the service holds it; null from an older service.</summary>
    public long? AppsRev { get; init; }
    /// <summary>2.6 (DEVICE): the device-control rules this PC should apply; null when Local control is off for the server or this PC is not active.</summary>
    public DeviceRules? Rules { get; init; }
    /// <summary>2.9: a remote-help session an admin asked for (null = none).</summary>
    public AssistOffer? Assist { get; init; }
    /// <summary>2.9: the states of this PC's care requests as a JSON array (null when the answer carried none).</summary>
    public string? CareJson { get; init; }
    /// <summary>2.6 (DEVICE): the device commands this PC still has to run; null/empty when there are none.</summary>
    public IReadOnlyList<DeviceCommand>? Commands { get; init; }
}

/// <summary>
/// 2.6: what this PC may share with a server (the server's defaults; a person's own choices are enforced on the server): the transfer folder as a drive,
/// the PC's printers, and copy and paste ("on" = everything, "text" = text and pictures but no files, "off"). Stored per server in the registry by the
/// connector service, read by the remote-screen window before it connects.
/// </summary>
internal sealed record ShareInfo(bool Transfer, bool Print, string Clipboard)
{
    public static readonly ShareInfo Default = new(true, true, "on");
    public bool ClipboardOn => Clipboard != "off";
    public static bool IsClipboardWord(string? w) => w is "on" or "text" or "off";

    /// <summary>Reads share:{...} from a check-in answer; null when it is not an object. Parts that are missing or odd take the defaults.</summary>
    public static ShareInfo? Parse(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object) return null;
        var transfer = !(e.TryGetProperty("transfer", out var t) && t.ValueKind == JsonValueKind.False);
        var print = !(e.TryGetProperty("print", out var pr) && pr.ValueKind == JsonValueKind.False);
        var clip = Jx.Str(e, "clipboard").Trim().ToLowerInvariant();
        return new ShareInfo(transfer, print, IsClipboardWord(clip) ? clip : "on");
    }
}

/// <summary>
/// How a server's sign-in screen looks (set by its administrators in the console): name, colour, welcome line, logo (a data URL, png or jpeg,
/// at most 150 KB). <see cref="Rev"/> goes up on every change; the check-in answer carries the current one, and the PC fetches the rest when it differs.
/// </summary>
internal sealed record BrandInfo(string Name, string Color, string Welcome, string Logo, int Rev)
{
    public const string DefaultColor = "#1F4E9C";
    public const string DefaultWelcome = "Sign in to continue";

    /// <summary>The brand of a server nobody has set up: its name, the SI Remote blue, no logo.</summary>
    public static BrandInfo Default(string serverName) => new(serverName, DefaultColor, DefaultWelcome, "", 0);

    /// <summary>"#rrggbb".</summary>
    public static bool IsColor(string? c)
    {
        if (c is null || c.Length != 7 || c[0] != '#') return false;
        for (var i = 1; i < 7; i++)
            if (!Uri.IsHexDigit(c[i])) return false;
        return true;
    }

    /// <summary>A png or jpeg data URL of at most 150 KB of image data (about 200 KB of text); anything else is no logo.</summary>
    public static bool IsLogo(string? logo)
    {
        if (string.IsNullOrEmpty(logo) || logo.Length > 220_000) return false;
        if (!logo.StartsWith("data:image/png;base64,", StringComparison.Ordinal) && !logo.StartsWith("data:image/jpeg;base64,", StringComparison.Ordinal)) return false;
        var comma = logo.IndexOf(',');
        for (var i = comma + 1; i < logo.Length; i++)
        {
            var ch = logo[i];
            if (!(char.IsAsciiLetterOrDigit(ch) || ch == '+' || ch == '/' || ch == '=')) return false;
        }
        return true;
    }

    /// <summary>Reads a brand object (the service's answer or the cached file). Values that are not usable fall back to the defaults. Null when it is not an object.</summary>
    public static BrandInfo? Parse(JsonElement e, string serverName)
    {
        if (e.ValueKind != JsonValueKind.Object) return null;
        var name = Jx.Str(e, "name").Trim();
        if (name.Length == 0 || name.Length > 60) name = serverName;
        var color = Jx.Str(e, "color").Trim();
        if (!IsColor(color)) color = DefaultColor;
        var welcome = Jx.Str(e, "welcome").Trim();
        if (welcome.Length == 0 || welcome.Length > 200) welcome = DefaultWelcome;
        var logo = Jx.Str(e, "logo");
        if (!IsLogo(logo)) logo = "";
        var rev = (int)Math.Clamp(Jx.Long(e, "rev") ?? 0, 0, int.MaxValue);
        return new BrandInfo(name, color, welcome, logo, rev);
    }

    public Dictionary<string, object?> ToJson() => new()
    {
        ["name"] = Name, ["color"] = Color, ["welcome"] = Welcome, ["logo"] = Logo, ["rev"] = Rev,
    };
}

/// <summary>
/// The brand of every server, cached in %ProgramData%\SIRemote\brand-&lt;server id&gt;.json: written by the connector service after a check-in
/// said the brand changed, read by the sign-in window (any user of this PC) so the screen looks right when the service cannot be reached.
/// </summary>
internal static class BrandCache
{
    public static string PathFor(string serverId) => Path.Combine(ClientConfig.DataDir, "brand-" + SafeId(serverId) + ".json");

    static string SafeId(string id)
    {
        var chars = (id ?? "").Select(c => char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_' ? c : '_').ToArray();
        var s = new string(chars);
        return s.Length == 0 ? "x" : (s.Length > 64 ? s.Substring(0, 64) : s);
    }

    /// <summary>The cached brand of a server, or the default one (its name, the SI Remote blue) when there is none or the file is not readable.</summary>
    public static BrandInfo Load(ClientConfig cfg)
    {
        try
        {
            var path = PathFor(cfg.ServerId);
            if (!File.Exists(path)) return BrandInfo.Default(cfg.ShownName);
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return BrandInfo.Parse(doc.RootElement, cfg.ShownName) ?? BrandInfo.Default(cfg.ShownName);
        }
        catch
        {
            return BrandInfo.Default(cfg.ShownName);
        }
    }

    /// <summary>The revision of the cached brand (0 = none).</summary>
    public static int CachedRev(string serverId)
    {
        try
        {
            var path = PathFor(serverId);
            if (!File.Exists(path)) return 0;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return (int)Math.Clamp(Jx.Long(doc.RootElement, "rev") ?? 0, 0, int.MaxValue);
        }
        catch { return 0; }
    }

    /// <summary>Writes the brand of a server (service only). False when it could not be written.</summary>
    public static bool Save(string serverId, BrandInfo brand)
    {
        var path = PathFor(serverId);
        var tmp = path + ".tmp";
        try
        {
            Directory.CreateDirectory(ClientConfig.DataDir);
            File.WriteAllText(tmp, JsonSerializer.Serialize(brand.ToJson()));
            File.Move(tmp, path, true);
            return true;
        }
        catch
        {
            try { File.Delete(tmp); } catch { }
            return false;
        }
    }

    /// <summary>Removes the cached brand of a server (when the server is removed).</summary>
    public static void Forget(string serverId)
    {
        try { File.Delete(PathFor(serverId)); } catch { }
        try { File.Delete(PathFor(serverId) + ".tmp"); } catch { }
    }

    /// <summary>Removes every cached brand (uninstall).</summary>
    public static void ForgetAll()
    {
        try
        {
            if (!Directory.Exists(ClientConfig.DataDir)) return;
            foreach (var f in Directory.GetFiles(ClientConfig.DataDir, "brand-*.json*")) { try { File.Delete(f); } catch { } }
        }
        catch { }
    }
}

/// <summary>
/// The answer of the password pre-check (the server's listener in-band for a direct server, the SI Remote service for a tunnel server).
/// <see cref="Code"/>: "ok", or "wrong|locked|paused|blocked|hours|pc|mustchange|disabled|busy|error" (2.4.2: "busy" = the account is signed in from
/// another PC and the server refuses a second session); "none" when no answer could be read at all
/// (an older server, or the server could not be reached), which is not a refusal: the connection then goes ahead as it did before 2.3.
/// </summary>
internal sealed record AuthCheckResult(bool Ok, string Code, string Text, int? RetryAfter)
{
    public static readonly AuthCheckResult NoAnswer = new(false, "none", "", null);
    public static readonly AuthCheckResult ServerError = new(false, "error", "The server did not answer. Try again.", null);

    public bool IsRefusal => !Ok && Code != "none";
    /// <summary>The server asks this PC to wait (paused / blocked), with a time.</summary>
    public bool IsWait => Code is "paused" or "blocked";

    /// <summary>The plain sentence for a code, as the contract words it. The server's own text wins when it sent one.</summary>
    public static string Sentence(string code, string? serverText, int? retryAfter)
    {
        var t = (serverText ?? "").Trim();
        if (t.Length > 0 && t.Length <= 300) return t;
        return code switch
        {
            "wrong" => "The user name or password is wrong.",
            "locked" => "This account is locked. Ask your administrator.",
            "mustchange" => "Your password must be changed. Ask your administrator to set a new one.",
            "disabled" => "This account is disabled. Ask your administrator.",
            "hours" => "You cannot sign in at this time.",
            "pc" => "This PC is not allowed for this user.",
            "busy" => "This account is already signed in from another PC. Sign out there first, or ask your administrator.",
            "paused" => retryAfter is { } p ? $"Too many wrong passwords from this PC. Try again in {WaitText(p)}." : "Too many wrong passwords from this PC. Try again later.",
            "blocked" => retryAfter is { } b ? $"This PC is blocked for now. Try again in {WaitText(b)}, or ask your administrator." : "This PC is blocked. Ask your administrator.",
            "error" => "The server did not answer. Try again.",
            _ => "The sign-in could not be checked. Try again.",
        };
    }

    /// <summary>"45 seconds", "1 minute", "15 minutes", "2 hours".</summary>
    public static string WaitText(int seconds)
    {
        if (seconds < 60) return seconds == 1 ? "1 second" : $"{seconds} seconds";
        if (seconds < 3600) { var m = (seconds + 29) / 60; return m == 1 ? "1 minute" : $"{m} minutes"; }
        var h = (seconds + 1799) / 3600;
        return h == 1 ? "1 hour" : $"{h} hours";
    }

    /// <summary>Reads one answer line. Null when the line is not an answer at all (not JSON, no "ok").</summary>
    public static AuthCheckResult? Parse(string? line)
    {
        if (string.IsNullOrWhiteSpace(line) || line.Length > 8192) return null;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("ok", out var okValue)) return null;
            if (okValue.ValueKind == JsonValueKind.True) return new AuthCheckResult(true, "ok", "", null);
            if (okValue.ValueKind != JsonValueKind.False) return null;
            var code = Jx.Str(root, "code").Trim().ToLowerInvariant();
            if (code is not ("wrong" or "locked" or "paused" or "blocked" or "hours" or "pc" or "mustchange" or "disabled" or "busy" or "error")) code = "error";
            int? retry = null;
            if (Jx.Num(root, "retryAfter") is double r && r >= 1 && r <= 86400 * 7) retry = (int)Math.Ceiling(r);
            // the server's sentence is shown as it is, but never a web address and never something very long
            var text = Redact.Text(Jx.Str(root, "text")).Replace("\r", " ").Replace("\n", " ").Trim();
            if (text.Length > 300) text = "";
            return new AuthCheckResult(false, code, Sentence(code, text, retry), retry);
        }
        catch
        {
            return null;
        }
    }

    public Dictionary<string, object?> ToJson()
    {
        var d = new Dictionary<string, object?> { ["ok"] = Ok };
        if (!Ok)
        {
            d["code"] = Code;
            d["text"] = Text;
            if (RetryAfter is { } r) d["retryAfter"] = r;
        }
        return d;
    }
}

/// <summary>
/// The line between the sign-in window (any user of this PC) and the connector service: a named pipe, \\.\pipe\SIRemote-signin. The window
/// cannot use the PC's registration with the SI Remote service itself (that lives where only SYSTEM and administrators read), so the service
/// makes the calls that need it: the password pre-check of a tunnel server. One JSON line in, one JSON line out, then the pipe closes.
/// Request: {"t":"authcheck","server":"&lt;id&gt;","user":"…","password":"…","pc":"&lt;hardware id&gt;"}; answer: the pre-check answer (see <see cref="AuthCheckResult"/>).
/// Nothing is logged that contains the password.
/// </summary>
internal static class SignInBridge
{
    public const string PipeName = "SIRemote-signin";
    const int MaxLine = 16 * 1024;
    const int MaxClients = 8;
    static int clients;

    // ----- the window's side -----

    /// <summary>
    /// Asks the service to check a sign-in with the SI Remote service (tunnel servers). <see cref="AuthCheckResult.NoAnswer"/> when the
    /// service is not running or does not have the pipe yet (an older service), so the caller can go on as before 2.3.
    /// </summary>
    public static async Task<AuthCheckResult> AuthCheckAsync(string serverId, string user, string password, string pc, CancellationToken ct)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            connectCts.CancelAfter(TimeSpan.FromSeconds(5));
            await pipe.ConnectAsync(connectCts.Token);
            var request = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["t"] = "authcheck", ["server"] = serverId, ["user"] = user, ["password"] = password, ["pc"] = pc,
            });
            var bytes = Encoding.UTF8.GetBytes(request + "\n");
            await pipe.WriteAsync(bytes, ct);
            await pipe.FlushAsync(ct);
            using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            readCts.CancelAfter(TimeSpan.FromSeconds(40));
            var line = await ReadLineAsync(pipe, MaxLine, readCts.Token);
            return AuthCheckResult.Parse(line) ?? AuthCheckResult.NoAnswer;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            Log.Write($"the sign-in check could not reach the connector service ({e.GetType().Name})");
            return AuthCheckResult.NoAnswer;
        }
    }

    /// <summary>Reads bytes up to the first "\n" (at most <paramref name="max"/> bytes). Null at end of stream before any byte, or when the line is too long.</summary>
    public static async Task<string?> ReadLineAsync(Stream s, int max, CancellationToken ct)
    {
        var buffer = new byte[max];
        var n = 0;
        var one = new byte[1];
        while (n < max)
        {
            var got = await s.ReadAsync(one.AsMemory(0, 1), ct);
            if (got <= 0) return n == 0 ? null : Encoding.UTF8.GetString(buffer, 0, n);
            if (one[0] == (byte)'\n') return Encoding.UTF8.GetString(buffer, 0, n);
            buffer[n++] = one[0];
        }
        return null;
    }

    // ----- the service's side -----

    /// <summary>Serves the pipe until <paramref name="ct"/> is cancelled. Never throws.</summary>
    public static async Task RunAsync(CancellationToken ct)
    {
        var warned = false;
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = Create();
                await server.WaitForConnectionAsync(ct);
                if (Volatile.Read(ref clients) >= MaxClients)
                {
                    server.Dispose();
                    continue;
                }
                Interlocked.Increment(ref clients);
                var accepted = server;
                server = null;
                _ = Task.Run(async () =>
                {
                    try { await ServeAsync(accepted, ct); }
                    finally
                    {
                        Interlocked.Decrement(ref clients);
                        try { accepted.Dispose(); } catch { }
                    }
                });
            }
            catch (OperationCanceledException) { break; }
            catch (Exception e)
            {
                try { server?.Dispose(); } catch { }
                if (!warned) Log.Write($"the sign-in pipe could not be opened ({e.GetType().Name}); trying again");
                warned = true;
                try { await Task.Delay(3000, ct); } catch (OperationCanceledException) { break; }
            }
        }
    }

    /// <summary>The pipe: every signed-in user of this PC may use it (read and write), SYSTEM and administrators fully; nobody from the network.</summary>
    static NamedPipeServerStream Create()
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        return NamedPipeServerStreamAcl.Create(PipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous, MaxLine, MaxLine, security);
    }

    static async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        AuthCheckResult answer;
        try
        {
            using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            readCts.CancelAfter(TimeSpan.FromSeconds(10));
            var line = await ReadLineAsync(pipe, MaxLine, readCts.Token);
            answer = line is null ? AuthCheckResult.ServerError : await HandleAsync(line, ct);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception)
        {
            answer = AuthCheckResult.ServerError;
        }
        try
        {
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(answer.ToJson()) + "\n");
            await pipe.WriteAsync(bytes, ct);
            await pipe.FlushAsync(ct);
        }
        catch (Exception) { /* the window went away */ }
    }

    static async Task<AuthCheckResult> HandleAsync(string line, CancellationToken ct)
    {
        string kind, serverId, user, password, pc;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            kind = Jx.Str(root, "t");
            serverId = Jx.Str(root, "server");
            user = Jx.Str(root, "user");
            password = Jx.Str(root, "password");
            pc = Jx.Str(root, "pc");
        }
        catch (Exception)
        {
            return AuthCheckResult.ServerError;
        }
        if (kind != "authcheck" || !ClientConfig.IsValidId(serverId) || user.Length is 0 or > 200 || password.Length is 0 or > 200)
            return AuthCheckResult.ServerError;
        var cfg = ClientConfig.Load(serverId);
        if (cfg is null) return AuthCheckResult.ServerError;
        if (cfg.IsDirect) return AuthCheckResult.NoAnswer;   // a direct server is asked in-band by the window itself
        if (ClientConfig.LoadDevice(cfg.ServerId) is not { } device)
        {
            Log.Write($"[{cfg.ServerId}] sign-in check: this PC is not registered with the server");
            return AuthCheckResult.NoAnswer;
        }
        if (pc.Length == 0 || pc.Length > 64)
        {
            try { pc = HardwareId.Collect().Id; } catch { pc = ""; }
        }
        var result = await Registration.AuthCheckAsync(device.Id, device.Secret, user, password, pc, ct);
        Log.Write($"[{cfg.ServerId}] sign-in check answered: {result.Code}");   // never the user name or the password
        return result;
    }
}

/// <summary>What the SI Remote service answered to the registration of a PC.</summary>
internal sealed record EnrollResult(string DeviceId, string DeviceSecret, string ClientId, string ClientSecret, LinkInfo? Link);

/// <summary>Takes web addresses out of error texts before they are shown or logged (the service's address is never shown).</summary>
internal static class Redact
{
    const string Replacement = "the SI Remote service";
    static readonly Regex Url = new(@"https?://\S+", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly string ServiceHost = Uri.TryCreate(Secrets.ProvisionBase, UriKind.Absolute, out var u) ? u.Host : "";

    public static string Text(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var t = Url.Replace(text, Replacement);
        if (ServiceHost.Length > 0) t = t.Replace(ServiceHost, Replacement, StringComparison.OrdinalIgnoreCase);
        return t;
    }
}

/// <summary>Registers, checks and unregisters this PC with the SI Remote service.</summary>
internal static class Registration
{
    /// <summary>Seconds between check-ins when the service does not say otherwise.</summary>
    public const int DefaultPingSeconds = 300;

    static readonly HttpClient Http = new() { BaseAddress = new Uri(Secrets.ProvisionBase), Timeout = TimeSpan.FromSeconds(30) };
    static DateTime quietUntilUtc = DateTime.MinValue;

    /// <summary>This PC's hardware report (hashes only) for enrolment and check-in; null when it could not be made.</summary>
    static Dictionary<string, object?>? HwObject()
    {
        try { return HardwareId.Collect().ToJson(); }
        catch { return null; }
    }

    public static async Task<EnrollResult> EnrollAsync(string server, string secret, string? certFp)
    {
        HttpResponseMessage r;
        var body = new Dictionary<string, object?> { ["s"] = server, ["e"] = secret, ["pc"] = Environment.MachineName, ["user"] = Environment.UserName };
        if (!string.IsNullOrEmpty(certFp)) body["certFp"] = certFp;
        var hwEnroll = HwObject();
        if (hwEnroll != null) body["hw"] = hwEnroll;
        try
        {
            r = await Http.PostAsJsonAsync("/api/enroll", body);
        }
        catch (Exception ex) { throw new InvalidOperationException($"Could not reach the SI Remote service to register this PC. Check the internet connection.\n\n{Redact.Text(ex.Message)}"); }
        using (r)
        {
            using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            if (!r.IsSuccessStatusCode)
                throw new InvalidOperationException(root.TryGetProperty("message", out var m) ? m.GetString() : $"Registration was refused ({(int)r.StatusCode}).");
            var deviceId = Jx.Str(root, "deviceId");
            var clientId = Jx.Str(root, "clientId");
            var clientSecret = Jx.Str(root, "clientSecret");
            var deviceSecret = Jx.Str(root, "deviceSecret");
            if (deviceSecret.Length == 0) deviceSecret = clientSecret;   // earlier answers used the token's secret as the PC's secret
            if (deviceId.Length == 0 || deviceSecret.Length == 0)
                throw new InvalidOperationException("The SI Remote service gave an unexpected answer. Please try again in a few minutes.");
            LinkInfo? link = null;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("link", out var linkValue)) link = LinkInfo.Parse(linkValue);
            return new EnrollResult(deviceId, deviceSecret, clientId, clientSecret, link);
        }
    }

    /// <summary>
    /// Check-in: sends the USB setting applied on this PC and this program's version; the answer says whether this PC is allowed,
    /// which USB setting it should have and when to check in again. Null when the service could not be reached or did not answer properly.
    /// </summary>
    public static async Task<PingAnswer?> PingAsync(string id, string secret, string usb, string ver, string? certFp = null, string? linkMode = null, bool? hasToken = null, long? appsRev = null,
        object? deviceReport = null, IReadOnlyList<string>? deviceAck = null)
    {
        try
        {
            var body = new Dictionary<string, object?> { ["id"] = id, ["secret"] = secret, ["usb"] = usb, ["ver"] = ver };
            if (appsRev is { } cachedApps && cachedApps >= 0) body["appsRev"] = cachedApps;   // 2.6 RAPP: the service sends the list only when its revision differs
            if (deviceReport is not null) body["report"] = deviceReport;                      // 2.6 DEVICE: inventory, the theft-lock position, the screenshot count
            if (deviceAck is { Count: > 0 }) body["ack"] = deviceAck;                          // 2.6 DEVICE: the commands this PC has run
            body["upd"] = ClientUpdater.Report();                                               // 2.7: { state, version } of the update in progress, or null
            if (linkMode is "direct" or "tunnel") body["linkMode"] = linkMode;
            if (hasToken is false) body["hasToken"] = false;
            if (!string.IsNullOrEmpty(certFp)) body["certFp"] = certFp;
            var hwPing = HwObject();
            if (hwPing != null) body["hw"] = hwPing;
            if (MeshHelp.Report() is { } meshRep) body["mesh"] = meshRep;   // 4.7: { node, group } of the Remote help agent
            using var r = await Http.PostAsJsonAsync("/api/device/ping", body);
            using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            MeshHelp.Apply(root);   // 4.7: installs the Remote help agent in the background when the answer offers it
            var status = Jx.Str(root, "status");
            if (status.Length == 0) return null;
            var usbText = Jx.Str(root, "usb");
            string? mode = UsbPolicy.IsMode(usbText) ? usbText : null;
            int? next = null;
            if (Jx.Num(root, "next") is double seconds && seconds >= 1 && seconds <= 86400) next = (int)seconds;
            bool? remember = null;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("remember", out var rememberValue))
            {
                if (rememberValue.ValueKind == JsonValueKind.True) remember = true;
                else if (rememberValue.ValueKind == JsonValueKind.False) remember = false;
            }
            LinkInfo? link = null;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("link", out var linkValue)) link = LinkInfo.Parse(linkValue);
            // the hotkey the administrator chose for this PC ("Ctrl+Alt+Q" form); an answer without one, or with one that is not allowed, leaves the hotkey as it was
            var hotkey = HotkeySpec.Normalize(Jx.Str(root, "hotkey"));
            // 2.3: the revision of the server's sign-in screen brand (the rest is fetched when it differs from the cached one)
            int? brandRev = null;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("brand", out var brandValue) && Jx.Long(brandValue, "rev") is { } rev && rev >= 0)
                brandRev = (int)Math.Min(rev, int.MaxValue);
            quietUntilUtc = DateTime.MinValue;
            // 2.4: update:{ user:{ version, size, sha256 } } when a newer PC program is current on the service (ClientUpdater fetches and installs it)
            // 2.6 (FILES+PRINT): share:{transfer,print,clipboard} — the server's sharing defaults (absent from an older service: nothing changes)
            ShareInfo? share = null;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("share", out var shareValue)) share = ShareInfo.Parse(shareValue);
            // 2.6 (RAPP): appsRev always (from a 2.6 service), apps:[{id,name,exe,args,icon,rev}] only when the PC's cached revision differs
            var apps = RemoteAppInfo.ParseList(root);
            long? appsRevAnswer = Jx.Long(root, "appsRev") is { } arv && arv >= 0 ? arv : null;
            // 2.6 (DEVICE): rules:{...} and commands:[...] only when the server has Local control on and this PC is active
            var rules = DeviceRules.Parse(root);
            var commands = DeviceCommand.ParseList(root);
            // 2.8: rdp:false when an admin made this PC managed only
            bool? rdpAnswer = null;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("rdp", out var rdpValue))
            {
                if (rdpValue.ValueKind == JsonValueKind.True) rdpAnswer = true;
                else if (rdpValue.ValueKind == JsonValueKind.False) rdpAnswer = false;
            }
            // 2.9: remote help and the care requests' states
            var assist = AssistOffer.Parse(root);
            string? careJson = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("care", out var careValue) && careValue.ValueKind == JsonValueKind.Array && careValue.GetRawText().Length < 200_000 ? careValue.GetRawText() : null;
            return new PingAnswer(status, mode, next, remember, link, hotkey, brandRev, UpdateOffer.Parse(root, "user")) { Share = share, Apps = apps, AppsRev = appsRevAnswer, Rules = rules, Commands = commands, Rdp = rdpAnswer, Assist = assist, CareJson = careJson };
        }
        catch (Exception e)
        {
            // While the internet is down this fails at every check-in: log it once an hour, not every time.
            if (DateTime.UtcNow >= quietUntilUtc)
            {
                Log.Write($"ping failed: {Redact.Text(e.Message)}");
                quietUntilUtc = DateTime.UtcNow.AddHours(1);
            }
            return null;
        }
    }

    public static async Task RemoveAsync(string id, string secret)
    {
        try { using var r = await Http.PostAsJsonAsync("/api/device/remove", new { id, secret }); Log.Write($"unregistered from SI Remote ({(int)r.StatusCode})"); }
        catch (Exception e) { Log.Write($"could not unregister: {Redact.Text(e.Message)}"); }
    }

    /// <summary>
    /// 2.3: the sign-in screen brand of a server (name, colour, welcome, logo, rev), authenticated like the check-in (this PC's id and secret).
    /// The service's route is GET /api/pc/branding?rev=; a check-in style POST with the same body is tried first (the id and secret then travel
    /// in the body, not in the address), the GET with the credentials as headers second. Null when it could not be fetched.
    /// </summary>
    public static async Task<BrandInfo?> FetchBrandingAsync(string id, string secret, int rev, string serverName)
    {
        try
        {
            using (var r = await Http.PostAsJsonAsync("/api/pc/branding", new Dictionary<string, object?> { ["id"] = id, ["secret"] = secret, ["rev"] = rev }))
            {
                if (r.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
                    return BrandInfo.Parse(doc.RootElement, serverName);
                }
                if ((int)r.StatusCode is not (404 or 405)) return null;
            }
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/pc/branding?rev=" + rev);
            request.Headers.TryAddWithoutValidation("X-Device-Id", id);
            request.Headers.TryAddWithoutValidation("X-Device-Secret", secret);
            using var g = await Http.SendAsync(request);
            if (!g.IsSuccessStatusCode) return null;
            using var doc2 = JsonDocument.Parse(await g.Content.ReadAsStringAsync());
            return BrandInfo.Parse(doc2.RootElement, serverName);
        }
        catch (Exception e)
        {
            Log.Write($"the sign-in screen brand could not be fetched: {Redact.Text(e.Message)}");
            return null;
        }
    }

    /// <summary>
    /// 2.3: the password pre-check of a tunnel server, through the SI Remote service (POST /api/pc/authcheck, authenticated like the check-in:
    /// this PC's id and secret in the body with user, password and the hardware id). The service relays it to the server and answers
    /// {ok} or {ok:false, code, text, retryAfter}. <see cref="AuthCheckResult.NoAnswer"/> when the service does not have the route (older
    /// service) or could not be reached: the caller then goes on as before 2.3.
    /// </summary>
    public static async Task<AuthCheckResult> AuthCheckAsync(string id, string secret, string user, string password, string pc, CancellationToken ct)
    {
        try
        {
            var body = new Dictionary<string, object?> { ["id"] = id, ["secret"] = secret, ["user"] = user, ["password"] = password, ["pc"] = pc };
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(30));
            using var r = await Http.PostAsJsonAsync("/api/pc/authcheck", body, cts.Token);
            if ((int)r.StatusCode is 404 or 405 or 501) return AuthCheckResult.NoAnswer;   // the service does not know the check yet
            var text = await r.Content.ReadAsStringAsync(cts.Token);
            var parsed = AuthCheckResult.Parse(text.Trim());
            if (parsed is not null) return parsed;
            return r.IsSuccessStatusCode ? AuthCheckResult.NoAnswer : AuthCheckResult.ServerError;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            Log.Write($"the sign-in check could not reach the SI Remote service: {Redact.Text(e.GetType().Name)}");
            return AuthCheckResult.ServerError;
        }
    }

    /// <summary>2.6 (DEVICE): uploads one screenshot (the JPEG is the body) for a tunnel PC to POST /api/pc/shot, authenticated with this PC's id and secret. True when the service kept it.</summary>
    public static async Task<bool> UploadShotAsync(string id, string secret, string pc, byte[] jpeg, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(30));
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/pc/shot");
            request.Headers.TryAddWithoutValidation("X-Device-Id", id);
            request.Headers.TryAddWithoutValidation("X-Device-Secret", secret);
            if (pc.Length > 0) request.Headers.TryAddWithoutValidation("X-Shot-Pc", pc);
            request.Headers.TryAddWithoutValidation("X-Shot-At", DateTime.UtcNow.ToString("o"));
            request.Content = new ByteArrayContent(jpeg);
            request.Content.Headers.TryAddWithoutValidation("Content-Type", "image/jpeg");
            using var r = await Http.SendAsync(request, cts.Token);
            return r.IsSuccessStatusCode;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e) { Log.Write($"screenshot upload failed: {Redact.Text(e.GetType().Name)}"); return false; }
    }
}
