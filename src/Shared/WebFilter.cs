using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace SIRemote;

/// <summary>
/// 2.9: website content filter, for the server itself and for the PCs. It works through the Windows <c>hosts</c> file
/// (<c>%SystemRoot%\System32\drivers\etc\hosts</c>): every blocked domain, and every sub-domain of it, is pointed at 0.0.0.0, so no browser can
/// reach it — Chrome, Edge, Firefox or any other, with no proxy and nothing installed in the browser. SI Remote writes only between its own two
/// marker lines, so the rest of the hosts file is never touched and switching the filter off removes exactly what it added.
/// The built-in "adult" list (blocks well-known porn sites) is an embedded resource; the administrator adds more domains and may allow any of them.
/// This class is shared by the server's monitor (its own hosts file) and the PCs' connector service (each PC's hosts file).
/// </summary>
internal static class WebFilter
{
    public const string Begin = "# ==== SI Remote website filter (do not edit between these lines) ====";
    public const string End = "# ==== SI Remote website filter end ====";
    const int MaxDomains = 200_000;
    static readonly Regex DomainOk = new(@"^(?=.{1,253}$)([a-z0-9](-?[a-z0-9])*\.)+[a-z]{2,}$", RegexOptions.Compiled);
    static readonly object Gate = new();
    static string[]? adultCache;

    static string HostsPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "drivers", "etc", "hosts");

    /// <summary>The built-in "adult" list (an embedded resource, one domain per line; comments and blanks dropped). Read once.</summary>
    public static IReadOnlyList<string> AdultList()
    {
        if (adultCache is not null) return adultCache;
        var list = new List<string>();
        try
        {
            var asm = Assembly.GetExecutingAssembly();
            var name = asm.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith("webfilter-adult.txt", StringComparison.OrdinalIgnoreCase));
            if (name is not null)
            {
                using var s = asm.GetManifestResourceStream(name)!;
                using var r = new StreamReader(s);
                string? line;
                while ((line = r.ReadLine()) is not null)
                {
                    var c = CleanDomain(line);
                    if (c is not null) list.Add(c);
                }
            }
        }
        catch (Exception e) { Log.Write($"website filter: the built-in list could not be read ({e.GetType().Name})"); }
        adultCache = list.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return adultCache;
    }

    /// <summary>A clean domain (lower case, no scheme, no path, no port, no leading "www."), or null when it is not a domain SI Remote can block.</summary>
    public static string? CleanDomain(string? text)
    {
        var t = (text ?? "").Trim().ToLowerInvariant();
        if (t.Length == 0 || t.StartsWith('#')) return null;
        var slash = t.IndexOf("://", StringComparison.Ordinal);
        if (slash >= 0) t = t[(slash + 3)..];
        t = t.Split('/')[0].Split('?')[0].Split('@')[^1].Split(':')[0].Trim().TrimEnd('.');
        if (t.StartsWith("www.", StringComparison.Ordinal)) t = t[4..];
        if (t.StartsWith("*.", StringComparison.Ordinal)) t = t[2..];
        return DomainOk.IsMatch(t) ? t : null;
    }

    /// <summary>The domains to block: the built-in adult list when <paramref name="adult"/>, plus the custom ones, minus the allowed ones. Cleaned and sorted.</summary>
    public static List<string> Resolve(bool adult, IEnumerable<string>? custom, IEnumerable<string>? allow)
    {
        var set = new SortedSet<string>(StringComparer.Ordinal);
        if (adult) foreach (var d in AdultList()) set.Add(d);
        if (custom is not null) foreach (var raw in custom) { var c = CleanDomain(raw); if (c is not null) set.Add(c); }
        if (allow is not null) foreach (var raw in allow) { var c = CleanDomain(raw); if (c is not null) set.Remove(c); }
        return set.Count > MaxDomains ? set.Take(MaxDomains).ToList() : set.ToList();
    }

    /// <summary>
    /// Writes the filter into the hosts file (between the markers). Each domain is pointed at 0.0.0.0, with and without "www.". An empty list removes
    /// the whole SI Remote section. Returns true when the file changed. The rest of the file is kept exactly. Flushes the DNS cache when it changed.
    /// </summary>
    public static bool Apply(IReadOnlyList<string> domains)
    {
        lock (Gate)
        {
            var path = HostsPath;
            var lines = new List<string>();
            try { if (File.Exists(path)) lines.AddRange(File.ReadAllLines(path)); }
            catch (Exception e) { Log.Write($"website filter: the hosts file could not be read ({e.GetType().Name})"); return false; }

            var kept = StripSection(lines);
            var next = new List<string>(kept);
            if (domains.Count > 0)
            {
                while (next.Count > 0 && next[^1].Trim().Length == 0) next.RemoveAt(next.Count - 1);
                next.Add(Begin);
                next.Add("# " + domains.Count + " site(s) blocked by SI Remote, " + DateTime.Now.ToString("yyyy-MM-dd HH:mm") + ". Switch the filter off in SI Remote to remove this.");
                foreach (var d in domains) { next.Add("0.0.0.0 " + d); next.Add("0.0.0.0 www." + d); }
                next.Add(End);
            }

            var before = string.Join("\r\n", lines);
            var after = string.Join("\r\n", next);
            if (before == after) return false;
            try
            {
                var dir = Path.GetDirectoryName(path)!;
                Directory.CreateDirectory(dir);
                var tmp = Path.Combine(dir, "hosts.siremote.tmp");
                File.WriteAllText(tmp, after + "\r\n", new UTF8Encoding(false));
                File.Copy(tmp, path, true);
                File.Delete(tmp);
            }
            catch (Exception e) { Log.Write($"website filter: the hosts file could not be written ({e.GetType().Name}: {e.Message})"); return false; }
            FlushDns();
            return true;
        }
    }

    /// <summary>Removes the SI Remote section from the hosts file (uninstall, or the filter switched off). Never throws.</summary>
    public static bool Clear() => Apply(Array.Empty<string>());

    /// <summary>How many domains the SI Remote section blocks now (each domain counts once, not its www line). -1 when the file cannot be read.</summary>
    public static int Count()
    {
        lock (Gate)
        {
            try
            {
                if (!File.Exists(HostsPath)) return 0;
                var inside = false; var n = 0;
                foreach (var raw in File.ReadAllLines(HostsPath))
                {
                    var t = raw.Trim();
                    if (t == Begin) { inside = true; continue; }
                    if (t == End) { inside = false; continue; }
                    if (inside && t.StartsWith("0.0.0.0 ", StringComparison.Ordinal) && !t.StartsWith("0.0.0.0 www.", StringComparison.Ordinal)) n++;
                }
                return n;
            }
            catch { return -1; }
        }
    }

    static List<string> StripSection(List<string> lines)
    {
        var kept = new List<string>();
        var inside = false;
        foreach (var line in lines)
        {
            var t = line.Trim();
            if (t == Begin) { inside = true; continue; }
            if (t == End) { inside = false; continue; }
            if (!inside) kept.Add(line);
        }
        return kept;
    }

    static void FlushDns()
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "ipconfig.exe"), "/flushdns")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using var p = System.Diagnostics.Process.Start(psi);
            p?.WaitForExit(5000);
        }
        catch { /* the change still holds; the cache clears on its own soon */ }
    }
}
