using System.Diagnostics;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32;
using SIRemote.Monitor;

namespace SIRemote.Workspace;

/// <summary>Entry point for <c>SIRemoteServer.exe --workspace</c>. Runs in the signed-in person's own session and replaces
/// Explorer for people the administrator set to "SI Remote workspace". Never leaves the person with a blank screen: on any
/// problem it starts Explorer instead and exits.</summary>
internal static class ShellApp
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static void Run()
    {
        using var mutex = new Mutex(true, @"Local\SIRemoteWorkspace", out var first);
        if (!first)
        {
            Log.Write("workspace: another instance is already running; exiting");
            return;
        }

        // No settings file means the person is not (or no longer) a workspace person: give them the normal desktop. A person whose
        // administrator has not chosen any program yet still gets the workspace, with a short "nothing here yet" message, so the
        // monitor does not take it for a failed start and swap desktops over and over.
        var file = ReadWorkspaceFile(out var noFile);
        if (file is null)
        {
            // No settings file at all means this account has no workspace any more: the person was switched back to the full desktop while
            // signed out, or SI Remote was removed from the server. The program takes the value that makes Windows start it (the shell) out of
            // the person's own registry, so the next sign-in does not look for it again, and starts the normal desktop. Windows lets a person
            // change only some of their own settings: the restriction values SI Remote wrote are in policy keys that are read-only to them. The
            // monitor removes those while the person is signed in (WorkspaceHost) and the uninstall removes them itself (ShellRegistry.RemoveAll).
            // (A file that exists but cannot be read is a different case: nothing is removed then, the monitor sets the workspace up again.)
            if (noFile) ShellRegistry.RemoveOwnTraces();
            StartExplorer("no workspace to show");
            return;
        }

        ShellController? controller = null;
        try
        {
            controller = new ShellController(file);
            controller.Start();
            Application.Run(controller);
        }
        catch (Exception e)
        {
            Log.Write($"workspace: shell failed to start: {e}");
            StartExplorer("the workspace could not start");
        }
        finally
        {
            try { controller?.Dispose(); } catch { }   // removes the drive mappings; best effort
        }
    }

    /// <summary>Reads this account's settings file. <paramref name="noFile"/> is true only when the file does not exist (as opposed to
    /// "could not be read"). Also used by the file window (FilesApp) to learn the person's drives.</summary>
    internal static WorkspaceFile? ReadWorkspaceFile(out bool noFile)
    {
        noFile = false;
        try
        {
            var sid = WindowsIdentity.GetCurrent().User?.Value;
            if (string.IsNullOrEmpty(sid)) { Log.Write("workspace: could not read the account SID"); return null; }
            var path = Path.Combine(ServerConfig.DataDir, "workspace", sid + ".json");
            string json;
            try { json = File.ReadAllText(path); }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                noFile = true;   // the file really is not there (File.Exists would also say "no" for a file that exists but is closed to this person)
                Log.Write($"workspace: no settings file for this account ({sid})");
                return null;
            }
            var file = JsonSerializer.Deserialize<WorkspaceFile>(json, Json);
            if (file is null) { Log.Write("workspace: settings file is empty or invalid"); return null; }
            return file;
        }
        catch (Exception e) { Log.Write($"workspace: could not read the settings file: {e.Message}"); return null; }
    }

    static void StartExplorer(string why)
    {
        Log.Write($"workspace: starting the normal desktop ({why})");
        try { Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true }); }
        catch (Exception e) { Log.Write($"workspace: could not start Explorer: {e.Message}"); }
    }
}

/// <summary>Owns the three workspace windows (background, panel, taskbar), the drive mappings and the launch actions.</summary>
internal sealed class ShellController : ApplicationContext
{
    readonly WorkspaceFile file;
    readonly bool side;
    readonly DriveMapper mapper = new();
    readonly HashSet<string> usableLetters;
    readonly List<TileItem> appItems = new();
    readonly List<TileItem> folderItems = new();
    readonly int sessionId;

    readonly DesktopForm desktop;
    readonly TaskbarForm taskbar;
    readonly PanelForm panel;
    ToastForm? toast;
    System.Windows.Forms.Timer? runningTimer;
    System.Windows.Forms.Timer? openTimer;

