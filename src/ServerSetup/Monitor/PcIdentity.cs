using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace SIRemote.Monitor;

/// <summary>One PC as the SI Remote service describes it: its certificate fingerprint and, when it has reported, its hardware id and descriptions.</summary>
internal sealed class DeviceInfoRow
{
    public string Fp { get; set; } = "";       // 64 hex, lowercase
    public string Id { get; set; } = "";       // 16 hex, empty when the PC has not reported hardware yet
    public string Name { get; set; } = "";
    public string Os { get; set; } = "";
    public string Model { get; set; } = "";
    /// <summary>2.8: false = managed only: the PC may check a password and send screenshots, but the link does not open Remote Desktop for it.</summary>
    public bool Rdp { get; set; } = true;
}

/// <summary>
/// 2.1: which PC a person signed in from. The service tells the monitor, with the allow-list, what each PC certificate belongs to
/// (<c>direct\deviceinfo.json</c>). The link service writes the local port of every connection it hands to Remote Desktop into
/// <c>direct\conns.json</c>; Windows records that port in the sign-in event (4624, type 3 or 10, from 127.0.0.1) so a session can be tied to a certificate.
/// When any step is missing (hosted link, event log off, PC without hardware information) the identity is simply unknown and nobody is affected.
/// </summary>
internal static class PcIdentity
{
    const string FileName = "deviceinfo.json";
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    static readonly object Gate = new();

    sealed class InfoFile
    {
        public long Revision { get; set; } = -1;
        public List<DeviceInfoRow> Devices { get; set; } = new();
    }

    static Dictionary<string, DeviceInfoRow> byFp = new();
    static long revision = -1;
    static DateTime loadedAt = DateTime.MinValue;

    // ───────── what the service says ─────────

    static void Load()
    {
        lock (Gate)
        {
            if ((DateTime.UtcNow - loadedAt).TotalSeconds < 5) return;
            loadedAt = DateTime.UtcNow;
            try
            {
                var text = DirectStore.ReadFile(FileName);
                if (string.IsNullOrWhiteSpace(text)) return;
                var f = JsonSerializer.Deserialize<InfoFile>(text, Json);
                if (f is null) return;
                var map = new Dictionary<string, DeviceInfoRow>(StringComparer.OrdinalIgnoreCase);
                foreach (var row in f.Devices ?? new List<DeviceInfoRow>())
                    if (row != null && row.Fp != null && row.Fp.Length == 64) map[row.Fp] = row;
                byFp = map;
                revision = f.Revision;
            }
            catch { /* keep what we have */ }
        }
    }

    /// <summary>The revision the file was written with (-1 = none).</summary>
    public static long LoadRevision()
    {
        Load();
        lock (Gate) return revision;
    }

