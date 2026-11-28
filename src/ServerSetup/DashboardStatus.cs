using System.Drawing.Drawing2D;
using System.Globalization;

namespace SIRemote;

/// <summary>
/// The Remote Desktop part of Server Setup's "already set up" screen (board A2): a card that says whether Remote Desktop is open
/// to the internet, closed, or closed and waiting for confirmation; an emergency-access card while that is on; and
/// "If you are locked out" with the recovery steps. The state comes from the usage monitor on this server and is read again
/// every 15 seconds while the window is on the screen. Buttons whose board text ends in "…" open the admin window on its
/// Security tab, where the same controls live; "Keep it closed", "Open it again", "End now" and "Restart the link" act at once.
/// </summary>
internal sealed class DashboardStatusView : FlowLayoutPanel
{
    const int RefreshMs = 15_000;
    const string PublicRdpRule = Monitor.Firewall.RuleName;          // the rule the usage monitor adds while the port is closed
    const string BlockedRule = Monitor.Firewall.BlockedRuleName;     // the rule that blocks single outside addresses

    static readonly Color BadLine = Color.FromArgb(0xE6, 0xB3, 0xAC);
    static readonly Color BadInk = Color.FromArgb(0x9F, 0x1C, 0x12);
    static readonly Color OkLine = Color.FromArgb(0xB3, 0xD6, 0xC0);
    static readonly Color WarnLine = Color.FromArgb(0xE8, 0xCE, 0x9A);
    static readonly Color WarnStroke = Color.FromArgb(0x8A, 0x5A, 0x00);
    static readonly Color BodyInk = Color.FromArgb(0x3F, 0x3F, 0x3C);
    static readonly Color CodeBack = Color.FromArgb(0xF3, 0xF3, 0xF1);
    static readonly Color SoftLine = Color.FromArgb(0xEF, 0xEF, 0xEC);
    static readonly Color ButtonLine = Color.FromArgb(0xC9, 0xC9, 0xC5);

    sealed record ActSpec(string Text, bool Primary, Func<Button, Task> Run);
    sealed record CardSpec(string Tone, string Glyph, string Title, string Text, ActSpec[] Acts);

    readonly Form owner;
    readonly int width;
    readonly int monitorPort;
    readonly bool monitor16;
    readonly int rdpPort;
    readonly Action<string> say;
    readonly Label? linkValue, monitorValue, ownValue;
    readonly FlowLayoutPanel cards;
    readonly List<Button> copyButtons = new();
    readonly List<(Label Title, Label? Text)> shownTexts = new();
    readonly System.Windows.Forms.Timer timer = new() { Interval = RefreshMs };
    readonly CancellationTokenSource stop = new();
    DashboardApi? api;
    bool busy, again, started;
    DateTime lastRun = DateTime.MinValue;
    string layoutKey = "";
    string lastProblem = "";

