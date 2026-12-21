using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using DayouDock.Config;
using DayouDock.Items;
using DayouDock.Native;
using DayouDock.Platform;
using DayouDock.Rendering;

namespace DayouDock.Dock;

/// <summary>
/// What a sheet shows: every installed app, to keep them; the apps kept in "more apps", to open them; or the running
/// apps that wait behind the dock's overflow entry, to switch to one.
/// </summary>
internal enum SheetMode { Add, More, Running }

/// <summary>A running app behind the overflow entry as its sheet gets it from the dock: what it is, and a picture of its icon that the sheet releases.</summary>
internal sealed record FoldedApp(InstalledApp App, ItemInfo Info, Bitmap Picture);

/// <summary>
/// A sheet of app icons on frosted glass. Like the dock it is a layered window that never takes focus and draws only
/// while something moves. In the adding mode it lists every installed app in the order of the Start menu: a click keeps
/// the app on the dock, a right-click keeps it in the "more apps" sheet. In the second mode it lists those very apps,
/// and a click opens one. In the third it lists the running apps the dock had no room for, and a click switches to one.
/// The adding sheet has a search field in its header (<see cref="SearchBox"/>) and, on the right, the letters the list
/// goes by to jump to one of them. The shell takes a moment to say what an app is and to draw its icon, so a thread of
/// its own reads the entries—those in view first—and hands them over a few at a time; the sheet itself never waits for it.
/// Closed, it keeps what it learned about the apps (what they are, no pictures).
/// </summary>
internal sealed class AppPicker : IDisposable
{
    // Geometry, in DIPs unless noted.
    private const float SheetW = 880f, WideSheetW = 1404f, Margin = 44f, SidePad = 24f, HeaderH = 62f;
    private const float TileW = 94f, TileH = 96f, TileGapX = 8f, TileGapY = 12f, IconSize = 50f, LabelH = 20f, Radius = 26f;
    private const float IndexW = 22f;                      // the strip of letters at the right of the adding sheet
    private const float SearchX = 100f, SearchW = 300f, SearchH = 32f, SearchRadius = 10f;   // the search field, from the sheet's left edge
    private const float FadeTau = 0.05f, ScrollTau = 0.07f, PopSeconds = 0.34f, DockGap = 14f;
    // DragThreshold is in DIPs: a hand jitters the same on every screen, and 6 pixels are 4 DIPs at 150 %, which made
    // a click on the close button or a letter read as the start of a drag (nothing happened until it was clicked again).
    private const int CloseGraceMs = 450, CatalogLifetimeMs = 5 * 60 * 1000, BatchEntries = 8, BatchMs = 60, DragThreshold = 8;
    // A tile is small, and the shell answers far faster for a 96-px icon than for the 256-px one the dock wants.
    private const int SmallTilePx = 80, SmallIconAsk = 96, SmallMaster = 128;

    private enum TimerId { Close = 1 }

    /// <summary>What the shell said about one app. Kept from one opening of the sheet to the next; the picture only while open.</summary>
    private sealed class Entry
    {
        public ItemInfo? Info { get; set; }
        public bool Failed { get; set; }            // the shell has nothing to say about it
        public bool NoIcon { get; set; }            // the shell has no icon for it: a lettered tile stands in
        public Bitmap? Icon { get; set; }
        /// <summary>Still worth reading: nothing known yet, or known but without its picture.</summary>
        public bool Unread => !Failed && Icon is null && !NoIcon && (Info is null || Info.IconSource.Length > 0);
    }

    private sealed class Tile(InstalledApp app, Entry entry)
    {
        public InstalledApp App { get; } = app;
        public Entry Read { get; set; } = entry;
        public ItemInfo? Info => Read.Info;
        public bool Failed => Read.Failed;
        public Bitmap? Icon => Read.Icon;
        public AppGroup? Where { get; set; }        // kept on the dock, in the "more apps" sheet, or nowhere
        public bool Running { get; set; }
    }

