using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace SIRemote.Workspace;

/// <summary>The full-screen workspace background. It sits at the very bottom of the z-order and never rises above other
/// windows, so applications and the panel always appear in front of it.</summary>
internal sealed class DesktopForm : Form
{
    public DesktopForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.None;
        Text = "SI Remote";
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        PlaceFull();
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x00000080;   // WS_EX_TOOLWINDOW — no taskbar button
            cp.ExStyle |= 0x08000000;   // WS_EX_NOACTIVATE — never steals focus
            return cp;
        }
    }

    protected override bool ShowWithoutActivation => true;

    public void PlaceFull()
    {
        var b = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1024, 768);
        Bounds = b;
        Invalidate();
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); WsNative.SendToBottom(Handle); }
    protected override void OnActivated(EventArgs e) { base.OnActivated(e); WsNative.SendToBottom(Handle); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var r = ClientRectangle;
        if (r.Width <= 0 || r.Height <= 0) return;
        using var brush = new LinearGradientBrush(new Point(0, 0), new Point(r.Width, r.Height),
            Color.FromArgb(0x1D, 0x63, 0xA6), Color.FromArgb(0x11, 0x47, 0x77));
        var blend = new ColorBlend(3)
        {
            Colors = new[] { Color.FromArgb(0x1D, 0x63, 0xA6), Color.FromArgb(0x1B, 0x5E, 0x9E), Color.FromArgb(0x11, 0x47, 0x77) },
            Positions = new[] { 0f, 0.42f, 1f },
        };
        brush.InterpolationColors = blend;
        g.FillRectangle(brush, r);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WsNative.WM_QUERYENDSESSION) { m.Result = new IntPtr(1); return; }
        if (m.Msg == WsNative.WM_ENDSESSION) { m.Result = IntPtr.Zero; return; }
        base.WndProc(ref m);
    }
}

/// <summary>The short "Opening …" message that appears for about two seconds after a tile is clicked.</summary>
internal sealed class ToastForm : Form
{
    readonly Font font = WsColors.Font(10f);
    readonly System.Windows.Forms.Timer timer = new() { Interval = 2000 };
    string message = "";

    public ToastForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = WsColors.Taskbar;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        timer.Tick += (_, _) => { timer.Stop(); Hide(); };
    }

    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= 0x00000080 | 0x08000000; return cp; }
    }

    public void ShowText(string text, Point bottomCentre)
    {
        message = text;
        int w = TextRenderer.MeasureText(text, font).Width + 36;
        int h = 40;
        Size = new Size(w, h);
        Location = new Point(bottomCentre.X - w / 2, bottomCentre.Y - h);
        using (var rgn = WsGlyphs.Round(new Rectangle(0, 0, w, h), 8))
        {
            var old = Region;
            Region = new Region(rgn);
            old?.Dispose();
        }
        Invalidate();
        if (!Visible) Show();
        timer.Stop();
        timer.Start();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using (var bg = new SolidBrush(WsColors.Taskbar)) using (var p = WsGlyphs.Round(rect, 8)) g.FillPath(bg, p);
        using (var bp = new Pen(Color.FromArgb(56, 255, 255, 255))) using (var p = WsGlyphs.Round(rect, 8)) g.DrawPath(bp, p);
        TextRenderer.DrawText(g, message, font, ClientRectangle, Color.White,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { timer.Dispose(); font.Dispose(); }
        base.Dispose(disposing);
    }
}

/// <summary>The "Sign out of SI Remote?" confirmation. Full-screen scrim with a centred card, exactly as the board.</summary>
internal sealed class ConfirmSignOutForm : Form
{
    readonly Font siFont = WsColors.Font(10.5f, FontStyle.Bold);
    readonly Font headFont = WsColors.Font(12f, FontStyle.Bold);
    readonly Font bodyFont = WsColors.Font(10f);
    const int CardW = 420, CardH = 196, HeadH = 48, StripH = 60;
    Rectangle card;