    /// <summary>Writes the PC descriptions (called together with the allow-list when its revision changed).</summary>
    public static void Save(List<DeviceInfoRow> rows, long rev)
    {
        var f = new InfoFile { Revision = rev, Devices = rows };
        DirectStore.WriteFile(FileName, JsonSerializer.Serialize(f, Json));
        lock (Gate)
        {
            var map = new Dictionary<string, DeviceInfoRow>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows) map[row.Fp] = row;
            byFp = map;
            revision = rev;
            loadedAt = DateTime.UtcNow;
        }
    }

    /// <summary>What is known about the PC with this certificate fingerprint (full 64 hex or the first 8), or null.</summary>
    public static DeviceInfoRow? Lookup(string? certFp)
    {
        if (string.IsNullOrEmpty(certFp)) return null;
        Load();
        lock (Gate)
        {
            if (byFp.TryGetValue(certFp, out var row)) return row;
            if (certFp.Length == 8)
                foreach (var pair in byFp)
                    if (pair.Key.StartsWith(certFp, StringComparison.OrdinalIgnoreCase)) return pair.Value;
        }
        return null;
    }

    public static List<DeviceInfoRow> All()
    {
        Load();
        lock (Gate) return new List<DeviceInfoRow>(byFp.Values);
    }

    // ───────── which PC a session came from ─────────

    sealed class Learned
    {
        public string User = "";
        public DateTime At;
        public string CertFp = "";
    }

    static readonly Dictionary<long, Learned> learned = new();
    static DateTime lastRefreshUtc = DateTime.MinValue;
    static DateTime lastQueryUtc = DateTime.MinValue;
    static int refreshing;
    static bool logOffNoted;

    /// <summary>Starts a look at the sign-in log in the background when the last one is older than 10 seconds. Returns at once.</summary>
    public static void Poke()
    {
        if ((DateTime.UtcNow - lastRefreshUtc).TotalSeconds < 10) return;
        if (Interlocked.Exchange(ref refreshing, 1) == 1) return;
        lastRefreshUtc = DateTime.UtcNow;
        _ = Task.Run(() =>
        {
            try { Refresh(); }
            catch (Exception e)
            {
                if (!logOffNoted)
                {
                    logOffNoted = true;
                    Log.Write("PC identity: the sign-in log could not be read, so PCs are recognised by their names only (" + e.GetType().Name + ")");
                }
                lastRefreshUtc = DateTime.UtcNow.AddMinutes(4);   // try again in about 5 minutes
            }
            finally { Interlocked.Exchange(ref refreshing, 0); }
        });
    }

    static void Refresh()
    {
        var nowUtc = DateTime.UtcNow;
        var from = lastQueryUtc == DateTime.MinValue ? nowUtc.AddHours(-12) : lastQueryUtc.AddSeconds(-30);
        var stamp = from.ToString("yyyy-MM-dd'T'HH:mm:ss'.000Z'", CultureInfo.InvariantCulture);
        var query = "*[System[(EventID=4624) and TimeCreated[@SystemTime>='" + stamp + "']] and EventData[(Data[@Name='IpAddress']='127.0.0.1') or (Data[@Name='IpAddress']='::1')]]";
        var conns = DirectStore.LoadConns();
        var found = new List<(long Id, Learned Entry)>();
        using (var reader = new EventLogReader(new EventLogQuery("Security", PathType.LogName, query)))
        {
            var n = 0;
            for (var r = reader.ReadEvent(); r is not null && n < 5000; r = reader.ReadEvent(), n++)
            {
                using (r)
                {
                    try
                    {
                        var entry = Parse(r, conns);
                        if (entry != null && r.RecordId is long rid) found.Add((rid, entry));
                    }
                    catch { /* one odd event is not a reason to stop */ }
                }
            }
        }
        lastQueryUtc = nowUtc;
        lock (Gate)
        {
            foreach (var item in found) learned[item.Id] = item.Entry;
            if (learned.Count > 600)
            {
                foreach (var key in learned.OrderBy(p => p.Value.At).Take(learned.Count - 400).Select(p => p.Key).ToList()) learned.Remove(key);
            }
        }
    }

    static Learned? Parse(EventRecord r, List<DirectStore.ConnRecord> conns)
    {
        var when = r.TimeCreated ?? DateTime.Now;
        var data = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var doc = XDocument.Parse(r.ToXml());
        foreach (var e in doc.Descendants())
        {
            if (e.Name.LocalName != "Data") continue;
            var name = (string?)e.Attribute("Name");
            if (!string.IsNullOrEmpty(name)) data[name] = e.Value ?? "";
        }
        data.TryGetValue("LogonType", out var type);
        if (type != "3" && type != "10") return null;
        data.TryGetValue("IpAddress", out var ip);
        if (ip != "127.0.0.1" && ip != "::1") return null;
        data.TryGetValue("IpPort", out var portText);
        if (!int.TryParse((portText ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var port) || port < 1 || port > 65535) return null;
        data.TryGetValue("TargetUserName", out var user);
        user = (user ?? "").Trim();
        if (user.Length == 0 || user.EndsWith("$", StringComparison.Ordinal)) return null;

        // the newest connection on this local port that was handed to Remote Desktop shortly before the sign-in (ports are reused over time)
        string cert = "";
        DateTime best = DateTime.MinValue;
        foreach (var c in conns)
        {
            if (c.Port != port || !DateTimeOffset.TryParse(c.At, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)) continue;
            var local = at.LocalDateTime;
            if (local > when.AddSeconds(10) || (when - local).TotalMinutes > 15) continue;
            if (local > best) { best = local; cert = c.CertFp; }
        }
        if (cert.Length != 64) return null;
        return new Learned { User = Identity.ShortName(user), At = when, CertFp = cert };
    }

    /// <summary>
    /// The PC a session was carried by: the newest sign-in of that person at or after the session's start, tied to a PC certificate, and the
    /// service's description of that PC. Null when anything is unknown, or when the PC has not reported its hardware id.
    /// </summary>
    public static DeviceInfoRow? ForSession(string? user, DateTime? logonTime)
    {
        if (string.IsNullOrEmpty(user) || logonTime is null) return null;
        var name = Identity.ShortName(user);
        string cert = "";
        var newest = DateTime.MinValue;
        var earliest = logonTime.Value.AddMinutes(-2);
        lock (Gate)
        {
            foreach (var l in learned.Values)
            {
                if (l.At < earliest || l.At <= newest) continue;
                if (!string.Equals(l.User, name, StringComparison.OrdinalIgnoreCase)) continue;
                newest = l.At;
                cert = l.CertFp;
            }
        }
        if (cert.Length == 0) return null;
        var row = Lookup(cert);
        if (row == null || row.Id.Length != 16) return null;
        return row;
    }
}
