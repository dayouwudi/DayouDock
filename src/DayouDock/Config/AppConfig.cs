using System.Text.Json;
using System.Text.Json.Serialization;

namespace DayouDock.Config;

public enum DockEdge { Bottom, Left, Right }

public enum ShowMode { SmartHide, Always, AutoHide }

/// <summary>Where a kept app lives: on the dock itself, or inside the "more apps" sheet.</summary>
public enum AppGroup { Dock, More }

/// <summary>What our own desktop shows: the wallpaper Windows uses, or a picture chosen here.</summary>
public enum DesktopWallpaper { Windows, Picture }

/// <summary>How a picture is fitted to the monitor. The values are those of the Windows wallpaper positions.</summary>
public enum WallpaperFit { Center = 0, Stretch = 2, Fit = 3, Fill = 4 }

public sealed class DesktopSettings
{
    /// <summary>Our own desktop covers the Windows one, its icons included. Off: the Windows desktop as it is.</summary>
    public bool Enabled { get; set; } = true;
    public DesktopWallpaper Wallpaper { get; set; } = DesktopWallpaper.Windows;
    /// <summary>The picture shown when <see cref="Wallpaper"/> is Picture.</summary>
    public string? Path { get; set; }
    public WallpaperFit Fit { get; set; } = WallpaperFit.Fill;
}

public sealed class WorldClockSettings
{
    /// <summary>A card at the top right of our own desktop with the time in the zones shown.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Windows' ids of the zones shown, in the order they are shown. Until any was chosen (<see cref="ZonesChosen"/>
    /// is false), this computer's own zone and a few common ones are shown instead.
    /// </summary>
    public List<string> Zones { get; set; } = new();

    /// <summary>The zones were chosen, so an empty list means none. False in a configuration that never chose.</summary>
    public bool ZonesChosen { get; set; }

    /// <summary>A zone where it is night (22:00–07:00) is dimmed and has a moon.</summary>
    public bool DimAtNight { get; set; } = true;

    /// <summary>Where the card was put by hand. Null: where it goes by default, the top right of the screen.</summary>
    public CardPlace? Place { get; set; }
}

/// <summary>
/// Where a card on our own desktop (the world clock, the calendar) was put by hand: its top left in DIPs (1/96 of
/// an inch, as Windows counts them) from the top left of the screen.
/// </summary>
public sealed class CardPlace
{
    public double Left { get; set; }
    public double Top { get; set; }
}

public sealed class CalendarSettings
{
    /// <summary>A card on our own desktop (to the left of the others) with a month: today, and a day clicked.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Where the card was put by hand (see <see cref="CardPlace"/>).</summary>
    public CardPlace? Place { get; set; }
}

public sealed class PinnedItem
{
    /// <summary>Path, shortcut, URL, or shell parsing name (shell:…, ms-settings:…) to launch.</summary>
    public string Target { get; set; } = "";

    /// <summary>Label override; null means "derive it from the target".</summary>
    public string? Name { get; set; }

    /// <summary>On the dock, or in the "more apps" sheet. Files written before this existed have no such line: the dock.</summary>
    public AppGroup Group { get; set; } = AppGroup.Dock;

    /// <summary>
    /// Full paths of the programs whose windows belong to this item although they are not what it launches: what a
    /// launcher started (Doubao's stub starts app\Doubao.exe; the delaware ai agent shortcut runs a script that starts
    /// electron.exe). The dock learns them when it sees such windows come up, or the user ties them by hand; empty
    /// for a plain program whose windows are its own.
    /// </summary>
    public List<string> AlsoKnownAs { get; set; } = new();
}

/// <summary>
/// One tab of the files sheet: a name and the folders whose contents (recursively) the tab lists. The folders are
/// full paths; a folder that has gone (a unplugged drive, a renamed directory) is simply skipped until it is back.
/// </summary>
public sealed class FileCategory
{
    public string Name { get; set; } = "";

    public List<string> Folders { get; set; } = new();
}

public sealed class FilesSettings
{
    /// <summary>
    /// The tabs of the files sheet, in the order they are shown. Empty in a configuration that never changed them:
    /// the sheet then shows the desktop, the documents and the downloads, each as a tab of its own.
    /// </summary>
    public List<FileCategory> Categories { get; set; } = new();

