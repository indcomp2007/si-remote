using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace SIRemote;

/// <summary>
/// Microsoft Edge WebView2 Runtime: the free part of Windows from Microsoft that shows SI Remote's admin page inside the program,
/// so no web address is ever visible. Most PCs already have it. When it is missing, <see cref="EnsureAsync"/> offers to install it.
/// Used by both programs (PC client and server), so this file only uses what both of them have.
/// </summary>
internal static class WebViewRuntime
{
    const string Caption = "SI Remote";
    const string BootstrapperLink = "https://go.microsoft.com/fwlink/p/?LinkId=2124703";
    const string RuntimeClientId = "{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
    const long MaxDownloadBytes = 50L * 1024 * 1024;

    /// <summary>True when a WebView2 Runtime that SI Remote can use is on this computer.</summary>
    public static bool IsInstalled()
    {
        try
        {
            return !string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString((string?)null));
        }
        catch (WebView2RuntimeNotFoundException)
        {
            return false;
        }
        catch (Exception e)
        {
            Log.Write($"the WebView2 Runtime check failed ({e.GetType().Name}: {e.Message}); looking in the registry instead");
            return RegistrySaysInstalled();
        }
    }

    /// <summary>
    /// True when the runtime is there. When it is missing, asks whether to install it, downloads Microsoft's small installer,
    /// runs it and checks again. False when the person said no or the install did not work (they have then been told what to do).
    /// Call it on the UI thread.
    /// </summary>
    public static async Task<bool> EnsureAsync(IWin32Window? owner)
    {
        if (IsInstalled()) return true;
        var answer = MessageBox.Show(Alive(owner),
            "SI Remote needs Microsoft Edge WebView2 Runtime to show this window. It is a free part of Windows from Microsoft, " +
            "and it is not on this computer yet.\n\nInstall it now? It takes a minute or two.",
            Caption, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (answer != DialogResult.Yes) return false;

        var installed = await InstallAsync(owner) && IsInstalled();
        if (installed)
        {
            Log.Write("Microsoft Edge WebView2 Runtime is installed");
            return true;
        }
        MessageBox.Show(Alive(owner),
            "Microsoft Edge WebView2 Runtime could not be installed on this computer.\n\n" +
            "Please ask your administrator to install “Microsoft Edge WebView2 Runtime”, then open this window again.",
            Caption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return false;
    }

    static async Task<bool> InstallAsync(IWin32Window? owner)
    {
        var file = Path.Combine(Path.GetTempPath(), $"SIRemote-WebView2-{Guid.NewGuid():N}.exe");
        var ownerControl = Alive(owner) as Control;
        var wasEnabled = ownerControl?.Enabled ?? true;
        var ok = false;
        using (var wait = Waiting())
        {
            try
            {
                if (ownerControl is not null)
                {
                    ownerControl.Enabled = false; // no second click while this runs
                    wait.Show(ownerControl);
                }
                else
                {
                    wait.Show();
                }
                Log.Write("downloading Microsoft Edge WebView2 Runtime");
                if (await DownloadAsync(file))
                {
                    Log.Write("installing Microsoft Edge WebView2 Runtime");
                    ok = await RunAsync(file);
                }
            }
            catch (Exception e)
            {
                Log.Write($"the WebView2 Runtime install failed: {e.GetType().Name}: {e.Message}");
                ok = false;
            }
            finally
            {
                // The owner first, so that Windows gives the focus back to it when the waiting window closes.
                if (ownerControl is { IsDisposed: false }) ownerControl.Enabled = wasEnabled;
                try { wait.Close(); } catch { /* already closed with its owner */ }
            }
        }
        await DeleteAsync(file);
        return ok;
    }

    /// <summary>Downloads Microsoft's installer (about 2 MB) to <paramref name="file"/>. False when the download was not a program.</summary>
    static async Task<bool> DownloadAsync(string file)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"SIRemote/{AppInfo.Version}");
        using var response = await http.GetAsync(BootstrapperLink, HttpCompletionOption.ResponseHeadersRead);
        if (!response.IsSuccessStatusCode)
        {
            Log.Write($"the WebView2 Runtime download was refused ({(int)response.StatusCode})");
            return false;
        }
        long total = 0;
        var first = new byte[2];
        await using (var source = await response.Content.ReadAsStreamAsync())
        await using (var target = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            var buffer = new byte[81920];
            int read;
            while ((read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length))) > 0)
            {
                if (total < 2) Array.Copy(buffer, 0, first, (int)total, (int)Math.Min(2 - total, read));
                total += read;
                if (total > MaxDownloadBytes)
                {
                    Log.Write("the WebView2 Runtime download was larger than expected");
                    return false;
                }
                await target.WriteAsync(buffer.AsMemory(0, read));
            }
        }
        // A Windows program starts with "MZ"; anything else (a sign-in page of a hotel network, say) is not run.
        if (total < 100_000 || first[0] != (byte)'M' || first[1] != (byte)'Z')
        {
            Log.Write("the WebView2 Runtime download was not a Windows program");
            return false;
        }
        return true;
    }

    /// <summary>Runs Microsoft's installer silently and waits for it (at most 10 minutes).</summary>
    static async Task<bool> RunAsync(string file)
    {
        Process? p;
        try
        {
            p = Process.Start(new ProcessStartInfo(file, "/silent /install") { UseShellExecute = false, CreateNoWindow = true });
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 740)
        {
            // The installer asks for Windows administrator permission: Windows shows its usual prompt.
            p = Process.Start(new ProcessStartInfo(file, "/silent /install") { UseShellExecute = true, Verb = "runas" });
        }
        if (p is null) return false;
        using (p)
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
            try
            {
                await p.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                Log.Write("the WebView2 Runtime installer did not finish within 10 minutes");
                return false;
            }
            Log.Write($"the WebView2 Runtime installer finished (exit code {p.ExitCode})");
            return true; // the caller checks whether the runtime is there now
        }
    }

    static async Task DeleteAsync(string file)
    {
        for (var i = 0; i < 10; i++)
        {
            try
            {
                if (File.Exists(file)) File.Delete(file);
                return;
            }
            catch
            {
                await Task.Delay(500); // the installer may still hold it for a moment
            }
        }
        Log.Write("the downloaded WebView2 installer could not be deleted from the temporary folder");
    }

    /// <summary>Microsoft's documented check: the runtime's version in the EdgeUpdate registry keys (per computer or per user).</summary>
    static bool RegistrySaysInstalled()
    {
        var places = new (RegistryKey Hive, string Path)[]
        {
            (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\" + RuntimeClientId),
            (Registry.LocalMachine, @"SOFTWARE\Microsoft\EdgeUpdate\Clients\" + RuntimeClientId),
            (Registry.CurrentUser, @"Software\Microsoft\EdgeUpdate\Clients\" + RuntimeClientId),
        };
        foreach (var (hive, path) in places)
        {
            try
            {
                using var k = hive.OpenSubKey(path);
                if (k?.GetValue("pv") is string pv && pv.Length > 0 && pv != "0.0.0.0") return true;
            }
            catch
            {
                // not readable: try the next place
            }
        }
        return false;
    }

    /// <summary>The owner, or null when it has been closed meanwhile (a closed window cannot own a message box).</summary>
    static IWin32Window? Alive(IWin32Window? owner) =>
        owner is Control c && (c.IsDisposed || !c.IsHandleCreated) ? null : owner;

    static Form Waiting()
    {
        var f = new Form
        {
            Text = Caption, FormBorderStyle = FormBorderStyle.FixedDialog, ControlBox = false, MinimizeBox = false, MaximizeBox = false,
            ShowInTaskbar = false, StartPosition = FormStartPosition.CenterScreen, ClientSize = new Size(440, 124),
            BackColor = Theme.Ground, Font = Theme.F(10),
        };
        f.Controls.Add(new Label
        {
            Text = "Installing Microsoft Edge WebView2 Runtime…", Font = Theme.F(11, FontStyle.Bold), ForeColor = Theme.Ink,
            AutoSize = true, Location = new Point(20, 18),
        });
        f.Controls.Add(new Label
        {
            Text = "This takes a minute or two. Please wait.", ForeColor = Theme.Muted, AutoSize = true, Location = new Point(20, 50),
        });
        f.Controls.Add(new ProgressBar
        {
            Style = ProgressBarStyle.Marquee, MarqueeAnimationSpeed = 30, Location = new Point(20, 86), Size = new Size(400, 10),
        });
        return f;
    }
}
