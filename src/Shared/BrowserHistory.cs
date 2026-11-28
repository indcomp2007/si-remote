using System.Buffers.Binary;
using System.Text;

namespace SIRemote;

/// <summary>
/// 2.9: a small read-only reader of SQLite database files, enough to read the tables of a browser's History file (Chrome, Edge). No native
/// library: it walks the table b-tree pages itself (interior 0x05, leaf 0x0D, overflow pages) and decodes the records. The file is first read
/// into memory while the browser keeps it open (FileShare.ReadWrite | Delete), so the browser is never disturbed.
/// </summary>
internal sealed class SqliteLite
{
    readonly byte[] d;
    readonly int ps, usable;
    readonly int pages;

    SqliteLite(byte[] data)
    {
        d = data;
        var raw = BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(16, 2));
        ps = raw == 1 ? 65536 : raw;
        usable = ps - d[20];
        pages = d.Length / ps;
    }

    /// <summary>Reads the database file (at most <paramref name="maxBytes"/>). Null when it is missing, too big, locked or not SQLite.</summary>
    public static SqliteLite? Open(string path, long maxBytes = 400_000_000)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length < 512 || fs.Length > maxBytes) return null;
            var buf = new byte[fs.Length];
            var got = 0;
            while (got < buf.Length) { var n = fs.Read(buf, got, buf.Length - got); if (n <= 0) break; got += n; }
            if (got < 100 || Encoding.ASCII.GetString(buf, 0, 15) != "SQLite format 3") return null;
            var db = new SqliteLite(buf);
            return db.ps >= 512 && db.usable > 400 ? db : null;
        }
        catch { return null; }
    }

    ReadOnlySpan<byte> Page(int n) => n >= 1 && n <= pages ? d.AsSpan((n - 1) * ps, ps) : ReadOnlySpan<byte>.Empty;

    static long Varint(ReadOnlySpan<byte> b, ref int i)
    {
        long v = 0;
        for (var k = 0; k < 8; k++)
        {
            var c = b[i++];
            v = (v << 7) | (long)(c & 0x7f);
            if (c < 0x80) return v;
        }
        return (v << 8) | b[i++];
    }

    byte[] Payload(ReadOnlySpan<byte> pg, int i, long size)
    {
        var p = (int)Math.Min(size, 50_000_000);
        var x = usable - 35;
        if (p <= x) return pg.Slice(i, p).ToArray();
        var m = ((usable - 12) * 32 / 255) - 23;
        var k = m + ((p - m) % (usable - 4));
        var local = k <= x ? k : m;
        var outBuf = new byte[p];
        pg.Slice(i, local).CopyTo(outBuf);
        var have = local;
        var next = (int)BinaryPrimitives.ReadUInt32BigEndian(pg.Slice(i + local, 4));
        var guard = 0;
        while (next != 0 && have < p && guard++ < 100_000)
        {
            var op = Page(next);
            if (op.IsEmpty) break;
            next = (int)BinaryPrimitives.ReadUInt32BigEndian(op.Slice(0, 4));
            var take = Math.Min(usable - 4, p - have);
            op.Slice(4, take).CopyTo(outBuf.AsSpan(have));
            have += take;
        }
        return outBuf;
    }

    static object?[] Record(byte[] b)
    {
        var span = (ReadOnlySpan<byte>)b;
        var i = 0;
        var hs = (int)Varint(span, ref i);
        var types = new List<long>();
        while (i < hs && i < b.Length) types.Add(Varint(span, ref i));
        var p = hs;
        var vals = new object?[types.Count];
        for (var c = 0; c < types.Count; c++)
        {
            var t = types[c];
            if (p > b.Length) break;
            switch (t)
            {
                case 0: vals[c] = null; break;
                case >= 1 and <= 6:
                {
                    var n = t switch { 1 => 1, 2 => 2, 3 => 3, 4 => 4, 5 => 6, _ => 8 };
                    if (p + n > b.Length) return vals;
                    long v = (sbyte)b[p];
                    for (var j = 1; j < n; j++) v = (v << 8) | b[p + j];
                    vals[c] = v; p += n; break;
                }
                case 7:
                    if (p + 8 > b.Length) return vals;
                    vals[c] = BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64BigEndian(span.Slice(p, 8))); p += 8; break;
                case 8: vals[c] = 0L; break;
                case 9: vals[c] = 1L; break;
                default:
                    if (t >= 12 && t % 2 == 0) { var n = (int)((t - 12) / 2); if (p + n > b.Length) return vals; vals[c] = span.Slice(p, n).ToArray(); p += n; }
                    else if (t >= 13) { var n = (int)((t - 13) / 2); if (p + n > b.Length) return vals; vals[c] = Encoding.UTF8.GetString(b, p, n); p += n; }
                    break;
            }
        }
        return vals;
    }

    /// <summary>Every row of the table whose b-tree starts at <paramref name="root"/>, in rowid order: (rowid, columns).</summary>
    public IEnumerable<(long RowId, object?[] Cols)> Rows(int root)
    {
        var stack = new Stack<int>();
        stack.Push(root);
        var visited = 0;
        while (stack.Count > 0)
        {
            if (++visited > pages + 10) yield break;   // a damaged file never loops for ever
            var n = stack.Pop();
            var rows = new List<(long, object?[])>();
            var kids = new List<int>();
            var right = ReadPage(n, rows, kids);
            if (right != 0) { stack.Push(right); for (var j = kids.Count - 1; j >= 0; j--) stack.Push(kids[j]); }
            foreach (var r in rows) yield return r;
        }
    }

    /// <summary>One b-tree page: an interior page fills <paramref name="kids"/> and returns its right-most child; a leaf page fills <paramref name="rows"/>.</summary>
    int ReadPage(int n, List<(long, object?[])> rows, List<int> kids)
    {
        var pg = Page(n);
        if (pg.IsEmpty) return 0;
        var h = n == 1 ? 100 : 0;
        var type = pg[h];
        var count = BinaryPrimitives.ReadUInt16BigEndian(pg.Slice(h + 3, 2));
        if (type == 0x05)
        {
            for (var j = 0; j < count; j++)
            {
                var off = BinaryPrimitives.ReadUInt16BigEndian(pg.Slice(h + 12 + 2 * j, 2));
                kids.Add((int)BinaryPrimitives.ReadUInt32BigEndian(pg.Slice(off, 4)));
            }
            return (int)BinaryPrimitives.ReadUInt32BigEndian(pg.Slice(h + 8, 4));
        }
        if (type != 0x0D) return 0;
        for (var j = 0; j < count; j++)
        {
            int off = BinaryPrimitives.ReadUInt16BigEndian(pg.Slice(h + 8 + 2 * j, 2));
            try
            {
                var size = Varint(pg, ref off);
                var rowid = Varint(pg, ref off);
                rows.Add((rowid, Record(Payload(pg, off, size))));
            }
            catch { /* a damaged cell is skipped */ }
        }
        return 0;
    }

    /// <summary>The first page of a table's b-tree (from sqlite_master), or null when the table is not there.</summary>
    public int? RootOf(string table)
    {
        foreach (var (_, c) in Rows(1))
            if (c.Length >= 4 && c[0] as string == "table" && string.Equals(c[1] as string, table, StringComparison.OrdinalIgnoreCase) && c[3] is long root) return (int)root;
        return null;
    }
}

