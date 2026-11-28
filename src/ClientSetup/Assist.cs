using System.Diagnostics;
using System.Drawing.Imaging;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace SIRemote;

/// <summary>2.9: a remote-help session the check-in answer offers: who asks, whether they asked for mouse and keyboard too, and the session's own secret.</summary>
internal sealed record AssistOffer(string Id, string Secret, string By, bool Control, string State)
{
    public static AssistOffer? Parse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("assist", out var a) || a.ValueKind != JsonValueKind.Object) return null;
        var id = Jx.Str(a, "id");
        var secret = Jx.Str(a, "secret");
        if (id.Length != 16 || !id.All(char.IsAsciiHexDigit) || secret.Length < 16 || secret.Length > 64) return null;
        var by = Jx.Str(a, "by");
        if (by.Length > 120) by = by.Substring(0, 120);
        return new AssistOffer(id, secret, by.Length > 0 ? by : "Your administrator", a.TryGetProperty("control", out var c) && c.ValueKind == JsonValueKind.True, Jx.Str(a, "state"));
    }
}

/// <summary>
/// 2.9: remote help on the person's side (the per-user helper, in the session at the PC's own screen). When the directive carries a session, the
/// person is asked first: Allow / Allow with mouse and keyboard (only when the admin asked for it) / Don't allow (no answer in two minutes = no).
/// After an Allow, pictures of the screen go to the SI Remote service about twice a second (an unchanged screen is not sent again) and the
/// admin's clicks and keys come back with each answer. A bar at the top of the screen says who is watching and has Stop. Nothing is seen before
/// the person allows it, and it ends when either side stops, when the admin closes the window, or after two hours.
/// </summary>
internal sealed class AssistHelper : IDisposable
{
    [DllImport("kernel32.dll")]
    static extern uint WTSGetActiveConsoleSessionId();

    static readonly HttpClient Http = new() { BaseAddress = new Uri(Secrets.ProvisionBase), Timeout = TimeSpan.FromSeconds(20) };
    readonly Control ui;
    string asked = "";        // the session the person was asked about (never asked twice)
    string running = "";      // the session that is sending pictures now
    AssistConsent? consent;
    AssistBar? bar;
    CancellationTokenSource? cts;

    public AssistHelper(Control ui) { this.ui = ui; }

    static bool AtTheScreen()
    {
        try { return Process.GetCurrentProcess().SessionId == (int)WTSGetActiveConsoleSessionId(); }
        catch { return true; }
    }

    /// <summary>Called with every new read of the directive (UI thread).</summary>
    public void Update(DeviceDirective d)
    {
        if (d.AssistId.Length == 0)
        {
            if (consent is not null && !consent.IsDisposed) consent.Close();
            consent = null;
            if (running.Length > 0) Stop("the session ended", false);
            return;
        }
        if (d.AssistId == running || d.AssistId == asked || !AtTheScreen()) return;
        asked = d.AssistId;
        var offer = new AssistOffer(d.AssistId, d.AssistSecret, d.AssistBy, d.AssistControl, "asking");
        consent = new AssistConsent(offer.By, offer.Control);
        consent.Answered += (allow, control) => _ = AnswerAsync(offer, allow, control);
        consent.Show();
        Log.Write($"remote help asked by {offer.By}");
    }

    async Task AnswerAsync(AssistOffer offer, bool allow, bool control)
    {
        try
        {
            using var r = await Http.PostAsJsonAsync("/api/assist/answer", new Dictionary<string, object?> { ["id"] = offer.Id, ["secret"] = offer.Secret, ["allow"] = allow, ["control"] = control });
            using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
            var status = Jx.Str(doc.RootElement, "status");
            Log.Write($"remote help {(allow ? "allowed" : "refused")} ({status})");
            if (!allow || status != "live") return;
            var granted = doc.RootElement.TryGetProperty("control", out var c) && c.ValueKind == JsonValueKind.True;
            ui.BeginInvoke(new Action(() => Begin(offer, granted)));
        }
        catch (Exception e) { Log.Write($"remote help answer failed ({e.GetType().Name})"); }
    }

    void Begin(AssistOffer offer, bool control)
    {
        Stop(null, false);
        running = offer.Id;
        bar = new AssistBar(offer.By, control);
        bar.StopClicked += () => Stop("stopped by the person", true, offer);
        bar.Show();
        var source = new CancellationTokenSource();
        cts = source;
        _ = Task.Run(() => Loop(offer, control, source.Token));
    }

    void Stop(string? why, bool tellService, AssistOffer? offer = null)
    {
        try { cts?.Cancel(); } catch { }
        cts = null;
        if (bar is not null && !bar.IsDisposed) bar.Close();
        bar = null;
        if (running.Length > 0 && why is not null) Log.Write($"remote help ended: {why}");
        if (tellService && offer is not null)
            _ = Task.Run(async () => { try { using var _r = await Http.PostAsJsonAsync("/api/assist/end", new Dictionary<string, object?> { ["id"] = offer.Id, ["secret"] = offer.Secret }); } catch { } });
        running = "";
    }

