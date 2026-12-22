using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using DayouDock.Config;
using DayouDock.Native;
using DayouDock.Platform;

namespace DayouDock.Dock;

/// <summary>
/// The strip along the screen's edge that calls the dock in while it is hidden (a window covers it, or the mode is edge
/// hiding). It is as long as the dock and lies right under it, a few pixels thick, and it hugs the edge of the
/// screen itself: along the bottom it lies over the sliver a hidden taskbar leaves there, so a pointer touching
/// the bottom edge anywhere under the dock reaches the dock and not the taskbar — the taskbar keeps the edge
/// beyond the dock's two ends (the user asked for exactly this on 2026-12-21: under the dock only the dock, the
/// rest of the edge for the taskbar). Nothing is to be seen of it: a layered window whose picture is at an opacity of 1/255, which the eye cannot
/// make out but the pointer can touch (a pixel with no opacity at all would let the pointer through to what lies
/// below). A pointer that comes into the strip and is still there DwellMs later brings the dock out; one passing
/// along the edge is gone before then. While the dock is out for the pointer the strip stays, so the pointer may rest
/// on the edge without bringing the taskbar out, and the dock does not go back under it.
/// A window of its own, on top and never activating, like the dock. The only thing timed in it is the dwell, a
/// one-shot timer that stops when it has fired or the pointer has gone; otherwise it costs nothing.
/// </summary>
internal sealed unsafe class EdgeStrip : IDisposable
{
    private const float Thickness = 4;      // DIPs: from the screen's edge inward. Over the taskbar's sliver, and no more: the edge of a window is a place the pointer often rests
    private const float LeastLength = 240;  // DIPs: however short the dock is, this much of the edge feels the pointer
    private const int DwellMs = 120;        // the pointer must be in the strip this long: a pass along the edge is shorter
    private const nint DwellTimer = 1;

    private readonly LayeredWindow _window;
    private bool _placed;
    private bool _waiting;      // the dwell is running: the pointer has come into the strip and not left it

    /// <summary>The pointer has been in the strip for the dwell: the dock comes out.</summary>
    public event Action? Summoned;

    /// <summary>The pointer left the strip (or the strip went away under it).</summary>
    public event Action? Left;

    public bool Visible => _window.Visible;

    public EdgeStrip()
    {
        _window = new LayeredWindow(0, 0, 8, 8, "DayouDock.Edge");
        _window.MessageHandler = OnMessage;
    }

    /// <summary>
    /// Puts the strip along the edge, right under the plate (all in screen pixels), and draws it when it is new or
    /// moved. The strip is as long as the plate; a dock shorter than LeastLength still gets that much of the edge, centred.
    /// With a taskbar that hides itself the strip lies at the edge of the screen itself, over the sliver the taskbar
    /// leaves; with a taskbar that stays in sight there is no reaching the screen's edge there, and the strip lies along
    /// the top of the taskbar (the bottom of the work area), as close to the edge as the pointer can get.
    /// While the dock is out for the pointer (<paramref name="held"/>), the strip reaches from the edge up to the dock's
    /// window: between the two lies the taskbar's band, and a pointer on its way from the edge into the dock would leave
    /// the strip there and the dock would go back in under it before it arrived (2026-12-21, seen in the log: summoned
    /// and back within half a second, nobody reaching the dock).
    /// </summary>
    public void Place(Rectangle plate, Rectangle dock, Rectangle workArea, Rectangle screen, DockEdge edge, bool taskbarHides, bool held)
    {
        // A window is told the scaling of the screen it lies on, so the first time it goes there before it is sized.
        if (!_placed) _window.SetBounds(screen.Left, screen.Bottom - 16, 8, 8);
        float dpi = _window.DpiScale;
        int thickness = Math.Max((int)MathF.Round(Thickness * dpi), 4);
        int length = (int)MathF.Round(Math.Max(LeastLength * dpi, edge == DockEdge.Bottom ? plate.Width : plate.Height));
        Rectangle bounds = edge switch
        {
            DockEdge.Bottom => new Rectangle(plate.Left + (plate.Width - length) / 2, (taskbarHides ? screen.Bottom : workArea.Bottom) - thickness, length, thickness),
            DockEdge.Left => new Rectangle(taskbarHides ? screen.Left : workArea.Left, plate.Top + (plate.Height - length) / 2, thickness, length),
            _ => new Rectangle((taskbarHides ? screen.Right : workArea.Right) - thickness, plate.Top + (plate.Height - length) / 2, thickness, length),
        };
        if (held && !dock.IsEmpty)
        {
            // Up to the dock's window, one pixel under it so that no seam is left between the two.
            if (edge == DockEdge.Bottom && dock.Bottom <= bounds.Top) { bounds.Height += bounds.Top - dock.Bottom + 1; bounds.Y = dock.Bottom - 1; }
            else if (edge == DockEdge.Left && dock.Left >= bounds.Right) bounds.Width += dock.Left - bounds.Right + 1;
            else if (edge == DockEdge.Right && dock.Right <= bounds.Left) { bounds.Width += bounds.Left - dock.Right + 1; bounds.X = dock.Right - 1; }
        }
        if (_placed && _window.Bounds == bounds) return;
        _window.SetBounds(bounds.X, bounds.Y, bounds.Width, bounds.Height);
        Paint();
        _placed = true;
    }

