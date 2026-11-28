using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace SIRemote.Workspace;

/// <summary>One thing a person can open from the workspace: an app tile or a folder tile.</summary>
internal sealed class TileItem
{
    public string Id = "";
    public string Name = "";
    public bool IsFolder;
    public string Path = "";        // the .exe (apps) or the mapped drive root like "Z:\" (folders)
    public string Args = "";
    public string Ini = "";
    public string AccessText = "";  // folders: "Read and write" / "Read only"
    public int PaletteIndex;        // 0..2, cycles the board tile colours
    public bool Running;            // apps: a process of this exe runs in this session
}

/// <summary>Lays out fixed-size tiles in a fixed number of columns and reports its own height.</summary>
internal sealed class TileGrid : Panel
{
    public int Columns { get; set; } = 3;
    public int TileW { get; set; } = 188;
    public int TileH { get; set; } = 122;
    public int Gap { get; set; } = 16;

    public TileGrid()
    {
        Margin = new Padding(0, 0, 0, 20);
        AutoSize = false;
        BackColor = WsColors.PanelBody;
    }

    public void Relayout() => PerformLayout();

    protected override void OnLayout(LayoutEventArgs levent)
    {
        int x = 0, y = 0, col = 0;
        foreach (Control c in Controls)
        {
            c.SetBounds(x, y, TileW, TileH);
            col++;
            if (col >= Columns) { col = 0; x = 0; y += TileH + Gap; }
            else x += TileW + Gap;
        }
        int usedRows = Controls.Count == 0 ? 0 : (Controls.Count + Columns - 1) / Columns;
        Width = Columns * TileW + (Columns - 1) * Gap;
        Height = usedRows == 0 ? 0 : usedRows * TileH + (usedRows - 1) * Gap;
        base.OnLayout(levent);
    }
}

/// <summary>A workspace tile (centre layout): rounded icon square, name, and a sub-line.</summary>
internal sealed class TileButton : Control
{
    readonly TileItem item;
    readonly Action<TileItem> pick;
    readonly Font nameFont = WsColors.Font(10.5f, FontStyle.Bold);
    readonly Font subFont = WsColors.Font(9f);
    readonly Font iniFont = WsColors.Font(13f, FontStyle.Bold);
    bool hover;

    public TileButton(TileItem item, Action<TileItem> pick)
    {
        this.item = item;
        this.pick = pick;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        Cursor = Cursors.Hand;
        BackColor = WsColors.PanelBody;
        Size = new Size(188, 122);
        AccessibleName = item.Name;
    }

    public void SetRunning(bool running)
    {
        if (item.Running == running) return;
        item.Running = running;
        Invalidate();
    }

