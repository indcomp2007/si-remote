using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace SIRemote.Monitor;

/// <summary>
/// Backup destination: S3-compatible storage (IDrive e2, Cloudflare R2, Amazon S3, MinIO, …). Requests are signed by hand with
/// AWS Signature Version 4 (header form, payload "UNSIGNED-PAYLOAD"), path-style or virtual-hosted. A file goes up in a single PUT,
/// so files above 4.5 GiB are refused. Certificates are checked as usual.
/// </summary>
internal sealed class BackupS3Dest : IBackupDestination
{
    const long MaxSingleUpload = 4831838208L;   // 4.5 GiB
    const string Unsigned = "UNSIGNED-PAYLOAD";

    readonly Uri endpoint;
    readonly string region;
    readonly string bucket;
    readonly string prefix;
    readonly string accessKey;
    readonly string secretKey;
    readonly bool pathStyle;

    public BackupS3Dest(BackupDest dest, string? secret)
    {
        string ep = (dest.Endpoint ?? "").Trim();
        if (ep.Length == 0) throw new BackupException("Please enter the address of the storage service.");
        if (ep.IndexOf("://", StringComparison.Ordinal) < 0) ep = "https://" + ep;
        Uri? u;
        if (!Uri.TryCreate(ep, UriKind.Absolute, out u) || (u.Scheme != "https" && u.Scheme != "http") || string.IsNullOrEmpty(u.Host))
            throw new BackupException("The address of the storage service is not valid. It should look like https://s3.example.com.");
        endpoint = u;

        string r = (dest.Region ?? "").Trim();
        region = r.Length == 0 ? "us-east-1" : r;
        foreach (char c in region)
        {
            bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '_' || c == '.';
            if (!ok) throw new BackupException("The region name is not valid.");
        }

        string b = (dest.Bucket ?? "").Trim();
        if (b.Length == 0) throw new BackupException("Please enter the bucket name.");
        foreach (char c in b)
        {
            bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '_' || c == '.';
            if (!ok || b.Length > 255) throw new BackupException("The bucket name is not valid.");
        }
        bucket = b;

        string p = (dest.Prefix ?? "").Trim().Replace('\\', '/');
        List<string> segs = new List<string>();
        foreach (string s in p.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (s == "." || s == "..") throw new BackupException("The folder prefix is not valid.");
            segs.Add(s);
        }
        prefix = segs.Count == 0 ? "" : string.Join("/", segs) + "/";
        if (Encoding.UTF8.GetByteCount(prefix) > 700) throw new BackupException("The folder prefix is too long.");

        accessKey = (dest.AccessKey ?? "").Trim();
        if (accessKey.Length == 0) throw new BackupException("Please enter the access key.");
        if (string.IsNullOrEmpty(secret)) throw new BackupException("Please enter the secret key.");
        secretKey = secret;
        pathStyle = dest.PathStyle;
    }

    // ───────── signing ─────────

    static string Encode(string s, bool keepSlash)
    {
        StringBuilder sb = new StringBuilder();
        foreach (byte b in Encoding.UTF8.GetBytes(s))
        {
            char c = (char)b;
            if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '_' || c == '.' || c == '~')
                sb.Append(c);
            else if (c == '/' && keepSlash)
                sb.Append('/');
            else
                sb.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    static byte[] Hmac(byte[] key, string data)
    {
        return HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(data));
    }

