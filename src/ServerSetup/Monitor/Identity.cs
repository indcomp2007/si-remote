using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace SIRemote.Monitor;

/// <summary>A Windows account found by its name: "DOMAIN\name", its SID, the short name sessions report, and its kind (user, group, computer, other, unknown).</summary>
internal sealed record ResolvedAccount(string Account, string Sid, string ShortName, string Kind);

/// <summary>A person who is a member of the local group Remote Desktop Users. <see cref="Account"/> is "DOMAIN\name".</summary>
internal sealed record GroupMember(string Account, string ShortName);

/// <summary>An account of this server itself (not of the domain).</summary>
internal sealed record LocalUser(string Name, bool Admin);

/// <summary>
/// Windows accounts: names to SIDs and back, whether an account is an administrator of this server, and who is in Remote Desktop Users.
/// These lookups can need a domain controller, so the answers are kept for a while and nobody waits long for one (see <see cref="SlowLookups{T}"/>).
/// </summary>
internal static class Identity
{
    const int MaxLength = 64;
    const int LG_INCLUDE_INDIRECT = 1, MAX_PREFERRED_LENGTH = -1, FILTER_NORMAL_ACCOUNT = 0x0002, UF_ACCOUNTDISABLE = 0x0002, USER_PRIV_ADMIN = 2;
    const int NERR_Success = 0, ERROR_MORE_DATA = 234, NERR_UserNotFound = 2221, ERROR_INSUFFICIENT_BUFFER = 122;
    const int SidTypeUser = 1, SidTypeGroup = 2, SidTypeAlias = 4, SidTypeWellKnownGroup = 5, SidTypeComputer = 9;
    const string AdministratorsSid = "S-1-5-32-544", RemoteDesktopUsersSid = "S-1-5-32-555";

    static readonly string[] BuiltIn = { "Administrator", "Guest", "DefaultAccount", "WDAGUtilityAccount" };
    static readonly SemaphoreSlim Gate = new(4, 4);   // at most four lookups at a time, so a slow domain controller cannot tie up the monitor
    static readonly SlowLookups<ResolvedAccount> Names =
        new("account", LookupName, TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(1), Gate);
    static readonly SlowLookups<string> Admins =
        new("administrator check", LookupAdmin, TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(30), Gate);
    static readonly SlowLookups<List<GroupMember>> Rdu =
        new("Remote Desktop Users", _ => (true, ReadRemoteDesktopUsers()), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(1), Gate);
    static string? administratorsName;

    // ───────── contract (CONTRACT-1.6-windows.md §3) ─────────

    /// <summary>"priya", "DOM\priya" or "priya@dom.local" → account "DOM\priya", its SID and the short name "priya". False when it is not a person's account here or in the domain.</summary>
    public static bool TryResolve(string text, out string account, out string sid, out string shortName)
    {
        account = "";
        sid = "";
        shortName = "";
        var found = Resolve(text, TimeSpan.FromSeconds(3), out _);
        if (found is null) return false;
        account = found.Account;
        sid = found.Sid;
        shortName = found.ShortName;
        return true;
    }

    /// <summary>The SID of DOMAIN\user (or of user alone when <paramref name="domain"/> is empty). Null when unknown.</summary>
    public static string? SidOf(string domain, string user)
    {
        var key = Key(domain, user);
        if (key is null) return null;
        var (known, found) = Names.Get(key, TimeSpan.FromSeconds(2), join: false);
        return known && found is not null ? found.Sid : null;
    }

    /// <summary>
    /// The SID of DOMAIN\user without waiting: (true, sid) when it is known, (true, null) when there is no such account, (false, null) while no
    /// answer has come yet (a lookup runs in the background). The workspace host uses this so that "not answered yet" is never mistaken for "no such person".
    /// </summary>
    internal static (bool Known, string? Sid) SidIfKnown(string domain, string user)
    {
        var key = Key(domain, user);
        if (key is null) return (true, null);                  // not a possible account name: there is no such account
        var (known, found) = Names.Get(key, TimeSpan.Zero, join: false);
        return known ? (true, found?.Sid) : (false, null);
    }

    /// <summary>Member (directly or through groups) of this server's Administrators group. Unknown ⇒ true, so nobody is ever locked out by mistake.</summary>
    public static bool IsAdministrator(string domain, string user) => AdminState(domain, user, TimeSpan.FromSeconds(2)) != false;

