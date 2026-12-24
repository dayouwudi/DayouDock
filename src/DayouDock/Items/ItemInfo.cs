using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text;
using DayouDock.Dock;
using DayouDock.Native;
using Microsoft.Win32;

namespace DayouDock.Items;

/// <summary>Everything the dock needs to know about one launchable thing.</summary>
public sealed class ItemInfo
{
    /// <summary>What ShellExecuteEx receives as the file to open.</summary>
    public required string Target { get; init; }
    public string Arguments { get; init; } = "";
    public string WorkingDirectory { get; init; } = "";
    /// <summary>Label shown under the cursor.</summary>
    public required string Name { get; init; }
    /// <summary>Identity used to match running windows (case-insensitive).</summary>
    public required string Key { get; init; }
    /// <summary>Parsing name the icon is fetched from (shortcuts carry better icons than their targets).</summary>
    public string IconSource { get; init; } = "";
    /// <summary>
    /// A window that already shows this thing, for a running app that is not pinned: its icon is asked from the
    /// window first (<see cref="Platform.IconLoader.FromWindow"/>). Zero for everything else.
    /// </summary>
    public nint Window { get; init; }
    public bool IsFolder { get; init; }

    /// <summary>The same thing, known by one of its open windows (the icon is then asked from the window).</summary>
    public ItemInfo Showing(nint window) => new()
    {
        Target = Target, Arguments = Arguments, WorkingDirectory = WorkingDirectory,
        Name = Name, Key = Key, IconSource = IconSource, Window = window, IsFolder = IsFolder,
    };
}

/// <summary>What the system picker is opened for.</summary>
public enum PickFor { Item, Folder, Picture }

/// <summary>Turns a pinned target string into launchable, matchable, drawable information.</summary>
internal static class ItemResolver
{
    private const uint FOS_PICKFOLDERS = 0x20, FOS_FORCEFILESYSTEM = 0x40, FOS_PATHMUSTEXIST = 0x800, FOS_FILEMUSTEXIST = 0x1000, FOS_NOCHANGEDIR = 0x8, FOS_ALLOWMULTISELECT = 0x200;

