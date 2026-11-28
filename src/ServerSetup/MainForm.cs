using System.Diagnostics;
using System.ServiceProcess;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace SIRemote;

internal sealed class MainForm : Form
{
    const int W = 490;

    readonly StepRail rail = new("Server details", "Admin approval", "Install", "Finish");
    readonly Panel body = new() { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Ground, Padding = new Padding(30, 24, 12, 8) };
    readonly FlowLayoutPanel bar;
    // the short green confirmation at the left of the footer ("Link restarted. PCs reconnect within a minute.")
    readonly Label footerNote = new()
    {
        Dock = DockStyle.Fill, AutoSize = false, AutoEllipsis = true, BackColor = Color.White, ForeColor = Theme.Ok,
        Font = Theme.F(9.5f, FontStyle.Bold), Padding = new Padding(12, 20, 8, 0), TextAlign = ContentAlignment.TopLeft,
    };
    // the red Uninstall… button at the left of the footer; see ShowUninstall for when it shows
    readonly FlowLayoutPanel uninstallHost;
    readonly ProvisionClient api = new();
    readonly CancellationTokenSource closing = new();

    readonly string computer = Environment.MachineName;
    int rdpPort;
    string publicIp = "unknown";
    string label = "";
    bool replaceExisting;
    string addressName = "";
    bool installMonitor = true;
    int monitorPort;
    RequestResult? request;
    static readonly Regex NameRe = new(@"^[a-z][a-z0-9-]{1,28}[a-z0-9]$", RegexOptions.Compiled);
    StatusResult? approved;
    string clientKey = "";
    int connections;
    bool firewallDone;

    public MainForm()
    {
        Text = $"SI Remote — Server Setup {AppInfo.Version}";
        ClientSize = new Size(760, 730);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Theme.Ground;
        Font = Theme.F(10);
        var footer = Theme.Footer(out bar);
        // buttons on the right, as wide as they need; the message takes the rest of the footer on the left
        bar.Dock = DockStyle.Right;
        bar.AutoSize = true;
        bar.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        footer.Controls.Add(footerNote);
        footerNote.BringToFront();
        // The Uninstall… button goes in last, after the message is at the front: the message fills what is left between the two button groups.
        var uninstall = Theme.DangerOutline("Uninstall…");
        uninstall.Click += (_, _) => UninstallClicked();
        uninstallHost = Theme.FooterLeft(uninstall);
        uninstallHost.Visible = false;
        footer.Controls.Add(uninstallHost);
        Controls.Add(body);
        Controls.Add(rail);
        Controls.Add(footer);
        Controls.Add(new BrandBand("Server Setup"));
        FormClosing += OnClosing;
        Shown += async (_, _) => await StartAsync();
    }

    void Say(string text)
    {
        if (!footerNote.IsDisposed) footerNote.Text = text;
    }

    /// <summary>
    /// Shows or hides the Uninstall… button. It shows on the two screens that start a setup (Set up secure remote access, SI Remote is
    /// already set up here), and only while there is something of SI Remote on this server to remove. It stays hidden while a request
    /// is waiting for approval, while setup or an update runs and on the finish screens: a removal in the middle of those would fight them.
    /// </summary>
    void ShowUninstall(bool on) => uninstallHost.Visible = on && RemoveApp.IsInstalled();

    /// <summary>The Uninstall… button: asks once, then takes SI Remote off this server and closes Server Setup (nothing is left for it to show).</summary>
    void UninstallClicked()
    {
        var removed = RemoveApp.RunFrom(this, () =>
        {
            // The removal window comes up in front of this one. Behind it, stop reading the usage monitor (it is about to be deleted)
            // and leave a quiet screen instead of the Remote Desktop status.
            ShowUninstall(false);
            Say("");
            Screens.SetButtons(bar);
            var st = Screens.Replace(body);
            st.Controls.Add(Theme.H1("Removing SI Remote"));
            st.Controls.Add(Theme.P("The window in front shows what is being removed and what is left.", W));
        });
        if (removed) Close();
    }

