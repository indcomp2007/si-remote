using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace SIRemote;

/// <summary>
/// The sign-in and status screens of the remote desktop window as a web page (2.3): SI Remote's own pages (src/ClientSetup/Web, embedded
/// in the program) shown in a WebView2 that fills the window. The pages are served from the program itself through
/// WebResourceRequested on a private address (https://signin.local/): nothing is fetched from the network, nothing is written to disk,
/// and the view can show nothing else. Host and page talk with small JSON messages (see docs/CONTRACT-2.3.md, "HTML screens"):
///   host → page  {t:"state", state:"servers|signin|checking|connecting|failed|paused", servers:[…], server, error:{code,text,retryAfter}, hotkey, …}
///                2.7: updatedTo (once after an automatic update), updatePending (a downloaded update waits for the remote screen to close)
///   page → host  {t:"signin", server, user, password, remember, useSaved}, {t:"choose", server}, {t:"forget"}, {t:"cancel"}, {t:"retry"}, {t:"mstsc"}
/// Must be created and used on the window's UI thread (WebView2 lives on the thread that made it). When the Microsoft runtime is
/// missing, or the page is not up within the time the window allows, <see cref="CreateAsync"/> gives null and the window keeps its
/// WinForms screens.
/// </summary>
internal sealed class SignInHost : Control
{
    const string Host = "signin.local";
    const string PageUrl = "https://" + Host + "/signin.html";
    const string Filter = "https://" + Host + "/*";

    static readonly Dictionary<string, (string Resource, string Type)> Files = new(StringComparer.OrdinalIgnoreCase)
    {
        ["/signin.html"] = ("Web.signin.html", "text/html; charset=utf-8"),
        ["/signin.css"] = ("Web.signin.css", "text/css; charset=utf-8"),
        ["/signin.js"] = ("Web.signin.js", "text/javascript; charset=utf-8"),
        // 2.4: the company logo (the same embedded PNG the WinForms bands use)
        ["/logo.png"] = ("solution-infotech.png", "image/png"),
    };
    static readonly Dictionary<string, byte[]> Cache = new(StringComparer.OrdinalIgnoreCase);
    static readonly object CacheGate = new();

    readonly Microsoft.Web.WebView2.WinForms.WebView2 web = new() { Dock = DockStyle.Fill };
    CoreWebView2Environment? environment;
    readonly TaskCompletionSource<bool> pageReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly List<string> queued = new();
    bool ready;
    bool broken;

    /// <summary>A message from the page (already parsed; the "t" property says what it is). Raised on the UI thread.</summary>
    public event Action<JsonElement>? Message;

    /// <summary>The browser process ended: this host cannot be used any more. Raised on the UI thread.</summary>
    public event Action? Broken;

    SignInHost()
    {
        Dock = DockStyle.Fill;
        BackColor = Theme.Ground;
        TabStop = false;
        Controls.Add(web);
    }

    /// <summary>True once the page has loaded and can show states.</summary>
    public bool IsReady => ready && !broken;

    // ----- creation -----

    /// <summary>
    /// Makes the host inside <paramref name="owner"/> and waits until the page is up, at most <paramref name="budgetMs"/> milliseconds. Null when
    /// the Microsoft runtime is not installed (it is never offered for install here: the WinForms screens do the job), when it did not
    /// start, or when the time ran out (the half-made host is then thrown away). Call on the owner's UI thread.
    /// </summary>
    public static async Task<SignInHost?> CreateAsync(Form owner, int budgetMs)
    {
        if (!WebViewRuntime.IsInstalled())
        {
            Log.Write("the web sign-in screen is not used: Microsoft Edge WebView2 Runtime is not on this PC");
            return null;
        }
        var host = new SignInHost();
        var started = DateTime.UtcNow;
        try
        {
            owner.Controls.Add(host);
            host.BringToFront();
            var start = host.StartAsync();
            var finished = await Task.WhenAny(start, Task.Delay(budgetMs));
            if (!ReferenceEquals(finished, start) || !await start)
            {
                Log.Write(ReferenceEquals(finished, start)
                    ? "the web sign-in screen did not start; the plain screens are used"
                    : $"the web sign-in screen was not up within {budgetMs / 1000.0:0.#} s; the plain screens are used");
                host.Discard(owner);
                return null;
            }
            if (owner.IsDisposed)
            {
                host.Discard(owner);
                return null;
            }
            Log.Write($"the web sign-in screen is up ({(DateTime.UtcNow - started).TotalMilliseconds:0} ms)");
            return host;
        }
        catch (Exception e)
        {
            Log.Write($"the web sign-in screen could not start ({e.GetType().Name}); the plain screens are used");
            host.Discard(owner);
            return null;
        }
    }

