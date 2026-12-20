using System.Drawing;

namespace DayouDock.Dock;

/// <summary>All pixel measurements of the dock, derived from DPI and settings. Everything scales together.</summary>
internal sealed class DockMetrics
{
    /// <summary>Scale factor (1.25 at 125%).</summary>
    public float Dpi;
    /// <summary>True for the left and right edges: items run top-to-bottom.</summary>
    public bool Vertical;

    public int IconBase;         // icon size at rest
    public int IconMax;          // icon size fully magnified
    public int Gap;              // space between neighbouring icons
    public int PlatePad;         // padding inside the plate, top and bottom
    public int PlateSidePad;     // padding inside the plate at both ends, so end icons can grow
    public int PlateHeight;
    public int PlateRadius;
    public int ShadowMargin;     // room around the plate for its drop shadow
    public int TooltipHeight;
    public int TooltipGap;
    public int TooltipRoom;      // space beyond the plate (toward the screen centre) for the tooltip
    public int DotSize;

    public int SeparatorExtra => Gap + 1;   // a separator adds one gap and one line on top of the normal gap

    // The measurements that do not depend on the icon size, in DIPs.
    public const float GapDip = 11, PlateSidePadDip = 22, ShadowMarginDip = 20;

    /// <summary>DIPs to pixels, rounded, never below one pixel.</summary>
    public static int Px(float dpi, float dip) => Math.Max(1, (int)MathF.Round(dip * dpi));

    /// <summary>Length of the plate along the dock when it holds <paramref name="items"/> icons of <paramref name="iconSizeDip"/> DIPs.</summary>
    public static float PlateLength(float dpi, int iconSizeDip, int items, bool separator)
    {
        int n = Math.Max(1, items);
        int length = n * Px(dpi, iconSizeDip) + Math.Max(0, n - 1) * Px(dpi, GapDip) + (separator ? Px(dpi, GapDip) + 1 : 0);
        return length + 2 * Px(dpi, PlateSidePadDip);
    }

    public static DockMetrics Create(float dpi, int iconSizeDip, double magnification, bool vertical)
    {
        int Px(float dip) => Math.Max(1, (int)MathF.Round(dip * dpi));
        int iconBase = Px(iconSizeDip);
        int iconMax = Math.Max(iconBase, (int)MathF.Round((float)(iconSizeDip * magnification) * dpi));
        int platePad = Px(10);
        return new DockMetrics
        {
            Dpi = dpi,
            Vertical = vertical,
            IconBase = iconBase,
            IconMax = iconMax,
            Gap = Px(GapDip),
            PlatePad = platePad,
            PlateSidePad = Px(PlateSidePadDip),
            PlateHeight = iconBase + 2 * platePad,
            PlateRadius = Px(22),
            ShadowMargin = Px(ShadowMarginDip),
            TooltipHeight = Px(26),
            TooltipGap = Px(6),
            // A magnified icon rises above the plate by its growth over the rest size, minus the plate's padding.
            TooltipRoom = Math.Max(0, iconMax - iconBase - platePad) + Px(6) + Px(26),
            DotSize = Px(4),
        };
    }
}

/// <summary>Where the dock sits: on screen, and where the plate and icons are inside the window.</summary>
internal sealed class Geometry
{
    /// <summary>Window rectangle in screen coordinates (physical pixels).</summary>
    public Rectangle Window;
    /// <summary>The glass plate, in window coordinates.</summary>
    public RectangleF Plate;
    /// <summary>Cross-axis coordinate of the icon edge nearest the screen edge.</summary>
    public float Baseline;
    /// <summary>Main-axis coordinate where the first icon slot starts.</summary>
    public float MainStart;
    /// <summary>Main-axis coordinate of the separator line, or NaN when there is none.</summary>
    public float SeparatorAt = float.NaN;
    public float PlateLength;
}
