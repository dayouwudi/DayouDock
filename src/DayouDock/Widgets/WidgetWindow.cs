using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using DayouDock.Dock;
using DayouDock.Native;
using DayouDock.Platform;
using DayouDock.Rendering;

namespace DayouDock.Widgets;

/// <summary>
/// A small card lying on our own desktop, the way a widget does. It is drawn as the dock is (blurred wallpaper under
/// a tint, baked into one picture), in a window of its own that is not on top: it sits right above the desktop's
/// window and below every other window, so it is seen only where nothing else covers it. It is painted again once a
/// minute, and only while nothing covers it: a covered card waits until it is uncovered. It can be carried anywhere
/// on its screen (a click on it takes the focus from no window); where it was put is kept.
/// </summary>
internal abstract class WidgetWindow : IDisposable
{
    private const uint WM_POWERBROADCAST = 0x0218, PBT_APMRESUMEAUTOMATIC = 0x0012, WM_SETCURSOR = 0x0020;
    private const nint MinuteTimer = 1;
    private const int DragThreshold = 5;          // DIPs the pointer must travel for a press to become a drag
    private const long GlassIntervalMs = 40;      // while carried: the glass follows the wallpaper behind no oftener

    internal const float EdgeGap = 20;            // DIPs from the edge of the screen to the card, and between cards
    private const float Margin = 28;              // DIPs around the card inside its window: room for its shadow

    /// <summary>Its name in window titles, pictures and the log: "clock", "calendar". Capitalised, it is the window's title.</summary>
    protected abstract string Name { get; }

    protected readonly DockApp Dock;
    protected readonly LayeredWindow Window;

    private Bitmap? _glass;
    private object? _glassKey;
    private long _glassMadeAt = long.MinValue;
    private Bitmap? _sheet;                       // the card as an opaque picture while it is painted (kept only while it is carried)
    private Rectangle _card;                      // the card inside its window
    private bool _shown;
    protected bool _disposed;
    /// <summary>What the card shows is behind (the minute passed while it was covered): paint it as soon as it is in the clear.</summary>
    protected bool _stale;
    private nint _underneath;                     // the window this one lies on: the desktop's window, as last told
    private int _ticks;                           // minutes that passed since the card was shown
    private Rectangle _monitor;                   // the screen the card is on, as last placed
    private float _below;                         // where the default place puts it: DIPs from the top of the screen
    private float _fromRight;                     // and how far in from the right edge of the screen (a second column)

    private bool _pressed, _dragging, _heldOnMover;   // the pointer: pressed on the card; carrying it; pressed where it can be carried from
    private Point _pressedAt, _grab;              // where the button went down; where the card is held

    /// <summary>True while a development picture is made: the window stays hidden, its surface is what is looked at.</summary>
    public bool Previewing { get; set; }

    /// <summary>
    /// Where somebody put the card by hand: its top left in DIPs from the top left of the screen. Null: the card is
    /// where it goes by default (top right of the screen, with the other cards).
    /// </summary>
    public PointF? Placed { get; set; }

    /// <summary>The card was carried somewhere and let go: that is where it stays (the configuration keeps it).</summary>
    public event Action<PointF>? PlacedByHand;

    /// <summary>A right-click on the card, in screen coordinates.</summary>
    public Action<Point>? MenuRequested { get; set; }

    protected WidgetWindow(DockApp dock)
    {
        Dock = dock;
        Window = new LayeredWindow(0, 0, 8, 8, "DayouDock." + Name, topmost: false) { MessageHandler = OnMessage };
    }

    public nint Handle => Window.Handle;
    public bool Visible => Window.Visible;
    public Rectangle Bounds => Window.Bounds;
    protected Rectangle Card => _card;

    // ---------------------------------------------------------------- place and look

