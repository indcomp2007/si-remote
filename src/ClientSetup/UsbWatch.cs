using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text;

namespace SIRemote;

/// <summary>
/// Hidden per-user helper (SIRemote.exe --usb-watch, started at every sign-in). When a USB drive is plugged in while USB drives on
/// this PC are blocked or read only, it shows <see cref="UsbToast"/> for 6 seconds.
/// It is a hidden top-level window rather than a message-only one: Windows sends "a device was added" and "a drive arrived" only
/// to top-level windows. Two signals are used, because a blocked drive never gets a drive letter (its driver does not start):
/// a new USB mass-storage device appearing (both modes), and a new removable drive letter (read only; also a card put into a reader).
/// </summary>
internal sealed class UsbWatchWindow : NativeWindow, IDisposable
{
    const int WmDeviceChange = 0x0219;
    const int DbtDevNodesChanged = 0x0007;
    const int DbtDeviceArrival = 0x8000;
    const int DbtDevTypVolume = 0x00000002;
    const int DbtfNet = 0x0002;
    const int WsPopup = unchecked((int)0x80000000);
    const int WsExToolWindow = 0x00000080;

    const int CmGetIdListFilterEnumerator = 0x00000001;
    const int CmGetIdListFilterPresent = 0x00000100;
    const int CmDrpCompatibleIds = 0x00000003;
    const int CrSuccess = 0;

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int CM_Get_Device_ID_List_SizeW(out int pulLen, string pszFilter, int ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int CM_Get_Device_ID_ListW(string pszFilter, byte[] buffer, int bufferLen, int ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int CM_Locate_DevNodeW(out int pdnDevInst, string pDeviceID, int ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int CM_Get_DevNode_Registry_PropertyW(int dnDevInst, int ulProperty, out int pulRegDataType, byte[]? buffer, ref int pulLength, int ulFlags);

    readonly System.Windows.Forms.Timer settle = new() { Interval = 1500 };
    HashSet<string>? known;
    DateTime lastShownUtc = DateTime.MinValue;
    UsbToast? toast;

    public UsbWatchWindow()
    {
        CreateHandle(new CreateParams { Caption = "SI Remote USB", Style = WsPopup, ExStyle = WsExToolWindow }); // never shown
        try { known = PresentUsbStorage(); }
        catch (Exception e) { Log.Write($"USB notice: the device list could not be read ({e.GetType().Name})"); }
        settle.Tick += (_, _) =>
        {
            settle.Stop();
            try { CheckDevices(); }
            catch (Exception e) { Log.Write($"USB notice: {e.Message}"); }
        };
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmDeviceChange)
        {
            try
            {
                var kind = m.WParam.ToInt64();
                if (kind == DbtDevNodesChanged)
                {
                    // Comes in bursts: look once things have settled.
                    settle.Stop();
                    settle.Start();
                }
                else if (kind == DbtDeviceArrival && m.LParam != IntPtr.Zero)
                {
                    OnArrival(m.LParam);
                }
            }
            catch (Exception e)
            {
                Log.Write($"USB notice: {e.Message}");
            }
        }
        base.WndProc(ref m);
    }

    /// <summary>A drive letter arrived (DEV_BROADCAST_VOLUME): a notice when it is a removable drive.</summary>
    void OnArrival(IntPtr header)
    {
        if (Marshal.ReadInt32(header, 4) != DbtDevTypVolume) return;
        var mask = Marshal.ReadInt32(header, 12);
        var flags = Marshal.ReadInt16(header, 16);
        if ((flags & DbtfNet) != 0) return;
        for (var i = 0; i < 26; i++)
        {
            if ((mask & (1 << i)) == 0) continue;
            if (IsRemovable((char)('A' + i)))
            {
                Notify();
                return;
            }
        }
    }

    static bool IsRemovable(char letter)
    {
        try { return new DriveInfo(letter + ":\\").DriveType == DriveType.Removable; }
        catch { return false; }
    }

    /// <summary>The device list changed: a notice when a USB mass-storage device is there that was not there before.</summary>
    void CheckDevices()
    {
        var now = PresentUsbStorage();
        if (now is null) return;
        var before = known;
        known = now;
        if (before is null) return; // the first look: what was already plugged in is not news
        if (now.Any(id => !before.Contains(id))) Notify();
    }

    /// <summary>Device instance ids of the USB mass-storage devices plugged in now (with or without a working driver); null when Windows did not say.</summary>
    static HashSet<string>? PresentUsbStorage()
    {
        const int flags = CmGetIdListFilterEnumerator | CmGetIdListFilterPresent;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (CM_Get_Device_ID_List_SizeW(out var chars, "USB", flags) != CrSuccess || chars <= 0 || chars > 2_000_000) return null;
            var buffer = new byte[chars * 2];
            var result = CM_Get_Device_ID_ListW("USB", buffer, chars, flags);
            if (result != CrSuccess) continue; // the list grew in between: ask again
            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var id in Encoding.Unicode.GetString(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries))
                if (IsMassStorage(id)) found.Add(id);
            return found;
        }
        return null;
    }

