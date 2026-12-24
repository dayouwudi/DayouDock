using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using DayouDock.Config;
using DayouDock.Native;

namespace DayouDock.Platform;

/// <summary>
/// One monitor's own desktop: an ordinary window painted with the wallpaper, kept right above the Windows desktop
/// (and so over its icons) and below every other window. It gets no taskbar button and does not minimize. A click on
/// it takes the focus from no window; it holds the focus only when Windows hands it over, as it does when the last
/// other window was minimized or closed (see the note at the window's creation), and hands it straight on to the
/// Windows desktop (see HandTheFocusOn).
/// </summary>
internal sealed unsafe class DesktopWindow : IDisposable
{
    public const string ClassName = "DayouDock.Desktop";

    // The rendered monitor is kept for two seconds after the last paint (a window dragged across the desktop uncovers
    // it piece by piece): the paints of one such series copy, the next series renders again.
    private const int ReleaseDelayMs = 2000;
    private const nint ReleaseTimer = 1;
    private const nint FocusTimer = 2;   // one shot: look again whether the focus is free yet
    private int _focusTries;             // looks so far while a window is on its way down
    private const nint HandoverTimer = 3;   // one shot: did the taskbar stay in with the Windows desktop holding the focus?
    private const int HandoverCheckMs = 1500;
    // False once the Windows desktop proved unable to keep the taskbar in while holding the focus: from then on this
    // window keeps the focus, as it did before the handover existed (2026-12-24).
    private static bool s_shellHoldsTheFocus = true;

    private static readonly WndProcDelegate s_wndProc = WindowProc;   // rooted: the window class holds a raw pointer to it
    private static readonly uint s_taskbarCreated = Win32.RegisterWindowMessageW("TaskbarCreated");
    private static nint s_instance;
    private static bool s_registered;

    private readonly GCHandle _self;
    private Bitmap? _picture;       // the whole monitor as last rendered; owned by the window's thread
    private int _wanted;            // changes whenever another picture is wanted: what a thread rendered before is dropped
    private bool _rendering;        // a thread is rendering the picture
    private bool _shown;            // shown, or to be shown as soon as there is a picture to show
    private bool _ordering;         // a move made by AssertOrder itself must not be answered with another one
    private bool _disposed;

    public nint Handle { get; private set; }
    public Rectangle Bounds { get; private set; }
    /// <summary>The monitor this window covers, the way Windows names it.</summary>
    public string MonitorId { get; private set; }
    /// <summary>What is painted: the wallpaper Windows shows there, or the picture chosen for our own desktop.</summary>
    public Wallpaper.Info Info { get; private set; }
    public bool Visible { get; private set; }

    /// <summary>A right-click on the desktop, in screen coordinates.</summary>
    public Action<Point>? MenuRequested { get; set; }
    /// <summary>A held picture (the size of the monitor) has been let go: its memory is the dock's to hand back.</summary>
    public Action? PictureReleased { get; set; }

    public DesktopWindow(Wallpaper.Info info)
    {
        EnsureRegistered();
        MonitorId = info.MonitorId;
        Bounds = info.Monitor;
        Info = info;
        _self = GCHandle.Alloc(this);
        // Not "no activate": when the last other window is minimized or closed, Windows looks for the next window to
        // hand the focus to, and a desktop that refuses it is skipped. Windows then gives the focus to its taskbar,
        // which comes out and, holding the focus, never goes back in. This window takes the focus instead, so that
        // the taskbar stays where it was, and at once hands it on to the Windows desktop (HandTheFocusOn), which
        // keeps the taskbar in as well and, being the shell, lets what the user opens come to the front. A click on
        // this window still activates nothing (WM_MOUSEACTIVATE below).
        Handle = Win32.CreateWindowExW(Win32.WS_EX_TOOLWINDOW, ClassName, ClassName, Win32.WS_POPUP,
            Bounds.X, Bounds.Y, Bounds.Width, Bounds.Height, 0, 0, s_instance, GCHandle.ToIntPtr(_self));
        if (Handle == 0)
        {
            int error = Marshal.GetLastWin32Error();
            _self.Free();
            throw new Win32Exception(error, "CreateWindowExW failed.");
        }
    }

