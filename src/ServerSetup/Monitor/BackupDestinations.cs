namespace SIRemote.Monitor;

/// <summary>Makes the destination class for a backup job (folder, FTP/FTPS or S3-compatible storage). See docs/CONTRACT-1.9.md §1.5.</summary>
internal static class BackupDestinations
{
    /// <summary>
    /// Returns the destination for <paramref name="dest"/>. <paramref name="secret"/> is the password or secret key already
    /// unprotected (null = none). Throws <see cref="BackupException"/> with a plain sentence when the settings are not usable.
    /// </summary>
    public static IBackupDestination Create(BackupDest dest, string? secret)
    {
        if (dest == null) throw new BackupException("This backup destination type is not supported.");
        string type = (dest.Type ?? "").Trim().ToLowerInvariant();
        if (type == "folder") return new BackupFolderDest(dest, secret);
        if (type == "ftp") return new BackupFtpDest(dest, secret);
        if (type == "s3") return new BackupS3Dest(dest, secret);
        throw new BackupException("This backup destination type is not supported.");
    }

    /// <summary>Checks that a remote file name is a plain file name (no folders, no odd characters).</summary>
    internal static void CheckName(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 200 || name == "." || name == "..")
            throw new BackupException("The backup file name is not valid.");
        foreach (char c in name)
        {
            if (c < ' ' || c == '/' || c == '\\' || c == ':' || c == '*' || c == '?' || c == '"' || c == '<' || c == '>' || c == '|')
                throw new BackupException("The backup file name is not valid.");
        }
    }
}
