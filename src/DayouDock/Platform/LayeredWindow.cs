using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using DayouDock.Native;

namespace DayouDock.Platform;

/// <summary>Handles a window message. Return a non-null value to use it as the message result.</summary>
internal delegate nint? WindowMessageHandler(uint msg, nint wParam, nint lParam);

/// <summary>
/// A frameless, top-most window that never takes focus, with a per-pixel alpha surface drawn with GDI+
/// and presented atomically through UpdateLayeredWindow. Fully transparent pixels pass mouse input
/// through to whatever is underneath, so the window can be sized generously without blocking the desktop.
/// </summary>
internal sealed unsafe class LayeredWindow : IDisposable
{
    public const string ClassName = Win32.DockWindowClass;

    // Rooted for the lifetime of the process: the window class holds a raw pointer to it.
    private static readonly WndProcDelegate s_wndProc = WindowProc;
    private static nint s_instance;
    private static bool s_registered;

    private readonly GCHandle _self;
    private nint _hdcScreen, _hdcMem, _hBitmap, _hOldBitmap;
    private byte* _bits;
    private Bitmap? _surface;
    private bool _leaveTracked;
    private bool _disposed;
    private string _title = "";

    public nint Handle { get; private set; }
    public int Width { get; private set; }
    public int Height { get; private set; }
    public int Stride => Width * 4;
    public Rectangle Bounds { get; private set; }
    /// <summary>
    /// Whether this window is shown, as far as it knows: set by <see cref="Show"/> and <see cref="Hide"/>. It is a
    /// flag, not a query — an owner that has reason to doubt it compares it with <see cref="Win32.IsWindowVisible"/>
    /// (the edge strip does, see <c>EdgeStrip.Arm</c>).
    /// </summary>
    public bool Visible { get; internal set; }
    public byte* Bits => _bits;
    public float DpiScale => Handle == 0 ? 1f : Win32.GetDpiForWindow(Handle) / 96f;

    /// <summary>Window caption. Not shown anywhere; it lets tools tell the dock window from its edge strip, the cards and the panels.</summary>
    public string Title
    {
        get => _title;
        set
        {
            _title = value ?? "";
            ApplyTitle();
        }
    }

    public WindowMessageHandler? MessageHandler { get; set; }
    public Action? Destroyed { get; set; }

    /// <param name="title">Window caption. Not shown anywhere; it lets tools tell the dock window from its edge strip, the cards and the panels.</param>
    /// <param name="topmost">Above ordinary windows, as the dock is. A card on our own desktop is not (see WidgetWindow).</param>
    public LayeredWindow(int x, int y, int width, int height, string title = "", bool topmost = true)
    {
        EnsureRegistered();
        _self = GCHandle.Alloc(this);
        _hdcScreen = Win32.GetDC(0);
        Handle = Win32.CreateWindowExW(
            Win32.WS_EX_LAYERED | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE | (topmost ? Win32.WS_EX_TOPMOST : 0),
            ClassName, title, Win32.WS_POPUP, x, y, width, height, 0, 0, s_instance, GCHandle.ToIntPtr(_self));
        if (Handle == 0)
        {
            int error = Marshal.GetLastWin32Error();
            ReleaseResources();
            throw new Win32Exception(error, "CreateWindowExW failed.");
        }
        Bounds = new Rectangle(x, y, width, height);
        _title = title ?? "";
        ApplyTitle();
        CreateSurface(width, height);
    }

    private void ApplyTitle()
    {
        if (Handle != 0 && _title.Length > 0) Win32.SetWindowTextW(Handle, _title);
    }

