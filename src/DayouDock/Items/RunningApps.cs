using System.Diagnostics.CodeAnalysis;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using DayouDock.Native;

namespace DayouDock.Items;

/// <summary>A top-level application window, the way the taskbar and Alt+Tab see it.</summary>
internal sealed class AppWindow(nint hwnd, string title, string key, uint processId)
{
    public nint Hwnd { get; } = hwnd;
    public uint ProcessId { get; } = processId;
    public string Key { get; set; } = key;
    public string Title { get; set; } = title;
    public Rectangle Bounds { get; set; }
    public bool Minimized { get; set; }
    public long LastActive { get; set; }
}

/// <summary>
/// Tracks which application windows exist and which app they belong to. A scan is one EnumWindows pass
/// (a fraction of a millisecond); WinEvent hooks only ask for scans when something changes, so a quiet
/// desktop costs nothing. Hooks are out-of-context: no code is ever injected into other processes.
/// </summary>
internal sealed class RunningApps : IDisposable
{
    private static readonly HashSet<string> s_hiddenClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Progman", "WorkerW", "Shell_ChildWindow", "Windows.UI.Core.CoreWindow",
        "Xaml_WindowedPopupClass", "SysShadow", "tooltips_class32", "ForegroundSticky", "SplashScreenCommonWindow",
    };

    private static readonly string[] s_hiddenAumids =
    [
        "ShellExperienceHost", "StartMenuExperienceHost", "Client.CBS", "Windows.Search", "InputApp", "LockApp",
        "Windows.WidgetsPlatform", "Microsoft.Windows.ShellHost", "ApplicationSeparator", "CrossDevice",
    ];

    private static readonly uint[] s_events =
    [
        Win32.EVENT_SYSTEM_FOREGROUND, Win32.EVENT_SYSTEM_MINIMIZESTART, Win32.EVENT_SYSTEM_MINIMIZEEND,
        Win32.EVENT_OBJECT_SHOW, Win32.EVENT_OBJECT_HIDE, Win32.EVENT_OBJECT_DESTROY,
        Win32.EVENT_OBJECT_CLOAKED, Win32.EVENT_OBJECT_UNCLOAKED, Win32.EVENT_OBJECT_LOCATIONCHANGE,
    ];

    private readonly Dictionary<nint, AppWindow> _windows = new();
    private readonly Dictionary<uint, string> _processPaths = new();
    private readonly WinEventDelegate _hookProc;      // rooted for as long as the hooks exist
    private readonly uint _ownProcessId = (uint)Environment.ProcessId;
    private readonly List<nint> _hooks = new();
    private readonly object _gate = new();                // scans never run twice at once (UI thread vs. the first scan)
    private long _activeStamp;

    /// <summary>Something happened; the owner should schedule a (debounced) <see cref="Scan"/>. False when only window positions moved.</summary>
    public event Action<bool>? Invalidated;

    /// <summary>Raised after every scan.</summary>
    public event Action? Scanned;

    /// <summary>Raised after a scan when the set of windows, their state, or their position changed.</summary>
    public event Action? Changed;

    /// <summary>
    /// A top-level window moved, showed, or hid, before any scan: raised for the taskbar too, which the scan leaves
    /// out. The owner uses it to keep the edge strip above the taskbar each time the taskbar slides in or away.
    /// </summary>
    public event Action<nint>? Moved;

    public IReadOnlyCollection<AppWindow> Windows => _windows.Values;
    public nint ForegroundWindow { get; private set; }

    /// <summary>The application window with this handle, as the last scan saw it.</summary>
    public bool TryGet(nint hwnd, [NotNullWhen(true)] out AppWindow? window) => _windows.TryGetValue(hwnd, out window);

    public RunningApps() => _hookProc = OnWinEvent;

    /// <summary>Installs the hooks; they are what asks for scans from now on.</summary>
    public void Start()
    {
        foreach (uint evt in s_events)
        {
            nint hook = Win32.SetWinEventHook(evt, evt, 0, _hookProc, 0, 0, Win32.WINEVENT_OUTOFCONTEXT | Win32.WINEVENT_SKIPOWNPROCESS);
            if (hook != 0) _hooks.Add(hook);
        }
        ForegroundWindow = Win32.GetForegroundWindow();
    }

    /// <summary>
    /// Runs one enumeration on a short-lived thread and returns the thread so the owner can wait for it. Raises nothing:
    /// the owner raises <see cref="Scanned"/> on its own thread afterwards. Only the first scan at startup uses this,
    /// so it overlaps the icon work instead of stalling the dock right after it appears.
    /// </summary>
    public Thread StartBackgroundScan()
    {
        var thread = new Thread(() => Scan(raiseEvents: false)) { IsBackground = true, Name = "DayouDock.firstScan" };
        thread.Start();
        return thread;
    }

    private void OnWinEvent(nint hook, uint evtType, nint hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != Win32.OBJID_WINDOW) return;     // child controls and carets fire these too; ignore them
        if (evtType == Win32.EVENT_SYSTEM_FOREGROUND)
        {
            ForegroundWindow = hwnd;
            if (_windows.TryGetValue(hwnd, out var active)) active.LastActive = ++_activeStamp;
        }
        if (evtType is Win32.EVENT_OBJECT_LOCATIONCHANGE or Win32.EVENT_OBJECT_SHOW or Win32.EVENT_OBJECT_HIDE) Moved?.Invoke(hwnd);
        lock (_gate) _triggers[evtType] = _triggers.TryGetValue(evtType, out int seen) ? seen + 1 : 1;
        Invalidated?.Invoke(evtType != Win32.EVENT_OBJECT_LOCATIONCHANGE);
    }

    /// <summary>
    /// The dock itself switched to a window (a click on its icon). The hook notes it when Windows grants the switch;
    /// this also notes it when Windows refuses it, so that an app asked for from behind the overflow entry is not
    /// left hidden right after it was asked for.
    /// </summary>
    public void NoteActivated(nint hwnd)
    {
        lock (_gate)
            if (_windows.TryGetValue(hwnd, out AppWindow? window)) window.LastActive = ++_activeStamp;
    }

    /// <summary>
    /// Re-enumerates every application window, then raises <see cref="Scanned"/> and, if needed, <see cref="Changed"/>.
    /// <paramref name="raiseEvents"/> is false only for the background first scan, whose owner raises them itself.
    /// </summary>
    public void Scan(bool raiseEvents = true)
    {
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        bool changed;
        int count;
        lock (_gate) count = ScanCore(out changed);
        double enumerateMs = Since(started);
        if (raiseEvents)
        {
            Scanned?.Invoke();
            if (changed) Changed?.Invoke();
        }
        double ms = Since(started);
        // A hot path: quiet scans are not written (two days of them made 36,000 lines, nine tenths of the log,
        // 2026-12-23). A slow one is, split into the enumeration and what followed it in the owner's handlers (the
        // layout and the paint), so that a stall can be told apart; and one line an hour says how many there were
        // and what set them off — a machine nobody touches should not be scanned a thousand times an hour.
        lock (_gate) CountScan();
        if (ms > 50) Log.Info($"window scan took {ms:F0} ms ({count} windows): {enumerateMs:F0} ms to enumerate, {ms - enumerateMs:F0} ms in what followed");
    }

    private static double Since(long started) => (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

    private readonly Dictionary<uint, int> _triggers = new();   // event types that asked for a scan this hour
    private int _scansThisHour;
    private long _hour = -1;

    private void CountScan()
    {
        long hour = DateTime.UtcNow.Ticks / TimeSpan.TicksPerHour;
        if (hour != _hour)
        {
            if (_scansThisHour > 0) Log.Info($"window scans in the hour to {DateTime.Now:HH:mm}: {_scansThisHour} (events: {string.Join(", ", _triggers.OrderByDescending(t => t.Value).Select(t => $"{EventName(t.Key)} {t.Value}"))})");
            _hour = hour;
            _scansThisHour = 0;
            _triggers.Clear();
        }
        _scansThisHour++;
    }

    private static string EventName(uint type) => type switch
    {
        Win32.EVENT_SYSTEM_FOREGROUND => "foreground",
        Win32.EVENT_SYSTEM_MINIMIZESTART => "minimize",
        Win32.EVENT_SYSTEM_MINIMIZEEND => "restored",
        Win32.EVENT_OBJECT_SHOW => "show",
        Win32.EVENT_OBJECT_HIDE => "hide",
        Win32.EVENT_OBJECT_DESTROY => "destroy",
        Win32.EVENT_OBJECT_CLOAKED => "cloaked",
        Win32.EVENT_OBJECT_UNCLOAKED => "uncloaked",
        Win32.EVENT_OBJECT_LOCATIONCHANGE => "move",
        _ => $"0x{type:X}",
    };

    /// <summary>One enumeration pass. Returns how many windows were found, and whether anything the dock draws changed.</summary>
    private int ScanCore(out bool changed)
    {
        changed = false;
        var fresh = new List<AppWindow>(64);

        Win32.EnumWindows((hwnd, _) =>
        {
            if (IsAppWindow(hwnd, out AppWindow? window) && window is not null) fresh.Add(window);
            return true;
        }, 0);

        foreach (var window in fresh)
        {
            if (_windows.TryGetValue(window.Hwnd, out var old) && old.Key == window.Key)
            {
                window.LastActive = old.LastActive;
                changed |= old.Title != window.Title || old.Minimized != window.Minimized || old.Bounds != window.Bounds;
            }
            else changed = true;                           // new window, or it changed identity
            _windows[window.Hwnd] = window;
        }

        changed |= _windows.Count != fresh.Count;
        if (changed || _windows.Count != fresh.Count)
        {
            var alive = new HashSet<nint>(fresh.Select(w => w.Hwnd));
            foreach (nint gone in _windows.Keys.Where(h => !alive.Contains(h)).ToArray()) _windows.Remove(gone);
        }

        var livePids = new HashSet<uint>(fresh.Select(w => w.ProcessId));
        foreach (uint stale in _processPaths.Keys.Where(p => !livePids.Contains(p)).ToArray()) _processPaths.Remove(stale);

        return fresh.Count;
    }

    /// <summary>Decides whether a top-level window counts as an application window, and which app it belongs to.</summary>
    internal bool IsAppWindow(nint hwnd, out AppWindow? window)
    {
        window = null;
        if (hwnd == 0 || !Win32.IsWindowVisible(hwnd) || Cloaked(hwnd)) return false;
        if (!IsAppWindowKind(hwnd, out uint processId, out string cls)) return false;

        string title = TitleOf(hwnd);
        if (title.Length == 0 && cls != "ApplicationFrameWindow") return false;

        string key = KeyFor(hwnd, processId, cls);
        if (key.Length == 0) return false;

        Win32.GetWindowRect(hwnd, out RECT bounds);
        bool minimized = Win32.IsIconic(hwnd);
        window = new AppWindow(hwnd, title, key, processId)
        {
            Bounds = minimized ? Rectangle.Empty : bounds,
            Minimized = minimized,
            LastActive = hwnd == ForegroundWindow ? ++_activeStamp : 0,
        };
        return true;
    }

    /// <summary>
    /// The tests every application window passes, shown or hidden: another process, a class the shell keeps to
    /// itself, no tool-window or non-activating style, owned by nothing. False with zeros otherwise.
    /// </summary>
    private bool IsAppWindowKind(nint hwnd, out uint processId, out string cls)
    {
        processId = 0;
        cls = "";
        if (hwnd == 0) return false;
        _ = Win32.GetWindowThreadProcessId(hwnd, out processId);
        if (processId == 0 || processId == _ownProcessId) return false;

        var className = new StringBuilder(128);
        Win32.GetClassNameW(hwnd, className, className.Capacity);
        cls = className.ToString();
        if (s_hiddenClasses.Contains(cls)) return false;

        const int WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
        int exStyle = (int)Win32.GetWindowLongPtrW(hwnd, Win32.GWL_EXSTYLE);
        if ((exStyle & WS_EX_TOOLWINDOW) != 0 || (exStyle & WS_EX_NOACTIVATE) != 0) return false;
        return Win32.GetAncestor(hwnd, Win32.GA_ROOTOWNER) == hwnd;
    }

    /// <summary>Whether the desktop window manager has cloaked the window (a suspended store app's frame, a shell view switched away).</summary>
    private static bool Cloaked(nint hwnd) =>
        Win32.DwmGetWindowAttribute(hwnd, Win32.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0;

    /// <summary>
    /// The main window of an app that is running but shows none: an app closed to its tray icon hides its window
    /// instead of ending, and starting its program again would open a second copy of it (WeChat offers a new login
    /// for another account). Asked only when a click would otherwise launch. The window passes the tests of
    /// <see cref="IsAppWindow"/> except that it is hidden or cloaked and must carry a title; the frames of store
    /// apps are left to the shell. Among the app's such windows the biggest one is the one. Null when there is none.
    /// </summary>
    public AppWindow? HiddenMainWindow(string key)
    {
        if (key.Length == 0) return null;
        AppWindow? best = null;
        long bestArea = 0;
        Win32.EnumWindows((hwnd, _) =>
        {
            if (Win32.IsWindowVisible(hwnd) && !Cloaked(hwnd)) return true;   // a shown window is the scan's business
            if (!IsAppWindowKind(hwnd, out uint processId, out string cls) || cls == "ApplicationFrameWindow") return true;
            string title = TitleOf(hwnd);
            if (title.Length == 0 || !string.Equals(KeyFor(hwnd, processId, cls), key, StringComparison.OrdinalIgnoreCase)) return true;

            var placement = new Win32.WINDOWPLACEMENT { Length = Marshal.SizeOf<Win32.WINDOWPLACEMENT>() };
            long area = 0;
            if (Win32.GetWindowPlacement(hwnd, ref placement))
            {
                RECT bounds = placement.NormalPosition;   // filled in by the call above; read only after it
                area = (long)Math.Max(0, bounds.Width) * Math.Max(0, bounds.Height);
            }
            if (best is null || area > bestArea)
            {
                bestArea = area;
                best = new AppWindow(hwnd, title, key, processId) { Minimized = Win32.IsIconic(hwnd) };
            }
            return true;
        }, 0);
        return best;
    }

    private string KeyFor(nint hwnd, uint processId, string cls)
    {
        nint aumidPtr = Win32.GetPropW(hwnd, "System.AppUserModel.ID");
        string aumid = aumidPtr == 0 ? "" : Marshal.PtrToStringUni(aumidPtr) ?? "";
        if (aumid.Length > 0 && Array.Exists(s_hiddenAumids, a => aumid.Contains(a, StringComparison.OrdinalIgnoreCase))) return "";

        string path = ProcessPath(processId);

        // Store apps are hosted by ApplicationFrameHost and identified by their AUMID.
        if (cls == "ApplicationFrameWindow" || path.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase))
            return aumid.Length > 0 ? aumid : path;

        // Every Explorer folder window counts as the one "Explorer" item; other Explorer shells are ignored.
        if (string.Equals(Path.GetFileName(path), "explorer.exe", StringComparison.OrdinalIgnoreCase))
            return cls == "CabinetWClass" ? "explorer" : "";

        return path.Length > 0 ? path : aumid;
    }

    private string ProcessPath(uint processId)
    {
        if (_processPaths.TryGetValue(processId, out string? cached)) return cached;
        string path = "";
        nint process = Win32.OpenProcess(Win32.PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
        if (process != 0)
        {
            try
            {
                var buffer = new StringBuilder(1024);
                uint size = (uint)buffer.Capacity;
                if (Win32.QueryFullProcessImageNameW(process, 0, buffer, ref size) && size > 0) path = buffer.ToString(0, (int)size);
            }
            finally { Win32.CloseHandle(process); }
        }
        _processPaths[processId] = path;
        return path;
    }

    /// <summary>
    /// Every running process with the id of its parent, from one pass over the toolhelp process list (a millisecond
    /// or so, a few hundred rows). Only take one while there is a question to answer; nothing keeps it.
    /// </summary>
    public static Dictionary<uint, uint> ParentMap()
    {
        var parents = new Dictionary<uint, uint>();
        nint snapshot = Win32.CreateToolhelp32Snapshot(Win32.TH32CS_SNAPPROCESS, 0);
        if (snapshot == -1) return parents;
        try
        {
            var entry = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            if (Win32.Process32FirstW(snapshot, ref entry))
            {
                do { parents[entry.th32ProcessID] = entry.th32ParentProcessID; } while (Win32.Process32NextW(snapshot, ref entry));
            }
        }
        finally { Win32.CloseHandle(snapshot); }
        return parents;
    }

    /// <summary>
    /// Whether a window's process was started, directly or through a chain of launchers, by <paramref name="ancestorProcessId"/>:
    /// what the dock launched may be a stub exe, a script host or a package manager, and the window belongs to a
    /// grandchild. A parent that has exited keeps its id in the child's record, so chains stay intact for a while;
    /// sixteen levels is far more than any launcher needs.
    /// </summary>
    public static bool DescendsFrom(Dictionary<uint, uint> parents, uint processId, uint ancestorProcessId)
    {
        if (processId == 0 || ancestorProcessId == 0) return false;
        uint pid = processId;
        for (int depth = 0; depth < 16; depth++)
        {
            if (pid == ancestorProcessId) return true;
            if (!parents.TryGetValue(pid, out uint parent) || parent == 0) return false;
            pid = parent;
        }
        return false;
    }

    /// <summary>
    /// The package family of a program that runs from a Windows package, the way a store app's files are laid out
    /// (<c>WindowsApps\Name_version_arch__publisher\app.exe</c>): "Name_publisher", which is what the app id of
    /// every app in that package starts with. Null for anything else. Read off the path rather than asked from the
    /// process: it is the same answer, and it costs nothing.
    /// </summary>
    public static string? PackageFamilyOf(string path)
    {
        const string folder = @"\WindowsApps\";
        int at = path.IndexOf(folder, StringComparison.OrdinalIgnoreCase);
        if (at < 0) return null;
        int start = at + folder.Length;
        int end = path.IndexOf('\\', start);
        if (end < 0) return null;
        string full = path[start..end];
        int first = full.IndexOf('_'), last = full.LastIndexOf('_');
        return first > 0 && last > first ? full[..first] + "_" + full[(last + 1)..] : null;
    }

    internal static string TitleOf(nint hwnd)
    {
        int length = Win32.GetWindowTextLengthW(hwnd);
        if (length <= 0) return "";
        var buffer = new StringBuilder(Math.Min(length + 1, 512));
        Win32.GetWindowTextW(hwnd, buffer, buffer.Capacity);
        return buffer.ToString();
    }

    public void Dispose()
    {
        foreach (nint hook in _hooks) Win32.UnhookWinEvent(hook);
        _hooks.Clear();
    }
}
