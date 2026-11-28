using System.Diagnostics;
using System.Text.Json;

namespace SIRemote;

/// <summary>
/// 2.9: Care — the person on this PC asks the administrator for help. The Care window (a person's own process, "--care") drops each request as a
/// file into the folder standard users may write (<see cref="DeviceSpool.UserDir"/>\care-out); the service (SYSTEM) sends it with the next check-in
/// of that server and deletes it once the service has it. The answers come back with the check-ins and the service writes them to
/// care-status.json in the same folder, which the window shows ("Your requests").
/// </summary>
internal static class CareSpool
{
    public static string OutDir => Path.Combine(DeviceSpool.UserDir, "care-out");
    public static string StatusPath => Path.Combine(DeviceSpool.UserDir, "care-status.json");
    const int ShotMaxBytes = 500_000;
    static readonly object Gate = new();
    static readonly Dictionary<string, List<string>> Inflight = new();

    /// <summary>The person's request (window side). Returns the reference, or null when it could not be written.</summary>
    public static string? Drop(string serverId, string subject, string text, string phone, byte[]? shot)
    {
        try
        {
            Directory.CreateDirectory(OutDir);
            var reference = Guid.NewGuid().ToString("N").Substring(0, 20);
            if (shot is { Length: > 0 and <= ShotMaxBytes }) File.WriteAllBytes(Path.Combine(OutDir, reference + ".jpg"), shot);
            var o = new Dictionary<string, object?>
            {
                ["ref"] = reference, ["server"] = serverId, ["subject"] = subject, ["text"] = text, ["phone"] = phone,
                ["user"] = Environment.UserName, ["at"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            };
            var tmp = Path.Combine(OutDir, reference + ".tmp");
            File.WriteAllText(tmp, JsonSerializer.Serialize(o));
            File.Move(tmp, Path.Combine(OutDir, reference + ".json"), true);
            return reference;
        }
        catch (Exception e) { Log.Write($"care request not written ({e.GetType().Name})"); return null; }
    }

    /// <summary>The requests waiting for the server (service side, at most 3); remembered until <see cref="Delivered"/>.</summary>
    public static List<Dictionary<string, object?>>? Batch(string serverId, string firstServerId)
    {
        lock (Gate)
        {
            var list = new List<Dictionary<string, object?>>();
            var refs = new List<string>();
            try
            {
                if (!Directory.Exists(OutDir)) return null;
                foreach (var f in Directory.GetFiles(OutDir, "*.json").OrderBy(x => File.GetLastWriteTimeUtc(x)).Take(10))
                {
                    try
                    {
                        if (new FileInfo(f).Length > 20_000) { File.Delete(f); continue; }
                        using var doc = JsonDocument.Parse(File.ReadAllText(f));
                        var r = doc.RootElement;
                        var reference = Jx.Str(r, "ref");
                        if (reference.Length < 12 || !reference.All(char.IsAsciiHexDigit)) { File.Delete(f); continue; }
                        var server = Jx.Str(r, "server");
                        var mine = server == serverId || ((server.Length == 0 || !ClientConfig.LoadAll().Any(c => c.ServerId == server)) && serverId == firstServerId);
                        if (!mine) continue;
                        var o = new Dictionary<string, object?>
                        {
                            ["ref"] = reference.ToLowerInvariant(), ["subject"] = Cut(Jx.Str(r, "subject"), 120), ["text"] = Cut(Jx.Str(r, "text"), 4000),
                            ["phone"] = Cut(Jx.Str(r, "phone"), 40), ["user"] = Cut(Jx.Str(r, "user"), 80),
                        };
                        var shot = Path.Combine(OutDir, reference + ".jpg");
                        if (File.Exists(shot) && new FileInfo(shot).Length <= ShotMaxBytes) o["shot"] = Convert.ToBase64String(File.ReadAllBytes(shot));
                        list.Add(o);
                        refs.Add(reference);
                        if (list.Count >= 3) break;
                    }
                    catch (Exception) { /* a damaged file waits; one older than a week goes below */ }
                }
                foreach (var old in Directory.GetFiles(OutDir).Where(x => DateTime.UtcNow - File.GetLastWriteTimeUtc(x) > TimeSpan.FromDays(7))) { try { File.Delete(old); } catch { } }
            }
            catch (Exception e) { Log.Write($"care requests: {e.GetType().Name}"); }
            if (list.Count == 0) { Inflight.Remove(serverId); return null; }
            Inflight[serverId] = refs;
            return list;
        }
    }

    /// <summary>The check-in that carried them went through: the requests are on the service now.</summary>
    public static void Delivered(string serverId)
    {
        lock (Gate)
        {
            if (!Inflight.Remove(serverId, out var refs)) return;
            foreach (var r in refs)
            {
                try { File.Delete(Path.Combine(OutDir, r + ".json")); } catch { }
                try { File.Delete(Path.Combine(OutDir, r + ".jpg")); } catch { }
            }
            Log.Write($"[{serverId}] {refs.Count} care request(s) sent");
        }
    }

    /// <summary>Stores the states of one server's requests (service side) as the check-in answer gave them. Only when they changed.</summary>
    public static void WriteStatus(string serverId, string serverName, string itemsJson)
    {
        lock (Gate)
        {
            try
            {
                var all = new Dictionary<string, JsonElement>();
                if (File.Exists(StatusPath))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(StatusPath));
                    if (doc.RootElement.ValueKind == JsonValueKind.Object)
                        foreach (var p in doc.RootElement.EnumerateObject()) all[p.Name] = p.Value.Clone();
                }
                using var fresh = JsonDocument.Parse("{\"name\":" + JsonSerializer.Serialize(serverName) + ",\"items\":" + itemsJson + "}");
                var before = all.TryGetValue(serverId, out var b) ? b.GetRawText() : "";
                var now = fresh.RootElement.Clone();
                if (before == now.GetRawText()) return;
                all[serverId] = now;
                Directory.CreateDirectory(DeviceSpool.UserDir);
                var tmp = StatusPath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(all));
                File.Move(tmp, StatusPath, true);
            }
            catch (Exception e) { Log.Write($"care states not written ({e.GetType().Name})"); }
        }
    }

    public sealed record Item(string Id, string ServerName, string User, string Subject, string Status, bool Forwarded, string Reply, string RepliedBy, long Created, long Updated);

    /// <summary>The requests of this PC as the service last told them (window side), newest first.</summary>
    public static List<Item> ReadStatus()
    {
        var list = new List<Item>();
        try
        {
            if (!File.Exists(StatusPath)) return list;
            using var doc = JsonDocument.Parse(File.ReadAllText(StatusPath));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return list;
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                var name = Jx.Str(p.Value, "name");
                if (!p.Value.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) continue;
                foreach (var i in items.EnumerateArray())
                {
                    list.Add(new Item(Jx.Str(i, "id"), name, Jx.Str(i, "user"), Jx.Str(i, "subject"), Jx.Str(i, "status"),
                        i.TryGetProperty("forwarded", out var fw) && fw.ValueKind == JsonValueKind.True, Jx.Str(i, "reply"), Jx.Str(i, "repliedBy"),
                        Jx.Long(i, "created") ?? 0, Jx.Long(i, "updated") ?? 0));
                }
            }
        }
        catch { /* nothing yet */ }
        return list.OrderByDescending(x => x.Created).ToList();
    }

    /// <summary>The requests the person wrote that are not with the service yet.</summary>
    public static int Waiting()
    {
        try { return Directory.Exists(OutDir) ? Directory.GetFiles(OutDir, "*.json").Length : 0; } catch { return 0; }
    }

    static string Cut(string s, int max) => s.Length <= max ? s : s.Substring(0, max);
}