    /// <summary>"DOM\priya" → "priya", "priya@dom.local" → "priya".</summary>
    public static string ShortName(string anyForm)
    {
        var t = (anyForm ?? "").Trim();
        var slash = t.LastIndexOf('\\');
        if (slash >= 0) t = t[(slash + 1)..];
        var at = t.IndexOf('@');
        if (at > 0) t = t[..at];
        return t.Trim();
    }

    // ───────── for AccountsApi and LiveExtras ─────────

    /// <summary>True when the text can be an account name: letters, digits, space and . _ - $ @ \ only, at most 64 characters, one "\" or one "@".</summary>
    internal static bool LooksValid(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var t = text.Trim();
        if (t.Length > MaxLength) return false;
        foreach (var c in t)
            if (!char.IsLetterOrDigit(c) && c is not (' ' or '.' or '_' or '-' or '$' or '@' or '\\')) return false;
        var slash = t.IndexOf('\\');
        var at = t.IndexOf('@');
        if (slash >= 0 && (at >= 0 || slash != t.LastIndexOf('\\') || slash == 0 || slash == t.Length - 1)) return false;
        if (at >= 0 && (at != t.LastIndexOf('@') || at == 0 || at == t.Length - 1)) return false;
        return true;
    }

    /// <summary>Accounts Windows brings along that are never listed: Administrator, Guest, DefaultAccount, WDAGUtilityAccount and computer accounts (…$).</summary>
    internal static bool IsBuiltIn(string shortName) =>
        shortName.EndsWith('$') || BuiltIn.Contains(shortName, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Looks the account up (any kind). Null when there is no such account; <paramref name="unknown"/> is true when Windows could not tell in time
    /// (for example because the domain controller did not answer). Waits up to <paramref name="wait"/>.
    /// </summary>
    internal static ResolvedAccount? Find(string text, TimeSpan wait, out bool unknown)
    {
        unknown = false;
        var t = (text ?? "").Trim();
        if (!LooksValid(t)) return null;
        var (known, found) = Names.Get(t, wait, join: true);
        if (!known) { unknown = true; return null; }
        return found;
    }

    /// <summary>Like <see cref="Find"/>, but only a person's account counts (not a group or a computer).</summary>
    internal static ResolvedAccount? Resolve(string text, TimeSpan wait, out bool unknown)
    {
        var found = Find(text, wait, out unknown);
        return found is { Kind: "user" or "unknown" } ? found : null;
    }

    /// <summary>The person's account as found by an earlier lookup, without looking it up now.</summary>
    internal static ResolvedAccount? KnownAccount(string text)
    {
        var t = (text ?? "").Trim();
        if (!LooksValid(t)) return null;
        var (known, found) = Names.Peek(t);
        return known && found is { Kind: "user" or "unknown" } ? found : null;
    }

    /// <summary>True administrator, false not, null not known (yet). Waits up to <paramref name="wait"/> for a first answer, or for a running check when <paramref name="join"/> is true.</summary>
    internal static bool? AdminState(string domain, string user, TimeSpan wait, bool join = false)
    {
        var key = Key(domain, user);
        if (key is null) return null;
        var (known, value) = Admins.Get(key, wait, join);
        return !known || value is null ? null : value == "1";
    }

    /// <summary>The administrator answer if one is known; starts a check in the background when it is missing or old.</summary>
    internal static bool? AdminIfKnown(string domain, string user) => AdminState(domain, user, TimeSpan.Zero);

    /// <summary>The administrator answer if one is known. Never starts a check.</summary>
    internal static bool? AdminPeek(string domain, string user)
    {
        var key = Key(domain, user);
        if (key is null) return null;
        var (known, value) = Admins.Peek(key);
        return !known || value is null ? null : value == "1";
    }

    /// <summary>Starts administrator checks for up to <paramref name="max"/> people that need one and waits for them together, at most <paramref name="wait"/>.</summary>
    internal static void WarmAdmins(IEnumerable<(string Domain, string User)> people, int max, TimeSpan wait) =>
        Admins.Warm(people.Select(p => Key(p.Domain, p.User)).OfType<string>(), max, wait);

    /// <summary>Starts name lookups (for <see cref="SidOf"/>) for up to <paramref name="max"/> people that need one, without waiting.</summary>
    internal static void WarmNames(IEnumerable<(string Domain, string User)> people, int max) =>
        Names.Warm(people.Select(p => Key(p.Domain, p.User)).OfType<string>(), max, TimeSpan.Zero);

    /// <summary>The people in the local group Remote Desktop Users (groups inside it are not opened). Empty when it cannot be read.</summary>
    internal static List<GroupMember> RemoteDesktopUsers(TimeSpan wait)
    {
        var (known, list) = Rdu.Get("rdu", wait, join: true);
        return known && list is not null ? list : new List<GroupMember>();
    }

    /// <summary>Enabled accounts of this server's own account database. Do not call on a domain controller (that would list the whole domain).</summary>
    internal static List<LocalUser> LocalUsers(int max)
    {
        var result = new List<LocalUser>();
        var resume = 0;
        for (var round = 0; round < 20 && result.Count < max; round++)
        {
            var buf = IntPtr.Zero;
            var rc = NERR_Success;
            try
            {
                rc = NetUserEnum(null, 1, FILTER_NORMAL_ACCOUNT, out buf, MAX_PREFERRED_LENGTH, out var read, out _, ref resume);
                if (rc != NERR_Success && rc != ERROR_MORE_DATA)
                {
                    Log.Write($"accounts of this server could not be listed (Windows answered {rc})");
                    break;
                }
                var size = Marshal.SizeOf<UserInfo1>();
                for (var i = 0; i < read && buf != IntPtr.Zero && result.Count < max; i++)
                {
                    var u = Marshal.PtrToStructure<UserInfo1>(buf + i * size);
                    if ((u.Flags & UF_ACCOUNTDISABLE) != 0 || u.Name == IntPtr.Zero) continue;
                    var name = Marshal.PtrToStringUni(u.Name) ?? "";
                    if (name.Length > 0) result.Add(new LocalUser(name, u.Priv == USER_PRIV_ADMIN));
                }
            }
            finally
            {
                if (buf != IntPtr.Zero) NetApiBufferFree(buf);
            }
            if (rc != ERROR_MORE_DATA) break;
        }
        return result;
    }

    // ───────── the lookups themselves (run by SlowLookups, at most four at a time) ─────────

    static string? Key(string? domain, string? user)
    {
        var u = (user ?? "").Trim();
        var d = (domain ?? "").Trim();
        if (u.Length == 0) return null;
        if (u.Contains('\\') || u.Contains('@')) return LooksValid(u) ? u : null;   // the user part already says where the account is
        var key = d.Length > 0 ? d + "\\" + u : u;
        return LooksValid(key) ? key : null;
    }

    /// <summary>Name → SID → "DOMAIN\name" as Windows writes it. (true, null) when there is no such account; an exception when Windows could not tell.</summary>
    static (bool Ok, ResolvedAccount? Value) LookupName(string text)
    {
        SecurityIdentifier sid;
        try { sid = (SecurityIdentifier)new NTAccount(text).Translate(typeof(SecurityIdentifier)); }
        catch (IdentityNotMappedException) { return (true, null); }

        string account, kind;
        var found = LookupSid(sid);
        if (found is { } f && f.Name.Length > 0)
        {
            account = f.Domain.Length > 0 ? f.Domain + "\\" + f.Name : f.Name;
            kind = f.Use switch
            {
                SidTypeUser => "user",
                SidTypeGroup or SidTypeAlias or SidTypeWellKnownGroup => "group",
                SidTypeComputer => "computer",
                _ => "other",
            };
        }
        else
        {
            try { account = ((NTAccount)sid.Translate(typeof(NTAccount))).Value; }
            catch (Exception) { account = text; }
            kind = "unknown";
        }
        return (true, new ResolvedAccount(account, sid.Value, ShortName(account), kind));
    }

    /// <summary>"1" administrator, "0" not; (false, null) when it cannot be told (unknown account, no answer from the domain).</summary>
    static (bool Ok, string? Value) LookupAdmin(string key)
    {
        var slash = key.IndexOf('\\');
        var domain = slash > 0 ? key[..slash] : "";
        var user = slash > 0 ? key[(slash + 1)..] : key;
        if (domain.Length == 0)
        {
            // A bare name (or name@domain): find out which account Windows means, one of this server first, else one of the domain.
            var (ok, found) = LookupName(user);
            if (!ok || found is null) return (false, null);
            Names.Put(user, found);
            var s = found.Account.IndexOf('\\');
            if (s <= 0) return (false, null);
            domain = found.Account[..s];
            user = found.Account[(s + 1)..];
        }
        // Accounts of this server are asked for by name alone; the name of the computer is not a domain the call understands everywhere.
        var name = domain.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase) ? user : domain + "\\" + user;
        var groups = LocalGroupsOf(name);
        if (groups is null) return (false, null);
        var admins = AdministratorsGroupName();
        return (true, groups.Any(g => g.Equals(admins, StringComparison.OrdinalIgnoreCase)) ? "1" : "0");
    }

