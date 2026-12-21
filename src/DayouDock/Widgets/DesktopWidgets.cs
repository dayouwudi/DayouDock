using System.Drawing;
using DayouDock.Config;
using DayouDock.Dock;
using DayouDock.Platform;

namespace DayouDock.Widgets;

/// <summary>
/// The cards lying on our own desktop: the world clock at the top right of the screen, and the calendar in a column
/// of its own to the left of it — unless they were carried elsewhere (the configuration keeps where). They exist only
/// while our own desktop is shown, go to the bottom of the order of windows whenever the desktop puts itself back in
/// place, and are brought in line with the configuration by <see cref="Apply"/>.
/// </summary>
internal sealed class DesktopWidgets : IDisposable
{
    private readonly DockApp _dock;
    private readonly AppConfig _config;
    private readonly OwnDesktop _desktop;
    private WorldClock? _clock;
    private CalendarWidget? _calendar;

    /// <summary>True while a development picture is made: the cards are drawn, their windows stay hidden.</summary>
    public bool Previewing { get; set; }

    public DesktopWidgets(DockApp dock, AppConfig config, OwnDesktop desktop)
    {
        _dock = dock;
        _config = config;
        _desktop = desktop;
        desktop.OrderAsserted += PlaceThem;
        desktop.CoverMayHaveChanged += UncoverThem;
    }

    public bool Any => _clock is not null || _calendar is not null;

    /// <summary>Brings the cards in line with the configuration and with whether our own desktop is showing.</summary>
    public void Apply()
    {
        bool desktop = _config.Desktop.Enabled;
        WorldClockSettings clock = _config.WorldClock;
        if (!desktop || !clock.Enabled || Zones.Shown(_config).Count == 0)
        {
            if (_clock is not null) Log.Info("world clock: gone");
            _clock?.Dispose();
            _clock = null;
        }
        else
        {
            if (_clock is null)
            {
                _clock = new WorldClock(_dock, _config) { MenuRequested = ShowClockMenu };
                _clock.PlacedByHand += where => Keep(clock, where);
            }
            _clock.ReadZones();
            _clock.Placed = Where(clock.Place);
        }

        CalendarSettings calendar = _config.Calendar;
        if (!desktop || !calendar.Enabled)
        {
            if (_calendar is not null) Log.Info("calendar: gone");
            _calendar?.Dispose();
            _calendar = null;
        }
        else
        {
            if (_calendar is null)
            {
                _calendar = new CalendarWidget(_dock) { MenuRequested = ShowCalendarMenu };
                _calendar.PlacedByHand += where => Keep(calendar, where);
            }
            _calendar.Placed = Where(calendar.Place);
        }

        Update();

        if (_calendar is { } shown && !Previewing) shown.Start();
    }

    /// <summary>Where a card was put by hand, as the card is told (null: nowhere yet).</summary>
    private static PointF? Where(CardPlace? place) => place is null ? null : new PointF((float)place.Left, (float)place.Top);

    private static CardPlace PlaceOf(PointF where) => new() { Left = Math.Round(where.X, 1), Top = Math.Round(where.Y, 1) };

    /// <summary>
    /// Where a card was just put by hand goes into the configuration, saved at once: it must not be lost to a crash.
    /// The clock gone from the top of the first column, the calendar takes that column.
    /// </summary>
    private void Keep(WorldClockSettings settings, PointF where)
    {
        settings.Place = PlaceOf(where);
        _config.Save();
        Update();
    }

    private void Keep(CalendarSettings settings, PointF where)
    {
        settings.Place = PlaceOf(where);
        _config.Save();
    }

