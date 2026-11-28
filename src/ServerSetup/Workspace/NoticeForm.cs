using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace SIRemote.Workspace;

/// <summary>One notice window (E4–E8). 520×300, borderless with the board's custom chrome, topmost, centred on the primary
/// screen, no taskbar button. Reads a <see cref="Notice"/>, counts down to <see cref="Notice.EndsAt"/> and — when
/// <see cref="Notice.SignOutAtEnd"/> is set — signs the person out at the end or when the button is pressed.</summary>
internal sealed class NoticeForm : Form
{
    const int W = 520, H = 300;
    const int TitleH = 52, FooterH = 60, DiscX = 26, DiscTop = 76, DiscSize = 48, ContentX = 92, RightPad = 26;
    static int ContentW => W - ContentX - RightPad;

    readonly Notice n;
    readonly string discGlyph;
    readonly Color discBg, discFg;

    readonly Font siFont = WsColors.Font(10.5f, FontStyle.Bold);
    readonly Font headingFont = WsColors.Font(13.5f, FontStyle.Bold);
    readonly Font bodyFont = WsColors.Font(10f);
    readonly Font bodyBold = WsColors.Font(10f, FontStyle.Bold);
    readonly Font metaFont = WsColors.Font(9f);
    readonly Font pillLabelFont = WsColors.Font(9.5f);
    readonly Font pillTimeFont = WsColors.Font(15f, FontStyle.Bold);
    readonly Font barTimeFont = new("Consolas", 9.75f);

    readonly WsButton primary;
    readonly WsIconButton? closeButton;
    readonly System.Windows.Forms.Timer? ticker;

    DateTime deadline = DateTime.MinValue;
    double totalSeconds;
    int remainingSeconds;
    bool signingOut;
    bool soundPlayed;

    public NoticeForm(Notice notice)
    {
        n = notice;
        discGlyph = n.Icon switch
        {
            "chat" => "chat",
            "clock" => "clock",
            "signout" => "exit",
            "lock" => "lock",
            "pc" => "pclock",
            "info" => "info",
            _ => "info",
        };
        bool warn = n.Kind is "hours-warning" or "hours-over" or "access-changed";
        discBg = warn ? WsColors.WarnDiscBg : WsColors.BlueDiscBg;
        discFg = warn ? WsColors.WarnDiscFg : WsColors.BlueDiscFg;

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Color.White;
        ClientSize = new Size(W, H);
        KeyPreview = true;
        Text = "SI Remote";
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

        primary = new WsButton(string.IsNullOrEmpty(n.Button) ? "OK" : n.Button) { TabIndex = 0 };
        primary.Location = new Point(W - 16 - primary.Width, H - FooterH + (FooterH - primary.Height) / 2);
        primary.Click += (_, _) => OnPrimary();
        Controls.Add(primary);

        if (n.Closable)
        {
            closeButton = new WsIconButton("close", 1.4f) { Size = new Size(34, 34), TabIndex = 1 };
            closeButton.Location = new Point(W - 34 - 10, (TitleH - 34) / 2);
            closeButton.Click += (_, _) => Close();
            Controls.Add(closeButton);
        }

        var now = DateTime.Now;
        if (n.EndsAt > now) deadline = n.EndsAt;
        else if (n.Seconds > 0) deadline = now.AddSeconds(n.Seconds);

        if (deadline != DateTime.MinValue)
        {
            totalSeconds = Math.Max(1, (deadline - now).TotalSeconds);
            remainingSeconds = (int)Math.Ceiling((deadline - now).TotalSeconds);
            ticker = new System.Windows.Forms.Timer { Interval = 1000 };
            ticker.Tick += (_, _) => Tick();
        }
    }

