using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SIRemote.Monitor;

/// <summary>
/// Checks of what the admin page sends for one person (POST /api/account) and for the workspace programs (POST /api/settings),
/// CONTRACT-1.6-api.md §2.4–2.5, and the folder rules shared with the folder browser (GET /api/browse).
/// Each check returns a plain-English sentence for the admin, or null when all is well, and tidies the values it accepts.
/// </summary>
internal static class AccountChecks
{
    public const int MaxTiles = 40, MaxFolders = 8, MaxPcs = 200, MaxCatalog = 40, MaxPeopleWithRules = 500;
    public const int MaxQuotaMb = 10_000_000;       // 2.2: largest disk quota of one folder
    static readonly Regex PcHexId = new(@"^[0-9a-f]{16}$", RegexOptions.Compiled);
    static readonly Regex PcName = new(@"^[A-Za-z0-9_.\-]{1,63}$", RegexOptions.Compiled);
    static readonly Regex AppId = new(@"^[a-z0-9_\-]{1,24}$", RegexOptions.Compiled);
    static readonly Regex HourMinute = new(@"^([0-9]{1,2}):([0-9]{2})$", RegexOptions.Compiled);
    static readonly char[] NotInPaths = Path.GetInvalidPathChars().Concat(new[] { '*', '?', '"', '<', '>', '|' }).Distinct().ToArray();

    // ───────── one person (§2.4) ─────────

    /// <summary>Checks and tidies one person's rule. <paramref name="p"/> is the policy it is about to be stored in (for the list of offered programs).</summary>
    public static string? CheckRule(UserRule r, Policy p)
    {
        r.Mode = (r.Mode ?? "").Trim().ToLowerInvariant();
        if (r.Mode is not ("full" or "workspace")) return "Choose Full desktop or SI Remote workspace.";
        r.Style = (r.Style ?? "").Trim().ToLowerInvariant();
        if (r.Style is "" or "center") r.Style = "centre";
        if (r.Style is not ("centre" or "side")) return "Choose Centre panel or Side panel for the workspace look.";

        var offered = p.Workspace.Catalog.Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
        var tiles = new List<string>();
        foreach (var item in r.Tiles ?? new List<string>())
        {
            var id = (item ?? "").Trim();
            if (id.Length > 0 && !tiles.Contains(id)) tiles.Add(id);
            if (tiles.Count > MaxTiles) return "Up to 40 apps can be shown in a workspace.";
        }
        if (tiles.Any(id => !offered.Contains(id))) return "One of the chosen apps is no longer offered on this server. Reload the page and try again.";
        r.Tiles = tiles;
        r.OpenAtSignIn = (r.OpenAtSignIn ?? "").Trim();
        if (r.OpenAtSignIn.Length > 0 && !tiles.Contains(r.OpenAtSignIn)) return "The app that opens at sign-in must be one of their apps.";

        return CheckFolders(r) ?? CheckHours(r) ?? CheckPcs(r) ?? CheckLimits(r) ?? CheckShare(r);
    }

    /// <summary>2.6: the person's sharing choices; a choice that is not a known word is refused, an all-default object is dropped.</summary>
    static string? CheckShare(UserRule r)
    {
        if (r.Share is null) return null;
        if (r.Share.Clipboard is { } word)
        {
            word = word.Trim().ToLowerInvariant();
            if (word.Length == 0 || word == "default") r.Share.Clipboard = null;
            else if (!ShareRule.ValidClipboard(word)) return "Choose Same as everyone, On, Text only or Off for copy and paste.";
            else r.Share.Clipboard = word;
        }
        if (r.Share.IsDefault()) r.Share = null;
        return null;
    }

    static string? CheckFolders(UserRule r)
    {
        var list = (r.Folders ?? new List<FolderShare>()).Where(x => x is not null).ToList();
        if (list.Count > MaxFolders) return "Up to 8 folders can be shown as drives.";
        var drives = RealDriveLetters();
        var letters = new HashSet<char>();
        var result = new List<FolderShare>();
        foreach (var folder in list)
        {
            var problem = FolderProblem(folder.Path, out var full);
            if (problem is not null) return problem;
            var letter = (folder.Letter ?? "").Trim().TrimEnd(':').ToUpperInvariant();
            if (letter.Length != 1 || letter[0] < 'D' || letter[0] > 'Z') return "Drive letters for folders must be D to Z.";
            if (!letters.Add(letter[0])) return "Each folder needs its own drive letter.";
            if (drives.Contains(letter[0])) return $"{letter}: is already a drive on this server. Choose another letter.";
            var access = (folder.Access ?? "").Trim().ToLowerInvariant();
            if (access is not ("rw" or "ro")) return "Choose Read and write or Read only for each folder.";
            var name = Clean(folder.Name, 200);
            if (name.Length > 40) return "Folder names can be up to 40 characters.";
            if (name.Length == 0) name = DefaultName(full);
            // 2.2: a disk quota (MB) only for read-and-write folders; 0 or empty = none.
            var quota = folder.QuotaMb;
            if (quota != 0)
            {
                if (access != "rw") return "A quota applies only to read-and-write folders.";
                if (quota < 1 || quota > MaxQuotaMb) return "The quota must be between 1 MB and 10,000,000 MB.";
            }
            result.Add(new FolderShare { Name = name, Path = full, Letter = letter, Access = access, QuotaMb = quota });
        }
        r.Folders = result;
        return null;
    }

