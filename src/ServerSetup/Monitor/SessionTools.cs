using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SIRemote.Monitor;

/// <summary>
/// Thin wrappers around the Windows calls that act on a Remote Desktop session. All return false on failure, and none of them ever acts on
/// session 0 or on the session this program itself runs in.
/// </summary>
internal static class SessionTools
{
    static readonly int OwnSession = ReadOwnSession();

    /// <summary>WTSDisconnectSession: the person's programs keep running and they can reconnect.</summary>
    public static bool Disconnect(int sessionId)
    {
        if (!Allowed(sessionId)) return false;
        try
        {
            if (WTSDisconnectSession(IntPtr.Zero, sessionId, false)) return true;
            Log.Write($"session {sessionId} could not be disconnected (Windows error {Marshal.GetLastWin32Error()})");
        }
        catch (Exception e) { Log.Write($"disconnecting session {sessionId} failed: {e.Message}"); }
        return false;
    }

    /// <summary>WTSLogoffSession without waiting: the person is signed out and their programs close.</summary>
    public static bool LogOff(int sessionId)
    {
        if (!Allowed(sessionId)) return false;
        try
        {
            if (WTSLogoffSession(IntPtr.Zero, sessionId, false)) return true;
            Log.Write($"session {sessionId} could not be signed out (Windows error {Marshal.GetLastWin32Error()})");
        }
        catch (Exception e) { Log.Write($"signing out session {sessionId} failed: {e.Message}"); }
        return false;
    }

    /// <summary>
    /// A plain Windows message box in the session (the way SI Remote 1.5 showed messages). It stays until the person clicks OK, or closes by itself
    /// after <paramref name="timeoutSeconds"/> when that is more than 0 (2.6: messages to everyone). Never waits. False when Windows could not show it.
    /// </summary>
    internal static bool ShowMessage(int sessionId, string title, string text, int timeoutSeconds = 0)
    {
        if (!Allowed(sessionId)) return false;
        const int MbOk = 0, MbIconInformation = 0x40, MbTopmost = 0x40000;
        try
        {
            if (WTSSendMessageW(IntPtr.Zero, sessionId, title, title.Length * 2, text, text.Length * 2,
                    MbOk | MbIconInformation | MbTopmost, Math.Max(0, timeoutSeconds), out _, false))
                return true;
            Log.Write($"message box in session {sessionId} could not be shown (Windows error {Marshal.GetLastWin32Error()})");
        }
        catch (Exception e) { Log.Write($"message box in session {sessionId} failed: {e.Message}"); }
        return false;
    }

    static bool Allowed(int sessionId) => sessionId >= 1 && sessionId != OwnSession;

    static int ReadOwnSession()
    {
        try
        {
            using var me = Process.GetCurrentProcess();
            return me.SessionId;
        }
        catch (Exception) { return 0; }
    }

    [DllImport("wtsapi32.dll", SetLastError = true, ExactSpelling = true)]
    static extern bool WTSDisconnectSession(IntPtr server, int sessionId, bool wait);

    [DllImport("wtsapi32.dll", SetLastError = true, ExactSpelling = true)]
    static extern bool WTSLogoffSession(IntPtr server, int sessionId, bool wait);

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    static extern bool WTSSendMessageW(IntPtr server, int sessionId, string title, int titleBytes, string message, int messageBytes,
        int style, int timeoutSeconds, out int response, bool wait);
}
