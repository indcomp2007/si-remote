using System.Net.Http.Json;
using System.ServiceProcess;
using System.Text.Json;

namespace SIRemote;

/// <summary>One line of the diagnosis shown to the person.</summary>
internal sealed record DiagStep(string Label, string State, string Detail);   // State: "ok" | "bad" | "warn"

/// <summary>The result of a connection diagnosis: the steps, a one-line verdict, whether the problem is at this PC's end, and the reasons.</summary>
internal sealed record DiagResult(List<DiagStep> Steps, string Verdict, bool AtYourEnd, List<string> Reasons, bool Reported);

/// <summary>
/// 2.9: "Why can't I connect?" for the end user. Checks, in order: this PC has internet, the SI Remote background service is running, the server's
/// local connection is open, and then asks the SI Remote service what it knows about the server (is it online, is the Remote Desktop port open, is
/// this PC blocked). It shows the person a plain reason, and — through the cloud service — records the problem on the PC and e-mails the server's
/// administrators with the device, the organisation and the likely cause (port closed, server down, …). The password is never part of this.
/// </summary>
internal static class ConnectionDiag
{
    static readonly HttpClient Http = new() { BaseAddress = new Uri(Secrets.ProvisionBase), Timeout = TimeSpan.FromSeconds(20) };

    public static async Task<DiagResult> RunAsync(ClientConfig cfg, CancellationToken ct = default)
    {
        var steps = new List<DiagStep>();

        // 1. internet / the SI Remote service in the cloud
        var net = await CanReachCloudAsync(ct);
        steps.Add(new DiagStep("Internet", net ? "ok" : "bad", net ? "This PC can reach the internet." : "This PC cannot reach the internet."));

        // 2. the background service on this PC
        var service = ServiceRunning();
        steps.Add(new DiagStep("SI Remote background service", service ? "ok" : "bad",
            service ? "Running on this PC." : "Not running on this PC."));

        // 3. the server's local connection (the connector's loopback port); try to start the service first
        var port = Launcher.PortListening(cfg.LocalPort);
        if (!port && service) { try { port = await Task.Run(() => WaitBriefly(cfg.LocalPort), ct); } catch { } }
        steps.Add(new DiagStep("Connection to " + cfg.ShownName, port ? "ok" : "bad",
            port ? "SI Remote's connection is open on this PC." : "SI Remote's connection is not open on this PC."));

        // 4. what the cloud service knows about the server (and record + e-mail the admins)
        DiagCloud? cloud = null;
        if (net && ClientConfig.LoadDevice(cfg.ServerId) is { } dev)
        {
            cloud = await AskCloudAsync(dev.Id, dev.Secret, service, port, net, cfg.ConnectionMode, ct);
        }
        if (cloud is not null)
        {
            steps.Add(new DiagStep("Server " + cfg.ShownName, cloud.ServerOnline ? "ok" : "bad",
                cloud.ServerOnline ? "The server is online." : "The server is not reporting in (it may be off or offline)."));
            if (cloud.PortState is { Length: > 0 })
                steps.Add(new DiagStep("Remote Desktop on the server",
                    cloud.PortState is "open" or "allowlist" ? "ok" : "bad",
                    cloud.PortState switch { "open" => "Open.", "allowlist" => "Open to allowed addresses only.", "closed" => "Closed.", "pending" => "Being closed.", _ => cloud.PortState }));
            if (cloud.Blocked) steps.Add(new DiagStep("This PC", "bad", "Blocked by the administrator."));
        }

        var verdict = cloud?.Verdict ?? LocalVerdict(net, service, port);
        var atYourEnd = cloud?.AtYourEnd ?? (!net || !service);
        var reasons = cloud?.Reasons ?? LocalReasons(net, service, port);
        return new DiagResult(steps, verdict, atYourEnd, reasons, cloud is not null);
    }

    static string LocalVerdict(bool net, bool service, bool port) =>
        !net ? "This PC cannot reach the internet. Check its Wi-Fi or network cable, then try again."
        : !service ? "The SI Remote background service is not running. Restart this PC; if it keeps happening, tell your administrator."
        : !port ? "SI Remote could not open its connection on this PC. Restart this PC; if it keeps happening, tell your administrator."
        : "No clear problem was found on this PC. Check the user name and password, then try again.";

    static List<string> LocalReasons(bool net, bool service, bool port)
    {
        var r = new List<string>();
        if (!net) r.Add("This PC has no internet connection.");
        else if (!service) r.Add("The SI Remote background service is not running on this PC.");
        else if (!port) r.Add("The SI Remote connector could not open its local connection on this PC.");
        else r.Add("No clear cause found on this PC.");
        return r;
    }

    static bool ServiceRunning()
    {
        try { using var s = new ServiceController(ClientConfig.ServiceName); return s.Status == ServiceControllerStatus.Running; }
        catch { return false; }
    }

    static bool WaitBriefly(int port)
    {
        try
        {
            using var s = new ServiceController(ClientConfig.ServiceName);
            if (s.Status != ServiceControllerStatus.Running) { try { s.Start(); } catch { } }
        }
        catch { }
        for (var i = 0; i < 30 && !Launcher.PortListening(port); i++) Thread.Sleep(200);
        return Launcher.PortListening(port);
    }

