using System.Runtime.InteropServices;
using System.Text;

namespace SIRemote;

/// <summary>
/// 2.6 (FILES+PRINT): the transfer folder. When the server allows files, the folder "SI Remote Transfer" in the person's profile is given a drive
/// letter of its own (T:, or the next free letter, remembered per Windows user) the same way the subst command does, and only THAT drive is shared
/// with the remote screen. On the server it appears as \\tsclient\T ("My PC" in the SI Remote Files window, "T on &lt;PC&gt;" in Explorer). Nothing
/// else on the PC is reachable from the server. The drive lives in this person's logon session only and is made again at every connection.
/// </summary>
internal static class Transfer
{
    public const string FolderName = "SI Remote Transfer";
    /// <summary>The marker the server's Files window looks for, so it shows "My PC" only for SI Remote's own folder.</summary>
    public const string MarkerFile = "SI Remote Transfer.txt";
    const string Preferred = "T";
    const string LetterFile = "transfer-drive.txt";

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool DefineDosDeviceW(uint flags, string deviceName, string? targetPath);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint QueryDosDeviceW(string deviceName, StringBuilder targetPath, uint max);

    const uint DddRemoveDefinition = 0x2;
    const uint DddExactMatchOnRemove = 0x4;

    /// <summary>The folder itself (made when missing).</summary>
    public static string FolderPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), FolderName);

    static string LetterPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SIRemote", LetterFile);

    /// <summary>
    /// Makes sure the folder exists and has its drive letter, and returns that letter as "T:" (ready for the control's drive list and the .rdp line).
    /// Null when no letter could be given (the folder is then not shared; the remote screen still opens). Never throws.
    /// </summary>
    public static string? Prepare()
    {
        try
        {
            var folder = FolderPath;
            Directory.CreateDirectory(folder);
            var marker = Path.Combine(folder, MarkerFile);
            if (!File.Exists(marker))
                File.WriteAllText(marker, "Files you put in this folder can be opened from the office server while you are connected with SI Remote (it appears there as \"My PC\").\r\nFiles the server puts here arrive in this folder.\r\n");

            // the letter already in use for this folder (from an earlier connection in this logon session)
            foreach (var c in Candidates())
            {
                var target = TargetOf(c + ":");
                if (target is not null && SamePath(target, folder)) return c + ":";
            }

            var want = Remembered() ?? Preferred;
            foreach (var c in new[] { want }.Concat(Candidates()).Distinct())
            {
                if (LetterTaken(c)) continue;
                if (!DefineDosDeviceW(0, c + ":", folder)) continue;
                Remember(c);
                return c + ":";
            }
            Log.Write("the transfer folder got no drive letter (none free from T: to Z:); files are not shared this time");
            return null;
        }
        catch (Exception e)
        {
            Log.Write($"the transfer folder could not be prepared ({e.GetType().Name})");
            return null;
        }
    }

    /// <summary>Takes the folder's drive letter away again (used at uninstall; a connection leaves it, the next one reuses it).</summary>
    public static void Release()
    {
        try
        {
            var folder = FolderPath;
            foreach (var c in Candidates())
            {
                var target = TargetOf(c + ":");
                if (target is not null && SamePath(target, folder)) DefineDosDeviceW(DddRemoveDefinition | DddExactMatchOnRemove, c + ":", target);
            }
        }
        catch { /* best effort */ }
    }

    static IEnumerable<string> Candidates()
    {
        yield return Preferred;
        for (var c = 'U'; c <= 'Z'; c++) yield return c.ToString();
        for (var c = 'S'; c >= 'H'; c--) yield return c.ToString();
    }

    /// <summary>What a drive letter points at as subst made it ("C:\Users\...") or null when the letter is not a subst drive.</summary>
    static string? TargetOf(string drive)
    {
        var sb = new StringBuilder(1024);
        var n = QueryDosDeviceW(drive, sb, (uint)sb.Capacity);
        if (n == 0) return null;
        var text = sb.ToString(0, (int)n).TrimEnd('\0');
        // a subst drive reads "\??\C:\folder"; a real volume reads "\Device\HarddiskVolume2"
        const string prefix = @"\??\";
        return text.StartsWith(prefix, StringComparison.Ordinal) ? text.Substring(prefix.Length) : null;
    }

    static bool SamePath(string a, string b) =>
        string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    static bool LetterTaken(string c)
    {
        try
        {
            if (DriveInfo.GetDrives().Any(d => d.Name.StartsWith(c + ":", StringComparison.OrdinalIgnoreCase))) return true;
            var sb = new StringBuilder(64);
            return QueryDosDeviceW(c + ":", sb, (uint)sb.Capacity) != 0;   // a mapped network drive or another subst
        }
        catch { return true; }
    }

    static string? Remembered()
    {
        try
        {
            if (!File.Exists(LetterPath)) return null;
            var c = File.ReadAllText(LetterPath).Trim().TrimEnd(':').ToUpperInvariant();
            return c.Length == 1 && c[0] is >= 'D' and <= 'Z' ? c : null;
        }
        catch { return null; }
    }

    static void Remember(string c)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LetterPath)!);
            File.WriteAllText(LetterPath, c + ":\r\n");
        }
        catch { /* only the memory of the letter is lost; T: is tried first next time anyway */ }
    }
}
