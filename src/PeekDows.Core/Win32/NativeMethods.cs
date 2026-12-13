using System;
using System.Runtime.InteropServices;
using System.Text;

namespace PeekDows.Core.Win32;

public static class NativeMethods
{
    private const int GWL_STYLE = -16;
    private const int GWL_EXSTYLE = -20;
    internal const uint WS_POPUP = 0x80000000;
    internal const uint WS_CAPTION = 0x00C00000;
    internal const uint WS_THICKFRAME = 0x00040000;
    internal const uint WS_EX_TOPMOST = 0x00000008;
    internal const uint WS_EX_TOOLWINDOW = 0x00000080;
    internal const uint WS_EX_APPWINDOW = 0x00040000;
    internal const uint WS_EX_LAYERED = 0x00080000;
    internal const uint WS_EX_NOACTIVATE = 0x08000000;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetWindowPlacement(IntPtr hwnd, ref WINDOWPLACEMENT placement);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetWindowPlacement(IntPtr hwnd, in WINDOWPLACEMENT placement);

    public const int SWP_NOACTIVATE = 0x0010;
    public const int SWP_NOZORDER = 0x0004;
    public const int SWP_NOMOVE = 0x0002;
    public const int SWP_NOSIZE = 0x0001;
    public const int SWP_SHOWWINDOW = 0x0040;
    public const int SWP_NOSENDCHANGING = 0x0400;
    /// <summary>
    /// SetWindowPos returns without waiting for the target window's thread to process the
    /// move — i.e. a hung target cannot block the caller. Used for all placements so a slow
    /// or frozen app can never freeze PeekDows's UI thread during arrange.
    /// </summary>
    public const int SWP_ASYNCWINDOWPOS = 0x4000;

    public static readonly IntPtr HWND_TOP = IntPtr.Zero;
    public static readonly IntPtr HWND_TOPMOST = new(-1);
    public static readonly IntPtr HWND_NOTOPMOST = new(-2);

    public const int WM_HOTKEY = 0x0312;

    public const int MOD_ALT = 0x0001;
    public const int MOD_CONTROL = 0x0002;
    public const int MOD_SHIFT = 0x0004;
    public const int MOD_WIN = 0x0008;
    public const int VK_SPACE = 0x20;
    public const int VK_P = 0x50;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    public static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
    public static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll", EntryPoint = "GetClassNameW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    internal static extern int GetClassName(IntPtr hwnd, [Out] char[] buffer, int capacity);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", ExactSpelling = true, SetLastError = true)]
    private static extern uint GetWindowLong(IntPtr hwnd, int index);

    internal static bool TryGetWindowStyles(IntPtr hwnd, out uint style, out uint extendedStyle)
    {
        style = GetWindowLong(hwnd, GWL_STYLE);
        if (style == 0 && Marshal.GetLastPInvokeError() != 0)
        {
            extendedStyle = 0;
            return false;
        }

        extendedStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
        return extendedStyle != 0 || Marshal.GetLastPInvokeError() == 0;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    public const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    public static extern int DwmGetWindowAttribute(
        IntPtr hWnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr GetKeyboardLayout(uint idThread);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    public const int SW_SHOW = 5;
    public const int SW_RESTORE = 9;
    public const int SW_MAXIMIZE = 3;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    /// <summary>
    /// Non-blocking variant of <see cref="ShowWindow"/>: posts the command to the target
    /// thread's queue without waiting for it to be processed. Used for restoring minimised
    /// windows before placement/activation so a hung target cannot block the caller.
    /// </summary>
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    public static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    public const int VK_CONTROL = 0x11;
    public const int VK_MENU = 0x12;
    public const int VK_SHIFT = 0x10;
    public const int VK_LWIN = 0x5B;
    public const int VK_RWIN = 0x5C;
    public const int VK_LSHIFT = 0xA0;
    public const int VK_RSHIFT = 0xA1;
    public const int VK_LCONTROL = 0xA2;
    public const int VK_RCONTROL = 0xA3;
    public const int VK_LMENU = 0xA4;
    public const int VK_RMENU = 0xA5;

    [DllImport("user32.dll")]
    public static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    public static extern IntPtr WindowFromPoint(System.Drawing.Point pt);

    [DllImport("user32.dll")]
    public static extern IntPtr GetParent(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern IntPtr SetFocus(IntPtr hWnd);

    [DllImport("kernel32.dll")]
    public static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, IntPtr lpdwProcessId);

    /// <summary>
    /// Sends the specified message to a window, but returns (or fails) after the given
    /// timeout if the target thread is not pumping its message queue — i.e. the window is
    /// hung. Used by Directional Focus to detect unresponsive windows before attempting any
    /// blocking activation call (AttachThreadInput / SetForegroundWindow / SetFocus), so a
    /// frozen target can never freeze PeekDows's own UI thread.
    /// </summary>
    public const uint WM_NULL = 0x0000;

    /// <summary>Return without timing out even if the window is hung (treat as failure).</summary>
    public const uint SMTO_ABORTIFHUNG = 0x0002;

    /// <summary>Keep blocking for the full timeout even if the window responds later.</summary>
    public const uint SMTO_BLOCK = 0x0001;

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SendMessageTimeout(
        IntPtr hWnd,
        uint Msg,
        IntPtr wParam,
        IntPtr lParam,
        uint fuFlags,
        uint uTimeout,
        out IntPtr lpdwResult);

    // --- SendInput: used to send a benign ALT key pulse that "unlocks" the Windows
    // foreground lock without AttachThreadInput. Windows grants SetForegroundWindow to a
    // thread that has just synthesised input; pressing and releasing ALT is the canonical,
    // safe way to satisfy that condition. ---

    public const uint INPUT_KEYBOARD = 1;
    public const uint KEYEVENTF_KEYUP = 0x0002;
    // VK_MENU (ALT) is already declared above as int 0x12.

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    /// <summary>
    /// Legacy input synthesizer kept as a defensive fallback if <see cref="SendInput"/> fails.
    /// Internally modern Windows routes keybd_event through SendInput, but it tolerates a
    /// simpler call shape, so it is useful when a struct-size/alignment issue would otherwise
    /// block the ALT pulse entirely.
    /// </summary>
    [DllImport("user32.dll")]
    public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, IntPtr dwExtraInfo);

    // Canonical Win32 INPUT layout (28-byte union ⇒ 40 bytes total on x64: type(4) + pad(4)
    // + union(32)). The earlier declaration used LayoutKind.Explicit with a single KEYBDINPUT
    // field at offset 8, which produced a 28-byte struct — the wrong cbSize made SendInput
    // fail with ERROR_INVALID_PARAMETER, so the ALT pulse never unlocked the foreground lock.
    [StructLayout(LayoutKind.Sequential)]
    public struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    public struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamH;
    }

