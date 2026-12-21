using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using DayouDock.Dock;
using DayouDock.Rendering;

namespace DayouDock.Widgets;

/// <summary>
/// The calendar: a card on our own desktop (in a column of its own to the left of the world clock, unless it was
/// carried elsewhere) showing a full month aligned to delaware design tokens — warm grey hairlines, secondary grey
/// weekday labels, light typography, and brand red (#C42828) reserved strictly for today and the selected day ring.
/// Only the days of the month shown are printed: the card is as tall as the weeks the month takes (five or six).
/// </summary>
internal sealed class CalendarWidget : WidgetWindow
{
    private const float Width = 280, PadX = 20;
    private const float HeaderH = 48, WeekdayH = 26, GridRowH = 34, PadBottom = 14;
    private const float GridLeft = PadX, ColW = (Width - 2 * PadX) / 7, GridTop = HeaderH + 1 + 6 + WeekdayH;
    private const int Nothing = -1, Today = 0, Back = 1, Forward = 2, Day = 100;
    private const float TodayLeft = Width - PadX - 104, TodayRight = Width - PadX - 50;

    private static readonly Color BrandRed = Color.FromArgb(0xC4, 0x28, 0x28);
    private static readonly Color WarmGrey = Color.FromArgb(0xD4, 0xD2, 0xD2);
    private static readonly Color BodyGrey = Color.FromArgb(0x3C, 0x3C, 0x3C);
    private static readonly Color SecondaryGrey = Color.FromArgb(0x5C, 0x56, 0x56);

    private int Weeks => ((FirstOfMonth(_month.AddMonths(1)) - GridStart()).Days + 6) / 7;
    private int GridDays => Weeks * 7;

    private DateTime _today, _month, _selected;
    private int _hover = Nothing;
    private Font? _title, _day, _weekday, _small;
    private float _fontDpi;
    private string _described = "";

    public CalendarWidget(DockApp dock) : base(dock)
    {
        _today = DateTime.Today;
        _month = FirstOfMonth(_today);
        _selected = _today;
    }

    protected override string Name => "calendar";

    protected override SizeF? Measure() => new(Width, GridTop + GridDays / 7 * GridRowH + PadBottom);

    public void Start()
    {
        FollowTheDay();
        _stale = true;
        Relayout();
    }

    protected override void OnMinute()
    {
        if (DateTime.Today == _today) return;
        FollowTheDay();
        _stale = true;
        Relayout();
    }

    private void FollowTheDay()
    {
        if (DateTime.Today == _today) return;
        DateTime was = _today;
        _today = DateTime.Today;
        if (_selected == was && _month == FirstOfMonth(was))
        {
            _selected = _today;
            _month = FirstOfMonth(_today);
        }
    }

    private float Scale => Dock.Dpi;
    private DateTime GridStart() => _month.AddDays(-(((int)_month.DayOfWeek + 6) % 7));
    private static DateTime FirstOfMonth(DateTime day) => new(day.Year, day.Month, 1);
    private bool OfTheMonth(DateTime date) => date.Year == _month.Year && date.Month == _month.Month;

    private int HitTest(Point p)
    {
        float s = Scale;
        float x = (p.X - Card.X) / s, y = (p.Y - Card.Y) / s;
        if (x < 0 || x > Width || y < 0 || y > (Measure()?.Height ?? 0)) return Nothing;
        if (y < HeaderH)
        {
            if (y < 10 || y > 38) return Nothing;
            if (x >= TodayLeft && x < Width - PadX - 46) return Today;
            if (x > Width - PadX - 46) return x > Width - PadX - 23 ? Forward : Back;
            return Nothing;
        }
        if (y < GridTop || y >= GridTop + GridDays / 7 * GridRowH) return Nothing;
        int column = (int)((x - GridLeft) / ColW), row = (int)((y - GridTop) / GridRowH);
        if (column < 0 || column >= 7 || row < 0 || row >= GridDays / 7 || x < GridLeft || x >= GridLeft + 7 * ColW) return Nothing;
        return OfTheMonth(GridStart().AddDays(row * 7 + column)) ? Day + row * 7 + column : Nothing;
    }

