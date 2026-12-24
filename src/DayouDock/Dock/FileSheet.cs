using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using DayouDock.Config;
using DayouDock.Items;
using DayouDock.Native;
using DayouDock.Platform;
using DayouDock.Rendering;
using Microsoft.Win32;

namespace DayouDock.Dock;

/// <summary>
/// The files sheet: what the dock's "文件" entry opens. One window over the dock with a tab per set of folders
/// (the first tab, "全部", is all of them together), the list of every file in those folders and the folders
/// below them, newest first, and a search field: what is typed cuts the list down as it is typed, Enter opens
/// the chosen row. The folders are read in the background, in batches, and what was read is kept for ten
/// minutes so that opening the sheet again is instant. Nothing is written to disk except the tabs, which live
/// in the configuration.
/// </summary>
/// <remarks>
/// The sheet's own window never takes the focus, like every window of the dock. Its search field does, once,
/// when the sheet opens (the user just clicked for it, and typing at once is the point of the sheet), and gives
/// the focus back to the window that had it when the sheet closes. The list belongs to the interface thread:
/// the reader thread only hands over batches through posted messages, and the lock (<see cref="_gate"/>) covers
/// nothing but the one request the thread is to take next. No timer is left running: the only one is the short
/// wait before a sheet the pointer left closes.
/// </remarks>
internal sealed class FileSheet : IDisposable
{
    private const float Margin = 18f;              // room around the sheet for its shadow
    private const float SidePad = 22f;
    private const float HeaderH = 60f, TabRowH = 44f, TabH = 28f, RowH = 40f;
    private const float SheetW = 860f;
    private const float SearchW = 220f, SearchH = 30f, SearchRadius = 15f;
    private const float GlyphX = 14f, GlyphSize = 20f, NameX = 44f, ColGap = 18f;
    private const float KindW = 64f, DateW = 116f, SizeW = 64f, ScrollSpace = 18f;
    private const float DockGap = 14f;
    private const float Radius = 22f;
    private const float FadeTau = 0.07f, ScrollTau = 0.08f;
    private const int MinRows = 6, MaxRows = 16, ListingRows = 12;
    private const int DragThreshold = 6;
    private const int FlushEntries = 1000, FlushMs = 150;
    private const int CloseGraceMs = 450;
    private const int PlusTab = -2;
    private static readonly TimeSpan ScanKeep = TimeSpan.FromMinutes(10);
    /// <summary>A listing older than this is read again when its tab is shown: a file saved a minute ago must be found now.</summary>
    private static readonly TimeSpan ScanFresh = TimeSpan.FromSeconds(20);

    private enum TimerId { Close = 1 }

    /// <summary>The sheet's own menu lines. Their numbers start past the dock's, so the dock never sees them.</summary>
    private enum SheetCmd : uint { Open = (uint)Cmd.FileCmdBase, ShowInFolder, CopyPath, AddCategory, AddFolders, RemoveCategory }

    /// <summary>
    /// One scan: what was read so far, and the word that it is finished (null while it runs). While the folders are
    /// read again, what comes in waits in <see cref="Fresh"/> and takes the place of <see cref="Entries"/> only when
    /// it is complete: the list on screen never goes blank for a refresh.
    /// </summary>
    private sealed class Scan
    {
        public List<FileEntry> Entries = new();
        public ScanResult? Result;
        public DateTime At = DateTime.UtcNow;
        public List<FileEntry>? Fresh;
    }

    private sealed record ScanRequest(string[] Roots, string Key, bool Refresh);

    private sealed record ScanPiece(string Key, FileEntry[]? Entries, ScanResult? Result, bool Refresh);

