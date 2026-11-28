using System.Collections.Specialized;
using System.Globalization;
using System.Text.Json.Nodes;

namespace SIRemote.Monitor;

/// <summary>
/// 2.6 (MSG): <c>POST /api/message {to:"all"|"user:&lt;name&gt;"|"session:&lt;id&gt;", text ≤300, title?}</c> — a message to everyone on this server,
/// to one person (every session of theirs) or to one session. Open to both roles. A person with an SI Remote workspace gets the SI Remote notice
/// window (E7, "Message from your administrator"); a person on the full desktop gets a plain Windows message box in their session (WTSSendMessage,
/// topmost, closes by itself after 60 seconds, never waits). Disconnected sessions are skipped: nobody could see the message. One Activity row
/// per request. The cloud service fans "Message all users of a client" out to this route on every server of that client.
/// </summary>
internal sealed class MessageApi : IApiModule
{
    public const int MaxText = 300, MaxTitle = 60, BoxSeconds = 60;
    const string DefaultTitle = "Message from your administrator";
    readonly MonitorContext ctx;

    public MessageApi(MonitorContext ctx) { this.ctx = ctx; }

    public bool Handle(string method, string path, NameValueCollection query, string body, Caller who, out MonitorReply reply)
    {
        reply = null!;
        if (!string.Equals(path, "/api/message", StringComparison.Ordinal)) return false;
        if (method != "POST") { reply = MonitorContext.Error("This request is not supported here.", 405); return true; }
        try { reply = Post(body ?? "", who); }
        catch (Exception e)
        {
            Log.Write($"message request failed: {e.Message}");
            reply = MonitorContext.Error("Something went wrong on the server. Try again in a moment.", 500);
        }
        return true;
    }

    /// <summary>What the request asks for, once read: who it is for and the words.</summary>
    sealed record Request(string To, string Text, string Title);

    MonitorReply Post(string body, Caller who)
    {
        if (body.Length is 0 or > 64_000) return MonitorContext.Error("The request could not be read.");
        JsonObject? o;
        try { o = JsonNode.Parse(body) as JsonObject; }
        catch { o = null; }
        if (o is null) return MonitorContext.Error("The request could not be read.");

        var text = AccountChecks.CleanMessage(Str(o, "text"));
        if (text.Length == 0) return MonitorContext.Error("Type a message first.");
        if (text.Length > MaxText) return MonitorContext.Error($"A message can be up to {MaxText} characters.");
        var title = AccountChecks.CleanMessage(Str(o, "title"));
        if (title.Length > MaxTitle) return MonitorContext.Error($"A title can be up to {MaxTitle} characters.");
        if (title.Length == 0) title = DefaultTitle;
        var to = (Str(o, "to") ?? "all").Trim();
        if (to.Length == 0) to = "all";

        var targets = Targets(to, out var error, out var whom);
        if (error is not null) return MonitorContext.Error(error);
        var req = new Request(to, text, title);

        var p = ctx.Enforcer.Snapshot();
        var company = string.IsNullOrWhiteSpace(p.Workspace.Company) ? ctx.Config.Label : p.Workspace.Company.Trim();
        int sent = 0, skipped = 0;
        var names = new List<string>();
        foreach (var s in targets)
        {
            if (s.State != Native.ConnectState.Active) { skipped++; continue; }
            if (Deliver(s, p, req, company)) { sent++; names.Add(s.User); }
            else skipped++;
        }

        var summary = Summary(whom, sent, skipped);
        try { ctx.Enforcer.Event(who.Name, "Message", "Sent", $"{summary}: {OneLine(text, 120)}"); }
        catch { /* the activity list is a convenience */ }
        if (sent == 0 && targets.Count == 0) return MonitorContext.Error(to == "all" ? "Nobody is signed in right now." : $"{whom} is not signed in right now. Refresh the page.", 409);
        if (sent == 0) return MonitorContext.Error($"{whom}: nobody could see the message (disconnected). Nothing was sent.", 409);
        return MonitorContext.JsonReply(new { ok = true, sent, skipped, total = targets.Count, users = names, message = summary + "." });
    }

    /// <summary>The sessions the message goes to. Never session 0 and never the session this monitor runs in.</summary>
    static List<Native.WtsSession> Targets(string to, out string? error, out string whom)
    {
        error = null; whom = "everyone";
        var all = Native.Sessions().Where(s => s.Id >= 1 && s.Id != OwnSession).ToList();
        if (to.Equals("all", StringComparison.OrdinalIgnoreCase)) return all;
        if (to.StartsWith("user:", StringComparison.OrdinalIgnoreCase))
        {
            var user = Identity.ShortName(to[5..]);
            if (!Identity.LooksValid(user)) { error = "Choose a person first."; return new(); }
            whom = user;
            return all.Where(s => s.User.Equals(user, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        if (to.StartsWith("session:", StringComparison.OrdinalIgnoreCase) && int.TryParse(to[8..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
        {
            if (id < 1) { error = "That session cannot be reached from here."; return new(); }
            var s = all.FirstOrDefault(x => x.Id == id);
            whom = s?.User ?? $"session {id}";
            return s is null ? new() : new() { s };
        }
        error = "Say who the message is for: everyone, a person or a session.";
        return new();
    }

    /// <summary>The SI Remote notice window for a workspace person, the plain Windows message box for everyone else (and when the window could not be shown).</summary>
    static bool Deliver(Native.WtsSession s, Policy p, Request req, string company)
    {
        var workspace = p.RuleFor(s.User)?.Mode == "workspace";
        if (workspace)
        {
            try
            {
                var shown = req.Title == DefaultTitle
                    ? Workspace.Notices.Message(s.Id, req.Text, company)
                    : Workspace.Notices.Show(new Workspace.Notice { SessionId = s.Id, Kind = "message", Icon = "chat", Title = req.Title, Text = req.Text, Meta = $"{company}  ·  {Workspace.Notices.Clock(DateTime.Now)}", Button = "OK" });
                if (shown) return true;
            }
            catch (Exception e) { Log.Write($"message notice for {s.User} failed: {e.Message}"); }
        }
        var stamp = DateTime.Now.ToString("h:mm tt", CultureInfo.InvariantCulture).ToLowerInvariant();
        return SessionTools.ShowMessage(s.Id, req.Title, req.Text + "\n\n" + company + "  ·  " + stamp, BoxSeconds);
    }

    static string Summary(string whom, int sent, int skipped)
    {
        if (whom == "everyone") return skipped == 0 ? $"Message sent to {People(sent)}" : $"Message sent to {People(sent)}, {skipped} disconnected and skipped";
        return sent > 0 ? $"Message sent to {whom}" : $"Message not shown to {whom}";
    }

    static string People(int n) => n == 1 ? "1 person" : $"{n} people";

    static string OneLine(string text, int max)
    {
        var line = text.Replace('\n', ' ');
        return line.Length > max ? line[..max] + "…" : line;
    }

    static readonly int OwnSession = ReadOwnSession();
    static int ReadOwnSession()
    {
        try
        {
            using var me = System.Diagnostics.Process.GetCurrentProcess();
            return me.SessionId;
        }
        catch (Exception) { return 0; }
    }

    static string? Str(JsonObject o, string key)
    {
        try
        {
            if (o[key] is JsonValue v && v.TryGetValue<string>(out var s)) return s.Length > 2000 ? s[..2000] : s;
            return null;
        }
        catch { return null; }
    }
}
