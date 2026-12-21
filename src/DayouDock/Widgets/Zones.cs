using System.Globalization;
using DayouDock.Config;

namespace DayouDock.Widgets;

/// <summary>A time zone as the world clock knows it.</summary>
/// <param name="Id">Windows' name for it ("Eastern Standard Time"): what the configuration keeps.</param>
/// <param name="Offset">From UTC, without daylight saving time.</param>
/// <param name="Name">What the card calls it: a city ("纽约", "北京").</param>
/// <param name="Place">How Windows describes it after the offset ("东部时间(美国和加拿大)", "北京，重庆，香港特别行政区，乌鲁木齐"), in the user's language.</param>
internal sealed record ZoneInfo(string Id, TimeSpan Offset, string Name, string Place, TimeZoneInfo Zone)
{
    private string? _offsetText;
    private string? _short;

    /// <summary>"UTC+08:00", "UTC−05:00", "UTC+05:30": the way Windows writes it, with a true minus.</summary>
    public string OffsetText => _offsetText ??= "UTC" + FormatOffset(Offset);

    /// <summary>
    /// Two characters at most of <see cref="Name"/>: what the card falls back to when the whole name does not fit
    /// beside the 昨天 / 明天 word ("洛杉矶" → "洛杉"). An English name keeps its first word ("Reykjavik").
    /// </summary>
    public string Short => _short ??= Name.Length <= 2 ? Name : Name.Any(c => c >= 0x2E80) ? Name[..2] : Name.Split(' ')[0];

    private static string FormatOffset(TimeSpan offset)
    {
        TimeSpan absolute = offset.Duration();
        return (offset < TimeSpan.Zero ? "−" : "+") + absolute.Hours.ToString("00", CultureInfo.InvariantCulture) + ":" + absolute.Minutes.ToString("00", CultureInfo.InvariantCulture);
    }
}

internal static class Zones
{
    /// <summary>The zones shown before any were chosen, after this computer's own. The menu changes them in two clicks.</summary>
    public static readonly string[] Defaults = { "Romance Standard Time", "Eastern Standard Time", "Pacific Standard Time" };

    /// <summary>
    /// The city a zone is named by where Windows lists several (the first listed is not always the best known: Tokyo's
    /// zone lists Osaka first) or none (Eastern Time lists no city at all).
    /// </summary>
    private static readonly (string Id, string Chinese, string English)[] KnownBy =
    {
        ("Eastern Standard Time", "纽约", "New York"), ("Central Standard Time", "芝加哥", "Chicago"),
        ("Mountain Standard Time", "丹佛", "Denver"), ("Pacific Standard Time", "洛杉矶", "Los Angeles"),
        ("Alaskan Standard Time", "安克雷奇", "Anchorage"), ("Hawaiian Standard Time", "檀香山", "Honolulu"),
        ("GMT Standard Time", "伦敦", "London"), ("Romance Standard Time", "巴黎", "Paris"),
        ("W. Europe Standard Time", "柏林", "Berlin"), ("Central Europe Standard Time", "布拉格", "Prague"),
        ("Central European Standard Time", "华沙", "Warsaw"), ("FLE Standard Time", "赫尔辛基", "Helsinki"),
        ("GTB Standard Time", "雅典", "Athens"), ("Russian Standard Time", "莫斯科", "Moscow"),
        ("Greenwich Standard Time", "雷克雅未克", "Reykjavik"), ("W. Central Africa Standard Time", "拉各斯", "Lagos"),
        ("South Africa Standard Time", "约翰内斯堡", "Johannesburg"), ("E. Africa Standard Time", "内罗毕", "Nairobi"),
        ("Arabian Standard Time", "迪拜", "Dubai"), ("India Standard Time", "新德里", "New Delhi"),
        ("Singapore Standard Time", "新加坡", "Singapore"), ("China Standard Time", "北京", "Beijing"),
        ("Tokyo Standard Time", "东京", "Tokyo"), ("AUS Eastern Standard Time", "悉尼", "Sydney"),
        ("West Pacific Standard Time", "关岛", "Guam"), ("Central Pacific Standard Time", "霍尼亚拉", "Honiara"),
    };

