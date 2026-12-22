using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace SIRemote.Monitor;

/// <summary>Settings of the country filter, in <c>harden\country.json</c>: on, mode "allow" (only the listed countries) or "block" (everyone except the listed countries), and the two-letter codes.</summary>
internal sealed class CountrySettings
{
    public bool On { get; set; }
    public string Mode { get; set; } = "block";
    public List<string> Countries { get; set; } = new();
}

/// <summary>
/// The country filter of the direct link (CONTRACT-2.1.md A4). Two halves that share the files under <c>&lt;DataDir&gt;\harden</c>:
/// the link service asks <see cref="Refusal"/> for every connection it accepts (it only reads), and the usage monitor keeps the lists
/// of address ranges up to date (<see cref="RefreshAsync"/>, at most once a week or when the administrator asks) and writes the settings.
/// Only IPv4 can be placed in a country. Loopback and private addresses are always allowed. A list that is not loaded yet never refuses anyone.
/// The same call also refuses the addresses the administrator blocked (the monitor mirrors that list into <c>harden\blocked.json</c>).
/// Nothing here logs an address.
/// </summary>
internal static class CountryList
{
    const int MaxZoneBytes = 2_000_000;
    const int MaxRanges = 400_000;
    const int MaxCountries = 40;
    static readonly TimeSpan RefreshEvery = TimeSpan.FromDays(7);
    static readonly object Gate = new();
    static readonly SemaphoreSlim RefreshGate = new(1, 1);
    static HttpClient? http;

    static Loaded? current;
    static long checkedAt = -100000;
    static volatile bool refreshing;
    static volatile string refreshNote = "";

    sealed class Loaded
    {
        public string Signature = "";
        public CountrySettings Settings = new();
        public uint[] Starts = Array.Empty<uint>();
        public uint[] Ends = Array.Empty<uint>();
        public int Ranges;
        public HashSet<string> Have = new(StringComparer.Ordinal);
        public bool Ready;
        public DateTime Oldest = DateTime.MinValue;
        public HashSet<uint> Blocked = new();

        public bool Active => Settings.On && Ready;

        public bool Contains(uint v)
        {
            var lo = 0;
            var hi = Starts.Length - 1;
            while (lo <= hi)
            {
                var mid = lo + ((hi - lo) >> 1);
                if (Starts[mid] > v) hi = mid - 1;
                else if (Ends[mid] < v) lo = mid + 1;
                else return true;
            }
            return false;
        }
    }

    internal static string ZonePath(string cc) => Path.Combine(HardenStore.Dir, "country", cc.ToLowerInvariant() + ".txt");

    // ───────── settings ─────────

    /// <summary>The stored settings, cleaned: mode allow or block, codes upper case, two letters, no duplicates, at most 40.</summary>
    public static CountrySettings ReadSettings()
    {
        CountrySettings? s = null;
        try { s = HardenStore.ReadJson<CountrySettings>("country.json"); }
        catch { s = null; }
        s ??= new CountrySettings();
        return Clean(s);
    }

    public static CountrySettings Clean(CountrySettings s)
    {
        var clean = new CountrySettings { On = s.On, Mode = string.Equals(s.Mode, "allow", StringComparison.OrdinalIgnoreCase) ? "allow" : "block" };
        foreach (var raw in s.Countries ?? new List<string>())
        {
            var cc = IsCode(raw) ? raw.Trim().ToUpperInvariant() : "";
            if (cc.Length == 2 && !clean.Countries.Contains(cc) && clean.Countries.Count < MaxCountries) clean.Countries.Add(cc);
        }
        return clean;
    }

    /// <summary>Two ASCII letters (the only form that is ever put into a download address).</summary>
    public static bool IsCode(string? text)
    {
        var t = (text ?? "").Trim();
        if (t.Length != 2) return false;
        foreach (var c in t)
            if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z'))) return false;
        return true;
    }

    public static void SaveSettings(CountrySettings s)
    {
        HardenStore.WriteJson("country.json", Clean(s));
        lock (Gate) checkedAt = -100000;   // read again at the next question
    }

    // ───────── reading the lists (both processes) ─────────

