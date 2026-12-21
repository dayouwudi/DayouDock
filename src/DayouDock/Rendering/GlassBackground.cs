using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace DayouDock.Rendering;

/// <summary>Parameters of the dock's glass material. Distances are DIPs, alphas run 0..255.</summary>
internal sealed record GlassStyle(
    bool Dark,
    float CornerRadius,
    Color TintColor, int TintTop, int TintBottom,
    int Sheen, int Highlight, int Border,
    float BlurRadius, float Noise, float ShadowOpacity, float ShadowOffset, float ShadowBlur)
{
    public static readonly GlassStyle FrostedLight = new(
        Dark: false, CornerRadius: 22, TintColor: Color.White, TintTop: 74, TintBottom: 56,
        Sheen: 28, Highlight: 84, Border: 30, BlurRadius: 26, Noise: 0.05f,
        ShadowOpacity: 0.26f, ShadowOffset: 3, ShadowBlur: 14);

    public static readonly GlassStyle FrostedDark = new(
        Dark: true, CornerRadius: 22, TintColor: Color.Black, TintTop: 88, TintBottom: 72,
        Sheen: 22, Highlight: 64, Border: 60, BlurRadius: 26, Noise: 0.05f,
        ShadowOpacity: 0.38f, ShadowOffset: 3, ShadowBlur: 16);
}

/// <summary>
/// Bakes the dock's static glass plate into one bitmap: drop shadow, blurred wallpaper, tint, noise,
/// sheen and edge highlights. It is rebuilt only when the wallpaper, theme or geometry changes,
/// so a normal frame is a single blit of this layer followed by the icons.
/// </summary>
internal static unsafe class GlassBackground
{
    private static Bitmap? s_noiseTile;
    private static float s_noiseStrength = -1f;

    /// <param name="wallpaperQuarter">Blurred wallpaper at <paramref name="quarterScale"/>, covering the whole monitor.</param>
    /// <param name="wallpaperOrigin">Top-left corner of the window inside <paramref name="wallpaperQuarter"/>, in its own pixels.</param>
    public static Bitmap Build(
        Size windowSize, RectangleF bar, float dpi, GlassStyle style,
        Bitmap? wallpaperQuarter, float quarterScale, bool transparentFill, Point wallpaperOrigin = default)
    {
        int w = windowSize.Width, h = windowSize.Height;
        var layer = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
        float radius = style.CornerRadius * dpi;
        using var g = Imaging.CreateGraphics(layer);
        using var shape = Imaging.RoundedRect(bar, radius);

        if (style.ShadowOpacity > 0f) DrawShadow(g, bar, radius, style, dpi, w, h, quarterScale);

        g.SetClip(shape);
        if (!transparentFill)
        {
            if (wallpaperQuarter is not null)
            {
                // Enlarge the picture back to screen pixels and slide it so the window sits exactly where it is on screen.
                float scale = 1f / quarterScale;
                PointF[] corners =
                {
                    new(-wallpaperOrigin.X, -wallpaperOrigin.Y),
                    new(-wallpaperOrigin.X + wallpaperQuarter.Width * scale, -wallpaperOrigin.Y),
                    new(-wallpaperOrigin.X, -wallpaperOrigin.Y + wallpaperQuarter.Height * scale),
                };
                using var ia = Imaging.NewTileFlipAttributes();
                g.DrawImage(wallpaperQuarter, corners, new RectangleF(0, 0, wallpaperQuarter.Width, wallpaperQuarter.Height), GraphicsUnit.Pixel, ia);
            }
            else
            {
                using var neutral = new LinearGradientBrush(bar, Color.FromArgb(84, 150, 152, 162), Color.FromArgb(70, 108, 110, 120), LinearGradientMode.Vertical);
                g.FillRectangle(neutral, bar);
            }
        }

        using (var tint = new LinearGradientBrush(bar, Color.FromArgb(style.TintTop, style.TintColor), Color.FromArgb(style.TintBottom, style.TintColor), LinearGradientMode.Vertical))
            g.FillRectangle(tint, bar);

        if (style.Noise > 0f)
        {
            using var noise = new TextureBrush(GetNoiseTile(style.Noise), WrapMode.Tile);
            g.FillRectangle(noise, bar);
        }

        var sheenRect = new RectangleF(bar.X, bar.Top, bar.Width, bar.Height * 0.6f);
        using (var sheen = new LinearGradientBrush(
            sheenRect,
            Color.FromArgb(style.Sheen, Color.White), Color.FromArgb(0, Color.White), LinearGradientMode.Vertical))
        {
            g.FillRectangle(sheen, sheenRect);
        }

        // A 2px stroke clipped to the inside leaves a crisp 1px inner highlight all around.
        using (var ring = new Pen(Color.FromArgb(style.Highlight, Color.White), 2f)) g.DrawPath(ring, shape);
        g.ResetClip();

        // Hairline on the very edge: half a pixel inside, half outside.
        using (var edge = new Pen(Color.FromArgb(style.Border, style.Dark ? Color.White : Color.Black), 1f)) g.DrawPath(edge, shape);
        return layer;
    }

