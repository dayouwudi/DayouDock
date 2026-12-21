using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using DayouDock.Native;
using DayouDock.Platform;
using DayouDock.Rendering;

namespace DayouDock.Dock;

/// <summary>
/// The corner of the screen that calls the dock in while it is hidden (a window covers it, or the mode is edge hiding).
/// The corner is a patch of the screen that feels the pointer; the small round dee appears in it only while the pointer
/// is inside, with a short fade, and a click there brings the dock out. Nothing is to be seen there otherwise: the patch
/// is a layered window whose picture is at an opacity of 1/255, which the eye cannot make out but the pointer can touch
/// (a pixel with no opacity at all would let the pointer through to what lies below).
/// A window of its own, on top and never activating, like the dock. The only thing timed in it is the fade, with a timer
/// that stops when the fade is over; otherwise it costs nothing.
/// It is the one way left to call the dock in from the screen. A wire along the screen's edge used to do it, and the
/// pointer touching the edge by accident (the taskbar, the bottom of a window) brought the dock out under the hand.
/// </summary>
internal sealed unsafe class DeeButton : IDisposable
{
    private const float Patch = 96;   // DIPs: the square of the work area's corner that feels the pointer; the patch goes on from there to the edges of the screen
    private const float Diameter = 40, FromEdge = 16, Margin = 10;   // DIPs: the disc, its distance from the corner, room for its shadow
    private const float ShadowOpacity = 0.28f;
    private const int FadeSteps = 3, FadeStepMs = 45;   // the dee comes and goes in about 135 ms
    private const nint FadeTimer = 1;

    private readonly LayeredWindow _window;
    private Bitmap? _picture;   // the disc with its shadow and its mark, opaque; the fade scales it when it is painted
    private Point _corner;      // the corner of the work area, in the window: the disc sits up and left of it, clear of the taskbar's strip
    private bool _placed;
    private int _fade;          // +1: the dee is coming, -1: it is going, 0: neither
    private int _step;          // how far the fade is: 0 (nothing to see) to FadeSteps (the dee is fully there)

    /// <summary>The pointer clicked in the corner: the dock comes out.</summary>
    public event Action? Clicked;

    public DeeButton()
    {
        _window = new LayeredWindow(0, 0, 8, 8, "DayouDock.Dee");
        _window.MessageHandler = OnMessage;
    }

    /// <summary>Puts the corner in the bottom right of the work area (screen pixels) and draws it when it is new or moved.
    /// The patch goes on from the work area's corner to the edges of the screen (screen pixels): a pointer flung into the corner
    /// lands there, in the strip a hidden taskbar takes, and the patch keeps that strip to itself while the pointer is in it.
    /// The dee sits FromEdge from the work area's corner, above the strip, so the taskbar sliding in does not cover it.</summary>
    public void Place(Rectangle workArea, Rectangle screen)
    {
        // A window is told the scaling of the screen it lies on, so the first time it goes there before it is sized.
        if (!_placed) _window.SetBounds(workArea.Right - 16, workArea.Bottom - 16, 8, 8);
        int patch = (int)MathF.Round(Patch * _window.DpiScale);
        var bounds = new Rectangle(workArea.Right - patch, workArea.Bottom - patch,
            patch + Math.Max(0, screen.Right - workArea.Right), patch + Math.Max(0, screen.Bottom - workArea.Bottom));
        if (_placed && _window.Bounds == bounds) return;
        _window.SetBounds(bounds.X, bounds.Y, bounds.Width, bounds.Height);
        _corner = new Point(workArea.Right - bounds.X, workArea.Bottom - bounds.Y);
        _picture?.Dispose();
        _picture = MakePicture();
        Paint();
        _placed = true;
    }

    /// <summary>The dock is in: the corner feels the pointer.</summary>
    public void Arm()
    {
        // Already feeling the pointer: its messages keep the dee in step with it.
        if (_window.Visible) return;
        // The pointer may be in the corner already (the dock went back while it rested there): the dee is there for it at once.
        _fade = 0;
        Win32.KillTimer(_window.Handle, FadeTimer);
        _step = UnderPointer() ? FadeSteps : 0;
        Paint();
        _window.BringToTop();
        _window.Show();
    }

    /// <summary>The dock is out: nothing is asked of the corner, and it is not there (the pointer goes through to what lies below).</summary>
    public void Disarm()
    {
        _fade = 0;
        Win32.KillTimer(_window.Handle, FadeTimer);
        _step = 0;
        _window.Hide();
    }

    /// <summary>Whether the pointer is in the corner now.</summary>
    public bool UnderPointer()
    {
        if (!Win32.GetCursorPos(out POINT p)) return false;
        Rectangle r = _window.Bounds;
        return p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom;
    }