    static async Task<bool> CanReachCloudAsync(CancellationToken ct)
    {
        try { using var r = await Http.GetAsync("/api/whoami", ct); return true; }
        catch { return false; }
    }

    sealed record DiagCloud(bool ServerOnline, string? PortState, string? Link, bool Blocked, List<string> Reasons, string Verdict, bool AtYourEnd);

    static async Task<DiagCloud?> AskCloudAsync(string id, string secret, bool service, bool port, bool net, string mode, CancellationToken ct)
    {
        try
        {
            using var r = await Http.PostAsJsonAsync("/api/device/diag", new Dictionary<string, object?>
            {
                ["id"] = id, ["secret"] = secret, ["service"] = service, ["port"] = port, ["net"] = net, ["mode"] = mode,
                ["user"] = Environment.UserName, ["app"] = AppInfo.Version,
            }, ct);
            if (!r.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync(ct));
            var o = doc.RootElement;
            if (o.ValueKind != JsonValueKind.Object || Jx.Str(o, "verdict").Length == 0) return null;
            var reasons = new List<string>();
            if (o.TryGetProperty("reasons", out var ra) && ra.ValueKind == JsonValueKind.Array)
                foreach (var x in ra.EnumerateArray()) if (x.ValueKind == JsonValueKind.String) reasons.Add(x.GetString()!);
            return new DiagCloud(
                o.TryGetProperty("serverOnline", out var so) && so.ValueKind == JsonValueKind.True,
                o.TryGetProperty("portState", out var ps) && ps.ValueKind == JsonValueKind.String ? ps.GetString() : null,
                o.TryGetProperty("link", out var lk) && lk.ValueKind == JsonValueKind.String ? lk.GetString() : null,
                o.TryGetProperty("blocked", out var bl) && bl.ValueKind == JsonValueKind.True,
                reasons, Jx.Str(o, "verdict"),
                o.TryGetProperty("atYourEnd", out var ay) && ay.ValueKind == JsonValueKind.True);
        }
        catch { return null; }
    }
}

/// <summary>2.9: the window that runs the diagnosis and shows the result to the person.</summary>
internal sealed class DiagWindow : Form
{
    public static void Show(IWin32Window? owner, ClientConfig cfg)
    {
        using var w = new DiagWindow(cfg);
        if (owner is not null) w.ShowDialog(owner); else w.ShowDialog();
    }

    readonly ClientConfig cfg;
    readonly FlowLayoutPanel body;

    DiagWindow(ClientConfig cfg)
    {
        this.cfg = cfg;
        Text = "SI Remote — why can't I connect?";
        Font = Theme.F(10);
        BackColor = Color.White;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false; MinimizeBox = false;
        ClientSize = new Size(520, 360);
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        body = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Dock = DockStyle.Fill, Padding = new Padding(22, 18, 22, 18) };
        Controls.Add(body);
        body.Controls.Add(Theme.H1("Checking your connection…"));
        body.Controls.Add(new Label { Text = "One moment.", AutoSize = true, ForeColor = Theme.Muted, Font = Theme.F(10) });
        Shown += async (_, _) => await RunAsync();
    }

    async Task RunAsync()
    {
        DiagResult res;
        try { res = await ConnectionDiag.RunAsync(cfg); }
        catch (Exception e) { Log.Write($"diagnosis failed: {e.GetType().Name}"); res = new DiagResult(new(), "The check could not be finished. Try again, or contact your administrator.", true, new(), false); }
        if (IsDisposed) return;
        body.SuspendLayout();
        body.Controls.Clear();
        body.Controls.Add(Theme.H1(res.AtYourEnd ? "The problem looks like it is on this PC" : "The problem looks like it is on the server"));
        body.Controls.Add(Theme.P(res.Verdict, 470));
        foreach (var s in res.Steps)
        {
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 4, 0, 0) };
            row.Controls.Add(new Label { Text = s.State == "ok" ? "✔" : s.State == "warn" ? "!" : "✗", AutoSize = true, Font = Theme.F(11, FontStyle.Bold),
                ForeColor = s.State == "ok" ? Theme.Ok : s.State == "warn" ? Theme.Warn : Theme.Bad, Margin = new Padding(0, 1, 8, 0) });
            row.Controls.Add(new Label { Text = s.Label + " — " + s.Detail, AutoSize = true, MaximumSize = new Size(440, 0), Font = Theme.F(9.5f), ForeColor = Theme.Ink });
            body.Controls.Add(row);
        }
        body.Controls.Add(Theme.Note(res.Reported
            ? "Your administrator has been told, with the details above."
            : "This PC could not reach SI Remote to tell your administrator. Check the internet and try again.", 470, Theme.InfoBg, Theme.AccentDark));
        var close = Theme.Primary("Close");
        close.Margin = new Padding(0, 12, 0, 0);
        close.Click += (_, _) => Close();
        body.Controls.Add(close);
        body.ResumeLayout();
    }
}