    /// <summary>Takes the host out of its owner and frees it (also a host that is still starting: whatever finishes later is dropped).</summary>
    void Discard(Form owner)
    {
        broken = true;
        try { owner.Controls.Remove(this); } catch { }
        try { Dispose(); } catch { }
    }

    async Task<bool> StartAsync()
    {
        try
        {
            // The same approach as the admin window: the browser's own data folder under %LocalAppData%\SIRemote (a folder of its own, so
            // the two windows, which are different programs, never share one).
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SIRemote", "webview-signin");
            Directory.CreateDirectory(folder);
            environment = await CoreWebView2Environment.CreateAsync(null, folder);
            if (broken || IsDisposed) return false;
            await web.EnsureCoreWebView2Async(environment);
            if (broken || IsDisposed) return false;
            Configure(web.CoreWebView2);
            web.CoreWebView2.Navigate(PageUrl);
            return await pageReady.Task;
        }
        catch (Exception e)
        {
            if (!broken) Log.Write($"the web sign-in screen did not start ({e.GetType().Name})");
            return false;
        }
    }

    void Configure(CoreWebView2 core)
    {
        var s = core.Settings;
        s.AreDevToolsEnabled = false;
        s.AreDefaultContextMenusEnabled = false;
        s.AreDefaultScriptDialogsEnabled = false;
        s.AreHostObjectsAllowed = false;
        s.IsStatusBarEnabled = false;
        s.IsZoomControlEnabled = false;
        s.IsBuiltInErrorPageEnabled = false;
        s.IsWebMessageEnabled = true;
        Optional("browser keys", () => { s.AreBrowserAcceleratorKeysEnabled = false; });
        Optional("password saving", () => { s.IsPasswordAutosaveEnabled = false; });
        Optional("form filling", () => { s.IsGeneralAutofillEnabled = false; });
        Optional("pinch zoom", () => { s.IsPinchZoomEnabled = false; });
        Optional("swipe navigation", () => { s.IsSwipeNavigationEnabled = false; });
        // the pages come from the program itself; everything else on the private address is refused, and nothing else is ever shown
        core.AddWebResourceRequestedFilter(Filter, CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += OnResourceRequested;
        core.NavigationStarting += OnNavigationStarting;
        core.NavigationCompleted += OnNavigationCompleted;
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        core.ScriptDialogOpening += (_, e) => { /* the page shows no dialogs; an unexpected one is simply closed */ };
        core.WebMessageReceived += OnWebMessage;
        core.ProcessFailed += OnProcessFailed;
        Optional("downloads", () => { core.DownloadStarting += (_, e) => { e.Handled = true; e.Cancel = true; }; });
        Optional("context menu", () => { core.ContextMenuRequested += (_, e) => e.Handled = true; });
    }

    static void Optional(string what, Action set)
    {
        try { set(); }
        catch (Exception e) { Log.Write($"web sign-in screen: {what} could not be set ({e.GetType().Name}); the Microsoft runtime may be old"); }
    }

    // ----- serving the embedded pages -----

    static byte[]? Resource(string path)
    {
        if (!Files.TryGetValue(path, out var file)) return null;
        lock (CacheGate)
        {
            if (Cache.TryGetValue(path, out var cached)) return cached;
        }
        try
        {
            var asm = typeof(SignInHost).Assembly;
            var name = asm.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith(file.Resource, StringComparison.OrdinalIgnoreCase) || n == file.Resource);
            if (name is null) return null;
            using var stream = asm.GetManifestResourceStream(name);
            if (stream is null) return null;
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            var bytes = ms.ToArray();
            lock (CacheGate) Cache[path] = bytes;
            return bytes;
        }
        catch (Exception e)
        {
            Log.Write($"web sign-in screen: {path} could not be read from the program ({e.GetType().Name})");
            return null;
        }
    }

