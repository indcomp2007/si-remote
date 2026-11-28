using System.Runtime.InteropServices;
using System.Text;

namespace SIRemote;

/// <summary>
/// Makes, reads and removes Windows shortcut files (.lnk) with WScript.Shell (late bound; no extra package), and keeps the list of
/// the shortcuts a program made ("key|file" lines) so a removal deletes exactly those files. Shared by the PC programs
/// (ClientSetup/Shortcuts.cs) and the server program (ServerShortcut). Every method throws on failure: the callers decide what to log.
/// </summary>
internal static class ShortcutFiles
{
    /// <summary>Writes <paramref name="lnk"/> (its folder is created). The icon is the first one of <paramref name="iconFile"/>.</summary>
    public static void Make(string lnk, string target, string args, string workDir, string description, string iconFile)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(lnk)!);
        var type = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("Windows Script Host is not available.");
        object? shell = null;
        object? link = null;
        try
        {
            shell = Activator.CreateInstance(type) ?? throw new InvalidOperationException("Windows Script Host did not start.");
            link = type.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { lnk })
                ?? throw new InvalidOperationException("The shortcut could not be created.");
            var lt = link.GetType();
            Set(lt, link, "TargetPath", target);
            Set(lt, link, "Arguments", args);
            Set(lt, link, "WorkingDirectory", workDir);
            Set(lt, link, "Description", description);
            Set(lt, link, "IconLocation", iconFile + ",0");
            Set(lt, link, "WindowStyle", 1);
            lt.InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, link, null);
        }
        finally
        {
            if (link is not null && Marshal.IsComObject(link)) Marshal.FinalReleaseComObject(link);
            if (shell is not null && Marshal.IsComObject(shell)) Marshal.FinalReleaseComObject(shell);
        }
    }

    static void Set(Type t, object target, string property, object value) =>
        t.InvokeMember(property, System.Reflection.BindingFlags.SetProperty, null, target, new[] { value });

    /// <summary>Where a .lnk points (null when it cannot be read).</summary>
    public static string? TargetOf(string lnk)
    {
        var type = Type.GetTypeFromProgID("WScript.Shell");
        if (type is null) return null;
        object? shell = null;
        object? link = null;
        try
        {
            shell = Activator.CreateInstance(type);
            if (shell is null) return null;
            link = type.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
            return link?.GetType().InvokeMember("TargetPath", System.Reflection.BindingFlags.GetProperty, null, link, null) as string;
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            if (link is not null && Marshal.IsComObject(link)) Marshal.FinalReleaseComObject(link);
            if (shell is not null && Marshal.IsComObject(shell)) Marshal.FinalReleaseComObject(shell);
        }
    }

    /// <summary>Deletes "prefix*.lnk" files of a folder whose target is <paramref name="exe"/> (never anything else). A file that cannot be read or removed is logged and skipped.</summary>
    public static void DeleteMatching(string folder, string prefix, string exe)
    {
        if (!Directory.Exists(folder)) return;
        foreach (var f in Directory.GetFiles(folder, prefix + "*.lnk"))
        {
            try
            {
                // a shortcut with no target (to a Windows folder, for example) or an unreadable one is not ours and is skipped, never stops the others
                var target = TargetOf(f);
                if (!string.IsNullOrWhiteSpace(target) && string.Equals(Path.GetFullPath(target), Path.GetFullPath(exe), StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(f);
                    Log.Write($"shortcut removed: {Path.GetFileNameWithoutExtension(f)}");
                }
            }
            catch (Exception e) { Log.Write($"shortcut {Path.GetFileName(f)} could not be checked or removed: {e.Message}"); }
        }
    }

    /// <summary>File-name-safe name (a name with only odd characters falls back to <paramref name="fallback"/>).</summary>
    public static string CleanName(string? name, string fallback)
    {
        var sb = new StringBuilder();
        foreach (var c in name ?? "")
        {
            if (Array.IndexOf(Path.GetInvalidFileNameChars(), c) >= 0 || char.IsControl(c)) continue;
            sb.Append(c);
        }
        var s = sb.ToString().Trim().TrimEnd('.');
        if (s.Length > 60) s = s[..60].TrimEnd();
        return s.Length == 0 ? fallback : s;
    }

    // ───────────── the list of what was made ─────────────

    public static List<(string Key, string File)> ReadList(string list)
    {
        var rows = new List<(string, string)>();
        try
        {
            if (!File.Exists(list)) return rows;
            foreach (var line in File.ReadAllLines(list))
            {
                var i = line.IndexOf('|');
                if (i > 0 && i < line.Length - 1) rows.Add((line[..i], line[(i + 1)..]));
            }
        }
        catch (Exception e)
        {
            Log.Write($"the shortcut list could not be read: {e.Message}");
        }
        return rows;
    }

    public static void WriteList(string list, List<(string Key, string File)> rows)
    {
        if (rows.Count == 0)
        {
            try { File.Delete(list); } catch (Exception) { /* a leftover list is harmless */ }
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(list)!);
        File.WriteAllLines(list, rows.Select(r => r.Key + "|" + r.File));
    }

    /// <summary>Adds "key|file" to the list (once).</summary>
    public static void Remember(string list, string key, string file)
    {
        var rows = ReadList(list);
        rows.RemoveAll(r => r.Key == key && string.Equals(r.File, file, StringComparison.OrdinalIgnoreCase));
        rows.Add((key, file));
        WriteList(list, rows);
    }

    /// <summary>Deletes the listed files of <paramref name="key"/> (all of them when null) and takes them off the list.</summary>
    public static void RemoveListed(string list, string? key)
    {
        var rows = ReadList(list);
        var keep = new List<(string Key, string File)>();
        foreach (var r in rows)
        {
            if (key is not null && r.Key != key) { keep.Add(r); continue; }
            try
            {
                if (File.Exists(r.File)) File.Delete(r.File);
                Log.Write($"shortcut removed: {Path.GetFileNameWithoutExtension(r.File)}");
            }
            catch (Exception e)
            {
                Log.Write($"shortcut {Path.GetFileName(r.File)} could not be removed: {e.Message}");
                keep.Add(r);
            }
        }
        WriteList(list, keep);
    }
}
