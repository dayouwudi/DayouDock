using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using DayouDock.Native;
using DayouDock.Platform;
using DayouDock.Rendering;

namespace DayouDock.Dock;

/// <summary>
/// The bar along the top edge of the screen, in the manner of a Mac: the time, the date, the battery and the network,
/// on frosted glass. It is registered with Windows as an "application desktop toolbar", which is what makes maximized
/// windows leave it room. It never takes the focus, draws again once a minute, and steps aside for a full-screen app.
/// </summary>
internal sealed class TopBar : IDisposable
{
    public const string WindowTitle = "DayouDock.TopBar";

    private const float HeightDip = 24f, SidePadDip = 14f, TextDip = 12.5f, ItemGapDip = 9f, GroupGapDip = 16f;
    private const uint ABE_TOP = 1;
    private const uint ABM_NEW = 0x0000, ABM_REMOVE = 0x0001, ABM_QUERYPOS = 0x0002, ABM_SETPOS = 0x0003, ABM_WINDOWPOSCHANGED = 0x0009;
    private const nint ABN_FULLSCREENAPP = 1, ABN_POSCHANGED = 3;
    private const nint TimerMinute = 1;
    private const byte BatteryFlagNoBattery = 128, BatteryFlagCharging = 8;

    private static readonly string[] s_weekdays = ["周日", "周一", "周二", "周三", "周四", "周五", "周六"];

    private readonly DockApp _dock;
    private readonly LayeredWindow _window;
    private readonly Rectangle _monitor;
    private bool _registered;
    private bool _fullscreen;              // a full-screen app is showing: the bar stays out of sight meanwhile
    private bool _disposed;
    private string _drawn = "";            // what is drawn now: nothing is redrawn while that is still right
    private string _network;               // read when the network changes, not once a minute
    private Bitmap? _glass;                // the frosted strip, kept until the wallpaper or the theme changes
    private RectangleF _timeArea, _batteryArea, _networkArea;

    /// <summary>A right-click on the bar, in screen coordinates.</summary>
    public Action<Point>? MenuRequested { get; set; }

    public TopBar(DockApp dock, Rectangle monitor)
    {
        _dock = dock;
        _monitor = monitor;
        int height = (int)MathF.Round(HeightDip * dock.Dpi);
        _window = new LayeredWindow(monitor.Left, monitor.Top, monitor.Width, height, WindowTitle);
        _window.MessageHandler = OnMessage;
        _network = NetworkKind();
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkChanged;
        ReservePlace();
        Draw();
        ArmMinuteTimer();
        _window.Show();
    }

    /// <summary>Tells Windows that the top strip of the screen belongs to this bar, so that windows stay clear of it.</summary>
    private void ReservePlace()
    {
        int height = _window.Height;
        var bar = new APPBARDATA
        {
            cbSize = Marshal.SizeOf<APPBARDATA>(),
            hWnd = _window.Handle,
            uCallbackMessage = WM_APP.AppBar,
            uEdge = ABE_TOP,
            rc = new RECT(_monitor.Left, _monitor.Top, _monitor.Right, _monitor.Top + height),
        };
        if (Win32.SHAppBarMessage(ABM_NEW, ref bar) == 0)
        {
            Log.Warn("top bar: Windows did not register it; maximized windows will cover it");
            return;
        }
        _registered = true;
        FitIntoEdge(ref bar);
        _window.SetBounds(bar.rc.Left, bar.rc.Top, bar.rc.Width, height);
        Win32.SHAppBarMessage(ABM_WINDOWPOSCHANGED, ref bar);
        Log.Info($"top bar: its place is reserved at {bar.rc.Left},{bar.rc.Top} {bar.rc.Width}x{bar.rc.Height}");
    }

    /// <summary>Asks where the bar may sit along the top edge (clear of any other bar there) and reserves that.</summary>
    private void FitIntoEdge(ref APPBARDATA bar)
    {
        Win32.SHAppBarMessage(ABM_QUERYPOS, ref bar);
        bar.rc.Bottom = bar.rc.Top + _window.Height;   // the height is not the system's to change
        if (Win32.SHAppBarMessage(ABM_SETPOS, ref bar) == 0) Log.Warn("top bar: Windows did not reserve its place");
    }

    /// <summary>The wallpaper, the theme or the screen changed: what is drawn is made anew.</summary>
    public void Refresh()
    {
        _glass?.Dispose();
        _glass = null;
        _drawn = "";
        Draw();
    }