    static Loaded Now()
    {
        var tick = Environment.TickCount64;
        var c = current;
        if (c is not null && tick - Interlocked.Read(ref checkedAt) < 5000) return c;
        lock (Gate)
        {
            c = current;
            if (c is not null && tick - checkedAt < 5000) return c;
            checkedAt = tick;
            try
            {
                var settings = ReadSettings();
                var sb = new StringBuilder();
                sb.Append(settings.On ? '1' : '0').Append(settings.Mode);
                foreach (var cc in settings.Countries)
                {
                    sb.Append('|').Append(cc);
                    try
                    {
                        var fi = new FileInfo(ZonePath(cc));
                        if (fi.Exists) sb.Append(':').Append(fi.Length).Append(':').Append(fi.LastWriteTimeUtc.Ticks);
                    }
                    catch { /* unreadable: counted as missing */ }
                }
                var blockedStamp = 0L;
                try
                {
                    var bf = new FileInfo(HardenStore.PathOf("blocked.json"));
                    if (bf.Exists) blockedStamp = bf.LastWriteTimeUtc.Ticks + bf.Length;
                }
                catch { /* none */ }
                sb.Append("#").Append(blockedStamp);
                var signature = sb.ToString();
                if (c is not null && c.Signature == signature) return c;
                current = Build(settings, signature);
                return current;
            }
            catch (Exception)
            {
                return current ?? new Loaded();
            }
        }
    }

    static Loaded Build(CountrySettings settings, string signature)
    {
        var result = new Loaded { Settings = settings, Signature = signature };
        var all = new List<(uint Start, uint End)>();
        var oldest = DateTime.MaxValue;
        foreach (var cc in settings.Countries)
        {
            try
            {
                var path = ZonePath(cc);
                if (!File.Exists(path)) continue;
                var ranges = ParseZone(File.ReadAllText(path, Encoding.UTF8));
                if (ranges.Count == 0) continue;
                result.Have.Add(cc);
                all.AddRange(ranges);
                var stamp = File.GetLastWriteTime(path);
                if (stamp < oldest) oldest = stamp;
            }
            catch (Exception) { /* a damaged file counts as missing */ }
        }
        all.Sort((a, b) => a.Start.CompareTo(b.Start));
        var starts = new List<uint>();
        var ends = new List<uint>();
        foreach (var (s, e) in all)
        {
            if (ends.Count > 0 && (ends[ends.Count - 1] == uint.MaxValue || s <= ends[ends.Count - 1] + 1))
            {
                if (e > ends[ends.Count - 1]) ends[ends.Count - 1] = e;
            }
            else
            {
                starts.Add(s);
                ends.Add(e);
            }
        }
        result.Starts = starts.ToArray();
        result.Ends = ends.ToArray();
        result.Ranges = starts.Count;
        result.Oldest = oldest == DateTime.MaxValue ? DateTime.MinValue : oldest;
        var have = result.Have.Count;
        result.Ready = settings.Countries.Count > 0 && have > 0 && (settings.Mode == "block" || have == settings.Countries.Count);

        try
        {
            var mirror = HardenStore.ReadJson<BlockedMirror>("blocked.json");
            if (mirror?.Addresses is not null)
                foreach (var a in mirror.Addresses)
                    if (Firewall.TryParseAddress(a, out var v)) result.Blocked.Add(v);
        }
        catch (Exception) { /* no mirror: nothing extra is refused */ }
        return result;
    }

    /// <summary>Strict parse of a zone file: one "a.b.c.d/n" per line (n from 1 to 32); anything else is ignored.</summary>
    public static List<(uint Start, uint End)> ParseZone(string text)
    {
        var list = new List<(uint Start, uint End)>();
        if (string.IsNullOrEmpty(text)) return list;
        foreach (var raw in text.Split('\n'))
        {
            if (list.Count >= MaxRanges) break;
            var line = raw.Trim();
            if (line.Length == 0 || line.Length > 18 || line[0] == '#') continue;
            var slash = line.IndexOf('/');
            var addr = slash < 0 ? line : line.Substring(0, slash);
            if (!Firewall.TryParseAddress(addr, out var v)) continue;
            var bits = 32;
            if (slash >= 0)
            {
                var b = line.Substring(slash + 1);
                if (b.Length is < 1 or > 2) continue;
                var okBits = true;
                bits = 0;
                foreach (var ch in b)
                {
                    if (ch < '0' || ch > '9') { okBits = false; break; }
                    bits = bits * 10 + (ch - '0');
                }
                if (!okBits || bits < 1 || bits > 32) continue;
            }
            var mask = bits == 32 ? uint.MaxValue : ~(uint.MaxValue >> bits);
            var start = v & mask;
            list.Add((start, start | ~mask));
        }
        return list;
    }