    /// <summary>
    /// The dock's "文件" entry was put on the dock (on a first run, or once for a configuration from before the entry
    /// existed). False only in a configuration that never had it. Once the user took the entry off the dock it stays
    /// off, whatever this says, because the entry is only ever put there while this is false.
    /// </summary>
    public bool EntryAdded { get; set; }
}

public sealed partial class AppConfig
{
    public int Version { get; set; } = 1;
    public DockEdge Edge { get; set; } = DockEdge.Bottom;
    public ShowMode ShowMode { get; set; } = ShowMode.SmartHide;
    /// <summary>Icon size at rest, in DIPs.</summary>
    public int IconSize { get; set; } = 64;
    /// <summary>Largest hover scale. 1.0 turns magnification off.</summary>
    public double Magnification { get; set; } = 1.6;
    public bool ShowRunningApps { get; set; } = true;
    public bool StartWithWindows { get; set; }
    public bool FirstRunDone { get; set; }
    public List<PinnedItem> Pinned { get; set; } = new();
    public DesktopSettings Desktop { get; set; } = new();
    public WorldClockSettings WorldClock { get; set; } = new();
    public CalendarSettings Calendar { get; set; } = new();
    public FilesSettings Files { get; set; } = new();
    /// <summary>The Windows taskbar hides until the pointer touches the bottom edge of the screen, leaving the screen to the dock.</summary>
    public bool HideTaskbar { get; set; } = true;

    public static string DataDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DayouDock");

    /// <summary>
    /// Where the configuration is read from and written to: the user's, unless a test points the dock at one of its
    /// own through the environment, so that no test ever touches what the user set up.
    /// </summary>
    public static string ConfigPath => TestFile("config.json") ?? Path.Combine(DataDirectory, "config.json");

    /// <summary>What the configuration was before the last time it was saved (see <see cref="Save"/>).</summary>
    public static string ConfigBackupPath => Path.Combine(Path.GetDirectoryName(ConfigPath)!, "config.backup.json");

    /// <summary>The log goes next to the configuration a test uses, so that a test may clear it without clearing the user's.</summary>
    public static string LogPath => TestFile("log.txt") ?? Path.Combine(DataDirectory, "log.txt");

    private static string? TestFile(string name) =>
        Environment.GetEnvironmentVariable("GLASSDOCK_TEST_CONFIG_DIR") is { Length: > 0 } directory ? Path.Combine(Path.GetFullPath(directory), name) : null;

