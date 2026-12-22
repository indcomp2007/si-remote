using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Web.WebView2.Core;

namespace SIRemote;

/// <summary>
/// The Admin option: sign in once with a pairing code, then the admin window. The admin window is SI Remote's own web page shown
/// in a WebView2 that fills this window: no address bar, no menus, no developer tools, nothing opens outside it, and it shows only
/// SI Remote's admin pages. The page is signed in with a one-time ticket made with this PC's device token, so no password is stored.
/// A slim strip at the bottom of the page has "Desktop shortcut for this server" (a shortcut that opens the server that is open now:
/// "SI Remote Admin.exe --server &lt;id&gt;"); the program can also be started at a server directly with that argument.
/// </summary>
internal sealed class PortalForm : Form
{
    const int W = 540;
    const int CardW = 460;      // 2.5: the pairing card (sign-in screen) is this wide and centred in the window
    const int CardPad = 36;     // its inner padding at the left and right
    const int CardContent = CardW - 2 - CardPad * 2;
    const string Title = AppFlavor.Local ? "SI Remote · Local Admin" : "SI Remote · Admin";
    const string NotSignedIn = "This PC is no longer signed in: it was removed from the device list, or it was not used for a long time. " +
        "Pair it again with a new code.";

    /// <summary>The page's sign-in lasts 12 hours; a new ticket is fetched a little before it ends.</summary>
    static readonly TimeSpan SessionLife = TimeSpan.FromHours(12) - TimeSpan.FromMinutes(2);
    /// <summary>The part of the page's address after "#" that says which server and tab is open (kept when signing in again).</summary>
    static readonly Regex PlaceRe = new(@"^#[A-Za-z0-9\-_./?=&%]{1,200}$", RegexOptions.Compiled);
    static readonly Guid DownloadsFolderId = new("374DE290-123F-4565-9164-39C4925E467B"); // FOLDERID_Downloads

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int SHGetKnownFolderPath(ref Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);

    readonly Panel body = new() { Dock = DockStyle.Fill, BackColor = Theme.Ground };
    readonly Panel footer;
    readonly FlowLayoutPanel bar;
    readonly Label msg = new()
    {
        Dock = DockStyle.Left, Width = 640, TextAlign = ContentAlignment.MiddleLeft, Font = Theme.F(9.5f, FontStyle.Bold),
        ForeColor = Theme.Muted, AutoEllipsis = true, Padding = new Padding(16, 0, 0, 0), BackColor = Color.White,
    };
    readonly Microsoft.Web.WebView2.WinForms.WebView2 web = new() { Dock = DockStyle.Fill, Visible = false };
    readonly Panel note = new() { BackColor = Color.White, Visible = false, Anchor = AnchorStyles.Left | AnchorStyles.Bottom, Cursor = Cursors.Hand };
    readonly Label noteText = new() { AutoSize = true, Font = Theme.F(9.5f, FontStyle.Bold), Location = new Point(14, 9), Margin = new Padding(0) };
    readonly System.Windows.Forms.Timer noteTimer = new() { Interval = 5000 };
    readonly System.Windows.Forms.Timer sessionTimer = new() { Interval = 60_000 };
    readonly Panel strip = new() { Dock = DockStyle.Bottom, Height = 36, BackColor = Theme.Ground, Visible = false };
    readonly Label stripText = new()
    {
        Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Font = Theme.F(9), ForeColor = Theme.Muted,
        Padding = new Padding(14, 0, 0, 0), AutoEllipsis = true, BackColor = Theme.Ground,
    };
    readonly Button shortcutButton = Theme.Secondary("Desktop shortcut for this server");
    readonly Queue<DateTime> recentTickets = new();
    // 2.7: "SI Remote Admin <v> is ready. [Restart now] [Later]" across the top, once a newer version is downloaded and verified
    readonly Panel updBar = new() { Dock = DockStyle.Top, Height = 46, BackColor = Theme.InfoBg, Visible = false };
    readonly Label updText = new()
    {
        Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Font = Theme.F(9.5f, FontStyle.Bold), ForeColor = Theme.AccentDark,
        Padding = new Padding(16, 0, 0, 0), AutoEllipsis = true, BackColor = Theme.InfoBg,
    };
    readonly FlowLayoutPanel updButtons = new()
    {
        Dock = DockStyle.Right, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.LeftToRight,
        WrapContents = false, Padding = new Padding(0, 6, 12, 0), BackColor = Theme.InfoBg,
    };
    readonly Button updRestart = Theme.Primary("Restart now");
    readonly Button updLater = Theme.Secondary("Later");
    readonly System.Windows.Forms.Timer updTimer = new() { Interval = (int)AdminUpdater.Every.TotalMilliseconds };
    readonly System.Windows.Forms.Timer updUi = new() { Interval = 1000 };
    readonly CancellationTokenSource updStop = new();
    readonly HashSet<string> savingTo = new(StringComparer.OrdinalIgnoreCase);

    AdminApi? api;
    Uri? origin;            // where the admin page lives (taken from the ticket): nothing else may be shown
    bool webReady;          // the web view has started and is set up
    bool webBroken;         // its browser process ended: this window has to be opened again
    bool pageShown;         // the admin page is on screen
    bool ticketPending;     // a page opened with a new ticket is loading
    ulong ticketNavigation; // the id of that navigation (0 until it starts)
    bool renewing;
    bool signingOut;
    bool blankWanted;       // this window is stopping the page (a blank page is allowed once)
    DateTime sessionStartedUtc;
    Control? removeHost;    // the "Remove SI Remote Admin…" button of the sign-in screen (in the footer, left)
    Panel? card;            // the centred card of the sign-in screen (null on the other screens)
    string? lockServer;     // "--server <id>": the page is locked to this one server (no server list, no other servers) for as long as the window is open
    string? startServer;    // "--server <id>": the first page opens at this server (used once; signing in again keeps the place it was at)
    int signInDepth;        // 2.7: a sign-in (pairing, checking the saved sign-in, opening the page) is under way: the update bar waits
    AdminReady? updReady;   // 2.7: the downloaded, verified newer version
    bool updChecking, updStarted, updLaterChosen;

