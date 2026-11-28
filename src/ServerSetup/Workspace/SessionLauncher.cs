using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SIRemote.Workspace;

/// <summary>
/// Starts a program inside a Remote Desktop session as the signed-in person (not as SYSTEM), finds and ends that session's
/// processes, and signs a session off. Only SYSTEM can do this, so it lives in the monitor. See docs/CONTRACT-1.6-windows.md §5.
/// </summary>
internal static class SessionLauncher
{
    // ── tokens and process creation ──
    [DllImport("wtsapi32.dll", SetLastError = true)]
    static extern bool WTSQueryUserToken(uint sessionId, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool DuplicateTokenEx(IntPtr existingToken, uint desiredAccess, IntPtr tokenAttributes,
        int impersonationLevel, int tokenType, out IntPtr newToken);

    [DllImport("userenv.dll", SetLastError = true)]
    static extern bool CreateEnvironmentBlock(out IntPtr environment, IntPtr token, bool inherit);

    [DllImport("userenv.dll", SetLastError = true)]
    static extern bool DestroyEnvironmentBlock(IntPtr environment);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateProcessAsUserW(IntPtr token, string? applicationName, string? commandLine,
        IntPtr processAttributes, IntPtr threadAttributes, bool inheritHandles, uint creationFlags,
        IntPtr environment, string? currentDirectory, ref StartupInfo startupInfo, out ProcessInformation processInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr handle);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    static extern bool WTSLogoffSession(IntPtr server, int sessionId, bool wait);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct StartupInfo
    {
        public int Cb;
        public string? Reserved;
        public string? Desktop;
        public string? Title;
        public int X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        public short ShowWindow, Reserved2;
        public IntPtr Reserved2Ptr;
        public IntPtr StdInput, StdOutput, StdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ProcessInformation
    {
        public IntPtr Process;
        public IntPtr Thread;
        public int ProcessId;
        public int ThreadId;
    }

    const uint MaximumAllowed = 0x02000000;
    const int SecurityImpersonation = 2;     // SECURITY_IMPERSONATION_LEVEL
    const int TokenPrimary = 1;              // TOKEN_TYPE
    const uint CreateUnicodeEnvironment = 0x00000400;

    /// <summary>
    /// Starts <paramref name="exe"/> with <paramref name="args"/> in the given session, running as the person signed in there.
    /// Returns the new process id, or 0 when it could not be started (no interactive token, launch refused, …). Never throws.
    /// </summary>
    public static int StartAsUser(int sessionId, string exe, string args)
    {
        var token = IntPtr.Zero;
        var primary = IntPtr.Zero;
        var env = IntPtr.Zero;
        var haveEnv = false;
        var pi = new ProcessInformation();
        try
        {
            if (!WTSQueryUserToken((uint)sessionId, out token) || token == IntPtr.Zero)
                return 0; // no interactive user token for this session (signed out, or a service session)

            if (!DuplicateTokenEx(token, MaximumAllowed, IntPtr.Zero, SecurityImpersonation, TokenPrimary, out primary) || primary == IntPtr.Zero)
                return 0;

            haveEnv = CreateEnvironmentBlock(out env, primary, false); // the person's own environment; failure is not fatal

            var commandLine = $"\"{exe}\" {args}".TrimEnd();
            var startup = new StartupInfo { Cb = Marshal.SizeOf<StartupInfo>(), Desktop = @"winsta0\default" };
            var workingDir = Path.GetDirectoryName(exe);

            var ok = CreateProcessAsUserW(primary, exe, commandLine, IntPtr.Zero, IntPtr.Zero, false,
                CreateUnicodeEnvironment, haveEnv ? env : IntPtr.Zero, workingDir, ref startup, out pi);
            if (!ok)
            {
                Log.Write($"could not start {Path.GetFileName(exe)} in session {sessionId}: Win32 error {Marshal.GetLastWin32Error()}");
                return 0;
            }
            return pi.ProcessId;
        }
        catch (Exception e)
        {
            Log.Write($"could not start {Path.GetFileName(exe)} in session {sessionId}: {e.Message}");
            return 0;
        }
        finally
        {
            if (pi.Thread != IntPtr.Zero) CloseHandle(pi.Thread);
            if (pi.Process != IntPtr.Zero) CloseHandle(pi.Process);
            if (haveEnv && env != IntPtr.Zero) DestroyEnvironmentBlock(env);
            if (primary != IntPtr.Zero) CloseHandle(primary);
            if (token != IntPtr.Zero) CloseHandle(token);
        }
    }

    /// <summary>The processes of one session with the given image name. The caller disposes them.</summary>
    public static List<Process> FindProcesses(int sessionId, string imageName)
    {
        var list = new List<Process>();
        foreach (var p in Process.GetProcessesByName(NameOnly(imageName)))
        {
            try
            {
                if (p.SessionId == sessionId) list.Add(p);
                else p.Dispose();
            }
            catch { try { p.Dispose(); } catch { } }
        }
        return list;
    }

    /// <summary>Ends every process of one session with the given image name (only those processes, never the programs they started). Never throws.</summary>
    public static void KillInSession(int sessionId, string imageName)
    {
        foreach (var p in FindProcesses(sessionId, imageName))
        {
            using (p)
            {
                try { p.Kill(); }
                catch (Exception e) { Log.Write($"could not end {imageName} (pid {Safe(() => p.Id)}) in session {sessionId}: {e.Message}"); }
            }
        }
    }

    /// <summary>Ends one process by id (not the programs it started: a person's open work must survive). Never throws.</summary>
    public static void KillPid(int pid)
    {
        try { using var p = Process.GetProcessById(pid); p.Kill(); }
        catch { /* already gone */ }
    }

    /// <summary>Signs a session off (WTSLogoffSession, no wait). Returns false on failure. Never throws.</summary>
    public static bool LogOff(int sessionId)
    {
        try { return WTSLogoffSession(IntPtr.Zero, sessionId, false); }
        catch (Exception e) { Log.Write($"could not sign out session {sessionId}: {e.Message}"); return false; }
    }

    /// <summary>All processes with the given image name, grouped by their session id. Used to find the workspace shell cheaply.</summary>
    public static Dictionary<int, List<int>> ProcessesBySession(string imageName)
    {
        var map = new Dictionary<int, List<int>>();
        foreach (var p in Process.GetProcessesByName(NameOnly(imageName)))
        {
            using (p)
            {
                try
                {
                    var sid = p.SessionId;
                    if (!map.TryGetValue(sid, out var l)) map[sid] = l = new List<int>();
                    l.Add(p.Id);
                }
                catch { /* exited */ }
            }
        }
        return map;
    }

    static string NameOnly(string imageName) =>
        imageName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? imageName[..^4] : imageName;

    static int Safe(Func<int> f) { try { return f(); } catch { return 0; } }
}
