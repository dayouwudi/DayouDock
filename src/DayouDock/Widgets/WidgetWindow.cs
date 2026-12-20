using System.Drawing;
using System.Drawing.Imaging;
using DayouDock.Dock;
using DayouDock.Native;
using DayouDock.Platform;

namespace DayouDock.Widgets;

/// <summary>
/// A small card lying on our own desktop, the way a widget does. It is drawn as the dock is (blurred wallpaper under
/// a tint, baked into one picture), in a window of its own that is not on top: it sits right above the desktop's
/// window and below every other window, so it is seen only where nothing else covers it. It is painted again once a
/// minute, and only while nothing covers it: a covered card waits until it is uncovered. A click on it takes the
/// focus from no window.
/// </summary>
internal abstract class WidgetWindow : IDisposable
{
    private const uint WM_POWERBROADCAST = 0x0218, PBT_APMRESUMEAUTOMATIC = 0x0012;
    private const nint MinuteTimer = 1;
    internal const float EdgeGap = 20;          // DIPs from the edge of the screen to the card, and between cards
    private const float Margin = 28;            // DIPs around the card inside its window: room for its shadow

    /// <summary>Its name in window titles, pictures and the log: "clock", "todo". Capitalised, it is the window's title.</summary>
    protected abstract string Name { get; }

    protected readonly DockApp Dock;
    protected readonly LayeredWindow Window;

    private Bitmap? _glass;
    private object? _glassKey;
    private Rectangle _card;       // the card inside its window
    private bool _shown;
    protected bool _disposed;
    private nint _underneath;      // the window this one lies on: the desktop's window, as last told
    private int _ticks;            // minutes that passed since the card was shown
    /// <summary>What the card shows is behind (the minute passed while it was covered): paint it as soon as it is in the clear.</summary>
    protected bool _stale;

    /// <summary>True while a development picture is taken: the window stays hidden, its surface is what is looked at.</summary>
    public bool Previewing { get; set; }

    protected WidgetWindow(DockApp dock)
    {
        Dock = dock;
        Window = new LayeredWindow(0, 0, 8, 8, "DayouDock." + Name, topmost: false) { MessageHandler = OnMessage };
    }

    public nint Handle => Window.Handle;
    public bool Visible => Window.Visible;
    public Rectangle Bounds => Window.Bounds;
    protected Rectangle Card => _card;

    /// <summary>A right-click on the card, in screen coordinates.</summary>
    public Action<Point>? MenuRequested { get; set; }

    // ---------------------------------------------------------------- look

    private Rectangle _monitor;   // where the card was last placed
    private float _below;

    /// <summary>What the card shows changed size (the list grew, say): placed and painted again where it is.</summary>
    public void Relayout()
    {
        if (!_disposed && _monitor.Width > 0) Update(_monitor, _below);
    }

