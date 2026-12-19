using System.Drawing;
using System.Drawing.Imaging;
using System.Security.Cryptography;
using System.Text;
using DayouDock.Config;

namespace DayouDock.Platform;

/// <summary>
/// Icons of installed apps, kept as small pictures in the app's data folder. Drawing an icon means asking the shell,
/// which takes a few dozen milliseconds per app: fine once, but not on every opening of the app sheet. Reading a
/// stored picture back takes about a millisecond. Each file is named after the app and the icon size, and is dropped
/// after a month so that an app's new icon gets in after an update.
/// </summary>
internal static class IconCache
{
    private static readonly string Folder = Path.Combine(AppConfig.DataDirectory, "icons");
    private static readonly TimeSpan Lifetime = TimeSpan.FromDays(30);
    private static bool _swept;   // stale files are dropped once per run, the first time something is stored

    private static string PathOf(string target, int size) =>
        Path.Combine(Folder, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(target)))[..24] + $"-{size}.png");

    /// <summary>The stored icon of <paramref name="target"/> at <paramref name="size"/> pixels, or null when there is none.</summary>
    public static Bitmap? Load(string target, int size)
    {
        try
        {
            string path = PathOf(target, size);
            // A file that is not there reports the year 1601, so one check covers "missing" and "too old".
            if (File.GetLastWriteTimeUtc(path) < DateTime.UtcNow - Lifetime) return null;
            using var stored = new Bitmap(path);
            if (stored.Width != size || stored.Height != size) return null;
            return (Bitmap)stored.Clone(new Rectangle(0, 0, size, size), PixelFormat.Format32bppPArgb);
        }
        catch { return null; }   // a damaged or half-written file only costs asking the shell again
    }

    /// <summary>Keeps <paramref name="icon"/>, as drawn for <paramref name="size"/>, for the next openings.</summary>
    public static void Store(string target, int size, Bitmap icon)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            string path = PathOf(target, size);
            icon.Save(path + ".tmp", ImageFormat.Png);
            File.Move(path + ".tmp", path, overwrite: true);
            if (_swept) return;
            _swept = true;
            foreach (string file in Directory.EnumerateFiles(Folder, "*.png"))
                if (File.GetLastWriteTimeUtc(file) < DateTime.UtcNow - Lifetime) File.Delete(file);
        }
        catch (Exception ex) { Log.Warn($"could not keep the icon of '{target}': {ex.Message}"); }
    }
}
