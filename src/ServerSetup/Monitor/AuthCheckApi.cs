using System.Collections.Specialized;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SIRemote.Monitor;

/// <summary>
/// 2.3: the password pre-check (CONTRACT-2.3.md "Pre-check protocol"). The same check for both ways in: the link service runs it in-band on the direct
/// link (DirectListener), the usage monitor runs it for tunnel PCs (<see cref="AuthCheckApi"/>). It asks Windows with LogonUser (network logon, nothing
/// is opened), maps the answer to a short code and a plain sentence, applies the person's working hours and allowed PCs, and counts every result for
/// BruteGuard. A wrong answer waits one second. A paused or blocked PC is answered without asking Windows. The password is never written anywhere.
/// 2.4.2: code "busy" when "One session per person" is on with take-over off and the person is signed in from another PC (<see cref="SingleSession.Busy"/>).
/// </summary>
internal static class AuthCheck
{
    const int LOGON32_LOGON_NETWORK = 3;
    const int LOGON32_PROVIDER_DEFAULT = 0;
    const int ERROR_NO_RDP_RIGHT = 1385;   // 4.17: ERROR_LOGON_TYPE_NOT_GRANTED, found by SI Remote itself (see RdpRight)
    const int ERROR_LOGON_FAILURE = 1326, ERROR_ACCOUNT_RESTRICTION = 1327, ERROR_INVALID_LOGON_HOURS = 1328, ERROR_INVALID_WORKSTATION = 1329,
        ERROR_PASSWORD_EXPIRED = 1330, ERROR_ACCOUNT_DISABLED = 1331, ERROR_ACCOUNT_EXPIRED = 1793, ERROR_PASSWORD_MUST_CHANGE = 1907, ERROR_ACCOUNT_LOCKED_OUT = 1909;
    const int MaxUser = 120, MaxPassword = 256;
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    static readonly object Gate = new();
    static Policy? filePolicy;
    static DateTime filePolicyStamp = DateTime.MinValue;
    static DateTime filePolicyAt = DateTime.MinValue;

    /// <summary>Where the rules come from: the monitor gives its live copy; the link service reads policy.json (set once at start).</summary>
    public static Func<Policy?> PolicySource { get; set; } = FromFile;

    /// <summary>What the PC sent: {"user","password","pc","v"}.</summary>
    public sealed class Request
    {
        public string? User { get; set; }
        public string? Password { get; set; }
        public string? Pc { get; set; }
        public int V { get; set; }
    }

    public sealed record Answer(bool Ok, string Code, string Text, int? RetryAfter)
    {
        public JsonObject ToJson()
        {
            var o = new JsonObject { ["ok"] = Ok };
            if (!Ok)
            {
                o["code"] = Code;
                o["text"] = Text;
                if (RetryAfter is int r && r > 0) o["retryAfter"] = r;
            }
            return o;
        }

        /// <summary>The one JSON line of the wire format (ends with a newline).</summary>
        public string ToJsonLine() => ToJson().ToJsonString(Json) + "\n";
    }

    public static readonly Answer OkAnswer = new(true, "", "", null);
    public static Answer Error(string? text = null) => new(false, "error", text ?? "The server could not check the sign-in. Try again.", null);

    /// <summary>Reads the JSON line a PC sent. Null when it is not understood.</summary>
    public static Request? Parse(string line)
    {
        try { return line.Length is > 0 and <= 8192 ? JsonSerializer.Deserialize<Request>(line, Json) : null; }
        catch (Exception) { return null; }
    }