    /// <summary>Places, makes the glass and paints every card, each as far as it needs it.</summary>
    public void Update()
    {
        // The cards nobody moved are stacked from the top of the screen at its right edge. The calendar gets a column of
        // its own to the left of the clock's; only when the clock was moved away does it take that one.
        float below = WidgetWindow.EdgeGap;   // where the next card of the first column goes, from the top of the screen
        float column = 0;                     // how far that column reaches in from the right edge of the screen
        if (_clock is { } clock)
        {
            clock.Previewing = Previewing;
            clock.RestsOn(Underneath(clock));
            float bottom = clock.Update(Monitor, below);
            if (clock.Placed is null) { below = bottom; column = clock.WidthDips; }
        }
        if (_calendar is { } calendar)
        {
            calendar.Previewing = Previewing;
            calendar.RestsOn(Underneath(calendar));
            calendar.Update(Monitor, WidgetWindow.EdgeGap, column > 0 ? column + WidgetWindow.EdgeGap : 0);
        }
    }

    /// <summary>The screen the dock is on, the whole of it: the cards keep to its right edge.</summary>
    private Rectangle Monitor => _dock.MonitorArea;

    /// <summary>
    /// The window a card lies on: our desktop's window of the screen the card is on (the first one when there is no
    /// such screen yet), or none when our own desktop has no windows.
    /// </summary>
    private nint Underneath(WidgetWindow widget)
    {
        DesktopWindow? window = _desktop.Windows.FirstOrDefault(w => w.Bounds.Contains(widget.Bounds.Location)) ?? _desktop.Windows.FirstOrDefault();
        return window?.Handle ?? 0;
    }

    private void PlaceThem()
    {
        // The desktop's window is about to go to the very bottom: the cards go there first, so that it ends up below them.
        _clock?.GoToTheBottom();
        _calendar?.GoToTheBottom();
        UncoverThem();
    }

    private void UncoverThem()
    {
        _clock?.Uncover();
        _calendar?.Uncover();
    }

    // ---------------------------------------------------------------- what the menus ask for

    private void ShowClockMenu(Point at) => _dock.ShowClockMenu(at);
    private void ShowCalendarMenu(Point at) => _dock.ShowCalendarMenu(at);

    /// <summary>A card back to where the cards go by default (“放回默认位置”); the other is stacked around it as before.</summary>
    public void BackToTheDefault(string card)
    {
        if (card == "clock") _clock?.Placed = null;
        else if (card == "calendar") _calendar?.Placed = null;
        Update();
    }

    // ---------------------------------------------------------------- development aids

    /// <summary>What the minute brings, now, for every card: said in the log (<c>--poke clocktick</c>).</summary>
    public string Tick(bool paintAnyway) =>
        string.Join("; ", new[] { _clock?.Tick(paintAnyway), _calendar?.Tick(paintAnyway) }.Where(part => part is not null));

    /// <summary>Adds a time zone to the world clock or takes it out, as choosing it in the menu does (<c>--poke zone:…</c>).</summary>
    public string ToggleZone(string id) => _dock.ToggleClockZone(id);

    /// <summary>For a development picture: a card carried to where it is asked for (<c>--preview … drag=clock:600,300</c>).</summary>
    public string Carry(string card, float x, float y) => card switch
    {
        "clock" => _clock?.CarryForPicture(x, y) ?? "no world clock is shown",
        "calendar" => _calendar?.CarryForPicture(x, y) ?? "no calendar is shown",
        _ => $"no card is called '{card}'",
    };

    /// <summary>For a development picture: the pointer as if at window pixels x,y of the calendar (<c>hover=calendar:120,90</c>).</summary>
    public string Hover(string card, int x, int y) => card switch
    {
        "calendar" => _calendar?.HoverForPicture(x, y) ?? "no calendar is shown",
        _ => $"no card is called '{card}'",
    };

    public void SavePictures(string prefix)
    {
        _clock?.SavePictures(prefix + "-clock");
        _calendar?.SavePictures(prefix + "-calendar");
    }

    public void Dispose()
    {
        _desktop.OrderAsserted -= PlaceThem;
        _desktop.CoverMayHaveChanged -= UncoverThem;
        _clock?.Dispose();
        _clock = null;
        _calendar?.Dispose();
        _calendar = null;
    }
}