    /// <summary>
    /// The dock is in (or out for the pointer): the strip feels the pointer. The real window state decides whether
    /// it is already up, not the flag: on 2026-12-22 at 09:46 the user's dock sat in for nineteen seconds with no
    /// strip over the edge (the cause was never found — the log went with the restart), and with the flag alone
    /// there would have been no way back.
    /// </summary>
    public void Arm()
    {
        // Already feeling the pointer: its messages keep it in step with it.
        if (Win32.IsWindowVisible(_window.Handle))
        {
            _window.Visible = true;
            return;
        }
        StopWaiting();
        _window.BringToTop();
        _window.Show();
    }

    /// <summary>Whether the strip's window is really shown (the flag can be wrong; see <see cref="Arm"/>).</summary>
    public bool ReallyVisible => Win32.IsWindowVisible(_window.Handle);

    /// <summary>Nothing is asked of the strip, and it is not there (the pointer goes through to what lies below).</summary>
    public void Disarm()
    {
        StopWaiting();
        _window.Hide();
    }

    /// <summary>
    /// Puts the strip back above the taskbar without touching anything else. The taskbar is top-most too, and every
    /// time it slides in or away it is put on top again (2026-12-22 morning, seen in the log: after the taskbar had
    /// parked once, three swipes to the edge under the dock each brought the taskbar out and never the dock — the
    /// pointer at the very last row of the screen had reached the two pixels the parked taskbar leaves there, because
    /// it lay over the strip). So whenever the taskbar moves or shows, the owner calls this while the strip is armed.
    /// </summary>
    public void StayOnTop()
    {
        if (_window.Visible) _window.BringToTop();
    }

    /// <summary>Whether the pointer is in the strip now (false while the strip is not there).</summary>
    public bool UnderPointer()
    {
        if (!_window.Visible || !Win32.GetCursorPos(out POINT p)) return false;
        Rectangle r = _window.Bounds;
        return p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom;
    }

    /// <summary>Paints the strip: everything at an opacity of 1, felt by the pointer and not seen.</summary>
    private void Paint()
    {
        using var g = _window.BeginDraw();
        byte* bits = _window.Bits;
        for (int i = 3; i < _window.Stride * _window.Height; i += 4) bits[i] = 1;
        _window.Present();
    }

    private void StopWaiting()
    {
        _waiting = false;
        Win32.KillTimer(_window.Handle, DwellTimer);
    }

    /// <summary>Saves what the strip shows now, for a development picture (see Diagnostics).</summary>
    private void SavePicture(string prefix)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(prefix))!);
        using var picture = _window.Snapshot();
        picture.Save(prefix + ".png", ImageFormat.Png);
        Log.Info($"edge strip: picture saved to {prefix}.png (window {_window.Bounds}, visible {_window.Visible}, pointer {(UnderPointer() ? "in" : "out")}, {(_waiting ? "waiting" : "not waiting")})");
    }

    private nint? OnMessage(uint msg, nint wParam, nint lParam)
    {
        switch (msg)
        {
            case WM.MOUSEMOVE:
                // The pointer is in the strip. The dock comes out if it is still there DwellMs from now; moving on within the strip does not start the count anew.
                if (!_waiting)
                {
                    _waiting = true;
                    Win32.SetTimer(_window.Handle, DwellTimer, DwellMs, 0);
                }
                return 0;
            case WM.MOUSELEAVE:
                StopWaiting();
                Left?.Invoke();
                return 0;
            case WM.LBUTTONUP:
            case WM.RBUTTONUP:
            case WM.MBUTTONUP: return 0;   // nothing to choose from here: the dock's menu is on its tray icon and its tiles
            case WM.TIMER when wParam == DwellTimer:
                StopWaiting();
                if (UnderPointer()) Summoned?.Invoke();
                return 0;
            case WM.COPYDATA when Marshal.ReadIntPtr(lParam) == 1:
                // dwData and lpData are the first and third pointers of COPYDATASTRUCT.
                SavePicture(Marshal.PtrToStringUni(Marshal.ReadIntPtr(lParam, 2 * IntPtr.Size)) ?? "");
                return 1;
        }
        return null;
    }

    public void Dispose() => _window.Dispose();
}
