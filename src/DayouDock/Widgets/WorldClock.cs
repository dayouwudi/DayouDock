using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using DayouDock.Config;
using DayouDock.Dock;

namespace DayouDock.Widgets;

/// <summary>
/// The world clock: a card on our own desktop (at the top right of the screen unless it was carried elsewhere) built
/// in two tiers — the local time large on the left with today's date and weekday balanced beside it, then a quiet
/// hairline separating the remaining zones as a neat single-column list (moon, city, optional 昨天 / 明天, right-aligned
/// time). Follows delaware design tokens: light typography, warm grey hairlines, brand red only for the small marker
/// on the local row.
/// </summary>
internal sealed class WorldClock : WidgetWindow
{
    private const float CardW = 280, PadX = 20, PadTop = 18, PadBottom = 14;
    private const float HeroH = 56, HeroGap = 12, DividerGap = 8, RowH = 34;
    private const float Moon = 11, LocalDot = 6;
    private const int NightFrom = 22, NightUntil = 7;

    private static readonly Color BrandRed = Color.FromArgb(0xC4, 0x28, 0x28);
    private static readonly Color WarmGrey = Color.FromArgb(0xD4, 0xD2, 0xD2);
    private static readonly Color BodyGrey = Color.FromArgb(0x3C, 0x3C, 0x3C);
    private static readonly Color SecondaryGrey = Color.FromArgb(0x5C, 0x56, 0x56);

    private sealed record Row(ZoneInfo Zone, DateTimeOffset There, bool Night, int DaysFromHere, bool IsLocal);

    private readonly AppConfig _config;
    private readonly List<ZoneInfo> _zones = new();
    private Font? _heroTime, _date, _weekday, _cityCjk, _cityLatin, _rowTime, _mark;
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

    private IEnumerable<Row> Rows(DateTimeOffset now)
    {
        DateTime today = now.Date;
        string localId = TimeZoneInfo.Local.Id;
        foreach (ZoneInfo zone in _zones)
        {
            DateTimeOffset there = TimeZoneInfo.ConvertTime(now, zone.Zone);
            bool night = _config.WorldClock.DimAtNight && (there.Hour >= NightFrom || there.Hour < NightUntil);
            bool isLocal = string.Equals(zone.Id, localId, StringComparison.OrdinalIgnoreCase);
            yield return new Row(zone, there, night, (there.Date - today).Days, isLocal);
        }
    }

    protected override SizeF? Measure()
    {
        if (_zones.Count == 0) return null;
        string localId = TimeZoneInfo.Local.Id;
        int others = _zones.Count(z => !string.Equals(z.Id, localId, StringComparison.OrdinalIgnoreCase));
        if (others == _zones.Count) others = Math.Max(0, _zones.Count - 1);
        float height = PadTop + HeroH + PadBottom;
        if (others > 0) height += HeroGap + 1 + DividerGap + others * RowH;
        return new(CardW, height);
    }