    /// <summary>The disc with its shadow and its mark, opaque, as large as the window.</summary>
    private Bitmap MakePicture()
    {
        float dpi = _window.DpiScale;
        int diameter = (int)MathF.Round(Diameter * dpi), fromEdge = (int)MathF.Round(FromEdge * dpi);
        int width = _window.Width, height = _window.Height;
        var picture = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(picture);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        // The disc sits FromEdge DIPs up and left of the work area's corner; the margin is for the shadow.
        var disc = new RectangleF(_corner.X - fromEdge - diameter, _corner.Y - fromEdge - diameter, diameter, diameter);
        DrawShadow(g, disc, width, height, dpi);
        using var red = new SolidBrush(DeeMark.Red);
        g.FillEllipse(red, disc);
        DeeMark.Draw(g, disc.X, disc.Y, diameter, Color.White);
        return picture;
    }

    /// <summary>A blurred silhouette of the disc, in black at a low opacity, a little below it: the red reads on a red or a bright wallpaper too.</summary>
    private static void DrawShadow(Graphics g, RectangleF disc, int width, int height, float dpi)
    {
        using var silhouette = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        using (var sg = Graphics.FromImage(silhouette))
        {
            sg.SmoothingMode = SmoothingMode.AntiAlias;
            sg.PixelOffsetMode = PixelOffsetMode.HighQuality;
            sg.FillEllipse(Brushes.White, disc);
        }
        Imaging.BlurInPlace(silhouette, Math.Max(1, (int)MathF.Round(3 * dpi)), 3);
        using var ia = new ImageAttributes();
        ia.SetColorMatrix(new ColorMatrix { Matrix00 = 0f, Matrix11 = 0f, Matrix22 = 0f, Matrix33 = ShadowOpacity });
        float dy = MathF.Round(1.5f * dpi);
        PointF[] corners = { new(0, dy), new(width, dy), new(0, height + dy) };
        g.DrawImage(silhouette, corners, new RectangleF(0, 0, width, height), GraphicsUnit.Pixel, ia);
    }

    /// <summary>Paints the corner: the whole patch at an opacity of 1 (felt by the pointer, not seen), and the dee as far as the fade is.</summary>
    private void Paint()
    {
        using var g = _window.BeginDraw();
        byte* bits = _window.Bits;
        for (int i = 3; i < _window.Stride * _window.Height; i += 4) bits[i] = 1;
        if (_picture is not null && _step > 0)
        {
            using var ia = new ImageAttributes();
            ia.SetColorMatrix(new ColorMatrix { Matrix33 = _step / (float)FadeSteps });
            g.DrawImage(_picture, new Rectangle(0, 0, _window.Width, _window.Height), 0, 0, _window.Width, _window.Height, GraphicsUnit.Pixel, ia);
        }
        _window.Present();
    }

    /// <summary>Starts the fade in the given direction, or turns the one going on around; its first step is at once.</summary>
    private void Fade(int direction)
    {
        bool there = direction > 0 && _step == FadeSteps, gone = direction < 0 && _step == 0;
        if (_fade == direction || there || gone) return;
        _fade = direction;
        StepTheFade();
        if (_fade != 0) Win32.SetTimer(_window.Handle, FadeTimer, FadeStepMs, 0);
    }

    private void StepTheFade()
    {
        _step = Math.Clamp(_step + _fade, 0, FadeSteps);
        Paint();
        if (_step is 0 or FadeSteps)
        {
            _fade = 0;
            Win32.KillTimer(_window.Handle, FadeTimer);
        }
    }

    /// <summary>Saves what the corner shows now, for a development picture (see Diagnostics).</summary>
    private void SavePicture(string prefix)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(prefix))!);
        using var picture = _window.Snapshot();
        picture.Save(prefix + ".png", ImageFormat.Png);
        Log.Info($"dee button: picture saved to {prefix}.png (dee {(_step > 0 ? $"shown, step {_step} of {FadeSteps}" : "not shown")}, window {_window.Bounds}, visible {_window.Visible})");
    }

    private nint? OnMessage(uint msg, nint wParam, nint lParam)
    {
        switch (msg)
        {
            case WM.MOUSEMOVE: Fade(+1); return 0;
            case WM.MOUSELEAVE: Fade(-1); return 0;
            case WM.LBUTTONUP: Clicked?.Invoke(); return 0;
            case WM.RBUTTONUP:
            case WM.MBUTTONUP: return 0;   // nothing to choose from here: the dock's menu is on its tray icon and its tiles
            case WM.TIMER when wParam == FadeTimer: StepTheFade(); return 0;
            case WM.COPYDATA when Marshal.ReadIntPtr(lParam) == 1:
                // dwData and lpData are the first and third pointers of COPYDATASTRUCT.
                SavePicture(Marshal.PtrToStringUni(Marshal.ReadIntPtr(lParam, 2 * IntPtr.Size)) ?? "");
                return 1;
        }
        return null;
    }

    public void Dispose()
    {
        _picture?.Dispose();
        _window.Dispose();
    }
}