    private readonly DockApp _dock;
    private readonly LayeredWindow _window;
    private readonly FramePump _pump;
    private readonly Stopwatch _clock = new();
    private readonly List<Tile> _tiles = new();
    private readonly ImageAttributes _dim = Faded(0.42f);
    private readonly StringFormat _centered = new()
    {
        Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center,
        FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter,
    };
    private readonly StringFormat _note = new() { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
    private readonly StringFormat _plain = new()
    {
        LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.None,
    };

    private SheetMode _mode;
    // The app list and what was learned about each app. The reader thread writes them and this thread reads them
    // between openings; _gate makes the hand-overs safe.
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _known = new(StringComparer.OrdinalIgnoreCase);   // by target
    private List<InstalledApp> _listed = new();  // what the sheet lists before anything is looked for (under _gate)
    private List<InstalledApp>? _matching;       // what is left of that by what is looked for; null when nothing is (under _gate)
    private List<(char Letter, int First)> _index = new();   // the letters the list goes by, each with its first tile
    private List<InstalledApp>? _catalog;      // installed apps from the last reading; read again when it grows old
    private List<InstalledApp> _kept = new();  // what the "more apps" and the running sheets list; asked for at every opening
    private List<FoldedApp> _folded = new();   // the running sheet's apps with the pictures the dock made of their icons
    private long _catalogReadAt;
    private bool _listWanted, _iconsWanted, _reading;
    private int _focus;                        // first tile that will be in view: the reader starts there
    private int _screen = 32;                  // about how many tiles fit in view
    private Thread? _reader;
    private bool _listing;                     // "reading the app list…" is on the sheet
    private volatile bool _disposed;

    private Bitmap? _sheet;                    // the frosted sheet with its shadow, rebuilt on every opening
    private RectangleF _sheetRect;             // inside the window, in pixels
    private Font? _titleFont, _hintFont, _noteFont, _labelLatin, _labelCjk, _tipLatin, _tipCjk, _searchFont, _letterFont;

    // Layout, in pixels.
    private float _dpi = 1f, _margin, _gridLeft, _gridTop, _gridW, _viewportH, _tileW, _tileH, _pitchX, _pitchY, _iconSize, _letterStep;
    private int _columns;
    private RectangleF _viewport, _closeButton, _searchRect, _indexRect;
    private float MaxScroll => MathF.Max(0, Rows * _pitchY - (_pitchY - _tileH) - _viewportH);
    private int Rows => (_tiles.Count + _columns - 1) / Math.Max(1, _columns);

    // State.
    private bool _open, _closing, _menuOpen, _searchShown;   // _searchShown: the search field's window is up (it waits for the fade-in)
    private float _fade, _scroll, _scrollTarget;
    private double _lastFrame = -1;
    private int _hover;                        // tile under the pointer; CloseButton when it is the ✕
    private const int CloseButtonHover = -2;
    private int _hoverLetter = -1;             // letter of the index under the pointer
    private string _query = "";                // what the search field says
    private readonly SearchBox _search = new();
    private int _popIndex = -1;
    private double _popStart;
    private bool _dragging, _dragMoved;
    private int _dragStartY;
    private float _dragStartScroll;
    private string _picturePrefix = "";

    public AppPicker(DockApp dock)
    {
        _dock = dock;
        _window = new LayeredWindow(0, 0, 64, 64, "DayouDock.Picker") { MessageHandler = OnMessage };
        _pump = new FramePump(_window.Handle);
        // The search field lies over the sheet as a window of its own: what goes on over it goes for the sheet too.
        _search.Changed += () => Search(_search.Text.Trim());
        _search.Enter += TakeFirst;
        _search.Escape += () => Close();
        _search.PointerOver += PointerOnSearch;
        _search.PointerLeft += OnMouseLeave;
        _search.FocusLeft += OnMouseLeave;
        _search.Wheel += TurnWheel;
    }

    // ---------------------------------------------------------------- lifetime

    public void Show(SheetMode mode = SheetMode.Add)
    {
        if (_open)
        {
            if (!_closing && _mode == mode) return;
            FinishClose();   // asked for the other sheet, or again while it is fading out: start over at once
        }
        _mode = mode;
        _open = true;
        _closing = false;
        _hover = -1;
        _hoverLetter = -1;
        _popIndex = -1;
        _scroll = _scrollTarget = 0;
        _fade = 0;
        _searchShown = false;   // the field's window comes once the sheet has faded in
        // Nothing is looked for at the opening of the sheet.
        _query = "";
        lock (_gate) _matching = null;
        if (_search.Text.Length > 0) _search.Text = "";
        _clock.Restart();
        _lastFrame = -1;

        List<InstalledApp> kept = _dock.MoreApps();
        Place(mode == SheetMode.Add ? -1 : mode == SheetMode.More ? kept.Count : _dock.FoldedCount);
        _sheet?.Dispose();
        _sheet = _dock.BuildSheet(_window.Bounds, _sheetRect, Radius);
        EnsureFonts();

        _tiles.Clear();
        DropFolded();   // pictures left from an earlier running sheet
        bool list = false;
        lock (_gate)
        {
            _focus = 0;
            // The running sheet shows what the dock already has, pictures included: the shell has nothing to say.
            _iconsWanted = mode != SheetMode.Running;
            if (_mode == SheetMode.More)
            {
                _kept = kept;
                Fill(kept, freshList: false);
            }
            else if (_mode == SheetMode.Running)
            {
                _kept = TakeFolded();
                Fill(_kept, freshList: false);
            }
            else
            {
                // What was read before is shown at once; the list itself is read again once it has grown old.
                list = _listWanted || _catalog is null || Environment.TickCount64 - _catalogReadAt > CatalogLifetimeMs;
                _listWanted = list;
                if (_catalog is { } known) Fill(known, freshList: false);
            }
            StartReaderNoLock();
        }
        _listing = list;
        Render();
        _window.Show();
        _pump.RequestFrame();
        Log.Info($"app sheet: {Name(_mode)} opened above the dock at {_window.Bounds}");
    }

    private static string Name(SheetMode mode) => mode switch
    {
        SheetMode.Add => "the add-apps sheet",
        SheetMode.More => "the more-apps sheet",
        _ => "the running-apps sheet",
    };

    /// <summary>
    /// The running apps behind the overflow entry changed while their sheet is up (one closed, one was kept on the
    /// dock, another gave way): the sheet lists what waits now, and closes when nothing does any more.
    /// </summary>
    public void RefreshRunning()
    {
        if (!_open || _closing || _mode != SheetMode.Running) return;
        if (_dock.FoldedCount == 0) { Close(); return; }
        _kept = TakeFolded();
        Fill(_kept, freshList: false);
        _hover = -1;
        _scrollTarget = Math.Clamp(_scrollTarget, 0, MaxScroll);
        Render();
        _pump.RequestFrame();
    }

    /// <summary>Takes the waiting apps and their pictures from the dock; the pictures of the list before are released.</summary>
    private List<InstalledApp> TakeFolded()
    {
        DropFolded();
        _folded = _dock.FoldedApps((int)MathF.Round(_iconSize));
        return _folded.Select(app => app.App).ToList();
    }

    /// <summary>The pictures of the waiting apps belong to this sheet alone: they go when the list does.</summary>
    private void DropFolded()
    {
        foreach (FoldedApp app in _folded) app.Picture.Dispose();
        _folded = new();
    }

    /// <summary>Fades the sheet out and releases what it was holding.</summary>
    public void Close()
    {
        if (!_open || _closing) return;
        _closing = true;
        lock (_gate) _iconsWanted = false;   // no more pictures are needed
        Win32.KillTimer(_window.Handle, (nint)TimerId.Close);
        if (_dragging) { _dragging = false; Win32.ReleaseCapture(); }
        _hover = -1;
        _hoverLetter = -1;
        _search.Hide();   // at once: a field without its sheet under it would hang in the air through the fade
        _pump.RequestFrame();
    }

    private void FinishClose()
    {
        Log.Info($"app sheet: {Name(_mode)} closed");
        _window.Hide();
        _open = false;
        _closing = false;
        _tiles.Clear();
        DropFolded();
        // The pictures go right away; what the apps are stays for the next opening.
        lock (_gate)
            foreach (Entry entry in _known.Values) { entry.Icon?.Dispose(); entry.Icon = null; }
        _dock.TrimSoon();
        _sheet?.Dispose();
        _sheet = null;
        _searchShown = false;
        // Hidden, the window does not need a screen-sized pixel buffer: give it back until the next opening.
        _window.SetBounds(0, 0, 64, 64);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Win32.KillTimer(_window.Handle, (nint)TimerId.Close);
        lock (_gate) { _iconsWanted = false; _listWanted = false; }
        // The reader ends within one entry. It must be done before the process goes away: it draws with GDI+,
        // which does not tolerate being unloaded under a thread that is still in it.
        _reader?.Join(2000);
        _pump.Dispose();
        _search.Dispose();
        _window.Dispose();
        _tiles.Clear();
        DropFolded();
        lock (_gate)
        {
            foreach (Entry entry in _known.Values) entry.Icon?.Dispose();
            _known.Clear();
        }
        _sheet?.Dispose();
        _titleFont?.Dispose(); _hintFont?.Dispose(); _noteFont?.Dispose();
        _labelLatin?.Dispose(); _labelCjk?.Dispose(); _tipLatin?.Dispose(); _tipCjk?.Dispose(); _searchFont?.Dispose(); _letterFont?.Dispose();
    }

    // ---------------------------------------------------------------- app list and its reader

    private void StartReaderNoLock()
    {
        if (_reading || _disposed) return;
        _reading = true;
        _reader = new Thread(ReadLoop) { IsBackground = true, Name = "DayouDock.appReader" };
        // Shell calls need a COM apartment on this thread, and the runtime has to be the one to set it up: when only
        // COM itself is told (CoInitializeEx), the shell hands this thread a blank stand-in icon for items whose
        // icon lives in an app package, such as the Settings app.
        _reader.SetApartmentState(ApartmentState.STA);
        _reader.Start();
    }

    /// <summary>What the sheet lists right now: every installed app, or what the dock keeps for it.</summary>
    private List<InstalledApp>? ListingNoLock => _mode == SheetMode.Add ? _catalog : _kept;

    /// <summary>
    /// The entry to read next: the first unread one, counting from the tile in view — among the apps that match what is
    /// looked for before any other. Null when there is none.
    /// </summary>
    private InstalledApp? NextToReadNoLock(int count)
    {
        if (!_iconsWanted || ListingNoLock is not { Count: > 0 } catalog) return null;
        InstalledApp? next = _matching is { Count: > 0 } found ? FirstUnread(found, count) : null;
        return next ?? FirstUnread(catalog, catalog.Count);
    }

    private InstalledApp? FirstUnread(List<InstalledApp> apps, int count)
    {
        count = Math.Min(count, apps.Count);
        for (int offset = 0; offset < count; offset++)
        {
            InstalledApp app = apps[(_focus + offset) % apps.Count];
            if (!_known.TryGetValue(app.Target, out Entry? entry) || entry.Unread) return app;
        }
        return null;
    }

    /// <summary>
    /// Reader thread: reads the Start menu's app list when asked, then the entries themselves, those in view first.
    /// It ends as soon as nothing is left to read or the sheet has closed, and is started again when needed.
    /// </summary>
    private void ReadLoop()
    {
        bool finished = false;
        int read = 0;
        var batch = new List<string>(BatchEntries);
        long posted = _clock.ElapsedMilliseconds;
        while (true)
        {
            InstalledApp? next;
            lock (_gate)
            {
                next = NextToReadNoLock(_screen);   // what is in view comes before anything else
                if (next is null)
                {
                    if (_listWanted) _listWanted = false;   // taken over below
                    else
                    {
                        next = NextToReadNoLock(int.MaxValue);
                        if (next is null) { _reading = false; finished = _iconsWanted; break; }
                    }
                }
            }
            if (next is null)
            {
                // The list takes the shell a moment; the sheet shows "reading the app list…" meanwhile.
                List<InstalledApp> apps;
                try { apps = InstalledApps.Enumerate(); }
                catch (Exception ex) { Log.Error($"app sheet: could not read the app list: {ex.Message}"); apps = []; }
                lock (_gate) { _catalog = apps; _catalogReadAt = Environment.TickCount64; }
                Post(WM_APP.PickerApps, apps);
                batch.Clear();
                posted = _clock.ElapsedMilliseconds;
                continue;
            }

            Entry entry = ReadEntry(next);
            read++;
            lock (_gate)
            {
                _known[next.Target] = entry;
                if (!_iconsWanted)
                {
                    // Closed while this entry was being read: the picture is not wanted, what the app is stays.
                    entry.Icon?.Dispose();
                    entry.Icon = null;
                    _reading = false;
                    return;
                }
            }
            batch.Add(next.Target);
            long now = _clock.ElapsedMilliseconds;
            // A few entries per message: the sheet redraws a handful of times a moment, and stays free to scroll.
            if (batch.Count >= BatchEntries || now - posted >= BatchMs)
            {
                Post(WM_APP.PickerIcons, batch);
                batch = new List<string>(BatchEntries);
                posted = now;
            }
        }
        // A run ends with a partial batch: those entries were read too, and must not stay unread on the sheet.
        if (batch.Count > 0) Post(WM_APP.PickerIcons, batch);
        if (finished) Log.Info($"app sheet: every entry read, {_clock.ElapsedMilliseconds} ms after opening");
        // The thread must really be gone afterwards (it is started again when needed); this line says it got out.
        Log.Info($"app sheet: the reader is done ({read} entries read)");
    }

    /// <summary>Asks the shell what an app is and gets its icon at the size the sheet shows; the picture is kept for next time.</summary>
    private Entry ReadEntry(InstalledApp app)
    {
        Entry? before = null;
        lock (_gate) _known.TryGetValue(app.Target, out before);
        var entry = new Entry { Info = before?.Info };
        try
        {
            // The stored picture goes by the app alone, so it comes first: what is in view looks right before the
            // shell has finished saying what each app is (which only decides the "already kept" mark).
            int size = Math.Max(8, (int)MathF.Round(_iconSize));
            Bitmap? stored = IconCache.Load(app.Target, size);
            entry.Info ??= ItemResolver.Resolve(app.Target, app.Name);
            if (entry.Info is null) { entry.Failed = true; stored?.Dispose(); return entry; }
            if (entry.Info.IconSource.Length == 0) { stored?.Dispose(); return entry; }
            if (stored is not null) { entry.Icon = stored; return entry; }

            // The shell answers far faster for a 96-px icon than for the 256-px one, and a tile a few dozen pixels
            // wide loses nothing by it.
            using var icon = IconLoader.Load(entry.Info.IconSource, size <= SmallTilePx ? SmallIconAsk : TileBuilder.MasterSize);
            if (icon is null) { entry.NoIcon = true; return entry; }   // not asked again at every opening
            using var master = TileBuilder.BuildMaster(icon, size <= SmallTilePx ? SmallMaster : TileBuilder.MasterSize);
            entry.Icon = Imaging.Scale(master, size, size);
            IconCache.Store(app.Target, size, entry.Icon);
        }
        catch (Exception ex)
        {
            entry.Failed = true;
            Log.Warn($"app sheet: could not read '{app.Name}': {ex.Message}");
        }
        return entry;
    }

    /// <summary>Hands an object to the sheet through a message: its address travels in the message, the sheet frees it.</summary>
    private void Post(uint message, object payload)
    {
        GCHandle handle = GCHandle.Alloc(payload);
        if (_disposed) handle.Free();
        else Win32.PostMessageW(_window.Handle, message, GCHandle.ToIntPtr(handle), 0);
    }

    private static T Take<T>(nint payload) where T : class
    {
        GCHandle handle = GCHandle.FromIntPtr(payload);
        var value = (T)handle.Target!;
        handle.Free();
        return value;
    }

    private void OnApps(nint payload)
    {
        List<InstalledApp> apps = Take<List<InstalledApp>>(payload);
        _listing = false;
        Log.Info($"app sheet: {apps.Count} apps read, {_clock.ElapsedMilliseconds} ms after opening");
        // Read for the adding sheet. If the other sheet is up by now, the list is kept for the next opening.
        if (!_open || _mode != SheetMode.Add) return;
        Fill(apps, freshList: true);
        Render();
        _pump.RequestFrame();
    }

    private void OnIcons(nint payload)
    {
        List<string> targets = Take<List<string>>(payload);
        if (!_open || _mode == SheetMode.Running) return;   // closed meanwhile, or a reading left over from the sheet before
        bool removed = false;
        foreach (string target in targets)
        {
            Tile? tile = _tiles.Find(t => string.Equals(t.App.Target, target, StringComparison.OrdinalIgnoreCase));
            if (tile is null) continue;
            lock (_gate)
            {
                if (!_known.TryGetValue(target, out Entry? entry)) continue;
                Adopt(tile, entry);
            }
            // Entries the shell has nothing to say about disappear once they have been tried.
            if (tile.Failed) { _tiles.Remove(tile); removed = true; }
        }
        if (removed) { _hover = -1; _scrollTarget = Math.Clamp(_scrollTarget, 0, MaxScroll); }
        if (!_closing) Render();
    }

    /// <summary>Builds the tiles for <paramref name="apps"/> — those that match what is looked for, should anything be — and the letters they go by; what was learned about an entry before is kept.</summary>
    private void Fill(List<InstalledApp> apps, bool freshList)
    {
        var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (InstalledApp app in apps) present.Add(app.Target);
        lock (_gate)
        {
            // After a fresh reading of the installed apps, entries that are gone are forgotten, and failures are tried again.
            if (freshList)
                foreach (var pair in _known.ToArray())
                    if (!present.Contains(pair.Key) || pair.Value.Failed || pair.Value.NoIcon) { pair.Value.Icon?.Dispose(); _known.Remove(pair.Key); }
            _listed = apps;
            List<InstalledApp> shown = apps;
            if (_mode == SheetMode.Add && _query.Length > 0)
                shown = _matching = apps.Where(app => Matches(app.Name, _query)).ToList();
            else _matching = null;
            var tiles = new List<Tile>(shown.Count);
            foreach (InstalledApp app in shown)
            {
                Entry entry;
                if (_mode == SheetMode.Running)
                {
                    // What the dock handed over is used as it is, picture included; it is not this sheet's to keep for later.
                    FoldedApp folded = _folded.First(f => string.Equals(f.App.Target, app.Target, StringComparison.OrdinalIgnoreCase));
                    entry = new Entry { Info = folded.Info, Icon = folded.Picture };
                }
                else
                {
                    if (!_known.TryGetValue(app.Target, out entry!)) _known[app.Target] = entry = new Entry();
                    // What the dock already knows about an app it keeps is used as it is: no need to ask the shell again.
                    if (_mode == SheetMode.More) entry.Info ??= _dock.InfoFor(app.Target);
                }
                var tile = new Tile(app, entry);
                Mark(tile);
                if (!entry.Failed) tiles.Add(tile);
            }
            _tiles.Clear();
            _tiles.AddRange(tiles);
            // The letters the list goes by, each from its first tile (the list is in the order of the Start menu).
            _index.Clear();
            for (int i = 0; i < tiles.Count; i++)
            {
                char letter = AppOrder.Letter(tiles[i].App.Name);
                if (_index.Count == 0 || _index[^1].Letter != letter) _index.Add((letter, i));
            }
            _letterStep = _index.Count > 0 ? MathF.Min(20 * _dpi, _viewportH / _index.Count) : 0;
        }
        _scrollTarget = Math.Clamp(_scrollTarget, 0, MaxScroll);
        _screen = _columns * ((int)(_viewportH / _pitchY) + 1);
    }

    /// <summary>
    /// Whether an app's name has what is looked for: each word of it from the start of a word of the name, the name's
    /// own spacing not minding ("sap gui" finds "SAP GUI Configuration", "sapgui" too) and case never.
    /// </summary>
    private static bool Matches(string name, string query)
    {
        const string edge = @"^|[\s(\[\-_.]";   // the start of the name, or a separator in it
        string words = string.Join(@"[\s(\[\-_.]*", query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Regex.Escape));
        return words.Length > 0 && Regex.IsMatch(name, @"(?i)(?:" + edge + @")(?:" + words + @")");
    }