    // ───────── the question the link service asks ─────────

    sealed class BlockedMirror
    {
        public List<string>? Addresses { get; set; }
        public string At { get; set; } = "";
    }

    /// <summary>"" when the connection may go on, "country" when the filter refuses it, "blocked" when the address is on the blocked list. Never throws.</summary>
    public static string Refusal(IPAddress? ip)
    {
        try
        {
            if (ip is null) return "";
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            if (IPAddress.IsLoopback(ip)) return "";
            if (ip.AddressFamily == AddressFamily.InterNetwork)
            {
                var b = ip.GetAddressBytes();
                var v = ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
                if (!Firewall.IsPublic(v)) return "";   // private, link-local, shared and reserved ranges are always allowed
                var c = Now();
                if (c.Blocked.Contains(v)) return "blocked";
                // 4.9: India only (the direct link too), unless the address is on the list of allowed addresses
                // 4.10: whatever the India-only switch says — a sign-in from outside India is blocked anyway (ForeignGuard); only the account's common list
                // of addresses allowed abroad lets one through
                var text = Firewall.FormatV4(v);
                if (HomeCountry.IsForeign(text) == true && !BruteGuard.ForeignAllowed(text)) return "country";
                if (!c.Active) return "";
                var inList = c.Contains(v);
                var allowMode = c.Settings.Mode == "allow";
                return allowMode == inList ? "" : "country";
            }
            if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            {
                if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast) return "";
                var b6 = ip.GetAddressBytes();
                if ((b6[0] & 0xFE) == 0xFC) return "";   // fc00::/7 private
                var c = Now();
                // An IPv6 address cannot be placed in a country here: only a "only these countries" list that is loaded refuses it.
                if (c.Active && c.Settings.Mode == "allow") return "country";
            }
            return "";
        }
        catch (Exception) { return ""; }
    }

    public static bool IsAllowed(IPAddress? ip) => Refusal(ip).Length == 0;

    // ───────── the monitor's side ─────────

    /// <summary>True while the filter is switched on (the part of /api/live).</summary>
    public static bool IsOn()
    {
        try { return Now().Settings.On; }
        catch (Exception) { return false; }
    }

    /// <summary>The "country" object of GET /api/harden.</summary>
    public static JsonObject Describe()
    {
        var c = Now();
        var countries = new JsonArray();
        foreach (var cc in c.Settings.Countries) countries.Add(cc);
        var missing = new JsonArray();
        foreach (var cc in c.Settings.Countries)
            if (!c.Have.Contains(cc)) missing.Add(cc);
        var note = refreshNote;
        if (note.Length == 0 && c.Settings.On && !c.Ready)
            note = c.Settings.Countries.Count == 0
                ? "Choose at least one country."
                : "The list of addresses for these countries has not been loaded yet, so the filter is not active.";
        return new JsonObject
        {
            ["on"] = c.Settings.On,
            ["mode"] = c.Settings.Mode,
            ["countries"] = countries,
            ["listReady"] = c.Ready,
            ["updatedAt"] = c.Oldest == DateTime.MinValue ? "" : new DateTimeOffset(c.Oldest).ToString("o"),
            ["ranges"] = c.Ranges,
            ["directOnly"] = true,
            ["missing"] = missing,
            ["refreshing"] = refreshing,
            ["note"] = note,
        };
    }

    /// <summary>True when a refresh is due: a chosen country has no list yet or its list is older than a week.</summary>
    public static bool RefreshDue()
    {
        var s = ReadSettings();
        if (!s.On || s.Countries.Count == 0) return false;
        foreach (var cc in s.Countries)
        {
            try
            {
                var path = ZonePath(cc);
                if (!File.Exists(path) || DateTime.UtcNow - File.GetLastWriteTimeUtc(path) > RefreshEvery) return true;
            }
            catch (Exception) { return true; }
        }
        return false;
    }

    static HttpClient Client()
    {
        if (http is not null) return http;
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("SIRemote-Monitor");
        http = h;
        return h;
    }

    /// <summary>
    /// Downloads the lists of the chosen countries: all of them when <paramref name="force"/>, otherwise the ones that are missing or older than a week.
    /// A country that fails keeps the list it had. One refresh runs at a time. Returns a plain sentence about the result ("" when nothing was due).
    /// </summary>
    public static async Task<string> RefreshAsync(bool force, CancellationToken ct)
    {
        if (!await RefreshGate.WaitAsync(0, ct)) return "A refresh is already running.";
        refreshing = true;
        try
        {
            var s = ReadSettings();
            var failed = new List<string>();
            var done = 0;
            foreach (var cc in s.Countries)
            {
                ct.ThrowIfCancellationRequested();
                var path = ZonePath(cc);
                var old = File.Exists(path) && DateTime.UtcNow - File.GetLastWriteTimeUtc(path) <= RefreshEvery;
                if (old && !force) continue;
                if (await DownloadOne(cc, ct)) done++;
                else failed.Add(cc);
            }
            string note;
            if (failed.Count == 0) note = "";
            else note = "The list for " + string.Join(", ", failed) + " could not be loaded. SI Remote keeps what it has and tries again later.";
            refreshNote = note;
            lock (Gate) checkedAt = -100000;
            if (done > 0) Log.Write($"country filter: {done} list(s) updated" + (failed.Count > 0 ? $", {failed.Count} failed" : ""));
            else if (failed.Count > 0) Log.Write($"country filter: {failed.Count} list(s) could not be loaded");
            return note.Length > 0 ? note : done > 0 ? "The lists are up to date." : "";
        }
        finally
        {
            refreshing = false;
            RefreshGate.Release();
        }
    }

    /// <summary>4.14: the SI Remote service's address (set by the monitor), for the copy of a country list the service keeps when ipdeny.com cannot be reached from this server.</summary>
    public static string ServiceBase { get; set; } = "";

    internal static async Task<bool> DownloadOne(string cc, CancellationToken ct)
    {
        if (!IsCode(cc)) return false;
        if (await DownloadFrom("https://www.ipdeny.com/ipblocks/data/aggregated/" + cc.ToLowerInvariant() + "-aggregated.zone", cc, ct)) return true;
        // 4.14 (TSTALLY, 13 Dec 2026): a server that cannot reach ipdeny.com had no India list, so attackers abroad got India's 5 tries
        var b = ServiceBase.TrimEnd('/');
        if (b.Length > 0 && await DownloadFrom(b + "/api/country/" + cc.ToLowerInvariant(), cc, ct)) { Log.Write($"country list {cc}: taken from the SI Remote service (ipdeny.com could not be reached)"); return true; }
        return false;
    }

    static async Task<bool> DownloadFrom(string url, string cc, CancellationToken ct)
    {
        try
        {
            using var response = await Client().GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode) return false;
            if (response.Content.Headers.ContentLength is long len && len > MaxZoneBytes) return false;
            using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var mem = new MemoryStream();
            var buffer = new byte[16384];
            while (true)
            {
                var n = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct);
                if (n <= 0) break;
                mem.Write(buffer, 0, n);
                if (mem.Length > MaxZoneBytes) return false;
            }
            var text = Encoding.UTF8.GetString(mem.ToArray());
            var ranges = ParseZone(text);
            if (ranges.Count == 0) return false;
            // keep only what was understood, in the plain form
            var sb = new StringBuilder();
            foreach (var (start, end) in ranges)
            {
                var size = (ulong)end - start + 1;
                var bits = 32 - (int)Math.Log2(size);
                sb.Append(Firewall.FormatV4(start)).Append('/').Append(bits).Append('\n');
            }
            HardenStore.WriteText(Path.Combine("country", cc.ToLowerInvariant() + ".txt"), sb.ToString());
            return true;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { return false; }
    }

    /// <summary>Writes the blocked addresses where the link service can read them. Only when the list changed.</summary>
    public static void WriteBlockedMirror(IEnumerable<string> addresses)
    {
        try
        {
            var list = addresses.Where(a => Firewall.TryParseAddress(a, out _)).Distinct(StringComparer.Ordinal).OrderBy(a => a, StringComparer.Ordinal).Take(1000).ToList();
            var key = string.Join(",", list);
            lock (Gate)
            {
                if (key == lastMirror) return;
                lastMirror = key;
            }
            HardenStore.WriteJson("blocked.json", new BlockedMirror { Addresses = list, At = DateTimeOffset.Now.ToString("o") });
        }
        catch (Exception e) { Log.Write($"blocked list for the direct link could not be written: {e.GetType().Name}"); }
    }

    static string lastMirror = "\u0001";
}

