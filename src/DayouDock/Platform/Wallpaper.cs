using System.Diagnostics.CodeAnalysis;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using DayouDock.Native;
using DayouDock.Rendering;

namespace DayouDock.Platform;

[ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDesktopWallpaper
{
    void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorID, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);
    [return: MarshalAs(UnmanagedType.LPWStr)] string GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorID);
    [return: MarshalAs(UnmanagedType.LPWStr)] string GetMonitorDevicePathAt(uint monitorIndex);
    uint GetMonitorDevicePathCount();
    void GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorID, out RECT displayRect);
    void SetBackgroundColor(uint color);
    uint GetBackgroundColor();
    void SetPosition(int position);
    int GetPosition();
    void SetSlideshow(nint items);
    void GetSlideshow(out nint items);
    void SetSlideshowOptions(int options, uint slideshowTick);
    void GetSlideshowOptions(out int options, out uint slideshowTick);
    void AdvanceSlideshow([MarshalAs(UnmanagedType.LPWStr)] string monitorID, int direction);
    int GetStatus();
    void Enable(bool enable);
}

/// <summary>
/// Renders what the desktop wallpaper looks like behind a region of the screen, straight from the
/// configured image and mode (fill / fit / center / stretch / tile). Reading the image instead of
/// capturing the screen keeps the result correct even while the dock covers the area.
/// </summary>
internal static class Wallpaper
{
    public const int PosCenter = 0, PosTile = 1, PosStretch = 2, PosFit = 3, PosFill = 4, PosSpan = 5;