    /// <summary>What the search field says: the list is cut down to the apps it is found in, from the top again.</summary>
    private void Search(string text)
    {
        if (!_open || _closing || _mode != SheetMode.Add || text == _query) return;
        _query = text;
        _hover = _hoverLetter = -1;
        _scroll = _scrollTarget = 0;
        lock (_gate)
        {
            Fill(_listed, freshList: false);
            StartReaderNoLock();   // what came into view by this may not have been read yet
        }
        if (_popIndex >= 0) _popIndex = -1;
        Render();
        _pump.RequestFrame();
        int of = _listed.Count;
        Log.Info(text.Length > 0 ? $"app sheet: looking for '{text}': {_tiles.Count} of {of}" : $"app sheet: nothing is looked for any more, {of} listed");
    }

    /// <summary>Enter in the search field: the first app found that is not kept yet is put on the dock, as a click on it would.</summary>
    private void TakeFirst()
    {
        if (!_open || _closing || _mode != SheetMode.Add) return;
        int first = -1;
        for (int i = 0; i < _tiles.Count && i < 16; i++)
            if (_tiles[i].Where is null) { first = i; break; }
        if (first < 0) return;
        Tile tile = _tiles[first];
        if (tile.Read.Unread && !ReadNow(tile)) return;
        if (tile.Failed || tile.Info is null || tile.Where == AppGroup.Dock) return;
        _dock.Pin(tile.App.Target, tile.App.Name, AppGroup.Dock);
        Log.Info($"app sheet: pinned '{tile.App.Name}'");
        Mark(tile);
        Pop(first);
    }

