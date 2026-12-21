using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using DayouDock.Dock;
using DayouDock.Rendering;

namespace DayouDock.Widgets;

/// <summary>
/// The calendar: a card on our own desktop (in a column of its own to the left of the others, unless it was carried
/// elsewhere) with a month — the month's name at the head of the card, and at its end the way back to today in the
/// brand red, then the two arrows that turn the month. Today stands on a disc of that red, a day clicked ringed.
/// Only the days of the month shown are printed: the card is as tall as the weeks the month takes (five or six),
/// and nothing faint of the months around it fills the empty corners.
/// It is of this computer's clock alone: nothing is read from anywhere.
/// </summary>
internal sealed class CalendarWidget : WidgetWindow
{
    private const float Width = 292, PadX = 18;
    private const float HeaderH = 44, WeekdayH = 24, GridRowH = 32, PadBottom = 10;
    private const float GridLeft = PadX, ColW = (Width - 2 * PadX) / 7, GridTop = HeaderH + WeekdayH;
    /// <summary>The weeks the month shown takes — five or six, by where its first day falls; the card is only as tall as them.</summary>
    private int Weeks => ((FirstOfMonth(_month.AddMonths(1)) - GridStart()).Days + 6) / 7;
    private int GridDays => Weeks * 7;
    // What is under the pointer, as HitTest tells it.
    private const int Nothing = -1, Today = 0, Back = 1, Forward = 2, Day = 100;
    // The head of the card, in DIPs: the month's name at the left, then the way back to today, then the two arrows.
    // The month's name is 15 DIP and measured 140 wide; the today button starts clear of it and ends clear of the arrows.
    private const float TodayLeft = Width - PadX - 106, TodayRight = Width - PadX - 52;

    private DateTime _today, _month, _selected;   // the day that is today; the month shown; the day chosen (today, unless clicked)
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

    /// <summary>The card: the title line, the days of the week, as many weeks as the month takes.</summary>
    protected override SizeF? Measure() => new(Width, GridTop + GridDays / 7 * GridRowH + PadBottom);

    // ---------------------------------------------------------------- what the clock of the day tells it

    /// <summary>Shown (again): the day is gone over once more (it may have changed while the card was not shown).</summary>
    public void Start()
    {
        FollowTheDay();
        _stale = true;
        Relayout();
    }

    /// <summary>Once a minute, when the minute's timer fires: a new day is followed, unless somebody paged to another month or chose another day.</summary>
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

    // ---------------------------------------------------------------- the pointer

    private float Scale => Dock.Dpi;

    /// <summary>Where the grid of the month begins: the Monday of the week the first day of the month is in.</summary>
    private DateTime GridStart() => _month.AddDays(-(((int)_month.DayOfWeek + 6) % 7));

    private static DateTime FirstOfMonth(DateTime day) => new(day.Year, day.Month, 1);

    private bool OfTheMonth(DateTime date) => date.Year == _month.Year && date.Month == _month.Month;

    /// <summary>What is under the pointer (window pixels): a button, a day of the month — or nothing (the days of the months around it are not there).</summary>
    private int HitTest(Point p)
    {
        float s = Scale;
        float x = (p.X - Card.X) / s, y = (p.Y - Card.Y) / s;
        if (x < 0 || x > Width || y < 0 || y > (Measure()?.Height ?? 0)) return Nothing;
        if (y < HeaderH)
        {
            if (y < 10 || y > 36) return Nothing;                 // the title: carried from here
            if (x >= TodayLeft && x < Width - PadX - 48) return Today;
            if (x > Width - PadX - 48) return x > Width - PadX - 24 ? Forward : Back;
            return Nothing;
        }
        if (y < GridTop || y >= GridTop + GridDays / 7 * GridRowH) return Nothing;
        int column = (int)((x - GridLeft) / ColW), row = (int)((y - GridTop) / GridRowH);
        if (column < 0 || column >= 7 || row < 0 || row >= GridDays / 7 || x < GridLeft || x >= GridLeft + 7 * ColW) return Nothing;
        return OfTheMonth(GridStart().AddDays(row * 7 + column)) ? Day + row * 7 + column : Nothing;
    }

