using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace SIRemote.Monitor;

/// <summary>A program found in the Start menu that an admin can offer as a workspace tile (GET /api/apps).</summary>
internal sealed record FoundApp(string Id, string Name, string Sub, string Path, string Args, string Ini);

/// <summary>
/// The programs of this server's Start menu (all users) that can be offered in the workspace, plus Notepad and Calculator.
/// The list is read on a background thread, kept for 10 minutes, and only the very first request waits for it (at most 10 seconds).
/// </summary>
internal static class AppCatalog
{
    /// <summary>Never offered in a workspace (CONTRACT-1.6-api.md §2.5): they would let a person out of it.</summary>
    public static readonly string[] AlwaysBlocked =
    {
        "cmd.exe", "powershell.exe", "powershell_ise.exe", "pwsh.exe", "regedit.exe", "regedt32.exe",
        "taskmgr.exe", "mmc.exe", "control.exe", "wscript.exe", "cscript.exe", "mshta.exe",
    };

    const int MaxApps = 300;
    static readonly TimeSpan KeepFor = TimeSpan.FromMinutes(10);
    static readonly TimeSpan ScanLimit = TimeSpan.FromSeconds(10);

    // Shortcuts that are not programs to work with: uninstallers, help, read-me, licence, set-up and update helpers, web links.
    static readonly Regex HelperName = new(
        @"(?<![a-z])(uninstall\w*|unins\d+|setup|read ?me|help|licen[cs]e|release notes|web ?site|updater?s?|repair)(?![a-z])",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex HelperFile = new(
        @"^(unins\d+|uninst\w*|setup\w*|install\w*|update\w*|autoupdate\w*|repair\w*)\.exe$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    // Start menu folders with system and start-up tools, which make no sense in a workspace.
    static readonly string[] SkippedFolders =
    {
        "Startup", "Administrative Tools", "Windows Administrative Tools", "System Tools", "Windows System", "Windows PowerShell", "Maintenance",
    };
    static readonly string[] Vendors = { "Microsoft", "Google", "Adobe", "Mozilla" };

    static readonly object Gate = new();
    static List<FoundApp>? cached;
    static DateTime cachedAt;
    static Task? scanning;

    /// <summary>The program list. Returns at once when one is known (a new scan runs in the background when it is older than 10 minutes); the first call waits up to <paramref name="wait"/>.</summary>
    public static List<FoundApp> Get(TimeSpan wait)
    {
        Task running;
        lock (Gate)
        {
            if (cached is not null && DateTime.UtcNow - cachedAt < KeepFor) return cached;
            scanning ??= StartScan();
            running = scanning;
            if (cached is not null) return cached;   // the previous list while the new one is read
        }
        try { running.Wait(wait); }
        catch (Exception) { /* the scan logs its own failure */ }
        lock (Gate) return cached ?? new List<FoundApp>();
    }

    /// <summary>True for the programs that can never be offered in a workspace (compared by file name).</summary>
    public static bool IsAlwaysBlocked(string? path)
    {
        var file = System.IO.Path.GetFileName((path ?? "").Trim());
        return AlwaysBlocked.Contains(file, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>True for SI Remote's own programs (the workspace shell itself, the link, the tunnel).</summary>
    public static bool IsSiRemote(string? path)
    {
        var p = (path ?? "").Trim();
        var dir = ServerConfig.InstallDir.TrimEnd('\\');
        return p.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase) ||
               System.IO.Path.GetFileName(p).Equals("SIRemoteServer.exe", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>1 or 2 letters for a tile when the program's own icon cannot be read: "Tally Prime" → "TP", "Microsoft Excel" → "Ex", "Calculator" → "Ca".</summary>
    public static string Initials(string name)
    {
        var words = Regex.Split(name ?? "", @"[^\p{L}\p{N}]+").Where(part => part.Length > 0).ToList();
        var letters = words.Where(part => char.IsLetter(part[0])).ToList();
        if (letters.Count > 0) words = letters;
        if (words.Count > 1 && Vendors.Contains(words[0], StringComparer.OrdinalIgnoreCase)) words.RemoveAt(0);
        if (words.Count == 0) return "?";
        if (words.Count > 1) return new string(new[] { char.ToUpperInvariant(words[0][0]), char.ToUpperInvariant(words[1][0]) });
        var word = words[0];
        var capitals = word.Where(char.IsUpper).Take(2).ToArray();     // "TallyPrime" → "TP"
        if (capitals.Length == 2) return new string(capitals);
        return word.Length == 1 ? word.ToUpperInvariant() : new string(new[] { char.ToUpperInvariant(word[0]), char.ToLowerInvariant(word[1]) });
    }

    /// <summary>An id made of a–z, 0–9 and "-", at most 24 characters: "Tally Prime" → "tally-prime".</summary>
    public static string Slug(string name)
    {
        var sb = new StringBuilder(24);
        foreach (var c in (name ?? "").ToLowerInvariant())
        {
            if (sb.Length >= 24) break;
            if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9')) sb.Append(c);
            else if (sb.Length > 0 && sb[sb.Length - 1] != '-') sb.Append('-');
        }
        var s = sb.ToString().Trim('-');
        return s.Length == 0 ? "app" : s;
    }

    /// <summary>"tally-prime" + 2 → "tally-prime-2", shortened so it stays within 24 characters.</summary>
    public static string WithSuffix(string id, int n)
    {
        var tail = "-" + n.ToString(CultureInfo.InvariantCulture);
        var head = id.Length + tail.Length > 24 ? id[..Math.Max(1, 24 - tail.Length)].TrimEnd('-') : id;
        return head + tail;
    }

    // ───────── reading the Start menu ─────────

    static Task StartScan()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            List<FoundApp>? list = null;
            try { list = Scan(); }
            catch (Exception e) { Log.Write($"the program list could not be read: {e.Message}"); }
            lock (Gate)
            {
                if (list is not null) { cached = list; cachedAt = DateTime.UtcNow; }
                else if (cached is not null) cachedAt = DateTime.UtcNow - KeepFor + TimeSpan.FromMinutes(1);   // keep the old list, try again in a minute
                else { cached = new List<FoundApp>(); cachedAt = DateTime.UtcNow - KeepFor + TimeSpan.FromMinutes(1); }
                scanning = null;
            }
            done.TrySetResult();
        })
        { IsBackground = true, Name = "SI Remote program list" };
        thread.SetApartmentState(ApartmentState.STA);   // the shortcut reader is a COM object that lives in a single-threaded apartment
        thread.Start();
        return done.Task;
    }

    static List<FoundApp> Scan()
    {
        var clock = Stopwatch.StartNew();
        var root = Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms);   // %ProgramData%\Microsoft\Windows\Start Menu\Programs
        var picks = new List<(string Name, string Target, string Args)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        object? shell = null;
        try
        {
            try
            {
                var type = Type.GetTypeFromProgID("WScript.Shell");
                if (type is not null) shell = Activator.CreateInstance(type);
            }
            catch (Exception e) { Log.Write($"program list: shortcuts cannot be read ({e.Message})"); }

            if (root.Length > 0 && Directory.Exists(root))
            {
                var options = new EnumerationOptions
                {
                    RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 6,
                    AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
                };
                var count = 0;
                foreach (var lnk in Directory.EnumerateFiles(root, "*.lnk", options))
                {
                    if (++count > 3000 || clock.Elapsed > ScanLimit)
                    {
                        Log.Write("program list: stopped after 10 seconds; some programs may be missing");
                        break;
                    }
                    try
                    {
                        if (InSkippedFolder(root, lnk)) continue;
                        var name = System.IO.Path.GetFileNameWithoutExtension(lnk).Trim();
                        if (name.Length == 0 || HelperName.IsMatch(name)) continue;
                        var shortcut = ShortcutTarget(shell, lnk);
                        var target = AdvertisedTarget(lnk) ?? shortcut?.Target;
                        if (target is null || !Offerable(target)) continue;
                        if (seen.Add(target)) picks.Add((name, target, shortcut?.Args ?? ""));
                    }
                    catch (Exception) { /* one broken shortcut never stops the list */ }
                }
            }
        }
        finally
        {
            if (shell is not null)
            {
                try { Marshal.FinalReleaseComObject(shell); }
                catch (Exception) { /* already released */ }
            }
        }

        foreach (var (name, file) in new[] { ("Notepad", "notepad.exe"), ("Calculator", "calc.exe") })
        {
            var path = System.IO.Path.Combine(Environment.SystemDirectory, file);   // %SystemRoot%\System32
            try
            {
                if (File.Exists(path) && seen.Add(path)) picks.Add((name, path, ""));
            }
            catch (Exception) { /* not on this server */ }
        }

        var used = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<FoundApp>();
        foreach (var pick in picks.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).Take(MaxApps))
        {
            var name = pick.Name.Length > 40 ? pick.Name[..40].Trim() : pick.Name;
            var id = Slug(name);
            for (var n = 2; !used.Add(id); n++) id = WithSuffix(Slug(name), n);
            var args = pick.Args.Length > 200 ? "" : pick.Args;   // a command line that long cannot be offered as it is
            result.Add(new FoundApp(id, name, System.IO.Path.GetDirectoryName(pick.Target) ?? "", pick.Target, args, Initials(name)));
        }
        Log.Write($"program list read: {result.Count} programs in {clock.Elapsed.TotalSeconds:0.0} s");
        return result;
    }

