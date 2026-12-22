using System.Collections.Specialized;
using System.Globalization;
using System.Security.Principal;
using System.Text.Json.Nodes;

namespace SIRemote.Monitor;

/// <summary>
/// Windows users and password rules (CONTRACT-1.9.md section 1.4): GET /api/winusers, POST /api/winuser, GET /api/passpolicy, POST /api/passpolicy.
/// Everyone who can open the dashboard may read; only the main administrator ("super") changes anything.
/// The accounts are handled by <see cref="LocalAccounts"/>, the rules by <see cref="PasswordPolicy"/>, the domain login by <see cref="DomainLogin"/>.
/// A password typed into the page or made here is only passed on to Windows: it is never logged, never stored and never part of an error text.
/// Accounts that would lock the owner out (administrators, the built-in Administrator, people signed in now, the account the monitor runs as) are never disabled, deleted or given a new password here.
/// </summary>
internal sealed class WinUsersApi : IApiModule
{
    const int MaxListed = 300, MaxScanned = 2000, MaxPasswordLength = 127;
    const string SuperOnly = "Only the main administrator can do this.";
    const string NotAvailable = "This is not available on this server.";
    static readonly MonitorReply NotHandled = new(404, MonitorReply.TextType, "Not found");
    static readonly object ChangeGate = new();
    static readonly string[] BuiltInNames = { "Administrator", "Guest", "DefaultAccount", "WDAGUtilityAccount" };

    readonly MonitorContext ctx;

    public WinUsersApi(MonitorContext ctx) { this.ctx = ctx; }

    // ───────── routes ─────────

    public bool Handle(string method, string path, NameValueCollection query, string body, Caller who, out MonitorReply reply)
    {
        var get = method == "GET";
        var post = method == "POST";
        try
        {
            switch (path)
            {
                case "/api/winusers": reply = get ? Users(query, who) : NotAllowed(); return true;
                case "/api/winuser": reply = post ? Change(body, who) : NotAllowed(); return true;
                case "/api/passpolicy": reply = get ? PolicyGet(who) : post ? PolicySet(body, who) : NotAllowed(); return true;
                default: reply = NotHandled; return false;
            }
        }
        catch (DomainLoginException e)
        {
            reply = Fail(e.Message, 503);
            return true;
        }
        catch (Exception e)
        {
            Log.Write($"{path} failed: {e.Message}");
            reply = Fail("Something went wrong on the server. Try again.", 500);
            return true;
        }
    }

    /// <summary>
    /// The main administrator ("super") may change Windows users. So may a Windows administrator who opened the dashboard on this server itself
    /// (Via "local": the sign-in link is only made for administrators of this computer, who could do the same in Computer Management);
    /// that dashboard otherwise has the role "admin".
    /// </summary>
    static bool MayChange(Caller who) => who.Main;   // 2.5: the main administrator, or the Windows administrator in the server's own window (Caller.Main)

    static MonitorReply NotAllowed() => Fail("This request is not supported here.", 405);
    static MonitorReply Ok(object o) => MonitorContext.JsonReply(o);
    static MonitorReply Fail(string message, int status = 400) => MonitorContext.Error(message, status);

    // ───────── where the accounts are ─────────

    /// <summary>Which account database a request works on and how to reach it.</summary>
    sealed class Scope
    {
        public string? Server;                  // null = this computer (on a domain controller: the domain)
        public string Prefix = "";              // "DOMAIN" or the computer name, for "DOMAIN\name"
        public bool Domain;                     // a domain member that uses the stored domain login to reach the domain controller
        public string Mode = "local";
        public string Name = "";

        public T Run<T>(Func<T> work) => Domain ? DomainLogin.RunAs(work) : work();
    }

    static Scope MakeScope(bool wantLocal)
    {
        var info = DomainLogin.Detect();
        var sc = new Scope { Mode = info.Mode, Name = info.Domain, Prefix = Environment.MachineName };
        if (info.Mode == "controller")
        {
            if (info.Domain.Length > 0) sc.Prefix = info.Domain;
        }
        else if (info.Mode == "member" && !wantLocal && DomainLogin.IsConfigured(out _))
        {
            sc.Domain = true;
            sc.Prefix = info.Domain;
            sc.Server = DomainLogin.DomainControllerOf(info.Domain);
        }
        return sc;
    }

    // ───────── GET /api/winusers ─────────