    /// <param name="serverId">Open this server straight away (the "SI Remote Admin - &lt;server&gt;" shortcuts); null = the server list.</param>
    public PortalForm(string? serverId = null)
    {
        startServer = serverId;
        lockServer = serverId is not null && System.Text.RegularExpressions.Regex.IsMatch(serverId, "^[A-Za-z0-9_-]{1,64}$") ? serverId : null;
        Log.FilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SIRemote", AppFlavor.DataTag + ".log");
        Text = $"{Title} {AppInfo.Version}";   // 4.18: the version in the title bar
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        ClientSize = new Size(Math.Min(1120, area.Width - 40), Math.Min(748, area.Height - 60));
        MinimumSize = new Size(Math.Min(900, area.Width), Math.Min(600, area.Height));
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Theme.Ground;
        Font = Theme.F(10);

        footer = Theme.Footer(out bar);
        footer.Controls.Add(msg);
        footer.Resize += (_, _) => msg.Width = Math.Max(200, footer.Width - 240);
        shortcutButton.Dock = DockStyle.Right;
        shortcutButton.AutoSize = false;
        shortcutButton.Size = new Size(250, 36);
        shortcutButton.MinimumSize = new Size(0, 0);
        shortcutButton.Margin = new Padding(0);
        shortcutButton.Click += async (_, _) => await MakeServerShortcutAsync();
        strip.Controls.Add(stripText);
        strip.Controls.Add(shortcutButton);
        strip.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Line);
            e.Graphics.DrawLine(pen, 0, 0, strip.Width, 0);
        };
        updButtons.Controls.Add(updRestart);
        updButtons.Controls.Add(updLater);
        updBar.Controls.Add(updText);
        updBar.Controls.Add(updButtons);   // added last: docked first, so it keeps the right of the bar
        updBar.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Line);
            e.Graphics.DrawLine(pen, 0, updBar.Height - 1, updBar.Width, updBar.Height - 1);
        };
        updRestart.Click += (_, _) => RestartForUpdate();
        updLater.Click += (_, _) =>
        {
            updLaterChosen = true;
            updBar.Visible = false;
            Log.Write($"{AppFlavor.Name} {updReady?.Version} is installed at the next start (the admin chose Later)");
        };
        updTimer.Tick += async (_, _) => await CheckUpdateAsync();
        updUi.Tick += (_, _) => ShowUpdateBarWhenFree();
        note.Controls.Add(noteText);
        note.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Line);
            e.Graphics.DrawRectangle(pen, 0, 0, note.Width - 1, note.Height - 1);
        };
        note.Click += (_, _) => note.Visible = false;
        noteText.Click += (_, _) => note.Visible = false;
        body.Resize += (_, _) => CentreCard();
        body.Paint += (_, e) => PaintCardShadow(e.Graphics);

        // Docking order: the filling controls first, the footer strip last. The waiting and sign-in screens (body) lie on top of
        // the web view; the small note floats above everything when it is shown.
        Controls.Add(web);
        Controls.Add(body);
        Controls.Add(strip);
        Controls.Add(footer);
        Controls.Add(updBar);   // 2.7: docked before the filling controls, so it takes the top of the window
        Controls.Add(note);
        body.BringToFront();

        noteTimer.Tick += (_, _) =>
        {
            noteTimer.Stop();
            note.Visible = false;
        };
        sessionTimer.Tick += (_, _) =>
        {
            if (pageShown && DateTime.UtcNow - sessionStartedUtc >= SessionLife) _ = RenewAsync();
        };
        Shown += async (_, _) => await StartAsync();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        noteTimer.Stop();
        sessionTimer.Stop();
        noteTimer.Dispose();
        sessionTimer.Dispose();
        updTimer.Stop();
        updUi.Stop();
        updTimer.Dispose();
        updUi.Dispose();
        try { updStop.Cancel(); } catch { }
        base.OnFormClosed(e);
    }

    // ───────────── native screens (sign-in, waiting, problems) ─────────────

    /// <summary>Shows a line in the status bar at the bottom. Green = done, red = problem, grey = information.</summary>
    void Say(string text, bool? ok = null)
    {
        msg.Text = text.Replace("\r", " ").Replace("\n", " ");
        msg.ForeColor = ok == true ? Theme.OkDark : ok == false ? Theme.Bad : Theme.Muted;
    }

    /// <summary>Puts the native layer in front (the admin page, if any, is hidden behind it); the body is emptied by the caller.</summary>
    void ShowNative()
    {
        pageShown = false;
        AcceptButton = null;
        card = null;
        if (removeHost is not null)
        {
            footer.Controls.Remove(removeHost);
            removeHost.Dispose();
            removeHost = null;
        }
        footer.Visible = true;
        strip.Visible = false;
        body.Visible = true;
        body.BringToFront();
        web.Visible = false;
        note.Visible = false;
    }

    /// <summary>Puts a native screen in front and returns its empty stack (left-aligned text screens: waiting, problems).</summary>
    FlowLayoutPanel NewScreen()
    {
        ShowNative();
        var st = Screens.Replace(body);
        st.Padding = new Padding(140, 40, 0, 0);
        return st;
    }

    /// <summary>
    /// 2.5: a native screen that is one white card, <see cref="CardW"/> wide and centred in the window (the sign-in screen). Returns the
    /// card's one-column grid: everything added to it with <see cref="CardAdd"/> is centred in the card.
    /// </summary>
    TableLayoutPanel NewCardScreen()
    {
        ShowNative();
        body.SuspendLayout();
        foreach (Control c in body.Controls.Cast<Control>().ToArray()) { body.Controls.Remove(c); c.Dispose(); }
        var inner = new TableLayoutPanel
        {
            ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Color.White,
            MinimumSize = new Size(CardW - 2, 0), MaximumSize = new Size(CardW - 2, 0), Padding = new Padding(CardPad, 34, CardPad, 30),
        };
        inner.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var c2 = Theme.Card(inner, CardW, Theme.Line);
        c2.Margin = new Padding(0);
        c2.Resize += (_, _) => CentreCard();
        body.Controls.Add(c2);
        card = c2;
        body.ResumeLayout();
        CentreCard();
        return inner;
    }

    static void CardAdd(TableLayoutPanel inner, Control c)
    {
        c.Anchor = AnchorStyles.None; // centred in its row
        inner.Controls.Add(c);
    }

    /// <summary>A centred line of text for the card, wrapping at the card's content width.</summary>
    static Label CardText(string text, Color color, float pt, Padding margin) => new()
    {
        Text = text, Font = Theme.F(pt), ForeColor = color, AutoSize = true, BackColor = Color.White,
        MaximumSize = new Size(CardContent, 0), TextAlign = ContentAlignment.MiddleCenter, Margin = margin,
    };

    /// <summary>Keeps the card in the middle of the body (a little above the centre), also when the window or the card changes size.</summary>
    void CentreCard()
    {
        var c = card;
        if (c is null || c.IsDisposed || c.Parent != body) return;
        var x = Math.Max(0, (body.Width - c.Width) / 2);
        var y = Math.Max(16, (body.Height - c.Height) * 2 / 5);
        if (c.Location != new Point(x, y)) c.Location = new Point(x, y);
        body.Invalidate();
    }

    /// <summary>A soft shadow under the card, drawn on the body behind it.</summary>
    void PaintCardShadow(Graphics g)
    {
        var c = card;
        if (c is null || c.IsDisposed || c.Parent != body || !c.Visible) return;
        var old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        for (var i = 3; i >= 1; i--)
        {
            var r = new RectangleF(c.Left - i, c.Top - i + 2, c.Width + i * 2, c.Height + i * 2);
            using var path = Theme.RoundRect(r, 4 + i);
            using var brush = new SolidBrush(Color.FromArgb(10, Theme.Ink));
            g.FillPath(brush, path);
        }
        g.SmoothingMode = old;
    }

    void ShowBusy(string text)
    {
        var st = NewScreen();
        st.Controls.Add(Theme.H1(text));
        Screens.SetButtons(bar, (Theme.Secondary("Close"), _ => Close()));
    }

    void ShowOffline(string message)
    {
        var st = NewScreen();
        st.Controls.Add(Theme.H1("Can't reach the SI Remote service"));
        st.Controls.Add(Theme.P(message, W, Theme.Bad));
        st.Controls.Add(Theme.P("This PC is still signed in. Check the internet connection and try again.", W));
        Say("");
        Screens.SetButtons(bar,
            (Theme.Primary("Try again"), async _ => await EnterAsync()),
            (Theme.Secondary("Close"), _ => Close()));
    }

    void ShowProblem(string title, string text, bool retry)
    {
        var st = NewScreen();
        st.Controls.Add(Theme.H1(title));
        st.Controls.Add(Theme.P(text, W));
        Say("");
        if (retry)
            Screens.SetButtons(bar,
                (Theme.Primary("Try again"), async _ => await EnterAsync()),
                (Theme.Secondary("Close"), _ => Close()));
        else
            Screens.SetButtons(bar, (Theme.Secondary("Close"), _ => Close()));
    }

    void ShowNoRuntime()
    {
        var st = NewScreen();
        st.Controls.Add(Theme.H1("Microsoft Edge WebView2 Runtime is needed"));
        st.Controls.Add(Theme.P("The admin window uses this free part of Windows from Microsoft, and it is not on this PC. " +
            "Ask your administrator to install “Microsoft Edge WebView2 Runtime”, then press Try again.", W));
        Say("");
        Screens.SetButtons(bar,
            (Theme.Primary("Try again"), async _ => await OpenPortalAsync()),
            (Theme.Secondary("Close"), _ => Close()));
    }

    /// <summary>
    /// 2.5: the pairing screen as one centred card: logo, title, one line of help, the code as eight large boxes (XXXX-XXXX), a Pair
    /// button (Enter presses it too), the problem in red under the boxes, a muted footer line. <paramref name="notice"/> (signed out on
    /// the service) is shown as a warning note in the card.
    /// </summary>
    void ShowSignIn(string? notice)
    {
        var inner = NewCardScreen();
        Say($"Version {AppInfo.Version}");
        if (Theme.LogoControl(44, new Padding(0, 0, 0, 18)) is { } logo) CardAdd(inner, logo);   // 2.4: the company logo above the heading
        var title = Theme.H1(AppFlavor.Name);
        title.Margin = new Padding(0, 0, 0, 4);
        title.TextAlign = ContentAlignment.MiddleCenter;
        CardAdd(inner, title);
        CardAdd(inner, CardText(AppFlavor.Local ? "Enter the sign-in code Solution Infotech sent you" : "Enter the pairing code from your administrator", Theme.Muted, 10, new Padding(0, 0, 0, 22)));
        if (notice is not null)
        {
            var n = Theme.Note(notice, CardContent, Theme.WarnBg, Theme.Warn);
            n.Margin = new Padding(0, 0, 0, 18);
            CardAdd(inner, n);
        }

        var boxes = new PairCodeBoxes { Margin = new Padding(0, 0, 0, 10) };
        CardAdd(inner, boxes);
        // the problem (or a hint) under the boxes; one line high even when empty, so the card does not jump
        var problem = CardText("", Theme.Bad, 9.5f, new Padding(0, 0, 0, 14));
        problem.MinimumSize = new Size(CardContent, 20);
        CardAdd(inner, problem);

        var pair = Theme.Primary("Pair");
        pair.AutoSize = false;
        pair.Size = new Size(CardContent, 42);
        pair.Font = Theme.F(10.5f, FontStyle.Bold);
        pair.Margin = new Padding(0, 0, 0, 22);
        pair.Enabled = false;
        CardAdd(inner, pair);
        CardAdd(inner, CardText("Codes are made in the admin console under Devices and expire after a short time.", Theme.Muted, 9, new Padding(0)));

        void Tell(string text, Color color)
        {
            problem.ForeColor = color;
            problem.Text = text;
        }
        boxes.ValueChanged += (_, _) =>
        {
            boxes.Error = false;
            Tell("", Theme.Bad);
            pair.Enabled = boxes.Complete;
        };
        boxes.Rejected += (_, _) => Tell("Codes use the letters A–Z (never I or O) and the digits 2–9.", Theme.Muted);
        var busy = false;
        pair.Click += async (_, _) =>
        {
            if (busy || !boxes.Complete) return;
            busy = true;
            boxes.Error = false;
            Tell("", Theme.Bad);
            pair.Enabled = false;
            pair.Text = "Pairing…";
            boxes.Enabled = false;
            var failed = await PairAsync(AdminApi.CleanCode(boxes.Value));
            busy = false;
            if (failed is null || IsDisposed || pair.IsDisposed) return; // paired: another screen has taken over
            pair.Text = "Pair";
            pair.Enabled = true;
            boxes.Enabled = true;
            boxes.Error = true;
            Tell(failed, Theme.Bad);
            boxes.Focus();
        };
        AcceptButton = pair; // Enter anywhere on this screen presses Pair (only while it is enabled)

        Screens.SetButtons(bar, (Theme.Secondary("Close"), _ => Close()));
        if (AdminInstaller.IsInstalledCopy())
        {
            // added after the buttons panel: Windows docks the control added last first, so it keeps the left of the footer.
            // A quiet text-only button: it turns red only under the mouse.
            var remove = Theme.Secondary("Remove SI Remote Admin…");
            remove.Font = Theme.F(9);
            remove.ForeColor = Theme.Muted;
            remove.FlatAppearance.BorderSize = 0;
            remove.FlatAppearance.MouseOverBackColor = Color.White;
            remove.FlatAppearance.MouseDownBackColor = Color.White;
            remove.MouseEnter += (_, _) => remove.ForeColor = Theme.Bad;
            remove.MouseLeave += (_, _) => remove.ForeColor = Theme.Muted;
            remove.Click += (_, _) => { if (AdminInstaller.RemoveInteractive(this)) Close(); };
            removeHost = Theme.FooterLeft(remove);
            footer.Controls.Add(removeHost);
        }
        boxes.Focus();
    }

    // ───────────── signing in ─────────────

    async Task StartAsync()
    {
        var saved = AdminStore.Load();
        if (saved is null)
        {
            ShowSignIn(null);
            return;
        }
        api = new AdminApi(saved);
        await EnterAsync();
    }

    /// <summary>Checks the saved sign-in with the service, then opens the admin page.</summary>
    async Task EnterAsync()
    {
        signInDepth++;
        try { await EnterCoreAsync(); }
        finally { signInDepth--; }
    }

    async Task EnterCoreAsync()
    {
        var a = api;
        if (a is null)
        {
            ShowSignIn(null);
            return;
        }
        ShowBusy("Signing in…");
        JsonElement me;
        try
        {
            me = await a.GetAsync("/me");
        }
        catch (AdminApiException e) when (e.Status == 401)
        {
            if (!IsDisposed) SignedOutOnService();
            return;
        }
        catch (Exception e)
        {
            Log.Write($"sign-in check failed: {e.Message}");
            if (!IsDisposed) ShowOffline(e.Message);
            return;
        }
        if (IsDisposed) return;
        // The role can change on the service (an admin made super-admin, or the other way round): keep the saved copy current.
        var role = Jx.Str(me, "role");
        if (role.Length > 0 && role != a.Login.Role)
        {
            var updated = a.Login with { Role = role };
            try { AdminStore.Save(updated); }
            catch (Exception e) { Log.Write($"could not save the sign-in: {e.Message}"); }
            api = new AdminApi(updated);
        }
        StartUpdateChecks();   // 2.7: the sign-in works, so the service can be asked for a newer SI Remote Admin
        await OpenPortalAsync();
    }

    /// <summary>
    /// Trades the code for this PC's sign-in and opens the admin page. Returns null when it worked, else the reason in plain words
    /// (shown under the code boxes): a wrong or expired code, too many wrong codes, no network, the sign-in could not be saved.
    /// </summary>
    async Task<string?> PairAsync(string code)
    {
        signInDepth++;
        try { return await PairCoreAsync(code); }
        finally { signInDepth--; }
    }

    async Task<string?> PairCoreAsync(string code)
    {
        AdminLogin login;
        try
        {
            login = await AdminApi.PairAsync(code, $"{Environment.MachineName} (Windows)");
        }
        catch (AdminApiException e) when (e.Status is 403 or 404)
        {
            Log.Write($"pairing failed: {e.Message}");
            return "That code is wrong or has expired. Ask for a new one and try again.";
        }
        catch (AdminApiException e)
        {
            // the service's own words (too many wrong codes, device limit) or AdminApi's (not reached, no answer in time)
            Log.Write($"pairing failed: {e.Message}");
            return e.Message.Split('\n')[0];
        }
        catch (Exception e)
        {
            Log.Write($"pairing failed: {e.Message}");
            return "The SI Remote service could not be reached. Check the internet connection and try again.";
        }
        if (IsDisposed) return "The window was closed.";
        try { AdminStore.Save(login); }
        catch (Exception e)
        {
            Log.Write($"could not save the sign-in: {e.Message}");
            return "The sign-in could not be saved on this PC: " + e.Message.Split('\n')[0];
        }
        api = new AdminApi(login);
        Say("");
        await EnterAsync();
        return null;
    }

    /// <summary>The service no longer knows this PC's sign-in: forget it here too and ask for a new code.</summary>
    void SignedOutOnService()
    {
        AdminStore.Clear();
        api = null;
        StopPage();
        ShowSignIn(NotSignedIn);
    }

    // ───────────── 2.7: updating SI Remote Admin itself ─────────────

    /// <summary>True while a sign-in is under way (pairing, checking the saved sign-in, opening or renewing the page): nothing about the update interrupts it.</summary>
    bool SignInBusy => signInDepth > 0 || ticketPending || renewing || signingOut;

    /// <summary>Starts the update checks once: now, and every 6 hours while the window is open.</summary>
    void StartUpdateChecks()
    {
        if (updStarted) return;
        updStarted = true;
        AdminUpdater.CleanUp();
        updTimer.Start();
        _ = CheckUpdateAsync();
    }

    async Task CheckUpdateAsync()
    {
        var a = api;
        if (a is null || updChecking || updReady is not null || IsDisposed) return;
        updChecking = true;
        try
        {
            var login = a.Login;
            var ready = await Task.Run(() => AdminUpdater.CheckAndFetchAsync(login, updStop.Token));
            if (IsDisposed || ready is null) return;
            updReady = ready;
            updUi.Start();   // the bar appears as soon as no sign-in is under way
        }
        catch (Exception e) { Log.Write($"update check: {e.GetType().Name}"); }
        finally { updChecking = false; }
    }

    /// <summary>Shows the bar once a newer version is ready and no sign-in is under way; never on top of a sign-in.</summary>
    void ShowUpdateBarWhenFree()
    {
        if (IsDisposed || updReady is null || updLaterChosen) { updUi.Stop(); return; }
        if (SignInBusy) return;
        updUi.Stop();
        updText.Text = $"{AppFlavor.Name} {updReady.Version} is ready.";
        updRestart.Enabled = true;
        updBar.Visible = true;
    }

    /// <summary>"Restart now": starts the downloaded installer (it waits for this window to close, then replaces the program) and closes the window.</summary>
    void RestartForUpdate()
    {
        var ready = updReady;
        if (ready is null || SignInBusy) return;
        updRestart.Enabled = false;
        var passOn = lockServer is null ? Array.Empty<string>() : new[] { "--server", lockServer };
        if (AdminUpdater.StartInstaller(ready, passOn))
        {
            Close();
            return;
        }
        updReady = null;
        updText.Text = "The update could not be started. " + AppFlavor.Name + " checks again later.";
        updRestart.Enabled = false;
    }

    // ───────────── the admin page ─────────────

    /// <summary>Gets a ticket for the page and opens it (the waiting screen stays in front until the page has loaded).</summary>
    async Task OpenPortalAsync()
    {
        var a = api;
        if (a is null)
        {
            ShowSignIn(null);
            return;
        }
        ShowBusy("Opening the admin window…");
        recentTickets.Clear();
        if (!await PrepareWebAsync() || IsDisposed) return;
        web.Visible = true; // behind the waiting screen until the page has loaded
        string url;
        try
        {
            url = await a.TicketAsync(FirstPlace());
        }
        catch (AdminApiException e) when (e.Status == 401)
        {
            if (!IsDisposed) SignedOutOnService();
            return;
        }
        catch (Exception e)
        {
            Log.Write($"the admin window could not get a ticket: {e.Message}");
            if (!IsDisposed) ShowOffline(e.Message);
            return;
        }
        if (IsDisposed) return;
        Go(url);
    }

    /// <summary>Starts the web view once: the Microsoft runtime (offered for install when missing), its own data folder, the settings.</summary>
    async Task<bool> PrepareWebAsync()
    {
        if (webReady) return true;
        if (webBroken)
        {
            ShowProblem("The admin window stopped working", "Close this window and open Admin again.", false);
            return false;
        }
        if (!await WebViewRuntime.EnsureAsync(this))
        {
            if (!IsDisposed) ShowNoRuntime();
            return false;
        }
        if (IsDisposed) return false;
        try
        {
            // The page's sign-in cookie lives here for at most 12 hours (the page itself ends it).
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SIRemote", AppFlavor.WebViewFolder);
            Directory.CreateDirectory(folder);
            var environment = await CoreWebView2Environment.CreateAsync(null, folder);
            if (IsDisposed) return false;
            web.Visible = true; // the web view only starts while visible; the waiting screen still covers it
            await web.EnsureCoreWebView2Async(environment);
            if (IsDisposed) return false;
            Configure(web.CoreWebView2);
            webReady = true;
            return true;
        }
        catch (Exception e)
        {
            Log.Write($"the admin window could not start: {e.GetType().Name}: {e.Message}");
            if (!IsDisposed)
                ShowProblem("The admin window could not start",
                    "Microsoft Edge WebView2 Runtime did not start on this PC. Restart the PC and try again. " +
                    "If it keeps happening, ask your administrator to repair “Microsoft Edge WebView2 Runtime”.", true);
            return false;
        }
    }

    void Configure(CoreWebView2 core)
    {
        var s = core.Settings;
        // tells the page to show this one server only (the page checks the value again before using it)
        if (lockServer is not null)
            _ = core.AddScriptToExecuteOnDocumentCreatedAsync("window.__sirOnly=" + System.Text.Json.JsonSerializer.Serialize(lockServer) + ";");
        // 2.8: SI Remote Local Admin: the page shows its own name and colour (the service decides what the person may see)
        if (AppFlavor.Local) _ = core.AddScriptToExecuteOnDocumentCreatedAsync("window.__sirApp=\"local\";");
        s.AreDevToolsEnabled = false;
        s.AreDefaultContextMenusEnabled = false;
        s.AreDefaultScriptDialogsEnabled = false; // shown by this window instead: Edge's own dialogs name the page's address
        s.AreHostObjectsAllowed = false;
        s.IsStatusBarEnabled = false;
        s.IsZoomControlEnabled = false;
        s.IsBuiltInErrorPageEnabled = false;      // Edge's error page names the address; a problem screen is shown instead
        Optional("browser keys", () => { s.AreBrowserAcceleratorKeysEnabled = false; });
        Optional("password saving", () => { s.IsPasswordAutosaveEnabled = false; });
        Optional("form filling", () => { s.IsGeneralAutofillEnabled = false; });
        core.NavigationStarting += OnNavigationStarting;
        core.NavigationCompleted += OnNavigationCompleted;
        core.NewWindowRequested += OnNewWindowRequested;
        core.WebMessageReceived += OnWebMessage;
        core.ScriptDialogOpening += OnScriptDialog;
        core.PermissionRequested += OnPermission;
        core.ProcessFailed += OnProcessFailed;
        Optional("downloads", () => { core.DownloadStarting += OnDownloadStarting; });
    }

    /// <summary>Settings that a very old Microsoft runtime does not have: tried, and a note in the log when they are missing.</summary>
    static void Optional(string what, Action set)
    {
        try { set(); }
        catch (Exception e) { Log.Write($"admin window: {what} could not be set ({e.GetType().Name}); the Microsoft runtime may be old"); }
    }

    /// <summary>Opens a page with a fresh one-time ticket. Only the ticket's own site is allowed from then on.</summary>
    void Go(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps)
        {
            ShowProblem("The admin window could not be opened", "The SI Remote service answered in an unexpected way. Try again in a moment.", true);
            return;
        }
        origin = u;
        ticketPending = true;
        ticketNavigation = 0;
        sessionStartedUtc = DateTime.UtcNow;
        recentTickets.Enqueue(DateTime.UtcNow);
        sessionTimer.Start();
        try
        {
            web.CoreWebView2.Navigate(url);
        }
        catch (Exception e)
        {
            ticketPending = false;
            Log.Write($"the admin page could not be opened: {e.GetType().Name}");
            ShowProblem("The admin window could not be opened", "Close this window and open Admin again.", false);
        }
    }

    /// <summary>The page says its sign-in ended (or 12 hours are over): sign it in again with a new ticket, at the same place.</summary>
    async Task RenewAsync()
    {
        var a = api;
        if (a is null || renewing || signingOut || !webReady || IsDisposed) return;
        if (!TicketAllowed())
        {
            StopPage();
            ShowProblem("The admin window keeps losing its sign-in",
                "Wait a minute, then press Try again. If it keeps happening, contact Solution Infotech.", true);
            return;
        }
        renewing = true;
        try
        {
            var url = await a.TicketAsync(CurrentPlace());
            if (!IsDisposed) Go(url);
        }
        catch (AdminApiException e) when (e.Status == 401)
        {
            if (!IsDisposed) SignedOutOnService();
        }
        catch (Exception e)
        {
            Log.Write($"the admin page could not be signed in again: {e.Message}");
            if (!IsDisposed)
            {
                StopPage();
                ShowOffline(e.Message);
            }
        }
        finally
        {
            renewing = false;
        }
    }

    /// <summary>At most 5 tickets in 10 minutes without the person pressing anything, so a page that keeps failing cannot loop.</summary>
    bool TicketAllowed()
    {
        var now = DateTime.UtcNow;
        while (recentTickets.Count > 0 && now - recentTickets.Peek() > TimeSpan.FromMinutes(10)) recentTickets.Dequeue();
        return recentTickets.Count < 5;
    }

    /// <summary>The first page of this window: the server of "--server &lt;id&gt;" (once), else the server list.</summary>
    string FirstPlace()
    {
        var id = startServer;
        startServer = null;
        return id is null ? "/a/" : "/a/#/s/" + Uri.EscapeDataString(id) + "/dashboard";
    }

    /// <summary>The id of the server that is open in the page now (from its address), or null on the server list.</summary>
    string? OpenServerId()
    {
        try
        {
            if (OnOrigin(web.CoreWebView2?.Source) is { AbsolutePath: "/a/" } u)
            {
                var m = Regex.Match(u.Fragment, @"^#/s/([^/?]{1,64})");
                if (m.Success) return Uri.UnescapeDataString(m.Groups[1].Value);
            }
        }
        catch (Exception) { /* no server */ }
        return null;
    }

    /// <summary>"Desktop shortcut for this server": a Desktop shortcut that opens the server which is open now.</summary>
    async Task MakeServerShortcutAsync()
    {
        var a = api;
        if (a is null || IsDisposed) return;
        shortcutButton.Enabled = false;
        try
        {
            var id = OpenServerId();
            var known = new List<(string Sub, string Label)>();
            try
            {
                foreach (var item in Jx.List(await a.GetAsync("/servers")))
                    known.Add((Jx.Str(item, "sub"), Jx.Str(item, "label")));
            }
            catch (Exception e)
            {
                Log.Write($"server list for the shortcut: {e.Message}");
            }
            // a page without a server in its address (one server only) belongs to the only server there is
            if (id is null && known.Count == 1) id = known[0].Sub;
            var name = known.Where(k => k.Sub == id).Select(k => k.Label).FirstOrDefault();
            if (IsDisposed) return;
            if (id is null || id.Length == 0)
            {
                Note("Open a server first, then choose this again.", false);
                return;
            }
            var label = string.IsNullOrWhiteSpace(name) ? id : name!;
            await Task.Run(() => Shortcuts.CreateAdmin(id, label));
            if (!IsDisposed) Note($"Shortcut added to the desktop  ·  SI Remote Admin - {label}", true);
        }
        finally
        {
            if (!shortcutButton.IsDisposed) shortcutButton.Enabled = true;
        }
    }

    /// <summary>"/a/" plus the server and tab that are open now (e.g. "/a/#/s/office/users"), so signing in again keeps the place.</summary>
    string CurrentPlace()
    {
        try
        {
            if (OnOrigin(web.CoreWebView2?.Source) is { AbsolutePath: "/a/" } u && PlaceRe.IsMatch(u.Fragment) && !u.Fragment.Contains("//"))
                return "/a/" + u.Fragment;
        }
        catch (Exception)
        {
            // no place: the start page will do
        }
        return "/a/";
    }

    void ShowPage()
    {
        pageShown = true;
        web.Visible = true;
        web.BringToFront();
        body.Visible = false;
        footer.Visible = false;
        strip.Visible = true;
        stripText.Text = "";
        Say("");
        try { web.Focus(); }
        catch (Exception) { /* the keyboard goes to the page when it is clicked */ }
    }

    /// <summary>Stops the page (nothing keeps polling behind a native screen).</summary>
    void StopPage()
    {
        pageShown = false;
        ticketPending = false;
        sessionTimer.Stop();
        if (!webReady) return;
        blankWanted = true;
        try { web.CoreWebView2?.Navigate("about:blank"); }
        catch (Exception e)
        {
            blankWanted = false;
            Log.Write($"the admin page could not be stopped: {e.GetType().Name}");
        }
    }

    /// <summary>The address as a Uri when it is on the admin page's site (https, same host and port); otherwise null.</summary>
    Uri? OnOrigin(string? uri)
    {
        var o = origin;
        if (o is null || string.IsNullOrEmpty(uri) || !Uri.TryCreate(uri, UriKind.Absolute, out var u)) return null;
        return u.Scheme == Uri.UriSchemeHttps && string.Equals(u.Host, o.Host, StringComparison.OrdinalIgnoreCase) && u.Port == o.Port ? u : null;
    }

    /// <summary>True for SI Remote's admin pages (/a and below on the ticket's site).</summary>
    bool IsAdminPage(string? uri) =>
        OnOrigin(uri) is { } u && (u.AbsolutePath == "/a" || u.AbsolutePath.StartsWith("/a/", StringComparison.Ordinal));

    void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        var uri = e.Uri;
        if (uri == "about:blank")
        {
            // Only when this window stops the page; not, for example, the mouse's Back button going to that blank page.
            if (!blankWanted) e.Cancel = true;
            blankWanted = false;
            return;
        }
        if (!IsAdminPage(uri))
        {
            e.Cancel = true;
            Log.Write("the admin window stayed on its page (a link to somewhere else was not opened)");
            return;
        }
        // The first navigation after a new ticket is the ticket's own (its redirect to the page keeps the same id).
        if (ticketPending && ticketNavigation == 0) ticketNavigation = e.NavigationId;
    }

    void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (ticketPending && ticketNavigation != 0 && e.NavigationId == ticketNavigation)
        {
            if (!e.IsSuccess && e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled)
            {
                ticketNavigation = 0; // replaced by a newer navigation: that one is watched instead
                return;
            }
            ticketPending = false;
            if (e.IsSuccess)
            {
                ShowPage();
                return;
            }
            Log.Write($"the admin page did not open ({e.WebErrorStatus})");
            StopPage();
            ShowProblem("The admin window could not be opened", "Check the internet connection, then press Try again.", true);
            return;
        }
        // The page went somewhere itself and the connection was lost: without this the window would only be blank.
        if (!e.IsSuccess && pageShown && IsConnectionLost(e.WebErrorStatus))
        {
            Log.Write($"the admin page lost its connection ({e.WebErrorStatus})");
            StopPage();
            ShowProblem("The connection to SI Remote was lost", "Check the internet connection, then press Try again.", true);
        }
    }

    /// <summary>Network failures. Not "aborted", "cancelled" or "unknown": those also end navigations that became downloads.</summary>
    static bool IsConnectionLost(CoreWebView2WebErrorStatus status) => status switch
    {
        CoreWebView2WebErrorStatus.ServerUnreachable => true,
        CoreWebView2WebErrorStatus.Timeout => true,
        CoreWebView2WebErrorStatus.ConnectionReset => true,
        CoreWebView2WebErrorStatus.Disconnected => true,
        CoreWebView2WebErrorStatus.CannotConnect => true,
        CoreWebView2WebErrorStatus.HostNameNotResolved => true,
        _ => false,
    };

    void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true; // never another window
    }

    void OnPermission(object? sender, CoreWebView2PermissionRequestedEventArgs e)
    {
        e.State = CoreWebView2PermissionState.Deny; // the admin page needs no camera, location, notifications or the like
    }

    /// <summary>Messages from the page: {type:"signout"} (the header's Sign out) and {type:"expired"} (its sign-in ended).</summary>
    void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!IsAdminPage(e.Source)) return;
        string kind, helpUrl = "", helpName = "";
        try
        {
            var json = e.WebMessageAsJson;
            if (string.IsNullOrEmpty(json) || json.Length > 4096) return;
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            kind = root.ValueKind == JsonValueKind.String ? root.GetString() ?? "" : Jx.Str(root, "type");
            if (kind == "help") { helpUrl = Jx.Str(root, "url"); helpName = Jx.Str(root, "name"); }   // 4.7: Remote help on the help server
        }
        catch (Exception)
        {
            return; // not one of the page's messages
        }
        if (kind == "signout") BeginInvoke(new Action(() => { _ = SignOutAsync(); }));
        else if (kind == "expired") BeginInvoke(new Action(() => { _ = RenewAsync(); }));
        else if (kind == "help") BeginInvoke(new Action(() => HelpForm.Open(this, helpUrl, helpName)));   // 4.7
    }

    /// <summary>The page's Sign out: the same as Sign out in 1.5 (this PC leaves the device list), then the window closes.</summary>
    async Task SignOutAsync()
    {
        var a = api;
        if (a is null || signingOut || IsDisposed) return;
        signingOut = true;
        try
        {
            if (MessageBox.Show(this, "Sign out on this PC?\n\nThis PC is removed from your device list. To use the Admin option here again you need a new pairing code.",
                    Title, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            try
            {
                await a.LogoutAsync();
            }
            catch (AdminApiException e) when (e.Status == 401)
            {
                // already signed out on the service
            }
            catch (Exception e)
            {
                var first = e.Message.Split('\n')[0];
                if (IsDisposed) return;
                if (MessageBox.Show(this, $"The service could not be reached ({first}).\n\nSign out on this PC anyway? It stays in the device list until someone removes it there.",
                        Title, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            }
            AdminStore.Clear();
            api = null;
            Log.Write("signed out on this PC");
            if (IsDisposed) return;
            try { web.CoreWebView2?.CookieManager.DeleteAllCookies(); }
            catch (Exception) { /* the sign-in behind the cookie has ended on the service anyway */ }
            StopPage();
            Close();
        }
        finally
        {
            signingOut = false;
        }
    }

    /// <summary>alert / confirm from the page as plain message boxes titled "SI Remote · Admin" (Edge's own name the address).</summary>
    void OnScriptDialog(object? sender, CoreWebView2ScriptDialogOpeningEventArgs e)
    {
        var deferral = e.GetDeferral();
        BeginInvoke(new Action(() =>
        {
            try
            {
                switch (e.Kind)
                {
                    case CoreWebView2ScriptDialogKind.Alert:
                        MessageBox.Show(this, e.Message, Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                        e.Accept();
                        break;
                    case CoreWebView2ScriptDialogKind.Confirm:
                        if (MessageBox.Show(this, e.Message, Title, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK) e.Accept();
                        break;
                    case CoreWebView2ScriptDialogKind.Beforeunload:
                        e.Accept(); // only this window navigates the page away (a new sign-in)
                        break;
                    default:
                        break; // prompt(): not used by the admin page; answered with Cancel
                }
            }
            catch (Exception ex)
            {
                Log.Write($"admin window dialog: {ex.GetType().Name}");
            }
            finally
            {
                deferral.Complete();
            }
        }));
    }

    void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        var kind = e.ProcessFailedKind;
        if (kind != CoreWebView2ProcessFailedKind.BrowserProcessExited && kind != CoreWebView2ProcessFailedKind.RenderProcessExited) return;
        Log.Write($"the admin page stopped ({kind})");
        var browserGone = kind == CoreWebView2ProcessFailedKind.BrowserProcessExited;
        BeginInvoke(new Action(() =>
        {
            if (IsDisposed) return;
            ticketPending = false;
            sessionTimer.Stop();
            if (browserGone)
            {
                webReady = false;
                webBroken = true;
                ShowProblem("The admin window stopped working", "Close this window and open Admin again.", false);
            }
            else
            {
                ShowProblem("The admin page stopped", "Press Try again to open it again.", true);
            }
        }));
    }

    // ───────────── downloads (the page's CSV exports) ─────────────

    /// <summary>Only the page's CSV files are saved, straight into the Downloads folder; nothing else is downloaded.</summary>
    void OnDownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e)
    {
        e.Handled = true; // never Edge's own download bar
        var operation = e.DownloadOperation;
        var name = "";
        try { name = Path.GetFileName(e.ResultFilePath ?? "") ?? ""; }
        catch (Exception) { name = ""; }
        if (!IsDownloadSource(operation.Uri) || !IsCsvName(name))
        {
            e.Cancel = true;
            Log.Write("a download that is not one of the page's CSV files was not saved");
            Note("Only CSV files can be saved from this window.", false);
            return;
        }
        var target = FreePath(DownloadsFolder(), name);
        if (target is null)
        {
            e.Cancel = true;
            Note("The file could not be saved.", false);
            return;
        }
        savingTo.Add(target);
        e.ResultFilePath = target;
        var shown = Path.GetFileName(target);
        operation.StateChanged += (_, _) =>
        {
            try
            {
                if (operation.State == CoreWebView2DownloadState.Completed)
                {
                    savingTo.Remove(target);
                    if (!IsDisposed) Note($"Saved to Downloads  ·  {shown}", true);
                }
                else if (operation.State == CoreWebView2DownloadState.Interrupted)
                {
                    savingTo.Remove(target);
                    Log.Write($"a download stopped ({operation.InterruptReason})");
                    if (!IsDisposed) Note("The file could not be saved.", false);
                }
            }
            catch (Exception ex)
            {
                Log.Write($"download: {ex.GetType().Name}");
            }
        };
    }

    /// <summary>The page's own files: its site, a file the page made itself (blob: of its site), or data it made (data:).</summary>
    bool IsDownloadSource(string? uri)
    {
        if (string.IsNullOrEmpty(uri)) return false;
        if (uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return true;
        if (uri.StartsWith("blob:", StringComparison.OrdinalIgnoreCase)) uri = uri[5..];
        return OnOrigin(uri) is not null;
    }

    static bool IsCsvName(string name) =>
        name.Length is > 4 and <= 150
        && name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)
        && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
        && !name.StartsWith('.');

    /// <summary>The name itself, or "name (1).csv", "name (2).csv"… when it is taken. Null when nothing is free.</summary>
    string? FreePath(string folder, string name)
    {
        try { Directory.CreateDirectory(folder); }
        catch (Exception e) { Log.Write($"the Downloads folder could not be made: {e.Message}"); return null; }
        var stem = Path.GetFileNameWithoutExtension(name);
        var extension = Path.GetExtension(name);
        for (var i = 0; i < 1000; i++)
        {
            var candidate = Path.Combine(folder, i == 0 ? name : $"{stem} ({i}){extension}");
            if (!File.Exists(candidate) && !savingTo.Contains(candidate)) return candidate;
        }
        return null;
    }

    /// <summary>The person's Downloads folder (where Windows has it, also when it was moved).</summary>
    static string DownloadsFolder()
    {
        try
        {
            var id = DownloadsFolderId;
            var hr = SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out var p);
            if (p != IntPtr.Zero)
            {
                try
                {
                    var path = hr == 0 ? Marshal.PtrToStringUni(p) : null;
                    if (!string.IsNullOrEmpty(path)) return path;
                }
                finally
                {
                    Marshal.FreeCoTaskMem(p);
                }
            }
        }
        catch (Exception e)
        {
            Log.Write($"the Downloads folder was not found ({e.GetType().Name})");
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    /// <summary>A small note at the bottom left of the window for 5 seconds ("Saved to Downloads").</summary>
    void Note(string text, bool ok)
    {
        noteText.Text = text;
        noteText.ForeColor = ok ? Theme.OkDark : Theme.Bad;
        var size = TextRenderer.MeasureText(text, noteText.Font);
        note.Size = new Size(size.Width + 30, size.Height + 18);
        note.Location = new Point(16, ClientSize.Height - note.Height - 16 - (strip.Visible ? strip.Height : 0));
        note.Visible = true;
        note.BringToFront();
        noteTimer.Stop();
        noteTimer.Start();
    }
}

/// <summary>
/// 2.5: the pairing code as eight large boxes in two groups of four (XXXX-XXXX: the service makes 8 characters from
/// <see cref="Alphabet"/>, which has no I, O, 0 or 1). Typing fills the next box, Backspace goes back, Left/Right move, Ctrl+V,
/// Shift+Insert or the right-click menu paste a whole code (a dash or spaces in it are ignored), typing into a full code starts over.
/// Keys that can never be in a code are refused and reported with <see cref="Rejected"/>, so the screen can show a hint.
/// Enter is left to the form (its AcceptButton is the Pair button).
/// </summary>
internal sealed class PairCodeBoxes : Control
{
    public const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    public const int Length = 8;
    const int BoxW = 40, BoxH = 50, Gap = 6, Dash = 22;

    readonly Font font = Theme.Mono(20);
    string code = "";
    int caret;      // where the next character goes: 0..Length (never past the end of the code)
    bool error;

    public event EventHandler? ValueChanged;
    /// <summary>A letter or digit was typed that no code contains (I, O, 0, 1).</summary>
    public event EventHandler? Rejected;

    public PairCodeBoxes()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.Selectable, true);
        BackColor = Color.White;
        TabStop = true;
        Cursor = Cursors.IBeam;
        Size = new Size(BoxX(Length - 1) + BoxW, BoxH);
        AccessibleName = "Pairing code";
        AccessibleRole = AccessibleRole.Text;
        var menu = new ContextMenuStrip();
        menu.Items.Add("Paste", null, (_, _) => Paste());
        menu.Items.Add("Clear", null, (_, _) => Clear());
        ContextMenuStrip = menu;
    }

    /// <summary>The characters typed so far, upper case, without the dash.</summary>
    public string Value => code;
    public bool Complete => code.Length == Length;

    /// <summary>True draws every box with a red border (the code was refused); typing clears it through the owner.</summary>
    public bool Error
    {
        get => error;
        set { error = value; Invalidate(); }
    }

    public void Clear()
    {
        if (code.Length == 0 && caret == 0) return;
        code = "";
        caret = 0;
        Changed();
    }

    /// <summary>Takes a code from the clipboard: a whole code replaces everything, a part of one is typed in at the caret.</summary>
    public void Paste()
    {
        string text;
        try { text = Clipboard.ContainsText() ? Clipboard.GetText() : ""; }
        catch (Exception) { return; }
        var clean = new string(text.ToUpperInvariant().Where(c => Alphabet.Contains(c)).ToArray());
        if (clean.Length == 0) return;
        if (clean.Length >= Length)
        {
            code = clean[..Length];
            caret = Length;
        }
        else
        {
            foreach (var c in clean) Put(c, false);
        }
        Changed();
    }

    static int BoxX(int i) => i * (BoxW + Gap) + (i >= Length / 2 ? Dash - Gap : 0);

    void Put(char c, bool notify = true)
    {
        if (caret >= Length)
        {
            // a full code and more typing: the person is entering a new code
            code = "";
            caret = 0;
        }
        code = caret < code.Length ? code[..caret] + c + code[(caret + 1)..] : code + c;
        caret++;
        if (notify) Changed();
    }

    void Changed()
    {
        Invalidate();
        ValueChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override bool IsInputKey(Keys keyData) => (keyData & Keys.KeyCode) switch
    {
        Keys.Left or Keys.Right or Keys.Back or Keys.Delete or Keys.Home or Keys.End => true,
        _ => base.IsInputKey(keyData),
    };

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var handled = true;
        switch (e.KeyCode)
        {
            case Keys.Back:
                if (caret > 0)
                {
                    caret--;
                    if (caret < code.Length) code = code.Remove(caret, 1);
                    Changed();
                }
                break;
            case Keys.Delete:
                if (caret < code.Length)
                {
                    code = code.Remove(caret, 1);
                    Changed();
                }
                break;
            case Keys.Left:
                caret = Math.Max(0, caret - 1);
                Invalidate();
                break;
            case Keys.Right:
                caret = Math.Min(code.Length, caret + 1);
                Invalidate();
                break;
            case Keys.Home:
                caret = 0;
                Invalidate();
                break;
            case Keys.End:
                caret = code.Length;
                Invalidate();
                break;
            case Keys.V when e.Control:
            case Keys.Insert when e.Shift:
                Paste();
                break;
            default:
                handled = false;
                break;
        }
        if (handled) e.Handled = e.SuppressKeyPress = true;
        base.OnKeyDown(e);
    }

    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        if (!Enabled || char.IsControl(e.KeyChar))
        {
            base.OnKeyPress(e);
            return;
        }
        e.Handled = true;
        var c = char.ToUpperInvariant(e.KeyChar);
        if (Alphabet.Contains(c)) Put(c);
        else if (char.IsLetterOrDigit(c)) Rejected?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.Button != MouseButtons.Left) return;
        // the box under the mouse becomes the caret's box; past the end of the code the caret goes to the end
        var hit = Length;
        for (var i = 0; i < Length; i++)
        {
            if (e.X < BoxX(i) + BoxW + Gap / 2) { hit = i; break; }
        }
        caret = Math.Min(hit, code.Length);
        Invalidate();
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var active = Focused && Enabled ? Math.Min(caret, Length - 1) : -1;
        for (var i = 0; i < Length; i++)
        {
            var filled = i < code.Length;
            var isActive = i == active;
            var border = !Enabled ? Theme.Line : error ? Theme.Bad : isActive ? Theme.Accent : filled ? Theme.Muted : Theme.ControlLine;
            var width = isActive || error ? 2f : 1f;
            var r = new RectangleF(BoxX(i) + width / 2f, width / 2f, BoxW - width, BoxH - width);
            using (var path = Theme.RoundRect(r, 6f))
            {
                using (var fill = new SolidBrush(Enabled ? Color.White : Theme.Hover)) g.FillPath(fill, path);
                using var pen = new Pen(border, width);
                g.DrawPath(pen, path);
            }
            var box = new Rectangle(BoxX(i), 0, BoxW, BoxH);
            if (filled)
            {
                TextRenderer.DrawText(g, code[i].ToString(), font, box, Enabled ? Theme.Ink : Theme.Muted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            }
            else if (isActive)
            {
                // a caret in the empty box that takes the next character
                using var caretPen = new Pen(Theme.Accent, 2f);
                var cx = box.Left + BoxW / 2f;
                g.DrawLine(caretPen, cx, 13, cx, BoxH - 13);
            }
        }
        // the dash between the two groups
        var left = BoxX(Length / 2 - 1) + BoxW;
        var right = BoxX(Length / 2);
        var mid = (left + right) / 2f;
        using (var dashPen = new Pen(Theme.ControlLine, 2f))
            g.DrawLine(dashPen, mid - 6, BoxH / 2f, mid + 6, BoxH / 2f);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            font.Dispose();
            ContextMenuStrip?.Dispose();
        }
        base.Dispose(disposing);
    }
}
