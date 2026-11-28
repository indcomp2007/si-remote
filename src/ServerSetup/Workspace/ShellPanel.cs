using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace SIRemote.Workspace;

/// <summary>The launcher panel. Centre layout (E2): a wide floating card that hides after an app opens. Side layout (E2b):
/// a slim panel at the left that can collapse to icons and stays visible.</summary>
internal sealed class PanelForm : Form
{
    readonly ShellController controller;
    readonly WorkspaceFile file;
    readonly bool side;
    readonly List<TileItem> apps;
    readonly List<TileItem> folders;

    readonly Font companyFont = WsColors.Font(13.5f, FontStyle.Bold);
    readonly Font welcomeFont = WsColors.Font(9.75f);
    readonly Font labelFont = WsColors.Font(8.5f, FontStyle.Bold);
    readonly Font footFont = WsColors.Font(8.5f);
    readonly Font sideHeaderFont = WsColors.Font(10f, FontStyle.Bold);

    readonly List<TileButton> appTiles = new();
    readonly List<SideRow> appRows = new();
    readonly ToolTip tip = new();

    // side layout state
    bool small;
    Panel? sideHeader, sideBody, sideFooter;
    Label? sideFoldersLabel;
    Label? sideEmpty;
    Panel? sideDivider;
    WsIconButton? chevron;
    readonly List<SideRow> sideFolderRows = new();
    SideRow? signOutRow;
    int sideContentHeight;

    public PanelForm(ShellController controller, WorkspaceFile file, bool side, List<TileItem> apps, List<TileItem> folders)
    {
        this.controller = controller;
        this.file = file;
        this.side = side;
        this.apps = apps;
        this.folders = folders;

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.None;
        TopMost = side;                 // the side panel stays visible; the centre panel floats and hides on launch
        BackColor = Color.White;
        Text = "SI Remote";
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);