    /// <summary>The frosted strip of the bar. Making it costs a moment, so the minute's drawing only puts text on it.</summary>
    private Bitmap Glass()
    {
        if (_glass is null || _glass.Width != _window.Width || _glass.Height != _window.Height)
        {
            _glass?.Dispose();
            _glass = _dock.BuildTopBarBackground(_window.Bounds);
        }
        return _glass;
    }

    private void Draw()
    {
        if (_fullscreen || _disposed) return;
        try
        {
            DrawCore();
        }
        catch (Exception ex) { Log.Error(ex); }   // a bar that fails to draw once must still be there the next minute
    }

    private void DrawCore()
    {
        DateTime now = DateTime.Now;
        string time = now.ToString("HH:mm");
        string date = $"{now.Month}月{now.Day}日 {s_weekdays[(int)now.DayOfWeek]}";
        bool hasBattery = Win32.GetSystemPowerStatus(out SYSTEM_POWER_STATUS power) && power.BatteryFlag != BatteryFlagNoBattery && power.BatteryLifePercent <= 100;
        int percent = hasBattery ? power.BatteryLifePercent : 0;
        bool charging = hasBattery && (power.BatteryFlag & BatteryFlagCharging) != 0;
        string network = _network;
        string drawn = $"{time}|{date}|{hasBattery}|{percent}|{charging}|{network}";
        if (drawn == _drawn && _window.Visible) return;
        _drawn = drawn;

        var clock = Stopwatch.StartNew();
        float dpi = _window.DpiScale;
        int width = _window.Width, height = _window.Height;
        Bitmap glass = Glass();
        long tGlass = clock.ElapsedMilliseconds;
        using var g = _window.BeginDraw();
        g.DrawImage(glass, 0, 0, width, height);
        Color ink = _dock.DarkTheme ? Color.FromArgb(255, 245, 246, 250) : Color.FromArgb(255, 28, 30, 36);

        using var regular = _dock.CreateFont(date, TextDip);
        using var bold = _dock.CreateFont(time, TextDip, FontStyle.Bold);
        long tFonts = clock.ElapsedMilliseconds;
        using var brush = new SolidBrush(ink);
        using var format = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center };
        var roomy = new SizeF(4096f, 256f);   // just larger than any text drawn here
        float timeWidth = g.MeasureString(time, bold, roomy, format).Width;
        float dateWidth = g.MeasureString(date, regular, roomy, format).Width;
        float itemGap = ItemGapDip * dpi, groupGap = GroupGapDip * dpi;
        float x = width - SidePadDip * dpi;

        // Time and date, right-aligned; both open the clock settings.
        x -= timeWidth;
        g.DrawString(time, bold, brush, new RectangleF(x, 0, timeWidth, height), format);
        _timeArea = new RectangleF(x, 0, timeWidth, height);
        x -= itemGap + dateWidth;
        g.DrawString(date, regular, brush, new RectangleF(x, 0, dateWidth, height), format);
        _timeArea = RectangleF.Union(_timeArea, new RectangleF(x, 0, dateWidth, height));
        x -= groupGap;

        // Battery, when there is one: its icon, its charge, and whether it is charging.
        _batteryArea = new RectangleF(0, 0, 0, height);
        if (hasBattery)
        {
            string level = $"{percent}%";
            float levelWidth = g.MeasureString(level, regular, roomy, format).Width;
            float iconWidth = 25f * dpi, iconHeight = 12.5f * dpi;
            x -= levelWidth;
            g.DrawString(level, regular, brush, new RectangleF(x, 0, levelWidth, height), format);
            float batteryRight = x + levelWidth;
            x -= 5f * dpi + iconWidth;
            DrawBattery(g, new RectangleF(x, (height - iconHeight) / 2f, iconWidth, iconHeight), dpi, ink, percent, charging);
            _batteryArea = new RectangleF(x, 0, batteryRight - x, height);
            x -= groupGap;
        }

        // The network.
        float networkWidth = 22f * dpi, networkHeight = 15f * dpi;
        float networkX = x - networkWidth;
        var networkBox = new RectangleF(networkX, (height - networkHeight) / 2f, networkWidth, networkHeight);
        switch (network)
        {
            case "Wi-Fi": DrawWifi(g, networkBox, dpi, ink); break;
            case "wired": DrawWired(g, networkBox, dpi, ink); break;
            default: DrawGlobe(g, networkBox, dpi, Color.FromArgb(110, ink)); break;   // connected to nothing
        }
        _networkArea = new RectangleF(networkX - 2f * dpi, 0, networkWidth + 4f * dpi, height);