    // --- WH_KEYBOARD_LL: swallows the Ctrl+Shift chord completion while a
    // Directional Focus gesture is held so Windows never flips FR↔EN. ---
    public const int WH_KEYBOARD_LL = 13;
    public const int WM_KEYDOWN = 0x0100;
    public const int WM_KEYUP = 0x0101;
    public const int WM_SYSKEYDOWN = 0x0104;
    public const int WM_SYSKEYUP = 0x0105;

    public delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    public struct KBDLLHOOKSTRUCT
    {
        public int vkCode;
        public int scanCode;
        public int flags;
        public int time;
        public IntPtr dwExtraInfo;
    }

    // --- Modifier-edge journal + Shift resync + OS-state probe (additive only) ---
    public const int VK_CAPITAL = 0x14;

    [DllImport("user32.dll")]
    public static extern short GetKeyState(int nVirtKey);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetKeyboardState(byte[] lpKeyState);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetKeyboardState(byte[] lpKeyState);

    public const uint SPI_GETSTICKYKEYS = 0x000A;
    public const uint SKF_STICKYKEYSON = 0x0001;

    [StructLayout(LayoutKind.Sequential)]
    public struct STICKYKEYS
    {
        public uint cbSize;
        public uint dwFlags;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SystemParametersInfo(uint uiAction, uint uiParam, ref STICKYKEYS pvParam, uint fWinIni);

    /// <summary>
    /// WinMM multimedia control interface. Used by ArrangeSoundService to play the
    /// arrange-success chime (alias "peekdows_arrange"). Returns 0 on success.
    /// </summary>
    [DllImport("winmm.dll")]
    public static extern int mciSendString(string cmd, StringBuilder? ret, int retLen, IntPtr hwndCallback);

    // --- Window icons (used by WindowIconService): WM_GETICON → class icon → ExtractIconEx. ---
    // NOTE: GetClassLongPtr exists on 64-bit Windows only; PeekDows ships win-x64 only
    // (see installer/PeekDows.iss + scripts/publish-windows.ps1), so no 32/64 wrapper is needed.
    public const uint WM_GETICON = 0x7F;
    public const int ICON_SMALL2 = 2;
    public const int ICON_BIG = 1;
    public const int GCLP_HICONSM = -34;
    public const int GCLP_HICON = -14;

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SendMessage(IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern UIntPtr GetClassLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("shell32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    public static extern uint ExtractIconEx(string szFileName, int nIconIndex, IntPtr[]? phIconLarge, IntPtr[]? phIconSmall, uint nIcons);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DestroyIcon(IntPtr hIcon);
}