/// <summary>
/// 2.9: is an address in India? The wrong-password guard blocks an address outside India at its first wrong password (BruteSettings.ForeignBlock).
/// The list of India's address ranges is the same file the country filter uses (<c>harden\country\in.txt</c>), downloaded by the monitor when it is
/// missing or older than a week (<see cref="EnsureAsync"/>). Only IPv4 can be placed; while the list is not there, nobody counts as outside India.
/// </summary>
internal static class HomeCountry
{
    public const string Code = "IN";
    public const string Name = "India";
    static readonly object Gate = new();
    static uint[] starts = Array.Empty<uint>(), ends = Array.Empty<uint>();
    static long stamp = -1;
    static long checkedAt = -100000;
    static DateTime triedAt = DateTime.MinValue;

    static void Load()
    {
        var tick = Environment.TickCount64;
        lock (Gate)
        {
            if (tick - checkedAt < 60_000) return;
            checkedAt = tick;
            try
            {
                var fi = new FileInfo(CountryList.ZonePath(Code));
                var now = fi.Exists ? fi.LastWriteTimeUtc.Ticks + fi.Length : 0;
                if (now == stamp) return;
                stamp = now;
                if (!fi.Exists) { starts = Array.Empty<uint>(); ends = Array.Empty<uint>(); return; }
                var ranges = CountryList.ParseZone(File.ReadAllText(fi.FullName, Encoding.UTF8));
                ranges.Sort((a, b) => a.Start.CompareTo(b.Start));
                starts = ranges.Select(r => r.Start).ToArray();
                ends = ranges.Select(r => r.End).ToArray();
            }
            catch (Exception e) { Log.Write($"India address list could not be read ({e.GetType().Name})"); }
        }
    }

