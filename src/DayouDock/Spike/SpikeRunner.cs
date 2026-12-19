using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using DayouDock.Native;
using DayouDock.Platform;
using DayouDock.Rendering;

namespace DayouDock.Spike;

/// <summary>
/// Phase-0 technology probe. Shows a real dock bar built from real app icons, runs a magnification
/// animation for a few seconds, then holds a pose for screenshots and writes measurements to the log.
/// Usage: DayouDock --spike [--mode wall|accent|accent-region|solid] [--seconds 4] [--hold 20] [--pose rest|magnify] [--log path]
/// </summary>
internal static class SpikeRunner
{
    public static int Run(string[] args)
    {
        string mode = Arg(args, "mode", "wall");
        double seconds = ParseArg(args, "seconds", 4.0);
        double hold = ParseArg(args, "hold", 20.0);
        string pose = Arg(args, "pose", "rest");
        string dump = Arg(args, "dump", "");
        Log.Init(Arg(args, "log", Path.Combine(Path.GetTempPath(), "glassdock-spike.log")));
        try
        {
            using var app = new SpikeApp(mode, seconds, hold, pose, dump);
            app.Start();
            return Win32.MessageLoop();
        }
        catch (Exception ex)
        {
            Log.Error(ex);
            Win32.ShowError("Spike failed:\n" + ex.Message);
            return 1;
        }
    }

    private static string Arg(string[] args, string key, string fallback)
    {
        for (int i = 0; i + 1 < args.Length; i++)
            if (args[i] == "--" + key) return args[i + 1];
        return fallback;
    }

    private static double ParseArg(string[] args, string key, double fallback) =>
        double.Parse(Arg(args, key, fallback.ToString(CultureInfo.InvariantCulture)), CultureInfo.InvariantCulture);
}

internal sealed class SpikeApp : IDisposable
{
    private enum DrawMethod { Scaled, Prescaled }

    private const int IconBase = 80, IconGap = 14, IconCount = 12, BarHeight = 104, BarInset = 20;
    private const float Magnification = 0.6f, Influence = 2.2f, Quarter = 0.25f;

    private readonly string _mode, _pose, _dump;
    private readonly double _seconds, _hold;
    private readonly LayeredWindow _window;
    private readonly RectangleF _bar;
    private readonly float _iconBottom;
    private readonly List<Bitmap> _masters = new();
    private readonly List<Dictionary<int, Bitmap>> _exact = new();
    private readonly List<double> _renderScaled = new(), _renderPrescaled = new(), _present = new();
    private readonly Stopwatch _clock = new();
    private readonly ManualResetEventSlim _frameDone = new(false);
    private Bitmap? _background;
    private Wallpaper.Info _monitor;
    private Thread? _pump;
    private volatile bool _animating;

    public SpikeApp(string mode, double seconds, double hold, string pose, string dump)
    {
        _mode = mode; _seconds = seconds; _hold = hold; _pose = pose; _dump = dump;
        var work = Win32.PrimaryWorkArea();
        const int w = 1160, h = 250;
        _window = new LayeredWindow(work.Left + (work.Width - w) / 2, work.Bottom - 10 - h, w, h);
        _window.MessageHandler = OnMessage;
        _window.Destroyed += () => Win32.PostQuitMessage(0);
        _bar = new RectangleF(BarInset, h - BarInset - BarHeight, w - 2 * BarInset, BarHeight);
        _iconBottom = _bar.Bottom - 12;
    }

    public void Start()
    {
        var sw = Stopwatch.StartNew();
        float dpi = _window.DpiScale;
        Log.Info($"spike mode={_mode} pose={_pose} dpiScale={dpi} window={_window.Bounds} taskbarEdge={Win32.TaskbarEdge()}");
        LoadIcons();

        var monitor = Wallpaper.Query(_window.Handle);
        _monitor = monitor;
        Rectangle window = _window.Bounds;
        var style = GlassStyle.FrostedLight;
        switch (_mode)
        {
            case "wall":
                // The rendered piece covers exactly the window, so its origin inside the picture is the top-left corner.
                using (var quarter = Wallpaper.Render(window, monitor, Quarter, (int)(style.BlurRadius * dpi), Log.Info))
                    _background = GlassBackground.Build(window.Size, _bar, dpi, style, quarter, Quarter, transparentFill: false);
                break;
            case "accent":
            case "accent-region":
                if (_mode == "accent-region") ApplyRegion(style, dpi);
                Log.Info($"accent acrylic enabled={AccentBackdrop.TryEnable(_window.Handle, Win32.ACCENT_ENABLE_ACRYLICBLURBEHIND, Color.FromArgb(90, 255, 255, 255))}");
                _background = GlassBackground.Build(window.Size, _bar, dpi, style with { ShadowOpacity = 0f, TintTop = 0, TintBottom = 0 },
                    null, Quarter, transparentFill: true);
                break;
            default: // "solid": tinted plate without any blur, the control sample
                _background = GlassBackground.Build(window.Size, _bar, dpi, style, null, Quarter, transparentFill: false);
                break;
        }
        Log.Info($"background built in {sw.ElapsedMilliseconds} ms total");

        Render(_pose == "magnify" ? RestCenter(2) : null, DrawMethod.Prescaled);
        _window.Show();
        Log.Info($"shown after {sw.ElapsedMilliseconds} ms");

        _animating = _seconds > 0;
        if (_animating)
        {
            _pump = new Thread(Pump) { IsBackground = true, Name = "spike-vsync" };
            _pump.Start();
        }
        var exit = new Thread(() =>
        {
            Thread.Sleep(TimeSpan.FromSeconds(_seconds + _hold));
            Win32.PostMessageW(_window.Handle, WM.CLOSE, 0, 0);
        }) { IsBackground = true };
        exit.Start();
        _clock.Restart();
    }