        if (side) BuildSide(); else BuildCentre();
    }

    string PanelCompanyName => string.IsNullOrWhiteSpace(file.Company) ? "SI Remote" : file.Company;

    /// <summary>Positions the panel on the primary screen: centred (centre layout) or at the left edge (side layout).</summary>
    public void PlaceOnScreen()
    {
        var b = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1024, 768);
        if (side)
        {
            int availH = b.Height - 44;
            Top = b.Y + Math.Max(8, (availH - Height) / 2);
            Left = b.X + 14;
        }
        else
        {
            int availW = b.Width - 76;
            Left = b.X + Math.Max(8, (availW - Width) / 2);
            Top = b.Y + Math.Max(8, (b.Height - Height) / 2 - 20);
        }
    }

    public void UpdateRunning(HashSet<string> running)
    {
        try
        {
            foreach (var t in appTiles) t.ApplyRunning(running);
            foreach (var r in appRows) r.ApplyRunning(running);
        }
        catch { }
    }

    // ───────── centre layout (E2) ─────────

    void BuildCentre()
    {
        const int w = 664;
        var header = new Panel { Bounds = new Rectangle(0, 0, w, 80), BackColor = WsColors.Accent };
        header.Paint += PaintCentreHeader;

        var minimize = new WsIconButton("minimize") { Size = new Size(36, 36) };
        var signout = new WsIconButton("signout") { Size = new Size(36, 36) };
        minimize.Click += (_, _) => controller.HidePanel();
        signout.Click += (_, _) => controller.AskSignOut();
        signout.Location = new Point(w - 14 - 36, (80 - 36) / 2);
        minimize.Location = new Point(signout.Left - 4 - 36, (80 - 36) / 2);
        tip.SetToolTip(minimize, "Minimize");
        tip.SetToolTip(signout, "Sign out");
        header.Controls.Add(minimize);
        header.Controls.Add(signout);

        int footerH = file.ShowNotice ? 82 : 58;
        var footer = new Panel { BackColor = Color.White };
        footer.Paint += PaintCentreFooter;

        var body = new Panel { BackColor = WsColors.PanelBody, AutoScroll = true };

        int y = 18;
        int contentBottom;
        if (apps.Count > 0)
        {
            var lbl = SectionLabel("Apps");
            lbl.Location = new Point(24, y);
            body.Controls.Add(lbl);
            var grid = new TileGrid { Location = new Point(24, y + 24) };
            foreach (var a in apps) { var tb = new TileButton(a, controller.Launch); appTiles.Add(tb); grid.Controls.Add(tb); }
            grid.Relayout();
            body.Controls.Add(grid);
            y = grid.Bounds.Bottom + 18;
        }
        if (folders.Count > 0)
        {
            var lbl = SectionLabel("Folders");
            lbl.Location = new Point(24, y);
            body.Controls.Add(lbl);
            var grid = new TileGrid { Location = new Point(24, y + 24) };
            foreach (var f in folders) grid.Controls.Add(new TileButton(f, controller.Launch));
            grid.Relayout();
            body.Controls.Add(grid);
            y = grid.Bounds.Bottom + 20;
        }
        if (apps.Count == 0 && folders.Count == 0)
        {
            // Nothing has been chosen for this person yet: say so instead of showing an empty box.
            body.Controls.Add(new Label
            {
                Text = "Nothing has been added for you yet.\nAsk your administrator to add the programs you need.",
                Font = welcomeFont,
                ForeColor = WsColors.Muted,
                BackColor = WsColors.PanelBody,
                TextAlign = ContentAlignment.MiddleCenter,
                Bounds = new Rectangle(24, y, w - 48, 84),
            });
            y += 84 + 18;
        }
        contentBottom = y;
        body.AutoScrollMinSize = new Size(0, contentBottom);

        var workArea = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1024, 768);
        int maxBody = Math.Max(160, workArea.Height - 80 - footerH - 90);
        int bodyH = Math.Min(contentBottom, maxBody);

        int totalH = 80 + bodyH + footerH;
        ClientSize = new Size(w, totalH);
        header.Bounds = new Rectangle(0, 0, w, 80);
        body.Bounds = new Rectangle(0, 80, w, bodyH);
        footer.Bounds = new Rectangle(0, 80 + bodyH, w, footerH);
        Controls.Add(header);
        Controls.Add(body);
        Controls.Add(footer);

        using var rgn = WsGlyphs.Round(new Rectangle(0, 0, w, totalH), 10);
        Region = new Region(rgn);
    }

    void PaintCentreHeader(object? sender, PaintEventArgs e)
    {
        if (sender is not Control c) return;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        using (var grad = new LinearGradientBrush(new Point(0, 0), new Point(c.Width, 0), WsColors.AccentDark, WsColors.Accent))
            g.FillRectangle(grad, c.ClientRectangle);
        // 2.4: the company logo on its white plate; the drawn mark only when the logo resource is missing
        int tx = 80;
        var plateW = Theme.DrawLogoPlate(g, 22, 40, 32, 6, 10);
        if (plateW > 0) tx = 22 + plateW + 14;
        else
        {
            using (var logoPath = WsGlyphs.Round(new RectangleF(22, (80 - 44) / 2f, 44, 44), 10))
            using (var wb = new SolidBrush(Color.White)) g.FillPath(wb, logoPath);
            WsGlyphs.Draw(g, "logo", new RectangleF(22 + 10, (80 - 44) / 2f + 10, 24, 24), WsColors.Accent, 2f);
        }
        TextRenderer.DrawText(g, PanelCompanyName, companyFont, new Rectangle(tx, 20, c.Width - tx - 140, companyFont.Height), Color.White,
            TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, $"Welcome, {file.User}", welcomeFont, new Rectangle(tx, 20 + companyFont.Height + 2, c.Width - tx - 140, welcomeFont.Height), WsColors.WelcomeText,
            TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }

    void PaintCentreFooter(object? sender, PaintEventArgs e)
    {
        if (sender is not Control c) return;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        using (var lp = new Pen(WsColors.Line)) g.DrawLine(lp, 0, 0, c.Width, 0);
        int rowY = 12;
        using (var dot = new SolidBrush(WsColors.Green)) g.FillEllipse(dot, 22, rowY + 4, 8, 8);
        TextRenderer.DrawText(g, "Connected through SI Remote", footFont, new Point(22 + 14, rowY), WsColors.Muted, TextFormatFlags.NoPadding);
        var right = "Need something else? Ask your administrator.";
        int rw = TextRenderer.MeasureText(g, right, footFont, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding).Width;
        TextRenderer.DrawText(g, right, footFont, new Point(c.Width - 22 - rw, rowY), WsColors.Muted, TextFormatFlags.NoPadding);
        if (file.ShowNotice)
        {
            int ny = rowY + footFont.Height + 8;
            WsGlyphs.Draw(g, "info", new RectangleF(22, ny, 13, 13), Color.FromArgb(0x6B, 0x6B, 0x67), 2f);
            TextRenderer.DrawText(g, "Your use of this server is recorded.", footFont, new Point(22 + 18, ny), Color.FromArgb(0x6B, 0x6B, 0x67), TextFormatFlags.NoPadding);
        }
    }

    // ───────── side layout (E2b) ─────────

    void BuildSide()
    {
        sideHeader = new Panel { BackColor = WsColors.Accent };
        sideHeader.Paint += PaintSideHeader;
        chevron = new WsIconButton("chevron-left") { Size = new Size(32, 32) };
        chevron.Click += (_, _) => ToggleCollapse();
        tip.SetToolTip(chevron, "Collapse panel");
        sideHeader.Controls.Add(chevron);

        sideBody = new Panel { BackColor = Color.White, AutoScroll = true };
        foreach (var a in apps) { var r = new SideRow(a, () => controller.Launch(a)); appRows.Add(r); sideBody.Controls.Add(r); }
        sideFoldersLabel = SectionLabel("Folders");
        sideBody.Controls.Add(sideFoldersLabel);
        sideDivider = new Panel { BackColor = WsColors.Line, Height = 1 };
        sideBody.Controls.Add(sideDivider);
        foreach (var f in folders) { var r = new SideRow(f, () => controller.Launch(f)); sideFolderRows.Add(r); sideBody.Controls.Add(r); }
        if (apps.Count == 0 && folders.Count == 0)
        {
            sideEmpty = new Label
            {
                Text = "Nothing has been added for you yet. Ask your administrator.",
                Font = footFont,
                ForeColor = WsColors.Muted,
                BackColor = Color.White,
                TextAlign = ContentAlignment.TopLeft,
            };
            sideBody.Controls.Add(sideEmpty);
        }

        sideFooter = new Panel { BackColor = Color.White };
        signOutRow = new SideRow("Sign out", "signout", controller.AskSignOut, true);
        sideFooter.Controls.Add(signOutRow);

        Controls.Add(sideHeader);
        Controls.Add(sideBody);
        Controls.Add(sideFooter);

        LayoutSide();
    }

    void ToggleCollapse()
    {
        small = !small;
        chevron!.GlyphName = small ? "chevron-right" : "chevron-left";
        tip.SetToolTip(chevron, small ? "Expand panel" : "Collapse panel");
        LayoutSide();
        controller.PlacePanel();
    }

    void LayoutSide()
    {
        int w = small ? 64 : 212;
        int headerH = 44, footerH = 52;

        int sectionGap = small ? 17 : (folders.Count > 0 ? 30 : 4);
        sideContentHeight = 8 + appRows.Count * 44 + sectionGap + sideFolderRows.Count * 44 + 4;
        if (sideEmpty is not null) sideContentHeight = small ? 16 : 100;   // room for the "nothing here yet" text

        var workArea = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1024, 768);
        int maxBody = Math.Max(120, workArea.Height - headerH - footerH - 60);
        int bodyH = Math.Min(sideContentHeight, maxBody);
        bool willScroll = sideContentHeight > bodyH;
        int rowW = w - 12 - (willScroll ? 16 : 0);   // leave room for the scrollbar when the body scrolls

        int y = 8;
        foreach (var r in appRows) { r.Collapsed = small; r.SetBounds(6, y, rowW, 44); y += 44; }
        if (small)
        {
            sideFoldersLabel!.Visible = false;
            sideDivider!.Visible = true;
            sideDivider.SetBounds(8, y + 8, w - 16, 1);
            y += 17;
        }
        else
        {
            sideDivider!.Visible = false;
            sideFoldersLabel!.Visible = folders.Count > 0;
            if (folders.Count > 0) { sideFoldersLabel.Location = new Point(10, y + 10); y += 30; }
            else y += 4;
        }
        foreach (var r in sideFolderRows) { r.Collapsed = small; r.SetBounds(6, y, rowW, 44); y += 44; }
        if (sideEmpty is not null)
        {
            sideEmpty.Visible = !small;
            sideEmpty.SetBounds(12, 12, w - 24, 80);
        }

        sideBody!.AutoScrollMinSize = new Size(0, sideContentHeight);

        int totalH = headerH + bodyH + footerH;
        ClientSize = new Size(w, totalH);
        sideHeader!.Bounds = new Rectangle(0, 0, w, headerH);
        sideBody.Bounds = new Rectangle(0, headerH, w, bodyH);
        sideFooter!.Bounds = new Rectangle(0, headerH + bodyH, w, footerH);

        chevron!.Location = new Point(w - 32 - 6, (headerH - 32) / 2);
        signOutRow!.Collapsed = small;
        signOutRow.SetBounds(6, (footerH - 44) / 2, rowW, 44);

        using (var rgn = WsGlyphs.Round(new Rectangle(0, 0, w, totalH), 12))
        {
            var old = Region;
            Region = new Region(rgn);
            old?.Dispose();
        }
        sideHeader.Invalidate();
    }

    void PaintSideHeader(object? sender, PaintEventArgs e)
    {
        if (sender is not Control c) return;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        using (var grad = new LinearGradientBrush(new Point(0, 0), new Point(Math.Max(1, c.Width), 0), WsColors.AccentDark, WsColors.Accent))
            g.FillRectangle(grad, c.ClientRectangle);
        if (!small)
        {
            // 2.4: the company logo on its white plate; the drawn mark only when the logo resource is missing
            int tx = 46;
            var plateW = Theme.DrawLogoPlate(g, 12, 22, 22, 4, 7);
            if (plateW > 0) tx = 12 + plateW + 10;
            else
            {
                using (var logoPath = WsGlyphs.Round(new RectangleF(12, (44 - 26) / 2f, 26, 26), 7))
                using (var wb = new SolidBrush(Color.White)) g.FillPath(wb, logoPath);
                WsGlyphs.Draw(g, "logo", new RectangleF(12 + 5, (44 - 26) / 2f + 5, 16, 16), WsColors.Accent, 2f);
            }
            TextRenderer.DrawText(g, PanelCompanyName, sideHeaderFont, new Rectangle(tx, 0, c.Width - tx - 40, 44), Color.White,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }
    }

    Label SectionLabel(string text) => new()
    {
        Text = text.ToUpperInvariant(),
        AutoSize = true,
        Font = labelFont,
        ForeColor = WsColors.Muted,
        BackColor = side ? Color.White : WsColors.PanelBody,
        Margin = Padding.Empty,
    };

    /// <summary>Alt+F4 must not close the launcher for good (then the Apps button would stop working until the next sign-in):
    /// the centre panel is only hidden, the side panel stays where it is.</summary>
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            if (!side) controller.HidePanel();
            return;
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            tip.Dispose();
            companyFont.Dispose();
            welcomeFont.Dispose();
            labelFont.Dispose();
            footFont.Dispose();
            sideHeaderFont.Dispose();
        }
        base.Dispose(disposing);
    }
}