    /// <param name="owner">Server Setup's window: owner of messages, and whether it is on the screen decides the refresh.</param>
    /// <param name="width">Width of the column (490 like the other cards).</param>
    /// <param name="installedVersion">The SI Remote version installed on this server; the status needs 1.6 or newer.</param>
    /// <param name="say">Shows a short confirmation in the footer (the green message of the board).</param>
    /// <param name="linkValue">The "Link service" value of the facts card, kept up to date.</param>
    /// <param name="monitorValue">The "Usage monitor" value of the facts card, kept up to date.</param>
    /// <param name="ownValue">The "SI Remote's own use" value of the facts card.</param>
    public DashboardStatusView(Form owner, int width, int monitorPort, string? installedVersion, int rdpPort, Action<string> say,
        Label? linkValue, Label? monitorValue, Label? ownValue)
    {
        this.owner = owner;
        this.width = width;
        this.monitorPort = monitorPort;
        this.rdpPort = rdpPort;
        this.say = say;
        this.linkValue = linkValue;
        this.monitorValue = monitorValue;
        this.ownValue = ownValue;
        monitor16 = LocalDashboard.Serves16(installedVersion);
        FlowDirection = FlowDirection.TopDown;
        WrapContents = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Margin = new Padding(0);
        Padding = new Padding(0);
        BackColor = Theme.Ground;
        cards = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(0), Padding = new Padding(0), BackColor = Theme.Ground,
        };
        Controls.Add(cards);
        Controls.Add(LockedOutCard());
        timer.Tick += (_, _) => Poll(false);
    }

    /// <summary>Reads the state for the first time and starts the 15-second refresh. Call once the view is on the screen.</summary>
    public void Start()
    {
        if (started) return;
        started = true;
        ShowCards(new[] { new CardSpec("quiet", "", "Checking whether Remote Desktop is open to the internet…", "", Array.Empty<ActSpec>()) });
        owner.Activated += OwnerActivated;
        timer.Start();
        Poll(true);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            timer.Stop();
            timer.Dispose();
            owner.Activated -= OwnerActivated;
            stop.Cancel();
            api?.Dispose();
            api = null;
        }
        base.Dispose(disposing);
    }

    // Coming back from the admin window (or any other window) shows what changed there.
    void OwnerActivated(object? sender, EventArgs e)
    {
        if ((DateTime.UtcNow - lastRun).TotalSeconds >= 3) Poll(false);
    }

    bool OnScreen() => owner.Visible && owner.WindowState != FormWindowState.Minimized && Visible;

    /// <summary>Reads the state now. The timer asks with now = false and is skipped while the window is minimized or hidden.</summary>
    async void Poll(bool now)
    {
        try
        {
            if (IsDisposed) return;
            if (busy)
            {
                if (now) again = true;
                return;
            }
            if (!now && !OnScreen()) return;
            busy = true;
            try
            {
                do
                {
                    again = false;
                    await PollOnceAsync();
                }
                while (again && !IsDisposed);
            }
            finally
            {
                busy = false;
                lastRun = DateTime.UtcNow;
            }
        }
        catch (Exception e)
        {
            if (!IsDisposed) Log.Write($"Remote Desktop status: {SafeText.Clean(e.Message)}");
        }
    }

    async Task PollOnceAsync()
    {
        var (link, monitor, running) = await Task.Run(() =>
            (LinkInstaller.StateText(), MainForm.ServiceState(MonitorInstaller.ServiceName), MonitorInstaller.IsRunning()));
        if (IsDisposed) return;
        SetValue(linkValue, link);
        SetValue(monitorValue, monitor);
        if (!running)
        {
            SetValue(ownValue, "—");
            Problem("not-running", "Usage monitor is not running",
                $"Start the “SI Remote Usage Monitor” service, or click Update to {AppInfo.Version}.");
            return;
        }
        if (!monitor16)
        {
            SetValue(ownValue, "—");
            Problem("old", "Remote Desktop status is not shown yet",
                $"This server runs an older version of SI Remote. Click Update to {AppInfo.Version} to see here whether Remote Desktop is open to the internet.");
            return;
        }

        api ??= new DashboardApi(monitorPort);
        DashboardApi.SecurityInfo s;
        try { s = await api.SecurityAsync(stop.Token); }
        catch (Exception e) when (!stop.IsCancellationRequested)
        {
            if (IsDisposed) return;
            if (lastProblem != "no-answer") Log.Write($"Remote Desktop status: the usage monitor did not answer ({SafeText.Clean(e.Message)})");
            Problem("no-answer", "The usage monitor did not answer", "It may still be starting. SI Remote asks again every 15 seconds.");
            return;
        }
        if (IsDisposed) return;
        if (s.State.Length == 0)
        {
            Problem("unknown", "The usage monitor did not say whether Remote Desktop is open", "SI Remote asks again every 15 seconds.");
            return;
        }
        lastProblem = "";
        ShowSecurity(s);

        try
        {
            var own = await api.OwnUseAsync(stop.Token);
            if (!IsDisposed) SetValue(ownValue, own is null ? "Not measured yet" : OwnText(own));
        }
        catch (Exception) when (!stop.IsCancellationRequested)
        {
            if (!IsDisposed) SetValue(ownValue, "—");
        }
    }

    void Problem(string kind, string title, string text)
    {
        if (kind != lastProblem && kind != "no-answer") Log.Write($"Remote Desktop status: {title}");
        lastProblem = kind;
        ShowCards(new[] { new CardSpec("info", "info", title, text, Array.Empty<ActSpec>()) });
    }

    void ShowSecurity(DashboardApi.SecurityInfo s)
    {
        var port = s.RdpPort is > 0 and < 65536 ? s.RdpPort : rdpPort;
        var list = new List<CardSpec>();
        switch (s.State)
        {
            case "open":
                list.Add(new CardSpec("bad", "alert", "Remote Desktop is open to the internet", OpenText(port, s.Failed24h),
                    new[] { new ActSpec("Close it…", true, _ => OpenSecurity()) }));
                break;
            case "closed":
                list.Add(new CardSpec("ok", "check", "Remote Desktop is closed to the internet",
                    "Only SI Remote can reach this server. Direct connections are refused before they can try a password. SI Remote re-checks the rule every 10 minutes.",
                    new[] { new ActSpec("Open it again…", false, _ => OpenSecurity()) }));
                break;
            case "pending":
                list.Add(new CardSpec("warn", "clock", "Remote Desktop is closed. Confirm that you can still connect.", PendingText(s.PendingUntil),
                    new[]
                    {
                        new ActSpec("Keep it closed", true, _ => ChangeAsync(new { action = "keep" }, "Remote Desktop stays closed. Only SI Remote can reach this server.")),
                        new ActSpec("Open it again", false, _ => ChangeAsync(new { action = "reopen" }, "Remote Desktop is open to the internet again.")),
                    }));
                break;
            default: // allowlist
                list.Add(new CardSpec("warn", "alert", "Remote Desktop is open only to allowed addresses", AllowText(port, s.AllowFrom),
                    new[] { new ActSpec("Close it…", true, _ => OpenSecurity()) }));
                break;
        }
        if (s.EmergencyOn)
        {
            list.Add(new CardSpec("warn", "buoy", EmergencyTitle(s.EmergencyUntil), EmergencyText(s.EmergencyAddress),
                new[] { new ActSpec("End now", false, _ => ChangeAsync(new { action = "emergency", @on = false }, "Emergency access ended.")) }));
        }
        ShowCards(list);
    }

    // ───────── texts (board A2; numbers and times from the monitor) ─────────

    static string OpenText(int port, int failed)
    {
        var first = $"Port {port} accepts connections from anywhere, around SI Remote.";
        return failed switch
        {
            < 0 => first,
            0 => first + " No failed sign-ins from outside in the last 24 hours.",
            1 => first + " 1 failed sign-in from outside in the last 24 hours.",
            _ => first + $" {failed.ToString("N0", CultureInfo.InvariantCulture)} failed sign-ins from outside in the last 24 hours.",
        };
    }

    static string PendingText(DateTime? until) =>
        "Connect through SI Remote from a PC, then choose Keep it closed. " +
        (until is DateTime t
            ? $"If you do nothing, SI Remote opens the port again at {Clock(t)}."
            : "If you do nothing, SI Remote opens the port again within 5 minutes.");

    static string AllowText(int port, IReadOnlyList<string> allow)
    {
        if (allow.Count == 0) return $"Port {port} accepts direct connections only from the allowed addresses.";
        var shown = string.Join(", ", allow.Take(5));
        if (allow.Count > 5) shown += $" and {allow.Count - 5} more";
        return $"Port {port} accepts direct connections only from {shown}. Everyone else is refused before they can try a password.";
    }

    static string EmergencyTitle(DateTime? until) =>
        until is DateTime t ? $"Emergency access is open until {Clock(t)}" : "Emergency access is open";

    static string EmergencyText(string address) =>
        (address.Length > 0 && address != "any" ? $"Only {address} can connect." : "Anyone on the internet can try to sign in.") + " It closes by itself.";

    /// <summary>"06:37 pm", the way the board writes times.</summary>
    static string Clock(DateTime t) => t.ToString("hh:mm tt", CultureInfo.InvariantCulture).ToLowerInvariant();

    static string OwnText(DashboardApi.OwnUse own) =>
        $"{own.Cpu.ToString("0.0", CultureInfo.InvariantCulture)}% of one core  ·  {own.MemMb.ToString("0", CultureInfo.InvariantCulture)} MB";

    static void SetValue(Label? label, string text)
    {
        if (label is { IsDisposed: false } && label.Text != text) label.Text = text;
    }

    // ───────── actions ─────────

    // 2.8: the server program is a connector only; the Security page is in the admin programs
    Task OpenSecurity()
    {
        MessageBox.Show(owner, "Open SI Remote Admin (or SI Remote Local Admin), choose this server and open Security to close the Remote Desktop port or change its protection.",
            "SI Remote", MessageBoxButtons.OK, MessageBoxIcon.Information);
        return Task.CompletedTask;
    }

    async Task ChangeAsync(object change, string done)
    {
        api ??= new DashboardApi(monitorPort);
        var r = await api.SecurityChangeAsync(change, stop.Token);
        if (IsDisposed) return;
        if (r.Ok) say(done);
        else MessageBox.Show(owner, r.Message, owner.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        Poll(true);
    }

    async Task RestartLinkAsync(Button button)
    {
        var text = button.Text;
        button.Text = "Restarting…";
        try { await Task.Run(() => LinkInstaller.RestartAsync()); }
        finally { if (!button.IsDisposed) button.Text = text; }
        if (IsDisposed) return;
        say("Link restarted. PCs reconnect within a minute.");
        Poll(true);
    }

    void Copy(Button button, string text)
    {
        try { Clipboard.SetText(text.Replace("\n", "\r\n")); }
        catch (Exception e)
        {
            Log.Write($"copy failed: {e.Message}");
            return;
        }
        foreach (var b in copyButtons) if (!b.IsDisposed) b.Text = "Copy";
        button.Text = "Copied";
    }

    Button ActionButton(string text, bool primary, Func<Button, Task> run)
    {
        var b = primary ? Theme.Primary(text) : Theme.Secondary(text);
        b.Margin = new Padding(0, 0, 8, 0);
        b.Click += async (_, _) =>
        {
            if (!b.Enabled) return;
            b.Enabled = false;
            try { await run(b); }
            catch (Exception e)
            {
                if (IsDisposed) return;
                var message = SafeText.Clean(e.Message);
                Log.Write($"{text}: {message}");
                MessageBox.Show(owner, message, owner.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                if (!b.IsDisposed) b.Enabled = true;
            }
        };
        return b;
    }

    // ───────── building the cards ─────────

    /// <summary>Shows these cards. When only their texts changed, the texts are updated in place (no flicker, focus stays).</summary>
    void ShowCards(IReadOnlyList<CardSpec> list)
    {
        var key = string.Join("‖", list.Select(c => $"{c.Tone}|{c.Glyph}|{c.Text.Length > 0}|{string.Join(",", c.Acts.Select(a => a.Text))}"));
        if (key == layoutKey && shownTexts.Count == list.Count)
        {
            for (var i = 0; i < list.Count; i++)
            {
                SetValue(shownTexts[i].Title, list[i].Title);
                SetValue(shownTexts[i].Text, list[i].Text);
            }
            return;
        }
        layoutKey = key;
        shownTexts.Clear();
        cards.SuspendLayout();
        foreach (var old in cards.Controls.Cast<Control>().ToArray())
        {
            cards.Controls.Remove(old);
            old.Dispose();
        }
        foreach (var c in list) cards.Controls.Add(BuildCard(c));
        cards.ResumeLayout();
    }

    Control BuildCard(CardSpec c)
    {
        if (c.Tone == "quiet")
        {
            var quiet = new Label
            {
                Text = c.Title, AutoSize = true, MaximumSize = new Size(width, 0), Font = Theme.F(9.5f), ForeColor = Theme.Muted,
                Margin = new Padding(0, 0, 0, 14),
            };
            shownTexts.Add((quiet, null));
            return quiet;
        }
        var (back, line, ink, stroke) = c.Tone switch
        {
            "bad" => (Theme.BadBg, BadLine, BadInk, Theme.Bad),
            "ok" => (Theme.OkBg, OkLine, Theme.OkDark, Theme.OkDark),
            "warn" => (Theme.WarnBg, WarnLine, Theme.Warn, WarnStroke),
            _ => (Color.White, Theme.Line, Theme.Ink, Theme.Muted),
        };
        var textWidth = width - 2 - 32 - 50;
        var table = new TableLayoutPanel
        {
            ColumnCount = 2, RowCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(width - 2, 0), MaximumSize = new Size(width - 2, 0),
            Padding = new Padding(16, 14, 16, 14), Margin = new Padding(0),
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 50));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.Controls.Add(new DashboardGlyph(c.Glyph, stroke, back), 0, 0);

        var column = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(0), Padding = new Padding(0), BackColor = back,
        };
        var title = new Label
        {
            Text = c.Title, AutoSize = true, MaximumSize = new Size(textWidth, 0), Font = Theme.F(11, FontStyle.Bold), ForeColor = ink,
            BackColor = back, Margin = new Padding(0),
        };
        column.Controls.Add(title);
        Label? text = null;
        if (c.Text.Length > 0)
        {
            text = new Label
            {
                Text = c.Text, AutoSize = true, MaximumSize = new Size(textWidth, 0), Font = Theme.F(9.5f), ForeColor = BodyInk,
                BackColor = back, Margin = new Padding(0, 3, 0, 0),
            };
            column.Controls.Add(text);
        }
        if (c.Acts.Length > 0)
        {
            var row = new FlowLayoutPanel
            {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = new Padding(0, 10, 0, 0),
                Padding = new Padding(0), BackColor = back,
            };
            foreach (var a in c.Acts) row.Controls.Add(ActionButton(a.Text, a.Primary, a.Run));
            column.Controls.Add(row);
        }
        table.Controls.Add(column, 1, 0);
        shownTexts.Add((title, text));
        return Theme.Card(table, width, line, back);
    }

    /// <summary>"If you are locked out": restart the link, emergency access, and commands that work even when SI Remote does not.</summary>
    Control LockedOutCard()
    {
        var inner = width - 2;
        var card = Column(inner, Color.White, new Padding(0));

        var head = Column(inner, Color.White, new Padding(14, 12, 14, 8));
        AddRow(head, new Label
        {
            Text = "If you are locked out", AutoSize = true, Font = Theme.F(11, FontStyle.Bold), ForeColor = Theme.Ink, Margin = new Padding(0),
        });
        AddRow(head, new Label
        {
            Text = "Nobody can connect? Use these here on the server, for example from your provider's console.", AutoSize = true,
            MaximumSize = new Size(inner - 28, 0), Font = Theme.F(9.5f), ForeColor = Theme.Muted, Margin = new Padding(0, 2, 0, 0),
        });
        AddRow(card, head);

        var buttons = new FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Padding = new Padding(14, 4, 14, 14),
            Margin = new Padding(0), BackColor = Color.White,
        };
        buttons.Controls.Add(ActionButton("Restart the link", false, RestartLinkAsync));
        buttons.Controls.Add(ActionButton("Emergency access…", false, _ => OpenSecurity()));
        var toggle = Theme.Secondary("Hide steps");
        toggle.Margin = new Padding(0);
        buttons.Controls.Add(toggle);
        AddRow(card, buttons);

        var steps = Column(inner, Color.White, new Padding(0));
        AddRow(steps, Command("Open the door again",
            $"net stop {MonitorInstaller.ServiceName}\nnetsh advfirewall firewall delete rule name=\"{PublicRdpRule}\"\nnetsh advfirewall firewall delete rule name=\"{BlockedRule}\"",
            "Stops the usage monitor first, because it writes the rules again within 10 minutes. Then removes the SI Remote rules that block " +
            $"Remote Desktop. \"No rules match\" is fine. Start the monitor again later with: net start {MonitorInstaller.ServiceName}"));
        AddRow(steps, Command("Restart the link", $"net stop {LinkInstaller.ServiceName}\nnet start {LinkInstaller.ServiceName}",
            "Use it when PCs cannot connect through SI Remote."));
        AddRow(steps, Command("Unlock a Windows account", "net user NAME /active:yes",
            "For an account on this server. A domain account is unlocked in Active Directory Users and Computers."));
        AddRow(steps, Footnote("Run these in Command Prompt as administrator. They work even if SI Remote does not start. " +
            $"An older rule may be named \"SI Remote - block public RDP {rdpPort} TCP\" (and UDP). Delete that one too."));
        AddRow(card, steps);

        toggle.Click += (_, _) =>
        {
            steps.Visible = !steps.Visible;
            toggle.Text = steps.Visible ? "Hide steps" : "Show steps";
        };
        return Theme.Card(card, width, Theme.Line, Color.White);
    }

    /// <summary>One recovery step: title and Copy, the command in a grey box, a note.</summary>
    Control Command(string title, string command, string note)
    {
        var inner = width - 2;
        var block = new TableLayoutPanel
        {
            ColumnCount = 2, RowCount = 3, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Color.White,
            MinimumSize = new Size(inner, 0), MaximumSize = new Size(inner, 0), Padding = new Padding(14, 10, 14, 12), Margin = new Padding(0),
        };
        block.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        block.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        for (var i = 0; i < 3; i++) block.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        block.Paint += TopLine;

        block.Controls.Add(new Label
        {
            Text = title, AutoSize = true, Font = Theme.F(10, FontStyle.Bold), ForeColor = Theme.Ink, Margin = new Padding(0, 4, 0, 6),
        }, 0, 0);
        var copy = SmallButton("Copy");
        copyButtons.Add(copy);
        copy.Click += (_, _) => Copy(copy, command);
        block.Controls.Add(copy, 1, 0);

        var codeWidth = inner - 28;
        var code = Column(codeWidth - 2, CodeBack, new Padding(9, 7, 9, 7));
        AddRow(code, new Label
        {
            Text = command.Replace("\n", Environment.NewLine), AutoSize = true, MaximumSize = new Size(codeWidth - 2 - 18, 0),
            Font = Theme.Mono(9.2f), ForeColor = Theme.Ink, BackColor = CodeBack, Margin = new Padding(0),
        });
        var framed = Theme.Card(code, codeWidth, Theme.Line, CodeBack);
        framed.Margin = new Padding(0);
        block.Controls.Add(framed, 0, 1);
        block.SetColumnSpan(framed, 2);

        var noteLabel = new Label
        {
            Text = note, AutoSize = true, MaximumSize = new Size(codeWidth, 0), Font = Theme.F(9.2f), ForeColor = Theme.Muted,
            Margin = new Padding(0, 6, 0, 0),
        };
        block.Controls.Add(noteLabel, 0, 2);
        block.SetColumnSpan(noteLabel, 2);
        return block;
    }

    Control Footnote(string text)
    {
        var inner = width - 2;
        var block = Column(inner, Color.White, new Padding(14, 10, 14, 12));
        block.Paint += TopLine;
        AddRow(block, new Label
        {
            Text = text, AutoSize = true, MaximumSize = new Size(inner - 28, 0), Font = Theme.F(9.2f), ForeColor = Theme.Muted, Margin = new Padding(0),
        });
        return block;
    }

    static void TopLine(object? sender, PaintEventArgs e)
    {
        if (sender is not Control c) return;
        using var pen = new Pen(SoftLine);
        e.Graphics.DrawLine(pen, 0, 0, c.Width, 0);
    }

    /// <summary>A one-column table of a fixed width whose height follows its rows.</summary>
    static TableLayoutPanel Column(int w, Color back, Padding padding)
    {
        var t = new TableLayoutPanel
        {
            ColumnCount = 1, RowCount = 0, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = back,
            MinimumSize = new Size(w, 0), MaximumSize = new Size(w, 0), Padding = padding, Margin = new Padding(0),
        };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        return t;
    }

    static void AddRow(TableLayoutPanel t, Control c)
    {
        t.RowCount += 1;
        t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        t.Controls.Add(c, 0, t.RowCount - 1);
    }

    /// <summary>The small "Copy" button of the board (26 px high).</summary>
    static Button SmallButton(string text)
    {
        var b = new Button
        {
            Text = text, AutoSize = true, MinimumSize = new Size(64, 26), Padding = new Padding(10, 0, 10, 0), FlatStyle = FlatStyle.Flat,
            BackColor = Color.White, ForeColor = Theme.Ink, Font = Theme.F(9), Margin = new Padding(8, 0, 0, 0), Cursor = Cursors.Hand,
            UseVisualStyleBackColor = false,
        };
        b.FlatAppearance.BorderColor = ButtonLine;
        return b;
    }
}

