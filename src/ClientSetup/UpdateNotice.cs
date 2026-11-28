using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SIRemote;

/// <summary>What <c>%ProgramData%\SIRemote\update\notice.json</c> says: the state of the automatic update, the version it is about, and when (UTC).</summary>
internal sealed record UpdateNoticeInfo(string State, string Version, DateTime AtUtc)
{
    /// <summary>A key that changes whenever the notice changes (the helpers show each one once).</summary>
    public string Key => $"{State}|{Version}|{AtUtc:o}";
}

/// <summary>
/// 2.7: the visible side of the PC's automatic update. The connector service (and the installer it starts, both as SYSTEM) write one small file,
/// <c>%ProgramData%\SIRemote\update\notice.json</c> <c>{state:"waiting"|"updating"|"updated"|"failed", version, at}</c>; the per-user
/// device helper (<c>--device</c>, running in every signed-in session) reads it every 10 seconds and shows a toast bottom-right
/// (<see cref="UpdateToast"/>), and the sign-in window passes <c>updatedTo</c> / <c>updatePending</c> to its page.
/// The update folder is open to SYSTEM and administrators only; this one file is also readable by Users (they reach it by its full path:
/// Windows lets everyone pass through folders they cannot list). It holds no secret.
/// </summary>
internal static class UpdateNotice
{
    public static string FilePath => Path.Combine(ClientUpdater.Dir, "notice.json");
    /// <summary>A toast is shown only for a notice at most this old (a person signing in the next day is not told about last night).</summary>
    public static readonly TimeSpan ToastFresh = TimeSpan.FromMinutes(30);
    /// <summary>"Updated to X" on the sign-in page is shown for an update at most this old, once per Windows user.</summary>
    static readonly TimeSpan PageFresh = TimeSpan.FromDays(7);
    static readonly string[] States = { "waiting", "updating", "updated", "failed" };
    static readonly Regex VersionRe = new(@"^\d{1,3}\.\d{1,4}(\.\d{1,5})?$", RegexOptions.Compiled);
    static readonly object Gate = new();

    static string SeenPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SIRemote", "update-seen.txt");

    // ───────── written by the service and the installer (SYSTEM) ─────────

    /// <summary>Writes the notice (nothing is written when it already says the same). Never throws.</summary>
    public static void Write(string state, string version)
    {
        if (Array.IndexOf(States, state) < 0 || !VersionRe.IsMatch(version)) return;
        lock (Gate)
        {
            try
            {
                var cur = Read();
                if (cur is not null && cur.State == state && cur.Version == version) return;
                ClientUpdater.EnsureDir();
                var tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(new Dictionary<string, string>
                {
                    ["state"] = state, ["version"] = version, ["at"] = DateTimeOffset.UtcNow.ToString("o"),
                }));
                File.Move(tmp, FilePath, true);
                OpenToUsers(FilePath);
                Log.Write($"update notice: {state} {version}");
            }
            catch (Exception e) { Log.Write($"update notice could not be written ({e.GetType().Name})"); }
        }
    }

    /// <summary>Removes the notice. Never throws.</summary>
    public static void Clear()
    {
        lock (Gate)
        {
            try { File.Delete(FilePath); } catch { }
        }
    }

    /// <summary>
    /// At service start: an "updating" notice for this very version means the installer got this far (it restarts the service), so it is
    /// "updated"; one for another version that is older than 30 minutes means the installer gave up ("failed"). A "waiting" notice for a
    /// version this PC already runs (or a newer one) is of no use any more.
    /// </summary>
    public static void AtServiceStart()
    {
        var n = Read();
        if (n is null) return;
        if (n.State == "updating")
        {
            if (n.Version == AppInfo.Version) Write("updated", n.Version);
            else if (DateTime.UtcNow - n.AtUtc > TimeSpan.FromMinutes(30)) Write("failed", n.Version);
        }
        else if (n.State == "waiting" && !UpdateOffer.Newer(n.Version, AppInfo.Version)) Clear();
    }

    /// <summary>The file is protected (no inherited rules): SYSTEM and administrators may change it, Users may read it.</summary>
    static void OpenToUsers(string path)
    {
        try
        {
            var sec = new FileSecurity();
            sec.SetAccessRuleProtection(true, false);
            sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.Read, AccessControlType.Allow));
            new FileInfo(path).SetAccessControl(sec);
        }
        catch (Exception e) { Log.Write($"update notice permissions: {e.GetType().Name}"); }
    }

    // ───────── read in the person's session ─────────

    /// <summary>The notice, or null when there is none or it is not in the agreed form. Never throws.</summary>
    public static UpdateNoticeInfo? Read()
    {
        try
        {
            var text = File.ReadAllText(FilePath);
            if (text.Length > 4096) return null;
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            var state = Jx.Str(root, "state");
            var version = Jx.Str(root, "version");
            if (Array.IndexOf(States, state) < 0 || !VersionRe.IsMatch(version)) return null;
            if (!DateTimeOffset.TryParse(Jx.Str(root, "at"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var at)) return null;
            return new UpdateNoticeInfo(state, version, at.UtcDateTime);
        }
        catch { return null; }
    }

    /// <summary>
    /// The toast's line for a notice, or null when this one is not for a toast: "updating" to a newer version, "updated" to the version this
    /// program is, "failed" for a newer version; and only while the notice is fresh. "waiting" never makes a toast (the sign-in window says it).
    /// </summary>
    public static string? ToastText(UpdateNoticeInfo n)
    {
        var age = DateTime.UtcNow - n.AtUtc;
        if (age > ToastFresh || age < TimeSpan.FromMinutes(-5)) return null;
        return n.State switch
        {
            "updating" when UpdateOffer.Newer(n.Version, AppInfo.Version) => $"SI Remote is updating to {n.Version}…",
            "updated" when n.Version == AppInfo.Version => $"SI Remote was updated to {n.Version}",
            "failed" when UpdateOffer.Newer(n.Version, AppInfo.Version) => $"SI Remote could not be updated to {n.Version}. It keeps working as before.",
            _ => null,
        };
    }

    /// <summary>
    /// For the sign-in page: the version this PC was just updated to, the first time this Windows user opens the sign-in window after the
    /// update (remembered in %LocalAppData%\SIRemote\update-seen.txt); null otherwise. Never throws.
    /// </summary>
    public static string? UpdatedToOnce()
    {
        try
        {
            var n = Read();
            if (n is null || n.State != "updated" || n.Version != AppInfo.Version || DateTime.UtcNow - n.AtUtc > PageFresh) return null;
            string seen = "";
            try { seen = File.ReadAllText(SeenPath).Trim(); } catch { }
            if (seen == n.Key) return null;
            Directory.CreateDirectory(Path.GetDirectoryName(SeenPath)!);
            File.WriteAllText(SeenPath, n.Key);
            return n.Version;
        }
        catch { return null; }
    }

    /// <summary>True when a newer version is downloaded and waits because a remote screen is open on this PC.</summary>
    public static bool UpdatePending()
    {
        var n = Read();
        return n is not null && n.State == "waiting" && UpdateOffer.Newer(n.Version, AppInfo.Version);
    }
}

