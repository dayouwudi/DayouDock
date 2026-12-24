using System.Diagnostics;
using System.Globalization;

namespace DayouDock.Items;

/// <summary>What a file is, by its extension: for the little picture beside it and the word in the list.</summary>
public enum FileKind : byte { Folder, Document, Picture, Video, Audio, Archive, Code, Program, Other }

/// <summary>
/// One thing the scan found, a file or a folder. Tens of thousands of these are kept while the sheet is open, so it
/// holds only what the list shows and the search looks at: the full path (the name is its tail), the size, the time
/// of the last change and the kind. Nothing here opens the file, so files that Windows keeps online only (OneDrive)
/// are listed without being downloaded.
/// </summary>
public sealed record FileEntry(string Path, long Size, long ModifiedTicks, FileKind Kind)
{
    public bool IsFolder => Kind == FileKind.Folder;

    /// <summary>Everything after the last backslash. Cut out on demand: the list asks for a few dozen per frame, the search never.</summary>
    public string Name
    {
        get
        {
            int cut = Path.LastIndexOf('\\');
            return cut < 0 ? Path : Path[(cut + 1)..];
        }
    }

    public DateTime Modified => new DateTime(ModifiedTicks, DateTimeKind.Utc).ToLocalTime();

    public string ModifiedText => Modified.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    public string SizeText => IsFolder ? "" : NiceSize.Size(Size);
}

/// <summary>How a size is written in the list: bytes up to a kilobyte, then one decimal and the unit.</summary>
internal static class NiceSize
{
    public static string Size(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024L * 1024) return $"{bytes / 1024.0:0.#} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024):0.#} MB";
        return $"{bytes / (1024.0 * 1024 * 1024):0.#} GB";
    }
}

/// <summary>The extension tables. One lookup per entry; no file is opened to learn its kind.</summary>
internal static class FileKinds
{
    private static readonly Dictionary<string, FileKind> ByExtension = Build();

    private static Dictionary<string, FileKind> Build()
    {
        var table = new Dictionary<string, FileKind>(StringComparer.OrdinalIgnoreCase);
        void Add(FileKind kind, string extensions)
        {
            foreach (string extension in extensions.Split(' ', StringSplitOptions.RemoveEmptyEntries)) table[extension] = kind;
        }
        Add(FileKind.Document, "pdf doc docx dot dotx docm xls xlsx xlsm xlsb xlt xltx ppt pptx pptm pps ppsx pot potx pub vsd vsdx vss vst xmind md txt rtf odt ods odp csv one onetoc2 pages numbers key tex epub mobi djvu");
        Add(FileKind.Picture, "jpg jpeg jpe jfif png gif bmp webp svg ico heic heif tif tiff dng cr2 cr3 nef arw rw2 orf sr2 psd psb ai eps epsr indt indb");
        Add(FileKind.Video, "mp4 mkv avi mov wmv flv webm m4v mpg mpeg mpe 3gp 3g2 ts mts m2t m2ts vob ogv rmvb");
        Add(FileKind.Audio, "mp3 wav flac aac m4a ogg oga wma ape opus mid midi mka");
        Add(FileKind.Archive, "zip rar 7z tar gz gzip bz2 xz tgz tbz txz iso cab jar war whl dmg");
        Add(FileKind.Code, "cs csx vb fs fsx fsy py pyw ipynb js jsx mjs cjs ts tsx vue java kt kts c h cpp hpp cc cxx hxx hh m mm swift go rs rb php pl lua r scala sql sh bash ps1 psd1 psm1 html htm css scss less sass json yaml yml xml config csproj sln fsproj vbproj resx props targets cmake gradle pro bat cmd registry");
        Add(FileKind.Program, "exe msi msix appx appinstaller appref-ms com lnk vbs vbe scr msc cpl");
        return table;
    }

    public static FileKind Of(string path, bool isFolder)
    {
        if (isFolder) return FileKind.Folder;
        string name = Path.GetFileName(path);
        int dot = name.LastIndexOf('.');
        if (dot <= 0 || dot == name.Length - 1) return FileKind.Other;
        return ByExtension.TryGetValue(name[(dot + 1)..], out FileKind kind) ? kind : FileKind.Other;
    }

