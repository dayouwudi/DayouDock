using System.Drawing;
using System.Drawing.Imaging;
using DayouDock.Rendering;

namespace DayouDock.Widgets;

/// <summary>
/// How the cards on our own desktop put text on themselves: a line standing in the middle of a strip of a given
/// height, a line cut short with "…" where its room ends, and a badge (a small pill with a word in it).
/// </summary>
internal static class CardDrawing
{
    /// <summary>Room left and right of the word in a badge, in DIPs.</summary>
    private const float BadgePad = 6;

    // Living as long as the process: one pair for every card, never disposed.
    private static readonly StringFormat Typo = new(StringFormat.GenericTypographic);
    private static readonly StringFormat OneLine = new(StringFormat.GenericTypographic)
    {
        Trimming = StringTrimming.EllipsisCharacter,
        FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip,
        LineAlignment = StringAlignment.Center,
    };

    /// <summary>How much room the text takes on one line, without the overhang GDI+ adds by default.</summary>
    public static SizeF Measure(this Graphics g, string text, Font font) =>
        g.MeasureString(text, font, new SizeF(float.MaxValue, float.MaxValue), Typo);

    /// <summary>The text with its top left at x, y.</summary>
    public static void Draw(this Graphics g, string text, Font font, Brush brush, float x, float y) =>
        g.DrawString(text, font, brush, x, y, Typo);

    /// <summary>The text standing in the middle of a strip of <paramref name="height"/> that starts at <paramref name="y"/>.</summary>
    public static void Line(this Graphics g, string text, Font font, Brush brush, float x, float y, float height)
    {
        SizeF size = g.Measure(text, font);
        g.DrawString(text, font, brush, x, y + (height - size.Height) / 2, Typo);
    }

    /// <summary>The text on one line, standing in the middle of <paramref name="box"/>, cut short with "…" where the box ends.</summary>
    public static void Clipped(this Graphics g, string text, Font font, Brush brush, RectangleF box) =>
        g.DrawString(text, font, brush, box, OneLine);

    /// <summary>How wide a badge is for its word: the word and the room around it.</summary>
    public static float BadgeWidth(this Graphics g, string text, Font font, float dpi) =>
        g.Measure(text, font).Width + 2 * BadgePad * dpi;

    /// <summary>
    /// A badge: a pill of <paramref name="fill"/> as high and wide as <paramref name="box"/> (its width from
    /// <see cref="BadgeWidth"/>) with the word standing in its middle, in <paramref name="ink"/>.
    /// </summary>
    public static void Badge(this Graphics g, string text, Font font, Brush ink, Brush fill, RectangleF box)
    {
        using var shape = Imaging.RoundedRect(box, box.Height / 2);
        g.FillPath(fill, shape);
        // Put where its measured size says the middle is: a layout rectangle of GDI+ has been seen to leave such a word out.
        SizeF size = g.Measure(text, font);
        g.Draw(text, font, ink, box.Left + (box.Width - size.Width) / 2, box.Top + (box.Height - size.Height) / 2);
    }
}