    /// <summary>
    /// Brings the card up to date: its place (top right of <paramref name="monitor"/> with its top <paramref name="below"/>
    /// DIPs from the top of the screen, <paramref name="fromRight"/> DIPs in from the screen's right edge when it
    /// belongs to a second column, or where it was put by hand), its glass and what it shows. Nothing is done twice
    /// that is already right. Returns where its bottom is from the top of the screen, in DIPs: where the next card
    /// goes by default.
    /// </summary>
    public float Update(Rectangle monitor, float below, float fromRight = 0)
    {
        _monitor = monitor;
        _below = below;
        _fromRight = fromRight;
        float dpi = Dock.Dpi;
        int gap = Px(dpi, EdgeGap), margin = Px(dpi, Margin);
        SizeF wanted = Measure() ?? new SizeF(0, 0);
        int width = Px(dpi, wanted.Width), height = Px(dpi, wanted.Height);
        var bounds = Placed is { } placed
            ? new Rectangle(monitor.X + Px(dpi, placed.X) - margin, monitor.Y + Px(dpi, placed.Y) - margin, width + 2 * margin, height + 2 * margin)
            : new Rectangle(monitor.Right - Px(dpi, fromRight) - gap - width - margin, monitor.Top + Px(dpi, below) - margin, width + 2 * margin, height + 2 * margin);
        // Wherever it was put, the whole card stays on the screen.
        bounds.X = Math.Clamp(bounds.X, monitor.X - margin, monitor.Right - width - margin);
        bounds.Y = Math.Clamp(bounds.Y, monitor.Y - margin, monitor.Bottom - height - margin);
        _card = new Rectangle(margin, margin, width, height);
        if (Window.Bounds != bounds || Window.Width != bounds.Width || Window.Height != bounds.Height)
        {
            Window.SetBounds(bounds.X, bounds.Y, bounds.Width, bounds.Height);
            _glass?.Dispose();
            _glass = null;
        }
        if (_glass is null || !Equals(_glassKey, Dock.GlassKey)) MakeGlass();
        if (_stale) Repaint();
        return below + wanted.Height + EdgeGap;
    }

