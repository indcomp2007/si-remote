using System.Net.NetworkInformation;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace SIRemote;

/// <summary>Settings of the direct link, in <c>direct\settings.json</c>. A missing file means "tunnel", so a server that is updated does not change.</summary>
internal sealed class DirectSettings
{
    /// <summary>"direct" or "tunnel".</summary>
    public string Mode { get; set; } = "tunnel";
    public int Port { get; set; } = DirectStore.DefaultPort;
    /// <summary>Remote Desktop port of this server when the settings were written (informational; the listener reads the registry).</summary>
    public int RdpPort { get; set; }
    /// <summary>The port the SI Remote service last told the monitor to use (0 = not heard yet).</summary>
    public int WorkerPort { get; set; }
}

/// <summary>What the link service reports about the listener, in <c>direct\state.json</c> (written every 5 seconds).</summary>
internal sealed class DirectState
{
    public string Mode { get; set; } = "direct";
    public bool Listening { get; set; }
    public int Port { get; set; }
    public int Sessions { get; set; }
    public string ServerFp { get; set; } = "";
    public string Since { get; set; } = "";
    public string LastError { get; set; } = "";
    public int Blocked { get; set; }
    public string At { get; set; } = "";
    /// <summary>2.1: forwarded sessions per PC, key = first 8 characters of the PC certificate fingerprint.</summary>
    public Dictionary<string, int> ByPc { get; set; } = new();
}

/// <summary>One line of <c>direct\events.json</c>: kind is refused, blocked or ok. Fp holds the first 8 characters of the PC certificate fingerprint, when there is one.</summary>
internal sealed class DirectEvent
{
    public string At { get; set; } = "";
    public string Addr { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Fp { get; set; } = "";
}

/// <summary>
/// Files of the direct link under <c>&lt;DataDir&gt;\direct</c>: the server certificate and its key (protected with DPAPI, machine scope), the allow-list of PC certificates,
/// the settings, and the state and events the link service writes for the monitor. The folder is open to SYSTEM and administrators only.
/// Nothing here logs a certificate, a key or a fingerprint.
/// </summary>
internal static class DirectStore
{
    public const int DefaultPort = 443;
    public const int AlternatePort = 8443;
    public const string Alpn = "sir/1";

    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = false };
    static readonly object FileGate = new();
    static readonly HashSet<int> ReservedPorts = new() { 80, 135, 139, 445, 3389, 5985, 5986 };
    static bool secured;

    public static string Dir => Path.Combine(ServerConfig.DataDir, "direct");
    static string ServerKeyPath => Path.Combine(Dir, "server.key");
    static string ServerCrtPath => Path.Combine(Dir, "server.crt");
    static string DevicesPath => Path.Combine(Dir, "devices.json");
    static string SettingsPath => Path.Combine(Dir, "settings.json");
    static string StatePath => Path.Combine(Dir, "state.json");
    static string EventsPath => Path.Combine(Dir, "events.json");

    // ───────── folder and files ─────────