    /// <summary>True when the device says it is USB mass storage (USB class 08: drives, card readers, external disks).</summary>
    static bool IsMassStorage(string instanceId)
    {
        if (CM_Locate_DevNodeW(out var dev, instanceId, 0) != CrSuccess) return false;
        var length = 0;
        CM_Get_DevNode_Registry_PropertyW(dev, CmDrpCompatibleIds, out _, null, ref length, 0); // asks for the size
        if (length <= 0 || length > 64 * 1024) return false;
        var buffer = new byte[length];
        if (CM_Get_DevNode_Registry_PropertyW(dev, CmDrpCompatibleIds, out _, buffer, ref length, 0) != CrSuccess) return false;
        return Encoding.Unicode.GetString(buffer, 0, Math.Min(length, buffer.Length))
            .Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Any(x => x.StartsWith(@"USB\Class_08", StringComparison.OrdinalIgnoreCase));
    }

    void Notify()
    {
        var mode = UsbPolicy.Current();
        if (mode != UsbPolicy.Block && mode != UsbPolicy.ReadOnly) return;
        var now = DateTime.UtcNow;
        if (now - lastShownUtc < TimeSpan.FromSeconds(10)) return; // one drive gives several signals
        lastShownUtc = now;
        toast?.Close();
        var t = new UsbToast(mode == UsbPolicy.Block);
        t.FormClosed += (_, _) =>
        {
            if (ReferenceEquals(toast, t)) toast = null;
        };
        toast = t;
        t.Show();
    }

    public void Dispose()
    {
        settle.Stop();
        settle.Dispose();
        toast?.Close();
        DestroyHandle();
    }

    public static void RunLoop()
    {
        using var mutex = new Mutex(true, @"Local\SIRemoteUsbWatch", out var first);
        if (!first || ClientConfig.Load() is null) return;
        Log.FilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SIRemote", "usb-watch.log");
        // This helper has no window of its own: a problem is written to its log, never shown to the person.
        Application.ThreadException += (_, e) => Log.Write($"USB notice: {e.Exception.GetType().Name}: {e.Exception.Message}");
        using var w = new UsbWatchWindow();
        Application.Run();
    }
}

/// <summary>
/// The USB drive notice of board E1: bottom right above the taskbar, on top of everything, for 6 seconds. It never takes the
/// keyboard focus away from what the person is doing; a click closes it.
/// </summary>
internal sealed class UsbToast : Form
{
    const int Wide = 432;
    const int TextLeft = 18 + 40 + 14;
    const int TextWidth = Wide - TextLeft - 18;
    const TextFormatFlags TextFlags = TextFormatFlags.NoPadding | TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak;

    const int WsExTopmost = 0x00000008;
    const int WsExToolWindow = 0x00000080;
    const int WsExNoActivate = 0x08000000;
    const int CsDropShadow = 0x00020000;
    const int WmMouseActivate = 0x0021;
    const int MaNoActivate = 3;
    const int DwmwaWindowCornerPreference = 33;
    const int DwmwaBorderColor = 34;
    const int DwmwcpRound = 2;

    static readonly Color BorderColor = Color.FromArgb(0xD2, 0xD2, 0xCE);
    static readonly Color BodyColor = Color.FromArgb(0x3F, 0x3F, 0x3C);
    static readonly Color WarnStroke = Color.FromArgb(0x8A, 0x5A, 0x00);

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    readonly bool blocked;
    readonly string title;
    readonly string text;
    readonly Font appFont = Theme.F(8.6f);
    readonly Font titleFont = Theme.F(11f, FontStyle.Bold);
    readonly Font textFont = Theme.F(10f);
    readonly System.Windows.Forms.Timer life = new() { Interval = 6000 };
    readonly Rectangle textRect;
    bool rounded;