    private void MakeGlass()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Bitmap glass = Dock.BuildCard(Window.Bounds, _card, Radius);
        _glass?.Dispose();
        _glass = glass;
        _glassKey = Dock.GlassKey;
        _glassMadeAt = Environment.TickCount64;
        Log.Info($"{Name}: glass made in {clock.ElapsedMilliseconds} ms for a {_card.Width}x{_card.Height} card at {Window.Bounds.X + _card.X},{Window.Bounds.Y + _card.Y} on screen");
        _stale = true;
    }

    /// <summary>What the card measures, in DIPs; null when there is nothing to show.</summary>
    protected abstract SizeF? Measure();

    /// <summary>How wide the card is, in DIPs (0 when there is nothing to show).</summary>
    public float WidthDips => Measure()?.Width ?? 0;

    /// <summary>Corner radius of the card, in DIPs. Aligned with the delaware 20px card radius.</summary>
    protected virtual float Radius => 20f;

    /// <summary>Draws what the card shows, over its glass.</summary>
    protected abstract void Draw(Graphics g);

    /// <summary>
    /// Where the card is now: its top left in DIPs from the top left of the screen, as <see cref="Placed"/> tells it.
    /// </summary>
    public PointF WhereItIs()
    {
        float dpi = Dock.Dpi;
        return new PointF((Window.Bounds.X + _card.X - _monitor.X) / dpi, (Window.Bounds.Y + _card.Y - _monitor.Y) / dpi);
    }

    protected static int Px(float dpi, float dip) => Math.Max(1, (int)MathF.Round(dpi * dip));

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

    /// <summary>
    /// Paints the card. Whoever asks for it has seen to it that nothing covers it. The text is crisp (ClearType),
    /// which exists only where every pixel is opaque: the card is drawn whole on an opaque sheet, and that sheet is
    /// laid over the glass inside the card, a hair inside its edge so that the rounded corners stay smooth.
    /// </summary>
    protected void Repaint()
    {
        if (_disposed) return;
        if (_glass is null || Measure() is null) return;
        _stale = false;
        // The sheet is kept from one painting to the next only while the card is carried (it is painted at every
        // move then); otherwise it lives as long as this painting.
        if (_sheet is not null && (!_dragging || _sheet.Width != Window.Width || _sheet.Height != Window.Height))
        {
            _sheet.Dispose();
            _sheet = null;
        }
        bool keep = _dragging;
        Bitmap sheet = _sheet ?? new Bitmap(Window.Width, Window.Height, PixelFormat.Format32bppRgb);
        _sheet = null;
        using (var sg = Imaging.CreateGraphics(sheet))
        {
            sg.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            sg.DrawImageUnscaled(_glass, 0, 0);
            Draw(sg);
        }
        float dpi = Dock.Dpi;
        using var g = Window.BeginDraw();
        g.DrawImageUnscaled(_glass, 0, 0);
        var state = g.Save();
        g.CompositingMode = CompositingMode.SourceCopy;
        using var inside = Imaging.RoundedRect(new RectangleF(_card.X + 1, _card.Y + 1, _card.Width - 2, _card.Height - 2), Math.Max(1f, Radius * dpi - 1));
        g.SetClip(inside);
        g.DrawImageUnscaled(sheet, 0, 0);
        g.Restore(state);
        Window.Present();
        if (keep) _sheet = sheet;
        else sheet.Dispose();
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

    /// <summary>Tells the card which window it lies on (our desktop's window of its screen): it goes right above that one.</summary>
    public void RestsOn(nint window) => _underneath = window;

    /// <summary>What the card shows changed size (the list grew, say): placed and painted again where it is.</summary>
    public void Relayout()
    {
        if (!_disposed && _monitor.Width > 0) Update(_monitor, _below, _fromRight);
    }

    // ---------------------------------------------------------------- carried by the pointer

    /// <summary>How tall the strip at the top of the card is, in DIPs: its title, which a click does nothing with.</summary>
    protected virtual float HeaderHeight => 34f;

    /// <summary>
    /// Whether the pointer is the "move" one there: where the card can be carried from. By default the strip at the
    /// top of the card (<see cref="HeaderHeight"/>), which nothing answers to a click.
    /// </summary>
    protected virtual bool MoveCursor(Point p) => _card.Contains(p) && p.Y - _card.Y < Px(Dock.Dpi, HeaderHeight);

    private bool Far(Point a, Point b) => Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y) >= DragThreshold * Window.DpiScale;

    /// <summary>Where the pointer is now, in window pixels.</summary>
    private Point Pointer()
    {
        if (!Win32.GetCursorPos(out POINT p)) return new Point(-1, -1);
        return new Point(p.X - Window.Bounds.X, p.Y - Window.Bounds.Y);
    }

    /// <summary>
    /// The button went down on this card and is up now, yet the card never saw it let go: that happened elsewhere (the
    /// pointer had left the card). Never so for a picture (<see cref="Previewing"/>), whose pointer is only pretended.
    /// </summary>
    private bool ButtonGone => !Previewing && (Win32.GetAsyncKeyState(Win32.VK_LBUTTON) & 0x8000) == 0;

    private void BeginDrag(Point pointer)
    {
        _dragging = true;
        _grab = pointer;
        OnDragStarted();
        // The card never is the front window, so this does not reach outside it (Windows takes the pointer back
        // as soon as it leaves: WM_CAPTURECHANGED); while it is on the card, the letting go cannot be taken by
        // whatever is behind.
        if (!Previewing) Win32.SetCapture(Window.Handle);
        Log.Info($"{Name}: carried, held at {Window.Bounds}");
    }

    /// <summary>The card follows the pointer: its window goes where the pointer is, less where the card is held.</summary>
    private void DragTo(Point pointer) => MoveTo(Window.Bounds.X + pointer.X - _grab.X, Window.Bounds.Y + pointer.Y - _grab.Y);

    /// <summary>
    /// Moves the window so that its top left is at <paramref name="x"/>,<paramref name="y"/> (screen pixels), keeping
    /// the whole card on its screen. The glass is made again for the wallpaper that is behind it now, but no oftener
    /// than the eye can tell while it moves.
    /// </summary>
    private void MoveTo(int x, int y)
    {
        int margin = _card.X;
        x = Math.Clamp(x, _monitor.X - margin, _monitor.Right - _card.Width - margin);
        y = Math.Clamp(y, _monitor.Y - margin, _monitor.Bottom - _card.Height - margin);
        if (x == Window.Bounds.X && y == Window.Bounds.Y) return;
        Window.SetBounds(x, y, Window.Width, Window.Height);
        if (_glass is null || Environment.TickCount64 - _glassMadeAt >= GlassIntervalMs) MakeGlass();
        Repaint();
    }

    private void EndDrag()
    {
        _dragging = false;
        if (!Previewing) Win32.ReleaseCapture();
        MakeGlass();
        Repaint();
        PointF where = WhereItIs();
        Placed = where;
        Log.Info($"{Name}: put at {where.X:F0},{where.Y:F0} DIPs from the top left of the screen");
        if (!Previewing) PlacedByHand?.Invoke(where);
    }

    /// <summary>
    /// For development pictures: the card carried so that its top left is at <paramref name="x"/>,<paramref name="y"/>
    /// DIPs from the top left of its screen, the way the pointer carries it (<see cref="MoveTo"/> keeps it on the screen).
    /// </summary>
    public string CarryForPicture(float x, float y)
    {
        if (_monitor.Width == 0) return $"{Name}: not placed yet";
        float dpi = Dock.Dpi;
        BeginDrag(new Point(_card.X + _card.Width / 2, _card.Y + _card.Height / 4));
        MoveTo(_monitor.X + Px(dpi, x) - _card.X, _monitor.Y + Px(dpi, y) - _card.Y);
        EndDrag();
        return $"{Name}: carried to {WhereItIs().X:F0},{WhereItIs().Y:F0} DIPs from the top left of the screen";
    }

    /// <summary>A drag begins: whatever the card was doing with the pointer is over.</summary>
    protected virtual void OnDragStarted() { }

    // ---------------------------------------------------------------- the minute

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
    /// shows, is not minimized, is not merely hidden by the shell (cloaked), and is not a picture of its own.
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
            case WM.LBUTTONDOWN:
                _pressed = true;
                _pressedAt = LayeredWindow.MousePoint(lParam);
                _heldOnMover = MoveCursor(_pressedAt);   // the pointer stays as it was where the button went down, drag or no drag
                return 0;
            case WM.MOUSEMOVE:
                Point moved = LayeredWindow.MousePoint(lParam);
                // Let go elsewhere, while the pointer was off the card: nothing is pressed or carried any more.
                if ((_pressed || _dragging) && ButtonGone)
                {
                    if (_dragging) EndDrag();
                    _pressed = false;
                }
                if (_dragging) { DragTo(moved); return 0; }
                // Held and moved: the card is carried, it is not a click.
                if (_pressed && Far(moved, _pressedAt)) { BeginDrag(_pressedAt); DragTo(moved); return 0; }
                OnPointerMove(moved);
                return 0;
            case WM.MOUSELEAVE:
                // Carried, the pointer leaving does not end it: it may be off for a moment before the card follows,
                // or at the edge of the screen. Only the button letting go does, wherever that is (see ButtonGone).
                if (!_dragging) OnPointerLeave();
                return 0;
            case WM.LBUTTONUP:
                Point up = LayeredWindow.MousePoint(lParam);
                if (_dragging) EndDrag();
                else if (_pressed && !Far(up, _pressedAt)) OnPointerClick(up);
                _pressed = false;
                return 0;
            case WM.CAPTURECHANGED:
                // The pointer was taken away while the card was carried (Windows takes it back from a window that is
                // not the front one as soon as the pointer leaves it): the card stays where it is, and is carried on
                // while the button is down.
                if (_dragging && ButtonGone) EndDrag();
                return 0;
            case WM_SETCURSOR when _dragging || (_pressed ? _heldOnMover : MoveCursor(Pointer())):
                Win32.SetCursor(Win32.LoadCursorW(0, Win32.IDC_SIZEALL));
                return 1;
        }
        return null;
    }

    /// <summary>The pointer moved over the card (window pixels).</summary>
    protected virtual void OnPointerMove(Point p) { }
    /// <summary>The pointer left the card.</summary>
    protected virtual void OnPointerLeave() { }
    /// <summary>A click on the card (window pixels): a press that came up where it went down. The card takes the focus from no window.</summary>
    protected virtual void OnPointerClick(Point p) { }
    /// <summary>A right-click on the card. True when the card answered it itself; else the card's menu is asked for.</summary>
    protected virtual bool OnPointerRightClick(Point p) => false;

    public virtual void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Win32.KillTimer(Window.Handle, MinuteTimer);
        Window.Dispose();
        _glass?.Dispose();
        _glass = null;
        _sheet?.Dispose();
        _sheet = null;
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