    public ConfirmSignOutForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        AutoScaleMode = AutoScaleMode.None;
        KeyPreview = true;
        BackColor = Color.FromArgb(0x0C, 0x30, 0x52);
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        var b = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1024, 768);
        Bounds = b;
        card = new Rectangle(b.Width / 2 - CardW / 2, b.Height / 2 - CardH / 2, CardW, CardH);

        var signOut = new WsButton("Sign out") { TabIndex = 0 };
        var cancel = new WsButton("Cancel", WsButton.Look.Line) { TabIndex = 1 };
        signOut.Click += (_, _) => { DialogResult = DialogResult.OK; Close(); };
        cancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        int by = card.Bottom - StripH + (StripH - 36) / 2;
        signOut.Location = new Point(card.Right - 16 - signOut.Width, by);
        cancel.Location = new Point(signOut.Left - 8 - cancel.Width, by);
        Controls.Add(signOut);
        Controls.Add(cancel);
    }

    protected override void OnShown(EventArgs e) { base.OnShown(e); try { Activate(); BringToFront(); Controls[0].Focus(); } catch { } }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        // Escape cancels. Enter is not handled here: it must press the button that has the focus (Cancel as well as Sign out), and
        // the buttons turn Enter into a click themselves; the focus starts on "Sign out".
        if (keyData == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    // A flat dark wash stands in for the board's translucent scrim (a layered alpha window is not worth the flicker here).
    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Color.FromArgb(0x0C, 0x30, 0x52));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        using (var cardBrush = new SolidBrush(Color.White)) using (var cp = WsGlyphs.Round(card, 10)) g.FillPath(cardBrush, cp);

        var head = new Rectangle(card.X, card.Y, card.Width, HeadH);
        using (var hg = new LinearGradientBrush(new Point(head.Left, 0), new Point(head.Right, 0), WsColors.AccentDark, WsColors.Accent))
        using (var clip = WsGlyphs.Round(new Rectangle(card.X, card.Y, card.Width, 40), 10))
        {
            var state = g.Save();
            g.SetClip(clip);
            g.FillRectangle(hg, head);
            g.FillRectangle(hg, new Rectangle(head.X, head.Y + 20, head.Width, head.Height - 20));
            g.Restore(state);
        }
        // 2.4: the company logo on its white plate; the drawn mark only when the logo resource is missing
        int sx = card.X + 52;
        var plateW = Theme.DrawLogoPlate(g, card.X + 16, head.Y + HeadH / 2f, Math.Min(22, HeadH - 12), 4, 6);
        if (plateW > 0) sx = card.X + 16 + plateW + 10;
        else
        {
            using (var logoPath = WsGlyphs.Round(new RectangleF(card.X + 16, head.Y + (HeadH - 26) / 2f, 26, 26), 6))
            using (var wb = new SolidBrush(Color.White)) g.FillPath(wb, logoPath);
            WsGlyphs.Draw(g, "logo", new RectangleF(card.X + 16 + 5, head.Y + (HeadH - 26) / 2f + 5, 16, 16), WsColors.Accent, 2.1f);
        }
        TextRenderer.DrawText(g, "SI Remote", siFont, new Rectangle(sx, head.Y, 200, HeadH), Color.White,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding);

        int tx = card.X + 22, ty = head.Bottom + 20;
        TextRenderer.DrawText(g, "Sign out of SI Remote?", headFont, new Point(tx, ty), WsColors.Ink, TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, "Save your work first. Programs that are open will close.", bodyFont,
            new Rectangle(tx, ty + headFont.Height + 6, card.Width - 44, 40), WsColors.Body, TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);

        var strip = new Rectangle(card.X, card.Bottom - StripH, card.Width, StripH);
        using (var sb = new SolidBrush(WsColors.PanelBody)) using (var sp = WsGlyphs.Round(new Rectangle(card.X, card.Bottom - StripH, card.Width, StripH), 10))
        {
            var state = g.Save();
            g.SetClip(sp);
            g.FillRectangle(sb, strip);
            g.FillRectangle(sb, new Rectangle(strip.X, strip.Y, strip.Width, strip.Height - 14));
            g.Restore(state);
        }
        using (var lp = new Pen(WsColors.Line)) g.DrawLine(lp, strip.X, strip.Y, strip.Right, strip.Y);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { siFont.Dispose(); headFont.Dispose(); bodyFont.Dispose(); }
        base.Dispose(disposing);
    }
}
