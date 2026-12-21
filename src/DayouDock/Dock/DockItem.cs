using DayouDock.Config;
using DayouDock.Items;

namespace DayouDock.Dock;

/// <summary>One icon in the dock: what it launches, whether it is running, and its animation state.</summary>
internal sealed class DockItem
{
    public required ItemInfo Info { get; init; }

    /// <summary>Backing config entry; null for running apps that are not pinned.</summary>
    public PinnedItem? Pinned { get; set; }

    /// <summary>Creation order, keeps running apps in a stable sequence.</summary>
    public int Order { get; init; }

    public string Key => Info.Key;
    public SpriteCache Sprites { get; } = new();
    public List<AppWindow> Windows { get; } = new();
    public bool HasWindows => Windows.Count > 0;

    /// <summary>Launched but no window has shown up yet (gets the repeated "failed" bounce).</summary>
    public bool LaunchPending { get; set; }

    /// <summary>
    /// The process the dock itself started for this item last time (0: none or too long ago to matter) and when:
    /// a launcher's windows are recognised by descending from it while it is fresh (<see cref="DockApp.PinnedFor"/>).
    /// </summary>
    public uint LaunchedProcessId { get; set; }
    public double LaunchedAt { get; set; }

    /// <summary>True once the real shell icon has been rendered into <see cref="Sprites"/> (false: lettered placeholder).</summary>
    public bool HasRealIcon { get; set; }

    // Animation state. Centers are along the main axis, in window pixels.
    public float RestCenter { get; set; }
    public float Center { get; set; } = float.NaN;
    public float CenterTarget { get; set; }
    public float Scale { get; set; } = 1f;
    public float ScaleTarget { get; set; } = 1f;

    /// <summary>Clock time the bounce started, in seconds; negative when not bouncing.</summary>
    public double BounceStart { get; set; } = -1;
    public int BounceCount { get; set; }

    public float BounceOffset(double now, double secondsPerBounce, float amplitudePx)
    {
        if (BounceStart < 0) return 0;
        double t = (now - BounceStart) / secondsPerBounce;
        if (t < 0 || t >= BounceCount) return 0;
        double phase = t - Math.Floor(t);
        return (float)(Math.Sin(Math.PI * phase) * amplitudePx);
    }

    public void Dispose() => Sprites.Dispose();
}
