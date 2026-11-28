using System.Drawing.Drawing2D;
using System.Net;
using System.ServiceProcess;

namespace SIRemote;

/// <summary>Horizontal three-step indicator at the top of the client window.</summary>
internal sealed class StepBar : Control
{
    readonly string[] steps = { "Connection key", "Install", "Ready" };
    readonly Font regular = Theme.F(9);
    readonly Font bold = Theme.F(9, FontStyle.Bold);
    int current;

    public StepBar()
    {
        Dock = DockStyle.Top;
        Height = 44;
        BackColor = Theme.Ground;
        DoubleBuffered = true;
    }

    public int Current { get => current; set { current = value; Invalidate(); } }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var widths = steps.Select((s, i) => TextRenderer.MeasureText(s, i == current ? bold : regular).Width + 14).ToArray();
        const int gap = 48;
        var total = widths.Sum() + gap * (steps.Length - 1);
        var x = (Width - total) / 2;
        const int y = 22;
        for (var i = 0; i < steps.Length; i++)
        {
            var color = i < current ? Theme.Ok : i == current ? Theme.Accent : Theme.Muted;
            var dot = new Rectangle(x, y - 4, 8, 8);
            if (i <= current) { using var b = new SolidBrush(color); g.FillEllipse(b, dot); }
            else { using var p = new Pen(Theme.Pending); g.DrawEllipse(p, dot); }
            TextRenderer.DrawText(g, steps[i], i == current ? bold : regular, new Point(x + 14, y - 9), color);
            x += widths[i];
            if (i < steps.Length - 1)
            {
                using var p = new Pen(i < current ? Theme.Ok : Color.FromArgb(0xC9, 0xC9, 0xC5));
                g.DrawLine(p, x + 6, y, x + gap - 6, y);
                x += gap;
            }
        }
    }
}

/// <summary>
/// The hidden PC identity: shows "••••-••••" and a Show link. Show reveals the ID for 15 seconds, then it hides again by itself.
/// The ID is read only when it is asked for and is dropped from memory again when it is hidden; it is never written to a log.
/// </summary>
internal sealed class IdReveal : FlowLayoutPanel
{
    const string Hidden = "••••-••••";
    readonly Label text = new() { Text = Hidden, AutoSize = true, Font = Theme.Mono(10), ForeColor = Theme.Ink, Margin = new Padding(0, 6, 12, 6) };
    readonly LinkLabel link = new() { Text = "Show", AutoSize = true, Font = Theme.F(10), Margin = new Padding(0, 6, 0, 6), LinkBehavior = LinkBehavior.HoverUnderline };
    readonly System.Windows.Forms.Timer timer = new() { Interval = 15_000 };
    bool shown;

    public IdReveal()
    {
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        WrapContents = false;
        FlowDirection = FlowDirection.LeftToRight;
        Margin = new Padding(0);
        BackColor = Color.White;
        link.LinkColor = Theme.Accent;
        link.ActiveLinkColor = Theme.AccentDark;
        Controls.Add(text);
        Controls.Add(link);
        link.LinkClicked += (_, _) => { if (shown) Conceal(); else Reveal(); };
        timer.Tick += (_, _) => Conceal();
    }

    void Reveal()
    {
        string id;
        try
        {
            var shortId = HardwareId.Collect().ShortId;
            id = shortId.Length > 0 ? shortId : "not available";
        }
        catch (Exception) { id = "not available"; }
        shown = true;
        text.Text = id;
        link.Text = "Hide";
        timer.Stop();
        timer.Start();
    }

    void Conceal()
    {
        timer.Stop();
        shown = false;
        text.Text = Hidden;
        link.Text = "Show";
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) timer.Dispose();
        base.Dispose(disposing);
    }
}

internal sealed class SetupForm : Form
{
    const int W = 480;
    const string DefaultHotkey = "Ctrl+Alt+Q";
    readonly StepBar stepper = new();
    readonly Panel body = new() { Dock = DockStyle.Fill, BackColor = Theme.Ground, Padding = new Padding(140, 18, 0, 8) };
    readonly FlowLayoutPanel bar;
    ClientKey? key;
    // A removal is running. The window cannot be closed meanwhile (also not with Alt+F4): a program that stops half way leaves the PC half removed.
    bool removing;
    // The key screen was opened from "Add another server": Cancel goes back to the overview, and the PC is not removed when it fails.
    bool adding;