    public ShellController(WorkspaceFile file)
    {
        this.file = file;
        side = string.Equals(file.Style, "side", StringComparison.OrdinalIgnoreCase);
        try { using var self = Process.GetCurrentProcess(); sessionId = self.SessionId; } catch { sessionId = -1; }

        usableLetters = mapper.MapAll(file.Folders);
        BuildItems();

        desktop = new DesktopForm();
        taskbar = new TaskbarForm(!side, file.ShowNotice, TogglePanel, AskSignOut);
        panel = new PanelForm(this, file, side, appItems, folderItems);

        MainForm = desktop;
        desktop.FormClosed += (_, _) => ExitThread();
    }

    void BuildItems()
    {
        for (int i = 0; i < file.Tiles.Count; i++)
        {
            var t = file.Tiles[i];
            if (string.IsNullOrWhiteSpace(t.Path)) continue;
            appItems.Add(new TileItem
            {
                Id = t.Id, Name = string.IsNullOrWhiteSpace(t.Name) ? Path.GetFileNameWithoutExtension(t.Path) : t.Name,
                Path = t.Path, Args = t.Args ?? "", Ini = t.Ini ?? "", IsFolder = false, PaletteIndex = i % 3,
            });
        }
        foreach (var f in file.Folders)
        {
            var letter = NormaliseLetter(f.Letter);
            if (letter is null || !usableLetters.Contains(letter)) continue;   // show only folders that actually mapped
            var baseName = string.IsNullOrWhiteSpace(f.Name) ? letter : f.Name;
            folderItems.Add(new TileItem
            {
                Id = "folder:" + letter, Name = $"{baseName} ({letter}:)",
                Path = letter + ":\\", IsFolder = true,
                AccessText = string.Equals(f.Access, "ro", StringComparison.OrdinalIgnoreCase) ? "Read only" : "Read and write",
            });
        }
    }

    static string? NormaliseLetter(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var c = char.ToUpperInvariant(raw.Trim()[0]);
        return c is >= 'A' and <= 'Z' ? c.ToString() : null;
    }

    public void Start()
    {
        desktop.Show();
        taskbar.Show();
        panel.Show();
        panel.PlaceOnScreen();
        if (!side) taskbar.SetAppsActive(true);
        if (desktop.IsHandleCreated) WsNative.SendToBottom(desktop.Handle);
        Log.Write($"workspace: started for {file.User} ({(side ? "side" : "centre")} layout, {appItems.Count} apps, {folderItems.Count} folders)");

        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;

        runningTimer = new System.Windows.Forms.Timer { Interval = 3000 };
        runningTimer.Tick += (_, _) => RefreshRunning();
        runningTimer.Start();
        RefreshRunning();

        if (!string.IsNullOrEmpty(file.OpenAtSignIn))
        {
            openTimer = new System.Windows.Forms.Timer { Interval = 1500 };
            openTimer.Tick += (_, _) => { openTimer!.Stop(); OpenAtSignIn(); };
            openTimer.Start();
        }
    }

    // ───────── actions used by the panel and taskbar ─────────

    public void TogglePanel()
    {
        if (panel.Visible && !side) HidePanel(); else ShowPanel();
    }

    public void ShowPanel()
    {
        try { panel.Show(); panel.Activate(); panel.BringToFront(); taskbar.SetAppsActive(true); RefreshRunning(); }
        catch (Exception e) { Log.Write($"workspace: show panel error: {e.Message}"); }
    }

    public void HidePanel()
    {
        if (side) return;   // the side panel is always visible
        try { panel.Hide(); taskbar.SetAppsActive(false); }
        catch (Exception e) { Log.Write($"workspace: hide panel error: {e.Message}"); }
    }

    public void PlacePanel()
    {
        try { panel.PlaceOnScreen(); } catch { }
    }

    public void Launch(TileItem item)
    {
        try
        {
            bool started = item.IsFolder ? OpenFolder(item) : LaunchApp(item);
            if (started)
            {
                ShowToast($"Opening {item.Name}…");
                if (!side) HidePanel();
            }
        }
        catch (Exception e) { Log.Write($"workspace: launch '{item.Name}' error: {e.Message}"); }
    }