    /// <summary>A letter of the index: the list goes to where its apps begin.</summary>
    private void Jump(int letter)
    {
        if (letter < 0 || letter >= _index.Count) return;
        _scrollTarget = Math.Clamp(_index[letter].First / _columns * _pitchY, 0, MaxScroll);
        TrackFocus();
        _pump.RequestFrame();
        Log.Info($"app sheet: to the letter '{_index[letter].Letter}'");
    }

    /// <summary>Development aid: what the search field is to say, as if typed in (<c>--poke ptype:sap</c>).</summary>
    public string TypeSearch(string text)
    {
        if (!_open || _closing) return "the sheet is not up";
        if (_search.Text != text) _search.Text = text;   // said to the field; the field tells the sheet
        return $"app sheet: looking for '{_query}': {_tiles.Count} of {_listed.Count} listed";
    }

    /// <summary>Development aid: a letter of the index to go to (<c>--poke pletter:Q</c>).</summary>
    public string JumpToLetter(string letter)
    {
        if (!_open || _closing) return "the sheet is not up";
        letter = letter.Trim().ToUpperInvariant();
        int at = _index.FindIndex(entry => entry.Letter.ToString() == letter);
        if (at < 0) return $"app sheet: no apps under '{letter}' (the index has {string.Join("", _index.Select(entry => entry.Letter == '#' ? "#" : entry.Letter.ToString()))})";
        Jump(at);
        return $"app sheet: to the letter '{letter}', from tile {_index[at].First} ('{_tiles[_index[at].First].App.Name}'), scroll target {_scrollTarget:F0} of {MaxScroll:F0}";
    }

    /// <summary>Shows an entry that has been read.</summary>
    private void Adopt(Tile tile, Entry entry)
    {
        if (!ReferenceEquals(tile.Read, entry))
        {
            // Read twice (a click before the reader got to the entry): the earlier picture is not shown anywhere else.
            tile.Read.Icon?.Dispose();
            tile.Read = entry;
        }
        Mark(tile);
    }

    /// <summary>Says where the app is kept, as far as that is known, and whether it is running.</summary>
    private void Mark(Tile tile)
    {
        tile.Where = _dock.GroupOf(tile.Info?.Key ?? "", tile.App.Target);
        tile.Running = tile.Info is not null && _dock.IsRunning(tile.Info.Key);
    }

    /// <summary>Tells the reader where to start once the scroll settles: the first tile that will be in view.</summary>
    private void TrackFocus()
    {
        int row = Math.Clamp((int)MathF.Round(_scrollTarget / _pitchY), 0, Math.Max(0, Rows - 1));
        lock (_gate) _focus = row * _columns;
    }

    // ---------------------------------------------------------------- layout

    /// <summary>
    /// Sizes the sheet for the monitor and the dock: as wide as the screen allows, with as many rows as fit above the
    /// dock. A sheet that lists <paramref name="count"/> apps only takes the rows they fill. The adding sheet (count
    /// below zero) is wider than the others — it has the whole Start menu to show — and keeps room on its right for
    /// the letters the list goes by.
    /// </summary>
    private void Place(int count = -1)
    {
        Rectangle work = _dock.WorkArea, dock = _dock.DockBounds;
        bool vertical = dock.Height > work.Height / 2;   // dock on the left or right edge: full height is free
        bool adding = count < 0;
        _window.SetBounds(work.Left, work.Top, 64, 64);
        _dpi = _window.DpiScale;
        float s = _dpi;
        _margin = Margin * s;
        _tileW = TileW * s;
        _tileH = TileH * s;
        _pitchX = (TileW + TileGapX) * s;
        _pitchY = (TileH + TileGapY) * s;
        _iconSize = IconSize * s;

        float width = MathF.Min((adding ? WideSheetW : SheetW) * s, work.Width - 2 * _margin - 12 * s);
        float inside = width - 2 * SidePad * s - (adding ? (IndexW + 6) * s : 10 * s);
        _columns = Math.Max(1, (int)((inside + TileGapX * s) / _pitchX));
        _gridW = _columns * _pitchX - TileGapX * s;

        float available = vertical ? work.Height : dock.Top - work.Top - DockGap * s;
        float maxSheetH = Math.Max(3 * _pitchY + HeaderH * s, available - 2 * _margin);
        int fit = Math.Clamp((int)((maxSheetH - HeaderH * s - SidePad * s + TileGapY * s) / _pitchY), 3, 9);
        int rows = count < 0 ? fit : Math.Clamp((int)MathF.Ceiling(count / (float)_columns), 1, fit);
        float height = HeaderH * s + rows * _pitchY - TileGapY * s + SidePad * s;

        float windowW = (float)Math.Ceiling(width + 2 * _margin), windowH = (float)Math.Ceiling(height + 2 * _margin);
        float x = Math.Clamp(dock.Left + dock.Width / 2f - windowW / 2f, work.Left, Math.Max(work.Left, work.Right - windowW));
        float y = vertical ? work.Top + (work.Height - windowH) / 2f : Math.Max(work.Top - _margin, dock.Top - DockGap * s - windowH);
        _window.SetBounds((int)MathF.Round(x), (int)MathF.Round(y), (int)windowW, (int)windowH);

        _sheetRect = new RectangleF(_margin, _margin, width, height);
        _gridLeft = _margin + SidePad * s + (inside - _gridW) / 2f;
        _gridTop = _margin + HeaderH * s;
        _viewportH = height - HeaderH * s - SidePad * s;
        _viewport = new RectangleF(_gridLeft - 8 * s, _gridTop, _gridW + 16 * s, _viewportH);
        _closeButton = new RectangleF(_sheetRect.Right - (SidePad + 24) * s, _sheetRect.Top + (HeaderH - 24) * s / 2f, 24 * s, 24 * s);
        // Where the adding sheet's search field lies, and its strip of letters.
        float searchW = MathF.Min(SearchW * s, MathF.Max(140 * s, width - (SearchX + 300 + 64) * s));
        _searchRect = new RectangleF(_sheetRect.Left + SearchX * s, _sheetRect.Top + (HeaderH - SearchH) * s / 2f, searchW, SearchH * s);
        _indexRect = adding ? new RectangleF(_sheetRect.Right - (SidePad + IndexW) * s, _gridTop, IndexW * s, _viewportH) : RectangleF.Empty;
    }

