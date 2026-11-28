using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Win32;

namespace SIRemote;

/// <summary>
/// The dashboard of this server: the usage monitor's own page (the admin page in mode "local": Dashboard, Users &amp; access, Windows users,
/// Security, Backup, Details, and Network when switched on) inside a web view under the SI Remote band, with no address bar, no menus,
/// no developer tools and no browser keyboard shortcuts. It opens no other windows, never leaves this server's loopback address, and
/// downloads only CSV files, into the user's Downloads folder. Sign-in is the one-time link of 1.5 (<see cref="LocalLogin.DashboardUrl"/>):
/// the monitor trades it for its session cookie and answers with the page.
/// 2.5: the page opens ONLY here. Every request the web view makes carries the header <c>X-SIRemote-App: server</c> and a user agent
/// naming the program (<see cref="Monitor.MonitorService.AppHeader"/>); the monitor refuses a browser on this server without them,
/// the one-time link included. There is no browser fallback any more: without the web view runtime the window says what is needed.
/// The window's size is remembered per Windows account. Opened by <see cref="LocalDashboard.Open"/>.
/// </summary>
internal sealed class DashboardForm : Form
{
    const string SizeKey = @"SOFTWARE\SIRemoteServer\Dashboard";   // HKCU of the administrator who opened it: Width, Height, Maximized

    readonly int port;
    readonly WebView2 web = new() { Dock = DockStyle.Fill };
    readonly TableLayoutPanel cover;
    readonly Label coverText;
    readonly Button retry;
    readonly Panel savedBar;
    readonly Label savedText;
    readonly System.Windows.Forms.Timer savedTimer = new() { Interval = 6000 };
    string? tab;          // the tab the page opens on after the next sign-in
    bool ready;           // the web view is set up and hardened
    bool closed;
    bool loading;         // our own sign-in navigation is under way …
    ulong loadId;         // … with this id (0 until it has started)
    bool tabRetried;

