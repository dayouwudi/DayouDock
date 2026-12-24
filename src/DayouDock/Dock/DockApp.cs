using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Text;
using DayouDock.Config;
using DayouDock.Items;
using DayouDock.Native;
using DayouDock.Platform;
using DayouDock.Rendering;
using DayouDock.Widgets;

namespace DayouDock.Dock;

/// <summary>What a menu of DayouDock can ask for. Menus give the number back; <see cref="DockApp.RunCommand"/> carries it out.</summary>
internal enum Cmd : uint
{
    ShowDock = 1, AddApp, AddFolder, Exit,
    EdgeBottom, EdgeLeft, EdgeRight,
    ModeSmart, ModeAlways, ModeAuto,
    SizeSmall, SizeMedium, SizeLarge,
    MagOff, MagSmall, MagMedium, MagLarge,
    AutoStart, ItemOpen, ItemNew, ItemCloseWindow, ItemPin, ItemUnpin, ItemShowInFolder, AddFile,
    MoreOpen, ItemToMore, ItemPinToMore, OverflowOpen, ItemForgetAliases,
    DesktopWallpaper, DesktopFitFill, DesktopFitFit, DesktopFitStretch, DesktopFitCenter, DesktopUseWindows,
    DesktopFolder, DesktopDisplaySettings, DesktopPersonalize, DesktopToggle,
    HideTaskbar,
    Files,
    ClockToggle, ClockNight,
    ClockBackToDefault,
    CalendarToggle, CalendarBackToDefault,
    /// <summary>From here on: a time zone in the menu as it was shown (see <see cref="_zoneMenu"/>).</summary>
    ClockZoneBase = 1000,
    /// <summary>From here on: the n-th pinned app in the "same app as…" submenu of a running app that is not pinned.</summary>
    ItemTieBase = 2000,
    /// <summary>From here on: the n-th window of the app in the "switch to window…" submenu of an app with several windows (see <see cref="_windowMenu"/>).</summary>
    ItemWindowBase = 3000,
    /// <summary>From here on: the menu of the files sheet (see FileSheet). The sheet carries them out itself; the dock never sees them.</summary>
    FileCmdBase = 4000,
}

/// <summary>
/// The dock itself: one layered window, a baked glass plate, and icons that are redrawn only while
/// something animates. Every state change is driven by a message (mouse, shell event, setting), so an
/// untouched dock never wakes the CPU.
/// </summary>
internal sealed class DockApp : IDisposable
{
    private const float Quarter = 0.25f;
    private const float Influence = 1.4f;                    // slots over which magnification fades out (a neighbour lifts by a tenth, not by a third)
    private const float ScaleTau = 0.032f, MoveTau = 0.07f, SlideTau = 0.055f, TooltipTau = 0.03f;   // seconds
    private const double BounceSeconds = 0.46;
    private const float BounceAmplitude = 0.42f;             // × rest icon size
    private const float TooltipDelay = 0.28f;                // seconds of hover before the label appears
    private const int DragThreshold = 4;                     // DIPs before a press becomes a drag (a click is a click on every screen)
    private const int LaunchTimeoutMs = 2200;
    private const int AnswerWaitMs = 4000;                  // after a click on a pinned icon: how long a window may take to come forward and still be taken as the answer
    private const int PeekHoldMs = 320;
    private const int ShowHoldMs = 2500;                     // "show the dock" (tray, second start, a pointer resting on the edge strip): time enough to reach it
    private const int QuietMs = 10000;                       // no change among the windows for this long: the activity is over
    private const int RefitDelayMs = 3000;                   // the fitted icon size has stayed the same this long: the pictures are made again for it
    private const long TrimGrowthBytes = 4L << 20;           // committed memory grown by this much since the last trim: trim again
    private const int RescanDebounceMs = 70;
    private const int OverlapDebounceMs = 160;               // window drags arrive in bursts; check overlap less often
    private const int GlassPad = 80;                         // wallpaper margin sampled around the window
    private const uint WM_POWERBROADCAST = 0x0218, PBT_APMRESUMEAUTOMATIC = 0x0012;
    private const int VK_SHIFT = 0x10;
    private const int WM_CLOSE = 0x0010;

    private enum TimerId { Rescan = 1, Peek = 2, Trim = 3, TrimCheck = 5, Tooltip = 6, Refit = 7, Answer = 8, Flash = 9, LaunchBase = 1000 }   // 4 was the edge wire's poll, which is gone

    /// <summary>How long a taskbar that came out for a flashing button stays out before the dock ends the flashing: the user has this long to see which button it was.</summary>
    private const int FlashGraceMs = 3000;
    /// <summary>While the taskbar is out and the user is on it, the look that decides whether to end the flashing repeats this often; it stops as soon as the taskbar parks.</summary>
    private const int FlashRecheckMs = 1000;
    /// <summary>How long the windows are hidden when the dock makes a flashing taskbar go back (see EndTheFlashing).</summary>
    private const int FlashHideMs = 50;
    /// <summary>Once the windows are back and the taskbar did not go in, the dock looks again this long later: it usually slides back within a second.</summary>
    private const int FlashRetryMs = 3000;
    /// <summary>How many times in a row the dock hides the flashing windows for one taskbar episode before it gives up until the next flash.</summary>
    private const int MaxParkTriesInARow = 3;
    /// <summary>The ceiling per episode (the taskbar out until it parks), so that a window that keeps flashing cannot have its window hidden every few seconds all evening.</summary>
    private const int MaxParkTriesPerEpisode = 12;

    private readonly AppConfig _config;
    private bool _welcomePending;   // shown once, with the first trim; later trims (after the app sheet closed) say nothing
    private readonly LayeredWindow _window;
    private readonly FramePump _pump;
    private readonly RunningApps _running = new();
    private readonly ImageAttributes _ia = Imaging.NewTileFlipAttributes();
    private readonly ImageAttributes _iaFaded = FadedAttributes(0.35f);
    private readonly StringFormat _centered = new()
    {
        Alignment = StringAlignment.Center,
        LineAlignment = StringAlignment.Center,
        FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip,
        Trimming = StringTrimming.None,
    };
    private readonly Stopwatch _clock = new();
    private readonly List<DockItem> _pinned = new();
    private readonly List<DockItem> _more = new();       // kept in the "more apps" sheet, not on the dock itself
    private readonly Dictionary<string, DockItem> _runningItems = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<DockItem> _iconQueue = new();
    private List<DockItem> _visible = new();
    private string _windowSignature = "";    // which items are running / minimized; repaint only when it changes
    private int _firstRunningIndex = -1;
    private int _nextOrder;
    private DockItem? _moreEntry;            // the fixed icon at the end of the kept ones that opens the "more apps" sheet
    private DockItem? _overflowEntry;        // behind it wait the running apps that do not fit on the dock
    private readonly List<DockItem> _folded = new();   // those running apps, in the order they started
    private bool _dropOnMore;                // a drag is hovering that icon

    private DockMetrics _m = DockMetrics.Create(1f, 64, 1.6, false);
    private Geometry _g = new();
    private Bitmap? _glass;
    private string? _glassWallpaper;
    private int _glassPosition = -1;
    private RectangleF _glassPlate;
    // The blurred wallpaper of the whole monitor at quarter resolution. Decoding the picture is the expensive part,
    // so it is kept until the picture, the monitor or the blur changes; re-baking the plate is then a few milliseconds.
    private Bitmap? _wallpaperBlur;
    private Rectangle _blurArea;
    private string? _blurWallpaper;
    private int _blurPosition = -1;
    private Color _blurBackground;
    private float _blurRadius = -1f;
    private GlassStyle _style = GlassStyle.FrostedLight;
    private Font? _fontLatin;
    private Font? _fontCjk;
    private bool _hasVariableFont;
    private TrayIcon? _tray;
    private EdgeStrip? _edge;        // the strip along the screen's edge that calls the dock in while it is in or out for the pointer
    private AppPicker? _picker;
    private FileSheet? _files;        // the files sheet, made the first time the "文件" entry is used
    private readonly OwnDesktop _desktop;
    private readonly DesktopWidgets _widgets;
    private readonly List<string> _zoneMenu = new();   // the time zones the menu that is up lists, in its order
    private readonly List<DockItem> _tieMenu = new();   // the pinned apps the "same app as…" submenu that is up lists, in its order
    private readonly List<AppWindow> _windowMenu = new();   // the windows the "switch to window…" submenu that is up lists, newest first
    private nint _answerFrom;                           // the window in front when a pinned icon without windows was clicked (see TieWhatAnswered)
    private DockItem? _answerItem;                      // that icon, until the look a moment later
    private Rectangle _workArea, _monitorArea;
    private uint _taskbarCreated;
    private uint _shellHook;                            // the message the shell hook sends to, see Start
    private bool _exitRequested;
    private bool _rescanScheduled;

    // Interaction state
    private float _cursorAlong = float.NaN;
    private bool _mouseInside;
    private int _hoverIndex = -1;
    private double _hoverSince;
    private float _tooltipAlpha;
    private bool _pressed, _dragging, _dragRemove;
    private Point _pressPoint;
    private int _pressIndex = -1, _dragIndex = -1;

    // Visibility state
    private bool _overlap, _peeking;
    private long _trimmedPrivate;   // what this process had committed right after the last trim
    private float _slide = 1f, _slideTarget = 1f;    // 0 = fully in, 1 = fully out
    private double _lastFrame;
    private int _frames;                              // frames rendered so far (diagnostics)

    public DockApp(AppConfig config, bool showWelcome)
    {
        _config = config;
        FitIconSize = Math.Clamp(config.IconSize, MinIconDip, 128);
        _welcomePending = showWelcome;
        _window = new LayeredWindow(0, 0, 64, 64, "DayouDock");
        _window.MessageHandler = OnMessage;
        _window.Destroyed += () => Win32.PostQuitMessage(0);
        _pump = new FramePump(_window.Handle);
        _desktop = new OwnDesktop(_config) { MenuRequested = ShowDesktopMenu, PictureReleased = TrimSoon };
        _widgets = new Widgets.DesktopWidgets(this, _config, _desktop);
    }

    public void Start()
    {
        _taskbarCreated = Win32.RegisterWindowMessageW("TaskbarCreated");
        // The shell hook brings HSHELL_FLASH for every window that starts flashing its button, in any process; it is
        // what tells EndTheFlashing which window called the taskbar out (2026-12-23). The hook is registered before
        // the message id is known, so the messages that arrive in between are ignored.
        _shellHook = Win32.RegisterWindowMessageW("SHELLHOOK");
        Win32.RegisterShellHookWindow(_window.Handle);
        _style = CurrentStyle();
        _hasVariableFont = HasFont("Segoe UI Variable Text");
        double tFonts = Log.MsSinceStart();
        Log.Info($"startup: {tFonts:F0} ms after the font check");

        ReadScreenMetrics();
        RebuildMetrics();

        // The first window enumeration runs on its own thread, next to the work below, and is joined before the first
        // layout: the dock then appears with its running apps in place instead of stuttering right after it shows.
        _running.Invalidated += ScheduleRescan;
        _running.Scanned += OnScanned;
        _running.Moved += OnWindowMoved;
        _running.Start();
        Thread firstScan = _running.StartBackgroundScan();

        double tItems = Log.MsSinceStart();
        // An older configuration gets the files entry now; a first run saves it with the welcome (below). After that
        // the entry stays off for good once the user took it off.
        if (PutFilesEntryOnTheDock() && _config.FirstRunDone) _config.Save();
        foreach (PinnedItem pinned in _config.Pinned)
        {
            var info = ItemResolver.Resolve(pinned.Target, pinned.Name);
            if (info is null) continue;
            var item = new DockItem { Info = info, Pinned = pinned };
            // An app kept in the sheet gets no icon on the dock, so there are no sprites to prepare for it.
            if (pinned.Group == AppGroup.More) _more.Add(item);
            else { _pinned.Add(item); PrepareSprites(item); }
        }
        _moreEntry = CreateMoreEntry();
        _overflowEntry = CreateOverflowEntry();
        Log.Info($"startup: {tItems:F0} ms after the metrics, {Log.MsSinceStart() - tItems:F0} ms to resolve and prepare {_pinned.Count} pinned icons" +
            (_more.Count > 0 ? $" and {_more.Count} kept in more apps" : ""));
        double tWallpaper = Log.MsSinceStart();
        EnsureWallpaper(CurrentWallpaper());
        Log.Info($"startup: {Log.MsSinceStart():F0} ms after the wallpaper, {Log.MsSinceStart() - tWallpaper:F0} ms for it");
        firstScan.Join(TimeSpan.FromSeconds(2));
        OnScanned();
        RefreshLayout();
        Log.Info($"startup: {Log.MsSinceStart():F0} ms after the first layout");

        _tray = new TrayIcon(_window.Handle, WM_APP.Tray, "DayouDock");
        _clock.Start();
        UpdateVisibility();
        Render();
        _pump.RequestFrame();
        Win32.SetTimer(_window.Handle, (nint)TimerId.Trim, 2500, 0);
        Log.Info($"ready in {Log.MsSinceStart():F0} ms: {_visible.Count} items, window {_g.Window}, dpi {_m.Dpi}, mode {_config.ShowMode}, edge {_config.Edge}");
        // Our own desktop follows once the dock is up: painting a whole monitor must not hold the dock's first frame.
        Win32.PostMessageW(_window.Handle, WM_APP.DesktopApply, 0, 0);
        ApplyTaskbarSetting();
        // Started where a window covers the dock (from the Start menu, say): the dock shows itself for a moment, so
        // that it is seen to be running.
        if (_overlap) ShowDockBriefly();
    }

    /// <summary>
    /// The wallpaper as the dock should see it: the picture of our own desktop when one is chosen, otherwise what
    /// Windows shows. The glass and the pictures for development are made from it.
    /// </summary>
    private Wallpaper.Info CurrentWallpaper() => _desktop.Effective(Wallpaper.Query(_window.Handle));

    private void ApplyTaskbarSetting()
    {
        // Asked for once here, and again whenever Explorer starts: Windows only remembers the setting from a proper sign-out.
        if (_config.HideTaskbar && !Taskbar.AutoHides()) Taskbar.SetAutoHide(true);
    }

    // ---------------------------------------------------------------- geometry & assets

    /// <summary>
    /// The glass as Windows is dressed now — or, for a development picture, as asked for through the environment
    /// (GLASSDOCK_TEST_DARK=1: the dark one, whatever this computer uses), so that both can be looked at without
    /// changing the user's settings.
    /// </summary>
    private GlassStyle CurrentStyle() =>
        Environment.GetEnvironmentVariable("GLASSDOCK_TEST_DARK") == "1" || !Theme.AppsUseLightTheme() ? GlassStyle.FrostedDark : GlassStyle.FrostedLight;

    /// <summary>True when the font family is installed. Asking GDI+ for one family is far cheaper than listing them all.</summary>
    internal static bool HasFont(string family)
    {
        try { using var candidate = new FontFamily(family); return true; }
        catch (ArgumentException) { return false; }
    }

    /// <summary>The one brand red (delaware's primary red, 5.7:1 on white). The cards' accents all come from this,
    /// never from the Windows theme: a muddy theme colour made the cards look dirty, and the brand is fixed.</summary>
    private static readonly Color BrandRed = Color.FromArgb(0xC4, 0x28, 0x28);

    /// <summary>
    /// The brand red made to show on the cards: deep on a light card, lighter on a dark one. White shows well on
    /// it. The tick of a to-do item that is done, today's disc, the plus of the line to type in are this colour.
    /// </summary>
    internal Color Accent
    {
        get
        {
            // Deep on a light card, and on a dark one not lighter than this (white must show on it).
            float l = Luminance(BrandRed);
            float target = _style.Dark ? 0.52f : 0.36f;
            if (_style.Dark ? l >= target - 0.06f && l <= target + 0.06f : l <= target) return BrandRed;
            bool lift = _style.Dark && l < target;
            // Mixed with white or with black until it is as light as that (how far is one step, as lightness is linear in the mix).
            float t = lift ? (target - l) / (1f - l) : 1f - target / l;
            int Mix(int channel) => (int)MathF.Round(lift ? channel + (255 - channel) * t : channel * (1f - t));
            return Color.FromArgb(Mix(BrandRed.R), Mix(BrandRed.G), Mix(BrandRed.B));
        }
    }

    private static float Luminance(Color c) => (0.299f * c.R + 0.587f * c.G + 0.114f * c.B) / 255f;

