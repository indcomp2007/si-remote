using System.Diagnostics;
using System.IO.Compression;
using SIRemote.Monitor;

namespace SIRemote;

/// <summary>
/// <c>SIRemoteServer.exe --restore "&lt;file&gt;"</c>: a small window that restores a backup made by SI Remote (a .zip, or an encrypted
/// .sirbak). It never overwrites anything: the files go into a new sub-folder named after the backup. It needs no administrator rights
/// and nothing from the monitor service (only <see cref="BackupCrypto"/>, which any PC can run).
/// </summary>
internal static class RestoreApp
{
    public static void Run(string[] args)
    {
        var file = "";
        foreach (var a in args ?? Array.Empty<string>())
        {
            if (a.StartsWith("--", StringComparison.Ordinal)) continue;
            file = a;
            break;
        }
        try
        {
            Log.FilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SIRemote", "restore.log");
        }
        catch (Exception) { /* the default log file is used */ }
        var thread = new Thread(() =>
        {
            try
            {
                Application.EnableVisualStyles();
                Application.Run(new RestoreForm(file));
            }
            catch (Exception e)
            {
                Log.Write($"the restore window failed: {e.GetType().Name}");
                MessageBox.Show("SI Remote could not open the restore window.", "SI Remote", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
    }
}

/// <summary>The restore window.</summary>
internal sealed class RestoreForm : Form
{
    readonly TextBox fileBox = new();
    readonly TextBox destBox = new();
    readonly TextBox passBox = new();
    readonly Label passLabel = new();
    readonly Label status = new();
    readonly ProgressBar bar = new();
    readonly Button restoreButton;
    readonly Button openButton;
    readonly Button closeButton;
    readonly Button chooseFile;
    readonly Button chooseDest;

    CancellationTokenSource? cts;
    bool working;
    bool closeWhenDone;
    string restoredFolder = "";
    int lastPercent = -1;

    public RestoreForm(string file)
    {
        Text = "Restore a backup";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = true;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(600, 440);
        BackColor = Theme.Ground;
        Font = Theme.F(10);

        var title = Theme.H1("Restore a backup");
        title.Location = new Point(22, 18);

        var intro = new Label
        {
            Text = "Choose a backup file and where to put the files. Nothing on this PC is replaced: SI Remote makes a new folder for them.",
            ForeColor = Theme.Muted, AutoSize = false, Size = new Size(556, 40), Location = new Point(22, 58),
        };

        var fileLabel = Screens.FieldLabel("Backup file");
        fileLabel.Location = new Point(22, 108);
        fileBox.Location = new Point(22, 132);
        fileBox.Size = new Size(430, 28);
        fileBox.Text = file;
        fileBox.TextChanged += (_, _) => UpdatePassword();
        chooseFile = Theme.Secondary("Choose…");
        chooseFile.Location = new Point(464, 129);
        chooseFile.Margin = new Padding(0);
        chooseFile.Click += (_, _) => PickFile();

        var destLabel = Screens.FieldLabel("Restore into");
        destLabel.Location = new Point(22, 176);
        destBox.Location = new Point(22, 200);
        destBox.Size = new Size(430, 28);
        destBox.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "SI Remote restore");
        chooseDest = Theme.Secondary("Choose…");
        chooseDest.Location = new Point(464, 197);
        chooseDest.Margin = new Padding(0);
        chooseDest.Click += (_, _) => PickFolder();

        passLabel.Text = "Password of this backup";
        passLabel.Font = Theme.F(10, FontStyle.Bold);
        passLabel.ForeColor = Theme.Ink;
        passLabel.AutoSize = true;
        passLabel.Location = new Point(22, 244);
        passBox.Location = new Point(22, 268);
        passBox.Size = new Size(430, 28);
        passBox.UseSystemPasswordChar = true;

        bar.Location = new Point(22, 322);
        bar.Size = new Size(556, 14);
        bar.Minimum = 0;
        bar.Maximum = 100;

        status.AutoSize = false;
        status.Location = new Point(22, 344);
        status.Size = new Size(556, 48);
        status.ForeColor = Theme.Muted;

        restoreButton = Theme.Primary("Restore");
        restoreButton.Location = new Point(22, 396);
        restoreButton.Margin = new Padding(0);
        restoreButton.Click += (_, _) => StartRestore();

        openButton = Theme.Secondary("Open the folder");
        openButton.Location = new Point(140, 396);
        openButton.Margin = new Padding(0);
        openButton.Visible = false;
        openButton.Click += (_, _) => OpenFolder();

        closeButton = Theme.Secondary("Close");
        closeButton.Location = new Point(478, 396);
        closeButton.Margin = new Padding(0);
        closeButton.Click += (_, _) => Close();

        Controls.AddRange(new Control[]
        {
            title, intro, fileLabel, fileBox, chooseFile, destLabel, destBox, chooseDest,
            passLabel, passBox, bar, status, restoreButton, openButton, closeButton,
        });
        AcceptButton = restoreButton;
        UpdatePassword();
        FormClosing += HandleClosing;
    }

    // ───────── small pieces ─────────

    static bool LooksEncrypted(string file)
    {
        var f = file.Trim().Trim('"');
        if (f.Length == 0) return false;
        if (f.EndsWith(BackupCrypto.Extension, StringComparison.OrdinalIgnoreCase)) return true;
        try { return File.Exists(f) && BackupCrypto.IsContainer(f); }
        catch (Exception) { return false; }
    }

    void UpdatePassword()
    {
        var on = LooksEncrypted(fileBox.Text);
        passLabel.Visible = on;
        passBox.Visible = on;
    }

    void PickFile()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Choose a backup file",
            Filter = "SI Remote backups (*.zip;*.sirbak)|*.zip;*.sirbak|All files (*.*)|*.*",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) == DialogResult.OK) fileBox.Text = dialog.FileName;
    }

