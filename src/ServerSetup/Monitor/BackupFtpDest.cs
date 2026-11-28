using System.Globalization;
using System.Net;
using System.Security.Authentication;
using System.Text;

namespace SIRemote.Monitor;

/// <summary>
/// Backup destination: an FTP or FTPS server (passive mode, optional TLS). The folder is taken relative to the folder the
/// account lands in after sign-in; missing folders are created. FtpWebRequest is marked obsolete (SYSLIB0014), which only
/// produces a warning.
/// </summary>
internal sealed class BackupFtpDest : IBackupDestination
{
    const string TestPrefix = ".sirtest-";
    const int MaxListed = 1000;

    readonly string host;
    readonly int port;
    readonly bool tls;
    readonly string[] dirParts;
    readonly NetworkCredential credential;

    public BackupFtpDest(BackupDest dest, string? secret)
    {
        string h = (dest.Host ?? "").Trim();
        if (h.StartsWith("ftp://", StringComparison.OrdinalIgnoreCase)) h = h.Substring(6);
        else if (h.StartsWith("ftps://", StringComparison.OrdinalIgnoreCase)) h = h.Substring(7);
        h = h.TrimEnd('/');
        if (h.Length == 0) throw new BackupException("Please enter the name of the FTP server.");
        foreach (char c in h)
        {
            if (c <= ' ' || c == '/' || c == '\\' || c == '@' || c == '?' || c == '#')
                throw new BackupException("The FTP server name is not valid. Enter only the name, for example ftp.example.com.");
        }
        if (h.IndexOf(':') >= 0 && !h.StartsWith("[", StringComparison.Ordinal)) h = "[" + h + "]";
        host = h;
        port = dest.Port;
        if (port < 1 || port > 65535) throw new BackupException("The FTP port must be a number between 1 and 65535.");
        tls = dest.Tls;

        List<string> parts = new List<string>();
        string dir = (dest.Directory ?? "").Trim().Replace('\\', '/');
        foreach (string seg in dir.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            string s = seg.Trim();
            if (s.Length == 0 || s == ".") continue;
            if (s == "..") throw new BackupException("The FTP folder may not contain \"..\".");
            foreach (char c in s)
            {
                if (c < ' ') throw new BackupException("The FTP folder name is not valid.");
            }
            parts.Add(s);
        }
        dirParts = parts.ToArray();

        string user = (dest.User ?? "").Trim();
        if (user.Length == 0) credential = new NetworkCredential("anonymous", "anonymous@");
        else credential = new NetworkCredential(user, secret ?? "");
    }

    // ───────── helpers ─────────

    Uri BuildUri(int dirCount, string? file, bool trailingSlash)
    {
        StringBuilder sb = new StringBuilder();
        sb.Append("ftp://").Append(host).Append(':').Append(port.ToString(CultureInfo.InvariantCulture));
        for (int i = 0; i < dirCount; i++) sb.Append('/').Append(Uri.EscapeDataString(dirParts[i]));
        if (file != null) sb.Append('/').Append(Uri.EscapeDataString(file));
        else if (trailingSlash) sb.Append('/');
        return new Uri(sb.ToString());
    }

    FtpWebRequest NewRequest(Uri uri, string method)
    {
        FtpWebRequest r = (FtpWebRequest)WebRequest.Create(uri);
        r.Method = method;
        r.Credentials = credential;
        r.UsePassive = true;
        r.EnableSsl = tls;
        r.UseBinary = true;
        r.KeepAlive = false;
        r.Timeout = 30000;
        r.ReadWriteTimeout = 60000;
        return r;
    }