    async Task Loop(AssistOffer offer, bool control, CancellationToken ct)
    {
        byte[]? last = null;
        var failures = 0;
        while (!ct.IsCancellationRequested)
        {
            var started = Environment.TickCount64;
            try
            {
                var (jpeg, w, h) = AssistCapture.Screen();
                var same = last is not null && jpeg.AsSpan().SequenceEqual(last.AsSpan());
                using var req = new HttpRequestMessage(HttpMethod.Post, "/api/assist/frame") { Content = new ByteArrayContent(same ? Array.Empty<byte>() : jpeg) };
                req.Content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
                req.Headers.TryAddWithoutValidation("X-Assist-Id", offer.Id);
                req.Headers.TryAddWithoutValidation("X-Assist-Secret", offer.Secret);
                req.Headers.TryAddWithoutValidation("X-Assist-W", w.ToString());
                req.Headers.TryAddWithoutValidation("X-Assist-H", h.ToString());
                using var r = await Http.SendAsync(req, ct);
                using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync(ct));
                var root = doc.RootElement;
                var status = Jx.Str(root, "status");
                if (status != "live")
                {
                    ui.BeginInvoke(new Action(() => { if (running == offer.Id) Stop(status == "ended" ? "the admin stopped it" : "the session is over (" + status + ")", false); }));
                    return;
                }
                if (!same) last = jpeg;
                failures = 0;
                if (control && root.TryGetProperty("input", out var input) && input.ValueKind == JsonValueKind.Array && input.GetArrayLength() > 0)
                    AssistInput.Apply(input);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception e)
            {
                if (++failures >= 15)
                {
                    Log.Write($"remote help stopped: the service could not be reached ({e.GetType().Name})");
                    ui.BeginInvoke(new Action(() => { if (running == offer.Id) Stop("no connection", false); }));
                    return;
                }
                try { await Task.Delay(1000, ct); } catch { return; }
            }
            var wait = 450 - (int)(Environment.TickCount64 - started);
            if (wait > 0) { try { await Task.Delay(wait, ct); } catch { return; } }
        }
    }

    public void Dispose()
    {
        Stop(null, false);
        consent?.Dispose();
    }
}

/// <summary>2.9: the picture of the whole screen (all monitors) for remote help: at most 1366 pixels wide, with the mouse pointer drawn in.</summary>
internal static class AssistCapture
{
    const int MaxWidth = 1366;
    const long Quality = 55L;
    static readonly ImageCodecInfo? Jpeg = ImageCodecInfo.GetImageEncoders().FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);

    public static (byte[] Jpeg, int W, int H) Screen()
    {
        var v = SystemInformation.VirtualScreen;
        if (v.Width <= 0 || v.Height <= 0) return (Array.Empty<byte>(), 0, 0);
        using var full = new Bitmap(v.Width, v.Height);
        using (var g = Graphics.FromImage(full))
        {
            g.CopyFromScreen(v.Left, v.Top, 0, 0, v.Size);
            try
            {
                var p = Cursor.Position;
                Cursors.Default.Draw(g, new Rectangle(p.X - v.Left, p.Y - v.Top, 32, 32));
            }
            catch { /* no pointer in the picture */ }
        }
        Bitmap toSave = full;
        Bitmap? scaled = null;
        if (v.Width > MaxWidth)
        {
            var h = Math.Max(1, (int)Math.Round(v.Height * (MaxWidth / (double)v.Width)));
            scaled = new Bitmap(MaxWidth, h);
            using (var g = Graphics.FromImage(scaled)) { g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear; g.DrawImage(full, 0, 0, MaxWidth, h); }
            toSave = scaled;
        }
        using var ms = new MemoryStream();
        using var ep = new EncoderParameters(1);
        ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, Quality);
        if (Jpeg is not null) toSave.Save(ms, Jpeg, ep); else toSave.Save(ms, ImageFormat.Jpeg);
        scaled?.Dispose();
        return (ms.ToArray(), v.Width, v.Height);
    }
}

