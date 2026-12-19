using System.Diagnostics;

namespace DayouDock;

/// <summary>
/// Minimal file logger. Nothing is written until <see cref="Init"/> is called, and the hot paths
/// never log, so an idle process performs no I/O at all.
/// </summary>
internal static class Log
{
    private static string? _path;
    private static DateTime? _start;
    private static readonly object _gate = new();

    /// <summary>Milliseconds since the process was launched; used for the startup lines in the log.</summary>
    public static double MsSinceStart()
    {
        _start ??= Process.GetCurrentProcess().StartTime;
        return (DateTime.Now - _start.Value).TotalMilliseconds;
    }

    public static void Init(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (File.Exists(path) && new FileInfo(path).Length > 512 * 1024)
                File.Delete(path);
        }
        catch { /* logging must never break the app */ }
        _path = path;
    }

    public static void Info(string message) => Write("INFO ", message);

    public static void Warn(string message) => Write("WARN ", message);

    public static void Error(string message) => Write("ERROR", message);

    public static void Error(Exception ex) => Write("ERROR", ex.ToString());

    private static void Write(string level, string message)
    {
        var path = _path;
        if (path is null) return;
        try
        {
            lock (_gate)
            {
                File.AppendAllText(path, $"{DateTime.Now:HH:mm:ss.fff} [{level}] {message}{Environment.NewLine}");
            }
        }
        catch { /* logging must never break the app */ }
    }
}
