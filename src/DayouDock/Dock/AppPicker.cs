using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using DayouDock.Items;
using DayouDock.Native;
using DayouDock.Platform;
using DayouDock.Rendering;

namespace DayouDock.Dock;

/// <summary>
/// The "add apps" sheet: every installed app on frosted glass, in the order of the Start menu. A click pins the app.
/// Like the dock it is a layered window that never takes focus and draws only while something moves; while it is
/// closed it holds nothing but the list of app names it read last time.
/// </summary>
internal sealed class AppPicker : IDisposable
{
    // Geometry, in DIPs unless noted.
    private const float SheetW = 880f, Margin = 44f, SidePad = 24f, HeaderH = 62f;
    private const float TileW = 94f, TileH = 96f, TileGapX = 8f, TileGapY = 12f, IconSize = 50f, LabelH = 20f, Radius = 26f;
    private const float FadeTau = 0.05f, ScrollTau = 0.07f, PopSeconds = 0.34f, DockGap = 14f;
    private const int CloseGraceMs = 450, IconsPerStep = 3, CatalogLifetimeMs = 5 * 60 * 1000, DragThreshold = 6;

    private enum TimerId { Close = 1 }

    private sealed class Tile(InstalledApp app)
    {
        public InstalledApp App { get; } = app;
        public ItemInfo? Info { get; set; }      // once the shell has told what the entry is
        public bool Failed { get; set; }         // the shell has nothing to say about it
        public Bitmap? Icon { get; set; }
        public bool Pinned { get; set; }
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
    private readonly StringFormat _plain = new()
    {
        LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.None,
    };

    private List<InstalledApp>? _catalog;      // app names from the last reading; re-read when it grows old
    private long _catalogReadAt;
    private bool _listing, _iconStepQueued, _disposed;

    private Bitmap? _sheet;                    // the frosted sheet with its shadow, rebuilt on every opening
    private RectangleF _sheetRect;             // inside the window, in pixels
    private Font? _titleFont, _hintFont, _noteFont, _labelLatin, _labelCjk, _tipLatin, _tipCjk;

    // Layout, in pixels.
    private float _dpi = 1f, _margin, _gridLeft, _gridTop, _gridW, _viewportH, _tileW, _tileH, _pitchX, _pitchY, _iconSize;
    private int _columns;
    private RectangleF _viewport, _closeButton;
    private float MaxScroll => MathF.Max(0, Rows * _pitchY - (_pitchY - _tileH) - _viewportH);
    private int Rows => (_tiles.Count + _columns - 1) / Math.Max(1, _columns);

    // State.
    private bool _open, _closing;
    private float _fade, _scroll, _scrollTarget;
    private double _lastFrame = -1;
    private int _hover;                        // tile under the pointer; CloseButton when it is the ✕
    private const int CloseButtonHover = -2;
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
    }

    // ---------------------------------------------------------------- lifetime

    public void Show()
    {
        if (_open) return;
        _open = true;
        _closing = false;
        _hover = -1;
        _popIndex = -1;
        _scroll = _scrollTarget = 0;
        _fade = 0;
        _clock.Restart();
        _lastFrame = -1;

        Place();
        _sheet?.Dispose();
        _sheet = _dock.BuildSheet(_window.Bounds, _sheetRect, Radius);
        EnsureFonts();

        ClearTiles();
        if (_catalog is { } known)
        {
            Fill(known);
            if (Environment.TickCount64 - _catalogReadAt > CatalogLifetimeMs) StartListing();   // apps may have changed
        }
        else
        {
            StartListing();   // "reading the app list…" is on the sheet until it arrives
        }
        QueueIconStep();
        Render();
        _window.Show();
        _pump.RequestFrame();
        Log.Info($"app sheet: opened above the dock at {_window.Bounds}");
    }

    /// <summary>Fades the sheet out and releases everything it was holding.</summary>
    public void Close()
    {
        if (!_open || _closing) return;
        _closing = true;
        Win32.KillTimer(_window.Handle, (nint)TimerId.Close);
        if (_dragging) { _dragging = false; Win32.ReleaseCapture(); }
        _hover = -1;
        _pump.RequestFrame();
    }

    private void FinishClose()
    {
        Log.Info("app sheet: closed");
        _window.Hide();
        _open = false;
        _closing = false;
        ClearTiles();
        _sheet?.Dispose();
        _sheet = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Win32.KillTimer(_window.Handle, (nint)TimerId.Close);
        _pump.Dispose();
        _window.Dispose();
        ClearTiles();
        _sheet?.Dispose();
        _titleFont?.Dispose(); _hintFont?.Dispose(); _noteFont?.Dispose();
        _labelLatin?.Dispose(); _labelCjk?.Dispose(); _tipLatin?.Dispose(); _tipCjk?.Dispose();
    }