    /// <summary>
    /// Source-generated (de)serialization: no reflection, so trimming the executable stays safe. A line in an old
    /// file that nothing here knows any more (the to-do list had one, "Todo") is passed over when reading, and gone
    /// from the file at the next save.
    /// </summary>
    [JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
    [JsonSerializable(typeof(AppConfig))]
    internal sealed partial class AppJsonContext : JsonSerializerContext;

    /// <summary>
    /// Loads the config, or returns a fresh one when there is none that can be read (never throws). A configuration
    /// that went missing or cannot be read any more is taken from what it was before it was last saved (see
    /// <see cref="Save"/>), so that whatever happened to the file, what the user set up is not lost.
    /// </summary>
    public static AppConfig Load()
    {
        if (Read(ConfigPath) is { } config) return config;
        if (Read(ConfigBackupPath) is { } restored)
        {
            Log.Warn($"the configuration could not be read, using what it was before it was last saved ({ConfigBackupPath})");
            // Back where it belongs, so that what is saved from now on starts from it. The backup itself stays as it is.
            try { File.Copy(ConfigBackupPath, ConfigPath, overwrite: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"the configuration could not be put back: {ex.Message}"); }
            return restored;
        }
        return new AppConfig();
    }

    /// <summary>The configuration in a file: null when there is none, or when it cannot be read or understood.</summary>
    private static AppConfig? Read(string path)
    {
        try
        {
            if (File.Exists(path)) return JsonSerializer.Deserialize(File.ReadAllText(path), AppJsonContext.Default.AppConfig);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            Log.Error($"config could not be read ({path}): {ex.Message}");
        }
        return null;
    }

    /// <summary>
    /// Writes atomically (temp file + replace) so a crash can never leave a half-written config, and keeps what the
    /// file was before as a backup (see <see cref="Load"/>): only when it changed, and only when what was there could
    /// be read, so that a save never replaces a good backup with a broken file.
    /// </summary>
    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
            string json = JsonSerializer.Serialize(this, AppJsonContext.Default.AppConfig);
            string? before = ReadText(ConfigPath);
            if (before is not null && Parse(before) is { } previous && Parse(json) is { } next && !JsonElement.DeepEquals(previous, next))
            {
                string backupTmp = ConfigBackupPath + ".tmp";
                File.WriteAllText(backupTmp, before);
                File.Move(backupTmp, ConfigBackupPath, overwrite: true);
            }
            string tmp = ConfigPath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, ConfigPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error($"config could not be saved: {ex.Message}");
        }
    }

    private static string? ReadText(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"config could not be read before saving ({path}): {ex.Message}");
            return null;
        }
    }

    /// <summary>The text as JSON, whatever its layout (indented or not, escaped or not); null when it is not JSON.</summary>
    private static JsonElement? Parse(string text)
    {
        try { return JsonDocument.Parse(text).RootElement.Clone(); }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// Development aid (<c>--config-selftest &lt;folder&gt;</c>): saving, the keeping of what the configuration was
    /// before, and the recovery from it, tried in an empty folder of the test's own. What came out is written to
    /// "selftest.txt" there. Nothing of the user's is touched.
    /// </summary>
    public static int SelfTest(string directory)
    {
        Directory.CreateDirectory(directory);
        Environment.SetEnvironmentVariable("GLASSDOCK_TEST_CONFIG_DIR", directory);
        var lines = new List<string>();
        int failed = 0;
        void Check(string what, bool ok)
        {
            lines.Add($"{(ok ? "ok   " : "FAIL ")}{what}");
            if (!ok) failed++;
        }
        try
        {
            File.Delete(ConfigPath);
            File.Delete(ConfigBackupPath);
            var config = new AppConfig { FirstRunDone = true };
            config.Pinned.Add(new PinnedItem { Target = "one" });
            config.Save();
            Check("a first save writes the configuration, and no file from before yet", Read(ConfigPath) is { Pinned.Count: 1 } && !File.Exists(ConfigBackupPath));
            config.Pinned.Add(new PinnedItem { Target = "two" });
            config.Save();
            Check("a change is saved, and what the configuration was before is kept beside it", Read(ConfigPath) is { Pinned.Count: 2 } && Read(ConfigBackupPath) is { Pinned.Count: 1 });
            config.Save();
            Check("saving the same again leaves the file from before what it was", Read(ConfigBackupPath) is { Pinned.Count: 1 });
            File.WriteAllText(ConfigPath, "");
            Check("a configuration that cannot be read (an empty file) is taken from what it was before, and put back where it belongs",
                Load() is { Pinned.Count: 1 } && Read(ConfigPath) is { Pinned.Count: 1 } && Read(ConfigBackupPath) is { Pinned.Count: 1 });
            AppConfig again = Load()!;
            again.Pinned.Add(new PinnedItem { Target = "two" });
            again.Save();
            Check("a change after that keeps the whole configuration that was put back, never the broken file", Read(ConfigBackupPath) is { Pinned.Count: 1 });
            File.Delete(ConfigPath);
            // What was kept is one change behind: the last change is what a lost file costs, nothing more.
            Check("a configuration that is gone is taken from what it was before (one change behind at the most), and put back",
                Load() is { Pinned.Count: 1 } && Read(ConfigPath) is { Pinned.Count: 1 });
            File.Delete(ConfigBackupPath);
            File.Delete(ConfigPath);
            Check("with neither file there is a fresh one, as on a first run", Load() is { Pinned.Count: 0, FirstRunDone: false });
        }
        catch (Exception ex)
        {
            lines.Add($"FAIL {ex.GetType().Name}: {ex.Message}");
            failed++;
        }
        lines.Add(failed == 0 ? "selftest: every step as it must be" : $"selftest: {failed} step(s) not as they must be");
        try { File.WriteAllLines(Path.Combine(directory, "selftest.txt"), lines); } catch { /* a development aid */ }
        return failed == 0 ? 0 : 1;
    }
}
