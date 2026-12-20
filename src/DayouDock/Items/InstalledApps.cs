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
/// applications, straight from the shell's Apps folder, in the order of <see cref="AppOrder"/>.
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
        apps.Sort(AppOrder.Compare);
        return apps;
    }
}

/// <summary>
/// The order of the app list, as the Start menu has it: by letter — its own for a name that begins with a Latin
/// letter, the first letter of its pronunciation for one that begins with Chinese — and then as Windows compares
/// names in Chinese, by pronunciation. (The dock itself carries no sorting tables: Windows' own are asked.)
/// </summary>
internal static class AppOrder
{
    private const string Locale = "zh-CN";
    private const string Letters = "ABCDEFGHJKLMNOPQRSTWXYZ";   // the letters of Firsts: no Chinese syllable begins with i, u or v
    // The first syllable of each of those letters, in Windows' order of Chinese: a ba ca da e fa ga ha ji ka la ma na o pa qi ran sa ta wa xi ya za.
    private static readonly char[] Firsts = ['啊', '八', '擦', '大', '鹅', '发', '嘎', '哈', '基', '咖', '拉', '马', '拿', '哦', '怕', '七', '燃', '撒', '他', '挖', '西', '压', '杂'];
    private static readonly Dictionary<char, int> RankOf = new();   // the rank of a Chinese character's letter, as far as asked
    private static readonly object Gate = new();

    public static int Compare(InstalledApp a, InstalledApp b)
    {
        int groups = Rank(Letter(a.Name)) - Rank(Letter(b.Name));
        return groups != 0 ? groups : Windows(a.Name, b.Name);
    }

    /// <summary>The letter a name is listed under; '#' for anything that begins with neither kind of letter.</summary>
    public static char Letter(string name)
    {
        if (name.Length == 0) return '#';
        char c = name[0];
        if (c is >= 'A' and <= 'Z') return c;
        if (c is >= 'a' and <= 'z') return (char)(c - 'a' + 'A');
        int rank = Han(c) ? LetterRank(c) : -1;
        return rank >= 0 ? Letters[rank] : '#';
    }

    private static bool Han(char c) => c is >= (char)0x3400 and <= (char)0x9FFF or >= (char)0xF900 and <= (char)0xFAFF;

    private static int Rank(char letter) => letter == '#' ? 'Z' - 'A' + 1 : letter - 'A';   // what begins with no letter goes last

    /// <summary>Which letter's syllables a Chinese character is among: the last of the first syllables it does not come before.</summary>
    private static int LetterRank(char c)
    {
        lock (Gate)
        {
            if (RankOf.TryGetValue(c, out int rank)) return rank;
            rank = -1;
            for (int i = 0; i < Firsts.Length; i++)
            {
                if (Windows(c.ToString(), Firsts[i].ToString()) < 0) break;
                rank = i;
            }
            RankOf[c] = rank;
            return rank;
        }
    }

    /// <summary>Windows' own comparing for Chinese: negative, zero or positive (what compares equal goes by code).</summary>
    private static int Windows(string a, string b)
    {
        int result = Win32.CompareStringEx(Locale, 1, a, a.Length, b, b.Length, 0, 0, 0);
        return result == 0 ? string.CompareOrdinal(a, b) : result - 2;
    }
}
