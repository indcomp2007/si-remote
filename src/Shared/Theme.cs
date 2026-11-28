using System.Drawing.Drawing2D;

namespace SIRemote;

/// <summary>Colours, fonts and small control factories matching the SI Remote design.</summary>
internal static class Theme
{
    public static readonly Color Ground = Color.FromArgb(0xF4, 0xF6, 0xF9);
    public static readonly Color RailBg = Color.FromArgb(0xED, 0xF1, 0xF7);
    public static readonly Color Ink = Color.FromArgb(0x16, 0x20, 0x2E);
    public static readonly Color Muted = Color.FromArgb(0x58, 0x65, 0x77);
    public static readonly Color Accent = Color.FromArgb(0x1F, 0x5F, 0xD0);
    public static readonly Color AccentDark = Color.FromArgb(0x17, 0x38, 0x7A);
    public static readonly Color Ok = Color.FromArgb(0x16, 0x79, 0x4A);
    public static readonly Color OkDark = Color.FromArgb(0x14, 0x63, 0x3C);
    public static readonly Color OkBg = Color.FromArgb(0xE3, 0xF4, 0xEA);
    public static readonly Color Warn = Color.FromArgb(0x7A, 0x4E, 0x00);
    public static readonly Color WarnBg = Color.FromArgb(0xFC, 0xF3, 0xDF);
    public static readonly Color Bad = Color.FromArgb(0xC0, 0x32, 0x2A);
    public static readonly Color BadBg = Color.FromArgb(0xFC, 0xE9, 0xE7);
    public static readonly Color InfoBg = Color.FromArgb(0xE6, 0xEE, 0xFC);
    public static readonly Color Line = Color.FromArgb(0xE1, 0xE6, 0xEE);
    public static readonly Color AccentHover = Color.FromArgb(0x1A, 0x4F, 0xB0);
    public static readonly Color ControlLine = Color.FromArgb(0xC5, 0xCC, 0xD8);
    public static readonly Color Hover = Color.FromArgb(0xF1, 0xF4, 0xF9);
    public static readonly Color Pending = Color.FromArgb(0xA9, 0xB1, 0xBD);

    static readonly string Family =
        FontFamily.Families.Any(f => f.Name == "Segoe UI Variable Text") ? "Segoe UI Variable Text" : "Segoe UI";

    public static Font F(float pt, FontStyle style = FontStyle.Regular) => new(Family, pt, style);
    public static Font Mono(float pt) => new("Consolas", pt);

    public static Label H1(string text) => new()
    {
        Text = text, Font = F(16, FontStyle.Bold), ForeColor = Ink, AutoSize = true, Margin = new Padding(0, 0, 0, 6),
    };

    public static Label P(string text, int width, Color? color = null, float pt = 10) => new()
    {
        Text = text, Font = F(pt), ForeColor = color ?? Muted, AutoSize = true,
        MaximumSize = new Size(width, 0), Margin = new Padding(0, 0, 0, 12),
    };

    public static Button Primary(string text) => Btn(text, Accent, Color.White, Accent, true);
    public static Button Secondary(string text) => Btn(text, Color.White, Ink, ControlLine, false);
    public static Button Danger(string text) => Btn(text, Bad, Color.White, Bad, true);

    /// <summary>White with red text and a red border: for removing things (Uninstall…) where <see cref="Danger"/> would shout.</summary>
    public static Button DangerOutline(string text)
    {
        var b = Secondary(text);
        b.ForeColor = Bad;
        b.FlatAppearance.BorderColor = Bad;
        return b;
    }

