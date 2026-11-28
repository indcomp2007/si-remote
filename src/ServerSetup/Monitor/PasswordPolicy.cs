using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace SIRemote.Monitor;

/// <summary>The password rules in the units the dashboard uses (days and minutes). 0 days = never; 0 attempts = never locks.</summary>
internal sealed class PasswordPolicyValues
{
    public int MinLength;
    public int MaxAgeDays;
    public int MinAgeDays;
    public int History;
    public int LockoutAttempts;
    public int LockoutMinutes;
    public int ResetCounterMinutes;
}

/// <summary>The fields a request wants to change; null = leave as it is.</summary>
internal sealed class PasswordPolicyChange
{
    public int? MinLength;
    public int? MaxAgeDays;
    public int? MinAgeDays;
    public int? History;
    public int? LockoutAttempts;
    public int? LockoutMinutes;
    public int? ResetCounterMinutes;

    public bool Level0 => MinLength.HasValue || MaxAgeDays.HasValue || MinAgeDays.HasValue || History.HasValue;
    public bool Level3 => LockoutAttempts.HasValue || LockoutMinutes.HasValue || ResetCounterMinutes.HasValue;
}

/// <summary>
/// Windows password rules: NetUserModalsGet/Set for length, age, history and lockout; <c>secedit.exe</c> for complexity (60 s limit, temporary files in
/// the data folder's tmp folder, deleted afterwards); the Remote Desktop "always ask for a password" setting in the registry.
/// NetUserModals counts max_passwd_age, min_passwd_age, lockout_duration and lockout_observation_window in SECONDS (TIMEQ_FOREVER = never).
/// </summary>
internal static class PasswordPolicy
{
    const uint Forever = 0xFFFFFFFF;
    const int SecondsPerDay = 86400;
    const string PolicyKey = @"SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services";
    const string WinStationKey = @"SYSTEM\CurrentControlSet\Control\Terminal Server\WinStations\RDP-Tcp";
    const string PromptValue = "fPromptForPassword";

    static readonly object ComplexityGate = new();
    static bool? complexityCache;
    static DateTime complexityAt = DateTime.MinValue;

    // ───────── length, age, history, lockout ─────────

    /// <summary>Reads levels 0 and 3. Rc is the Windows answer (0 = success).</summary>
    public static (int Rc, PasswordPolicyValues Values) Read(string? server = null)
    {
        var v = new PasswordPolicyValues();
        var buf = IntPtr.Zero;
        try
        {
            var rc = NetUserModalsGet(server, 0, out buf);
            if (rc != 0) return (rc, v);
            if (buf == IntPtr.Zero) return (1, v);
            var m0 = Marshal.PtrToStructure<ModalsInfo0>(buf);
            v.MinLength = (int)Math.Min(m0.MinPasswdLen, 20u);
            v.MaxAgeDays = m0.MaxPasswdAge == Forever ? 0 : (int)Math.Min((m0.MaxPasswdAge + SecondsPerDay / 2) / SecondsPerDay, 999u);
            v.MinAgeDays = (int)Math.Min(m0.MinPasswdAge / SecondsPerDay, 998u);
            v.History = (int)Math.Min(m0.PasswordHistLen, 24u);
        }
        finally
        {
            if (buf != IntPtr.Zero) NetApiBufferFree(buf);
        }

        buf = IntPtr.Zero;
        try
        {
            var rc = NetUserModalsGet(server, 3, out buf);
            if (rc != 0) return (rc, v);
            if (buf == IntPtr.Zero) return (1, v);
            var m3 = Marshal.PtrToStructure<ModalsInfo3>(buf);
            v.LockoutAttempts = (int)Math.Min(m3.LockoutThreshold, 999u);
            v.LockoutMinutes = m3.LockoutDuration == Forever ? 99999 : (int)Math.Clamp(m3.LockoutDuration / 60u, 1u, 99999u);
            v.ResetCounterMinutes = m3.LockoutObservationWindow == Forever ? 99999 : (int)Math.Clamp(m3.LockoutObservationWindow / 60u, 1u, 99999u);
        }
        finally
        {
            if (buf != IntPtr.Zero) NetApiBufferFree(buf);
        }
        return (0, v);
    }