    private readonly DockApp _dock;
    private readonly LayeredWindow _window;
    private readonly FramePump _pump;
    private readonly Stopwatch _clock = new();
    private readonly StringFormat _plain = new() { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter };
    private readonly StringFormat _right = new() { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
    private readonly StringFormat _centre = new() { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
    private readonly SearchBox _search = new();
    private readonly List<FileCategory> _categories = new();
    private readonly Dictionary<string, Scan> _scans = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<FileEntry> _rows = new();      // the current tab's entries that match the search, newest first
    private readonly object _gate = new();                // hands the reader thread its next request
    private List<RectangleF> _tabRects = new();
    private List<FileEntry> _entries = new();             // the current tab's entries, as read
    private ScanResult? _result;                          // the current tab's scan, once finished
    private ScanRequest? _queued;
    private Thread? _reader;
    private Bitmap? _sheet;
    private RectangleF _sheetRect, _closeButton, _searchRect, _viewport, _plusRect;
    private Font? _titleFont, _hintFont, _tabFont, _rowLatin, _rowCjk, _smallLatin, _smallCjk, _noteFont, _searchFont;
    private float _dpi = 1f, _margin, _fade, _scroll, _scrollTarget, _dragStartScroll, _lastFrame = -1f;
    private int _rowH, _hover = -1, _tab, _hoverTab = -1, _dragStartY;
    private bool _open, _closing, _menuOpen, _dragging, _dragMoved, _listing, _hoverClose, _fromConfig, _disposed;
    private string _query = "", _activeKey = "", _picturePrefix = "";
    private nint _foregroundBefore;

    public FileSheet(DockApp dock)
    {
        _dock = dock;
        _window = new LayeredWindow(0, 0, 64, 64, "DayouDock.Files") { MessageHandler = OnMessage };
        _pump = new FramePump(_window.Handle);
        _search.Changed += () => Search(_search.Text.Trim());
        _search.Enter += OpenHighlighted;
        _search.Escape += Escape;
        _search.Arrow += MoveHighlight;
        _search.PointerOver += () => PointerOnSearch();
        _search.PointerLeft += OnMouseLeave;
        _search.FocusLeft += OnMouseLeave;
        _search.Wheel += TurnWheel;
    }

    // ---------------------------------------------------------------- open and close

    public void Show()
    {
        if (_disposed) return;
        if (_open) { if (!_closing) _search.TakeFocus(); return; }
        _foregroundBefore = Win32.GetForegroundWindow();
        LoadCategories();
        _window.SetBounds(_dock.WorkArea.Left, _dock.WorkArea.Top, 64, 64);   // the DPI of the monitor the sheet lands on
        _dpi = _window.DpiScale;
        _margin = Margin * _dpi;
        SelectTab(Math.Clamp(_tab, 0, _categories.Count));
        Refit();
        _window.Show();
        _open = true;
        _closing = false;
        _fade = 0;
        _clock.Restart();
        _lastFrame = -1;
        ShowSearch();
        _search.TakeFocus();
        Render();
        _pump.RequestFrame();
        Log.Info($"files sheet: opened; {_categories.Count} categor{(_categories.Count == 1 ? "y" : "ies")}, tab {_tab}, {_rows.Count} of {_entries.Count} listed{( _listing ? " (still reading)" : "")}");
    }

    public void Close()
    {
        if (!_open || _closing) return;
        _closing = true;
        KillCloseTimer();
        _search.Hide();
        _dock.TrimSoon();
        _pump.RequestFrame();   // the fade out runs on the pump; nothing asks for frames otherwise
    }

    private void FinishClose()
    {
        Log.Info($"files sheet: closed; {_rows.Count} of {_entries.Count} listed, query '{_query}'");
        _window.Hide();
        _open = false;
        _closing = false;
        _sheet?.Dispose();
        _sheet = null;
        _rows.Clear();
        _tabRects.Clear();
        _hover = _hoverTab = -1;
        _hoverClose = false;
        // Scans older than ten minutes are not worth their memory; the rest make the next opening instant.
        foreach (string key in _scans.Where(pair => DateTime.UtcNow - pair.Value.At > ScanKeep).Select(pair => pair.Key).ToList()) _scans.Remove(key);
        _window.SetBounds(0, 0, 64, 64);
        // The focus goes back to the window that had it, if it is still there. Only the search field ever took it.
        if (_foregroundBefore != 0 && Win32.IsWindow(_foregroundBefore) && Win32.GetForegroundWindow() == _search.Handle)
            Win32.SetForegroundWindow(_foregroundBefore);
        _foregroundBefore = 0;
    }

    private void Escape()
    {
        if (_search.Text.Length > 0) _search.Text = "";   // the field tells the sheet, and the list comes back
        else Close();
    }

    // ---------------------------------------------------------------- categories

    private void LoadCategories()
    {
        _categories.Clear();
        List<FileCategory> kept = _dock.FileCategories();
        if (kept.Count > 0)
        {
            _categories.AddRange(kept);
            _fromConfig = true;
            return;
        }
        _fromConfig = false;
        foreach (var (name, path) in DefaultFolders())
        {
            if (Directory.Exists(path)) _categories.Add(new FileCategory { Name = name, Folders = { path } });
        }
        Log.Info($"files sheet: {_categories.Count} default categor{(_categories.Count == 1 ? "y" : "ies")} (nothing saved yet)");
    }

    /// <summary>
    /// The tabs of a fresh installation: the three folders everyone keeps things in, wherever Windows has them.
    /// Nothing is saved until the user changes something (<see cref="Persist"/>).
    /// </summary>
    private static IEnumerable<(string Name, string Path)> DefaultFolders()
    {
        yield return ("桌面", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        yield return ("文档", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        yield return ("下载", DownloadsFolder());
    }

    private static string DownloadsFolder()
    {
        // Downloads has no SpecialFolder of its own: Windows keeps where it is in the User Shell Folders key.
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders");
        if (key?.GetValue("{374DE290-123F-4565-9164-39C4925E467B}") is string path && path.Length > 0) return Environment.ExpandEnvironmentVariables(path);
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    /// <summary>The tabs become the saved ones the first time one of them is changed; from then on every change is saved.</summary>
    private void Persist()
    {
        if (_fromConfig) return;
        List<FileCategory> kept = _dock.FileCategories();
        kept.Clear();
        kept.AddRange(_categories);
        _fromConfig = true;
    }

    private static string CategoryName(string folder)
    {
        string name = Path.GetFileName(folder.TrimEnd('\\', '/'));
        return name.Length > 0 ? name : folder;
    }

    private string[] RootsOf(int tab)
    {
        if (tab == 0)
        {
            var all = new List<string>();
            foreach (FileCategory category in _categories)
                foreach (string folder in category.Folders)
                    if (!all.Contains(folder, StringComparer.OrdinalIgnoreCase)) all.Add(folder);
            return all.ToArray();
        }
        return _categories[tab - 1].Folders.ToArray();
    }

    private void SelectTab(int tab)
    {
        _tab = Math.Clamp(tab, 0, Math.Max(0, _categories.Count));
        string[] roots = RootsOf(_tab);
        string key = FileScanner.Key(roots);
        _activeKey = key;
        if (!_scans.TryGetValue(key, out Scan? scan))
        {
            scan = new Scan();
            _scans[key] = scan;
            StartScan(roots, key, refresh: false);
        }
        else if (scan.Result is not null && scan.Fresh is null && DateTime.UtcNow - scan.At > ScanFresh)
        {
            // Read again in the background: what was saved or deleted since shows as soon as it is in; until then the old list stays.
            StartScan(roots, key, refresh: true);
        }
        _entries = scan.Entries;
        _result = scan.Result;
        _listing = scan.Result is null && roots.Length > 0;
        _hover = -1;
        _scroll = _scrollTarget = 0;
        Refilter();
        Log.Info($"files sheet: tab {_tab} ({(_tab == 0 ? "all folders" : "'" + _categories[_tab - 1].Name + "'")}), {roots.Length} root(s), {_rows.Count} of {_entries.Count} listed{(_listing ? " (still reading)" : "")}");
    }

    private void AddCategory()
    {
        List<string>? picked = ItemResolver.PickFolders(_window.Handle, "选择要列出的文件夹");
        if (picked is null || picked.Count == 0) return;
        Persist();
        var category = new FileCategory { Name = CategoryName(picked[0]) };
        foreach (string folder in picked)
            if (Directory.Exists(folder) && !category.Folders.Contains(folder, StringComparer.OrdinalIgnoreCase)) category.Folders.Add(folder);
        if (category.Folders.Count == 0) return;
        _categories.Add(category);
        _dock.SaveFiles();
        Log.Info($"files sheet: category '{category.Name}' added with {category.Folders.Count} folder(s)");
        SelectTab(_categories.Count);
        Refit();
        if (_open && !_closing) { ShowSearch(); Render(); _pump.RequestFrame(); }
    }

    private void AddFoldersTo(int tab)
    {
        if (tab < 1 || tab > _categories.Count) return;
        List<string>? picked = ItemResolver.PickFolders(_window.Handle, "添加文件夹到这个分类");
        if (picked is null || picked.Count == 0) return;
        FileCategory category = _categories[tab - 1];
        int added = 0;
        foreach (string folder in picked)
            if (Directory.Exists(folder) && !category.Folders.Contains(folder, StringComparer.OrdinalIgnoreCase)) { category.Folders.Add(folder); added++; }
        if (added == 0) return;
        _dock.SaveFiles();
        Log.Info($"files sheet: {added} folder(s) added to '{category.Name}'");
        SelectTab(tab);
        Refit();
        if (_open && !_closing) { ShowSearch(); Render(); _pump.RequestFrame(); }
    }

    private void RemoveCategory(int tab)
    {
        if (tab < 1 || tab > _categories.Count) return;
        FileCategory category = _categories[tab - 1];
        Persist();
        _categories.RemoveAt(tab - 1);
        _dock.SaveFiles();
        Log.Info($"files sheet: category '{category.Name}' removed");
        SelectTab(Math.Min(tab - 1, _categories.Count));
        Refit();
        if (_open && !_closing) { ShowSearch(); Render(); _pump.RequestFrame(); }
    }

    // ---------------------------------------------------------------- reading the folders

    private void StartScan(string[] roots, string key, bool refresh)
    {
        lock (_gate)
        {
            _queued = new ScanRequest(roots, key, refresh);
            if (_reader is null || !_reader.IsAlive)
            {
                _reader = new Thread(ReadLoop) { IsBackground = true, Name = "DayouDock.fileReader", Priority = ThreadPriority.BelowNormal };
                _reader.Start();
            }
        }
    }

    /// <summary>
    /// One thread for all scans: it takes the one request that is waiting (a newer one replaces an older one), reads
    /// that folder set, and goes to sleep for good when nothing is waiting. Batches go to the interface thread as
    /// they add up; the reader holds nothing the sheet owns.
    /// </summary>
    private void ReadLoop()
    {
        while (true)
        {
            ScanRequest? request;
            lock (_gate) { request = _queued; _queued = null; }
            if (request is null || _disposed) return;
            string key = request.Key;
            bool refresh = request.Refresh;
            var pending = new List<FileEntry>(FlushEntries);
            var clock = Stopwatch.StartNew();
            long last = 0;
            void Flush()
            {
                if (pending.Count == 0) return;
                Post(WM_APP.FilesEntries, new ScanPiece(key, pending.ToArray(), null, refresh));
                pending.Clear();
                last = clock.ElapsedMilliseconds;
            }
            try
            {
                FileScanner.Scan(request.Roots, FileScanner.MaxEntries, batch =>
                {
                    pending.AddRange(batch);
                    if (pending.Count >= FlushEntries || clock.ElapsedMilliseconds - last >= FlushMs) Flush();
                }, done => { Flush(); Post(WM_APP.FilesDone, new ScanPiece(key, null, done, refresh)); });
            }
            catch (Exception ex)
            {
                // Nothing here should throw (the reader swallows the folder errors it expects); still, the sheet must hear an end.
                Log.Error(ex);
                Post(WM_APP.FilesDone, new ScanPiece(key, null, new ScanResult(0, false, 0, clock.ElapsedMilliseconds), refresh));
            }
        }
    }

    private void OnScanPiece(nint payload, bool finished)
    {
        ScanPiece piece = Take<ScanPiece>(payload);
        if (!_scans.TryGetValue(piece.Key, out Scan? scan)) return;   // the tab is gone
        if (piece.Entries is not null)
        {
            if (piece.Refresh) scan.Fresh ??= new List<FileEntry>(scan.Entries.Count);
            (piece.Refresh ? scan.Fresh! : scan.Entries).AddRange(piece.Entries);
        }
        if (piece.Result is not null)
        {
            // A refresh swaps the whole list at once, when it is complete: never a half-empty list on screen.
            if (piece.Refresh && scan.Fresh is { } fresh) scan.Entries = fresh;
            scan.Fresh = null;
            scan.Result = piece.Result;
            scan.At = DateTime.UtcNow;
        }
        if (piece.Key != _activeKey) return;
        _result = scan.Result;
        _listing = scan.Result is null;
        Refilter(keepScroll: true);
        if (finished && piece.Result is { } result)
        {
            string scope = _tab == 0 ? "all folders" : "'" + _categories[_tab - 1].Name + "'";
            Log.Info($"files sheet: read {scope}{(piece.Refresh ? " again" : "")}: {result.Total:N0} entries in {result.Milliseconds} ms{(result.Capped ? $" (stopped at {FileScanner.MaxEntries:N0})" : "")}{(result.SkippedFolders > 0 ? $", {result.SkippedFolders} folder(s) skipped" : "")}");
        }
        if (_open && !_closing) { Render(); _pump.RequestFrame(); }
    }

    private void Search(string text)
    {
        if (!_open || _closing || text == _query) return;
        _query = text;
        Refilter();
        // With a search on, the first hit is the one Enter opens; without one, nothing is picked until a key says so.
        if (_query.Length > 0 && _rows.Count > 0) _hover = 0;
        Log.Info($"files sheet: looking for '{text}': {_rows.Count} of {_entries.Count}");
        if (!_open || _closing) return;
        Render();
        _pump.RequestFrame();
    }

    private void Refilter(bool keepScroll = false)
    {
        _rows.Clear();
        string[] terms = _query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (terms.Length == 0) _rows.AddRange(_entries);
        else foreach (FileEntry entry in _entries) if (Matches(entry, terms)) _rows.Add(entry);
        _rows.Sort(static (a, b) => b.ModifiedTicks.CompareTo(a.ModifiedTicks));
        if (!keepScroll) { _scroll = _scrollTarget = 0; _hover = -1; }
        else _scrollTarget = Math.Clamp(_scrollTarget, 0, MaxScroll);
    }

    private static bool Matches(FileEntry entry, string[] terms)
    {
        foreach (string term in terms)
            if (!entry.Path.Contains(term, StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    // ---------------------------------------------------------------- layout

    /// <summary>Sizes the sheet for the monitor and the dock, builds its glass, and puts the search field back in place.</summary>
    private void Refit()
    {
        float s = _dpi;
        Rectangle work = _dock.WorkArea, dock = _dock.DockBounds;
        bool vertical = dock.Height > work.Height / 2;
        float width = MathF.Min(SheetW * s, work.Width - 2 * _margin - 12 * s);
        float available = vertical ? work.Height : dock.Top - work.Top - DockGap * s;
        float least = (HeaderH + TabRowH + MinRows * RowH + SidePad) * s;
        float most = MathF.Max(least, available - 2 * _margin);
        int rows = _listing && _entries.Count < ListingRows ? ListingRows : Math.Clamp(_rows.Count, MinRows, MaxRows);
        float height = MathF.Min((HeaderH + TabRowH + rows * RowH + SidePad) * s, most);
        float windowW = MathF.Ceiling(width + 2 * _margin), windowH = MathF.Ceiling(height + 2 * _margin);
        float x = Math.Clamp(dock.Left + dock.Width / 2f - windowW / 2f, work.Left, MathF.Max(work.Left, work.Right - windowW));
        float y = vertical ? work.Top + (work.Height - windowH) / 2f : Math.Max(work.Top - _margin, dock.Top - DockGap * s - windowH);
        _window.SetBounds((int)MathF.Round(x), (int)MathF.Round(y), (int)windowW, (int)windowH);
        _sheetRect = new RectangleF(_margin, _margin, width, height);
        _closeButton = new RectangleF(_sheetRect.Right - (SidePad + 24) * s, _sheetRect.Top + (HeaderH - 24) * s / 2f, 24 * s, 24 * s);
        _searchRect = new RectangleF(_closeButton.Left - 16 * s - SearchW * s, _sheetRect.Top + (HeaderH - SearchH) * s / 2f, SearchW * s, SearchH * s);
        float listTop = _sheetRect.Top + (HeaderH + TabRowH) * s;
        _viewport = new RectangleF(_sheetRect.Left + SidePad * s, listTop, _sheetRect.Width - 2 * SidePad * s, _sheetRect.Bottom - SidePad * s - listTop);
        _rowH = Math.Max(1, (int)MathF.Round(RowH * s));
        BuildSheet();
        BuildFonts();
    }

    private void BuildSheet()
    {
        _sheet?.Dispose();
        _sheet = _dock.BuildSheet(_window.Bounds, _sheetRect, Radius);
    }

    private void BuildFonts()
    {
        _titleFont?.Dispose(); _hintFont?.Dispose(); _tabFont?.Dispose();
        _rowLatin?.Dispose(); _rowCjk?.Dispose(); _smallLatin?.Dispose(); _smallCjk?.Dispose(); _noteFont?.Dispose(); _searchFont?.Dispose();
        _titleFont = _dock.CreateFont("文件", 13.5f, FontStyle.Bold);
        _hintFont = _dock.CreateFont("提示", 10f);
        _tabFont = _dock.CreateFont("标签", 10.5f);
        _rowLatin = _dock.CreateFont("Label", 10.5f);
        _rowCjk = _dock.CreateFont("标签", 10.5f);
        _smallLatin = _dock.CreateFont("Label", 9.5f);
        _smallCjk = _dock.CreateFont("标签", 9.5f);
        _noteFont = _dock.CreateFont("提示", 11.5f);
        _searchFont = _dock.CreateFont("搜索", 11.5f);
    }

    private void ShowSearch()
    {
        if (_searchRect.Width <= 0) return;
        try
        {
            var bounds = new Rectangle(_window.Bounds.Left + (int)MathF.Round(_searchRect.Left), _window.Bounds.Top + (int)MathF.Round(_searchRect.Top), (int)MathF.Round(_searchRect.Width), (int)MathF.Round(_searchRect.Height));
            // No magnifier: the field is the first thing the eye goes to, and the hint line says what it is for.
            _search.Show(bounds, _window.Handle, _searchFont!, _searchFont!, SearchColours(_dock.DarkTheme), SearchRadius, _dpi, withMagnifier: false);
        }
        catch (Exception ex) { Log.Error(ex); }
    }

    private static SearchColours SearchColours(bool dark) => dark
        ? new(Color.White, Color.FromArgb(46, 48, 54), Color.FromArgb(92, 94, 102), Color.FromArgb(170, 172, 178))
        : new(Color.FromArgb(26, 28, 32), Color.FromArgb(248, 248, 250), Color.FromArgb(214, 214, 218), Color.FromArgb(138, 140, 146));

    private float MaxScroll => MathF.Max(0, _rows.Count * _rowH - _viewport.Height);
    private float ViewportRows => MathF.Max(1, _viewport.Height / _rowH);

    // ---------------------------------------------------------------- painting

    private void Render()
    {
        if (_sheet is null || _titleFont is null) return;
        float s = _dpi;
        using var g = _window.BeginDraw(InterpolationMode.Bilinear);
        g.DrawImageUnscaled(_sheet, 0, 0);
        bool dark = _dock.DarkTheme;
        int a = (int)Math.Clamp(_fade * 255, 0, 255);
        var text = Color.FromArgb(a, dark ? Color.White : Color.FromArgb(26, 28, 32));
        var faint = Color.FromArgb(a * 72 / 100, dark ? Color.White : Color.FromArgb(26, 28, 32));
        var glass = Color.FromArgb(a * 26 / 100, Color.White);
        var glassStrong = Color.FromArgb(a * 48 / 100, Color.White);
        using var textBrush = new SolidBrush(text);
        using var faintBrush = new SolidBrush(faint);
        using var glassBrush = new SolidBrush(glass);

        var titleBox = new RectangleF(_sheetRect.Left + SidePad * s, _sheetRect.Top, 140 * s, HeaderH * s);
        g.DrawString("文件", _titleFont, textBrush, titleBox, _plain);
        SizeF titleSize = g.MeasureString("文件", _titleFont, new SizeF(4000, 4000), _plain);
        float hintLeft = titleBox.Left + titleSize.Width + 8 * s;
        var hintBox = new RectangleF(hintLeft, _sheetRect.Top, Math.Max(0, _searchRect.Left - 16 * s - hintLeft), HeaderH * s);
        g.DrawString("输入即筛选 · ↑↓ 选择 · 回车打开 · 右键更多", _hintFont!, faintBrush, hintBox, _plain);

        if (_hoverClose)
        {
            using var ring = Imaging.RoundedRect(_closeButton, _closeButton.Width / 2f);
            g.FillPath(glassBrush, ring);
        }
        using (var pen = new Pen(text, 1.6f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            float cx = _closeButton.Left + _closeButton.Width / 2f, cy = _closeButton.Top + _closeButton.Height / 2f, r = 4.6f * s;
            g.DrawLine(pen, cx - r, cy - r, cx + r, cy + r);
            g.DrawLine(pen, cx + r, cy - r, cx - r, cy + r);
        }

        DrawTabs(g, text, faint, glass, glassStrong);

        g.SetClip(_viewport);
        int first = (int)MathF.Floor(_scroll / _rowH);
        int last = Math.Min(_rows.Count - 1, (int)MathF.Floor((_scroll + _viewport.Height) / _rowH));
        for (int i = first; i <= last; i++)
        {
            var rect = new RectangleF(_viewport.X, _viewport.Top + i * _rowH - _scroll, _viewport.Width, _rowH - 2 * s);
            DrawRow(g, _rows[i], rect, i == _hover, text, faint, glass);
        }
        if (_rows.Count == 0) DrawEmptyNote(g, text);
        g.ResetClip();
        DrawScrollBar(g, text, dark);
        _window.Present((byte)a);
    }

    private void DrawTabs(Graphics g, Color text, Color faint, Color glass, Color glassStrong)
    {
        float s = _dpi;
        _tabRects.Clear();
        float y = _sheetRect.Top + (HeaderH + (TabRowH - TabH) / 2) * s, h = TabH * s;
        float x = _sheetRect.Left + SidePad * s;
        string status = StatusText();
        SizeF statusSize = g.MeasureString(status, _smallLatin!, new SizeF(4000, 4000), _plain);
        float limit = _sheetRect.Right - SidePad * s - statusSize.Width - 24 * s;
        using var textBrush = new SolidBrush(text);
        using var faintBrush = new SolidBrush(faint);
        using var glassBrush = new SolidBrush(glass);
        using var strongBrush = new SolidBrush(glassStrong);
        using var edge = new Pen(Color.FromArgb(faint.A * 55 / 100, faint), MathF.Max(1f, s));
        for (int i = 0; i <= _categories.Count; i++)
        {
            string name = i == 0 ? "全部" : _categories[i - 1].Name;
            SizeF measured = g.MeasureString(name, _tabFont!, new SizeF(4000, 4000), _plain);
            float w = Math.Min(measured.Width + 28 * s, 200 * s);
            if (x + w > limit) break;
            var rect = new RectangleF(x, y, w, h);
            _tabRects.Add(rect);
            using var shape = Imaging.RoundedRect(rect, h / 2f);
            bool active = i == _tab;
            if (active) g.FillPath(strongBrush, shape);
            else if (i == _hoverTab) g.FillPath(glassBrush, shape);
            else g.DrawPath(edge, shape);
            g.DrawString(name, _tabFont!, active ? textBrush : faintBrush, rect, _centre);
            x += w + 8 * s;
        }
        _plusRect = RectangleF.Empty;
        if (x + h <= limit)
        {
            _plusRect = new RectangleF(x, y, h, h);
            using var shape = Imaging.RoundedRect(_plusRect, h / 2f);
            if (_hoverTab == PlusTab) g.FillPath(glassBrush, shape); else g.DrawPath(edge, shape);
            using var pen = new Pen(_hoverTab == PlusTab ? text : faint, 1.4f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            float cx = x + h / 2f, cy = y + h / 2f, r = 4.5f * s;
            g.DrawLine(pen, cx - r, cy, cx + r, cy);
            g.DrawLine(pen, cx, cy - r, cx, cy + r);
        }
        var statusBox = new RectangleF(_sheetRect.Left + SidePad * s, _sheetRect.Top + HeaderH * s, _sheetRect.Width - 2 * SidePad * s, TabRowH * s);
        g.DrawString(status, _smallLatin!, faintBrush, statusBox, _right);
    }

    private string StatusText()
    {
        string count = _query.Length > 0 ? $"找到 {_rows.Count:N0} / {_entries.Count:N0} 项" : $"{_entries.Count:N0} 项";
        if (_listing) return $"{count} · 正在读取…";
        if (_result is { Capped: true }) return $"{count} · 只列出前 {FileScanner.MaxEntries:N0} 项";
        return count;
    }

    private void DrawRow(Graphics g, FileEntry entry, RectangleF rect, bool hovered, Color text, Color faint, Color glass)
    {
        float s = _dpi;
        if (hovered)
        {
            using var shape = Imaging.RoundedRect(rect, 8f * s);
            using var brush = new SolidBrush(glass);
            g.FillPath(brush, shape);
        }
        float cy = rect.Top + rect.Height / 2f;
        DrawKind(g, entry.Kind, new RectangleF(rect.Left + GlyphX * s, cy - GlyphSize * s / 2f, GlyphSize * s, GlyphSize * s));
        float right = _viewport.Right - ScrollSpace * s;
        var sizeBox = new RectangleF(right - SizeW * s, rect.Top, SizeW * s, rect.Height);
        var dateBox = new RectangleF(sizeBox.Left - ColGap * s - DateW * s, rect.Top, DateW * s, rect.Height);
        var kindBox = new RectangleF(dateBox.Left - ColGap * s - KindW * s, rect.Top, KindW * s, rect.Height);
        float nameLeft = rect.Left + NameX * s;
        var nameBox = new RectangleF(nameLeft, rect.Top, Math.Max(0, kindBox.Left - ColGap * s - nameLeft), rect.Height);
        using var textBrush = new SolidBrush(text);
        using var faintBrush = new SolidBrush(faint);
        g.DrawString(entry.Name, UsesCjk(entry.Name) ? _rowCjk! : _rowLatin!, textBrush, nameBox, _plain);
        string kind = FileKinds.Label(entry.Kind);
        g.DrawString(kind, _smallCjk!, faintBrush, kindBox, _right);
        g.DrawString(entry.ModifiedText, _smallLatin!, faintBrush, dateBox, _right);
        if (entry.SizeText.Length > 0) g.DrawString(entry.SizeText, _smallLatin!, faintBrush, sizeBox, _right);
    }

    private void DrawEmptyNote(Graphics g, Color text)
    {
        string note = _listing
            ? "正在读取…"
            : _query.Length > 0
                ? $"没有找到“{_query}”\n换个说法试试，或按 Esc 清空"
                : _categories.Count == 0
                    ? "还没有分类。点右上角的 + 添加要列出的文件夹。"
                    : "这个分类里没有找到文件。\n右键分类名可以添加文件夹。";
        using var brush = new SolidBrush(Color.FromArgb(text.A * 80 / 100, text));
        g.DrawString(note, _noteFont!, brush, _viewport, _centre);
    }

    /// <summary>Right of the list: a thin track with a thumb for where the list is, as the app sheet's.</summary>
    private void DrawScrollBar(Graphics g, Color text, bool dark)
    {
        if (MaxScroll <= 0) return;
        float s = _dpi;
        float trackX = _sheetRect.Right - 11 * s, trackW = 5 * s, trackH = _viewport.Height;
        float thumb = MathF.Min(trackH, MathF.Max(36 * s, trackH * _viewport.Height / (_rows.Count * _rowH)));
        float y = _viewport.Top + (MaxScroll > 0 ? _scroll / MaxScroll * (trackH - thumb) : 0);
        using (var track = Imaging.RoundedRect(new RectangleF(trackX, _viewport.Top, trackW, trackH), trackW / 2f))
        {
            using var trackBrush = new SolidBrush(Color.FromArgb(text.A * 16 / 100, text));
            g.FillPath(trackBrush, track);
        }
        using (var knob = Imaging.RoundedRect(new RectangleF(trackX, y, trackW, thumb), trackW / 2f))
        {
            using var knobBrush = new SolidBrush(Color.FromArgb(text.A * (dark ? 62 : 48) / 100, text));
            g.FillPath(knobBrush, knob);
        }
    }

    /// <summary>A small tile in the kind's colour with a white mark: what a thing is, seen from a metre away.</summary>
    private static void DrawKind(Graphics g, FileKind kind, RectangleF box)
    {
        float u = box.Width, x = box.X, y = box.Y;
        Color colour = KindColour(kind);
        using var tile = Imaging.RoundedRect(box, u * 0.28f);
        using (var fill = new SolidBrush(colour)) g.FillPath(fill, tile);
        using var white = new SolidBrush(Color.White);
        using var ink = new SolidBrush(colour);
        using var whitePen = new Pen(Color.White, 0.08f * u) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        using var inkPen = new Pen(colour, 0.05f * u) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        void Round(float fx, float fy, float fw, float fh, float fr, Brush brush)
        {
            using var path = Imaging.RoundedRect(new RectangleF(x + fx * u, y + fy * u, fw * u, fh * u), fr * u);
            g.FillPath(brush, path);
        }
        void Line(float ax, float ay, float bx, float by, Pen pen) => g.DrawLine(pen, x + ax * u, y + ay * u, x + bx * u, y + by * u);
        void Triangle(float ax, float ay, float bx, float by, float cx, float cy, Brush brush) =>
            g.FillPolygon(brush, new[] { new PointF(x + ax * u, y + ay * u), new PointF(x + bx * u, y + by * u), new PointF(x + cx * u, y + cy * u) });
        switch (kind)
        {
            case FileKind.Folder:
                Round(0.22f, 0.27f, 0.30f, 0.14f, 0.03f, white);
                Round(0.22f, 0.35f, 0.56f, 0.38f, 0.05f, white);
                break;
            case FileKind.Document:
                Round(0.30f, 0.20f, 0.40f, 0.60f, 0.05f, white);
                Line(0.37f, 0.38f, 0.63f, 0.38f, inkPen);
                Line(0.37f, 0.50f, 0.63f, 0.50f, inkPen);
                Line(0.37f, 0.62f, 0.54f, 0.62f, inkPen);
                break;
            case FileKind.Picture:
                Round(0.20f, 0.29f, 0.60f, 0.42f, 0.05f, white);
                g.FillEllipse(ink, x + 0.29f * u, y + 0.36f * u, 0.11f * u, 0.11f * u);
                g.FillPolygon(ink, new[]
                {
                    new PointF(x + 0.26f * u, y + 0.67f * u), new PointF(x + 0.45f * u, y + 0.47f * u), new PointF(x + 0.56f * u, y + 0.61f * u),
                    new PointF(x + 0.63f * u, y + 0.53f * u), new PointF(x + 0.76f * u, y + 0.67f * u),
                });
                break;
            case FileKind.Video:
                Round(0.20f, 0.29f, 0.60f, 0.42f, 0.06f, white);
                Triangle(0.42f, 0.38f, 0.42f, 0.62f, 0.62f, 0.50f, ink);
                break;
            case FileKind.Audio:
                g.FillEllipse(white, x + 0.25f * u, y + 0.55f * u, 0.20f * u, 0.20f * u);
                Line(0.43f, 0.65f, 0.43f, 0.26f, whitePen);
                Line(0.43f, 0.26f, 0.62f, 0.33f, whitePen);
                break;
            case FileKind.Archive:
                Round(0.30f, 0.20f, 0.40f, 0.60f, 0.05f, white);
                Line(0.50f, 0.20f, 0.50f, 0.46f, inkPen);
                Round(0.45f, 0.46f, 0.10f, 0.13f, 0.02f, ink);
                break;
            case FileKind.Code:
                Line(0.38f, 0.33f, 0.20f, 0.50f, whitePen);
                Line(0.20f, 0.50f, 0.38f, 0.67f, whitePen);
                Line(0.62f, 0.33f, 0.80f, 0.50f, whitePen);
                Line(0.80f, 0.50f, 0.62f, 0.67f, whitePen);
                break;
            case FileKind.Program:
                Round(0.20f, 0.26f, 0.60f, 0.48f, 0.06f, white);
                g.FillRectangle(ink, x + 0.20f * u, y + 0.40f * u, 0.60f * u, 0.03f * u);
                break;
            default:
                using (var page = Imaging.RoundedRect(new RectangleF(x + 0.30f * u, y + 0.20f * u, 0.40f * u, 0.60f * u), 0.04f * u)) g.DrawPath(whitePen, page);
                break;
        }
    }

    private static Color KindColour(FileKind kind) => kind switch
    {
        FileKind.Folder => Color.FromArgb(214, 140, 40),
        FileKind.Document => Color.FromArgb(66, 133, 244),
        FileKind.Picture => Color.FromArgb(52, 168, 110),
        FileKind.Video => Color.FromArgb(142, 92, 200),
        FileKind.Audio => Color.FromArgb(214, 84, 130),
        FileKind.Archive => Color.FromArgb(150, 108, 80),
        FileKind.Code => Color.FromArgb(32, 150, 150),
        FileKind.Program => Color.FromArgb(96, 110, 130),
        _ => Color.FromArgb(130, 134, 140),
    };

    /// <summary>Whether a text needs the CJK face: anything from the CJK blocks, the kana, or the full-width forms.</summary>
    internal static bool UsesCjk(string text)
    {
        foreach (char c in text)
        {
            if (c >= 0x2E80 && c <= 0x9FFF) return true;
            if (c >= 0xF900 && c <= 0xFAFF) return true;
            if (c >= 0xFF00 && c <= 0xFFEF) return true;
        }
        return false;
    }

    // ---------------------------------------------------------------- animation

    private void OnFrame()
    {
        if (!_open) return;
        double now = _clock.Elapsed.TotalSeconds;
        float dt = _lastFrame < 0 ? 1f / 60 : (float)Math.Clamp(now - _lastFrame, 0.001, 0.1);
        _lastFrame = (float)now;
        float kFade = 1 - MathF.Exp(-dt / FadeTau), kScroll = 1 - MathF.Exp(-dt / ScrollTau);
        bool more = false;
        more |= Approach(ref _fade, _closing ? 0f : 1f, kFade, 0.004f);
        more |= Approach(ref _scroll, _scrollTarget, kScroll, 0.5f);
        if (!_closing && !_search.Visible && _searchRect.Width > 0) ShowSearch();
        Render();
        _pump.FrameHandled(more);
        if (_closing && !more) FinishClose();
    }

    private static bool Approach(ref float value, float target, float k, float epsilon)
    {
        if (MathF.Abs(target - value) <= epsilon) { value = target; return false; }
        value += (target - value) * k;
        return true;
    }

    // ---------------------------------------------------------------- messages

    private nint? OnMessage(uint msg, nint wParam, nint lParam)
    {
        if (msg == WM_APP.Frame) { OnFrame(); return 0; }
        if (msg == WM_APP.FilesEntries) { OnScanPiece(wParam, finished: false); return 0; }
        if (msg == WM_APP.FilesDone) { OnScanPiece(wParam, finished: true); return 0; }
        if (msg == WM_APP.FilesSnapshot) { SnapshotTo(_picturePrefix); return 0; }
        if (msg == WM_APP.FilesKey) { return Key((int)wParam); }
        if (msg == WM.COPYDATA)
        {
            // Development aid: a picture of the sheet as it is ("fsnap:prefix"), asked for by the diagnostics program.
            if (Marshal.ReadIntPtr(lParam) == 7 && Marshal.ReadIntPtr(lParam, 2 * IntPtr.Size) != 0)
            {
                _picturePrefix = Marshal.PtrToStringUni(Marshal.ReadIntPtr(lParam, 2 * IntPtr.Size)) ?? "";
                Win32.PostMessageW(_window.Handle, WM_APP.FilesSnapshot, 0, 0);
                return 1;
            }
            if (Marshal.ReadIntPtr(lParam) == 8 && Marshal.ReadIntPtr(lParam, 2 * IntPtr.Size) != 0)
            {
                // Development aid: a key of the list, as if pressed ("fkey:down", "fkey:enter").
                string name = (Marshal.PtrToStringUni(Marshal.ReadIntPtr(lParam, 2 * IntPtr.Size)) ?? "").Trim().ToLowerInvariant();
                Win32.PostMessageW(_window.Handle, WM_APP.FilesKey, name switch { "up" => (nint)Win32.VK_UP, "down" => (nint)Win32.VK_DOWN, "enter" => 0x0D, "esc" => 0x1B, _ => 0 }, 0);
                return 1;
            }
            if (Marshal.ReadIntPtr(lParam) == 9 && Marshal.ReadIntPtr(lParam, 2 * IntPtr.Size) != 0)
            {
                // Development aid: what the search field is to say, as if typed in ("ftype:sap").
                string text = Marshal.PtrToStringUni(Marshal.ReadIntPtr(lParam, 2 * IntPtr.Size)) ?? "";
                Log.Info(TypeSearch(text));
                return 1;
            }
            return 1;
        }
        switch (msg)
        {
            case WM.TIMER when (int)wParam == (int)TimerId.Close:
                // The pointer and the focus are both elsewhere: shut. The field keeps the sheet up while it has the focus.
                KillCloseTimer();
                if (_menuOpen || _dragging || _search.Visible && (_search.Focused || _search.UnderPointer()) || Held()) return 0;
                Close();
                return 0;
            case WM.MOUSEMOVE: OnMouseMove(LayeredWindow.MousePoint(lParam), (wParam & 0x0001) != 0); return 0;
            case WM.MOUSELEAVE: OnMouseLeave(); return 0;
            case WM.LBUTTONDOWN:
                KillCloseTimer();
                _dragging = true;
                _dragMoved = false;
                _dragStartY = LayeredWindow.MousePoint(lParam).Y;
                _dragStartScroll = _scrollTarget;
                Win32.SetCapture(_window.Handle);
                return 0;
            case WM.LBUTTONUP:
                if (_dragging)
                {
                    bool click = !_dragMoved;
                    _dragging = false;
                    Win32.ReleaseCapture();
                    if (click) Pick(LayeredWindow.MousePoint(lParam));
                }
                return 0;
            case WM.CAPTURECHANGED: _dragging = _dragMoved = false; return 0;
            case WM.RBUTTONUP:
                if (OnRightClick(LayeredWindow.MousePoint(lParam))) return 0;
                Close();
                return 0;
            case WM.MBUTTONUP: Close(); return 0;
            case WM.MOUSEWHEEL: TurnWheel((short)((long)lParam >> 16)); return 0;
        }
        return null;
    }

    private static bool Held() => Environment.GetEnvironmentVariable("GLASSDOCK_TEST_HOLD") == "1";

    /// <summary>Development aid: a key of the list, as <c>--poke fkey:down</c> sends it.</summary>
    private nint Key(int vk)
    {
        if (!_open || _closing) { Log.Info("files sheet: not up, key ignored"); return 0; }
        if (vk == Win32.VK_UP) MoveHighlight(-1);
        else if (vk == Win32.VK_DOWN) MoveHighlight(1);
        else if (vk == 0x0D) OpenHighlighted();
        else if (vk == 0x1B) Escape();
        else { Log.Info($"files sheet: unknown key {vk}"); return 0; }
        Log.Info($"files sheet: key -> hover {_hover}, scroll {_scrollTarget:F0}, rows {_rows.Count}");
        return 0;
    }

    private void KillCloseTimer() => Win32.KillTimer(_window.Handle, (nint)TimerId.Close);

    private void PointerOnSearch()
    {
        KillCloseTimer();
        if (_hover != -1 || _hoverTab != -1 || _hoverClose)
        {
            _hover = _hoverTab = -1;
            _hoverClose = false;
            if (_open && !_closing) Render();
        }
    }

    private int RowAt(Point p)
    {
        if (p.X < _viewport.Left || p.X >= _viewport.Right || p.Y < _viewport.Top || p.Y >= _viewport.Bottom) return -1;
        int index = (int)MathF.Floor((p.Y - _viewport.Top + _scroll) / _rowH);
        return index >= 0 && index < _rows.Count ? index : -1;
    }

    /// <summary>The tab under the point: its number, <see cref="PlusTab"/> for the "+", or -1.</summary>
    private int TabAt(Point p)
    {
        if (_plusRect.Width > 0 && _plusRect.Contains(p.X, p.Y)) return PlusTab;
        for (int i = 0; i < _tabRects.Count; i++)
            if (_tabRects[i].Contains(p.X, p.Y)) return i;
        return -1;
    }

    private void OnMouseMove(Point p, bool button)
    {
        KillCloseTimer();
        if (_dragging)
        {
            if (!button) { _dragging = false; Win32.ReleaseCapture(); return; }
            int travel = _dragStartY - p.Y;
            if (Math.Abs(travel) >= DragThreshold * _dpi) _dragMoved = true;
            if (_dragMoved)
            {
                _scroll = _scrollTarget = Math.Clamp(_dragStartScroll + travel, 0, MaxScroll);
                if (_open && !_closing) Render();
            }
            return;
        }
        int row = button ? -1 : RowAt(p);
        int tab = row < 0 && !button ? TabAt(p) : -1;
        bool close = row < 0 && tab < 0 && !button && _closeButton.Contains(p.X, p.Y);
        if (row == _hover && tab == _hoverTab && close == _hoverClose) return;
        _hover = row;
        _hoverTab = tab;
        _hoverClose = close;
        if (_open && !_closing) Render();
    }

    private void OnMouseLeave()
    {
        if (_menuOpen || _dragging || !_open || _closing || Held()) return;
        Win32.SetTimer(_window.Handle, (nint)TimerId.Close, CloseGraceMs, 0);
        if (_hover != -1 || _hoverTab != -1 || _hoverClose)
        {
            _hover = _hoverTab = -1;
            _hoverClose = false;
            Render();
        }
    }

    private void Pick(Point p)
    {
        if (!_open || _closing) return;
        if (_hoverClose || _closeButton.Contains(p.X, p.Y)) { Close(); return; }
        int tab = TabAt(p);
        if (tab == PlusTab) { AddCategory(); return; }
        if (tab >= 0) { if (tab != _tab) { SelectTab(tab); Refit(); ShowSearch(); } Render(); _pump.RequestFrame(); _search.TakeFocus(); return; }
        int row = RowAt(p);
        if (row >= 0) Open(_rows[row]);
    }

    /// <summary>The menu of what is under the point. Says whether there was one: nothing under the pointer shuts the sheet.</summary>
    private bool OnRightClick(Point p)
    {
        if (!_open || _closing) return true;
        int row = RowAt(p), tab = row < 0 ? TabAt(p) : -1;
        if (row < 0 && tab < 0) return false;
        _menuOpen = true;
        KillCloseTimer();
        FileEntry? entry = row >= 0 ? _rows[row] : null;
        try
        {
            using var menu = new MenuBuilder();
            // The menu speaks the dock's Cmd; the sheet's own numbers live past the dock's, so the cast is only a relabeling.
            Cmd C(SheetCmd c) => (Cmd)c;
            if (entry is not null)
            {
                _hover = row;
                menu.Item(C(SheetCmd.Open), entry.IsFolder ? "打开文件夹" : "打开");
                menu.Item(C(SheetCmd.ShowInFolder), "打开所在文件夹");
                menu.Separator();
                menu.Item(C(SheetCmd.CopyPath), "复制路径");
            }
            else
            {
                _hoverTab = tab;
                if (tab == PlusTab || tab == 0) menu.Item(C(SheetCmd.AddCategory), "添加分类…");
                else
                {
                    menu.Item(C(SheetCmd.AddFolders), $"往“{_categories[tab - 1].Name}”里添加文件夹…");
                    menu.Item(C(SheetCmd.RemoveCategory), $"移除“{_categories[tab - 1].Name}”");
                }
            }
            SheetCmd chosen = (SheetCmd)(uint)menu.Show(_window.Handle, p.X + _window.Bounds.Left, p.Y + _window.Bounds.Top);
            if (entry is not null)
            {
                if (chosen == SheetCmd.Open) Open(entry);
                else if (chosen == SheetCmd.ShowInFolder) ShowInFolder(entry);
                else if (chosen == SheetCmd.CopyPath) Log.Info($"files sheet: copied '{entry.Path}' to the clipboard: {Win32.CopyText(entry.Path)}");
            }
            else if (chosen == SheetCmd.AddCategory) AddCategory();
            else if (chosen == SheetCmd.AddFolders) AddFoldersTo(tab);
            else if (chosen == SheetCmd.RemoveCategory) RemoveCategory(tab);
        }
        finally { _menuOpen = false; }
        if (!_open || _closing) return true;
        Render();
        _pump.RequestFrame();
        return true;
    }

    private void OpenHighlighted()
    {
        if (!_open || _closing || _rows.Count == 0) return;
        if (_hover < 0 || _hover >= _rows.Count) _hover = 0;
        Open(_rows[_hover]);
    }

    private void MoveHighlight(int step)
    {
        if (!_open || _closing || _rows.Count == 0) return;
        _hover = Math.Clamp(_hover + step, 0, _rows.Count - 1);
        float top = _hover * _rowH, bottom = top + _rowH;
        if (top < _scrollTarget) _scrollTarget = top;
        else if (bottom > _scrollTarget + _viewport.Height) _scrollTarget = bottom - _viewport.Height;
        _scrollTarget = Math.Clamp(_scrollTarget, 0, MaxScroll);
        Render();
        _pump.RequestFrame();
    }

    private void TurnWheel(int delta)
    {
        KillCloseTimer();
        _scrollTarget = Math.Clamp(_scrollTarget - Math.Sign(delta) * 3 * _rowH, 0, MaxScroll);
        _pump.RequestFrame();
    }

    private void Open(FileEntry entry)
    {
        Log.Info($"files sheet: open '{entry.Path}'");
        Launch(entry.Path, null);
        Close();
    }

    private void ShowInFolder(FileEntry entry)
    {
        Log.Info($"files sheet: show '{entry.Path}' in its folder");
        Launch(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), $"/select,\"{entry.Path}\"");
        Close();
    }

    private static void Launch(string file, string? arguments)
    {
        try
        {
            var info = new SHELLEXECUTEINFO
            {
                cbSize = Marshal.SizeOf<SHELLEXECUTEINFO>(), fMask = Win32.SEE_MASK_NOASYNC, lpFile = file, lpParameters = arguments, nShow = Win32.SW_SHOWNORMAL,
            };
            if (!Win32.ShellExecuteExW(ref info)) Log.Warn($"files sheet: Windows would not open '{file}'");
        }
        catch (Exception ex) { Log.Error(ex); }
    }

    // ---------------------------------------------------------------- development aid

    /// <summary>Development aid: what the search field is to say, as if typed in (<c>--poke ftype:sap</c>).</summary>
    public string TypeSearch(string text)
    {
        if (!_open || _closing) return "the sheet is not up";
        if (_search.Text != text) _search.Text = text;   // said to the field; the field tells the sheet
        return $"files sheet: looking for '{_query}': {_rows.Count} of {_entries.Count} listed";
    }

    private void SnapshotTo(string prefix)
    {
        if (!_open || _closing || prefix.Length == 0) return;
        Render();
        SavePictures(prefix);
        Log.Info($"files sheet: picture {prefix}.png; window {_window.Bounds}, sheet {_sheetRect}, viewport {_viewport}, tab rects {string.Join(" | ", _tabRects.Select(r => $"{(int)r.X},{(int)r.Y},{(int)r.Width},{(int)r.Height}"))}, plus {(int)_plusRect.X},{(int)_plusRect.Y},{(int)_plusRect.Width},{(int)_plusRect.Height}, close {(int)_closeButton.X},{(int)_closeButton.Y},{(int)_closeButton.Width},{(int)_closeButton.Height}, rows {_rows.Count}, hover {_hover}, hoverTab {_hoverTab}");
    }

    /// <summary>Development aid: the sheet's window and, beside it, the same over the wallpaper (what the eye sees).</summary>
    private void SavePictures(string prefix)
    {
        string directory = Path.GetDirectoryName(Path.GetFullPath(prefix))!;
        Directory.CreateDirectory(directory);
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

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { KillCloseTimer(); } catch { }
        try { lock (_gate) _queued = null; } catch { }
        try { _reader?.Join(2000); } catch { }
        _search.Dispose();
        _pump.Dispose();
        _window.Dispose();
        _sheet?.Dispose();
        _sheet = null;
        _titleFont?.Dispose(); _hintFont?.Dispose(); _tabFont?.Dispose();
        _rowLatin?.Dispose(); _rowCjk?.Dispose(); _smallLatin?.Dispose(); _smallCjk?.Dispose(); _noteFont?.Dispose(); _searchFont?.Dispose();
        _plain.Dispose(); _right.Dispose(); _centre.Dispose();
    }
}
