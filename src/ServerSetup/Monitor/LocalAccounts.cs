using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;

namespace SIRemote.Monitor;

/// <summary>One Windows account as read with NetUserGetInfo / NetUserEnum (level 3).</summary>
internal sealed class LocalAccountInfo
{
    public string Name = "";
    public string FullName = "";
    public string Comment = "";
    public int Flags;
    public int Priv;
    public uint LastLogon;          // seconds since 1970 (UTC), 0 = never
    public uint AcctExpires;        // seconds since 1970 (UTC), 0xFFFFFFFF = never
    public bool PasswordExpired;    // "must change the password at the next sign-in"
    public uint UserId;             // the RID (500 = Administrator)
}

/// <summary>
/// Windows accounts and the groups Administrators / Remote Desktop Users through netapi32 (no other tool is started).
/// Every call returns the NET_API_STATUS Windows answered (0 = success) instead of throwing; <see cref="Explain"/> turns a code into a plain sentence.
/// A <c>server</c> of null means this computer (on a domain controller: the domain). Passwords are only ever held in memory that is cleared again.
/// </summary>
internal static class LocalAccounts
{
    public const int UF_SCRIPT = 0x1, UF_ACCOUNTDISABLE = 0x2, UF_LOCKOUT = 0x10, UF_PASSWD_CANT_CHANGE = 0x40, UF_NORMAL_ACCOUNT = 0x200, UF_DONT_EXPIRE_PASSWD = 0x10000;
    public const string AdministratorsSid = "S-1-5-32-544", RemoteDesktopUsersSid = "S-1-5-32-555";
    public const uint TIMEQ_FOREVER = 0xFFFFFFFF;
    public const int NERR_Success = 0, NERR_UserNotFound = 2221, NERR_UserExists = 2224;
    public const string PasswordAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnpqrstuvwxyz23456789";

    const int MAX_PREFERRED_LENGTH = -1, FILTER_NORMAL_ACCOUNT = 0x0002, USER_PRIV_USER = 1;
    const int ERROR_MORE_DATA = 234, ERROR_INSUFFICIENT_BUFFER = 122;
    const int ERROR_MEMBER_IN_ALIAS = 1378, ERROR_MEMBER_NOT_IN_ALIAS = 1377;

    static readonly Dictionary<string, string> GroupNames = new();

    // Names Windows keeps for itself (well-known accounts and groups, English spellings); a group of this computer with the same name is refused by Windows too (answers 1379 / 2223).
    static readonly string[] ReservedNames =
    {
        "SYSTEM", "LOCAL SERVICE", "NETWORK SERVICE", "INTERACTIVE", "NETWORK", "EVERYONE", "AUTHENTICATED USERS", "BATCH", "SERVICE",
        "ANONYMOUS LOGON", "CREATOR OWNER", "CREATOR GROUP", "NONE", "DIALUP", "TERMINAL SERVER USER", "THIS ORGANIZATION",
        "REMOTE INTERACTIVE LOGON", "OWNER RIGHTS", "USERS", "ADMINISTRATORS", "GUESTS", "REMOTE DESKTOP USERS", "BACKUP OPERATORS",
        "POWER USERS", "REPLICATOR", "PRINT OPERATORS", "ACCOUNT OPERATORS", "SERVER OPERATORS", "NETWORK CONFIGURATION OPERATORS",
    };

    // ───────── names and passwords ─────────

