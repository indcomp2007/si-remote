using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace SIRemote.Monitor;

/// <summary>What the page shows while a backup runs.</summary>
internal sealed class BackupRunState
{
    public string JobId { get; set; } = "";
    public DateTime StartedAt { get; set; }
    public string Step { get; set; } = "";
    public int? Percent { get; set; }
}

/// <summary>The result of a successful pipeline.</summary>
internal sealed class BackupOutcome
{
    public string File { get; set; } = "";
    public long Bytes { get; set; }
    public int Files { get; set; }
    public int Skipped { get; set; }
    public string Note { get; set; } = "";
}

/// <summary>Counters of the zip stage.</summary>
internal sealed class BackupZipState
{
    public long Done;
    public long Total;
    public int Files;
    public int Skipped;
    public long LastReport;
    public readonly byte[] Chunk = new byte[81920];
    public Action<long, long>? Report;
}

/// <summary>One file found while walking a folder.</summary>
internal readonly record struct BackupWalkItem(string FullPath, long Length, DateTime Modified);

/// <summary>
/// The scheduler and the run pipeline of the backup feature. One run at a time (a lock), on its own thread at below-normal priority.
/// A run: SQL dumps through sqlcmd, one zip of everything (files streamed, never loaded in memory), optional encryption, upload
/// through <see cref="IBackupDestination"/>, retention, a run record and, on failure, the alert "backup-failed".
/// No secret, passphrase or full local path is ever written to the log, to a run message or to a reply.
/// </summary>
internal sealed class BackupRunner
{
    static readonly TimeSpan LateLimit = TimeSpan.FromHours(2);
    static readonly object SqlGate = new();
    static string? sqlcmdCache;
    static DateTime sqlcmdAt = DateTime.MinValue;

    readonly MonitorContext ctx;
    readonly BackupStore store;
    readonly object gate = new();
    BackupRunState? running;                 // guarded by gate
    CancellationTokenSource? runCts;         // guarded by gate
    CancellationToken serviceStop = CancellationToken.None;

    public BackupRunner(MonitorContext ctx, BackupStore store)
    {
        this.ctx = ctx;
        this.store = store;
    }

    // ───────── scheduler ─────────

    public void Start(CancellationToken stop)
    {
        serviceStop = stop;
        store.CleanTemp();
        var t = new Thread(() => SchedulerLoop(stop)) { IsBackground = true, Name = "backup-scheduler", Priority = ThreadPriority.BelowNormal };
        t.Start();
    }

    void SchedulerLoop(CancellationToken stop)
    {
        while (!stop.WaitHandle.WaitOne(TimeSpan.FromSeconds(30)))
        {
            try { CheckSchedule(); }
            catch (Exception e) { Log.Write($"backup schedule check failed: {e.GetType().Name}"); }
        }
    }

    void CheckSchedule()
    {
        lock (gate) { if (running != null) return; }
        var jobs = store.LoadJobs();
        if (jobs.Count == 0) return;
        var now = DateTime.Now;
        var day = ((int)now.DayOfWeek + 6) % 7;       // Monday = 0
        List<BackupRun>? runs = null;
        foreach (var job in jobs)
        {
            if (!job.Enabled || job.Days.Length != 7 || !job.Days[day]) continue;
            if (!TryParseTime(job.Time, out var at)) continue;
            var due = now.Date + at;
            if (now < due) continue;
            if (now - due > LateLimit) continue;
            runs ??= store.LoadRuns();
            var jobId = job.Id;
            var today = now.Date;
            // Only scheduled runs (their id starts with "s") count: a run started by hand in the morning does not cancel the night's backup.
            if (runs.Any(r => r.JobId == jobId && r.Id.StartsWith("s", StringComparison.Ordinal) && r.StartedAt.Date == today)) continue;
            TryStart(job, true);      // false = another run started in the meantime; either way one job per check
            return;
        }
    }