    /// <summary>
    /// Runs the check. <paramref name="pcId"/> is the PC's hardware id (16 hex) when it sent one; <paramref name="certFp"/> and <paramref name="addr"/>
    /// are what the direct link knows (empty for tunnel PCs). Never throws.
    /// </summary>
    public static async Task<Answer> RunAsync(string? user, string? password, string? pcId, string certFp, string addr)
    {
        var key = BruteGuard.KeyFor(pcId, certFp, addr);
        try
        {
            // a paused or blocked PC is answered without asking Windows
            var verdict = BruteGuard.Check(key, certFp);
            if (verdict.State is "blocked" or "paused") Refusals.Note(CleanUser(user), verdict.State, "", addr, verdict.State);   // 4.17
            if (verdict.State == "blocked")
                return new Answer(false, "blocked", "This PC is blocked after too many wrong passwords. Ask your administrator.", null);
            if (verdict.State == "paused")
                return new Answer(false, "paused", "Too many wrong passwords. Try again in " + Minutes(verdict.RetryAfter) + ".", verdict.RetryAfter);

            var name = CleanUser(user);
            var pass = password ?? "";
            if (name.Length == 0 || pass.Length == 0 || pass.Length > MaxPassword)
            {
                BruteGuard.Record(key, name, true, null, certFp, addr);
                await Task.Delay(1000);
                return new Answer(false, "wrong", "The user name or password is wrong.", null);
            }

            var rc = Logon(name, pass);
            var answer = Map(rc);
            if (answer.Ok)
            {
                var rule = RuleFor(name);
                if (rule is not null && !IsAdministrator(name))
                {
                    if (BadPc(rule, pcId)) answer = new Answer(false, "pc", "This PC is not allowed for this user.", null);
                    else if (OutsideHours(rule, DateTime.Now)) answer = new Answer(false, "hours", "You cannot sign in at this time.", null);
                }
                // 2.4.2: one session per person with take-over off: the new sign-in is refused while the person is signed in from another PC
                if (answer.Ok && SingleSession.Busy(name, pcId) is { } busyPc)
                    answer = new Answer(false, "busy", SingleSession.BusyText(busyPc), null);
            }
            // only a wrong password or a locked account counts as a failure; the right password clears the PC's count and its pause (BruteGuard.Record);
            // anything else Windows said (disabled, must change, hours, a PC rule) and an error are only noted
            // 4.17: a user SI Remote disabled because it was made outside SI Remote says so (only after Windows answered "disabled", i.e. never for a wrong password)
            if (answer.Code == "disabled" && rc != ERROR_NO_RDP_RIGHT && UserGuard.IsHeld(Identity.ShortName(name)))
                answer = new Answer(false, "disabled", "This user was made outside SI Remote and is waiting for your administrator's approval.", null);
            if (!answer.Ok) Refusals.Note(name, answer.Code, rc == ERROR_NO_RDP_RIGHT ? "no-rdp" : UserGuard.IsHeld(Identity.ShortName(name)) ? "held" : "", addr, verdict.State);
            bool? failed = rc == 0 ? false : answer.Code is "wrong" or "locked" ? (bool?)true : (bool?)null;
            BruteGuard.Record(key, name, failed, null, certFp, addr);
            // 2.4: a pre-check that passed over the direct link makes the PC's address known-good (the relay path has no address: nothing to note)
            if (answer.Ok && addr.Length > 0) BruteGuard.NoteLinkSuccess(addr);
            if (answer.Code == "wrong") await Task.Delay(1000);
            return answer;
        }
        catch (Exception e)
        {
            Log.Write($"sign-in check failed: {e.GetType().Name}");
            return Error();
        }
    }

    static string CleanUser(string? user)
    {
        var t = (user ?? "").Trim();
        if (t.Length == 0 || t.Length > MaxUser) return "";
        foreach (var c in t)
            if (char.IsControl(c)) return "";
        return t;
    }

    static string Minutes(int seconds)
    {
        var m = Math.Max(1, (int)Math.Ceiling(seconds / 60.0));
        return m == 1 ? "1 minute" : m + " minutes";
    }

    /// <summary>Asks Windows (network logon: nothing is opened, no profile is loaded). 0 = the password is right.</summary>
    static int Logon(string account, string password)
    {
        Split(account, out var domain, out var user);
        var rc = TryLogon(user, domain, password);
        if (rc == ERROR_LOGON_FAILURE && domain == ".")
        {
            // a bare name on a domain member may be a domain account
            try
            {
                var facts = DomainInfo.Get();
                if (facts.Joined && facts.Name.Length > 0) rc = TryLogon(user, facts.Name, password);
            }
            catch (Exception) { /* no domain: the local answer stands */ }
        }
        return rc;
    }