    public static void EnsureRegistered()
    {
        if (s_registered) return;
        s_instance = Win32.GetModuleHandleW(null);
        var wc = new WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
            style = 0,
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(s_wndProc),
            hInstance = s_instance,
            hCursor = Win32.LoadCursorW(0, Win32.IDC_ARROW),
            lpszClassName = ClassName,
        };
        if (Win32.RegisterClassExW(ref wc) == 0)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "RegisterClassEx failed.");
        s_registered = true;
    }

    /// <summary>Starts a new frame: clears the surface to fully transparent and returns a GDI+ canvas over it.</summary>
    public Graphics BeginDraw(InterpolationMode interpolation = InterpolationMode.HighQualityBicubic)
    {
        var g = Graphics.FromImage(_surface!);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.InterpolationMode = interpolation;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        NativeMemory.Clear(_bits, (nuint)(Stride * Height));
        return g;
    }

    /// <summary>Presents the surface. <paramref name="constantAlpha"/> fades the whole window (255 = opaque).</summary>
    public void Present(byte constantAlpha = 255)
    {
        var dst = new POINT(Bounds.X, Bounds.Y);
        var size = new SIZE(Width, Height);
        var src = new POINT(0, 0);
        var blend = new BLENDFUNCTION { BlendOp = 0 /* AC_SRC_OVER */, SourceConstantAlpha = constantAlpha, AlphaFormat = 1 /* AC_SRC_ALPHA */ };
        Win32.UpdateLayeredWindow(Handle, _hdcScreen, ref dst, ref size, _hdcMem, ref src, 0, ref blend, Win32.ULW_ALPHA);
    }

    /// <summary>Copies the current surface into a standalone straight-alpha bitmap (diagnostics and previews).</summary>
    public Bitmap Snapshot()
    {
        using var view = new Bitmap(Width, Height, Stride, PixelFormat.Format32bppPArgb, (nint)_bits);
        return view.Clone(new Rectangle(0, 0, Width, Height), PixelFormat.Format32bppArgb);
    }

    /// <summary>Moves and resizes in one step. The surface is recreated, so draw and present afterwards.</summary>
    public void SetBounds(int x, int y, int width, int height)
    {
        if (width != Width || height != Height) CreateSurface(width, height);
        Bounds = new Rectangle(x, y, width, height);
        Present();
        ApplyTitle();
    }

    public void Show()
    {
        Present();
        Win32.ShowWindow(Handle, Win32.SW_SHOWNOACTIVATE);
        Visible = true;
    }

    public void Hide()
    {
        Win32.ShowWindow(Handle, Win32.SW_HIDE);
        Visible = false;
    }

    /// <summary>Re-asserts the top-most z-order (other top-most windows can push us down).</summary>
    public void BringToTop() =>
        Win32.SetWindowPos(Handle, Win32.HWND_TOPMOST, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);

    /// <summary>Client-area coordinates of a mouse message's lParam.</summary>
    public static Point MousePoint(nint lParam)
    {
        long v = lParam;
        return new Point((short)(v & 0xFFFF), (short)((v >> 16) & 0xFFFF));
    }

    private void CreateSurface(int width, int height)
    {
        DeleteSurface();
        var bmi = new BITMAPINFO();
        bmi.bmiHeader.biSize = (uint)sizeof(BITMAPINFOHEADER);
        bmi.bmiHeader.biWidth = width;
        bmi.bmiHeader.biHeight = -height; // top-down, matches GDI+'s row order
        bmi.bmiHeader.biPlanes = 1;
        bmi.bmiHeader.biBitCount = 32;
        _hBitmap = Win32.CreateDIBSection(_hdcScreen, ref bmi, 0, out nint bits, 0, 0);
        _hdcMem = Win32.CreateCompatibleDC(_hdcScreen);
        _hOldBitmap = Win32.SelectObject(_hdcMem, _hBitmap);
        _bits = (byte*)bits;
        Width = width;
        Height = height;
        _surface = new Bitmap(width, height, width * 4, PixelFormat.Format32bppPArgb, bits);
    }

    private unsafe void DeleteSurface()
    {
        _surface?.Dispose();
        _surface = null;
        if (_hdcMem != 0)
        {
            if (_hOldBitmap != 0) Win32.SelectObject(_hdcMem, _hOldBitmap);
            Win32.DeleteDC(_hdcMem);
            _hdcMem = 0;
        }
        if (_hBitmap != 0)
        {
            Win32.DeleteObject(_hBitmap);
            _hBitmap = 0;
        }
        _hOldBitmap = 0;
        _bits = null;
    }

    private void TrackLeave()
    {
        if (_leaveTracked) return;
        _leaveTracked = true;
        var tme = new TRACKMOUSEEVENT { cbSize = (uint)Marshal.SizeOf<TRACKMOUSEEVENT>(), dwFlags = Win32.TME_LEAVE, hwndTrack = Handle };
        if (!Win32.TrackMouseEvent(ref tme)) _leaveTracked = false;
    }

    private static LayeredWindow? GetSelf(nint hwnd)
    {
        nint p = Win32.GetWindowLongPtrW(hwnd, Win32.GWLP_USERDATA);
        return p == 0 ? null : (LayeredWindow?)GCHandle.FromIntPtr(p).Target;
    }

    private static nint WindowProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        var self = GetSelf(hwnd);
        if (self is null)
        {
            if (msg != WM.NCCREATE) return Win32.DefWindowProcW(hwnd, msg, wParam, lParam);
            // lpCreateParams is the first field of CREATESTRUCT; read it by offset so trimming needs no field metadata.
            var handle = GCHandle.FromIntPtr(Marshal.ReadIntPtr(lParam));
            var window = (LayeredWindow)handle.Target!;
            window.Handle = hwnd;
            Win32.SetWindowLongPtrW(hwnd, Win32.GWLP_USERDATA, Marshal.ReadIntPtr(lParam));
            return 1;
        }

        switch (msg)
        {
            case WM.NCCREATE: return 1;
            case WM.ERASEBKGND: return 1;
            case WM.MOUSEACTIVATE: return Win32.MA_NOACTIVATE; // clicking the dock must never steal focus
            case WM.MOUSEMOVE: self.TrackLeave(); break;
            case WM.MOUSELEAVE: self._leaveTracked = false; break;
            case WM.DESTROY:
                self.Visible = false;
                self.Destroyed?.Invoke();
                return 0;
        }

        nint? result;
        try
        {
            result = self.MessageHandler?.Invoke(msg, wParam, lParam);
        }
        catch (Exception ex)
        {
            Log.Error(ex);
            result = null;
        }
        return result ?? Win32.DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private void ReleaseResources()
    {
        DeleteSurface();
        if (_hdcScreen != 0)
        {
            Win32.ReleaseDC(0, _hdcScreen);
            _hdcScreen = 0;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (Handle != 0 && Win32.DestroyWindow(Handle)) Handle = 0;
        ReleaseResources();
        if (_self.IsAllocated) _self.Free();
    }
}