    /// <summary>A sentence when the user name cannot be used, else null. <paramref name="create"/> also refuses the name of this computer.</summary>
    public static string? CheckName(string? name, bool create)
    {
        var n = name ?? "";
        if (n.Length == 0) return "Type the user name.";
        if (n.Length > 20) return "A Windows user name can have at most 20 characters.";
        const string forbidden = "\"/\\[]:;|=,+*?<>@";
        foreach (var c in n)
        {
            if (c < ' ' || forbidden.IndexOf(c) >= 0)
                return "The user name cannot contain control characters or any of these: \" / \\ [ ] : ; | = , + * ? < > @";
        }
        if (n.Trim(' ', '.').Length == 0) return "The user name cannot be only dots or spaces.";
        if (n[0] == ' ' || n[n.Length - 1] == ' ' || n[n.Length - 1] == '.') return "The user name cannot start or end with a space, or end with a dot.";
        if (create && n.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase)) return "The user name cannot be the same as the name of this computer.";
        if (create && Array.Exists(ReservedNames, r => r.Equals(n, StringComparison.OrdinalIgnoreCase)))
            return "Windows keeps the name " + n + " for itself (it is the name of a Windows group or account). Choose another user name.";
        return null;
    }

    /// <summary>14 characters (more when the password rules ask for more) from an alphabet without look-alike characters, with at least one capital, one small letter and one digit. Never contains <paramref name="avoid"/> (the user name: Windows refuses that when complexity is on).</summary>
    public static string GeneratePassword(int minLength, string? avoid = null)
    {
        var length = Math.Clamp(minLength, 14, 64);
        var chars = new char[length];
        for (var attempt = 0; attempt < 1000; attempt++)
        {
            var upper = false;
            var lower = false;
            var digit = false;
            for (var i = 0; i < length; i++)
            {
                var c = PasswordAlphabet[RandomNumberGenerator.GetInt32(PasswordAlphabet.Length)];
                chars[i] = c;
                if (char.IsUpper(c)) upper = true;
                else if (char.IsLower(c)) lower = true;
                else if (char.IsDigit(c)) digit = true;
            }
            if (!(upper && lower && digit)) continue;
            var text = new string(chars);
            if (!string.IsNullOrEmpty(avoid) && avoid.Length >= 3 && text.IndexOf(avoid, StringComparison.OrdinalIgnoreCase) >= 0) continue;
            return text;
        }
        return "Ab3" + Guid.NewGuid().ToString("N").Substring(0, 16) + "Xy7";
    }

    /// <summary>Windows' answer as a sentence for office staff that says what to change.</summary>
    public static string Explain(int rc, string? name = null, int minLength = -1, bool complexity = false)
    {
        var who = string.IsNullOrEmpty(name) ? "That user" : name;
        switch (rc)
        {
            case 5:
            case 1314:
            case 8344:
                return "Windows did not allow SI Remote to do that. SI Remote must run as the SYSTEM account to manage users; open Server Setup on this server and use Repair or Update, then try again.";
            case 50: return "Windows on this server does not allow that change here.";
            case 87: return "Windows did not accept one of the values. Check the user name, the full name and the password and try again.";
            case 53:
            case 1311:
            case 1722:
            case 2453: return "The domain controller could not be reached. Check the network and try again.";
            case 1355: return "The domain could not be found. Check the network and try again.";
            case 1789: return "This server no longer trusts the domain. Ask whoever looks after the domain to repair the connection, then try again.";
            case 123:
            case 1315:
            case 2202: return "Windows does not accept that user name. Use up to 20 letters or numbers.";
            case 1326:
            case 1331:
            case 1909: return "Windows did not accept that user name and password.";
            case 1316: return "A Windows user called " + who + " already exists.";
            case 1332:
            case 1317:
            case 1387:
            case 1388: return "Windows could not find the account " + who + " just now. Wait a minute and try again.";
            case 1376:
            case 2220: return "A Windows group needed for this could not be found on this server. Add the person to the group yourself in Computer Management.";
            case 1379:
            case 2223: return "A group called " + who + " already exists on this server. Choose another user name.";
            case 2114:
            case 2138: return "A Windows service this needs (Server or Workstation) is not running. Start it in Services, then try again.";
            case 2221: return "There is no Windows user called " + who + ".";
            case 2224: return "A Windows user called " + who + " already exists.";
            case 2226: return "This server cannot change accounts here (it is not the main domain controller).";
            case 2243: return who + " is not allowed to change the password.";
            case 2244: return "That password was used before. Choose a password " + who + " has not used lately.";
            case 2203: return "Windows does not accept that password. Choose another one.";
            case 2452: return "Windows will not do that because it would leave no administrator on this server.";
            case 1324:
            case 1325:
            case 2245:
                {
                    var text = "That password does not meet this server's password rules.";
                    if (minLength > 0) text += " It needs at least " + minLength + " characters.";
                    if (complexity) text += " It must also use at least three of: capital letters, small letters, numbers, symbols, and not contain the user name.";
                    text += " Choose a longer, more mixed password, or press Generate.";
                    return text;
                }
            case 2246: return "That password was changed too recently. Wait, or lower the shortest password age under Password rules.";
            default: return "Windows refused (error " + rc + ").";
        }
    }

    /// <summary>Windows' answer to adding a person to a group, with the group named.</summary>
    public static string ExplainGroup(int rc, string group)
    {
        if (rc == 1376 || rc == 2220) return "The group \"" + group + "\" does not exist on this server.";
        if (rc == 5 || rc == 1314) return "Windows did not allow SI Remote to change the group \"" + group + "\". SI Remote must run as the SYSTEM account.";
        return Explain(rc);
    }

    /// <summary>The sentence for a failed NetUserAdd; <paramref name="parm"/> is the field Windows named (1 name, 3 password, 7 comment), 0 when it named none.</summary>
    public static string ExplainAdd(int rc, int parm, string name, int minLength = -1, bool complexity = false)
    {
        if (rc == 87 || rc == 2202 || rc == 2203)
        {
            if (parm == 1) return "Windows does not accept that user name. Use up to 20 letters or numbers and none of the characters that are not allowed.";
            if (parm == 3) return "Windows does not accept that password. Choose another one, or press Generate.";
            if (parm == 7) return "Windows does not accept the note text. Use fewer or simpler characters.";
        }
        return Explain(rc, name, minLength, complexity);
    }

    // ───────── users ─────────

    /// <summary>Lists the normal accounts (at most <paramref name="cap"/>; Truncated says there were more).</summary>
    public static (int Rc, List<LocalAccountInfo> Items, bool Truncated) ListUsers(string? server, int cap)
    {
        var list = new List<LocalAccountInfo>();
        var truncated = false;
        var resume = 0;
        for (var round = 0; round < 50; round++)
        {
            var buf = IntPtr.Zero;
            var rc = NERR_Success;
            try
            {
                rc = NetUserEnum(server, 3, FILTER_NORMAL_ACCOUNT, out buf, MAX_PREFERRED_LENGTH, out var read, out _, ref resume);
                if (rc != NERR_Success && rc != ERROR_MORE_DATA) return (rc, list, truncated);
                var size = Marshal.SizeOf<UserInfo3>();
                for (var i = 0; i < read && buf != IntPtr.Zero; i++)
                {
                    if (list.Count >= cap) { truncated = true; break; }
                    var u = Marshal.PtrToStructure<UserInfo3>(buf + i * size);
                    if (u.Name == IntPtr.Zero) continue;
                    list.Add(ToInfo(u));
                }
            }
            finally
            {
                if (buf != IntPtr.Zero) NetApiBufferFree(buf);
            }
            if (truncated || rc != ERROR_MORE_DATA) break;
        }
        return (NERR_Success, list, truncated);
    }

    /// <summary>Reads one account. Rc 2221 = there is no such user.</summary>
    public static (int Rc, LocalAccountInfo? Info) GetUser(string? server, string name)
    {
        var buf = IntPtr.Zero;
        try
        {
            var rc = NetUserGetInfo(server, name, 3, out buf);
            if (rc != NERR_Success) return (rc, null);
            if (buf == IntPtr.Zero) return (NERR_UserNotFound, null);
            return (NERR_Success, ToInfo(Marshal.PtrToStructure<UserInfo3>(buf)));
        }
        finally
        {
            if (buf != IntPtr.Zero) NetApiBufferFree(buf);
        }
    }

    /// <summary>Creates a standard user (USER_INFO_1). <paramref name="flags"/> must contain UF_NORMAL_ACCOUNT.</summary>
    public static int AddUser(string? server, string name, string password, string comment, int flags) => AddUser(server, name, password, comment, flags, out _);

    /// <summary>Same, and <paramref name="badField"/> is the field Windows complained about (USER_INFO_1 parameter number), 0 when none.</summary>
    public static int AddUser(string? server, string name, string password, string comment, int flags, out int badField)
    {
        badField = 0;
        IntPtr pName = IntPtr.Zero, pPassword = IntPtr.Zero, pComment = IntPtr.Zero, buf = IntPtr.Zero;
        try
        {
            pName = Marshal.StringToHGlobalUni(name);
            pPassword = Marshal.StringToHGlobalUni(password);
            pComment = Marshal.StringToHGlobalUni(comment);
            var info = new UserInfo1
            {
                Name = pName,
                Password = pPassword,
                PasswordAge = 0,
                Priv = USER_PRIV_USER,
                HomeDir = IntPtr.Zero,
                Comment = pComment,
                Flags = flags,
                ScriptPath = IntPtr.Zero,
            };
            buf = Marshal.AllocHGlobal(Marshal.SizeOf<UserInfo1>());
            Marshal.StructureToPtr(info, buf, false);
            var answer = NetUserAdd(server, 1, buf, out var parm);
            badField = parm;
            return answer;
        }
        finally
        {
            if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf);
            if (pName != IntPtr.Zero) Marshal.FreeHGlobal(pName);
            if (pComment != IntPtr.Zero) Marshal.FreeHGlobal(pComment);
            if (pPassword != IntPtr.Zero) Marshal.ZeroFreeGlobalAllocUnicode(pPassword);
        }
    }

    public static int DeleteUser(string? server, string name) => NetUserDel(server, name);

    /// <summary>NetUserSetInfo level 1003.</summary>
    public static int SetPassword(string? server, string name, string password) => SetText(server, name, 1003, password);

    /// <summary>NetUserSetInfo level 1011.</summary>
    public static int SetFullName(string? server, string name, string fullName) => SetText(server, name, 1011, fullName);

    /// <summary>NetUserSetInfo level 1007.</summary>
    public static int SetComment(string? server, string name, string comment) => SetText(server, name, 1007, comment);

    /// <summary>NetUserSetInfo level 1008 (the UF_* flags).</summary>
    public static int SetFlags(string? server, string name, int flags)
    {
        var buf = IntPtr.Zero;
        try
        {
            buf = Marshal.AllocHGlobal(4);
            Marshal.WriteInt32(buf, flags);
            return NetUserSetInfo(server, name, 1008, buf, out _);
        }
        finally
        {
            if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf);
        }
    }

    /// <summary>"Must change the password at the next sign-in" on or off (USER_INFO_3, read first and written back with that one field changed).</summary>
    public static int SetMustChange(string? server, string name, bool must)
    {
        IntPtr buf = IntPtr.Zero, copy = IntPtr.Zero;
        try
        {
            var rc = NetUserGetInfo(server, name, 3, out buf);
            if (rc != NERR_Success) return rc;
            if (buf == IntPtr.Zero) return NERR_UserNotFound;
            var u = Marshal.PtrToStructure<UserInfo3>(buf);
            u.Password = IntPtr.Zero;
            u.PasswordExpired = must ? 1u : 0u;
            copy = Marshal.AllocHGlobal(Marshal.SizeOf<UserInfo3>());
            Marshal.StructureToPtr(u, copy, false);
            return NetUserSetInfo(server, name, 3, copy, out _);
        }
        finally
        {
            if (copy != IntPtr.Zero) Marshal.FreeHGlobal(copy);
            if (buf != IntPtr.Zero) NetApiBufferFree(buf);
        }
    }

    static int SetText(string? server, string name, int level, string value)
    {
        IntPtr text = IntPtr.Zero, buf = IntPtr.Zero;
        try
        {
            text = Marshal.StringToHGlobalUni(value);
            buf = Marshal.AllocHGlobal(IntPtr.Size);
            Marshal.WriteIntPtr(buf, text);
            return NetUserSetInfo(server, name, level, buf, out _);
        }
        finally
        {
            if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf);
            if (text != IntPtr.Zero) Marshal.ZeroFreeGlobalAllocUnicode(text);
        }
    }

    static LocalAccountInfo ToInfo(UserInfo3 u) => new LocalAccountInfo
    {
        Name = Str(u.Name),
        FullName = Str(u.FullName),
        Comment = Str(u.Comment),
        Flags = u.Flags,
        Priv = u.Priv,
        LastLogon = u.LastLogon,
        AcctExpires = u.AcctExpires,
        PasswordExpired = u.PasswordExpired != 0,
        UserId = u.UserId,
    };

    static string Str(IntPtr p) => p == IntPtr.Zero ? "" : Marshal.PtrToStringUni(p) ?? "";

    // ───────── groups (Remote Desktop Users is changed; 4.10: Administrators only by UserGuard and its approval) ─────────

    /// <summary>The name of a built-in group in this Windows' language (for example "Remote Desktop Users"), found with LookupAccountSid.</summary>
    public static string GroupName(string sidText)
    {
        lock (GroupNames)
        {
            if (GroupNames.TryGetValue(sidText, out var known)) return known;
        }
        var found = NameOfSid(sidText);
        if (string.IsNullOrEmpty(found)) return sidText == AdministratorsSid ? "Administrators" : "Remote Desktop Users";
        lock (GroupNames) GroupNames[sidText] = found;
        return found;
    }

    /// <summary>The members of a built-in group as lower-case "DOMAIN\name" (groups inside it appear too). Null when Windows cannot say.</summary>
    public static HashSet<string>? GroupMembers(string groupSid)
    {
        var group = GroupName(groupSid);
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var resume = IntPtr.Zero;
        for (var round = 0; round < 20; round++)
        {
            var buf = IntPtr.Zero;
            var rc = NERR_Success;
            try
            {
                rc = NetLocalGroupGetMembers(null, group, 3, out buf, MAX_PREFERRED_LENGTH, out var read, out _, ref resume);
                if (rc != NERR_Success && rc != ERROR_MORE_DATA) return null;
                for (var i = 0; i < read && buf != IntPtr.Zero && set.Count < 5000; i++)
                {
                    var p = Marshal.ReadIntPtr(buf, i * IntPtr.Size);   // LOCALGROUP_MEMBERS_INFO_3 is one string pointer
                    if (p == IntPtr.Zero) continue;
                    var text = Marshal.PtrToStringUni(p) ?? "";
                    if (text.Length > 0) set.Add(text);
                }
            }
            finally
            {
                if (buf != IntPtr.Zero) NetApiBufferFree(buf);
            }
            if (rc != ERROR_MORE_DATA) break;
        }
        return set;
    }

    /// <summary>Adds "DOMAIN\name" to Remote Desktop Users (already a member counts as success).</summary>
    public static int AddToRemoteDesktopUsers(string member)
    {
        var rc = ChangeGroup(RemoteDesktopUsersSid, member, true);
        // a new domain account may not have reached the domain controller that answers this computer yet
        for (var i = 0; i < 4 && (rc == 1332 || rc == 1317 || rc == 1387 || rc == 1388); i++)
        {
            Thread.Sleep(1000);
            rc = ChangeGroup(RemoteDesktopUsersSid, member, true);
        }
        return rc;
    }

    /// <summary>The (localised) name of the Remote Desktop Users group when it exists on this computer, else "".</summary>
    public static string RemoteDesktopGroupName()
    {
        var buf = IntPtr.Zero;
        try
        {
            var name = GroupName(RemoteDesktopUsersSid);
            return NetLocalGroupGetInfo(null, name, 0, out buf) == NERR_Success ? name : "";
        }
        catch (Exception) { return ""; }
        finally
        {
            if (buf != IntPtr.Zero) NetApiBufferFree(buf);
        }
    }

    /// <summary>Removes "DOMAIN\name" from Remote Desktop Users (not a member counts as success).</summary>
    public static int RemoveFromRemoteDesktopUsers(string member) => ChangeGroup(RemoteDesktopUsersSid, member, false);

    /// <summary>4.10: takes "DOMAIN\name" out of Administrators (UserGuard: added outside SI Remote). Not a member counts as success.</summary>
    public static int RemoveFromAdministrators(string member) => ChangeGroup(AdministratorsSid, member, false);

    /// <summary>4.10: puts "DOMAIN\name" back into Administrators (approved on the Windows users page). Already a member counts as success.</summary>
    public static int AddToAdministrators(string member) => ChangeGroup(AdministratorsSid, member, true);

    static int ChangeGroup(string groupSid, string member, bool add)
    {
        IntPtr text = IntPtr.Zero, buf = IntPtr.Zero;
        try
        {
            text = Marshal.StringToHGlobalUni(member);
            buf = Marshal.AllocHGlobal(IntPtr.Size);
            Marshal.WriteIntPtr(buf, text);          // LOCALGROUP_MEMBERS_INFO_3: one string pointer
            var group = GroupName(groupSid);
            var rc = add ? NetLocalGroupAddMembers(null, group, 3, buf, 1) : NetLocalGroupDelMembers(null, group, 3, buf, 1);
            if (add && rc == ERROR_MEMBER_IN_ALIAS) rc = NERR_Success;
            if (!add && rc == ERROR_MEMBER_NOT_IN_ALIAS) rc = NERR_Success;
            return rc;
        }
        finally
        {
            if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf);
            if (text != IntPtr.Zero) Marshal.FreeHGlobal(text);
        }
    }

    static string? NameOfSid(string sidText)
    {
        try
        {
            var sid = new SecurityIdentifier(sidText);
            var bytes = new byte[sid.BinaryLength];
            sid.GetBinaryForm(bytes, 0);
            int nameSize = 256, domainSize = 256;
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var name = new char[nameSize];
                var domain = new char[domainSize];
                var n = name.Length;
                var d = domain.Length;
                if (LookupAccountSidW(null, bytes, name, ref n, domain, ref d, out _))
                    return new string(name, 0, Math.Clamp(n, 0, name.Length));
                if (Marshal.GetLastWin32Error() != ERROR_INSUFFICIENT_BUFFER) return null;
                nameSize = Math.Max(n, nameSize) + 1;
                domainSize = Math.Max(d, domainSize) + 1;
            }
        }
        catch (Exception) { /* the caller uses the English name */ }
        return null;
    }

    // ───────── Windows ─────────

    // USER_INFO_1 (NetUserAdd)
    [StructLayout(LayoutKind.Sequential)]
    struct UserInfo1
    {
        public IntPtr Name;             // LPWSTR usri1_name
        public IntPtr Password;         // LPWSTR usri1_password
        public uint PasswordAge;        // DWORD usri1_password_age
        public uint Priv;               // DWORD usri1_priv
        public IntPtr HomeDir;          // LPWSTR usri1_home_dir
        public IntPtr Comment;          // LPWSTR usri1_comment
        public int Flags;               // DWORD usri1_flags
        public IntPtr ScriptPath;       // LPWSTR usri1_script_path
    }

    // USER_INFO_3 (NetUserEnum / NetUserGetInfo level 3)
    [StructLayout(LayoutKind.Sequential)]
    struct UserInfo3
    {
        public IntPtr Name;             // LPWSTR usri3_name
        public IntPtr Password;         // LPWSTR usri3_password
        public uint PasswordAge;        // DWORD usri3_password_age
        public int Priv;                // DWORD usri3_priv
        public IntPtr HomeDir;          // LPWSTR usri3_home_dir
        public IntPtr Comment;          // LPWSTR usri3_comment
        public int Flags;               // DWORD usri3_flags
        public IntPtr ScriptPath;       // LPWSTR usri3_script_path
        public uint AuthFlags;          // DWORD usri3_auth_flags
        public IntPtr FullName;         // LPWSTR usri3_full_name
        public IntPtr UsrComment;       // LPWSTR usri3_usr_comment
        public IntPtr Parms;            // LPWSTR usri3_parms
        public IntPtr Workstations;     // LPWSTR usri3_workstations
        public uint LastLogon;          // DWORD usri3_last_logon
        public uint LastLogoff;         // DWORD usri3_last_logoff
        public uint AcctExpires;        // DWORD usri3_acct_expires
        public uint MaxStorage;         // DWORD usri3_max_storage
        public uint UnitsPerWeek;       // DWORD usri3_units_per_week
        public IntPtr LogonHours;       // PBYTE usri3_logon_hours
        public uint BadPwCount;         // DWORD usri3_bad_pw_count
        public uint NumLogons;          // DWORD usri3_num_logons
        public IntPtr LogonServer;      // LPWSTR usri3_logon_server
        public uint CountryCode;        // DWORD usri3_country_code
        public uint CodePage;           // DWORD usri3_code_page
        public uint UserId;             // DWORD usri3_user_id
        public uint PrimaryGroupId;     // DWORD usri3_primary_group_id
        public IntPtr Profile;          // LPWSTR usri3_profile
        public IntPtr HomeDirDrive;     // LPWSTR usri3_home_dir_drive
        public uint PasswordExpired;    // DWORD usri3_password_expired
    }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int NetUserEnum(string? servername, int level, int filter, out IntPtr bufptr, int prefmaxlen,
        out int entriesread, out int totalentries, ref int resumeHandle);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int NetUserGetInfo(string? servername, string username, int level, out IntPtr bufptr);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int NetUserSetInfo(string? servername, string username, int level, IntPtr buf, out int parmErr);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int NetUserAdd(string? servername, int level, IntPtr buf, out int parmErr);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int NetUserDel(string? servername, string username);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int NetLocalGroupAddMembers(string? servername, string groupname, int level, IntPtr buf, int totalentries);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int NetLocalGroupDelMembers(string? servername, string groupname, int level, IntPtr buf, int totalentries);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int NetLocalGroupGetMembers(string? servername, string localgroupname, int level, out IntPtr bufptr, int prefmaxlen,
        out int entriesread, out int totalentries, ref IntPtr resumehandle);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int NetLocalGroupGetInfo(string? servername, string groupname, int level, out IntPtr bufptr);

    [DllImport("netapi32.dll", ExactSpelling = true)]
    static extern int NetApiBufferFree(IntPtr buffer);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    static extern bool LookupAccountSidW(string? systemName, byte[] sid, [Out] char[] name, ref int nameLength,
        [Out] char[] domainName, ref int domainNameLength, out int use);
}