    private void ReadScreenMetrics()
    {
        // A taskbar that hides itself still gets its strip: the dock sits above where it slides in, never under it.
        _workArea = Taskbar.LeavingRoomForHiddenTaskbar(Win32.PrimaryWorkArea());
        nint monitor = Win32.MonitorFromWindow(_window.Handle, Win32.MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
        _monitorArea = Win32.GetMonitorInfoW(monitor, ref info) ? info.rcMonitor : _workArea;
    }

    /// <summary>Rebuilds the measurements for the icon size in use: the configured one, or a smaller one while that does not fit.</summary>
    private void RebuildMetrics() =>
        _m = DockMetrics.Create(_window.DpiScale, FitIconSize, Math.Clamp(_config.Magnification, 1.0, 3.0), _config.Edge != DockEdge.Bottom);

    /// <summary>Icon size in use, in DIPs: never above the configured size; below it only while the dock would not fit otherwise.</summary>
    private int FitIconSize { get; set; }

    /// <summary>
    /// Makes the icons as large as the edge of the screen allows with <paramref name="items"/> on the dock, down to
    /// <see cref="MinIconDip"/> at the most. They grow back only once two sizes more would fit, so that an app coming
    /// or going near the limit does not make them flicker between two sizes.
    /// </summary>
    private void FitToScreen(int items, bool separator)
    {
        int wanted = Math.Clamp(_config.IconSize, MinIconDip, 128);
        int largest = wanted;
        while (largest > MinIconDip && DockMetrics.PlateLength(_window.DpiScale, largest, items, separator) > AvailableLength()) largest--;
        int size = Math.Min(wanted, FitIconSize);
        if (largest < size) size = largest;
        else if (largest >= size + 2) size = Math.Min(wanted, largest);
        if (size == FitIconSize) return;
        bool grew = size > FitIconSize;
        if (grew) Log.Info($"{items} icons fit again at {size} px (were {FitIconSize})");
        else Log.Info($"{items} icons do not fit at {FitIconSize} px on this edge: {size} px until there is room again");
        FitIconSize = size;
        RebuildMetrics();
        // The pictures were made for the other size. Smaller icons are served by shrinking them and larger ones by
        // stretching, so there is no hurry: once the size has stayed the same for a moment (apps opening one after
        // another move it more than once), they are made again for it. See OnTimer.
        Win32.SetTimer(_window.Handle, (nint)TimerId.Refit, RefitDelayMs, 0);
    }

    /// <summary>Room along the edge of the screen for the plate: the work area, less the shadow and a little air at both ends.</summary>
    private float AvailableLength()
    {
        float spare = 2 * DockMetrics.Px(_window.DpiScale, DockMetrics.ShadowMarginDip + 10);
        return Math.Max(0, (_m.Vertical ? _workArea.Height : _workArea.Width) - spare);
    }

    /// <summary>
    /// How many of <paramref name="running"/> running apps fit behind the separator next to <paramref name="kept"/> icons,
    /// the overflow entry taking a slot as soon as one of them is left out.
    /// </summary>
    private int RunningCapacity(int kept, int running)
    {
        float available = AvailableLength();
        bool Fits(int shown, bool overflow) =>
            DockMetrics.PlateLength(_window.DpiScale, FitIconSize, kept + shown + (overflow ? 1 : 0), shown > 0) <= available;
        if (Fits(running, false)) return running;
        for (int shown = running - 1; shown >= 0; shown--)
            if (Fits(shown, true)) return shown;
        return 0;
    }

    /// <summary>The running apps that are not kept on the dock, in the order they started.</summary>
    private List<DockItem> RunningInOrder() => _config.ShowRunningApps ? _runningItems.Values.OrderBy(i => i.Order).ToList() : new();

    /// <summary>
    /// Which of the <paramref name="running"/> apps wait behind the overflow entry next to <paramref name="kept"/> icons
    /// when the dock cannot hold them all: the ones that were last in front longest ago, in the order they started.
    /// </summary>
    private List<DockItem> FoldThese(List<DockItem> running, int kept)
    {
        int capacity = RunningCapacity(kept, running.Count);
        if (capacity >= running.Count) return new();
        var waiting = running.OrderBy(LastUsed).Take(running.Count - capacity).ToHashSet();
        return running.Where(waiting.Contains).ToList();
    }

    /// <summary>When the app was last in front: the order in which running apps give way once the dock is full.</summary>
    private static long LastUsed(DockItem item)
    {
        long last = 0;
        foreach (AppWindow window in item.Windows) last = Math.Max(last, window.LastActive);
        // Never in front since the dock started: such an app gives way before any that was, the one that started first first.
        return last > 0 ? last : long.MinValue / 2 + item.Order;
    }

    /// <summary>Makes every icon's pictures again for the size in use: the real icons are asked for from the shell, one per message; the old pictures stay until replaced.</summary>
    private void RefitSprites()
    {
        Log.Info($"pictures made again for {_pinned.Count + _runningItems.Count} icons at {FitIconSize} px: private {PrivateBytes() / 1048576.0:F1} MB with the pictures of the size before");
        foreach (DockItem item in _pinned) RebuildSprites(item);
        foreach (DockItem item in _runningItems.Values) RebuildSprites(item);
        if (_moreEntry is { } more) RebuildSprites(more);
    }

    /// <summary>
    /// The pictures of the overflow entry are made when apps first wait behind it and let go when none do any more:
    /// most docks never show it. They are drawn here, not fetched from the shell, so this costs a moment or nothing.
    /// </summary>
    private void FitOverflowEntry()
    {
        if (_overflowEntry is not { } overflow) return;
        if (_folded.Count == 0) overflow.Sprites.Clear();
        else if (!overflow.Sprites.SizedFor(_m.IconBase, _m.IconMax)) RebuildSprites(overflow);
    }

    /// <summary>Shows a lettered tile at once and queues the real icon: the dock must never wait on the shell.</summary>
    private void PrepareSprites(DockItem item)
    {
        // The entries to the dock's own sheets (the files sheet) are drawn here and now: there is no icon to fetch.
        if (DockSheets.IsSheet(item.Info.Target)) { RebuildSprites(item); return; }
        if (item.Sprites.IsEmpty)
            item.Sprites.Build(Placeholder(item.Info.Name), _m.IconBase, _m.IconMax);
        QueueIcon(item);
    }

    /// <summary>
    /// The dock's "文件" entry belongs to the dock, as the Finder does on a Mac: it goes to the head of the dock once,
    /// on a first run or once for a configuration from before it existed, and the configuration remembers that it was
    /// put there. Once the user took it off it stays off: nothing here puts it back while the file says it was added.
    /// Whether the configuration changed (so that the caller may save it).
    /// </summary>
    private bool PutFilesEntryOnTheDock()
    {
        if (_config.Files.EntryAdded) return false;
        _config.Files.EntryAdded = true;
        if (_config.Pinned.Any(p => p.Group == AppGroup.Dock && DockSheets.IsSheet(p.Target))) return true;
        _config.Pinned.Insert(0, new PinnedItem { Target = DockSheets.FilesTarget });
        Log.Info("files entry: put at the head of the dock");
        return true;
    }

    /// <summary>Sizes changed: refetch real icons (old sprites stay visible meanwhile), redraw placeholders.</summary>
    private void RebuildSprites(DockItem item)
    {
        // The "more apps" icon and the overflow entry are drawn here, not fetched from the shell.
        if (item == _moreEntry) { item.Sprites.Build(MoreGlyph(TileBuilder.MasterSize), _m.IconBase, _m.IconMax); return; }
        if (item == _overflowEntry) { item.Sprites.Build(OverflowGlyph(TileBuilder.MasterSize), _m.IconBase, _m.IconMax); return; }
        if (DockSheets.IsSheet(item.Info.Target)) { item.Sprites.Build(DockSheets.FilesGlyph(TileBuilder.MasterSize), _m.IconBase, _m.IconMax); return; }
        if (item.HasRealIcon) QueueIcon(item);
        else item.Sprites.Build(Placeholder(item.Info.Name), _m.IconBase, _m.IconMax);
    }

    private void QueueIcon(DockItem item)
    {
        if (_iconQueue.Contains(item)) return;
        _iconQueue.Enqueue(item);
        if (_iconQueue.Count == 1) Win32.PostMessageW(_window.Handle, WM_APP.LoadIcon, 0, 0);
    }

    /// <summary>One icon per message, so a slow shell call only delays itself instead of the whole dock.</summary>
    private void LoadNextIcon()
    {
        while (_iconQueue.Count > 0)
        {
            DockItem item = _iconQueue.Dequeue();
            if (!_pinned.Contains(item) && !_runningItems.ContainsValue(item)) continue;   // removed meanwhile
            // A running app that is not pinned is asked for its window's icon first; what the exe carries comes second.
            Bitmap? icon = item.Info.Window != 0 ? IconLoader.FromWindow(item.Info.Window) : null;
            if (icon is null && item.Info.IconSource.Length > 0) icon = IconLoader.Load(item.Info.IconSource);
            if (icon is null)
            {
                Log.Warn($"no icon available for '{item.Info.Name}' (source: {item.Info.IconSource}), keeping its lettered tile");
                continue;
            }
            using (icon)
            {
                Bitmap master = TileBuilder.BuildMaster(icon);
                item.Sprites.Build(master, _m.IconBase, _m.IconMax);
            }
            item.HasRealIcon = true;
            Render();
            break;
        }
        if (_iconQueue.Count > 0) Win32.PostMessageW(_window.Handle, WM_APP.LoadIcon, 0, 0);
    }

    /// <summary>Letter on a tinted tile, for the rare target the shell has no icon for.</summary>
    private static Bitmap Placeholder(string name)
    {
        var master = new Bitmap(TileBuilder.MasterSize, TileBuilder.MasterSize, PixelFormat.Format32bppPArgb);
        using var g = Imaging.CreateGraphics(master);
        int hash = name.Length > 0 ? name[0] << 8 | name[^1] : 0;
        var palette = new[] { Color.FromArgb(255, 90, 170, 255), Color.FromArgb(255, 120, 150, 255), Color.FromArgb(255, 70, 190, 170), Color.FromArgb(255, 240, 150, 80), Color.FromArgb(255, 235, 110, 130) };
        Color a = palette[hash % palette.Length], b = Color.FromArgb(255, Math.Max(0, a.R - 60), Math.Max(0, a.G - 40), Math.Min(255, a.B + 60));
        float side = TileBuilder.MasterSize * 0.84f, o = (TileBuilder.MasterSize - side) / 2f;
        using var shape = Imaging.Squircle(new RectangleF(o, o, side, side));
        using var brush = new LinearGradientBrush(new RectangleF(o, o, side, side), b, a, LinearGradientMode.Vertical);
        g.FillPath(brush, shape);
        string letter = name.Length > 0 ? char.ToUpperInvariant(name[0]).ToString() : "?";
        using var font = new Font("Segoe UI", TileBuilder.MasterSize * 0.5f, FontStyle.Regular, GraphicsUnit.Pixel);
        using var white = new SolidBrush(Color.White);
        using var centered = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(letter, font, white, new RectangleF(o, o, side, side), centered);
        return master;
    }

    /// <summary>The brand's dee on a red squircle: the mark of "all the other apps". Drawn here, like the placeholders.</summary>
    private static Bitmap MoreGlyph(int size)
    {
        var master = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
        using var g = Imaging.CreateGraphics(master);
        float side = size * 0.84f, o = (size - side) / 2f;
        using var shape = Imaging.Squircle(new RectangleF(o, o, side, side));
        using var red = new SolidBrush(DeeMark.Red);
        g.FillPath(red, shape);
        DeeMark.Draw(g, o, o, side, Color.White);
        return master;
    }

    /// <summary>The fixed icon that opens the "more apps" sheet. It is in no configuration: it cannot be removed.</summary>
    private DockItem CreateMoreEntry()
    {
        var item = new DockItem
        {
            Info = new ItemInfo { Target = MoreTarget, Name = "更多应用", Key = MoreTarget, IconSource = "" },
            HasRealIcon = true,
        };
        item.Sprites.Build(MoreGlyph(TileBuilder.MasterSize), _m.IconBase, _m.IconMax);
        return item;
    }

    /// <summary>A squircle tile with three window frames stacked: the mark of the running apps waiting behind it.</summary>
    private static Bitmap OverflowGlyph(int size)
    {
        var master = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
        using var g = Imaging.CreateGraphics(master);
        float side = size * 0.84f, o = (size - side) / 2f;
        var tile = new RectangleF(o, o, side, side);
        using var shape = Imaging.Squircle(tile);
        using var brush = new LinearGradientBrush(tile, Color.FromArgb(255, 120, 222, 214), Color.FromArgb(255, 20, 150, 160), LinearGradientMode.Vertical);
        g.FillPath(brush, shape);
        // Three frames, each a little further up and to the left: windows behind windows.
        using var frame = new Pen(Color.FromArgb(150, Color.White), side * 0.055f) { Alignment = PenAlignment.Inset };
        using var front = new SolidBrush(Color.White);
        float w = side * 0.52f, h = side * 0.38f, step = side * 0.085f;
        float x = tile.X + side * 0.16f, y = tile.Y + side * 0.40f;
        for (int i = 2; i >= 1; i--)
        {
            using var behind = Imaging.RoundedRect(new RectangleF(x + i * step, y - i * step, w, h), side * 0.08f);
            using var sheen = new SolidBrush(Color.FromArgb(105, Color.White));
            g.FillPath(sheen, behind);
            g.DrawPath(frame, behind);
        }
        using var top = Imaging.RoundedRect(new RectangleF(x, y, w, h), side * 0.08f);
        g.FillPath(front, top);
        return master;
    }

    /// <summary>The entry behind which the running apps that do not fit wait. It is in no configuration: it cannot be removed.</summary>
    private DockItem CreateOverflowEntry() => new()
    {
        Info = new ItemInfo { Target = OverflowTarget, Name = "更多运行中的应用", Key = OverflowTarget, IconSource = "" },
        HasRealIcon = true,
    };

    private const string MoreTarget = "dayoudock:more";
    private const string OverflowTarget = "dayoudock:running";
    private const int MinIconDip = 32;   // the dock shrinks its icons to this size at the most to show every app

    /// <summary>Rebuilds the ordered item list, the window geometry and, if the plate moved, the glass.</summary>
    private void RefreshLayout()
    {
        // Everything in order: the kept icons, the entry to the sheet, then the running apps behind the separator.
        var visible = new List<DockItem>(_pinned.Count + 2 + _runningItems.Count);
        visible.AddRange(_pinned);
        if (_moreEntry is { } more) visible.Add(more);
        List<DockItem> running = RunningInOrder();

        // Too much for the edge of the screen: the icons get smaller first, as on a Mac; what still does not fit
        // even at the smallest size are running apps, and those used longest ago wait behind one more entry.
        FitToScreen(visible.Count + running.Count, running.Count > 0);
        string before = string.Join(", ", _folded.Select(i => i.Info.Name));
        _folded.Clear();
        _folded.AddRange(FoldThese(running, visible.Count));
        string waiting = string.Join(", ", _folded.Select(i => i.Info.Name));
        if (waiting != before)
        {
            if (_folded.Count == 0) Log.Info("every running app fits again on the dock: the overflow entry is gone");
            else Log.Info($"the dock is full even at {FitIconSize} px: {_folded.Count} running app(s) wait behind the overflow entry: {waiting}");
        }
        running = running.Where(i => !_folded.Contains(i)).ToList();
        _firstRunningIndex = running.Count > 0 ? visible.Count : -1;
        visible.AddRange(running);
        FitOverflowEntry();
        if (_folded.Count > 0 && _overflowEntry is { } overflow) visible.Add(overflow);
        _visible = visible;
        if (_dragging && _dragItem is { } dragged && visible.Contains(dragged) && _dragIndex >= 0)
        {
            // The list was rebuilt in the pinned order while an icon is being dragged (a scan saw a window come or
            // go): put the dragged icon back where the pointer has taken it, so that the index the drag works with
            // is its own again. On 2026-12-23 the index went on pointing at its old place, which now held another
            // icon — and releasing outside the plate unpinned that one.
            visible.Remove(dragged);
            _dragIndex = Math.Clamp(_dragIndex, 0, _pinned.Count - 1);
            visible.Insert(_dragIndex, dragged);
        }
        _hoverIndex = -1;

        int n = Math.Max(1, visible.Count);
        float length = n * _m.IconBase + Math.Max(0, n - 1) * _m.Gap + (_firstRunningIndex >= 0 ? _m.SeparatorExtra : 0);
        float plateLength = length + 2 * _m.PlateSidePad;
        bool vertical = _m.Vertical;
        int width = vertical ? _m.ShadowMargin + _m.PlateHeight + _m.TooltipRoom : (int)MathF.Ceiling(plateLength + 2 * _m.ShadowMargin);
        int height = vertical ? (int)MathF.Ceiling(plateLength + 2 * _m.ShadowMargin) : _m.TooltipRoom + _m.PlateHeight + _m.ShadowMargin;
        Rectangle work = _workArea;
        Rectangle window = _config.Edge switch
        {
            DockEdge.Left => new Rectangle(work.Left, work.Top + Math.Max(0, (work.Height - height) / 2), width, height),
            DockEdge.Right => new Rectangle(work.Right - width, work.Top + Math.Max(0, (work.Height - height) / 2), width, height),
            _ => new Rectangle(work.Left + (work.Width - width) / 2, work.Bottom - height, width, height),
        };
        float baseline = _config.Edge switch
        {
            DockEdge.Left => _m.ShadowMargin + _m.PlatePad,
            DockEdge.Right => width - _m.ShadowMargin - _m.PlatePad,
            _ => height - _m.ShadowMargin - _m.PlatePad,
        };
        float mainStart = _m.PlateSidePad + _m.ShadowMargin;
        RectangleF plate = _config.Edge switch
        {
            DockEdge.Left => new RectangleF(_m.ShadowMargin, _m.ShadowMargin, _m.PlateHeight, plateLength),
            DockEdge.Right => new RectangleF(width - _m.ShadowMargin - _m.PlateHeight, _m.ShadowMargin, _m.PlateHeight, plateLength),
            _ => new RectangleF(_m.ShadowMargin, _m.TooltipRoom, plateLength, _m.PlateHeight),
        };

        bool changed = _g.Window != window || _g.Plate != plate || _g.Baseline != baseline || _g.MainStart != mainStart;
        _g = new Geometry { Window = window, Plate = plate, Baseline = baseline, MainStart = mainStart, PlateLength = plateLength };
        _window.SetBounds(window.X, window.Y, window.Width, window.Height);
        AssignRestCenters();
        if (_dragging && _dragItem is { } d)
        {
            // Rest centers were handed out afresh: the dragged icon goes back under the pointer (DragTo sets both).
            float half = _m.IconBase / 2f;
            d.Center = d.CenterTarget = Math.Clamp(_dragAlong, _g.MainStart + half, _g.MainStart + _g.PlateLength - 2 * _m.PlateSidePad - half);
        }
        UpdateEdgeStrip();
        if (changed) RebuildGlass();   // the plate moved: re-bake it (the cached wallpaper is reused)
    }

    private void AssignRestCenters()
    {
        float cursor = _g.MainStart;
        _g.SeparatorAt = float.NaN;
        for (int i = 0; i < _visible.Count; i++)
        {
            DockItem item = _visible[i];
            if (i > 0)
            {
                cursor += _m.Gap;
                if (i == _firstRunningIndex)
                {
                    _g.SeparatorAt = cursor + 0.5f;
                    cursor += 1 + _m.Gap;
                }
            }
            item.RestCenter = cursor + _m.IconBase / 2f;
            if (float.IsNaN(item.Center)) item.Center = item.RestCenter;
            item.CenterTarget = item.RestCenter;
            cursor += _m.IconBase;
        }
    }

    private void RebuildGlass(bool force = false) => RebuildGlass(CurrentWallpaper(), force);

    /// <summary>Bakes the plate: blurred wallpaper, tint, sheen. Cheap unless the wallpaper itself has to be decoded.</summary>
    private void RebuildGlass(Wallpaper.Info info, bool force = false)
    {
        Rectangle bounds = _window.Bounds;
        if (!force && _glass is not null && _glass.Width == bounds.Width && _glass.Height == bounds.Height
            && _glassPlate == _g.Plate && info.ImagePath == _glassWallpaper && info.Position == _glassPosition)
            return;

        var clock = Stopwatch.StartNew();
        EnsureWallpaper(info, force);
        long rendered = clock.ElapsedMilliseconds;
        // Where the window sits inside the quarter-resolution monitor picture.
        var origin = new Point(
            (int)MathF.Round((bounds.X - _blurArea.X) * Quarter),
            (int)MathF.Round((bounds.Y - _blurArea.Y) * Quarter));
        Bitmap glass = GlassBackground.Build(bounds.Size, _g.Plate, _m.Dpi, _style, _wallpaperBlur, Quarter, transparentFill: false, origin);
        _glass?.Dispose();
        _glass = glass;
        _glassWallpaper = info.ImagePath;
        _glassPosition = info.Position;
        _glassPlate = _g.Plate;
        Log.Info($"glass rebuilt in {clock.ElapsedMilliseconds} ms (wallpaper {rendered}, material {clock.ElapsedMilliseconds - rendered})");
        _widgets.Update();   // the cards on our desktop are made of the same wallpaper: theirs is made again if it changed
    }

    /// <summary>What the cards on our desktop bake their glass from. When it changes, their pictures are made again.</summary>
    internal object GlassKey => (_blurWallpaper, _blurPosition, _blurBackground, _blurArea, _style.Dark, _m.Dpi);

    /// <summary>The screen the dock is on, the whole of it.</summary>
    internal Rectangle MonitorArea => _monitorArea;

    /// <summary>
    /// The font of the times of the world clock: meant for figures at a size, from the light weight of the family
    /// Windows uses for its own clock, falling back to the regular weight where the light one is not installed.
    /// </summary>
    internal Font CreateClockFont(float dipPoints)
    {
        string? family = HasFont("Segoe UI Variable Display Light") ? "Segoe UI Variable Display Light"
            : HasFont("Segoe UI Variable Display") ? "Segoe UI Variable Display" : null;
        if (family is null) return CreateFont("0123456789", dipPoints, FontStyle.Bold);
        // In pixels at the monitor's DPI (see CreateFont for why not points).
        return new Font(family, dipPoints * _m.Dpi, FontStyle.Regular, GraphicsUnit.Pixel);
    }

    /// <summary>Decodes and blurs the wallpaper of the whole monitor, unless the cached one is still the right picture.</summary>
    private void EnsureWallpaper(Wallpaper.Info info, bool force = false)
    {
        Rectangle monitor = info.Monitor;
        Rectangle area = monitor.Width > 0 && monitor.Height > 0 ? monitor : _monitorArea;
        float radius = _style.BlurRadius * _m.Dpi;
        if (!force && _wallpaperBlur is not null && info.ImagePath == _blurWallpaper && info.Position == _blurPosition
            && info.Background == _blurBackground && area == _blurArea && radius == _blurRadius)
            return;

        Bitmap blur = Wallpaper.Render(area, info, Quarter, (int)radius, Log.Info);
        _wallpaperBlur?.Dispose();
        _wallpaperBlur = blur;
        _blurWallpaper = info.ImagePath;
        _blurPosition = info.Position;
        _blurBackground = info.Background;
        _blurArea = area;
        _blurRadius = radius;
    }

    /// <summary>
    /// Keeps the edge strip in step with the dock. The strip is there whenever the dock is in (a window covers it, or the
    /// mode is edge hiding) and while it is out for the pointer: then the pointer may rest on the edge under the dock
    /// without bringing the taskbar out, and the dock does not go back under it. It is there with the dock out on its
    /// own as well (no window over it): then there is nothing to call in, and the strip only shields the edge under the
    /// dock — the dock's stretch of the bottom edge belongs to the dock whether it is in or out, and only the ends of
    /// the edge bring the taskbar out (2026-12-22 morning: with the dock out on its own desktop the user swiped down
    /// under the dock and got the taskbar, twice in the log). Only the mode that keeps the dock up leaves the edge clear,
    /// and the taskbar itself does too while it is showing: then the edge strip has stepped aside (see
    /// <see cref="FollowTheTaskbar"/>).
    /// </summary>
    private void UpdateEdgeStrip()
    {
        if (_edge is null)
        {
            _edge = new EdgeStrip();
            _edge.Summoned += OnEdgeSummoned;
            _edge.Left += OnEdgeLeft;
        }
        var plate = Rectangle.Round(_g.Plate);
        plate.Offset(_g.Window.Location);
        _edge.Place(plate, _g.Window, _workArea, _monitorArea, _config.Edge, Taskbar.AutoHides(), _peeking);
        bool wanted = _config.ShowMode != ShowMode.Always && _taskbarOut != true;
        if (wanted) _edge.Arm(); else _edge.Disarm();
    }

    /// <summary>
    /// The pointer has rested on the edge strip: the dock comes out if it was in, and keeps out long enough to be
    /// reached. With the dock already out on its own the strip is only the shield over the taskbar's seam, and nothing
    /// moves; the line is written only when the dock really comes out.
    /// </summary>
    private void OnEdgeSummoned()
    {
        if (_slideTarget > 0.5f) Log.Info("edge strip: the dock comes out");
        _peeking = true;
        UpdateVisibility();
        ArmPeekTimer(ShowHoldMs);
    }

    /// <summary>The pointer left the strip: if it is not in the dock either, the dock goes back after the usual grace.</summary>
    private void OnEdgeLeft()
    {
        if (!_mouseInside) ArmPeekTimer();
    }

    /// <summary>Whether the pointer rests on the strip (which is only there while the dock is in or out for the pointer).</summary>
    private bool PointerOnTheEdge() => _edge is not null && _edge.UnderPointer();

    // ---------------------------------------------------------------- running apps & visibility

    private void ScheduleRescan(bool structural)
    {
        // While a launch is still unanswered, every window event is a chance that the app has just come forward (see TieWhatAnswered).
        if (_answerItem is not null) TieWhatAnswered(final: false);
        // Window positions only matter to smart hiding; "always visible" can ignore drags entirely.
        if (!structural && _config.ShowMode == ShowMode.Always) return;
        if (_rescanScheduled) return;
        _rescanScheduled = true;
        Win32.SetTimer(_window.Handle, (nint)TimerId.Rescan, (uint)(structural ? RescanDebounceMs : OverlapDebounceMs), 0);
    }

    /// <summary>Applies the result of a window enumeration. Runs on the dock's own thread, also after the background first scan.</summary>
    private void OnScanned()
    {
        SyncWindows();
        UpdateOverlap();
        // Once the windows have stopped changing, what the activity left behind may be given back (see OnTimer).
        Win32.SetTimer(_window.Handle, (nint)TimerId.TrimCheck, QuietMs, 0);
    }

    private void SyncWindows()
    {
        // Every item's windows are collected afresh, folded ones too: an app behind the overflow entry closes as any other.
        foreach (DockItem item in _pinned.Concat(_runningItems.Values)) item.Windows.Clear();
        var byKey = new Dictionary<string, DockItem>(_visible.Count, StringComparer.OrdinalIgnoreCase);
        foreach (DockItem item in _pinned) byKey[item.Key] = item;

        bool listChanged = false;
        Dictionary<uint, uint>? parents = null;   // the process tree, taken at most once per sync, and only when a window may be a launcher's child
        foreach (AppWindow window in _running.Windows)
        {
            if (!byKey.TryGetValue(window.Key, out DockItem? item) && PinnedFor(window, ref parents) is DockItem owner)
            {
                item = owner;
                byKey[window.Key] = item;   // the other windows of that process follow without asking again
                // It may have stood among the running apps until now (the tie was made by hand): that stand-in is gone.
                if (_runningItems.Remove(window.Key, out DockItem? standIn)) { standIn.Dispose(); listChanged = true; }
            }
            if (item is null)
            {
                if (!_config.ShowRunningApps) continue;
                if (!_runningItems.TryGetValue(window.Key, out item))
                {
                    item = CreateRunningItem(window);
                    _runningItems[window.Key] = item;
                    listChanged = true;
                }
                byKey[window.Key] = item;
            }
            item.Windows.Add(window);
        }
        foreach (string gone in _runningItems.Where(kv => kv.Value.Windows.Count == 0).Select(kv => kv.Key).ToArray())
        {
            _runningItems[gone].Dispose();
            _runningItems.Remove(gone);
            listChanged = true;
        }
        // Which apps are folded also depends on when each was last in front, and that changes without the list changing.
        int keptCount = _pinned.Count + (_moreEntry is null ? 0 : 1);
        if (listChanged || !_folded.SequenceEqual(FoldThese(RunningInOrder(), keptCount))) RefreshLayout();
        if (listChanged) _picker?.RefreshRunning();

        // Repaint only when what is drawn would differ: running lights and the minimized look.
        var signature = new StringBuilder(_visible.Count);
        foreach (DockItem item in _visible)
            signature.Append(item.HasWindows ? (item.Windows.Any(w => !w.Minimized) ? 'r' : 'm') : '-');
        if (listChanged || !signature.Equals(_windowSignature))
        {
            _windowSignature = signature.ToString();
            Render();
        }
    }

    /// <summary>
    /// Writes to the log every icon the dock shows, in order, with the keys and targets they went by and the windows
    /// attached to each, then every application window and its key — what is needed to see why an app is on the
    /// dock twice (development aid: <c>--poke items</c>).
    /// </summary>
    private void LogItems()
    {
        Log.Info($"{_visible.Count} items on the dock, {_pinned.Count} pinned on it, {_more.Count} kept in more apps, {_runningItems.Count} running without a pin");
        for (int i = 0; i < _visible.Count; i++)
        {
            DockItem item = _visible[i];
            string kind = item.Pinned is null ? "running" : item.Pinned.AlsoKnownAs.Count > 0 ? "pinned+known" : "pinned";
            Log.Info($"  [{i,2}] {kind,-12} '{item.Info.Name}' key='{item.Key}' target='{item.Info.Target}' icon='{item.Info.IconSource}' realIcon={item.HasRealIcon} windows={item.Windows.Count} at=({(int)item.RestCenter},{(int)(_g.Baseline - _m.IconBase / 2f)})");
            if (item.Pinned is { } pinned) foreach (string known in pinned.AlsoKnownAs) Log.Info($"          also answers to '{known}'");
            foreach (AppWindow window in item.Windows) Log.Info($"          window {window.Hwnd:X} pid {window.ProcessId} key='{window.Key}' '{Truncate(window.Title, 60)}'");
        }
        foreach (AppWindow window in _running.Windows)
            Log.Info($"  window {window.Hwnd:X} pid {window.ProcessId} key='{window.Key}' '{Truncate(window.Title, 60)}'");
    }

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max] + "…";

