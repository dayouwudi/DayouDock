using System.Drawing;
using System.Runtime.InteropServices;
using DayouDock.Native;

namespace DayouDock.Platform;

/// <summary>The Windows taskbar, seen as the "application desktop toolbar" it is registered as.</summary>
internal static class Taskbar
{
    private const uint ABM_GETSTATE = 0x00000004, ABM_SETSTATE = 0x0000000A;
    private const int ABS_AUTOHIDE = 0x00000001, ABS_ALWAYSONTOP = 0x00000002;

    /// <summary>True when the taskbar keeps out of sight until the pointer touches its edge of the screen.</summary>
    public static bool AutoHides()
    {
        var bar = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>() };
        return ((long)Win32.SHAppBarMessage(ABM_GETSTATE, ref bar) & ABS_AUTOHIDE) != 0;
    }

    /// <summary>
    /// Switches that on or off, the same way the taskbar's own setting does; Windows remembers it. It takes effect
    /// at once: the taskbar slides away or comes back.
    /// </summary>
    public static void SetAutoHide(bool enable)
    {
        var bar = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), lParam = enable ? ABS_AUTOHIDE | ABS_ALWAYSONTOP : ABS_ALWAYSONTOP };
        if (Win32.SHAppBarMessage(ABM_SETSTATE, ref bar) == 0) Log.Warn("the taskbar did not take the auto-hide setting");
    }

    /// <summary>
    /// The work area with room left for a taskbar that hides itself. Windows reports the whole screen while such a
    /// taskbar is away, but the dock must not sit where the taskbar slides in from: it would be covered every time
    /// the taskbar comes out. So that strip is taken off the work area, as if the taskbar were showing.
    /// </summary>
    public static Rectangle LeavingRoomForHiddenTaskbar(Rectangle workArea)
    {
        if (!AutoHides()) return workArea;
        int size = Thickness();
        if (size <= 0) return workArea;
        return Win32.TaskbarEdge() switch
        {
            0 => new Rectangle(workArea.Left + size, workArea.Top, Math.Max(0, workArea.Width - size), workArea.Height),
            1 => new Rectangle(workArea.Left, workArea.Top + size, workArea.Width, Math.Max(0, workArea.Height - size)),
            2 => new Rectangle(workArea.Left, workArea.Top, Math.Max(0, workArea.Width - size), workArea.Height),
            _ => new Rectangle(workArea.Left, workArea.Top, workArea.Width, Math.Max(0, workArea.Height - size)),
        };
    }

    /// <summary>How much of the screen the taskbar takes across its edge, in pixels (the same while it is away).</summary>
    private static int Thickness()
    {
        nint tray = Win32.FindWindowW("Shell_TrayWnd", null);
        if (tray == 0 || !Win32.GetWindowRect(tray, out RECT rect)) return 0;
        return Win32.TaskbarEdge() is 0 or 2 ? rect.Width : rect.Height;
    }

    /// <summary>Pixels a parked taskbar may still show: it leaves two at the edge, and a little slack for the end of its slide.</summary>
    private const int ParkedSliver = 4;

    /// <summary>
    /// Whether the taskbar is showing (its window anywhere but its parked position: out, or on its way out or in) or
    /// parked (a taskbar that hides itself leaves two pixels at the edge of the screen, the rest hanging beyond it).
    /// Null when there is no taskbar.
    /// </summary>
    public static bool? IsShowing(Rectangle screen)
    {
        nint tray = Win32.FindWindowW("Shell_TrayWnd", null);
        if (tray == 0 || !Win32.GetWindowRect(tray, out RECT rect)) return null;
        return rect.Top < screen.Bottom - ParkedSliver;
    }

    /// <summary>The taskbar's window, or zero when there is none.</summary>
    public static nint Window() => Win32.FindWindowW("Shell_TrayWnd", null);

    /// <summary>Whether a point of the screen lies on the taskbar's window — the strip it occupies while showing.</summary>
    public static bool Contains(Point point)
    {
        nint tray = Window();
        return tray != 0 && Win32.GetWindowRect(tray, out RECT rect) && ((Rectangle)rect).Contains(point);
    }

    /// <summary>
    /// Ends the flashing of a window, which is what a taskbar button demanding attention is: an application that is
    /// not in front calls FlashWindowEx on its window, the taskbar comes out of hiding to show the flashing button and
    /// stays out until the window is switched to (2026-12-22, Teams and WeChat did it while the user was in another
    /// window). A window that is not flashing is left as it is. The return value is not a sign of success: it says
    /// whether the window's title bar was in its active state before the call, whatever that means for a window that
    /// never flashed (2026-12-23). Which windows flash is known from the shell hook (DockApp.NoteFlash).
    /// </summary>
    public static bool StopFlashing(nint window)
    {
        var info = new Win32.FLASHWINFO { cbSize = (uint)Marshal.SizeOf<Win32.FLASHWINFO>(), hwnd = window, dwFlags = Win32.FLASHW_STOP };
        return Win32.FlashWindowEx(ref info);
    }

    /// <summary>
    /// Hides a window for a moment without touching its place, size, order or activation (see ShowInPlace), and
    /// shows it again where it was. A hidden window loses its taskbar button, and a taskbar that came out for a
    /// flashing button re-thinks its auto-hide when the button goes: hiding and showing the window for a moment is
    /// the only gentle way found to make such a taskbar go back (2026-12-22). The window is not activated, not
    /// restored, not raised; a minimized window stays minimized.
    /// </summary>
    public static bool HideInPlace(nint window) =>
        Win32.SetWindowPos(window, 0, 0, 0, 0, 0, Win32.SWP_HIDEWINDOW | Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);

    /// <summary>Shows a window hidden by <see cref="HideInPlace"/> again, where it was (never activates it).</summary>
    public static bool ShowInPlace(nint window) =>
        Win32.SetWindowPos(window, 0, 0, 0, 0, 0, Win32.SWP_SHOWWINDOW | Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);
}