    private void EnsureFonts()
    {
        if (_titleFont is not null) return;
        _titleFont = _dock.CreateFont("添加到程序坞", 13.5f, FontStyle.Bold);
        _hintFont = _dock.CreateFont("点击图标即可添加", 10f);
        _noteFont = _dock.CreateFont("正在读取应用列表", 11.5f);
        _labelLatin = _dock.CreateFont("Label", 10f);
        _labelCjk = _dock.CreateFont("标签", 10f);
        _tipLatin = _dock.CreateFont("Tooltip", 11f);
        _tipCjk = _dock.CreateFont("提示", 11f);
        _searchFont = _dock.CreateFont("搜索", 11.5f);
        _letterFont = _dock.CreateFont("A", 10.5f);
    }

    private Font LabelFont(string text) => text.Any(c => c >= 0x2E80) ? _labelCjk! : _labelLatin!;
    private Font TipFont(string text) => text.Any(c => c >= 0x2E80) ? _tipCjk! : _tipLatin!;

    private RectangleF TileRect(int index)
    {
        int row = index / _columns, column = index % _columns;
        return new RectangleF(_gridLeft + column * _pitchX, _gridTop + row * _pitchY - _scroll, _tileW, _tileH);
    }

    /// <summary>What is under the pointer: a tile index, <see cref="CloseButtonHover"/>, or -1.</summary>
    private int HitTest(Point p)
    {
        if (_closeButton.Contains(p)) return CloseButtonHover;
        if (_indexRect.Contains(p)) return -1;   // the letters there are asked for apart (see LetterAt)
        if (!_viewport.Contains(p)) return -1;
        int row = (int)MathF.Floor((p.Y - _gridTop + _scroll) / _pitchY);
        int column = (int)MathF.Floor((p.X - _gridLeft) / _pitchX);
        if (row < 0 || column < 0 || column >= _columns) return -1;
        int index = row * _columns + column;
        return index < _tiles.Count ? index : -1;
    }

    /// <summary>The letter of the index under the pointer, or -1.</summary>
    private int LetterAt(Point p)
    {
        if (!_indexRect.Contains(p) || _letterStep <= 0) return -1;
        int letter = (int)MathF.Floor((p.Y - _indexRect.Top) / _letterStep);
        return letter < _index.Count ? letter : -1;
    }

    // ---------------------------------------------------------------- input

    private nint? OnMessage(uint msg, nint wParam, nint lParam)
    {
        switch (msg)
        {
            case WM_APP.Frame: OnFrame(); return 0;
            case WM_APP.PickerApps: OnApps(wParam); return 0;
            case WM_APP.PickerIcons: OnIcons(wParam); return 0;
            case WM.COPYDATA when Marshal.ReadIntPtr(lParam) == (nint)1:
                // Development aid: "save a picture of yourself". Answered from a posted message: compositing asks the
                // shell for the wallpaper, and the shell cannot be called while a sent message is being dispatched.
                _picturePrefix = Marshal.PtrToStringUni(Marshal.ReadIntPtr(lParam, 2 * IntPtr.Size)) ?? "";
                Win32.PostMessageW(_window.Handle, WM_APP.PickerSnapshot, 0, 0);
                return 1;
            case WM_APP.PickerSnapshot: SnapshotTo(_picturePrefix); return 0;
            case WM.TIMER when (int)wParam == (int)TimerId.Close:
                Win32.KillTimer(_window.Handle, wParam);
                // The pointer is on the search field, or somebody is typing in it: the sheet is in use still.
                if (_search.Visible && (_search.Focused || _search.UnderPointer())) return 0;
                Close();
                return 0;
            case WM.MOUSEMOVE: OnMouseMove(LayeredWindow.MousePoint(lParam), (wParam & 0x0001) != 0); return 0;
            case WM.MOUSELEAVE: OnMouseLeave(); return 0;
            case WM.LBUTTONDOWN:
                _dragging = true;
                _dragMoved = false;
                _dragStartY = LayeredWindow.MousePoint(lParam).Y;
                _dragStartScroll = _scrollTarget;
                Win32.KillTimer(_window.Handle, (nint)TimerId.Close);
                Win32.SetCapture(_window.Handle);
                return 0;
            case WM.LBUTTONUP:
                if (_dragging)
                {
                    bool click = !_dragMoved;   // read before the capture goes: that resets it (see WM.CAPTURECHANGED)
                    _dragging = false;
                    Win32.ReleaseCapture();
                    if (click) Pick(LayeredWindow.MousePoint(lParam));
                }
                return 0;
            case WM.CAPTURECHANGED:
                // The letting go is taken from the sheet (another window of ours took the pointer, say): the press is
                // over, and is not a click. Without this the sheet kept believing the button was down, and every click
                // that followed only ended that press.
                _dragging = false;
                _dragMoved = false;
                return 0;
            case WM.RBUTTONUP:
                // On a tile the button means something; anywhere else it closes the sheet.
                if (OnRightClick(LayeredWindow.MousePoint(lParam))) return 0;
                Close(); return 0;
            case WM.MBUTTONUP: Close(); return 0;
            case WM.MOUSEWHEEL:
                TurnWheel((short)((long)lParam >> 16));
                return 0;
        }
        return null;
    }

    /// <summary>A wheel notch moves three rows, in the direction the wheel turned (up = towards the beginning).</summary>
    private void TurnWheel(int delta)
    {
        Win32.KillTimer(_window.Handle, (nint)TimerId.Close);   // being scrolled means it is in use
        _scrollTarget = Math.Clamp(_scrollTarget - Math.Sign(delta) * 3 * _pitchY, 0, MaxScroll);
        TrackFocus();
        _pump.RequestFrame();
    }

    /// <summary>The pointer moved over the search field: the sheet is in use, and no tile is hovered.</summary>
    private void PointerOnSearch()
    {
        Win32.KillTimer(_window.Handle, (nint)TimerId.Close);
        if (_hover == -1 && _hoverLetter == -1) return;
        _hover = _hoverLetter = -1;
        if (_open && !_closing) Render();
    }

    private void OnMouseMove(Point p, bool button)
    {
        Win32.KillTimer(_window.Handle, (nint)TimerId.Close);
        if (_dragging)
        {
            // The button let go without the sheet being told (a menu took the release, say): the press is over, and no click.
            if (!button) { _dragging = false; Win32.ReleaseCapture(); }
            else
            {
                int travel = _dragStartY - p.Y;
                if (Math.Abs(travel) >= DragThreshold * _dpi) _dragMoved = true;
                if (_dragMoved)
                {
                    _scroll = _scrollTarget = Math.Clamp(_dragStartScroll + travel, 0, MaxScroll);
                    TrackFocus();
                    if (_open && !_closing) Render();
                }
                return;
            }
        }
        int hover = button ? -1 : HitTest(p);
        int letter = hover < 0 ? LetterAt(p) : -1;
        if (hover == _hover && letter == _hoverLetter) return;
        _hover = hover;
        _hoverLetter = letter;
        if (_open && !_closing) Render();
    }

    private void OnMouseLeave()
    {
        // Like a menu: going elsewhere dismisses it, after a short grace so a slip of the pointer does not.
        // (Automated tests set GLASSDOCK_TEST_HOLD=1 so that the real pointer cannot close the sheet under them.)
        if (_menuOpen || _dragging || !_open || _closing || Environment.GetEnvironmentVariable("GLASSDOCK_TEST_HOLD") == "1") return;
        Win32.SetTimer(_window.Handle, (nint)TimerId.Close, CloseGraceMs, 0);
        if (_hover != -1) { _hover = -1; Render(); }
    }

    /// <summary>A short grow-and-shrink of a tile, to answer a click.</summary>
    private void Pop(int index)
    {
        _popIndex = index;
        _popStart = _clock.Elapsed.TotalSeconds;
        Render();
        _pump.RequestFrame();
    }

    /// <summary>Reads an entry on the spot, for a click that came before the reader got to it. False when the entry is unusable.</summary>
    private bool ReadNow(Tile tile)
    {
        Entry entry = ReadEntry(tile.App);
        lock (_gate) { _known[tile.App.Target] = entry; Adopt(tile, entry); }
        if (!tile.Failed) return true;
        _tiles.Remove(tile);
        _hover = -1;
        Render();
        return false;
    }