    protected override void Draw(Graphics g)
    {
        EnsureFonts();
        float s = Dock.Dpi;
        bool dark = Dock.DarkTheme;

        Color PrimaryInk(int a = 255) => dark ? Color.FromArgb(a, 248, 248, 248) : Color.FromArgb(a, BodyGrey.R, BodyGrey.G, BodyGrey.B);
        Color SecondInk(int a = 255) => dark ? Color.FromArgb(a, 200, 198, 198) : Color.FromArgb(a, SecondaryGrey.R, SecondaryGrey.G, SecondaryGrey.B);
        Color RuleInk() => dark ? Color.FromArgb(72, 255, 255, 255) : Color.FromArgb(175, WarmGrey.R, WarmGrey.G, WarmGrey.B);

        var card = new RectangleF(Card.X, Card.Y, Card.Width, Card.Height);
        float left = card.Left + PadX * s;
        float right = card.Right - PadX * s;
        float innerW = right - left;
        DateTimeOffset now = DateTimeOffset.Now;

        List<Row> all = Rows(now).ToList();
        Row hero = all.FirstOrDefault(r => r.IsLocal) ?? all[0];
        List<Row> others = all.Where(r => !ReferenceEquals(r, hero)).ToList();

        // Top tier: large light local time on the left; date and weekday + local city on the right.
        float heroTop = card.Top + PadTop * s;
        float heroH = HeroH * s;
        string heroTime = hero.There.ToString("HH:mm", CultureInfo.InvariantCulture);
        using (var timeBrush = new SolidBrush(PrimaryInk(dark ? 248 : 235)))
            g.Line(heroTime, _heroTime!, timeBrush, left - 2 * s, heroTop, heroH);

        // Right stack: "12月21日" over "周一 · 北京" with a tiny brand-red dot as the single delaware accent.
        string dateText = $"{now.Month}月{now.Day}日";
        string weekText = $"周{"日一二三四五六"[(int)now.DayOfWeek]} · {hero.Zone.Name}";
        SizeF dateSize = g.Measure(dateText, _date!);
        SizeF weekSize = g.Measure(weekText, _weekday!);
        float stackH = dateSize.Height + 4 * s + weekSize.Height;
        float stackTop = heroTop + (heroH - stackH) / 2;
        using (var dateBrush = new SolidBrush(PrimaryInk(dark ? 235 : 225)))
            g.Draw(dateText, _date!, dateBrush, right - dateSize.Width, stackTop);

        float weekY = stackTop + dateSize.Height + 4 * s;
        float weekX = right - weekSize.Width;
        using (var weekBrush = new SolidBrush(SecondInk(dark ? 200 : 210)))
            g.Draw(weekText, _weekday!, weekBrush, weekX, weekY);

        float dotSize = LocalDot * s;
        using (var dot = new SolidBrush(dark ? Dock.Accent : BrandRed))
            g.FillEllipse(dot, weekX - dotSize - 6 * s, weekY + (weekSize.Height - dotSize) / 2, dotSize, dotSize);

        var said = new List<string>
        {
            hero.Zone.Name + " " + heroTime + (hero.Night ? " night" : "") + (hero.DaysFromHere != 0 ? hero.DaysFromHere < 0 ? " yesterday" : " tomorrow" : "")
        };

        if (others.Count > 0)
        {
            float ruleY = heroTop + heroH + HeroGap * s;
            using (var rule = new Pen(RuleInk(), 1f))
                g.DrawLine(rule, left, ruleY, right, ruleY);

            float y = ruleY + 1 + DividerGap * s;
            for (int i = 0; i < others.Count; i++)
            {
                Row row = others[i];
                var line = new RectangleF(left, y, innerW, RowH * s);
                DrawRow(g, row, line, dark, PrimaryInk, SecondInk);
                if (i < others.Count - 1)
                {
                    using var rowRule = new Pen(dark ? Color.FromArgb(26, 255, 255, 255) : Color.FromArgb(72, WarmGrey.R, WarmGrey.G, WarmGrey.B), 1f);
                    g.DrawLine(rowRule, left, line.Bottom, right, line.Bottom);
                }
                said.Add(row.Zone.Name + " " + row.There.ToString("HH:mm", CultureInfo.InvariantCulture)
                    + (row.Night ? " night" : "") + (row.DaysFromHere != 0 ? row.DaysFromHere < 0 ? " yesterday" : " tomorrow" : ""));
                y += RowH * s;
            }
        }

        _described = string.Join(", ", said);
    }

