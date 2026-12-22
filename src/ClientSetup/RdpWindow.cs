using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text.Json;

namespace SIRemote;

/// <summary>
/// The Windows Remote Desktop ActiveX control (MsRdpClient9NotSafeForScripting), hosted without a generated wrapper.
/// The host window never erases its own background: the control paints every pixel itself, and an erase between two of its
/// paints (while the window changes size) is what shows as a flash.
/// </summary>
internal sealed class RdpHost : AxHost
{
    const int WmEraseBkgnd = 0x0014;

    public RdpHost() : base("8B918B82-7985-4C24-89DF-C33AD2BBFBCD") { }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmEraseBkgnd)
        {
            m.Result = (IntPtr)1;   // "already erased"
            return;
        }
        base.WndProc(ref m);
    }
}

/// <summary>
/// IMsTscNonScriptable of the Remote Desktop control. Only the first method of the interface (the password setter) is used,
/// so only that one is declared: the order of the methods is the order of the interface's table, and nothing after it is called.
/// </summary>
[ComImport, Guid("C1E6743A-41C1-4A74-832A-0DD06C1C7A0E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMsTscNonScriptableNative
{
    void put_ClearTextPassword([MarshalAs(UnmanagedType.BStr)] string value);
}

/// <summary>
/// IMsRdpExtendedSettings of the Remote Desktop control (named properties such as DesktopScaleFactor). Only the first method of the
/// interface's table (the setter of the "Property" property) is declared and used, like <see cref="IMsTscNonScriptableNative"/>.
/// </summary>
[ComImport, Guid("302D8188-0052-4807-806A-362B628F9AC5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMsRdpExtendedSettingsNative
{
    void put_Property([MarshalAs(UnmanagedType.BStr)] string name, [In] ref object value);
}

/// <summary>
/// 2.6 (FILES+PRINT): IMsRdpClientNonScriptable3 of the Remote Desktop control, declared with its whole table (IMsTscNonScriptable, then
/// IMsRdpClientNonScriptable, 2 and 3, in the order of the type library) because the one member used, the DriveCollection getter, sits near the end.
/// Only get_DriveCollection is ever called; see docs: IMsRdpClientNonScriptable3::DriveCollection (read-only, "the collection of drive objects to be redirected").
/// </summary>
[ComImport, Guid("B3378D90-0728-45C7-8ED7-B6159FB92219"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMsRdpClientNonScriptable3Native
{
    // IMsTscNonScriptable
    void put_ClearTextPassword([MarshalAs(UnmanagedType.BStr)] string value);
    void put_PortablePassword([MarshalAs(UnmanagedType.BStr)] string value);
    [return: MarshalAs(UnmanagedType.BStr)] string get_PortablePassword();
    void put_PortableSalt([MarshalAs(UnmanagedType.BStr)] string value);
    [return: MarshalAs(UnmanagedType.BStr)] string get_PortableSalt();
    void put_BinaryPassword([MarshalAs(UnmanagedType.BStr)] string value);
    [return: MarshalAs(UnmanagedType.BStr)] string get_BinaryPassword();
    void put_BinarySalt([MarshalAs(UnmanagedType.BStr)] string value);
    [return: MarshalAs(UnmanagedType.BStr)] string get_BinarySalt();
    void ResetPassword();
    // IMsRdpClientNonScriptable
    void NotifyRedirectDeviceChange(nuint wParam, nint lParam);
    void SendKeys(int numKeys, [In] ref short pbArrayKeyUp, [In] ref int plKeyData);
    // IMsRdpClientNonScriptable2
    void put_UIParentWindowHandle(nint hwnd);
    nint get_UIParentWindowHandle();
    // IMsRdpClientNonScriptable3
    void put_ShowRedirectionWarningDialog([MarshalAs(UnmanagedType.VariantBool)] bool v);
    [return: MarshalAs(UnmanagedType.VariantBool)] bool get_ShowRedirectionWarningDialog();
    void put_PromptForCredentials([MarshalAs(UnmanagedType.VariantBool)] bool v);
    [return: MarshalAs(UnmanagedType.VariantBool)] bool get_PromptForCredentials();
    void put_NegotiateSecurityLayer([MarshalAs(UnmanagedType.VariantBool)] bool v);
    [return: MarshalAs(UnmanagedType.VariantBool)] bool get_NegotiateSecurityLayer();
    void put_EnableCredSspSupport([MarshalAs(UnmanagedType.VariantBool)] bool v);
    [return: MarshalAs(UnmanagedType.VariantBool)] bool get_EnableCredSspSupport();
    void put_RedirectDynamicDrives([MarshalAs(UnmanagedType.VariantBool)] bool v);
    [return: MarshalAs(UnmanagedType.VariantBool)] bool get_RedirectDynamicDrives();
    void put_RedirectDynamicDevices([MarshalAs(UnmanagedType.VariantBool)] bool v);
    [return: MarshalAs(UnmanagedType.VariantBool)] bool get_RedirectDynamicDevices();
    [return: MarshalAs(UnmanagedType.IUnknown)] object get_DeviceCollection();
    [return: MarshalAs(UnmanagedType.Interface)] IMsRdpDriveCollectionNative get_DriveCollection();
}

/// <summary>IMsRdpDriveCollection: RescanDrives, DriveByIndex (read-only), DriveCount (read-only), in the order of the type library.</summary>
[ComImport, Guid("7FF17599-DA2C-4677-AD35-F60C04FE1585"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMsRdpDriveCollectionNative
{
    void RescanDrives([MarshalAs(UnmanagedType.VariantBool)] bool dynamic);
    [return: MarshalAs(UnmanagedType.Interface)] IMsRdpDriveNative get_DriveByIndex(uint index);
    uint get_DriveCount();
}

/// <summary>IMsRdpDrive: Name (read-only, "C:\" style) and RedirectionState (read/write, VARIANT_TRUE = redirected).</summary>
[ComImport, Guid("D28B5458-F694-47A8-8E61-40356A767E46"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMsRdpDriveNative
{
    [return: MarshalAs(UnmanagedType.BStr)] string get_Name();
    void put_RedirectionState([MarshalAs(UnmanagedType.VariantBool)] bool v);
    [return: MarshalAs(UnmanagedType.VariantBool)] bool get_RedirectionState();
}

/// <summary>A panel that paints in an off-screen buffer and repaints fully on resize: no flicker when the window changes size.</summary>
internal sealed class SmoothPanel : Panel
{
    public SmoothPanel()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        DoubleBuffered = true;
    }
}

/// <summary>The blue band across the top of the sign-in window: product mark, "SI Remote" and the name of the server. Purely visual.</summary>
internal sealed class ConnectBand : Control
{
    readonly Font title = Theme.F(13.5f, FontStyle.Bold);
    readonly Font small = Theme.F(9);
    string subtitle;

    public ConnectBand(string subtitle, int height)
    {
        this.subtitle = subtitle;
        Dock = DockStyle.Top;
        Height = height;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        DoubleBuffered = true;
        TabStop = false;
        BackColor = Theme.AccentDark;
    }

    public string Subtitle
    {
        get => subtitle;
        set { subtitle = value; Invalidate(); }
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
        TextRenderer.DrawText(g, "SI Remote", title, new Rectangle(x, (int)(5 * u), Width - x - (int)(12 * u), (int)(24 * u)), Color.White,
            TextFormatFlags.Left | TextFormatFlags.Bottom | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        TextRenderer.DrawText(g, subtitle, small, new Rectangle(x, (int)(29 * u), Width - x - (int)(12 * u), (int)(16 * u)), Color.FromArgb(0xD6, 0xE4, 0xFA),
            TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { title.Dispose(); small.Dispose(); }
        base.Dispose(disposing);
    }
}

/// <summary>An entry of the server drop-down.</summary>
internal sealed class ServerItem
{
    public ServerItem(ClientConfig cfg, string text)
    {
        Cfg = cfg;
        Text = text;
    }

    public ClientConfig Cfg { get; }
    public string Text { get; }
    public override string ToString() => Text;
}

/// <summary>
/// SI Remote's own window for an office server: the Remote Desktop control inside a plain window titled with the server's name.
/// No toolbar, no menu, no address. The sign-in screen has a server list when this PC is set up for several servers. When anything
/// about the control fails, the old way (mstsc.exe) is used instead. 2.4: the window is a small, fixed, centred sign-in box until the
/// pre-check says ok (<see cref="UseCompactWindow"/>); it becomes the resizable, maximised remote-screen window in <see cref="Connect"/>.
/// </summary>
internal sealed class RdpWindow : Form
{
    const int ConnectSeconds = 45;
    const int RejectSeconds = 20;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll")]
    static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    static extern IntPtr SetThreadDpiAwarenessContext(IntPtr dpiContext);

    [DllImport("user32.dll")]
    static extern uint GetDpiForWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    static extern uint GetDpiForSystem();

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int index, IntPtr value);

    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    static extern bool GetWindowPlacement(IntPtr hWnd, ref WindowPlacement placement);

    [DllImport("user32.dll")]
    static extern bool SetWindowPlacement(IntPtr hWnd, ref WindowPlacement placement);

    [StructLayout(LayoutKind.Sequential)]
    struct PointI
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct RectI
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct WindowPlacement
    {
        public int Length;
        public int Flags;
        public int ShowCmd;
        public PointI MinPosition;
        public PointI MaxPosition;
        public RectI NormalPosition;
    }

    const int SwRestore = 9;
    const int GwlStyle = -16;
    const long WsCaption = 0x00C00000L;
    const long WsThickFrame = 0x00040000L;
    const uint SwpNoSize = 0x0001, SwpNoMove = 0x0002, SwpNoZOrder = 0x0004, SwpFrameChanged = 0x0020;

    /// <summary>
    /// The program as a whole is not DPI aware (Windows then stretches every window, which blurs the remote screen on a high-DPI display).
    /// This window's thread opts in to per-monitor awareness (DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 is the handle value -4), so the
    /// remote screen is drawn in real pixels. On a Windows without the call nothing changes.
    /// </summary>
    static void UseRealPixels()
    {
        try { SetThreadDpiAwarenessContext(new IntPtr(-4)); }
        catch { /* older Windows: the window stays as it was */ }
    }

    /// <summary>DPI of this window (of the system before the window exists); 96 when it cannot be read.</summary>
    int WindowDpi()
    {
        try
        {
            if (IsHandleCreated)
            {
                var d = GetDpiForWindow(Handle);
                if (d >= 48 && d <= 960) return (int)d;
            }
            var s = GetDpiForSystem();
            if (s >= 48 && s <= 960) return (int)s;
        }
        catch { /* older Windows */ }
        return 96;
    }

    /// <summary>The scale Remote Desktop accepts here: 100, 125, 150 or 200 percent.</summary>
    static int SnapScale(int dpi)
    {
        var percent = dpi * 100 / 96;
        if (percent >= 175) return 200;
        if (percent >= 138) return 150;
        if (percent >= 113) return 125;
        return 100;
    }

    // ----- starting the window -----

    /// <summary>One window per server: its lock is a named mutex that lives as long as the window shows that server.</summary>
    static string LockName(string serverId) => @"Local\SIRemoteWindow-" + serverId;

    /// <summary>Takes the lock of a server (owned by the calling thread). Null when another window of this Windows session has it.</summary>
    static Mutex? TryLock(string serverId)
    {
        try
        {
            var m = new Mutex(true, LockName(serverId), out var first);
            if (first) return m;
            m.Dispose();
            return null;
        }
        catch (Exception e)
        {
            Log.Write($"window lock: {e.GetType().Name}");
            return new Mutex(true);   // no lock available: the window works without one
        }
    }

    /// <summary>Brings the open window of this server forward. False when there is none (or it cannot be told).</summary>
    public static bool BringForward(ClientConfig cfg)
    {
        try
        {
            if (!Mutex.TryOpenExisting(LockName(cfg.ServerId), out var existing)) return false;
            existing.Dispose();
            var h = FindWindow(null, cfg.ShownName);
            if (h == IntPtr.Zero) return true; // it is just starting
            if (IsIconic(h)) ShowWindow(h, SwRestore);
            SetForegroundWindow(h);
            return true;
        }
        catch { return false; }
    }

    /// <summary>
    /// Opens the window on a thread of its own (a window needs a thread with a message loop that is not busy with anything else,
    /// and the hotkey thread, the Setup window and the --open start are all different callers). Returns at once.
    /// <paramref name="choose"/>: show the sign-in screen with the server list even when a sign-in is saved.
    /// </summary>
    public static void Launch(ClientConfig cfg, bool choose = false, RemoteAppInfo? app = null)
    {
        var t = new Thread(() => RunWindow(cfg, choose, app)) { IsBackground = false, Name = "SI Remote window" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    static void RunWindow(ClientConfig cfg, bool choose, RemoteAppInfo? app = null)
    {
        Mutex? serverLock = null;
        RdpWindow? w = null;
        try
        {
            UseRealPixels();
            serverLock = TryLock(cfg.ServerId);
            if (serverLock is null)
            {
                BringForward(cfg);
                return;
            }
            try
            {
                w = new RdpWindow(cfg, serverLock, choose, app);
                serverLock = null;   // the window owns the lock from here on
                Application.Run(w);
            }
            catch (Exception e)
            {
                Log.Write($"the SI Remote window stopped: {e.GetType().Name}");
                Launcher.StartMstsc(w?.cfg ?? cfg);
            }
        }
        finally
        {
            if (w is not null)
            {
                w.ReleaseLock();
                w.Dispose();
            }
            else if (serverLock is not null)
            {
                try { serverLock.ReleaseMutex(); } catch { }
                serverLock.Dispose();
            }
        }
    }

    // ----- the window -----

    ClientConfig cfg;
    Mutex? serverLock;
    readonly List<ClientConfig> servers;
    bool choosePending;   // show the server choice (or the sign-in screen with the list) at the first start even when a sign-in is saved
    readonly System.Windows.Forms.Timer timer = new() { Interval = 500 };
    /// <summary>Waits until the window has stopped changing size (150 ms without a resize, or the end of a drag) before the remote screen is resized.</summary>
    readonly System.Windows.Forms.Timer settleTimer = new() { Interval = 150 };
    /// <summary>After the remote screen was resized: gives the server time to send the new picture, then goes back to the sharp 1:1 picture.</summary>
    readonly System.Windows.Forms.Timer restoreTimer = new() { Interval = 700 };

    RdpHost? host;
    object? ocx;

    // state of the connection in progress
    DateTime startedAt = DateTime.UtcNow;
    bool everConnected;
    bool sawConnecting;
    bool usedSaved;
    DateTime? zeroSince;
    (string User, string Password)? pendingSave;
    int attempt;                 // counts connection attempts, so an answer that arrives late for an old attempt is ignored
    float uiScale = 1f;          // 1.25 at 125 percent and so on; the cards below are laid out in pixels
    int sentWidth, sentHeight;   // size of the remote screen as last asked for
    bool dynamicFailed;          // the control cannot change the remote screen size; the picture is scaled instead
    int dynamicErrors;
    bool scaled;                 // the picture is scaled (SmartSizing on) while the window changes size
    bool inSizeMove;             // the person is dragging the window frame
    string lastUser = "";

    // full screen
    bool fullScreen;
    long fullScreenStyle;
    WindowPlacement fullScreenPlacement;

    // sign-in panel
    readonly SmoothPanel signPanel = new() { Dock = DockStyle.Fill, BackColor = Theme.Ground, Visible = false };
    SmoothPanel signCard = null!;
    Label signTitle = null!;
    Label signSub = null!;
    SmoothPanel messageBox = null!;
    Label signMessage = null!;
    Label serverLabel = null!;
    ComboBox serverBox = null!;
    Label userLabel = null!;
    TextBox userBox = null!;
    Label passwordLabel = null!;
    TextBox passwordBox = null!;
    CheckBox rememberBox = null!;
    Button connectButton = null!;
    LinkLabel signSwitch = null!;
    LinkLabel signForget = null!;
    bool suppressServerEvent;
    (string User, string Password)? saved;   // the saved sign-in of the shown server, while the sign-in screen offers it
    bool usingSaved;

    // "could not connect" panel
    readonly SmoothPanel failPanel = new() { Dock = DockStyle.Fill, BackColor = Theme.Ground, Visible = false };
    SmoothPanel failCard = null!;
    Label failText = null!;
    LinkLabel failForget = null!;

    // "Connecting..." panel: shown at once, until the remote screen is there
    readonly SmoothPanel connectingPanel = new() { Dock = DockStyle.Fill, BackColor = Theme.Ground, Visible = false };
    Label connectingLabel = null!;
    readonly List<ConnectBand> bands = new();
    const string DefaultFailText = "Check that this computer is online, then try again.";

    // 2.3: the web sign-in screens (SignInHost) in front of the WinForms panels above, which stay as the fallback
    /// <summary>How long the web screens may take to come up before the WinForms panels are used instead.</summary>
    const int WebBudgetMs = 3000;
    SignInHost? ui;
    /// <summary>Redraws the screen that is on now (used when the web screens stop and the WinForms panels take over).</summary>
    Action? redraw;
    /// <summary>The password pre-check that is running (cancelled by Cancel, Back, closing).</summary>
    CancellationTokenSource? checkCts;
    /// <summary>WinForms fallback of the "paused" screen: counts the wait down in the sign-in card's message.</summary>
    readonly System.Windows.Forms.Timer waitTimer = new() { Interval = 1000 };
    DateTime waitUntil = DateTime.MinValue;
    string waitSentence = "";
    const string LocalWaitSentence = "Too many wrong attempts from this PC. Please wait, then try again.";

    /// <summary>
    /// The local limiter (per server, in memory): after 3 wrong answers the next try must wait 30 seconds, then 60, then 300. A right
    /// answer clears it. Only "wrong" counts; a locked account, a paused PC and so on are the server's business.
    /// </summary>
    sealed class SignInLimiter
    {
        static readonly Dictionary<string, SignInLimiter> All = new();
        static readonly int[] Waits = { 30, 60, 300 };
        int wrong;
        int stage;
        DateTime until = DateTime.MinValue;

        public static SignInLimiter For(string serverId)
        {
            lock (All)
            {
                if (!All.TryGetValue(serverId, out var l)) All[serverId] = l = new SignInLimiter();
                return l;
            }
        }

        /// <summary>Seconds still to wait (0 = none).</summary>
        public int SecondsLeft
        {
            get
            {
                lock (All)
                {
                    var left = (until - DateTime.UtcNow).TotalSeconds;
                    return left <= 0 ? 0 : (int)Math.Ceiling(left);
                }
            }
        }

        /// <summary>One more wrong answer. The seconds to wait from now on (0 = none yet).</summary>
        public int Wrong()
        {
            lock (All)
            {
                wrong++;
                if (wrong < 3) return 0;
                var w = Waits[Math.Min(stage, Waits.Length - 1)];
                stage++;
                until = DateTime.UtcNow.AddSeconds(w);
                return w;
            }
        }

        public void Clear()
        {
            lock (All)
            {
                wrong = 0;
                stage = 0;
                until = DateTime.MinValue;
            }
        }
    }

    // card size in unscaled pixels (the cards fit the small sign-in window below with a margin either side)
    const int CardWidth = 420;
    const int Pad = 32;
    const int InnerWidth = CardWidth - 2 * Pad;
    const int BandHeight = 48;

    // 2.4: the window has two shapes. While a person signs in (server tiles, the form, checking, failed, paused) it is a small fixed-size
    // window in the middle of the screen, like a sign-in box; only when the pre-check said ok and the remote screen is about to be shown
    // does it become the resizable, maximised window the remote screen lives in. When the session ends and the sign-in shows again it
    // goes back to the small window. Sizes are in unscaled pixels (100 percent) and scaled with the screen (S()).
    const int SignWidth = 460;
    const int SignHeight = 580;
    const int RemoteMinWidth = 800;
    const int RemoteMinHeight = 600;
    /// <summary>True while the window is the small sign-in window.</summary>
    bool compact;

    // 2.6 RAPP: a published app instead of the whole desktop. The sign-in screens are the same; once the pre-check said ok the control connects in
    // RemoteApp mode (RemoteProgramMode before Connect, ServerStartProgram once connected) and this window moves out of sight: the program's own
    // windows appear on this PC as windows of their own. When the program ends, the server ends the session and this window closes.
    RemoteAppInfo? app;
    bool appStarted;
    int appStartTries;
    bool appHidden;
    const int AppStartTries = 20;     // polls (half a second each) the start is tried for; a RemoteApp session that starts no program ends by itself after two minutes anyway

    public RdpWindow(ClientConfig cfg, Mutex? serverLock, bool choose, RemoteAppInfo? app = null)
    {
        this.cfg = cfg;
        this.serverLock = serverLock;
        this.app = app;
        choosePending = choose && app is null;
        servers = ClientConfig.LoadAll();
        if (!servers.Any(s => s.ServerId == cfg.ServerId)) servers.Add(cfg);
        Text = app is null ? cfg.ShownName : app.Name + " - " + cfg.ShownName;
        Font = Theme.F(10);
        BackColor = Theme.Ground;
        // painting in an off-screen buffer and repainting everything on resize: no flicker of the form itself
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        DoubleBuffered = true;
        try
        {
            var path = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(path)) Icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
        }
        catch { /* the default icon is fine */ }

        try { uiScale = Math.Max(1f, WindowDpi() / 96f); }
        catch { uiScale = 1f; }
        // the window opens as the small, centred sign-in window (see UseCompactWindow); it grows when the remote screen starts
        StartPosition = FormStartPosition.CenterScreen;
        WindowState = FormWindowState.Normal;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        MinimumSize = Size.Empty;
        ClientSize = new Size(S(SignWidth), S(SignHeight));
        compact = true;

        BuildSignInPanel();
        BuildFailPanel();
        BuildConnectingPanel();
        // the blue product band across the top of the three cards (looks only; sized for the screen scale)
        foreach (var panel in new[] { signPanel, failPanel, connectingPanel })
        {
            var band = new ConnectBand(cfg.ShownName, S(BandHeight));
            bands.Add(band);
            panel.Controls.Add(band);
        }
        Controls.Add(signPanel);
        Controls.Add(failPanel);
        Controls.Add(connectingPanel);

        timer.Tick += OnTick;
        settleTimer.Tick += (_, _) => Settle();
        restoreTimer.Tick += (_, _) =>
        {
            restoreTimer.Stop();
            EndScaling();
        };
        waitTimer.Tick += (_, _) => TickWait();
        Shown += (_, _) => BeginStart();
    }

    // ----- 2.4: the two shapes of the window -----

    /// <summary>
    /// The small sign-in window: fixed size (about 460 by 580 at 100 percent, scaled with the screen), no maximise, centred on the screen.
    /// Used by every screen before the remote screen (tiles, sign-in, checking, failed, paused). Does nothing when it already is that.
    /// </summary>
    void UseCompactWindow()
    {
        if (appHidden) UnhideAppWindow();
        if (compact) return;
        compact = true;
        try
        {
            if (fullScreen) ToggleFullScreen();   // back to a framed window first (F11 is only ever used with the remote screen)
            SuspendLayout();
            WindowState = FormWindowState.Normal;
            MaximizeBox = false;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MinimumSize = Size.Empty;
            ClientSize = new Size(S(SignWidth), S(SignHeight));
            ResumeLayout(true);
            if (IsHandleCreated) CenterToScreen();
            PositionCards();
        }
        catch (Exception e)
        {
            Log.Write($"the sign-in window could not be made small ({e.GetType().Name})");
        }
    }

    /// <summary>
    /// The window of the remote screen: resizable, with a maximise box, at least 800 by 600 (scaled), opened maximised. Used by
    /// <see cref="Connect"/> once the pre-check said ok. The remote screen is sized to the window after this, so the window must have
    /// its final size before the control is created.
    /// </summary>
    void UseRemoteWindow()
    {
        if (!compact) return;
        compact = false;
        try
        {
            SuspendLayout();
            MaximizeBox = true;
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimumSize = new Size(S(RemoteMinWidth), S(RemoteMinHeight));
            WindowState = FormWindowState.Maximized;
            ResumeLayout(true);
            PositionCards();
        }
        catch (Exception e)
        {
            Log.Write($"the window could not be made large for the remote screen ({e.GetType().Name})");
        }
    }

    // ----- 2.3: the web screens -----

    /// <summary>
    /// The window has just been shown: the web sign-in screens are started (at most <see cref="WebBudgetMs"/>; the window shows its plain
    /// background meanwhile), then the sign-in flow begins as before. Without the Microsoft runtime, or when the page is late, the WinForms panels are used.
    /// </summary>
    async void BeginStart()
    {
        try
        {
            var host = await SignInHost.CreateAsync(this, WebBudgetMs);
            if (IsDisposed)
            {
                host?.Dispose();
                return;
            }
            if (host is not null)
            {
                host.Message += OnPageMessage;
                host.Broken += OnUiBroken;
                ui = host;
            }
        }
        catch (Exception e)
        {
            Log.Write($"the web sign-in screen could not be used ({e.GetType().Name}); the plain screens are used");
            ui = null;
        }
        if (!IsDisposed) StartUp();
    }

    /// <summary>True while the screens are the web page.</summary>
    bool Web => ui is { IsReady: true };

    /// <summary>Puts the web page in front (the WinForms panels stay hidden behind it).</summary>
    void ShowUi()
    {
        var u = ui;
        if (u is null) return;
        signPanel.Visible = false;
        failPanel.Visible = false;
        connectingPanel.Visible = false;
        AcceptButton = null;
        u.Visible = true;
        u.BringToFront();
        u.FocusPage();
    }

    /// <summary>The browser process behind the web screens ended: the WinForms panels take over from here, showing the same screen.</summary>
    void OnUiBroken()
    {
        var u = ui;
        ui = null;
        if (u is not null)
        {
            try { Controls.Remove(u); } catch { }
            try { u.Dispose(); } catch { }
        }
        if (IsDisposed || everConnected) return;
        try { redraw?.Invoke(); }
        catch (Exception e) { Log.Write($"the plain screens could not take over ({e.GetType().Name})"); }
    }

    /// <summary>Another window of this Windows session shows this server right now (it has the server's lock).</summary>
    static bool OpenElsewhere(string serverId)
    {
        try
        {
            if (!Mutex.TryOpenExisting(LockName(serverId), out var existing)) return false;
            existing.Dispose();
            return true;
        }
        catch { return false; }
    }

    /// <summary>The servers of this PC as the page shows them: id, name, brand (from the cache), when last used, whether a sign-in is saved.</summary>
    List<Dictionary<string, object?>> ServersForPage()
    {
        var list = new List<Dictionary<string, object?>>();
        var lastUsed = new Dictionary<string, string?>();
        try
        {
            foreach (var entry in ClientConfig.Servers) lastUsed[entry.Id] = entry.LastUsed;
        }
        catch { /* "last used" is only a hint */ }
        foreach (var s in servers)
        {
            list.Add(new Dictionary<string, object?>
            {
                ["id"] = s.ServerId,
                ["name"] = s.ShownName,
                ["brand"] = BrandCache.Load(s).ToJson(),
                ["lastUsed"] = lastUsed.TryGetValue(s.ServerId, out var when) ? when : null,
                ["saved"] = ClientConfig.AllowRemember(s.ServerId) && SavedSignIn.Exists(s.ServerId),
                ["open"] = s.ServerId != cfg.ServerId && OpenElsewhere(s.ServerId),
            });
        }
        return list;
    }

    /// <summary>Sends a state to the page: the contract's fields, plus what the sign-in form needs (the typed user name, the saved sign-in, "remember").</summary>
    void PostState(string state, Dictionary<string, object?>? error = null, string? user = null, bool usingSaved = false, string? savedUser = null)
    {
        var u = ui;
        if (u is null) return;
        var msg = new Dictionary<string, object?>
        {
            ["t"] = "state",
            ["state"] = state,
            ["servers"] = ServersForPage(),
            ["server"] = cfg.ServerId,
            ["error"] = error,
            ["hotkey"] = ClientConfig.HotkeyText,
            ["user"] = user ?? "",
            ["usingSaved"] = usingSaved,
            ["savedUser"] = savedUser ?? "",
            ["allowRemember"] = ClientConfig.AllowRemember(cfg.ServerId),
            // 2.7: "Updated to X" once after an update (the page keeps showing it), and the footer line while a downloaded update waits
            ["updatedTo"] = UpdateNotice.UpdatedToOnce(),
            ["updatePending"] = UpdateNotice.UpdatePending(),
            ["version"] = AppInfo.Version,   // 4.18: shown on the page (owner, 22 Dec 2026)
        };
        u.Send(msg);
        ShowUi();
    }

    static Dictionary<string, object?> ErrorObject(string code, string text, int? retryAfter = null)
    {
        var e = new Dictionary<string, object?> { ["code"] = code, ["text"] = text };
        if (retryAfter is { } r) e["retryAfter"] = r;
        return e;
    }

    /// <summary>A message from the page (on the UI thread).</summary>
    void OnPageMessage(JsonElement m)
    {
        if (IsDisposed || ui is null) return;
        try
        {
            switch (Jx.Str(m, "t"))
            {
                case "signin":
                    OnPageSignIn(m);
                    break;
                case "choose":
                {
                    var id = Jx.Str(m, "server");
                    var target = servers.FirstOrDefault(s => s.ServerId == id);
                    if (target is null) { ShowSignIn(null, lastUser, true); break; }
                    if (SwitchServer(target)) ShowSignIn(null, null, true);
                    break;
                }
                case "forget":
                    ForgetSaved();
                    if (!everConnected) ShowSignIn(null, lastUser, false);
                    break;
                case "cancel":
                    CancelCheck();
                    if (!everConnected) ShowSignIn(null, lastUser, false);
                    break;
                case "retry":
                    CancelCheck();
                    StartUp();
                    break;
                case "mstsc":
                    CancelCheck();
                    FallBack();
                    break;
                case "care":   // 2.9: "Ask for help" on the sign-in screen
                    CareWindow.Start(cfg.ServerId);
                    break;
                case "diagnose":   // 2.9: "Why can't I connect?"
                    DiagWindow.Show(this, cfg);
                    break;
                default:
                    break;
            }
        }
        catch (Exception e)
        {
            Log.Write($"a message from the sign-in page could not be handled ({e.GetType().Name})");
        }
    }

    void OnPageSignIn(JsonElement m)
    {
        var id = Jx.Str(m, "server");
        if (id.Length > 0 && id != cfg.ServerId)
        {
            var target = servers.FirstOrDefault(s => s.ServerId == id);
            if (target is null || !SwitchServer(target)) return;
        }
        var allow = ClientConfig.AllowRemember(cfg.ServerId);
        if (Jx.Bool(m, "useSaved"))
        {
            var found = allow ? SavedSignIn.Load(cfg.ServerId) : null;
            if (found is null)
            {
                ShowSignIn("The saved sign-in is no longer on this PC. Please sign in.", Jx.Str(m, "user"), false);
                return;
            }
            saved = null;
            usingSaved = false;
            BeginSignIn(found.Value.User, found.Value.Password, true, false);
            return;
        }
        var user = Jx.Str(m, "user").Trim();
        var password = Jx.Str(m, "password");
        if (user.Length == 0 || password.Length == 0 || user.Length > 200 || password.Length > 200)
        {
            ShowSignIn("Please type your user name and password.", user, false, "info");
            return;
        }
        saved = null;
        usingSaved = false;
        BeginSignIn(user, password, false, allow && Jx.Bool(m, "remember"));
    }

    /// <summary>A length in unscaled pixels as real pixels at this screen's scale.</summary>
    int S(int v) => (int)Math.Round(v * uiScale);

    static SmoothPanel NewCard(Color? accent = null)
    {
        var card = new SmoothPanel { BackColor = Color.White };
        var strip = accent ?? Theme.Accent;
        card.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Line);
            e.Graphics.DrawRectangle(pen, 0, 0, card.Width - 1, card.Height - 1);
            // a coloured strip along the top edge (it grows with the card on a high-DPI screen)
            using var top = new SolidBrush(strip);
            e.Graphics.FillRectangle(top, 0, 0, card.Width, Math.Max(4, card.Width / 105));
        };
        return card;
    }

    void At(Control c, int x, int y, int w, int h) => c.SetBounds(S(x), S(y), S(w), S(h));

    Button WideButton(string text, bool primary, int y)
    {
        var b = primary ? Theme.Primary(text) : Theme.Secondary(text);
        b.AutoSize = false;
        b.Margin = new Padding(0);
        At(b, Pad, y, InnerWidth, 42);
        return b;
    }

    void PositionCards()
    {
        PlaceCard(signPanel, signCard);
        PlaceCard(failPanel, failCard);
    }

    void PlaceCard(Control panel, SmoothPanel? card)
    {
        if (card is null) return;   // not built yet
        card.Location = new Point(Math.Max(0, (panel.Width - card.Width) / 2),
            Math.Max(S(BandHeight + 16), (panel.Height - card.Height) / 3));
    }

    void BuildSignInPanel()
    {
        signCard = NewCard();
        signTitle = new Label
        {
            Text = "Sign in", Font = Theme.F(17, FontStyle.Bold), ForeColor = Theme.Ink, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft,
        };
        signSub = new Label
        {
            Text = "", Font = Theme.F(10), ForeColor = Theme.Muted, AutoSize = false,
        };
        messageBox = new SmoothPanel { BackColor = Theme.BadBg, Visible = false, Padding = new Padding(S(14), S(6), S(8), S(6)) };
        messageBox.Paint += (_, e) =>
        {
            using var bar = new SolidBrush(Theme.Bad);
            e.Graphics.FillRectangle(bar, 0, 0, Math.Max(3, S(4)), messageBox.Height);
        };
        signMessage = new Label
        {
            Text = "", Font = Theme.F(9.5f, FontStyle.Bold), ForeColor = Theme.Bad, BackColor = Theme.BadBg, AutoSize = false,
            Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
        };
        messageBox.Controls.Add(signMessage);

        serverLabel = Screens.FieldLabel("Server");
        serverLabel.AutoSize = false;
        serverBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Font = Theme.F(10.5f), IntegralHeight = false };
        FillServerBox();
        serverBox.SelectedIndexChanged += (_, _) => OnServerPicked();

        userLabel = Screens.FieldLabel("User name");
        userLabel.AutoSize = false;
        userBox = new TextBox { Font = Theme.F(10.5f) };
        passwordLabel = Screens.FieldLabel("Password");
        passwordLabel.AutoSize = false;
        passwordBox = new TextBox { Font = Theme.F(10.5f), UseSystemPasswordChar = true };
        rememberBox = new CheckBox { Text = "Remember my sign-in on this PC", Font = Theme.F(10), ForeColor = Theme.Ink, AutoSize = false };
        connectButton = Theme.Primary("Connect");
        connectButton.AutoSize = false;
        connectButton.Margin = new Padding(0);
        connectButton.Font = Theme.F(11, FontStyle.Bold);
        connectButton.Click += (_, _) => OnConnectClicked();
        signSwitch = new LinkLabel { Text = "Use a different sign-in", Font = Theme.F(9.5f), AutoSize = false, TextAlign = ContentAlignment.MiddleLeft, Visible = false };
        signSwitch.LinkClicked += (_, _) => ExitSavedMode();
        signForget = new LinkLabel { Text = "Forget the saved sign-in", Font = Theme.F(9.5f), AutoSize = false, TextAlign = ContentAlignment.MiddleRight, Visible = false };
        signForget.LinkClicked += (_, _) => ForgetSaved();
        foreach (var c in new Control[] { signTitle, signSub, messageBox, serverLabel, serverBox, userLabel, userBox, passwordLabel, passwordBox,
                     rememberBox, connectButton, signSwitch, signForget })
            signCard.Controls.Add(c);

        // tab order: server, user name, password, remember, connect
        var tab = 0;
        foreach (var c in new Control[] { serverBox, userBox, passwordBox, rememberBox, connectButton, signSwitch, signForget })
            c.TabIndex = tab++;

        signPanel.Controls.Add(signCard);
        signPanel.Resize += (_, _) => PositionCards();
        LayoutSignCard();
    }

    /// <summary>Names a person sees in the server list: the server's name; the same name twice gets a number.</summary>
    void FillServerBox()
    {
        suppressServerEvent = true;
        try
        {
            serverBox.Items.Clear();
            var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in servers)
            {
                var name = s.ShownName;
                seen[name] = seen.TryGetValue(name, out var n) ? n + 1 : 1;
                serverBox.Items.Add(new ServerItem(s, seen[name] > 1 ? $"{name} ({seen[name]})" : name));
            }
            SelectCurrentServer();
        }
        finally { suppressServerEvent = false; }
    }

    void SelectCurrentServer()
    {
        var was = suppressServerEvent;
        suppressServerEvent = true;
        for (var i = 0; i < serverBox.Items.Count; i++)
            if (serverBox.Items[i] is ServerItem item && item.Cfg.ServerId == cfg.ServerId) { serverBox.SelectedIndex = i; break; }
        suppressServerEvent = was;
    }

    /// <summary>
    /// Places the parts of the sign-in card one under the other (the server list only when there are several servers, the error
    /// text and the "remember" line only when needed) and sizes the card to fit.
    /// </summary>
    void LayoutSignCard()
    {
        var y = 30;
        void Put(Control c, int h, int after)
        {
            At(c, Pad, y, InnerWidth, h);
            y += h + after;
        }
        signCard.SuspendLayout();
        signCard.Width = S(CardWidth);
        Put(signTitle, 30, 0);
        Put(signSub, 36, 6);
        var hasMessage = signMessage.Text.Length > 0;
        messageBox.Visible = hasMessage;
        if (hasMessage) Put(messageBox, 40, 10);
        var several = servers.Count > 1;
        serverLabel.Visible = several;
        serverBox.Visible = several;
        if (several)
        {
            Put(serverLabel, 18, 2);
            Put(serverBox, 28, 10);
        }
        Put(userLabel, 18, 2);
        Put(userBox, 28, 10);
        Put(passwordLabel, 18, 2);
        Put(passwordBox, 28, 10);
        if (rememberBox.Visible) Put(rememberBox, 22, 10);
        Put(connectButton, 42, 10);
        if (signSwitch.Visible || signForget.Visible)
        {
            At(signSwitch, Pad, y, InnerWidth / 2, 18);
            At(signForget, Pad + InnerWidth / 2, y, InnerWidth / 2, 18);
            y += 18 + 6;
        }
        // 2.4: no footer line any more (the hotkey still works; it is simply not announced on the sign-in screen)
        signCard.Height = S(y + 12);
        signCard.ResumeLayout();
        PositionCards();
        signCard.Invalidate();
    }

    void BuildFailPanel()
    {
        failCard = NewCard(Theme.Bad);
        var title = new Label
        {
            Text = "Could not connect.", Font = Theme.F(17, FontStyle.Bold), ForeColor = Theme.Ink, AutoSize = false,
        };
        At(title, Pad, 30, InnerWidth, 30);
        failText = new Label { Text = DefaultFailText, Font = Theme.F(10), ForeColor = Theme.Muted, AutoSize = false };
        At(failText, Pad, 66, InnerWidth, 44);
        var tryAgain = WideButton("Try again", true, 118);
        tryAgain.Click += (_, _) => StartUp();
        var back = WideButton("Back to sign-in", false, 168);
        back.Click += (_, _) => ShowSignIn(null, lastUser, false);
        var mstsc = WideButton("Open with Remote Desktop", false, 218);
        mstsc.Click += (_, _) => FallBack();
        var diag = new LinkLabel { Text = "Why can't I connect?", Font = Theme.F(9.5f), AutoSize = false };
        At(diag, Pad, 246, InnerWidth, 18);
        diag.LinkClicked += (_, _) => DiagWindow.Show(this, cfg);
        failForget = new LinkLabel { Text = "Forget the saved sign-in", Font = Theme.F(9.5f), AutoSize = false, Visible = false };
        At(failForget, Pad, 270, InnerWidth, 18);
        failForget.LinkClicked += (_, _) => ForgetSaved();

        failCard.Controls.Add(title);
        failCard.Controls.Add(failText);
        failCard.Controls.Add(tryAgain);
        failCard.Controls.Add(back);
        failCard.Controls.Add(mstsc);
        failCard.Controls.Add(diag);
        failCard.Controls.Add(failForget);
        failCard.Size = new Size(S(CardWidth), S(306));
        failPanel.Controls.Add(failCard);
        failPanel.Resize += (_, _) => PositionCards();
    }

    void BuildConnectingPanel()
    {
        connectingLabel = new Label
        {
            Text = "Connecting...", Font = Theme.F(15, FontStyle.Bold), ForeColor = Theme.Muted, BackColor = Theme.Ground,
            Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
        };
        connectingPanel.Controls.Add(connectingLabel);
    }

    void ShowConnecting()
    {
        redraw = ShowConnecting;
        if (Web)
        {
            PostState("connecting");
            return;
        }
        signPanel.Visible = false;
        failPanel.Visible = false;
        AcceptButton = null;
        connectingLabel.Text = servers.Count > 1 ? $"Connecting to {cfg.ShownName}..." : "Connecting...";
        connectingPanel.Visible = true;
        connectingPanel.BringToFront();
    }

    /// <summary>"Checking your sign-in…" while the password pre-check runs.</summary>
    void ShowChecking()
    {
        UseCompactWindow();
        redraw = ShowChecking;
        if (Web)
        {
            PostState("checking");
            return;
        }
        signPanel.Visible = false;
        failPanel.Visible = false;
        AcceptButton = null;
        connectingLabel.Text = "Checking your sign-in...";
        connectingPanel.Visible = true;
        connectingPanel.BringToFront();
    }

    /// <summary>
    /// The server tiles (several servers; the hotkey or a shortcut without a server). With the WinForms panels the sign-in card with its
    /// server list does the same job.
    /// </summary>
    void ShowServers()
    {
        if (!Web || servers.Count < 2)
        {
            ShowSignIn(null, null, true);
            return;
        }
        StopTimerAndHost();
        UseCompactWindow();
        redraw = () => ShowSignIn(null, null, true);
        PostState("servers");
    }

    /// <summary>
    /// A wait before the next try: the server paused or blocked this PC (code "paused"/"blocked", with its time), or the local limiter
    /// (code "wait"). The page counts the seconds down and returns to the sign-in form by itself; the WinForms card shows the sentence
    /// with the countdown in its message and keeps Connect disabled meanwhile.
    /// </summary>
    void ShowPaused(string code, string text, int seconds, string? user)
    {
        StopTimerAndHost();
        UseCompactWindow();
        seconds = Math.Clamp(seconds, 1, 86400);
        waitUntil = DateTime.UtcNow.AddSeconds(seconds);
        waitSentence = text;
        redraw = () => ShowPaused(code, text, Math.Max(1, (int)Math.Ceiling((waitUntil - DateTime.UtcNow).TotalSeconds)), user);
        if (Web)
        {
            waitTimer.Stop();
            PostState("paused", ErrorObject(code, text, seconds), user);
            return;
        }
        ShowSignIn(WaitMessage(), user, false);
        connectButton.Enabled = false;
        waitTimer.Start();
    }

    string WaitMessage()
    {
        var left = Math.Max(0, (int)Math.Ceiling((waitUntil - DateTime.UtcNow).TotalSeconds));
        return left <= 0 ? waitSentence : $"{waitSentence} ({left / 60}:{left % 60:00})";
    }

    void TickWait()
    {
        if (Web || !signPanel.Visible)
        {
            waitTimer.Stop();
            return;
        }
        if (DateTime.UtcNow < waitUntil)
        {
            signMessage.Text = WaitMessage();
            return;
        }
        waitTimer.Stop();
        signMessage.Text = "";
        connectButton.Enabled = true;
        LayoutSignCard();
    }

    // ----- sign-in -----

    /// <summary>Connects with the saved sign-in, or asks for one.</summary>
    void StartUp()
    {
        try
        {
            BackColor = Theme.Ground;
            var id = cfg.ServerId;
            var allow = ClientConfig.AllowRemember(id);
            if (!allow && SavedSignIn.Exists(id))
            {
                SavedSignIn.Forget(id);
                Log.Write("saved sign-in removed because remembering is switched off");
            }
            var found = allow ? SavedSignIn.Load(id) : null;
            // Holding Shift while the window opens shows the sign-in panel even when a sign-in is saved (the way to change or forget it).
            var shift = (Control.ModifierKeys & Keys.Shift) != 0;
            // "choose" (the hotkey or a shortcut without a server, several servers) applies to the first start only: "Try again" later reconnects
            var pick = choosePending;
            choosePending = false;
            if (found is not null && !shift && !pick)
                BeginSignIn(found.Value.User, found.Value.Password, true, false);
            else if (pick && servers.Count > 1 && !shift)
                ShowServers();
            else
                ShowSignIn(null, found?.User, found is not null && !shift);
        }
        catch (Exception e)
        {
            Log.Write($"start-up of the window failed: {e.GetType().Name}");
            FallBack();
        }
    }

    void HidePanels()
    {
        signPanel.Visible = false;
        failPanel.Visible = false;
        connectingPanel.Visible = false;
        AcceptButton = null;
    }

    /// <summary>
    /// Shows the sign-in screen. <paramref name="offerSaved"/>: when a sign-in is saved for this server, show it ready ("Connect" is one
    /// click, "Use a different sign-in" lets the person type another). <paramref name="code"/>: the kind of <paramref name="message"/>
    /// for the page ("wrong", "locked", … or "info" for a plain notice).
    /// </summary>
    void ShowSignIn(string? message, string? user, bool offerSaved, string code = "info")
    {
        StopTimerAndHost();
        waitTimer.Stop();
        UseCompactWindow();
        BackColor = Theme.Ground;
        failPanel.Visible = false;
        connectingPanel.Visible = false;
        var id = cfg.ServerId;
        var allow = ClientConfig.AllowRemember(id);
        saved = allow && offerSaved ? SavedSignIn.Load(id) : null;
        usingSaved = saved is not null;
        redraw = () => ShowSignIn(message, user, offerSaved, code);
        if (Web)
        {
            PostState("signin", message is null ? null : ErrorObject(code, message), user, usingSaved, saved?.User);
            return;
        }
        SelectCurrentServer();
        signSub.Text = servers.Count > 1
            ? "Use the Windows user name and password you were given for the server above."
            : "Use the Windows user name and password you were given for this server.";
        signMessage.Text = message ?? "";
        userBox.ReadOnly = usingSaved;
        passwordBox.ReadOnly = usingSaved;
        if (usingSaved)
        {
            userBox.Text = saved.Value.User;
            passwordBox.Text = "xxxxxxxx";   // shown as dots; the real password is not put in the box
        }
        else
        {
            userBox.Text = user ?? "";
            passwordBox.Text = "";
        }
        rememberBox.Visible = allow && !usingSaved;
        rememberBox.Checked = false;
        signSwitch.Visible = usingSaved;
        signForget.Visible = allow && SavedSignIn.Exists(id);
        connectButton.Enabled = true;
        LayoutSignCard();
        signPanel.Visible = true;
        signPanel.BringToFront();
        AcceptButton = connectButton;
        if (usingSaved) connectButton.Focus();
        else if (userBox.Text.Length > 0) passwordBox.Focus();
        else userBox.Focus();
    }

    void ExitSavedMode()
    {
        saved = null;
        usingSaved = false;
        userBox.ReadOnly = false;
        passwordBox.ReadOnly = false;
        passwordBox.Text = "";
        rememberBox.Visible = ClientConfig.AllowRemember(cfg.ServerId);
        rememberBox.Checked = false;
        signSwitch.Visible = false;
        LayoutSignCard();
        passwordBox.Focus();
    }

    void ShowFailed(string? message = null)
    {
        StopTimerAndHost();
        UseCompactWindow();
        BackColor = Theme.Ground;
        redraw = () => ShowFailed(message);
        if (Web)
        {
            PostState("failed", ErrorObject("failed", string.IsNullOrEmpty(message) ? DefaultFailText : message));
            return;
        }
        signPanel.Visible = false;
        connectingPanel.Visible = false;
        AcceptButton = null;
        failText.Text = string.IsNullOrEmpty(message) ? DefaultFailText : message;
        failForget.Visible = ClientConfig.AllowRemember(cfg.ServerId) && SavedSignIn.Exists(cfg.ServerId);
        failPanel.Visible = true;
        failPanel.BringToFront();
    }

    void ForgetSaved()
    {
        SavedSignIn.Forget(cfg.ServerId);
        Log.Write("the saved sign-in was forgotten at the person's request");
        signForget.Visible = false;
        failForget.Visible = false;
        if (Web) return;   // the page is sent the sign-in screen again by the caller
        if (usingSaved)
        {
            userBox.Text = "";
            ExitSavedMode();
        }
        else if (signPanel.Visible) LayoutSignCard();
    }

    /// <summary>The person picked another server in the list: this window now shows that server (a server open in another window cannot be taken over).</summary>
    void OnServerPicked()
    {
        if (suppressServerEvent) return;
        if (serverBox.SelectedItem is not ServerItem item || item.Cfg.ServerId == cfg.ServerId) return;
        if (!SwitchServer(item.Cfg)) return;
        ShowSignIn(null, null, true);
    }

    /// <summary>
    /// This window now shows <paramref name="target"/> (its lock is taken; the old server's is given up). False, with a notice on the sign-in
    /// screen, when that server is open in another window (which is brought forward instead).
    /// </summary>
    bool SwitchServer(ClientConfig target)
    {
        if (target.ServerId == cfg.ServerId) return true;
        var taken = TryLock(target.ServerId);
        if (taken is null)
        {
            BringForward(target);
            ShowSignIn("That server is already open in another window.", lastUser, true);
            return false;
        }
        CancelCheck();
        ReleaseLock();
        serverLock = taken;
        cfg = target;
        app = null;   // 2.6 RAPP: another server was chosen on the sign-in screen: it opens as a whole desktop
        Text = cfg.ShownName;
        foreach (var band in bands) band.Subtitle = cfg.ShownName;
        ClientConfig.SetLastServer(cfg.ServerId);
        lastUser = "";
        return true;
    }

    void OnConnectClicked()
    {
        if (!connectButton.Enabled) return;
        if (usingSaved && saved is { } sv)
        {
            saved = null;
            usingSaved = false;
            BeginSignIn(sv.User, sv.Password, true, false);
            return;
        }
        var user = userBox.Text.Trim();
        var password = passwordBox.Text;
        if (user.Length == 0 || password.Length == 0)
        {
            signMessage.Text = "Please type your user name and password.";
            LayoutSignCard();
            return;
        }
        var remember = rememberBox.Visible && rememberBox.Checked;
        passwordBox.Text = "";
        BeginSignIn(user, password, false, remember);
    }

    // ----- the password pre-check (2.3) -----

    /// <summary>
    /// A sign-in was given: the local limiter is consulted, then the server is asked whether the sign-in is right (the pre-check: in-band
    /// through the direct link, or through the SI Remote service for a tunnel server) while "Checking your sign-in…" shows. Only a
    /// right answer opens the remote screen (<see cref="Connect"/>, with the same credentials). A wrong one goes back to the sign-in
    /// screen with a plain sentence and counts for the limiter; "paused"/"blocked" shows the wait. When no answer can be read (an older
    /// server, or one that cannot be reached) the connection goes ahead as before 2.3, and the control itself says what happened.
    /// </summary>
    void BeginSignIn(string user, string password, bool fromSaved, bool remember)
    {
        var limiter = SignInLimiter.For(cfg.ServerId);
        var left = limiter.SecondsLeft;
        if (left > 0)
        {
            ShowPaused("wait", LocalWaitSentence, left, user);
            return;
        }
        HidePanels();
        StopTimerAndHost();
        CancelCheck();
        lastUser = user;
        ShowChecking();
        var mine = attempt;
        var cts = new CancellationTokenSource();
        checkCts = cts;
        var server = cfg;
        var token = cts.Token;
        Task.Run(() => PreCheckAsync(server, user, password, token)).ContinueWith(t =>
        {
            AuthCheckResult result;
            if (t.Status == TaskStatus.RanToCompletion) result = t.Result;
            else if (t.IsCanceled) return;
            else result = AuthCheckResult.NoAnswer;
            try
            {
                BeginInvoke(new Action(() =>
                {
                    if (mine != attempt || IsDisposed || token.IsCancellationRequested) return;
                    if (ReferenceEquals(checkCts, cts)) checkCts = null;
                    cts.Dispose();
                    OnPreChecked(result, user, password, fromSaved, remember);
                }));
            }
            catch { /* the window was closed meanwhile */ }
        });
    }

    /// <summary>Runs on a worker thread: makes sure the connector's local port answers, then asks the server.</summary>
    static async Task<AuthCheckResult> PreCheckAsync(ClientConfig server, string user, string password, CancellationToken ct)
    {
        if (!Launcher.PortListening(server.LocalPort) && !WaitForConnector(server.LocalPort))
            return new AuthCheckResult(false, "connector", "The SI Remote connector is not running. Restart the computer, or contact Solution Infotech if this keeps happening.", null);
        ct.ThrowIfCancellationRequested();
        var pc = "";
        try { pc = HardwareId.Collect().Id; } catch { pc = ""; }
        return server.IsDirect
            ? await DirectConnector.PreCheckAsync(server, user, password, pc, ct)
            : await SignInBridge.AuthCheckAsync(server.ServerId, user, password, pc, ct);
    }

    void OnPreChecked(AuthCheckResult result, string user, string password, bool fromSaved, bool remember)
    {
        if (result.Ok || result.Code == "none")
        {
            // right, or nothing to go by (an older server; a server that cannot be reached shows "Could not connect" as before)
            Connect(user, password, fromSaved, remember);
            return;
        }
        if (result.Code == "connector")
        {
            ShowFailed(result.Text);
            return;
        }
        if (result.IsWait)
        {
            if (fromSaved) Log.Write("the saved sign-in was not checked: the server asks this PC to wait");
            ShowPaused(result.Code, result.Text, result.RetryAfter ?? 900, user);
            return;
        }
        if (result.Code == "wrong")
        {
            var wait = SignInLimiter.For(cfg.ServerId).Wrong();
            if (fromSaved)
            {
                // The server is sure: that password is wrong (changed, most likely). A saved sign-in that is wrong would be tried at every
                // start and count as a wrong password at the server each time, so it is forgotten; the person signs in and may save again.
                SavedSignIn.Forget(cfg.ServerId);
                Log.Write("the saved sign-in was refused by the server as wrong and has been forgotten; asking for the sign-in again");
            }
            if (wait > 0)
            {
                ShowPaused("wait", LocalWaitSentence, wait, user);
                return;
            }
            ShowSignIn(result.Text, user, false, "wrong");
            return;
        }
        // locked, must change, disabled, hours, pc, error: the sentence on the sign-in screen (the person may try another account)
        if (fromSaved) Log.Write($"the saved sign-in was refused by the server ({result.Code}); asking for the sign-in again");
        ShowSignIn(result.Text, user, false, result.Code);
    }

    /// <summary>Stops a pre-check that is running (its late answer is ignored).</summary>
    void CancelCheck()
    {
        var c = checkCts;
        checkCts = null;
        if (c is null) return;
        try { c.Cancel(); } catch { }
        try { c.Dispose(); } catch { }
    }

    // ----- the control -----

    static void Try(Action action)
    {
        try { action(); }
        catch { /* a setting this version of Windows does not have; the control's default is fine */ }
    }

    /// <summary>
    /// Starts a connection. The "Connecting..." panel shows at once; when the local connector is not answering yet (it is started and
    /// waited for in the background, so the window never freezes) the control is created as soon as its port answers.
    /// </summary>
    void Connect(string user, string password, bool fromSaved, bool remember)
    {
        HidePanels();
        StopTimerAndHost();
        if (app is null) UseRemoteWindow();   // the pre-check said ok: the resizable, maximised window the remote screen is sized to
        else UseAppWindow();                   // 2.6 RAPP: the small window stays while connecting and goes out of sight once the app runs
        usedSaved = fromSaved;
        pendingSave = !fromSaved && remember && ClientConfig.AllowRemember(cfg.ServerId) ? (user, password) : null;
        everConnected = false;
        sawConnecting = false;
        zeroSince = null;
        startedAt = DateTime.UtcNow;
        lastUser = user;
        ShowConnecting();
        var port = cfg.LocalPort;
        if (Launcher.PortListening(port))
        {
            BeginControl(user, password);
            return;
        }
        var mine = attempt;
        Task.Run(() => WaitForConnector(port)).ContinueWith(t =>
        {
            var ok = t.Status == TaskStatus.RanToCompletion && t.Result;
            try
            {
                BeginInvoke(new Action(() =>
                {
                    if (mine != attempt || IsDisposed) return;
                    if (ok) BeginControl(user, password);
                    else ShowFailed("The SI Remote connector is not running. Restart the computer, or contact Solution Infotech if this keeps happening.");
                }));
            }
            catch { /* the window was closed meanwhile */ }
        });
    }

    /// <summary>Starts the connector service when it is not running and waits (up to about 25 seconds) for the server's local port. Runs on a worker thread.</summary>
    static bool WaitForConnector(int port)
    {
        try
        {
            using var s = new ServiceController(ClientConfig.ServiceName);
            if (s.Status != ServiceControllerStatus.Running)
            {
                s.Start();
                s.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(10));
            }
        }
        catch { /* standard users cannot start services; the service restarts itself */ }
        for (var i = 0; i < 75 && !Launcher.PortListening(port); i++) Thread.Sleep(200);
        return Launcher.PortListening(port);
    }

    /// <summary>Creates the Remote Desktop control and connects it.</summary>
    void BeginControl(string user, string password)
    {
        startedAt = DateTime.UtcNow;
        sentWidth = 0;
        sentHeight = 0;
        dynamicFailed = false;
        dynamicErrors = 0;
        scaled = false;
        try
        {
            var h = new RdpHost();
            ((System.ComponentModel.ISupportInitialize)h).BeginInit();
            h.Dock = DockStyle.Fill;
            Controls.Add(h);
            ((System.ComponentModel.ISupportInitialize)h).EndInit();
            host = h;
            var forceHandle = h.Handle; // creates the control now, so GetOcx has something to return
            if (forceHandle == IntPtr.Zero) throw new InvalidOperationException("The control has no window.");
            var raw = h.GetOcx();
            if (raw is null) throw new InvalidOperationException("The control did not start.");
            ocx = raw;
            Configure(raw, user, password);
            dynamic o = raw;
            o.Connect();
        }
        catch (Exception e)
        {
            // never log e.Message here: it could carry text the person typed
            var code = e is COMException comError ? " 0x" + comError.HResult.ToString("X8") : "";
            Log.Write($"the embedded Remote Desktop control could not start ({e.GetType().Name}{code})");
            FallBack();
            return;
        }
        if (ui is { } u) u.BringToFront(); else connectingPanel.BringToFront();
        timer.Start();
    }

    void Configure(object raw, string user, string password)
    {
        dynamic o = raw;
        o.Server = "127.0.0.1";
        dynamic adv = o.AdvancedSettings9;
        adv.RDPPort = cfg.LocalPort;

        // 2.6 RAPP: RemoteApp mode must be chosen before Connect. ITSRemoteProgram::RemoteProgramMode (VARIANT_BOOL) on the object the control's
        // RemoteProgram2 property (IMsRdpClient7 and later, ITSRemoteProgram2) returns; the older RemoteProgram property (IMsRdpClient5) is the fallback.
        // Documented at learn.microsoft.com (ITSRemoteProgram::RemoteProgramMode, IMsRdpClient7::RemoteProgram2).
        if (app is not null)
        {
            var modeSet = false;
            Try(() => { dynamic rp = o.RemoteProgram2; rp.RemoteProgramMode = true; modeSet = true; });
            if (!modeSet) Try(() => { dynamic rp = o.RemoteProgram; rp.RemoteProgramMode = true; modeSet = true; });
            if (!modeSet) throw new InvalidOperationException("RemoteApp mode is not available in this Remote Desktop control.");
        }

        var name = user;
        var domain = "";
        var slash = user.IndexOf('\\');
        if (slash > 0 && slash < user.Length - 1)
        {
            domain = user.Substring(0, slash);
            name = user.Substring(slash + 1);
        }
        if (domain.Length > 0) o.Domain = domain;
        o.UserName = name;

        try
        {
            ((IMsTscNonScriptableNative)raw).put_ClearTextPassword(password);
        }
        catch (Exception e)
        {
            // The control then shows its own sign-in screen of the server.
            Log.Write($"the password could not be handed to the control ({e.GetType().Name})");
        }

        adv.EnableCredSspSupport = true;
        // The private link has already proved who the server is and who this PC is, and the address the control sees is only this PC
        // itself, so the control's own check of the server's certificate would only show a warning that cannot be answered.
        adv.AuthenticationLevel = 0u;

        // 2.6 (FILES+PRINT): what this PC may share, as the server's check-in answer said (everything on for a server older than 2.6). A person's own
        // choices are enforced on the server. RedirectClipboard (IMsRdpClientAdvancedSettings5) and RedirectPrinters (IMsRdpClientAdvancedSettings) are
        // documented properties of the control; "text" (no files) is kept on the server by its clipboard levels, so here it is simply on.
        var share = ClientConfig.ShareOf(cfg.ServerId);
        Try(() => { adv.RedirectClipboard = share.ClipboardOn; });
        Try(() => { adv.RedirectPrinters = share.Print; });
        Try(() => { adv.RedirectDrives = ConfigureTransferDrive(raw, share); });
        // The picture is 1:1 while the window keeps its size. When the window changes size the picture is scaled for a moment
        // (SmartSizing, see BeginTransition) and the remote screen is resized to the window (see ApplyDisplaySize), which keeps it sharp.
        Try(() => { adv.SmartSizing = false; });
        Try(() => { adv.EnableAutoReconnect = true; });
        Try(() => { adv.MaxReconnectAttempts = 20; });
        Try(() => { adv.DisplayConnectionBar = false; });
        Try(() => { adv.PinConnectionBar = false; });

        // Speed. Every name below is a documented property of the Remote Desktop control.
        // NetworkConnectionType (IMsRdpClientAdvancedSettings7): 6 = LAN (10 Mbps or more), 4 = high-speed broadband (2 to 10 Mbps).
        // The direct link behaves like a LAN to the server; the private tunnel like fast broadband. (3 is "satellite", not broadband.)
        var lan = cfg.IsDirect;
        Try(() => { adv.NetworkConnectionType = lan ? 6u : 4u; });
        Try(() => { adv.BandwidthDetection = false; });                    // IMsRdpClientAdvancedSettings8: no measuring phase at the start
        Try(() => { adv.Compress = 1; });                                   // IMsTscAdvancedSettings: bulk compression on
        Try(() => { adv.BitmapPersistence = 1; });                          // persistent bitmap cache on (the property is spelled correctly here ...
        Try(() => { adv.BitmapPeristence = 1; });                           // ... and with the control's own misspelling in IMsTscAdvancedSettings)
        // PerformanceFlags = 0xA7 = TS_PERF_DISABLE_WALLPAPER (0x01) + TS_PERF_DISABLE_FULLWINDOWDRAG (0x02) + TS_PERF_DISABLE_MENUANIMATIONS (0x04)
        // + TS_PERF_DISABLE_CURSOR_SHADOW (0x20) + TS_PERF_ENABLE_FONT_SMOOTHING (0x80). Themes (0x08) stay on, desktop composition (0x100) and
        // enhanced graphics (0x10) are left off.
        Try(() => { adv.PerformanceFlags = 0xA7; });
        Try(() => { adv.keepAliveInterval = 60000; });                     // milliseconds; the control's minimum is 10000
        Try(() => { adv.GrabFocusOnConnect = true; });
        Try(() => { o.ColorDepth = 32; });                                  // IMsRdpClient: 8, 15, 16, 24 or 32 bits per pixel, before Connect
        // Sound stays on the server (AudioRedirectionMode 2 = do not play) so no audio travels over the link.
        Try(() => { dynamic secured = o.SecuredSettings2; secured.AudioRedirectionMode = 2; });

        // The size of the remote screen: the real pixels of the window (maximised by UseRemoteWindow before the control is made), at the screen's scale.
        var w = 0;
        var hgt = 0;
        var cs = ClientSize;   // the control fills the window
        // 2.6 RAPP: a published app's windows may be placed anywhere on this PC's screen, so the session is as large as the screen, not as the small sign-in window
        if (app is null && cs.Width >= 200 && cs.Height >= 200) { w = cs.Width; hgt = cs.Height; }
        else
        {
            var area = Screen.FromControl(this).WorkingArea;
            w = area.Width;
            hgt = area.Height;
        }
        w = Math.Min(8192, Math.Max(200, w)) & ~1;      // the width must be even
        hgt = Math.Min(8192, Math.Max(200, hgt));
        Try(() => { o.DesktopWidth = w; o.DesktopHeight = hgt; });
        sentWidth = w;
        sentHeight = hgt;

        // DesktopScaleFactor (100 to 500 percent) and DeviceScaleFactor (100, 140 or 180) are named properties of IMsRdpExtendedSettings,
        // not of the advanced settings.
        var scale = SnapScale(WindowDpi());
        Try(() =>
        {
            var ext = (IMsRdpExtendedSettingsNative)raw;
            object desktopScale = (uint)scale;
            ext.put_Property("DesktopScaleFactor", ref desktopScale);
            object deviceScale = 100u;
            ext.put_Property("DeviceScaleFactor", ref deviceScale);
        });
    }

    /// <summary>
    /// 2.6 (FILES+PRINT): the transfer folder as the only shared drive. When files are allowed and the folder has its letter (Transfer.Prepare), the
    /// control's drive list (IMsRdpClientNonScriptable3.DriveCollection) is walked and only that drive gets RedirectionState = true; every other drive
    /// is switched off. Returns what RedirectDrives (IMsRdpClientAdvancedSettings) should be: true only when exactly that one drive is marked, so a
    /// drive list that cannot be read never shares the whole PC.
    /// </summary>
    bool ConfigureTransferDrive(object raw, ShareInfo share)
    {
        if (!share.Transfer) return false;
        var letter = Transfer.Prepare();
        if (letter is null) return false;
        try
        {
            var drives = ((IMsRdpClientNonScriptable3Native)raw).get_DriveCollection();
            if (drives is null) { Log.Write("the control gave no drive list; files are not shared this time"); return false; }
            var count = drives.get_DriveCount();
            if (count > 64) count = 64;
            var marked = 0;
            for (uint i = 0; i < count; i++)
            {
                var d = drives.get_DriveByIndex(i);
                if (d is null) continue;
                var name = (d.get_Name() ?? "").Trim();
                var mine = name.StartsWith(letter, StringComparison.OrdinalIgnoreCase);
                d.put_RedirectionState(mine);
                if (mine) marked++;
            }
            if (marked == 1) return true;
            Log.Write(marked == 0 ? $"the transfer drive {letter} is not in the control's drive list; files are not shared this time" : "the drive list is not what was expected; files are not shared this time");
            return false;
        }
        catch (Exception e)
        {
            var code = e is COMException ce ? " 0x" + ce.HResult.ToString("X8") : "";
            Log.Write($"the drive list could not be set ({e.GetType().Name}{code}); files are not shared this time");
            return false;
        }
    }

    // ----- following the window size, smoothly -----
    //
    // Why a maximise or restore used to flicker and jump, and what is done about it:
    //  1. The window changes size at once, the remote screen only later (the server needs a moment to build the new picture). In
    //     between, the control showed a picture of the OLD size at 1:1: black margins when the window grew, scroll bars (and a picture
    //     that jumps with the cursor) when it shrank. Now, from the first resize on, the control scales the old picture to the window
    //     (SmartSizing on), so there are neither margins nor scroll bars and the picture follows the window like a photo.
    //  2. The remote screen is resized only once the window has stopped changing size (150 ms without a resize, or at the end of a drag
    //     of the frame), never on every step, so the server is asked once and the picture does not re-flow while the window is moving.
    //  3. 700 ms later (the server has sent the new picture by then) SmartSizing goes off again: from then on the picture is 1:1 and sharp.
    //  4. The control's host window does not erase its background (RdpHost), the form and all panels paint in an off-screen buffer, and
    //     the control is never created or destroyed by maximise, restore or full screen (F11 changes the window style in place).

    void SetSmartSizing(bool on)
    {
        var o = ocx;
        if (o is null) return;
        Try(() => { dynamic d = o; d.AdvancedSettings9.SmartSizing = on; });
    }

    /// <summary>The window changed size while connected: scale the picture now, resize the remote screen when the window has settled.</summary>
    void BeginTransition()
    {
        if (ocx is null || host is null || dynamicFailed || !everConnected) return;
        var w = Math.Min(8192, Math.Max(200, host.ClientSize.Width)) & ~1;
        var h = Math.Min(8192, Math.Max(200, host.ClientSize.Height));
        if (!scaled && w == sentWidth && h == sentHeight) return;   // nothing to follow (for example a minimise and restore)
        if (!scaled)
        {
            scaled = true;
            SetSmartSizing(true);
        }
        restoreTimer.Stop();
        settleTimer.Stop();
        if (!inSizeMove) settleTimer.Start();
    }

    /// <summary>The window stopped changing size: ask for the remote screen of the new size, then (after the picture arrived) go back to 1:1.</summary>
    void Settle()
    {
        settleTimer.Stop();
        if (ocx is null) return;
        var sent = ApplyDisplaySize();
        restoreTimer.Stop();
        restoreTimer.Interval = sent ? 700 : 120;
        restoreTimer.Start();
    }

    void EndScaling()
    {
        if (!scaled) return;
        if (dynamicFailed) { scaled = false; return; }   // this control cannot follow the size: the picture stays scaled
        if (inSizeMove || WindowState == FormWindowState.Minimized) return;
        SetSmartSizing(false);
        scaled = false;
    }

    /// <summary>
    /// Asks the connected session to follow the window: UpdateSessionDisplaySettings (IMsRdpClient9) changes the remote resolution
    /// without reconnecting. If the control does not have it, the picture is scaled to the window instead. True when a new size was sent.
    /// </summary>
    bool ApplyDisplaySize()
    {
        if (ocx is null || host is null || dynamicFailed) return false;
        if (WindowState == FormWindowState.Minimized) return false;
        try { if (ReadState() != 1) return false; }
        catch { return false; }
        var w = Math.Min(8192, Math.Max(200, host.ClientSize.Width)) & ~1;
        var h = Math.Min(8192, Math.Max(200, host.ClientSize.Height));
        if (w == sentWidth && h == sentHeight) return false;
        var dpi = WindowDpi();
        var scale = SnapScale(dpi);
        // physical size in millimetres (the unit is not stated in the control's documentation; it is the unit of the display protocol)
        var mmWidth = (uint)Math.Min(10000, Math.Max(10, (int)Math.Round(w * 25.4 / dpi)));
        var mmHeight = (uint)Math.Min(10000, Math.Max(10, (int)Math.Round(h * 25.4 / dpi)));
        try
        {
            dynamic o = ocx;
            o.UpdateSessionDisplaySettings((uint)w, (uint)h, mmWidth, mmHeight, 0u, (uint)scale, 100u);
            sentWidth = w;
            sentHeight = h;
            dynamicErrors = 0;
            return true;
        }
        catch (COMException)
        {
            // a passing refusal (for example while reconnecting); give up only when it keeps happening
            dynamicErrors++;
            if (dynamicErrors >= 3) UseScaledPicture("the control keeps refusing it");
        }
        catch (Exception)
        {
            UseScaledPicture("the control does not have it");
        }
        return false;
    }

    void UseScaledPicture(string why)
    {
        dynamicFailed = true;
        Log.Write("the remote screen cannot follow the window size (" + why + "); the picture is scaled instead");
        SetSmartSizing(true);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);   // lays out the control first, so its new size can be read below
        if (ocx is not null && everConnected && !dynamicFailed && WindowState != FormWindowState.Minimized) BeginTransition();
    }

    protected override void OnResizeBegin(EventArgs e)
    {
        base.OnResizeBegin(e);
        inSizeMove = true;
        settleTimer.Stop();
    }

    protected override void OnResizeEnd(EventArgs e)
    {
        base.OnResizeEnd(e);
        inSizeMove = false;
        if (scaled && !dynamicFailed) Settle();
    }

    int ReadState()
    {
        dynamic o = ocx!;
        int state = Convert.ToInt32(o.Connected);
        return state;
    }

    void OnTick(object? sender, EventArgs e)
    {
        try
        {
            Poll();
        }
        catch (Exception ex)
        {
            Log.Write($"the connection could not be read ({ex.GetType().Name})");
            timer.Stop();
            if (everConnected) Close(); else FallBack();
        }
    }

    void Poll()
    {
        if (ocx is null) return;
        var state = ReadState();
        var now = DateTime.UtcNow;
        var seconds = (now - startedAt).TotalSeconds;

        if (state == 1)
        {
            var firstTime = !everConnected;
            everConnected = true;
            sawConnecting = true;
            zeroSince = null;
            if (firstTime)
            {
                BackColor = Color.Black;
                connectingPanel.Visible = false;
                if (ui is { } u) u.Visible = false;   // the remote screen is behind the web screens
                SignInLimiter.For(cfg.ServerId).Clear();
                // the window may have been resized while connecting
                if (app is null) BeginTransition();
            }
            if (app is not null && !appStarted) StartApp();   // 2.6 RAPP: the program is started once the session is connected (ServerStartProgram needs that)
            if (pendingSave is { } p)
            {
                pendingSave = null;
                if (SavedSignIn.Save(cfg.ServerId, p.User, p.Password)) Log.Write("the sign-in was saved on this PC");
                else Log.Write("the sign-in could not be saved on this PC");
            }
            return;
        }
        if (state == 2)
        {
            sawConnecting = true;
            zeroSince = null;
            if (!everConnected && seconds > ConnectSeconds) ShowFailed();
            return;
        }

        // not connected
        if (everConnected)
        {
            if (zeroSince is null) zeroSince = now;
            else if ((now - zeroSince.Value).TotalSeconds >= 3)
            {
                timer.Stop();
                Close();
            }
            return;
        }
        if (sawConnecting && seconds <= RejectSeconds && Launcher.PortListening(cfg.LocalPort))
        {
            // The link is up, but Windows ended the attempt before a session started: most likely the user name or password.
            // The window cannot tell a wrong password from a server that is off or unreachable (the connector's local port answers in both
            // cases), so the saved sign-in is kept: the person can remove it with "Forget the saved sign-in" or replace it by signing in again.
            var wasSaved = usedSaved;
            if (wasSaved) Log.Write("the connection ended early with the saved sign-in; asking for the sign-in again");
            ShowSignIn(wasSaved
                ? "The saved sign-in was not accepted, or the office server could not be reached. Sign in again, or try later."
                : "Windows did not accept that user name or password, or the office server could not be reached.", lastUser, false);
            return;
        }
        if (seconds > ConnectSeconds) ShowFailed();
    }

    /// <summary>Stops the timer and takes the control away (the session is ended on this side).</summary>
    void StopTimerAndHost()
    {
        attempt++;
        timer.Stop();
        settleTimer.Stop();
        restoreTimer.Stop();
        scaled = false;
        var o = ocx;
        ocx = null;
        if (o is not null)
        {
            try
            {
                dynamic d = o;
                if (Convert.ToInt32(d.Connected) != 0) d.Disconnect();
            }
            catch { }
        }
        var h = host;
        host = null;
        if (h is not null)
        {
            try { Controls.Remove(h); } catch { }
            try { h.Dispose(); } catch { }
        }
    }

    // ----- 2.6 RAPP: a published app -----

    /// <summary>
    /// Asks the connected session to start the published program: ITSRemoteProgram::ServerStartProgram(bstrExecutablePath, bstrFilePath, bstrWorkingDirectory,
    /// vbExpandEnvVarInWorkingDirectoryOnServer, bstrArguments, vbExpandEnvVarInArgumentsOnServer) — documented as valid only on a connected session.
    /// The server starts the program only when it is on its published list (the monitor keeps that list). A refusal is tried again at the next poll
    /// for a few seconds (the session may still be finishing its sign-in); then the person is told.
    /// </summary>
    void StartApp()
    {
        if (app is null || ocx is null) return;
        try
        {
            dynamic o = ocx;
            dynamic rp;
            try { rp = o.RemoteProgram2; }
            catch (Exception) { rp = o.RemoteProgram; }
            rp.ServerStartProgram(app.Exe, "", "", false, app.Args, false);
            appStarted = true;
            Log.Write($"published app started: {app.Name}");
            HideAppWindow();
        }
        catch (Exception e)
        {
            appStartTries++;
            var code = e is COMException comError ? " 0x" + comError.HResult.ToString("X8") : "";
            if (appStartTries >= AppStartTries)
            {
                Log.Write($"the published app could not be started ({e.GetType().Name}{code})");
                timer.Stop();
                ShowFailed($"{app.Name} could not be started on {cfg.ShownName}. It may no longer be published, or the server does not allow it. Ask your administrator, or open the whole desktop with the SI Remote shortcut.");
            }
        }
    }

    /// <summary>
    /// The window of a published app before it connects: the small sign-in window without a taskbar button of its own (the program's windows get
    /// theirs). Set before the control exists: changing ShowInTaskbar later would rebuild the window and with it the control.
    /// </summary>
    void UseAppWindow()
    {
        try
        {
            if (ShowInTaskbar) ShowInTaskbar = false;
            UseCompactWindow();
        }
        catch (Exception e)
        {
            Log.Write($"the window could not be prepared for a published app ({e.GetType().Name})");
        }
    }

    /// <summary>The app runs: this window goes out of sight (moved off the screen and made fully transparent; neither rebuilds the control, which keeps the session).</summary>
    void HideAppWindow()
    {
        if (appHidden || !IsHandleCreated) return;
        try
        {
            Opacity = 0;
            SetWindowPos(Handle, IntPtr.Zero, -32000, -32000, 0, 0, SwpNoSize | SwpNoZOrder);
            appHidden = true;
        }
        catch (Exception e)
        {
            Log.Write($"the window of a published app could not be hidden ({e.GetType().Name})");
        }
    }

    /// <summary>Back in sight (the app ended badly and a sentence must be shown).</summary>
    void UnhideAppWindow()
    {
        appHidden = false;
        try
        {
            Opacity = 1;
            if (IsHandleCreated) CenterToScreen();
        }
        catch (Exception e)
        {
            Log.Write($"the window of a published app could not be shown again ({e.GetType().Name})");
        }
    }

    /// <summary>The old way: mstsc.exe with a .rdp file. Used when the control cannot start and by the "Open with Remote Desktop" button.</summary>
    void FallBack()
    {
        CancelCheck();
        StopTimerAndHost();
        if (app is not null)
        {
            // 2.6 RAPP: the Remote Desktop program would show the whole desktop, which is not what the shortcut promised
            Log.Write("the published app cannot be shown: the embedded Remote Desktop control did not work");
            ShowFailed($"{app.Name} could not be opened. Open the whole desktop with the SI Remote shortcut instead, or contact your IT team.");
            return;
        }
        Log.Write("opening the Remote Desktop program instead of SI Remote's own window");
        if (!Launcher.StartMstsc(cfg))
        {
            MessageBox.Show(this, "SI Remote could not open the remote desktop. Please restart this computer or contact your IT team.",
                "SI Remote", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        Close();
    }

    // ----- full screen and closing -----

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.F11)
        {
            if (!compact) ToggleFullScreen();   // the small sign-in window has no full screen
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    /// <summary>
    /// F11. The window style is changed in place (no title bar, no frame, the whole screen) with the Windows calls themselves: changing
    /// FormBorderStyle or WindowState from here would rebuild the form's window, and with it the control, and the screen would flash.
    /// </summary>
    void ToggleFullScreen()
    {
        if (!IsHandleCreated) return;
        try
        {
            if (!fullScreen)
            {
                fullScreenStyle = GetWindowLongPtr(Handle, GwlStyle).ToInt64();
                fullScreenPlacement = new WindowPlacement { Length = Marshal.SizeOf<WindowPlacement>() };
                GetWindowPlacement(Handle, ref fullScreenPlacement);
                var bounds = Screen.FromHandle(Handle).Bounds;
                if (WindowState == FormWindowState.Maximized) ShowWindow(Handle, SwRestore);
                SetWindowLongPtr(Handle, GwlStyle, new IntPtr(fullScreenStyle & ~(WsCaption | WsThickFrame)));
                SetWindowPos(Handle, IntPtr.Zero, bounds.Left, bounds.Top, bounds.Width, bounds.Height, SwpNoZOrder | SwpFrameChanged);
                fullScreen = true;
            }
            else
            {
                SetWindowLongPtr(Handle, GwlStyle, new IntPtr(fullScreenStyle));
                SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoZOrder | SwpFrameChanged);
                SetWindowPlacement(Handle, ref fullScreenPlacement);
                fullScreen = false;
            }
        }
        catch (Exception e)
        {
            Log.Write($"full screen could not be switched ({e.GetType().Name})");
        }
    }

    /// <summary>Gives up this window's lock on its server. Must run on the thread that took the lock (the window's thread).</summary>
    void ReleaseLock()
    {
        var m = serverLock;
        serverLock = null;
        if (m is null) return;
        try { m.ReleaseMutex(); } catch { }
        m.Dispose();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        try { CancelCheck(); } catch { }
        try { StopTimerAndHost(); } catch { }
        timer.Dispose();
        settleTimer.Dispose();
        restoreTimer.Dispose();
        waitTimer.Dispose();
        var u = ui;
        ui = null;
        if (u is not null)
        {
            try { u.Dispose(); } catch { }
        }
        ReleaseLock();
        base.OnFormClosed(e);
    }
}
