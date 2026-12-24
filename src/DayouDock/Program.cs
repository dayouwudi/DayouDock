using System.Globalization;
using DayouDock.Config;
using DayouDock.Dock;
using DayouDock.Native;
using DayouDock.Platform;

namespace DayouDock;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // Per-monitor v2 DPI awareness (the published exe also declares this in its manifest).
        Win32.SetProcessDpiAwarenessContext(-4);

        if (args.Length > 0 && args[0] == "--spike")
            return Spike.SpikeRunner.Run(args[1..]);
        if (args.Length > 1 && (args[0] == "--snapshot" || args[0] == "--psnapshot" || args[0] == "--esnapshot"))
            return Diagnostics.Snapshot(args[1], picker: args[0] == "--psnapshot", windowTitle: args[0] == "--esnapshot" ? "DayouDock.Edge" : "DayouDock");
        if (args.Length > 1 && args[0] == "--fsnapshot")
            return Diagnostics.FilesSnapshot(args[1]);
        if (args.Length > 1 && args[0] == "--poke")
            return Diagnostics.Poke(args[1..]);
        if (args.Length > 2 && args[0] == "--launch")
        {
            // Development aid: launch a target exactly the way a click on the dock does, and record the outcome.
            var sei = new SHELLEXECUTEINFO
            {
                cbSize = System.Runtime.InteropServices.Marshal.SizeOf<SHELLEXECUTEINFO>(),
                fMask = Win32.SEE_MASK_NOASYNC,
                lpVerb = null,
                lpFile = args[1],
                nShow = Win32.SW_SHOWNORMAL,
            };
            bool ok = Win32.ShellExecuteExW(ref sei);
            File.WriteAllText(args[2], $"{(ok ? "ok" : "failed")}: error {System.Runtime.InteropServices.Marshal.GetLastWin32Error()}");
            return ok ? 0 : 1;
        }
        if (args.Length > 1 && args[0] == "--autostart")
        {
            // Development aid: turn "start with Windows" on or off, the way the menu does.
            bool enable = args[1] == "on";
            AutoStart.Set(enable);
            AppConfig config = AppConfig.Load();
            config.StartWithWindows = enable;
            config.Save();
            Console.WriteLine($"start with Windows: {(AutoStart.IsEnabled() ? "on" : "off")}");
            return 0;
        }
        if (args.Length > 3 && args[0] == "--icon")
        {
            // Development aid: the picture the shell hands out for one item at one size, saved as it came (no tile
            // built around it). "hwnd:<handle>" (hex or decimal) asks a window for its own icon instead.
            int size = int.TryParse(args[2], out int askedIcon) ? askedIcon : 256;
            ulong handle = 0;
            bool isWindow = args[1].StartsWith("hwnd:", StringComparison.OrdinalIgnoreCase)
                && (ulong.TryParse(args[1][5..], System.Globalization.NumberStyles.HexNumber, null, out handle)
                    || ulong.TryParse(args[1][5..], out handle));
            System.Drawing.Bitmap? icon = isWindow ? IconLoader.FromWindow((nint)handle, size, anySize: true) : IconLoader.Load(args[1], size);
            if (icon is null) { Console.WriteLine($"no icon for '{args[1]}' at {size}"); return 1; }
            int width = icon.Width, height = icon.Height;
            using (icon) icon.Save(args[3], System.Drawing.Imaging.ImageFormat.Png);
            // A window's icon is told by its own size too: the dock takes it only when it is at least IconLoader.MinimumSize.
            string own = isWindow ? $" (the window's own icon is {IconLoader.WindowIconWidth((nint)handle)?.ToString() ?? "unknown"} px)" : "";
            Console.WriteLine($"saved {width}x{height} (asked {size}){own} -> {args[3]}");
            return 0;
        }
        if (args.Length > 1 && args[0] == "--apps")
        {
            // Development aid: dump the Start menu's app list, as the dock resolves each entry, to a tab-separated file.
            // An optional third argument is the icon size to ask the shell for (the timings say what that costs).
            int size = args.Length > 2 && int.TryParse(args[2], out int asked) ? asked : 256;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            List<Items.InstalledApp> apps = Items.InstalledApps.Enumerate();
            long listed = clock.ElapsedMilliseconds;
            // Written one line at a time: a crash on one entry then shows which one.
            File.WriteAllLines(args[1], new[] { $"# {apps.Count} apps listed in {listed} ms; resolving…" });
            long msResolve = 0, msIcons = 0, msMasters = 0, msThumbs = 0;
            int icons = 0;
            var clockAll = System.Diagnostics.Stopwatch.StartNew();
            foreach (var app in apps)
            {
                long mark = clockAll.ElapsedMilliseconds;
                var info = Items.ItemResolver.Resolve(app.Target, null);
                long resolve = clockAll.ElapsedMilliseconds - mark; msResolve += resolve; mark = clockAll.ElapsedMilliseconds;
                long load = 0;
                using var icon = info is null || info.IconSource.Length == 0 ? null : Platform.IconLoader.Load(info.IconSource, size);
                if (icon is not null) { load = clockAll.ElapsedMilliseconds - mark; msIcons += load; mark = clockAll.ElapsedMilliseconds; }
                File.AppendAllText(args[1], $"{resolve,4}\t{load,4}\t{app.Name}\t{app.Target}\t{(info is null ? "<unresolved>" : $"{info.Key}\t{info.Name}\t{info.IconSource}")}{Environment.NewLine}");
                if (icon is null) continue;
                icons++;
                using var master = Rendering.TileBuilder.BuildMaster(icon);
                msMasters += clockAll.ElapsedMilliseconds - mark; mark = clockAll.ElapsedMilliseconds;
                using var thumb = Rendering.Imaging.Scale(master, 62, 62);
                msThumbs += clockAll.ElapsedMilliseconds - mark;
            }
            File.AppendAllText(args[1], $"# {apps.Count} apps at icon size {size}: {listed} ms to list, {msResolve} ms resolve, {icons} icons: {msIcons} ms load, {msMasters} ms master, {msThumbs} ms thumb{Environment.NewLine}");
            return 0;
        }

        if (args.Length > 2 && args[0] == "--make-icon")
        {
            // Development aid: write the program's icon file (and a picture of its sizes to judge them by) from the
            // tray icon's drawing. The icon file belongs to the source tree and is compiled into DayouDock.exe.
            AppIcon.WriteIco(args[1]);
            AppIcon.WritePreview(args[2]);
            Console.WriteLine($"icon written to {args[1]}, preview to {args[2]}");
            return 0;
        }
        if (args.Length > 1 && args[0] == "--zones")
        {
            // Development aid: the time zones Windows knows as the world clock names them, one per line, to a file:
            // "local<TAB>id" first, then "id<TAB>name<TAB>how Windows describes it<TAB>part of the world".
            var lines = new List<string> { $"local\t{TimeZoneInfo.Local.Id}" };
            foreach ((string name, List<Widgets.ZoneInfo> zones) in Widgets.Zones.InRegions())
                lines.AddRange(zones.Select(zone => $"{zone.Id}\t{zone.Name}\t{zone.Place}\t{name}"));
            File.WriteAllLines(args[1], lines);
            return 0;
        }
        if (args.Length > 1 && args[0] == "--config-selftest")
        {
            // Development aid: the saving of the configuration, its backup and the recovery from it, tried in a folder
            // of their own. No window, no message loop: it runs beside a dock that is already running.
            return AppConfig.SelfTest(args[1]);
        }
        if (args.Length > 1 && (args[0] == "--preview" || args[0] == "--picker-preview" || args[0] == "--more-preview" || args[0] == "--running-preview"))
        {
            // Development aid: build everything off-screen, save a picture, exit. Does not need a visible desktop, and
            // runs beside a dock that is already running (it never enters the message loop).
            // "--preview <prefix> [hovered icon] [running apps to add]": the third value puts as many make-believe
            // running apps on the dock as asked for, to see it shrink and fold without opening them.
            // Anywhere after the prefix, "drag=clock:600,300" or "drag=calendar:…" carries a card on the desktop to that
            // place (DIPs from the top left of the screen) the way the pointer would, and "hover=calendar:120,90" puts
            // the pointer at window pixels of the calendar, before the picture is taken.
            Log.Init(AppConfig.LogPath);
            var previewConfig = AppConfig.Load();
            int value = args.Length > 2 && int.TryParse(args[2], out int parsed) ? parsed : -1;
            int extra = args.Length > 3 && int.TryParse(args[3], out int added) ? added : 0;
            var carried = new List<(string Card, float X, float Y)>();
            (string Card, int X, int Y)? hovered = null;
            foreach (string arg in args.Skip(2))
            {
                int equal = arg.IndexOf('=');
                if (equal < 0) continue;
                string[] parts = arg[(equal + 1)..].Split(':', ',');
                if (arg.StartsWith("drag=", StringComparison.Ordinal) && parts.Length == 3
                    && float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float x)
                    && float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float y))
                    carried.Add((parts[0], x, y));
                else if (arg.StartsWith("hover=", StringComparison.Ordinal) && parts.Length == 3 && int.TryParse(parts[1], out int across))
                {
                    // "hover=calendar:120,90" names window pixels: x, then y.
                    if (int.TryParse(parts[2], out int down)) hovered = (parts[0], across, down);
                }
            }
            using (var preview = new DockApp(previewConfig, showWelcome: false))
            {
                preview.Start();
                if (args[0] == "--preview") preview.Preview(args[1], value < 0 ? 2 : value, extra, carried, hovered);
                else
                {
                    // "find=sap": what the adding sheet's search field says in the picture.
                    string find = args.Skip(2).Where(a => a.StartsWith("find=", StringComparison.Ordinal)).Select(a => a["find=".Length..]).FirstOrDefault() ?? "";
                    if (extra > 0) preview.AddExampleRunningApps(extra);
                    preview.PreviewPicker(args[1], Math.Max(0, value),
                        args[0] == "--more-preview" ? SheetMode.More : args[0] == "--running-preview" ? SheetMode.Running : SheetMode.Add, find);
                }
            }
            return 0;
        }

        Log.Init(AppConfig.LogPath);
        Log.Info($"startup: {Log.MsSinceStart():F0} ms at the managed entry point");
        using var single = new Mutex(initiallyOwned: true, @"Local\DayouDock.SingleInstance", out bool firstInstance);
        if (!firstInstance)
        {
            // Already running: it is asked to show the dock, which is what someone who starts DayouDock again from
            // the Start menu wants to see. This second process then leaves without a window.
            nint dock = Win32.FindWindowW(Win32.DockWindowClass, "DayouDock");
            if (dock != 0) Win32.PostMessageW(dock, WM_APP.ShowDock, 0, 0);
            return 0;
        }

        try
        {
            var config = AppConfig.Load();
            bool firstRun = !config.FirstRunDone;
            if (firstRun && config.Pinned.Count == 0) config.Pinned = DefaultItems.Detect();
            Log.Info($"startup: {Log.MsSinceStart():F0} ms after loading the config ({config.Pinned.Count} pinned items)");

            using var app = new DockApp(config, showWelcome: firstRun);
            app.Start();
            // The Start menu and the desktop get a "DayouDock" shortcut, so that the dock can be started by hand once it has been ended.
            Shortcuts.EnsureShortcuts();
            Log.Info($"working set {Environment.WorkingSet / 1048576.0:F1} MB at start");
            return Win32.MessageLoop();
        }
        catch (Exception ex)
        {
            Log.Error(ex);
            Win32.ShowError("DayouDock 无法启动：\n\n" + ex.Message);
            return 1;
        }
    }
}