    // ---------------------------------------------------------------- app list

    /// <summary>Reads the Start menu's app list on a thread of its own: the shell takes a moment to answer.</summary>
    private void StartListing()
    {
        if (_listing) return;
        _listing = true;
        var thread = new Thread(() =>
        {
            Win32.CoInitializeEx(0, 2 /* COINIT_APARTMENTTHREADED */);   // shell calls need a COM apartment on this thread
            List<InstalledApp> apps;
            try { apps = InstalledApps.Enumerate(); }
            finally { Win32.CoUninitialize(); }
            GCHandle payload = GCHandle.Alloc(apps);
            if (_disposed) payload.Free();
            else Win32.PostMessageW(_window.Handle, WM_APP.PickerApps, GCHandle.ToIntPtr(payload), 0);
        }) { IsBackground = true, Name = "DayouDock.appList" };
        thread.Start();
    }

    private void OnApps(nint payload)
    {
        var handle = GCHandle.FromIntPtr(payload);
        var apps = (List<InstalledApp>)handle.Target!;
        handle.Free();
        _listing = false;
        _catalog = apps;
        _catalogReadAt = Environment.TickCount64;
        Log.Info($"app sheet: {apps.Count} apps read");
        if (!_open) return;
        Fill(apps);
        QueueIconStep();
        Render();
        _pump.RequestFrame();
    }

    /// <summary>Builds the tiles for <paramref name="apps"/>; entries that were already looked at keep what they learned.</summary>
    private void Fill(List<InstalledApp> apps)
    {
        var old = new Dictionary<string, Tile>(StringComparer.OrdinalIgnoreCase);
        foreach (Tile tile in _tiles) if (tile.Info is not null) old.TryAdd(tile.App.Target, tile);
        var tiles = new List<Tile>(apps.Count);
        foreach (InstalledApp app in apps)
        {
            if (old.Remove(app.Target, out Tile? kept)) tiles.Add(kept);
            else tiles.Add(new Tile(app));
        }
        foreach (Tile stale in old.Values) stale.Icon?.Dispose();
        _tiles.Clear();
        _tiles.AddRange(tiles);
        _scrollTarget = Math.Clamp(_scrollTarget, 0, MaxScroll);
    }

    private void ClearTiles()
    {
        foreach (Tile tile in _tiles) tile.Icon?.Dispose();
        _tiles.Clear();
    }

    /// <summary>Details (identity, icon, "already pinned?") are read a few entries per message, nearest the viewport first.</summary>
    private void QueueIconStep()
    {
        if (_iconStepQueued || !_open || !_tiles.Any(t => t.Info is null && !t.Failed)) return;
        _iconStepQueued = true;
        Win32.PostMessageW(_window.Handle, WM_APP.PickerIcons, 0, 0);
    }

    private void OnIconStep()
    {
        _iconStepQueued = false;
        if (!_open) return;
        int first = Math.Clamp((int)(_scroll / _pitchY) * _columns, 0, Math.Max(0, _tiles.Count - 1));
        int done = 0;
        for (int offset = 0; offset < _tiles.Count && done < IconsPerStep; offset++)
        {
            Tile tile = _tiles[(first + offset) % _tiles.Count];
            if (tile.Info is null && !tile.Failed) { Resolve(tile); done++; }
        }
        // Entries the shell has nothing to say about disappear once they have been tried.
        if (_tiles.RemoveAll(t => t.Failed) > 0)
        {
            _hover = -1;
            _scrollTarget = Math.Clamp(_scrollTarget, 0, MaxScroll);
        }
        QueueIconStep();
        if (_open && !_closing) Render();
    }

    private void Resolve(Tile tile)
    {
        var info = ItemResolver.Resolve(tile.App.Target, tile.App.Name);
        tile.Info = info;
        if (info is null) { tile.Failed = true; return; }
        tile.Pinned = _dock.IsPinned(info.Key, tile.App.Target);
        if (info.IconSource.Length == 0) return;
        using Bitmap? icon = IconLoader.Load(info.IconSource);
        if (icon is null) return;
        using Bitmap master = TileBuilder.BuildMaster(icon);
        int size = Math.Max(8, (int)MathF.Round(_iconSize));
        tile.Icon = Imaging.Scale(master, size, size);
    }