    /// <summary>4.14: for the Security tab: whether the list is there, how many ranges, when it was written.</summary>
    public static object Status()
    {
        Load();
        string? at = null;
        try { var fi = new FileInfo(CountryList.ZonePath(Code)); if (fi.Exists) at = new DateTimeOffset(fi.LastWriteTimeUtc).ToString("o"); } catch (Exception) { }
        lock (Gate) return new { ready = starts.Length > 1000, ranges = starts.Length, updated = at };
    }

    /// <summary>True when the list of India's addresses is loaded.</summary>
    public static bool Ready { get { Load(); lock (Gate) return starts.Length > 1000; } }

    /// <summary>4.9: a copy of India's address ranges, sorted (empty while the list is not loaded).</summary>
    public static List<(uint Start, uint End)> Ranges()
    {
        Load();
        lock (Gate) return starts.Select((s, i) => (s, ends[i])).ToList();
    }

    /// <summary>True: an IPv4 address outside India. False: in India. Null: it cannot be told (IPv6, or the list is not loaded yet).</summary>
    public static bool? IsForeign(string? addr)
    {
        if (!Firewall.TryParseAddress(addr, out var v)) return null;
        Load();
        lock (Gate)
        {
            if (starts.Length <= 1000) return null;
            int lo = 0, hi = starts.Length - 1;
            while (lo <= hi)
            {
                var mid = lo + ((hi - lo) >> 1);
                if (starts[mid] > v) hi = mid - 1;
                else if (ends[mid] < v) lo = mid + 1;
                else return false;
            }
            return true;
        }
    }

    /// <summary>Downloads the list when it is missing or older than a week (at most one try an hour). Monitor only. Never throws.</summary>
    public static async Task EnsureAsync(CancellationToken ct)
    {
        try
        {
            var path = CountryList.ZonePath(Code);
            var have = File.Exists(path);
            if (have && DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < TimeSpan.FromDays(7)) return;
            if (DateTime.UtcNow - triedAt < (have ? TimeSpan.FromHours(1) : TimeSpan.FromMinutes(10))) return;   // 4.14: every 10 minutes while there is none
            triedAt = DateTime.UtcNow;
            HardenStore.EnsureDir();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var ok = await CountryList.DownloadOne(Code, ct);
            Log.Write(ok ? "India address list updated" : "India address list could not be downloaded; addresses outside India are not blocked at the first try until it is");
            lock (Gate) checkedAt = -100000;
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Log.Write($"India address list: {e.GetType().Name}"); }
    }
}