    /// <summary>Another picture, or the same one fitted differently. What is shown stays until the new one is ready.</summary>
    public void SetInfo(Wallpaper.Info info)
    {
        if (info == Info) return;
        Info = info;
        DropPicture();
        if (_shown) RenderOnThread();
    }

    /// <summary>Follows the monitor to where it is now (the display configuration changed).</summary>
    public void SetBounds(Rectangle bounds)
    {
        if (bounds == Bounds) return;
        Bounds = bounds;
        DropPicture();
        Win32.SetWindowPos(Handle, 0, bounds.X, bounds.Y, bounds.Width, bounds.Height, Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);
        if (_shown) RenderOnThread();
    }

    /// <summary>Shows the desktop as soon as its picture is painted: it never appears blank, and never flashes over other windows.</summary>
    public void Show()
    {
        if (Visible) return;
        _shown = true;
        if (_picture is not null) ShowPainted(); else RenderOnThread();
    }

    public void Hide()
    {
        _shown = false;
        if (!Visible) return;
        Win32.ShowWindow(Handle, Win32.SW_HIDE);
        Visible = false;
        DropPicture();
    }

    /// <summary>
    /// Puts the window right above the Windows desktop, which is the very bottom of the order of windows. Whatever
    /// lies on this desktop goes to the very bottom first: this window then goes below it, and the Windows desktop
    /// below that.
    /// </summary>
    public void AssertOrder()
    {
        const uint flags = Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE;
        OrderAsserted?.Invoke();
        _ordering = true;
        try
        {
            Win32.SetWindowPos(Handle, Win32.HWND_BOTTOM, 0, 0, 0, 0, flags);
            // The Windows desktop goes to the bottom: this window is then the one right above it.
            nint shell = Win32.GetShellWindow();
            if (shell != 0 && shell != Handle) Win32.SetWindowPos(shell, Win32.HWND_BOTTOM, 0, 0, 0, 0, flags);
        }
        finally { _ordering = false; }
    }

    /// <summary>
    /// This window is about to put itself at the very bottom (see <see cref="AssertOrder"/>): whatever lies on the
    /// desktop takes the chance to go to the bottom before it, ending up right above it.
    /// </summary>
    internal Action? OrderAsserted;

    /// <summary>
    /// True when nothing that shows lies between this window and the Windows desktop below it. That is how it should
    /// be; the log and the tests read it. (A minimized window sits down there too, where it shows nothing.)
    /// </summary>
    public bool IsAboveShell()
    {
        nint shell = Win32.GetShellWindow();
        for (nint below = Win32.GetWindow(Handle, Win32.GW_HWNDNEXT); below != 0; below = Win32.GetWindow(below, Win32.GW_HWNDNEXT))
        {
            if (below == shell) return true;
            if (Win32.IsWindowVisible(below) && !Win32.IsIconic(below)) return false;
        }
        return false;
    }

    private void ShowPainted()
    {
        AssertOrder();   // in place before it can be seen
        Win32.ShowWindow(Handle, Win32.SW_SHOWNOACTIVATE);
        Visible = true;
        Win32.InvalidateRect(Handle, 0, false);
        Log.Info($"own desktop: shown ({Bounds.Width}x{Bounds.Height} at {Bounds.X},{Bounds.Y}), above the Windows desktop: {IsAboveShell()}");
    }

    /// <summary>
    /// Has the picture rendered on a thread of its own. Decoding a wallpaper is a quarter of a second or more, which
    /// the dock's window, on the same thread, must not wait for. The result arrives as a message.
    /// </summary>
    private void RenderOnThread()
    {
        if (_rendering || _disposed) return;
        _rendering = true;
        int stamp = ++_wanted;
        Wallpaper.Info info = Info;
        Rectangle bounds = Bounds;
        var thread = new Thread(() =>
        {
            Bitmap? bitmap = null;
            var clock = Stopwatch.StartNew();
            try { bitmap = Wallpaper.Render(bounds, info, 1f, 0); }
            catch (Exception ex) { Log.Error(ex); }
            if (bitmap is null) { Win32.PostMessageW(Handle, WM_APP.DesktopPicture, 0, 0); return; }
            long ms = clock.ElapsedMilliseconds;
            if (ms >= 100) Log.Info($"own desktop: rendered {bounds.Width}x{bounds.Height} on a thread in {ms} ms");
            if (_disposed) { bitmap.Dispose(); return; }
            // The address travels in the message; the window takes the picture.
            Win32.PostMessageW(Handle, WM_APP.DesktopPicture, GCHandle.ToIntPtr(GCHandle.Alloc(new Picture(bitmap, stamp))), 0);
        }) { IsBackground = true, Name = "DayouDock.desktop" };
        thread.Start();
    }