/// <summary>The round white badge with a line icon at the left of each status card (board A2).</summary>
internal sealed class DashboardGlyph : Control
{
    readonly string kind;
    readonly Color ink;

    /// <param name="kind">alert | check | clock | buoy | info</param>
    public DashboardGlyph(string kind, Color ink, Color back)
    {
        this.kind = kind;
        this.ink = ink;
        Size = new Size(36, 36);
        Margin = new Padding(0);
        BackColor = back;
        TabStop = false;
        SetStyle(ControlStyles.Selectable, false);
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var white = new SolidBrush(Color.White)) g.FillEllipse(white, 0, 0, 35, 35);
        var saved = g.Save();
        // The icons are drawn on the board's 24-unit grid, 22 px wide, in the middle of the badge.
        g.TranslateTransform(7f, 7f);
        g.ScaleTransform(22f / 24f, 22f / 24f);
        using var pen = new Pen(ink, 1.9f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        using var dot = new SolidBrush(ink);
        switch (kind)
        {
            case "alert":
                using (var alertShield = Shield()) g.DrawPath(pen, alertShield);
                g.DrawLine(pen, 12f, 8f, 12f, 13f);
                g.FillEllipse(dot, 10.9f, 14.9f, 2.2f, 2.2f);
                break;
            case "check":
                using (var checkShield = Shield()) g.DrawPath(pen, checkShield);
                g.DrawLines(pen, new[] { new PointF(8.5f, 12f), new PointF(11f, 14.5f), new PointF(15.5f, 9.5f) });
                break;
            case "clock":
                g.DrawEllipse(pen, 3f, 3f, 18f, 18f);
                g.DrawLines(pen, new[] { new PointF(12f, 7f), new PointF(12f, 12f), new PointF(15f, 14f) });
                break;
            case "buoy":
                g.DrawEllipse(pen, 3f, 3f, 18f, 18f);
                g.DrawEllipse(pen, 8.5f, 8.5f, 7f, 7f);
                g.DrawLine(pen, 5.6f, 5.6f, 9.5f, 9.5f);
                g.DrawLine(pen, 14.5f, 14.5f, 18.4f, 18.4f);
                g.DrawLine(pen, 18.4f, 5.6f, 14.5f, 9.5f);
                g.DrawLine(pen, 9.5f, 14.5f, 5.6f, 18.4f);
                break;
            default: // info
                g.DrawEllipse(pen, 3f, 3f, 18f, 18f);
                g.DrawLine(pen, 12f, 11f, 12f, 16.5f);
                g.FillEllipse(dot, 10.9f, 6.9f, 2.2f, 2.2f);
                break;
        }
        g.Restore(saved);
    }

    /// <summary>The shield of the board: M12 3l8 3v6c0 5-3.5 8-8 9c-4.5-1-8-4-8-9V6z.</summary>
    static GraphicsPath Shield()
    {
        var p = new GraphicsPath();
        p.AddLine(12f, 3f, 20f, 6f);
        p.AddLine(20f, 6f, 20f, 12f);
        p.AddBezier(20f, 12f, 20f, 17f, 16.5f, 20f, 12f, 21f);
        p.AddBezier(12f, 21f, 7.5f, 20f, 4f, 17f, 4f, 12f);
        p.AddLine(4f, 12f, 4f, 6f);
        p.CloseFigure();
        return p;
    }
}