    /// <summary>Writes only the given fields: reads level 0 (and 3) first, changes them and sets them back. Returns the Windows answer.</summary>
    public static int Apply(PasswordPolicyChange c)
    {
        if (c.Level0)
        {
            var rc = ApplyLevel0(c);
            if (rc != 0) return rc;
        }
        if (c.Level3)
        {
            var rc = ApplyLevel3(c);
            if (rc != 0) return rc;
        }
        return 0;
    }

    static int ApplyLevel0(PasswordPolicyChange c)
    {
        IntPtr buf = IntPtr.Zero, copy = IntPtr.Zero;
        try
        {
            var rc = NetUserModalsGet(null, 0, out buf);
            if (rc != 0) return rc;
            if (buf == IntPtr.Zero) return 1;
            var m = Marshal.PtrToStructure<ModalsInfo0>(buf);
            if (c.MinLength.HasValue) m.MinPasswdLen = (uint)c.MinLength.Value;
            if (c.MaxAgeDays.HasValue) m.MaxPasswdAge = c.MaxAgeDays.Value == 0 ? Forever : (uint)(c.MaxAgeDays.Value * SecondsPerDay);
            if (c.MinAgeDays.HasValue) m.MinPasswdAge = (uint)(c.MinAgeDays.Value * SecondsPerDay);
            if (c.History.HasValue) m.PasswordHistLen = (uint)c.History.Value;
            copy = Marshal.AllocHGlobal(Marshal.SizeOf<ModalsInfo0>());
            Marshal.StructureToPtr(m, copy, false);
            return NetUserModalsSet(null, 0, copy, out _);
        }
        finally
        {
            if (copy != IntPtr.Zero) Marshal.FreeHGlobal(copy);
            if (buf != IntPtr.Zero) NetApiBufferFree(buf);
        }
    }

    static int ApplyLevel3(PasswordPolicyChange c)
    {
        IntPtr buf = IntPtr.Zero, copy = IntPtr.Zero;
        try
        {
            var rc = NetUserModalsGet(null, 3, out buf);
            if (rc != 0) return rc;
            if (buf == IntPtr.Zero) return 1;
            var m = Marshal.PtrToStructure<ModalsInfo3>(buf);
            if (c.LockoutAttempts.HasValue) m.LockoutThreshold = (uint)c.LockoutAttempts.Value;
            if (c.LockoutMinutes.HasValue) m.LockoutDuration = (uint)(c.LockoutMinutes.Value * 60);
            if (c.ResetCounterMinutes.HasValue) m.LockoutObservationWindow = (uint)(c.ResetCounterMinutes.Value * 60);
            copy = Marshal.AllocHGlobal(Marshal.SizeOf<ModalsInfo3>());
            Marshal.StructureToPtr(m, copy, false);
            return NetUserModalsSet(null, 3, copy, out _);
        }
        finally
        {
            if (copy != IntPtr.Zero) Marshal.FreeHGlobal(copy);
            if (buf != IntPtr.Zero) NetApiBufferFree(buf);
        }
    }

    // ───────── 2.3: the lockout policy as Windows keeps it (for BruteGuard, which remembers and puts back the exact values) ─────────

    /// <summary>Reads level 3 as it is: duration and window in seconds (0xFFFFFFFF = never), threshold in attempts. Returns the Windows answer (0 = success).</summary>
    public static int ReadLockout(out uint duration, out uint window, out uint threshold)
    {
        duration = 0; window = 0; threshold = 0;
        var buf = IntPtr.Zero;
        try
        {
            var rc = NetUserModalsGet(null, 3, out buf);
            if (rc != 0) return rc;
            if (buf == IntPtr.Zero) return 1;
            var m3 = Marshal.PtrToStructure<ModalsInfo3>(buf);
            duration = m3.LockoutDuration;
            window = m3.LockoutObservationWindow;
            threshold = m3.LockoutThreshold;
            return 0;
        }
        finally
        {
            if (buf != IntPtr.Zero) NetApiBufferFree(buf);
        }
    }

