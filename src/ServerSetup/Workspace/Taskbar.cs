using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace SIRemote.Workspace;

/// <summary>A button on the workspace taskbar: the Apps button, one per open window, or Sign out.</summary>
internal sealed class TaskbarButton : Control
{
    readonly bool vertical;
    readonly bool isWindow;
    readonly bool isSignOut;
    readonly Font font;

    public string Glyph { get; set; } = "";
    public Icon? WinIcon { get; set; }
    public bool Highlight { get; set; }
    public Action? Picked { get; set; }
    bool hover;

    public TaskbarButton(bool vertical, bool isWindow, bool isSignOut)
    {
        this.vertical = vertical;
        this.isWindow = isWindow;
        this.isSignOut = isSignOut;
        font = WsColors.Font(8.25f);
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        Cursor = Cursors.Hand;
        BackColor = WsColors.Taskbar;
    }

    public int MeasureWidth(string label)
    {
        int tw = TextRenderer.MeasureText(label, font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding).Width;
        return Math.Min(190, 14 + 18 + 8 + tw + 14);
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
        try { Picked?.Invoke(); } catch (Exception ex) { try { Log.Write($"workspace: taskbar click failed: {ex.Message}"); } catch { } }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        using (var bg = new SolidBrush(WsColors.Taskbar)) g.FillRectangle(bg, ClientRectangle);

        Color back = Color.Transparent;
        if (Highlight) back = Color.FromArgb(46, 255, 255, 255);
        else if (hover) back = isSignOut ? Color.FromArgb(150, 180, 35, 24) : Color.FromArgb(30, 255, 255, 255);
        if (back != Color.Transparent)
        {
            using var b = new SolidBrush(back);
            using var p = WsGlyphs.Round(new Rectangle(1, 1, Width - 3, Height - 3), 8);
            g.FillPath(b, p);
        }

        if (isWindow)
        {
            using var run = new SolidBrush(WsColors.Run);
            if (vertical) { using var rp = WsGlyphs.Round(new Rectangle(0, 14, 3, Height - 28), 1.5f); g.FillPath(run, rp); }
            else { using var rp = WsGlyphs.Round(new Rectangle(12, Height - 3, Width - 24, 3), 1.5f); g.FillPath(run, rp); }
        }

        if (vertical)
        {
            var iconBox = new Rectangle((Width - 24) / 2, 8, 24, 24);
            DrawIconOrGlyph(g, iconBox, 24);
            var labelRect = new Rectangle(2, 36, Width - 4, Height - 38);
            TextRenderer.DrawText(g, Text, font, labelRect, Color.White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.EndEllipsis | TextFormatFlags.WordEllipsis | TextFormatFlags.NoPadding);
        }
        else
        {
            var iconBox = new Rectangle(14, (Height - 18) / 2, 18, 18);
            DrawIconOrGlyph(g, iconBox, 18);
            var labelRect = new Rectangle(14 + 18 + 8, 0, Width - (14 + 18 + 8) - 10, Height);
            TextRenderer.DrawText(g, Text, font, labelRect, Color.White,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }

        if (Focused)
        {
            using var fp = new Pen(Color.White, 2) { Alignment = PenAlignment.Inset };
            g.DrawRectangle(fp, 2, 2, Width - 5, Height - 5);
        }
    }

    void DrawIconOrGlyph(Graphics g, Rectangle box, int size)
    {
        if (WinIcon is not null)
        {
            try { g.DrawIcon(WinIcon, new Rectangle(box.X, box.Y, size, size)); return; }
            catch { }
        }
        var glyph = Glyph.Length > 0 ? Glyph : "apps";
        WsGlyphs.Draw(g, glyph, new RectangleF(box.X, box.Y, box.Width, box.Height), Color.White, 1.8f);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { font.Dispose(); WinIcon?.Dispose(); }
        base.Dispose(disposing);
    }
}

/// <summary>The taskbar: an application bar on the right edge (centre layout) or the bottom edge (side layout).
/// Shows the Apps button, one button per open window, a connected tray glyph, the clock and Sign out.</summary>
internal sealed class TaskbarForm : Form
{
    readonly bool vertical;             // true = right edge (centre layout), false = bottom edge (side layout)
    readonly bool showNotice;           // "Your use of this server is recorded." (the administrator can switch it off)
    readonly Action onApps;
    readonly Action onSignOut;
    readonly Font clockFont = WsColors.Font(9.75f, FontStyle.Bold);
    readonly Font dateFont = WsColors.Font(8.25f);
    readonly Font recFont = WsColors.Font(8.25f);
    readonly ToolTip tip = new();