    private void OnPicture(nint payload)
    {
        _rendering = false;
        if (payload == 0) return;
        var picture = (Picture)GCHandle.FromIntPtr(payload).Target!;
        if (picture.Stamp != _wanted || _disposed || !_shown) picture.Image.Dispose();
        else
        {
            DropPicture();
            _picture = picture.Image;
            if (Visible) Win32.InvalidateRect(Handle, 0, false);
            else ShowPainted();
        }
        // Meanwhile something else was asked for.
        if (_shown && _picture is null) RenderOnThread();
    }

    private void Paint()
    {
        nint dc = Win32.BeginPaint(Handle, out PAINTSTRUCT paint);
        try
        {
            if (_picture is null)
            {
                // Nothing to draw yet: what is on the window stays (a window that was behind another one still shows its
                // picture), and the next one is rendered.
                if (_shown) RenderOnThread();
                return;
            }
            var clock = Stopwatch.StartNew();
            // Only the part that was uncovered is copied.
            var part = new Rectangle(paint.Paint.Left, paint.Paint.Top, paint.Paint.Width, paint.Paint.Height);
            BitmapData data = _picture.LockBits(part, ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            try
            {
                // Straight to the window with GDI: GDI+ drawing onto a screen takes ten times as long.
                var bmi = new BITMAPINFO();
                bmi.bmiHeader.biSize = (uint)sizeof(BITMAPINFOHEADER);
                bmi.bmiHeader.biWidth = data.Width;
                bmi.bmiHeader.biHeight = -data.Height;   // negative: the first row in memory is the top one
                bmi.bmiHeader.biPlanes = 1;
                bmi.bmiHeader.biBitCount = 32;
                Win32.SetDIBitsToDevice(dc, part.X, part.Y, part.Width, part.Height, 0, 0, 0, (uint)part.Height, data.Scan0, ref bmi, 0);
            }
            finally { _picture.UnlockBits(data); }
            long ms = clock.ElapsedMilliseconds;
            if (ms >= 15) Log.Info($"own desktop: painted {part.Width}x{part.Height} of {Bounds.Width}x{Bounds.Height} in {ms} ms");
            // The picture stays for a paint that may follow right away, and is dropped when none does.
            Win32.SetTimer(Handle, ReleaseTimer, ReleaseDelayMs, 0);
        }
        catch (Exception ex) { Log.Error(ex); }
        finally { Win32.EndPaint(Handle, ref paint); }
    }

    private void DropPicture()
    {
        _wanted++;   // whatever a thread may still be rendering is no longer wanted
        if (Handle != 0) Win32.KillTimer(Handle, ReleaseTimer);
        if (_picture is null) return;
        _picture.Dispose();
        _picture = null;
        PictureReleased?.Invoke();
    }

    private sealed record Picture(Bitmap Image, int Stamp);

    /// <summary>
    /// Asks for the keyboard focus for this desktop, once nobody living holds it: a window is being minimized (or was
    /// closed) and Windows left the focus with it, with nothing showing, or handed it to its taskbar. Checked again
    /// shortly while the window is still on its way down; if another window takes the focus, that is that.
    /// </summary>
    private void AskForTheFocus()
    {
        Win32.KillTimer(Handle, FocusTimer);
        if (!FocusIsFree() && ++_focusTries < 6) { Win32.SetTimer(Handle, FocusTimer, 80, 0); return; }
        _focusTries = 0;
        if (FocusIsFree()) TakeTheFocus();
    }

    /// <summary>
    /// Takes the focus that nobody living holds. While the taskbar holds it, it never goes back in; a minimized window
    /// that holds it keeps taking keystrokes unseen. With this window holding it, keystrokes go nowhere and the taskbar
    /// stays in. The thread that held the focus has the say about it at that moment, so this thread shares its input
    /// for the two calls. Nothing else is touched.
    /// </summary>
    private void TakeTheFocus()
    {
        nint foreground = Win32.GetForegroundWindow();
        nint holder = foreground != 0 ? foreground : Win32.FindWindowW("Shell_TrayWnd", null);
        uint ours = Win32.GetCurrentThreadId();
        uint theirs = Win32.GetWindowThreadProcessId(holder, out _);
        bool attached = theirs != 0 && theirs != ours && Win32.AttachThreadInput(ours, theirs, true);
        bool taken = false, granted = false;
        try
        {
            granted = Win32.SetForegroundWindow(Handle);
            taken = Win32.GetForegroundWindow() == Handle;
            if (!taken)
            {
                Win32.SetActiveWindow(Handle);   // the other way round, through the shared input state
                taken = Win32.GetForegroundWindow() == Handle;
            }
        }
        finally { if (attached) Win32.AttachThreadInput(ours, theirs, false); }
        Log.Info($"own desktop: asked for the free focus: {taken} (request granted: {granted}; input shared with the thread that held it: {attached})");
    }

    /// <summary>
    /// Hands the focus on to the Windows desktop, which is how it is without this program: the shell is then the
    /// process in front, and a window that Windows opens on the user's behalf — Task Manager, Snagit's editor, an
    /// Explorer window — is allowed to come to the front. While this window holds the focus, no other process is
    /// (2026-12-24: each of those opened behind it and flashed instead, every time right after the last window had
    /// gone away). The taskbar stays in with the Windows desktop holding the focus, as it always did without this
    /// program; should it come out for it instead, the focus is taken back and never handed on again in this run.
    /// Called outside <see cref="TakeTheFocus"/>, from a message: the handover must not happen in the middle of that.
    /// </summary>
    private void HandTheFocusOn()
    {
        if (!s_shellHoldsTheFocus) return;
        nint shell = Win32.GetShellWindow();
        bool given = shell != 0 && Win32.SetForegroundWindow(shell) && Win32.GetForegroundWindow() == shell;
        Log.Info($"own desktop: handed the focus on to the Windows desktop: {given}");
        if (!given) return;
        // The Windows desktop must not have been raised over this one by that.
        if (!IsAboveShell())
        {
            AssertOrder();
            Log.Warn($"own desktop: the Windows desktop came up over this one when it took the focus; put back: {IsAboveShell()}");
        }
        Win32.SetTimer(Handle, HandoverTimer, HandoverCheckMs, 0);
    }

    /// <summary>Looks, a moment after the handover, whether the taskbar is still in; if it came out for the Windows desktop, this window takes the focus back.</summary>
    private void CheckTheHandover()
    {
        if (!s_shellHoldsTheFocus || !Taskbar.AutoHides()) return;
        Win32.GetCursorPos(out POINT p);
        bool showing = Taskbar.IsShowing(Bounds) == true && !Taskbar.Contains(new Point(p.X, p.Y)) && p.Y < Bounds.Bottom - 10;
        if (!showing) return;
        s_shellHoldsTheFocus = false;
        Log.Warn("own desktop: the taskbar came out for the Windows desktop; the focus is taken back and kept from now on");
        TakeTheFocus();
    }

    /// <summary>Whether no window that shows holds the focus: none, the taskbar, or one that was minimized.</summary>
    private static bool FocusIsFree()
    {
        nint foreground = Win32.GetForegroundWindow();
        return foreground == 0 || foreground == Win32.FindWindowW("Shell_TrayWnd", null) || Win32.IsIconic(foreground);
    }

    private static void EnsureRegistered()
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

    private nint? OnMessage(uint msg, nint wParam, nint lParam)
    {
        switch (msg)
        {
            case WM.ERASEBKGND: return 1;                        // it is all drawn in one go in WM_PAINT: no flicker
            case WM.PAINT: Paint(); return 0;
            case WM.MOUSEACTIVATE: return Win32.MA_NOACTIVATE;   // a click on the desktop must not take the focus from a window
            case WM.ACTIVATE when wParam != 0:
                Log.Info("own desktop: Windows handed it the focus (no other window is left in front)");
                Win32.PostMessageW(Handle, WM_APP.DesktopHandover, 0, 0);
                return 0;
            case WM.RBUTTONUP:
                Point p = LayeredWindow.MousePoint(lParam);
                MenuRequested?.Invoke(new Point(Bounds.X + p.X, Bounds.Y + p.Y));
                return 0;
            case WM.SYSCOMMAND when ((uint)wParam & 0xFFF0u) == Win32.SC_MINIMIZE: return 0;   // the desktop is never minimized
            case WM.SIZE when (uint)wParam == Win32.SIZE_MINIMIZED:   // minimized without being asked
                Log.Info("own desktop: was minimized from outside; shown again at once");
                Win32.ShowWindow(Handle, Win32.SW_SHOWNOACTIVATE);
                return 0;
            case WM.TIMER when wParam == ReleaseTimer:
                DropPicture();
                return 0;
            case WM_APP.DesktopPicture:
                OnPicture(wParam);
                return 0;
            case WM_APP.DesktopFocus:
                AskForTheFocus();
                return 0;
            case WM_APP.DesktopHandover:
                HandTheFocusOn();
                return 0;
            case WM.TIMER when wParam == FocusTimer:
                AskForTheFocus();   // the window that is being minimized: is the focus free yet?
                return 0;
            case WM.TIMER when wParam == HandoverTimer:
                Win32.KillTimer(Handle, HandoverTimer);
                CheckTheHandover();
                return 0;
            case WM.DESTROY:
                Visible = false;
                _shown = false;
                Win32.KillTimer(Handle, HandoverTimer);
                DropPicture();
                return 0;
        }

        // Something else moved this window in the order of windows. Later, outside that message, the order is put right.
        if (msg == WM.WINDOWPOSCHANGED && !_ordering && (((WINDOWPOS*)lParam)->Flags & Win32.SWP_NOZORDER) == 0)
            Win32.PostMessageW(Handle, WM_APP.DesktopOrder, 0, 0);
        // Explorer started again: the Windows desktop is a new window, somewhere else in the order.
        if (msg == WM_APP.DesktopOrder || (s_taskbarCreated != 0 && msg == s_taskbarCreated))
        {
            if (Visible && !_ordering)
            {
                AssertOrder();
                Log.Info($"own desktop: the order of windows was checked, this one is above the Windows desktop: {IsAboveShell()}");
            }
            return 0;
        }
        return null;
    }

    private static DesktopWindow? GetSelf(nint hwnd)
    {
        nint p = Win32.GetWindowLongPtrW(hwnd, Win32.GWLP_USERDATA);
        return p == 0 ? null : (DesktopWindow?)GCHandle.FromIntPtr(p).Target;
    }

    private static nint WindowProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        var self = GetSelf(hwnd);
        if (self is null)
        {
            if (msg != WM.NCCREATE) return Win32.DefWindowProcW(hwnd, msg, wParam, lParam);
            // lpCreateParams is the first field of CREATESTRUCT; read it by offset so trimming needs no field metadata.
            nint handle = Marshal.ReadIntPtr(lParam);
            var window = (DesktopWindow)GCHandle.FromIntPtr(handle).Target!;
            window.Handle = hwnd;
            Win32.SetWindowLongPtrW(hwnd, Win32.GWLP_USERDATA, handle);
            return 1;
        }

        nint? result;
        try
        {
            result = self.OnMessage(msg, wParam, lParam);
        }
        catch (Exception ex)
        {
            Log.Error(ex);
            result = null;
        }
        return result ?? Win32.DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (Handle != 0 && Win32.DestroyWindow(Handle)) Handle = 0;
        DropPicture();
        if (_self.IsAllocated) _self.Free();
    }
}