    public static string Label(FileKind kind) => kind switch
    {
        FileKind.Folder => "文件夹",
        FileKind.Document => "文档",
        FileKind.Picture => "图片",
        FileKind.Video => "视频",
        FileKind.Audio => "音频",
        FileKind.Archive => "压缩包",
        FileKind.Code => "代码",
        FileKind.Program => "程序",
        _ => "其他",
    };
}

/// <summary>What the scan has to say once it has been through every folder: handed to the sheet in one message.</summary>
public sealed record ScanResult(int Total, bool Capped, int SkippedFolders, long Milliseconds);

/// <summary>
/// Walks folders on a worker thread and hands what it finds back in batches. It never touches anything the sheet
/// owns: the batches and the final count go to the sheet in messages (see FileSheet). Hidden and system files are
/// left out, so are junctions and symbolic links (they would walk the same folders twice), and the few folders
/// nobody looks for things in (the recycle bin, node_modules, .git). Nothing is opened; the list comes from the
/// directory entries alone.
/// </summary>
internal static class FileScanner
{
    /// <summary>No folder set is listed beyond this many entries: the sheet would hold them all in memory while it is open.</summary>
    public const int MaxEntries = 30000;

    private const FileAttributes Unwanted = FileAttributes.Hidden | FileAttributes.System;
    private static readonly HashSet<string> SkippedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "$RECYCLE.BIN", "System Volume Information", "node_modules", ".git",
    };

    private static readonly EnumerationOptions Listing = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = true,
        AttributesToSkip = Unwanted,
        ReturnSpecialDirectories = false,
    };

    public static void Scan(IReadOnlyList<string> roots, int maxEntries, Action<FileEntry[]> batch, Action<ScanResult> done)
    {
        var clock = Stopwatch.StartNew();
        var found = new List<FileEntry>(Math.Min(maxEntries, 4096));
        int skipped = 0;
        bool capped = false;
        var pending = new Stack<string>();
        var next = new List<FileEntry>(512);

        bool Take(FileSystemInfo info, string path, bool folder)
        {
            if (folder && (info.Attributes & FileAttributes.ReparsePoint) != 0) { skipped++; return false; }
            next.Add(new FileEntry(path, folder ? 0 : ((FileInfo)info).Length, info.LastWriteTimeUtc.Ticks, FileKinds.Of(path, folder)));
            if (found.Count + next.Count >= maxEntries) { capped = true; return false; }
            return true;
        }

        foreach (string root in roots)
        {
            if (capped) break;
            pending.Clear();
            if (Directory.Exists(root)) pending.Push(root);
            else skipped++;
            while (pending.Count > 0 && !capped)
            {
                string dir = pending.Pop();
                IEnumerable<FileSystemInfo> entries;
                try { entries = new DirectoryInfo(dir).EnumerateFileSystemInfos("*", Listing); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { skipped++; continue; }

                // The enumeration is lazy, so its own errors (a folder that vanished meanwhile) surface in the loop.
                using IEnumerator<FileSystemInfo> walk = entries.GetEnumerator();
                while (true)
                {
                    FileSystemInfo? info;
                    try { if (!walk.MoveNext()) break; info = walk.Current; }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { skipped++; break; }
                    string path = info.FullName;
                    bool folder = (info.Attributes & FileAttributes.Directory) != 0;
                    if (folder && SkippedNames.Contains(info.Name)) continue;
                    if (!Take(info, path, folder)) break;
                    if (folder) pending.Push(path);
                }

                if (next.Count > 0)
                {
                    found.AddRange(next);
                    batch(next.ToArray());
                    next.Clear();
                }
            }
        }

        if (next.Count > 0)
        {
            found.AddRange(next);
            batch(next.ToArray());
        }
        done(new ScanResult(found.Count, capped, skipped, clock.ElapsedMilliseconds));
    }

    /// <summary>One name for a set of folders, whatever order they are listed in: scans are kept by it.</summary>
    public static string Key(IReadOnlyList<string> roots)
    {
        var sorted = new List<string>(roots);
        sorted.Sort(StringComparer.OrdinalIgnoreCase);
        return string.Join("\n", sorted);
    }
}