    /// <summary>The local groups the account belongs to, directly or through domain groups. Null when Windows does not know the account.</summary>
    static List<string>? LocalGroupsOf(string name)
    {
        var buf = IntPtr.Zero;
        try
        {
            var rc = NetUserGetLocalGroups(null, name, 0, LG_INCLUDE_INDIRECT, out buf, MAX_PREFERRED_LENGTH, out var read, out _);
            if (rc == NERR_UserNotFound) return null;
            if (rc != NERR_Success) throw new InvalidOperationException($"Windows answered {rc}");
            var list = new List<string>(Math.Max(0, read));
            for (var i = 0; i < read && buf != IntPtr.Zero; i++)
            {
                var p = Marshal.ReadIntPtr(buf, i * IntPtr.Size);   // LOCALGROUP_USERS_INFO_0 is one string pointer
                if (p != IntPtr.Zero) list.Add(Marshal.PtrToStringUni(p) ?? "");
            }
            return list;
        }
        finally
        {
            if (buf != IntPtr.Zero) NetApiBufferFree(buf);
        }
    }

    /// <summary>The name of the Administrators group in this Windows' language ("Administrators", "Administratoren" …).</summary>
    static string AdministratorsGroupName()
    {
        var known = administratorsName;
        if (known is not null) return known;
        var name = WellKnownName(AdministratorsSid);
        if (name is null) return "Administrators";   // not remembered: try again next time
        administratorsName = name;
        return name;
    }