    static Button Btn(string text, Color back, Color fore, Color border, bool bold)
    {
        var b = new Button
        {
            Text = text, BackColor = back, ForeColor = fore, FlatStyle = FlatStyle.Flat,
            Font = F(9.5f, bold ? FontStyle.Bold : FontStyle.Regular), AutoSize = true,
            MinimumSize = new Size(100, 34), Padding = new Padding(12, 0, 12, 0),
            Margin = new Padding(8, 0, 0, 0), Cursor = Cursors.Hand, UseVisualStyleBackColor = false,
        };
        b.FlatAppearance.BorderColor = border;
        b.FlatAppearance.BorderSize = 1;
        // hover and pressed shades: a darker fill for the coloured buttons, a pale grey for the white ones
        if (back == Accent) { b.FlatAppearance.MouseOverBackColor = AccentHover; b.FlatAppearance.MouseDownBackColor = AccentDark; }
        else if (back == Bad) { b.FlatAppearance.MouseOverBackColor = Color.FromArgb(0xA3, 0x29, 0x22); b.FlatAppearance.MouseDownBackColor = Color.FromArgb(0x8A, 0x20, 0x1A); }
        else { b.FlatAppearance.MouseOverBackColor = Hover; b.FlatAppearance.MouseDownBackColor = Color.FromArgb(0xE3, 0xE8, 0xF0); }
        return b;
    }