    // The person's own Windows sound for "information" (MB_ICONASTERISK, 0x40) or "warning" (MB_ICONEXCLAMATION, 0x30).
    [System.Runtime.InteropServices.DllImport("user32.dll", ExactSpelling = true)]
    static extern bool MessageBeep(uint uType);

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        var b = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1024, 768);
        Location = new Point(b.X + (b.Width - W) / 2, b.Y + (b.Height - H) / 2);
        if (!soundPlayed)
        {
            soundPlayed = true;
            try { MessageBeep((n.Kind is "message" or "info") ? 0x00000040u : 0x00000030u); }
            catch { }
        }
        ticker?.Start();
        if (remainingSeconds <= 0 && deadline != DateTime.MinValue) Tick();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        try { Activate(); BringToFront(); primary.Focus(); } catch { }
    }

    void Tick()
    {
        try
        {
            remainingSeconds = (int)Math.Ceiling((deadline - DateTime.Now).TotalSeconds);
            if (remainingSeconds <= 0)
            {
                remainingSeconds = 0;
                ticker?.Stop();
                Invalidate();
                if (n.SignOutAtEnd) DoSignOut(); else Close();
                return;
            }
            Invalidate();
        }
        catch (Exception ex) { try { Log.Write($"notice: countdown error: {ex.Message}"); } catch { } }
    }

    void OnPrimary()
    {
        // The hours warning says "You will be signed out automatically": OK only closes it, and the sign-out happens when the time is up.
        try { if (n.SignOutAtEnd && n.Kind != "hours-warning") DoSignOut(); else Close(); }
        catch (Exception ex) { try { Log.Write($"notice: button error: {ex.Message}"); } catch { } }
    }

    void DoSignOut()
    {
        if (signingOut) return;
        signingOut = true;
        ticker?.Stop();
        primary.Enabled = false;
        WsNative.SignOut();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Enter) { OnPrimary(); return true; }
        if (keyData == Keys.Escape && n.Closable) { Close(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WsNative.WM_QUERYENDSESSION) { m.Result = new IntPtr(1); return; }   // never block sign-out / shutdown
        if (m.Msg == WsNative.WM_ENDSESSION) { try { Close(); } catch { } m.Result = IntPtr.Zero; return; }
        base.WndProc(ref m);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        // border
        using (var bp = new Pen(WsColors.ButtonLineBorder)) g.DrawRectangle(bp, 0, 0, W - 1, H - 1);

        // title strip
        var strip = new Rectangle(0, 0, W, TitleH);
        using (var grad = new LinearGradientBrush(new Point(0, 0), new Point(W, 0), WsColors.AccentDark, WsColors.Accent))
            g.FillRectangle(grad, strip);
        // 2.4: the company logo on its white plate; the drawn mark only when the logo resource is missing
        int sx = 54;
        var plateW = Theme.DrawLogoPlate(g, 16, TitleH / 2f, Math.Min(24, TitleH - 12), 4, 7);
        if (plateW > 0) sx = 16 + plateW + 10;
        else
        {
            using (var logoPath = WsGlyphs.Round(new RectangleF(16, (TitleH - 28) / 2f, 28, 28), 7))
            using (var wb = new SolidBrush(Color.White))
                g.FillPath(wb, logoPath);
            WsGlyphs.Draw(g, "logo", new RectangleF(16 + 6, (TitleH - 28) / 2f + 6, 16, 16), WsColors.Accent, 2.1f);
        }
        TextRenderer.DrawText(g, "SI Remote", siFont, new Rectangle(sx, 0, 200, TitleH), Color.White,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding);

        // icon disc
        using (var db = new SolidBrush(discBg)) g.FillEllipse(db, DiscX, DiscTop, DiscSize, DiscSize);
        WsGlyphs.Draw(g, discGlyph, new RectangleF(DiscX + 11, DiscTop + 11, 26, 26), discFg, 1.8f);

        // heading
        var headingSize = TextRenderer.MeasureText(g, n.Title, headingFont, new Size(ContentW, 0),
            TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
        var headingRect = new Rectangle(ContentX, DiscTop, ContentW, headingSize.Height);
        TextRenderer.DrawText(g, n.Title, headingFont, headingRect, WsColors.Ink,
            TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
        int y = headingRect.Bottom + 8;

        // body
        if (n.Kind == "message")
        {
            int innerW = ContentW - 24;
            int textH = MeasureWrapped(g, n.Text, null, innerW, bodyFont, bodyBold, 6);
            int boxH = textH + 20;
            var box = new Rectangle(ContentX, y, ContentW, boxH);
            using (var bg = new SolidBrush(WsColors.PanelBody)) g.FillRectangle(bg, box);
            using (var bar = new SolidBrush(WsColors.Accent)) g.FillRectangle(bar, box.X, box.Y, 3, box.Height);
            DrawWrapped(g, n.Text, null, new Rectangle(ContentX + 12, y + 10, innerW, textH + 4), bodyFont, bodyBold, WsColors.Ink, 6);
            y = box.Bottom + 10;
            if (!string.IsNullOrEmpty(n.Meta))
                TextRenderer.DrawText(g, n.Meta, metaFont, new Point(ContentX, y), WsColors.Muted, TextFormatFlags.NoPadding);
        }
        else
        {
            string? bold = !string.IsNullOrEmpty(n.Pc) && n.Text.Contains(n.Pc, StringComparison.Ordinal) ? n.Pc : null;
            int textH = MeasureWrapped(g, n.Text, bold, ContentW, bodyFont, bodyBold, 6);
            DrawWrapped(g, n.Text, bold, new Rectangle(ContentX, y, ContentW, textH + 4), bodyFont, bodyBold, WsColors.Body, 6);
            y += textH + 12;
            if (!string.IsNullOrEmpty(n.Meta))
            {
                TextRenderer.DrawText(g, n.Meta, metaFont, new Point(ContentX, y), WsColors.Muted, TextFormatFlags.NoPadding);
                y += metaFont.Height + 6;
            }
            DrawCountdown(g, y);
        }

        // footer
        var footer = new Rectangle(0, H - FooterH, W, FooterH);
        using (var fb = new SolidBrush(WsColors.PanelBody)) g.FillRectangle(fb, footer);
        using (var lp = new Pen(WsColors.Line)) g.DrawLine(lp, 0, H - FooterH, W, H - FooterH);
    }

    void DrawCountdown(Graphics g, int y)
    {
        if (deadline == DateTime.MinValue) return;
        string time = FormatTime(remainingSeconds);

        if (n.ShowBar)
        {
            int barW = ContentW - 56;
            var track = new Rectangle(ContentX, y + 6, barW, 6);
            double ratio = totalSeconds <= 0 ? 0 : Math.Clamp(remainingSeconds / totalSeconds, 0, 1);
            using (var tb = new SolidBrush(Color.FromArgb(0xE1, 0xE6, 0xEC)))
            using (var tp = WsGlyphs.Round(track, 3)) g.FillPath(tb, tp);
            int fillW = (int)Math.Round(barW * ratio);
            if (fillW > 0)
            {
                using var fb = new SolidBrush(WsColors.Accent);
                using var fp = WsGlyphs.Round(new Rectangle(track.X, track.Y, Math.Max(6, fillW), 6), 3);
                g.FillPath(fb, fp);
            }
            TextRenderer.DrawText(g, time, barTimeFont, new Rectangle(ContentX + barW + 8, y, 48, 18), WsColors.Ink,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
        else if (!string.IsNullOrEmpty(n.CountdownLabel))
        {
            var labelSize = TextRenderer.MeasureText(g, n.CountdownLabel, pillLabelFont, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding);
            var timeSize = TextRenderer.MeasureText(g, time, pillTimeFont, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding);
            int pillH = 34;
            int pillW = 12 + labelSize.Width + 8 + timeSize.Width + 12;
            var pill = new Rectangle(ContentX, y, pillW, pillH);
            using (var bg = new SolidBrush(WsColors.PanelBody))
            using (var bp = new Pen(WsColors.Line))
            using (var pp = WsGlyphs.Round(pill, 6))
            {
                g.FillPath(bg, pp);
                g.DrawPath(bp, pp);
            }
            TextRenderer.DrawText(g, n.CountdownLabel, pillLabelFont, new Rectangle(pill.X + 12, pill.Y, labelSize.Width + 2, pillH),
                WsColors.Body, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, time, pillTimeFont, new Rectangle(pill.X + 12 + labelSize.Width + 8, pill.Y, timeSize.Width + 4, pillH),
                WsColors.AccentDark, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    static string FormatTime(int seconds)
    {
        if (seconds < 0) seconds = 0;
        return $"{seconds / 60}:{seconds % 60:00}";
    }

    // ───────── word-wrap with an optional single bold run ─────────

    static List<List<(string Word, Font Font)>> WrapLines(Graphics g, string text, string? bold, int maxWidth, Font reg, Font bf)
    {
        var lines = new List<List<(string, Font)>>();
        var big = new Size(int.MaxValue, int.MaxValue);
        int Measure(string w, Font f) => TextRenderer.MeasureText(g, w, f, big, TextFormatFlags.NoPadding).Width;
        int spaceW = Math.Max(3, Measure("i i", reg) - Measure("ii", reg));

        foreach (var para in (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var segments = Segments(para, bold, reg, bf);
            var line = new List<(string, Font)>();
            int lineW = 0;
            foreach (var (word, font) in segments)
            {
                int ww = Measure(word, font);
                int add = (line.Count == 0 ? 0 : spaceW) + ww;
                if (line.Count > 0 && lineW + add > maxWidth)
                {
                    lines.Add(line);
                    line = new List<(string, Font)>();
                    lineW = 0;
                    add = ww;
                }
                line.Add((word, font));
                lineW += add;
            }
            lines.Add(line); // keep empty paragraphs as blank lines
        }
        return lines;
    }

    static List<(string Word, Font Font)> Segments(string para, string? bold, Font reg, Font bf)
    {
        var result = new List<(string, Font)>();
        void AddWords(string s, Font f)
        {
            foreach (var w in s.Split(' '))
                if (w.Length > 0) result.Add((w, f));
        }
        int idx = !string.IsNullOrEmpty(bold) ? para.IndexOf(bold!, StringComparison.Ordinal) : -1;
        if (idx < 0) { AddWords(para, reg); return result; }
        AddWords(para[..idx], reg);
        AddWords(bold!, bf);
        AddWords(para[(idx + bold!.Length)..], reg);
        return result;
    }

    int MeasureWrapped(Graphics g, string text, string? bold, int maxWidth, Font reg, Font bf, int maxLines)
    {
        var lines = WrapLines(g, text, bold, maxWidth, reg, bf);
        int count = Math.Min(lines.Count, maxLines);
        return count * (reg.Height + 2);
    }

    void DrawWrapped(Graphics g, string text, string? bold, Rectangle bounds, Font reg, Font bf, Color color, int maxLines)
    {
        var lines = WrapLines(g, text, bold, bounds.Width, reg, bf);
        bool truncated = lines.Count > maxLines;
        if (truncated)
        {
            lines = lines.GetRange(0, maxLines);
            lines[^1].Add(("…", reg));
        }
        var big = new Size(int.MaxValue, int.MaxValue);
        int spaceW = Math.Max(3, TextRenderer.MeasureText(g, "i i", reg, big, TextFormatFlags.NoPadding).Width
            - TextRenderer.MeasureText(g, "ii", reg, big, TextFormatFlags.NoPadding).Width);
        int lineH = reg.Height + 2;
        int y = bounds.Top;
        foreach (var line in lines)
        {
            int x = bounds.Left;
            foreach (var (word, font) in line)
            {
                TextRenderer.DrawText(g, word, font, new Point(x, y), color, TextFormatFlags.NoPadding);
                x += TextRenderer.MeasureText(g, word, font, big, TextFormatFlags.NoPadding).Width + spaceW;
            }
            y += lineH;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            ticker?.Dispose();
            siFont.Dispose();
            headingFont.Dispose();
            bodyFont.Dispose();
            bodyBold.Dispose();
            metaFont.Dispose();
            pillLabelFont.Dispose();
            pillTimeFont.Dispose();
            barTimeFont.Dispose();
        }
        base.Dispose(disposing);
    }
}