/// <summary>
/// 2.7: the small notice bottom-right ("SI Remote is updating to 2.7…", "SI Remote was updated to 2.7") in the look of the program: white,
/// a thin border, the company logo, a bold title. On top of everything without taking the keyboard focus; it goes away by itself after
/// 8 seconds, or when clicked.
/// </summary>
internal sealed class UpdateToast : Form
{
    const int WsExTopmost = 0x00000008;
    const int WsExToolWindow = 0x00000080;
    const int WsExNoActivate = 0x08000000;
    const int WmMouseActivate = 0x0021;
    const int MaNoActivate = 3;

    readonly System.Windows.Forms.Timer life = new() { Interval = 8000 };

    public UpdateToast(string text)
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.White;
        Font = Theme.F(9.5f);
        ClientSize = new Size(360, 74);
        Padding = new Padding(1);

        var row = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = Color.White, Padding = new Padding(14, 12, 14, 12) };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var logo = Theme.LogoControl(26, new Padding(0, 4, 12, 0));
        if (logo is not null) row.Controls.Add(logo, 0, 0);
        var words = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, BackColor = Color.White, Margin = new Padding(0) };
        words.Controls.Add(new Label { Text = "SI Remote", AutoSize = true, Font = Theme.F(9.5f, FontStyle.Bold), ForeColor = Theme.Ink, Margin = new Padding(0, 0, 0, 3) });
        words.Controls.Add(new Label { Text = text, AutoSize = true, MaximumSize = new Size(logo is null ? 320 : 270, 0), Font = Theme.F(9.5f), ForeColor = Theme.Muted, Margin = new Padding(0) });
        row.Controls.Add(words, logo is null ? 0 : 1, 0);
        Controls.Add(row);

        foreach (Control c in new Control[] { row, words }.Concat(words.Controls.Cast<Control>())) c.Click += (_, _) => Close();
        Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.ControlLine);
            e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        };
        var area = (Screen.PrimaryScreen ?? Screen.FromPoint(Point.Empty)).WorkingArea;
        Location = new Point(area.Right - Width - 16, area.Bottom - Height - 16);
        life.Tick += (_, _) => { life.Stop(); Close(); };
        life.Start();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= WsExTopmost | WsExToolWindow | WsExNoActivate; return cp; }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmMouseActivate) { m.Result = (IntPtr)MaNoActivate; return; }
        base.WndProc(ref m);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) life.Dispose();
        base.Dispose(disposing);
    }
}
