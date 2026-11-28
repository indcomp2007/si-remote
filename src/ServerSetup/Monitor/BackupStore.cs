using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;

namespace SIRemote.Monitor;

/// <summary>What jobs.json holds.</summary>
internal sealed class BackupJobsFile
{
    public List<BackupJob> Jobs { get; set; } = new();
}

/// <summary>What runs.json holds (the last 60 runs, oldest first).</summary>
internal sealed class BackupRunsFile
{
    public List<BackupRun> Runs { get; set; } = new();
}

/// <summary>
/// The files of the backup feature: <c>&lt;DataDir&gt;\backup\jobs.json</c>, <c>runs.json</c> and the work folder <c>tmp</c>.
/// Writes are atomic (temp file + move). The folder is open to SYSTEM and administrators only, because the jobs hold protected
/// (Dpapi, machine scope) secrets, which any account on this PC could unprotect. Secrets never leave this class unprotected except
/// through <see cref="Unprotect"/>, which only the runner and the test call use.
/// </summary>
internal sealed class BackupStore
{
    public const int MaxRuns = 60;

    static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    readonly object gate = new();
    bool hardened;

    public string Dir { get; }
    public string TmpDir { get; }

    public BackupStore()
    {
        Dir = Path.Combine(ServerConfig.DataDir, "backup");
        TmpDir = Path.Combine(Dir, "tmp");
    }

    string JobsPath => Path.Combine(Dir, "jobs.json");
    string RunsPath => Path.Combine(Dir, "runs.json");

    // ───────── folder ─────────

    /// <summary>Creates the folder and restricts it to SYSTEM and administrators (like the data folder). Never throws.</summary>
    public void EnsureFolder()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            if (hardened) return;
            var di = new DirectoryInfo(Dir);
            var sec = new DirectorySecurity();
            sec.SetAccessRuleProtection(true, false);
            foreach (var w in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
                sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(w, null), FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            FileSystemAclExtensions.SetAccessControl(di, sec);
            hardened = true;
        }
        catch (Exception e) { Log.Write($"could not restrict the backup folder to administrators: {e.Message}"); }
    }

    /// <summary>Removes everything in the work folder (left over when the monitor stopped in the middle of a run).</summary>
    public void CleanTemp()
    {
        try
        {
            if (Directory.Exists(TmpDir)) Directory.Delete(TmpDir, true);
        }
        catch (Exception e) { Log.Write($"could not clear the backup work folder: {e.GetType().Name}"); }
    }

    public string NewWorkFolder(string runId)
    {
        EnsureFolder();
        var path = Path.Combine(TmpDir, runId);
        Directory.CreateDirectory(path);
        return path;
    }

    // ───────── jobs ─────────

    public List<BackupJob> LoadJobs()
    {
        lock (gate)
        {
            var file = ReadFile<BackupJobsFile>(JobsPath);
            var jobs = file?.Jobs ?? new List<BackupJob>();
            foreach (var j in jobs) Normalize(j);
            return jobs;
        }
    }

    public void SaveJobs(List<BackupJob> jobs)
    {
        lock (gate)
        {
            EnsureFolder();
            WriteAtomic(JobsPath, JsonSerializer.Serialize(new BackupJobsFile { Jobs = jobs }, Web));
        }
    }

    // ───────── runs ─────────

    /// <summary>All stored runs, oldest first, with times marked as local time.</summary>
    public List<BackupRun> LoadRuns()
    {
        lock (gate)
        {
            var file = ReadFile<BackupRunsFile>(RunsPath);
            var runs = file?.Runs ?? new List<BackupRun>();
            foreach (var r in runs)
            {
                r.StartedAt = DateTime.SpecifyKind(r.StartedAt, DateTimeKind.Local);
                r.EndedAt = DateTime.SpecifyKind(r.EndedAt, DateTimeKind.Local);
                r.Id ??= "";
                r.JobId ??= "";
                r.JobName ??= "";
                r.File ??= "";
                r.Message ??= "";
            }
            return runs;
        }
    }

    public void AddRun(BackupRun run)
    {
        lock (gate)
        {
            EnsureFolder();
            var file = ReadFile<BackupRunsFile>(RunsPath);
            var runs = file?.Runs ?? new List<BackupRun>();
            runs.Add(run);
            if (runs.Count > MaxRuns) runs.RemoveRange(0, runs.Count - MaxRuns);
            WriteAtomic(RunsPath, JsonSerializer.Serialize(new BackupRunsFile { Runs = runs }, Web));
        }
    }

    // ───────── secrets ─────────

    /// <summary>Protects a secret for storage (machine scope). Null when Windows refuses.</summary>
    public static string? Protect(string text) => Dpapi.ProtectText(text, true);

    /// <summary>The secret in plain text, or null when the stored value is empty or cannot be read back.</summary>
    public static string? Unprotect(string stored)
    {
        if (string.IsNullOrEmpty(stored)) return null;
        return Dpapi.UnprotectText(stored);
    }

    // ───────── copies ─────────

    public static BackupJob Clone(BackupJob j)
    {
        var c = new BackupJob
        {
            Id = j.Id, Name = j.Name, Enabled = j.Enabled, Time = j.Time, Keep = j.Keep, Encrypt = j.Encrypt,
            PassphraseProtected = j.PassphraseProtected, Dest = Clone(j.Dest),
            Days = (bool[])j.Days.Clone(),
        };
        foreach (var s in j.Sources)
            c.Sources.Add(new BackupSource { Type = s.Type, Path = s.Path, Database = s.Database, Instance = s.Instance });
        return c;
    }

    public static BackupDest Clone(BackupDest d) => new()
    {
        Type = d.Type, Path = d.Path, User = d.User, Host = d.Host, Port = d.Port, Tls = d.Tls, Directory = d.Directory,
        Endpoint = d.Endpoint, Region = d.Region, Bucket = d.Bucket, Prefix = d.Prefix, AccessKey = d.AccessKey,
        PathStyle = d.PathStyle, SecretProtected = d.SecretProtected,
    };

    // ───────── helpers ─────────

    static void Normalize(BackupJob j)
    {
        j.Id ??= "";
        j.Name ??= "";
        j.Time ??= "22:00";
        j.PassphraseProtected ??= "";
        j.Sources ??= new List<BackupSource>();
        j.Sources.RemoveAll(s => s is null);
        foreach (var s in j.Sources)
        {
            s.Type ??= "folder";
            s.Path ??= "";
            s.Database ??= "";
            s.Instance ??= "";
        }
        if (j.Days is null || j.Days.Length != 7) j.Days = new[] { true, true, true, true, true, true, true };
        j.Dest ??= new BackupDest();
        j.Dest.Type ??= "folder";
        j.Dest.Path ??= "";
        j.Dest.User ??= "";
        j.Dest.Host ??= "";
        j.Dest.Directory ??= "";
        j.Dest.Endpoint ??= "";
        j.Dest.Region ??= "";
        j.Dest.Bucket ??= "";
        j.Dest.Prefix ??= "";
        j.Dest.AccessKey ??= "";
        j.Dest.SecretProtected ??= "";
    }

    static T? ReadFile<T>(string path) where T : class
    {
        try
        {
            if (!File.Exists(path)) return null;
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Web);
        }
        catch (Exception e)
        {
            Log.Write($"could not read {Path.GetFileName(path)}: {e.GetType().Name}");
            try { File.Copy(path, path + ".bad", true); } catch { /* keep going */ }
            return null;
        }
    }

    static void WriteAtomic(string path, string text)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, text);
        File.Move(tmp, path, true);
    }
}