    void OnClosing(object? sender, FormClosingEventArgs e)
    {
        if (rail.Current == 2 && clientKey.Length == 0 && approved is not null &&
            MessageBox.Show("Setup is still running. Close anyway?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            e.Cancel = true;
            return;
        }
        closing.Cancel();
    }

    // ───────────── Step 1: details ─────────────

    async Task ShowDetailsAsync()
    {
        rail.Current = 0;
        Say("");
        rdpPort = ReadRdpPort();
        bool existing;
        existing = LinkInstaller.EarlierServices().Count > 0;
        if (publicIp == "unknown") publicIp = await api.WhoAmIAsync();
        Log.Write($"computer={computer} ip={publicIp} rdpPort={rdpPort} existingLinkService={existing}");

        var st = Screens.Replace(body);
        st.Controls.Add(Theme.H1("Set up secure remote access"));
        st.Controls.Add(Theme.P("This server gets a private address. Users reach it through SI Remote Client, so its IP and RDP port stay hidden.", W));
        st.Controls.Add(Theme.Grid(W,
            ("Computer name", computer, true),
            ("Public IP", publicIp, true),
            ("RDP port (from registry)", rdpPort.ToString(), true),
            ("Administrator rights", Env.IsAdmin() ? "Yes" : "No — run as administrator", false)));

        st.Controls.Add(Screens.FieldLabel("Label for this server"));
        var labelBox = new TextBox
        {
            Width = W, Font = Theme.F(10.5f), PlaceholderText = "e.g. Minchem – Production", Text = label,
            MaxLength = 80, Margin = new Padding(0, 0, 0, 4),
        };
        st.Controls.Add(labelBox);
        st.Controls.Add(Theme.P("Shown in the approval email and the server inventory.", W, pt: 9));

        st.Controls.Add(Screens.FieldLabel("Address name (optional)"));
        var nameRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 4) };
        var nameBox = new TextBox
        {
            Width = 220, Font = Theme.Mono(10.5f), PlaceholderText = "e.g. acme-vps1", Text = addressName,
            MaxLength = 30, CharacterCasing = CharacterCasing.Lower, Margin = new Padding(0),
        };
        nameRow.Controls.Add(nameBox);
        nameRow.Controls.Add(new Label { Text = "." + Secrets.Domain, AutoSize = true, Font = Theme.Mono(10.5f), ForeColor = Theme.Muted, Margin = new Padding(2, 4, 0, 0) });
        st.Controls.Add(nameRow);
        var nameHint = Theme.P("Leave empty for a random address. 3–30 letters, digits or hyphens.", W, pt: 9);
        st.Controls.Add(nameHint);
        nameBox.TextChanged += (_, _) =>
        {
            var n = nameBox.Text.Trim();
            var ok = n.Length == 0 || (NameRe.IsMatch(n) && !n.Contains("--") && !n.EndsWith("-mon"));
            nameHint.ForeColor = ok ? Theme.Muted : Theme.Bad;
            nameHint.Text = n.Length == 0 ? "Leave empty for a random address. 3–30 letters, digits or hyphens."
                : ok ? $"Users will connect to {n}.{Secrets.Domain}" : "Use 3–30 lowercase letters, digits or hyphens, starting with a letter.";
        };

        var monitor = new CheckBox
        {
            Text = "Install usage monitor (per-user CPU, memory and logins)", AutoSize = true, Checked = installMonitor,
            Font = Theme.F(10), Margin = new Padding(0, 4, 0, 12),
        };
        st.Controls.Add(monitor);

        CheckBox? replace = null;
        if (existing)
        {
            st.Controls.Add(Theme.Note("A private-connection service from an earlier setup is already installed on this server. " +
                "Continuing replaces it, and any address it serves today stops working.", W, Theme.WarnBg, Theme.Warn));
            replace = new CheckBox { Text = "Replace the existing connection service", AutoSize = true, Font = Theme.F(10), Margin = new Padding(0, 0, 0, 12) };
            st.Controls.Add(replace);
        }
        st.Controls.Add(Theme.Note($"An approval request goes to {Secrets.AdminEmailText}. Nothing is created until it is approved. " +
            "The client key is emailed there when setup finishes.", W, Theme.InfoBg, Theme.AccentDark));