    /// <summary>Creates the folder and makes it open to SYSTEM and administrators only. Never throws for the permissions.</summary>
    static void EnsureDir()
    {
        Directory.CreateDirectory(Dir);
        if (secured) return;
        try
        {
            var di = new DirectoryInfo(Dir);
            var sec = new DirectorySecurity();
            sec.SetAccessRuleProtection(true, false);
            foreach (var w in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
                sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(w, null), FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            FileSystemAclExtensions.SetAccessControl(di, sec);
            secured = true;
        }
        catch (Exception e) { Log.Write($"direct: could not restrict the folder to administrators: {e.Message}"); }
    }

    static void WriteAtomic(string path, string text)
    {
        lock (FileGate)
        {
            EnsureDir();
            var temp = path + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
            File.WriteAllText(temp, text, new UTF8Encoding(false));
            File.Move(temp, path, true);
        }
    }

    static string? ReadText(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path) : null; }
        catch { return null; }
    }

    static T? ReadJson<T>(string path) where T : class
    {
        var text = ReadText(path);
        if (string.IsNullOrWhiteSpace(text)) return null;
        try { return JsonSerializer.Deserialize<T>(text, Json); }
        catch { return null; }
    }

    // ───────── settings, state, events ─────────

    public static DirectSettings LoadSettings()
    {
        var s = ReadJson<DirectSettings>(SettingsPath);
        // A file that exists but cannot be read for a moment must not turn a direct server into a tunnel server: try again before giving up.
        for (var i = 0; i < 3 && s is null && File.Exists(SettingsPath); i++)
        {
            Thread.Sleep(100);
            s = ReadJson<DirectSettings>(SettingsPath);
        }
        s ??= new DirectSettings();
        s.Mode = string.Equals(s.Mode, "direct", StringComparison.OrdinalIgnoreCase) ? "direct" : "tunnel";
        if (s.Port < 1 || s.Port > 65535) s.Port = DefaultPort;
        return s;
    }

    public static void SaveSettings(DirectSettings s)
    {
        s.Mode = s.Mode == "direct" ? "direct" : "tunnel";
        WriteAtomic(SettingsPath, JsonSerializer.Serialize(s, Json));
    }

    /// <summary>The last state the link service wrote, or null when there is none.</summary>
    public static DirectState? LoadState() => ReadJson<DirectState>(StatePath);

    public static void SaveState(DirectState s)
    {
        try { WriteAtomic(StatePath, JsonSerializer.Serialize(s, Json)); }
        catch (Exception e) { Log.Write($"direct: could not write the state: {e.Message}"); }
    }

    /// <summary>True when the state was written within the last 30 seconds, so the link service is alive.</summary>
    public static bool IsFresh(DirectState? s)
    {
        if (s is null || s.At.Length == 0) return false;
        return DateTimeOffset.TryParse(s.At, out var at) && (DateTimeOffset.Now - at).TotalSeconds < 30;
    }

    public static List<DirectEvent> LoadEvents() => ReadJson<List<DirectEvent>>(EventsPath) ?? new List<DirectEvent>();

    public static void SaveEvents(List<DirectEvent> events)
    {
        try { WriteAtomic(EventsPath, JsonSerializer.Serialize(events, Json)); }
        catch (Exception e) { Log.Write($"direct: could not write the events: {e.Message}"); }
    }

    // ───────── 2.1: connections (for PC identity) and small files of the monitor ─────────

    /// <summary>One accepted connection: the local port of the loopback socket that reached Remote Desktop, and the PC certificate that carried it.</summary>
    internal sealed class ConnRecord
    {
        public int Port { get; set; }
        public string CertFp { get; set; } = "";
        public string At { get; set; } = "";
        public string? Addr { get; set; }   // 4.10: the address the PC connected from (so a sign-in through the direct link can be placed in a country)
    }

    static string ConnsPath => Path.Combine(Dir, "conns.json");
    static readonly List<ConnRecord> ConnRing = new();
    static bool connsLoaded;
    const int MaxConns = 200;

    /// <summary>Remembers (ring of the last 200) which PC certificate carried the connection that uses this local port towards Remote Desktop. Never throws.</summary>
    public static void AddConn(int localPort, string certFp, string? addr = null)
    {
        if (localPort < 1 || localPort > 65535 || !IsFingerprint(certFp)) return;
        try
        {
            lock (FileGate)
            {
                if (!connsLoaded)
                {
                    connsLoaded = true;
                    var old = ReadJson<List<ConnRecord>>(ConnsPath);
                    if (old != null) ConnRing.AddRange(old);
                }
                ConnRing.Add(new ConnRecord { Port = localPort, CertFp = certFp.ToLowerInvariant(), At = DateTimeOffset.Now.ToString("o"), Addr = string.IsNullOrEmpty(addr) || addr.Length > 45 ? null : addr });
                if (ConnRing.Count > MaxConns) ConnRing.RemoveRange(0, ConnRing.Count - MaxConns);
                WriteAtomic(ConnsPath, JsonSerializer.Serialize(ConnRing, Json));
            }
        }
        catch (Exception e) { Log.Write($"direct: could not write the connection list: {e.GetType().Name}"); }
    }

    /// <summary>The ring written by the link service (empty when there is none).</summary>
    internal static List<ConnRecord> LoadConns() => ReadJson<List<ConnRecord>>(ConnsPath) ?? new List<ConnRecord>();

    /// <summary>Reads a file of the direct folder by its plain file name (letters, digits, dot, dash); null when missing or unreadable.</summary>
    public static string? ReadFile(string name) => SafeName(name) ? ReadText(Path.Combine(Dir, name)) : null;

    /// <summary>Writes a file of the direct folder (atomic, folder restricted to SYSTEM and administrators).</summary>
    public static void WriteFile(string name, string text)
    {
        if (!SafeName(name)) return;
        WriteAtomic(Path.Combine(Dir, name), text);
    }

    static bool SafeName(string name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 40) return false;
        foreach (var c in name)
            if (!(char.IsAsciiLetterOrDigit(c) || c == '.' || c == '-' || c == '_')) return false;
        return !name.Contains("..");
    }

    // ───────── allow-list ─────────

    sealed class AllowFile
    {
        public long Revision { get; set; } = -1;
        public List<string> Devices { get; set; } = new();
    }

    /// <summary>Lowercase hex SHA-256 fingerprints of the PCs that may connect. Empty when the file is missing; null when it exists but cannot be read now.</summary>
    public static List<string>? LoadAllowList()
    {
        if (!File.Exists(DevicesPath)) return new List<string>();
        var f = ReadJson<AllowFile>(DevicesPath);
        if (f is null) return null;
        return Clean(f.Devices);
    }

    /// <summary>The revision the allow-list was saved with (-1 = never saved).</summary>
    public static long LoadAllowRevision() => ReadJson<AllowFile>(DevicesPath)?.Revision ?? -1;

    /// <summary>Time the allow-list file was last written (UTC), or the minimum date when it is missing.</summary>
    public static DateTime AllowStamp()
    {
        try { return File.Exists(DevicesPath) ? File.GetLastWriteTimeUtc(DevicesPath) : DateTime.MinValue; }
        catch { return DateTime.MinValue; }
    }

    /// <summary>Writes the allow-list. <paramref name="revision"/> -1 keeps the revision that is stored.</summary>
    public static void SaveAllowList(IEnumerable<string> fingerprints, long revision = -1)
    {
        var f = new AllowFile { Revision = revision >= 0 ? revision : LoadAllowRevision(), Devices = Clean(fingerprints) };
        WriteAtomic(DevicesPath, JsonSerializer.Serialize(f, Json));
    }

    static List<string> Clean(IEnumerable<string>? list)
    {
        var seen = new HashSet<string>();
        var result = new List<string>();
        if (list is null) return result;
        foreach (var item in list)
        {
            var fp = (item ?? "").Trim().ToLowerInvariant();
            if (IsFingerprint(fp) && seen.Add(fp)) result.Add(fp);
        }
        return result;
    }

    /// <summary>64 hexadecimal characters, lowercase.</summary>
    public static bool IsFingerprint(string? text)
    {
        if (text is null || text.Length != 64) return false;
        foreach (var c in text)
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) return false;
        return true;
    }

    // ───────── server certificate ─────────

    /// <summary>Lowercase hex SHA-256 of the DER certificate.</summary>
    public static string Fingerprint(X509Certificate cert) =>
        Convert.ToHexString(SHA256.HashData(cert.GetRawCertData())).ToLowerInvariant();

    /// <summary>The fingerprint of the stored server certificate, or null when there is none.</summary>
    public static string? ReadServerFp()
    {
        try
        {
            var text = ReadText(ServerCrtPath);
            if (string.IsNullOrWhiteSpace(text)) return null;
            return Convert.ToHexString(SHA256.HashData(Convert.FromBase64String(text.Trim()))).ToLowerInvariant();
        }
        catch { return null; }
    }

    /// <summary>
    /// Makes the server certificate when there is none (ECDSA P-256, 20 years, random name) and returns its fingerprint.
    /// An existing certificate is never replaced, because every PC has its fingerprint pinned. Throws a plain sentence when it cannot be made.
    /// </summary>
    public static string EnsureServerCert()
    {
        lock (FileGate)
        {
            using var mutex = new Mutex(false, @"Global\SIRemoteDirectStore");
            var owned = false;
            try
            {
                try { owned = mutex.WaitOne(15000); }
                catch (AbandonedMutexException) { owned = true; }

                var existing = ReadServerFp();
                if (existing is not null) return existing;

                EnsureDir();
                using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                var name = "CN=" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
                var request = new CertificateRequest(new X500DistinguishedName(name), key, HashAlgorithmName.SHA256);
                request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
                request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
                var usage = new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") };
                request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(usage, false));
                using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(20));

                var pkcs8 = key.ExportPkcs8PrivateKey();
                var protectedKey = Dpapi.ProtectText(Convert.ToBase64String(pkcs8), true);
                if (protectedKey is null) throw new InvalidOperationException("Windows could not protect the key of the direct link on this server.");
                var der = cert.RawData;
                WriteAtomic(ServerKeyPath, protectedKey);
                WriteAtomic(ServerCrtPath, Convert.ToBase64String(der));
                Log.Write("direct: a new server certificate was created");
                return Convert.ToHexString(SHA256.HashData(der)).ToLowerInvariant();
            }
            finally
            {
                if (owned) { try { mutex.ReleaseMutex(); } catch { /* not owned any more */ } }
            }
        }
    }

    /// <summary>The server certificate with its private key, ready for <c>SslStream</c>. Null when it is missing or cannot be read. The caller disposes it.</summary>
    public static X509Certificate2? LoadServerCertificate()
    {
        try
        {
            var crtText = ReadText(ServerCrtPath);
            var keyText = ReadText(ServerKeyPath);
            if (string.IsNullOrWhiteSpace(crtText) || string.IsNullOrWhiteSpace(keyText)) return null;
            var plain = Dpapi.UnprotectText(keyText.Trim());
            if (plain is null) return null;
            var pkcs8 = Convert.FromBase64String(plain);
            var der = Convert.FromBase64String(crtText.Trim());
            var publicOnly = new X509Certificate2(der);
            var key = ECDsa.Create();
            key.ImportPkcs8PrivateKey(pkcs8, out _);
            var withKey = publicOnly.CopyWithPrivateKey(key);
            // Windows needs a key it can hand to its security package; a round trip through a PFX gives it one.
            byte[]? pfx = null;
            try { pfx = withKey.Export(X509ContentType.Pfx); } catch { pfx = null; }
            if (pfx is not null)
            {
                try
                {
                    var loaded = new X509Certificate2(pfx);
                    withKey.Dispose();
                    return loaded;
                }
                catch { /* use the certificate as it is */ }
            }
            return withKey;
        }
        catch (Exception e)
        {
            Log.Write($"direct: the server certificate could not be read: {e.GetType().Name}");
            return null;
        }
    }

    // ───────── ports ─────────

    /// <summary>The Remote Desktop port of this server (registry), 3389 when unknown.</summary>
    public static int RdpPortNow()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Terminal Server\WinStations\RDP-Tcp");
            return k?.GetValue("PortNumber") is int p && p > 0 && p < 65536 ? p : 3389;
        }
        catch { return 3389; }
    }

    public static bool IsPortFree(int port)
    {
        try { return !IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e => e.Port == port); }
        catch { return true; }
    }

    /// <summary>
    /// A plain sentence saying why <paramref name="port"/> cannot be the direct port, or null when it can.
    /// <paramref name="ownPort"/> is the port this link service listens on now (it is not "in use by another program"); pass 0 when it does not listen.
    /// </summary>
    public static string? PortProblem(int port, int ownPort)
    {
        if (port < 1 || port > 65535) return "Enter a port number between 1 and 65535, like 443 or 8443.";
        if (port == RdpPortNow()) return "That is the Remote Desktop port, which must stay closed to the network. Choose another port, like 443 or 8443.";
        if (ReservedPorts.Contains(port)) return $"Port {port} is used by Windows. Choose another port, like 443 or 8443.";
        int monitor = 0;
        try { monitor = ServerConfig.Load()?.MonitorPort ?? 0; } catch { monitor = 0; }
        if (port == monitor || (port >= 20260 && port < 20360))
            return $"Port {port} is used by SI Remote itself. Choose another port, like 443 or 8443.";
        if (port != ownPort && !IsPortFree(port))
            return $"Port {port} is already used by another program on this server. Choose another port, like 8443.";
        return null;
    }

    /// <summary>443 when it is free, else 8443, else the first free port after it; 443 when nothing is free.</summary>
    public static int SuggestPort()
    {
        if (PortProblem(DefaultPort, 0) is null) return DefaultPort;
        for (var p = AlternatePort; p < AlternatePort + 50; p++)
        {
            if (PortProblem(p, 0) is null) return p;
        }
        return DefaultPort;
    }
}