    /// <summary>A white bordered card holding a two-column label/value grid.</summary>
    public static Panel Grid(int width, params (string Key, string Value, bool Mono)[] rows)
    {
        var t = new TableLayoutPanel
        {
            ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Color.White,
            MinimumSize = new Size(width - 2, 0), MaximumSize = new Size(width - 2, 0),
            Padding = new Padding(14, 6, 14, 6),
        };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var (k, v, mono) in rows)
        {
            t.Controls.Add(new Label { Text = k, Font = F(10), ForeColor = Muted, AutoSize = true, Margin = new Padding(0, 6, 0, 6) });
            t.Controls.Add(new Label
            {
                Text = v, Font = mono ? Mono(10) : F(10), ForeColor = Ink, AutoSize = true,
                MaximumSize = new Size(width - 220, 0), Margin = new Padding(0, 6, 0, 6),
            });
        }
        return Card(t, width, Line);
    }

    public static Panel Card(Control inner, int width, Color border, Color? back = null)
    {
        var outer = new Panel
        {
            BackColor = border, Padding = new Padding(1), Width = width, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 0, 0, 14),
        };
        inner.BackColor = back ?? Color.White;
        inner.Location = new Point(1, 1);
        inner.Margin = new Padding(0);
        if (inner is not TableLayoutPanel) inner.Width = width - 2;
        outer.Controls.Add(inner);
        return outer;
    }

    /// <summary>A tinted message box (info / warning / error).</summary>
    public static Panel Note(string text, int width, Color back, Color fore)
    {
        var l = new Label
        {
            Text = text, Font = F(9.5f), ForeColor = fore, BackColor = back, AutoSize = true,
            MaximumSize = new Size(width - 28, 0), Padding = new Padding(0), Margin = new Padding(0),
            Location = new Point(14, 10),
        };
        var p = new Panel
        {
            BackColor = back, Padding = new Padding(14, 10, 14, 10), Width = width,
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 0, 0, 14),
        };
        p.Controls.Add(l);
        // a slim bar in the text colour at the left edge marks the kind of message
        p.Paint += (_, e) =>
        {
            using var bar = new SolidBrush(fore);
            e.Graphics.FillRectangle(bar, 0, 0, 4, p.Height);
        };
        return p;
    }

    /// <summary>Vertical stack used as the body of each screen.</summary>
    public static FlowLayoutPanel Stack() => new()
    {
        Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false,
        AutoScroll = true, BackColor = Ground,
    };

    public static Panel Footer(out FlowLayoutPanel buttons)
    {
        var footer = new Panel { Dock = DockStyle.Bottom, Height = 58, BackColor = Color.White };
        footer.Paint += (_, e) => e.Graphics.DrawLine(new Pen(Line), 0, 0, footer.Width, 0);
        buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(12, 12, 12, 0),
            BackColor = Color.White, WrapContents = false,
        };
        footer.Controls.Add(buttons);
        return footer;
    }

    /// <summary>
    /// A panel with one button, docked at the left of a footer made by <see cref="Footer"/>. Add it to the footer with
    /// <c>footer.Controls.Add</c> AFTER everything else (and after a message label was brought to the front): Windows docks the control
    /// added last first, so the button keeps its place at the left and the other controls fill what is left.
    /// </summary>
    public static FlowLayoutPanel FooterLeft(Button button)
    {
        var host = new FlowLayoutPanel
        {
            Dock = DockStyle.Left, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false,
            FlowDirection = FlowDirection.LeftToRight, BackColor = Color.White, Padding = new Padding(12, 12, 0, 0),
        };
        button.Margin = new Padding(0);
        host.Controls.Add(button);
        return host;
    }

    // ---- 2.4: the company logo (Solution Infotech wordmark, 165x75 PNG with a transparent background) ----

    static Image? companyLogo;
    static bool companyLogoLoaded;
    static readonly object CompanyLogoGate = new();

    /// <summary>
    /// The owner's company logo, read once from the embedded resource <c>solution-infotech.png</c> (both programs embed it).
    /// Null when the resource is missing or unreadable, so every caller must cope without it.
    /// </summary>
    public static Image? CompanyLogo
    {
        get
        {
            lock (CompanyLogoGate)
            {
                if (companyLogoLoaded) return companyLogo;
                companyLogoLoaded = true;
                try
                {
                    var asm = typeof(Theme).Assembly;
                    var name = asm.GetManifestResourceNames()
                        .FirstOrDefault(n => n == "solution-infotech.png" || n.EndsWith(".solution-infotech.png", StringComparison.OrdinalIgnoreCase));
                    if (name is null) return null;
                    using var s = asm.GetManifestResourceStream(name);
                    if (s is null) return null;
                    using var ms = new MemoryStream();
                    s.CopyTo(ms);
                    ms.Position = 0;
                    // Image.FromStream keeps the stream; a Bitmap copy owns its pixels and lets the stream go
                    using var decoded = Image.FromStream(ms);
                    companyLogo = new Bitmap(decoded);
                }
                catch { companyLogo = null; }
                return companyLogo;
            }
        }
    }

    /// <summary>The logo's width when drawn <paramref name="height"/> pixels tall (never scaled above its real size).</summary>
    public static int LogoWidthFor(float height)
    {
        var img = CompanyLogo;
        if (img is null || img.Height <= 0) return 0;
        var h = Math.Min(height, img.Height);
        return (int)Math.Round(img.Width * (h / img.Height));
    }

    /// <summary>A rounded rectangle path.</summary>
    public static GraphicsPath RoundRect(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = radius * 2f;
        if (d > r.Width) d = r.Width;
        if (d > r.Height) d = r.Height;
        if (d <= 0f) { p.AddRectangle(r); return p; }
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    /// <summary>
    /// Draws the company logo on a white rounded plate (for the dark blue bands), the logo <paramref name="logoHeight"/> tall with
    /// <paramref name="pad"/> around it, the plate's left edge at <paramref name="x"/> and its centre at <paramref name="centreY"/>.
    /// Returns the plate's width (0 when the logo is missing, so the caller can fall back to its drawn mark).
    /// </summary>
    public static int DrawLogoPlate(Graphics g, float x, float centreY, float logoHeight, float pad = 5f, float radius = 7f)
    {
        var img = CompanyLogo;
        if (img is null) return 0;
        var h = Math.Min(logoHeight, img.Height);
        var w = img.Width * (h / img.Height);
        var plate = new RectangleF(x, centreY - (h + pad * 2) / 2f, w + pad * 2, h + pad * 2);
        var old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = RoundRect(plate, radius)) using (var white = new SolidBrush(Color.White)) g.FillPath(white, path);
        g.SmoothingMode = old;
        DrawLogo(g, new RectangleF(plate.X + pad, plate.Y + pad, w, h));
        return (int)Math.Ceiling(plate.Width);
    }

    /// <summary>
    /// The company logo as a control for light screens (sign-in panels), <paramref name="height"/> tall (never above the PNG's own size).
    /// Null when the logo resource is missing, so callers add it only when it exists.
    /// </summary>
    public static Control? LogoControl(float height, Padding? margin = null)
    {
        var img = CompanyLogo;
        if (img is null) return null;
        var h = Math.Min(height, img.Height);
        var w = img.Width * (h / img.Height);
        var c = new LogoMark { Size = new Size((int)Math.Ceiling(w), (int)Math.Ceiling(h)), Margin = margin ?? new Padding(0, 0, 0, 14) };
        return c;
    }

    sealed class LogoMark : Control
    {
        public LogoMark()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            TabStop = false;
        }

        protected override void OnPaint(PaintEventArgs e) => DrawLogo(e.Graphics, new RectangleF(0, 0, Width, Height));
    }

    /// <summary>Draws the company logo into <paramref name="box"/> (already at the right aspect ratio) with smooth downscaling.</summary>
    public static void DrawLogo(Graphics g, RectangleF box)
    {
        var img = CompanyLogo;
        if (img is null) return;
        var oldI = g.InterpolationMode;
        var oldP = g.PixelOffsetMode;
        var oldC = g.CompositingQuality;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingQuality = CompositingQuality.HighQuality;
        g.DrawImage(img, box);
        g.InterpolationMode = oldI;
        g.PixelOffsetMode = oldP;
        g.CompositingQuality = oldC;
    }
}