    /// <summary>True when this window removed SI Remote from the PC.</summary>
    public bool Removed { get; private set; }

    /// <param name="removeOnly">Opens on the Uninstall screen only (UserSetup.exe --uninstall), not on set up / update.</param>
    public SetupForm(bool removeOnly = false)
    {
        Log.FilePath = Path.Combine(ClientConfig.DataDir, "client-setup.log");
        Text = $"SI Remote {AppInfo.Version}";
        ClientSize = new Size(760, 630);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Theme.Ground;
        Font = Theme.F(10);
        var footer = Theme.Footer(out bar);
        Controls.Add(body);
        Controls.Add(stepper);
        Controls.Add(footer);
        Controls.Add(new BrandBand("PC Setup"));
        FormClosing += (_, e) =>
        {
            if (removing && e.CloseReason == CloseReason.UserClosing) e.Cancel = true;
        };
        Shown += (_, _) =>
        {
            if (removeOnly) ShowRemove();
            else if (ClientConfig.Load() is { } cfg) ShowInstalled(cfg);
            else ShowKey();
        };
    }

    // ───────────── helpers ─────────────

    /// <summary>The hotkey the administrator set for this PC ("Ctrl+Alt+Q" form); the default when none is known yet.</summary>
    static string HotkeyNow()
    {
        try
        {
            var t = ClientConfig.HotkeyText;
            return string.IsNullOrWhiteSpace(t) ? DefaultHotkey : t.Trim();
        }
        catch (Exception) { return DefaultHotkey; }
    }

    /// <summary>"Ctrl+Alt+Q" shown as "Ctrl + Alt + Q".</summary>
    static string Spaced(string hotkey) => hotkey.Replace("+", " + ");

    static Label Val(string text, bool mono = false, Color? color = null) => new()
    {
        Text = text, Font = mono ? Theme.Mono(10) : Theme.F(10), ForeColor = color ?? Theme.Ink, AutoSize = true,
        MaximumSize = new Size(W - 220, 0), Margin = new Padding(0, 6, 0, 6),
    };