/// <summary>
/// Our own desktop: one <see cref="DesktopWindow"/> per monitor, painted with the Windows wallpaper or with a picture
/// of the user's choosing. The Windows desktop stays underneath, untouched: hiding or ending this shows it again.
/// </summary>
internal sealed class OwnDesktop : IDisposable
{
    private readonly AppConfig _config;
    private readonly List<DesktopWindow> _windows = new();
    private readonly WinEventDelegate _hookProc;      // rooted for as long as the hook exists
    private readonly WinEventDelegate _minimizeProc;
    private nint _hook;
    private nint _minimizeHook;

    /// <summary>A right-click on the desktop, in screen coordinates.</summary>
    public Action<Point>? MenuRequested { get; set; }
    /// <summary>One of the desktop's windows let go of its picture: the size of the monitor, once held.</summary>
    public Action? PictureReleased { get; set; }
    /// <summary>A window came to the front or is being minimized: what lies on the desktop may be covered or uncovered.</summary>
    public event Action? CoverMayHaveChanged;
    /// <summary>One of the desktop's windows is about to put itself back in place: whatever lies on it goes first (see DesktopWindow.AssertOrder).</summary>
    public event Action? OrderAsserted;

    private nint _lastForeground;   // the window that was in front before the taskbar was
    private long _lastTakeover;     // TickCount64 of the last try: the taskbar and the desktop must not trade the focus back and forth

