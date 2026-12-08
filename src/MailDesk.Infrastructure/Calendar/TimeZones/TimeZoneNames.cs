using NodaTime;
using NodaTime.TimeZones;

namespace MailDesk.Infrastructure.Calendar.TimeZones;

/// <summary>
/// 以時區資料庫辨識 <c>TZID</c> 的名稱：UTC 的各種寫法、IANA 名稱、Windows 名稱（以 CLDR 的對照轉為 IANA）。
/// </summary>
internal static class TimeZoneNames
{
    /// <summary>都代表 UTC 的名稱（不分大小寫）；檔案即使以同名的 <c>VTIMEZONE</c> 重新定義，也不採用。</summary>
    private static readonly HashSet<string> UtcNames = new(StringComparer.OrdinalIgnoreCase) { "UTC", "Etc/UTC", "GMT", "Etc/GMT", "Z" };

    /// <summary>比對用的名稱：去掉前後的空白與引號，以及開頭的 <c>/</c>（代表全域唯一的名稱）。</summary>
    public static string Normalize(string tzid)
    {
        ArgumentNullException.ThrowIfNull(tzid);
        return tzid.Trim().Trim('"').Trim().TrimStart('/');
    }

    /// <summary>
    /// 時區資料庫中的時區；資料庫不認得這個名稱時為 <see langword="null"/>。
    /// 以 <c>/</c> 開頭的名稱另外以去掉前面每一段之後的名稱比對（例如「/example.org/2026a/Europe/Vienna」是「Europe/Vienna」）。
    /// </summary>
    public static DateTimeZone? FromDatabase(string tzid)
    {
        ArgumentNullException.ThrowIfNull(tzid);
        string name = Normalize(tzid);
        if (name.Length == 0)
        {
            return null;
        }

        if (Known(name) is { } zone)
        {
            return zone;
        }

        if (!tzid.Trim().Trim('"').StartsWith('/'))
        {
            return null;
        }

        for (int slash = name.IndexOf('/', StringComparison.Ordinal); slash >= 0; slash = name.IndexOf('/', slash + 1))
        {
            if (Known(name[(slash + 1)..]) is { } suffix)
            {
                return suffix;
            }
        }

        return null;
    }

    private static DateTimeZone? Known(string name)
    {
        if (UtcNames.Contains(name))
        {
            return DateTimeZone.Utc;
        }

        IDateTimeZoneProvider tzdb = DateTimeZoneProviders.Tzdb;
        if (tzdb.GetZoneOrNull(name) is { } zone)
        {
            return zone;
        }

        return TzdbDateTimeZoneSource.Default.WindowsMapping.PrimaryMapping.TryGetValue(name, out string? iana) ? tzdb.GetZoneOrNull(iana) : null;
    }
}