    public UsbToast(bool blocked)
    {
        this.blocked = blocked;
        title = blocked ? "USB drive blocked" : "USB drive is read only";
        text = blocked
            ? "Your administrator has turned off USB drives on this PC. Ask them if you need to use one."
            : "You can open files from it, but you cannot copy files onto it.";
        Text = title; // for screen readers; there is no title bar
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.White;
        DoubleBuffered = true;
        Cursor = Cursors.Hand;

        var measured = TextRenderer.MeasureText(text, textFont, new Size(TextWidth, 1000), TextFlags);
        textRect = new Rectangle(TextLeft, 57, TextWidth, measured.Height);
        ClientSize = new Size(Wide, Math.Max(textRect.Bottom, 16 + 40) + 16);
        var area = (Screen.PrimaryScreen ?? Screen.FromPoint(Point.Empty)).WorkingArea;
        Location = new Point(area.Right - Width - 16, area.Bottom - Height - 16);
        life.Tick += (_, _) => Close();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WsExTopmost | WsExToolWindow | WsExNoActivate;
            cp.ClassStyle |= CsDropShadow;
            return cp;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmMouseActivate)
        {
            m.Result = (IntPtr)MaNoActivate; // a click closes the notice without taking the focus
            return;
        }
        base.WndProc(ref m);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try
        {
            // Windows 11: rounded corners with a light border. Earlier Windows say no, and the border is painted instead.
            var corner = DwmwcpRound;
            rounded = DwmSetWindowAttribute(Handle, DwmwaWindowCornerPreference, ref corner, sizeof(int)) == 0;
            if (rounded)
            {
                var color = 0x00CED2D2; // #D2D2CE as 0x00BBGGRR
                DwmSetWindowAttribute(Handle, DwmwaBorderColor, ref color, sizeof(int));
            }
        }
        catch
        {
            rounded = false;
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        life.Start();
    }

    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        Close();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        if (!rounded)
        {
            using var pen = new Pen(BorderColor);
            g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }

        var circle = new Rectangle(18, 16, 40, 40);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var fill = new SolidBrush(blocked ? Theme.BadBg : Theme.WarnBg)) g.FillEllipse(fill, circle);
        DrawUsb(g, circle, blocked ? Theme.Bad : WarnStroke, blocked);
        g.SmoothingMode = SmoothingMode.Default;

        const TextFormatFlags line = TextFormatFlags.NoPadding | TextFormatFlags.Top | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
        TextRenderer.DrawText(g, "SI Remote", appFont, new Rectangle(TextLeft, 16, TextWidth - 40, 18), Theme.Muted, line | TextFormatFlags.Left);
        TextRenderer.DrawText(g, "now", appFont, new Rectangle(TextLeft, 16, TextWidth, 18), Theme.Muted, line | TextFormatFlags.Right);
        TextRenderer.DrawText(g, title, titleFont, new Rectangle(TextLeft, 34, TextWidth, 22), Theme.Ink, line | TextFormatFlags.Left);
        TextRenderer.DrawText(g, text, textFont, textRect, BodyColor, TextFlags);
    }

    /// <summary>The board's USB plug icon (24×24 drawing scaled to 22×22 in the middle of the circle), with a slash when blocked.</summary>
    static void DrawUsb(Graphics g, Rectangle circle, Color color, bool slash)
    {
        const float scale = 22f / 24f;
        var ox = circle.X + (circle.Width - 22) / 2f;
        var oy = circle.Y + (circle.Height - 22) / 2f;
        PointF P(float x, float y) => new(ox + x * scale, oy + y * scale);

        var width = 1.9f * scale;
        using var pen = new Pen(color, width) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawPolygon(pen, new[] { P(7, 11), P(17, 11), P(17, 21), P(7, 21) });
        g.DrawLines(pen, new[] { P(9, 11), P(9, 4), P(15, 4), P(15, 11) });
        using (var dot = new SolidBrush(color))
        {
            foreach (var c in new[] { P(11, 6), P(13, 6) }) g.FillEllipse(dot, c.X - width / 2, c.Y - width / 2, width, width);
        }
        if (slash) g.DrawLine(pen, P(3, 3), P(21, 21));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            life.Stop();
            life.Dispose();
            appFont.Dispose();
            titleFont.Dispose();
            textFont.Dispose();
        }
        base.Dispose(disposing);
    }
}
