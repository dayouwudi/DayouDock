using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace DayouDock.Rendering;

/// <summary>
/// Turns arbitrary Windows icons into a uniform, macOS-like tile: full-bleed artwork is clipped to a squircle,
/// free-standing glyphs are centered at a consistent visual size on a transparent canvas.
/// </summary>
internal static class TileBuilder
{
    public const int MasterSize = 256;

    private const float TileFraction = 0.84f;   // full-bleed artwork fills this share of the canvas
    private const float GlyphFraction = 0.80f;  // free-standing glyphs are normalized to this
    private const float TileCoverage = 0.70f;   // above this opaque coverage, treat artwork as a tile

    public static Bitmap BuildMaster(Bitmap icon)
    {
        var master = new Bitmap(MasterSize, MasterSize, PixelFormat.Format32bppPArgb);
        var scan = Imaging.ScanAlpha(icon);
        if (scan.Bounds.Width <= 0 || scan.Bounds.Height <= 0) return master;

        // Size by the clearly opaque pixels so a faint drop shadow doesn't shrink the artwork.
        Rectangle box = scan.SolidBounds;
        double coverage = scan.PixelsOver128 / (double)(box.Width * box.Height);
        bool squareish = box.Width >= box.Height * 0.6 && box.Width <= box.Height * 1.67;
        bool isTile = coverage >= TileCoverage && squareish;

        using var g = Imaging.CreateGraphics(master);
        using var ia = Imaging.NewTileFlipAttributes();
        var src = new RectangleF(box.X, box.Y, box.Width, box.Height);

        if (isTile)
        {
            float side = MasterSize * TileFraction;
            float scale = MathF.Max(side / box.Width, side / box.Height);
            float dw = box.Width * scale, dh = box.Height * scale;
            var dest = new RectangleF((MasterSize - dw) / 2f, (MasterSize - dh) / 2f, dw, dh);
            using var shape = Imaging.Squircle(new RectangleF((MasterSize - side) / 2f, (MasterSize - side) / 2f, side, side));
            g.SetClip(shape);
            Imaging.DrawSubpixel(g, icon, dest, src, ia);
            g.ResetClip();
        }
        else
        {
            float scale = MathF.Min(MasterSize * GlyphFraction / box.Width, MasterSize * GlyphFraction / box.Height);
            float dw = box.Width * scale, dh = box.Height * scale;
            var dest = new RectangleF((MasterSize - dw) / 2f, (MasterSize - dh) / 2f, dw, dh);
            Imaging.DrawSubpixel(g, icon, dest, src, ia);
        }
        return master;
    }
}
