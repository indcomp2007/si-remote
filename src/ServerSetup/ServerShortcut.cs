namespace SIRemote;

/// <summary>
/// 2.3: the "SI Remote Server" shortcut on the Desktop shared by every account of this server (Public Desktop). It opens the installed
/// program (SIRemoteServer.exe, the copy setup places in Program Files; the downloaded ServerSetup.exe may be deleted later) with no
/// arguments: the setup and management window, which asks for administrator permission when it starts. Made at setup and on every update
/// (rewritten, so an old icon or path is corrected), removed by "Remove SI Remote". A problem is logged and never stops an install.
/// </summary>
internal static class ServerShortcut
{
    public const string Name = "SI Remote Server";

    static string PublicDesktop => Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
    public static string Path => System.IO.Path.Combine(PublicDesktop, Name + ".lnk");

    public static void Create()
    {
        try
        {
            ShortcutFiles.Make(Path, ServerConfig.ExePath, "", ServerConfig.InstallDir, "Set up and manage SI Remote on this server", ServerConfig.ExePath);
            Log.Write($"desktop shortcut made: {Name}");
        }
        catch (Exception e)
        {
            Log.Write($"desktop shortcut could not be made ({e.GetType().Name}): {e.Message}");
        }
    }

    /// <summary>Deletes the shortcut, and any other "SI Remote Server*.lnk" on the Public Desktop that opens the installed program. Returns a short result for the clean-up log.</summary>
    public static string Remove()
    {
        var had = File.Exists(Path);
        try { if (had) File.Delete(Path); }
        catch (Exception e) { Log.Write($"desktop shortcut could not be removed: {e.Message}"); }
        try { ShortcutFiles.DeleteMatching(PublicDesktop, Name, ServerConfig.ExePath); }
        catch (Exception e) { Log.Write($"desktop shortcuts could not be checked: {e.Message}"); }
        return had ? (File.Exists(Path) ? "could not be removed" : "removed") : "nothing to remove";
    }
}