    public OwnDesktop(AppConfig config)
    {
        _config = config;
        _hookProc = OnForeground;
        _minimizeProc = OnMinimizeStarted;
    }

    public bool Enabled => _config.Desktop.Enabled;
    public bool Shown => _windows.Count > 0;
    public IReadOnlyList<DesktopWindow> Windows => _windows;

    /// <summary>
    /// Shows the desktop, or takes it away, to match the configuration: one window per monitor, each painting what is
    /// configured. Safe to call again at any time: nothing is redone that is already right.
    /// </summary>
    public void Apply()
    {
        if (!Enabled) { Hide(); return; }
        List<Wallpaper.Info> monitors;
        try { monitors = Wallpaper.QueryAll(); }
        catch (Exception ex) { Log.Error($"own desktop: the monitors could not be read, hiding it: {ex.Message}"); Hide(); return; }

        var kept = new List<DesktopWindow>(monitors.Count);
        foreach (Wallpaper.Info monitor in monitors)
        {
            if (monitor.Monitor.Width <= 0 || monitor.Monitor.Height <= 0) continue;
            DesktopWindow? window = _windows.FirstOrDefault(w => w.MonitorId == monitor.MonitorId);
            if (window is null)
            {
                window = new DesktopWindow(Effective(monitor))
                {
                    MenuRequested = p => MenuRequested?.Invoke(p),
                    PictureReleased = () => PictureReleased?.Invoke(),
                    OrderAsserted = () => OrderAsserted?.Invoke(),
                };
                Log.Info($"own desktop: a window for monitor {monitor.MonitorId} at {monitor.Monitor.Left},{monitor.Monitor.Top} {monitor.Monitor.Width}x{monitor.Monitor.Height}");
            }
            else window.SetInfo(Effective(monitor));
            window.SetBounds(monitor.Monitor);
            kept.Add(window);
        }
        foreach (DesktopWindow gone in _windows.Where(w => !kept.Contains(w))) gone.Dispose();
        _windows.Clear();
        _windows.AddRange(kept);
        foreach (DesktopWindow window in _windows) window.Show();

        // From now on the Windows desktop being brought to the front is what asks for the order to be checked.
        if (_hook == 0 && _windows.Count > 0)
        {
            _hook = Win32.SetWinEventHook(Win32.EVENT_SYSTEM_FOREGROUND, Win32.EVENT_SYSTEM_FOREGROUND, 0, _hookProc, 0, 0, Win32.WINEVENT_OUTOFCONTEXT);
            _lastForeground = Win32.GetForegroundWindow();   // what is in front now is "the previous one" at the first event
        }
        // A window being minimized may be the last one in front: then the desktop asks for the focus (see OnMinimizeStarted).
        if (_minimizeHook == 0 && _windows.Count > 0)
            _minimizeHook = Win32.SetWinEventHook(Win32.EVENT_SYSTEM_MINIMIZESTART, Win32.EVENT_SYSTEM_MINIMIZESTART, 0, _minimizeProc, 0, 0, Win32.WINEVENT_OUTOFCONTEXT);
        DesktopSettings desktop = _config.Desktop;
        // A picture that cannot be found is not an error every time: the desktop shows the plain background colour then.
        if (desktop.Wallpaper == DesktopWallpaper.Picture && !string.IsNullOrEmpty(desktop.Path) && !File.Exists(desktop.Path))
            Log.Warn($"own desktop: the picture {desktop.Path} is not there; the desktop shows the plain background colour until another one is chosen");
        Log.Info($"own desktop: {_windows.Count} window(s) asked for, {(desktop.Wallpaper == DesktopWallpaper.Picture ? $"picture {desktop.Path} fitted {desktop.Fit}" : "the Windows wallpaper")}");
    }

