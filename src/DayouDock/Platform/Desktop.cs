using Microsoft.Win32;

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
