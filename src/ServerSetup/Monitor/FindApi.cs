using System.Collections.Specialized;
using System.Text.Json.Nodes;

namespace SIRemote.Monitor;

/// <summary>
/// 4.17 (owner, 17 Dec 2026: "where to unblock a specific user and a specific IP, any search option?"): GET /api/find?q= — where an address is
/// blocked on this server (blocked addresses, blocked on other servers, blocked office PCs) and where a Windows user is held (locked, disabled,
/// waiting for approval, not a Remote Desktop user), with the last refused sign-ins. The lookup is done here, so no list of up to 10,000 addresses
/// travels to the page. Each match names the request that undoes it (the existing routes, with their own permission checks). Main administrator only.
/// </summary>
internal sealed class FindApi : IApiModule
{
    const int MaxEach = 50;
    readonly MonitorContext ctx;
    public FindApi(MonitorContext ctx) { this.ctx = ctx; }

    public bool Handle(string method, string path, NameValueCollection query, string body, Caller who, out MonitorReply reply)
    {
        if (path != "/api/find") { reply = null!; return false; }
        try
        {
            if (method != "GET") { reply = MonitorContext.Error("This request is not supported here.", 405); return true; }
            if (!who.Main) { reply = MonitorContext.Error("Only the main administrator can search blocks and users.", 403); return true; }
            var q = (query["q"] ?? "").Trim();
            if (q.Length < 2 || q.Length > 64) { reply = MonitorContext.Error("Type at least 2 characters of an address or a user name.", 400); return true; }
            reply = new MonitorReply(200, MonitorReply.JsonType, Find(q).ToJsonString(MonitorContext.Json));
        }
        catch (Exception e)
        {
            Log.Write($"/api/find failed: {e}");
            reply = MonitorContext.Error("Something went wrong on the server. Try again.", 500);
        }
        return true;
    }

    static JsonObject Act(string label, string path, JsonObject body) => new() { ["label"] = label, ["path"] = path, ["body"] = body };

    JsonObject Find(string q)
    {
        var hits = new JsonArray();
        var looksAddr = q.All(c => char.IsDigit(c) || c == '.');

        if (looksAddr)
        {
            foreach (var r in BadIps.Rows().Where(r => r.Addr.Contains(q, StringComparison.Ordinal)).Take(MaxEach))
                hits.Add(new JsonObject
                {
                    ["kind"] = "address", ["what"] = r.Addr,
                    ["list"] = r.From is null ? "Blocked addresses" : "Blocked addresses (shared from " + r.From + ")",
                    ["since"] = r.Since, ["until"] = r.Until, ["why"] = r.Reason + (r.Auto ? "" : " (by " + r.By + ")"),
                    ["act"] = Act("Unblock", "/api/harden", new JsonObject { ["action"] = "ipunblock", ["addr"] = r.Addr }),
                });
            foreach (var x in SharedBlocks.Items().Where(x => x.Addr.Contains(q, StringComparison.Ordinal)).Take(MaxEach))
                hits.Add(new JsonObject
                {
                    ["kind"] = "address", ["what"] = x.Addr, ["list"] = "Blocked on other servers",
                    ["since"] = DateTimeOffset.FromUnixTimeMilliseconds(x.At).ToLocalTime().ToString("o"), ["why"] = x.Reason + (x.From.Length > 0 ? " (first blocked on " + x.From + ")" : ""),
                    ["act"] = Act("Unblock here", "/api/security", new JsonObject { ["action"] = "sharedUnblock", ["ip"] = x.Addr, ["all"] = false }),
                    ["actAll"] = Act("Unblock on all servers", "/api/security", new JsonObject { ["action"] = "sharedUnblock", ["ip"] = x.Addr, ["all"] = true }),
                });
            foreach (var x in LanBlock.List().Where(x => x.Addr.Contains(q, StringComparison.Ordinal)).Take(MaxEach))
                hits.Add(new JsonObject
                {
                    ["kind"] = "address", ["what"] = x.Addr + (x.Name.Length > 0 ? " (" + x.Name + ")" : ""), ["list"] = "Blocked office PCs",
                    ["since"] = x.At, ["why"] = x.Count + " failed sign-ins in 24 hours" + (x.Users.Length > 0 ? ", user names " + x.Users : ""),
                    ["act"] = Act("Unblock", "/api/security", new JsonObject { ["action"] = "unblock", ["ip"] = x.Addr }),
                });
        }
        else if (!DomainInfo.Get().Controller)
        {
            var (rc, users, _) = LocalAccounts.ListUsers(null, 5000);
            var held = UserGuard.Held();
            if (rc == 0)
                foreach (var u in users.Where(u => u.Name.Contains(q, StringComparison.OrdinalIgnoreCase)).Take(MaxEach))
                {
                    var disabled = (u.Flags & LocalAccounts.UF_ACCOUNTDISABLE) != 0;
                    var locked = (u.Flags & LocalAccounts.UF_LOCKOUT) != 0;
                    var h = held.FirstOrDefault(x => x.Name.Equals(u.Name, StringComparison.OrdinalIgnoreCase));
                    var o = new JsonObject { ["kind"] = "user", ["what"] = u.Name };
                    if (disabled && h is not null)
                    {
                        o["list"] = "Waiting for approval"; o["since"] = h.At; o["why"] = "Made outside SI Remote, so SI Remote disabled it";
                        o["act"] = Act("Approve and enable", "/api/winuser", new JsonObject { ["action"] = "enable", ["name"] = u.Name });
                    }
                    else if (locked)
                    {
                        o["list"] = "Locked"; o["why"] = "Windows locked it after wrong passwords";
                        o["act"] = Act("Unlock", "/api/winuser", new JsonObject { ["action"] = "unlock", ["name"] = u.Name });
                    }
                    else if (disabled)
                    {
                        o["list"] = "Disabled"; o["why"] = "The Windows account is disabled";
                        o["act"] = Act("Enable", "/api/winuser", new JsonObject { ["action"] = "enable", ["name"] = u.Name });
                    }
                    else { o["list"] = "OK"; o["why"] = "Enabled and not locked"; }
                    hits.Add(o);
                }
        }

        var refused = new JsonArray();
        foreach (var r in Refusals.Find(q, 10))
            refused.Add(new JsonObject { ["at"] = r.At, ["user"] = r.User, ["addr"] = r.Addr, ["why"] = Refusals.Explain(r) });
        return new JsonObject { ["ok"] = true, ["q"] = q, ["hits"] = hits, ["refused"] = refused };
    }
}