    /// <summary>Marks the tile "Running" when a process of its exe (by base name) is in the running set.</summary>
    public void ApplyRunning(HashSet<string> running)
    {
        if (item.IsFolder) return;
        var name = string.IsNullOrEmpty(item.Path) ? "" : Path.GetFileNameWithoutExtension(item.Path);
        SetRunning(name.Length > 0 && running.Contains(name));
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

    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        try { pick(item); } catch (Exception ex) { try { Log.Write($"workspace: tile '{item.Name}' click failed: {ex.Message}"); } catch { } }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        using (var bb = new SolidBrush(BackColor)) g.FillRectangle(bb, ClientRectangle);
        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using (var path = WsGlyphs.Round(rect, 10))
        {
            using (var b = new SolidBrush(Color.White)) g.FillPath(b, path);
            using (var p = new Pen(hover ? WsColors.Accent : WsColors.TileBorder)) g.DrawPath(p, path);
        }

        var pair = item.IsFolder ? TileIcons.FolderColours : TileIcons.Palette[item.PaletteIndex % TileIcons.Palette.Length];
        Color bg = pair.Bg, fg = pair.Fg;
        var iconRect = new Rectangle((Width - 52) / 2, 18, 52, 52);
        using (var ib = new SolidBrush(bg))
        using (var ip = WsGlyphs.Round(iconRect, 12))
            g.FillPath(ib, ip);

        if (item.IsFolder)
        {
            WsGlyphs.Draw(g, "folder", new RectangleF(iconRect.X + 12, iconRect.Y + 12, 28, 28), fg, 1.7f);
        }
        else
        {
            var bmp = TileIcons.Get(item.Path);
            if (bmp is not null) g.DrawImage(bmp, iconRect);
            else TextRenderer.DrawText(g, Badge(item), iniFont, iconRect, fg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        var nameRect = new Rectangle(8, iconRect.Bottom + 10, Width - 16, nameFont.Height + 2);
        TextRenderer.DrawText(g, item.Name, nameFont, nameRect, WsColors.Ink,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        string sub = item.IsFolder ? item.AccessText : (item.Running ? "Running" : "");
        if (sub.Length > 0)
        {
            var subRect = new Rectangle(8, nameRect.Bottom + 1, Width - 16, subFont.Height + 2);
            TextRenderer.DrawText(g, sub, subFont, subRect, item.Running && !item.IsFolder ? WsColors.Green : WsColors.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }

        if (Focused)
        {
            using var fp = new Pen(WsColors.Accent, 2) { Alignment = PenAlignment.Inset };
            using var fpath = WsGlyphs.Round(new Rectangle(2, 2, Width - 5, Height - 5), 9);
            g.DrawPath(fp, fpath);
        }
    }

    static string Badge(TileItem item)
    {
        if (!string.IsNullOrWhiteSpace(item.Ini)) return item.Ini.Length > 2 ? item.Ini[..2] : item.Ini;
        var name = item.Name.Trim();
        return name.Length == 0 ? "?" : name[..1].ToUpperInvariant();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { nameFont.Dispose(); subFont.Dispose(); iniFont.Dispose(); }
        base.Dispose(disposing);
    }
}

/// <summary>A workspace row (side layout): small icon, name and a running dot, collapsible to an icon only.</summary>
internal sealed class SideRow : Control
{
    readonly TileItem? item;
    readonly Action? pick;
    readonly string glyphOverride;
    readonly bool signOut;
    readonly Font nameFont = WsColors.Font(10f, FontStyle.Bold);
    readonly Font badgeFont = WsColors.Font(8.5f, FontStyle.Bold);
    bool hover;
    bool collapsed;

    public SideRow(TileItem item, Action pick)
    {
        this.item = item;
        this.pick = pick;
        glyphOverride = "";
        Init(item.Name);
    }

    /// <summary>A fixed row such as "Sign out".</summary>
    public SideRow(string label, string glyph, Action pick, bool signOut)
    {
        item = null;
        this.pick = pick;
        glyphOverride = glyph;
        this.signOut = signOut;
        Init(label);
    }

    string label = "";

    void Init(string text)
    {
        label = text;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        Cursor = Cursors.Hand;
        BackColor = Color.White;
        Height = 44;
        AccessibleName = text;
    }

    public bool Collapsed { get => collapsed; set { collapsed = value; Invalidate(); } }

    public void SetRunning(bool running)
    {
        if (item is null || item.Running == running) return;
        item.Running = running;
        Invalidate();
    }

    /// <summary>Marks the row "running" (green dot) when a process of its exe is in the running set.</summary>
    public void ApplyRunning(HashSet<string> running)
    {
        if (item is null || item.IsFolder) return;
        var name = string.IsNullOrEmpty(item.Path) ? "" : Path.GetFileNameWithoutExtension(item.Path);
        SetRunning(name.Length > 0 && running.Contains(name));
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

    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        try { pick?.Invoke(); } catch (Exception ex) { try { Log.Write($"workspace: row '{label}' click failed: {ex.Message}"); } catch { } }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        using (var bb = new SolidBrush(BackColor)) g.FillRectangle(bb, ClientRectangle);
        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        if (hover)
        {
            using var hb = new SolidBrush(signOut ? Color.FromArgb(0xFB, 0xEA, 0xE8) : Color.FromArgb(0xEA, 0xF1, 0xF8));
            using var hp = WsGlyphs.Round(rect, 8);
            g.FillPath(hb, hp);
        }

        int iconLeft = collapsed ? (Width - 32) / 2 : 6;
        var iconRect = new Rectangle(iconLeft, (Height - 32) / 2, 32, 32);
        Color bg, fg;
        if (signOut) { bg = Color.FromArgb(0xFB, 0xEA, 0xE8); fg = WsColors.Error; }
        else
        {
            var pair = item is { IsFolder: true } ? TileIcons.FolderColours : TileIcons.Palette[(item?.PaletteIndex ?? 0) % TileIcons.Palette.Length];
            bg = pair.Bg;
            fg = pair.Fg;
        }

        using (var ib = new SolidBrush(bg)) using (var ip = WsGlyphs.Round(iconRect, 8)) g.FillPath(ib, ip);
        var glyphBox = new RectangleF(iconRect.X + 7, iconRect.Y + 7, 18, 18);
        if (glyphOverride.Length > 0) WsGlyphs.Draw(g, glyphOverride, glyphBox, fg, 1.8f);
        else if (item is { IsFolder: true }) WsGlyphs.Draw(g, "folder", glyphBox, fg, 1.8f);
        else
        {
            var bmp = item is null ? null : TileIcons.Get(item.Path);
            if (bmp is not null) g.DrawImage(bmp, new Rectangle(iconRect.X + 3, iconRect.Y + 3, 26, 26));
            else TextRenderer.DrawText(g, BadgeText(), badgeFont, iconRect, fg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        if (!collapsed)
        {
            var nameRect = new Rectangle(iconRect.Right + 10, 0, Width - iconRect.Right - 10 - 14, Height);
            TextRenderer.DrawText(g, label, nameFont, nameRect, signOut ? Color.FromArgb(0x9F, 0x1C, 0x12) : WsColors.Ink,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            if (item is { Running: true })
            {
                using var dot = new SolidBrush(WsColors.Green);
                g.FillEllipse(dot, Width - 14, (Height - 8) / 2, 8, 8);
            }
        }

        if (Focused)
        {
            using var fp = new Pen(WsColors.Accent, 2) { Alignment = PenAlignment.Inset };
            using var fpath = WsGlyphs.Round(new Rectangle(2, 2, Width - 5, Height - 5), 7);
            g.DrawPath(fp, fpath);
        }
    }

    string BadgeText()
    {
        if (item is null) return "?";
        if (!string.IsNullOrWhiteSpace(item.Ini)) return item.Ini.Length > 2 ? item.Ini[..2] : item.Ini;
        return item.Name.Length == 0 ? "?" : item.Name[..1].ToUpperInvariant();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { nameFont.Dispose(); badgeFont.Dispose(); }
        base.Dispose(disposing);
    }
}
