using System.Collections.Specialized;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace SIRemote.Monitor;

/// <summary>
/// The real <c>RestoreApp</c> is in <c>RestoreApp.cs</c> (namespace SIRemote, as docs/CONTRACT-1.9.md §6 writes the call). This one lets
/// <c>Monitor.RestoreApp.Run(args)</c> compile too, whichever way Program.cs spells it.
/// </summary>
internal static class RestoreApp
{
    public static void Run(string[] args) { SIRemote.RestoreApp.Run(args); }
}

/// <summary>What the page sends to POST /api/backup.</summary>
internal sealed class BackupPostRequest
{
    public string? Action { get; set; }
    public string? Id { get; set; }
    public BackupJobInput? Job { get; set; }
}

/// <summary>A job as the page sends it. Every field is optional: what is missing keeps its stored value.</summary>
internal sealed class BackupJobInput
{
    public string? Id { get; set; }
    public string? Name { get; set; }
    public bool? Enabled { get; set; }
    public List<BackupSource>? Sources { get; set; }
    public bool[]? Days { get; set; }
    public string? Time { get; set; }
    public int? Keep { get; set; }
    public bool? Encrypt { get; set; }
    public string? Passphrase { get; set; }       // write-only
    public bool? Clear { get; set; }              // true = forget the stored passphrase
    public BackupDestInput? Dest { get; set; }
}

internal sealed class BackupDestInput
{
    public string? Type { get; set; }
    public string? Path { get; set; }
    public string? User { get; set; }
    public string? Host { get; set; }
    public int? Port { get; set; }
    public bool? Tls { get; set; }
    public string? Directory { get; set; }
    public string? Endpoint { get; set; }
    public string? Region { get; set; }
    public string? Bucket { get; set; }
    public string? Prefix { get; set; }
    public string? AccessKey { get; set; }
    public bool? PathStyle { get; set; }
    public string? Secret { get; set; }           // write-only
    public bool? Clear { get; set; }              // true = forget the stored secret
}

/// <summary>
/// GET /api/backup and POST /api/backup (main administrator only): the backup jobs, their runs, and save / delete / run / test / cancel.
/// The scheduler and the run pipeline live in <see cref="BackupRunner"/>, the files in <see cref="BackupStore"/>.
/// Secrets (destination password or key, backup password) are write-only: they are protected on arrival and replies carry
/// only <c>hasSecret</c> / <c>hasPassphrase</c>. See docs/CONTRACT-1.9.md §1.5.
/// </summary>
internal sealed class BackupApi : IApiModule, IBackground
{
    const int MaxJobs = 20;
    const int MaxSources = 20;

    static readonly Regex TimeText = new(@"^([01]\d|2[0-3]):[0-5]\d$", RegexOptions.CultureInvariant);
    static readonly Regex DbName = new(@"^[A-Za-z0-9_\- ]{1,64}$", RegexOptions.CultureInvariant);
    static readonly Regex InstanceName = new(@"^[A-Za-z0-9_\-\\.]{0,64}$", RegexOptions.CultureInvariant);
    static readonly Regex HostName = new(@"^[A-Za-z0-9._\-:\[\]]{1,253}$", RegexOptions.CultureInvariant);
    static readonly Regex RegionName = new(@"^[A-Za-z0-9\-]{1,40}$", RegexOptions.CultureInvariant);
    static readonly Regex BucketName = new(@"^[A-Za-z0-9._\-]{3,63}$", RegexOptions.CultureInvariant);

    readonly MonitorContext ctx;
    readonly BackupStore store;
    readonly BackupRunner runner;
    readonly object saveGate = new();

    public BackupApi(MonitorContext ctx)
    {
        this.ctx = ctx;
        store = new BackupStore();
        runner = new BackupRunner(ctx, store);
    }

    public void Start(CancellationToken stop)
    {
        store.EnsureFolder();
        runner.Start(stop);
    }

    // ───────── routes ─────────

    public bool Handle(string method, string path, NameValueCollection query, string body, Caller who, out MonitorReply reply)
    {
        reply = null!;
        if (path != "/api/backup") return false;
        try
        {
            if (method != "GET" && method != "POST") { reply = Fail("This request is not supported here.", 405); return true; }
            if (!who.Main) { reply = Fail("Only the main administrator can do this.", 403); return true; }
            reply = method == "GET" ? Get() : Post(body);
        }
        catch (Exception e)
        {
            Log.Write($"/api/backup failed: {e.GetType().Name}");
            reply = Fail("Something went wrong on the server. Try again.", 500);
        }
        return true;
    }

