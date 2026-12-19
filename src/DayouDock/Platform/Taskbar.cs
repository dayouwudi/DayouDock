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
}