    private void LoadIcons()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string programFiles86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string system = Environment.SystemDirectory;
        var candidates = new[]
        {
            Path.Combine(programFiles86, @"Microsoft\Edge\Application\msedge.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
            @"C:\Program Files\Google\Chrome\Application\chrome.exe",
            Path.Combine(local, @"Programs\Microsoft VS Code\Code.exe"),
            Path.Combine(local, @"Programs\Obsidian\Obsidian.exe"),
            Path.Combine(system, "notepad.exe"),
            @"shell:AppsFolder\Microsoft.WindowsCalculator_8wekyb3d8bbwe!App",
            @"shell:AppsFolder\windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel",
            Path.Combine(local, @"Programs\ZCode\ZCode.exe"),
            @"C:\Program Files\PuTTY\putty.exe",
            Path.Combine(system, "SnippingTool.exe"),
            Path.Combine(system, "cmd.exe"),
        };
        var sw = Stopwatch.StartNew();
        foreach (string path in candidates)
        {
            if (_masters.Count >= IconCount) break;
            if (!path.StartsWith("shell:", StringComparison.Ordinal) && !File.Exists(path)) continue;
            var icon = IconLoader.Load(path);
            if (icon is null) continue;
            Log.Info($"icon {icon.Width}x{icon.Height} <- {path}");
            var master = TileBuilder.BuildMaster(icon);
            icon.Dispose();
            _masters.Add(master);
            _exact.Add(BuildExact(master));
        }
        Log.Info($"loaded {_masters.Count} icons, sprites built in {sw.ElapsedMilliseconds} ms");
    }

    private static Dictionary<int, Bitmap> BuildExact(Bitmap master)
    {
        // One sprite every 4px: a quarter of the memory of 1px steps, still within a 5% rescale at draw time.
        var set = new Dictionary<int, Bitmap>();
        using var half = Imaging.Scale(master, IconBase * 2, IconBase * 2);
        for (int size = IconBase; size <= (int)(IconBase * (1 + Magnification)); size += 4)
            set[size] = Imaging.Scale(half, size, size);
        return set;
    }

    private void ApplyRegion(GlassStyle style, float dpi)
    {
        var b = Rectangle.Round(_bar);
        int d = (int)(style.CornerRadius * dpi * 2);
        nint region = Win32.CreateRoundRectRgn(b.X, b.Y, b.Right + 1, b.Bottom + 1, d, d);
        Win32.SetWindowRgn(_window.Handle, region, true);
    }

    private void Pump()
    {
        while (_animating)
        {
            Win32.WaitVSync();
            _frameDone.Reset();
            Win32.PostMessageW(_window.Handle, WM_APP.Frame, 0, 0);
            if (!_frameDone.Wait(TimeSpan.FromSeconds(2))) break;
        }
    }

    private nint? OnMessage(uint msg, nint wParam, nint lParam)
    {
        if (msg == WM_APP.Frame) { OnFrame(); return 0; }
        if (msg == WM.CLOSE) { Win32.DestroyWindow(_window.Handle); return 0; }
        return null;
    }

    private void OnFrame()
    {
        try
        {
            double t = _clock.Elapsed.TotalSeconds;
            if (t >= _seconds)
            {
                _animating = false;
                Render(_pose == "magnify" ? RestCenter(2) : null, DrawMethod.Prescaled);
                _window.Present();
                if (_dump.Length > 0) Dump();
                Report(t);
                return;
            }

            bool scaled = t < _seconds / 2;
            float cursor = _bar.X + _bar.Width / 2f + MathF.Sin((float)(t * 1.7)) * (_bar.Width / 2f - 40);
            var sw = Stopwatch.StartNew();
            Render(cursor, scaled ? DrawMethod.Scaled : DrawMethod.Prescaled);
            double render = sw.Elapsed.TotalMilliseconds;
            sw.Restart();
            _window.Present();
            double present = sw.Elapsed.TotalMilliseconds;
            (scaled ? _renderScaled : _renderPrescaled).Add(render);
            _present.Add(present);
        }
        finally { _frameDone.Set(); }
    }

