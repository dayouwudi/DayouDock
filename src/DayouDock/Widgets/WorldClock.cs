using System.Drawing;
using System.Globalization;
using DayouDock.Config;
using DayouDock.Dock;

namespace DayouDock.Widgets;

/// <summary>
/// The world clock: a card at the top right of our own desktop with the time in the zones chosen (right-click),
/// this computer's own first. A zone where it is night (22:00–07:00) is dimmed and has a moon; where it is not the
/// same day as here, that is said (昨天 / 明天).
/// </summary>
internal sealed class WorldClock : WidgetWindow
{
    private const float Width = 232, PadX = 16, HeaderH = 36, RowH = 30, FooterH = 12;
    private const int NightFrom = 22, NightUntil = 7;

    private sealed record Row(ZoneInfo Zone, DateTimeOffset There, bool Night, int DaysFromHere);

    private readonly AppConfig _config;
    private readonly StringFormat _typo = new(StringFormat.GenericTypographic);
    private readonly List<ZoneInfo> _zones = new();
    private Font? _title, _date, _mark, _time, _cityCjk, _cityLatin;
    private float _fontDpi;
    private string _described = "";

    public WorldClock(DockApp dock, AppConfig config) : base(dock)
    {
        _config = config;
    }

    protected override string Name => "clock";
    protected override float Radius => 16f;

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

    protected override SizeF? Measure() => _zones.Count == 0 ? null : new SizeF(Width, HeaderH + RowH * _zones.Count + FooterH);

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

        var card = new RectangleF(Card.X, Card.Y, Card.Width, Card.Height);
        float left = card.Left + PadX * s, right = card.Right - PadX * s;
        DateTimeOffset now = DateTimeOffset.Now;

        // The title, and today's date on the right.
        float titleTop = card.Top + 10 * s;
        using (var title = new SolidBrush(Ink(dark ? 175 : 135)))
            g.DrawString("世界时钟", _title!, title, left, titleTop, _typo);
        string date = $"{now.Month}月{now.Day}日 周{"日一二三四五六"[(int)now.DayOfWeek]}";
        SizeF dateSize = g.MeasureString(date, _date!, new SizeF(float.MaxValue, float.MaxValue), _typo);
        float titleHeight = _title!.GetHeight(g);
        using (var dateBrush = new SolidBrush(Ink(dark ? 160 : 120)))
            g.DrawString(date, _date!, dateBrush, right - dateSize.Width, titleTop + (titleHeight - dateSize.Height) / 2, _typo);

        // One line per zone.
        var said = new List<string>();
        float rowTop = card.Top + HeaderH * s;
        foreach (Row row in Rows(now))
        {
            float middle = rowTop + RowH * s / 2;
            bool cjk = row.Zone.Name.Any(c => c >= 0x2E80);
            Font cityFont = cjk ? _cityCjk! : _cityLatin!;
            float x = left;
            if (row.Night)
            {
                DrawMoon(g, x + 4.5f * s, middle, 4.5f * s, Ink(dark ? 190 : 150));
                x += 14 * s;
            }
            using (var city = new SolidBrush(Ink(row.Night ? (dark ? 120 : 105) : (dark ? 235 : 205))))
                DrawMiddle(g, row.Zone.Name, cityFont, city, x, middle);
            string time = row.There.ToString("HH:mm", CultureInfo.InvariantCulture);
            SizeF timeSize = g.MeasureString(time, _time!, new SizeF(float.MaxValue, float.MaxValue), _typo);
            using (var timeBrush = new SolidBrush(Ink(row.Night ? (dark ? 150 : 135) : (dark ? 250 : 235))))
                g.DrawString(time, _time!, timeBrush, right - timeSize.Width, middle - timeSize.Height / 2, _typo);
            float beforeTime = right - timeSize.Width - 9 * s;
            if (row.DaysFromHere != 0)
            {
                string mark = row.DaysFromHere < 0 ? "昨天" : "明天";
                SizeF markSize = g.MeasureString(mark, _mark!, new SizeF(float.MaxValue, float.MaxValue), _typo);
                using var markBrush = new SolidBrush(Ink(dark ? 150 : 115));
                g.DrawString(mark, _mark!, markBrush, beforeTime - markSize.Width, middle - markSize.Height / 2, _typo);
            }
            said.Add(row.Zone.Name + " " + time + (row.Night ? " night" : "") + (row.DaysFromHere != 0 ? row.DaysFromHere < 0 ? " yesterday" : " tomorrow" : ""));
            rowTop += RowH * s;
        }
        _described = string.Join(", ", said);
    }

    /// <summary>Text standing in the middle of a line, its left edge at <paramref name="x"/>.</summary>
    private void DrawMiddle(Graphics g, string text, Font font, Brush brush, float x, float middle)
    {
        SizeF size = g.MeasureString(text, font, new SizeF(float.MaxValue, float.MaxValue), _typo);
        g.DrawString(text, font, brush, x, middle - size.Height / 2, _typo);
    }

    /// <summary>
    /// A small moon: a disc with a disc bitten out of it at the upper right. The bite is painted in the colour of the
    /// glass there (the blurred wallpaper changes little over so few pixels), not cut out: cutting would show what is
    /// behind the window.
    /// </summary>
    private void DrawMoon(Graphics g, float x, float middle, float radius, Color colour)
    {
        using (var moon = new SolidBrush(colour))
            g.FillEllipse(moon, x - radius, middle - radius, 2 * radius, 2 * radius);
        float s = Dock.Dpi;
        float biteX = x + 0.68f * s, biteY = middle - 0.54f * s, bite = radius * 0.84f;
        using var biteBrush = new SolidBrush(GlassColour(new RectangleF(biteX - bite / 3, biteY - bite / 3, bite * 2 / 3, bite * 2 / 3)));
        g.FillEllipse(biteBrush, biteX - bite, biteY - bite, 2 * bite, 2 * bite);
    }

    protected override string Describe() => _described;

    private void EnsureFonts()
    {
        if (_title is not null && _fontDpi == Dock.Dpi) return;
        DropFonts();
        _fontDpi = Dock.Dpi;
        _title = Dock.CreateFont("世界时钟", 12f);
        _date = Dock.CreateFont("周六", 11f);
        _mark = Dock.CreateFont("昨天", 10.5f);
        _time = Dock.CreateClockFont(17f);
        _cityCjk = Dock.CreateFont("北京", 13f);
        _cityLatin = Dock.CreateFont("New York", 13f);
    }

    private void DropFonts()
    {
        _title?.Dispose(); _date?.Dispose(); _mark?.Dispose(); _time?.Dispose(); _cityCjk?.Dispose(); _cityLatin?.Dispose();
        _title = _date = _mark = _time = _cityCjk = _cityLatin = null;
    }

    public override void Dispose()
    {
        DropFonts();
        _typo.Dispose();
        base.Dispose();
    }
}
