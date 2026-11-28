using System.Runtime.InteropServices;

namespace SIRemote.Monitor;

internal static class Native
{
    // ── CPU / memory ──
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    [StructLayout(LayoutKind.Sequential)]
    public struct MemoryStatusEx
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    public static MemoryStatusEx Memory()
    {
        var m = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        GlobalMemoryStatusEx(ref m);
        return m;
    }

    // ── Remote Desktop sessions ──
    public enum ConnectState { Active, Connected, ConnectQuery, Shadow, Disconnected, Idle, Listen, Reset, Down, Init }

    enum InfoClass { UserName = 5, DomainName = 7, ClientName = 10, SessionInfo = 24 }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SessionInfo1
    {
        public int SessionId;
        public IntPtr WinStationName;
        public ConnectState State;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WtsInfo
    {
        public ConnectState State;
        public int SessionId;
        public int IncomingBytes, OutgoingBytes, IncomingFrames, OutgoingFrames, IncomingCompressedBytes, OutgoingCompressedBytes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string WinStationName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 17)] public string Domain;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 21)] public string UserName;
        public long ConnectTime, DisconnectTime, LastInputTime, LogonTime, CurrentTime;
    }

    [DllImport("wtsapi32.dll", SetLastError = true)]
    static extern bool WTSEnumerateSessions(IntPtr server, int reserved, int version, out IntPtr info, out int count);

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool WTSQuerySessionInformationW(IntPtr server, int sessionId, InfoClass cls, out IntPtr buffer, out int bytes);

    [DllImport("wtsapi32.dll")]
    static extern void WTSFreeMemory(IntPtr memory);

    public sealed record WtsSession(int Id, string Station, ConnectState State, string User, string Domain, string Client,
        DateTime? LogonTime, DateTime? LastInput, DateTime? DisconnectTime);

    public static List<WtsSession> Sessions()
    {
        var list = new List<WtsSession>();
        if (!WTSEnumerateSessions(IntPtr.Zero, 0, 1, out var buf, out var count)) return list;
        try
        {
            var size = Marshal.SizeOf<SessionInfo1>();
            for (var i = 0; i < count; i++)
            {
                var s = Marshal.PtrToStructure<SessionInfo1>(buf + i * size);
                var user = QueryString(s.SessionId, InfoClass.UserName);
                if (string.IsNullOrEmpty(user)) continue;
                DateTime? logon = null, input = null, disc = null;
                if (WTSQuerySessionInformationW(IntPtr.Zero, s.SessionId, InfoClass.SessionInfo, out var p, out _) && p != IntPtr.Zero)
                {
                    try
                    {
                        var info = Marshal.PtrToStructure<WtsInfo>(p);
                        logon = FromFile(info.LogonTime);
                        input = FromFile(info.LastInputTime);
                        disc = FromFile(info.DisconnectTime);
                    }
                    finally { WTSFreeMemory(p); }
                }
                list.Add(new WtsSession(s.SessionId, Marshal.PtrToStringUni(s.WinStationName) ?? "", s.State, user,
                    QueryString(s.SessionId, InfoClass.DomainName), QueryString(s.SessionId, InfoClass.ClientName), logon, input, disc));
            }
        }
        finally { WTSFreeMemory(buf); }
        return list;
    }

    static string QueryString(int session, InfoClass cls)
    {
        if (!WTSQuerySessionInformationW(IntPtr.Zero, session, cls, out var p, out _) || p == IntPtr.Zero) return "";
        try { return Marshal.PtrToStringUni(p) ?? ""; }
        finally { WTSFreeMemory(p); }
    }

    static DateTime? FromFile(long ft)
    {
        if (ft <= 0) return null;
        try { return DateTime.FromFileTimeUtc(ft).ToLocalTime(); } catch { return null; }
    }
}