    static string? CheckHours(UserRule r)
    {
        var h = r.Hours ??= new WorkHours();
        if (h.Days is not { Length: 7 }) return "Choose the days of the week for the working hours.";
        var start = NormalTime(h.From);
        var end = NormalTime(h.To);
        if (start is null || end is null) return "Working hours must be times like 09:00.";
        if (string.CompareOrdinal(start, end) >= 0) return "The working hours must end after they start.";
        if (h.WarnMinutes is not (5 or 10 or 15)) return "The warning can come 5, 10 or 15 minutes before the end.";
        if (h.On && !h.Days.Any(day => day)) return "Choose at least one working day.";
        h.From = start;
        h.To = end;
        return null;
    }

    static string? CheckPcs(UserRule r)
    {
        var pcs = r.Pcs ??= new PcList();
        pcs.Mode = (pcs.Mode ?? "").Trim().ToLowerInvariant();
        if (pcs.Mode.Length == 0) pcs.Mode = "any";
        if (pcs.Mode is not ("any" or "only")) return "Choose Any PC or Only these PCs.";
        var given = pcs.Names ?? new List<string>();
        if (given.Count > MaxPcs * 2) return "Up to 200 PCs can be listed.";
        var names = new List<string>();
        foreach (var item in given)
        {
            var n = (item ?? "").Trim();
            if (n.Length == 0) continue;
            if (!PcName.IsMatch(n)) return "PC names can use letters, digits, dots, dashes and underscores, up to 63 characters.";
            if (!names.Contains(n, StringComparer.OrdinalIgnoreCase)) names.Add(n);
        }
        if (names.Count > MaxPcs) return "Up to 200 PCs can be listed.";
        // 2.1: PCs by hardware id (16 hex), at most 50, each with a display name of up to 63 characters
        var givenIds = pcs.Ids ?? new List<PcRef>();
        if (givenIds.Count > 50) return "Up to 50 PCs can be chosen by their ID.";
        var ids = new List<PcRef>();
        foreach (var item in givenIds)
        {
            if (item == null) continue;
            var id = (item.Id ?? "").Trim().ToLowerInvariant();
            if (id.Length == 0) continue;
            if (!PcHexId.IsMatch(id)) return "A PC ID has 16 characters: the digits 0 to 9 and the letters a to f.";
            var label = (item.Name ?? "").Trim();
            if (label.Length > 63) return "A PC name can have up to 63 characters.";
            var duplicate = false;
            foreach (var have in ids) if (have.Id == id) duplicate = true;
            if (!duplicate) ids.Add(new PcRef { Id = id, Name = label });
        }
        if (pcs.Mode == "only" && names.Count == 0 && ids.Count == 0) return "Choose at least one PC, or allow any PC.";
        pcs.Names = names;
        pcs.Ids = ids;
        return null;
    }

