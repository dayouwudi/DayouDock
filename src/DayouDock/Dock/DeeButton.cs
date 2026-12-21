using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using DayouDock.Native;
using DayouDock.Platform;
using DayouDock.Rendering;

namespace DayouDock.Dock;

/// <summary>
/// The small round dee in the bottom right corner of the screen, there only while the dock is in (a window covers it,
/// or the mode is edge hiding). The pointer coming onto it brings the dock out; a click on it brings it out for longer.
/// A window of its own, layered, on top and never activating, like the dock; its one picture is drawn when it is placed
/// and never again. Nothing in it is timed: it only answers the pointer.
/// It is the one way left to call the dock in from the screen. A wire along the screen's edge used to do it, and the
/// pointer touching the edge by accident (the taskbar, the bottom of a window) brought the dock out under the hand.
/// </summary>
internal sealed class DeeButton : IDisposable
{
    private const float Diameter = 40, FromEdge = 16, Margin = 10;   // DIPs: the button, its distance from the corner, room for its shadow
    private const float ShadowOpacity = 0.28f;

    private readonly LayeredWindow _window;
    private bool _placed;

    /// <summary>The pointer came onto the button, or clicked it (<paramref name="clicked"/>).</summary>
    public event Action<bool>? Touched;

    public DeeButton()
    {
        _window = new LayeredWindow(0, 0, 8, 8, "DayouDock.Dee");
        _window.MessageHandler = OnMessage;
    }

    /// <summary>Puts the button in the bottom right corner of the work area (screen pixels); draws it when it is new or moved.</summary>
    public void Place(Rectangle workArea)
    {
        // A window is told the scaling of the screen it lies on, so the first time it goes there before it is sized.
        if (!_placed) _window.SetBounds(workArea.Right - 16, workArea.Bottom - 16, 8, 8);
        float dpi = _window.DpiScale;
        int diameter = (int)MathF.Round(Diameter * dpi), margin = (int)MathF.Round(Margin * dpi), size = diameter + 2 * margin;
        int x = workArea.Right - (int)MathF.Round(FromEdge * dpi) - diameter - margin, y = workArea.Bottom - (int)MathF.Round(FromEdge * dpi) - diameter - margin;
        var bounds = new Rectangle(x, y, size, size);
        if (_placed && _window.Bounds == bounds) return;
        _window.SetBounds(x, y, size, size);
        using var g = _window.BeginDraw();
        var disc = new RectangleF(margin, margin, diameter, diameter);
        DrawShadow(g, disc, size, dpi);
        using var red = new SolidBrush(DeeMark.Red);
        g.FillEllipse(red, disc);
        DeeMark.Draw(g, disc.X, disc.Y, diameter, Color.White);
        _window.Present();
        _placed = true;
    }

    /// <summary>A blurred silhouette of the disc, in black at a low opacity, a little below it: the red reads on a red or a bright wallpaper too.</summary>
    private void DrawShadow(Graphics g, RectangleF disc, int size, float dpi)
    {
        using var silhouette = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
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
        PointF[] corners = { new(0, dy), new(size, dy), new(0, size + dy) };
        g.DrawImage(silhouette, corners, new RectangleF(0, 0, size, size), GraphicsUnit.Pixel, ia);
    }

    /// <summary>Whether the pointer is on the button now.</summary>
    public bool UnderPointer()
    {
        if (!_window.Visible || !Win32.GetCursorPos(out POINT p)) return false;
        Rectangle r = _window.Bounds;
        return p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom;
    }

    public void Show()
    {
        _window.BringToTop();
        _window.Show();
    }

    public void Hide() => _window.Hide();

    private nint? OnMessage(uint msg, nint wParam, nint lParam)
    {
        switch (msg)
        {
            case WM.MOUSEMOVE: Touched?.Invoke(false); return 0;
            case WM.LBUTTONUP: Touched?.Invoke(true); return 0;
            case WM.RBUTTONUP:
            case WM.MBUTTONUP: return 0;   // nothing to choose from here: the dock's menu is on its tray icon and its tiles
        }
        return null;
    }

    public void Dispose() => _window.Dispose();
}