    /// <summary>Right-click on a tile: keep the app in the sheet (adding mode), offer to move or remove it (more apps), or open its menu as on the dock (running apps).</summary>
    private bool OnRightClick(Point p)
    {
        int index = HitTest(p);
        if (index < 0) return false;
        Tile tile = _tiles[index];
        if (_mode == SheetMode.Add)
        {
            if ((tile.Read.Unread && !ReadNow(tile)) || tile.Where == AppGroup.More) return true;
            _dock.Pin(tile.App.Target, tile.App.Name, AppGroup.More);
            Log.Info($"app sheet: kept '{tile.App.Name}' in more apps");
            Mark(tile);
            Pop(index);
            return true;
        }

        // The menu of an app. While it is up the pointer may well leave the sheet, which must not close under it.
        _menuOpen = true;
        Win32.KillTimer(_window.Handle, (nint)TimerId.Close);
        try
        {
            if (_mode == SheetMode.Running) _dock.ShowFoldedItemMenu(_window.Handle, tile.App.Target);
            else _dock.ShowMoreItemMenu(_window.Handle, tile.App.Target);
        }
        finally { _menuOpen = false; }
        if (!_open || _closing) return true;
        // The app may have moved to the dock or been dropped: take the list from the dock again. (The running sheet
        // is told by the dock itself whenever its apps change.)
        if (_mode == SheetMode.More) { lock (_gate) { _kept = _dock.MoreApps(); Fill(_kept, freshList: false); } }
        _hover = -1;
        Render();
        _pump.RequestFrame();
        return true;
    }

    private void Pick(Point p)
    {
        int index = HitTest(p);
        if (index == CloseButtonHover) { Close(); return; }
        if (index < 0) { Jump(LetterAt(p)); return; }   // a letter of the index, or nothing
        Tile tile = _tiles[index];
        if (tile.Read.Unread && !ReadNow(tile)) return;
        if (tile.Failed) return;

        if (_mode == SheetMode.More)
        {
            Log.Info($"app sheet: opening '{tile.App.Name}'");
            Pop(index);
            _dock.OpenFromMore(tile.App.Target);
            Close();
            return;
        }
        if (_mode == SheetMode.Running)
        {
            Log.Info($"app sheet: switching to '{tile.App.Name}'");
            _dock.OpenFolded(tile.App.Target);
            Close();
            return;
        }
        // A click keeps the app on the dock; one that is kept in the sheet moves here.
        if (tile.Info is null || tile.Where == AppGroup.Dock) return;
        _dock.Pin(tile.App.Target, tile.App.Name, AppGroup.Dock);
        Log.Info($"app sheet: pinned '{tile.App.Name}'");
        Mark(tile);
        Pop(index);
    }

    // ---------------------------------------------------------------- animation & drawing

    private void OnFrame()
    {
        double now = _clock.Elapsed.TotalSeconds;
        float dt = _lastFrame < 0 ? 1f / 60 : (float)Math.Clamp(now - _lastFrame, 0.001, 0.1);
        _lastFrame = now;
        float kFade = 1 - MathF.Exp(-dt / FadeTau), kScroll = 1 - MathF.Exp(-dt / ScrollTau);
        bool more = false;
        more |= Approach(ref _fade, _closing ? 0f : 1f, kFade, 0.004f);
        more |= Approach(ref _scroll, _scrollTarget, kScroll, 0.5f);
        if (_popIndex >= 0)
        {
            if (now - _popStart < PopSeconds) more = true; else _popIndex = -1;
        }
        // The search field's window comes once the sheet has faded in, so that it does not jump ahead of it.
        if (!_searchShown && !_closing && _fade >= 0.999f && _mode == SheetMode.Add) { _searchShown = true; ShowSearch(); }
        if (_open) Render();
        _pump.FrameHandled(more);
        if (_closing && !more) FinishClose();
    }

    private static bool Approach(ref float value, float target, float k, float epsilon)
    {
        if (MathF.Abs(target - value) <= epsilon) { value = target; return false; }
        value += (target - value) * k;
        return true;
    }

    private void Render()
    {
        if (_sheet is null) return;
        using var g = _window.BeginDraw(InterpolationMode.Bilinear);
        g.DrawImageUnscaled(_sheet, 0, 0);

        bool adding = _mode == SheetMode.Add;
        bool dark = _dock.DarkTheme;
        int a = (int)Math.Clamp(_fade * 255, 0, 255);
        var text = Color.FromArgb(a, dark ? Color.White : Color.FromArgb(26, 28, 32));
        var faint = Color.FromArgb(a * 78 / 100, dark ? Color.White : Color.FromArgb(26, 28, 32));
        var glass = Color.FromArgb(a * 24 / 100, Color.White);

        // Header: title, a hint, and the close button.
        using (var titleBrush = new SolidBrush(text))
        {
            var titleBox = new RectangleF(_sheetRect.Left + SidePad * _dpi, _sheetRect.Top, _sheetRect.Width * 0.5f, HeaderH * _dpi);
            g.DrawString(_mode switch
            {
                SheetMode.Add => "添加应用",
                SheetMode.More => "更多应用",
                _ => "运行中的应用",
            }, _titleFont!, titleBrush, titleBox, _plain);
        }
        using (var hintBrush = new SolidBrush(faint))
        {
            var hintBox = new RectangleF(MathF.Max(_searchRect.Right + 16 * _dpi, _sheetRect.Left + SidePad * _dpi + _sheetRect.Width * 0.34f), _sheetRect.Top,
                _closeButton.Left - 16 * _dpi - MathF.Max(_searchRect.Right + 16 * _dpi, _sheetRect.Left + SidePad * _dpi + _sheetRect.Width * 0.34f), HeaderH * _dpi);
            using var rightAligned = new StringFormat(_plain) { Alignment = StringAlignment.Far };
            g.DrawString(_mode switch
            {
                SheetMode.Add => _query.Length > 0 ? $"找到 {_tiles.Count} 个 · 回车放到程序坞 · Esc 清空" : "点击放到程序坞 · 右键放到更多应用 · 鼠标移开或点 ✕ 关闭",
                SheetMode.More => "点击打开 · 右键管理 · 鼠标移开或点 ✕ 关闭",
                _ => "程序坞放不下的运行中的应用 · 点击切换到 · 右键更多",
            }, _hintFont!, hintBrush, hintBox, rightAligned);
        }
        if (adding) DrawSearchField(g, a);
        if (_hover == CloseButtonHover)
        {
            using var ring = Imaging.RoundedRect(_closeButton, _closeButton.Width / 2f);
            g.FillPath(new SolidBrush(glass), ring);
        }
        using (var pen = new Pen(text, 1.6f * _dpi) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            float r = 4.6f * _dpi;
            (float cx, float cy) = (_closeButton.Left + _closeButton.Width / 2f, _closeButton.Top + _closeButton.Height / 2f);
            g.DrawLine(pen, cx - r, cy - r, cx + r, cy + r);
            g.DrawLine(pen, cx + r, cy - r, cx - r, cy + r);
        }

        if (_tiles.Count == 0)
        {
            using var brush = new SolidBrush(faint);
            var box = new RectangleF(_sheetRect.Left, _gridTop, _sheetRect.Width, _viewportH);
            g.DrawString(_mode switch
            {
                SheetMode.Add => _query.Length > 0 ? $"没有找到“{_query}”\n换个说法试试，或按 Esc 清空" : _listing ? "正在读取应用列表…" : "没有读到应用列表。可以用右键菜单里的「添加文件或快捷方式…」手动选择。",
                SheetMode.More => "还没有放到“更多应用”的应用。\n右键程序坞 → “添加应用…”，在面板里对应用点右键，就会放到这里。",
                _ => "没有在等待的应用。",
            }, _noteFont!, brush, box, _note);
        }
        else
        {
            g.SetClip(_viewport);
            for (int i = 0; i < _tiles.Count; i++)
            {
                RectangleF rect = TileRect(i);
                if (rect.Bottom < _viewport.Top - 4 || rect.Top > _viewport.Bottom + 4) continue;
                DrawTile(g, _tiles[i], rect, i == _hover, i == _popIndex, text, glass);
            }
            g.ResetClip();
            DrawScrollBar(g, text, dark);
            if (adding) DrawIndex(g, text, glass);
            DrawTooltip(g, text);
        }
        _window.Present((byte)a);
    }