    static MonitorReply Ok(object o) => MonitorContext.JsonReply(o);
    static MonitorReply Fail(string message, int status = 400) => MonitorContext.Error(message, status);

    // ───────── GET ─────────

    MonitorReply Get()
    {
        var jobs = store.LoadJobs();
        var runs = store.LoadRuns();
        var newest = runs.OrderByDescending(r => r.StartedAt).ToList();
        var state = runner.Snapshot();
        object? running = null;
        if (state != null)
            running = new { jobId = state.JobId, startedAt = Local(state.StartedAt), step = state.Step, percent = state.Percent };
        return Ok(new
        {
            jobs = jobs.Select(j => JobView(j, newest)).ToList(),
            runs = newest.Take(30).Select(RunView).ToList(),
            running,
            sqlcmd = BackupRunner.FindSqlcmd() != null,
            now = Local(DateTime.Now),
        });
    }

    static DateTime Local(DateTime t) => DateTime.SpecifyKind(t, DateTimeKind.Local);

    static object RunView(BackupRun r) => new
    {
        id = r.Id, jobId = r.JobId, jobName = r.JobName, startedAt = Local(r.StartedAt), endedAt = Local(r.EndedAt),
        ok = r.Ok, bytes = r.Bytes, files = r.Files, file = r.File, message = r.Message,
    };

    static object JobView(BackupJob j, List<BackupRun> newestFirst)
    {
        var last = newestFirst.FirstOrDefault(r => r.JobId == j.Id);
        return new
        {
            id = j.Id, name = j.Name, enabled = j.Enabled,
            sources = j.Sources.Select(s => new { type = s.Type, path = s.Path, database = s.Database, instance = s.Instance }).ToList(),
            days = j.Days, time = j.Time, keep = j.Keep, encrypt = j.Encrypt,
            hasPassphrase = !string.IsNullOrEmpty(j.PassphraseProtected),
            dest = new
            {
                type = j.Dest.Type, path = j.Dest.Path, user = j.Dest.User, hasSecret = !string.IsNullOrEmpty(j.Dest.SecretProtected),
                host = j.Dest.Host, port = j.Dest.Port, tls = j.Dest.Tls, directory = j.Dest.Directory,
                endpoint = j.Dest.Endpoint, region = j.Dest.Region, bucket = j.Dest.Bucket, prefix = j.Dest.Prefix,
                accessKey = j.Dest.AccessKey, pathStyle = j.Dest.PathStyle,
            },
            lastRun = last == null ? null : RunView(last),
        };
    }

    // ───────── POST ─────────

    MonitorReply Post(string body)
    {
        var req = MonitorContext.Read<BackupPostRequest>(body);
        if (req == null) return Fail("The request could not be read.");
        switch (req.Action ?? "")
        {
            case "save": return Save(req.Job, req.Id);
            case "delete": return Delete(req.Id ?? req.Job?.Id);
            case "run": return RunNow(req.Id ?? req.Job?.Id);
            case "cancel":
                runner.Cancel();
                return Ok(new { ok = true, message = "The backup is being stopped." });
            case "test": return Test(req.Id ?? req.Job?.Id, req.Job);
            default: return Fail("That is not something this page can do.");
        }
    }

    MonitorReply Delete(string? id)
    {
        if (string.IsNullOrEmpty(id)) return Fail("No backup was chosen.");
        lock (saveGate)
        {
            if (runner.IsRunning(id)) return Fail("That backup is running now. Stop it first, then delete it.", 409);
            var jobs = store.LoadJobs();
            if (jobs.RemoveAll(j => j.Id == id) == 0) return Fail("That backup no longer exists.", 404);
            store.SaveJobs(jobs);
        }
        Log.Write("a backup job was deleted");
        return Ok(new { ok = true, message = "The backup was deleted. Files already stored at the destination were not touched." });
    }

    MonitorReply RunNow(string? id)
    {
        if (string.IsNullOrEmpty(id)) return Fail("No backup was chosen.");
        var job = store.LoadJobs().FirstOrDefault(j => j.Id == id);
        if (job == null) return Fail("That backup no longer exists.", 404);
        if (!runner.TryStart(job, false)) return Fail("A backup is already running.", 409);
        Log.Write($"backup \"{job.Name}\" was started by an administrator");
        return Ok(new { ok = true, message = "The backup has started." });
    }