    /// <summary>A white card with label / value rows like <see cref="Theme.Grid"/>, but the values are controls (so a value can hold a Show link).</summary>
    static Panel InfoGrid(params (string Key, Control Value)[] rows)
    {
        var t = new TableLayoutPanel
        {
            ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Color.White,
            MinimumSize = new Size(W - 2, 0), MaximumSize = new Size(W - 2, 0), Padding = new Padding(14, 6, 14, 6),
        };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var (k, v) in rows)
        {
            t.Controls.Add(new Label { Text = k, Font = Theme.F(10), ForeColor = Theme.Muted, AutoSize = true, Margin = new Padding(0, 6, 0, 6) });
            t.Controls.Add(v);
        }
        return Theme.Card(t, W, Theme.Line);
    }

    static string ConnectionText(string linkMode) => linkMode == "local" ? "Managed only (no server)" : linkMode == "direct" ? "Direct" : "Private tunnel";

    /// <summary>Opens a shortcut-creating step that must never stop an install: a PC without a desktop shortcut still works.</summary>
    static void SyncShortcuts()
    {
        Shortcuts.CreateUser(null, null);
        foreach (var s in ClientConfig.Servers) Shortcuts.CreateUser(s.Id, s.Name);
    }

    // ───────────── 1. Paste key ─────────────

    void ShowKey()
    {
        adding = ClientConfig.Load() is not null;
        stepper.Visible = true;
        stepper.Current = 0;
        key = null;
        var st = Screens.Replace(body);
        st.Controls.Add(Theme.H1(adding ? "Add another server" : "Paste your connection key"));
        st.Controls.Add(Theme.P(adding
            ? "Paste the key for the other server. This PC then connects to both; you choose the server when you sign in."
            : "Your IT team sent you a key. Paste it below and SI Remote sets everything up.", W));

        var head = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, MinimumSize = new Size(W, 0), MaximumSize = new Size(W, 0), Margin = new Padding(0) };
        head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        head.Controls.Add(Screens.FieldLabel("Connection key"), 0, 0);
        var paste = Theme.Secondary("Paste");
        paste.MinimumSize = new Size(70, 28);
        paste.Margin = new Padding(0, 0, 0, 4);
        head.Controls.Add(paste, 1, 0);
        st.Controls.Add(head);

        var box = new TextBox
        {
            Multiline = true, Width = W, Height = 84, Font = Theme.Mono(9.5f), WordWrap = true,
            Margin = new Padding(0, 0, 0, 6), AcceptsReturn = false,
        };
        st.Controls.Add(box);
        var error = Theme.P("This key can't be read. Copy it again from the email, all of it.", W, Theme.Bad, 9);
        error.Visible = false;
        st.Controls.Add(error);
        var holder = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        st.Controls.Add(holder);

        var setup = Theme.Primary(adding ? "Add server" : "Set up");
        setup.Enabled = false;

        void Check()
        {
            holder.Controls.Clear();
            key = null;
            setup.Enabled = false;
            error.Visible = false;
            var text = box.Text.Trim();
            if (text.Length == 0) return;
            try
            {
                key = KeyCrypto.Decrypt(text);
                holder.Controls.Add(new Label
                {
                    Text = "✔  Key is valid", AutoSize = true, Font = Theme.F(9.5f, FontStyle.Bold), ForeColor = Theme.OkDark,
                    Margin = new Padding(0, 6, 0, 6),
                });
                // the PC's ID is not shown here: it is hidden until the person asks for it
                holder.Controls.Add(Theme.Grid(W,
                    ("Server", key.n, false),
                    ("Connection", key.m == "direct" ? "Direct" : "Private tunnel", false),
                    ("Hotkey", Spaced(HotkeyNow()) + "  ·  set by your administrator", false)));
                setup.Enabled = true;
            }
            catch (Exception)
            {
                error.Visible = true;
            }
        }

        box.TextChanged += (_, _) => Check();
        paste.Click += (_, _) => { if (Clipboard.ContainsText()) box.Text = Clipboard.GetText().Trim(); };

        Screens.SetButtons(bar,
            (setup, async _ => await InstallAsync()),
            (Theme.Secondary("Cancel"), _ =>
            {
                if (adding && ClientConfig.Load() is { } cfg) ShowInstalled(cfg);
                else Close();
            }));
        box.Focus();
    }

    // ───────────── 2. Install (or add a server) ─────────────

    async Task InstallAsync()
    {
        var k = key!;
        var add = adding;
        stepper.Current = 1;
        var st = Screens.Replace(body);
        st.Controls.Add(Theme.H1(add ? "Adding the server" : "Setting things up"));
        st.Controls.Add(Theme.P("Key decrypted. This takes under a minute.", W));
        var progress = new ProgressBar { Width = W, Height = 8, Maximum = 4, Value = 1, Style = ProgressBarStyle.Continuous, Margin = new Padding(0, 0, 0, 14) };
        st.Controls.Add(progress);

        var rowW = W - 30;
        var list = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Padding = new Padding(14, 2, 14, 2) };
        var r0 = new CheckRow($"Connection key read · {k.n}", null, rowW);
        var r1 = new CheckRow(add ? "Registering this PC with the server" : "Installing secure connector", null, rowW);
        var r2 = new CheckRow(add ? "Restarting the connector" : "Starting it automatically with Windows", null, rowW);
        var r3 = new CheckRow($"Setting up the {Spaced(HotkeyNow())} hotkey", null, rowW);
        var r4 = new CheckRow("Adding the desktop shortcut", null, rowW);
        var rows = new[] { r0, r1, r2, r3, r4 };
        foreach (var row in rows) list.Controls.Add(row);
        r0.Done();
        st.Controls.Add(Theme.Card(list, W, Theme.Line));
        var cancel = Theme.Secondary("Cancel");
        cancel.Enabled = false;
        Screens.SetButtons(bar, (cancel, _ => { }));

        try
        {
            r1.Busy();
            if (k.m != "direct")   // a direct key carries no private address to look up
            {
                try { await Dns.GetHostAddressesAsync(k.h); }
                catch
                {
                    throw new InvalidOperationException("The server in this key could not be found. The key may have been revoked; ask Solution Infotech for a new one.");
                }
            }
            var before = ClientConfig.Servers.Select(x => x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var step = new Progress<int>(s =>
            {
                progress.Value = Math.Min(4, s);
                if (s >= 2) { r1.Done(); r2.Busy(); }
                if (s >= 3) { r2.Done(); r3.Busy(); }
                if (s >= 4) r3.Done();
            });
            if (add)
            {
                // the connector reports from its own thread: Progress<T> hands every report to this window's thread
                IProgress<int> sink = step;
                Action<int, string> report = (s, _) => sink.Report(s);
                await Task.Run(() => ClientInstaller.AddServer(k, report));
            }
            else
            {
                await ClientInstaller.InstallAsync(k, step);
            }
            r1.Done(); r2.Done(); r3.Done();
            progress.Value = 4;

            r4.Busy();
            string? serverId = null;
            try
            {
                await Task.Run(SyncShortcuts);
                var now = ClientConfig.Servers;
                serverId = (now.FirstOrDefault(x => x.Name == k.n) ?? now.FirstOrDefault(x => !before.Contains(x.Id)) ?? now.LastOrDefault())?.Id;
                r4.Done();
            }
            catch (Exception sx)
            {
                Log.Write($"desktop shortcuts: {sx.GetType().Name}: {sx.Message}");
                r4.Fail();
            }
            await Task.Delay(300);
            ShowReady(k.n, serverId, add);
        }
        catch (Exception ex)
        {
            Log.Write($"install failed: {ex}");
            foreach (var row in rows.Where(x => x.IsBusy)) row.Fail();
            MessageBox.Show(ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            if (!add)
            {
                try { await ClientInstaller.UninstallAsync(); } catch (Exception u) { Log.Write($"rollback: {u.Message}"); }
            }
            Screens.SetButtons(bar,
                (Theme.Primary("Try again"), _ => ShowKey()),
                (Theme.Secondary("Close"), _ =>
                {
                    if (add && ClientConfig.Load() is { } cfg) ShowInstalled(cfg);
                    else Close();
                }));
        }
    }

    // ───────────── 3. Ready ─────────────

    void ShowReady(string serverName, string? serverId, bool added)
    {
        stepper.Current = 2;
        var st = Screens.Replace(body);
        var hotkey = HotkeyNow();
        st.Controls.Add(new Label { Text = "✔", Font = new Font("Segoe UI Symbol", 26), ForeColor = Theme.Ok, AutoSize = true, Margin = new Padding(0, 4, 0, 4) });
        st.Controls.Add(Theme.H1(added ? "Server added" : "You're all set"));
        st.Controls.Add(Theme.P("To open your office server, press this anywhere in Windows:", W));
        st.Controls.Add(KeyCaps(hotkey, 16));
        st.Controls.Add(Theme.Note($"●  Connected · {serverName}\nRuns in the background and starts with Windows. " +
            "A “SI Remote” shortcut was added to the desktop" + (serverId is null ? "." : ", and one for this server."), W, Color.White, Theme.Ink));
        var open = Theme.Primary("Open now");
        open.AutoSize = false;
        open.Size = new Size(W, 44);
        open.Margin = new Padding(0);
        open.Click += (_, _) => Launcher.Open(serverId);
        st.Controls.Add(open);
        Screens.SetButtons(bar, (Theme.Secondary("Close"), _ => Close()));
    }

    static FlowLayoutPanel KeyCaps(string hotkey, float pt)
    {
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 16) };
        var keys = hotkey.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        for (var i = 0; i < keys.Length; i++)
        {
            var k = keys[i];
            var last = i == keys.Length - 1;
            if (i > 0) row.Controls.Add(new Label { Text = "+", AutoSize = true, Font = Theme.F(pt), ForeColor = Theme.Muted, Margin = new Padding(4, 12, 4, 0) });
            row.Controls.Add(new Label
            {
                Text = k, AutoSize = true, Font = Theme.F(pt, FontStyle.Bold), BorderStyle = BorderStyle.FixedSingle,
                BackColor = last ? Theme.InfoBg : Color.White, ForeColor = last ? Theme.AccentDark : Theme.Ink,
                Padding = new Padding(12, 8, 12, 8), Margin = new Padding(0),
            });
        }
        return row;
    }

    // ───────────── Already installed: overview, servers, update, uninstall ─────────────

    void ShowInstalled(ClientConfig cfg)
    {
        adding = false;
        stepper.Visible = false;
        var st = Screens.Replace(body);
        st.Padding = new Padding(0, 24, 0, 0);
        var installed = ClientInstaller.InstalledVersion() ?? "unknown";
        st.Controls.Add(Theme.H1("SI Remote is set up on this PC"));
        st.Controls.Add(Theme.P($"Update installs version {AppInfo.Version} and keeps this PC's servers, so no key is needed.", W));
        st.Controls.Add(InfoGrid(
            ("Status", Val(ServiceStatus())),
            ("Hotkey", Val(Spaced(HotkeyNow()) + "  ·  set by your administrator")),
            ("This PC", new IdReveal()),
            ("Installed version", Val(installed, true)),
            ("This setup program", Val(AppInfo.Version, true)),
            ("Set up on", Val(cfg.InstalledOn))));

        var servers = ClientConfig.Servers;
        st.Controls.Add(Screens.FieldLabel(servers.Count == 1 ? "Server" : "Servers"));
        st.Controls.Add(ServerList(servers));
        if (servers.Count == 1)
            st.Controls.Add(Theme.P("Use Add another server to connect this PC to a second office server too.", W, null, 9));

        st.Controls.Add(Theme.Note("Uninstalling removes the background service, the hotkey, the desktop shortcuts and all settings. You will need the connection key again to reinstall.",
            W, Theme.BadBg, Color.FromArgb(0x6B, 0x1A, 0x12)));

        Screens.SetButtons(bar,
            (Theme.Primary($"Update to {AppInfo.Version}"), async b =>
            {
                b.Enabled = false;
                b.Text = "Updating…";
                try
                {
                    await ClientInstaller.UpdateAsync();
                    try { await Task.Run(SyncShortcuts); } catch (Exception sx) { Log.Write($"desktop shortcuts: {sx.GetType().Name}"); }
                    MessageBox.Show($"SI Remote was updated to {AppInfo.Version}. Press {Spaced(HotkeyNow())} to connect.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    Close();
                }
                catch (Exception ex)
                {
                    Log.Write($"update failed: {ex}");
                    MessageBox.Show(ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                    if (!b.IsDisposed) { b.Enabled = true; b.Text = $"Update to {AppInfo.Version}"; }
                }
            }),
            (Theme.Secondary("Add another server"), _ => ShowKey()),
            (Theme.Secondary("Check my connection"), _ => { var all = ClientConfig.Servers; if (all.Count == 0) return; var pick = all.FirstOrDefault(x => x.Id == ClientConfig.LastServerId) ?? all[0]; var cfg = ClientConfig.LoadAll().FirstOrDefault(c => c.ServerId == pick.Id); if (cfg is not null) DiagWindow.Show(this, cfg); }),
            (Theme.Danger("Uninstall"), async b =>
            {
                if (MessageBox.Show("Remove SI Remote from this computer?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                await RemoveAsync(b);
            }),
            (Theme.Secondary("Close"), _ => Close()));
    }

    /// <summary>One row per server: name and connection, whether its connection is up, and Remove (not on the last server: that is Uninstall).</summary>
    Panel ServerList(IReadOnlyList<ServerEntry> servers)
    {
        var t = new TableLayoutPanel
        {
            ColumnCount = 3, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Color.White,
            MinimumSize = new Size(W - 2, 0), MaximumSize = new Size(W - 2, 0), Padding = new Padding(14, 4, 10, 4),
        };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        if (servers.Count == 0)
            t.Controls.Add(new Label { Text = "No server yet.", Font = Theme.F(10), ForeColor = Theme.Muted, AutoSize = true, Margin = new Padding(0, 8, 0, 8) }, 0, 0);
        foreach (var s in servers)
        {
            var one = new Label
            {
                Text = s.Name + "\n" + ConnectionText(s.LinkMode), Font = Theme.F(10), ForeColor = Theme.Ink, AutoSize = true,
                MaximumSize = new Size(W - 230, 0), Margin = new Padding(0, 6, 8, 6),
            };
            var up = s.LinkMode == "local" || Launcher.PortListening(s.LocalPort);   // 4.4.1: a managed-only entry has no connector to wait for
            var state = new Label
            {
                Text = up ? "● Ready" : "○ Not running", Font = Theme.F(9.5f, FontStyle.Bold), AutoSize = true,
                ForeColor = up ? Theme.OkDark : Theme.Muted, Margin = new Padding(0, 10, 12, 6),
            };
            t.Controls.Add(one);
            t.Controls.Add(state);
            var remove = Theme.DangerOutline("Remove");
            remove.MinimumSize = new Size(80, 28);
            remove.Margin = new Padding(0, 6, 0, 6);
            remove.Enabled = servers.Count > 1;
            var entry = s;
            remove.Click += async (_, _) => await RemoveServerAsync(entry);
            t.Controls.Add(remove);
        }
        return Theme.Card(t, W, Theme.Line);
    }

    async Task RemoveServerAsync(ServerEntry s)
    {
        if (MessageBox.Show($"Remove the server “{s.Name}” from this PC?\n\nThis PC stops connecting to it, and its desktop shortcut is removed. " +
                "The other servers keep working.", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        removing = true;
        try
        {
            await Task.Run(() => ClientInstaller.RemoveServer(s.Id));
            try { await Task.Run(() => Shortcuts.RemoveUser(s.Id)); } catch (Exception sx) { Log.Write($"desktop shortcuts: {sx.GetType().Name}"); }
        }
        catch (Exception ex)
        {
            Log.Write($"remove server failed: {ex}");
            MessageBox.Show(ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            removing = false;
        }
        if (!IsDisposed && ClientConfig.Load() is { } cfg) ShowInstalled(cfg);
    }

    // ───────────── Uninstall only (UserSetup.exe --uninstall) ─────────────

    /// <summary>
    /// The window UserSetup.exe --uninstall opens: what removing does, and one red Uninstall button. This screen is
    /// the question, so there is no second "are you sure" box. Nothing is removed before that button is clicked.
    /// </summary>
    void ShowRemove()
    {
        stepper.Visible = false;
        var st = Screens.Replace(body);
        st.Padding = new Padding(0, 30, 0, 0);
        if (!ClientInstaller.IsPresent())
        {
            st.Controls.Add(Theme.H1("SI Remote is not installed"));
            st.Controls.Add(Theme.P("There is nothing of SI Remote left to remove on this computer.", W));
            Screens.SetButtons(bar, (Theme.Secondary("Close"), _ => Close()));
            return;
        }

        var cfg = ClientConfig.Load();
        st.Controls.Add(Theme.H1("Uninstall SI Remote"));
        st.Controls.Add(Theme.P(cfg is null
            ? "SI Remote is only partly set up on this computer. Uninstall removes what is left of it."
            : "Uninstall removes SI Remote from this computer. It stops connecting to the office servers.", W));
        if (cfg is not null)
        {
            var names = string.Join(", ", ClientConfig.Servers.Select(x => x.Name));
            st.Controls.Add(InfoGrid(
                ("Servers", Val(names.Length > 0 ? names : cfg.Label)),
                ("Status", Val(ServiceStatus())),
                ("This PC", new IdReveal()),
                ("Installed version", Val(ClientInstaller.InstalledVersion() ?? "unknown", true)),
                ("Set up on", Val(cfg.InstalledOn))));
        }
        st.Controls.Add(Theme.Note("Uninstalling removes the background service, the hotkey, the desktop shortcuts and all settings. You will need the connection key again to reinstall.",
            W, Theme.BadBg, Color.FromArgb(0x6B, 0x1A, 0x12)));

        Screens.SetButtons(bar,
            (Theme.Danger("Uninstall"), async b => await RemoveAsync(b)),
            (Theme.Secondary("Cancel"), _ => Close()));
    }

    /// <summary>
    /// Removes SI Remote from this PC and closes the window. The button shows "Removing…" meanwhile, the other buttons of the footer are
    /// off and the window cannot be closed; they all come back if the removal failed.
    /// </summary>
    async Task RemoveAsync(Button button)
    {
        var buttons = bar.Controls.OfType<Button>().ToList();
        foreach (var x in buttons) x.Enabled = false;
        button.Text = "Removing…";
        removing = true;
        try
        {
            await ClientInstaller.UninstallAsync();
            try { await Task.Run(Shortcuts.RemoveAllUser); } catch (Exception sx) { Log.Write($"desktop shortcuts: {sx.GetType().Name}"); }
            Removed = true;
            removing = false;   // before Close(): closing the window by code counts as closing it by the person
            MessageBox.Show("SI Remote was removed from this computer.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            Close();
        }
        catch (Exception ex)
        {
            removing = false;
            Log.Write($"uninstall failed: {ex}");
            MessageBox.Show(ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            foreach (var x in buttons) if (!x.IsDisposed) x.Enabled = true;
            if (!button.IsDisposed) button.Text = "Uninstall";
        }
    }

    /// <summary>"Running", "Stopped" … or "Service missing" for the SI Remote service on this PC.</summary>
    static string ServiceStatus()
    {
        using var s = Svc.Find(ClientConfig.ServiceName);
        return s is null ? "Service missing" : s.Status == ServiceControllerStatus.Running ? "Running" : s.Status.ToString();
    }
}