    /// <summary>The name, without "BUILTIN\", of a built-in group given by its SID. Null when Windows cannot say.</summary>
    static string? WellKnownName(string sidText)
    {
        try
        {
            var sid = new SecurityIdentifier(sidText);
            if (LookupSid(sid) is { } f && f.Name.Length > 0) return f.Name;
            var full = ((NTAccount)sid.Translate(typeof(NTAccount))).Value;
            var i = full.LastIndexOf('\\');
            return i >= 0 ? full[(i + 1)..] : full;
        }
        catch (Exception e)
        {
            Log.Write($"the name of group {sidText} could not be read: {e.Message}");
            return null;
        }
    }

    /// <summary>LookupAccountSid: name, domain and kind of a SID. Null when Windows cannot say.</summary>
    static (string Name, string Domain, int Use)? LookupSid(SecurityIdentifier sid)
    {
        var bytes = new byte[sid.BinaryLength];
        sid.GetBinaryForm(bytes, 0);
        int nameSize = 256, domainSize = 256;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var name = new char[nameSize];
            var domain = new char[domainSize];
            var n = name.Length;
            var d = domain.Length;
            if (LookupAccountSidW(null, bytes, name, ref n, domain, ref d, out var use))
                return (new string(name, 0, Math.Clamp(n, 0, name.Length)), new string(domain, 0, Math.Clamp(d, 0, domain.Length)), use);
            if (Marshal.GetLastWin32Error() != ERROR_INSUFFICIENT_BUFFER) return null;
            nameSize = Math.Max(n, nameSize) + 1;      // the call wrote the sizes it needs
            domainSize = Math.Max(d, domainSize) + 1;
        }
        return null;
    }

    /// <summary>Members of Remote Desktop Users that are people (users), as "DOMAIN\name". Groups in it are not opened: that could list the whole directory.</summary>
    static List<GroupMember> ReadRemoteDesktopUsers()
    {
        var group = WellKnownName(RemoteDesktopUsersSid) ?? "Remote Desktop Users";
        var result = new List<GroupMember>();
        var resume = IntPtr.Zero;
        for (var round = 0; round < 20; round++)
        {
            var buf = IntPtr.Zero;
            var rc = NERR_Success;
            try
            {
                rc = NetLocalGroupGetMembers(null, group, 2, out buf, MAX_PREFERRED_LENGTH, out var read, out _, ref resume);
                if (rc != NERR_Success && rc != ERROR_MORE_DATA) throw new InvalidOperationException($"Windows answered {rc}");
                var size = Marshal.SizeOf<LocalGroupMembersInfo2>();
                for (var i = 0; i < read && buf != IntPtr.Zero; i++)
                {
                    var m = Marshal.PtrToStructure<LocalGroupMembersInfo2>(buf + i * size);
                    if (m.SidUsage != SidTypeUser || m.DomainAndName == IntPtr.Zero) continue;
                    var name = Marshal.PtrToStringUni(m.DomainAndName) ?? "";
                    if (name.Length > 0 && result.Count < 1000) result.Add(new GroupMember(name, ShortName(name)));
                }
            }
            finally
            {
                if (buf != IntPtr.Zero) NetApiBufferFree(buf);
            }
            if (rc != ERROR_MORE_DATA) break;
        }
        return result;
    }

    // ───────── Windows ─────────

    [StructLayout(LayoutKind.Sequential)]
    struct LocalGroupMembersInfo2
    {
        public IntPtr Sid;              // PSID lgrmi2_sid
        public int SidUsage;            // SID_NAME_USE lgrmi2_sidusage
        public IntPtr DomainAndName;    // LPWSTR lgrmi2_domainandname
    }

    [StructLayout(LayoutKind.Sequential)]
    struct UserInfo1
    {
        public IntPtr Name;             // LPWSTR usri1_name
        public IntPtr Password;         // LPWSTR usri1_password (always empty)
        public int PasswordAge;         // DWORD usri1_password_age
        public int Priv;                // DWORD usri1_priv
        public IntPtr HomeDir;          // LPWSTR usri1_home_dir
        public IntPtr Comment;          // LPWSTR usri1_comment
        public int Flags;               // DWORD usri1_flags
        public IntPtr ScriptPath;       // LPWSTR usri1_script_path
    }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int NetUserGetLocalGroups(string? servername, string username, int level, int flags, out IntPtr bufptr, int prefmaxlen,
        out int entriesread, out int totalentries);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int NetLocalGroupGetMembers(string? servername, string localgroupname, int level, out IntPtr bufptr, int prefmaxlen,
        out int entriesread, out int totalentries, ref IntPtr resumehandle);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int NetUserEnum(string? servername, int level, int filter, out IntPtr bufptr, int prefmaxlen,
        out int entriesread, out int totalentries, ref int resumeHandle);

    [DllImport("netapi32.dll", ExactSpelling = true)]
    static extern int NetApiBufferFree(IntPtr buffer);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    static extern bool LookupAccountSidW(string? systemName, byte[] sid, [Out] char[] name, ref int nameLength,
        [Out] char[] domainName, ref int domainNameLength, out int use);
}

