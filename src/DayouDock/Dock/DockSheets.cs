using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using DayouDock.Rendering;

namespace DayouDock.Dock;

/// <summary>
/// The entries of the dock that open one of the dock's own sheets instead of starting something. Their targets
/// start with "dayoudock:", so no file is behind them: the dock draws their icons, and a click opens the sheet.
/// </summary>
internal static class DockSheets
{
    public const string FilesTarget = "dayoudock:files";

    public static bool IsSheet(string target) => target.Equals(FilesTarget, StringComparison.OrdinalIgnoreCase);

    public static string Name(string target) => FilesTarget.Equals(target, StringComparison.OrdinalIgnoreCase) ? "文件" : target;

    /// <summary>A squircle tile with a folder: the mark of the files sheet.</summary>
    public static Bitmap FilesGlyph(int size)
    {
        var master = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
        using var g = Imaging.CreateGraphics(master);
        float side = size * 0.84f, o = (size - side) / 2f;
        var tile = new RectangleF(o, o, side, side);
        using var shape = Imaging.Squircle(tile);
        using var brush = new LinearGradientBrush(tile, Color.FromArgb(255, 246, 196, 96), Color.FromArgb(255, 214, 140, 40), LinearGradientMode.Vertical);
        g.FillPath(brush, shape);
        // A folder: the tab, then the body over it, both in white; a lighter band along the top of the body for the lid.
        using var front = new SolidBrush(Color.White);
        float x = tile.X + side * 0.18f, w = side * 0.64f, top = tile.Y + side * 0.30f, bottom = tile.Y + side * 0.72f;
        using var tab = Imaging.RoundedRect(new RectangleF(x, top, w * 0.42f, side * 0.14f), side * 0.04f);
        g.FillPath(front, tab);
        using var body = Imaging.RoundedRect(new RectangleF(x, top + side * 0.09f, w, bottom - top - side * 0.09f), side * 0.06f);
        g.FillPath(front, body);
        using var lid = new SolidBrush(Color.FromArgb(60, 214, 140, 40));
        using var band = Imaging.RoundedRect(new RectangleF(x, top + side * 0.09f, w, side * 0.10f), side * 0.05f);
        g.FillPath(lid, band);
        return master;
    }
}