    public void Hide()
    {
        foreach (DesktopWindow window in _windows) window.Dispose();
        _windows.Clear();
        if (_hook != 0) { Win32.UnhookWinEvent(_hook); _hook = 0; }
        if (_minimizeHook != 0) { Win32.UnhookWinEvent(_minimizeHook); _minimizeHook = 0; }
    }

    private void OnMinimizeStarted(nint hook, uint evt, nint hwnd, int idObject, int idChild, uint thread, uint time)
    {
        CoverMayHaveChanged?.Invoke();
        // The window of the monitor the pointer is on asks for the focus; it takes it only if the focus turns out to
        // be free (that window was the last one in front), see DesktopWindow.AskForTheFocus.
        Win32.GetCursorPos(out POINT p);
        DesktopWindow target = _windows.FirstOrDefault(w => w.Bounds.Contains(p.X, p.Y)) ?? _windows[0];
        Win32.PostMessageW(target.Handle, WM_APP.DesktopFocus, 0, 0);
    }

    /// <summary>
    /// What a monitor shows with our own desktop: the chosen picture and how it is fitted, or else the wallpaper
    /// Windows has there (<paramref name="windows"/>, as <see cref="Wallpaper.Query"/> tells it). The dock's glass
    /// is made from this too, so it always matches what is really behind it.
    /// </summary>
    public Wallpaper.Info Effective(Wallpaper.Info windows)
    {
        DesktopSettings desktop = _config.Desktop;
        if (!desktop.Enabled || desktop.Wallpaper != DesktopWallpaper.Picture || string.IsNullOrEmpty(desktop.Path)) return windows;
        return windows with { ImagePath = desktop.Path, Position = (int)desktop.Fit, Slideshow = false };
    }