        long tInk = clock.ElapsedMilliseconds;
        _window.Present();
        if (clock.ElapsedMilliseconds >= 8) Log.Info($"top bar: drawn in {clock.ElapsedMilliseconds} ms (glass {tGlass}, fonts {tFonts - tGlass}, ink {tInk - tFonts}, present {clock.ElapsedMilliseconds - tInk}; {time}, {date}, {network}{(hasBattery ? $", battery {percent}%" : "")})");
    }

    private void ArmMinuteTimer()
    {
        // One timer, for the moment the minute changes: nothing runs in between.
        DateTime now = DateTime.Now;
        double ms = (now.AddMinutes(1).AddSeconds(-now.Second).AddMilliseconds(-now.Millisecond) - now).TotalMilliseconds + 60;
        Win32.SetTimer(_window.Handle, TimerMinute, (uint)Math.Clamp(ms, 250, 65000), 0);
    }

    /// <summary>"Wi-Fi", "wired" or "off": how this computer is connected, as far as its adapters tell.</summary>
    private static string NetworkKind()
    {
        try
        {
            string kind = "off";
            foreach (NetworkInterface card in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (card.OperationalStatus != OperationalStatus.Up) continue;
                switch (card.NetworkInterfaceType)
                {
                    case NetworkInterfaceType.Wireless80211: return "Wi-Fi";
                    case NetworkInterfaceType.Ethernet:
                    case NetworkInterfaceType.GigabitEthernet:
                    case NetworkInterfaceType.FastEthernetT:
                        kind = "wired";
                        break;
                    default:
                        if (kind == "off") kind = "wired";   // a tunnel, a phone: connected all the same
                        break;
                }
            }
            return kind;
        }
        catch (Exception ex) { Log.Warn($"top bar: the network state could not be read: {ex.Message}"); return "off"; }
    }

    private static void DrawBattery(Graphics g, RectangleF box, float dpi, Color ink, int percent, bool charging)
    {
        // The body with its tip on the right, and the charge as a filling from the left.
        var body = new RectangleF(box.X, box.Y, box.Width - 2f * dpi, box.Height);
        using var pen = new Pen(ink, 1f * dpi);
        using (var shape = Imaging.RoundedRect(body, 3f * dpi)) g.DrawPath(pen, shape);
        using var solid = new SolidBrush(ink);
        g.FillRectangle(solid, body.Right + 0.7f * dpi, box.Y + box.Height / 2f - 2f * dpi, 1.3f * dpi, 4f * dpi);
        float inset = 2f * dpi;
        float room = body.Width - 2 * inset;
        if (charging)
        {
            // Charging: a bolt over a faint filling.
            using var faint = new SolidBrush(Color.FromArgb(60, ink));
            g.FillRectangle(faint, body.X + inset, body.Y + inset, room, body.Height - 2 * inset);
            float cx = body.X + body.Width / 2f, cy = box.Y + box.Height / 2f;
            PointF[] bolt =
            [
                new(cx + 0.9f * dpi, cy - 4.2f * dpi), new(cx - 2.4f * dpi, cy + 0.7f * dpi), new(cx - 0.3f * dpi, cy + 0.7f * dpi),
                new(cx - 0.9f * dpi, cy + 4.2f * dpi), new(cx + 2.4f * dpi, cy - 0.7f * dpi), new(cx + 0.3f * dpi, cy - 0.7f * dpi),
            ];
            g.FillPolygon(solid, bolt);
        }
        else
        {
            float level = MathF.Min(room, room * percent / 100f);
            if (level > 0.5f * dpi) g.FillRectangle(solid, body.X + inset, body.Y + inset, level, body.Height - 2 * inset);
        }
    }

    private static void DrawWifi(Graphics g, RectangleF box, float dpi, Color ink)
    {
        // Three arcs over a dot, at the bottom centre of the box.
        var centre = new PointF(box.X + box.Width / 2f, box.Bottom - 1.8f * dpi);
        using var pen = new Pen(ink, 1.7f * dpi) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        foreach (float radius in new[] { 4.4f, 8.2f, 12f })
        {
            float r = radius * dpi;
            g.DrawArc(pen, centre.X - r, centre.Y - r, 2 * r, 2 * r, 215f, 110f);
        }
        using var dot = new SolidBrush(ink);
        g.FillEllipse(dot, centre.X - 1.4f * dpi, centre.Y - 1.4f * dpi, 2.8f * dpi, 2.8f * dpi);
    }

    private static void DrawWired(Graphics g, RectangleF box, float dpi, Color ink)
    {
        // A socket with three pins.
        using var frame = new Pen(ink, 1.4f * dpi);
        using (var shape = Imaging.RoundedRect(new RectangleF(box.X + 2.5f * dpi, box.Y + 1.5f * dpi, box.Width - 5f * dpi, box.Height - 3f * dpi), 2.5f * dpi))
            g.DrawPath(frame, shape);
        using var pin = new Pen(ink, 1.5f * dpi) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        foreach (float offset in new[] { 7f, 11f, 15f })
            g.DrawLine(pin, box.X + offset * dpi, box.Y + 4.5f * dpi, box.X + offset * dpi, box.Y + 7.5f * dpi);
    }

    private static void DrawGlobe(Graphics g, RectangleF box, float dpi, Color ink)
    {
        // A dim globe: connected to nothing.
        var globe = new RectangleF(box.X + 4.5f * dpi, box.Y + 1f * dpi, 13f * dpi, 13f * dpi);
        using var pen = new Pen(ink, 1.3f * dpi);
        g.DrawEllipse(pen, globe);
        g.DrawEllipse(pen, globe.X + globe.Width * 0.3f, globe.Y, globe.Width * 0.4f, globe.Height);
        g.DrawLine(pen, globe.Left, globe.Y + globe.Height / 2f, globe.Right, globe.Y + globe.Height / 2f);
    }

    private void OnNetworkChanged(object? sender, EventArgs e)
    {
        if (!_disposed) Win32.PostMessageW(_window.Handle, WM_APP.TopBarRefresh, 0, 0);   // raised on a thread of its own
    }

    private void OnAppBar(nint wParam, nint lParam)
    {
        if (wParam == ABN_FULLSCREENAPP)
        {
            // A full-screen app (a film, a game) is opening: the bar steps aside, and comes back when the app is done.
            bool opening = lParam != 0;
            if (opening == _fullscreen) return;
            _fullscreen = opening;
            Log.Info($"top bar: a full-screen app is {(opening ? "showing: the bar hides meanwhile" : "gone: the bar is back")}");
            if (opening) _window.Hide();
            else { _drawn = ""; Draw(); _window.Show(); }
        }
        else if (wParam == ABN_POSCHANGED && _registered)
        {
            // Another bar came or went along the same edge: our place is asked for again.
            var bar = new APPBARDATA
            {
                cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = _window.Handle, uEdge = ABE_TOP,
                rc = new RECT(_monitor.Left, _monitor.Top, _monitor.Right, _monitor.Top + _window.Height),
            };
            FitIntoEdge(ref bar);
            _window.SetBounds(bar.rc.Left, bar.rc.Top, bar.rc.Width, _window.Height);
            Refresh();   // another part of the wallpaper lies under the bar now
        }
    }

    private nint? OnMessage(uint msg, nint wParam, nint lParam)
    {
        switch (msg)
        {
            case WM.TIMER when wParam == TimerMinute:
                Draw();
                ArmMinuteTimer();   // also while a full-screen app hides the bar: the clock goes on when it is back
                return 0;
            case WM.LBUTTONUP:
                Point p = LayeredWindow.MousePoint(lParam);
                if (_timeArea.Contains(p)) DockApp.OpenSettingsPage("ms-settings:dateandtime");
                else if (_batteryArea.Width > 0 && _batteryArea.Contains(p)) DockApp.OpenSettingsPage("ms-settings:powersleep");
                else if (_networkArea.Contains(p)) DockApp.OpenSettingsPage("ms-settings:network-status");
                return 0;
            case WM.RBUTTONUP:
                Point q = LayeredWindow.MousePoint(lParam);
                MenuRequested?.Invoke(new Point(_window.Bounds.X + q.X, _window.Bounds.Y + q.Y));
                return 0;
            case WM.POWERBROADCAST: Draw(); return null;               // on battery or plugged in: the battery is drawn again
            case WM.SETTINGCHANGE: _drawn = ""; Draw(); return null;   // the clock's format may have changed
            case WM_APP.TopBarRefresh:
                _network = NetworkKind();
                Draw();
                return 0;
            case WM_APP.AppBar:
                OnAppBar(wParam, lParam);
                return 0;
            case WM.COPYDATA when Marshal.ReadIntPtr(lParam) == 1 && Marshal.ReadIntPtr(lParam, 2 * IntPtr.Size) != 0:
                // A picture of the bar (the diagnostics ask for one this way).
                string prefix = Marshal.PtrToStringUni(Marshal.ReadIntPtr(lParam, 2 * IntPtr.Size)) ?? "";
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(prefix))!);
                using (var picture = _window.Snapshot()) picture.Save(prefix + ".png", ImageFormat.Png);
                return 1;
        }
        return null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkChanged;
        if (_registered)
        {
            var bar = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = _window.Handle };
            Win32.SHAppBarMessage(ABM_REMOVE, ref bar);   // the strip of screen is the windows' again
        }
        _glass?.Dispose();
        _glass = null;
        _window.Dispose();
    }
}