    /// <summary>
    /// Brings the card up to date: its place (top right of <paramref name="monitor"/>, its top <paramref name="below"/>
    /// DIPs from the top of the screen), its glass and what it shows. Nothing is done twice that is already right.
    /// Returns where its bottom is from the top of the screen, in DIPs.
    /// </summary>
    public float Update(Rectangle monitor, float below)
    {
        _monitor = monitor;
        _below = below;
        float dpi = Dock.Dpi;
        int gap = Px(dpi, EdgeGap), margin = Px(dpi, Margin);
        SizeF wanted = Measure() ?? new SizeF(0, 0);
        int width = Px(dpi, wanted.Width), height = Px(dpi, wanted.Height);
        Rectangle bounds = new(monitor.Right - gap - width - margin, monitor.Top + Px(dpi, below) - margin, width + 2 * margin, height + 2 * margin);
        _card = new Rectangle(margin, margin, width, height);
        if (Window.Bounds != bounds || Window.Width != bounds.Width || Window.Height != bounds.Height)
        {
            Window.SetBounds(bounds.X, bounds.Y, bounds.Width, bounds.Height);
            _glass?.Dispose();
            _glass = null;
        }
        if (_glass is null || !Equals(_glassKey, Dock.GlassKey))
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Bitmap glass = Dock.BuildCard(Window.Bounds, _card, Radius);
            _glass?.Dispose();
            _glass = glass;
            _glassKey = Dock.GlassKey;
            Log.Info($"{Name}: glass made in {clock.ElapsedMilliseconds} ms for a {width}x{height} card at {bounds.X + margin},{bounds.Y + margin} on screen");
            _stale = true;
        }
        if (_stale) Repaint();
        return below + wanted.Height + EdgeGap;
    }

    /// <summary>What the card measures, in DIPs; null when there is nothing to show.</summary>
    protected abstract SizeF? Measure();

    /// <summary>Corner radius of the card, in DIPs.</summary>
    protected virtual float Radius => 16f;

    /// <summary>Draws what the card shows, over its glass.</summary>
    protected abstract void Draw(Graphics g);

    protected static int Px(float dpi, float dip) => Math.Max(1, (int)MathF.Round(dip * dpi));

    /// <summary>The colour of the glass averaged over a small area of the window: what a drawn shape can "cut out" with.</summary>
    protected Color GlassColour(RectangleF area)
    {
        if (_glass is null) return Color.Transparent;
        int x0 = Math.Max(0, (int)area.Left), y0 = Math.Max(0, (int)area.Top);
        int x1 = Math.Min(_glass.Width - 1, (int)area.Right), y1 = Math.Min(_glass.Height - 1, (int)area.Bottom);
        long r = 0, g = 0, b = 0;
        int n = 0;
        for (int y = y0; y <= y1; y += 2)
            for (int x = x0; x <= x1; x += 2)
            {
                Color c = _glass.GetPixel(x, y);
                r += c.R; g += c.G; b += c.B; n++;
            }
        return n == 0 ? Color.Transparent : Color.FromArgb((int)(r / n), (int)(g / n), (int)(b / n));
    }

    // ---------------------------------------------------------------- paint

    /// <summary>Paints the card. Whoever asks for it has seen to it that nothing covers it.</summary>
    protected void Repaint()
    {
        if (_disposed) return;
        if (_glass is null || Measure() is null) return;
        _stale = false;
        using (var g = Window.BeginDraw())
        {
            g.DrawImageUnscaled(_glass, 0, 0);
            Draw(g);
        }
        Window.Present();
        if (!_shown && !Previewing)
        {
            TakeItsPlace();
            Window.Show();
            _shown = true;
            ArmMinuteTimer();
            Log.Info($"{Name}: shown at {Window.Bounds}");
        }
    }

    /// <summary>
    /// Makes sure the window lies right above the window it rests on (<see cref="RestsOn"/>: the desktop's window), and
    /// so below every other window: the window goes to the very bottom, below everything, and the desktop's window is
    /// asked to put itself in order. That one goes to the bottom next, below this window, taking the Windows desktop
    /// down with it; the cards go first when it does (see <see cref="GoToTheBottom"/>).
    /// </summary>
    public void TakeItsPlace()
    {
        if (_disposed || _underneath == 0) return;
        GoToTheBottom();
        Win32.PostMessageW(_underneath, WM_APP.DesktopOrder, 0, 0);
    }

    /// <summary>
    /// To the very bottom of the order of windows, below every other one. For the moment the desktop's window is about
    /// to go there too (OwnDesktop.OrderAsserted): it then ends up below this window, which is where it belongs.
    /// </summary>
    public virtual void GoToTheBottom()
    {
        if (!_disposed) Win32.SetWindowPos(Window.Handle, Win32.HWND_BOTTOM, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
    }

    /// <summary>
    /// What the minute brings: the card is painted again, unless a window covers it. It waits then (nothing is drawn
    /// unseen) and is painted as soon as <see cref="Uncover"/> finds it in the clear. Returns what was done.
    /// </summary>
    public string Tick(bool paintAnyway = false)
    {
        if (_disposed || !_shown) return $"{Name}: not shown";
        string covered = CoveredBy();
        if (covered.Length > 0 && !paintAnyway)
        {
            _stale = true;
            return $"{Name}: waits | covered by: {covered} | ticks: {_ticks}";
        }
        Repaint();
        return $"{Name}: painted | covered by: {(covered.Length > 0 ? covered : "nothing")} | now: {Describe()} | ticks: {_ticks}";
    }

    /// <summary>Once a minute, when the minute's timer fires: what grows old with the day goes (the to-do list, for one).</summary>
    protected virtual void OnMinute() { }

    /// <summary>After a window came, went or moved: a card that waited is painted now if it is in the clear.</summary>
    public void Uncover()
    {
        if (_stale && !_disposed && _shown && CoveredBy().Length == 0) Repaint();
    }

    /// <summary>What is said about the card after it was painted; the times, for one.</summary>
    protected abstract string Describe();

    /// <summary>
    /// The windows that cover the card, nearest first ("" when none): every window above it up to the front that
    /// shows, is not minimized, is not merely hidden by the shell (cloaked), and is not transparent to clicks.
    /// </summary>
    private string CoveredBy()
    {
        var names = new List<string>();
        Rectangle bounds = Window.Bounds;
        var card = new Rectangle(bounds.X + _card.X, bounds.Y + _card.Y, _card.Width, _card.Height);
        for (nint above = Win32.GetWindow(Window.Handle, Win32.GW_HWNDPREV); above != 0; above = Win32.GetWindow(above, Win32.GW_HWNDPREV))
        {
            if (!Win32.IsWindowVisible(above) || Win32.IsIconic(above)) continue;
            if (Win32.DwmGetWindowAttribute(above, Win32.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) continue;
            long extended = Win32.GetWindowLongPtrW(above, Win32.GWL_EXSTYLE).ToInt64();
            // A layered window is a picture of its own (the dock, a tooltip): whether it hides the card is not for here to say.
            if ((extended & (Win32.WS_EX_TRANSPARENT | Win32.WS_EX_LAYERED)) != 0) continue;
            if (!Win32.GetWindowRect(above, out RECT rect)) continue;
            if (rect.Left < card.Right && rect.Right > card.Left && rect.Top < card.Bottom && rect.Bottom > card.Top)
            {
                var name = new System.Text.StringBuilder(96);
                Win32.GetClassNameW(above, name, name.Capacity);
                names.Add(name.ToString());
            }
        }
        return string.Join(", ", names);
    }

    private void ArmMinuteTimer()
    {
        // Once, shortly after the next minute begins.
        long intoTheMinute = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() % 60000;
        Win32.SetTimer(Window.Handle, MinuteTimer, (uint)(60000 - intoTheMinute + 30), 0);
    }

    private nint? OnMessage(uint msg, nint wParam, nint lParam)
    {
        switch (msg)
        {
            case WM.TIMER when wParam == MinuteTimer:
                Win32.KillTimer(Window.Handle, MinuteTimer);
                ArmMinuteTimer();
                _ticks++;
                OnMinute();
                Tick();
                return 0;
            case WM.TIMECHANGE or WM.TIMEZONECHANGE:
                // The clock or the zone of this computer was set again: what the card shows may be off.
                _stale = true;
                Uncover();
                return 0;
            case WM.POWERBROADCAST when (uint)wParam == PBT_APMRESUMEAUTOMATIC:
                // Asleep or hibernating the minutes do not tick: the picture is as old as the sleep was long.
                _stale = true;
                Uncover();
                return 0;
            case WM.RBUTTONUP:
                Point right = LayeredWindow.MousePoint(lParam);
                if (OnPointerRightClick(right)) return 0;
                MenuRequested?.Invoke(new Point(Window.Bounds.X + right.X, Window.Bounds.Y + right.Y));
                return 0;
            case WM.MOUSEMOVE: OnPointerMove(LayeredWindow.MousePoint(lParam)); return 0;
            case WM.MOUSELEAVE: OnPointerLeave(); return 0;
            case WM.LBUTTONDOWN: _pressedAt = LayeredWindow.MousePoint(lParam); return 0;
            case WM.LBUTTONUP:
                Point up = LayeredWindow.MousePoint(lParam);
                if (_pressedAt is { } down && Math.Abs(down.X - up.X) + Math.Abs(down.Y - up.Y) < 6) OnPointerClick(up);
                _pressedAt = null;
                return 0;
        }
        return null;
    }

    private Point? _pressedAt;   // where the button went down: it is a click when it comes up about there

    /// <summary>The pointer moved over the card (window pixels).</summary>
    protected virtual void OnPointerMove(Point p) { }
    /// <summary>The pointer left the card.</summary>
    protected virtual void OnPointerLeave() { }
    /// <summary>A click on the card (window pixels). The card takes the focus from no window.</summary>
    protected virtual void OnPointerClick(Point p) { }
    /// <summary>A right-click on the card. True when the card answered it itself; else the card's menu is asked for.</summary>
    protected virtual bool OnPointerRightClick(Point p) => false;

    /// <summary>Tells the card which window it lies on (our desktop's window of its screen): it goes right above that one.</summary>
    public void RestsOn(nint window) => _underneath = window;

    public virtual void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Win32.KillTimer(Window.Handle, MinuteTimer);
        Window.Dispose();
        _glass?.Dispose();
        _glass = null;
    }

    /// <summary>The card's surface alone, over the sharp wallpaper around it: pictures for development.</summary>
    public void SavePictures(string prefix)
    {
        using (var surface = Window.Snapshot()) surface.Save(prefix + ".png", ImageFormat.Png);
        Rectangle bounds = Window.Bounds;
        const int pad = 40;
        var region = new Rectangle(bounds.X - pad, bounds.Y - pad, bounds.Width + 2 * pad, bounds.Height + 2 * pad);
        using var scene = Dock.RenderWallpaper(region);
        using (var g = Graphics.FromImage(scene))
        using (var surface = Window.Snapshot())
            g.DrawImageUnscaled(surface, pad, pad);
        scene.Save(prefix + "-composite.png", ImageFormat.Png);
    }
}
