using System.Runtime.InteropServices;
using System.Text;

namespace SIRemote.Workspace;

/// <summary>Win32 calls shared by the workspace shell, the taskbar and the notice windows.
/// Every signature is written out by hand (CharSet.Unicode for strings, explicit struct layout) so the build is predictable.</summary>
internal static class WsNative
{
    // ───────── sign out ─────────
    public const uint EWX_LOGOFF = 0x00000000;

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool ExitWindowsEx(uint uFlags, uint dwReason);

    /// <summary>Signs the current person out of Windows. Logged once; never throws.</summary>
    public static void SignOut()
    {
        try { Log.Write("workspace: signing the person out"); } catch { /* logging must never break sign-out */ }
        try { ExitWindowsEx(EWX_LOGOFF, 0); }
        catch (Exception e) { try { Log.Write($"workspace: sign-out call failed: {e.Message}"); } catch { } }
    }

    // ───────── end-session messages (never block shutdown) ─────────
    public const int WM_QUERYENDSESSION = 0x0011;
    public const int WM_ENDSESSION = 0x0016;

    // ───────── z-order ─────────
    public static readonly IntPtr HWND_BOTTOM = new(1);
    public static readonly IntPtr HWND_TOPMOST = new(-1);
    public const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOACTIVATE = 0x0010, SWP_NOZORDER = 0x0004, SWP_SHOWWINDOW = 0x0040;

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    public static void SendToBottom(IntPtr hWnd)
    {
        try { SetWindowPos(hWnd, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE); } catch { }
    }