    static string Hex(byte[] bytes)
    {
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    /// <summary>Builds a signed request. <paramref name="key"/> is the object key without the bucket ("" = the bucket itself).</summary>
    HttpRequestMessage Sign(HttpMethod method, string key, List<KeyValuePair<string, string>>? query, HttpContent? content)
    {
        string hostName = pathStyle ? endpoint.Host : bucket + "." + endpoint.Host;
        string hostHeader = endpoint.IsDefaultPort ? hostName : hostName + ":" + endpoint.Port.ToString(CultureInfo.InvariantCulture);
        string path;
        if (pathStyle) path = "/" + bucket + (key.Length > 0 ? "/" + key : "");
        else path = "/" + key;
        string encodedPath = Encode(path, true);

        List<KeyValuePair<string, string>> encodedQuery = new List<KeyValuePair<string, string>>();
        if (query != null)
        {
            foreach (KeyValuePair<string, string> kv in query)
                encodedQuery.Add(new KeyValuePair<string, string>(Encode(kv.Key, false), Encode(kv.Value, false)));
        }
        encodedQuery.Sort((a, b) =>
        {
            int c = string.CompareOrdinal(a.Key, b.Key);
            return c != 0 ? c : string.CompareOrdinal(a.Value, b.Value);
        });
        StringBuilder qb = new StringBuilder();
        foreach (KeyValuePair<string, string> kv in encodedQuery)
        {
            if (qb.Length > 0) qb.Append('&');
            qb.Append(kv.Key).Append('=').Append(kv.Value);
        }
        string canonicalQuery = qb.ToString();

        DateTime now = DateTime.UtcNow;
        string amzDate = now.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        string dateStamp = now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

        string signedHeaders = "host;x-amz-content-sha256;x-amz-date";
        string canonicalHeaders = "host:" + hostHeader + "\n" + "x-amz-content-sha256:" + Unsigned + "\n" + "x-amz-date:" + amzDate + "\n";
        string canonicalRequest = method.Method + "\n" + encodedPath + "\n" + canonicalQuery + "\n" + canonicalHeaders + "\n" + signedHeaders + "\n" + Unsigned;

        string scope = dateStamp + "/" + region + "/s3/aws4_request";
        string stringToSign = "AWS4-HMAC-SHA256\n" + amzDate + "\n" + scope + "\n" + Hex(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalRequest)));

        byte[] kDate = Hmac(Encoding.UTF8.GetBytes("AWS4" + secretKey), dateStamp);
        byte[] kRegion = Hmac(kDate, region);
        byte[] kService = Hmac(kRegion, "s3");
        byte[] kSigning = Hmac(kService, "aws4_request");
        string signature = Hex(Hmac(kSigning, stringToSign));

        string authorization = "AWS4-HMAC-SHA256 Credential=" + accessKey + "/" + scope + ", SignedHeaders=" + signedHeaders + ", Signature=" + signature;

