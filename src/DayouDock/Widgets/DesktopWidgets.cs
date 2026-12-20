using System.Drawing;
using DayouDock.Config;
using DayouDock.Dock;
using DayouDock.Platform;

namespace DayouDock.Widgets;

/// <summary>
/// The cards lying on our own desktop (the world clock, the to-do list), at the top right of the screen, one under
/// the other. They exist only while our own desktop is shown, go to the bottom of the order of windows whenever the
/// desktop puts itself back in place, and are brought in line with the configuration by <see cref="Apply"/>.
/// </summary>
internal sealed class DesktopWidgets : IDisposable
{
    private readonly DockApp _dock;
    private readonly AppConfig _config;
    private readonly OwnDesktop _desktop;
    private readonly TodoStore _todos;
    private WorldClock? _clock;
    private TodoWidget? _todo;

    /// <summary>True while a development picture is made: the cards are drawn, their windows stay hidden.</summary>
    public bool Previewing { get; set; }

    public DesktopWidgets(DockApp dock, AppConfig config, OwnDesktop desktop)
    {
        _dock = dock;
        _config = config;
        _desktop = desktop;
        _todos = new TodoStore(AppConfig.TodosPath);
        desktop.OrderAsserted += PlaceThem;
        desktop.CoverMayHaveChanged += UncoverThem;
    }

    public bool Any => _clock is not null || _todo is not null;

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
            if (_clock is null) _clock = new WorldClock(_dock, _config) { MenuRequested = ShowClockMenu };
            _clock.ReadZones();
        }

        if (!desktop || !_config.Todo.Enabled)
        {
            if (_todo is not null) Log.Info("to-do list: gone");
            _todo?.Dispose();
            _todo = null;
        }
        else _todo ??= new TodoWidget(_dock, _todos) { MenuRequested = ShowTodoMenu };

        Update();
    }

    /// <summary>Places, makes the glass and paints every card, each as far as it needs it.</summary>
    public void Update()
    {
        float below = WidgetWindow.EdgeGap;   // the top of the first card, from the top of the screen
        if (_clock is { } clock)
        {
            clock.Previewing = Previewing;
            clock.RestsOn(Underneath(clock));
            below = clock.Update(Monitor, below);
        }
        if (_todo is { } todo)
        {
            todo.Previewing = Previewing;
            todo.RestsOn(Underneath(todo));
            todo.Update(Monitor, below);
        }
    }

    /// <summary>The screen the dock is on, the whole of it: the cards keep to its top right.</summary>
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
        _todo?.GoToTheBottom();
        UncoverThem();
    }

    private void UncoverThem()
    {
        _clock?.Uncover();
        _todo?.Uncover();
    }

    // ---------------------------------------------------------------- what the menus ask for

    private void ShowClockMenu(Point at) => _dock.ShowClockMenu(at);
    private void ShowTodoMenu(Point at) => _dock.ShowTodoMenu(at, null);

    public (string Text, bool Done)? Todo(Guid id) => _todos.Find(id) is { } item ? (item.Text, item.Done) : null;

    public void ToggleTodo(Guid id)
    {
        if (_todos.Find(id) is { } item) _todo?.Toggle(item);
    }

    public void RemoveTodo(Guid id)
    {
        if (_todos.Find(id) is { } item) _todo?.Remove(item);
    }

    public void ClearDoneTodos() => _todos.ClearDone();

    // ---------------------------------------------------------------- development aids

    /// <summary>What the minute brings, now, for every card: said in the log (<c>--poke clocktick</c>).</summary>
    public string Tick(bool paintAnyway) =>
        string.Join("; ", new[] { _clock?.Tick(paintAnyway), _todo?.Tick(paintAnyway) }.Where(part => part is not null));

    /// <summary>Adds a time zone to the world clock or takes it out, as choosing it in the menu does (<c>--poke zone:…</c>).</summary>
    public string ToggleZone(string id) => _dock.ToggleClockZone(id);

    /// <summary>Opens the box to type a to-do in (<c>--poke todoedit</c>).</summary>
    public string OpenTodoEdit()
    {
        if (_todo is null) return "no to-do list is shown";
        _todo.OpenEdit();
        return "to-do list: asked to open the box to type in";
    }

    /// <summary>Text typed into that box, then Enter (<c>--poke todo:…</c>).</summary>
    public string TypeTodo(string text)
    {
        if (_todo is null) return "no to-do list is shown";
        return _todo.TypeIn(text) ? $"to-do list: typed '{text}' and Enter" : "the box to type in is not open";
    }

    public void SavePictures(string prefix)
    {
        _clock?.SavePictures(prefix + "-clock");
        _todo?.SavePictures(prefix + "-todo");
    }

    public void Dispose()
    {
        _desktop.OrderAsserted -= PlaceThem;
        _desktop.CoverMayHaveChanged -= UncoverThem;
        _clock?.Dispose();
        _clock = null;
        _todo?.Dispose();
        _todo = null;
    }
}