    protected override bool MoveCursor(Point p) => HitTest(p) == Nothing && Card.Contains(p);

    protected override void OnPointerMove(Point p)
    {
        int hover = HitTest(p);
        if (hover == _hover) return;
        _hover = hover;
        Repaint();
    }

    protected override void OnPointerLeave()
    {
        if (_hover == Nothing) return;
        _hover = Nothing;
        Repaint();
    }

    protected override void OnPointerClick(Point p)
    {
        int hit = HitTest(p);
        if (hit == Today) Log.Info(Choose(DateTime.Today));
        else if (hit == Back) Turn(-1);
        else if (hit == Forward) Turn(1);
        else if (hit >= Day && hit < Day + GridDays) Log.Info(Choose(GridStart().AddDays(hit - Day)));
    }

    private void Turn(int months)
    {
        _month = _month.AddMonths(months);
        Log.Info($"calendar: turned to {_month:yyyy-MM}");
        _hover = Nothing;
        Relayout();
    }

    private string Choose(DateTime day)
    {
        bool otherMonth = FirstOfMonth(day) != _month;
        _selected = day;
        _month = FirstOfMonth(day);
        _hover = Nothing;
        if (otherMonth) Relayout(); else Repaint();
        return $"calendar: {day:yyyy-MM-dd} chosen";
    }

    public string HoverForPicture(int x, int y)
    {
        _hover = HitTest(new Point(x, y));
        Repaint();
        return $"calendar: the pointer as if at {x},{y} (over: {_hover})";
    }

