using System.Collections.Specialized;

namespace SIRemote.Monitor;

/// <summary>
/// GET /api/quota (CONTRACT-2.2.md): the usage of every read-and-write folder that has a disk quota, for both roles.
/// Answer: <c>{items:[{user,name,path,letter,usedMb,quotaMb,percent,state:"ok|warn|full|unknown",checkedAt}],canManage}</c>.
/// Quotas themselves are set with the person (POST /api/account, <c>folders[].quotaMb</c>). The measuring is <see cref="QuotaGuard"/>, started with the monitor.
/// </summary>
internal sealed class QuotaApi : IApiModule, IBackground
{
    static readonly MonitorReply NotHandled = new(404, MonitorReply.TextType, "Not found");

    readonly QuotaGuard guard;

    public QuotaApi(MonitorContext ctx) { guard = new QuotaGuard(ctx); }

    public void Start(CancellationToken stop) => guard.Start(stop);

    public bool Handle(string method, string path, NameValueCollection query, string body, Caller who, out MonitorReply reply)
    {
        if (path != "/api/quota") { reply = NotHandled; return false; }
        try
        {
            reply = method == "GET"
                ? new MonitorReply(200, MonitorReply.JsonType, guard.Describe().ToJsonString(MonitorContext.Json))
                : MonitorContext.Error("This request is not supported here.", 405);
        }
        catch (Exception e)
        {
            Log.Write($"/api/quota failed: {e.GetType().Name}: {e.Message}");
            reply = MonitorContext.Error("Something went wrong on the server. Try again.", 500);
        }
        return true;
    }
}
