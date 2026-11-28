using System.Collections.Specialized;

namespace SIRemote.Monitor;

/// <summary>
/// GET and POST /api/remoteapps (CONTRACT-2.6.md RAPP): the published apps of this server. Everyone who can open the dashboard may read;
/// only the main administrator adds or removes. (The route is not /api/apps: that name has been the Start-menu catalogue of the workspace since 1.6.)
/// POST actions: "add" { exe, name?, args? } and "remove" { id }. Every answer to a POST is the GET answer plus <c>ok:true</c> (and <c>app</c> for "add").
/// The list itself, the registry work and the icons are <see cref="RemoteApps"/>; the heartbeat (MonitorService) sends the list to the SI Remote service.
/// </summary>
internal sealed class AppsApi : IApiModule, IBackground
{
    public const string Route = "/api/remoteapps";
    const string SuperOnly = "Only the main administrator can do this.";
    static readonly MonitorReply NotHandled = new(404, MonitorReply.TextType, "Not found");

    internal sealed class AppsPost
    {
        public string? Action { get; set; }
        public string? Exe { get; set; }
        public string? Name { get; set; }
        public string? Args { get; set; }
        public string? Id { get; set; }
    }

    readonly MonitorContext ctx;

    public AppsApi(MonitorContext ctx) { this.ctx = ctx; }

    /// <summary>At start: any app whose registry key went missing is written again (on a thread of its own; the registry can be slow at boot).</summary>
    public void Start(CancellationToken stop)
    {
        _ = Task.Run(() =>
        {
            try { RemoteApps.Reapply(); }
            catch (Exception e) { Log.Write($"published apps check failed: {e.Message}"); }
        }, stop);
    }

    public bool Handle(string method, string path, NameValueCollection query, string body, Caller who, out MonitorReply reply)
    {
        if (path != Route) { reply = NotHandled; return false; }
        try
        {
            if (method == "GET") reply = Answer(who, false, null);
            else if (method == "POST") reply = Post(body, who);
            else reply = MonitorContext.Error("This request is not supported here.", 405);
        }
        catch (Exception e)
        {
            Log.Write($"{Route} failed: {e.GetType().Name}: {e.Message}");
            reply = MonitorContext.Error("Something went wrong on the server. Try again.", 500);
        }
        return true;
    }

    MonitorReply Answer(Caller who, bool ok, RemoteAppRecord? added)
    {
        var o = RemoteApps.Describe(who.Main);
        if (ok) o["ok"] = true;
        if (added is not null)
            o["app"] = new System.Text.Json.Nodes.JsonObject { ["id"] = added.Id, ["name"] = added.Name, ["exe"] = added.Exe, ["args"] = added.Args, ["icon"] = added.Icon, ["rev"] = added.Rev };
        return new MonitorReply(200, MonitorReply.JsonType, o.ToJsonString(MonitorContext.Json));
    }

    MonitorReply Post(string body, Caller who)
    {
        if (!who.Main) return MonitorContext.Error(SuperOnly, 403);
        var req = MonitorContext.Read<AppsPost>(body);
        if (req is null) return MonitorContext.Error("The request was not understood. Reload the page and try again.", 400);
        switch ((req.Action ?? "").ToLowerInvariant())
        {
            case "add":
            {
                var rec = RemoteApps.Add(req.Exe, req.Name, req.Args, who.Name, out var error);
                if (rec is null) return MonitorContext.Error(error ?? "The app could not be added.", 400);
                ctx.Enforcer.Event(who.Name, "Published apps", "Added", $"{rec.Name} ({rec.Exe}{(rec.Args.Length > 0 ? " " + rec.Args : "")})");
                return Answer(who, true, rec);
            }
            case "remove":
            {
                if (!RemoteApps.Remove(req.Id, who.Name, out var error)) return MonitorContext.Error(error ?? "That app is not on the list.", 400);   // not 404: the page reads 404 as "server too old"
                ctx.Enforcer.Event(who.Name, "Published apps", "Removed", req.Id ?? "");
                return Answer(who, true, null);
            }
            default:
                return MonitorContext.Error("This request is not supported here.", 400);
        }
    }
}