    protected override void Draw(Graphics g)
    {
        EnsureFonts();
        float s = Scale;
        bool dark = Dock.DarkTheme;

        Color PrimaryInk(int a = 255) => dark ? Color.FromArgb(a, 248, 248, 248) : Color.FromArgb(a, BodyGrey.R, BodyGrey.G, BodyGrey.B);
        Color SecondInk(int a = 255) => dark ? Color.FromArgb(a, 198, 196, 196) : Color.FromArgb(a, SecondaryGrey.R, SecondaryGrey.G, SecondaryGrey.B);
        Color RuleInk() => dark ? Color.FromArgb(72, 255, 255, 255) : Color.FromArgb(175, WarmGrey.R, WarmGrey.G, WarmGrey.B);
        Color accent = dark ? Dock.Accent : BrandRed;

        var card = new RectangleF(Card.X, Card.Y, Card.Width, Card.Height);
        float left = card.Left + PadX * s;
        float right = card.Right - PadX * s;

        // Title bar: month heading (light weight, sentence-clean) + Today action + month arrows.
        float lineH = HeaderH * s;
        float middle = card.Top + lineH / 2;
        string title = $"{_month.Year}年{_month.Month}月";
        using (var ink = new SolidBrush(PrimaryInk(dark ? 245 : 235)))
            g.Line(title, _title!, ink, left, card.Top, lineH);

        // Today button: subtle pill outline on hover, brand red text.
        {
            SizeF size = g.Measure("今天", _small!);
            float x = card.Left + TodayRight * s - size.Width;
            float y = card.Top + (lineH - size.Height) / 2;
            if (_hover == Today)
            {
                using var light = new SolidBrush(dark ? Color.FromArgb(30, 255, 255, 255) : Color.FromArgb(120, 255, 255, 255));
                using var shape = Imaging.RoundedRect(new RectangleF(x - 8 * s, y - 3 * s, size.Width + 16 * s, size.Height + 6 * s), 6 * s);
                g.FillPath(light, shape);
            }
            using var red = new SolidBrush(accent);
            g.Draw("今天", _small!, red, x, y);
        }

        foreach ((int which, float x) in new[] { (Back, right - 34 * s), (Forward, right - 10 * s) })
        {
            if (_hover == which)
            {
                using var light = new SolidBrush(dark ? Color.FromArgb(30, 255, 255, 255) : Color.FromArgb(120, 255, 255, 255));
                g.FillEllipse(light, x - 11 * s, middle - 11 * s, 22 * s, 22 * s);
            }
            int way = which == Forward ? 1 : -1;
            using var pen = new Pen(SecondInk(dark ? 215 : 195), 1.5f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            g.DrawLines(pen, new[]
            {
                new PointF(x - way * 2.5f * s, middle - 4.5f * s),
                new PointF(x + way * 3f * s, middle),
                new PointF(x - way * 2.5f * s, middle + 4.5f * s),
            });
        }

        // Warm grey hairline echoing the clock card divider.
        float ruleY = card.Top + HeaderH * s;
        using (var rule = new Pen(RuleInk(), 1f))
            g.DrawLine(rule, left, ruleY, right, ruleY);

        // Weekday labels, Monday first; weekends slightly quieter.
        float weekdayTop = ruleY + 1 + 6 * s;
        for (int i = 0; i < 7; i++)
        {
            bool weekend = i >= 5;
            using var ink = new SolidBrush(SecondInk(weekend ? (dark ? 140 : 155) : (dark ? 195 : 210)));
            Centred(g, "一二三四五六日"[i].ToString(), _weekday!, ink, card.Left + (GridLeft + (i + 0.5f) * ColW) * s, weekdayTop, WeekdayH * s);
        }

        // Days of the shown month only.
        DateTime first = GridStart();
        for (int i = 0; i < GridDays; i++)
        {
            DateTime date = first.AddDays(i);
            if (!OfTheMonth(date)) continue;
            int col = i % 7;
            bool weekend = col >= 5;
            float top = card.Top + (GridTop + i / 7 * GridRowH) * s;
            float cx = card.Left + (GridLeft + (col + 0.5f) * ColW) * s;
            float cy = top + GridRowH / 2 * s;
            bool isToday = date == _today, chosen = date == _selected;

            if (_hover == Day + i && !isToday && !chosen)
            {
                using var light = new SolidBrush(dark ? Color.FromArgb(26, 255, 255, 255) : Color.FromArgb(110, 255, 255, 255));
                using var shape = Imaging.RoundedRect(new RectangleF(cx - 14 * s, cy - 14 * s, 28 * s, 28 * s), 8 * s);
                g.FillPath(light, shape);
            }
            if (isToday)
            {
                using var disc = new SolidBrush(accent);
                g.FillEllipse(disc, cx - 13 * s, cy - 13 * s, 26 * s, 26 * s);
            }
            else if (chosen)
            {
                using var ring = new Pen(accent, 1.5f * s);
                g.DrawEllipse(ring, cx - 12.5f * s, cy - 12.5f * s, 25 * s, 25 * s);
            }

            Color dayColor = isToday ? Color.White : weekend ? SecondInk(dark ? 165 : 175) : PrimaryInk(dark ? 238 : 225);
            using var ink = new SolidBrush(dayColor);
            Centred(g, date.Day.ToString(CultureInfo.InvariantCulture), _day!, ink, cx, cy - 9 * s, 18 * s);
        }

        _described = $"{_month:yyyy-MM} shown, {_selected:yyyy-MM-dd} chosen";
    }

    private static void Centred(Graphics g, string text, Font font, Brush brush, float cx, float top, float height)
    {
        SizeF size = g.Measure(text, font);
        g.Draw(text, font, brush, cx - size.Width / 2, top + (height - size.Height) / 2);
    }

    protected override string Describe() => _described;

    private void EnsureFonts()
    {
        if (_title is not null && _fontDpi == Dock.Dpi) return;
        DropFonts();
        _fontDpi = Dock.Dpi;
        _title = Dock.CreateCardFont("年月", 16f);
        _day = Dock.CreateCardFont("0", 13f);
        _weekday = Dock.CreateCardFont("一", 10.5f);
        _small = Dock.CreateCardFont("今天", 11.5f);
    }

    private void DropFonts()
    {
        _title?.Dispose(); _day?.Dispose(); _weekday?.Dispose(); _small?.Dispose();
        _title = _day = _weekday = _small = null;
    }

    public override void Dispose()
    {
        DropFonts();
        base.Dispose();
    }
}
