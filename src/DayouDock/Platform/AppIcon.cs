using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace DayouDock.Platform;

/// <summary>The program's own picture: the tray icon's tile, in every size Windows shows an icon at.</summary>
internal static class AppIcon
{
    // What the Start menu, the taskbar, Explorer's lists and the shortcut arrows ask for; 256 is shown large.
    private static readonly int[] Sizes = [16, 20, 24, 32, 40, 48, 64, 256];

    /// <summary>
    /// Writes a Windows icon file (.ico): the tile at each size, each picture reduced from the four-times drawing
    /// so that the edges stay smooth. The result is compiled into DayouDock.exe as its icon.
    /// </summary>
    public static void WriteIco(string path)
    {
        var pictures = new List<byte[]>();
        foreach (int size in Sizes)
        {
            using var drawn = TrayIcon.DrawGlyph(size);
            using var small = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(small))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                // Shrink into a slightly larger box: the bicubic filter must not cut the outermost pixels off.
                g.DrawImage(drawn, new Rectangle(-1, -1, size + 2, size + 2), new Rectangle(0, 0, drawn.Width, drawn.Height), GraphicsUnit.Pixel);
            }
            using var png = new MemoryStream();
            small.Save(png, ImageFormat.Png);
            pictures.Add(png.ToArray());
        }

        // The file: a six-byte head, one sixteen-byte entry per picture, then the pictures themselves.
        using var file = new MemoryStream();
        using var writer = new BinaryWriter(file);
        writer.Write((ushort)0);
        writer.Write((ushort)1);
        writer.Write((ushort)pictures.Count);
        int offset = 6 + 16 * pictures.Count;
        for (int i = 0; i < pictures.Count; i++)
        {
            int size = Sizes[i];
            writer.Write((byte)(size == 256 ? 0 : size));   // a byte: 256 is written as 0
            writer.Write((byte)(size == 256 ? 0 : size));
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write((ushort)1);
            writer.Write((ushort)32);
            writer.Write(pictures[i].Length);
            writer.Write(offset);
            offset += pictures[i].Length;
        }
        foreach (byte[] picture in pictures) writer.Write(picture);
        File.WriteAllBytes(path, file.ToArray());
    }

    /// <summary>
    /// A picture of all the sizes side by side, the small ones four times as large (every pixel kept), on a light
    /// and on a dark ground: the sheet the icon is judged by.
    /// </summary>
    public static void WritePreview(string path)
    {
        const int margin = 12, row = 280;
        int shown(int size) => size <= 64 ? size * 4 : size;
        int width = margin;
        foreach (int size in Sizes) width += Math.Max(shown(size), 112) + margin;
        using var sheet = new Bitmap(width, 2 * (row + margin) + margin);
        using var g = Graphics.FromImage(sheet);
        using (var light = new SolidBrush(Color.FromArgb(243, 243, 243))) g.FillRectangle(light, 0, 0, width, row + 2 * margin);
        using (var dark = new SolidBrush(Color.FromArgb(32, 32, 32))) g.FillRectangle(dark, 0, row + 2 * margin, width, row + margin);
        // The two grounds are drawn in one pass per size, so each picture is made only once.
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        int x = margin;
        for (int i = 0; i < Sizes.Length; i++)
        {
            using var drawn = TrayIcon.DrawGlyph(Sizes[i]);
            using var small = Scale(drawn, Sizes[i]);
            int side = shown(Sizes[i]);
            if (Sizes[i] > 64)
            {
                // The large one goes on reduced as it is; the filter is put back for the small ones.
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(small, new Rectangle(x, margin + (row - side) / 2, side, side));
                g.DrawImage(small, new Rectangle(x, row + 2 * margin + (row - side) / 2, side, side));
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.Half;
            }
            else
            {
                g.DrawImage(small, new Rectangle(x, margin + (row - side) / 2, side, side));
                g.DrawImage(small, new Rectangle(x, row + 2 * margin + (row - side) / 2, side, side));
            }
            x += Math.Max(side, 112) + margin;
        }
        sheet.Save(path, ImageFormat.Png);
    }

    private static Bitmap Scale(Bitmap source, int size)
    {
        var small = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(small);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingQuality = CompositingQuality.HighQuality;
        g.DrawImage(source, new Rectangle(-1, -1, size + 2, size + 2), new Rectangle(0, 0, source.Width, source.Height), GraphicsUnit.Pixel);
        return small;
    }
}