    public DashboardForm(int port, string label, string? startTab)
    {
        this.port = port;
        tab = startTab;
        Text = $"SI Remote Server · {label}";
        BackColor = Theme.Ground;
        Font = Theme.F(10);
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(720, 480);
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        var remembered = LoadSize();
        Size = remembered is { } r
            ? new Size(Math.Clamp(r.Width, 720, Math.Max(720, area.Width)), Math.Clamp(r.Height, 480, Math.Max(480, area.Height)))
            : new Size(Math.Clamp(area.Width - 60, 720, 1240), Math.Clamp(area.Height - 60, 480, 860));
        if (remembered is { Maximized: true }) WindowState = FormWindowState.Maximized;

        // Shown over the web view while the page opens, and when it cannot open. Never shows an address.
        coverText = new Label
        {
            Text = "Opening the dashboard…", AutoSize = true, MaximumSize = new Size(460, 0), Font = Theme.F(10.5f), ForeColor = Theme.Muted,
            Margin = new Padding(0, 0, 0, 12),
        };
        retry = Theme.Primary("Try again");
        retry.Margin = new Padding(0);
        retry.Visible = false;
        retry.Click += (_, _) => SignIn(tab);
        var stack = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Theme.Ground, Margin = new Padding(0),
        };
        stack.Controls.Add(coverText);
        stack.Controls.Add(retry);
        cover = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 3, BackColor = Theme.Ground };
        cover.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        cover.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        cover.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        cover.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        cover.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        cover.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        cover.Controls.Add(stack, 1, 1);

        // "Saved to Downloads: …" for a few seconds after a CSV download.
        savedText = new Label
        {
            Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(12, 0, 12, 0),
            Font = Theme.F(9.5f, FontStyle.Bold), ForeColor = Theme.OkDark, BackColor = Theme.OkBg,
        };
        savedBar = new Panel { Dock = DockStyle.Bottom, Height = 34, BackColor = Theme.OkBg, Visible = false };
        savedBar.Controls.Add(savedText);
        savedTimer.Tick += (_, _) =>
        {
            savedTimer.Stop();
            savedBar.Visible = false;
        };

        Controls.Add(web);
        Controls.Add(cover);
        Controls.Add(savedBar);
        Controls.Add(new BrandBand($"Server dashboard · {label}"));   // 2.5: the blue band with the company logo, like Server Setup
        cover.BringToFront();
        Shown += WhenShown;
        FormClosing += (_, _) => SaveSize();
        FormClosed += (_, _) =>
        {
            closed = true;
            savedTimer.Stop();
        };
    }

    // ───────── the remembered size ─────────

    static (int Width, int Height, bool Maximized)? LoadSize()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(SizeKey);
            if (k?.GetValue("Width") is int w && k.GetValue("Height") is int h && w >= 200 && h >= 200 && w <= 20000 && h <= 20000)
                return (w, h, k.GetValue("Maximized") is int m && m == 1);
        }
        catch (Exception e) { Log.Write($"dashboard window: the remembered size could not be read ({e.GetType().Name})"); }
        return null;
    }

    void SaveSize()
    {
        try
        {
            var normal = WindowState == FormWindowState.Normal ? Size : RestoreBounds.Size;
            using var k = Registry.CurrentUser.CreateSubKey(SizeKey);
            k.SetValue("Width", Math.Max(normal.Width, MinimumSize.Width), RegistryValueKind.DWord);
            k.SetValue("Height", Math.Max(normal.Height, MinimumSize.Height), RegistryValueKind.DWord);
            k.SetValue("Maximized", WindowState == FormWindowState.Maximized ? 1 : 0, RegistryValueKind.DWord);
        }
        catch (Exception e) { Log.Write($"dashboard window: the size could not be remembered ({e.GetType().Name})"); }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) savedTimer.Dispose();
        base.Dispose(disposing);
    }

    /// <summary>Brings the open window to the front; with <paramref name="startTab"/> it also opens that tab (with a fresh sign-in).</summary>
    public void Reveal(string? startTab)
    {
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        if (startTab is not null) SignIn(startTab);
    }

    // ───────── start ─────────

    async void WhenShown(object? sender, EventArgs e)
    {
        try
        {
            if (!WebViewRuntime.IsInstalled())
            {
                // 2.5: offers to install Microsoft Edge WebView2 Runtime (WebViewRuntime asks, downloads and runs Microsoft's installer).
                // There is no browser fallback: the dashboard opens only inside this program.
                var installed = false;
                try { installed = await WebViewRuntime.EnsureAsync(this); }
                catch (Exception x) { Log.Write($"dashboard window: the web view runtime could not be installed ({x.Message})"); }
                if (closed) return;
                if (!installed)
                {
                    Log.Write("dashboard window: the web view runtime is not installed; the dashboard cannot be shown");
                    ShowCover("The dashboard needs Microsoft Edge WebView2 Runtime, a free part of Windows from Microsoft, which is not on this server yet. " +
                        "Install it (or ask your administrator to), then open the dashboard again. It does not open in a web browser.", false);
                    return;
                }
            }
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SIRemote", "webview-server");
            Directory.CreateDirectory(folder);
            var environment = await CoreWebView2Environment.CreateAsync(null, folder);
            if (closed) return;
            await web.EnsureCoreWebView2Async(environment);
            if (closed) return;
            Harden(web.CoreWebView2);
            ready = true;
            SignIn(tab);
        }
        catch (Exception x) when (!closed)
        {
            Log.Write($"dashboard window: the web view could not start ({x.GetType().Name}: {x.Message})");
            ShowCover("The dashboard could not start: Microsoft Edge WebView2 Runtime did not start on this server. Restart the server and try again. " +
                "If it keeps happening, repair “Microsoft Edge WebView2 Runtime” in Windows Settings › Apps. The dashboard does not open in a web browser.", false);
        }
        catch (Exception)
        {
            // the window was closed while it was starting
        }
    }

    /// <summary>No address bar, menus, developer tools, shortcuts, pop-ups or stored passwords; only this server's page.</summary>
    void Harden(CoreWebView2 core)
    {
        var s = core.Settings;
        s.AreDevToolsEnabled = false;
        s.AreDefaultContextMenusEnabled = false;
        s.IsStatusBarEnabled = false;            // would show link addresses
        s.IsZoomControlEnabled = false;
        s.AreHostObjectsAllowed = false;
        s.AreDefaultScriptDialogsEnabled = false; // the built-in dialogs name 127.0.0.1 in their title: OnScriptDialogOpening shows them
        s.IsBuiltInErrorPageEnabled = false;      // the built-in error page shows the address: the cover explains instead
        // Settings of newer web view versions. A runtime too old for one of them still opens the window, without that setting.
        Optional(() => s.AreBrowserAcceleratorKeysEnabled = false, "the browser keyboard shortcuts");
        Optional(() => s.IsPasswordAutosaveEnabled = false, "password saving");
        Optional(() => s.IsGeneralAutofillEnabled = false, "autofill");
        // 2.5: the monitor serves its page and API on this server only to this program. Two marks, either one is enough for it:
        //  - the user agent names the program (a setting of the 1.0.864+ runtime; an older one logs a line and relies on the header);
        //  - every request gets the header X-SIRemote-App: server in OnResourceRequested (the filter catches navigations, fetches and all else).
        Optional(() => s.UserAgent = s.UserAgent + " " + Monitor.MonitorService.AppAgentMark + AppInfo.Version, "the program's user agent");
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += OnResourceRequested;

        core.NavigationStarting += OnNavigationStarting;
        core.FrameNavigationStarting += OnFrameNavigationStarting;
        core.NavigationCompleted += OnNavigationCompleted;
        core.NewWindowRequested += OnNewWindowRequested;
        core.WebMessageReceived += OnWebMessageReceived;
        core.ScriptDialogOpening += OnScriptDialogOpening;
        core.PermissionRequested += OnPermissionRequested;
        core.ProcessFailed += OnProcessFailed;
        core.WindowCloseRequested += OnWindowCloseRequested;
        Optional(() => core.DownloadStarting += OnDownloadStarting, "downloads other than CSV files");
    }

    static void Optional(Action change, string what)
    {
        try { change(); }
        catch (Exception e) { Log.Write($"dashboard window: this web view runtime cannot switch off {what} ({e.GetType().Name})"); }
    }

    /// <summary>Signs in with a fresh one-time link and opens the page, on <paramref name="startTab"/> when given.</summary>
    void SignIn(string? startTab)
    {
        tab = startTab;
        if (!ready || closed) return; // still starting: WhenShown signs in when the web view is ready
        string url;
        try { url = LocalLogin.DashboardUrl(port); }
        catch (Exception e)
        {
            Log.Write($"dashboard window: no sign-in link ({e.Message})");
            ShowCover("The dashboard could not sign in to the usage monitor. Close it and open it again.", false);
            return;
        }
        // The monitor answers the link with a redirect to "/"; the browser keeps this fragment, and the page reads the tab from it.
        if (startTab is not null) url += LocalDashboard.Fragment(startTab);
        tabRetried = false;
        ShowCover("Opening the dashboard…", false);
        OpenPage(url);
    }

    void OpenPage(string url)
    {
        loading = true;
        loadId = 0;
        try { web.CoreWebView2.Navigate(url); }
        catch (Exception e)
        {
            loading = false;
            Log.Write($"dashboard window: the page could not be opened ({e.GetType().Name})");
            ShowCover("The dashboard stopped working. Close it and open it again.", false);
        }
    }

    /// <summary>2.5: marks every request to this server's monitor as coming from this program (<see cref="Monitor.MonitorService.AppHeader"/>).</summary>
    void OnResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        try
        {
            if (IsOwnAddress(e.Request.Uri)) e.Request.Headers.SetHeader(Monitor.MonitorService.AppHeader, Monitor.MonitorService.AppHeaderValue);
        }
        catch (Exception x) { Log.Write($"dashboard window: the program header could not be added to a request ({x.GetType().Name})"); }
    }

    void CloseSoon()
    {
        if (closed || IsDisposed) return;
        try { BeginInvoke((MethodInvoker)(() => Close())); }
        catch (InvalidOperationException) { /* no window handle any more */ }
    }

    void ShowCover(string text, bool canRetry)
    {
        if (closed) return;
        coverText.Text = text;
        retry.Visible = canRetry;
        cover.Visible = true;
        cover.BringToFront();
    }

    void HideCover()
    {
        cover.Visible = false;
        web.Focus();
    }

    // ───────── where the page may go ─────────

    /// <summary>
    /// True for this server's loopback page (http://127.0.0.1:port/… or http://localhost:port/…), a file the page made itself
    /// (blob: of that origin, data:), and empty frames. Everything else is refused.
    /// </summary>
    bool IsOwnAddress(string? uri)
    {
        if (string.IsNullOrEmpty(uri)) return false;
        if (uri.StartsWith("about:", StringComparison.OrdinalIgnoreCase))
            return uri.Equals("about:blank", StringComparison.OrdinalIgnoreCase) || uri.Equals("about:srcdoc", StringComparison.OrdinalIgnoreCase);
        if (uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return true;
        if (uri.StartsWith("blob:", StringComparison.OrdinalIgnoreCase)) uri = uri[5..];
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var u)) return false;
        return u.Scheme == Uri.UriSchemeHttp && u.Port == port &&
            (u.Host == "127.0.0.1" || u.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase));
    }

    void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (!IsOwnAddress(e.Uri))
        {
            e.Cancel = true;
            Log.Write("dashboard window: a page outside this server was not opened");
            return;
        }
        if (loading && loadId == 0) loadId = e.NavigationId;
    }

    void OnFrameNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (!IsOwnAddress(e.Uri)) e.Cancel = true;
    }

    void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (!loading || e.NavigationId != loadId) return;
        if (!e.IsSuccess && e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled)
        {
            loadId = 0; // another navigation took its place: follow that one
            return;
        }
        loading = false;
        if (!e.IsSuccess)
        {
            Log.Write($"dashboard window: the page did not open ({e.WebErrorStatus})");
            ShowCover("The dashboard could not reach the usage monitor on this server. Check that the “SI Remote Usage Monitor” service is running, then click Try again.", true);
            return;
        }
        var source = web.CoreWebView2.Source ?? "";
        if (tab is not null && !tabRetried && !source.Contains(LocalDashboard.Fragment(tab), StringComparison.Ordinal))
        {
            // The redirect lost the tab: open the page again with the tab in a new page load, so the page reads it when it starts.
            tabRetried = true;
            OpenPage($"http://127.0.0.1:{port}/?tab={tab}{LocalDashboard.Fragment(tab)}");
            return;
        }
        HideCover();
    }

    void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true; // no pop-ups and no other windows
        Log.Write("dashboard window: a new window was not opened");
    }

    void OnPermissionRequested(object? sender, CoreWebView2PermissionRequestedEventArgs e) =>
        e.State = CoreWebView2PermissionState.Deny;

    void OnWindowCloseRequested(object? sender, object e) => CloseSoon();

    void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        Log.Write($"dashboard window: a web view process stopped ({e.ProcessFailedKind})");
        if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
        {
            loading = false;
            ShowCover("The dashboard stopped working. Close it and open it again.", false);
        }
        else if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited)
        {
            loading = false;
            ShowCover("The page stopped working. Click Try again.", true);
        }
    }

    // ───────── messages and dialogs from the page ─────────

    /// <summary>{type:"signout"} from the page's "Sign out": ends this window's session and closes it. Other messages are ignored.</summary>
    void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            if (!IsOwnAddress(e.Source)) return;
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            string? type = null;
            if (root.ValueKind == JsonValueKind.String) type = root.GetString();
            else if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String) type = t.GetString();
            if (type != "signout") return;
            Log.Write("dashboard window: signed out from the page");
            try { web.CoreWebView2.CookieManager.DeleteAllCookies(); }
            catch (Exception x) { Log.Write($"dashboard window: cookies not cleared ({x.GetType().Name})"); }
            CloseSoon();
        }
        catch (Exception x)
        {
            Log.Write($"dashboard window: a message from the page was ignored ({x.GetType().Name})");
        }
    }

    /// <summary>alert / confirm / "leave this page?" as SI Remote message boxes (the built-in ones would show the address).</summary>
    void OnScriptDialogOpening(object? sender, CoreWebView2ScriptDialogOpeningEventArgs e)
    {
        var deferral = e.GetDeferral();
        void Answer()
        {
            try
            {
                if (closed || IsDisposed) return;
                if (e.Kind == CoreWebView2ScriptDialogKind.Alert)
                {
                    MessageBox.Show(this, e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    e.Accept();
                }
                else if (e.Kind == CoreWebView2ScriptDialogKind.Confirm)
                {
                    if (MessageBox.Show(this, e.Message, Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK) e.Accept();
                }
                else if (e.Kind != CoreWebView2ScriptDialogKind.Prompt)
                {
                    // the page asks before it is left while changes are not saved
                    if (MessageBox.Show(this, "Leave this page? Changes that you made may not be saved.", Text,
                            MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK) e.Accept();
                }
                // prompt() is not used by the page; it is answered as Cancel
            }
            catch (Exception x) { Log.Write($"dashboard window: a dialog of the page was not shown ({x.GetType().Name})"); }
            finally { deferral.Complete(); }
        }
        try { BeginInvoke((MethodInvoker)Answer); }
        catch (InvalidOperationException) { deferral.Complete(); }
    }

    // ───────── CSV downloads → Downloads ─────────

    void OnDownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e)
    {
        try
        {
            var operation = e.DownloadOperation;
            var name = Path.GetFileName(e.ResultFilePath ?? "");
            if (!IsOwnAddress(operation.Uri) || !name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
            {
                e.Cancel = true;
                e.Handled = true;
                Log.Write("dashboard window: a download that is not a CSV file was refused");
                return;
            }
            var folder = DownloadsFolder();
            Directory.CreateDirectory(folder);
            var target = FreePath(folder, CleanName(name));
            e.ResultFilePath = target;
            e.Handled = true; // no download bubble: the bar below says where the file went
            operation.StateChanged += (_, _) =>
            {
                if (operation.State == CoreWebView2DownloadState.Completed) ShowSaved($"Saved to Downloads: {Path.GetFileName(target)}");
                else if (operation.State == CoreWebView2DownloadState.Interrupted) ShowSaved("The file could not be saved to Downloads.");
            };
        }
        catch (Exception x)
        {
            e.Cancel = true;
            e.Handled = true;
            Log.Write($"dashboard window: a download was refused ({x.GetType().Name})");
        }
    }

    void ShowSaved(string text)
    {
        if (closed || IsDisposed) return;
        savedText.Text = text;
        savedBar.Visible = true;
        savedTimer.Stop();
        savedTimer.Start();
    }

    static string CleanName(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        var clean = new string(name.Where(c => !bad.Contains(c) && !char.IsControl(c)).ToArray()).Trim().TrimStart('.');
        if (!clean.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)) clean += ".csv";
        if (clean.Length > 120) clean = clean[..116] + ".csv";
        return clean.Length <= 4 ? "SI Remote.csv" : clean;
    }

    /// <summary>The file name in the folder, or "name (2).csv" … when it is taken (an existing file would be overwritten).</summary>
    static string FreePath(string folder, string name)
    {
        var path = Path.Combine(folder, name);
        if (!File.Exists(path)) return path;
        var stem = Path.GetFileNameWithoutExtension(name);
        for (var i = 2; i < 1000; i++)
        {
            path = Path.Combine(folder, $"{stem} ({i}).csv");
            if (!File.Exists(path)) return path;
        }
        return Path.Combine(folder, $"{stem} {DateTime.Now:yyyyMMdd-HHmmss}.csv");
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int SHGetKnownFolderPath(ref Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);

    static readonly Guid DownloadsFolderId = new("374DE290-123F-4565-9164-39C4925E467B"); // FOLDERID_Downloads

    /// <summary>The Downloads folder of the Windows account running this program.</summary>
    static string DownloadsFolder()
    {
        var path = IntPtr.Zero;
        try
        {
            var id = DownloadsFolderId;
            if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out path) == 0 && path != IntPtr.Zero &&
                Marshal.PtrToStringUni(path) is { Length: > 0 } found)
                return found;
        }
        catch (Exception e) { Log.Write($"dashboard window: Downloads folder not found ({e.GetType().Name})"); }
        finally
        {
            if (path != IntPtr.Zero) Marshal.FreeCoTaskMem(path);
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }
}