    /// <summary>Writes level 3 exactly (the same units as <see cref="ReadLockout"/>). Returns the Windows answer.</summary>
    public static int WriteLockout(uint duration, uint window, uint threshold)
    {
        var copy = IntPtr.Zero;
        try
        {
            var m = new ModalsInfo3 { LockoutDuration = duration, LockoutObservationWindow = window, LockoutThreshold = threshold };
            copy = Marshal.AllocHGlobal(Marshal.SizeOf<ModalsInfo3>());
            Marshal.StructureToPtr(m, copy, false);
            return NetUserModalsSet(null, 3, copy, out _);
        }
        finally
        {
            if (copy != IntPtr.Zero) Marshal.FreeHGlobal(copy);
        }
    }

    // ───────── checking a password before Windows does ─────────

    /// <summary>
    /// A sentence saying which rule the password breaks (too short, not complex enough, contains the user name), or null when it passes or the rules are not known.
    /// Windows answers all of these with the one code 2245, so this is what lets the dashboard name the rule. <paramref name="complexity"/> null = unknown (not checked).
    /// </summary>
    public static string? Problem(string password, string account, string? fullName, int minLength, bool? complexity)
    {
        if (minLength > 0 && password.Length < minLength)
            return "The password is too short for this server's rules (minimum " + minLength + " characters). Type a longer one, or press Generate.";
        if (complexity != true) return null;
        var upper = false;
        var lower = false;
        var digit = false;
        var symbol = false;
        var other = false;
        foreach (var c in password)
        {
            if (char.IsUpper(c)) upper = true;
            else if (char.IsLower(c)) lower = true;
            else if (char.IsDigit(c)) digit = true;
            else if (char.IsLetter(c)) other = true;
            else symbol = true;
        }
        var kinds = (upper ? 1 : 0) + (lower ? 1 : 0) + (digit ? 1 : 0) + (symbol ? 1 : 0) + (other ? 1 : 0);
        if (kinds < 3)
            return "The password is not complex enough for this server's rules. Use at least three of: capital letters, small letters, numbers and symbols (for example Spring2026!), or press Generate.";
        if (account.Length >= 3 && password.IndexOf(account, StringComparison.OrdinalIgnoreCase) >= 0)
            return "The password cannot contain the user name (this server's rules). Choose another one, or press Generate.";
        if (!string.IsNullOrEmpty(fullName))
        {
            foreach (var part in fullName.Split(new[] { ',', '.', '-', '_', ' ', '#', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (part.Length >= 3 && password.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0)
                    return "The password cannot contain parts of the full name (this server's rules). Choose another one, or press Generate.";
            }
        }
        return null;
    }

    // ───────── complexity (secedit) ─────────

    /// <summary>"Password must meet complexity requirements": true / false, or null when it could not be read.</summary>
    public static bool? Complexity() => Complexity(20);

    /// <summary>Same, but an answer read up to <paramref name="maxAgeSeconds"/> ago is good enough (reading starts secedit.exe, so callers that ask often use a long time).</summary>
    public static bool? Complexity(int maxAgeSeconds)
    {
        lock (ComplexityGate)
        {
            if (DateTime.UtcNow - complexityAt < TimeSpan.FromSeconds(maxAgeSeconds)) return complexityCache;
        }
        bool? value = null;
        var cfg = TempName(".inf");
        var log = TempName(".log");
        try
        {
            var exit = RunSecedit(new[] { "/export", "/cfg", cfg, "/areas", "SECURITYPOLICY", "/quiet", "/log", log });
            if (exit == 0 && File.Exists(cfg))
            {
                foreach (var line in File.ReadAllLines(cfg))
                {
                    var eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    if (!line.Substring(0, eq).Trim().Equals("PasswordComplexity", StringComparison.OrdinalIgnoreCase)) continue;
                    value = line.Substring(eq + 1).Trim() == "1";
                    break;
                }
            }
            else Log.Write($"the password complexity setting could not be read (secedit answered {exit})");
        }
        catch (Exception e) { Log.Write($"the password complexity setting could not be read: {e.Message}"); }
        finally
        {
            Delete(cfg);
            Delete(log);
        }
        lock (ComplexityGate)
        {
            complexityCache = value;
            complexityAt = DateTime.UtcNow;
        }
        return value;
    }

    /// <summary>Switches "complexity" on or off. Null = done, else a sentence.</summary>
    public static string? SetComplexity(bool on)
    {
        var inf = TempName(".inf");
        var db = TempName(".sdb");
        var log = TempName(".log");
        try
        {
            var text = "[Unicode]\r\nUnicode=yes\r\n[Version]\r\nsignature=\"$CHICAGO$\"\r\nRevision=1\r\n[System Access]\r\nPasswordComplexity = " + (on ? "1" : "0") + "\r\n";
            File.WriteAllText(inf, text, Encoding.Unicode);
            var exit = RunSecedit(new[] { "/configure", "/db", db, "/cfg", inf, "/areas", "SECURITYPOLICY", "/quiet", "/log", log });
            if (exit != 0)
            {
                Log.Write($"the password complexity setting was not accepted (secedit answered {exit})");
                return "Windows did not accept the complexity setting. Try again.";
            }
            return null;
        }
        catch (Exception e)
        {
            Log.Write($"the password complexity setting could not be changed: {e.Message}");
            return "Windows did not accept the complexity setting. Try again.";
        }
        finally
        {
            Delete(inf);
            Delete(db);
            Delete(log);
            lock (ComplexityGate) complexityAt = DateTime.MinValue;
        }
    }

    static string TempName(string extension)
    {
        var dir = Path.Combine(ServerConfig.DataDir, "tmp");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "pp-" + Guid.NewGuid().ToString("N") + extension);
    }

    static void Delete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception) { /* a leftover temporary file is harmless */ }
    }

    /// <summary>Runs secedit.exe hidden with a 60 second limit. Returns its exit code, or -1 when it could not run or did not finish.</summary>
    static int RunSecedit(string[] arguments)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "secedit.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in arguments) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi);
        if (p is null) return -1;
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(60_000))
        {
            try { p.Kill(true); }
            catch (Exception) { /* it may have ended just now */ }
            Log.Write("secedit did not finish within 60 seconds and was stopped");
            return -1;
        }
        try { Task.WaitAll(new Task[] { outTask, errTask }, 5000); }
        catch (Exception) { /* the output is not needed */ }
        return p.ExitCode;
    }

    // ───────── Remote Desktop "always ask for a password" ─────────

    /// <summary>Whether Windows asks for a password every time, and where that comes from: "policy", "setting" or "".</summary>
    public static (bool AlwaysPrompt, string ForcedBy) RdpPrompt()
    {
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using (var policy = hklm.OpenSubKey(PolicyKey))
            {
                if (policy?.GetValue(PromptValue) is int p && p == 1) return (true, "policy");
            }
            using (var station = hklm.OpenSubKey(WinStationKey))
            {
                if (station?.GetValue(PromptValue) is int s && s == 1) return (true, "setting");
            }
        }
        catch (Exception e) { Log.Write($"the Remote Desktop password setting could not be read: {e.Message}"); }
        return (false, "");
    }

    /// <summary>Sets the Remote Desktop value to 0 and removes the policy value. Null = done, else a sentence.</summary>
    public static string? ClearRdpPrompt()
    {
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using (var station = hklm.OpenSubKey(WinStationKey, true))
            {
                station?.SetValue(PromptValue, 0, RegistryValueKind.DWord);
            }
            using (var policy = hklm.OpenSubKey(PolicyKey, true))
            {
                policy?.DeleteValue(PromptValue, false);
            }
            return null;
        }
        catch (Exception e)
        {
            Log.Write($"the Remote Desktop password setting could not be changed: {e.Message}");
            return "Windows did not allow that change. Try again.";
        }
    }

    // ───────── Windows ─────────

    [StructLayout(LayoutKind.Sequential)]
    struct ModalsInfo0
    {
        public uint MinPasswdLen;       // min_passwd_len
        public uint MaxPasswdAge;       // max_passwd_age (seconds, TIMEQ_FOREVER = never)
        public uint MinPasswdAge;       // min_passwd_age (seconds)
        public uint ForceLogoff;        // force_logoff
        public uint PasswordHistLen;    // password_hist_len
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ModalsInfo3
    {
        public uint LockoutDuration;            // lockout_duration (seconds)
        public uint LockoutObservationWindow;   // lockout_observation_window (seconds)
        public uint LockoutThreshold;           // lockout_threshold
    }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int NetUserModalsGet(string? servername, int level, out IntPtr bufptr);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int NetUserModalsSet(string? servername, int level, IntPtr buf, out int parmErr);

    [DllImport("netapi32.dll", ExactSpelling = true)]
    static extern int NetApiBufferFree(IntPtr buffer);
}
