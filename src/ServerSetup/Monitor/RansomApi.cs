using System.Collections.Specialized;

namespace SIRemote.Monitor;

/// <summary>
/// GET and POST /api/ransom (CONTRACT-2.1.md A2): the ransomware shield. Everyone who can open the dashboard may read; only the main administrator changes anything.
/// POST actions: "save" (on, mode, folders, canaries, sensitivity — any of them), "clear" (back to watching after an alarm) and "test" (a test alarm that stops nothing).
/// Every answer to a POST is the GET answer plus <c>ok:true</c>. The shield itself is <see cref="RansomGuard"/>; this module starts it with the monitor.
/// </summary>
internal sealed class RansomApi : IApiModule, IBackground
{
    const string SuperOnly = "Only the main administrator can do this.";
    static readonly MonitorReply NotHandled = new(404, MonitorReply.TextType, "Not found");

    internal sealed class RansomPost
    {
        public string? Action { get; set; }
        public bool? On { get; set; }
        public string? Mode { get; set; }
        public List<string>? Folders { get; set; }
        public bool? Canaries { get; set; }
        public int? Sensitivity { get; set; }
        public bool? Test { get; set; }
    }

    readonly RansomGuard guard;

    public RansomApi(MonitorContext ctx) { guard = new RansomGuard(ctx); }

    public void Start(CancellationToken stop) => guard.Start(stop);

    public bool Handle(string method, string path, NameValueCollection query, string body, Caller who, out MonitorReply reply)
    {
        if (path != "/api/ransom") { reply = NotHandled; return false; }
        try
        {
            if (method == "GET") reply = Answer(who, false);
            else if (method == "POST") reply = Post(body, who);
            else reply = MonitorContext.Error("This request is not supported here.", 405);
        }
        catch (Exception e)
        {
            Log.Write($"/api/ransom failed: {e.GetType().Name}: {e.Message}");
            reply = MonitorContext.Error("Something went wrong on the server. Try again.", 500);
        }
        return true;
    }

    MonitorReply Answer(Caller who, bool ok)
    {
        var o = guard.Describe(who.Main);
        if (ok) o["ok"] = true;
        return new MonitorReply(200, MonitorReply.JsonType, o.ToJsonString(MonitorContext.Json));
    }

    MonitorReply Post(string body, Caller who)
    {
        if (!who.Main) return MonitorContext.Error(SuperOnly, 403);
        var req = MonitorContext.Read<RansomPost>(body);
        if (req is null) return MonitorContext.Error("The request was not understood. Reload the page and try again.", 400);
        var action = (req.Action ?? "").ToLowerInvariant();
        if (req.Test == true) action = "test";   // "test": true in the body is a dry run too
        switch (action)
        {
            case "save":
            {
                var error = guard.Update(req.On, req.Mode, req.Folders, req.Canaries, req.Sensitivity, who.Name);
                if (error is not null) return MonitorContext.Error(error, 400);
                return Answer(who, true);
            }
            case "clear":
                guard.Clear(who.Name);
                return Answer(who, true);
            case "test":
                if (!guard.Test(who.Name)) return MonitorContext.Error("A test alarm was sent a moment ago. Wait half a minute and try again.", 400);
                return Answer(who, true);
            default:
                return MonitorContext.Error("This request is not supported here.", 400);
        }
    }
}
