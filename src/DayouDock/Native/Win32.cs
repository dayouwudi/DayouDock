using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace DayouDock.Native;

internal delegate nint WndProcDelegate(nint hWnd, uint msg, nint wParam, nint lParam);
internal delegate bool EnumWindowsProc(nint hWnd, nint lParam);
internal delegate void WinEventDelegate(nint hHook, uint evtType, nint hwnd, int idObject, int idChild, uint eventThread, uint eventTime);

[StructLayout(LayoutKind.Sequential)]
internal struct POINT { public int X; public int Y; public POINT(int x, int y) { X = x; Y = y; } }

[StructLayout(LayoutKind.Sequential)]
internal struct SIZE { public int Width; public int Height; public SIZE(int w, int h) { Width = w; Height = h; } }

[StructLayout(LayoutKind.Sequential)]
internal struct RECT
{
    public int Left, Top, Right, Bottom;
    public RECT(int left, int top, int right, int bottom) { Left = left; Top = top; Right = right; Bottom = bottom; }
    public readonly int Width => Right - Left;
    public readonly int Height => Bottom - Top;
    public static implicit operator System.Drawing.Rectangle(RECT r) => new(r.Left, r.Top, r.Width, r.Height);
}

[StructLayout(LayoutKind.Sequential)]
internal struct MSG { public nint Hwnd; public uint Message; public nint WParam; public nint LParam; public uint Time; public int X; public int Y; }

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct WNDCLASSEX
{
    public uint cbSize;
    public uint style;
    public nint lpfnWndProc;
    public int cbClsExtra;
    public int cbWndExtra;
    public nint hInstance;
    public nint hIcon;
    public nint hCursor;
    public nint hbrBackground;
    public nint lpszMenuName;
    public string lpszClassName;
    public nint hIconSm;
}

[StructLayout(LayoutKind.Sequential)]
internal struct CREATESTRUCT
{
    public nint lpCreateParams;
    public nint hInstance;
    public nint hMenu;
    public nint hwndParent;
    public int cy, cx, y, x, style;
    public nint lpszName;
    public nint lpszClass;
    public int dwExStyle;
}

[StructLayout(LayoutKind.Sequential)]
internal struct TRACKMOUSEEVENT { public uint cbSize; public uint dwFlags; public nint hwndTrack; public uint dwHoverTime; }

[StructLayout(LayoutKind.Sequential)]
internal struct MONITORINFO { public uint cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }

[StructLayout(LayoutKind.Sequential)]
internal struct BITMAPINFOHEADER
{
    public uint biSize;
    public int biWidth;
    public int biHeight;
    public ushort biPlanes;
    public ushort biBitCount;
    public uint biCompression;
    public uint biSizeImage;
    public int biXPelsPerMeter;
    public int biYPelsPerMeter;
    public uint biClrUsed;
    public uint biClrImportant;
}

[StructLayout(LayoutKind.Sequential)]
internal struct RGBQUAD { public byte rgbBlue, rgbGreen, rgbRed, rgbReserved; }

[StructLayout(LayoutKind.Sequential)]
internal struct BITMAPINFO { public BITMAPINFOHEADER bmiHeader; public RGBQUAD bmiColors; }

[StructLayout(LayoutKind.Sequential)]
internal struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

[StructLayout(LayoutKind.Sequential)]
internal struct BITMAP { public int bmType, bmWidth, bmHeight, bmWidthBytes; public ushort bmPlanes, bmBitsPixel; public nint bmBits; }

[StructLayout(LayoutKind.Sequential)]
internal struct DIBSECTION
{
    public BITMAP dsBm;
    public BITMAPINFOHEADER dsBmih;
    public uint dsBitfields0, dsBitfields1, dsBitfields2;
    public nint dshSection;
    public uint dsOffset;
}

[StructLayout(LayoutKind.Sequential)]
internal struct ACCENTPOLICY { public int AccentState, AccentFlags; public uint GradientColor; public int AnimationId; }