    private static SearchColours SearchColours(bool dark) => dark
        ? new(Color.FromArgb(255, 255, 255), Color.FromArgb(46, 48, 54), Color.FromArgb(92, 94, 102), Color.FromArgb(170, 172, 178))
        : new(Color.FromArgb(26, 28, 32), Color.FromArgb(248, 248, 250), Color.FromArgb(214, 214, 218), Color.FromArgb(138, 140, 146));

    /// <summary>The search field as the sheet draws it: the field's own window lies over it while the sheet is up; a picture shows this alone.</summary>
    private void DrawSearchField(Graphics g, int alpha)
    {
        float s = _dpi;
        SearchColours colours = SearchColours(_dock.DarkTheme);
        int of;
        lock (_gate) of = _listed.Count;
        bool looking = _query.Length > 0;
        using var shape = Imaging.RoundedRect(_searchRect, SearchRadius * s);
        using (var fill = new SolidBrush(Color.FromArgb(alpha, colours.Back))) g.FillPath(fill, shape);
        using (var edge = new Pen(Color.FromArgb(alpha, colours.Border), MathF.Max(1f, s))) g.DrawPath(edge, shape);
        float r = 4.2f * s, cx = _searchRect.Left + 14 * s, cy = _searchRect.Top + _searchRect.Height / 2f;
        using (var pen = new Pen(Color.FromArgb(alpha, colours.Quiet), MathF.Max(1.4f, 1.5f * s)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            g.DrawEllipse(pen, cx - r, cy - r, 2 * r, 2 * r);
            g.DrawLine(pen, cx + r * 0.72f, cy + r * 0.72f, cx + r * 1.8f, cy + r * 1.8f);
        }
        string said = looking ? _query : of > 0 ? $"搜索 · 共 {of} 个应用" : "搜索应用";
        var box = new RectangleF(_searchRect.Left + 30 * s, _searchRect.Top, _searchRect.Width - 40 * s, _searchRect.Height);
        using var format = new StringFormat(_plain) { Trimming = StringTrimming.EllipsisCharacter };
        using var brush = new SolidBrush(Color.FromArgb(alpha, looking ? colours.Text : colours.Quiet));
        g.DrawString(said, _searchFont!, brush, box, format);
    }

    /// <summary>The search field's window, over the field the sheet draws. Should it not come up, the sheet goes on without it.</summary>
    private void ShowSearch()
    {
        try
        {
            int of;
            lock (_gate) of = _listed.Count;
            _search.Placeholder = of > 0 ? $"搜索 · 共 {of} 个应用" : "搜索应用";
            var bounds = new Rectangle(_window.Bounds.Left + (int)MathF.Round(_searchRect.Left), _window.Bounds.Top + (int)MathF.Round(_searchRect.Top),
                (int)MathF.Round(_searchRect.Width), (int)MathF.Round(_searchRect.Height));
            _search.Show(bounds, _window.Handle, _searchFont!, _searchFont!, SearchColours(_dock.DarkTheme), SearchRadius, _dpi);
        }
        catch (Exception ex) { Log.Error($"app sheet: the search field could not be shown: {ex.Message}"); }
    }

    /// <param name="glass">Colour of the hover highlight.</param>
    private void DrawTile(Graphics g, Tile tile, RectangleF rect, bool hovered, bool popping, Color text, Color glass)
    {
        float s = _dpi;
        // In the adding sheet an app that is kept somewhere is shown, but quietly: it can only be moved, not added.
        bool kept = _mode == SheetMode.Add && tile.Where is not null;
        if (hovered && !kept)
        {
            using var path = Imaging.RoundedRect(new RectangleF(rect.X - 6 * s, rect.Y - 4 * s, rect.Width + 12 * s, rect.Height + 8 * s), 14 * s);
            g.FillPath(new SolidBrush(glass), path);
        }

        string name = tile.App.Name;
        float size = _iconSize;
        if (popping)
        {
            float t = (float)((_clock.Elapsed.TotalSeconds - _popStart) / PopSeconds);
            size *= 1f + 0.18f * MathF.Sin(MathF.PI * t);
        }
        var iconRect = new RectangleF(rect.Left + (rect.Width - size) / 2f, rect.Top + (_iconSize - size) / 2f, size, size);
        if (tile.Icon is { } icon)
            if (kept) Imaging.DrawSubpixel(g, icon, iconRect, new RectangleF(0, 0, icon.Width, icon.Height), _dim);
            else g.DrawImage(icon, iconRect);
        else
        {
            // Not read yet: a quiet lettered tile stands in.
            using var shape = Imaging.Squircle(iconRect);
            using var fill = new LinearGradientBrush(iconRect, Color.FromArgb(235, 226, 228, 232), Color.FromArgb(235, 206, 209, 214), LinearGradientMode.Vertical);
            g.FillPath(fill, shape);
            using var font = _dock.CreateFont(name, IconSize * 0.5f);
            using var brush = new SolidBrush(Color.FromArgb(200, 96, 100, 108));
            g.DrawString(name.Length > 0 ? name[..1] : "?", font, brush, iconRect, _centered);
        }

        var labelBox = new RectangleF(rect.Left, rect.Top + _iconSize + 5 * s, rect.Width, LabelH * s);
        using (var label = new SolidBrush(kept ? Color.FromArgb(text.A * 55 / 100, text) : text))
            g.DrawString(name, LabelFont(name), label, labelBox, _centered);

        (float cx, float cy) = (iconRect.Right - 3 * s, iconRect.Bottom - 3 * s);
        float radius = 8.5f * s;
        if (kept && tile.Where == AppGroup.Dock)
        {
            // A small blue check at the corner of the icon: "already on the dock".
            using var badge = new SolidBrush(Color.FromArgb(text.A, 0, 120, 215));
            g.FillEllipse(badge, cx - radius, cy - radius, 2 * radius, 2 * radius);
            using var pen = new Pen(Color.FromArgb(text.A, Color.White), 1.9f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLine(pen, cx - 3.6f * s, cy + 0.2f * s, cx - 0.8f * s, cy + 3.0f * s);
            g.DrawLine(pen, cx - 0.8f * s, cy + 3.0f * s, cx + 4.0f * s, cy - 3.2f * s);
        }
        else if (kept && tile.Where == AppGroup.More)
        {
            // A small grid at the corner of the icon: "kept in more apps".
            using var badge = new SolidBrush(Color.FromArgb(text.A, 96, 104, 120));
            g.FillEllipse(badge, cx - radius, cy - radius, 2 * radius, 2 * radius);
            using var dots = new SolidBrush(Color.FromArgb(text.A, Color.White));
            float cell = 2.5f * s, pitch = 3.9f * s;
            for (int row = 0; row < 2; row++)
                for (int column = 0; column < 2; column++)
                    g.FillRectangle(dots, cx - pitch / 2 - cell + column * pitch, cy - pitch / 2 - cell + row * pitch, cell, cell);
        }
        else if (tile.Running)
        {
            // Running: the same small light as on the dock, under the icon's corner.
            using var light = new SolidBrush(Color.FromArgb(text.A * 70 / 100, _dock.DarkTheme ? Color.White : Color.FromArgb(20, 24, 32)));
            float dot = 7 * s;
            g.FillEllipse(light, cx - dot / 2, cy - dot / 2, dot, dot);
        }
    }

    /// <summary>Plain to see: the list goes on further than it shows. At the right edge of the sheet, under the close button's side.</summary>
    private void DrawScrollBar(Graphics g, Color tint, bool dark)
    {
        float content = Rows * _pitchY - (_pitchY - _tileH);
        if (content <= _viewportH + 1) return;
        float s = _dpi, width = 5 * s;
        float trackX = _sheetRect.Right - 11 * s;
        float thumb = MathF.Max(36 * s, _viewportH * _viewportH / content);
        float travel = _viewportH - thumb;
        float y = _viewport.Top + (MaxScroll > 0 ? _scroll / MaxScroll * travel : 0);
        using var track = new SolidBrush(Color.FromArgb(tint.A * 16 / 100, tint));
        using var knob = new SolidBrush(Color.FromArgb(tint.A * (dark ? 62 : 48) / 100, tint));
        using var trackShape = Imaging.RoundedRect(new RectangleF(trackX, _viewport.Top, width, _viewportH), width / 2);
        using var knobShape = Imaging.RoundedRect(new RectangleF(trackX, y, width, thumb), width / 2);
        g.FillPath(track, trackShape);
        g.FillPath(knob, knobShape);
    }

    /// <summary>The letters the list goes by, on the right of the adding sheet: the one in view stands out, a click on one takes the list there.</summary>
    private void DrawIndex(Graphics g, Color text, Color glass)
    {
        if (_index.Count < 2 || _letterStep <= 0) return;
        // Which letter is at the top of the view.
        int first = (int)MathF.Floor(_scroll / _pitchY) * _columns;
        int current = 0;
        for (int i = 0; i < _index.Count; i++) if (_index[i].First <= first) current = i;
        for (int i = 0; i < _index.Count; i++)
        {
            var slot = new RectangleF(_indexRect.Left, _indexRect.Top + i * _letterStep, _indexRect.Width, _letterStep);
            if (i == _hoverLetter)
            {
                using var light = Imaging.RoundedRect(new RectangleF(slot.Left + 1 * _dpi, slot.Top + 1 * _dpi, slot.Width - 2 * _dpi, slot.Height - 2 * _dpi), 5 * _dpi);
                using var fill = new SolidBrush(glass);
                g.FillPath(fill, light);
            }
            char letter = _index[i].Letter;
            using var ink = new SolidBrush(i == current ? text : Color.FromArgb(text.A * 68 / 100, text));
            g.DrawString(letter == '#' ? "#" : letter.ToString(), _letterFont!, ink, slot, _centered);
        }
    }

    /// <summary>The full name of the hovered entry whenever the label under the icon had to be cut short.</summary>
    private void DrawTooltip(Graphics g, Color text)
    {
        if (_hover < 0 || _hover >= _tiles.Count) return;
        string name = _tiles[_hover].App.Name;
        Font font = TipFont(name);
        SizeF measured = g.MeasureString(name, font, new PointF(0, 0), _plain);
        if (measured.Width <= _tileW - 4) return;
        float padX = 11 * _dpi, height = 28 * _dpi;
        RectangleF tile = TileRect(_hover);
        float w = Math.Min(measured.Width + 2 * padX, _sheetRect.Width - 16 * _dpi);
        float x = Math.Clamp(tile.Left + tile.Width / 2f - w / 2f, _sheetRect.Left + 8 * _dpi, _sheetRect.Right - 8 * _dpi - w);
        // Above the tile; directly under it when that would run into the header.
        float y = tile.Top - height - 6 * _dpi >= _gridTop ? tile.Top - height - 6 * _dpi : Math.Min(tile.Bottom + 6 * _dpi, _viewport.Bottom - height);
        var box = new RectangleF(x, y, w, height);
        using var path = Imaging.RoundedRect(box, height / 2f);
        using var back = new SolidBrush(Color.FromArgb(text.A * 92 / 100, 22, 24, 28));
        g.FillPath(back, path);
        using var front = new SolidBrush(Color.FromArgb(text.A, Color.White));
        g.DrawString(name, font, front, box, _centered);
    }

    private static ImageAttributes Faded(float alpha)
    {
        var attributes = new ImageAttributes();
        attributes.SetColorMatrix(new ColorMatrix { Matrix33 = alpha });
        return attributes;
    }

    // ---------------------------------------------------------------- diagnostics

    /// <summary>Saves the sheet's surface, alone and composited over the wallpaper around it.</summary>
    private void SavePictures(string prefix)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(prefix))!);
        using (var image = _window.Snapshot()) image.Save(prefix + ".png", ImageFormat.Png);
        Rectangle bounds = _window.Bounds;
        using (var scene = _dock.RenderWallpaper(bounds))
        {
            using var g = Graphics.FromImage(scene);
            using var image = _window.Snapshot();
            g.DrawImage(image, 0, 0, bounds.Width, bounds.Height);
            scene.Save(prefix + "-composite.png", ImageFormat.Png);
        }
    }

    /// <summary>Development aid: answers the "save a picture of yourself" request of a running dock.</summary>
    private void SnapshotTo(string prefix)
    {
        if (!_open || prefix.Length == 0) return;
        Render();
        SavePictures(prefix);
        Log.Info($"app sheet: {Name(_mode)} snapshot {_tiles.Count} entries, {_tiles.Count(t => t.Info is not null)} read, {_tiles.Count(t => t.Icon is not null)} with an icon, " +
            $"{_tiles.Count(t => t.Where == AppGroup.Dock)} on the dock, {_tiles.Count(t => t.Where == AppGroup.More)} in more apps, hover {_hover}, scroll {_scroll:F0}/{MaxScroll:F0}, {_clock.ElapsedMilliseconds} ms after opening");
    }

    /// <summary>
    /// Development aid: lays the sheet out where it would appear, reads its list and every entry, and
    /// saves the surface alone and composited over the wallpaper, without showing the window. <paramref name="find"/>
    /// is what the search field would say.
    /// </summary>
    public void Preview(string prefix, int scrollRows = 0, SheetMode mode = SheetMode.Add, string find = "")
    {
        _mode = mode;
        _open = true;
        _closing = false;
        _fade = 1;
        _hover = -1;
        _hoverLetter = -1;
        _query = _mode == SheetMode.Add ? find.Trim() : "";
        lock (_gate) _matching = null;
        _clock.Restart();
        lock (_gate)
        {
            if (_mode == SheetMode.More) _kept = _dock.MoreApps();
            else if (_mode == SheetMode.Add && _catalog is null) _catalog = InstalledApps.Enumerate();
            _catalogReadAt = Environment.TickCount64;
        }
        Place(_mode == SheetMode.Add ? -1 : _mode == SheetMode.More ? _kept.Count : _dock.FoldedCount);
        // The pictures of the running apps are made at the size just laid out.
        if (_mode == SheetMode.Running) _kept = TakeFolded();
        _sheet?.Dispose();
        _sheet = _dock.BuildSheet(_window.Bounds, _sheetRect, Radius);
        EnsureFonts();
        List<InstalledApp> apps = ListingNoLock!;
        Fill(apps, freshList: _mode == SheetMode.Add);
        // A still picture should show the finished sheet, so every entry is read first, on this thread.
        foreach (Tile tile in _tiles.ToArray())
        {
            if (!tile.Read.Unread) continue;
            ReadNow(tile);
        }
        _scroll = _scrollTarget = Math.Clamp(scrollRows * _pitchY, 0, MaxScroll);
        _hover = Math.Min(_tiles.Count - 1, scrollRows * _columns + 2);
        Render();
        SavePictures(prefix);
        Log.Info($"app sheet preview ({Name(_mode)}): {_tiles.Count} tiles, unresolved {_tiles.Count(t => t.Info is null)}, without icon {_tiles.Count(t => t.Info is not null && t.Icon is null)}, " +
            $"{_tiles.Count(t => t.Where == AppGroup.Dock)} on the dock, {_tiles.Count(t => t.Where == AppGroup.More)} in more apps, running {_tiles.Count(t => t.Running)}, " +
            $"scroll {_scroll:F0}/{MaxScroll:F0}, {_columns} columns, {Rows} rows, read in {_clock.ElapsedMilliseconds} ms"
            + (_query.Length > 0 ? $"; looking for '{_query}'" : "") + $"; index {string.Join("", _index.Select(entry => entry.Letter == '#' ? "#" : entry.Letter.ToString()))}");
        _open = false;
        _query = "";
        _tiles.Clear();
        DropFolded();
        lock (_gate)
            foreach (Entry entry in _known.Values) { entry.Icon?.Dispose(); entry.Icon = null; }
    }
}