    // ---------------------------------------------------------------- layout

    /// <summary>Sizes the sheet for the monitor and the dock: as wide as the screen allows, with as many rows as fit above the dock.</summary>
    private void Place()
    {
        Rectangle work = _dock.WorkArea, dock = _dock.DockBounds;
        bool vertical = dock.Height > work.Height / 2;   // dock on the left or right edge: full height is free
        _window.SetBounds(work.Left, work.Top, 64, 64);
        _dpi = _window.DpiScale;
        float s = _dpi;
        _margin = Margin * s;
        _tileW = TileW * s;
        _tileH = TileH * s;
        _pitchX = (TileW + TileGapX) * s;
        _pitchY = (TileH + TileGapY) * s;
        _iconSize = IconSize * s;

        float width = MathF.Min(SheetW * s, work.Width - 2 * _margin - 12 * s);
        _gridW = width - 2 * SidePad * s - 10 * s;
        _columns = Math.Max(1, (int)((_gridW + TileGapX * s) / _pitchX));
        _gridW = _columns * _pitchX - TileGapX * s;

        float available = vertical ? work.Height : dock.Top - work.Top - DockGap * s;
        float maxSheetH = Math.Max(3 * _pitchY + HeaderH * s, available - 2 * _margin);
        int rows = Math.Clamp((int)((maxSheetH - HeaderH * s - SidePad * s + TileGapY * s) / _pitchY), 3, 9);
        float height = HeaderH * s + rows * _pitchY - TileGapY * s + SidePad * s;

        float windowW = (float)Math.Ceiling(width + 2 * _margin), windowH = (float)Math.Ceiling(height + 2 * _margin);
        float x = Math.Clamp(dock.Left + dock.Width / 2f - windowW / 2f, work.Left, Math.Max(work.Left, work.Right - windowW));
        float y = vertical ? work.Top + (work.Height - windowH) / 2f : Math.Max(work.Top - _margin, dock.Top - DockGap * s - windowH);
        _window.SetBounds((int)MathF.Round(x), (int)MathF.Round(y), (int)windowW, (int)windowH);

        _sheetRect = new RectangleF(_margin, _margin, width, height);
        _gridLeft = _margin + SidePad * s + (width - 2 * SidePad * s - 10 * s - _gridW) / 2f;
        _gridTop = _margin + HeaderH * s;
        _viewportH = height - HeaderH * s - SidePad * s;
        _viewport = new RectangleF(_gridLeft - 8 * s, _gridTop, _gridW + 16 * s, _viewportH);
        _closeButton = new RectangleF(_sheetRect.Right - (SidePad + 24) * s, _sheetRect.Top + (HeaderH - 24) * s / 2f, 24 * s, 24 * s);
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
        if (!_viewport.Contains(p)) return -1;
        int row = (int)MathF.Floor((p.Y - _gridTop + _scroll) / _pitchY);
        int column = (int)MathF.Floor((p.X - _gridLeft) / _pitchX);
        if (row < 0 || column < 0 || column >= _columns) return -1;
        int index = row * _columns + column;
        return index < _tiles.Count ? index : -1;
    }

    // ---------------------------------------------------------------- input

