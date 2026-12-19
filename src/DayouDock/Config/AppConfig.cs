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

public sealed class TopBarSettings
{
    /// <summary>The bar along the top edge of the screen: time, date, battery, network.</summary>
    public bool Enabled { get; set; } = true;
}

public sealed class PinnedItem
{
    /// <summary>Path, shortcut, URL, or shell parsing name (shell:…, ms-settings:…) to launch.</summary>
    public string Target { get; set; } = "";

    /// <summary>Label override; null means "derive it from the target".</summary>
    public string? Name { get; set; }

    /// <summary>On the dock, or in the "more apps" sheet. Files written before this existed have no such line: the dock.</summary>
    public AppGroup Group { get; set; } = AppGroup.Dock;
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
    public TopBarSettings TopBar { get; set; } = new();
    /// <summary>The Windows taskbar hides until the pointer touches the bottom edge of the screen (our top bar takes its place).</summary>
    public bool HideTaskbar { get; set; } = true;

    public static string DataDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DayouDock");
    public static string ConfigPath => Path.Combine(DataDirectory, "config.json");
    public static string LogPath => Path.Combine(DataDirectory, "log.txt");

    /// <summary>Source-generated (de)serialization: no reflection, so trimming the executable stays safe.</summary>
    [JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
    [JsonSerializable(typeof(AppConfig))]
    internal sealed partial class AppJsonContext : JsonSerializerContext;

    /// <summary>Loads the config, or returns a fresh one when it is missing or unreadable (never throws).</summary>
    public static AppConfig Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                var config = JsonSerializer.Deserialize(File.ReadAllText(ConfigPath), AppJsonContext.Default.AppConfig);
                if (config is not null) return config;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            Log.Error($"config could not be read, using defaults: {ex.Message}");
        }
        return new AppConfig();
    }

    /// <summary>Writes atomically (temp file + replace) so a crash can never leave a half-written config.</summary>
    public void Save()
    {
        try
        {
            Directory.CreateDirectory(DataDirectory);
            string tmp = ConfigPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, AppJsonContext.Default.AppConfig));
            File.Move(tmp, ConfigPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error($"config could not be saved: {ex.Message}");
        }
    }
}