        string url = endpoint.Scheme + "://" + hostHeader + encodedPath + (canonicalQuery.Length > 0 ? "?" + canonicalQuery : "");
        HttpRequestMessage req = new HttpRequestMessage(method, new Uri(url));
        req.Headers.TryAddWithoutValidation("x-amz-date", amzDate);
        req.Headers.TryAddWithoutValidation("x-amz-content-sha256", Unsigned);
        req.Headers.TryAddWithoutValidation("Authorization", authorization);
        if (content != null) req.Content = content;
        return req;
    }

    static HttpClient NewClient()
    {
        HttpClientHandler handler = new HttpClientHandler();
        handler.AllowAutoRedirect = false;   // a redirect would need a new signature
        HttpClient client = new HttpClient(handler, true);
        client.Timeout = TimeSpan.FromHours(12);
        return client;
    }

    static BackupException MapNet(Exception e)
    {
        if (e is BackupException be) return be;
        if (e is HttpRequestException)
        {
            if (e.InnerException is AuthenticationException)
                return new BackupException("The security certificate of the storage service was not accepted.");
            return new BackupException("Could not reach the storage service. Check the address and the internet connection.");
        }
        if (e is TaskCanceledException || e is TimeoutException)
            return new BackupException("The storage service did not answer in time.");
        if (e is IOException)
            return new BackupException("The connection to the storage service was interrupted.");
        return new BackupException("The storage service could not be used.");
    }

    async Task<HttpResponseMessage> SendAsync(HttpClient http, HttpRequestMessage req, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            return await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            ct.ThrowIfCancellationRequested();
            throw MapNet(e);
        }
    }

    static void CheckStatus(HttpResponseMessage resp)
    {
        if (resp.IsSuccessStatusCode) return;
        int code = (int)resp.StatusCode;
        if (code == 401 || code == 403) throw new BackupException("The access key or secret key was not accepted.");
        if (code == 404) throw new BackupException("The bucket was not found.");
        throw new BackupException("The storage service answered with error " + code.ToString(CultureInfo.InvariantCulture) + ".");
    }

    async Task PutAsync(string key, HttpContent content, CancellationToken ct)
    {
        using (HttpClient http = NewClient())
        using (HttpRequestMessage req = Sign(HttpMethod.Put, key, null, content))
        using (HttpResponseMessage resp = await SendAsync(http, req, ct).ConfigureAwait(false))
        {
            CheckStatus(resp);
        }
    }

    async Task RemoveAsync(string key, CancellationToken ct)
    {
        using (HttpClient http = NewClient())
        using (HttpRequestMessage req = Sign(HttpMethod.Delete, key, null, null))
        using (HttpResponseMessage resp = await SendAsync(http, req, ct).ConfigureAwait(false))
        {
            if ((int)resp.StatusCode == 404) return;   // already gone
            CheckStatus(resp);
        }
    }

    // ───────── IBackupDestination ─────────

    public async Task<string?> TestAsync(CancellationToken ct)
    {
        string key = prefix + "sirtest-" + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (ByteArrayContent content = new ByteArrayContent(new byte[] { 0x30 }))
            {
                await PutAsync(key, content, ct).ConfigureAwait(false);
            }
            await RemoveAsync(key, ct).ConfigureAwait(false);
            return null;
        }
        catch (OperationCanceledException) { throw; }
        catch (BackupException e) { return e.Message; }
        catch (Exception e) { return MapNet(e).Message; }
    }

    public async Task UploadAsync(string localFile, string remoteName, Action<long>? progress, CancellationToken ct)
    {
        BackupDestinations.CheckName(remoteName);
        if (string.IsNullOrEmpty(localFile) || !File.Exists(localFile))
            throw new BackupException("The backup file to send could not be found.");
        long length;
        try { length = new FileInfo(localFile).Length; }
        catch (Exception) { throw new BackupException("The backup file to send could not be read."); }
        if (length > MaxSingleUpload)
            throw new BackupException("This backup is larger than 4.5 GB, which is too big to send in one piece. Please split it into smaller backup jobs.");
        FileStream fs;
        try
        {
            fs = new FileStream(localFile, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (Exception)
        {
            throw new BackupException("The backup file to send could not be read.");
        }
        using (fs)
        using (BackupProgressStream wrapped = new BackupProgressStream(fs, progress))
        using (StreamContent content = new StreamContent(wrapped, 81920))
        {
            content.Headers.ContentLength = length;
            content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            await PutAsync(prefix + remoteName, content, ct).ConfigureAwait(false);
        }
    }

    public async Task<List<RemoteFile>> ListAsync(CancellationToken ct)
    {
        List<RemoteFile> result = new List<RemoteFile>();
        string? token = null;
        int pages = 0;
        using (HttpClient http = NewClient())
        {
            do
            {
                List<KeyValuePair<string, string>> q = new List<KeyValuePair<string, string>>();
                q.Add(new KeyValuePair<string, string>("list-type", "2"));
                q.Add(new KeyValuePair<string, string>("delimiter", "/"));
                if (prefix.Length > 0) q.Add(new KeyValuePair<string, string>("prefix", prefix));
                if (token != null) q.Add(new KeyValuePair<string, string>("continuation-token", token));

                string text;
                using (HttpRequestMessage req = Sign(HttpMethod.Get, "", q, null))
                using (HttpResponseMessage resp = await SendAsync(http, req, ct).ConfigureAwait(false))
                {
                    CheckStatus(resp);
                    try { text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false); }
                    catch (Exception e)
                    {
                        ct.ThrowIfCancellationRequested();
                        throw MapNet(e);
                    }
                }
                token = ParseList(text, result);
                pages++;
            }
            while (token != null && pages < 200);
        }
        return result;
    }

    static string? ChildValue(XElement parent, string localName)
    {
        foreach (XElement child in parent.Elements())
        {
            if (child.Name.LocalName == localName) return child.Value;
        }
        return null;
    }

    /// <summary>Adds the objects of one ListObjectsV2 answer to <paramref name="into"/>; returns the continuation token or null when that was the last page.</summary>
    string? ParseList(string xml, List<RemoteFile> into)
    {
        XDocument doc;
        try { doc = XDocument.Parse(xml); }
        catch (Exception) { throw new BackupException("The storage service gave an answer that could not be read."); }
        if (doc.Root == null) throw new BackupException("The storage service gave an answer that could not be read.");

        foreach (XElement c in doc.Root.Elements())
        {
            if (c.Name.LocalName != "Contents") continue;
            string? key = ChildValue(c, "Key");
            if (string.IsNullOrEmpty(key)) continue;
            if (!key.StartsWith(prefix, StringComparison.Ordinal)) continue;
            string name = key.Substring(prefix.Length);
            if (name.Length == 0 || name.IndexOf('/') >= 0) continue;
            long size = 0;
            string? sizeText = ChildValue(c, "Size");
            if (sizeText != null) long.TryParse(sizeText, NumberStyles.Integer, CultureInfo.InvariantCulture, out size);
            DateTime modified = DateTime.Now;
            string? when = ChildValue(c, "LastModified");
            DateTimeOffset dto;
            if (when != null && DateTimeOffset.TryParse(when, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out dto))
                modified = dto.LocalDateTime;
            into.Add(new RemoteFile(name, size, modified));
        }

        string? truncated = null;
        string? next = null;
        foreach (XElement c in doc.Root.Elements())
        {
            if (c.Name.LocalName == "IsTruncated") truncated = c.Value;
            else if (c.Name.LocalName == "NextContinuationToken") next = c.Value;
        }
        if (truncated != null && string.Equals(truncated.Trim(), "true", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(next))
            return next;
        return null;
    }

    public async Task DeleteAsync(string remoteName, CancellationToken ct)
    {
        BackupDestinations.CheckName(remoteName);
        await RemoveAsync(prefix + remoteName, ct).ConfigureAwait(false);
    }
}

/// <summary>Read-only stream that reports how many bytes have been read from the stream it wraps (used for upload progress).</summary>
internal sealed class BackupProgressStream : Stream
{
    readonly Stream inner;
    readonly Action<long>? progress;
    long total;
    long reported;

    public BackupProgressStream(Stream inner, Action<long>? progress)
    {
        this.inner = inner;
        this.progress = progress;
    }

    void Report(int n)
    {
        if (n > 0) total += n;
        if (progress != null && (n <= 0 || total - reported >= 262144))
        {
            reported = total;
            progress(total);
        }
    }

    public override bool CanRead { get { return true; } }
    public override bool CanSeek { get { return false; } }
    public override bool CanWrite { get { return false; } }
    public override long Length { get { return inner.Length; } }
    public override long Position
    {
        get { return total; }
        set { throw new NotSupportedException(); }
    }

    public override void Flush() { }

    public override int Read(byte[] buffer, int offset, int count)
    {
        int n = inner.Read(buffer, offset, count);
        Report(n);
        return n;
    }

    public override int Read(Span<byte> buffer)
    {
        int n = inner.Read(buffer);
        Report(n);
        return n;
    }

    public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        int n = await inner.ReadAsync(buffer, offset, count, cancellationToken).ConfigureAwait(false);
        Report(n);
        return n;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        int n = await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        Report(n);
        return n;
    }

    public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
    public override void SetLength(long value) { throw new NotSupportedException(); }
    public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
}
