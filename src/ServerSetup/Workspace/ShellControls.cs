using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace SIRemote.Workspace;

/// <summary>Colours taken from the boards. Kept here so every workspace control reads the same values.</summary>
internal static class WsColors
{
    public static readonly Color Ink = Color.FromArgb(0x1C, 0x1C, 0x1A);
    public static readonly Color Body = Color.FromArgb(0x3F, 0x3F, 0x3C);
    public static readonly Color Muted = Color.FromArgb(0x5B, 0x5B, 0x57);
    public static readonly Color Accent = Color.FromArgb(0x1B, 0x5E, 0x9E);
    public static readonly Color AccentDark = Color.FromArgb(0x12, 0x3F, 0x6B);
    public static readonly Color AccentHover = Color.FromArgb(0x17, 0x4F, 0x85);
    public static readonly Color PanelBody = Color.FromArgb(0xF3, 0xF6, 0xFA);
    public static readonly Color TileBorder = Color.FromArgb(0xDD, 0xE3, 0xEA);
    public static readonly Color Line = Color.FromArgb(0xE2, 0xE2, 0xDF);
    public static readonly Color Taskbar = Color.FromArgb(0x0E, 0x32, 0x54);
    public static readonly Color Green = Color.FromArgb(0x1E, 0x7A, 0x46);
    public static readonly Color Run = Color.FromArgb(0x8F, 0xC1, 0xF0);
    public static readonly Color Error = Color.FromArgb(0xB4, 0x23, 0x18);
    public static readonly Color ErrorBg = Color.FromArgb(0xFB, 0xEA, 0xE8);
    public static readonly Color ButtonLineBorder = Color.FromArgb(0xC3, 0xCC, 0xD6);
    public static readonly Color TrayText = Color.FromArgb(0xBF, 0xD6, 0xEC);
    public static readonly Color WelcomeText = Color.FromArgb(0xD7, 0xE3, 0xF8);

    public static readonly Color WarnDiscBg = Color.FromArgb(0xFB, 0xF3, 0xE4);
    public static readonly Color WarnDiscFg = Color.FromArgb(0x8A, 0x5A, 0x00);
    public static readonly Color BlueDiscBg = Color.FromArgb(0xEA, 0xF1, 0xF8);
    public static readonly Color BlueDiscFg = Color.FromArgb(0x1B, 0x5E, 0x9E);

    public static readonly string Family =
        FontFamily.Families.Any(f => f.Name == "Segoe UI Variable Text") ? "Segoe UI Variable Text" : "Segoe UI";

    public static Font Font(float pt, FontStyle style = FontStyle.Regular) => new(Family, pt, style);
}

/// <summary>A flat primary or outline button in the board style, with a focus outline and keyboard activation.</summary>
internal sealed class WsButton : Control
{
    internal enum Look { Primary, Line, Danger }

    readonly Look look;
    readonly Font font;
    bool hover;

    public WsButton(string text, Look look = Look.Primary)
    {
        this.look = look;
        font = WsColors.Font(10.5f, FontStyle.Bold);
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        Cursor = Cursors.Hand;
        BackColor = WsColors.PanelBody;   // the footers/strips these buttons sit on
        Text = text;
        var sz = TextRenderer.MeasureText(text, font);
        Size = new Size(Math.Max(104, sz.Width + 34), 36);
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Enter or Keys.Space || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Enter or Keys.Space) { e.Handled = true; OnClick(EventArgs.Empty); }
        base.OnKeyDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        using (var bb = new SolidBrush(BackColor)) g.FillRectangle(bb, ClientRectangle);
        var r = new Rectangle(0, 0, Width - 1, Height - 1);
        (Color back, Color fore, Color border) = look switch
        {
            Look.Primary => (hover ? WsColors.AccentHover : WsColors.Accent, Color.White, WsColors.Accent),
            Look.Danger => (hover ? Color.FromArgb(0x9F, 0x1C, 0x12) : WsColors.Error, Color.White, WsColors.Error),
            _ => (hover ? WsColors.PanelBody : Color.White, WsColors.Ink, WsColors.ButtonLineBorder),
        };
        using (var path = WsGlyphs.Round(r, 6))
        {
            using (var b = new SolidBrush(back)) g.FillPath(b, path);
            using (var p = new Pen(border)) g.DrawPath(p, path);
        }
        TextRenderer.DrawText(g, Text, font, new Rectangle(0, 0, Width, Height), fore,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        if (Focused)
        {
            using var fp = new Pen(look == Look.Line ? WsColors.Accent : Color.White, 2) { Alignment = PenAlignment.Inset };
            using var fpath = WsGlyphs.Round(new Rectangle(2, 2, Width - 5, Height - 5), 5);
            g.DrawPath(fp, fpath);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) font.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>A borderless icon button (title-bar close, panel header minimize / sign out). White glyph on a tinted hover.</summary>
internal sealed class WsIconButton : Control
{
    string glyph;
    readonly float stroke;
    bool hover;

    public Color GlyphColor { get; set; } = Color.White;
    public Color HoverBack { get; set; } = Color.FromArgb(40, 255, 255, 255);

    /// <summary>The glyph shown; changing it repaints (used to flip the side-panel collapse chevron).</summary>
    public string GlyphName { get => glyph; set { glyph = value; Invalidate(); } }

    public WsIconButton(string glyph, float stroke = 2f)
    {
        this.glyph = glyph;
        this.stroke = stroke;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        Cursor = Cursors.Hand;
        BackColor = WsColors.Accent;      // these sit on the gradient title / header strips (right end ≈ accent)
        Size = new Size(34, 34);
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Enter or Keys.Space || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Enter or Keys.Space) { e.Handled = true; OnClick(EventArgs.Empty); }
        base.OnKeyDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var bb = new SolidBrush(BackColor)) g.FillRectangle(bb, ClientRectangle);
        if (hover)
        {
            using var b = new SolidBrush(HoverBack);
            using var path = WsGlyphs.Round(new Rectangle(0, 0, Width - 1, Height - 1), 8);
            g.FillPath(b, path);
        }
        float s = Math.Min(Width, Height) * 0.52f;
        WsGlyphs.Draw(g, glyph, new RectangleF((Width - s) / 2f, (Height - s) / 2f, s, s), GlyphColor, stroke);
        if (Focused)
        {
            using var fp = new Pen(GlyphColor, 2) { Alignment = PenAlignment.Inset };
            using var path = WsGlyphs.Round(new Rectangle(2, 2, Width - 5, Height - 5), 7);
            g.DrawPath(fp, path);
        }
    }
}
