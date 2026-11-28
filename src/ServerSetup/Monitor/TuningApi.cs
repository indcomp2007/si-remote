using System.Collections.Specialized;
using System.Text.Json.Nodes;

namespace SIRemote.Monitor;

/// <summary>
/// GET /api/tuning (everyone who can open the dashboard) and POST /api/tuning { action: "smooth", on } (main administrator only):
/// the "Smooth display" switch of CONTRACT-2.1.md section C4. The work is done by <see cref="RdpTuning"/>.
/// Answer: { on, applied, items: [{ name, value, was, text }], canManage, note }.
/// </summary>
internal sealed class TuningApi : IApiModule, IBackground
{
    const string SuperOnly = "Only the main administrator can do this.";
    static readonly MonitorReply NotHandled = new(404, MonitorReply.TextType, "Not found");
    static readonly object ChangeGate = new object();

    readonly MonitorContext ctx;

    public TuningApi(MonitorContext ctx) { this.ctx = ctx; }

    public void Start(CancellationToken stop)
    {
        // once, off the starting thread: a value that went missing since the last run is written again
        _ = Task.Run(() => RdpTuning.Reapply());
    }

    public bool Handle(string method, string path, NameValueCollection query, string body, Caller who, out MonitorReply reply)
    {
        if (path != "/api/tuning")
        {
            reply = NotHandled;
            return false;
        }
        try
        {
            if (method == "GET") reply = MonitorContext.JsonReply(Describe(who, false));
            else if (method == "POST") reply = Change(body, who);
            else reply = MonitorContext.Error("This request is not supported here.", 405);
        }
        catch (Exception e)
        {
            Log.Write($"/api/tuning failed: {e.GetType().Name}");
            reply = MonitorContext.Error("Something went wrong on the server. Try again.", 500);
        }
        return true;
    }

    static bool MayChange(Caller who) => who.Main;   // 2.5: the main administrator, or the Windows administrator in the server's own window (Caller.Main)

    static JsonObject Describe(Caller who, bool ok)
    {
        var items = new JsonArray();
        foreach (var row in RdpTuning.Rows())
        {
            var o = new JsonObject();
            o["name"] = row.Name;
            o["value"] = row.Value;
            o["was"] = row.Was is { } was ? JsonValue.Create(was) : null;
            o["text"] = row.Text;
            items.Add(o);
        }
        var top = new JsonObject();
        if (ok) top["ok"] = true;
        top["on"] = RdpTuning.IsOn();
        top["applied"] = RdpTuning.IsApplied();
        top["items"] = items;
        top["canManage"] = MayChange(who);
        top["note"] = RdpTuning.Note;
        return top;
    }

    MonitorReply Change(string body, Caller who)
    {
        if (!MayChange(who)) return MonitorContext.Error(SuperOnly, 403);
        JsonObject? top = null;
        try { top = body.Length is > 0 and <= 4000 ? JsonNode.Parse(body) as JsonObject : null; }
        catch { top = null; }
        if (top is null) return MonitorContext.Error("The request could not be read.");
        var action = "";
        try { action = top["action"]?.GetValue<string>() ?? ""; } catch { action = ""; }
        if (action != "smooth") return MonitorContext.Error("That action is not known.");
        bool on;
        try
        {
            var node = top["on"];
            if (node is null) return MonitorContext.Error("Say whether Smooth display should be on or off.");
            on = node.GetValue<bool>();
        }
        catch { return MonitorContext.Error("Say whether Smooth display should be on or off."); }

        lock (ChangeGate)
        {
            string error;
            var worked = on ? RdpTuning.Apply(out error) : RdpTuning.Restore(out error);
            if (!worked) return MonitorContext.Error(error.Length > 0 ? error : "Windows would not let SI Remote change this setting.", 500);
            try { ctx.Enforcer.Event(who.Name, "Remote Desktop", "Changed", on ? "Smooth display was switched on." : "Smooth display was switched off."); }
            catch { /* the activity list is a convenience */ }
        }
        return MonitorContext.JsonReply(Describe(who, true));
    }
}