/// <summary>2.9: the Care window: "Ask for help" (subject, what happened, a phone number, a picture of the screen) and "Your requests" with the answers.</summary>
internal sealed class CareWindow : Form
{
    const int W = 520;
    readonly ComboBox server = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = W, Font = Theme.F(10) };
    readonly TextBox subject = new() { Width = W, Font = Theme.F(10.5f), MaxLength = 120 };
    readonly TextBox details = new() { Width = W, Height = 110, Multiline = true, ScrollBars = ScrollBars.Vertical, Font = Theme.F(10), MaxLength = 4000 };
    readonly TextBox phone = new() { Width = 220, Font = Theme.F(10), MaxLength = 40 };
    readonly CheckBox picture = new() { Text = "Add a picture of my screen (it helps to see the problem)", AutoSize = true, Checked = true, Font = Theme.F(9.5f) };
    readonly Label info = new() { AutoSize = true, MaximumSize = new Size(W, 0), Font = Theme.F(9.5f), ForeColor = Theme.Muted };
    readonly FlowLayoutPanel mine = new() { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Width = W };
    readonly System.Windows.Forms.Timer refresh = new() { Interval = 10_000 };
    readonly List<ClientConfig> servers;
    string lastStatus = "";

    /// <summary>Opens the Care window in a process of its own (from the sign-in screen and the desktop shortcut).</summary>
    public static void Start(string? serverId)
    {
        try { Process.Start(new ProcessStartInfo(ClientConfig.ExePath, "--care" + (string.IsNullOrEmpty(serverId) ? "" : " " + serverId)) { UseShellExecute = false })?.Dispose(); }
        catch (Exception e) { Log.Write($"care window could not be started ({e.GetType().Name})"); }
    }

    public static void RunLoop(string? serverId)
    {
        using var mutex = new Mutex(true, @"Local\SIRemoteCare", out var first);
        if (!first) return;   // already open for this person
        if (ClientConfig.Load() is null)
        {
            MessageBox.Show("SI Remote is not set up on this computer.", "SI Remote Care", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        Application.Run(new CareWindow(serverId));
    }

    CareWindow(string? serverId)
    {
        Text = "SI Remote Care — ask for help";
        Font = Theme.F(10);
        BackColor = Color.White;
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        AutoScroll = true;
        ClientSize = new Size(W + 48, 680);
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        servers = ClientConfig.LoadAll();

        var st = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Padding = new Padding(24, 18, 24, 18), Dock = DockStyle.Top };
        st.Controls.Add(Theme.H1("Ask for help"));
        st.Controls.Add(Theme.P("Tell your administrator what is wrong. They see it at once and answer here.", W));
        if (servers.Count > 1)
        {
            st.Controls.Add(Lbl("Your office"));
            foreach (var c in servers) server.Items.Add(c.ShownName);
            var at = Math.Max(0, servers.FindIndex(c => c.ServerId == serverId));
            server.SelectedIndex = servers.Count > 0 ? at : -1;
            st.Controls.Add(server);
        }
        st.Controls.Add(Lbl("What do you need help with?"));
        st.Controls.Add(subject);
        st.Controls.Add(Lbl("What happened? (optional)"));
        st.Controls.Add(details);
        st.Controls.Add(Lbl("A phone number to call you on (optional)"));
        st.Controls.Add(phone);
        picture.Margin = new Padding(0, 10, 0, 6);
        st.Controls.Add(picture);
        var send = Theme.Primary("Send");
        send.Margin = new Padding(0, 6, 0, 6);
        send.Click += (_, _) => SendRequest(send);
        st.Controls.Add(send);
        st.Controls.Add(info);
        var h2 = Theme.H1("Your requests");
        h2.Font = Theme.F(13, FontStyle.Bold);
        h2.Margin = new Padding(0, 18, 0, 6);
        st.Controls.Add(h2);
        st.Controls.Add(mine);
        Controls.Add(st);
        refresh.Tick += (_, _) => DrawMine(false);
        refresh.Start();
        DrawMine(true);
        Shown += (_, _) => subject.Focus();
    }

    static Label Lbl(string text) => new() { Text = text, AutoSize = true, Font = Theme.F(9.5f, FontStyle.Bold), ForeColor = Theme.Ink, Margin = new Padding(0, 10, 0, 4) };

    void SendRequest(Button send)
    {
        var s = subject.Text.Trim();
        if (s.Length == 0) { info.ForeColor = Theme.Bad; info.Text = "Write in a few words what you need help with."; subject.Focus(); return; }
        var target = servers.Count == 0 ? "" : servers[Math.Max(0, Math.Min(servers.Count - 1, server.SelectedIndex))].ServerId;
        send.Enabled = false;
        byte[]? shot = null;
        if (picture.Checked)
        {
            // the window steps aside for a moment so the picture shows the problem, not this window
            var was = Opacity;
            Opacity = 0;
            Application.DoEvents();
            Thread.Sleep(250);
            try { shot = DeviceCapture.AllScreensJpeg(); } finally { Opacity = was; }
            if (shot.Length > 480_000) shot = null;
        }
        var reference = CareSpool.Drop(target, s, details.Text.Trim(), phone.Text.Trim(), shot);
        send.Enabled = true;
        if (reference is null) { info.ForeColor = Theme.Bad; info.Text = "The request could not be saved. Try again, or call your administrator."; return; }
        subject.Text = ""; details.Text = "";
        info.ForeColor = Theme.OkDark;
        info.Text = "Sent. It reaches your administrator within a few minutes; the answer shows below.";
        DrawMine(true);
    }

    void DrawMine(bool force)
    {
        var items = CareSpool.ReadStatus().Where(x => x.User.Length == 0 || string.Equals(x.User, Environment.UserName, StringComparison.OrdinalIgnoreCase)).Take(15).ToList();
        var waiting = CareSpool.Waiting();
        var key = string.Join("|", items.Select(x => x.Id + x.Status + x.Updated)) + "#" + waiting;
        if (!force && key == lastStatus) return;
        lastStatus = key;
        mine.SuspendLayout();
        mine.Controls.Clear();
        if (waiting > 0)
            mine.Controls.Add(Theme.Note(waiting == 1 ? "1 request is on its way." : waiting + " requests are on their way.", W, Theme.InfoBg, Theme.AccentDark));
        if (items.Count == 0 && waiting == 0)
            mine.Controls.Add(new Label { Text = "No requests yet.", AutoSize = true, ForeColor = Theme.Muted, Font = Theme.F(9.5f), Margin = new Padding(0, 4, 0, 4) });
        foreach (var x in items)
        {
            var (word, back, fore) = x.Status switch
            {
                "answered" => ("Answered", Theme.OkBg, Theme.OkDark),
                "closed" => ("Closed", Theme.Hover, Theme.Muted),
                _ => (x.Forwarded ? "Forwarded to Solution Infotech" : "Open", Theme.WarnBg, Theme.Warn),
            };
            var when = x.Created > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(x.Created).LocalDateTime.ToString("d MMM, HH:mm") : "";
            var text = $"{x.Subject}\n{word} · {when}" + (servers.Count > 1 && x.ServerName.Length > 0 ? " · " + x.ServerName : "")
                + (x.Reply.Length > 0 ? $"\n\nAnswer{(x.RepliedBy.Length > 0 ? " from " + x.RepliedBy : "")}:\n{x.Reply}" : "");
            mine.Controls.Add(Theme.Note(text, W, back, fore));
        }
        mine.ResumeLayout();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) refresh.Dispose();
        base.Dispose(disposing);
    }
}
