namespace SIRemote.Monitor;

// The data shapes of the backup feature (1.9). Fixed by docs/CONTRACT-1.9.md §1.5: BackupApi/BackupRunner (core) and the
// destination classes (BackupDestinations, BackupFolderDest, BackupFtpDest, BackupS3Dest) both build on exactly these types.
// JSON is camelCase (JsonSerializerDefaults.Web). The "…Protected" fields hold Dpapi.ProtectText(text, machine: true) and are never sent to a page.

/// <summary>One thing to back up.</summary>
public sealed class BackupSource
{
    public string Type { get; set; } = "folder";      // folder | sql
    public string Path { get; set; } = "";            // folder: full path
    public string Database { get; set; } = "";        // sql: database name
    public string Instance { get; set; } = "";        // sql: instance, empty = the default one
}

/// <summary>Where the backup goes.</summary>
public sealed class BackupDest
{
    public string Type { get; set; } = "folder";      // folder | ftp | s3
    public string Path { get; set; } = "";            // folder: full path or \\server\share\folder
    public string User { get; set; } = "";            // folder (network share login, optional) and ftp
    public string Host { get; set; } = "";            // ftp
    public int Port { get; set; } = 21;               // ftp
    public bool Tls { get; set; } = true;             // ftp: FTPS
    public string Directory { get; set; } = "";       // ftp: folder on the server, e.g. /backups
    public string Endpoint { get; set; } = "";        // s3: https://…
    public string Region { get; set; } = "";          // s3: e.g. us-west-1, or auto
    public string Bucket { get; set; } = "";          // s3
    public string Prefix { get; set; } = "";          // s3: key prefix, e.g. server1/
    public string AccessKey { get; set; } = "";       // s3
    public bool PathStyle { get; set; } = true;       // s3: https://endpoint/bucket/key instead of https://bucket.endpoint/key
    public string SecretProtected { get; set; } = ""; // folder/ftp password or s3 secret key, protected; "" = none
}

/// <summary>One scheduled backup.</summary>
public sealed class BackupJob
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public List<BackupSource> Sources { get; set; } = new();
    public bool[] Days { get; set; } = { true, true, true, true, true, true, true };   // Monday … Sunday
    public string Time { get; set; } = "22:00";                                         // HH:mm, server time
    public int Keep { get; set; } = 14;                                                 // how many backups to keep at the destination
    public bool Encrypt { get; set; }
    public string PassphraseProtected { get; set; } = "";
    public BackupDest Dest { get; set; } = new();
}

/// <summary>The result of one run.</summary>
public sealed class BackupRun
{
    public string Id { get; set; } = "";
    public string JobId { get; set; } = "";
    public string JobName { get; set; } = "";
    public DateTime StartedAt { get; set; }
    public DateTime EndedAt { get; set; }
    public bool Ok { get; set; }
    public long Bytes { get; set; }
    public int Files { get; set; }
    public string File { get; set; } = "";
    public string Message { get; set; } = "";
}

/// <summary>A file found at a destination.</summary>
internal sealed record RemoteFile(string Name, long Size, DateTime Modified);

/// <summary>A failure whose text can be shown to a person as it is (no secrets, no full local paths).</summary>
internal sealed class BackupException : Exception
{
    public BackupException(string plainMessage) : base(plainMessage) { }
}

/// <summary>One place backups can be sent to. Created by <c>BackupDestinations.Create</c>; members throw <see cref="BackupException"/> with a plain sentence.</summary>
internal interface IBackupDestination
{
    /// <summary>Connects, writes and deletes a tiny file. Null = it works; otherwise the reason in plain words.</summary>
    Task<string?> TestAsync(CancellationToken ct);
    /// <summary>Sends <paramref name="localFile"/> as <paramref name="remoteName"/> (a plain file name). <paramref name="progress"/> receives the bytes sent so far.</summary>
    Task UploadAsync(string localFile, string remoteName, Action<long>? progress, CancellationToken ct);
    /// <summary>The files directly inside the job's destination folder or prefix (not sub-folders).</summary>
    Task<List<RemoteFile>> ListAsync(CancellationToken ct);
    Task DeleteAsync(string remoteName, CancellationToken ct);
}
