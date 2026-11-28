using System.Runtime.InteropServices;

namespace SIRemote.Monitor;

/// <summary>
/// Backup destination: a local folder or a network share (\\server\share\folder). With a user name and a password on a
/// network path it signs in to the share for the time of each call (WNetAddConnection2) and signs out afterwards.
/// A file is copied under a temporary name (.partial) and renamed when complete, so a half-copied file is never taken for a backup.
/// </summary>
internal sealed class BackupFolderDest : IBackupDestination
{
    const string PartialSuffix = ".partial";
    const string TestPrefix = ".sirtest-";

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct NetResourceW
    {
        public int dwScope;
        public int dwType;
        public int dwDisplayType;
        public int dwUsage;
        public string? lpLocalName;
        public string? lpRemoteName;
        public string? lpComment;
        public string? lpProvider;
    }

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    static extern int WNetAddConnection2(ref NetResourceW lpNetResource, string? lpPassword, string? lpUserName, int dwFlags);

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    static extern int WNetCancelConnection2(string lpName, int dwFlags, bool fForce);

    const int RESOURCETYPE_DISK = 1;
    const int CONNECT_TEMPORARY = 4;

    readonly string folder;
    readonly string? shareRoot;
    readonly string user;
    readonly string? secret;

    public BackupFolderDest(BackupDest dest, string? secret)
    {
        string p = (dest.Path ?? "").Trim();
        if (p.Length == 0) throw new BackupException("Please enter the folder or network share to back up to.");
        p = p.Replace('/', '\\');
        if (p.Length > 1 && p.EndsWith("\\") && !p.EndsWith(":\\")) p = p.TrimEnd('\\');
        bool unc = p.StartsWith("\\\\");
        if (!unc && !Path.IsPathRooted(p))
            throw new BackupException("The backup folder must be a full path such as D:\\Backups or \\\\server\\share\\Backups.");
        folder = p;
        user = (dest.User ?? "").Trim();
        this.secret = string.IsNullOrEmpty(secret) ? null : secret;
        shareRoot = null;
        if (unc && user.Length > 0)
        {
            string[] parts = p.Substring(2).Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) throw new BackupException("The network path must look like \\\\server\\share\\folder.");
            shareRoot = "\\\\" + parts[0] + "\\" + parts[1];
        }
    }

    // ───────── network sign-in ─────────

    sealed class ShareLogin : IDisposable
    {
        readonly string? remote;
        ShareLogin(string? remote) { this.remote = remote; }

        public static ShareLogin None() { return new ShareLogin(null); }

        public static ShareLogin Open(string root, string user, string? password)
        {
            NetResourceW nr = new NetResourceW();
            nr.dwScope = 0;
            nr.dwType = RESOURCETYPE_DISK;
            nr.dwDisplayType = 0;
            nr.dwUsage = 0;
            nr.lpLocalName = null;
            nr.lpRemoteName = root;
            nr.lpComment = null;
            nr.lpProvider = null;
            int rc = WNetAddConnection2(ref nr, password, user, CONNECT_TEMPORARY);
            if (rc == 0) return new ShareLogin(root);
            // 1219: this PC already has a connection to that server with other credentials; carry on with it.
            if (rc == 1219) return new ShareLogin(null);
            throw new BackupException(NetMessage(rc));
        }

        public void Dispose()
        {
            if (remote == null) return;
            try { WNetCancelConnection2(remote, 0, false); }
            catch (Exception) { /* the connection simply stays until the service restarts */ }
        }
    }

    static string NetMessage(int rc)
    {
        switch (rc)
        {
            case 5:
                return "The network share did not allow this login.";
            case 86:
            case 1326:
                return "The network login was not accepted. Check the user name and password.";
            case 53:
            case 67:
            case 1203:
            case 1222:
            case 1231:
                return "The network share could not be found. Check the name and that the other computer is on.";
            default:
                return "Windows could not connect to the network share (error " + rc.ToString(System.Globalization.CultureInfo.InvariantCulture) + ").";
        }
    }

    ShareLogin Connect()
    {
        if (shareRoot == null) return ShareLogin.None();
        return ShareLogin.Open(shareRoot, user, secret);
    }

    static BackupException Map(Exception e)
    {
        if (e is BackupException be) return be;
        if (e is UnauthorizedAccessException)
            return new BackupException("Windows did not allow SI Remote to write to the backup folder. Check the folder permissions or the network login.");
        if (e is DirectoryNotFoundException)
            return new BackupException("The backup folder or network share could not be found.");
        if (e is PathTooLongException)
            return new BackupException("The backup folder path is too long.");
        if (e is IOException io)
        {
            int code = io.HResult & 0xFFFF;
            if (code == 112 || code == 39) return new BackupException("The backup drive is full.");
            return new BackupException("The backup folder could not be written to. Check that it is available.");
        }
        return new BackupException("The backup folder could not be used.");
    }

    // ───────── IBackupDestination ─────────

    public async Task<string?> TestAsync(CancellationToken ct)
    {
        try
        {
            await Task.Run(() => TestCore(ct), ct).ConfigureAwait(false);
            return null;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception e) { return Map(e).Message; }
    }

    void TestCore(CancellationToken ct)
    {
        using (ShareLogin login = Connect())
        {
            ct.ThrowIfCancellationRequested();
            Directory.CreateDirectory(folder);
            string file = Path.Combine(folder, TestPrefix + Guid.NewGuid().ToString("N") + ".tmp");
            File.WriteAllBytes(file, new byte[] { 0x30 });
            File.Delete(file);
        }
    }

    public async Task UploadAsync(string localFile, string remoteName, Action<long>? progress, CancellationToken ct)
    {
        BackupDestinations.CheckName(remoteName);
        if (string.IsNullOrEmpty(localFile) || !File.Exists(localFile))
            throw new BackupException("The backup file to copy could not be found.");
        using (ShareLogin login = await Task.Run(() => Connect(), ct).ConfigureAwait(false))
        {
            string tmp = "";
            try
            {
                Directory.CreateDirectory(folder);
                string target = Path.Combine(folder, remoteName);
                tmp = target + PartialSuffix;
                using (FileStream src = new FileStream(localFile, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan))
                using (FileStream dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, FileOptions.Asynchronous))
                {
                    byte[] buffer = new byte[1 << 20];
                    long total = 0;
                    while (true)
                    {
                        ct.ThrowIfCancellationRequested();
                        int n = await src.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false);
                        if (n <= 0) break;
                        await dst.WriteAsync(buffer, 0, n, ct).ConfigureAwait(false);
                        total += n;
                        if (progress != null) progress(total);
                    }
                    await dst.FlushAsync(ct).ConfigureAwait(false);
                }
                File.Move(tmp, target, true);
                tmp = "";
            }
            catch (OperationCanceledException)
            {
                TryDelete(tmp);
                throw;
            }
            catch (Exception e)
            {
                TryDelete(tmp);
                throw Map(e);
            }
        }
    }

    static void TryDelete(string file)
    {
        if (string.IsNullOrEmpty(file)) return;
        try { if (File.Exists(file)) File.Delete(file); }
        catch (Exception) { /* nothing more can be done */ }
    }

    public async Task<List<RemoteFile>> ListAsync(CancellationToken ct)
    {
        try
        {
            return await Task.Run(() => ListCore(ct), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception e) { throw Map(e); }
    }

    List<RemoteFile> ListCore(CancellationToken ct)
    {
        List<RemoteFile> result = new List<RemoteFile>();
        using (ShareLogin login = Connect())
        {
            DirectoryInfo di = new DirectoryInfo(folder);
            if (!di.Exists) return result;
            foreach (FileInfo f in di.GetFiles())
            {
                ct.ThrowIfCancellationRequested();
                if (f.Name.EndsWith(PartialSuffix, StringComparison.OrdinalIgnoreCase)) continue;
                if (f.Name.StartsWith(TestPrefix, StringComparison.Ordinal)) continue;
                result.Add(new RemoteFile(f.Name, f.Length, f.LastWriteTime));
            }
        }
        return result;
    }

    public async Task DeleteAsync(string remoteName, CancellationToken ct)
    {
        BackupDestinations.CheckName(remoteName);
        try
        {
            await Task.Run(() =>
            {
                using (ShareLogin login = Connect())
                {
                    ct.ThrowIfCancellationRequested();
                    string file = Path.Combine(folder, remoteName);
                    if (File.Exists(file)) File.Delete(file);
                }
            }, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception e) { throw Map(e); }
    }
}
