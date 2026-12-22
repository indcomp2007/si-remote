namespace SIRemote.Monitor;

/// <summary>
/// 4.9: a Windows user made outside SI Remote is disabled at once and the admins are told; enabling it on the Windows users page approves it.
/// The approved names are kept in <c>harden\users-ok.json</c>; the first run approves every account that is there already. Not on a domain
/// controller (its list is the domain's). Monitor only; never throws.
/// </summary>
internal static class UserGuard
{
    const string FileName = "users-ok.json";
    static readonly object Gate = new();

    sealed class OkFile { public List<string> Names { get; set; } = new(); }

    // ───────── 4.10: Administrators ─────────
    const string AdminsFile = "admins-ok.json";

    /// <summary>4.10: the members of Administrators SI Remote accepts ("DOMAIN\name", as Windows lists them), and the ones it took out, waiting for approval.</summary>
    internal sealed class AdminsOk
    {
        public List<string> Members { get; set; } = new();
        public List<AdminPending> Pending { get; set; } = new();
    }
    internal sealed class AdminPending { public string Member { get; set; } = ""; public string At { get; set; } = ""; public bool Failed { get; set; } }

    /// <summary>The name is approved: never disabled by this guard.</summary>
    public static void Approve(string name)
    {
        try
        {
            lock (Gate)
            {
                var f = HardenStore.ReadJson<OkFile>(FileName) ?? new OkFile();
                if (f.Names.Contains(name, StringComparer.OrdinalIgnoreCase)) return;
                f.Names.Add(name);
                HardenStore.WriteJson(FileName, f);
            }
        }
        catch (Exception e) { Log.Write($"new users: {name} could not be approved ({e.GetType().Name})"); }
        finally { Unhold(name); }
    }

    // ───────── 4.17: the users this guard disabled, waiting for approval (Windows users page, the Find box, the sign-in check) ─────────
    const string HeldFile = "users-held.json";
    internal sealed class HeldUser { public string Name { get; set; } = ""; public string At { get; set; } = ""; }
    sealed class HeldList { public List<HeldUser> Items { get; set; } = new(); }

    public static List<HeldUser> Held()
    {
        try { lock (Gate) return (HardenStore.ReadJson<HeldList>(HeldFile)?.Items ?? new()).ToList(); }
        catch (Exception) { return new(); }
    }