    /// <summary>
    /// The pinned item a window belongs to when its key is not that item's own. Four ways, in order: the same
    /// Windows package as the pinned store app (Teams and Outlook name no app id on their windows); the same
    /// program under another name, learned before; a launcher's child that lives under what the shortcut points at
    /// (Doubao's stub in Application\ starts app\Doubao.exe); a process descended from what the dock itself started
    /// a moment ago (the delaware ai agent shortcut runs a script that starts electron.exe). Whatever matched the
    /// last three is written into <see cref="PinnedItem.AlsoKnownAs"/>, so from then on it is a plain lookup that
    /// survives restarts. A fifth way, for an app that was already running elsewhere when its icon was clicked,
    /// is <see cref="TieWhatAnswered"/>. Only program paths are tied by them: store apps already match exactly.
    /// </summary>
    private DockItem? PinnedFor(AppWindow window, ref Dictionary<uint, uint>? parents)
    {
        string key = window.Key;
        // A process that runs from a Windows package belongs to the app of the same package family, whatever the
        // window says about itself: Teams' and Outlook's windows carry no app id at all, and the pinned item knows
        // them only by one. Nothing to learn here: the same will hold next time.
        if (RunningApps.PackageFamilyOf(key) is { } family)
        {
            string prefix = family + "!";
            foreach (DockItem item in _pinned)
                if (item.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return item;
        }
        if (key.Length < 3 || key[1] != ':' || !File.Exists(key)) return null;
        string fileName = Path.GetFileName(key);
        string? folder = Path.GetDirectoryName(key);
        double now = _clock.Elapsed.TotalSeconds;
        foreach (DockItem item in _pinned)
        {
            if (item.Pinned is not { } pinned) continue;
            if (pinned.AlsoKnownAs.Contains(key, StringComparer.OrdinalIgnoreCase)) return item;
            if (folder is not null
                && string.Equals(Path.GetFileName(item.Key), fileName, StringComparison.OrdinalIgnoreCase)
                && folder.StartsWith(Path.GetDirectoryName(item.Key)?.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
            {
                Learn(pinned, key);
                return item;
            }
            // A minute is enough for a script to boot its app through a package manager, and process ids are not reused that fast.
            if (item.LaunchedProcessId != 0 && now - item.LaunchedAt < 60)
            {
                parents ??= RunningApps.ParentMap();
                if (RunningApps.DescendsFrom(parents, window.ProcessId, item.LaunchedProcessId))
                {
                    item.LaunchedProcessId = 0;
                    Learn(pinned, key);
                    return item;
                }
            }
        }
        return null;
    }

    private void Learn(PinnedItem pinned, string key)
    {
        pinned.AlsoKnownAs.Add(key);
        _config.Save();
        Log.Info($"windows of '{key}' belong to '{pinned.Target}' from now on");
    }

    /// <summary>By hand, from the menu of a running app: its windows are the pinned item's from now on.</summary>
    private void TieByHand(DockItem running, DockItem pinned)
    {
        if (running.Pinned is not null || pinned.Pinned is not { } target || running == pinned) return;
        Learn(target, running.Key);
        SyncWindows();
    }

    private DockItem CreateRunningItem(AppWindow window)
    {
        string key = window.Key;
        bool isFile = key.Length > 2 && key[1] == ':' && File.Exists(key);
        // Folder windows all belong to "explorer", which is not a path: resolve the program itself (name, icon, key).
        ItemInfo? info = key == "explorer"
            ? ItemResolver.Resolve(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), null)
            : isFile ? ItemResolver.Resolve(key, null) : ItemResolver.Resolve(@"shell:AppsFolder\" + key, null);
        info ??= new ItemInfo
        {
            Target = isFile ? key : @"shell:AppsFolder\" + key,
            Name = window.Title.Length > 0 ? window.Title : Path.GetFileNameWithoutExtension(key),
            Key = key,
            IconSource = isFile ? key : "",
        };
        // The window knows its own icon, which is often the real one where the exe only has a generic one.
        info = info.Showing(window.Hwnd);
        var item = new DockItem { Info = info, Order = _nextOrder++ };
        PrepareSprites(item);
        return item;
    }

    /// <summary>True when an application window covers the plate, which is what "smart hide" reacts to.</summary>
    private void UpdateOverlap()
    {
        WatchTheTaskbar();
        bool overlap = false;
        if (_config.ShowMode != ShowMode.Always)
        {
            var plate = Rectangle.Round(_g.Plate);
            plate.Offset(_g.Window.Location);
            foreach (AppWindow window in _running.Windows)
            {
                if (window.Minimized || window.Bounds.IsEmpty) continue;
                if (window.Bounds.IntersectsWith(plate)) { overlap = true; break; }
            }
        }
        if (overlap == _overlap) return;
        _overlap = overlap;
        Log.Info($"overlap -> {overlap}");
        if (!overlap && _config.ShowMode == ShowMode.SmartHide) _peeking = false;   // the window that hid the plate is gone; in edge hiding only the timer or the pointer decides
        UpdateVisibility();
    }

    private bool? _taskbarOut;   // null: no taskbar that hides itself, or none seen yet; false: parked; true: showing (see FollowTheTaskbar)
    private bool _stripGoneLogged;   // the "edge strip: gone" warning is written once per occurrence, see WatchTheTaskbar
    private nint _taskbar;      // the taskbar's window, looked up again on every scan: a change of monitor can give it another one

    /// <summary>
    /// Notes in the log each time the Windows taskbar goes from parked to out or back, and where the pointer is at
    /// that moment: on 2026-12-21 the user saw the taskbar come out instead of the dock, and stay out, with no way
    /// to tell afterwards which of the two the pointer had touched. One rectangle read per window scan; nothing is
    /// written while the taskbar stays where it is.
    /// </summary>
    private void WatchTheTaskbar()
    {
        _taskbar = Win32.FindWindowW("Shell_TrayWnd", null);
        FollowTheTaskbar();
        // The strip must be up whenever the dock is in (every mode but the one that keeps the dock up) — unless the
        // taskbar is showing, when the strip is away on purpose. On 2026-12-22 at 09:46 the user's dock sat in for
        // nineteen seconds with no strip to call it out — nothing in the code makes that state, and the log that
        // would have told went with the restart. Should it happen again the strip is put back here, and it is said
        // once per occurrence.
        bool stripGone = _edge is not null && _config.ShowMode != ShowMode.Always && _taskbarOut != true && !_edge.ReallyVisible;
        if (stripGone)
        {
            if (!_stripGoneLogged)
            {
                Log.Warn($"edge strip: gone while the dock {(_slideTarget > 0.5f ? "is in" : "is out")}; put back");
                _stripGoneLogged = true;
            }
            UpdateEdgeStrip();
        }
        else _stripGoneLogged = false;
    }

    /// <summary>
    /// Follows the taskbar between its two states. Parked: the strip goes above it again, for Windows puts the taskbar
    /// on top every time it moves, and the parked taskbar's two pixels are exactly where a pointer at the edge of the
    /// screen lands (2026-12-22 morning, seen in the log). Showing — out, or on its way out: the strip steps aside at
    /// once and stays away until the taskbar is parked again; a dock that is out only for the pointer goes back in
    /// with it. On 2026-12-22 the user called the taskbar out from the left end of the edge, moved right along the
    /// edge towards a button in the middle of it, and came onto the strip, which lies over the taskbar's bottom rows:
    /// the dock came out over the taskbar and the middle of the taskbar could not be clicked. The user's rule: having
    /// asked for the taskbar, they get the taskbar. Only a taskbar that hides itself is followed this way — one that
    /// stays in sight never parks, and the strip lies along its top as before.
    /// </summary>
    private void FollowTheTaskbar()
    {
        bool? now = Taskbar.AutoHides() ? Taskbar.IsShowing(_monitorArea) : null;
        if (now != _taskbarOut)
        {
            _taskbarOut = now;
            if (now == true)
            {
                _edge?.Disarm();
                if (_peeking)
                {
                    _peeking = false;
                    UpdateVisibility();
                }
                // A taskbar that came out may have been called by a flashing button rather than the pointer: look
                // once the grace period is over (see EndTheFlashing).
                _flashEnded = false;
                _parkTries = 0;
                _parkTriesInARow = 0;
                _parkRetry = false;
                Win32.SetTimer(_window.Handle, (nint)TimerId.Flash, FlashGraceMs, 0);
            }
            else
            {
                UpdateEdgeStrip();
                Win32.KillTimer(_window.Handle, (nint)TimerId.Flash);
                _parkRetry = false;
                ShowWhatWasHidden();
                _flashed.Clear();
            }
            Win32.GetCursorPos(out POINT p);
            bool onTheEdge = PointerOnTheEdge();
            string strip = _edge is null ? "none" : _edge.Visible ? "armed" : "off";
            Log.Info($"taskbar -> {(now == null ? "missing" : now.Value ? "out" : "parked")}; pointer {p.X},{p.Y}; strip {(now == true ? "aside" : strip)}{(onTheEdge ? ", under the pointer" : "")}");
        }
        if (now != true) _edge?.StayOnTop();
    }

    private bool _flashEnded;   // the flashing that brought the taskbar out has been dealt with in this episode, see EndTheFlashing
    private readonly List<nint> _flashed = new();   // windows that flashed their button since the taskbar last parked
    private readonly List<nint> _hiddenToPark = new();   // windows hidden by EndTheFlashing, waiting to be shown again
    private int _parkTries;   // times the flashing windows were hidden since the taskbar came out
    private int _parkTriesInARow;   // the same since the last new flash
    private bool _parkRetry;   // the next Flash timer is there to try again because the taskbar stayed out
    private long _shownAgainAt;   // Environment.TickCount64 when the hidden windows were last shown again
    private long _lastTryAt;   // Environment.TickCount64 when the windows were last hidden for the taskbar

    private void NoteFlash(nint hwnd)
    {
        if (hwnd == 0) return;
        // The shell also says so when a flashing window is shown again after being hidden, so two lines per episode are normal.
        Log.Info($"button flashes: {Describe(hwnd)}");
        _flashed.RemoveAll(h => !Win32.IsWindow(h));
        if (!_flashed.Contains(hwnd)) _flashed.Add(hwnd);
        // A window that goes on flashing keeps the taskbar out; after the dock has given up on it, a later flash —
        // not the echo of a window of ours coming back — gets its turn (2026-12-23 evening: one try, then eight
        // more flashes and a whole evening with the taskbar out). Not more often than every 30 s, so that a window
        // flashing every second does not have itself hidden every few seconds.
        long now = Environment.TickCount64;
        if (_taskbarOut == true && _flashEnded && now - _shownAgainAt > 1000 && now - _lastTryAt >= 30000
            && _parkTriesInARow >= MaxParkTriesInARow && _parkTries < MaxParkTriesPerEpisode)
        {
            _parkTriesInARow = 0;
            _flashEnded = false;
            _parkRetry = true;
            Log.Info("taskbar still out; a button flashed again, trying again in a moment");
            Win32.SetTimer(_window.Handle, (nint)TimerId.Flash, FlashRetryMs, 0);
        }
    }

    /// <summary>
    /// A taskbar that hides itself comes out when an application that is not in front flashes its button — a
    /// message arrives in Teams or WeChat while the user is in another window — and stays out until that window is
    /// switched to or goes away (2026-12-22, measured: FLASHW_STOP, ABM_ACTIVATE, hiding and showing the taskbar, a
    /// dummy button, a pointer pass over the taskbar and a tool-window toggle all leave it out; it parks when the
    /// flashing window is hidden and shown again, which takes its button away and back). The shell hook names the
    /// window when it starts flashing (HSHELL_FLASH, 2026-12-23), so once the user has had the grace period to see
    /// which button it was, those windows — and no others — are told to stop flashing and hidden for a moment, then
    /// shown where they were (the user chose this over leaving the taskbar out, 2026-12-22). Until then every
    /// window but the one in front was hidden on each of the two days' 74 episodes, Start menu included. A taskbar
    /// that came out with no flash seen is left alone: the user asked for it, or the window is gone. The user who is
    /// on the taskbar or at the edge of the screen is left alone — having asked for the taskbar, they get the
    /// taskbar — and the look is repeated while the taskbar stays out, so that it still ends when they step away.
    /// </summary>
    private void EndTheFlashing()
    {
        if (_taskbarOut != true) return;
        Win32.GetCursorPos(out POINT p);
        if (Taskbar.Contains(new Point(p.X, p.Y)) || PointerOnTheEdge())
        {
            Win32.SetTimer(_window.Handle, (nint)TimerId.Flash, FlashRecheckMs, 0);
            return;
        }
        if (_flashEnded) return;
        _flashEnded = true;
        nint front = Win32.GetForegroundWindow();
        _flashed.RemoveAll(h => !Win32.IsWindow(h));
        if (_flashed.Count == 0)
        {
            Log.Info($"taskbar out for {FlashGraceMs / 1000} s with the pointer away; no button flashed since it came out, leaving it");
            return;
        }
        int hidden = 0;
        foreach (nint hwnd in _flashed)
        {
            if (hwnd == front) continue;
            Taskbar.StopFlashing(hwnd);
            if (Taskbar.HideInPlace(hwnd)) { _hiddenToPark.Add(hwnd); hidden++; }
        }
        _parkTries++;
        _parkTriesInARow++;
        _lastTryAt = Environment.TickCount64;
        string why = _parkTriesInARow == 1
            ? $"taskbar out for {FlashGraceMs / 1000} s with the pointer away"
            : $"taskbar still out with the pointer away; trying again ({_parkTriesInARow}/{MaxParkTriesInARow})";
        Log.Info($"{why}; {_flashed.Count} window(s) flashed: {string.Join(", ", _flashed.Select(Describe))}; hid {hidden}");
        // Shown again a moment later: long enough for the taskbar to see the buttons go, short enough not to be seen.
        if (_hiddenToPark.Count > 0) Win32.SetTimer(_window.Handle, (nint)TimerId.Flash, FlashHideMs, 0);
    }

    private static string Describe(nint hwnd)
    {
        string title = RunningApps.TitleOf(hwnd);
        return title.Length == 0 ? $"0x{hwnd:X}" : $"\u201c{title}\u201d";
    }

    /// <summary>Shows what <see cref="EndTheFlashing"/> hid again; also called on the way out, so that no window is left hidden.</summary>
    private void ShowWhatWasHidden()
    {
        if (_hiddenToPark.Count == 0) return;
        int shown = 0;
        foreach (nint hwnd in _hiddenToPark) if (Win32.IsWindow(hwnd) && Taskbar.ShowInPlace(hwnd)) shown++;
        _hiddenToPark.Clear();
        _shownAgainAt = Environment.TickCount64;
        Log.Info($"showed {shown} windows again");
    }

    /// <summary>
    /// The taskbar slid in or away (every step of the slide arrives here): the strip follows it, see
    /// <see cref="FollowTheTaskbar"/>. Other windows' moves are of no interest here (the scans follow them).
    /// </summary>
    private void OnWindowMoved(nint hwnd)
    {
        if (hwnd == _taskbar) FollowTheTaskbar();
    }

    private void UpdateVisibility()
    {
        bool show = _config.ShowMode switch
        {
            ShowMode.Always => true,
            ShowMode.AutoHide => _peeking,
            _ => !_overlap || _peeking,
        };
        if (show != (_slideTarget < 0.5f)) Log.Info($"visibility -> {(show ? "shown" : "hidden")}");
        _slideTarget = show ? 0 : 1;
        if (show && !_window.Visible)
        {
            _slide = 1;
            Render();
            _window.Show();
        }
        UpdateEdgeStrip();
        _pump.RequestFrame();
    }

    /// <param name="holdMs">How long the dock stays out when the pointer does not come into it.</param>
    private void ArmPeekTimer(int holdMs = PeekHoldMs) => Win32.SetTimer(_window.Handle, (nint)TimerId.Peek, (uint)holdMs, 0);

    /// <summary>
    /// The dock comes out although a window covers it (or the mode is edge hiding): asked for from the tray, or because
    /// DayouDock was started again. It goes back after a while unless the pointer has come into it.
    /// </summary>
    private void ShowDockBriefly()
    {
        _peeking = true;
        UpdateVisibility();
        ArmPeekTimer(ShowHoldMs);
    }

    // ---------------------------------------------------------------- messages

    private nint? OnMessage(uint msg, nint wParam, nint lParam)
    {
        if (msg == WM_APP.Frame) { OnFrame(); return 0; }
        if (msg == WM_APP.ShowPicker) { ShowPicker((SheetMode)wParam); return 0; }
        if (msg == WM_APP.ShowFiles) { ShowFiles(); return 0; }
        // Development aid: the app sheet's search field says this; the sheet goes to this letter of its index.
        if (msg == WM_APP.PickerSearch) { Log.Info(_picker?.TypeSearch(_searchToType) ?? "there is no app sheet"); return 0; }
        if (msg == WM_APP.PickerLetter) { Log.Info(_picker?.JumpToLetter(_letterToJump) ?? "there is no app sheet"); return 0; }
        if (msg == WM_APP.LoadIcon) { LoadNextIcon(); return 0; }
        if (msg == WM_APP.SystemChange) { OnSystemChange(); return 0; }
        if (msg == WM_APP.Scan) { _running.Scan(); return 0; }
        if (msg == WM_APP.Tray) { OnTray(wParam, lParam); return 0; }
        if (msg == WM_APP.DesktopApply) { ApplyDesktop(); return 0; }
        // Development aid: the minute of the widgets on our desktop, now; wParam 1 paints even where a window covers them.
        if (msg == WM_APP.WidgetTick) { Log.Info($"widget tick: {_widgets.Tick(wParam != 0)}"); return 0; }
        if (msg == WM_APP.ZoneToggle) { Log.Info(_widgets.ToggleZone(_zoneToToggle)); return 0; }
        if (msg == WM_APP.CardHome) { Log.Info(BackToTheDefault(wParam == 0 ? "clock" : "calendar")); return 0; }
        if (msg == WM_APP.ListItems) { LogItems(); return 0; }
        // DayouDock was started a second time (from the Start menu, say): show the dock, as the tray menu does.
        if (msg == WM_APP.ShowDock) { RunCommand(Cmd.ShowDock, null); return 0; }
        if (_taskbarCreated != 0 && msg == _taskbarCreated) { _tray?.Readd("DayouDock"); ApplyTaskbarSetting(); return 0; }
        if (_shellHook != 0 && msg == _shellHook)
        {
            // Only the flashes matter here (HSHELL_WINDOWACTIVATED and the rest arrive on every switch); the window
            // that flashed is remembered until the taskbar parks again, see EndTheFlashing.
            if (wParam == (nint)Win32.HSHELL_FLASH) NoteFlash(lParam);
            return 0;
        }

        switch (msg)
        {
            case WM.MOUSEMOVE: OnMouseMove(LayeredWindow.MousePoint(lParam)); return 0;
            case WM.MOUSELEAVE: OnMouseLeave(); return 0;
            case WM.LBUTTONDOWN: OnButtonDown(LayeredWindow.MousePoint(lParam)); return 0;
            case WM.LBUTTONUP: OnButtonUp(LayeredWindow.MousePoint(lParam)); return 0;
            case WM.MBUTTONUP: { int i = HitTest(LayeredWindow.MousePoint(lParam)); if (i >= 0) Launch(_visible[i]); return 0; }
            case WM.RBUTTONUP: ShowItemMenu(LayeredWindow.MousePoint(lParam)); return 0;
            case WM.CAPTURECHANGED:
                _pressed = false;
                if (_dragging) EndDrag();
                return 0;
            case WM.CLOSE: Exit("the window was asked to close"); return 0;
            case WM.TIMER: OnTimer((int)wParam); return 0;

            // The system *sends* the messages below from other processes. COM calls are refused while a sent
            // message is being handled, so only note what changed and do the work from a posted message.
            case WM.COPYDATA:
                // dwData and lpData are the first and third pointers of COPYDATASTRUCT.
                if (Marshal.ReadIntPtr(lParam) == 1 && Marshal.ReadIntPtr(lParam, 2 * IntPtr.Size) != 0)
                {
                    _snapshotPrefix = Marshal.PtrToStringUni(Marshal.ReadIntPtr(lParam, 2 * IntPtr.Size)) ?? "";
                    QueueSystemChange(SystemChange.Snapshot);
                }
                else if (Marshal.ReadIntPtr(lParam) == 2 && Marshal.ReadIntPtr(lParam, 2 * IntPtr.Size) != 0)
                {
                    // Development aid: add a time zone to the world clock or take it out, as the menu does. From a posted
                    // message, as the snapshot: it asks the shell for the wallpaper, which a sent message must not do.
                    _zoneToToggle = Marshal.PtrToStringUni(Marshal.ReadIntPtr(lParam, 2 * IntPtr.Size)) ?? "";
                    Win32.PostMessageW(_window.Handle, WM_APP.ZoneToggle, 0, 0);
                }
                else if ((Marshal.ReadIntPtr(lParam) == 5 || Marshal.ReadIntPtr(lParam) == 6) && Marshal.ReadIntPtr(lParam, 2 * IntPtr.Size) != 0)
                {
                    // Development aid: what the app sheet's search field says ("ptype:sap"), or a letter of its index to go to ("pletter:Q").
                    if (Marshal.ReadIntPtr(lParam) == 5)
                    {
                        _searchToType = Marshal.PtrToStringUni(Marshal.ReadIntPtr(lParam, 2 * IntPtr.Size)) ?? "";
                        Win32.PostMessageW(_window.Handle, WM_APP.PickerSearch, 0, 0);
                    }
                    else
                    {
                        _letterToJump = Marshal.PtrToStringUni(Marshal.ReadIntPtr(lParam, 2 * IntPtr.Size)) ?? "";
                        Win32.PostMessageW(_window.Handle, WM_APP.PickerLetter, 0, 0);
                    }
                }
                return 1;
            case WM.SETTINGCHANGE: QueueSystemChange(SystemChange.Settings); return 0;
            case WM.DISPLAYCHANGE:
            case WM.DPICHANGED: QueueSystemChange(SystemChange.Display); return 0;
            case WM.POWERBROADCAST:
                if ((uint)wParam == PBT_APMRESUMEAUTOMATIC) QueueSystemChange(SystemChange.Power);   // the wallpaper often changes across a lock
                return 0;
            case WM.THEMECHANGED:
            case WM.DWMCOLORIZATIONCOLORCHANGED: QueueSystemChange(SystemChange.Theme); return 0;
        }
        return null;
    }

    [Flags]
    private enum SystemChange { None = 0, Theme = 1, Settings = 2, Display = 4, Power = 8, Snapshot = 16 }

    private SystemChange _pendingChanges;
    private string _snapshotPrefix = "";
    private string _zoneToToggle = "";   // the time zone a development aid asked to add or remove (see WM_COPYDATA)
    private string _searchToType = "";   // what a development aid asked the app sheet to look for (see WM_COPYDATA)
    private string _letterToJump = "";   // the letter of the app sheet's index it asked to go to

    private void QueueSystemChange(SystemChange change)
    {
        bool idle = _pendingChanges == SystemChange.None;
        _pendingChanges |= change;
        if (idle) Win32.PostMessageW(_window.Handle, WM_APP.SystemChange, 0, 0);
    }

    /// <summary>Coalesces system notifications: a display change redoes more than a settings change, which redoes more than a theme change.</summary>
    private void OnSystemChange()
    {
        SystemChange changes = _pendingChanges;
        _pendingChanges = SystemChange.None;
        if (_exitRequested) return;
        // These redo pictures the size of the screen (wallpaper, glass, icons): what that leaves behind is handed
        // back once it has settled.
        bool heavy = changes.HasFlag(SystemChange.Display) || changes.HasFlag(SystemChange.Settings)
            || changes.HasFlag(SystemChange.Theme) || changes.HasFlag(SystemChange.Power);
        try
        {
            if (changes.HasFlag(SystemChange.Display)) OnDisplayChange();
            else if (changes.HasFlag(SystemChange.Settings)) OnSettingChange();
            else if (changes.HasFlag(SystemChange.Theme)) RefreshTheme();
            if (changes.HasFlag(SystemChange.Power)) { ApplyDesktop(); RebuildGlass(force: true); _pump.RequestFrame(); }   // the wallpaper often changes across a lock
            if (changes.HasFlag(SystemChange.Snapshot) && _snapshotPrefix.Length > 0) SnapshotTo(_snapshotPrefix);
        }
        catch (Exception ex) { Log.Error(ex); }
        if (heavy) TrimSoon();
    }

    private void OnTray(nint wParam, nint lParam)
    {
        uint evt = (uint)(lParam & 0xFFFF);
        long w = wParam;
        int x = (short)(w & 0xFFFF), y = (short)((w >> 16) & 0xFFFF);
        switch (evt)
        {
            case WM.CONTEXTMENU:
            case WM.RBUTTONUP:
            case WM.RBUTTONDOWN: ShowTrayMenu(x, y); break;
            case Win32.NIN_SELECT:
            case Win32.NIN_KEYSELECT:
            case WM.LBUTTONUP:
                ShowDockBriefly();
                break;
        }
    }

    private void OnTimer(int id)
    {
        nint hwnd = _window.Handle;
        if (id == (int)TimerId.Rescan)
        {
            Win32.KillTimer(hwnd, id);
            _rescanScheduled = false;
            _running.Scan();
        }
        else if (id == (int)TimerId.Peek)
        {
            Win32.KillTimer(hwnd, id);
            // The pointer has not come into the dock: it goes back in — unless it rests on the edge strip, which keeps it out (the strip says so when the pointer leaves it).
            if (!_mouseInside && !PointerOnTheEdge()) { _peeking = false; UpdateVisibility(); }
        }
        else if (id == (int)TimerId.Trim)
        {
            Win32.KillTimer(hwnd, id);
            Trim();
            if (_welcomePending)
            {
                _welcomePending = false;
                _tray?.ShowBalloon("DayouDock 已启动", "右键点击程序坞或托盘图标，可以添加应用、调整位置和显示方式。把图标拖出程序坞即可移除。");
                _config.FirstRunDone = true;
                _config.Save();
            }
        }
        else if (id == (int)TimerId.TrimCheck)
        {
            Win32.KillTimer(hwnd, id);
            // The windows have been quiet for a while. What the activity left behind is given back, but only when there
            // is a notable amount of it: a collection is work, and most bursts leave nothing worth it.
            if (PrivateBytes() - _trimmedPrivate >= TrimGrowthBytes) Trim();
        }
        else if (id == (int)TimerId.Tooltip)
        {
            // The pointer has rested on an icon long enough for its label (see ArmTooltipTimer); it may have left meanwhile.
            Win32.KillTimer(hwnd, id);
            if (_mouseInside && !_dragging && _hoverIndex >= 0) _pump.RequestFrame();
        }
        else if (id == (int)TimerId.Refit)
        {
            // The icons settled at a size other than the one their pictures were made for (see FitToScreen).
            Win32.KillTimer(hwnd, id);
            if (!_exitRequested) RefitSprites();
        }
        else if (id == (int)TimerId.Answer)
        {
            Win32.KillTimer(hwnd, id);
            TieWhatAnswered(final: true);
        }
        else if (id == (int)TimerId.Flash)
        {
            // The taskbar has been out since a button flashed: its grace period is over (see EndTheFlashing), or the
            // moment for which the windows were hidden has passed, or it is time to try again because it stayed out.
            Win32.KillTimer(hwnd, id);
            if (_hiddenToPark.Count > 0)
            {
                ShowWhatWasHidden();
                if (_taskbarOut == true && _parkTriesInARow < MaxParkTriesInARow)
                {
                    _parkRetry = true;
                    Win32.SetTimer(hwnd, id, FlashRetryMs, 0);
                }
            }
            else if (_parkRetry)
            {
                _parkRetry = false;
                if (_taskbarOut == true) { _flashEnded = false; EndTheFlashing(); }
            }
            else EndTheFlashing();
        }
        else if (id >= (int)TimerId.LaunchBase)
        {
            Win32.KillTimer(hwnd, id);
            // The timer is tied to the icon, not to its place: the list is rebuilt while the launch is pending, and
            // the place then holds another icon, which bounced instead (2026-12-23).
            if (_launchTimers.Remove(id, out DockItem? item))
            {
                if (item.LaunchPending && !item.HasWindows) StartBounce(item, 3);   // macOS: keeps bouncing when no window appears
                item.LaunchPending = false;
            }
        }
    }

    private readonly Dictionary<int, DockItem> _launchTimers = new();   // launch-pending timers by timer id, see Launch
    private int _nextLaunchTimer = (int)TimerId.LaunchBase;

    /// <summary>
    /// Hands memory back: a full collection, which also gives freed segments to Windows, then the empty pages of the
    /// working set. What is left is the program's own floor; it is remembered, so that later growth can be told from it.
    /// </summary>
    private void Trim()
    {
        // Aggressive also compacts the large-object heap.
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        Win32.SetProcessWorkingSetSize(Win32.GetCurrentProcess(), -1, -1);
        _trimmedPrivate = PrivateBytes();
        Log.Info($"trimmed: live {GC.GetTotalMemory(false) / 1048576.0:F1} MB, GC heap {GC.GetGCMemoryInfo().HeapSizeBytes / 1048576.0:F1} MB, private {_trimmedPrivate / 1048576.0:F1} MB, working set {Environment.WorkingSet / 1048576.0:F1} MB");
    }

    /// <summary>What this process has committed, in bytes: the "commit size" of Task Manager.</summary>
    private static long PrivateBytes()
    {
        Win32.GetProcessMemoryInfo(Win32.GetCurrentProcess(), out PROCESS_MEMORY_COUNTERS memory, (uint)Marshal.SizeOf<PROCESS_MEMORY_COUNTERS>());
        return memory.PagefileUsage;
    }

    private void OnSettingChange()
    {
        RefreshTheme();
        ReadScreenMetrics();
        RefreshLayout();
        ApplyDesktop();   // the wallpaper Windows shows may have changed
        RebuildGlass();
        _pump.RequestFrame();
    }

    /// <summary>Our own desktop, and with it the cards lying on it, brought in line with the configuration.</summary>
    private void ApplyDesktop()
    {
        _desktop.Apply();
        _widgets.Apply();
    }

    private void RefreshTheme()
    {
        GlassStyle style = CurrentStyle();
        if (style == _style) return;
        _style = style;
        RebuildGlass(force: true);
        _pump.RequestFrame();
    }

    private void OnDisplayChange()
    {
        ReadScreenMetrics();
        RebuildMetrics();
        foreach (DockItem item in _pinned) RebuildSprites(item);
        foreach (DockItem item in _runningItems.Values) RebuildSprites(item);
        if (_moreEntry is { } more) RebuildSprites(more);
        _fontLatin?.Dispose(); _fontCjk?.Dispose(); _fontBadge?.Dispose(); _fontLatin = null; _fontCjk = null; _fontBadge = null;
        RefreshLayout();
        ApplyDesktop();   // the monitors moved, or there are more of them now
        _pump.RequestFrame();
    }

    // ---------------------------------------------------------------- interaction

    private float Along(Point p) => _m.Vertical ? p.Y : p.X;

    private void OnMouseMove(Point p)
    {
        float along = Along(p);
        _cursorAlong = along;
        if (!_mouseInside)
        {
            _mouseInside = true;
            Win32.KillTimer(_window.Handle, (nint)TimerId.Peek);
        }
        if (_pressed && !_dragging && MathF.Abs(p.X - _pressPoint.X) + MathF.Abs(p.Y - _pressPoint.Y) >= DragThreshold * _m.Dpi) BeginDrag();

        if (_dragging) { DragTo(along, p); return; }

        int index = HitTest(p);
        if (index != _hoverIndex)
        {
            _hoverIndex = index;
            _hoverSince = _clock.Elapsed.TotalSeconds;
            Log.Info($"hover -> {(index >= 0 ? _visible[index].Info.Name : "none")}");
        }
        UpdateMagnification();
    }

    private void OnMouseLeave()
    {
        _mouseInside = false;
        _hoverIndex = -1;
        _cursorAlong = float.NaN;
        if (!_dragging) UpdateMagnification();
        ArmPeekTimer();
        _pump.RequestFrame();
    }

    private void OnButtonDown(Point p)
    {
        _picker?.Close();   // touching the dock means the "add apps" sheet has done its job
        _pressed = true;
        _pressPoint = p;
        _pressIndex = HitTest(p);
        Win32.SetCapture(_window.Handle);
    }

    private void OnButtonUp(Point p)
    {
        if (!_pressed) return;
        _pressed = false;
        Win32.ReleaseCapture();
        if (_dragging) { EndDrag(); return; }
        int index = HitTest(p);
        if (index >= 0 && index == _pressIndex)
        {
            DockItem item = _visible[index];
            Log.Info($"click on '{item.Info.Name}'");
            bool shift = (Win32.GetKeyState(VK_SHIFT) & 0x8000) != 0;
            if (shift) Launch(item); else ActivateOrLaunch(item);
        }
        else Log.Info($"click at {p.X},{p.Y} came to nothing: pressed on {Name(_pressIndex)}, released on {Name(index)}, window {_window.Bounds}");
        _pressIndex = -1;
    }

    private string Name(int index) => index < 0 || index >= _visible.Count ? "no icon" : $"'{_visible[index].Info.Name}'";

    private void BeginDrag()
    {
        _dragging = true;
        _dragRemove = false;
        _dropOnMore = false;
        _dragIndex = _pressIndex;
        _dragItem = _dragIndex >= 0 && _dragIndex < _visible.Count ? _visible[_dragIndex] : null;
        // The entries to the sheets stay where they are: there is nothing to drag, and the "more apps" one is what
        // others are dropped on.
        if (_dragItem is null || _dragItem == _moreEntry || _dragItem == _overflowEntry) { _dragging = false; _dragItem = null; return; }
        Log.Info($"drag start '{_dragItem.Info.Name}'");
        _hoverIndex = -1;
        UpdateMagnification();
    }

    /// <summary>The icon under the pointer during a drag: the index is into <see cref="_visible"/>, which a scan may rebuild (see RefreshLayout); the item is the same throughout.</summary>
    private DockItem? _dragItem;
    private float _dragAlong;   // where along the plate the pointer last held the dragged icon

    private void DragTo(float along, Point p)
    {
        DockItem item = _dragItem ?? _visible[_dragIndex];
        _dragAlong = along;
        float half = _m.IconBase / 2f;
        item.Center = item.CenterTarget = Math.Clamp(along, _g.MainStart + half, _g.MainStart + _g.PlateLength - 2 * _m.PlateSidePad - half);
        item.Scale = item.ScaleTarget = 1f;

        // Kept icons never cross into the running section, nor past the fixed "more apps" icon.
        int last = _pinned.Count - 1;
        bool moved = false;
        while (_dragIndex > 0 && item.Center < _visible[_dragIndex - 1].RestCenter)
        {
            (_visible[_dragIndex - 1], _visible[_dragIndex]) = (_visible[_dragIndex], _visible[_dragIndex - 1]);
            _dragIndex--;
            moved = true;
        }
        while (_dragIndex < last && item.Center > _visible[_dragIndex + 1].RestCenter)
        {
            (_visible[_dragIndex + 1], _visible[_dragIndex]) = (_visible[_dragIndex], _visible[_dragIndex + 1]);
            _dragIndex++;
            moved = true;
        }
        if (moved) AssignRestCenters();
        UpdateMagnification();

        // Distance outside the plate in the cross direction: pulling away far enough unpins on release.
        RectangleF plate = _g.Plate;
        float away = _config.Edge switch
        {
            DockEdge.Left => p.X > plate.Right ? p.X - plate.Right : p.X < plate.Left ? plate.Left - p.X : 0,
            DockEdge.Right => p.X < plate.Left ? plate.Left - p.X : p.X > plate.Right ? p.X - plate.Right : 0,
            _ => p.Y > plate.Bottom ? p.Y - plate.Bottom : p.Y < plate.Top - _m.TooltipRoom ? plate.Top - _m.TooltipRoom - p.Y : 0,
        };
        _dragRemove = away > _m.IconBase * 0.8f;

        // Held over the "more apps" icon: releasing there keeps the app in the sheet instead of on the dock.
        bool onMore = away == 0 && _moreEntry is { } entry && ItemRect(entry, _clock.Elapsed.TotalSeconds).Contains(new PointF(p.X, p.Y));
        if (onMore != _dropOnMore) Log.Info($"drag over the more-apps icon -> {onMore}");
        _dropOnMore = onMore;
        if (_moreEntry is { } target) target.Scale = target.ScaleTarget = onMore ? 1.18f : 1f;
        _pump.RequestFrame();
    }

    private void EndDrag()
    {
        _dragging = false;
        Win32.ReleaseCapture();
        DockItem? item = _dragItem;
        _dragItem = null;
        if (item is null) return;
        bool toMore = _dropOnMore;
        _dropOnMore = false;
        if (_moreEntry is { } entry) entry.Scale = entry.ScaleTarget = 1f;
        Log.Info($"drag end '{item.Info.Name}', removed={_dragRemove}, to-more={toMore}");
        if (_dragRemove) { Unpin(item); return; }
        if (toMore && item.Pinned is { } kept) { Move(kept, AppGroup.More); return; }
        SavePinnedOrder();
        AssignRestCenters();
        UpdateMagnification();
    }

    /// <summary>Brings the app's newest window to the front, or starts the app when it has none.</summary>
    private void ActivateOrLaunch(DockItem item)
    {
        if (item == _moreEntry) { ShowPicker(SheetMode.More); return; }
        if (item == _overflowEntry) { ShowPicker(SheetMode.Running); return; }
        if (DockSheets.IsSheet(item.Info.Target)) { ShowFiles(); return; }
        if (!item.HasWindows)
        {
            // An app closed to its tray keeps its main window hidden, and starting the program again would open a
            // second copy of it (WeChat offers a new login). The hidden window is shown instead, as its tray icon does.
            if (_running.HiddenMainWindow(item.Key) is { } hidden)
            {
                Log.Info($"'{item.Info.Name}' shows no window but keeps one hidden; showing {hidden.Hwnd} (\"{hidden.Title}\") instead of starting again");
                BringToFront(hidden);
                StartBounce(item, 1);
                return;
            }
            Launch(item);
            return;
        }
        if (NewestWindow(item) is not { } target) return;
        BringToFront(target);
        StartBounce(item, 1);
    }

    /// <summary>
    /// Shows the window and hands it the focus. A click on the dock gives this process the last input, so Windows
    /// usually allows the switch at once. When it does not, the window is restored all the same but stays behind the
    /// one in front, which is what the user sees as "nothing happened"; in that case the two threads share their
    /// input state for a moment and the switch is made through that, the way the own desktop takes the free focus.
    /// The window keeps its place in the Z order otherwise. What happened is written to the log, because the outcome
    /// depends on the other app and is otherwise invisible.
    /// </summary>
    private static void BringToFront(AppWindow target)
    {
        nint hwnd = target.Hwnd;
        bool hidden = !Win32.IsWindowVisible(hwnd);
        if (!target.Minimized && !hidden && Win32.GetForegroundWindow() == hwnd) return;
        bool restored = false;
        if (target.Minimized)
        {
            Win32.ShowWindow(hwnd, Win32.SW_RESTORE);
            restored = !Win32.IsIconic(hwnd);
        }
        // A hidden window is shown first: Windows hands the focus to no hidden window.
        if (hidden) Win32.ShowWindow(hwnd, Win32.SW_SHOW);
        bool granted = Win32.SetForegroundWindow(hwnd);
        bool inFront = Win32.GetForegroundWindow() == hwnd;
        bool attached = false;
        if (!inFront)
        {
            uint ours = Win32.GetCurrentThreadId();
            uint theirs = Win32.GetWindowThreadProcessId(hwnd, out _);
            attached = theirs != 0 && theirs != ours && Win32.AttachThreadInput(ours, theirs, true);
            try
            {
                if (!Win32.IsWindowVisible(hwnd)) Win32.ShowWindow(hwnd, Win32.SW_SHOW);
                Win32.BringWindowToTop(hwnd);
                granted |= Win32.SetForegroundWindow(hwnd);
                inFront = Win32.GetForegroundWindow() == hwnd;
                if (!inFront)
                {
                    Win32.SetActiveWindow(hwnd);   // the other way round, through the shared input state
                    inFront = Win32.GetForegroundWindow() == hwnd;
                }
            }
            finally { if (attached) Win32.AttachThreadInput(ours, theirs, false); }
        }
        Log.Info($"switch to window {hwnd} of '{target.Key}' (\"{target.Title}\"): was minimized {target.Minimized}, was hidden {hidden}, restored {restored}, request granted {granted}, in front {inFront}, input shared {attached}");
    }

    /// <summary>
    /// The window of the app that was in front last: the one a click switches to. Among windows of about the same
    /// size that is the whole story. An app with a small side window (Teams keeps a tiny "meeting compact view"
    /// around long after the meeting) would otherwise trap the click: once that window has been in front it stays
    /// the newest, and every click brings the little window up instead of the app. So windows far smaller than the
    /// app's biggest one wait behind the big ones; among the big ones the one in front last wins, and when none has
    /// been (after a restart of the dock) the biggest does.
    /// </summary>
    private static AppWindow? NewestWindow(DockItem item) => WindowsNewestFirst(item).FirstOrDefault();

    /// <summary>The window's size for when it is neither minimized nor maximized; 0 when Windows has no placement for it.</summary>
    private static long RestoredArea(nint hwnd)
    {
        var placement = new Win32.WINDOWPLACEMENT { Length = Marshal.SizeOf<Win32.WINDOWPLACEMENT>() };
        if (!Win32.GetWindowPlacement(hwnd, ref placement)) return 0;
        RECT bounds = placement.NormalPosition;
        return (long)Math.Max(0, bounds.Width) * Math.Max(0, bounds.Height);
    }

    /// <summary>The app's windows as a click and the menu see them: the big ones before the small side windows, then the one in front last, then the biggest.</summary>
    private static List<AppWindow> WindowsNewestFirst(DockItem item)
    {
        var windows = new List<AppWindow>(item.Windows);
        long largest = 0;
        foreach (AppWindow window in windows) largest = Math.Max(largest, RestoredArea(window.Hwnd));
        long side = largest / 4;   // below a quarter of the app's biggest window, a window is a side window
        int Side(AppWindow window) => RestoredArea(window.Hwnd) >= side ? 0 : 1;
        windows.Sort((a, b) =>
        {
            int order = Side(a).CompareTo(Side(b));
            if (order != 0) return order;
            order = b.LastActive.CompareTo(a.LastActive);
            return order != 0 ? order : RestoredArea(b.Hwnd).CompareTo(RestoredArea(a.Hwnd));
        });
        return windows;
    }

    /// <summary>A window title for a menu line: the first part before a long tail, so that the menu stays on the screen.</summary>
    private static string MenuTitle(string title)
    {
        const int most = 64;
        string line = title.Replace('\t', ' ').Trim();
        return line.Length <= most ? line : line[..(most - 1)] + "…";
    }

    /// <summary>Starts the app, with the dock's bounce. The "more apps" icon has nothing to start: it opens its sheet.</summary>
    private void Launch(DockItem item)
    {
        if (item == _moreEntry) { ShowPicker(SheetMode.More); return; }
        if (item == _overflowEntry) { ShowPicker(SheetMode.Running); return; }
        nint frontBefore = _running.ForegroundWindow;
        bool ok = LaunchInfo(item.Info, out uint processId);
        Log.Info($"launch of '{item.Info.Name}' ({item.Info.Target}): ok={ok}, process {processId}");
        StartBounce(item, ok ? 1 : 3);
        if (ok && !item.HasWindows)
        {
            item.LaunchPending = true;
            // What was started is remembered for a moment: windows that come up from a launcher's child are recognised by it.
            item.LaunchedProcessId = processId;
            item.LaunchedAt = _clock.Elapsed.TotalSeconds;
            int timerId = _nextLaunchTimer++;
            _launchTimers[timerId] = item;
            Win32.SetTimer(_window.Handle, (nint)timerId, LaunchTimeoutMs, 0);
            // An app that is already running elsewhere only came forward; which window answered is seen in a moment.
            _answerFrom = frontBefore;
            _answerItem = item;
            Win32.SetTimer(_window.Handle, (nint)(int)TimerId.Answer, AnswerWaitMs, 0);
        }
    }

    /// <summary>
    /// After a click on a pinned icon that had no windows: when the window in front now is one that stood on its own
    /// among the running apps, it is the app the user meant, started elsewhere (Qoder's launcher hands over to the
    /// instance that was already running; Copilot's tile shows the window that was there). Its windows are the pinned
    /// item's from now on. Checked every time a window comes forward, and once more when the time is up (<paramref
    /// name="final"/>): an Electron app takes a few seconds to hand a second launch to the instance that is running.
    /// A window the dock's own launch brought up is tied by its process already, and one that belongs to another
    /// pinned item is left alone.
    /// </summary>
    private void TieWhatAnswered(bool final)
    {
        DockItem? item = _answerItem;
        if (item is null) return;
        bool answered = false;
        if (!final && item.Pinned is { } target && !item.HasWindows)
        {
            nint front = _running.ForegroundWindow;
            if (front != _answerFrom && _running.TryGet(front, out AppWindow? window) && window.Key != item.Key
                && !_pinned.Any(pinned => string.Equals(pinned.Key, window.Key, StringComparison.OrdinalIgnoreCase) || pinned.Windows.Contains(window)))
            {
                Learn(target, window.Key);
                SyncWindows();
                answered = true;
            }
        }
        // The question is closed once answered, when the time is up, or when a window of its own came up (tied by its process already).
        if (answered || final || item.HasWindows || item.Pinned is null)
        {
            Win32.KillTimer(_window.Handle, (nint)(int)TimerId.Answer);
            _answerItem = null;
        }
    }

    /// <summary>Hands a target to the shell, exactly as a click on its icon does. True when the shell accepted it.</summary>
    private static bool LaunchInfo(ItemInfo info) => LaunchInfo(info, out _);

    /// <summary>As above, and gives the id of the process that was started (0 when the shell named another program to do it).</summary>
    private static bool LaunchInfo(ItemInfo info, out uint processId)
    {
        processId = 0;
        var sei = new SHELLEXECUTEINFO
        {
            cbSize = Marshal.SizeOf<SHELLEXECUTEINFO>(),
            fMask = Win32.SEE_MASK_NOASYNC | Win32.SEE_MASK_NOCLOSEPROCESS,
            hwnd = 0,
            lpVerb = null,
            lpFile = info.Target,
            lpParameters = info.Arguments.Length > 0 ? info.Arguments : null,
            lpDirectory = info.WorkingDirectory.Length > 0 ? info.WorkingDirectory : null,
            nShow = Win32.SW_SHOWNORMAL,
        };
        bool ok = Win32.ShellExecuteExW(ref sei);
        if (!ok) Log.Warn($"launch failed for '{info.Name}' ({info.Target}): error {Marshal.GetLastWin32Error()}");
        if (sei.hProcess != 0)
        {
            processId = Win32.GetProcessId(sei.hProcess);
            Win32.CloseHandle(sei.hProcess);
        }
        return ok;
    }

    private void StartBounce(DockItem item, int count)
    {
        item.BounceStart = _clock.Elapsed.TotalSeconds;
        item.BounceCount = count;
        _pump.RequestFrame();
    }

    private int HitTest(Point p)
    {
        var point = new PointF(p.X, p.Y);
        double now = _clock.Elapsed.TotalSeconds;
        for (int i = _visible.Count - 1; i >= 0; i--)
            if (ItemRect(_visible[i], now).Contains(point)) return i;
        return -1;
    }

    /// <summary>Sets every icon's target scale from the cursor position, and the centres they are pushed to.</summary>
    private void UpdateMagnification()
    {
        float magn = (float)_config.Magnification;
        bool active = _mouseInside && !_dragging && magn > 1.01f && !float.IsNaN(_cursorAlong);
        float slot = _m.IconBase + _m.Gap;
        int n = _visible.Count;

        float suffix = 0;
        Span<float> growth = n <= 64 ? stackalloc float[n] : new float[n];
        for (int i = 0; i < n; i++)
        {
            DockItem item = _visible[i];
            float target = 1f;
            if (active)
            {
                float d = MathF.Abs(_cursorAlong - item.RestCenter) / slot;
                if (d < Influence)
                {
                    float k = MathF.Cos(MathF.PI * d / (2 * Influence));
                    target = 1 + (magn - 1) * k * k;
                }
            }
            item.ScaleTarget = target;
            growth[i] = (target - 1) * _m.IconBase;
            suffix += growth[i];
        }

        // Each icon grows around its own centre; neighbours are pushed away by half of that growth.
        float prefix = 0;
        for (int i = 0; i < n; i++)
        {
            DockItem item = _visible[i];
            item.CenterTarget = item.RestCenter - prefix / 2 + (suffix - growth[i]) / 2;
            prefix += growth[i];
        }
        _pump.RequestFrame();
    }

    // ---------------------------------------------------------------- animation & drawing

    private void OnFrame()
    {
        double now = _clock.Elapsed.TotalSeconds;
        float dt = (float)Math.Clamp(now - _lastFrame, 0.001, 0.1);
        _lastFrame = now;
        bool more = Step(dt, now);
        Render();
        _pump.FrameHandled(more);
        ArmTooltipTimer(now);
    }

    /// <summary>
    /// The label of the icon under the pointer appears after a short rest. Moving the pointer brings the frames for it,
    /// but a pointer that comes to a dead stop brings no more messages once the magnification has settled: a one-shot
    /// timer, for what is left of the rest, then asks for the frames the label needs. Nothing is armed while nothing is hovered.
    /// </summary>
    private void ArmTooltipTimer(double now)
    {
        if (!_mouseInside || _dragging || _hoverIndex < 0 || _tooltipAlpha >= 1f || _slide >= 0.5f) return;
        double left = TooltipDelay - (now - _hoverSince);
        if (left <= 0) { _pump.RequestFrame(); return; }
        Win32.SetTimer(_window.Handle, (nint)TimerId.Tooltip, (uint)Math.Ceiling(left * 1000) + 1, 0);
    }

    /// <summary>Advances all animations by <paramref name="dt"/>; returns true while anything is still moving.</summary>
    private bool Step(float dt, double now)
    {
        bool active = false;
        float kScale = 1 - MathF.Exp(-dt / ScaleTau), kMove = 1 - MathF.Exp(-dt / MoveTau);
        float kSlide = 1 - MathF.Exp(-dt / SlideTau), kTip = 1 - MathF.Exp(-dt / TooltipTau);

        foreach (DockItem item in _visible)
        {
            float scale = item.Scale, center = item.Center;
            active |= Approach(ref scale, item.ScaleTarget, kScale, 0.002f);
            if (!_dragging || item != _dragItem) active |= Approach(ref center, item.CenterTarget, kMove, 0.25f);
            item.Scale = scale;
            item.Center = center;
            if (item.BounceStart >= 0)
            {
                double t = (now - item.BounceStart) / BounceSeconds;
                if (t >= item.BounceCount) item.BounceStart = -1; else active = true;
            }
        }

        bool tooltipOn = _hoverIndex >= 0 && _mouseInside && !_dragging && now - _hoverSince >= TooltipDelay && _slide < 0.5f;
        active |= Approach(ref _tooltipAlpha, tooltipOn ? 1f : 0f, kTip, 0.02f);

        active |= Approach(ref _slide, _slideTarget, kSlide, 0.004f);
        return active;
    }

    private static bool Approach(ref float value, float target, float k, float epsilon)
    {
        if (MathF.Abs(target - value) <= epsilon) { value = target; return false; }
        value += (target - value) * k;
        return true;
    }

    private RectangleF ItemRect(DockItem item, double now)
    {
        float s = _m.IconBase * item.Scale;
        float b = item.BounceOffset(now, BounceSeconds, BounceAmplitude * _m.IconBase);
        return _config.Edge switch
        {
            DockEdge.Left => new RectangleF(_g.Baseline + b, item.Center - s / 2, s, s),
            DockEdge.Right => new RectangleF(_g.Baseline - s - b, item.Center - s / 2, s, s),
            _ => new RectangleF(item.Center - s / 2, _g.Baseline - s - b, s, s),
        };
    }

    private void Render()
    {
        if (_exitRequested) return;
        if (_slide >= 1f && _slideTarget >= 1f)
        {
            if (_window.Visible) _window.Hide();
            return;
        }
        if (_glass is null) return;
        _frames++;

        double now = _clock.Elapsed.TotalSeconds;
        float travel = _m.PlateHeight + _m.ShadowMargin;
        float dx = 0, dy = 0;
        switch (_config.Edge)
        {
            case DockEdge.Left: dx = _slide * travel; break;
            case DockEdge.Right: dx = -_slide * travel; break;
            default: dy = _slide * travel; break;
        }

        using var g = _window.BeginDraw(InterpolationMode.Bilinear);        if (dx != 0 || dy != 0) g.TranslateTransform(dx, dy);
        g.DrawImageUnscaled(_glass, 0, 0);

        if (!float.IsNaN(_g.SeparatorAt)) DrawSeparator(g);

        DockItem? dragging = _dragging ? _dragItem : null;
        foreach (DockItem item in _visible)
        {
            RectangleF rect = ItemRect(item, now);
            if (rect.Width < 1) continue;
            Bitmap sprite = item.Sprites.Get((int)MathF.Round(rect.Width), out int spriteSize);
            var source = new RectangleF(0, 0, spriteSize, spriteSize);
            if (item == dragging && _dragRemove) Imaging.DrawSubpixel(g, sprite, rect, source, _iaFaded);
            else Imaging.DrawSubpixel(g, sprite, rect, source, _ia);
        }

        DrawRunningDots(g);
        if (_folded.Count > 0 && _overflowEntry is { } overflow) DrawOverflowCount(g, ItemRect(overflow, now));
        if (_tooltipAlpha > 0.01f && _hoverIndex >= 0 && _hoverIndex < _visible.Count) DrawTooltip(g, _visible[_hoverIndex]);

        byte alpha = (byte)Math.Clamp(MathF.Round(255 * (1 - _slide * _slide)), 0, 255);
        _window.Present(alpha);
    }

    private void DrawSeparator(Graphics g)
    {
        RectangleF plate = _g.Plate;
        float inset = plate.Height * 0.27f;
        Color color = _style.Dark ? Color.FromArgb(70, 255, 255, 255) : Color.FromArgb(56, 0, 0, 0);
        using var brush = new SolidBrush(color);
        if (_m.Vertical) g.FillRectangle(brush, plate.X + inset, _g.SeparatorAt - 0.5f, plate.Width - 2 * inset, 1);
        else g.FillRectangle(brush, _g.SeparatorAt - 0.5f, plate.Y + inset, 1, plate.Height - 2 * inset);
    }

    private void DrawRunningDots(Graphics g)
    {
        float size = _m.DotSize, pad = _m.PlatePad / 2f;
        foreach (DockItem item in _visible)
        {
            if (!item.HasWindows) continue;
            bool allMinimized = item.Windows.All(w => w.Minimized);
            float alpha = allMinimized ? 0.45f : 1f;
            Color color = _style.Dark ? Color.FromArgb((int)(200 * alpha), 255, 255, 255) : Color.FromArgb((int)(160 * alpha), 20, 24, 32);
            using var brush = new SolidBrush(color);
            float along = item.Center;
            RectangleF dot = _config.Edge switch
            {
                DockEdge.Left => new RectangleF(_g.Baseline - pad - size / 2, along - size / 2, size, size),
                DockEdge.Right => new RectangleF(_g.Baseline + pad - size / 2, along - size / 2, size, size),
                _ => new RectangleF(along - size / 2, _g.Baseline + pad - size / 2, size, size),
            };
            g.FillEllipse(brush, dot);
        }
    }

    /// <summary>
    /// How many apps wait behind the overflow entry: a small blue disc with the number, at the corner of its icon
    /// away from the screen edge. It does not take part in the magnification; it only follows its icon.
    /// </summary>
    private void DrawOverflowCount(Graphics g, RectangleF icon)
    {
        float size = Math.Min(_m.IconBase * 0.52f, DockMetrics.Px(_m.Dpi, 20));
        float r = size / 2;
        float cx = _config.Edge == DockEdge.Right ? icon.Left + r * 0.6f : icon.Right - r * 0.6f;
        var disc = new RectangleF(cx - r, icon.Top - r * 0.2f, size, size);
        using var fill = new SolidBrush(Color.FromArgb(236, 0, 120, 215));
        g.FillEllipse(fill, disc);
        using var ring = new Pen(Color.FromArgb(200, Color.White), Math.Max(1f, _m.Dpi)) { Alignment = PenAlignment.Inset };
        g.DrawEllipse(ring, disc);
        string count = _folded.Count > 99 ? "99+" : _folded.Count.ToString();
        // Digits sit a little low in their line box: the box is moved up by a fraction of the disc.
        var box = new RectangleF(disc.X, disc.Y - size * 0.05f, disc.Width, disc.Height);
        using var text = new SolidBrush(Color.White);
        g.DrawString(count, BadgeFont(size), text, box, _centered);
    }

    private Font? _fontBadge;
    private float _fontBadgePx;

    /// <summary>The bold digits of the overflow count, at the size of their disc.</summary>
    private Font BadgeFont(float discPx)
    {
        if (_fontBadge is null || _fontBadgePx != discPx)
        {
            _fontBadge?.Dispose();
            _fontBadgePx = discPx;
            // In pixels at the disc's size (see CreateFont for why not points).
            _fontBadge = new Font("Segoe UI", discPx * 0.74f, FontStyle.Bold, GraphicsUnit.Pixel);
        }
        return _fontBadge;
    }

    private Font FontFor(string text)
    {
        bool cjk = text.Any(c => c >= 0x2E80);
        string family = cjk ? "Microsoft YaHei UI" : (_hasVariableFont ? "Segoe UI Variable Text" : "Segoe UI");
        if (cjk && _fontCjk is { } cjkFont) return cjkFont;
        if (!cjk && _fontLatin is { } latinFont) return latinFont;
        // In pixels at the monitor's DPI (see CreateFont for why not points).
        var font = new Font(family, 12f * _m.Dpi, FontStyle.Regular, GraphicsUnit.Pixel);
        if (cjk) _fontCjk = font; else _fontLatin = font;
        return font;
    }

    private void DrawTooltip(Graphics g, DockItem item)
    {
        string text = item == _overflowEntry && _folded.Count > 0 ? $"另外 {_folded.Count} 个运行中的应用" : item.Info.Name;
        if (text.Length > 48) text = text[..45] + "…";
        Font font = FontFor(text);
        SizeF measured = g.MeasureString(text, font, new PointF(0, 0), _centered);
        float padX = 11 * _m.Dpi;
        float w = Math.Min(measured.Width + 2 * padX, _window.Width - 4);
        float h = _m.TooltipHeight;

        float start = MathF.Min(item.RestCenter, item.Center) - w / 2;
        float end = MathF.Max(item.RestCenter, item.Center) + w / 2;
        float along = (start + end) / 2;
        float mainSize = _m.Vertical ? _window.Height : _window.Width;
        along = Math.Clamp(along, w / 2 + 2, mainSize - w / 2 - 2);

        float reach = Math.Max(0, _m.IconMax - _m.IconBase - _m.PlatePad) + _m.TooltipGap;   // just above a fully magnified icon
        RectangleF plate = _g.Plate;
        RectangleF rect = _config.Edge switch
        {
            DockEdge.Left => new RectangleF(plate.Right + reach, along - h / 2, w, h),
            DockEdge.Right => new RectangleF(plate.Left - reach - w, along - h / 2, w, h),
            _ => new RectangleF(along - w / 2, plate.Top - reach - h, w, h),
        };

        int a = (int)MathF.Round(_tooltipAlpha * 255);
        using var shape = Imaging.RoundedRect(rect, h / 2);
        using var background = new SolidBrush(Color.FromArgb((int)(a * 0.78), 22, 24, 28));
        g.FillPath(background, shape);
        using var foreground = new SolidBrush(Color.FromArgb(a, 255, 255, 255));
        g.DrawString(text, font, foreground, rect, _centered);
    }

    private static ImageAttributes FadedAttributes(float alpha)
    {
        var ia = new ImageAttributes();
        ia.SetColorMatrix(new ColorMatrix { Matrix33 = alpha });
        ia.SetWrapMode(WrapMode.TileFlipXY);
        return ia;
    }

    // ---------------------------------------------------------------- items & commands

    private void SavePinnedOrder()
    {
        // Only the icons on the dock can be dragged. The apps kept in the sheet keep the order they were added in.
        var order = _visible.Where(i => i.Pinned is { Group: AppGroup.Dock }).Select(i => i.Pinned!).ToList();
        order.AddRange(_config.Pinned.Where(p => p.Group == AppGroup.More));
        if (order.SequenceEqual(_config.Pinned)) return;
        _config.Pinned = order;
        _pinned.Clear();
        _pinned.AddRange(_visible.Where(i => i.Pinned is not null));
        _config.Save();
    }

    /// <summary>Keeps a running app on the dock. An app that is kept in the sheet comes from there, instead of being kept twice.</summary>
    private void Pin(DockItem item)
    {
        if (item.Pinned is { } entry) { Move(entry, AppGroup.Dock); return; }   // reached through the sheet's own menu
        if (_more.FirstOrDefault(i => string.Equals(i.Info.Key, item.Key, StringComparison.OrdinalIgnoreCase))?.Pinned is { } moved)
        {
            Move(moved, AppGroup.Dock);
            return;
        }
        var pinned = new PinnedItem { Target = item.Info.Target, Name = item.Info.Name, Group = AppGroup.Dock };
        item.Pinned = pinned;
        _config.Pinned.Add(pinned);
        _pinned.Add(item);
        _runningItems.Remove(item.Key);
        _config.Save();
        SyncWindows();
        RefreshLayout();
        _pump.RequestFrame();
    }

    /// <summary>Stops keeping an app. It stays among the running apps while it runs.</summary>
    private void Unpin(DockItem item)
    {
        if (item == _moreEntry || item == _overflowEntry) return;   // the entries to the sheets are not apps, and they are not going anywhere
        if (item.Pinned is not null)
        {
            _config.Pinned.Remove(item.Pinned);
            _pinned.Remove(item);
            _more.Remove(item);
            item.Pinned = null;
            _config.Save();
        }
        _hoverIndex = -1;
        if (item.HasWindows && _config.ShowRunningApps) _runningItems[item.Key] = item;   // still running: moves behind the separator
        else item.Dispose();
        SyncWindows();
        RefreshLayout();
        _pump.RequestFrame();
    }

    /// <summary>Keeps a running app in the "more apps" sheet. It still shows among the running apps until it is closed.</summary>
    private void PinToMore(DockItem item)
    {
        if (item.Pinned is not null || KeptInMore(item.Key)) return;
        var pinned = new PinnedItem { Target = item.Info.Target, Name = item.Info.Name, Group = AppGroup.More };
        _config.Pinned.Add(pinned);
        _more.Add(new DockItem { Info = item.Info, Pinned = pinned });
        _config.Save();
    }

    /// <summary>Moves a kept app between the dock and the "more apps" sheet.</summary>
    private void Move(PinnedItem pinned, AppGroup group)
    {
        if (pinned.Group == group) return;
        pinned.Group = group;
        RebuildKeptItems();
        _hoverIndex = -1;
        _config.Save();
        SyncWindows();
        RefreshLayout();
        _pump.RequestFrame();
    }

    /// <summary>Re-sorts the kept items in configuration order after one of them moved. The items themselves are kept, with their sprites.</summary>
    private void RebuildKeptItems()
    {
        var byEntry = new Dictionary<PinnedItem, DockItem>();
        foreach (DockItem item in _pinned.Concat(_more))
        {
            item.Windows.Clear();   // they are handed out again by the next SyncWindows
            if (item.Pinned is { } entry) byEntry[entry] = item;
        }
        _pinned.Clear();
        _more.Clear();
        foreach (PinnedItem pinned in _config.Pinned)
        {
            if (!byEntry.TryGetValue(pinned, out DockItem? item))
            {
                var info = ItemResolver.Resolve(pinned.Target, pinned.Name);
                if (info is null) continue;
                item = new DockItem { Info = info, Pinned = pinned };
            }
            if (pinned.Group == AppGroup.More) _more.Add(item);
            else { _pinned.Add(item); if (item.Sprites.IsEmpty) PrepareSprites(item); }
        }
    }

    private bool KeptInMore(string key) => _more.Any(i => string.Equals(i.Info.Key, key, StringComparison.OrdinalIgnoreCase));

    private void AddPicked(bool folders)
    {
        string? path = ItemResolver.PickItem(_window.Handle, folders ? PickFor.Folder : PickFor.Item);
        if (path is not null) Pin(path, null, AppGroup.Dock);
    }

    // ---------------------------------------------------------------- our own desktop

    /// <summary>The menu of our own desktop. Its windows never take the focus, so the dock's window hosts the menu.</summary>
    private void ShowDesktopMenu(Point at)
    {
        using var menu = new MenuBuilder();
        DesktopSettings desktop = _config.Desktop;
        menu.Item(Cmd.DesktopWallpaper, "更换壁纸…");
        if (desktop.Wallpaper == DesktopWallpaper.Picture)
        {
            menu.Submenu("壁纸显示方式", sub =>
            {
                sub.Item(Cmd.DesktopFitFill, "填充", desktop.Fit == WallpaperFit.Fill);
                sub.Item(Cmd.DesktopFitFit, "适应", desktop.Fit == WallpaperFit.Fit);
                sub.Item(Cmd.DesktopFitStretch, "拉伸", desktop.Fit == WallpaperFit.Stretch);
                sub.Item(Cmd.DesktopFitCenter, "居中", desktop.Fit == WallpaperFit.Center);
            });
            menu.Item(Cmd.DesktopUseWindows, "恢复 Windows 壁纸");
        }
        menu.Separator();
        menu.Item(Cmd.AddApp, "添加应用…");
        menu.Item(Cmd.DesktopFolder, "打开“桌面”文件夹");
        menu.Separator();
        menu.Item(Cmd.DesktopDisplaySettings, "显示设置");
        menu.Item(Cmd.DesktopPersonalize, "个性化");
        menu.Separator();
        menu.Item(Cmd.DesktopToggle, "显示自己的桌面", isChecked: true);
        menu.Submenu("世界时钟", AppendClockMenu);
        menu.Submenu("日历", AppendCalendarMenu);
        menu.Submenu("设置", AppendSettings);
        RunCommand(menu.Show(_window.Handle, at.X, at.Y), null);
    }

    /// <summary>The menu of the world clock card. The card's window never takes the focus, so the dock's window hosts it.</summary>
    internal void ShowClockMenu(Point at)
    {
        using var menu = new MenuBuilder();
        AppendClockMenu(menu);
        menu.Separator();
        AppendSettings(menu);
        RunCommand(menu.Show(_window.Handle, at.X, at.Y), null);
    }

    /// <summary>The menu of the calendar card. The card's window never takes the focus, so the dock's window hosts it.</summary>
    internal void ShowCalendarMenu(Point at)
    {
        using var menu = new MenuBuilder();
        AppendCalendarMenu(menu);
        menu.Separator();
        AppendSettings(menu);
        RunCommand(menu.Show(_window.Handle, at.X, at.Y), null);
    }

    private void AppendCalendarMenu(MenuBuilder menu)
    {
        menu.Item(Cmd.CalendarToggle, "显示日历", isChecked: _config.Calendar.Enabled);
        if (_config.Calendar.Place is not null) menu.Item(Cmd.CalendarBackToDefault, "放回默认位置");
    }

    /// <summary>Whether the clock shows, whether night is dimmed, and the zones: every time zone Windows knows, by part of the world.</summary>
    private void AppendClockMenu(MenuBuilder menu)
    {
        WorldClockSettings clock = _config.WorldClock;
        menu.Item(Cmd.ClockToggle, "显示世界时钟", isChecked: clock.Enabled);
        menu.Item(Cmd.ClockNight, "夜间变灰（22:00–07:00）", isChecked: clock.DimAtNight);
        if (clock.Place is not null) menu.Item(Cmd.ClockBackToDefault, "放回默认位置");
        _zoneMenu.Clear();
        var shown = new HashSet<string>(Zones.Shown(_config), StringComparer.OrdinalIgnoreCase);
        menu.Submenu("时区（点一下添加，再点一下移除）", groups =>
        {
            foreach ((string name, List<ZoneInfo> zones) in Zones.InRegions())
            {
                groups.Submenu(name, sub =>
                {
                    foreach (ZoneInfo zone in zones)
                    {
                        sub.Item((Cmd)((int)Cmd.ClockZoneBase + _zoneMenu.Count), Zones.MenuText(zone), isChecked: shown.Contains(zone.Id));
                        _zoneMenu.Add(zone.Id);
                    }
                });
            }
        });
    }

    /// <summary>
    /// Adds a zone to the world clock, or takes it out when it is shown. The first change makes the zones that were
    /// shown so far the chosen ones, so that taking one out does not bring the defaults back.
    /// </summary>
    internal string ToggleClockZone(string id)
    {
        WorldClockSettings clock = _config.WorldClock;
        if (!clock.ZonesChosen)
        {
            clock.Zones = Zones.Shown(_config);
            clock.ZonesChosen = true;
        }
        if (!clock.Zones.Remove(id)) clock.Zones.Add(id);
        clock.Enabled = true;
        _config.Save();
        ApplyDesktop();
        return $"world clock: '{id}' {(clock.Zones.Contains(id) ? "added" : "removed")}; now {string.Join(", ", clock.Zones)}";
    }

    private void PickWallpaper()
    {
        string? path = ItemResolver.PickItem(_window.Handle, PickFor.Picture);
        if (path is null) return;
        try { using var check = new Bitmap(path); }
        catch (Exception ex)
        {
            Log.Warn($"the chosen wallpaper cannot be read: {ex.Message}");
            _tray?.ShowBalloon("这张图片读不了", "换一张 jpg、png 或 bmp 图片试试。");
            return;
        }
        _config.Desktop.Wallpaper = DesktopWallpaper.Picture;
        _config.Desktop.Path = path;
        _config.Save();
        Log.Info($"own desktop: wallpaper -> {path}");
        DesktopChanged();
    }

    private void SetWallpaperFit(WallpaperFit fit)
    {
        _config.Desktop.Fit = fit;
        _config.Save();
        DesktopChanged();
    }

    /// <summary>What our own desktop shows changed: its windows are brought up to date, and the glass follows.</summary>
    private void DesktopChanged()
    {
        ApplyDesktop();
        RebuildGlass(force: true);
        _pump.RequestFrame();
    }

    /// <summary>Opens a folder, file or settings page the way a click on it does.</summary>
    internal static void OpenSettingsPage(string target) => LaunchInfo(new ItemInfo { Target = target, Name = target, Key = target });

    // ---------------------------------------------------------------- kept apps & the sheets

    /// <summary>
    /// Keeps a target on the dock, or in the "more apps" sheet, and saves the configuration. An app that is kept in the
    /// other place is moved. Nothing happens when it is already where it was put, or when the shell does not know it.
    /// </summary>
    internal void Pin(string target, string? name, AppGroup group)
    {
        var info = ItemResolver.Resolve(target, name);
        if (info is null) return;

        // One program can be listed more than once: as its app entry, as its program file, through a shortcut. To the
        // user that is one app, so it is moved rather than kept twice. Two entries of the Apps folder are two apps,
        // whatever program they both launch (remote apps all start through the same one).
        static bool IsShellEntry(string t) => t.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) || t.StartsWith("ms-", StringComparison.OrdinalIgnoreCase);
        PinnedItem? existing = _config.Pinned.FirstOrDefault(p => string.Equals(p.Target, target, StringComparison.OrdinalIgnoreCase));
        if (existing is null)
            existing = _pinned.Concat(_more)
                .Where(i => !(IsShellEntry(target) && IsShellEntry(i.Info.Target)))
                .FirstOrDefault(i => string.Equals(i.Info.Key, info.Key, StringComparison.OrdinalIgnoreCase))?.Pinned;
        if (existing is not null) { Move(existing, group); return; }

        var pinned = new PinnedItem { Target = target, Name = name, Group = group };
        var item = new DockItem { Info = info, Pinned = pinned };
        _config.Pinned.Add(pinned);
        if (group == AppGroup.More) _more.Add(item);
        else { _pinned.Add(item); PrepareSprites(item); }
        _config.Save();
        SyncWindows();
        RefreshLayout();
        _pump.RequestFrame();
    }

    /// <summary>Where a target is kept, or null when it is nowhere.</summary>
    internal AppGroup? GroupOf(string key, string target)
    {
        PinnedItem? entry = _config.Pinned.FirstOrDefault(p => string.Equals(p.Target, target, StringComparison.OrdinalIgnoreCase));
        if (entry is not null) return entry.Group;
        if (key.Length == 0) return null;
        if (_pinned.Any(i => string.Equals(i.Info.Key, key, StringComparison.OrdinalIgnoreCase))) return AppGroup.Dock;
        return KeptInMore(key) ? AppGroup.More : null;
    }

    /// <summary>What the "more apps" sheet lists, in the order the apps were added.</summary>
    internal List<InstalledApp> MoreApps() => _more.Select(i => new InstalledApp(i.Info.Name, i.Info.Target)).ToList();

    /// <summary>What the dock already knows about a kept target, so that the sheet need not ask the shell again.</summary>
    internal ItemInfo? InfoFor(string target) =>
        _pinned.Concat(_more).FirstOrDefault(i => string.Equals(i.Info.Target, target, StringComparison.OrdinalIgnoreCase))?.Info;

    internal bool IsRunning(string key) => key.Length > 0 && _runningItems.ContainsKey(key);

    /// <summary>How many running apps wait behind the overflow entry.</summary>
    internal int FoldedCount => _folded.Count;

    /// <summary>Those apps for their sheet, each with a picture of its icon <paramref name="pictureSize"/> pixels wide that the sheet releases.</summary>
    internal List<FoldedApp> FoldedApps(int pictureSize) =>
        _folded.Select(i => new FoldedApp(new InstalledApp(i.Info.Name, i.Info.Target), i.Info, PictureOf(i, pictureSize))).ToList();

    /// <summary>A picture of an item's icon, made from the dock's own sprites: the shell is not asked again.</summary>
    private static Bitmap PictureOf(DockItem item, int size)
    {
        size = Math.Max(8, size);
        if (item.Sprites.IsEmpty)
        {
            using Bitmap lettered = Placeholder(item.Info.Name);
            return Imaging.Scale(lettered, size, size);
        }
        return Imaging.Scale(item.Sprites.Get(size, out _), size, size);
    }

    private DockItem? FoldedByTarget(string target) =>
        _folded.FirstOrDefault(i => string.Equals(i.Info.Target, target, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Brings a running app that waits behind the overflow entry to the front. It is then the app used last, so it has
    /// a place on the dock and the one used longest ago before it gives way, whether or not Windows lets it come to the front.
    /// </summary>
    internal void OpenFolded(string target)
    {
        if (FoldedByTarget(target) is not { } item || NewestWindow(item) is not { } window) return;
        ActivateOrLaunch(item);
        _running.NoteActivated(window.Hwnd);
        SyncWindows();   // the app counts as used from here: which apps give way is settled now, not at the next window event
    }

    /// <summary>The menu of a running app behind the overflow entry, the same as on the dock, shown by its sheet.</summary>
    internal void ShowFoldedItemMenu(nint owner, string target)
    {
        if (FoldedByTarget(target) is not { } item) return;
        using var menu = new MenuBuilder();
        AppendItemMenu(menu, item);
        RunCommand(menu.ShowAtCursor(owner), item);
    }

    /// <summary>
    /// Opens an app kept in the "more apps" sheet: it is switched to when it is running (its icon among the running
    /// apps bounces, as after a click there), and started otherwise.
    /// </summary>
    internal void OpenFromMore(string target)
    {
        DockItem? kept = _more.FirstOrDefault(i => string.Equals(i.Info.Target, target, StringComparison.OrdinalIgnoreCase));
        ItemInfo? info = kept?.Info ?? ItemResolver.Resolve(target, null);
        if (info is null) return;
        if (_runningItems.TryGetValue(info.Key, out DockItem? running) && running.HasWindows) { ActivateOrLaunch(running); return; }
        LaunchInfo(info);
    }

    /// <summary>The menu of one app of the "more apps" sheet: put it on the dock, or stop keeping it.</summary>
    internal void ShowMoreItemMenu(nint owner, string target)
    {
        DockItem? item = _more.FirstOrDefault(i => string.Equals(i.Info.Target, target, StringComparison.OrdinalIgnoreCase));
        if (item is null) return;
        using var menu = new MenuBuilder();
        menu.Item(Cmd.ItemPin, "放到程序坞");
        menu.Item(Cmd.ItemUnpin, "从更多应用移除");
        if (File.Exists(item.Info.Target)) menu.Item(Cmd.ItemShowInFolder, "打开文件所在的位置");
        RunCommand(menu.ShowAtCursor(owner), item);
    }

    internal bool DarkTheme => _style.Dark;

    /// <summary>Scale from DIPs to pixels on the dock's screen.</summary>
    internal float Dpi => _m.Dpi;

    /// <summary>The screen the dock is on, without the taskbar; and the dock's own window rectangle.</summary>
    internal Rectangle WorkArea => _workArea;
    internal Rectangle DockBounds => _g.Window;

    /// <summary>The wallpaper, sharp and at full resolution, for the given part of the screen (pictures for development).</summary>
    internal Bitmap RenderWallpaper(Rectangle region) => Wallpaper.Render(region, CurrentWallpaper(), 1f, 0);

    /// <summary>
    /// Font of the dock's families for a text: CJK glyphs come from YaHei, everything else from Segoe.
    /// <paramref name="dipPoints"/> is the size at 96 DPI. The size is in pixels at the DPI of the monitor, never in
    /// points: GDI+ resolves points against the resolution of the surface it draws on, and a bitmap made by a
    /// DPI-aware process carries the screen's DPI — a size in points scaled by the DPI came out twice too large at
    /// 200 % (every card's text fat and cramped).
    /// </summary>
    internal Font CreateFont(string text, float dipPoints, FontStyle style = FontStyle.Regular) =>
        new(Family(text, light: false), dipPoints * _m.Dpi, style, GraphicsUnit.Pixel);

    /// <summary>
    /// The same for the text of a card on our desktop, in the light weights: the cards are pale glass that shows the
    /// wallpaper, and regular figures at their size stood on it like stamps. The regular weight stands in where the
    /// light one is not installed.
    /// </summary>
    internal Font CreateCardFont(string text, float dipPoints, FontStyle style = FontStyle.Regular) =>
        new(Family(text, light: true), dipPoints * _m.Dpi, style, GraphicsUnit.Pixel);

    private string Family(string text, bool light) => text.Any(c => c >= 0x2E80)
        ? light && HasFont("Microsoft YaHei UI Light") ? "Microsoft YaHei UI Light" : "Microsoft YaHei UI"
        : light && HasFont("Segoe UI Variable Text Light") ? "Segoe UI Variable Text Light"
        : _hasVariableFont ? "Segoe UI Variable Text" : "Segoe UI";

    /// <summary>
    /// A frosted sheet for another window of the dock: <paramref name="sheet"/> (window pixels, inside a window at
    /// <paramref name="windowBounds"/> on screen) gets the same wallpaper, tint and grain as the plate, plus a drop
    /// shadow into the margin around it. Cheap: the blurred wallpaper is cached.
    /// </summary>
    internal Bitmap BuildSheet(Rectangle windowBounds, RectangleF sheet, float cornerRadiusDip) =>
        Bake(windowBounds, sheet, _style with { CornerRadius = cornerRadiusDip, ShadowOpacity = 0.34f, ShadowOffset = 12f, ShadowBlur = 28f });

    /// <summary>
    /// The glass for a small card lying on our desktop (see WidgetWindow): a light frost, so that the wallpaper reads
    /// through it (a tint of white at 146 over 130, a little more grain than the plate so that it does not look like a
    /// hole cut in the picture), a thin edge, and a close, soft shadow.
    /// </summary>
    internal Bitmap BuildCard(Rectangle windowBounds, RectangleF card, float cornerRadiusDip) =>
        Bake(windowBounds, card, _style with
        {
            CornerRadius = cornerRadiusDip, TintTop = 146, TintBottom = 130, Sheen = 14, Noise = 0.022f,
            Border = _style.Dark ? 56 : 36,
            ShadowOpacity = 0.28f, ShadowOffset = 4f, ShadowBlur = 14f,
        });

    private Bitmap Bake(Rectangle windowBounds, RectangleF sheet, GlassStyle style)
    {
        EnsureWallpaper(CurrentWallpaper());
        var origin = new Point(
            (int)MathF.Round((windowBounds.X - _blurArea.X) * Quarter),
            (int)MathF.Round((windowBounds.Y - _blurArea.Y) * Quarter));
        return GlassBackground.Build(windowBounds.Size, sheet, _m.Dpi, style,
            _wallpaperBlur, Quarter, transparentFill: false, origin);
    }

    /// <summary>Hands back what something transient allocated (the app sheet, for one) a few seconds after it is done.</summary>
    /// <summary>Activity left memory behind: it is handed back a moment later (one shot; nothing stays armed while idle).</summary>
    internal void TrimSoon()
    {
        if (!_exitRequested) Win32.SetTimer(_window.Handle, (nint)TimerId.Trim, 3000, 0);
    }

    private void ShowPicker(SheetMode mode = SheetMode.Add)
    {
        _picker ??= new AppPicker(this);
        _picker.Show(mode);
    }

    private void ShowFiles()
    {
        _files ??= new FileSheet(this);
        _files.Show();
    }

    /// <summary>The tabs of the files sheet, as saved. Empty means the sheet shows its defaults and saves nothing until one is changed.</summary>
    internal List<FileCategory> FileCategories() => _config.Files.Categories;

    internal void SaveFiles() => _config.Save();

    /// <summary>Development aid: fills a sheet without showing it on screen and saves what it looks like.</summary>
    internal void PreviewPicker(string prefix, int scrollRows, SheetMode mode = SheetMode.Add, string find = "")
    {
        _picker ??= new AppPicker(this);
        _picker.Preview(prefix, scrollRows, mode, find);
    }

    private void ShowItemMenu(Point client)
    {
        int index = HitTest(client);
        if (index < 0) { ShowTrayMenuAtCursor(); return; }
        DockItem item = _visible[index];
        if (DockSheets.IsSheet(item.Info.Target))
        {
            // An entry to one of the dock's own sheets: open it, keep it or let it go, and the settings. No windows to switch to.
            using var sheetMenu = new MenuBuilder();
            sheetMenu.Item(Cmd.ItemOpen, "打开文件面板");
            if (item.Pinned is not null) sheetMenu.Item(Cmd.ItemUnpin, "从程序坞移除");
            sheetMenu.Separator();
            AppendSettings(sheetMenu);
            RunCommand(sheetMenu.ShowAtCursor(_window.Handle), item);
            return;
        }
        if (item == _moreEntry || item == _overflowEntry)
        {
            // The entries to the sheets are not apps: each has a menu of one line, and the settings.
            using var sheetMenu = new MenuBuilder();
            if (item == _moreEntry) sheetMenu.Item(Cmd.MoreOpen, "打开更多应用");
            else sheetMenu.Item(Cmd.OverflowOpen, "查看运行中的应用");
            sheetMenu.Separator();
            AppendSettings(sheetMenu);
            RunCommand(sheetMenu.ShowAtCursor(_window.Handle), item);
            return;
        }
        using var menu = new MenuBuilder();
        AppendItemMenu(menu, item);
        RunCommand(menu.ShowAtCursor(_window.Handle), item);
    }

    /// <summary>
    /// The lines of the menu of one app, on the dock or waiting behind the overflow entry: switch to it, keep it, or
    /// let it go. Whoever asks for them shows the menu (<see cref="ShowItemMenu"/>, <see cref="ShowFoldedItemMenu"/>).
    /// </summary>
    private void AppendItemMenu(MenuBuilder menu, DockItem item)
    {
        bool sheet = DockSheets.IsSheet(item.Info.Target);
        menu.Item(Cmd.ItemOpen, sheet ? "打开文件面板" : item.HasWindows ? "切换到" : "打开");
        if (!sheet)
        {
            menu.Item(Cmd.ItemNew, "打开新窗口");
            if (item.HasWindows) menu.Item(Cmd.ItemCloseWindow, "关闭窗口");
            // Several windows, none in front: a click goes to the newest one; the others are one right-click away.
            if (item.Windows.Count > 1)
            {
                _windowMenu.Clear();
                menu.Submenu("切换到窗口…", sub =>
                {
                    foreach (AppWindow window in WindowsNewestFirst(item))
                    {
                        string title = window.Title.Trim().Length > 0 ? window.Title : "没有标题的窗口";
                        sub.Item((Cmd)((int)Cmd.ItemWindowBase + _windowMenu.Count), MenuTitle(title));
                        _windowMenu.Add(window);
                    }
                });
            }
        }
        menu.Separator();
        if (item.Pinned is not null)
        {
            menu.Item(Cmd.ItemUnpin, "从程序坞移除");
            menu.Item(Cmd.ItemToMore, "移到“更多应用”");
            // Other programs learned to be the same app (a launcher's real exe): one line to undo it.
            int others = item.Pinned.AlsoKnownAs.Count;
            if (others == 1) menu.Item(Cmd.ItemForgetAliases, $"不再把“{Path.GetFileName(item.Pinned.AlsoKnownAs[0])}”当作它");
            else if (others > 1) menu.Item(Cmd.ItemForgetAliases, $"不再把另外 {others} 个程序当作它");
        }
        else
        {
            menu.Item(Cmd.ItemPin, KeptInMore(item.Key) ? "从“更多应用”移到程序坞" : "保留在程序坞");
            menu.Item(Cmd.ItemPinToMore, "放到“更多应用”");
            // The dock did not recognise this running app as one of its own: the user can say which one it is.
            if (item.HasWindows && _pinned.Count > 0)
            {
                _tieMenu.Clear();
                menu.Submenu("和程序坞里的某个图标是同一个应用", sub =>
                {
                    foreach (DockItem pinned in _pinned)
                    {
                        sub.Item((Cmd)((int)Cmd.ItemTieBase + _tieMenu.Count), pinned.Info.Name);
                        _tieMenu.Add(pinned);
                    }
                });
            }
        }
        if (File.Exists(item.Info.Target)) menu.Item(Cmd.ItemShowInFolder, "打开文件所在的位置");
        menu.Separator();
        AppendSettings(menu);
    }

    private void ShowTrayMenu(int x, int y)
    {
        using var menu = BuildTrayMenu();
        RunCommand(menu.Show(_window.Handle, x, y), null);
    }

    private void ShowTrayMenuAtCursor()
    {
        using var menu = BuildTrayMenu();
        RunCommand(menu.ShowAtCursor(_window.Handle), null);
    }

    private MenuBuilder BuildTrayMenu()
    {
        var menu = new MenuBuilder();
        menu.Item(Cmd.ShowDock, "显示程序坞");
        menu.Separator();
        menu.Item(Cmd.AddApp, "添加应用…");
        menu.Item(Cmd.AddFolder, "添加文件夹…");
        menu.Item(Cmd.AddFile, "添加文件或快捷方式…");
        menu.Item(Cmd.Files, "文件面板…");
        menu.Separator();
        menu.Item(Cmd.DesktopToggle, "显示自己的桌面", isChecked: _config.Desktop.Enabled);
        menu.Item(Cmd.HideTaskbar, "自动隐藏 Windows 任务栏", isChecked: Taskbar.AutoHides());
        menu.Submenu("世界时钟", AppendClockMenu);
        menu.Submenu("日历", AppendCalendarMenu);
        AppendSettings(menu);
        menu.Separator();
        menu.Item(Cmd.Exit, "退出 DayouDock");
        return menu;
    }

    private void AppendSettings(MenuBuilder menu)
    {
        menu.Submenu("位置", sub =>
        {
            sub.Item(Cmd.EdgeBottom, "底部", _config.Edge == DockEdge.Bottom);
            sub.Item(Cmd.EdgeLeft, "左侧", _config.Edge == DockEdge.Left);
            sub.Item(Cmd.EdgeRight, "右侧", _config.Edge == DockEdge.Right);
        });
        menu.Submenu("显示方式", sub =>
        {
            sub.Item(Cmd.ModeSmart, "智能隐藏（被窗口挡住时让开，鼠标贴到底边弹出）", _config.ShowMode == ShowMode.SmartHide);
            sub.Item(Cmd.ModeAlways, "始终显示", _config.ShowMode == ShowMode.Always);
            sub.Item(Cmd.ModeAuto, "贴边隐藏（收到底边，鼠标贴边弹出）", _config.ShowMode == ShowMode.AutoHide);
        });
        menu.Submenu("图标大小", sub =>
        {
            sub.Item(Cmd.SizeSmall, "小", _config.IconSize == 48);
            sub.Item(Cmd.SizeMedium, "中", _config.IconSize == 64);
            sub.Item(Cmd.SizeLarge, "大", _config.IconSize == 80);
        });
        menu.Submenu("悬停放大", sub =>
        {
            sub.Item(Cmd.MagOff, "关闭", _config.Magnification <= 1.01);
            sub.Item(Cmd.MagSmall, "小", _config.Magnification is > 1.01 and <= 1.35);
            sub.Item(Cmd.MagMedium, "中", _config.Magnification is > 1.35 and <= 1.8);
            sub.Item(Cmd.MagLarge, "大", _config.Magnification > 1.8);
        });
        menu.Item(Cmd.AutoStart, "开机自动启动", isChecked: AutoStart.IsEnabled());
    }

    private void RunCommand(Cmd cmd, DockItem? item)
    {
        switch (cmd)
        {
            case Cmd.ShowDock: ShowDockBriefly(); break;
            case Cmd.AddApp: ShowPicker(); break;
            case Cmd.Files: ShowFiles(); break;
            case Cmd.AddFolder: AddPicked(folders: true); break;
            case Cmd.AddFile: AddPicked(folders: false); break;
            case Cmd.Exit: Exit("the tray menu"); break;
            case Cmd.EdgeBottom: _config.Edge = DockEdge.Bottom; ApplyGeometrySettings(); break;
            case Cmd.EdgeLeft: _config.Edge = DockEdge.Left; ApplyGeometrySettings(); break;
            case Cmd.EdgeRight: _config.Edge = DockEdge.Right; ApplyGeometrySettings(); break;
            case Cmd.ModeSmart: _config.ShowMode = ShowMode.SmartHide; _config.Save(); UpdateOverlap(); UpdateVisibility(); break;
            case Cmd.ModeAlways: _config.ShowMode = ShowMode.Always; _config.Save(); UpdateVisibility(); break;
            case Cmd.ModeAuto: _config.ShowMode = ShowMode.AutoHide; _config.Save(); UpdateVisibility(); break;
            case Cmd.SizeSmall: _config.IconSize = 48; ApplySizeSettings(); break;
            case Cmd.SizeMedium: _config.IconSize = 64; ApplySizeSettings(); break;
            case Cmd.SizeLarge: _config.IconSize = 80; ApplySizeSettings(); break;
            case Cmd.MagOff: _config.Magnification = 1.0; ApplySizeSettings(); break;
            case Cmd.MagSmall: _config.Magnification = 1.25; ApplySizeSettings(); break;
            case Cmd.MagMedium: _config.Magnification = 1.6; ApplySizeSettings(); break;
            case Cmd.MagLarge: _config.Magnification = 2.0; ApplySizeSettings(); break;
            case Cmd.AutoStart:
                bool enable = !AutoStart.IsEnabled();
                AutoStart.Set(enable);
                _config.StartWithWindows = enable;
                _config.Save();
                break;
            case Cmd.ItemOpen when item is not null: ActivateOrLaunch(item); break;
            case Cmd.ItemNew when item is not null: Launch(item); break;
            case Cmd.ItemCloseWindow when item is { HasWindows: true }:
                foreach (AppWindow w in item.Windows) Win32.PostMessageW(w.Hwnd, WM_CLOSE, 0, 0);
                break;
            case Cmd.ItemPin when item is not null && item.Pinned is null: Pin(item); break;
            case Cmd.ItemPin when item is { Pinned: not null }: Pin(item); break;   // an app of the sheet, through the menu there
            case Cmd.ItemUnpin when item is not null: Unpin(item); break;
            case Cmd.ItemToMore when item is { Pinned: not null } && item != _moreEntry: Move(item.Pinned, AppGroup.More); break;
            case Cmd.ItemPinToMore when item is not null && item.Pinned is null: PinToMore(item); break;
            case Cmd.ItemForgetAliases when item is { Pinned: not null }:
                item.Pinned.AlsoKnownAs.Clear();
                _config.Save();
                SyncWindows();
                break;
            case Cmd tie when (int)tie >= (int)Cmd.ItemTieBase && (int)tie - (int)Cmd.ItemTieBase < _tieMenu.Count && item is not null:
                TieByHand(item, _tieMenu[(int)tie - (int)Cmd.ItemTieBase]);
                break;
            case Cmd pick when (int)pick >= (int)Cmd.ItemWindowBase && (int)pick - (int)Cmd.ItemWindowBase < _windowMenu.Count && item is not null:
                BringToFront(_windowMenu[(int)pick - (int)Cmd.ItemWindowBase]);
                StartBounce(item, 1);
                break;
            case Cmd.MoreOpen when item == _moreEntry: ShowPicker(SheetMode.More); break;
            case Cmd.OverflowOpen when item == _overflowEntry: ShowPicker(SheetMode.Running); break;
            case Cmd.DesktopWallpaper: PickWallpaper(); break;
            case Cmd.DesktopFitFill: SetWallpaperFit(WallpaperFit.Fill); break;
            case Cmd.DesktopFitFit: SetWallpaperFit(WallpaperFit.Fit); break;
            case Cmd.DesktopFitStretch: SetWallpaperFit(WallpaperFit.Stretch); break;
            case Cmd.DesktopFitCenter: SetWallpaperFit(WallpaperFit.Center); break;
            case Cmd.DesktopUseWindows:
                _config.Desktop.Wallpaper = DesktopWallpaper.Windows;
                _config.Save();
                DesktopChanged();
                break;
            case Cmd.DesktopToggle:
                _config.Desktop.Enabled = !_config.Desktop.Enabled;
                _config.Save();
                DesktopChanged();
                break;
            case Cmd.DesktopFolder: OpenSettingsPage(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)); break;
            case Cmd.DesktopDisplaySettings: OpenSettingsPage("ms-settings:display"); break;
            case Cmd.DesktopPersonalize: OpenSettingsPage("ms-settings:personalization"); break;
            case Cmd.HideTaskbar:
                bool hide = !Taskbar.AutoHides();
                Taskbar.SetAutoHide(hide);
                _config.HideTaskbar = hide;
                _config.Save();
                break;
            case Cmd.ClockToggle:
                _config.WorldClock.Enabled = !_config.WorldClock.Enabled;
                _config.Save();
                ApplyDesktop();
                break;
            case Cmd.ClockNight:
                _config.WorldClock.DimAtNight = !_config.WorldClock.DimAtNight;
                _config.Save();
                _widgets.Apply();
                break;
            case Cmd zone when (int)zone >= (int)Cmd.ClockZoneBase && (int)zone - (int)Cmd.ClockZoneBase < _zoneMenu.Count:
                ToggleClockZone(_zoneMenu[(int)zone - (int)Cmd.ClockZoneBase]);
                break;
            case Cmd.CalendarToggle:
                _config.Calendar.Enabled = !_config.Calendar.Enabled;
                _config.Save();
                ApplyDesktop();
                break;
            case Cmd.CalendarBackToDefault: Log.Info(BackToTheDefault("calendar")); break;
            case Cmd.ClockBackToDefault: Log.Info(BackToTheDefault("clock")); break;
            case Cmd.ItemShowInFolder when item is not null:
                var sei = new SHELLEXECUTEINFO
                {
                    cbSize = Marshal.SizeOf<SHELLEXECUTEINFO>(), fMask = Win32.SEE_MASK_NOASYNC,
                    lpFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                    lpParameters = $"/select,\"{item.Info.Target}\"", nShow = Win32.SW_SHOWNORMAL,
                };
                Win32.ShellExecuteExW(ref sei);
                break;
        }
    }

    private void ApplyGeometrySettings()
    {
        _config.Save();
        RebuildMetrics();
        RefreshLayout();
        UpdateOverlap();
        UpdateVisibility();
        _pump.RequestFrame();
    }

    /// <summary>
    /// A card on our own desktop back to where the cards go by default (its menu's “放回默认位置”, after somebody
    /// carried it elsewhere): where it was put is forgotten, and saved as forgotten.
    /// </summary>
    internal string BackToTheDefault(string card)
    {
        if (card == "clock") _config.WorldClock.Place = null;
        else if (card == "calendar") _config.Calendar.Place = null;
        else return $"no card is called '{card}'";
        _config.Save();
        _widgets.BackToTheDefault(card);
        return $"{card}: back to the default place";
    }

    private void ApplySizeSettings()
    {
        _config.Save();
        RebuildMetrics();
        foreach (DockItem item in _pinned) RebuildSprites(item);
        foreach (DockItem item in _runningItems.Values) RebuildSprites(item);
        if (_moreEntry is { } more) RebuildSprites(more);
        RefreshLayout();
        _pump.RequestFrame();
    }

    private void Exit(string why = "the message loop ended")
    {
        if (_exitRequested) return;
        _exitRequested = true;
        // The reason is written because the dock once went away at 11:30 with nothing but this line (2026-12-23):
        // a tray exit, a close request from outside and a finished message loop look the same without it.
        Log.Info($"exiting ({why})");
        // Every step on its own, and the dock's own window last and in any case. A step that throws must not leave
        // the process alive without its tray icon and its edge strip (2026-12-22 morning: a dock lost its strip and
        // kept running with no way to call it in and no way to start a second one; the log that would have said
        // which step threw was deleted by the restart).
        foreach (Action step in new Action[]
        {
            ShowWhatWasHidden,
            () => Win32.DeregisterShellHookWindow(_window.Handle),
            () => { _tray?.Dispose(); _tray = null; },
            () => _running.Dispose(),
            () => _pump.Dispose(),
            () => _picker?.Dispose(),
            () => _files?.Dispose(),
            () => _edge?.Dispose(),
            () => _widgets.Dispose(),
            () => _desktop.Dispose(),   // the Windows desktop is showing again from here on
        })
        {
            try { step(); }
            catch (Exception ex) { Log.Error(ex); }
        }
        _window.Dispose();   // its Destroyed is what ends the message loop
    }

    // ---------------------------------------------------------------- diagnostics

    /// <summary>Saves the current surface alone, and composited over the sharp wallpaper around the window.</summary>
    private void SnapshotTo(string prefix)
    {
        Log.Info($"snapshot: slide={_slide:F3} target={_slideTarget:F3} visible={_window.Visible} hover={_hoverIndex} frames={_frames}");
        Render();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(prefix))!);
        using (var dock = _window.Snapshot()) dock.Save(prefix + ".png", ImageFormat.Png);
        Rectangle bounds = _g.Window;
        var region = new Rectangle(bounds.X - GlassPad, bounds.Y - GlassPad, bounds.Width + 2 * GlassPad, bounds.Height + 2 * GlassPad);
        using (var scene = Wallpaper.Render(region, CurrentWallpaper(), 1f, 0))
        {
            using var g = Graphics.FromImage(scene);
            using var dock = _window.Snapshot();
            g.DrawImage(dock, GlassPad, GlassPad, bounds.Width, bounds.Height);
            scene.Save(prefix + "-composite.png", ImageFormat.Png);
        }
        Log.Info($"snapshot written to {prefix}-composite.png");
        _widgets.SavePictures(prefix);
    }

    /// <summary>
    /// For development pictures only: as many running apps as asked for that are not really there, with lettered
    /// tiles, so that a crowded dock can be looked at without opening a dozen windows. They are gone at the next
    /// window scan.
    /// </summary>
    public void AddExampleRunningApps(int count)
    {
        while (_iconQueue.Count > 0) LoadNextIcon();
        _running.Scan();
        SyncWindows();
        // The apps that really run are the ones used last: the make-believe ones give way before them.
        long stamp = 1_000_000;
        foreach (DockItem item in _runningItems.Values)
            foreach (AppWindow window in item.Windows) window.LastActive = stamp++;
        for (int i = 0; i < count; i++)
        {
            string key = $"example:{i}";
            var info = new ItemInfo { Target = key, Name = $"示例应用 {i + 1}", Key = key, IconSource = "" };
            var item = new DockItem { Info = info, Order = _nextOrder++ };
            // Used in turn, the first of them longest ago: that is the order in which they give way.
            item.Windows.Add(new AppWindow(0, info.Name, key, 0) { LastActive = i + 1 });
            _runningItems[key] = item;
            PrepareSprites(item);
        }
        RefreshLayout();
    }

    /// <summary>Off-screen preview for development: settles the hover animation and saves the composed surface.</summary>
    public void Preview(string path, int hoverIndex, int extraRunning = 0, IReadOnlyList<(string Card, float X, float Y)>? carried = null, (string Card, int X, int Y)? hovered = null)
    {
        while (_iconQueue.Count > 0) LoadNextIcon();   // an off-screen picture should show the finished dock
        if (extraRunning > 0) AddExampleRunningApps(extraRunning);
        else { _running.Scan(); SyncWindows(); RefreshLayout(); }
        _overlap = false;
        _peeking = false;
        _slide = _slideTarget = 0;
        UpdateVisibility();
        _slide = _slideTarget = 0;
        if (hoverIndex >= 0 && hoverIndex < _visible.Count)
        {
            _mouseInside = true;
            _hoverIndex = hoverIndex;
            _cursorAlong = _visible[hoverIndex].RestCenter;
            _hoverSince = _clock.Elapsed.TotalSeconds - 10;
        }
        UpdateMagnification();
        for (int i = 0; i < 90; i++) Step(1f / 60, _clock.Elapsed.TotalSeconds + i * 60);
        // The cards on our desktop are drawn too (their windows stay hidden: see DesktopWidgets.Previewing).
        _widgets.Previewing = true;
        _widgets.Apply();
        foreach ((string card, float x, float y) in carried ?? []) Log.Info(_widgets.Carry(card, x, y));
        if (hovered is { } on) Log.Info(_widgets.Hover(on.Card, on.X, on.Y));
        SnapshotTo(path);
    }

    public void Dispose()
    {
        Exit();
        foreach (DockItem item in _pinned) item.Dispose();
        foreach (DockItem item in _more) item.Dispose();
        _moreEntry?.Dispose();
        _overflowEntry?.Dispose();
        foreach (DockItem item in _runningItems.Values) item.Dispose();
        _desktop.Dispose();
        _glass?.Dispose();
        _wallpaperBlur?.Dispose();
        _fontLatin?.Dispose();
        _fontCjk?.Dispose();
        _fontBadge?.Dispose();
    }
}