    static bool TryParseTime(string text, out TimeSpan at)
    {
        at = TimeSpan.Zero;
        var parts = (text ?? "").Split(':');
        if (parts.Length != 2) return false;
        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var h) || h > 23) return false;
        if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var m) || m > 59) return false;
        at = new TimeSpan(h, m, 0);
        return true;
    }

    // ───────── control ─────────

    /// <summary>The run that is going now (a copy), or null.</summary>
    public BackupRunState? Snapshot()
    {
        lock (gate)
        {
            if (running == null) return null;
            return new BackupRunState { JobId = running.JobId, StartedAt = running.StartedAt, Step = running.Step, Percent = running.Percent };
        }
    }

    public bool IsRunning(string jobId)
    {
        lock (gate) { return running != null && running.JobId == jobId; }
    }

    public void Cancel()
    {
        lock (gate)
        {
            try { runCts?.Cancel(); } catch { /* already finished */ }
        }
    }

    /// <summary>Starts the job on its own thread. False when another run is going.</summary>
    public bool TryStart(BackupJob job, bool scheduled)
    {
        CancellationTokenSource cts;
        lock (gate)
        {
            if (running != null) return false;
            cts = CancellationTokenSource.CreateLinkedTokenSource(serviceStop);
            runCts = cts;
            running = new BackupRunState { JobId = job.Id, StartedAt = DateTime.Now, Step = "Starting…", Percent = null };
        }
        var copy = BackupStore.Clone(job);
        var thread = new Thread(() => Execute(copy, scheduled, cts)) { IsBackground = true, Name = "backup-run", Priority = ThreadPriority.BelowNormal };
        try { thread.Start(); }
        catch (Exception e)
        {
            Log.Write($"could not start the backup thread: {e.GetType().Name}");
            lock (gate) { running = null; runCts = null; }
            cts.Dispose();
            return false;
        }
        return true;
    }

    void SetStep(string step, int? percent)
    {
        lock (gate)
        {
            if (running == null) return;
            running.Step = step;
            running.Percent = percent;
        }
    }

    static int Pct(int lo, int hi, long done, long total)
    {
        if (total <= 0) return lo;
        var f = Math.Min(1.0, (double)done / total);
        return lo + (int)((hi - lo) * f);
    }

    // ───────── one run ─────────

    void Execute(BackupJob job, bool scheduled, CancellationTokenSource cts)
    {
        var started = DateTime.Now;
        var run = new BackupRun
        {
            Id = (scheduled ? "s" : "m") + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(6)).ToLowerInvariant(),
            JobId = job.Id, JobName = job.Name, StartedAt = started,
        };
        var cancelled = false;
        string? work = null;
        try
        {
            work = store.NewWorkFolder(run.Id);
            var o = Pipeline(job, started, work, cts.Token);
            run.Ok = true;
            run.File = o.File;
            run.Bytes = o.Bytes;
            run.Files = o.Files;
            run.Message = Summary(o);
        }
        catch (OperationCanceledException) when (cts.Token.IsCancellationRequested)
        {
            cancelled = true;
            run.Ok = false;
            run.Message = serviceStop.IsCancellationRequested ? "The backup stopped because the monitor was shut down." : "The backup was cancelled.";
        }
        catch (Exception e)
        {
            run.Ok = false;
            run.Message = Plain(e);
            if (e is not BackupException) Log.Write($"backup \"{job.Name}\" stopped: {e.GetType().Name} (code {e.HResult & 0xFFFF})");
        }
        finally
        {
            if (work != null) TryDeleteFolder(work);
        }
        run.EndedAt = DateTime.Now;
        try { store.AddRun(run); }
        catch (Exception e) { Log.Write($"could not save the backup run: {e.GetType().Name}"); }
        lock (gate) { running = null; runCts = null; }
        try { cts.Dispose(); } catch { /* ignore */ }

        Log.Write($"backup \"{job.Name}\" {(run.Ok ? "finished" : cancelled ? "was cancelled" : "failed")}");
        if (!run.Ok && !cancelled)
        {
            try { ctx.Alerts.Raise("backup-failed", $"Backup \"{job.Name}\" failed: {run.Message}"); }
            catch { /* an alert must never break the run */ }
        }
    }

    static string Summary(BackupOutcome o)
    {
        var text = $"Backed up {o.Files} file{(o.Files == 1 ? "" : "s")} ({FormatSize(o.Bytes)}).";
        if (o.Skipped > 0)
            text += $" {o.Skipped} item{(o.Skipped == 1 ? " was" : "s were")} skipped because {(o.Skipped == 1 ? "it was" : "they were")} in use or could not be read.";
        if (o.Note.Length > 0) text += " " + o.Note;
        return text;
    }

    static string Plain(Exception e)
    {
        if (e is BackupException) return e.Message;
        if (e is OperationCanceledException || e is TimeoutException)
            return "The backup destination did not answer in time. Check the connection and try again.";
        if (e is UnauthorizedAccessException)
            return "SI Remote was not allowed to read or write a file. Check the permissions of the folders involved.";
        if (e is InvalidDataException)
            return "A file could not be packed into the backup.";
        if (e is IOException)
        {
            var code = e.HResult & 0xFFFF;
            if (code == 112 || code == 39)
                return "There is not enough free space on this server's disk for the temporary backup file. Free some space and try again.";
            return "A file could not be read or written while backing up.";
        }
        if (e is System.Net.Http.HttpRequestException || e is System.Net.Sockets.SocketException || e is System.Net.WebException)
            return "The backup destination could not be reached. Check the address and the network connection.";
        return "The backup stopped because of an unexpected problem. The monitor log has the details.";
    }

    BackupOutcome Pipeline(BackupJob job, DateTime started, string work, CancellationToken ct)
    {
        var slug = Slug(job.Name);
        var baseName = slug + "-" + started.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var folders = job.Sources.Where(s => s.Type == "folder").ToList();
        var databases = job.Sources.Where(s => s.Type == "sql").ToList();
        var hasSql = databases.Count > 0;

        // Everything that can be wrong is checked before any heavy work starts.
        string? secret = null;
        if (!string.IsNullOrEmpty(job.Dest.SecretProtected))
        {
            secret = BackupStore.Unprotect(job.Dest.SecretProtected);
            if (secret == null)
                throw new BackupException("The saved password for the destination can no longer be read. Open this backup, type it again and save.");
        }
        string? pass = null;
        if (job.Encrypt)
        {
            pass = BackupStore.Unprotect(job.PassphraseProtected);
            if (pass == null)
                throw new BackupException("The backup password can no longer be read. Open this backup, type a new password and save.");
        }
        foreach (var s in folders)
        {
            if (!Directory.Exists(LongPath(s.Path)))
                throw new BackupException($"The folder \"{Leaf(s.Path)}\" was not found on this server. Check the backup's folders.");
        }
        string? sqlcmd = null;
        if (hasSql)
        {
            sqlcmd = FindSqlcmd();
            if (sqlcmd == null)
                throw new BackupException("SQL Server's sqlcmd program was not found on this server. Install the SQL Server command line tools, or take the database out of this backup.");
        }
        var dest = BackupDestinations.Create(job.Dest, secret);
        try
        {
            var zipLo = hasSql ? 10 : 0;
            var zipHi = job.Encrypt ? 55 : 60;
            var uploadLo = job.Encrypt ? 70 : 60;

            // 1. SQL dumps
            var dumps = new List<(string Bak, string Entry)>();
            if (hasSql)
            {
                var sqlDir = Path.Combine(work, "sql");
                var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (var i = 0; i < databases.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var db = databases[i];
                    SetStep($"Backing up database {db.Database}…", Pct(0, 10, i, databases.Count));
                    PrepareSqlFolder(sqlDir, db.Instance);
                    var fileName = SafeFileName(db.Database);
                    var unique = fileName;
                    var n = 2;
                    while (!used.Add(unique)) { unique = fileName + "-" + n.ToString(CultureInfo.InvariantCulture); n++; }
                    var bak = Path.Combine(sqlDir, unique + ".bak");
                    DumpDatabase(sqlcmd!, db, bak, ct);
                    dumps.Add((bak, "sql/" + unique + ".bak"));
                }
            }

            // 2. count, then zip
            ct.ThrowIfCancellationRequested();
            SetStep("Counting files…", zipLo);
            var scan = new BackupZipState();
            foreach (var s in folders)
            {
                foreach (var item in Walk(s.Path, scan, ct))
                {
                    scan.Files++;
                    scan.Total += item.Length;
                }
            }
            foreach (var d in dumps)
            {
                try { scan.Total += new FileInfo(d.Bak).Length; } catch { /* the size is only for the progress bar */ }
            }

            var zs = new BackupZipState { Total = scan.Total };
            zs.Report = (done, total) => SetStep("Copying files…", Pct(zipLo, zipHi, done, total));
            var zipPath = Path.Combine(work, baseName + ".zip");
            SetStep("Copying files…", zipLo);
            using (var fs = new FileStream(zipPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 81920))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create, false))
            {
                var tops = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var s in folders)
                {
                    var top = TopName(s.Path);
                    var unique = top;
                    var n = 2;
                    while (!tops.Add(unique)) { unique = top + "-" + n.ToString(CultureInfo.InvariantCulture); n++; }
                    AddFolder(zip, s.Path, unique, zs, ct);
                }
                foreach (var d in dumps)
                {
                    if (!AddFile(zip, d.Bak, d.Entry, File.GetLastWriteTime(d.Bak), zs, ct))
                        throw new BackupException("The database backup file could not be read, so the backup was stopped.");
                }
            }
            if (zs.Files == 0)
            {
                throw new BackupException(zs.Skipped > 0
                    ? "None of the files could be read. Check that SI Remote's monitor may read the chosen folders."
                    : "There was nothing to back up: the chosen folders are empty.");
            }
            foreach (var d in dumps) TryDelete(d.Bak);
            var zipSize = new FileInfo(zipPath).Length;

            // 3. optional encryption
            var uploadPath = zipPath;
            var remoteName = baseName + ".zip";
            if (job.Encrypt)
            {
                uploadPath = Path.Combine(work, baseName + BackupCrypto.Extension);
                remoteName = baseName + BackupCrypto.Extension;
                SetStep("Encrypting…", 55);
                var plainPass = pass!;
                BackupCrypto.Encrypt(zipPath, uploadPath, plainPass, done => SetStep("Encrypting…", Pct(55, 70, done, zipSize)), ct);
                TryDelete(zipPath);
            }

            // 4. upload
            ct.ThrowIfCancellationRequested();
            var size = new FileInfo(uploadPath).Length;
            SetStep("Sending to the backup destination…", uploadLo);
            dest.UploadAsync(uploadPath, remoteName, sent => SetStep("Sending to the backup destination…", Pct(uploadLo, 95, sent, size)), ct)
                .GetAwaiter().GetResult();
            TryDelete(uploadPath);

            var outcome = new BackupOutcome { File = remoteName, Bytes = size, Files = zs.Files, Skipped = zs.Skipped };

            // 5. keep only the newest backups
            SetStep("Removing old backups…", 96);
            outcome.Note = ApplyRetention(dest, slug, job.Keep, remoteName, ct);
            return outcome;
        }
        finally
        {
            if (dest is IDisposable disposable)
            {
                try { disposable.Dispose(); } catch { /* ignore */ }
            }
        }
    }

    /// <summary>Deletes the oldest backups of this job beyond <paramref name="keep"/>. Returns a note for the run message ("" when all is well).</summary>
    static string ApplyRetention(IBackupDestination dest, string slug, int keep, string justUploaded, CancellationToken ct)
    {
        try
        {
            var rx = new Regex("^" + Regex.Escape(slug) + @"-(\d{8}-\d{6})\.(zip|sirbak)$", RegexOptions.CultureInvariant);
            var files = dest.ListAsync(ct).GetAwaiter().GetResult();
            var mine = files
                .Where(f => rx.IsMatch(f.Name))
                .OrderByDescending(f => rx.Match(f.Name).Groups[1].Value, StringComparer.Ordinal)
                .ToList();
            var failed = 0;
            for (var i = Math.Max(1, keep); i < mine.Count; i++)
            {
                if (mine[i].Name == justUploaded) continue;
                try { dest.DeleteAsync(mine[i].Name, ct).GetAwaiter().GetResult(); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { return "Old backups were not cleaned up because the backup was cancelled."; }
                catch (Exception) { failed++; }
            }
            return failed > 0 ? "Some old backups could not be removed from the destination." : "";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return "Old backups were not cleaned up because the backup was cancelled.";
        }
        catch (Exception)
        {
            return "The backup was stored, but old backups could not be cleaned up.";
        }
    }

    // ───────── zip ─────────

    void AddFolder(ZipArchive zip, string root, string top, BackupZipState zs, CancellationToken ct)
    {
        var rootTrim = root.TrimEnd('\\');
        foreach (var item in Walk(root, zs, ct))
        {
            var relative = item.FullPath.Length > rootTrim.Length ? item.FullPath.Substring(rootTrim.Length).TrimStart('\\') : item.FullPath;
            AddFile(zip, item.FullPath, top + "/" + relative.Replace('\\', '/'), item.Modified, zs, ct);
        }
    }

    /// <summary>Adds one file to the zip, streamed. False (and counted as skipped) when it cannot be read.</summary>
    static bool AddFile(ZipArchive zip, string fullPath, string entryName, DateTime modified, BackupZipState zs, CancellationToken ct)
    {
        FileStream fs;
        try
        {
            fs = new FileStream(LongPath(fullPath), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, FileOptions.SequentialScan);
        }
        catch (Exception)
        {
            zs.Skipped++;
            return false;
        }
        using (fs)
        {
            var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
            try
            {
                if (modified.Year >= 1980 && modified.Year <= 2107) entry.LastWriteTime = new DateTimeOffset(modified);
            }
            catch (Exception) { /* the time stays at "now" */ }
            var complete = true;
            using (var es = entry.Open())
            {
                while (true)
                {
                    int n;
                    try { n = fs.Read(zs.Chunk, 0, zs.Chunk.Length); }
                    catch (Exception)
                    {
                        complete = false;
                        break;
                    }
                    if (n <= 0) break;
                    es.Write(zs.Chunk, 0, n);
                    zs.Done += n;
                    if (zs.Report != null && Environment.TickCount64 - zs.LastReport > 700)
                    {
                        zs.LastReport = Environment.TickCount64;
                        zs.Report(zs.Done, zs.Total);
                    }
                    ct.ThrowIfCancellationRequested();
                }
            }
            if (complete) zs.Files++;
            else zs.Skipped++;
            return complete;
        }
    }

    /// <summary>Walks a folder (not following links), yielding its files. Unreadable folders are counted in <c>zs.Skipped</c>.</summary>
    IEnumerable<BackupWalkItem> Walk(string root, BackupZipState zs, CancellationToken ct)
    {
        var tmp = store.TmpDir.TrimEnd('\\');
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = stack.Pop();
            List<FileSystemInfo>? entries = null;
            try { entries = new DirectoryInfo(LongPath(dir)).EnumerateFileSystemInfos().ToList(); }
            catch (Exception) { zs.Skipped++; }
            if (entries == null) continue;
            foreach (var fsi in entries)
            {
                FileAttributes attributes;
                try { attributes = fsi.Attributes; }
                catch (Exception) { zs.Skipped++; continue; }
                if ((attributes & FileAttributes.ReparsePoint) != 0) continue;      // links and junctions are not followed
                var full = dir.EndsWith("\\", StringComparison.Ordinal) ? dir + fsi.Name : dir + "\\" + fsi.Name;
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    if (!string.Equals(full.TrimEnd('\\'), tmp, StringComparison.OrdinalIgnoreCase)) stack.Push(full);
                    continue;
                }
                long length = 0;
                var modified = DateTime.Now;
                try
                {
                    if (fsi is FileInfo fi)
                    {
                        length = fi.Length;
                        modified = fi.LastWriteTime;
                    }
                }
                catch (Exception) { /* the file may have gone; opening it will tell */ }
                yield return new BackupWalkItem(full, length, modified);
            }
        }
    }

    // ───────── SQL Server ─────────

    static readonly Regex DbName = new(@"^[A-Za-z0-9_\- ]{1,64}$", RegexOptions.CultureInvariant);
    static readonly Regex InstanceName = new(@"^[A-Za-z0-9_\-\\.]{0,64}$", RegexOptions.CultureInvariant);

    void DumpDatabase(string sqlcmd, BackupSource source, string bakPath, CancellationToken ct)
    {
        var db = source.Database ?? "";
        var instance = (source.Instance ?? "").Trim();
        if (!DbName.IsMatch(db) || !InstanceName.IsMatch(instance))
            throw new BackupException("A database name in this backup is not valid. Open the backup and correct it.");
        var server = instance.Length == 0 ? "." : instance;
        var quotedPath = bakPath.Replace("'", "''");
        var compress = true;
        var trust = false;
        string output = "";
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var query = "BACKUP DATABASE [" + db + "] TO DISK=N'" + quotedPath + "' WITH INIT, " + (compress ? "COMPRESSION, " : "") + "COPY_ONLY";
            var exit = RunSqlcmd(sqlcmd, server, query, trust, ct, out output);
            if (exit == 0)
            {
                if (File.Exists(bakPath)) return;
                throw new BackupException($"SQL Server did not write the backup of \"{db}\". Check that it may write to SI Remote's work folder.");
            }
            Log.Write($"backup: sqlcmd for database {db} ended with code {exit}");
            if (!trust && output.IndexOf("certificate", StringComparison.OrdinalIgnoreCase) >= 0) { trust = true; continue; }
            if (compress && output.IndexOf("compression", StringComparison.OrdinalIgnoreCase) >= 0) { compress = false; continue; }
            break;
        }
        if (output.IndexOf("login failed", StringComparison.OrdinalIgnoreCase) >= 0)
            throw new BackupException($"SQL Server did not let this server's system account (SYSTEM) sign in to back up \"{db}\". Give that account the right to back up databases.");
        if (output.IndexOf("operating system error", StringComparison.OrdinalIgnoreCase) >= 0
            || output.IndexOf("cannot open backup device", StringComparison.OrdinalIgnoreCase) >= 0)
            throw new BackupException($"SQL Server could not write the backup of \"{db}\" to SI Remote's work folder. Its service account needs permission to write there.");
        throw new BackupException($"SQL Server could not back up \"{db}\". Check the database name and that SQL Server allows this server's system account (SYSTEM) to back up databases.");
    }

    /// <summary>Runs sqlcmd with separate arguments (never one command line built from text). Returns the exit code.</summary>
    static int RunSqlcmd(string exe, string server, string query, bool trustCertificate, CancellationToken ct, out string output)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        psi.ArgumentList.Add("-S");
        psi.ArgumentList.Add(server);
        psi.ArgumentList.Add("-E");
        psi.ArgumentList.Add("-b");
        if (trustCertificate) psi.ArgumentList.Add("-C");
        psi.ArgumentList.Add("-Q");
        psi.ArgumentList.Add(query);
        Process? p;
        try { p = Process.Start(psi); }
        catch (Exception) { throw new BackupException("SQL Server's sqlcmd program could not be started."); }
        if (p == null) throw new BackupException("SQL Server's sqlcmd program could not be started.");
        using (p)
        {
            try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { /* not important */ }
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            while (!p.WaitForExit(500))
            {
                if (!ct.IsCancellationRequested) continue;
                try { p.Kill(true); } catch { /* it ended by itself */ }
                ct.ThrowIfCancellationRequested();
            }
            p.WaitForExit();
            output = outTask.GetAwaiter().GetResult() + "\n" + errTask.GetAwaiter().GetResult();
            return p.ExitCode;
        }
    }

    /// <summary>The path of sqlcmd.exe, or null. Looks in PATH, then in the usual SQL Server tool folders. Cached for a minute.</summary>
    public static string? FindSqlcmd()
    {
        lock (SqlGate)
        {
            if (DateTime.Now - sqlcmdAt < TimeSpan.FromSeconds(60)) return sqlcmdCache;
            sqlcmdCache = FindSqlcmdNow();
            sqlcmdAt = DateTime.Now;
            return sqlcmdCache;
        }
    }

    static string? FindSqlcmdNow()
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var part in path.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(part.Trim().Trim('"'), "sqlcmd.exe");
                if (File.Exists(candidate)) return candidate;
            }
            catch (Exception) { /* a bad PATH entry */ }
        }
        foreach (var special in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            var pf = Environment.GetFolderPath(special);
            if (pf.Length == 0) continue;
            var ms = Path.Combine(pf, "Microsoft SQL Server");
            var found = InVersionFolders(Path.Combine(ms, "Client SDK", "ODBC")) ?? InVersionFolders(ms);
            if (found != null) return found;
        }
        return null;
    }

    static string? InVersionFolders(string parent)
    {
        try
        {
            if (!Directory.Exists(parent)) return null;
            foreach (var version in Directory.GetDirectories(parent).OrderByDescending(x => x, StringComparer.OrdinalIgnoreCase))
            {
                var candidate = Path.Combine(version, "Tools", "Binn", "sqlcmd.exe");
                if (File.Exists(candidate)) return candidate;
            }
        }
        catch (Exception) { /* not readable */ }
        return null;
    }

    /// <summary>
    /// Creates the folder SQL Server writes its dump into. The work folder is open to SYSTEM and administrators only, but the dump is
    /// written by SQL Server's own service account, so that account (read from the service's registration) gets write access here.
    /// </summary>
    static void PrepareSqlFolder(string dir, string instance)
    {
        var di = Directory.CreateDirectory(dir);
        try
        {
            var sec = new DirectorySecurity();
            sec.SetAccessRuleProtection(true, false);
            foreach (var w in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
                sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(w, null), FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            var account = SqlServiceAccount(instance);
            if (account != null)
                sec.AddAccessRule(new FileSystemAccessRule(account, FileSystemRights.Modify,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            FileSystemAclExtensions.SetAccessControl(di, sec);
        }
        catch (Exception e) { Log.Write($"could not prepare the SQL work folder: {e.GetType().Name}"); }
    }

    static SecurityIdentifier? SqlServiceAccount(string instance)
    {
        try
        {
            var text = (instance ?? "").Trim();
            var slash = text.LastIndexOf('\\');
            var name = slash >= 0 ? text.Substring(slash + 1) : "";
            var service = name.Length == 0 || name.Equals("MSSQLSERVER", StringComparison.OrdinalIgnoreCase) ? "MSSQLSERVER" : "MSSQL$" + name;
            string? logon = null;
            using (var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + service))
                logon = key?.GetValue("ObjectName") as string;
            if (string.IsNullOrWhiteSpace(logon))
                logon = @"NT SERVICE\" + service;
            if (logon.Equals("LocalSystem", StringComparison.OrdinalIgnoreCase)) return null;
            if (logon.StartsWith(".\\", StringComparison.Ordinal)) logon = Environment.MachineName + logon.Substring(1);
            return (SecurityIdentifier)new NTAccount(logon).Translate(typeof(SecurityIdentifier));
        }
        catch (Exception) { return null; }
    }

    // ───────── small helpers ─────────

    /// <summary>Lower-case name made of a-z, 0-9 and single dashes only ("Tally data" → "tally-data"). Never empty.</summary>
    public static string Slug(string name)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var raw in (name ?? "").ToLowerInvariant())
        {
            var c = (raw >= 'a' && raw <= 'z') || (raw >= '0' && raw <= '9') ? raw : '-';
            if (c == '-' && (sb.Length == 0 || sb[sb.Length - 1] == '-')) continue;
            sb.Append(c);
            if (sb.Length >= 30) break;
        }
        var slug = sb.ToString().Trim('-');
        return slug.Length == 0 ? "backup" : slug;
    }

    static string SafeFileName(string text)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var c in text)
            sb.Append((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_' || c == '-' ? c : '_');
        return sb.Length == 0 ? "database" : sb.ToString();
    }

    /// <summary>The last part of a path, for messages (never the whole path).</summary>
    public static string Leaf(string path)
    {
        try
        {
            var trimmed = (path ?? "").TrimEnd('\\', '/');
            var leaf = Path.GetFileName(trimmed);
            return leaf.Length > 0 ? leaf : "the folder";
        }
        catch (Exception) { return "the folder"; }
    }

    static string TopName(string path)
    {
        var leaf = Leaf(path);
        if (leaf != "the folder") return leaf;
        var full = path.TrimEnd('\\');
        return full.Length >= 2 && full[1] == ':' ? "Drive-" + char.ToUpperInvariant(full[0]) : "files";
    }

    /// <summary>Adds the long-path prefix to long paths so every Windows API accepts them.</summary>
    public static string LongPath(string path)
    {
        if (path.Length < 200 || path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path;
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return @"\\?\UNC\" + path.Substring(2);
        return Path.IsPathRooted(path) ? @"\\?\" + path : path;
    }

    public static string FormatSize(long bytes)
    {
        if (bytes < 1024) return bytes.ToString(CultureInfo.InvariantCulture) + " bytes";
        double v = bytes;
        string[] units = { "KB", "MB", "GB", "TB" };
        var u = -1;
        while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
        var text = v >= 100 ? Math.Round(v).ToString("0", CultureInfo.InvariantCulture) : Math.Round(v, 1).ToString("0.#", CultureInfo.InvariantCulture);
        return text + " " + units[u];
    }

    static void TryDelete(string file)
    {
        try { File.Delete(file); } catch { /* removed with the work folder */ }
    }

    static void TryDeleteFolder(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
        catch (Exception e) { Log.Write($"could not remove a backup work folder: {e.GetType().Name}"); }
    }
}