    /// <summary>Where nothing answers to a click, the card can be carried from.</summary>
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
        Relayout();   // the month may take another number of weeks: the card's height follows
    }

    /// <summary>The day clicked (or today again): it is the one ringed from now on, and the month shown is its, when it was not.</summary>
    private string Choose(DateTime day)
    {
        bool otherMonth = FirstOfMonth(day) != _month;
        _selected = day;
        _month = FirstOfMonth(day);
        _hover = Nothing;
        if (otherMonth) Relayout(); else Repaint();
        return $"calendar: {day:yyyy-MM-dd} chosen";
    }

    /// <summary>For a development picture: the pointer as if at window pixels x,y (<c>--preview … hover=calendar:120,90</c>).</summary>
    public string HoverForPicture(int x, int y)
    {
        _hover = HitTest(new Point(x, y));
        Repaint();
        return $"calendar: the pointer as if at {x},{y} (over: {_hover})";
    }

    // ---------------------------------------------------------------- drawing

    protected override void Draw(Graphics g)
    {
        EnsureFonts();
        float s = Scale;
        bool dark = Dock.DarkTheme;
        Color Ink(int alpha) => dark ? Color.FromArgb(alpha, 255, 255, 255) : Color.FromArgb(alpha, 0, 0, 0);
        // Ink on the light card is quiet: the main words at 215, the second words at 150 — the glass is pale and shows
        // the wallpaper, and a full black would sit on it like a stamp.
        int A(int darkA, int lightA) => dark ? darkA : lightA;

        var card = new RectangleF(Card.X, Card.Y, Card.Width, Card.Height);
        float right = card.Right - PadX * s;

        // The title line: the month's name at the left; at the end, the way back to today, then the two arrows.
        float lineH = HeaderH * s, middle = card.Top + lineH / 2;
        string title = $"{_month.Year}年{_month.Month}月";
        using (var ink = new SolidBrush(Ink(A(242, 215))))
            g.Line(title, _title!, ink, card.Left + PadX * s, card.Top, lineH);
        // The one action of this head, and the only colour that speaks here: back to today, in the brand red.
        {
            SizeF size = g.Measure("今天", _small!);
            float x = card.Left + TodayRight * s - size.Width, y = card.Top + (lineH - size.Height) / 2;
            if (_hover == Today)
            {
                using var light = new SolidBrush(dark ? Color.FromArgb(30, 255, 255, 255) : Color.FromArgb(96, 255, 255, 255));
                using var shape = Imaging.RoundedRect(new RectangleF(x - 7 * s, y - 3 * s, size.Width + 14 * s, size.Height + 6 * s), (size.Height + 6 * s) / 2);
                g.FillPath(light, shape);
            }
            using var red = new SolidBrush(Dock.Accent);
            g.Draw("今天", _small!, red, x, y);
        }
        foreach ((int which, float x) in new[] { (Back, right - 36 * s), (Forward, right - 12 * s) })
        {
            if (_hover == which)
            {
                using var light = new SolidBrush(dark ? Color.FromArgb(30, 255, 255, 255) : Color.FromArgb(110, 255, 255, 255));
                g.FillEllipse(light, x - 11 * s, middle - 11 * s, 22 * s, 22 * s);
            }
            int way = which == Forward ? 1 : -1;
            using var pen = new Pen(Ink(A(215, 150)), 1.6f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            g.DrawLines(pen, new[] { new PointF(x - way * 2.5f * s, middle - 4.5f * s), new PointF(x + way * 3f * s, middle), new PointF(x - way * 2.5f * s, middle + 4.5f * s) });
        }

        // The days of the week, Monday first, in the quiet grey of second words.
        for (int i = 0; i < 7; i++)
        {
            using var ink = new SolidBrush(Ink(A(175, 150)));
            Centred(g, "一二三四五六日"[i].ToString(), _weekday!, ink, card.Left + (GridLeft + (i + 0.5f) * ColW) * s, card.Top + HeaderH * s, WeekdayH * s);
        }

        // The month: as many weeks as it takes, only its own days, today on a red disc, the chosen day ringed in the same red.
        DateTime first = GridStart();
        Color accent = Dock.Accent;
        for (int i = 0; i < GridDays; i++)
        {
            DateTime date = first.AddDays(i);
            if (!OfTheMonth(date)) continue;
            float top = card.Top + (GridTop + i / 7 * GridRowH) * s, cx = card.Left + (GridLeft + (i % 7 + 0.5f) * ColW) * s, cy = top + GridRowH / 2 * s;
            bool isToday = date == _today, chosen = date == _selected;
            if (_hover == Day + i && !isToday && !chosen)
            {
                using var light = new SolidBrush(dark ? Color.FromArgb(26, 255, 255, 255) : Color.FromArgb(96, 255, 255, 255));
                using var shape = Imaging.RoundedRect(new RectangleF(cx - ColW / 2 * s, top + 3 * s, ColW * s, (GridRowH - 6) * s), 8 * s);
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
            using var ink = new SolidBrush(isToday ? Color.White : Ink(A(240, 215)));
            Centred(g, date.Day.ToString(CultureInfo.InvariantCulture), _day!, ink, cx, cy - 9 * s, 18 * s);
        }

        _described = $"{_month:yyyy-MM} shown, {_selected:yyyy-MM-dd} chosen";
    }

    /// <summary>Text standing in the middle of a strip of the given height, its middle at <paramref name="cx"/>.</summary>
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
        _title = Dock.CreateCardFont("年月", 15f);
        _day = Dock.CreateCardFont("0", 13.5f);
        _weekday = Dock.CreateCardFont("一", 10.5f);
        _small = Dock.CreateCardFont("今天", 11f);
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
