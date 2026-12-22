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
    private static int _writes;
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
            // The previous run's log is kept as log.previous.txt, whatever its size: what went wrong before a
            // restart is usually looked for afterwards (2026-12-22: a dock that got stuck on its way out was
            // restarted before its log was read, and the restart deleted it). Only one previous log is kept.
            if (File.Exists(path)) Rotate(path);
        }
        catch { /* logging must never break the app */ }
        _path = path;
    }

    public static void Info(string message) => Write("INFO ", message);

    public static void Warn(string message) => Write("WARN ", message);

    public static void Error(string message) => Write("ERROR", message);

    public static void Error(Exception ex) => Write("ERROR", ex.ToString());

    private static string Previous(string path) =>
        Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + ".previous" + Path.GetExtension(path));

    /// <summary>The current log becomes the previous one; the one that was previous is gone.</summary>
    private static void Rotate(string path)
    {
        string previous = Previous(path);
        if (File.Exists(previous)) File.Delete(previous);
        File.Move(path, previous);
    }

    private static void Write(string level, string message)
    {
        var path = _path;
        if (path is null) return;
        try
        {
            lock (_gate)
            {
                File.AppendAllText(path, $"{DateTime.Now:HH:mm:ss.fff} [{level}] {message}{Environment.NewLine}");
                // A run of many days must not grow the log without bound: every so often its size is looked at,
                // and at 32 MB it becomes the previous log and a new one starts.
                if ((++_writes & 4095) == 0 && new FileInfo(path).Length > 32 * 1024 * 1024) Rotate(path);
            }
        }
        catch { /* logging must never break the app */ }
    }
}
