using System.Runtime.InteropServices;
using DayouDock.Native;

namespace DayouDock.Items;

/// <summary>
/// One entry of the Start menu's app list. <paramref name="Target"/> is its name in the shell's Apps folder
/// ("shell:AppsFolder\…"), which is what launches it; names, icons and window identity come out of
/// <see cref="ItemResolver.Resolve"/> like for any other pinned item.
/// </summary>
internal sealed record InstalledApp(string Name, string Target);

/// <summary>
/// Lists installed apps the way the Start menu does: desktop programs, Store apps and company-published "virtual"
/// applications, straight from the shell's Apps folder.
/// </summary>
internal static class InstalledApps
{
    private const uint SIGDN_PARENTRELATIVEPARSING = 0x80018001;

    /// <summary>Alphabetically ordered. Empty when the shell refuses, which is logged and never fatal.</summary>
    public static List<InstalledApp> Enumerate()
    {
        var apps = new List<InstalledApp>(256);
        IShellFolder? folder = null;
        IEnumIDList? enumerator = null;
        nint folderPidl = 0;
        try
        {
            (folder, folderPidl) = Win32.OpenShellFolder("shell:AppsFolder");
            const uint SHCONTF_FOLDERS = 0x20, SHCONTF_NONFOLDERS = 0x40;
            int hr = folder.EnumObjects(0, SHCONTF_FOLDERS | SHCONTF_NONFOLDERS, out enumerator);
            if (hr < 0 || enumerator is null)
            {
                Log.Warn($"apps folder cannot be enumerated (hr=0x{hr:X8})");
                return apps;
            }
            while ((hr = enumerator.Next(1, out nint pidl, out uint fetched)) == 0 && fetched == 1)
            {
                try
                {
                    // The enumerator hands out ID lists relative to the Apps folder; names need the absolute form.
                    nint absolute = Win32.Combine(folderPidl, pidl);
                    try
                    {
                        string name = Win32.NameFromIDList(absolute, Win32.SIGDN_NORMALDISPLAY) ?? "";
                        string appId = Win32.NameFromIDList(absolute, SIGDN_PARENTRELATIVEPARSING) ?? "";
                        if (name.Length > 0 && appId.Length > 0) apps.Add(new InstalledApp(name, @"shell:AppsFolder\" + appId));
                    }
                    finally { if (absolute != 0) Win32.CoTaskMemFree(absolute); }
                }
                finally { Win32.CoTaskMemFree(pidl); }
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"apps folder enumeration failed: {ex.Message}");
        }
        finally
        {
            if (enumerator is not null) Marshal.ReleaseComObject(enumerator);
            if (folder is not null) Marshal.ReleaseComObject(folder);
            if (folderPidl != 0) Win32.CoTaskMemFree(folderPidl);
        }
        apps.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        return apps;
    }
}