/// <summary>2.9: the admin's clicks and keys, played on this PC with SendInput (as if the person did them; programs run as administrator are out of reach).</summary>
internal static class AssistInput
{
    [StructLayout(LayoutKind.Sequential)]
    struct INPUT { public uint type; public InputUnion U; }
    [StructLayout(LayoutKind.Explicit)]
    struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)]
    struct MOUSEINPUT { public int dx; public int dy; public uint mouseData; public uint dwFlags; public uint time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)]
    struct KEYBDINPUT { public ushort wVk; public ushort wScan; public uint dwFlags; public uint time; public IntPtr dwExtraInfo; }

    [DllImport("user32.dll", SetLastError = true)]
    static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    const uint InputMouse = 0, InputKeyboard = 1;
    const uint MouseMove = 0x0001, LeftDown = 0x0002, LeftUp = 0x0004, RightDown = 0x0008, RightUp = 0x0010, MiddleDown = 0x0020, MiddleUp = 0x0040,
        Wheel = 0x0800, VirtualDesk = 0x4000, Absolute = 0x8000;
    const uint KeyUp = 0x0002, Unicode = 0x0004, Extended = 0x0001;

    static readonly Dictionary<string, (ushort Vk, bool Ext)> Keys = new(StringComparer.Ordinal)
    {
        ["Enter"] = (0x0D, false), ["Tab"] = (0x09, false), ["Escape"] = (0x1B, false), ["Backspace"] = (0x08, false), ["Delete"] = (0x2E, true),
        ["Home"] = (0x24, true), ["End"] = (0x23, true), ["PageUp"] = (0x21, true), ["PageDown"] = (0x22, true), ["Insert"] = (0x2D, true),
        ["ArrowLeft"] = (0x25, true), ["ArrowUp"] = (0x26, true), ["ArrowRight"] = (0x27, true), ["ArrowDown"] = (0x28, true), [" "] = (0x20, false),
    };

    static void Send(params INPUT[] inputs)
    {
        if (inputs.Length == 0) return;
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    static INPUT Mouse(uint flags, double x, double y, uint data = 0) => new()
    {
        type = InputMouse,
        U = new InputUnion { mi = new MOUSEINPUT { dx = (int)Math.Round(Math.Clamp(x, 0, 1) * 65535), dy = (int)Math.Round(Math.Clamp(y, 0, 1) * 65535), mouseData = data, dwFlags = flags | Absolute | VirtualDesk } },
    };

    static INPUT Key(ushort vk, bool up, bool ext = false) => new()
    {
        type = InputKeyboard,
        U = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = (up ? KeyUp : 0) | (ext ? Extended : 0) } },
    };

    static INPUT Char(char c, bool up) => new()
    {
        type = InputKeyboard,
        U = new InputUnion { ki = new KEYBDINPUT { wVk = 0, wScan = c, dwFlags = Unicode | (up ? KeyUp : 0) } },
    };

    public static void Apply(JsonElement events)
    {
        foreach (var e in events.EnumerateArray())
        {
            try { One(e); } catch (Exception x) { Log.Write($"remote help input: {x.GetType().Name}"); }
        }
    }

    static void One(JsonElement e)
    {
        var t = Jx.Str(e, "t");
        double X() => Jx.Num(e, "x") ?? 0;
        double Y() => Jx.Num(e, "y") ?? 0;
        var b = Jx.Str(e, "b");
        var (down, up) = b == "right" ? (RightDown, RightUp) : b == "middle" ? (MiddleDown, MiddleUp) : (LeftDown, LeftUp);
        switch (t)
        {
            case "move": Send(Mouse(MouseMove, X(), Y())); break;
            case "down": Send(Mouse(MouseMove, X(), Y()), Mouse(down, X(), Y())); break;
            case "up": Send(Mouse(MouseMove, X(), Y()), Mouse(up, X(), Y())); break;
            case "click": Send(Mouse(MouseMove, X(), Y()), Mouse(down, X(), Y()), Mouse(up, X(), Y())); break;
            case "dbl": Send(Mouse(MouseMove, X(), Y()), Mouse(down, X(), Y()), Mouse(up, X(), Y()), Mouse(down, X(), Y()), Mouse(up, X(), Y())); break;
            case "wheel":
            {
                var d = (int)Math.Clamp(Jx.Num(e, "d") ?? 0, -20, 20);
                if (d != 0) Send(Mouse(MouseMove, X(), Y()), Mouse(Wheel, X(), Y(), unchecked((uint)(-d * 120))));
                break;
            }
            case "text":
            {
                var s = Jx.Str(e, "s");
                var list = new List<INPUT>();
                foreach (var c in s.Take(200)) { list.Add(Char(c, false)); list.Add(Char(c, true)); }
                Send(list.ToArray());
                break;
            }
            case "key":
            {
                var k = Jx.Str(e, "k");
                (ushort Vk, bool Ext) key;
                if (Keys.TryGetValue(k, out var named)) key = named;
                else if (k.Length == 1 && char.IsAsciiLetterOrDigit(k[0])) key = (char.ToUpperInvariant(k[0]), false);
                else if (k.Length >= 2 && k[0] == 'F' && int.TryParse(k.AsSpan(1), out var fn) && fn is >= 1 and <= 12) key = ((ushort)(0x6F + fn), false);
                else return;
                bool Flag(string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
                var mods = new List<ushort>();
                if (Flag("ctrl")) mods.Add(0x11);
                if (Flag("alt")) mods.Add(0x12);
                if (Flag("shift")) mods.Add(0x10);
                if (Flag("win")) mods.Add(0x5B);
                var seq = new List<INPUT>();
                foreach (var m in mods) seq.Add(Key(m, false, m == 0x5B));
                seq.Add(Key(key.Vk, false, key.Ext));
                seq.Add(Key(key.Vk, true, key.Ext));
                for (var i = mods.Count - 1; i >= 0; i--) seq.Add(Key(mods[i], true, mods[i] == 0x5B));
                Send(seq.ToArray());
                break;
            }
        }
    }
}