    static BackupException Map(Exception e)
    {
        if (e is BackupException be) return be;
        if (e is WebException we)
        {
            FtpWebResponse? fr = we.Response as FtpWebResponse;
            if (fr != null)
            {
                switch (fr.StatusCode)
                {
                    case FtpStatusCode.NotLoggedIn:
                        return new BackupException("The FTP user name or password was not accepted.");
                    case FtpStatusCode.ActionNotTakenFileUnavailable:
                    case FtpStatusCode.ActionNotTakenFilenameNotAllowed:
                        return new BackupException("The FTP folder or file was not found, or the account is not allowed to use it.");
                    case FtpStatusCode.ServiceNotAvailable:
                        return new BackupException("The FTP server is not available right now.");
                    default:
                        return new BackupException("The FTP server answered with error " + ((int)fr.StatusCode).ToString(CultureInfo.InvariantCulture) + ".");
                }
            }
            if (we.Status == WebExceptionStatus.TrustFailure || we.Status == WebExceptionStatus.SecureChannelFailure || we.InnerException is AuthenticationException)
                return new BackupException("The security certificate of the FTP server was not accepted.");
            if (we.Status == WebExceptionStatus.Timeout)
                return new BackupException("The FTP server did not answer in time.");
            return new BackupException("Could not connect to the FTP server. Check the address, the port and the firewall.");
        }
        if (e is IOException)
            return new BackupException("The connection to the FTP server was interrupted.");
        if (e is AuthenticationException)
            return new BackupException("The security certificate of the FTP server was not accepted.");
        return new BackupException("The FTP server did not accept the request.");
    }

    static bool IsMissing(Exception e)
    {
        WebException? we = e as WebException;
        FtpWebResponse? fr = we == null ? null : we.Response as FtpWebResponse;
        return fr != null && fr.StatusCode == FtpStatusCode.ActionNotTakenFileUnavailable;
    }

    /// <summary>Sends the request, runs <paramref name="body"/> on the answer and maps every failure to a BackupException.</summary>
    async Task<T> RunAsync<T>(FtpWebRequest r, CancellationToken ct, bool missingIsOk, Func<FtpWebResponse, Task<T>> body)
    {
        ct.ThrowIfCancellationRequested();
        using (ct.Register(() => { try { r.Abort(); } catch (Exception) { } }))
        {
            try
            {
                using (FtpWebResponse resp = (FtpWebResponse)await r.GetResponseAsync().ConfigureAwait(false))
                {
                    return await body(resp).ConfigureAwait(false);
                }
            }
            catch (Exception e)
            {
                ct.ThrowIfCancellationRequested();
                if (missingIsOk && IsMissing(e)) return default!;
                throw Map(e);
            }
        }
    }

    async Task EnsureDirectoryAsync(CancellationToken ct)
    {
        if (dirParts.Length == 0) return;
        try
        {
            await RunAsync<bool>(NewRequest(BuildUri(dirParts.Length, null, true), WebRequestMethods.Ftp.ListDirectory), ct, false,
                resp => Task.FromResult(true)).ConfigureAwait(false);
            return;
        }
        catch (BackupException) { /* probably missing: create it below */ }
        for (int i = 1; i <= dirParts.Length; i++)
        {
            await RunAsync<bool>(NewRequest(BuildUri(i, null, false), WebRequestMethods.Ftp.MakeDirectory), ct, true,
                resp => Task.FromResult(true)).ConfigureAwait(false);
        }
    }