    private nint? OnMessage(uint msg, nint wParam, nint lParam)
    {
        switch (msg)
        {
            case WM_APP.Frame: OnFrame(); return 0;
            case WM_APP.PickerApps: OnApps(wParam); return 0;
            case WM_APP.PickerIcons: OnIconStep(); return 0;
            case WM.COPYDATA when Marshal.ReadIntPtr(lParam) == (nint)1:
                // Development aid: "save a picture of yourself". Answered from a posted message: compositing asks the
                // shell for the wallpaper, and the shell cannot be called while a sent message is being dispatched.
                _picturePrefix = Marshal.PtrToStringUni(Marshal.ReadIntPtr(lParam, 2 * IntPtr.Size)) ?? "";
                Win32.PostMessageW(_window.Handle, WM_APP.PickerSnapshot, 0, 0);
                return 1;
            case WM_APP.PickerSnapshot: SnapshotTo(_picturePrefix); return 0;
            case WM.TIMER when (int)wParam == (int)TimerId.Close:
                Win32.KillTimer(_window.Handle, wParam);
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
                    _dragging = false;
                    Win32.ReleaseCapture();
                    if (!_dragMoved) Pick(LayeredWindow.MousePoint(lParam));
                }
                return 0;
            case WM.RBUTTONUP:
            case WM.MBUTTONUP: Close(); return 0;
            case WM.MOUSEWHEEL:
                Win32.KillTimer(_window.Handle, (nint)TimerId.Close);   // being scrolled means it is in use
                // A wheel notch moves three rows, in the direction the wheel turned (up = towards the beginning).
                int delta = (short)((long)lParam >> 16);
                _scrollTarget = Math.Clamp(_scrollTarget - Math.Sign(delta) * 3 * _pitchY, 0, MaxScroll);
                _pump.RequestFrame();
                return 0;
        }
        return null;
    }

    private void OnMouseMove(Point p, bool button)
    {
        Win32.KillTimer(_window.Handle, (nint)TimerId.Close);
        if (_dragging)
        {
            int travel = _dragStartY - p.Y;
            if (Math.Abs(travel) >= DragThreshold) _dragMoved = true;
            if (_dragMoved)
            {
                _scroll = _scrollTarget = Math.Clamp(_dragStartScroll + travel, 0, MaxScroll);
                if (_open && !_closing) Render();
            }
            return;
        }
        int hover = button ? -1 : HitTest(p);
        if (hover == _hover) return;
        _hover = hover;
        if (_open && !_closing) Render();
    }

    private void OnMouseLeave()
    {
        // Like a menu: going elsewhere dismisses it, after a short grace so a slip of the pointer does not.
        // (Automated tests set GLASSDOCK_TEST_HOLD=1 so that the real pointer cannot close the sheet under them.)
        if (_dragging || !_open || _closing || Environment.GetEnvironmentVariable("GLASSDOCK_TEST_HOLD") == "1") return;
        Win32.SetTimer(_window.Handle, (nint)TimerId.Close, CloseGraceMs, 0);
        if (_hover != -1) { _hover = -1; Render(); }
    }

    private void Pick(Point p)
    {
        int index = HitTest(p);
        if (index == CloseButtonHover) { Close(); return; }
        if (index < 0) return;
        Tile tile = _tiles[index];
        if (tile.Info is null) Resolve(tile);
        if (tile.Info is null || tile.Pinned) return;
        _dock.Pin(tile.App.Target, tile.App.Name);
        Log.Info($"app sheet: pinned '{tile.App.Name}'");
        tile.Pinned = true;
        _popIndex = index;
        _popStart = _clock.Elapsed.TotalSeconds;
        Render();
        _pump.RequestFrame();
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

        bool dark = _dock.DarkTheme;
        int a = (int)Math.Clamp(_fade * 255, 0, 255);
        var text = Color.FromArgb(a, dark ? Color.White : Color.FromArgb(26, 28, 32));
        var faint = Color.FromArgb(a * 78 / 100, dark ? Color.White : Color.FromArgb(26, 28, 32));
        var glass = Color.FromArgb(a * 24 / 100, Color.White);

        // Header: title, a hint, and the close button.
        using (var titleBrush = new SolidBrush(text))
        {
            var titleBox = new RectangleF(_sheetRect.Left + SidePad * _dpi, _sheetRect.Top, _sheetRect.Width * 0.5f, HeaderH * _dpi);
            g.DrawString("添加到程序坞", _titleFont!, titleBrush, titleBox, _plain);
        }
        using (var hintBrush = new SolidBrush(faint))
        {
            var hintBox = new RectangleF(_sheetRect.Left + SidePad * _dpi + _sheetRect.Width * 0.34f, _sheetRect.Top,
                _closeButton.Left - 16 * _dpi - (_sheetRect.Left + SidePad * _dpi + _sheetRect.Width * 0.34f), HeaderH * _dpi);
            using var rightAligned = new StringFormat(_plain) { Alignment = StringAlignment.Far };
            g.DrawString("点击图标即可添加 · 鼠标移开、右键或点 ✕ 关闭", _hintFont!, hintBrush, hintBox, rightAligned);
        }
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
            using var note = new SolidBrush(faint);
            var box = new RectangleF(_sheetRect.Left, _gridTop, _sheetRect.Width, _viewportH);
            g.DrawString(_listing ? "正在读取应用列表…" : "没有读到应用列表。可以用右键菜单里的「添加文件或快捷方式…」手动选择。", _noteFont!, note, box, _centered);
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
            DrawScrollBar(g, faint);
            DrawTooltip(g, text);
        }
        _window.Present((byte)a);
    }

    private void DrawTile(Graphics g, Tile tile, RectangleF rect, bool hovered, bool popping, Color text, Color glass)
    {
        float s = _dpi;
        if (hovered && !tile.Pinned)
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
            if (tile.Pinned) Imaging.DrawSubpixel(g, icon, iconRect, new RectangleF(0, 0, icon.Width, icon.Height), _dim);
            else g.DrawImage(icon, iconRect);
        else
        {
            // Not read yet: a quiet lettered tile stands in.
            using var shape = Imaging.Squircle(iconRect);
            using var fill = new LinearGradientBrush(iconRect, Color.FromArgb(235, 226, 228, 232), Color.FromArgb(235, 206, 209, 214), LinearGradientMode.Vertical);
            g.FillPath(fill, shape);
            using var font = _dock.CreateFont(name, IconSize * 0.5f);
            using var brush = new SolidBrush(Color.FromArgb(200, 96, 100, 108));
            g.DrawString(name[..1], font, brush, iconRect, _centered);
        }

        var labelBox = new RectangleF(rect.Left, rect.Top + _iconSize + 5 * s, rect.Width, LabelH * s);
        using (var label = new SolidBrush(tile.Pinned ? Color.FromArgb(text.A * 55 / 100, text) : text))
            g.DrawString(name, LabelFont(name), label, labelBox, _centered);

        if (tile.Pinned)
        {
            // A small blue check at the corner of the icon: "already in the dock".
            float radius = 8.5f * s;
            (float cx, float cy) = (iconRect.Right - 3 * s, iconRect.Bottom - 3 * s);
            using var badge = new SolidBrush(Color.FromArgb(text.A, 0, 120, 215));
            g.FillEllipse(badge, cx - radius, cy - radius, 2 * radius, 2 * radius);
            using var pen = new Pen(Color.FromArgb(text.A, Color.White), 1.9f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLine(pen, cx - 3.6f * s, cy + 0.2f * s, cx - 0.8f * s, cy + 3.0f * s);
            g.DrawLine(pen, cx - 0.8f * s, cy + 3.0f * s, cx + 4.0f * s, cy - 3.2f * s);
        }
    }

    private void DrawScrollBar(Graphics g, Color tint)
    {
        float content = Rows * _pitchY - (_pitchY - _tileH);
        if (content <= _viewportH + 1) return;
        float trackX = _sheetRect.Right - SidePad * _dpi + 3 * _dpi;
        float thumb = MathF.Max(36 * _dpi, _viewportH * _viewportH / content);
        float travel = _viewportH - thumb;
        float y = _viewport.Top + (MaxScroll > 0 ? _scroll / MaxScroll * travel : 0);
        using var track = new SolidBrush(Color.FromArgb(tint.A * 22 / 100, tint));
        using var knob = new SolidBrush(Color.FromArgb(tint.A * 70 / 100, tint));
        g.FillRectangle(track, trackX, _viewport.Top, 4 * _dpi, _viewportH);
        g.FillRectangle(knob, trackX, y, 4 * _dpi, thumb);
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
        Log.Info($"app sheet: snapshot {_tiles.Count} entries, {_tiles.Count(t => t.Info is not null)} read, hover {_hover}, scroll {_scroll:F0}/{MaxScroll:F0}");
    }

    /// <summary>
    /// Development aid: lays the sheet out where it would appear, reads the app list, resolves every entry and
    /// saves the surface alone and composited over the wallpaper, without showing the window.
    /// </summary>
    public void Preview(string prefix, int scrollRows = 0)
    {
        _open = true;
        _closing = false;
        _fade = 1;
        _hover = -1;
        _clock.Restart();
        Place();
        _sheet?.Dispose();
        _sheet = _dock.BuildSheet(_window.Bounds, _sheetRect, Radius);
        EnsureFonts();
        _catalog ??= InstalledApps.Enumerate();
        Fill(_catalog);
        foreach (Tile tile in _tiles) Resolve(tile);   // a still picture should show the finished sheet, so wait for every entry
        _scroll = _scrollTarget = Math.Clamp(scrollRows * _pitchY, 0, MaxScroll);
        _hover = Math.Min(_tiles.Count - 1, scrollRows * _columns + 2);
        Render();
        SavePictures(prefix);
        Log.Info($"app sheet preview: {_tiles.Count} tiles, unresolved {_tiles.Count(t => t.Info is null)}, without icon {_tiles.Count(t => t.Info is not null && t.Icon is null)}, pinned {_tiles.Count(t => t.Pinned)}, scroll {_scroll:F0}/{MaxScroll:F0}, {_columns} columns, {Rows} rows");
        _open = false;
        ClearTiles();
    }
}