/// <summary>2.9: "&lt;admin&gt; wants to see your screen" — the person's answer. No answer in two minutes counts as Don't allow.</summary>
internal sealed class AssistConsent : Form
{
    public event Action<bool, bool>? Answered;
    readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    int left = 120;
    bool done;
    readonly Label countdown = new() { AutoSize = true, ForeColor = Theme.Muted, Font = Theme.F(9), Margin = new Padding(0, 8, 0, 0) };

    public AssistConsent(string by, bool askedControl)
    {
        Text = "SI Remote — remote help";
        TopMost = true;
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = false; MaximizeBox = false; ShowInTaskbar = true;
        BackColor = Color.White;
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        var st = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Padding = new Padding(22, 18, 22, 16) };
        st.Controls.Add(Theme.H1("Remote help"));
        st.Controls.Add(Theme.P($"{by} wants to see your screen to help you." + (askedControl ? " They also ask to use your mouse and keyboard." : ""), 420));
        st.Controls.Add(Theme.P("You see a bar at the top of the screen while it lasts, and you can stop it there at any time.", 420, Theme.Muted, 9.5f));
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = true, MaximumSize = new Size(430, 0), Margin = new Padding(0, 8, 0, 0) };
        var allow = Theme.Primary(askedControl ? "Allow watching only" : "Allow");
        allow.Click += (_, _) => Answer(true, false);
        row.Controls.Add(allow);
        if (askedControl)
        {
            var full = Theme.Primary("Allow, with mouse and keyboard");
            full.Click += (_, _) => Answer(true, true);
            row.Controls.Add(full);
        }
        var no = Theme.Secondary("Don't allow");
        no.Click += (_, _) => Answer(false, false);
        row.Controls.Add(no);
        st.Controls.Add(row);
        st.Controls.Add(countdown);
        Controls.Add(st);
        timer.Tick += (_, _) => { left--; countdown.Text = $"Not allowed unless you answer within {left} seconds."; if (left <= 0) Answer(false, false); };
        countdown.Text = $"Not allowed unless you answer within {left} seconds.";
        timer.Start();
        FormClosing += (_, _) => { if (!done) { done = true; Answered?.Invoke(false, false); } };
        Shown += (_, _) => { try { Activate(); } catch { } };
    }

    void Answer(bool allow, bool control)
    {
        if (done) return;
        done = true;
        timer.Stop();
        Answered?.Invoke(allow, control);
        Close();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) timer.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>2.9: the bar at the top of the screen while an admin can see it: who, whether they may use mouse and keyboard, and Stop.</summary>
internal sealed class AssistBar : Form
{
    public event Action? StopClicked;
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ExStyle |= 0x08000000 | 0x00000080; return cp; } }   // no activate, tool window

    public AssistBar(string by, bool control)
    {
        FormBorderStyle = FormBorderStyle.None;
        TopMost = true;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(0xC0, 0x32, 0x2A);
        var text = new Label
        {
            Text = $"●  {by} can see your screen" + (control ? " and use your mouse and keyboard" : ""), AutoSize = true, ForeColor = Color.White,
            Font = Theme.F(10, FontStyle.Bold), Margin = new Padding(12, 9, 12, 0),
        };
        var stop = new Button { Text = "Stop", AutoSize = true, FlatStyle = FlatStyle.Flat, BackColor = Color.White, ForeColor = Theme.Bad, Font = Theme.F(9.5f, FontStyle.Bold), Margin = new Padding(4, 5, 8, 5), Cursor = Cursors.Hand };
        stop.FlatAppearance.BorderSize = 0;
        stop.Click += (_, _) => StopClicked?.Invoke();
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Dock = DockStyle.Fill, BackColor = BackColor };
        row.Controls.Add(text);
        row.Controls.Add(stop);
        Controls.Add(row);
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Load += (_, _) =>
        {
            var wa = System.Windows.Forms.Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 800);
            Location = new Point(wa.Left + (wa.Width - Width) / 2, wa.Top);
        };
    }
}