        Screens.SetButtons(bar,
            (Theme.Primary("Request access"), async b =>
            {
                if (replace is not null && !replace.Checked)
                {
                    MessageBox.Show("Tick “Replace the existing connection service” to continue, or close setup.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                replaceExisting = replace?.Checked == true;
                label = string.IsNullOrWhiteSpace(labelBox.Text) ? computer : labelBox.Text.Trim();
                addressName = nameBox.Text.Trim().ToLowerInvariant();
                if (addressName.Length > 0 && (!NameRe.IsMatch(addressName) || addressName.Contains("--") || addressName.EndsWith("-mon")))
                {
                    MessageBox.Show("The address name can use 3–30 lowercase letters, digits or hyphens, and must start with a letter.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    nameBox.Focus();
                    return;
                }
                installMonitor = monitor.Checked;
                monitorPort = installMonitor ? MonitorInstaller.PickPort() : 0;
                b.Enabled = false;
                b.Text = "Sending…";
                ShowUninstall(false);   // not while the request is on its way
                try
                {
                    var r = await api.RequestAsync(computer, label, rdpPort, addressName.Length > 0 ? addressName : null, monitorPort);
                    request = r;
                    Log.Write($"request {r.Id} sent for approval");
                    await WaitForApprovalAsync(r);
                }
                catch (Exception ex)
                {
                    var message = SafeText.Describe(ex);   // 4.4.1: say the real cause, not "see inner exception"
                    Log.Write($"request failed: {SafeText.Clean(ex.ToString())}");
                    MessageBox.Show(message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                    if (!b.IsDisposed) { b.Enabled = true; b.Text = "Request access"; ShowUninstall(true); }
                }
            }),
            (Theme.Secondary("Cancel"), _ => Close()));
        ShowUninstall(true);
    }

    // ───────────── Already set up: update or set up again ─────────────

    async Task StartAsync()
    {
        var cfg = ServerConfig.Load();
        bool monitor;
        using (var s = Svc.Find(MonitorInstaller.ServiceName)) monitor = s is not null;
        if (cfg is not null && cfg.Hostname.Length > 0 && monitor) ShowExisting(cfg);
        else await ShowDetailsAsync();
    }

    /// <summary>"Running", "Stopped" … or "Not installed" for a Windows service. Also used by the Remote Desktop status (worker thread).</summary>
    internal static string ServiceState(string name)
    {
        using var s = Svc.Find(name);
        if (s is null) return "Not installed";
        s.Refresh();
        return s.Status == ServiceControllerStatus.Running ? "Running" : s.Status.ToString();
    }

    /// <summary>Board A2: what is installed, whether Remote Desktop is open to the internet, and what to do when nobody can connect.</summary>
    void ShowExisting(ServerConfig cfg)
    {
        rail.Current = 0;
        Say("");
        var installed = ServerConfig.InstalledVersion() ?? "unknown";
        var st = Screens.Replace(body);
        st.Controls.Add(Theme.H1("SI Remote is already set up here"));
        st.Controls.Add(Theme.P("This program only connects the server to SI Remote. Update installs this version and keeps everything else: users' keys and PCs, " +
            "admins, rules and usage history. No approval is needed.", W));
        // 2.8: no dashboard and no sign-in on the server itself any more; everything is managed from the admin programs
        st.Controls.Add(Theme.Note("Settings, users and dashboards of this server are in the SI Remote admin programs (SI Remote Admin and SI Remote Local Admin).", W, Theme.InfoBg, Theme.AccentDark));
        var facts = Theme.Grid(W,
            ("Server", cfg.Label, false),
            ("Installed version", installed, true),
            ("This setup program", AppInfo.Version, true),
            ("Link service", LinkInstaller.StateText(), false),
            ("Usage monitor", ServiceState(MonitorInstaller.ServiceName), false),
            ("SI Remote's own use", "…", false),
            ("Connection", LinkInstaller.ConnectionText(), false),
            ("Direct link", LinkInstaller.DirectStatusText().Length > 0 ? LinkInstaller.DirectStatusText() : "Not used", false));
        st.Controls.Add(facts);
        // Remote Desktop status, emergency access and the recovery steps; read from the usage monitor every 15 seconds
        var status = new DashboardStatusView(this, W, cfg.MonitorPort, installed, ReadRdpPort(), Say,
            GridValue(facts, 3), GridValue(facts, 4), GridValue(facts, 5));
        st.Controls.Add(status);
        if (installed == AppInfo.Version)
            st.Controls.Add(Theme.Note($"This server already has version {AppInfo.Version}. Updating again reinstalls the same version, which can fix a damaged installation.", W, Theme.InfoBg, Theme.AccentDark));
        st.Controls.Add(Theme.Note("Choose Set up again only if this server must be registered again. That needs approval with a code, " +
            "and every user has to set up SI Remote again with a new key.", W, Theme.WarnBg, Theme.Warn));

        Screens.SetButtons(bar,
            (Theme.Primary($"Update to {AppInfo.Version}"), async _ => await UpdateAsync(cfg)),
            (Theme.Secondary("Set up again…"), async _ =>
            {
                if (MessageBox.Show("Set up this server again?\n\nIt has to be registered again, which needs approval with a code, and every user needs a new key. " +
                        "To keep everything as it is, choose No and click Update.",
                        Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
                await ShowDetailsAsync();
            }),
            (Theme.Secondary("Close"), _ => Close()));
        ShowUninstall(true);
        status.Start();
    }

    /// <summary>The value label of row <paramref name="row"/> in a card made by <see cref="Theme.Grid"/> (key and value labels alternate).</summary>
    static Label? GridValue(Panel grid, int row) =>
        grid.Controls.Count > 0 && grid.Controls[0] is TableLayoutPanel t && t.Controls.Count > 2 * row + 1 ? t.Controls[2 * row + 1] as Label : null;

    async Task UpdateAsync(ServerConfig cfg)
    {
        rail.Current = 2;
        Say("");
        ShowUninstall(false);
        var st = Screens.Replace(body);
        st.Controls.Add(Theme.H1($"Updating to {AppInfo.Version}"));
        st.Controls.Add(Theme.P("Users stay connected unless the link program itself needs replacing; then they reconnect by themselves within seconds.", W));
        var rowW = W - 30;
        var list = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Padding = new Padding(14, 2, 14, 2) };
        var rMonitor = new CheckRow("Update usage monitor", null, rowW);
        var rLink = new CheckRow("Update link service", null, rowW);
        list.Controls.Add(rMonitor);
        list.Controls.Add(rLink);
        st.Controls.Add(Theme.Card(list, W, Theme.Line));
        var log = Screens.DarkLog(W);
        st.Controls.Add(log);
        void Sink(string line) { if (!log.IsDisposed) log.BeginInvoke((MethodInvoker)(() => log.AppendText(line + "\r\n"))); }
        Log.Line += Sink;
        Screens.SetButtons(bar, (Theme.Secondary("Close"), _ => Close()));
        try
        {
            rMonitor.Busy();
            await MonitorInstaller.UpdateAsync(cfg);
            rMonitor.Done($"Version {AppInfo.Version}, running");

            rLink.Busy();
            rLink.Done(await LinkInstaller.EnsureAsync(cfg));
            Log.Write($"update to {AppInfo.Version} complete");

            var done = Screens.Replace(body);
            done.Controls.Add(Theme.H1($"Updated to {AppInfo.Version}"));
            done.Controls.Add(Theme.P("This server keeps its address, users, admins and rules. Its new version shows in SI Remote within 5 minutes. " +
                "Admins manage it in SI Remote Admin and SI Remote Local Admin on their PC.", W));
            done.Controls.Add(Theme.Grid(W,
                ("Address", cfg.Hostname, true),
                ("Link service", LinkInstaller.StateText(), false),
                ("Connection", LinkInstaller.ConnectionText(), false),
                ("Usage monitor", ServiceState(MonitorInstaller.ServiceName), false),
                ("Setup log", Log.FilePath, true)));
            rail.Current = 3;
            Screens.SetButtons(bar,
                (Theme.Primary("Finish"), _ => Close()));
        }
        catch (Exception ex)
        {
            Log.Write($"update failed: {SafeText.Clean(ex.ToString())}");
            foreach (var row in new[] { rMonitor, rLink }.Where(x => x.IsBusy)) row.Fail();
            MessageBox.Show(SafeText.Describe(ex), Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            Screens.SetButtons(bar,
                (Theme.Primary("Retry"), async _ => await UpdateAsync(cfg)),
                (Theme.Secondary("Close"), _ => Close()),
                (Theme.Secondary("Open log"), _ => OpenLog()));
        }
        finally { Log.Line -= Sink; }
    }

    static int ReadRdpPort()
    {
        using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Terminal Server\WinStations\RDP-Tcp");
        return k?.GetValue("PortNumber") is int p && p > 0 ? p : 3389;
    }

    // ───────────── Step 2: wait for approval ─────────────

    async Task WaitForApprovalAsync(RequestResult r)
    {
        rail.Current = 1;
        Say("");
        ShowUninstall(false);
        var st = Screens.Replace(body);
        st.Controls.Add(Theme.H1("Waiting for admin approval"));
        var elapsed = Theme.P("Checking every 10 seconds", W);
        st.Controls.Add(elapsed);
        st.Controls.Add(Theme.P("An approval link was emailed to the Solution Infotech admin mailboxes. The admin must type the code below on the approval page.", W, Theme.Ink));
        var codeBox = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Padding = new Padding(16, 10, 16, 12) };
        codeBox.Controls.Add(new Label { Text = "APPROVAL CODE", AutoSize = true, Font = Theme.F(8.5f, FontStyle.Bold), ForeColor = Theme.Muted });
        codeBox.Controls.Add(new Label
        {
            Text = r.Code.Length == 6 ? $"{r.Code[..3]} {r.Code[3..]}" : r.Code, AutoSize = true,
            Font = new Font("Consolas", 30, FontStyle.Bold), ForeColor = Theme.AccentDark, Margin = new Padding(0, 2, 0, 2),
        });
        codeBox.Controls.Add(Theme.P("Only share it with the admin approving this request, by phone or in person.", W - 34, pt: 9));
        st.Controls.Add(Theme.Card(codeBox, W, Color.FromArgb(0xC7, 0xD8, 0xEA)));
        st.Controls.Add(Theme.Grid(W,
            ("Request ID", r.Id, true),
            ("Label", label, false),
            ("Address", addressName.Length > 0 ? $"{addressName}.{Secrets.Domain}" : "random", true),
            ("Server", $"{computer} · {publicIp}", true),
            ("RDP port", rdpPort.ToString(), true),
            ("Sent", DateTime.Now.ToString("d MMM yyyy, HH:mm"), false)));
        st.Controls.Add(Theme.Note("The request expires after 30 minutes. You can leave this window open and come back.", W, Theme.WarnBg, Theme.Warn));

        var started = DateTime.Now;
        using var timer = new System.Windows.Forms.Timer { Interval = 1000 };
        timer.Tick += (_, _) => { if (!elapsed.IsDisposed) elapsed.Text = $"Checking every 10 seconds · {DateTime.Now - started:mm\\:ss} elapsed"; };
        timer.Start();

        Screens.SetButtons(bar,
            (Theme.Secondary("Resend email"), async b =>
            {
                b.Enabled = false;
                try { await api.ResendAsync(); MessageBox.Show("The approval email was sent again.", Text); }
                catch (Exception ex) { MessageBox.Show(SafeText.Clean(ex.Message), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
                finally { if (!b.IsDisposed) b.Enabled = true; }
            }),
            (Theme.Secondary("Cancel request"), _ => Close()));

        while (!closing.IsCancellationRequested)
        {
            try { await Task.Delay(10_000, closing.Token); } catch (TaskCanceledException) { return; }
            StatusResult s;
            try { s = await api.StatusAsync(); }
            catch (Exception ex) { Log.Write($"poll failed: {SafeText.Clean(ex.Message)}"); continue; }

            switch (s.Status)
            {
                case "approved":
                    timer.Stop();
                    approved = s;
                    Log.Write($"approved by {s.ApprovedBy}: {s.Hostname} (connection {s.TunnelName})");
                    await InstallAsync();
                    return;
                case "rejected":
                    timer.Stop();
                    Log.Write($"rejected by {s.ApprovedBy}");
                    MessageBox.Show($"The request was rejected by {s.ApprovedBy}.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    await ShowDetailsAsync();
                    return;
                case "failed":
                    timer.Stop();
                    var why = SafeText.Clean(Env.Scrub(s.Error ?? "unknown error"));
                    Log.Write($"provisioning failed: {why}");
                    MessageBox.Show($"Setup failed after approval:\n\n{why}", Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                    await ShowDetailsAsync();
                    return;
                case "discarded":
                    timer.Stop();
                    Log.Write("request discarded in the console");
                    MessageBox.Show("This setup was discarded in the SI Remote console. Send a new request.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    await ShowDetailsAsync();
                    return;
                case "expired":
                    timer.Stop();
                    Log.Write("request expired");
                    MessageBox.Show("Nobody approved the request within 30 minutes. Send a new request.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    await ShowDetailsAsync();
                    return;
            }
        }
    }

    // ───────────── Step 3: install ─────────────

    async Task InstallAsync()
    {
        rail.Current = 2;
        Say("");
        ShowUninstall(false);
        var a = approved!;
        // The usage monitor is installed when it was chosen in step 1. It no longer depends on the service sending the monitor's
        // own web address: the admin window reaches the monitor through SI Remote or on this server, never by that address.
        var withMonitor = installMonitor && monitorPort > 0;
        var st = Screens.Replace(body);
        st.Controls.Add(Theme.H1("Setting up the private connection"));
        st.Controls.Add(Theme.P($"Approved by {a.ApprovedBy}. This takes about a minute.", W));

        var rowW = W - 30;
        var list = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Padding = new Padding(14, 2, 14, 2) };
        var direct = string.IsNullOrEmpty(a.TunnelToken);   // the service made a direct server: no key for a private tunnel comes with it
        var rTunnel = direct ? new CheckRow("Direct link prepared", null, rowW) : new CheckRow("Connection created", a.TunnelName, rowW);
        var rAddress = direct ? new CheckRow("Server registered", null, rowW) : new CheckRow("Private address assigned", a.Hostname, rowW);
        var rRoute = new CheckRow("RDP route added", $"localhost:{rdpPort}", rowW);
        var rInstall = new CheckRow("Installing link program", null, rowW);
        var rService = new CheckRow("Start SI Remote Link service (automatic at boot)", null, rowW);
        var rMonitor = new CheckRow("Install usage monitor", null, rowW);
        var rHealth = new CheckRow("Check connection health and email client key to admin", null, rowW);
        var rows = withMonitor
            ? new[] { rTunnel, rAddress, rRoute, rInstall, rService, rMonitor, rHealth }
            : new[] { rTunnel, rAddress, rRoute, rInstall, rService, rHealth };
        foreach (var row in rows) list.Controls.Add(row);
        rTunnel.Done(); rAddress.Done(); rRoute.Done();
        st.Controls.Add(Theme.Card(list, W, Theme.Line));

        var log = Screens.DarkLog(W);
        st.Controls.Add(log);
        void Sink(string line) { if (!log.IsDisposed) log.BeginInvoke((MethodInvoker)(() => log.AppendText(line + "\r\n"))); }
        Log.Line += Sink;
        Screens.SetButtons(bar, (Theme.Secondary("Cancel"), _ => Close()));

        try
        {
            rInstall.Busy();
            // Clear out any earlier connection service on this server: services, running copies and leftover registry entries.
            // Safe to repeat, so Retry runs the whole install again.
            foreach (var name in LinkInstaller.EarlierServices())
            {
                Log.Write("removing an earlier connection service");
                await Svc.StopAndDeleteAsync(name);
                Svc.DeleteEventSource(name);
            }
            Svc.DeleteEventSource(LinkInstaller.EarlierServiceName);
            await Task.Run(() => Svc.KillProcesses("cloudflared"));
            if (direct) await LinkInstaller.PrepareDirectAsync(rdpPort);
            else await LinkInstaller.PrepareAsync(a.TunnelToken!);
            rInstall.Done(LinkInstaller.Dir);

            rService.Busy();
            await LinkInstaller.StartServiceAsync();
            if (direct) await LinkInstaller.WaitDirectReadyAsync(30);
            rService.Done(direct ? LinkInstaller.DirectStatusText() : "Running");

            if (withMonitor)
            {
                rMonitor.Busy();
                await MonitorInstaller.InstallAsync(new ServerConfig(
                    a.Hostname ?? "", a.MonitorHostname ?? "", monitorPort, a.AccessTeam ?? "", a.MonitorAud ?? "", label,
                    a.Subdomain ?? "", a.ProvisionBase ?? Secrets.ProvisionBase), a.AgentSecret);
                rMonitor.Done("Running");
            }

            rHealth.Busy();
            CompleteResult? done = null;
            for (var i = 0; i < 40 && done is null; i++)
            {
                var c = await api.CompleteAsync();
                if (c.Status == "completed") { done = c; break; }
                Log.Write($"waiting for the connection: {c.TunnelStatus ?? c.Status}");
                await Task.Delay(5000, closing.Token);
            }
            if (done?.ClientKey is null)
                throw new System.TimeoutException("The connection did not report healthy within 3 minutes. Check this server's internet connection, then run setup again.");
            clientKey = done.ClientKey;
            connections = done.Connections;
            rHealth.Done($"{connections} connections");
            approved = a with { TunnelToken = null, AgentSecret = null }; // secrets are installed; forget them
            Log.Write($"setup complete: {a.Hostname}; client key emailed to admin");
            ShowDone();
        }
        catch (OperationCanceledException) { /* window closed */ }
        catch (Exception ex)
        {
            Log.Write($"install failed: {SafeText.Clean(ex.ToString())}");
            foreach (var row in rows.Where(x => x.IsBusy)) row.Fail();
            MessageBox.Show(SafeText.Clean(ex.Message) + "\n\nClick Retry to run the installation again. The approval is still valid.", Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            Screens.SetButtons(bar,
                (Theme.Primary("Retry"), async _ => await InstallAsync()),
                (Theme.Secondary("Close"), _ => Close()),
                (Theme.Secondary("Open log"), _ => OpenLog()));
        }
        finally
        {
            Log.Line -= Sink;
        }
    }

    // ───────────── Step 4: finish ─────────────

    void ShowDone()
    {
        rail.Current = 3;
        Say("");
        ShowUninstall(false);
        var a = approved!;
        var direct = LinkInstaller.ConnectionText() != "Private tunnel";
        var st = Screens.Replace(body);

        var head = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 10) };
        head.Controls.Add(Theme.H1("Remote access is live"));
        head.Controls.Add(new Label
        {
            Text = "Healthy", AutoSize = true, BackColor = Theme.OkBg, ForeColor = Theme.OkDark, Font = Theme.F(9, FontStyle.Bold),
            Padding = new Padding(8, 3, 8, 3), Margin = new Padding(10, 6, 0, 0),
        });
        st.Controls.Add(head);

        var keyBox = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Padding = new Padding(16, 12, 16, 12) };
        keyBox.Controls.Add(new Label
        {
            Text = $"✉  Client key emailed to {Secrets.AdminEmailText}", AutoSize = true,
            Font = Theme.F(9.5f, FontStyle.Bold), ForeColor = Theme.OkDark, Margin = new Padding(0, 0, 0, 6),
        });
        keyBox.Controls.Add(new TextBox
        {
            Text = clientKey, ReadOnly = true, Multiline = true, BorderStyle = BorderStyle.None, BackColor = Color.White,
            ForeColor = Theme.AccentDark, Font = Theme.Mono(9), Width = W - 34, Height = 52, Margin = new Padding(0, 0, 0, 6),
        });
        keyBox.Controls.Add(Theme.P("Encrypted. Forward the email to users; they paste the key once in SI Remote Client (one server per PC).", W - 34, pt: 9));
        var copy = Theme.Secondary("Copy key");
        copy.Margin = new Padding(0);
        copy.Click += (_, _) => { Clipboard.SetText(clientKey); copy.Text = "Copied"; };
        keyBox.Controls.Add(copy);
        st.Controls.Add(Theme.Card(keyBox, W, Color.FromArgb(0xC7, 0xD8, 0xEA)));

        st.Controls.Add(Theme.Grid(W,
            ("Address", direct ? publicIp : a.Hostname ?? "", true),
            ("Connection", direct ? LinkInstaller.ConnectionText() : $"{a.TunnelName} · {connections} connections", true),
            ("Service", "SI Remote Link · Running · Starts automatically", false),
            ("Usage monitor", ServiceState(MonitorInstaller.ServiceName), false),
            ("Setup log", Log.FilePath, true)));

        var fw = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, BackColor = Theme.WarnBg, Padding = new Padding(14, 10, 14, 10), Margin = new Padding(0, 0, 0, 10) };
        var block = new CheckBox { Text = $"Block public RDP port {rdpPort} in Windows Firewall", AutoSize = true, Font = Theme.F(10, FontStyle.Bold), ForeColor = Theme.Warn };
        fw.Controls.Add(block);
        fw.Controls.Add(Theme.P("Users still connecting by IP will be cut off. Move them to SI Remote Client first. SI Remote keeps working (it connects locally).", W - 30, Theme.Warn, 9));
        st.Controls.Add(fw);

        Screens.SetButtons(bar,
            (Theme.Primary("Finish"), async _ =>
            {
                if (block.Checked && !firewallDone && !await BlockRdpAsync()) return;
                Close();
            }),
            (Theme.Secondary("Open log"), _ => OpenLog()));
    }

    /// <summary>
    /// "Block public RDP port" on the Finish screen. The port closes at once, as this box always did (the link was just checked).
    /// With the usage monitor installed, the monitor does it: it owns the port rule in 1.6, so the admin window shows the right state
    /// and its safety net (emergency access, rule check) works. Without the monitor, the firewall rule of SI Remote 1.5 is added.
    /// </summary>
    async Task<bool> BlockRdpAsync()
    {
        if (MonitorInstaller.IsInstalled())
        {
            try
            {
                using var monitorApi = new DashboardApi(ServerConfig.Load()?.MonitorPort ?? monitorPort);
                var r = await monitorApi.SecurityChangeAsync(new { action = "close", test = false }, closing.Token);
                if (!r.Ok)
                {
                    Log.Write($"closing the Remote Desktop port was refused: {r.Message}");
                    MessageBox.Show($"Remote Desktop was not closed:\n{r.Message}", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return false;
                }
                firewallDone = true;
                Log.Write($"public access to port {rdpPort} is now blocked");
                MessageBox.Show($"Public access to port {rdpPort} is now blocked.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return true;
            }
            catch (Exception ex)
            {
                Log.Write($"closing the Remote Desktop port failed: {SafeText.Clean(ex.Message)}");
                MessageBox.Show("The usage monitor did not answer, so the port was not closed. Untick the box to finish now, " +
                    "and close the port later in SI Remote Admin: the server → Security.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }
        try
        {
            foreach (var proto in new[] { "TCP", "UDP" })
            {
                var name = $"SI Remote - block public RDP {rdpPort} {proto}";
                await Proc.RunAsync(Proc.Netsh, $"advfirewall firewall delete rule name=\"{name}\"");
                var (code, output) = await Proc.RunAsync(Proc.Netsh,
                    $"advfirewall firewall add rule name=\"{name}\" dir=in action=block protocol={proto} localport={rdpPort}");
                if (code != 0) throw new InvalidOperationException(output);
            }
            firewallDone = true;
            MessageBox.Show($"Public access to port {rdpPort} is now blocked.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return true;
        }
        catch (Exception ex)
        {
            Log.Write($"firewall failed: {ex.Message}");
            MessageBox.Show($"Could not add the firewall rule:\n{ex.Message}", Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    static void OpenLog()
    {
        try { Process.Start(new ProcessStartInfo("notepad.exe", $"\"{Log.FilePath}\"") { UseShellExecute = true }); }
        catch { /* ignore */ }
    }
}