    /// <summary>The zones of a part of the world by their offset from UTC (from and including, up to and including).</summary>
    private static readonly (string Name, TimeSpan From, TimeSpan UpTo)[] Regions =
    {
        ("北美洲西部、夏威夷", TimeSpan.FromHours(-12), TimeSpan.FromHours(-8)),
        ("北美洲东部、中美洲", TimeSpan.FromHours(-7), TimeSpan.FromHours(-5)),
        ("南美洲", TimeSpan.FromHours(-4), TimeSpan.FromHours(-2)),
        ("欧洲、非洲西部", TimeSpan.FromHours(-1), TimeSpan.FromHours(1)),
        ("欧洲东部、非洲", TimeSpan.FromHours(2), TimeSpan.FromHours(2)),
        ("中东、东非、俄罗斯", TimeSpan.FromHours(3), TimeSpan.FromHours(4)),
        ("南亚、中亚", TimeSpan.FromHours(4.5), TimeSpan.FromHours(6.5)),
        ("东亚、东南亚", TimeSpan.FromHours(7), TimeSpan.FromHours(9)),
        ("澳大利亚", TimeSpan.FromHours(9.5), TimeSpan.FromHours(10.5)),
        ("新西兰、太平洋", TimeSpan.FromHours(11), TimeSpan.FromHours(14)),
    };

    private static List<ZoneInfo>? s_all;
    private static long s_readAt = long.MinValue;

    /// <summary>
    /// Every time zone Windows knows, in the order of their offset. Read once and kept for some minutes (a hundred
    /// registry keys); they change only when Windows is updated or the user picks another zone for this computer.
    /// </summary>
    public static List<ZoneInfo> All()
    {
        if (s_all is not null && Environment.TickCount64 - s_readAt < 10 * 60 * 1000) return s_all;
        var zones = new List<ZoneInfo>();
        foreach (TimeZoneInfo zone in TimeZoneInfo.GetSystemTimeZones())
        {
            // Copies of a zone with the rules it had before some year: the same time today as the zone itself.
            if (zone.Id.Contains(" DST Start ", StringComparison.Ordinal)) continue;
            string place = zone.DisplayName;
            int end = place.IndexOf(')');
            if (end >= 0 && end + 1 < place.Length) place = place[(end + 1)..].Trim();
            zones.Add(new ZoneInfo(zone.Id, zone.BaseUtcOffset, NameOf(zone.Id, place), place, zone));
        }
        s_all = zones.OrderBy(z => z.Offset).ThenBy(z => z.Place, StringComparer.CurrentCulture).ToList();
        s_readAt = Environment.TickCount64;
        return s_all;
    }

    public static ZoneInfo? Find(string id) => All().FirstOrDefault(z => string.Equals(z.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>The parts of the world with their zones, in the order of the menu: each as (name, zones).</summary>
    public static IEnumerable<(string Name, List<ZoneInfo> Zones)> InRegions() =>
        Regions.Select(region => (region.Name, All().Where(z => z.Offset >= region.From && z.Offset <= region.UpTo).ToList()));

    /// <summary>The zones a configuration shows: those it chose, or the defaults (this computer's own first).</summary>
    public static List<string> Shown(AppConfig config)
    {
        WorldClockSettings clock = config.WorldClock;
        if (clock.ZonesChosen || clock.Zones.Count > 0) return clock.Zones;
        var ids = new List<string> { TimeZoneInfo.Local.Id };
        foreach (string id in Defaults) if (!ids.Contains(id, StringComparer.OrdinalIgnoreCase)) ids.Add(id);
        return ids;
    }

    /// <summary>One line of the menu for a zone: the offset, the city the card uses, and how Windows describes it.</summary>
    public static string MenuText(ZoneInfo zone) =>
        zone.Place == zone.Name ? $"{zone.OffsetText}   {zone.Place}" : $"{zone.OffsetText}   {zone.Name} · {zone.Place}";

    private static string NameOf(string id, string place)
    {
        foreach ((string known, string chinese, string _) in KnownBy)
            // The cards and the menu speak Chinese whatever Windows speaks — and the cell was measured for the
            // Chinese city: an English name (Los Angeles) does not fit it.
            if (string.Equals(known, id, StringComparison.OrdinalIgnoreCase)) return chinese;
        // A list of cities: the first. Anything else is its own name.
        int comma = place.IndexOfAny(new[] { ',', '，' });
        return comma < 0 ? place : place[..comma].Trim();
    }
}