    public static bool IsHeld(string name) => Held().Any(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    static void Hold(string name)
    {
        try
        {
            lock (Gate)
            {
                var f = HardenStore.ReadJson<HeldList>(HeldFile) ?? new HeldList();
                f.Items.RemoveAll(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                f.Items.Add(new HeldUser { Name = name, At = HardenStore.Now() });
                if (f.Items.Count > 200) f.Items.RemoveRange(0, f.Items.Count - 200);
                HardenStore.WriteJson(HeldFile, f);
            }
        }
        catch (Exception) { /* only a list for the page */ }
    }

    static void Unhold(string name)
    {
        try
        {
            lock (Gate)
            {
                var f = HardenStore.ReadJson<HeldList>(HeldFile);
                if (f is null || f.Items.RemoveAll(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) == 0) return;
                HardenStore.WriteJson(HeldFile, f);
            }
        }
        catch (Exception) { /* only a list for the page */ }
    }

    /// <summary>
    /// 4.10: every 30 seconds (BruteGuard's loop): a member added to the local Administrators group outside SI Remote is taken out of it at once and the
    /// admins are e-mailed immediately (alert "admin-group"); it stays out until a super-admin approves it on the Windows users page (Approve as
    /// administrator), which puts it back. The first run accepts every member there already. Not on a domain controller (its groups are the domain's).
    /// The account SI Remote runs as and the built-in Administrator are never taken out.
    /// </summary>
    public static void CheckAdmins(MonitorContext ctx)
    {
        try
        {
            if (DomainInfo.Get().Controller) return;
            var members = LocalAccounts.GroupMembers(LocalAccounts.AdministratorsSid);
            if (members is null) return;   // Windows could not say: never guess
            List<string> fresh;
            lock (Gate)
            {
                var f = HardenStore.ReadJson<AdminsOk>(AdminsFile);
                if (f is null)
                {
                    HardenStore.WriteJson(AdminsFile, new AdminsOk { Members = members.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList() });
                    Log.Write($"administrators: the {members.Count} members of Administrators now are accepted; members added outside SI Remote from now on are taken out");
                    return;
                }
                f.Members ??= new(); f.Pending ??= new();
                fresh = members.Where(m => !f.Members.Contains(m, StringComparer.OrdinalIgnoreCase) && !Protected(m)).ToList();
            }
            foreach (var m in fresh)
            {
                var rc = LocalAccounts.RemoveFromAdministrators(m);
                lock (Gate)
                {
                    var f = HardenStore.ReadJson<AdminsOk>(AdminsFile) ?? new AdminsOk();
                    f.Pending ??= new();
                    f.Pending.RemoveAll(x => string.Equals(x.Member, m, StringComparison.OrdinalIgnoreCase));
                    f.Pending.Add(new AdminPending { Member = m, At = DateTimeOffset.Now.ToString("o"), Failed = rc != 0 });
                    if (f.Pending.Count > 200) f.Pending.RemoveRange(0, f.Pending.Count - 200);
                    HardenStore.WriteJson(AdminsFile, f);
                }
                ctx.Alerts.Raise("admin-group", rc == 0
                    ? $"\"{m}\" was added to the Administrators group outside SI Remote, so it was taken out again. If this is right, approve it on the Windows users page (Approve as administrator)."
                    : $"\"{m}\" was added to the Administrators group outside SI Remote and could NOT be taken out ({LocalAccounts.ExplainGroup(rc, "Administrators")}). Check this server now.", TimeSpan.FromMinutes(10));
                ctx.Enforcer.Event("SI Remote", "Administrators", rc == 0 ? "Removed" : "Not removed", $"{m} was added to Administrators outside SI Remote{(rc == 0 ? " and was taken out again" : $"; it could not be taken out ({rc})")}.");
                Log.Write($"administrators: {m} added outside SI Remote: {(rc == 0 ? "taken out" : "could not be taken out (" + rc + ")")}");
            }
        }
        catch (Exception e) { Log.Write($"administrators: {e.GetType().Name}: {e.Message}"); }
    }

    /// <summary>The account this service runs as, and any built-in Administrator account (RID 500), are never taken out.</summary>
    static bool Protected(string member)
    {
        try
        {
            using var me = System.Security.Principal.WindowsIdentity.GetCurrent();
            if (string.Equals(me.Name, member, StringComparison.OrdinalIgnoreCase)) return true;
            var sid = new System.Security.Principal.NTAccount(member).Translate(typeof(System.Security.Principal.SecurityIdentifier)) as System.Security.Principal.SecurityIdentifier;
            if (sid is not null && (sid.Value.EndsWith("-500", StringComparison.Ordinal) || sid.IsWellKnown(System.Security.Principal.WellKnownSidType.LocalSystemSid))) return true;
        }
        catch (Exception) { /* not resolvable: treated like any member */ }
        return false;
    }

    /// <summary>4.10: the members SI Remote took out of Administrators, waiting for approval (Windows users page).</summary>
    public static List<AdminPending> PendingAdmins()
    {
        try { lock (Gate) return (HardenStore.ReadJson<AdminsOk>(AdminsFile)?.Pending ?? new()).ToList(); }
        catch (Exception) { return new(); }
    }

    /// <summary>
    /// 4.10: a super-admin approved this member on the Windows users page: it is accepted, put back into Administrators and taken off the waiting list.
    /// <paramref name="restore"/> false = only forget it (it stays out of the group). Returns null, or a sentence when it failed.
    /// </summary>
    public static string? ApproveAdmin(string member, bool restore)
    {
        lock (Gate)
        {
            var f = HardenStore.ReadJson<AdminsOk>(AdminsFile) ?? new AdminsOk();
            f.Members ??= new(); f.Pending ??= new();
            var waiting = f.Pending.FirstOrDefault(x => string.Equals(x.Member, member, StringComparison.OrdinalIgnoreCase));
            if (waiting is null) return "That account is not waiting for approval.";
            if (restore)
            {
                if (!f.Members.Contains(waiting.Member, StringComparer.OrdinalIgnoreCase)) f.Members.Add(waiting.Member);
                HardenStore.WriteJson(AdminsFile, f);   // accepted first, so the next check does not take it out again
                var rc = LocalAccounts.AddToAdministrators(waiting.Member);
                if (rc != 0) return $"It could not be put back into Administrators ({LocalAccounts.ExplainGroup(rc, "Administrators")}).";
            }
            f.Pending.Remove(waiting);
            HardenStore.WriteJson(AdminsFile, f);
            return null;
        }
    }

    /// <summary>Every 30 seconds (BruteGuard's loop): disables each enabled local user that is not approved, with an alert.</summary>
    public static void Check(MonitorContext ctx)
    {
        try
        {
            if (DomainInfo.Get().Controller) return;
            var (rc, users, _) = LocalAccounts.ListUsers(null, 5000);
            if (rc != 0) return;
            List<LocalAccountInfo> fresh;
            lock (Gate)
            {
                var f = HardenStore.ReadJson<OkFile>(FileName);
                if (f is null)
                {
                    HardenStore.WriteJson(FileName, new OkFile { Names = users.Select(u => u.Name).ToList() });
                    Log.Write($"new users: the {users.Count} Windows users there now are approved; users made outside SI Remote from now on are disabled");
                    return;
                }
                fresh = users.Where(u => (u.Flags & LocalAccounts.UF_ACCOUNTDISABLE) == 0 && !f.Names.Contains(u.Name, StringComparer.OrdinalIgnoreCase)).ToList();
            }
            foreach (var u in fresh)
            {
                var set = LocalAccounts.SetFlags(null, u.Name, u.Flags | LocalAccounts.UF_ACCOUNTDISABLE);
                if (set == 0) Hold(u.Name);   // 4.17
                ctx.Alerts.Raise("new-user", set == 0
                    ? $"Windows user \"{u.Name}\" was created or enabled outside SI Remote (for example in Computer Management on the server), so SI Remote disabled it. If it is yours, approve it: SI Remote → this server → Windows users → \"Waiting for approval\" → Approve and enable."
                    : $"Windows user \"{u.Name}\" was created or enabled outside SI Remote and could not be disabled ({LocalAccounts.Explain(set, u.Name)}). Check this server now.");
                Log.Write($"new users: {u.Name} made outside SI Remote: {(set == 0 ? "disabled" : "could not be disabled (" + set + ")")}");
            }
        }
        catch (Exception e) { Log.Write($"new users: {e.GetType().Name}: {e.Message}"); }
    }
}