    static int TryLogon(string user, string? domain, string password)
    {
        var token = IntPtr.Zero;
        try
        {
            if (LogonUserW(user, domain, password, LOGON32_LOGON_NETWORK, LOGON32_PROVIDER_DEFAULT, out token))
                return RdpRight.Allowed(token) == false ? ERROR_NO_RDP_RIGHT : 0;   // 4.17: the password is right, but Windows would refuse Remote Desktop
            var rc = Marshal.GetLastWin32Error();
            return rc == 0 ? ERROR_LOGON_FAILURE : rc;
        }
        finally
        {
            if (token != IntPtr.Zero) CloseHandle(token);
        }
    }

    /// <summary>"DOMAIN\user" → (DOMAIN, user); "user@domain" → (null, the whole text, which Windows reads itself); a bare name → (".", name).</summary>
    static void Split(string account, out string? domain, out string user)
    {
        var slash = account.IndexOf('\\');
        if (slash > 0)
        {
            domain = account.Substring(0, slash);
            user = account.Substring(slash + 1);
            if (domain == Environment.MachineName || domain.Equals("localhost", StringComparison.OrdinalIgnoreCase)) domain = ".";
            return;
        }
        if (account.Contains('@'))
        {
            domain = null;
            user = account;
            return;
        }
        domain = ".";
        user = account;
    }

    static Answer Map(int rc) => rc switch
    {
        0 => OkAnswer,
        ERROR_LOGON_FAILURE => new Answer(false, "wrong", "The user name or password is wrong.", null),
        ERROR_ACCOUNT_LOCKED_OUT => new Answer(false, "locked", "This account is locked. Ask your administrator.", null),
        ERROR_PASSWORD_MUST_CHANGE or ERROR_PASSWORD_EXPIRED => new Answer(false, "mustchange", "Your password must be changed. Ask your administrator to set a new one.", null),
        ERROR_ACCOUNT_DISABLED or ERROR_ACCOUNT_EXPIRED => new Answer(false, "disabled", "This account is disabled. Ask your administrator.", null),
        ERROR_INVALID_LOGON_HOURS => new Answer(false, "hours", "You cannot sign in at this time.", null),
        ERROR_INVALID_WORKSTATION => new Answer(false, "pc", "This PC is not allowed for this user.", null),
        ERROR_ACCOUNT_RESTRICTION => new Answer(false, "disabled", "This account cannot sign in from here. Ask your administrator.", null),
        ERROR_NO_RDP_RIGHT => new Answer(false, "disabled", "This user may not sign in by Remote Desktop on this server. Ask your administrator to add it to the Remote Desktop users.", null),
        _ => Error(),
    };

    // ───────── the person's rules (working hours, allowed PCs) ─────────

    static UserRule? RuleFor(string account)
    {
        try
        {
            var p = PolicySource();
            return p?.RuleFor(Identity.ShortName(account));
        }
        catch (Exception) { return null; }
    }

    static bool IsAdministrator(string account)
    {
        try
        {
            Split(account, out var domain, out var user);
            if (user.Contains('@')) return false;
            return Identity.IsAdministrator(domain is null or "." ? Environment.MachineName : domain, user);
        }
        catch (Exception) { return false; }
    }

    /// <summary>True when the rule names PCs by hardware id, the PC sent one, and it is not on the list. Names (older rules) cannot be judged here.</summary>
    static bool BadPc(UserRule rule, string? pcId)
    {
        if (!string.Equals(rule.Pcs?.Mode, "only", StringComparison.OrdinalIgnoreCase)) return false;
        var ids = rule.Pcs!.Ids;
        if (ids is null || ids.Count == 0 || !BruteGuard.IsHardwareId(pcId)) return false;
        foreach (var entry in ids)
            if (entry is not null && string.Equals(entry.Id, pcId, StringComparison.OrdinalIgnoreCase)) return false;
        return rule.Pcs.Names is null || rule.Pcs.Names.Count == 0;   // with names on the list too, the session check judges by name later
    }