    void PickFolder()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Choose the folder to restore into",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true,
        };
        if (dialog.ShowDialog(this) == DialogResult.OK) destBox.Text = dialog.SelectedPath;
    }

    void OpenFolder()
    {
        try
        {
            if (restoredFolder.Length == 0) return;
            var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
            psi.ArgumentList.Add(restoredFolder);
            Process.Start(psi)?.Dispose();
        }
        catch (Exception) { /* nothing to do */ }
    }

    void SetStatus(string text, bool good, bool bad)
    {
        status.Text = text;
        status.ForeColor = bad ? Theme.Bad : good ? Theme.Ok : Theme.Muted;
    }

    void HandleClosing(object? sender, FormClosingEventArgs e)
    {
        if (!working) return;
        // A restore is going: stop it, and close when it has stopped.
        e.Cancel = true;
        closeWhenDone = true;
        try { cts?.Cancel(); } catch (Exception) { /* already stopped */ }
        SetStatus("Stopping…", false, false);
    }

    void Post(Action action)
    {
        try
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(action);
        }
        catch (Exception) { /* the window is gone */ }
    }

    void Progress(int percent)
    {
        if (percent == lastPercent) return;
        lastPercent = percent;
        Post(() => bar.Value = Math.Clamp(percent, 0, 100));
    }

    // ───────── restore ─────────

    void StartRestore()
    {
        if (working) return;
        var file = fileBox.Text.Trim().Trim('"');
        var destRoot = destBox.Text.Trim().Trim('"');
        var encrypted = LooksEncrypted(file);
        if (file.Length == 0 || !File.Exists(file)) { SetStatus("Choose the backup file first.", false, true); return; }
        if (destRoot.Length == 0) { SetStatus("Choose the folder to restore into.", false, true); return; }
        if (encrypted && passBox.Text.Length == 0) { SetStatus("Type the password of this backup.", false, true); return; }

        var pass = passBox.Text;
        working = true;
        lastPercent = -1;
        bar.Value = 0;
        openButton.Visible = false;
        restoreButton.Enabled = false;
        chooseFile.Enabled = false;
        chooseDest.Enabled = false;
        fileBox.ReadOnly = true;
        destBox.ReadOnly = true;
        passBox.ReadOnly = true;
        SetStatus("Restoring… this can take a while for large backups.", false, false);
        cts = new CancellationTokenSource();
        var token = cts.Token;

        Task.Run(() =>
        {
            var ok = false;
            var message = "";
            var folder = "";
            try
            {
                folder = Restore(file, destRoot, pass, encrypted, token);
                ok = true;
                message = "The backup was restored into the folder \"" + Path.GetFileName(folder) + "\".";
            }
            catch (OperationCanceledException) { message = "The restore was cancelled."; }
            catch (BackupException e) { message = e.Message; }
            catch (InvalidDataException) { message = "This file is not a valid backup, or it is damaged."; }
            catch (UnauthorizedAccessException) { message = "Windows did not allow SI Remote to write there. Choose another folder."; }
            catch (IOException e)
            {
                Log.Write($"restore failed: {e.GetType().Name}");
                message = "The files could not be written. Check that the folder is available and the disk has enough free space.";
            }
            catch (Exception e)
            {
                Log.Write($"restore failed: {e.GetType().Name}");
                message = "The backup could not be restored.";
            }
            Post(() => Finished(ok, message, folder));
        });
    }

    void Finished(bool ok, string message, string folder)
    {
        working = false;
        try { cts?.Dispose(); } catch (Exception) { /* ignore */ }
        cts = null;
        passBox.Text = "";
        restoreButton.Enabled = true;
        chooseFile.Enabled = true;
        chooseDest.Enabled = true;
        fileBox.ReadOnly = false;
        destBox.ReadOnly = false;
        passBox.ReadOnly = false;
        if (ok)
        {
            bar.Value = 100;
            restoredFolder = folder;
            openButton.Visible = true;
        }
        SetStatus(message, ok, !ok);
        if (closeWhenDone) Close();
    }

    /// <summary>Does the work on a background thread. Returns the new folder. Removes it again when anything fails.</summary>
    string Restore(string file, string destRoot, string pass, bool encrypted, CancellationToken ct)
    {
        string? target = null;
        string? tempZip = null;
        var finished = false;
        try
        {
            Directory.CreateDirectory(destRoot);
            target = NewFolder(destRoot, NameOf(file));
            Directory.CreateDirectory(target);
            var zipPath = file;
            var lo = 0;
            if (encrypted)
            {
                tempZip = Path.Combine(Path.GetTempPath(), "sirestore-" + Guid.NewGuid().ToString("N") + ".tmp");
                long size = 1;
                try { size = Math.Max(1, new FileInfo(file).Length); } catch (Exception) { /* progress only */ }
                BackupCrypto.Decrypt(file, tempZip, pass, done => Progress((int)Math.Min(40, done * 40 / size)), ct);
                zipPath = tempZip;
                lo = 40;
            }
            Extract(zipPath, target, lo, ct);
            finished = true;
            return target;
        }
        finally
        {
            if (tempZip != null)
            {
                try { File.Delete(tempZip); } catch (Exception) { /* it is in the temp folder */ }
            }
            if (!finished && target != null)
            {
                try { Directory.Delete(target, true); } catch (Exception) { /* leave it */ }
            }
        }
    }

    static string NameOf(string file)
    {
        var name = Path.GetFileName(file);
        if (name.EndsWith(BackupCrypto.Extension, StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - BackupCrypto.Extension.Length);
        if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 4);
        foreach (var bad in Path.GetInvalidFileNameChars()) name = name.Replace(bad, '-');
        name = name.Trim().TrimEnd('.');
        return name.Length == 0 ? "backup" : name;
    }

    static string NewFolder(string root, string name)
    {
        var path = Path.Combine(root, name);
        var n = 2;
        while (Directory.Exists(path) || File.Exists(path))
        {
            path = Path.Combine(root, name + " (" + n.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")");
            n++;
        }
        return path;
    }

    void Extract(string zipPath, string target, int lo, CancellationToken ct)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        long total = 0;
        foreach (var entry in zip.Entries) total += entry.Length;
        if (total <= 0) total = 1;
        var root = Path.GetFullPath(target).TrimEnd('\\') + "\\";
        long done = 0;
        var buffer = new byte[81920];
        foreach (var entry in zip.Entries)
        {
            ct.ThrowIfCancellationRequested();
            var name = entry.FullName.Replace('/', '\\');
            if (name.Length == 0) continue;
            if (name.IndexOf(':') >= 0) throw new BackupException("The backup holds a file with a name that is not safe, so nothing was restored.");
            var full = Path.GetFullPath(Path.Combine(target, name));
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new BackupException("The backup holds a file with a name that is not safe, so nothing was restored.");
            if (entry.Name.Length == 0)
            {
                Directory.CreateDirectory(full);
                continue;
            }
            var parent = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            using (var source = entry.Open())
            using (var output = new FileStream(full, FileMode.Create, FileAccess.Write, FileShare.None, 81920))
            {
                while (true)
                {
                    var n = source.Read(buffer, 0, buffer.Length);
                    if (n <= 0) break;
                    output.Write(buffer, 0, n);
                    done += n;
                    Progress(lo + (int)((100 - lo) * Math.Min(1.0, (double)done / total)));
                    ct.ThrowIfCancellationRequested();
                }
            }
            try { File.SetLastWriteTime(full, entry.LastWriteTime.LocalDateTime); } catch (Exception) { /* the time is only nice to have */ }
        }
    }
}