    MonitorReply Test(string? id, BackupJobInput? input)
    {
        BackupJob? stored = null;
        if (!string.IsNullOrEmpty(id)) stored = store.LoadJobs().FirstOrDefault(j => j.Id == id);
        if (stored == null && input?.Dest == null) return Fail("Choose where the backup goes first.");
        var current = stored != null ? stored.Dest : new BackupDest();
        var merged = MergeDest(current, input?.Dest, out var problem);
        if (problem != null) return Fail(problem);
        var error = ValidateDest(merged, input?.Dest?.Secret, false);
        if (error != null) return Ok(new { ok = false, message = error });

        string? secret = null;
        if (!string.IsNullOrEmpty(input?.Dest?.Secret)) secret = input!.Dest!.Secret;
        else if (!string.IsNullOrEmpty(merged.SecretProtected))
        {
            secret = BackupStore.Unprotect(merged.SecretProtected);
            if (secret == null)
                return Ok(new { ok = false, message = "The saved password can no longer be read. Type it again." });
        }
        try
        {
            var dest = BackupDestinations.Create(merged, secret);
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                var failure = dest.TestAsync(cts.Token).GetAwaiter().GetResult();
                return Ok(failure == null
                    ? new { ok = true, message = "The destination works." }
                    : new { ok = false, message = failure });
            }
            finally
            {
                if (dest is IDisposable disposable)
                {
                    try { disposable.Dispose(); } catch { /* ignore */ }
                }
            }
        }
        catch (BackupException e) { return Ok(new { ok = false, message = e.Message }); }
        catch (OperationCanceledException) { return Ok(new { ok = false, message = "The destination did not answer in time. Check the address and the network connection." }); }
        catch (Exception e)
        {
            Log.Write($"backup destination test failed: {e.GetType().Name}");
            return Ok(new { ok = false, message = "The destination could not be reached. Check the address and the network connection." });
        }
    }

    // ───────── save ─────────

    MonitorReply Save(BackupJobInput? input, string? topLevelId)
    {
        if (input == null) return Fail("The backup details are missing.");
        if (string.IsNullOrEmpty(input.Id) && !string.IsNullOrEmpty(topLevelId)) input.Id = topLevelId;     // the page sends the id beside the job
        lock (saveGate)
        {
            var jobs = store.LoadJobs();
            BackupJob job;
            var isNew = string.IsNullOrEmpty(input.Id);
            if (isNew)
            {
                if (jobs.Count >= MaxJobs) return Fail($"You can have up to {MaxJobs} backups. Delete one you no longer need first.");
                job = new BackupJob { Id = NewId(jobs), Enabled = true, Days = new[] { true, true, true, true, true, true, true } };
            }
            else
            {
                var found = jobs.FirstOrDefault(j => j.Id == input.Id);
                if (found == null) return Fail("That backup no longer exists.", 404);
                job = BackupStore.Clone(found);
            }

            // apply what was sent
            if (input.Name != null) job.Name = input.Name.Trim();
            if (input.Enabled.HasValue) job.Enabled = input.Enabled.Value;
            if (input.Days != null) job.Days = input.Days;
            if (input.Time != null) job.Time = input.Time.Trim();
            if (input.Keep.HasValue) job.Keep = input.Keep.Value;
            if (input.Encrypt.HasValue) job.Encrypt = input.Encrypt.Value;
            if (input.Sources != null)
            {
                var sources = new List<BackupSource>();
                foreach (var s in input.Sources)
                {
                    if (s == null) continue;
                    var type = (s.Type ?? "").Trim().ToLowerInvariant();
                    if (type == "folder")
                        sources.Add(new BackupSource { Type = "folder", Path = (s.Path ?? "").Trim().Trim('"') });
                    else if (type == "sql")
                        sources.Add(new BackupSource { Type = "sql", Database = (s.Database ?? "").Trim(), Instance = (s.Instance ?? "").Trim() });
                    else
                        return Fail("One of the things to back up is not a folder or a database.");
                }
                job.Sources = sources;
            }

            // passphrase
            if (input.Clear == true) job.PassphraseProtected = "";
            if (!string.IsNullOrEmpty(input.Passphrase))
            {
                if (input.Passphrase.Length < 8 || input.Passphrase.Length > 200)
                    return Fail("The backup password must be 8 to 200 characters long.");
                var protectedText = BackupStore.Protect(input.Passphrase);
                if (protectedText == null) return Fail("Windows could not protect the password on this server. Try again.", 500);
                job.PassphraseProtected = protectedText;
            }
            if (!job.Encrypt) job.PassphraseProtected = "";

            // destination
            var dest = MergeDest(job.Dest, input.Dest, out var problem);
            if (problem != null) return Fail(problem);
            job.Dest = dest;

            var error = ValidateJob(job, jobs, input.Dest?.Secret);
            if (error != null) return Fail(error);

            if (isNew) jobs.Add(job);
            else jobs[jobs.FindIndex(j => j.Id == job.Id)] = job;
            store.SaveJobs(jobs);
            Log.Write($"backup \"{job.Name}\" was {(isNew ? "created" : "changed")}");
            return Ok(new { ok = true, job = JobView(job, store.LoadRuns().OrderByDescending(r => r.StartedAt).ToList()) });
        }
    }

    static string NewId(List<BackupJob> jobs)
    {
        while (true)
        {
            var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();
            if (!jobs.Any(j => j.Id == id)) return id;
        }
    }

    /// <summary>Copies the destination and applies the page's fields. <paramref name="problem"/> is set when a secret could not be protected.</summary>
    static BackupDest MergeDest(BackupDest current, BackupDestInput? input, out string? problem)
    {
        problem = null;
        var d = BackupStore.Clone(current);
        if (input == null) return d;
        var newType = (input.Type ?? "").Trim().ToLowerInvariant();
        if (newType.Length > 0 && newType != d.Type) d = new BackupDest { Type = newType };     // another kind of destination starts clean (no old secret)
        if (input.Path != null) d.Path = input.Path.Trim().Trim('"');
        if (input.User != null) d.User = input.User.Trim();
        if (input.Host != null) d.Host = input.Host.Trim();
        if (input.Port.HasValue) d.Port = input.Port.Value;
        if (input.Tls.HasValue) d.Tls = input.Tls.Value;
        if (input.Directory != null) d.Directory = input.Directory.Trim();
        if (input.Endpoint != null) d.Endpoint = input.Endpoint.Trim();
        if (input.Region != null) d.Region = input.Region.Trim();
        if (input.Bucket != null) d.Bucket = input.Bucket.Trim();
        if (input.Prefix != null) d.Prefix = input.Prefix.Trim();
        if (input.AccessKey != null) d.AccessKey = input.AccessKey.Trim();
        if (input.PathStyle.HasValue) d.PathStyle = input.PathStyle.Value;
        if (input.Clear == true) d.SecretProtected = "";
        if (!string.IsNullOrEmpty(input.Secret))
        {
            if (input.Secret.Length > 500) { problem = "That password or key is too long."; return d; }
            var protectedText = BackupStore.Protect(input.Secret);
            if (protectedText == null) { problem = "Windows could not protect the password on this server. Try again."; return d; }
            d.SecretProtected = protectedText;
        }
        return d;
    }

    // ───────── validation ─────────

    static bool Plain(string text, int max) => text.Length <= max && !text.Any(char.IsControl);

    static string? ValidateJob(BackupJob job, List<BackupJob> others, string? newSecret)
    {
        if (job.Name.Length < 1 || job.Name.Length > 40 || !Plain(job.Name, 40))
            return "Give the backup a name of 1 to 40 characters.";
        var slug = BackupRunner.Slug(job.Name);
        if (others.Any(o => o.Id != job.Id && BackupRunner.Slug(o.Name) == slug))
            return "Another backup has a name that is too similar. Use a different name (letters and numbers).";
        if (job.Sources.Count < 1) return "Choose at least one folder or database to back up.";
        if (job.Sources.Count > MaxSources) return $"A backup can have up to {MaxSources} folders and databases.";
        if (job.Days.Length != 7 || !job.Days.Any(d => d)) return "Choose at least one day of the week.";
        if (!TimeText.IsMatch(job.Time)) return "Choose a time of day like 22:00.";
        if (job.Keep < 1 || job.Keep > 90) return "The number of backups to keep must be between 1 and 90.";
        if (job.Encrypt && string.IsNullOrEmpty(job.PassphraseProtected))
            return "An encrypted backup needs a password of at least 8 characters.";

        var destError = ValidateDest(job.Dest, newSecret, true);
        if (destError != null) return destError;

        foreach (var s in job.Sources)
        {
            if (s.Type == "folder")
            {
                var error = ValidateFolder(s.Path, job.Dest);
                if (error != null) return error;
            }
            else
            {
                if (!DbName.IsMatch(s.Database)) return "A database name may use letters, numbers, spaces, dashes and underscores (up to 64 characters).";
                if (!InstanceName.IsMatch(s.Instance)) return "A SQL Server instance name may use letters, numbers, dots, dashes, underscores and a backslash.";
            }
        }
        return null;
    }

    static string? ValidateFolder(string path, BackupDest dest)
    {
        if (path.Length == 0 || path.Length > 400 || !Plain(path, 400)) return "Type the full path of each folder to back up.";
        string full;
        try
        {
            if (!Path.IsPathRooted(path)) return "Type the full path of each folder, like D:\\Data.";
            full = Path.GetFullPath(path);
        }
        catch (Exception) { return "One of the folder paths is not valid."; }
        bool exists;
        try { exists = Directory.Exists(BackupRunner.LongPath(full)); }
        catch (Exception) { exists = false; }
        if (!exists) return $"The folder \"{BackupRunner.Leaf(full)}\" does not exist on this server. Check the spelling.";
        if (dest.Type == "folder" && dest.Path.Length > 0)
        {
            try
            {
                var target = Path.GetFullPath(dest.Path);
                if (IsInside(full, target)) return "A folder to back up cannot be inside the backup destination.";
                if (IsInside(target, full)) return "The backup destination cannot be inside a folder you are backing up.";
            }
            catch (Exception) { /* the destination check reports a bad path */ }
        }
        return null;
    }

    static bool IsInside(string child, string parent)
    {
        var c = child.TrimEnd('\\');
        var p = parent.TrimEnd('\\');
        return c.Equals(p, StringComparison.OrdinalIgnoreCase) || c.StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Checks the destination fields. <paramref name="forSave"/> also insists on a secret where one is needed.</summary>
    static string? ValidateDest(BackupDest d, string? newSecret, bool forSave)
    {
        var hasSecret = !string.IsNullOrEmpty(d.SecretProtected) || !string.IsNullOrEmpty(newSecret);
        if (d.User.Length > 100 || !Plain(d.User, 100)) return "The user name for the destination is too long.";
        switch (d.Type)
        {
            case "folder":
                if (d.Path.Length == 0) return "Type the folder or network share the backup goes to.";
                if (d.Path.Length > 400 || !Plain(d.Path, 400)) return "The destination folder is not valid.";
                try
                {
                    if (!Path.IsPathRooted(d.Path)) return "Type the full path of the destination, like E:\\Backups or \\\\nas\\backups.";
                    Path.GetFullPath(d.Path);
                }
                catch (Exception) { return "The destination folder is not valid."; }
                return null;
            case "ftp":
                if (d.Host.Length == 0) return "Type the address of the FTP server.";
                if (!HostName.IsMatch(d.Host)) return "The FTP server address is not valid.";
                if (d.Port < 1 || d.Port > 65535) return "The FTP port must be between 1 and 65535.";
                if (d.Directory.Length > 300 || !Plain(d.Directory, 300)) return "The folder on the FTP server is not valid.";
                return null;
            case "s3":
                if (d.Endpoint.Length == 0) return "Type the address of the storage service.";
                if (d.Endpoint.Length > 300 || !Uri.TryCreate(d.Endpoint, UriKind.Absolute, out var uri)
                    || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
                    return "The storage address must start with https://.";
                if (!RegionName.IsMatch(d.Region)) return "Type the region of the storage, for example us-west-1.";
                if (!BucketName.IsMatch(d.Bucket)) return "Type the bucket name (3 to 63 letters, numbers, dots or dashes).";
                if (d.Prefix.Length > 200 || !Plain(d.Prefix, 200)) return "The prefix is not valid.";
                if (d.AccessKey.Length == 0 || d.AccessKey.Length > 128 || !Plain(d.AccessKey, 128) || d.AccessKey.Contains(' '))
                    return "Type the access key of the storage.";
                if (!hasSecret) return "Type the secret key of the storage.";
                return null;
            default:
                return "Choose where the backup goes: a folder, an FTP server or S3-compatible storage.";
        }
    }
}