    readonly TaskbarButton? appsButton;
    readonly TaskbarButton? signOutButton;
    readonly Control trayGlyph;
    readonly List<IntPtr> order = new();
    readonly Dictionary<IntPtr, TaskbarButton> windowButtons = new();

    System.Windows.Forms.Timer? windowTimer;
    System.Windows.Forms.Timer? clockTimer;

    uint appBarMsg;
    bool appBarRegistered;
    bool workAreaSet;
    bool sessionEnding;
    IntPtr lastAppForeground;           // the program window that was in front before the taskbar was used (for "click again to minimise")
    string clockText = "";
    string dateText = "";

    const int RightWidth = 76;
    const int BottomHeight = 44;
    const int WM_MOUSEACTIVATE = 0x0021;

    public TaskbarForm(bool vertical, bool showNotice, Action onApps, Action onSignOut)
    {
        this.vertical = vertical;
        this.showNotice = showNotice;
        this.onApps = onApps;
        this.onSignOut = onSignOut;

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = WsColors.Taskbar;
        Text = "SI Remote";
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

        trayGlyph = new TrayGlyph();
        tip.SetToolTip(trayGlyph, vertical && showNotice
            ? "Connected through SI Remote. Your use of this server is recorded."
            : "Connected through SI Remote");
        Controls.Add(trayGlyph);

        if (vertical)
        {
            appsButton = new TaskbarButton(true, false, false) { Glyph = "apps", Text = "Apps", Picked = onApps };
            tip.SetToolTip(appsButton, "Apps");
            Controls.Add(appsButton);

            signOutButton = new TaskbarButton(true, false, true) { Glyph = "signout", Text = "Sign out", Picked = onSignOut };
            tip.SetToolTip(signOutButton, "Sign out");
            Controls.Add(signOutButton);
        }
    }

    public void SetAppsActive(bool active)
    {
        if (appsButton is null || appsButton.Highlight == active) return;
        appsButton.Highlight = active;
        appsButton.Invalidate();
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        UpdateClock();
        PlaceOnEdge();
        RefreshWindows();
        windowTimer = new System.Windows.Forms.Timer { Interval = 700 };
        windowTimer.Tick += (_, _) => RefreshWindows();
        windowTimer.Start();
        clockTimer = new System.Windows.Forms.Timer { Interval = 15000 };
        clockTimer.Tick += (_, _) => { UpdateClock(); Invalidate(); };
        clockTimer.Start();
    }

    /// <summary>Re-registers the edge rectangle (after a screen-size change / Remote Desktop reconnect).</summary>
    public void ReassertEdge()
    {
        try { PlaceOnEdge(); DoLayout(); } catch (Exception ex) { try { Log.Write($"workspace: taskbar re-place failed: {ex.Message}"); } catch { } }
    }

    void PlaceOnEdge()
    {
        var screen = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1024, 768);
        if (!appBarRegistered)
        {
            appBarMsg = WsNative.RegisterWindowMessageW("SIRemoteWorkspaceAppBar");
            var reg = new WsNative.APPBARDATA
            {
                cbSize = (uint)Marshal.SizeOf<WsNative.APPBARDATA>(),
                hWnd = Handle,
                uCallbackMessage = appBarMsg,
            };
            WsNative.SHAppBarMessage(WsNative.ABM_NEW, ref reg);
            appBarRegistered = true;
        }

        var abd = new WsNative.APPBARDATA
        {
            cbSize = (uint)Marshal.SizeOf<WsNative.APPBARDATA>(),
            hWnd = Handle,
            uEdge = vertical ? WsNative.ABE_RIGHT : WsNative.ABE_BOTTOM,
        };
        abd.rc = vertical
            ? new WsNative.RECT { Left = screen.Right - RightWidth, Top = screen.Top, Right = screen.Right, Bottom = screen.Bottom }
            : new WsNative.RECT { Left = screen.Left, Top = screen.Bottom - BottomHeight, Right = screen.Right, Bottom = screen.Bottom };

        WsNative.SHAppBarMessage(WsNative.ABM_QUERYPOS, ref abd);
        if (vertical) abd.rc.Left = abd.rc.Right - RightWidth;
        else abd.rc.Top = abd.rc.Bottom - BottomHeight;
        WsNative.SHAppBarMessage(WsNative.ABM_SETPOS, ref abd);

        Bounds = new Rectangle(abd.rc.Left, abd.rc.Top, abd.rc.Right - abd.rc.Left, abd.rc.Bottom - abd.rc.Top);

        // Nobody answers the app-bar messages above when Explorer is not the shell, so the screen area that maximised programs may
        // use is set here as well. Without it they would reach under the taskbar and hide their own buttons and scroll bar.
        WsNative.SetWorkArea(new WsNative.RECT
        {
            Left = screen.Left,
            Top = screen.Top,
            Right = vertical ? abd.rc.Left : screen.Right,
            Bottom = vertical ? screen.Bottom : abd.rc.Top,
        });
        workAreaSet = true;
    }