    MonitorReply Users(NameValueCollection query, Caller who)
    {
        var sc = MakeScope(query["scope"] == "local");
        var list = sc.Run(() => LocalAccounts.ListUsers(sc.Server, MaxScanned));
        if (list.Rc != 0)
        {
            Log.Write($"the Windows users could not be listed (Windows answered {list.Rc})");
            return Fail("The Windows users could not be listed. " + LocalAccounts.Explain(list.Rc), 500);
        }
        var admins = LocalAccounts.GroupMembers(LocalAccounts.AdministratorsSid);
        var rdp = LocalAccounts.GroupMembers(LocalAccounts.RemoteDesktopUsersSid);
        var signed = SignedIn();
        var items = list.Items.OrderBy(u => u.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var users = new JsonArray();
        foreach (var u in items.Take(MaxListed)) users.Add(UserJson(sc, u, admins, rdp, signed));

        var configured = DomainLogin.IsConfigured(out var account);
        var login = new JsonObject();
        login["needed"] = sc.Mode == "member";
        login["configured"] = configured;
        login["account"] = configured ? account : "";

        var o = new JsonObject();
        o["mode"] = sc.Mode;
        o["domain"] = sc.Name;
        o["scope"] = sc.Domain ? "domain" : "local";
        o["canManage"] = MayChange(who);
        o["domainLogin"] = login;
        o["users"] = users;
        o["truncated"] = list.Truncated || items.Count > MaxListed;
        o["diag"] = Diag(sc);
        // 4.10: members SI Remote took out of Administrators because they were added outside it (approve them to put them back)
        var pend = new JsonArray();
        foreach (var x in UserGuard.PendingAdmins()) pend.Add(new JsonObject { ["member"] = x.Member, ["at"] = x.At, ["failed"] = x.Failed });
        o["adminPending"] = pend;
        // 4.17: Windows users the new-user guard disabled (made outside SI Remote), waiting for approval; and the last refused sign-ins with the reason
        var held = new JsonArray();
        foreach (var x in UserGuard.Held()) held.Add(new JsonObject { ["name"] = x.Name, ["at"] = x.At });
        o["userPending"] = held;
        var refused = new JsonArray();
        foreach (var r in Refusals.Find("", 15)) refused.Add(new JsonObject { ["at"] = r.At, ["user"] = r.User, ["addr"] = r.Addr, ["why"] = Refusals.Explain(r) });
        o["refused"] = refused;
        return Ok(o);
    }

    /// <summary>What the page needs to explain a problem before anybody tries to add a user. Never throws.</summary>
    static JsonObject Diag(Scope sc)
    {
        var d = new JsonObject();
        d["mode"] = sc.Mode;
        d["scope"] = sc.Domain ? "domain" : "local";
        var runsAs = "user";
        var account = "";
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            account = id.Name ?? "";
            if (id.IsSystem) runsAs = "system";
            else if (new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator)) runsAs = "administrator";
        }
        catch (Exception e) { Log.Write($"the account SI Remote runs as could not be read: {e.Message}"); }
        var can = runsAs != "user";
        var reason = "";
        if (!can)
            reason = "This server cannot create users because SI Remote is running as " + (account.Length > 0 ? account : "a normal user") +
                ", which Windows does not allow to manage users. SI Remote must run as the SYSTEM account: open Server Setup on this server and choose Repair or Update.";
        var notes = new JsonArray();
        var group = "";
        try { group = LocalAccounts.RemoteDesktopGroupName(); }
        catch (Exception) { /* reported below */ }
        if (group.Length == 0) notes.Add("The Windows group for Remote Desktop could not be found on this server, so new users cannot be allowed Remote Desktop here. Add them in Computer Management.");
        var rules = PolicyFor(sc);
        bool? complex = sc.Domain ? null : ComplexityQuick();
        if (rules is null) notes.Add("The password rules of this server could not be read, so a password is only checked by Windows.");
        var pr = new JsonObject();
        if (rules is not null) pr["minLength"] = rules.MinLength; else pr["minLength"] = null;
        if (complex.HasValue) pr["complexity"] = complex.Value; else pr["complexity"] = null;
        d["runsAs"] = runsAs;
        d["runsAsName"] = account;
        d["canCreate"] = can;
        d["reason"] = reason;
        d["rdpGroup"] = group;
        d["passwordRules"] = pr;
        d["notes"] = notes;
        return d;
    }

    static PasswordPolicyValues? PolicyFor(Scope sc)
    {
        try
        {
            var read = sc.Run(() => PasswordPolicy.Read(sc.Server));
            return read.Rc == 0 ? read.Values : null;
        }
        catch (Exception e)
        {
            Log.Write($"the password rules could not be read: {e.Message}");
            return null;
        }
    }

    /// <summary>"Passwords must be complex" from the cache (reading starts secedit.exe); null when unknown or when reading takes longer than 10 seconds.</summary>
    static bool? ComplexityQuick()
    {
        try
        {
            var task = Task.Run(() => PasswordPolicy.Complexity(600));
            return task.Wait(10_000) ? task.Result : null;
        }
        catch (Exception) { return null; }
    }

    static JsonObject UserJson(Scope sc, LocalAccountInfo u, HashSet<string>? admins, HashSet<string>? rdp, HashSet<string> signed)
    {
        var account = sc.Prefix + "\\" + u.Name;
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var expired = u.AcctExpires != 0 && u.AcctExpires != LocalAccounts.TIMEQ_FOREVER && u.AcctExpires < now;
        var o = new JsonObject();
        o["name"] = u.Name;
        o["account"] = account;
        o["fullName"] = u.FullName;
        o["comment"] = u.Comment;
        o["enabled"] = (u.Flags & LocalAccounts.UF_ACCOUNTDISABLE) == 0;
        o["locked"] = (u.Flags & LocalAccounts.UF_LOCKOUT) != 0;
        o["mustChange"] = u.PasswordExpired;
        o["cannotChange"] = (u.Flags & LocalAccounts.UF_PASSWD_CANT_CHANGE) != 0;
        o["neverExpires"] = (u.Flags & LocalAccounts.UF_DONT_EXPIRE_PASSWD) != 0;
        o["expired"] = expired;
        o["lastLogon"] = IsoTime(u.LastLogon);
        o["admin"] = admins is not null && admins.Contains(account);
        o["rdp"] = rdp is not null && rdp.Contains(account);
        o["builtin"] = u.UserId < 1000 || BuiltInNames.Contains(u.Name, StringComparer.OrdinalIgnoreCase);
        o["signedIn"] = IsSignedIn(signed, account, u.Name);
        return o;
    }

    static string? IsoTime(uint unixSeconds)
    {
        if (unixSeconds == 0 || unixSeconds == uint.MaxValue) return null;
        try { return DateTimeOffset.FromUnixTimeSeconds(unixSeconds).ToLocalTime().ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture); }
        catch (Exception) { return null; }
    }

    /// <summary>Everybody who has a session now, as "DOMAIN\name" (or just the name when the session has no domain).</summary>
    static HashSet<string> SignedIn()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var s in Native.Sessions())
                set.Add(s.Domain.Length > 0 ? s.Domain + "\\" + s.User : s.User);
        }
        catch (Exception e) { Log.Write($"the signed-in people could not be listed: {e.Message}"); }
        return set;
    }

    static bool IsSignedIn(HashSet<string> signed, string account, string name) => signed.Contains(account) || signed.Contains(name);

    /// <summary>The account as the list shows it now, or null when it cannot be read.</summary>
    static JsonObject? UserNow(Scope sc, string name)
    {
        var got = sc.Run(() => LocalAccounts.GetUser(sc.Server, name));
        if (got.Rc != 0 || got.Info is null) return null;
        var admins = LocalAccounts.GroupMembers(LocalAccounts.AdministratorsSid);
        var rdp = LocalAccounts.GroupMembers(LocalAccounts.RemoteDesktopUsersSid);
        return UserJson(sc, got.Info, admins, rdp, SignedIn());
    }

    // ───────── POST /api/winuser ─────────

    MonitorReply Change(string body, Caller who)
    {
        if (!MayChange(who)) return Fail(SuperOnly, 403);
        var top = ParseBody(body);
        if (top is null) return Fail("The request could not be read.");
        var action = Str(top, "action") ?? "";
        lock (ChangeGate)
        {
            switch (action)
            {
                case "domainlogin": return SaveDomainLogin(top, who);
                case "domainlogin-clear": return ClearDomainLogin(who);
                case "create": return Create(top, MakeScope(Str(top, "scope") == "local"), who);
                case "update": return Update(top, MakeScope(Str(top, "scope") == "local"), who);
                case "reset": return Reset(top, MakeScope(Str(top, "scope") == "local"), who);
                case "enable":
                case "disable":
                case "unlock": return SetState(top, MakeScope(Str(top, "scope") == "local"), who, action);
                case "delete": return Delete(top, MakeScope(Str(top, "scope") == "local"), who);
                case "approve-admin":   // 4.10: put back into Administrators a member SI Remote took out (added outside SI Remote)
                case "dismiss-admin":   // 4.10: leave it out and forget it
                {
                    var member = (Str(top, "member") ?? "").Trim();
                    if (member.Length == 0 || member.Length > 300) return Fail("Say which account.");
                    var restore = action == "approve-admin";
                    var error = UserGuard.ApproveAdmin(member, restore);
                    if (error is not null) return Fail(error);
                    Log.Write($"administrators: {member} {(restore ? "approved and put back into Administrators" : "left out of Administrators")} by {who.Name}");
                    return Done(restore ? member + " is an administrator again." : member + " stays out of Administrators.");
                }
                default: return Fail("That action is not known.");
            }
        }
    }

    static MonitorReply Done(string message, string? generated = null, JsonObject? user = null, string? warning = null)
    {
        var o = new JsonObject();
        o["ok"] = true;
        o["message"] = message;
        if (warning is not null) o["warning"] = warning;
        if (generated is not null) o["generatedPassword"] = generated;
        if (user is not null) o["user"] = user;
        return Ok(o);
    }

    /// <summary>Finds the account named in the request. Error is set (404/400) when there is none.</summary>
    static (MonitorReply? Error, string Name, LocalAccountInfo? Info) FindUser(Scope sc, JsonObject top)
    {
        var name = (Str(top, "name") ?? "").Trim();
        if (name.Length == 0) return (Fail("Type the user name."), name, null);
        if (LocalAccounts.CheckName(name, false) is not null) return (NoSuchUser(name), name, null);
        var got = sc.Run(() => LocalAccounts.GetUser(sc.Server, name));
        if (got.Rc == LocalAccounts.NERR_UserNotFound) return (NoSuchUser(name), name, null);
        if (got.Rc != 0 || got.Info is null) return (Fail(LocalAccounts.Explain(got.Rc, name), 500), name, null);
        return (null, name, got.Info);
    }

    static MonitorReply NoSuchUser(string name) => Fail("There is no Windows user called " + Shown(name) + ".", 404);

    static string Shown(string name) => name.Length > 30 ? name.Substring(0, 30) : name;

    /// <summary>A sentence when this account must not be changed that way (nobody may be locked out), else null.</summary>
    static string? Guard(Scope sc, LocalAccountInfo u, string what)
    {
        var admins = LocalAccounts.GroupMembers(LocalAccounts.AdministratorsSid);
        if (admins is null) return "Windows could not say who the administrators are, so nothing was changed.";
        var account = sc.Prefix + "\\" + u.Name;
        if (u.UserId == 500) return "The built-in Administrator account cannot be " + what + " here, so nobody gets locked out.";
        if (admins.Contains(account)) return "Administrators cannot be " + what + " here, so nobody gets locked out.";
        if (IsSignedIn(SignedIn(), account, u.Name)) return u.Name + " is signed in now and cannot be " + what + " here. Sign them out first.";
        if (IsServiceAccount(account)) return "The account SI Remote runs as cannot be " + what + " here.";
        return null;
    }

    static bool IsServiceAccount(string account)
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return string.Equals(id.Name, account, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception) { return false; }
    }

    MonitorReply Create(JsonObject top, Scope sc, Caller who)
    {
        var name = (Str(top, "name") ?? "").Trim();
        var bad = LocalAccounts.CheckName(name, true);
        if (bad is not null) return Fail(bad);
        var fullName = (Str(top, "fullName") ?? "").Trim();
        var comment = (Str(top, "comment") ?? "").Trim();
        bad = TextProblem(fullName, 100, "The full name") ?? TextProblem(comment, 200, "The comment");
        if (bad is not null) return Fail(bad);
        var rdp = Flag(top, "rdp") ?? true;
        var neverExpires = Flag(top, "neverExpires") ?? false;
        var mustChange = Flag(top, "mustChange") ?? false;
        var cannotChange = Flag(top, "cannotChange") ?? false;
        if (neverExpires && mustChange) return Fail("Choose either \"Password never expires\" or \"Must change password at next sign-in\", not both.");
        if (cannotChange && mustChange) return Fail("Choose either \"Cannot change password\" or \"Must change password at next sign-in\", not both, or the user could not sign in.");

        var existing = sc.Run(() => LocalAccounts.GetUser(sc.Server, name));
        if (existing.Rc == 0) return Fail("A Windows user called " + Shown(name) + " already exists.", 409);
        if (existing.Rc != LocalAccounts.NERR_UserNotFound) return Fail(LocalAccounts.Explain(existing.Rc, name), 500);

        var rules = PolicyFor(sc);
        var minLen = rules is null ? -1 : rules.MinLength;
        bool? complex = sc.Domain ? null : ComplexityQuick();
        string password;
        string? generated = null;
        if (Flag(top, "generate") == true)
        {
            password = LocalAccounts.GeneratePassword(Math.Max(minLen, 0), name);
            generated = password;
        }
        else
        {
            var typed = Str(top, "password");
            if (string.IsNullOrEmpty(typed)) return Fail("Type a password, or choose Generate.");
            if (typed.Length > MaxPasswordLength) return Fail("The password can have at most 127 characters.");
            var broken = PasswordPolicy.Problem(typed, name, null, Math.Max(minLen, 0), complex);
            if (broken is not null) return Fail(broken);
            password = typed;
        }

        var flags = LocalAccounts.UF_SCRIPT | LocalAccounts.UF_NORMAL_ACCOUNT | (neverExpires ? LocalAccounts.UF_DONT_EXPIRE_PASSWD : 0);
        var badField = 0;
        UserGuard.Approve(name);   // 4.9: made through SI Remote, so the guard for users made outside it leaves this one alone
        var rc = sc.Run(() => LocalAccounts.AddUser(sc.Server, name, password, comment, flags, out badField));
        if (rc != 0)
        {
            var exists = rc == LocalAccounts.NERR_UserExists || rc == 1316 || rc == 1379 || rc == 2223;
            return Fail(LocalAccounts.ExplainAdd(rc, badField, name, minLen, complex == true), exists ? 409 : rc == 5 ? 403 : 400);
        }

        var member = sc.Prefix + "\\" + name;
        var note = "";
        string? warning = null;
        try
        {
            if (fullName.Length > 0)
            {
                var named = sc.Run(() => LocalAccounts.SetFullName(sc.Server, name, fullName));
                if (named != 0) note += " The full name could not be saved; use Edit to add it.";
            }
            if (mustChange)
            {
                var must = sc.Run(() => LocalAccounts.SetMustChange(sc.Server, name, true));
                if (must != 0)
                {
                    Rollback(sc, name);
                    return Fail("The user was not created because Windows would not ask for a new password at the first sign-in. " + LocalAccounts.Explain(must, name), 400);
                }
            }
            if (rdp)
            {
                var group = LocalAccounts.GroupName(LocalAccounts.RemoteDesktopUsersSid);
                var joined = LocalAccounts.AddToRemoteDesktopUsers(member);
                if (joined != 0)
                {
                    Log.Write($"Windows user {name} was created but could not be added to the Remote Desktop group (Windows answered {joined})");
                    warning = name + " was created, but could not be added to the group \"" + group + "\", so " + name + " cannot sign in with Remote Desktop yet. " +
                        LocalAccounts.ExplainGroup(joined, group) + " Use Edit and switch on Allow Remote Desktop, or add the user to that group in Computer Management.";
                }
            }
            if (cannotChange)
            {
                var again = sc.Run(() => LocalAccounts.SetFlags(sc.Server, name, flags | LocalAccounts.UF_PASSWD_CANT_CHANGE));
                var check = sc.Run(() => LocalAccounts.GetUser(sc.Server, name));
                if (again != 0 || check.Info is null || (check.Info.Flags & LocalAccounts.UF_PASSWD_CANT_CHANGE) == 0)
                    note += " Windows did not accept \"cannot change password\"; open the user in Computer Management and tick \"User cannot change password\".";
            }
        }
        catch (Exception e)
        {
            Log.Write($"creating the Windows user {name} failed after the account was made: {e.Message}");
            Rollback(sc, name);
            return Fail("The user could not be set up, so nothing was created. Try again.", 500);
        }
        Log.Write($"Windows user {name} was created by {who.Name}");
        return Done(name + " was created." + note + (warning is null ? "" : " " + warning), generated, UserNow(sc, name), warning);
    }

    static void Rollback(Scope sc, string name)
    {
        try
        {
            var rc = sc.Run(() => LocalAccounts.DeleteUser(sc.Server, name));
            if (rc != 0) Log.Write($"the new Windows user {name} could not be removed again (Windows answered {rc})");
        }
        catch (Exception e) { Log.Write($"the new Windows user {name} could not be removed again: {e.Message}"); }
    }

    MonitorReply Update(JsonObject top, Scope sc, Caller who)
    {
        var found = FindUser(sc, top);
        if (found.Error is not null || found.Info is null) return found.Error ?? Fail("There is no such Windows user.", 404);
        var name = found.Name;
        var u = found.Info;

        var fullName = Str(top, "fullName")?.Trim();
        var comment = Str(top, "comment")?.Trim();
        var bad = TextProblem(fullName ?? "", 100, "The full name") ?? TextProblem(comment ?? "", 200, "The comment");
        if (bad is not null) return Fail(bad);
        var rdp = Flag(top, "rdp");
        var neverExpires = Flag(top, "neverExpires");
        var mustChange = Flag(top, "mustChange");
        var cannotChange = Flag(top, "cannotChange");
        if (fullName is null && comment is null && rdp is null && neverExpires is null && mustChange is null && cannotChange is null)
            return Fail("There is nothing to change.");
        if (neverExpires == true && mustChange == true)
            return Fail("Choose either \"Password never expires\" or \"Must change password at next sign-in\", not both.");
        if (mustChange == true && (neverExpires ?? (u.Flags & LocalAccounts.UF_DONT_EXPIRE_PASSWD) != 0))
            return Fail("This user's password never expires. Switch that off first, or leave \"Must change password at next sign-in\" unticked.");
        if (mustChange == true && (cannotChange ?? (u.Flags & LocalAccounts.UF_PASSWD_CANT_CHANGE) != 0))
            return Fail("This user cannot change the password. Switch that off first, or leave \"Must change password at next sign-in\" unticked.");
        if (mustChange == true)
        {
            var refusal = Guard(sc, u, "made to change the password at the next sign-in");
            if (refusal is not null) return Fail(refusal);
        }

        var step = 0;
        if (fullName is not null) step = sc.Run(() => LocalAccounts.SetFullName(sc.Server, name, fullName));
        if (step == 0 && comment is not null) step = sc.Run(() => LocalAccounts.SetComment(sc.Server, name, comment));
        var flags = u.Flags;
        if (neverExpires.HasValue) flags = neverExpires.Value ? flags | LocalAccounts.UF_DONT_EXPIRE_PASSWD : flags & ~LocalAccounts.UF_DONT_EXPIRE_PASSWD;
        if (cannotChange.HasValue) flags = cannotChange.Value ? flags | LocalAccounts.UF_PASSWD_CANT_CHANGE : flags & ~LocalAccounts.UF_PASSWD_CANT_CHANGE;
        var note = "";
        if (step == 0 && flags != u.Flags)
        {
            step = sc.Run(() => LocalAccounts.SetFlags(sc.Server, name, flags));
            if (step == 0 && cannotChange.HasValue)
            {
                var check = sc.Run(() => LocalAccounts.GetUser(sc.Server, name));
                var now = check.Info is not null && (check.Info.Flags & LocalAccounts.UF_PASSWD_CANT_CHANGE) != 0;
                if (check.Info is null || now != cannotChange.Value)
                    note = " Windows did not accept \"cannot change password\"; set that in Computer Management.";
            }
        }
        if (step == 0 && mustChange.HasValue) step = sc.Run(() => LocalAccounts.SetMustChange(sc.Server, name, mustChange.Value));
        if (step == 0 && rdp.HasValue)
        {
            var member = sc.Prefix + "\\" + name;
            step = rdp.Value ? LocalAccounts.AddToRemoteDesktopUsers(member) : LocalAccounts.RemoveFromRemoteDesktopUsers(member);
        }
        if (step != 0) return Fail("Not everything could be changed. " + LocalAccounts.Explain(step, name), 400);
        Log.Write($"Windows user {name} was changed by {who.Name}");
        return Done(name + " was updated." + note, null, UserNow(sc, name));
    }

    MonitorReply Reset(JsonObject top, Scope sc, Caller who)
    {
        var found = FindUser(sc, top);
        if (found.Error is not null || found.Info is null) return found.Error ?? Fail("There is no such Windows user.", 404);
        var name = found.Name;
        var u = found.Info;
        var refusal = Guard(sc, u, "given a new password");
        if (refusal is not null) return Fail(refusal);
        var mustChange = Flag(top, "mustChange");
        if (mustChange == true && (u.Flags & LocalAccounts.UF_DONT_EXPIRE_PASSWD) != 0)
            return Fail("This user's password never expires. Switch that off first, or leave \"Must change password at next sign-in\" unticked.");
        if (mustChange == true && (u.Flags & LocalAccounts.UF_PASSWD_CANT_CHANGE) != 0)
            return Fail("This user cannot change the password. Switch that off first, or leave \"Must change password at next sign-in\" unticked.");

        var rules = PolicyFor(sc);
        var minLen = rules is null ? -1 : rules.MinLength;
        bool? complex = sc.Domain ? null : ComplexityQuick();
        string password;
        string? generated = null;
        if (Flag(top, "generate") == true)
        {
            password = LocalAccounts.GeneratePassword(Math.Max(minLen, 0), name);
            generated = password;
        }
        else
        {
            var typed = Str(top, "password");
            if (string.IsNullOrEmpty(typed)) return Fail("Type a password, or choose Generate.");
            if (typed.Length > MaxPasswordLength) return Fail("The password can have at most 127 characters.");
            var broken = PasswordPolicy.Problem(typed, name, u.FullName, Math.Max(minLen, 0), complex);
            if (broken is not null) return Fail(broken);
            password = typed;
        }

        var rc = sc.Run(() => LocalAccounts.SetPassword(sc.Server, name, password));
        if (rc != 0) return Fail(LocalAccounts.Explain(rc, name, minLen, complex == true), rc == 5 ? 403 : 400);
        if ((u.Flags & LocalAccounts.UF_LOCKOUT) != 0)
        {
            var unlock = sc.Run(() => LocalAccounts.SetFlags(sc.Server, name, u.Flags & ~LocalAccounts.UF_LOCKOUT));
            if (unlock != 0) Log.Write($"the lock on Windows user {name} could not be cleared (Windows answered {unlock})");
        }
        if (mustChange == true)
        {
            var must = sc.Run(() => LocalAccounts.SetMustChange(sc.Server, name, true));
            if (must != 0) return Fail("The new password was set, but \"must change at next sign-in\" was not. " + LocalAccounts.Explain(must, name), 400);
        }
        Log.Write($"a new password was set for Windows user {name} by {who.Name}");
        return Done("A new password was set for " + name + ".", generated, UserNow(sc, name));
    }

    MonitorReply SetState(JsonObject top, Scope sc, Caller who, string action)
    {
        var found = FindUser(sc, top);
        if (found.Error is not null || found.Info is null) return found.Error ?? Fail("There is no such Windows user.", 404);
        var name = found.Name;
        var u = found.Info;
        var flags = u.Flags;
        string done;
        if (action == "disable")
        {
            var refusal = Guard(sc, u, "disabled");
            if (refusal is not null) return Fail(refusal);
            flags |= LocalAccounts.UF_ACCOUNTDISABLE;
            done = name + " was disabled.";
        }
        else if (action == "enable")
        {
            UserGuard.Approve(name);   // 4.9: enabling a user here approves it (also one made outside SI Remote)
            flags &= ~LocalAccounts.UF_ACCOUNTDISABLE;
            done = name + " was enabled.";
        }
        else
        {
            flags &= ~LocalAccounts.UF_LOCKOUT;
            done = (u.Flags & LocalAccounts.UF_LOCKOUT) != 0 ? name + " was unlocked." : name + " was not locked.";
        }
        if (flags != u.Flags)
        {
            var rc = sc.Run(() => LocalAccounts.SetFlags(sc.Server, name, flags));
            if (rc != 0) return Fail(LocalAccounts.Explain(rc, name), 400);
        }
        Log.Write($"Windows user {name}: {action} by {who.Name}");
        return Done(done, null, UserNow(sc, name));
    }

    MonitorReply Delete(JsonObject top, Scope sc, Caller who)
    {
        var found = FindUser(sc, top);
        if (found.Error is not null || found.Info is null) return found.Error ?? Fail("There is no such Windows user.", 404);
        var name = found.Name;
        var u = found.Info;
        var refusal = Guard(sc, u, "deleted");
        if (refusal is not null) return Fail(refusal);
        if (u.UserId < 1000) return Fail("This is one of Windows' own accounts and cannot be deleted.");
        var rc = sc.Run(() => LocalAccounts.DeleteUser(sc.Server, name));
        if (rc != 0) return Fail(LocalAccounts.Explain(rc, name), 400);
        if (sc.Domain) LocalAccounts.RemoveFromRemoteDesktopUsers(sc.Prefix + "\\" + name);
        Log.Write($"Windows user {name} was deleted by {who.Name}");
        return Done(name + " was deleted. Their profile folder and files on this server were not deleted.");
    }

    MonitorReply SaveDomainLogin(JsonObject top, Caller who)
    {
        if (DomainLogin.Detect().Mode != "member") return Fail(NotAvailable);
        var account = (Str(top, "account") ?? "").Trim();
        var bad = DomainLogin.CheckAccount(account);
        if (bad is not null) return Fail(bad);
        var password = Str(top, "password");
        if (string.IsNullOrEmpty(password)) return Fail("Type the password of the domain login.");
        if (password.Length > MaxPasswordLength) return Fail("The password can have at most 127 characters.");
        var problem = DomainLogin.Save(account, password);
        if (problem is not null) return Fail(problem);
        Log.Write($"the domain login {account} was saved by {who.Name}");
        return Done("The domain login was saved.");
    }

    MonitorReply ClearDomainLogin(Caller who)
    {
        DomainLogin.Clear();
        Log.Write($"the domain login was removed by {who.Name}");
        return Done("The domain login was removed.");
    }

    // ───────── GET / POST /api/passpolicy ─────────

    MonitorReply PolicyGet(Caller who)
    {
        var built = BuildPolicy(who);
        if (built.Json is null) return Fail(built.Problem ?? "The password rules could not be read.", 500);
        return Ok(built.Json);
    }

    static (JsonObject? Json, string? Problem) BuildPolicy(Caller who)
    {
        var read = PasswordPolicy.Read();
        if (read.Rc != 0)
        {
            Log.Write($"the password rules could not be read (Windows answered {read.Rc})");
            return (null, "The password rules could not be read. " + LocalAccounts.Explain(read.Rc));
        }
        var v = read.Values;
        var source = DomainLogin.Detect().Mode == "controller" ? "domain" : "local";
        var prompt = PasswordPolicy.RdpPrompt();
        var rdp = new JsonObject();
        rdp["alwaysPrompt"] = prompt.AlwaysPrompt;
        rdp["forcedBy"] = prompt.ForcedBy;

        var o = new JsonObject();
        o["source"] = source;
        o["editable"] = MayChange(who) && source == "local";
        o["minLength"] = v.MinLength;
        o["maxAgeDays"] = v.MaxAgeDays;
        o["minAgeDays"] = v.MinAgeDays;
        o["history"] = v.History;
        o["lockoutAttempts"] = v.LockoutAttempts;
        o["lockoutMinutes"] = v.LockoutMinutes;
        o["resetCounterMinutes"] = v.ResetCounterMinutes;
        var complexity = PasswordPolicy.Complexity();
        if (complexity.HasValue) o["complexity"] = complexity.Value;
        else o["complexity"] = null;
        o["rdpPrompt"] = rdp;
        return (o, null);
    }

    MonitorReply PolicySet(string body, Caller who)
    {
        if (!MayChange(who)) return Fail(SuperOnly, 403);
        if (DomainLogin.Detect().Mode == "controller") return Fail("This server takes its password rules from the domain. Change them in Group Policy.");
        var top = ParseBody(body);
        if (top is null) return Fail("The request could not be read.");

        var change = new PasswordPolicyChange();
        if (!ReadInt(top, "minLength", 0, 20, out change.MinLength)) return Fail("The shortest password length must be between 0 and 20 characters.");
        if (!ReadInt(top, "maxAgeDays", 0, 999, out change.MaxAgeDays)) return Fail("The longest password age must be between 0 and 999 days (0 means never).");
        if (!ReadInt(top, "minAgeDays", 0, 998, out change.MinAgeDays)) return Fail("The shortest password age must be between 0 and 998 days.");
        if (!ReadInt(top, "history", 0, 24, out change.History)) return Fail("The number of remembered passwords must be between 0 and 24.");
        if (!ReadInt(top, "lockoutAttempts", 0, 999, out change.LockoutAttempts)) return Fail("The number of wrong attempts before a lock must be between 0 and 999 (0 means never lock).");
        if (!ReadInt(top, "lockoutMinutes", 1, 99999, out change.LockoutMinutes)) return Fail("The lock time must be between 1 and 99999 minutes.");
        if (!ReadInt(top, "resetCounterMinutes", 1, 99999, out change.ResetCounterMinutes)) return Fail("The counter reset time must be between 1 and 99999 minutes.");

        bool? complexity = null;
        if (top["complexity"] is not null)
        {
            if (top["complexity"] is JsonValue cv && cv.TryGetValue<bool>(out var cb)) complexity = cb;
            else return Fail("Password complexity must be on or off.");
        }
        var clearPrompt = false;
        if (top["rdpPrompt"] is not null)
        {
            if (top["rdpPrompt"] is JsonObject rp && rp["alwaysPrompt"] is JsonValue av && av.TryGetValue<bool>(out var ab) && !ab) clearPrompt = true;
            else return Fail("Only switching off \"always ask for a password\" is possible here.");
        }

        var current = PasswordPolicy.Read();
        if (current.Rc != 0) return Fail("The password rules could not be read. " + LocalAccounts.Explain(current.Rc), 500);
        var now = current.Values;
        if (change.MinAgeDays.HasValue || change.MaxAgeDays.HasValue)
        {
            var max = change.MaxAgeDays ?? now.MaxAgeDays;
            var min = change.MinAgeDays ?? now.MinAgeDays;
            if (max > 0 && min > max) return Fail("The shortest password age cannot be longer than the longest password age.");
        }
        if (change.ResetCounterMinutes.HasValue || change.LockoutMinutes.HasValue)
        {
            var lockFor = change.LockoutMinutes ?? now.LockoutMinutes;
            var reset = change.ResetCounterMinutes ?? now.ResetCounterMinutes;
            if (reset > lockFor) return Fail("The counter reset time cannot be longer than the lock time.");
        }

        var rc = PasswordPolicy.Apply(change);
        if (rc == 87) return Fail("Windows did not accept these values. Check that the shortest password age is shorter than the longest one.");
        if (rc != 0) return Fail(LocalAccounts.Explain(rc), 400);
        if (complexity.HasValue)
        {
            var problem = PasswordPolicy.SetComplexity(complexity.Value);
            if (problem is not null) return Fail(problem, 500);
        }
        if (clearPrompt)
        {
            var problem = PasswordPolicy.ClearRdpPrompt();
            if (problem is not null) return Fail(problem, 500);
        }
        Log.Write($"the password rules were changed by {who.Name}");
        return PolicyGet(who);
    }

    // ───────── small helpers ─────────

    static JsonObject? ParseBody(string body)
    {
        try { return body.Length is > 0 and <= 64_000 ? JsonNode.Parse(body) as JsonObject : null; }
        catch (Exception) { return null; }
    }

    static string? Str(JsonObject o, string key) =>
        o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    static bool? Flag(JsonObject o, string key) =>
        o[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? (bool?)b : null;

    /// <summary>False when the key is present with a value that is not a whole number in range. A missing key leaves <paramref name="value"/> null.</summary>
    static bool ReadInt(JsonObject o, string key, int min, int max, out int? value)
    {
        value = null;
        var node = o[key];
        if (node is null) return true;
        if (node is JsonValue v && v.TryGetValue<int>(out var i) && i >= min && i <= max)
        {
            value = i;
            return true;
        }
        return false;
    }

    static string? TextProblem(string text, int max, string label)
    {
        if (text.Length > max) return label + " can have at most " + max + " characters.";
        foreach (var c in text)
        {
            if (c < ' ') return label + " cannot contain control characters.";
        }
        return null;
    }
}
