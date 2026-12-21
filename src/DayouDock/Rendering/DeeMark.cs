using System.Drawing;

namespace DayouDock.Rendering;

/// <summary>
/// The brand's "dee" mark, drawn from its official vector (a field 207.1 by 211 units): a ring with a straight stem up
/// its right side, and a dot inside the ring. The same mark is on the "more apps" tile on the dock and on the round
/// button in the corner of the screen that brings the dock out, so its proportions are written once, here.
/// The brand's own colours: the red ground, and the lighter red of the dot.
/// </summary>
internal static class DeeMark
{
    public static readonly Color Red = Color.FromArgb(255, 0xC4, 0x28, 0x28);
    public static readonly Color Dot = Color.FromArgb(255, 0xEF, 0x46, 0x3C);

    /// <summary>
    /// Draws the mark in the colour <paramref name="mark"/> over a square field of side <paramref name="side"/> whose
    /// top left corner is (<paramref name="x"/>, <paramref name="y"/>), as large as the brand draws it in its square:
    /// the mark is 62 % of the field's height, centred. The ground under it is whatever the caller painted.
    /// </summary>
    public static void Draw(Graphics g, float x, float y, float side, Color mark)
    {
        // The vector's units, measured from the centre of its field, scaled to the field on screen.
        const float fx = 103.55f, fy = 105.5f;
        float k = side / 211f, cx = x + side / 2f, cy = y + side / 2f;
        float X(float u) => cx + (u - fx) * k;
        float Y(float v) => cy + (v - fy) * k;
        using var brush = new SolidBrush(mark);
        // The ring: an ellipse as tall as it is wide to the eye (the vector's is a touch wider on the right).
        g.FillEllipse(brush, X(59.9f), Y(83.7f), 88.1f * k, 87.6f * k);
        // The stem: as wide as the ring, against its right side, from the top of the mark down to the ring's middle.
        g.FillRectangle(brush, X(133.5f), Y(39.6f), 14.5f * k, 87.9f * k);
        // The dot: the ground showing through, in the brand's lighter red.
        using var dot = new SolidBrush(Dot);
        g.FillEllipse(dot, X(74.3f), Y(97.7f), 59.2f * k, 59.6f * k);
    }
}