/// <summary>
/// Remembers the answers of slow lookups. A fresh answer comes back at once; an old one comes back at once while a new lookup runs in the
/// background; only a first lookup is waited for, never longer than the caller allows. A lookup that fails (or that suddenly says "no such
/// thing" about something it knew a moment ago) keeps the last good answer for up to an hour. At most a few lookups run at the same time
/// (the shared <see cref="SemaphoreSlim"/>).
/// </summary>
internal sealed class SlowLookups<T> where T : class
{
    sealed class Slot
    {
        public T? Value;
        public bool Has;                                    // a definite answer (Value null = "there is no such thing")
        public DateTime Answered;                           // UTC
        public DateTime Checked = DateTime.MinValue;        // UTC, end of the last lookup (answer or failure); MinValue = never looked up
        public Task? Running;
    }

    static readonly TimeSpan KeepOnFailure = TimeSpan.FromHours(1);
    readonly ConcurrentDictionary<string, Slot> slots = new(StringComparer.OrdinalIgnoreCase);
    readonly object noteGate = new();
    readonly string what;
    readonly Func<string, (bool Ok, T? Value)> lookup;
    readonly TimeSpan fresh, retry;
    readonly SemaphoreSlim gate;
    DateTime lastNote = DateTime.MinValue;

    /// <param name="lookup">Returns (true, answer), (true, null) for "there is no such thing", or (false, null) / throws when it cannot tell.</param>
    /// <param name="fresh">How long an answer is used without asking again.</param>
    /// <param name="retry">How long to wait before asking again after "no such thing" or a failure.</param>
    public SlowLookups(string what, Func<string, (bool Ok, T? Value)> lookup, TimeSpan fresh, TimeSpan retry, SemaphoreSlim gate)
    {
        this.what = what;
        this.lookup = lookup;
        this.fresh = fresh;
        this.retry = retry;
        this.gate = gate;
    }