    private void OnForeground(nint hook, uint evt, nint hwnd, int idObject, int idChild, uint thread, uint time)
    {
        // The Windows desktop was brought to the front (the user showed the desktop, or Explorer started again).
        // Until the order is put right it sits above ours.
        if (hwnd == 0) return;
        CoverMayHaveChanged?.Invoke();
        nint previous = _lastForeground;
        _lastForeground = hwnd;
        // The Windows desktop was brought to the front (the user showed the desktop, or Explorer started again).
        // Until the order is put right it sits above ours.
        if (Win32.GetShellWindow() == hwnd)
        {
            foreach (DesktopWindow window in _windows) Win32.PostMessageW(window.Handle, WM_APP.DesktopOrder, 0, 0);
            return;
        }
        // The taskbar is in front because the window that was in front went away (minimized or closed) while the
        // pointer is nowhere near the taskbar: Windows hands it the focus then, when no other window is left. A taskbar
        // that holds the focus never goes back in, so our desktop takes the focus over from it, as the Windows desktop
        // would have it (see DesktopWindow.TakeTheFocusOver). With the pointer on the taskbar, or the window in front
        // still there (Win+T, say), the user asked for it: nothing happens.
        if (hwnd != Win32.FindWindowW("Shell_TrayWnd", null) || _windows.Count == 0) return;
        bool wentAway = previous != 0 && (!Win32.IsWindow(previous) || Win32.IsIconic(previous));
        long now = Environment.TickCount64;
        if (!wentAway || now - _lastTakeover < 1000 || PointerOn(hwnd)) return;
        Log.Info("own desktop: Windows handed the focus to its taskbar because the window in front went away: the desktop asks for it instead");
        _lastTakeover = now;
        Win32.GetCursorPos(out POINT p);
        DesktopWindow target = _windows.FirstOrDefault(w => w.Bounds.Contains(p.X, p.Y)) ?? _windows[0];
        Win32.PostMessageW(target.Handle, WM_APP.DesktopFocus, 0, 0);
    }

    private static bool PointerOn(nint window)
    {
        if (!Win32.GetWindowRect(window, out RECT rect)) return true;
        Win32.GetCursorPos(out POINT p);
        rect = new RECT { Left = rect.Left - 2, Top = rect.Top - 2, Right = rect.Right + 2, Bottom = rect.Bottom + 2 };
        return p.X >= rect.Left && p.X < rect.Right && p.Y >= rect.Top && p.Y < rect.Bottom;
    }

    public void Dispose() => Hide();
}
