using Microsoft.Win32;

namespace SIRemote.Monitor;

/// <summary>
/// Notices Remote Desktop settings that Windows policy (for example a domain group policy) keeps changing back after SI Remote wrote them.
/// SI Remote writes them again every 10 minutes and a policy refresh changes them back, so this looks every 30 seconds (from AccountsApi's
/// background loop, and on every /api/accounts) and remembers a difference for 3 hours. The names are those of the "overridden" list:
/// "drives", "printers", "clipboard".
/// </summary>
internal static class OverrideWatch
{
    const string TsPolicy = @"SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services";   // what Enforcer.ApplyMachineRedirection writes
    static readonly TimeSpan Remember = TimeSpan.FromHours(3);
    static readonly TimeSpan Settle = TimeSpan.FromSeconds(90);
    static readonly object Gate = new();
    static readonly Dictionary<string, DateTime> seen = new(StringComparer.Ordinal);
    static readonly DateTime started = DateTime.Now;
    static string? lastProblem;

    /// <summary>Compares what SI Remote wants with what is in the registry now, and remembers every difference.</summary>
    public static void Check(Policy p)
    {
        // Right after a start or a change SI Remote may not have written the values yet.
        if (DateTime.Now - started < Settle || DateTime.Now - p.UpdatedAt < Settle) return;
        List<string> differ;
        try { differ = Differences(p); }
        catch (Exception e)
        {
            if (e.Message != lastProblem)
            {
                lastProblem = e.Message;
                Log.Write($"Remote Desktop policy check failed: {e.Message}");
            }
            return;
        }
        if (differ.Count == 0) return;
        lock (Gate)
        {
            foreach (var name in differ) seen[name] = DateTime.Now;
        }
    }

    /// <summary>Settings found changed back within the last 3 hours (checks once more first).</summary>
    public static List<string> Current(Policy p)
    {
        Check(p);
        lock (Gate)
        {
            return seen.Where(x => DateTime.Now - x.Value < Remember).Select(x => x.Key).OrderBy(x => x, StringComparer.Ordinal).ToList();
        }
    }

    static List<string> Differences(Policy p)
    {
        var list = new List<string>();
        using var k = Registry.LocalMachine.OpenSubKey(TsPolicy);
        int? Read(string name) => k?.GetValue(name) is int v ? v : (int?)null;

        // The same values Enforcer.ApplyMachineRedirection computes: the machine allows the most anyone needs, people's own levels restrict further.
        var levels = p.Users.Select(u => p.ClipFor(u.User)).Append((p.Redirection.CopyOut, p.Redirection.PasteIn)).ToList();
        var copy = levels.Max(x => x.Item1);
        var paste = levels.Max(x => x.Item2);
        var allOff = copy == Clip.Off && paste == Clip.Off;
        int? disableClip = allOff ? 1 : (int?)null;
        int? copyLevel = allOff || copy >= Clip.Everything || !OsInfo.ClipboardDirections ? (int?)null : copy;
        int? pasteLevel = allOff || paste >= Clip.Everything || !OsInfo.ClipboardDirections ? (int?)null : paste;
        int? disableDrives = p.Redirection.Drives ? (int?)null : 1;
        int? disablePrinters = p.Redirection.Printers ? (int?)null : 1;

        if (!SameSwitch(disableDrives, Read("fDisableCdm"))) list.Add("drives");
        if (!SameSwitch(disablePrinters, Read("fDisableCpm"))) list.Add("printers");
        if (!SameSwitch(disableClip, Read("fDisableClip")) || Read("SCClipLevel") != copyLevel || Read("CSClipLevel") != pasteLevel) list.Add("clipboard");
        return list;
    }

    /// <summary>For the fDisable… switches a missing value and 0 both mean "allowed".</summary>
    static bool SameSwitch(int? want, int? have) => ((want ?? 0) != 0) == ((have ?? 0) != 0);
}
