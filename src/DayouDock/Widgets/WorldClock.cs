using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using DayouDock.Config;
using DayouDock.Dock;

namespace DayouDock.Widgets;

/// <summary>
/// The world clock: a card on our own desktop (at the top right of the screen unless it was carried elsewhere) with
/// the time in the zones chosen (right-click), this computer's own first: two to a line, each with its city over a
/// large, light time. A zone where it is night (22:00–07:00) is dimmed and has a moon; where it is not the same day as
/// here, a small word at the end of the city line says so (昨天 / 明天).
/// </summary>
internal sealed class WorldClock : WidgetWindow
{
    private const float PadX = 20, PadTop = 14, PadBottom = 18, HeaderH = 42, CellW = 124, CellH = 60, ColGap = 16, RowGap = 12;
    private const float CityLineH = 18, Moon = 12, MarkGap = 6;
    private const int NightFrom = 22, NightUntil = 7;

    private sealed record Row(ZoneInfo Zone, DateTimeOffset There, bool Night, int DaysFromHere);

    private readonly AppConfig _config;
    private readonly List<ZoneInfo> _zones = new();
    private Font? _date, _mark, _time, _cityCjk, _cityLatin;
    private float _fontDpi;
    private string _described = "";

    public WorldClock(DockApp dock, AppConfig config) : base(dock)
    {
        _config = config;
    }

    protected override string Name => "clock";

    /// <summary>The zones to show, following the configuration. Unknown ids are left out and said once.</summary>
    public void ReadZones()
    {
        _zones.Clear();
        foreach (string id in Zones.Shown(_config))
        {
            if (Zones.Find(id) is { } zone) _zones.Add(zone);
            else Log.Warn($"world clock: Windows does not know the time zone '{id}'; it is left out");
        }
        _stale = true;
    }

    /// <summary>Two zones to a line (one line for one zone, three to a line from five): the card is as wide as its line, as high as its lines.</summary>
    private int Columns => Math.Min(3, (_zones.Count + 1) / 2);

    protected override SizeF? Measure() => _zones.Count == 0 ? null
        : new(2 * PadX + Columns * CellW + (Columns - 1) * ColGap,
              HeaderH + PadBottom + (_zones.Count + Columns - 1) / Columns * CellH + ((_zones.Count + Columns - 1) / Columns - 1) * RowGap);

    private IEnumerable<Row> Rows(DateTimeOffset now)
    {
        DateTime today = now.Date;
        foreach (ZoneInfo zone in _zones)
        {
            DateTimeOffset there = TimeZoneInfo.ConvertTime(now, zone.Zone);
            bool night = _config.WorldClock.DimAtNight && (there.Hour >= NightFrom || there.Hour < NightUntil);
            yield return new Row(zone, there, night, (there.Date - today).Days);
        }
    }

    protected override void Draw(Graphics g)
    {
        EnsureFonts();
        float s = Dock.Dpi;
        bool dark = Dock.DarkTheme;
        Color Ink(int alpha) => dark ? Color.FromArgb(alpha, 255, 255, 255) : Color.FromArgb(alpha, 0, 0, 0);
        // Ink on the light card is quiet: the main words at 215, the second words around 150 — the glass is pale and
        // shows the wallpaper, and a full black would sit on it like a stamp.
        int A(int darkA, int lightA) => dark ? darkA : lightA;

        var card = new RectangleF(Card.X, Card.Y, Card.Width, Card.Height);
        DateTimeOffset now = DateTimeOffset.Now;

        // Today's date.
        string date = $"{now.Month}月{now.Day}日 周{"日一二三四五六"[(int)now.DayOfWeek]}";
        using (var ink = new SolidBrush(Ink(A(208, 160))))
            g.Line(date, _date!, ink, card.Left + PadX * s, card.Top + PadTop * s, CityLineH * s);

        // One cell per zone, left to right, then down.
        int cols = Columns;
        var said = new List<string>();
        int index = 0;
        foreach (Row row in Rows(now))
        {
            var cell = new RectangleF(
                card.Left + (PadX + index % cols * (CellW + ColGap)) * s,
                card.Top + (HeaderH + index / cols * (CellH + RowGap)) * s, CellW * s, CellH * s);
            DrawCell(g, row, cell, dark, Ink, A);
            said.Add(row.Zone.Name + " " + row.There.ToString("HH:mm", CultureInfo.InvariantCulture) + (row.Night ? " night" : "") + (row.DaysFromHere != 0 ? row.DaysFromHere < 0 ? " yesterday" : " tomorrow" : ""));
            index++;
        }
        _described = string.Join(", ", said);
    }

