using System.Collections.Specialized;
using System.Text.Json.Nodes;

namespace SIRemote.Monitor;

/// <summary>
/// 2.6: what the PCs may share with this server — files (one transfer folder of the PC shown as a drive here), printing (the PC's printers) and copy
/// and paste. GET /api/share answers the server's defaults (both roles); POST /api/share changes them (main administrator or the server's own window).
/// The defaults live in the stored rules (RedirectionPolicy: Drives, Printers, and the copy/paste levels), so the Users page and this card always agree;
/// a person's own choices are the "share" part of their rule (AccountsApi) and win over these. The defaults travel to the SI Remote service with the
/// next report ("share" in the heartbeat) and from there to every PC of this server in its check-in answer; per-person choices are enforced here.
/// </summary>
internal sealed class ShareApi : IApiModule
{
    static readonly MonitorReply NotHandled = new(404, MonitorReply.TextType, "Not found");
    readonly MonitorContext ctx;

    public ShareApi(MonitorContext ctx) { this.ctx = ctx; }

    public bool Handle(string method, string path, NameValueCollection query, string body, Caller who, out MonitorReply reply)
    {
        if (path != "/api/share")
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
            Log.Write($"/api/share failed: {e.GetType().Name}");
            reply = MonitorContext.Error("Something went wrong on the server. Try again.", 500);
        }
        return true;
    }

    /// <summary>The server's defaults as the PCs get them, plus what this Windows can do and whether the caller may change them.</summary>
    JsonObject Describe(Caller who, bool ok)
    {
        var p = ctx.Enforcer.Snapshot();
        var d = p.ShareDefaults();
        var top = new JsonObject();
        if (ok) top["ok"] = true;
        var share = new JsonObject { ["transfer"] = d.Transfer, ["print"] = d.Print, ["clipboard"] = d.Clipboard };
        top["share"] = share;
        top["textSupported"] = OsInfo.ClipboardDirections;    // "text" (no files) needs a Windows that limits the clipboard by level
        top["canManage"] = who.Main;
        top["people"] = p.Users.Count(u => u.Share is not null && !u.Share.IsDefault());   // how many people have their own choices
        top["note"] = OsInfo.ClipboardDirections
            ? "PCs learn a change at their next check-in; people see it when they connect again."
            : "This Windows cannot let text through while keeping files out, so \"Text only\" counts as \"On\" here. PCs learn a change at their next check-in.";
        return top;
    }

    /// <summary>POST {transfer?: bool, print?: bool, clipboard?: "on"|"text"|"off"}: only the parts sent are changed.</summary>
    MonitorReply Change(string body, Caller who)
    {
        if (!who.Main) return MonitorContext.Error("Only the main administrator can do this.", 403);
        JsonObject? top = null;
        try { if (body.Length is > 0 and <= 4000) top = JsonNode.Parse(body) as JsonObject; }
        catch (Exception) { top = null; }
        if (top is null) return MonitorContext.Error("The settings could not be read.");

        bool? transfer = null, print = null;
        string? clipboard = null;
        if (top.TryGetPropertyValue("transfer", out var t))
        {
            if (t is not JsonValue tv || !tv.TryGetValue<bool>(out var tb)) return MonitorContext.Error("Files from the PC is on or off.");
            transfer = tb;
        }
        if (top.TryGetPropertyValue("print", out var pr))
        {
            if (pr is not JsonValue pv || !pv.TryGetValue<bool>(out var pb)) return MonitorContext.Error("Printing is on or off.");
            print = pb;
        }
        if (top.TryGetPropertyValue("clipboard", out var c))
        {
            var word = c is JsonValue cv && cv.TryGetValue<string>(out var cs) ? cs.Trim().ToLowerInvariant() : "";
            if (!ShareRule.ValidClipboard(word)) return MonitorContext.Error("Choose On, Text only or Off for copy and paste.");
            clipboard = word;
        }
        if (transfer is null && print is null && clipboard is null) return MonitorContext.JsonReply(Describe(who, true));

        var parts = new List<string>();
        var error = ctx.Enforcer.Mutate(p =>
        {
            if (transfer is bool tr) { p.Redirection.Drives = tr; parts.Add("files from the PC " + (tr ? "on" : "off")); }
            if (print is bool pn) { p.Redirection.Printers = pn; parts.Add("printing " + (pn ? "on" : "off")); }
            if (clipboard is { } word)
            {
                var (copy, paste) = ShareSettings.LevelsOf(word);
                p.Redirection.CopyOut = copy;
                p.Redirection.PasteIn = paste;
                parts.Add("copy and paste " + (word == "text" ? (OsInfo.ClipboardDirections ? "text only" : "on (text only is not possible on this Windows)") : word));
            }
            return null;
        }, who.Name, "sharing defaults: " + string.Join(", ", parts));
        if (error is not null) return MonitorContext.Error(error);
        ctx.ReportSoon = true;   // the PCs get the new defaults through the service after the next report
        return MonitorContext.JsonReply(Describe(who, true));
    }
}
