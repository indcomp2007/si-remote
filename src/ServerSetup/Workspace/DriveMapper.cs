using System.Runtime.InteropServices;
using SIRemote.Monitor;

namespace SIRemote.Workspace;

/// <summary>Maps each of the person's folders to a drive letter for this logon session (DefineDosDevice), and removes the
/// mappings when the shell exits. A letter that is already a real drive is left alone. Mappings live only in this session.</summary>
internal sealed class DriveMapper : IDisposable
{
    const uint DDD_REMOVE_DEFINITION = 0x00000002;
    const uint DDD_EXACT_MATCH_ON_REMOVE = 0x00000004;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool DefineDosDeviceW(uint flags, string deviceName, string? targetPath);

    readonly List<(string Device, string Target)> mapped = new();

    /// <summary>Maps each folder. Returns the set of folder letters (upper-case, no colon) that are usable.</summary>
    public HashSet<string> MapAll(IEnumerable<FolderShare> folders)
    {
        var usable = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        HashSet<string> real;
        try { real = Directory.GetLogicalDrives().Select(d => d.Length > 0 ? char.ToUpperInvariant(d[0]).ToString() : "").ToHashSet(StringComparer.OrdinalIgnoreCase); }
        catch { real = new HashSet<string>(StringComparer.OrdinalIgnoreCase); }

        foreach (var f in folders)
        {
            try
            {
                var letter = NormaliseLetter(f.Letter);
                if (letter is null) { Log.Write($"workspace: folder '{f.Name}' has no usable drive letter; skipped"); continue; }
                var target = f.Path ?? "";
                if (string.IsNullOrWhiteSpace(target) || !Directory.Exists(target))
                {
                    Log.Write($"workspace: folder '{f.Name}' ({target}) does not exist; skipped");
                    continue;
                }
                if (real.Contains(letter))
                {
                    Log.Write($"workspace: drive {letter}: is already in use; folder '{f.Name}' skipped");
                    continue;
                }
                var device = letter + ":";
                if (!DefineDosDeviceW(0, device, target))
                {
                    Log.Write($"workspace: could not map {device} to '{f.Name}' (error {Marshal.GetLastWin32Error()})");
                    continue;
                }
                if (!Directory.Exists(device + "\\"))
                {
                    Log.Write($"workspace: {device} did not become usable; folder '{f.Name}' skipped");
                    DefineDosDeviceW(DDD_REMOVE_DEFINITION | DDD_EXACT_MATCH_ON_REMOVE, device, target);
                    continue;
                }
                mapped.Add((device, target));
                usable.Add(letter);
                Log.Write($"workspace: {device} shows '{f.Name}'");
            }
            catch (Exception e) { Log.Write($"workspace: mapping folder '{f.Name}' failed: {e.Message}"); }
        }
        return usable;
    }

    /// <summary>A single A–Z letter (no colon), or null when the value is not a valid letter.</summary>
    static string? NormaliseLetter(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var c = char.ToUpperInvariant(raw.Trim()[0]);
        return c is >= 'A' and <= 'Z' ? c.ToString() : null;
    }

    public void Dispose()
    {
        foreach (var (device, target) in mapped)
        {
            try { DefineDosDeviceW(DDD_REMOVE_DEFINITION | DDD_EXACT_MATCH_ON_REMOVE, device, target); }
            catch (Exception e) { try { Log.Write($"workspace: removing {device} failed: {e.Message}"); } catch { } }
        }
        mapped.Clear();
    }
}