    private static void DrawShadow(Graphics g, RectangleF bar, float radius, GlassStyle style, float dpi, int w, int h, float qs)
    {
        int qw = Math.Max(1, (int)MathF.Ceiling(w * qs)), qh = Math.Max(1, (int)MathF.Ceiling(h * qs));
        using var mask = new Bitmap(qw, qh, PixelFormat.Format32bppPArgb);
        using (var mg = Graphics.FromImage(mask))
        {
            mg.SmoothingMode = SmoothingMode.AntiAlias;
            mg.PixelOffsetMode = PixelOffsetMode.HighQuality;
            mg.ScaleTransform(qs, qs);
            using var silhouette = Imaging.RoundedRect(bar, radius);
            mg.FillPath(Brushes.White, silhouette);
        }
        Imaging.BlurInPlace(mask, Math.Max(1, (int)MathF.Round(style.ShadowBlur * dpi * qs)), 3);

        // Recolour the white silhouette to black at the desired opacity while upscaling it.
        using var ia = new ImageAttributes();
        ia.SetColorMatrix(new ColorMatrix { Matrix00 = 0f, Matrix11 = 0f, Matrix22 = 0f, Matrix33 = style.ShadowOpacity });
        float dy = style.ShadowOffset * dpi;
        PointF[] corners = { new(0, dy), new(w, dy), new(0, h + dy) };
        g.DrawImage(mask, corners, new RectangleF(0, 0, qw, qh), GraphicsUnit.Pixel, ia);
    }

    /// <summary>A tile of faint black/white speckles with zero mean brightness: the "frosted" grain.</summary>
    private static Bitmap GetNoiseTile(float strength)
    {
        if (s_noiseTile is not null && s_noiseStrength == strength) return s_noiseTile;
        const int size = 96;
        var tile = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
        var area = new Rectangle(0, 0, size, size);
        BitmapData bd = tile.LockBits(area, ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
        var rng = new Random(20251219);
        for (int y = 0; y < size; y++)
        {
            byte* row = (byte*)bd.Scan0 + y * bd.Stride;
            for (int x = 0; x < size; x++)
            {
                double v = rng.NextDouble();
                int a = (int)(strength * 255 * Math.Abs(2 * v - 1));
                int c = v < 0.5 ? 0 : a; // premultiplied black or white
                row[x * 4 + 0] = row[x * 4 + 1] = row[x * 4 + 2] = (byte)c;
                row[x * 4 + 3] = (byte)a;
            }
        }
        tile.UnlockBits(bd);
        s_noiseTile?.Dispose();
        s_noiseTile = tile;
        s_noiseStrength = strength;
        return tile;
    }
}