    void UpdateClock()
    {
        var now = DateTime.Now;
        clockText = now.ToString("h:mm tt").ToLowerInvariant();
        dateText = now.ToString("d MMM");
    }

    void RefreshWindows()
    {
        try
        {
            var wins = WsNative.AppWindows();
            var fg = WsNative.Foreground();
            if (fg != IntPtr.Zero && wins.Exists(x => x.Handle == fg)) lastAppForeground = fg;
            var present = new HashSet<IntPtr>();
            foreach (var w in wins)
            {
                present.Add(w.Handle);
                if (!windowButtons.TryGetValue(w.Handle, out var btn))
                {
                    var handle = w.Handle;
                    btn = new TaskbarButton(vertical, true, false)
                    {
                        Text = ShortTitle(w.Title),
                        WinIcon = WsNative.WindowIcon(handle),
                        Picked = () => ToggleWindow(handle),
                    };
                    tip.SetToolTip(btn, w.Title);
                    windowButtons[handle] = btn;
                    order.Add(handle);
                    Controls.Add(btn);
                }
                else
                {
                    var shortTitle = ShortTitle(w.Title);
                    if (btn.Text != shortTitle) { btn.Text = shortTitle; tip.SetToolTip(btn, w.Title); btn.Invalidate(); }
                }
                bool hl = w.Handle == fg;
                if (btn.Highlight != hl) { btn.Highlight = hl; btn.Invalidate(); }
            }

            for (int i = order.Count - 1; i >= 0; i--)
            {
                var h = order[i];
                if (present.Contains(h)) continue;
                if (windowButtons.TryGetValue(h, out var gone)) { Controls.Remove(gone); gone.Dispose(); windowButtons.Remove(h); }
                order.RemoveAt(i);
            }
            DoLayout();
        }
        catch (Exception ex) { try { Log.Write($"workspace: taskbar refresh failed: {ex.Message}"); } catch { } }
    }

    /// <summary>A click on a program's button: minimise that program when it is the one in front, otherwise bring it to the front.
    /// The taskbar itself becomes the active window when it is clicked, so "the one in front" is the program that was in front just before.</summary>
    void ToggleWindow(IntPtr handle)
    {
        if (lastAppForeground == handle)
        {
            lastAppForeground = IntPtr.Zero;
            WsNative.Minimize(handle);
        }
        else WsNative.Activate(handle);
    }

    static string ShortTitle(string title)
    {
        var t = title.Trim();
        int dash = t.LastIndexOf(" - ", StringComparison.Ordinal);
        if (dash > 0 && t.Length - dash <= 28) t = t[(dash + 3)..];
        return t.Length > 40 ? t[..40] : t;
    }

    void DoLayout()
    {
        if (vertical) LayoutVertical(); else LayoutHorizontal();
    }

    void LayoutVertical()
    {
        const int pad = 6;
        int w = Width - pad * 2;
        int y = 8;
        if (appsButton is not null) { appsButton.SetBounds(pad, y, w, 60); y += 60 + 8; }
        int sepY = y; y += 10;                       // room for the drawn separator
        int bottom = Height - 8;
        if (signOutButton is not null) { signOutButton.SetBounds(pad, bottom - 60, w, 60); bottom -= 60 + 6; }
        trayGlyph.SetBounds(pad, bottom - 60, w, 24); // tray above the clock (clock painted under it)
        int clockBottom = bottom;
        int areaBottom = clockBottom - 60;           // leave space for tray + clock painting
        int maxVisible = Math.Max(0, (areaBottom - y) / 64);
        PlaceWindowButtons(y, 0, 60, 4, true, maxVisible);
        appBarSeparatorY = sepY;
        Invalidate();
    }

    void LayoutHorizontal()
    {
        const int padL = 8, padR = 10;
        int clockW = 64;
        int recW = showNotice ? TextRenderer.MeasureText("Your use of this server is recorded.", recFont).Width : 0;
        int clockX = Width - padR - clockW;
        int trayX = clockX - 14 - 18;
        int recX = trayX - 10 - recW;
        trayGlyph.SetBounds(trayX, (Height - 18) / 2, 18, 18);
        recTextX = showNotice ? recX : 0;
        int available = recX - padL - 8;
        int maxVisible = available <= 0 ? 0 : available / (120 + 6);
        PlaceWindowButtons(padL, (Height - 36) / 2, 36, 6, false, maxVisible);
        Invalidate();
    }

    int appBarSeparatorY;
    int recTextX;