    private void DrawCell(Graphics g, Row row, RectangleF cell, bool dark, Func<int, Color> ink, Func<int, int, int> A)
    {
        float s = Dock.Dpi;
        float cityLineH = CityLineH * s;

        // The city, with a moon first where it is night; where it is another day, the word for which day stands
        // at the end of the line, quiet grey, no pill — on this card a word says more than a coloured badge ever did.
        float x = cell.Left;
        if (row.Night)
        {
            using var moon = new SolidBrush(ink(A(190, 160)));
            using var crescent = Crescent(x, cell.Top + (cityLineH - Moon * s) / 2, Moon * s);
            g.FillPath(moon, crescent);
            x += (Moon + 5) * s;
        }
        string day = row.DaysFromHere == 0 ? "" : row.DaysFromHere < 0 ? "昨天" : "明天";
        Font cityFont = row.Zone.Name.Any(c => c >= 0x2E80) ? _cityCjk! : _cityLatin!;
        // The word stands where the name ends, a little apart. Where the whole name would not fit beside it, the
        // name gives way to its short form rather than to an ellipsis: "洛杉" says more than "洛…".
        SizeF wordSize = day.Length == 0 ? SizeF.Empty : g.Measure(day, _mark!);
        float room = cell.Right - x - (wordSize.IsEmpty ? 0f : wordSize.Width + MarkGap * s);
        string name = row.Zone.Name;
        if (!wordSize.IsEmpty && g.Measure(name, cityFont).Width > room)
        {
            string shortName = row.Zone.Short;
            if (g.Measure(shortName, cityFont).Width <= room) name = shortName;
        }
        using (var city = new SolidBrush(ink(row.Night ? A(150, 150) : A(225, 195))))
            g.Clipped(name, cityFont, city, new RectangleF(x, cell.Top, room, cityLineH));
        if (!wordSize.IsEmpty)
        {
            using var mark = new SolidBrush(ink(row.Night ? A(150, 130) : A(185, 150)));
            g.Line(day, _mark!, mark, cell.Right - wordSize.Width, cell.Top, cityLineH);
        }

        // The time, large and light.
        string time = row.There.ToString("HH:mm", CultureInfo.InvariantCulture);
        using var timeBrush = new SolidBrush(ink(row.Night ? A(165, 140) : A(245, 215)));
        g.Line(time, _time!, timeBrush, cell.Left, cell.Top + cityLineH, cell.Height - cityLineH);
    }

    /// <summary>
    /// A small crescent: a disc with a disc bitten out of it at the upper right. It is one closed line — the rim of
    /// the first disc, then the rim of the second, the other way round — so nothing has to be painted over the
    /// glass around it.
    /// </summary>
    private static GraphicsPath Crescent(float x, float y, float size)
    {
        var path = new GraphicsPath();
        float r = size / 2, cx = x + r, cy = y + r;                         // the moon itself
        float r2 = r * 0.86f, cx2 = cx + r * 0.42f, cy2 = cy - r * 0.30f;   // the bite
        float d = MathF.Sqrt((cx2 - cx) * (cx2 - cx) + (cy2 - cy) * (cy2 - cy));
        float phi = MathF.Atan2(cy2 - cy, cx2 - cx);
        // Where the two rims meet: as far from the line through both centres as this.
        float theta = MathF.Acos((d * d + r * r - r2 * r2) / (2 * d * r));
        float omega = MathF.Acos((d * d + r2 * r2 - r * r) / (2 * d * r2));
        const int steps = 32;
        var points = new PointF[2 * steps];
        int n = 0;
        for (int i = 0; i <= steps; i++)                                     // the moon's rim, the long way round
        {
            float a = phi + theta + (2 * MathF.PI - 2 * theta) * i / steps;
            points[n++] = new PointF(cx + r * MathF.Cos(a), cy + r * MathF.Sin(a));
        }
        for (int i = 1; i < steps; i++)                                      // the bite's rim, back the other way
        {
            float a = phi + MathF.PI + omega - 2 * omega * i / steps;
            points[n++] = new PointF(cx2 + r2 * MathF.Cos(a), cy2 + r2 * MathF.Sin(a));
        }
        path.AddPolygon(points);
        return path;
    }

    /// <summary>Nothing on the card answers to a click: it can be carried from anywhere on it.</summary>
    protected override bool MoveCursor(Point p) => Card.Contains(p);

    protected override string Describe() => _described;

    private void EnsureFonts()
    {
        if (_date is not null && _fontDpi == Dock.Dpi) return;
        DropFonts();
        _fontDpi = Dock.Dpi;
        _date = Dock.CreateCardFont("周六", 12.5f);
        _mark = Dock.CreateCardFont("昨天", 10.5f);
        _time = Dock.CreateClockFont(30f);
        _cityCjk = Dock.CreateCardFont("北京", 12f);
        _cityLatin = Dock.CreateCardFont("New York", 12f);
    }

    private void DropFonts()
    {
        _date?.Dispose(); _mark?.Dispose(); _time?.Dispose(); _cityCjk?.Dispose(); _cityLatin?.Dispose();
        _date = _mark = _time = _cityCjk = _cityLatin = null;
    }

    public override void Dispose()
    {
        DropFonts();
        base.Dispose();
    }
}