    /// <summary>The same rule HoursGuard applies to a running session.</summary>
    static bool OutsideHours(UserRule rule, DateTime now)
    {
        var h = rule.Hours;
        if (h is null || !h.On) return false;
        if (!DateTime.TryParseExact(h.From, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var fromDt) ||
            !DateTime.TryParseExact(h.To, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var toDt)) return false;
        var from = fromDt.TimeOfDay;
        var to = toDt.TimeOfDay;
        if (to <= from) return false;
        var dayIndex = ((int)now.DayOfWeek + 6) % 7;
        var allowedToday = h.Days is { Length: 7 } && dayIndex < h.Days.Length && h.Days[dayIndex];
        var tod = now.TimeOfDay;
        return !(allowedToday && tod >= from && tod < to);
    }

    /// <summary>policy.json, read again when the file changed (checked at most every 5 seconds). For the link service.</summary>
    static Policy? FromFile()
    {
        lock (Gate)
        {
            var now = DateTime.UtcNow;
            if (filePolicy is not null && (now - filePolicyAt).TotalSeconds < 5) return filePolicy;
            filePolicyAt = now;
            try
            {
                var path = Path.Combine(ServerConfig.DataDir, "policy.json");
                if (!File.Exists(path)) return filePolicy;
                var stamp = File.GetLastWriteTimeUtc(path);
                if (filePolicy is not null && stamp == filePolicyStamp) return filePolicy;
                var p = JsonSerializer.Deserialize<Policy>(File.ReadAllText(path), Json);
                if (p is null) return filePolicy;
                p.Upgrade();
                filePolicy = p;
                filePolicyStamp = stamp;
            }
            catch (Exception) { /* being written: keep what we have */ }
            return filePolicy;
        }
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    static extern bool LogonUserW(string lpszUsername, string? lpszDomain, string lpszPassword, int dwLogonType, int dwLogonProvider, out IntPtr phToken);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    static extern bool CloseHandle(IntPtr handle);
}

/// <summary>
/// POST /api/authcheck: the pre-check for tunnel PCs (CONTRACT-2.3.md "Pre-check for tunnel PCs"). Reachable only through the SI Remote service's relay
/// with the role "pc" (the service has checked the PC's device id and secret); a dashboard caller, local or through the private address, is refused.
/// Body {user,password,pc} → the same JSON as the in-band pre-check. Also starts BruteGuard's monitor loop (alerts, event 4625, lockout policy).
/// </summary>
internal sealed class AuthCheckApi : IApiModule, IBackground
{
    static readonly MonitorReply NotHandled = new(404, MonitorReply.TextType, "Not found");
    readonly MonitorContext ctx;

    public AuthCheckApi(MonitorContext ctx)
    {
        this.ctx = ctx;
        AuthCheck.PolicySource = () => ctx.Enforcer.Snapshot();
    }

    public void Start(CancellationToken stop) => BruteGuard.StartMonitor(ctx, stop);

    public bool Handle(string method, string path, NameValueCollection query, string body, Caller who, out MonitorReply reply)
    {
        if (path != "/api/authcheck") { reply = NotHandled; return false; }
        try
        {
            if (who.Via != "relay" || who.Role != "pc") reply = MonitorContext.Error("Not available here.", 403);
            else if (method != "POST") reply = MonitorContext.Error("This request is not supported here.", 405);
            else
            {
                var req = AuthCheck.Parse(body);
                if (req is null) reply = Json(AuthCheck.Error("The request was not understood. Try again."));
                else
                {
                    var answer = AuthCheck.RunAsync(req.User, req.Password, req.Pc, "", "").GetAwaiter().GetResult();
                    reply = Json(answer);
                }
            }
        }
        catch (Exception e)
        {
            Log.Write($"/api/authcheck failed: {e.GetType().Name}");
            reply = Json(AuthCheck.Error());
        }
        return true;
    }

    static MonitorReply Json(AuthCheck.Answer a) => new(200, MonitorReply.JsonType, a.ToJson().ToJsonString(MonitorContext.Json));
}