    void PlaceWindowButtons(int start, int cross, int size, int gap, bool vert, int maxVisible)
    {
        int shown = 0;
        int pos = start;
        foreach (var h in order)
        {
            if (!windowButtons.TryGetValue(h, out var btn)) continue;
            if (shown >= maxVisible) { btn.Visible = false; continue; }
            btn.Visible = true;
            if (vert)
            {
                btn.SetBounds(6, pos, Width - 12, size);
                pos += size + gap;
            }
            else
            {
                int bw = btn.MeasureWidth(btn.Text);
                btn.SetBounds(pos, cross, bw, size);
                pos += bw + gap;
            }
            shown++;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        using (var bg = new SolidBrush(WsColors.Taskbar)) g.FillRectangle(bg, ClientRectangle);

        if (vertical)
        {
            using var sep = new Pen(Color.FromArgb(36, 255, 255, 255));
            g.DrawLine(sep, 12, appBarSeparatorY + 2, Width - 12, appBarSeparatorY + 2);
            int clockY = trayGlyph.Bottom + 6;
            TextRenderer.DrawText(g, clockText, clockFont, new Rectangle(0, clockY, Width, clockFont.Height), Color.White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, dateText, dateFont, new Rectangle(0, clockY + clockFont.Height, Width, dateFont.Height), WsColors.TrayText,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
        }
        else
        {
            int clockW = 64;
            int clockX = Width - 10 - clockW;
            TextRenderer.DrawText(g, clockText, clockFont, new Rectangle(clockX, 4, clockW, clockFont.Height), Color.White,
                TextFormatFlags.Right | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, dateText, dateFont, new Rectangle(clockX, 4 + clockFont.Height, clockW, dateFont.Height), WsColors.TrayText,
                TextFormatFlags.Right | TextFormatFlags.NoPadding);
            if (recTextX > 0)
                TextRenderer.DrawText(g, "Your use of this server is recorded.", recFont, new Rectangle(recTextX, 0, Width, Height), WsColors.TrayText,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (appBarRegistered && appBarMsg != 0 && (uint)m.Msg == appBarMsg)
        {
            if (m.WParam.ToInt64() == 0x1 /* ABN_POSCHANGED */) { try { PlaceOnEdge(); DoLayout(); } catch { } }
            return;
        }
        if (m.Msg == WsNative.WM_QUERYENDSESSION) { m.Result = new IntPtr(1); return; }
        if (m.Msg == WsNative.WM_ENDSESSION) { sessionEnding = m.WParam != IntPtr.Zero; m.Result = IntPtr.Zero; return; }
        if (m.Msg == WM_MOUSEACTIVATE)
        {
            // Just before the click makes the taskbar the active window: remember which program was in front.
            var front = WsNative.Foreground();
            if (front != IntPtr.Zero && front != Handle) lastAppForeground = front;
        }
        base.WndProc(ref m);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Alt+F4 must not close the taskbar: the Apps and Sign out buttons would be gone until the next sign-in.
        if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; return; }
        RemoveAppBar();
        base.OnFormClosing(e);
    }

    void RemoveAppBar()
    {
        if (workAreaSet)
        {
            workAreaSet = false;
            if (!sessionEnding)
            {
                try
                {
                    var screen = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1024, 768);
                    WsNative.SetWorkArea(new WsNative.RECT { Left = screen.Left, Top = screen.Top, Right = screen.Right, Bottom = screen.Bottom });
                }
                catch { }
            }
        }
        if (!appBarRegistered) return;
        try
        {
            var abd = new WsNative.APPBARDATA { cbSize = (uint)Marshal.SizeOf<WsNative.APPBARDATA>(), hWnd = Handle };
            WsNative.SHAppBarMessage(WsNative.ABM_REMOVE, ref abd);
        }
        catch { }
        appBarRegistered = false;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            RemoveAppBar();
            windowTimer?.Dispose();
            clockTimer?.Dispose();
            tip.Dispose();
            clockFont.Dispose();
            dateFont.Dispose();
            recFont.Dispose();
        }
        base.Dispose(disposing);
    }
}

/// <summary>The small connected-to-SI-Remote glyph in the tray area (shows a tooltip, no action).</summary>
internal sealed class TrayGlyph : Control
{
    public TrayGlyph()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        BackColor = WsColors.Taskbar;
        Size = new Size(18, 18);
        TabStop = false;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        using (var bg = new SolidBrush(WsColors.Taskbar)) g.FillRectangle(bg, ClientRectangle);
        float s = Math.Min(Width, Height);
        WsGlyphs.Draw(g, "wifi", new RectangleF((Width - s) / 2f, (Height - s) / 2f, s, s), WsColors.TrayText, 2f);
    }
}