    private void DrawRow(Graphics g, Row row, RectangleF line, bool dark, Func<int, Color> primaryInk, Func<int, Color> secondInk)
    {
        float s = Dock.Dpi;
        float x = line.Left;

        // Subtle crescent moon only for night zones; otherwise reserve no extra clutter so city names stay crisp.
        if (row.Night)
        {
            using var moon = new SolidBrush(secondInk(dark ? 185 : 165));
            using var crescent = Crescent(x, line.Top + (line.Height - Moon * s) / 2, Moon * s);
            g.FillPath(moon, crescent);
            x += (Moon + 6) * s;
        }

        string time = row.There.ToString("HH:mm", CultureInfo.InvariantCulture);
        SizeF timeSize = g.Measure(time, _rowTime!);
        using (var timeBrush = new SolidBrush(row.Night ? secondInk(dark ? 185 : 185) : primaryInk(dark ? 238 : 225)))
            g.Line(time, _rowTime!, timeBrush, line.Right - timeSize.Width, line.Top, line.Height);

        float rightLimit = line.Right - timeSize.Width - 10 * s;
        string day = row.DaysFromHere == 0 ? "" : row.DaysFromHere < 0 ? "昨天" : "明天";
        if (day.Length > 0)
        {
            SizeF daySize = g.Measure(day, _mark!);
            using var dayBrush = new SolidBrush(secondInk(row.Night ? 155 : 185));
            g.Line(day, _mark!, dayBrush, rightLimit - daySize.Width, line.Top, line.Height);
            rightLimit -= daySize.Width + 8 * s;
        }

        Font cityFont = row.Zone.Name.Any(c => c >= 0x2E80) ? _cityCjk! : _cityLatin!;
        using var cityBrush = new SolidBrush(row.Night ? secondInk(dark ? 168 : 175) : primaryInk(dark ? 228 : 215));
        g.Clipped(row.Zone.Name, cityFont, cityBrush, new RectangleF(x, line.Top, Math.Max(8 * s, rightLimit - x), line.Height));
    }

    /// <summary>
    /// A small crescent: a disc with a disc bitten out of it at the upper right. It is one closed line — the rim of
    /// the first disc, then the rim of the second, the other way round — so nothing has to be painted over the
    /// glass around it.
    /// </summary>
    private static GraphicsPath Crescent(float x, float y, float size)
    {
        var path = new GraphicsPath();
        float r = size / 2, cx = x + r, cy = y + r;
        float r2 = r * 0.86f, cx2 = cx + r * 0.42f, cy2 = cy - r * 0.30f;
        float d = MathF.Sqrt((cx2 - cx) * (cx2 - cx) + (cy2 - cy) * (cy2 - cy));
        float phi = MathF.Atan2(cy2 - cy, cx2 - cx);
        float theta = MathF.Acos((d * d + r * r - r2 * r2) / (2 * d * r));
        float omega = MathF.Acos((d * d + r2 * r2 - r * r) / (2 * d * r2));
        const int steps = 32;
        var points = new PointF[2 * steps];
        int n = 0;
        for (int i = 0; i <= steps; i++)
        {
            float a = phi + theta + (2 * MathF.PI - 2 * theta) * i / steps;
            points[n++] = new PointF(cx + r * MathF.Cos(a), cy + r * MathF.Sin(a));
        }
        for (int i = 1; i < steps; i++)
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
        if (_heroTime is not null && _fontDpi == Dock.Dpi) return;
        DropFonts();
        _fontDpi = Dock.Dpi;
        _heroTime = Dock.CreateClockFont(42f);
        _date = Dock.CreateCardFont("12月21日", 14.5f);
        _weekday = Dock.CreateCardFont("周一", 11.5f);
        _cityCjk = Dock.CreateCardFont("北京", 13f);
        _cityLatin = Dock.CreateCardFont("New York", 13f);
        _rowTime = Dock.CreateClockFont(19f);
        _mark = Dock.CreateCardFont("昨天", 10.5f);
    }

    private void DropFonts()
    {
        _heroTime?.Dispose(); _date?.Dispose(); _weekday?.Dispose();
        _cityCjk?.Dispose(); _cityLatin?.Dispose(); _rowTime?.Dispose(); _mark?.Dispose();
        _heroTime = _date = _weekday = _cityCjk = _cityLatin = _rowTime = _mark = null;
    }

    public override void Dispose()
    {
        DropFonts();
        base.Dispose();
    }
}