    void OnResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var env = environment;
        if (env is null) return;
        try
        {
            string path;
            try { path = new Uri(e.Request.Uri).AbsolutePath; }
            catch { path = ""; }
            var bytes = Files.ContainsKey(path) ? Resource(path) : null;
            if (bytes is null)
            {
                e.Response = env.CreateWebResourceResponse(null, 404, "Not Found", "Content-Type: text/plain");
                return;
            }
            var type = Files[path].Type;
            var headers = "Content-Type: " + type + "\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff";
            e.Response = env.CreateWebResourceResponse(new MemoryStream(bytes, false), 200, "OK", headers);
        }
        catch (Exception ex)
        {
            Log.Write($"web sign-in screen: a page could not be served ({ex.GetType().Name})");
        }
    }

    void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        // only the page itself (its "#" links included: same-document moves also arrive here); a link to anywhere else is not followed
        var uri = e.Uri ?? "";
        if (!string.Equals(uri, PageUrl, StringComparison.OrdinalIgnoreCase) && !uri.StartsWith(PageUrl + "#", StringComparison.OrdinalIgnoreCase)) e.Cancel = true;
    }

    void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (ready) return;
        if (e.IsSuccess) return;   // the page says "ready" itself (its script has run); a success here alone is not enough
        Log.Write($"the web sign-in page did not load ({e.WebErrorStatus})");
        pageReady.TrySetResult(false);
    }

    // ----- messages -----

    void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (broken) return;
        if (!string.Equals(e.Source, PageUrl, StringComparison.OrdinalIgnoreCase)) return;
        JsonDocument doc;
        try
        {
            var json = e.WebMessageAsJson;
            if (string.IsNullOrEmpty(json) || json.Length > 16384) return;
            doc = JsonDocument.Parse(json);
        }
        catch (Exception)
        {
            return;
        }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;
            var kind = Jx.Str(root, "t");
            if (kind == "ready")
            {
                if (!ready)
                {
                    ready = true;
                    foreach (var m in queued) PostRaw(m);
                    queued.Clear();
                    pageReady.TrySetResult(true);
                }
                return;
            }
            // the element is handed over as a copy that outlives the document
            var copy = root.Clone();
            Message?.Invoke(copy);
        }
    }

    void PostRaw(string json)
    {
        try { web.CoreWebView2?.PostWebMessageAsJson(json); }
        catch (Exception e) { Log.Write($"web sign-in screen: a message could not be sent ({e.GetType().Name})"); }
    }

    /// <summary>Sends a state to the page (queued until the page is up). Call on the UI thread.</summary>
    public void Send(Dictionary<string, object?> message)
    {
        if (broken) return;
        var json = JsonSerializer.Serialize(message);
        if (ready) PostRaw(json);
        else queued.Add(json);
    }

    /// <summary>Puts the keyboard focus into the page.</summary>
    public void FocusPage()
    {
        try { web.Focus(); }
        catch (Exception) { /* the keyboard goes to the page when it is clicked */ }
    }

    void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        var kind = e.ProcessFailedKind;
        if (kind != CoreWebView2ProcessFailedKind.BrowserProcessExited && kind != CoreWebView2ProcessFailedKind.RenderProcessExited
            && kind != CoreWebView2ProcessFailedKind.RenderProcessUnresponsive) return;
        Log.Write($"the web sign-in screen stopped ({kind}); the plain screens are used");
        broken = true;
        pageReady.TrySetResult(false);
        try
        {
            BeginInvoke(new Action(() => Broken?.Invoke()));
        }
        catch (Exception) { /* the window is closing */ }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            broken = true;
            pageReady.TrySetResult(false);
            try { web.Dispose(); } catch { }
        }
        base.Dispose(disposing);
    }
}
