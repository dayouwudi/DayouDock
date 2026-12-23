using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text;

namespace DayouDock.Native;

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct NOTIFYICONDATA
{
    public uint cbSize;
    public nint hWnd;
    public uint uID;
    public uint uFlags;
    public uint uCallbackMessage;
    public nint hIcon;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
    public uint dwState;
    public uint dwStateMask;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
    public uint uTimeoutOrVersion;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
    public uint dwInfoFlags;
    public Guid guidItem;
    public nint hBalloonIcon;
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct SHELLEXECUTEINFO
{
    public int cbSize;
    public uint fMask;
    public nint hwnd;
    public string? lpVerb;
    public string lpFile;
    public string? lpParameters;
    public string? lpDirectory;
    public int nShow;
    public nint hInstApp;
    public nint lpIDList;
    public string? lpClass;
    public nint hkeyClass;
    public uint dwHotKey;
    public nint hIconOrMonitor;
    public nint hProcess;
}

[StructLayout(LayoutKind.Sequential)]
internal struct COPYDATASTRUCT { public nint dwData; public int cbData; public nint lpData; }

/// <summary>One row of the toolhelp process list: enough of it to walk from a process up to its ancestors.</summary>
[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct PROCESSENTRY32W
{
    public uint dwSize;
    public uint cntUsage;
    public uint th32ProcessID;
    public nint th32DefaultHeapID;
    public uint th32ModuleID;
    public uint cntThreads;
    public uint th32ParentProcessID;
    public int pcPriClassBase;
    public uint dwFlags;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
}

/// <summary>Win32 pieces beyond windowing: shell, menus, timers, window enumeration.</summary>
internal static partial class Win32
{
    // --- constants ---
    public const int GA_ROOTOWNER = 3, DWMWA_CLOAKED = 14;
    public const uint WM_COPYDATA = 0x004A, SMTO_NORMAL = 0x0000;
    public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    public const int SW_SHOWNORMAL = 1, SW_SHOW = 5, SW_MINIMIZE = 6, SW_RESTORE = 9;
    public const uint SEE_MASK_NOASYNC = 0x00000100, SEE_MASK_NOCLOSEPROCESS = 0x00000040;
    public const uint SMTO_ABORTIFHUNG = 0x0002;
    public const uint WM_GETICON = 0x007F, ICON_BIG = 1, ICON_SMALL2 = 2;
    public const int GCLP_HICON = -14, GCLP_HICONSM = -34;
    public const uint DI_NORMAL = 0x0003;
    public const uint TH32CS_SNAPPROCESS = 0x00000002;
    public const uint TPM_RIGHTBUTTON = 0x0002, TPM_NONOTIFY = 0x0080, TPM_RETURNCMD = 0x0100;
    public const uint MF_STRING = 0x0000, MF_POPUP = 0x0010, MF_SEPARATOR = 0x0800, MF_BYPOSITION = 0x0400;
    public const uint MF_UNCHECKED = 0x0000, MF_CHECKED = 0x0008, MF_ENABLED = 0x0000, MF_DISABLED = 0x0002;
    public const uint NIM_ADD = 0x0000, NIM_MODIFY = 0x0001, NIM_DELETE = 0x0002, NIM_SETVERSION = 0x0004;
    public const uint NIF_MESSAGE = 0x0001, NIF_ICON = 0x0002, NIF_TIP = 0x0004, NIF_INFO = 0x0010, NIF_SHOWTIP = 0x0080;
    public const uint NIIF_NONE = 0x0000, NIIF_INFO = 0x0001, NIIF_RESPECT_QUIET_TIME = 0x0080;
    public const uint NOTIFYICON_VERSION_4 = 3;
    public const uint NIN_SELECT = 0x0400, NIN_KEYSELECT = 0x0401, NIN_BALLOONUSERCLICK = 0x0405;
    public const uint EVENT_SYSTEM_FOREGROUND = 0x0003, EVENT_SYSTEM_MINIMIZESTART = 0x0016, EVENT_SYSTEM_MINIMIZEEND = 0x0017;
    public const uint EVENT_OBJECT_DESTROY = 0x8001, EVENT_OBJECT_SHOW = 0x8002, EVENT_OBJECT_HIDE = 0x8003,
        EVENT_OBJECT_LOCATIONCHANGE = 0x800B, EVENT_OBJECT_NAMECHANGE = 0x800C, EVENT_OBJECT_CLOAKED = 0x8017, EVENT_OBJECT_UNCLOAKED = 0x8018;
    public const uint WINEVENT_OUTOFCONTEXT = 0x0000, WINEVENT_SKIPOWNPROCESS = 0x0002;
    public const int OBJID_WINDOW = 0;
    public const uint SIGDN_NORMALDISPLAY = 0, SIGDN_PARENTRELATIVEEDITING = 0x80031001, SIGDN_FILESYSPATH = 0x80058000, SIGDN_DESKTOPABSOLUTEEDITING = 0x8004C000;
    public const int SM_CXSMICON = 49;

    // --- user32: windows & input ---
    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool EnumWindows(EnumWindowsProc callback, nint lParam);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool IsWindowVisible(nint hWnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool IsIconic(nint hWnd);

    /// <summary>WINDOWPLACEMENT: where a window goes when it is not minimized or maximized, even while it is minimized.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct WINDOWPLACEMENT
    {
        public int Length, Flags, ShowCmd;
        public POINT MinPosition, MaxPosition;
        public RECT NormalPosition;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool GetWindowPlacement(nint hWnd, ref WINDOWPLACEMENT placement);

    /// <summary>FLASHWINFO for FlashWindowEx; the size must be set before the call.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct FLASHWINFO
    {
        public uint cbSize;
        public nint hwnd;
        public uint dwFlags, uCount, dwTimeout;
    }

    /// <summary>FLASHW_STOP: ends a window's flashing (the taskbar button demanding attention); a window that is not flashing is left as it is.</summary>
    public const uint FLASHW_STOP = 0;

    /// <summary>
    /// HSHELL_FLASH, as the wParam of the message RegisterWindowMessage("SHELLHOOK") brings to a window registered
    /// with RegisterShellHookWindow: a window started to flash its button; lParam is that window. The SDK headers
    /// say 0x8000; what this Windows sends is 0x8006 (measured 2026-12-23, 26300).
    /// </summary>
    public const int HSHELL_FLASH = 0x8006;

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool FlashWindowEx(ref FLASHWINFO info);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern int GetWindowTextW(nint hWnd, StringBuilder text, int max);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern int GetWindowTextLengthW(nint hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern int GetClassNameW(nint hWnd, StringBuilder name, int max);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern nint GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool BringWindowToTop(nint hWnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern nint GetAncestor(nint hWnd, int flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern uint GetWindowThreadProcessId(nint hWnd, out uint processId);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern nint SetCapture(nint hWnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool ReleaseCapture();

    /// <summary>Whether a key or mouse button is down at this moment (its highest bit says so): asked of the system, not a hook.</summary>
    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern nuint SetTimer(nint hWnd, nint id, uint ms, nint callback);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool KillTimer(nint hWnd, nint id);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern nint GetPropW(nint hWnd, string name);

    // --- user32: menus ---
    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern nint CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern bool AppendMenuW(nint menu, uint flags, nint idNewItem, string? newItem);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool DestroyMenu(nint menu);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    internal static extern int TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint hwnd, nint extra);

    // --- user32: notifications ---
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern uint RegisterWindowMessageW(string message);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool RegisterShellHookWindow(nint hwnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool DeregisterShellHookWindow(nint hwnd);

    [DllImport("user32.dll", SetLastError = true, ExactSpelling = true)]
    internal static extern nint SetWinEventHook(uint eventMin, uint eventMax, nint module, WinEventDelegate callback, uint processId, uint threadId, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool UnhookWinEvent(nint hook);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern int GetSystemMetrics(int index);

    // --- dwmapi ---
    [DllImport("dwmapi.dll", ExactSpelling = true)]
    internal static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out int value, int size);

    // --- kernel32 ---
    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    internal static extern nint OpenProcess(uint access, bool inheritHandle, uint processId);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    internal static extern bool CloseHandle(nint handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    internal static extern bool QueryFullProcessImageNameW(nint process, uint flags, StringBuilder name, ref uint size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern int GetApplicationUserModelId(nint process, ref uint length, StringBuilder appId);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    internal static extern uint GetProcessId(nint process);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    internal static extern nint CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern bool Process32FirstW(nint snapshot, ref PROCESSENTRY32W entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern bool Process32NextW(nint snapshot, ref PROCESSENTRY32W entry);

    // --- user32: monitors, misc ---
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern nint FindWindowW(string className, string? windowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    internal static extern nint SendMessageTimeoutW(nint hWnd, uint msg, nint wParam, ref COPYDATASTRUCT lParam, uint flags, uint timeout, out nint result);

    /// <summary>The plain variant: asks a window of another process for something small without waiting forever.</summary>
    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    internal static extern nint SendMessageTimeoutW(nint hWnd, uint msg, nint wParam, nint lParam, uint flags, uint timeout, out nint result);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern nint GetClassLongPtrW(nint hWnd, int index);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool DrawIconEx(nint hdc, int x, int y, nint icon, int width, int height, uint step, nint brush, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    internal struct ICONINFO { public bool fIcon; public int xHotspot, yHotspot; public nint hbmMask, hbmColor; }

    /// <summary>The two bitmaps behind an icon handle. The color one says how large the icon really is.</summary>
    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    internal static extern bool GetIconInfo(nint icon, out ICONINFO info);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern nint MonitorFromWindow(nint hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern bool GetMonitorInfoW(nint monitor, ref MONITORINFO info);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool DestroyIcon(nint icon);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern short GetKeyState(int key);

    // --- shell32 ---
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern bool ShellExecuteExW(ref SHELLEXECUTEINFO info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern bool Shell_NotifyIconW(uint message, ref NOTIFYICONDATA data);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHGetNameFromIDList(nint pidl, uint sigdnName, out nint name);

    [DllImport("ole32.dll", ExactSpelling = true)]
    internal static extern void CoTaskMemFree(nint ptr);

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetDesktopFolder(out IShellFolder folder);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHParseDisplayName(string name, nint bindCtx, out nint pidl, uint attributesIn, out uint attributesOut);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern nint CoTaskMemAlloc(nuint size);

    [DllImport("ole32.dll", ExactSpelling = true)]
    internal static extern int CoInitializeEx(nint reserved, uint model);

    [DllImport("ole32.dll", ExactSpelling = true)]
    internal static extern void CoUninitialize();

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHCreateItemFromIDList(nint pidl, ref Guid iid, out nint item);

    /// <summary>Creates the shell item for an absolute ID list and queries it for <typeparamref name="T"/>. Throws on failure.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2050", Justification = "The trimmer keeps every member of these COM interfaces; verified against the published build.")]
    internal static T ShellItemFromIDList<T>(nint pidl) where T : class
    {
        Guid iid = typeof(T).GUID;
        int hr = SHCreateItemFromIDList(pidl, ref iid, out nint raw);
        if (hr < 0 || raw == 0) throw new COMException("SHCreateItemFromIDList failed", hr);
        try { return (T)Marshal.GetObjectForIUnknown(raw); }
        finally { Marshal.Release(raw); }
    }

    /// <summary>
    /// Opens a shell folder by parsing name (a path, or "shell:Something"): the classic way to reach virtual folders.
    /// Also returns the folder's own absolute ID list, to be freed with <see cref="CoTaskMemFree"/>; the ID lists its
    /// enumerator hands out are relative to it.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2050", Justification = "The trimmer keeps every member of these COM interfaces; verified against the published build.")]
    internal static (IShellFolder Folder, nint AbsolutePidl) OpenShellFolder(string parsingName, Action<string>? trace = null)
    {
        int hr = SHGetDesktopFolder(out IShellFolder desktop);
        trace?.Invoke($"SHGetDesktopFolder hr=0x{hr:X8}");
        if (hr < 0) throw new COMException("SHGetDesktopFolder failed", hr);
        try
        {
            hr = SHParseDisplayName(parsingName, 0, out nint pidl, 0, out _);
            trace?.Invoke($"SHParseDisplayName('{parsingName}') hr=0x{hr:X8} pidl=0x{pidl:X}");
            if (hr < 0) throw new COMException("SHParseDisplayName failed", hr);
            try
            {
                Guid iid = typeof(IShellFolder).GUID;
                hr = desktop.BindToStorage(pidl, 0, ref iid, out nint raw);
                trace?.Invoke($"BindToStorage hr=0x{hr:X8} raw=0x{raw:X}");
                if (hr < 0 || raw == 0) throw new COMException("BindToStorage failed", hr);
                var folder = (IShellFolder)Marshal.GetObjectForIUnknown(raw);
                Marshal.Release(raw);
                return (folder, pidl);
            }
            catch { CoTaskMemFree(pidl); throw; }
        }
        finally { Marshal.ReleaseComObject(desktop); }
    }

    /// <summary>
    /// Makes an ID list absolute by prefixing its parent's. An ID list is a chain of length-prefixed blocks that ends with
    /// an empty one, so joining is plain byte work. The result is to be freed with <see cref="CoTaskMemFree"/>.
    /// </summary>
    internal static unsafe nint Combine(nint parentPidl, nint childPidl)
    {
        int parentLength = PidlSize(parentPidl) - 2;   // everything but the parent's terminator
        int childLength = PidlSize(childPidl);
        nint result = CoTaskMemAlloc((nuint)(parentLength + childLength));
        if (result == 0) return 0;
        Buffer.MemoryCopy((void*)parentPidl, (void*)result, (nuint)parentLength, (nuint)parentLength);
        Buffer.MemoryCopy((void*)childPidl, (byte*)result + parentLength, (nuint)childLength, (nuint)childLength);
        return result;
    }

    /// <summary>Byte length of an ID list, terminator included. Each block starts with its own size, length field included.</summary>
    private static unsafe int PidlSize(nint pidl)
    {
        byte* p = (byte*)pidl;
        int total = 0;
        while (true)
        {
            ushort block = *(ushort*)p;
            if (block == 0) return total + 2;   // the terminator is two zero bytes
            p += block;
            total += block;
        }
    }

    /// <summary>A shell name for an ID list: display text, file path or parsing name, depending on <paramref name="kind"/> (SIGDN_*). Null when it has none.</summary>
    internal static string? NameFromIDList(nint pidl, uint kind = SIGDN_DESKTOPABSOLUTEEDITING)
    {
        if (pidl == 0 || SHGetNameFromIDList(pidl, kind, out nint p) != 0 || p == 0) return null;
        try { return Marshal.PtrToStringUni(p); }
        finally { CoTaskMemFree(p); }
    }
}
