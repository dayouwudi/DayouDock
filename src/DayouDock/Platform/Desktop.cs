using System.Diagnostics.CodeAnalysis;
using System.Text;
using Microsoft.Win32;
using DayouDock.Native;

namespace DayouDock.Platform;

/// <summary>Starts DayouDock with Windows through the per-user Run key. No admin rights involved.</summary>
internal static class AutoStart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "DayouDock";

    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(ValueName) is string command && command.Length > 0;
    }

    public static void Set(bool enable)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enable)
        {
            string? exe = Environment.ProcessPath;
            if (exe is not null) key.SetValue(ValueName, $"\"{exe}\"");
        }
        else
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }
}

/// <summary>
/// Puts a "DayouDock" shortcut where the dock can be started by hand once it has been ended: the user's Start menu,
/// and the desktop (2026-12-23: the dock had gone away over lunch and there was nothing on the desktop to click).
/// The desktop one is under our own desktop layer while the dock runs, so it shows exactly when it is needed.
/// </summary>
internal static class Shortcuts
{
    private static readonly Guid ShellLinkClass = new("00021401-0000-0000-C000-000000000046");

    /// <summary>Points both shortcuts at this program. Files in the user's own folders, no admin rights; made again only when missing or leading to another copy. Never throws.</summary>
    public static void EnsureShortcuts()
    {
        Ensure(Environment.SpecialFolder.Programs, "start menu");
        Ensure(Environment.SpecialFolder.DesktopDirectory, "desktop");
    }

    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "COM class activation: the runtime calls CoCreateInstance, no constructor metadata is involved.")]
    private static void Ensure(Environment.SpecialFolder folder, string where)
    {
        try
        {
            string? exe = Environment.ProcessPath;
            if (exe is null || !File.Exists(exe)) return;
            string link = Path.Combine(Environment.GetFolderPath(folder), "DayouDock.lnk");
            var file = (IPersistFile)Activator.CreateInstance(Type.GetTypeFromCLSID(ShellLinkClass)!)!;
            try
            {
                var shellLink = (IShellLinkW)file;
                if (File.Exists(link))
                {
                    file.Load(link, 0 /* STGM_READ */);
                    var target = new StringBuilder(1024);
                    shellLink.GetPath(target, target.Capacity, 0, 0);
                    if (string.Equals(target.ToString(), exe, StringComparison.OrdinalIgnoreCase)) return;
                }
                // The icon is left to the program itself: the shortcut shows whatever DayouDock.exe carries.
                shellLink.SetPath(exe);
                shellLink.SetDescription("DayouDock");
                file.Save(link, true);
                Log.Info($"{where}: the DayouDock shortcut now points at {exe}");
            }
            finally { System.Runtime.InteropServices.Marshal.ReleaseComObject(file); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or InvalidCastException)
        {
            Log.Warn($"{where}: the shortcut could not be made: {ex.Message}");
        }
    }
}

/// <summary>Reads the parts of the system appearance the dock follows.</summary>
internal static class Theme
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    /// <summary>Apps use the light theme (the Windows default when the value is missing).</summary>
    public static bool AppsUseLightTheme()
    {
        using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
        return key?.GetValue("AppsUseLightTheme") is int value ? value != 0 : true;
    }
}

/// <summary>First-run defaults: well-known apps that exist on this machine.</summary>
internal static class DefaultItems
{
    public static List<Config.PinnedItem> Detect()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string programFiles86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string system = Environment.SystemDirectory;

        (string Target, string? Name)[] candidates =
        [
            (Path.Combine(programFiles86, @"Microsoft\Edge\Application\msedge.exe"), null),
            (Path.Combine(windows, "explorer.exe"), "文件资源管理器"),
            (Path.Combine(programFiles, @"Google\Chrome\Application\chrome.exe"), null),
            (Path.Combine(programFiles86, @"Google\Chrome\Application\chrome.exe"), null),
            (FirstExisting(
                Path.Combine(programFiles, @"Tencent\WeChat\WeChat.exe"),
                Path.Combine(programFiles, @"Tencent\Weixin\Weixin.exe"),
                Path.Combine(programFiles86, @"Tencent\WeChat\WeChat.exe"),
                Path.Combine(local, @"Programs\Tencent\WeChat\WeChat.exe")), null),
            (Path.Combine(local, @"Programs\Microsoft VS Code\Code.exe"), null),
            (Path.Combine(local, @"Programs\Obsidian\Obsidian.exe"), null),
            (Path.Combine(system, "notepad.exe"), null),
            ("ms-settings:", "设置"),
            (@"shell:AppsFolder\Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", "计算器"),
            ("shell:RecycleBinFolder", "回收站"),
        ];

        var result = new List<Config.PinnedItem>();
        foreach (var (target, name) in candidates)
        {
            if (result.Count >= 10) break;
            if (string.IsNullOrEmpty(target)) continue;
            bool isShell = target.StartsWith("shell:", StringComparison.Ordinal) || target.StartsWith("ms-", StringComparison.Ordinal);
            if (!isShell && !File.Exists(target)) continue;
            if (result.Any(p => string.Equals(p.Target, target, StringComparison.OrdinalIgnoreCase))) continue;
            result.Add(new Config.PinnedItem { Target = target, Name = name });
        }
        return result;
    }

    private static string? FirstExisting(params string[] paths) => paths.FirstOrDefault(File.Exists);
}