[StructLayout(LayoutKind.Sequential)]
internal struct WINDOWCOMPOSITIONATTRIBDATA { public int Attrib; public nint Data; public int SizeOfData; }

[StructLayout(LayoutKind.Sequential)]
internal struct APPBARDATA { public int cbSize; public nint hWnd; public uint uCallbackMessage, uEdge; public RECT rc; public nint lParam; }

/// <summary>What a process has committed and has in RAM. Only the commit charge is read (what Task Manager lists as "commit size").</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct PROCESS_MEMORY_COUNTERS
{
    public uint cbSize, PageFaultCount;
    public nint PeakWorkingSetSize, WorkingSetSize, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage, QuotaPeakNonPagedPoolUsage,
        QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct PAINTSTRUCT
{
    public nint hdc;
    public bool Erase;
    public RECT Paint;
    public bool Restore, IncUpdate;
    public fixed byte Reserved[32];
}

/// <summary>The fields of WINDOWPOS that DayouDock reads; the window procedure is handed a pointer to one.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct WINDOWPOS
{
    public nint hwnd, hwndInsertAfter;
    public int X, Y, CX, CY;
    public uint Flags;
}

/// <summary>Window messages DayouDock cares about.</summary>
internal static class WM
{
    public const uint CREATE = 0x0001, DESTROY = 0x0002, QUERYENDSESSION = 0x0011, CLOSE = 0x0010, ERASEBKGND = 0x0014,
        SHOWWINDOW = 0x0018, SETTINGCHANGE = 0x001A, ACTIVATEAPP = 0x001C, ENDSESSION = 0x0016, GETMINMAXINFO = 0x0024,
        TIMEZONECHANGE = 0x001D, TIMECHANGE = 0x001E,
        SETCURSOR = 0x0020, MOUSEACTIVATE = 0x0021, WINDOWPOSCHANGING = 0x0046, WINDOWPOSCHANGED = 0x0047, ACTIVATE = 0x0006, SETFOCUS = 0x0007, KILLFOCUS = 0x0008,
        CONTEXTMENU = 0x007B, DISPLAYCHANGE = 0x007E, NCCREATE = 0x0081, NCACTIVATE = 0x0086, NCHITTEST = 0x0084,
        TIMER = 0x0113, COMMAND = 0x0111, SYSCOMMAND = 0x0112, MOUSEMOVE = 0x0200, LBUTTONDOWN = 0x0201, LBUTTONUP = 0x0202,
        KEYDOWN = 0x0100, KEYUP = 0x0101, CHAR = 0x0102, PAINT = 0x000F, SIZE = 0x0005,
        LBUTTONDBLCLK = 0x0203, RBUTTONDOWN = 0x0204, RBUTTONUP = 0x0205, MBUTTONDOWN = 0x0207, MBUTTONUP = 0x0208,
        MOUSEWHEEL = 0x020A, CAPTURECHANGED = 0x0215, ENTERSIZEMOVE = 0x0231, EXITSIZEMOVE = 0x0232,
        MOUSEHOVER = 0x02A1, NCMOUSELEAVE = 0x02A2, MOUSELEAVE = 0x02A3,
        DPICHANGED = 0x02E0, DPICHANGED_BEFOREPARENT = 0x02E2, DPICHANGED_AFTERPARENT = 0x02E3,
        HOTKEY = 0x0312, THEMECHANGED = 0x031A, DWMCOMPOSITIONCHANGED = 0x031E, DWMCOLORIZATIONCOLORCHANGED = 0x0320,
        POWERBROADCAST = 0x0218, COPYDATA = 0x004A;
}

/// <summary>Window messages owned by DayouDock (>= WM_APP).</summary>
internal static class WM_APP
{
    public const uint Frame = 0x8000;      // render the next animation frame
    public const uint Tray = 0x8001;       // tray icon callback
    public const uint LoadIcon = 0x8003;   // fetch the next queued icon from the shell
    public const uint SystemChange = 0x8004; // theme / display / wallpaper / snapshot work deferred from sent messages
    public const uint Scan = 0x8005;       // enumerate application windows
    public const uint PickerApps = 0x8006; // the app list for the "add apps" sheet arrived
    public const uint PickerIcons = 0x8007; // entries of the "add apps" sheet that the reader thread has read
    public const uint ShowPicker = 0x8008;  // open the "add apps" sheet (development aid)
    public const uint PickerSnapshot = 0x8009; // save a picture of the sheet (development aid)
    public const uint DesktopOrder = 0x800A; // put our desktop back in its place in the order of windows
    public const uint DesktopApply = 0x800B; // show, hide or update our own desktop (deferred, so it never delays the dock's first frame)
    public const uint DesktopPicture = 0x800C; // a desktop window's picture, rendered on a thread
    public const uint ShowDock = 0x800D;        // a second start of DayouDock: show the dock, as the tray menu does
    public const uint DesktopFocus = 0x800E;    // our desktop is to take the focus over from the Windows taskbar
    public const uint WidgetTick = 0x800F;      // the minute of the widgets on our desktop, now (development aid)
    public const uint ZoneToggle = 0x8010;      // add a time zone to the world clock or take it out (development aid)
    // 0x8011 and 0x8012 belonged to the to-do list, which is gone; the numbers stay unused so that the rest keep theirs.
    public const uint CardHome = 0x8013;        // a card back to the top right of the screen: 0 the clock, 1 the calendar (development aid)
    public const uint PickerSearch = 0x8014;   // what the app sheet is to look for, as if typed in its search field (development aid)
    public const uint PickerLetter = 0x8015;   // a letter of the app sheet's index to jump to (development aid)
    public const uint ListItems = 0x8016;     // write what the dock shows right now, item by item and window by window, to the log (development aid)
    public const uint DesktopHandover = 0x8017; // a desktop window holds the focus: hand it on to the Windows desktop
    public const uint FilesEntries = 0x8018;    // entries of a scan of the files sheet, as they were found
    public const uint FilesDone = 0x8019;       // the scan of the files sheet has been through every folder
    public const uint ShowFiles = 0x801A;       // open the files sheet (development aid)
    public const uint FilesSnapshot = 0x801B;   // save a picture of the files sheet (development aid)
    public const uint FilesKey = 0x801C;        // a key pressed in the files sheet's list (development aid)
}

/// <summary>The handful of Win32 entry points DayouDock uses. Everything else stays managed.</summary>
internal static partial class Win32
{
    // --- styles and flags ---
    public const int WS_POPUP = unchecked((int)0x80000000);
    public const int WS_VISIBLE = 0x10000000;
    public const int WS_EX_TOPMOST = 0x00000008;
    public const int WS_EX_TRANSPARENT = 0x00000020;
    public const int WS_EX_TOOLWINDOW = 0x00000080;
    public const int WS_EX_LAYERED = 0x00080000;
    public const int WS_EX_NOREDIRECTIONBITMAP = 0x00200000;
    public const int WS_EX_NOACTIVATE = 0x08000000;

    public const int GWL_STYLE = -16, GWL_EXSTYLE = -20, GWLP_USERDATA = -21;
    public const string DockWindowClass = "DayouDock.LayeredWindow";
    public const int MA_NOACTIVATE = 1;
    public const int SW_HIDE = 0, SW_SHOWNOACTIVATE = 4, SW_SHOWNA = 8;
    public const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010, SWP_SHOWWINDOW = 0x0040, SWP_HIDEWINDOW = 0x0080;
    public const uint ULW_ALPHA = 0x00000002;
    public const uint TME_LEAVE = 0x00000002;
    public const uint MONITOR_DEFAULTTONEAREST = 0x00000002;
    public const uint SPI_GETWORKAREA = 0x0030;
    public const uint GR_GDIOBJECTS = 0, GR_USEROBJECTS = 1;
    public const uint SRCCOPY = 0x00CC0020, CAPTUREBLT = 0x40000000;
    public const int GW_HWNDNEXT = 2;                      // the window below this one in the order of windows
    public const int GW_HWNDPREV = 3;                     // the window above this one in the order of windows
    public const uint SC_MINIMIZE = 0xF020, SIZE_MINIMIZED = 1;

    public const int WCA_ACCENT_POLICY = 0x13;
    public const int ACCENT_DISABLED = 0, ACCENT_ENABLE_BLURBEHIND = 3, ACCENT_ENABLE_ACRYLICBLURBEHIND = 4, ACCENT_ENABLE_HOSTBACKDROP = 5;
    public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20, DWMWA_WINDOW_CORNER_PREFERENCE = 33, DWMWA_SYSTEMBACKDROP_TYPE = 38;
    public const int ABM_GETTASKBARPOS = 0x00000005;

    public static readonly nint HWND_TOP = 0, HWND_BOTTOM = 1, HWND_TOPMOST = -1, HWND_NOTOPMOST = -2;
    public static readonly nint IDC_ARROW = 32512, IDC_SIZEALL = 32646;   // the arrow; the four-way "move" one
    public const int VK_LBUTTON = 0x01;

    // --- user32 ---
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    internal static extern ushort RegisterClassExW(ref WNDCLASSEX lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    internal static extern bool UnregisterClassW(string lpClassName, nint hInstance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern nint CreateWindowExW(int dwExStyle, string lpClassName, string lpWindowName, int dwStyle, int x, int y, int nWidth, int nHeight, nint hWndParent, nint hMenu, nint hInstance, nint lpParam);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern nint BeginPaint(nint hWnd, out PAINTSTRUCT paint);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool EndPaint(nint hWnd, ref PAINTSTRUCT paint);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool InvalidateRect(nint hWnd, nint rect, bool erase);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern nint GetWindow(nint hWnd, int command);

    /// <summary>The window of the Windows desktop itself ("Progman"): the wallpaper and the desktop icons.</summary>
    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern nint GetShellWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern nint DefWindowProcW(nint hWnd, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern nint SetWindowTextW(nint hWnd, string text);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool DestroyWindow(nint hWnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern int GetMessageW(out MSG lpMsg, nint hWnd, uint min, uint max);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool GetWindowRect(nint hWnd, out RECT rect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern nint DispatchMessageW(ref MSG lpMsg);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern void PostQuitMessage(int nExitCode);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern bool PostMessageW(nint hWnd, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool ShowWindow(nint hWnd, int cmd);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    internal static extern bool UpdateLayeredWindow(nint hWnd, nint hdcDst, ref POINT pptDst, ref SIZE psize, nint hdcSrc, ref POINT pptSrc, uint crKey, ref BLENDFUNCTION pblend, uint dwFlags);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern nint GetDC(nint hWnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern int ReleaseDC(nint hWnd, nint hDC);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", ExactSpelling = true)]
    internal static extern nint GetWindowLongPtrW(nint hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", ExactSpelling = true)]
    internal static extern nint SetWindowLongPtrW(nint hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    internal static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool GetCursorPos(out POINT p);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    internal static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool AttachThreadInput(uint thread, uint threadToShareWith, bool attach);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern nint SetActiveWindow(nint hWnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool IsWindow(nint hWnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT e);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern nint LoadCursorW(nint hInstance, nint name);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern nint SetCursor(nint h);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    internal static extern bool SetWindowCompositionAttribute(nint hwnd, ref WINDOWCOMPOSITIONATTRIBDATA data);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool SetProcessDpiAwarenessContext(nint value);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern uint GetDpiForWindow(nint hwnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool SystemParametersInfoW(uint action, uint param, ref RECT pvParam, uint winIni);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern uint GetGuiResources(nint hProcess, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    internal static extern int MessageBoxW(nint hWnd, string text, string caption, uint type);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    internal static extern int SetWindowRgn(nint hWnd, nint hRgn, bool redraw);

    // --- gdi32 ---
    [DllImport("gdi32.dll", SetLastError = true, ExactSpelling = true)]
    internal static extern nint CreateDIBSection(nint hdc, ref BITMAPINFO bmi, uint usage, out nint bits, nint section, uint offset);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    internal static extern nint CreateCompatibleDC(nint hdc);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    internal static extern nint SelectObject(nint hdc, nint h);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    internal static extern bool DeleteObject(nint h);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    internal static extern bool DeleteDC(nint hdc);

    [DllImport("gdi32.dll", SetLastError = true, ExactSpelling = true)]
    internal static extern int GetObjectW(nint h, int c, out DIBSECTION pv);

    [DllImport("gdi32.dll", SetLastError = true, ExactSpelling = true)]
    internal static extern int GetObjectW(nint h, int c, out BITMAP pv);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    internal static extern nint CreateRoundRectRgn(int left, int top, int right, int bottom, int ellipseWidth, int ellipseHeight);

    [DllImport("gdi32.dll", SetLastError = true, ExactSpelling = true)]
    internal static extern int SetDIBitsToDevice(nint hdc, int xDest, int yDest, int width, int height, int xSrc, int ySrc, uint startScan, uint scanLines, nint bits, ref BITMAPINFO info, uint colorUse);

    [DllImport("gdi32.dll", SetLastError = true, ExactSpelling = true)]
    internal static extern bool BitBlt(nint hdc, int x, int y, int w, int h, nint hdcSrc, int x1, int y1, uint rop);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    internal static extern nint CreateCompatibleBitmap(nint hdc, int w, int h);

    // --- kernel32 ---
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern nint GetModuleHandleW(string? name);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    internal static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    internal static extern bool SetProcessWorkingSetSize(nint hProcess, nint min, nint max);

    [DllImport("psapi.dll", ExactSpelling = true, SetLastError = true)]
    internal static extern bool GetProcessMemoryInfo(nint process, out PROCESS_MEMORY_COUNTERS memory, uint size);

    // --- dwmapi ---
    [DllImport("dwmapi.dll", ExactSpelling = true)]
    internal static extern int DwmFlush();

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    internal static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int value, int size);

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    internal static extern int DwmGetColorizationColor(bool opaque, out uint color);

    // --- shell32 ---
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern nint SHAppBarMessage(uint msg, ref APPBARDATA data);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string name, nint bindCtx, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object item);

    /// <summary>Creates a shell item and queries it for <typeparamref name="T"/>. Throws on failure.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2050", Justification = "The trimmer keeps every member of these COM interfaces; verified against the published build.")]
    internal static T ShellItemFromParsingName<T>(string parsingName) where T : class
    {
        var iid = typeof(T).GUID;
        SHCreateItemFromParsingName(parsingName, 0, ref iid, out object item);
        return (T)item;
    }

    /// <summary>Blocks until the compositor presents the next frame. Used only while an animation is running.</summary>
    internal static void WaitVSync() => DwmFlush();

    /// <summary>Runs the message loop until WM_QUIT; returns its exit code.</summary>
    internal static int MessageLoop()
    {
        while (true)
        {
            int r = GetMessageW(out MSG msg, 0, 0, 0);
            if (r <= 0) return r == 0 ? (int)msg.WParam : -1;
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }
    }

    /// <summary>Work area (desktop minus taskbar) of the primary monitor, in physical pixels.</summary>
    internal static RECT PrimaryWorkArea()
    {
        RECT r = default;
        SystemParametersInfoW(SPI_GETWORKAREA, 0, ref r, 0);
        return r;
    }

    /// <summary>Edge the taskbar is docked to: 0 left, 1 top, 2 right, 3 bottom. Returns -1 when unknown.</summary>
    internal static int TaskbarEdge()
    {
        var abd = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>() };
        var r = SHAppBarMessage(ABM_GETTASKBARPOS, ref abd);
        return r == 0 ? -1 : (int)abd.uEdge;
    }

    internal static void ShowError(string text)
    {
        try { MessageBoxW(0, text, "DayouDock", 0x00000010); } catch { }
    }
}