    /// <summary>The 1.5 parts of a person's rule: program limits and copy/paste levels (Enforcer.Validate checks the rest).</summary>
    static string? CheckLimits(UserRule r)
    {
        var apps = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (exe, limit) in r.Apps ?? new Dictionary<string, int>())
        {
            var key = (exe ?? "").Trim().ToLowerInvariant();
            if (key.Length is 0 or > 64) continue;
            if (limit is < -1 or > 20) return "Program limits must be Not allowed, No limit or 1–20 copies.";
            apps[key] = limit;
        }
        r.Apps = apps;
        if (r.CopyOut is int copy && !Clip.Valid(copy)) return "Unknown setting for copying from the server.";
        if (r.PasteIn is int paste && !Clip.Valid(paste)) return "Unknown setting for pasting into the server.";
        return null;
    }

    static string? NormalTime(string? text)
    {
        var m = HourMinute.Match((text ?? "").Trim());
        if (!m.Success) return null;
        var hour = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        var minute = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        if (hour > 23 || minute > 59) return null;
        return hour.ToString("00", CultureInfo.InvariantCulture) + ":" + minute.ToString("00", CultureInfo.InvariantCulture);
    }

    static string DefaultName(string full)
    {
        var name = Path.GetFileName(full.TrimEnd('\\'));
        if (string.IsNullOrEmpty(name)) name = "Drive " + full[..1].ToUpperInvariant();
        return name.Length > 40 ? name[..40] : name;
    }

    static HashSet<char> RealDriveLetters()
    {
        var set = new HashSet<char>();
        try
        {
            foreach (var d in Environment.GetLogicalDrives())
                if (d.Length > 0) set.Add(char.ToUpperInvariant(d[0]));
        }
        catch (Exception e) { Log.Write($"drive letters could not be read: {e.Message}"); }
        return set;
    }

    // ───────── folders (shared with the folder browser) ─────────

    /// <summary>A folder that may be shown to a workspace person as a drive. Returns a sentence when it may not, otherwise null and the normalised path.</summary>
    public static string? FolderProblem(string? path, out string full)
    {
        full = "";
        var t = (path ?? "").Trim();
        if (t.Length is 0 or > 240 || !IsLocalPath(t)) return "Choose a folder on this server's own disks, like D:\\Data.";
        try { full = Path.GetFullPath(t); }
        catch (Exception) { return "That is not a folder path."; }
        if (full.Length > 3) full = full.TrimEnd('\\');
        if (!IsLocalPath(full)) return "Choose a folder on this server's own disks, like D:\\Data.";
        if (IsProtected(full, true, out var why)) return why;
        if (!Directory.Exists(full)) return $"The folder {full} was not found on this server.";
        try
        {
            if (new DriveInfo(full[..1]).DriveType != DriveType.Fixed) return "Choose a folder on one of this server's own disks.";
        }
        catch (Exception) { return "Choose a folder on one of this server's own disks."; }
        if (HasLink(full)) return "That folder is a link to another place. Choose the folder it points to.";
        return null;
    }

    /// <summary>"D:\…" (or "D:/…") without wildcards or other characters Windows does not allow in a path.</summary>
    public static bool IsLocalPath(string t) =>
        t.Length >= 3 && ((t[0] >= 'A' && t[0] <= 'Z') || (t[0] >= 'a' && t[0] <= 'z')) && t[1] == ':' && (t[2] == '\\' || t[2] == '/') &&
        t.IndexOfAny(NotInPaths) < 0 && t.IndexOf(':', 2) < 0;

    /// <summary>
    /// Folders SI Remote never opens: Windows and SI Remote's own data. For folders shown as drives (<paramref name="forShare"/>) also the whole
    /// system drive and Program Files. <paramref name="full"/> must be normalised (Path.GetFullPath, no trailing "\" except a drive root).
    /// </summary>
    public static bool IsProtected(string full, bool forShare, out string why)
    {
        why = "";
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var siRemote = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SIRemote");
        if (Under(full, windows) || Under(full, siRemote))
        {
            why = forShare
                ? "Folders inside Windows or SI Remote's own folder cannot be shown as drives."
                : "Folders inside Windows and SI Remote's own folder cannot be opened here.";
            return true;
        }
        if (!forShare) return false;

        var systemRoot = Path.GetPathRoot(windows);
        if (string.IsNullOrEmpty(systemRoot)) systemRoot = "C:\\";
        if (full.TrimEnd('\\').Equals(systemRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
        {
            why = "The whole system drive cannot be shown as a drive. Choose a folder on it.";
            return true;
        }
        var programFiles = false;
        if (full.StartsWith(systemRoot, StringComparison.OrdinalIgnoreCase))
        {
            var top = full[systemRoot.Length..].Split('\\')[0];
            programFiles = top.StartsWith("Program Files", StringComparison.OrdinalIgnoreCase);   // Program Files, Program Files (x86) …
        }
        programFiles = programFiles ||
            Under(full, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)) ||
            Under(full, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
        if (programFiles)
        {
            why = "Folders inside Program Files cannot be shown as drives.";
            return true;
        }
        return false;
    }

    /// <summary>True when the folder, or a folder above it, is a link (junction, symbolic link, mount point) to another place.</summary>
    public static bool HasLink(string full)
    {
        try
        {
            var d = new DirectoryInfo(full);
            while (d.Parent is { } parent)
            {
                if ((d.Attributes & FileAttributes.ReparsePoint) != 0) return true;
                d = parent;
            }
            return false;
        }
        catch (Exception) { return true; }   // cannot tell: treat it as a link
    }

    static bool Under(string path, string root)
    {
        var r = (root ?? "").TrimEnd('\\');
        return r.Length > 0 && (path.Equals(r, StringComparison.OrdinalIgnoreCase) || path.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase));
    }

    // ───────── the workspace programs (§2.5) ─────────

    /// <summary>
    /// Checks and tidies the list of programs offered in the workspace. A program that was already on the list with the same path is not looked
    /// for again (it may be on a disk that is slow to wake), every new or moved one must be an existing .exe on this server.
    /// </summary>
    public static string? CheckCatalog(List<WorkspaceApp> list, List<WorkspaceApp> before)
    {
        if (list.Count > MaxCatalog) return "Up to 40 programs can be offered in the workspace.";
        var known = new HashSet<string>(before.Select(a => a.Path ?? ""), StringComparer.OrdinalIgnoreCase);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var a in list)
        {
            if (a is null) return "The list of programs could not be read.";
            a.Id = (a.Id ?? "").Trim();
            a.Name = Clean(a.Name, 200);
            a.Args = Clean(a.Args, 1000);
            a.Ini = Clean(a.Ini, 10);
            if (a.Ini.Length == 0) a.Ini = AppCatalog.Initials(a.Name);
            if (!AppId.IsMatch(a.Id)) return "Each program needs an id of up to 24 small letters, digits, - or _.";
            if (!ids.Add(a.Id)) return "Each program can be offered only once.";
            if (a.Name.Length is 0 or > 40) return "Each program needs a name of up to 40 characters.";
            if (a.Args.Length > 200) return $"{a.Name}: the command line can be up to 200 characters.";
            if (a.Ini.Length > 2) return $"{a.Name}: the letters on the tile can be 1 or 2 characters.";

            var path = (a.Path ?? "").Trim();
            if (AppCatalog.IsAlwaysBlocked(path) || AppCatalog.IsSiRemote(path)) return "That program cannot be offered in a workspace.";
            if (!IsLocalPath(path) || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return $"{a.Name}: choose the program's .exe file on this server.";
            try { path = Path.GetFullPath(path); }
            catch (Exception) { return $"{a.Name}: choose the program's .exe file on this server."; }
            if (AppCatalog.IsAlwaysBlocked(path) || AppCatalog.IsSiRemote(path)) return "That program cannot be offered in a workspace.";
            if (!known.Contains(path) && !File.Exists(path)) return $"{a.Name}: that program was not found on this server.";
            a.Path = path;
        }
        return null;
    }

    // ───────── text ─────────

    /// <summary>Removes control characters, trims, and cuts to <paramref name="max"/> characters.</summary>
    public static string Clean(string? text, int max)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new StringBuilder(Math.Min(text.Length, max + 1));
        foreach (var c in text)
        {
            if (char.IsControl(c)) continue;
            sb.Append(c);
            if (sb.Length > max + 1) break;
        }
        var s = sb.ToString().Trim();
        return s.Length > max ? s[..max] : s;
    }

    /// <summary>A message for a person's screen: line breaks are kept (at most one empty line), every other control character is removed.</summary>
    public static string CleanMessage(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new StringBuilder(Math.Min(text.Length, 2000));
        var breaks = 0;
        foreach (var c in text.Replace("\r\n", "\n").Replace('\r', '\n'))
        {
            if (sb.Length > 1000) break;
            if (c == '\n')
            {
                if (++breaks <= 2) sb.Append('\n');
                continue;
            }
            if (char.IsControl(c)) continue;
            breaks = 0;
            sb.Append(c);
        }
        return sb.ToString().Trim();
    }

    /// <summary>One line for the log of rule actions, e.g. "accounts1: SI Remote workspace with 3 apps and 1 folder, working hours 09:00–19:00".</summary>
    public static string Describe(string user, UserRule r)
    {
        var parts = new List<string>();
        var workspace = string.Equals((r.Mode ?? "").Trim(), "workspace", StringComparison.OrdinalIgnoreCase);
        parts.Add(workspace
            ? $"SI Remote workspace with {Plural(r.Tiles?.Count ?? 0, "app", "apps")} and {Plural(r.Folders?.Count ?? 0, "folder", "folders")}"
            : "full desktop");
        if (r.Hours is { On: true } h) parts.Add($"working hours {h.From}–{h.To}");
        if (r.Pcs is { } pcs && string.Equals(pcs.Mode, "only", StringComparison.OrdinalIgnoreCase))
            parts.Add($"only from {Plural((pcs.Names?.Count ?? 0) + (pcs.Ids?.Count ?? 0), "PC", "PCs")}");
        if (workspace && r.Network) parts.Add("network allowed");   // 2.3
        if (r.Share is { } sh && !sh.IsDefault())   // 2.6
        {
            var bits = new List<string>();
            if (sh.Transfer is bool t) bits.Add("files " + (t ? "on" : "off"));
            if (sh.Print is bool pr) bits.Add("printing " + (pr ? "on" : "off"));
            if (sh.Clipboard is { } c) bits.Add("copy and paste " + (c == "text" ? "text only" : c));
            parts.Add("sharing: " + string.Join(", ", bits));
        }
        if (r.Blocked) parts.Add("blocked");
        return $"{user}: {string.Join(", ", parts)}";
    }

    static string Plural(int n, string one, string many) => n.ToString(CultureInfo.InvariantCulture) + " " + (n == 1 ? one : many);
}
