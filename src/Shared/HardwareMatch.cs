namespace SIRemote;

/// <summary>
/// Decides whether two hardware reports belong to the same machine. The "stable trio" is the hashed system UUID, base board
/// and first disk; two reports are the same machine when at least two of the three are equal and not empty, so replacing a
/// disk or a board does not lose the PC. Hashes only: raw serial numbers never leave the PC.
/// </summary>
internal static class HardwareMatch
{
    /// <summary>True when at least two of the three stable parts are equal (empty parts never match), or when both ids are equal and not empty.</summary>
    public static bool Same(string? uuidA, string? boardA, string? diskA, string? uuidB, string? boardB, string? diskB)
    {
        var n = 0;
        if (Eq(uuidA, uuidB)) n++;
        if (Eq(boardA, boardB)) n++;
        if (Eq(diskA, diskB)) n++;
        return n >= 2;
    }

    /// <summary>Same machine by id alone (all three parts matched when the id was made) or by two matching parts.</summary>
    public static bool Same(string? idA, string? uuidA, string? boardA, string? diskA, string? idB, string? uuidB, string? boardB, string? diskB)
    {
        if (Eq(idA, idB)) return true;
        return Same(uuidA, boardA, diskA, uuidB, boardB, diskB);
    }

    static bool Eq(string? a, string? b) => !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>16 hex characters (any case).</summary>
    public static bool IsId(string? id)
    {
        if (id == null || id.Length != 16) return false;
        foreach (var c in id)
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F'))) return false;
        return true;
    }

    /// <summary>"ABCD-1234" from the first 8 characters of the id; empty when the id is not valid.</summary>
    public static string ShortId(string? id)
    {
        if (!IsId(id)) return "";
        var s = id!.ToUpperInvariant();
        return s.Substring(0, 4) + "-" + s.Substring(4, 4);
    }
}