    /// <summary>
    /// (true, answer) when an answer is known, (false, null) when not (yet). Starts a lookup when needed. Waits up to <paramref name="wait"/> only
    /// for the very first lookup of this key when this call started it, or for any running lookup when <paramref name="join"/> is true.
    /// </summary>
    public (bool Known, T? Value) Get(string key, TimeSpan wait, bool join)
    {
        var slot = SlotOf(key);
        var task = Start(key, slot, out var first);
        lock (slot)
        {
            if (slot.Has) return (true, slot.Value);
        }
        if (task is not null && wait > TimeSpan.Zero && (first || join))
        {
            try { task.Wait(wait); }
            catch (Exception) { /* the lookup notes its own failure */ }
            lock (slot)
            {
                if (slot.Has) return (true, slot.Value);
            }
        }
        return (false, null);
    }

    /// <summary>The answer known now, without starting a lookup.</summary>
    public (bool Known, T? Value) Peek(string key)
    {
        if (!slots.TryGetValue(key, out var slot)) return (false, null);
        lock (slot)
        {
            if (slot.Has) return (true, slot.Value);
        }
        return (false, null);
    }

    /// <summary>Stores an answer found some other way.</summary>
    public void Put(string key, T? value)
    {
        var slot = SlotOf(key);
        lock (slot)
        {
            slot.Has = true;
            slot.Value = value;
            slot.Answered = slot.Checked = DateTime.UtcNow;
        }
    }

    /// <summary>Starts lookups for up to <paramref name="max"/> keys that need one, then waits for those without any answer yet, together at most <paramref name="wait"/>.</summary>
    public void Warm(IEnumerable<string> keys, int max, TimeSpan wait)
    {
        var started = 0;
        var waits = new List<Task>();
        foreach (var key in keys)
        {
            if (started >= max) break;
            var slot = SlotOf(key);
            var task = Start(key, slot, out _);
            if (task is null) continue;
            started++;
            bool has;
            lock (slot) has = slot.Has;
            if (!has) waits.Add(task);
        }
        if (waits.Count == 0 || wait <= TimeSpan.Zero) return;
        try { Task.WaitAll(waits.ToArray(), wait); }
        catch (Exception) { /* each lookup notes its own failure */ }
    }

    Slot SlotOf(string key)
    {
        if (slots.Count > 5000) slots.Clear();   // never grows without end
        return slots.GetOrAdd(key, _ => new Slot());
    }

    /// <summary>The running lookup for this key, a new one when the answer is missing or old, or null when the answer is fresh enough.</summary>
    Task? Start(string key, Slot slot, out bool first)
    {
        lock (slot)
        {
            first = false;
            if (slot.Running is not null) return slot.Running;
            var ttl = slot.Has && slot.Value is not null ? fresh : retry;
            if (slot.Checked != DateTime.MinValue && DateTime.UtcNow - slot.Checked < ttl) return null;
            first = slot.Checked == DateTime.MinValue && !slot.Has;
            var task = Task.Run(() => RunAsync(key, slot));
            slot.Running = task;
            return task;
        }
    }

    async Task RunAsync(string key, Slot slot)
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            (bool Ok, T? Value) answer;
            try { answer = lookup(key); }
            catch (Exception e)
            {
                answer = (false, null);
                Note($"{what} for {key} could not be checked: {e.Message}");
            }
            lock (slot)
            {
                var now = DateTime.UtcNow;
                slot.Checked = now;
                // "There is no such thing" right after a real answer is more likely a domain controller that did not answer than an account that
                // was deleted a moment ago, so it counts as a failed lookup: the real answer is kept for up to an hour. A new account with the same
                // name has a different SID, which is a real answer and replaces the old one at once.
                if (answer.Ok && answer.Value is null && slot.Has && slot.Value is not null && now - slot.Answered <= KeepOnFailure)
                    answer = (false, null);
                if (answer.Ok)
                {
                    slot.Has = true;
                    slot.Value = answer.Value;
                    slot.Answered = now;
                }
                else if (slot.Has && now - slot.Answered > KeepOnFailure)
                {
                    slot.Has = false;
                    slot.Value = null;
                }
            }
        }
        finally
        {
            gate.Release();
            lock (slot) slot.Running = null;
        }
    }

    /// <summary>Logs a failure, at most once every 10 minutes for this kind of lookup (a missing domain controller would otherwise fill the log).</summary>
    void Note(string message)
    {
        lock (noteGate)
        {
            if (DateTime.UtcNow - lastNote < TimeSpan.FromMinutes(10)) return;
            lastNote = DateTime.UtcNow;
        }
        Log.Write(message);
    }
}