    async Task SendStreamAsync(Stream source, string name, Action<long>? progress, CancellationToken ct)
    {
        FtpWebRequest req = NewRequest(BuildUri(dirParts.Length, name, false), WebRequestMethods.Ftp.UploadFile);
        bool started = false;
        using (ct.Register(() => { try { req.Abort(); } catch (Exception) { } }))
        {
            try
            {
                using (Stream rs = await req.GetRequestStreamAsync().ConfigureAwait(false))
                {
                    started = true;
                    byte[] buffer = new byte[65536];
                    long total = 0;
                    while (true)
                    {
                        ct.ThrowIfCancellationRequested();
                        int n = await source.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false);
                        if (n <= 0) break;
                        await rs.WriteAsync(buffer, 0, n, ct).ConfigureAwait(false);
                        total += n;
                        if (progress != null) progress(total);
                    }
                }
                using (FtpWebResponse resp = (FtpWebResponse)await req.GetResponseAsync().ConfigureAwait(false))
                {
                    // 226: the server has stored the file
                }
            }
            catch (Exception e)
            {
                if (started) await TryDeleteAsync(name).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                throw Map(e);
            }
        }
    }

    async Task TryDeleteAsync(string name)
    {
        try
        {
            using (CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
            {
                await RunAsync<bool>(NewRequest(BuildUri(dirParts.Length, name, false), WebRequestMethods.Ftp.DeleteFile), cts.Token, true,
                    resp => Task.FromResult(true)).ConfigureAwait(false);
            }
        }
        catch (Exception) { /* best effort: a half-sent file is reported as a failed run anyway */ }
    }

    // ───────── IBackupDestination ─────────

    public async Task<string?> TestAsync(CancellationToken ct)
    {
        string name = TestPrefix + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await EnsureDirectoryAsync(ct).ConfigureAwait(false);
            using (MemoryStream ms = new MemoryStream(new byte[] { 0x30 }))
            {
                await SendStreamAsync(ms, name, null, ct).ConfigureAwait(false);
            }
            await RunAsync<bool>(NewRequest(BuildUri(dirParts.Length, name, false), WebRequestMethods.Ftp.DeleteFile), ct, true,
                resp => Task.FromResult(true)).ConfigureAwait(false);
            return null;
        }
        catch (OperationCanceledException) { throw; }
        catch (BackupException e) { return e.Message; }
        catch (Exception e) { return Map(e).Message; }
    }

    public async Task UploadAsync(string localFile, string remoteName, Action<long>? progress, CancellationToken ct)
    {
        BackupDestinations.CheckName(remoteName);
        if (string.IsNullOrEmpty(localFile) || !File.Exists(localFile))
            throw new BackupException("The backup file to send could not be found.");
        await EnsureDirectoryAsync(ct).ConfigureAwait(false);
        FileStream fs;
        try
        {
            fs = new FileStream(localFile, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (Exception)
        {
            throw new BackupException("The backup file to send could not be read.");
        }
        using (fs)
        {
            await SendStreamAsync(fs, remoteName, progress, ct).ConfigureAwait(false);
        }
    }

    public async Task<List<RemoteFile>> ListAsync(CancellationToken ct)
    {
        List<string> names = await RunAsync<List<string>>(
            NewRequest(BuildUri(dirParts.Length, null, true), WebRequestMethods.Ftp.ListDirectory), ct, false,
            async resp =>
            {
                List<string> found = new List<string>();
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    string? line;
                    while ((line = await sr.ReadLineAsync().ConfigureAwait(false)) != null)
                    {
                        string n = line.Trim();
                        int slash = n.LastIndexOf('/');
                        if (slash >= 0) n = n.Substring(slash + 1);
                        if (n.Length == 0 || n == "." || n == "..") continue;
                        if (n.StartsWith(TestPrefix, StringComparison.Ordinal)) continue;
                        found.Add(n);
                        if (found.Count >= MaxListed) break;
                    }
                }
                return found;
            }).ConfigureAwait(false);

        List<RemoteFile> result = new List<RemoteFile>();
        bool haveTimes = true;
        foreach (string n in names)
        {
            ct.ThrowIfCancellationRequested();
            long size;
            try
            {
                size = await RunAsync<long>(NewRequest(BuildUri(dirParts.Length, n, false), WebRequestMethods.Ftp.GetFileSize), ct, false,
                    resp => Task.FromResult(resp.ContentLength)).ConfigureAwait(false);
            }
            catch (BackupException)
            {
                continue; // most likely a sub-folder
            }
            if (size < 0) continue;
            DateTime modified = DateTime.Now;
            if (haveTimes)
            {
                try
                {
                    DateTime t = await RunAsync<DateTime>(NewRequest(BuildUri(dirParts.Length, n, false), WebRequestMethods.Ftp.GetDateTimestamp), ct, false,
                        resp => Task.FromResult(resp.LastModified)).ConfigureAwait(false);
                    modified = t.Kind == DateTimeKind.Utc ? t.ToLocalTime() : t;
                }
                catch (BackupException)
                {
                    haveTimes = false; // this server does not report times
                }
            }
            result.Add(new RemoteFile(n, size, modified));
        }
        return result;
    }

    public async Task DeleteAsync(string remoteName, CancellationToken ct)
    {
        BackupDestinations.CheckName(remoteName);
        await RunAsync<bool>(NewRequest(BuildUri(dirParts.Length, remoteName, false), WebRequestMethods.Ftp.DeleteFile), ct, true,
            resp => Task.FromResult(true)).ConfigureAwait(false);
    }
}