    // ───────── window styles / enumeration ─────────
    public const int GWL_STYLE = -16, GWL_EXSTYLE = -20;
    public const long WS_EX_TOOLWINDOW = 0x00000080, WS_EX_APPWINDOW = 0x00040000;
    public const uint GW_OWNER = 4;
    public const int DWMWA_CLOAKED = 14;
    public const int SW_MINIMIZE = 6, SW_RESTORE = 9, SW_SHOW = 5;
    public const uint WM_GETICON = 0x007F;
    public const int ICON_SMALL2 = 2, ICON_BIG = 1;
    public const int GCLP_HICON = -14, GCLP_HICONSM = -34;

    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern int GetWindowTextLengthW(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("dwmapi.dll")]
    static extern int DwmGetWindowAttribute(IntPtr hWnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    static extern bool SetForegroundWindow(IntPtr hWnd);

    // Another program's window can be busy or hung. ShowWindow and SendMessage would then wait for it with no limit and freeze the
    // workspace (its only window thread), so the calls below only post the request or give up after a short time.
    [DllImport("user32.dll")]
    static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SendMessageTimeoutW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

    const uint SMTO_ABORTIFHUNG = 0x0002;

    /// <summary>WM_GETICON, but never waits longer than 200 ms and never waits for a program that is not responding. IntPtr.Zero when there is no answer.</summary>
    static IntPtr GetIcon(IntPtr h, int which) =>
        SendMessageTimeoutW(h, WM_GETICON, new IntPtr(which), IntPtr.Zero, SMTO_ABORTIFHUNG, 200, out var result) == IntPtr.Zero ? IntPtr.Zero : result;

    [DllImport("user32.dll", EntryPoint = "GetClassLongPtrW", SetLastError = true)]
    static extern IntPtr GetClassLongPtr(IntPtr hWnd, int nIndex);

    /// <summary>One top-level application window of this session.</summary>
    public readonly record struct AppWin(IntPtr Handle, string Title);

    /// <summary>The visible, ordinary top-level windows of this session, as the taskbar should show them.
    /// Excludes tool windows, owned windows, titleless and cloaked windows, our own windows and "Program Manager".</summary>
    public static List<AppWin> AppWindows()
    {
        var list = new List<AppWin>();
        uint self = (uint)Environment.ProcessId;
        try
        {
            EnumWindows((h, _) =>
            {
                try
                {
                    if (!IsWindowVisible(h)) return true;
                    long ex = GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64();
                    if ((ex & WS_EX_TOOLWINDOW) != 0 && (ex & WS_EX_APPWINDOW) == 0) return true;
                    if (GetWindow(h, GW_OWNER) != IntPtr.Zero) return true;
                    int len = GetWindowTextLengthW(h);
                    if (len <= 0) return true;
                    var sb = new StringBuilder(len + 2);
                    GetWindowTextW(h, sb, sb.Capacity);
                    var title = sb.ToString();
                    if (string.IsNullOrWhiteSpace(title) || title == "Program Manager") return true;
                    if (DwmGetWindowAttribute(h, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return true;
                    GetWindowThreadProcessId(h, out uint pid);
                    if (pid == self) return true;
                    list.Add(new AppWin(h, title));
                }
                catch { /* a window can vanish mid-enumeration */ }
                return true;
            }, IntPtr.Zero);
        }
        catch (Exception e) { try { Log.Write($"workspace: window list failed: {e.Message}"); } catch { } }
        return list;
    }

    public static IntPtr Foreground()
    {
        try { return GetForegroundWindow(); } catch { return IntPtr.Zero; }
    }

    /// <summary>Restores (if minimised) and brings a window to the front.</summary>
    public static void Activate(IntPtr h)
    {
        try
        {
            ShowWindowAsync(h, IsIconic(h) ? SW_RESTORE : SW_SHOW);
            SetForegroundWindow(h);
        }
        catch { }
    }

    public static void Minimize(IntPtr h)
    {
        try { ShowWindowAsync(h, SW_MINIMIZE); } catch { }
    }

    /// <summary>A copy of the window's own icon, or null. The caller owns and disposes the returned icon.</summary>
    public static Icon? WindowIcon(IntPtr h)
    {
        IntPtr hv = IntPtr.Zero;
        try
        {
            hv = GetIcon(h, ICON_SMALL2);
            if (hv == IntPtr.Zero) hv = GetIcon(h, ICON_BIG);
            if (hv == IntPtr.Zero) hv = GetClassLongPtr(h, GCLP_HICONSM);
            if (hv == IntPtr.Zero) hv = GetClassLongPtr(h, GCLP_HICON);
            if (hv == IntPtr.Zero) return null;
            using var shared = Icon.FromHandle(hv);        // does not own the handle
            return (Icon)shared.Clone();                   // an independent copy we may dispose
        }
        catch { return null; }
    }

    // ───────── application bar (taskbar reserves screen space) ─────────
    public const uint ABM_NEW = 0x00000000, ABM_REMOVE = 0x00000001, ABM_QUERYPOS = 0x00000002, ABM_SETPOS = 0x00000003;
    public const uint ABE_LEFT = 0, ABE_TOP = 1, ABE_RIGHT = 2, ABE_BOTTOM = 3;

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    // 64-bit layout: cbSize(4) + 4 pad + hWnd(8) + uCallbackMessage(4) + uEdge(4) + rc(16) + lParam(8) = 48 bytes.
    [StructLayout(LayoutKind.Sequential)]
    public struct APPBARDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public RECT rc;
        public IntPtr lParam;
    }

    [DllImport("shell32.dll")]
    public static extern UIntPtr SHAppBarMessage(uint dwMessage, ref APPBARDATA pData);

    // Explorer answers the app-bar messages above. In the workspace Explorer is not the shell, so nobody answers them and the screen
    // area that maximised programs may use never shrinks. The workspace therefore sets that area itself (what Explorer does for its taskbar).
    public const uint SPI_SETWORKAREA = 0x002F, SPIF_SENDCHANGE = 0x0002;

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    static extern bool SystemParametersInfoRect(uint uiAction, uint uiParam, ref RECT pvParam, uint fWinIni);

    /// <summary>Sets the part of the primary screen that maximised programs may use (for this session only). Never throws.</summary>
    public static void SetWorkArea(RECT area)
    {
        try { SystemParametersInfoRect(SPI_SETWORKAREA, 0, ref area, SPIF_SENDCHANGE); }
        catch (Exception e) { try { Log.Write($"workspace: could not set the work area: {e.Message}"); } catch { } }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern uint RegisterWindowMessageW(string lpString);
}