/// <summary>One page a person opened in a browser.</summary>
internal sealed record BrowserVisit(long At, string User, string Browser, string Profile, string Url, string Title);

/// <summary>
/// 2.9: the browser history of the people of this computer, from Chrome's and Edge's own History files (every profile). Read only, newest
/// visits since the last read (by visit id, kept per file by the caller); sub-frames and pages that are not web pages are left out.
/// </summary>
internal static class BrowserHistory
{
    const long ChromeEpochOffsetMs = 11_644_473_600_000;   // 1601-01-01 to 1970-01-01
    static readonly string[] SkipUsers = { "Public", "Default", "Default User", "All Users", "WDAGUtilityAccount" };

    /// <summary>The History files under every user's folder: (user, browser, profile, path).</summary>
    public static List<(string User, string Browser, string Profile, string Path)> Files()
    {
        var list = new List<(string, string, string, string)>();
        string usersRoot;
        try { usersRoot = Path.Combine(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\", "Users"); } catch { usersRoot = "C:\\Users"; }
        string[] dirs;
        try { dirs = Directory.GetDirectories(usersRoot); } catch { return list; }
        foreach (var dir in dirs)
        {
            var user = Path.GetFileName(dir);
            if (SkipUsers.Contains(user, StringComparer.OrdinalIgnoreCase)) continue;
            foreach (var (browser, sub) in new[] { ("Chrome", @"AppData\Local\Google\Chrome\User Data"), ("Edge", @"AppData\Local\Microsoft\Edge\User Data") })
            {
                var root = Path.Combine(dir, sub);
                string[] profiles;
                try { profiles = Directory.Exists(root) ? Directory.GetDirectories(root) : Array.Empty<string>(); } catch { continue; }
                foreach (var prof in profiles)
                {
                    var name = Path.GetFileName(prof);
                    if (!(name == "Default" || name.StartsWith("Profile ", StringComparison.Ordinal))) continue;
                    var file = Path.Combine(prof, "History");
                    if (File.Exists(file)) list.Add((user, browser, name, file));
                }
            }
        }
        return list;
    }

    /// <summary>
    /// The visits in one History file with an id above <paramref name="afterId"/> and not older than <paramref name="sinceMs"/> (Unix ms), oldest
    /// first, at most <paramref name="max"/>. Returns the highest visit id in the file (to pass next time), or -1 when the file could not be read.
    /// </summary>
    public static long Read(string path, string user, string browser, string profile, long afterId, long sinceMs, int max, List<BrowserVisit> into)
    {
        var db = SqliteLite.Open(path);
        if (db is null) return -1;
        var urlsRoot = db.RootOf("urls");
        var visitsRoot = db.RootOf("visits");
        if (urlsRoot is null || visitsRoot is null) return -1;
        var wanted = new List<(long Id, long UrlId, long At)>();
        var last = 0L;   // the highest visit id in the file (below afterId: the file was started again)
        foreach (var (rowid, c) in db.Rows(visitsRoot.Value))
        {
            if (rowid > last) last = rowid;
            if (rowid <= afterId) continue;
            if (c.Length < 5 || c[1] is not long urlId || c[2] is not long vt) continue;
            var transition = c[4] is long tr ? tr : 0;
            var core = transition & 0xFF;
            if (core == 3 || core == 4) continue;                 // sub-frames: parts of a page, not pages
            var at = vt / 1000 - ChromeEpochOffsetMs;
            if (at < sinceMs) continue;
            wanted.Add((rowid, urlId, at));
        }
        if (wanted.Count > max) { wanted = wanted.Skip(wanted.Count - max).ToList(); }
        if (wanted.Count == 0) return last;
        var need = new HashSet<long>(wanted.Select(w => w.UrlId));
        var urls = new Dictionary<long, (string Url, string Title)>();
        foreach (var (rowid, c) in db.Rows(urlsRoot.Value))
        {
            if (!need.Contains(rowid)) continue;
            urls[rowid] = (c.Length > 1 ? c[1] as string ?? "" : "", c.Length > 2 ? c[2] as string ?? "" : "");
            if (urls.Count == need.Count) break;
        }
        foreach (var w in wanted)
        {
            if (!urls.TryGetValue(w.UrlId, out var u)) continue;
            if (!(u.Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || u.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))) continue;
            into.Add(new BrowserVisit(w.At, user, browser, profile, Cut(u.Url, 600), Cut(u.Title, 200)));
        }
        return last;
    }

    static string Cut(string s, int max) => s.Length <= max ? s : s.Substring(0, max);
}