    public static ItemInfo? Resolve(string target, string? nameOverride)
    {
        try
        {
            string t = target.Trim().Trim('"');
            if (t.Length == 0) return null;

            if (t.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || t.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                return ResolveUrl(t, nameOverride);

            // The dock's own sheets: no file behind them, the dock draws their icons and opens the sheet on a click.
            if (DockSheets.IsSheet(t)) return new ItemInfo { Target = t, Name = nameOverride ?? DockSheets.Name(t), Key = t };

            bool isShell = t.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) || t.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase)
                        || t.StartsWith("ms-", StringComparison.OrdinalIgnoreCase);
            string ext = Path.GetExtension(t).ToLowerInvariant();

            if (ext == ".lnk" && File.Exists(t)) return ResolveShortcut(t, nameOverride);
            if (!isShell && Directory.Exists(t)) return ResolveFolder(t, nameOverride);
            if (!isShell && File.Exists(t)) return ResolveFile(t, nameOverride);
            if (isShell) return ResolveShellItem(t, nameOverride);

            Log.Warn($"pinned target not found, skipping: {t}");
            return null;
        }
        catch (Exception ex)
        {
            Log.Warn($"could not resolve '{target}': {ex.Message}");
            return null;
        }
    }

    private static ItemInfo ResolveFile(string path, string? nameOverride)
    {
        // Explorer is special: every folder window belongs to it, whichever folder is open.
        if (string.Equals(Path.GetFileName(path), "explorer.exe", StringComparison.OrdinalIgnoreCase))
            return new ItemInfo
            {
                Target = path,
                Name = nameOverride ?? "文件资源管理器",
                Key = "explorer",
                IconSource = path,
                IsFolder = true,
            };
        string name = nameOverride ?? DescriptionOf(path) ?? Path.GetFileNameWithoutExtension(path);
        return new ItemInfo
        {
            Target = path,
            Name = name,
            Key = path,
            IconSource = path,
        };
    }

    private static ItemInfo ResolveFolder(string path, string? nameOverride)
    {
        // Every Explorer window maps to the Explorer item, whichever folder it shows.
        bool isExplorer = string.Equals(Path.GetFileName(path), "explorer.exe", StringComparison.OrdinalIgnoreCase);
        return new ItemInfo
        {
            Target = path,
            Name = nameOverride ?? (isExplorer ? "文件资源管理器" : new DirectoryInfo(path).Name),
            Key = isExplorer ? "explorer" : path,
            IconSource = path,
            IsFolder = true,
        };
    }

    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "COM class activation: the runtime calls CoCreateInstance, no constructor metadata is involved.")]
    private static ItemInfo ResolveShortcut(string path, string? nameOverride)
    {
        string linkName = Path.GetFileNameWithoutExtension(path);
        // The shell's own shortcut object reads the file. (A shell item created from the path does not hand out the
        // link interface, so that shorter route fails with "no such interface".)
        var file = (IPersistFile)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"))!)!;
        file.Load(path, 0 /* STGM_READ */);
        var link = (IShellLinkW)file;
        var pathBuf = new StringBuilder(1024);
        link.GetPath(pathBuf, pathBuf.Capacity, 0, 0);
        var argsBuf = new StringBuilder(1024);
        link.GetArguments(argsBuf, argsBuf.Capacity);
        var dirBuf = new StringBuilder(1024);
        link.GetWorkingDirectory(dirBuf, dirBuf.Capacity);
        string exe = pathBuf.ToString();

        if (exe.Length > 0 && File.Exists(exe))
        {
            return new ItemInfo
            {
                Target = exe,
                Arguments = argsBuf.ToString(),
                WorkingDirectory = dirBuf.Length > 0 ? dirBuf.ToString() : Path.GetDirectoryName(exe) ?? "",
                Name = nameOverride ?? linkName,
                Key = exe,
                IconSource = path,
            };
        }
        if (exe.Length > 0 && Directory.Exists(exe))
        {
            bool isExplorer = string.Equals(Path.GetFileName(exe), "explorer.exe", StringComparison.OrdinalIgnoreCase);
            return new ItemInfo
            {
                Target = exe,
                Arguments = argsBuf.ToString(),
                Name = nameOverride ?? linkName,
                Key = isExplorer ? "explorer" : exe,
                IconSource = path,
                IsFolder = true,
            };
        }

        // Shortcut to a store app or another shell item: launch the shortcut itself, match by its AUMID.
        link.GetIDList(out nint pidl);
        string? parsing;
        try { parsing = Win32.NameFromIDList(pidl); }
        finally { if (pidl != 0) Win32.CoTaskMemFree(pidl); }
        return new ItemInfo
        {
            Target = path,
            Name = nameOverride ?? (ShellDisplayName(path) ?? linkName),
            Key = KeyFromParsingName(parsing) ?? ("lnk:" + path),
            IconSource = path,
        };
    }

    private static ItemInfo ResolveShellItem(string parsingName, string? nameOverride)
    {
        string name = nameOverride ?? ShellDisplayName(parsingName) ?? parsingName;
        string key = parsingName.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase)
            ? "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel"
            : KeyFromParsingName(parsingName) ?? parsingName;
        // An entry of the Apps folder that is a shortcut to a program stands in for that program, and the dock knows
        // the program's windows by its path: so that path is the identity to match on when there is one.
        string? program = KeyFromParsingName(parsingName) is not null ? TargetProgram(parsingName) : null;
        // Every Explorer folder window belongs to the one "explorer" item, whichever entry it was pinned from.
        if (program is not null && string.Equals(Path.GetFileName(program), "explorer.exe", StringComparison.OrdinalIgnoreCase))
            return new ItemInfo { Target = parsingName, Name = name, Key = "explorer", IconSource = parsingName, IsFolder = true };
        return new ItemInfo { Target = parsingName, Name = name, Key = program ?? key, IconSource = parsingName };
    }

    private static readonly PROPERTYKEY s_targetPath = new("B9B4B3FC-2B51-4A42-B5D8-324146AFCF25", 2);   // System.Link.TargetParsingPath

    /// <summary>The program an Apps folder entry is a shortcut to, or null when it is not one (Store and virtual apps).</summary>
    private static string? TargetProgram(string parsingName)
    {
        try
        {
            var item = Win32.ShellItemFromParsingName<IShellItem2>(parsingName);
            try
            {
                PROPERTYKEY targetPath = s_targetPath;
                // Read the pointer by hand: on failure the shell leaves it unset, which would break string marshaling.
                if (item.GetString(ref targetPath, out nint text) != 0 || text == 0) return null;
                try { return Marshal.PtrToStringUni(text) is { Length: > 0 } program && File.Exists(program) ? program : null; }
                finally { Win32.CoTaskMemFree(text); }
            }
            finally { Marshal.ReleaseComObject(item); }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException) { return null; }
    }

    private static ItemInfo ResolveUrl(string url, string? nameOverride)
    {
        string name = nameOverride ?? new Uri(url).Host;
        string? browser = DefaultBrowserPath();
        return new ItemInfo
        {
            Target = url,
            Name = name,
            Key = "url:" + name,
            IconSource = browser ?? url,
        };
    }

    /// <summary>"shell:AppsFolder\Package!App" → the AUMID, which is what app windows report.</summary>
    private static string? KeyFromParsingName(string? parsingName)
    {
        if (parsingName is null) return null;
        const string prefix = @"shell:AppsFolder\";
        int i = parsingName.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
        return i >= 0 ? parsingName[(i + prefix.Length)..] : null;
    }

    private static string? ShellDisplayName(string parsingName)
    {
        try
        {
            var item = Win32.ShellItemFromParsingName<IShellItem>(parsingName);
            // Released here rather than left to the finalizer: the app sheet reads hundreds of these from a thread
            // of its own, and objects made there should not wait for a thread that never runs a message loop.
            try { return item.GetDisplayName(Win32.SIGDN_NORMALDISPLAY, out string name) == 0 ? name : null; }
            finally { Marshal.ReleaseComObject(item); }
        }
        catch { return null; }
    }

    /// <summary>File description from the version resource ("Microsoft Edge", "记事本", …).</summary>
    private static string? DescriptionOf(string path)
    {
        try
        {
            string? description = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim();
            return string.IsNullOrEmpty(description) ? null : description;
        }
        catch { return null; }
    }

    private static string? DefaultBrowserPath()
    {
        try
        {
            using var choice = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\http\UserChoice");
            if (choice?.GetValue("ProgId") is not string progId) return null;
            using var command = Registry.ClassesRoot.OpenSubKey($@"{progId}\shell\open\command");
            if (command?.GetValue(null) is not string cmd) return null;
            string trimmed = cmd.Trim().Trim('"');
            int quote = trimmed.IndexOf('"');
            string candidate = quote > 0 ? trimmed[..quote] : trimmed.Split(' ')[0];
            return File.Exists(candidate) ? candidate : null;
        }
        catch { return null; }
    }

    /// <summary>System picker for something to pin, or for a picture. Returns an absolute path, or null when cancelled.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "COM class activation: the runtime calls CoCreateInstance, no constructor metadata is involved.")]
    public static string? PickItem(nint parentWindow, PickFor what)
    {
        var dialog = (IFileOpenDialog)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7"))!)!;
        try
        {
            bool folders = what == PickFor.Folder;
            dialog.GetOptions(out uint options);
            dialog.SetOptions(options | FOS_NOCHANGEDIR | FOS_FORCEFILESYSTEM | FOS_PATHMUSTEXIST | (folders ? FOS_PICKFOLDERS : FOS_FILEMUSTEXIST));
            dialog.SetTitle(what switch
            {
                PickFor.Folder => "选择要放到程序坞的文件夹",
                PickFor.Picture => "选择一张图片作为桌面壁纸",
                _ => "选择要放到程序坞的应用、快捷方式或文件",
            });
            if (!folders)
            {
                (string Name, string Spec)[] filters = what == PickFor.Picture
                    ? [("图片", "*.jpg;*.jpeg;*.png;*.bmp"), ("所有文件", "*.*")]
                    : [("应用与快捷方式", "*.exe;*.lnk;*.bat;*.cmd;*.url"), ("所有文件", "*.*")];
                nint array = BuildFilters(filters);
                try { dialog.SetFileTypes((uint)filters.Length, array); }
                finally { FreeFilters(array, filters.Length); }
            }
            if (dialog.Show(parentWindow) != 0) return null;
            dialog.GetResult(out IShellItem item);
            return item.GetDisplayName(Win32.SIGDN_FILESYSPATH, out string path) == 0 ? path : null;
        }
        catch (Exception ex)
        {
            Log.Warn($"file dialog failed: {ex.Message}");
            return null;
        }
        finally { Marshal.ReleaseComObject(dialog); }
    }

    /// <summary>
    /// System picker for one or more folders (the tabs of the files sheet). Returns absolute paths, or null when
    /// cancelled. The COM apartment must be the one of a window's thread: call it from the thread that owns the sheet.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "COM class activation: the runtime calls CoCreateInstance, no constructor metadata is involved.")]
    public static List<string>? PickFolders(nint parentWindow, string title)
    {
        var dialog = (IFileOpenDialog)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7"))!)!;
        try
        {
            dialog.GetOptions(out uint options);
            dialog.SetOptions(options | FOS_NOCHANGEDIR | FOS_FORCEFILESYSTEM | FOS_PATHMUSTEXIST | FOS_PICKFOLDERS | FOS_ALLOWMULTISELECT);
            dialog.SetTitle(title);
            if (dialog.Show(parentWindow) != 0) return null;
            dialog.GetResults(out nint raw);
            if (raw == 0) return null;
            var array = (IShellItemArray)Marshal.GetObjectForIUnknown(raw);
            var paths = new List<string>();
            try
            {
                array.GetCount(out uint count);
                for (uint i = 0; i < count; i++)
                {
                    array.GetItemAt(i, out IShellItem item);
                    try
                    {
                        if (item.GetDisplayName(Win32.SIGDN_FILESYSPATH, out string path) == 0 && path.Length > 0) paths.Add(path);
                    }
                    finally { Marshal.ReleaseComObject(item); }
                }
            }
            finally { Marshal.ReleaseComObject(array); }
            return paths.Count > 0 ? paths : null;
        }
        catch (Exception ex)
        {
            Log.Warn($"folder dialog failed: {ex.Message}");
            return null;
        }
        finally { Marshal.ReleaseComObject(dialog); }
    }

    /// <summary>COMDLG_FILTERSPEC array in unmanaged memory; the dialog copies it during SetFileTypes.</summary>
    private static nint BuildFilters((string Name, string Spec)[] filters)
    {
        nint array = Marshal.AllocHGlobal(filters.Length * 2 * IntPtr.Size);
        for (int i = 0; i < filters.Length; i++)
        {
            Marshal.WriteIntPtr(array, i * 2 * IntPtr.Size, Marshal.StringToHGlobalUni(filters[i].Name));
            Marshal.WriteIntPtr(array, (i * 2 + 1) * IntPtr.Size, Marshal.StringToHGlobalUni(filters[i].Spec));
        }
        return array;
    }

    private static void FreeFilters(nint array, int count)
    {
        for (int i = 0; i < count * 2; i++) Marshal.FreeHGlobal(Marshal.ReadIntPtr(array, i * IntPtr.Size));
        Marshal.FreeHGlobal(array);
    }
}
