namespace SIRemote;

/// <summary>
/// The hotkey that opens SI Remote, written as text: modifiers from Ctrl, Alt, Shift, Win joined by "+", then one key
/// (A-Z, 0-9 or F1-F12), for example "Ctrl+Alt+Q". The same rules are applied by the admin page and by the Worker.
/// Must contain Ctrl or Alt. Refused: Ctrl alone with C, V, X, Z, A or S; Alt alone with F4; Win with L. (Ctrl+Alt+Delete,
/// Ctrl+Shift+Esc, Alt+Tab are refused because Delete, Esc and Tab are not allowed keys.)
/// </summary>
internal static class HotkeySpec
{
    public const string Default = "Ctrl+Alt+Q";

    /// <summary>Win32 modifier flags (the values RegisterHotKey takes).</summary>
    public const uint ModAlt = 0x1, ModControl = 0x2, ModShift = 0x4, ModWin = 0x8;

    /// <summary>Parses a hotkey text (case and spaces around "+" do not matter). False when it is not allowed.</summary>
    public static bool TryParse(string? text, out uint mods, out uint vk)
    {
        mods = 0;
        vk = 0;
        if (string.IsNullOrWhiteSpace(text) || text.Length > 40) return false;
        var parts = text.Split('+');
        if (parts.Length < 2 || parts.Length > 5) return false;
        uint m = 0;
        for (var i = 0; i < parts.Length - 1; i++)
        {
            uint flag;
            switch (parts[i].Trim().ToLowerInvariant())
            {
                case "ctrl": flag = ModControl; break;
                case "alt": flag = ModAlt; break;
                case "shift": flag = ModShift; break;
                case "win": flag = ModWin; break;
                default: return false;
            }
            if ((m & flag) != 0) return false;   // the same modifier twice
            m |= flag;
        }
        if ((m & (ModControl | ModAlt)) == 0) return false;
        var key = parts[parts.Length - 1].Trim().ToUpperInvariant();
        uint code;
        if (key.Length == 1 && key[0] >= 'A' && key[0] <= 'Z') code = key[0];
        else if (key.Length == 1 && key[0] >= '0' && key[0] <= '9') code = key[0];
        else if (key.Length >= 2 && key.Length <= 3 && key[0] == 'F' && int.TryParse(key.Substring(1), out var f)
                 && f >= 1 && f <= 12 && key.Substring(1) == f.ToString()) code = (uint)(0x70 + f - 1);
        else return false;
        if (m == ModControl && key.Length == 1 && "CVXZAS".IndexOf(key[0]) >= 0) return false;
        if (m == ModAlt && key == "F4") return false;
        if ((m & ModWin) != 0 && key == "L") return false;
        mods = m;
        vk = code;
        return true;
    }

    public static bool IsValid(string? text) => TryParse(text, out _, out _);

    /// <summary>The text in its usual form ("ctrl + alt + q" becomes "Ctrl+Alt+Q"); null when not allowed.</summary>
    public static string? Normalize(string? text)
    {
        if (!TryParse(text, out var mods, out var vk)) return null;
        var s = "";
        if ((mods & ModControl) != 0) s += "Ctrl+";
        if ((mods & ModAlt) != 0) s += "Alt+";
        if ((mods & ModShift) != 0) s += "Shift+";
        if ((mods & ModWin) != 0) s += "Win+";
        if (vk >= 0x70) s += "F" + (vk - 0x70 + 1);
        else s += (char)vk;
        return s;
    }
}