    /// <summary>Off-screen preview: the rendered surface alone, and composited over the sharp wallpaper.</summary>
    private void Dump()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_dump))!);
            using var dock = _window.Snapshot();
            dock.Save(_dump + ".png", ImageFormat.Png);
            const int pad = 110;
            Rectangle window = _window.Bounds;
            var region = new Rectangle(window.X - pad, window.Y - pad, window.Width + 2 * pad, window.Height + 2 * pad);
            using var scene = Wallpaper.Render(region, _monitor, 1f, 0);
            using (var g = Graphics.FromImage(scene))
                g.DrawImage(dock, pad, pad, window.Width, window.Height);
            scene.Save(_dump + "-composite.png", ImageFormat.Png);
            Log.Info($"dumped to {_dump}.png and {_dump}-composite.png");
        }
        catch (Exception ex) { Log.Error(ex); }
    }

    private void Report(double elapsed)
    {
        Stat("render, scaled  (HQ bicubic straight from the 256px master)", _renderScaled);
        Stat("render, bucketed (4px-step sprites, bilinear stretch <=5%, sub-pixel position)", _renderPrescaled);
        Stat("present (UpdateLayeredWindow)", _present);
        int frames = _renderScaled.Count + _renderPrescaled.Count;
        Log.Info($"frames={frames} over {elapsed:F2}s => {frames / elapsed:F1} fps");

        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        Win32.SetProcessWorkingSetSize(Win32.GetCurrentProcess(), -1, -1);
        Thread.Sleep(300);
        var p = Process.GetCurrentProcess();
        nint proc = Win32.GetCurrentProcess();
        Log.Info($"memory: private={p.PrivateMemorySize64 / 1048576.0:F1}MB workingSet={p.WorkingSet64 / 1048576.0:F1}MB " +
                 $"threads={p.Threads.Count} handles={p.HandleCount} gdi={Win32.GetGuiResources(proc, Win32.GR_GDIOBJECTS)} user={Win32.GetGuiResources(proc, Win32.GR_USEROBJECTS)}");
        Log.Info($"cpu time total: {p.TotalProcessorTime.TotalMilliseconds:F0} ms");
    }

    private static void Stat(string label, List<double> samples)
    {
        if (samples.Count == 0) { Log.Info($"{label}: no samples"); return; }
        var sorted = samples.Order().ToList();
        Log.Info($"{label}: n={sorted.Count} avg={sorted.Average():F2}ms p95={sorted[(int)(sorted.Count * 0.95)]:F2}ms max={sorted[^1]:F2}ms");
    }

    private float RestCenter(int index) =>
        _bar.X + _bar.Width / 2f + (index - (_masters.Count - 1) / 2f) * (IconBase + IconGap);

    private void Render(float? cursor, DrawMethod method)
    {
        int n = _masters.Count;
        using var g = _window.BeginDraw();
        g.DrawImageUnscaled(_background!, 0, 0);

        float slot = IconBase + IconGap;
        var sizes = new float[n];
        float total = 0;
        for (int i = 0; i < n; i++)
        {
            float f = 0;
            if (cursor is float c)
            {
                float d = MathF.Abs(c - RestCenter(i)) / slot;
                if (d < Influence) { float k = MathF.Cos(MathF.PI * d / (2 * Influence)); f = k * k; }
            }
            sizes[i] = IconBase * (1 + Magnification * f);
            total += sizes[i];
        }
        total += IconGap * (n - 1);

        float x = _bar.X + (_bar.Width - total) / 2f;
        using var ia = Imaging.NewTileFlipAttributes();
        for (int i = 0; i < n; i++)
        {
            float s = sizes[i];
            if (method == DrawMethod.Scaled)
                Imaging.DrawSubpixel(g, _masters[i], new RectangleF(x, _iconBottom - s, s, s), new RectangleF(0, 0, _masters[i].Width, _masters[i].Height), ia);
            else
            {
                // Nearest pre-rendered sprite below the wanted size, stretched by at most 5% with cheap bilinear.
                int bucket = (int)MathF.Floor(s / 4f) * 4;
                var sprite = _exact[i][bucket];
                g.InterpolationMode = InterpolationMode.Bilinear;
                Imaging.DrawSubpixel(g, sprite, new RectangleF(x, _iconBottom - s, s, s), new RectangleF(0, 0, bucket, bucket), ia);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            }
            using var dot = new SolidBrush(Color.FromArgb(70, 20, 24, 30));
            g.FillEllipse(dot, x + s / 2f - 2.5f, _bar.Bottom - 7.5f, 5, 5);
            x += s + IconGap;
        }
    }

    public void Dispose()
    {
        _animating = false;
        foreach (var m in _masters) m.Dispose();
        foreach (var set in _exact) foreach (var b in set.Values) b.Dispose();
        _background?.Dispose();
        _window.Dispose();
    }
}
