using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace DayouDock.Rendering;

/// <summary>
/// Low-level pixel and vector helpers shared by the glass background and the icon pipeline.
/// Everything here works on 32-bit premultiplied BGRA, which is what layered windows expect.
/// </summary>
internal static unsafe class Imaging
{
    /// <summary>Creates a GDI+ canvas tuned for quality: anti-aliased shapes, high-quality filtering.</summary>
    public static Graphics CreateGraphics(Bitmap target, InterpolationMode interpolation = InterpolationMode.HighQualityBicubic)
    {
        var g = Graphics.FromImage(target);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.InterpolationMode = interpolation;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        return g;
    }

    /// <summary>Image attributes that keep scaled images from bleeding transparent pixels in from their edges.</summary>
    public static ImageAttributes NewTileFlipAttributes()
    {
        var ia = new ImageAttributes();
        ia.SetWrapMode(WrapMode.TileFlipXY);
        return ia;
    }

    /// <summary>Draws into a fractional destination rectangle, which keeps motion smooth during animations.</summary>
    public static void DrawSubpixel(Graphics g, Image image, RectangleF dest, RectangleF src, ImageAttributes ia)
    {
        PointF[] corners = { new(dest.X, dest.Y), new(dest.Right, dest.Y), new(dest.X, dest.Bottom) };
        g.DrawImage(image, corners, src, GraphicsUnit.Pixel, ia);
    }

    public static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        float d = MathF.Min(radius * 2f, MathF.Min(r.Width, r.Height));
        var path = new GraphicsPath();
        path.StartFigure();
        if (d <= 0f)
        {
            path.AddRectangle(r);   // no radius asked for (a bar that goes edge to edge): GDI+ has no arc of width zero
            return path;
        }
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    /// <summary>
    /// Superellipse ("squircle"): the continuous-corner shape Apple uses for app icons. n = 5 matches iOS/macOS.
    /// </summary>
    public static GraphicsPath Squircle(RectangleF r, float n = 5f)
    {
        const int steps = 32;
        float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f, a = r.Width / 2f, b = r.Height / 2f;
        var points = new PointF[steps * 4];
        for (int q = 0; q < 4; q++)
        {
            for (int i = 0; i < steps; i++)
            {
                double u = Math.PI / 2 * (i / (double)steps) + q * Math.PI / 2;
                float c = (float)Math.Cos(u), s = (float)Math.Sin(u);
                float x = cx + a * MathF.Sign(c) * MathF.Pow(MathF.Abs(c), 2f / n);
                float y = cy + b * MathF.Sign(s) * MathF.Pow(MathF.Abs(s), 2f / n);
                points[q * steps + i] = new PointF(x, y);
            }
        }
        var path = new GraphicsPath();
        path.AddPolygon(points);
        return path;
    }

    public readonly record struct AlphaScan(Rectangle Bounds, Rectangle SolidBounds, int PixelsOver8, int PixelsOver128, int TotalPixels);