/// <summary>The blue band across the top of a window: product mark, "SI Remote" and what this window is. Purely visual.</summary>
internal sealed class BrandBand : Control
{
    readonly string subtitle;
    readonly Font title = Theme.F(13.5f, FontStyle.Bold);
    readonly Font small = Theme.F(9);

    public BrandBand(string subtitle, int height = 48)
    {
        this.subtitle = subtitle;
        Dock = DockStyle.Top;
        Height = height;
        DoubleBuffered = true;
        TabStop = false;
        BackColor = Theme.AccentDark;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        if (Width <= 0 || Height <= 0) return;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var br = new LinearGradientBrush(ClientRectangle, Theme.AccentDark, Theme.Accent, LinearGradientMode.Horizontal))
            g.FillRectangle(br, ClientRectangle);
        var u = Height / 48f;
        // 2.4: the company logo on a white plate at the left; the drawn monitor mark only when the logo resource is missing
        var plateW = Theme.DrawLogoPlate(g, 12 * u, Height / 2f, Math.Min(30 * u, 40), 5 * u, 7 * u);
        int x;
        if (plateW > 0) x = (int)(12 * u) + plateW + (int)(12 * u);
        else
        {
            var tile = new RectangleF(16 * u, 9 * u, 30 * u, 30 * u);
            using (var fill = new SolidBrush(Color.FromArgb(48, Color.White))) g.FillEllipse(fill, tile);
            using (var pen = new Pen(Color.White, Math.Max(1.5f, 1.8f * u)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                // a small monitor with a stand
                g.DrawRectangle(pen, 23 * u, 17 * u, 16 * u, 10 * u);
                g.DrawLine(pen, 28 * u, 31 * u, 34 * u, 31 * u);
                g.DrawLine(pen, 31 * u, 27 * u, 31 * u, 31 * u);
            }
            x = (int)(56 * u);
        }
        TextRenderer.DrawText(g, "SI Remote", title, new Rectangle(x, (int)(5 * u), Width - x, (int)(24 * u)), Color.White,
            TextFormatFlags.Left | TextFormatFlags.Bottom | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
        TextRenderer.DrawText(g, subtitle, small, new Rectangle(x, (int)(29 * u), Width - x, (int)(16 * u)), Color.FromArgb(0xD6, 0xE4, 0xFA),
            TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { title.Dispose(); small.Dispose(); }
        base.Dispose(disposing);
    }
}
