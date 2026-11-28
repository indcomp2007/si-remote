using System.Text;
using System.Text.Json;

namespace SIRemote;

/// <summary>
/// The Windows sign-in (user name and password) a person chose to remember on this PC, one per server. Stored in
/// %LOCALAPPDATA%\SIRemote\signin-&lt;server id&gt;.dat as Dpapi.Protect(json, machine: false), so only the same Windows account on this
/// PC can read it. The file of 2.1 and earlier (signin.dat, one sign-in for the one server) is taken over by the first server of
/// this PC the first time that server's sign-in is looked up. The password is never written to a log. A file is written to a
/// temporary name first and then moved into place.
/// </summary>
internal static class SavedSignIn
{
    static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SIRemote");

    /// <summary>The file of 2.1 and earlier.</summary>
    static string OldFile => Path.Combine(Dir, "signin.dat");

    public static string FilePath(string serverId) => Path.Combine(Dir, "signin-" + SafeId(serverId) + ".dat");

    /// <summary>Server ids are letters, digits, "-" and "_" already; anything else is replaced so an id can never leave the folder.</summary>
    static string SafeId(string id)
    {
        var chars = (id ?? "").Select(c => char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_' ? c : '_').ToArray();
        var s = new string(chars);
        return s.Length == 0 ? "x" : (s.Length > 64 ? s.Substring(0, 64) : s);
    }

    /// <summary>Gives the old single sign-in file to the first server of this PC (once). Never throws.</summary>
    static void TakeOver(string serverId)
    {
        try
        {
            if (!File.Exists(OldFile)) return;
            var first = ClientConfig.LoadAll().FirstOrDefault();
            if (first is null || first.ServerId != serverId) return;
            var target = FilePath(serverId);
            if (File.Exists(target)) return;
            File.Move(OldFile, target);
        }
        catch { /* the old file stays where it is */ }
    }

    public static bool Exists(string serverId)
    {
        try
        {
            TakeOver(serverId);
            return File.Exists(FilePath(serverId));
        }
        catch { return false; }
    }

    /// <summary>The saved sign-in of a server, or null when there is none or it cannot be read (an unreadable file is deleted).</summary>
    public static (string User, string Password)? Load(string serverId)
    {
        try
        {
            TakeOver(serverId);
            var path = FilePath(serverId);
            if (!File.Exists(path)) return null;
            var plain = Dpapi.Unprotect(File.ReadAllBytes(path));
            if (plain is null)
            {
                Forget(serverId);
                return null;
            }
            using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(plain));
            var user = Jx.Str(doc.RootElement, "user");
            var password = Jx.Str(doc.RootElement, "password");
            if (user.Length == 0 || password.Length == 0)
            {
                Forget(serverId);
                return null;
            }
            return (user, password);
        }
        catch
        {
            Forget(serverId);
            return null;
        }
    }

    /// <summary>Saves the sign-in of a server. False when Windows could not protect it or the file could not be written.</summary>
    public static bool Save(string serverId, string user, string password)
    {
        var path = FilePath(serverId);
        var tmp = path + ".tmp";
        try
        {
            var json = JsonSerializer.Serialize(new { user, password });
            var bytes = Dpapi.Protect(Encoding.UTF8.GetBytes(json), false);
            if (bytes is null) return false;
            Directory.CreateDirectory(Dir);
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, path, true);
            return true;
        }
        catch
        {
            try { File.Delete(tmp); } catch { }
            return false;
        }
    }

    /// <summary>Deletes the saved sign-in of one server for the current Windows user. True when a file was deleted.</summary>
    public static bool Forget(string serverId)
    {
        var deleted = false;
        var path = FilePath(serverId);
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
                deleted = true;
            }
        }
        catch { }
        try { File.Delete(path + ".tmp"); } catch { }
        return deleted;
    }

    /// <summary>Deletes every saved sign-in of the current Windows user (uninstall), the old single file included. True when a file was deleted.</summary>
    public static bool ForgetAll()
    {
        var deleted = false;
        try
        {
            if (File.Exists(OldFile)) { File.Delete(OldFile); deleted = true; }
        }
        catch { }
        try
        {
            if (Directory.Exists(Dir))
            {
                foreach (var f in Directory.GetFiles(Dir, "signin-*.dat*"))
                {
                    try { File.Delete(f); deleted = true; } catch { }
                }
            }
        }
        catch { }
        try { File.Delete(OldFile + ".tmp"); } catch { }
        return deleted;
    }
}