    bool LaunchApp(TileItem item)
    {
        if (string.IsNullOrEmpty(item.Path) || !File.Exists(item.Path))
        {
            Log.Write($"workspace: program not found for '{item.Name}' ({item.Path})");
            ShowNotAvailable();
            return false;
        }
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = item.Path,
                Arguments = item.Args ?? "",
                WorkingDirectory = Path.GetDirectoryName(item.Path) ?? "",
                UseShellExecute = true,
            };
            Process.Start(psi);
            Log.Write($"workspace: opened '{item.Name}'");
            return true;
        }
        catch (Exception e)
        {
            Log.Write($"workspace: could not open '{item.Name}': {e.Message}");
            ShowNotAvailable();
            return false;
        }
    }

    bool OpenFolder(TileItem item)
    {
        try
        {
            // 2.3: SI Remote's own file window (FilesForm) instead of Explorer: no navigation pane, no address bar, no menu, no way out of the
            // person's drives. Same program file, started again as the person (--files <letter>); every click opens one more window, and the
            // Explorer restrictions ShellRegistry writes stay as the safety net for folder windows other programs open.
            var letter = item.Path.Length > 0 ? item.Path[0].ToString().ToUpperInvariant() : "";
            if (letter.Length == 0 || letter[0] is < 'A' or > 'Z') { Log.Write($"workspace: folder '{item.Name}' has no drive letter"); return false; }
            var psi = new ProcessStartInfo
            {
                FileName = Environment.ProcessPath ?? ServerConfig.ExePath,
                Arguments = "--files " + letter,
                WorkingDirectory = item.Path,
                UseShellExecute = false,
            };
            Process.Start(psi);
            Log.Write($"workspace: opened folder '{item.Name}' ({item.Path})");
            return true;
        }
        catch (Exception e) { Log.Write($"workspace: could not open folder '{item.Name}': {e.Message}"); return false; }
    }

    void ShowToast(string text)
    {
        try
        {
            toast ??= new ToastForm();
            var b = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1024, 768);
            int cx = side ? b.X + b.Width / 2 : b.X + (b.Width - 76) / 2;
            int cy = b.Bottom - (side ? 44 : 0) - 22;
            toast.ShowText(text, new Point(cx, cy));
        }
        catch (Exception e) { Log.Write($"workspace: toast error: {e.Message}"); }
    }

    void ShowNotAvailable()
    {
        try
        {
            var notice = new Notice
            {
                Kind = "not-available", Icon = "lock",
                Title = "Not available for your account",
                Text = "Your administrator has not given this account access to that. If you need it, ask your administrator.",
                Button = "OK", Closable = true,
            };
            using var f = new NoticeForm(notice);
            f.ShowDialog(desktop);
        }
        catch (Exception e) { Log.Write($"workspace: notice error: {e.Message}"); }
    }

    public void AskSignOut()
    {
        try
        {
            using var f = new ConfirmSignOutForm();
            if (f.ShowDialog(desktop) == DialogResult.OK) WsNative.SignOut();
        }
        catch (Exception e) { Log.Write($"workspace: sign-out dialog error: {e.Message}"); }
    }

    void OpenAtSignIn()
    {
        try
        {
            var tile = appItems.FirstOrDefault(a => a.Id == file.OpenAtSignIn);
            if (tile is not null) Launch(tile);
        }
        catch (Exception e) { Log.Write($"workspace: open-at-sign-in error: {e.Message}"); }
    }

    void RefreshRunning()
    {
        try
        {
            if (!panel.Visible) return;
            panel.UpdateRunning(RunningExeNames());
        }
        catch (Exception e) { Log.Write($"workspace: running refresh error: {e.Message}"); }
    }

    HashSet<string> RunningExeNames()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var p in Process.GetProcesses())
            {
                using (p)
                {
                    try { if (sessionId < 0 || p.SessionId == sessionId) set.Add(p.ProcessName); }
                    catch { }
                }
            }
        }
        catch { }
        return set;
    }

    void OnDisplayChanged(object? sender, EventArgs e)
    {
        try { if (desktop.IsHandleCreated) desktop.BeginInvoke(new Action(Relayout)); } catch { }
    }

    void Relayout()
    {
        try
        {
            desktop.PlaceFull();
            taskbar.ReassertEdge();
            panel.PlaceOnScreen();
            if (desktop.IsHandleCreated) WsNative.SendToBottom(desktop.Handle);
        }
        catch (Exception e) { Log.Write($"workspace: relayout error: {e.Message}"); }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            try { SystemEvents.DisplaySettingsChanged -= OnDisplayChanged; } catch { }
            runningTimer?.Dispose();
            openTimer?.Dispose();
            try { toast?.Dispose(); } catch { }
            try { panel.Dispose(); } catch { }
            try { taskbar.Dispose(); } catch { }
            try { desktop.Dispose(); } catch { }
            try { mapper.Dispose(); } catch { }
            TileIcons.Clear();
        }
        base.Dispose(disposing);
    }
}