    /// <summary>
    /// Bounding boxes of the non-transparent pixels: <see cref="AlphaScan.Bounds"/> counts anything faintly visible
    /// (soft shadows included), <see cref="AlphaScan.SolidBounds"/> only clearly opaque pixels.
    /// </summary>
    public static AlphaScan ScanAlpha(Bitmap bitmap)
    {
        int w = bitmap.Width, h = bitmap.Height;
        BitmapData bd = bitmap.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            int minX = w, minY = h, maxX = -1, maxY = -1, over8 = 0, over128 = 0;
            int sMinX = w, sMinY = h, sMaxX = -1, sMaxY = -1;
            byte* p0 = (byte*)bd.Scan0;
            for (int y = 0; y < h; y++)
            {
                byte* row = p0 + y * bd.Stride;
                for (int x = 0; x < w; x++)
                {
                    byte a = row[x * 4 + 3];
                    if (a <= 8) continue;
                    over8++;
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                    if (a <= 96) continue;
                    over128++;
                    if (x < sMinX) sMinX = x;
                    if (x > sMaxX) sMaxX = x;
                    if (y < sMinY) sMinY = y;
                    if (y > sMaxY) sMaxY = y;
                }
            }
            var bounds = maxX < 0 ? Rectangle.Empty : Rectangle.FromLTRB(minX, minY, maxX + 1, maxY + 1);
            var solid = sMaxX < 0 ? bounds : Rectangle.FromLTRB(sMinX, sMinY, sMaxX + 1, sMaxY + 1);
            return new AlphaScan(bounds, solid, over8, over128, w * h);
        }
        finally { bitmap.UnlockBits(bd); }
    }

    /// <summary>Some icons carry an all-zero alpha channel they never meant as transparency. Fill it in that case.</summary>
    public static void FixAlphaIfUnused(Bitmap bitmap)
    {
        int w = bitmap.Width, h = bitmap.Height;
        BitmapData bd = bitmap.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            long nonZero = 0;
            byte* p0 = (byte*)bd.Scan0;
            for (int y = 0; y < h; y++)
            {
                byte* row = p0 + y * bd.Stride;
                for (int x = 0; x < w; x++) if (row[x * 4 + 3] > 8) nonZero++;
            }
            if (nonZero > w * h / 200L) return; // a real image is never 99.5% transparent
            for (int y = 0; y < h; y++)
            {
                byte* row = p0 + y * bd.Stride + 3;
                for (int x = 0; x < w; x++) row[x * 4] = 255;
            }
        }
        finally { bitmap.UnlockBits(bd); }
    }

    /// <summary>Scales an image with high-quality filtering. Large reductions go through halved steps to avoid aliasing.</summary>
    public static Bitmap Scale(Bitmap source, int width, int height)
    {
        var current = source;
        while (current.Width / 2 >= width && current.Height / 2 >= height)
        {
            Bitmap next = ScaleOnce(current, current.Width / 2, current.Height / 2);
            if (!ReferenceEquals(current, source)) current.Dispose();
            current = next;
        }
        Bitmap result = ScaleOnce(current, width, height);
        if (!ReferenceEquals(current, source)) current.Dispose();
        return result;
    }

    /// <summary>One halving step with high-quality filtering.</summary>
    public static Bitmap Halve(Bitmap source) => ScaleOnce(source, source.Width / 2, source.Height / 2);

    private static Bitmap ScaleOnce(Bitmap source, int width, int height)
    {
        var target = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        using var g = CreateGraphics(target);
        g.CompositingMode = CompositingMode.SourceCopy;
        using var ia = NewTileFlipAttributes();
        g.DrawImage(source, new Rectangle(0, 0, width, height), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, ia);
        return target;
    }

    /// <summary>
    /// Gaussian-like blur (three sliding-window box passes) applied in place to a 32-bpp bitmap.
    /// Edges are replicated so no dark fringe creeps in from the border.
    /// </summary>
    public static void BlurInPlace(Bitmap bitmap, int radius, int passes = 3)
    {
        if (radius <= 0) return;
        int w = bitmap.Width, h = bitmap.Height;
        if (w < 2 || h < 2) return;
        var rect = new Rectangle(0, 0, w, h);
        BitmapData src = bitmap.LockBits(rect, ImageLockMode.ReadWrite, bitmap.PixelFormat);
        try
        {
            int stride = src.Stride;
            int bytes = checked(stride * h);
            byte* a = (byte*)NativeMemory.Alloc((nuint)bytes);
            byte* b = (byte*)NativeMemory.Alloc((nuint)bytes);
            try
            {
                Buffer.MemoryCopy((void*)src.Scan0, a, (nuint)bytes, (nuint)bytes);
                for (int p = 0; p < passes; p++)
                {
                    BlurHorizontal(a, b, w, h, stride, radius);
                    BlurVertical(b, a, w, h, stride, radius);
                }
                Buffer.MemoryCopy(a, (void*)src.Scan0, (nuint)bytes, (nuint)bytes);
            }
            finally
            {
                NativeMemory.Free(a);
                NativeMemory.Free(b);
            }
        }
        finally { bitmap.UnlockBits(src); }
    }

    private static void BlurHorizontal(byte* src, byte* dst, int w, int h, int stride, int r)
    {
        int div = 2 * r + 1;
        for (int y = 0; y < h; y++)
        {
            byte* s = src + y * stride;
            byte* d = dst + y * stride;
            int c0 = 0, c1 = 0, c2 = 0, c3 = 0;
            for (int x = -r; x <= r; x++)
            {
                byte* p = s + Clamp(x, 0, w - 1) * 4;
                c0 += p[0]; c1 += p[1]; c2 += p[2]; c3 += p[3];
            }
            for (int x = 0; x < w; x++)
            {
                d[0] = (byte)(c0 / div); d[1] = (byte)(c1 / div); d[2] = (byte)(c2 / div); d[3] = (byte)(c3 / div);
                byte* add = s + Clamp(x + r + 1, 0, w - 1) * 4;
                byte* sub = s + Clamp(x - r, 0, w - 1) * 4;
                c0 += add[0] - sub[0]; c1 += add[1] - sub[1]; c2 += add[2] - sub[2]; c3 += add[3] - sub[3];
                d += 4;
            }
        }
    }

    private static void BlurVertical(byte* src, byte* dst, int w, int h, int stride, int r)
    {
        int div = 2 * r + 1;
        for (int x = 0; x < w; x++)
        {
            int o = x * 4;
            int c0 = 0, c1 = 0, c2 = 0, c3 = 0;
            for (int y = -r; y <= r; y++)
            {
                byte* p = src + Clamp(y, 0, h - 1) * stride + o;
                c0 += p[0]; c1 += p[1]; c2 += p[2]; c3 += p[3];
            }
            for (int y = 0; y < h; y++)
            {
                byte* d = dst + y * stride + o;
                d[0] = (byte)(c0 / div); d[1] = (byte)(c1 / div); d[2] = (byte)(c2 / div); d[3] = (byte)(c3 / div);
                byte* add = src + Clamp(y + r + 1, 0, h - 1) * stride + o;
                byte* sub = src + Clamp(y - r, 0, h - 1) * stride + o;
                c0 += add[0] - sub[0]; c1 += add[1] - sub[1]; c2 += add[2] - sub[2]; c3 += add[3] - sub[3];
            }
        }
    }

    private static int Clamp(int v, int lo, int hi) => v < lo ? lo : v > hi ? hi : v;
}