    private static IDesktopWallpaper? _api;

    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "COM class activation: the runtime calls CoCreateInstance, no constructor metadata is involved.")]
    private static IDesktopWallpaper Api => _api ??= (IDesktopWallpaper)Activator.CreateInstance(
        Type.GetTypeFromCLSID(new Guid("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD"))!)!;

    public sealed record Info(string MonitorId, RECT Monitor, string? ImagePath, int Position, Color Background, bool Slideshow);

    public static Info Query(nint monitorHint)
    {
        Info? chosen = null;
        foreach (Info info in QueryAll())
        {
            // The monitor the hint window is on wins; without one (or without a match) it is the first.
            if (chosen is null || (monitorHint != 0 && Contains(info.Monitor, monitorHint))) chosen = info;
        }
        return chosen ?? new Info("", default, null, PosFill, Color.Black, false);
    }

    /// <summary>Every monitor with the wallpaper Windows shows on it: our own desktop has one window per monitor.</summary>
    public static List<Info> QueryAll()
    {
        var api = Api;
        int position = api.GetPosition();
        uint cr = api.GetBackgroundColor();
        var background = Color.FromArgb(255, (int)(cr & 0xFF), (int)((cr >> 8) & 0xFF), (int)((cr >> 16) & 0xFF));
        bool slideshow = api.GetStatus() != 0;
        var result = new List<Info>();
        for (uint i = 0, count = api.GetMonitorDevicePathCount(); i < count; i++)
        {
            string id = api.GetMonitorDevicePathAt(i);
            RECT rect;
            try
            {
                api.GetMonitorRECT(id, out rect);
            }
            catch (COMException)
            {
                // A monitor that was unplugged can stay in the shell's device list while the desktop
                // no longer shows it; its rectangle query fails. Skip such a ghost: there is nothing
                // to paint on a monitor that is not part of the desktop topology.
                continue;
            }
            string path = api.GetWallpaper(id);
            result.Add(new Info(id, rect, string.IsNullOrEmpty(path) ? null : path, position, background, slideshow));
        }
        return result;
    }

    private static bool Contains(RECT r, nint hwnd) => hwnd != 0 && Win32.GetWindowRect(hwnd, out RECT w) && r.Left <= w.Left && w.Right <= r.Right;

    /// <summary>
    /// Renders the wallpaper for <paramref name="region"/> (screen coordinates), reduced by <paramref name="scale"/>
    /// and blurred by <paramref name="blurRadius"/> full-resolution pixels (0 keeps it sharp). Falls back to the
    /// letterbox colour when the image cannot be decoded.
    /// </summary>
    public static Bitmap Render(Rectangle region, Info info, float scale, int blurRadius, Action<string>? trace = null)
    {
        int qw = Math.Max(1, (int)MathF.Ceiling(region.Width * scale));
        int qh = Math.Max(1, (int)MathF.Ceiling(region.Height * scale));
        var result = new Bitmap(qw, qh, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(result);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingMode = CompositingMode.SourceCopy;
        g.Clear(info.Background);

        Rectangle monitor = info.Monitor;
        using (var loaded = TryLoad(info.ImagePath, trace))
        {
            if (loaded is null)
            {
                trace?.Invoke($"wallpaper: no decodable image (path={info.ImagePath ?? "<none>"}), using background colour {info.Background}");
            }
            else
            {
                Image image = loaded.Bitmap;
                trace?.Invoke($"wallpaper: {info.ImagePath} {image.Width}x{image.Height} position={info.Position}");
                // GDI+ applies the later call to points first: translate into monitor space, then shrink.
                g.ScaleTransform(scale, scale);
                g.TranslateTransform(monitor.X - region.X, monitor.Y - region.Y);
                if (info.Position == PosTile)
                {
                    using var brush = new TextureBrush(image, WrapMode.Tile);
                    g.FillRectangle(brush, new RectangleF(monitor.X, monitor.Y, monitor.Width, monitor.Height));
                }
                else
                {
                    var dest = Fit(image.Size, monitor.Size, info.Position);
                    using var ia = Imaging.NewTileFlipAttributes();
                    Imaging.DrawSubpixel(g, image, dest, new RectangleF(0, 0, image.Width, image.Height), ia);
                }
            }
        }

        Imaging.BlurInPlace(result, blurRadius <= 0 ? 0 : Math.Max(1, (int)MathF.Round(blurRadius * scale)), 3);
        return result;
    }

    private static RectangleF Fit(Size image, Size monitor, int position)
    {
        float iw = image.Width, ih = image.Height, mw = monitor.Width, mh = monitor.Height;
        switch (position)
        {
            case PosStretch: return new RectangleF(0, 0, mw, mh);
            case PosCenter: return new RectangleF((mw - iw) / 2f, (mh - ih) / 2f, iw, ih);
            case PosFit:
            {
                float s = MathF.Min(mw / iw, mh / ih);
                float w = iw * s, h = ih * s;
                return new RectangleF((mw - w) / 2f, (mh - h) / 2f, w, h);
            }
            default: // fill and span: cover the monitor, cropping the overflow
            {
                float s = MathF.Max(mw / iw, mh / ih);
                float w = iw * s, h = ih * s;
                return new RectangleF((mw - w) / 2f, (mh - h) / 2f, w, h);
            }
        }
    }

    private static LoadedWallpaper? TryLoad(string? path, Action<string>? trace)
    {
        if (path is null || !File.Exists(path)) return null;
        FileStream? stream = null;
        try
        {
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            // Decoded lazily into native memory, so no managed copy of a multi-megapixel image is ever made.
            var bitmap = new Bitmap(stream, useIcm: false);
            return new LoadedWallpaper(stream, bitmap);
        }
        catch (Exception ex)
        {
            stream?.Dispose();
            trace?.Invoke($"wallpaper decode failed: {ex.Message}");
            return null;
        }
    }

    /// <summary>A wallpaper bitmap together with the stream GDI+ requires to stay open underneath it.</summary>
    private sealed class LoadedWallpaper(FileStream stream, Bitmap bitmap) : IDisposable
    {
        public Bitmap Bitmap { get; } = bitmap;
        public void Dispose() { Bitmap.Dispose(); stream.Dispose(); }
    }
}
