using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace SIRemote;

/// <summary>
/// 4.7: Remote help in its own window. The admin window asks for it (page message {type:"help", url, name}); the address is the help
/// server's sign-in link for one PC, made by the SI Remote service for this person. The window stays on the help server's address,
/// opens no other windows and shows no address bar. Closing it ends the session on this side.
/// </summary>
internal sealed class HelpForm : Form
{
    readonly WebView2 web = new() { Dock = DockStyle.Fill };
    readonly Uri start;

    HelpForm(Uri url, string name)
    {
        start = url;
        Text = "Remote help · " + name;
        StartPosition = FormStartPosition.CenterScreen;
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1366, 768);
        Size = new Size(Math.Min(1400, area.Width - 40), Math.Min(900, area.Height - 40));
        MinimumSize = new Size(800, 560);
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { /* default icon */ }
        Controls.Add(web);
        Shown += async (_, _) => await StartAsync();
    }

    /// <summary>Opens a help window when the link is an https address with a sign-in token (the only kind the service gives out).</summary>
    public static void Open(IWin32Window? owner, string url, string name)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps || !u.Query.Contains("login=", StringComparison.Ordinal))
        {
            Log.Write("remote help: the link was not opened (not a help server link)");
            return;
        }
        name = string.IsNullOrWhiteSpace(name) ? "PC" : name.Trim();
        if (name.Length > 60) name = name[..60];
        var f = new HelpForm(u, name);
        f.Show(owner);
    }

    async Task StartAsync()
    {
        try
        {
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SIRemote", "help-web");
            Directory.CreateDirectory(folder);
            var env = await CoreWebView2Environment.CreateAsync(null, folder);
            if (IsDisposed) return;
            await web.EnsureCoreWebView2Async(env);
            if (IsDisposed) return;
            var core = web.CoreWebView2;
            var s = core.Settings;
            s.AreDevToolsEnabled = false;
            s.IsStatusBarEnabled = false;
            s.AreHostObjectsAllowed = false;
            try { s.IsPasswordAutosaveEnabled = false; s.IsGeneralAutofillEnabled = false; } catch { /* older runtime */ }
            core.NavigationStarting += (_, e) =>
            {
                if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps || !u.Host.Equals(start.Host, StringComparison.OrdinalIgnoreCase) || u.Port != start.Port)
                    e.Cancel = true;   // stays on the help server
            };
            core.NewWindowRequested += (_, e) => { e.Handled = true; };
            core.DocumentTitleChanged += (_, _) => { /* keep our own title */ };
            core.Navigate(start.AbsoluteUri);
            Log.Write("remote help window opened");
        }
        catch (Exception e)
        {
            Log.Write($"remote help window could not start: {e.GetType().Name}: {e.Message}");
            if (!IsDisposed)
            {
                MessageBox.Show(this, "The Remote help window could not start. Restart the PC and try again; if it keeps happening, repair “Microsoft Edge WebView2 Runtime”.",
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                Close();
            }
        }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        try { web.Dispose(); } catch { /* already gone */ }
        base.OnFormClosed(e);
    }
}