    static bool InSkippedFolder(string root, string lnk)
    {
        var dir = System.IO.Path.GetDirectoryName(lnk) ?? "";
        if (dir.Length <= root.Length || !dir.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return false;
        foreach (var part in dir[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
            if (SkippedFolders.Contains(part, StringComparer.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>An existing .exe on this server that may be offered: not always blocked, not Explorer, not SI Remote itself, not an installer helper.</summary>
    static bool Offerable(string target)
    {
        if (!target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !System.IO.Path.IsPathFullyQualified(target)) return false;
        var file = System.IO.Path.GetFileName(target);
        if (IsAlwaysBlocked(target) || IsSiRemote(target) || HelperFile.IsMatch(file) ||
            file.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase)) return false;
        // Windows Installer keeps icon files named *.exe here; they are not the programs.
        var installer = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Installer");
        if (target.StartsWith(installer + "\\", StringComparison.OrdinalIgnoreCase)) return false;
        return File.Exists(target);
    }

    /// <summary>Target and arguments of a shortcut, read with the WScript.Shell object (late bound). Null when it cannot be read.</summary>
    static (string Target, string Args)? ShortcutTarget(object? shell, string lnk)
    {
        if (shell is null) return null;
        object? shortcut = null;
        try
        {
            dynamic reader = shell;
            shortcut = reader.CreateShortcut(lnk);
            if (shortcut is null) return null;
            dynamic link = shortcut;
            object? rawTarget = link.TargetPath;
            object? rawArgs = link.Arguments;
            var target = (rawTarget as string ?? "").Trim();
            if (target.Length == 0) return null;
            return (Environment.ExpandEnvironmentVariables(target), (rawArgs as string ?? "").Trim());
        }
        catch (Exception) { return null; }
        finally
        {
            if (shortcut is not null)
            {
                try { Marshal.FinalReleaseComObject(shortcut); }
                catch (Exception) { /* already released */ }
            }
        }
    }

    /// <summary>
    /// The real program behind an "advertised" Windows Installer shortcut (Office installed from an .msi and others), whose ordinary target is only an icon file.
    /// Null for any other shortcut.
    /// </summary>
    static string? AdvertisedTarget(string lnk)
    {
        try
        {
            var product = new char[39];
            var feature = new char[39];
            var component = new char[39];
            if (MsiGetShortcutTargetW(lnk, product, feature, component) != 0) return null;
            var path = new char[1024];
            var size = path.Length;
            var state = MsiGetComponentPathW(Text(product), Text(component), path, ref size);
            if (state != INSTALLSTATE_LOCAL || size <= 0 || size >= path.Length) return null;
            return new string(path, 0, size);
        }
        catch (Exception) { return null; }   // no Windows Installer, or not an installer shortcut
    }

    static string Text(char[] buffer)
    {
        var end = Array.IndexOf(buffer, '\0');
        return new string(buffer, 0, end < 0 ? buffer.Length : end);
    }

    const int INSTALLSTATE_LOCAL = 3;

    [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int MsiGetShortcutTargetW(string shortcutPath, [Out] char[] productCode, [Out] char[] featureId, [Out] char[] componentCode);

    [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int MsiGetComponentPathW(string product, string component, [Out] char[] path, ref int pathLength);
}
