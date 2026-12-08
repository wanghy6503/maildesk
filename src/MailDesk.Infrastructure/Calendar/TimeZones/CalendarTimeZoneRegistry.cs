using System.Collections.Concurrent;
using Ical.Net;
using NodaTime;

namespace MailDesk.Infrastructure.Calendar.TimeZones;

/// <summary>
/// 檔內 <c>VTIMEZONE</c> 建立的時區的登錄表，以及 Ical.Net 的全域時區解析。
/// </summary>
/// <remarks>
/// Ical.Net 展開重複事件時以全域的 <see cref="TimeZoneResolvers.TimeZoneResolver"/> 解析每個 <c>TZID</c>，不使用檔內的定義，
/// 所以自訂的時區名稱會讓展開擲出例外。工作複本把這些名稱換成合成的識別碼並登錄在這裡；<see cref="Install"/> 讓全域的解析先查登錄表、
/// 再交給 Ical.Net 預設的解析。合成的識別碼由規則的內容雜湊而成，同名而內容不同的定義（不同檔案中的「Customized Time Zone」）
/// 是不同的識別碼，一份檔案的定義不會影響另一份。登錄表只在這個行程中，執行緒安全。
/// </remarks>
public static class CalendarTimeZoneRegistry
{
    private static readonly ConcurrentDictionary<string, DateTimeZone> Zones = new(StringComparer.Ordinal);
    private static readonly Lock Gate = new();
    private static bool _installed;

    /// <summary>
    /// 讓 Ical.Net 的全域時區解析先查登錄表、再交給預設的解析。只安裝一次；重複呼叫（包括同時從多個執行緒呼叫）沒有作用。
    /// </summary>
    public static void Install()
    {
        lock (Gate)
        {
            if (_installed)
            {
                return;
            }

            Func<string, DateTimeZone> fallback = TimeZoneResolvers.Default;
            TimeZoneResolvers.TimeZoneResolver = id => Find(id) ?? fallback(id);
            _installed = true;
        }
    }

    /// <summary>登錄表中這個識別碼的時區；沒有時為 <see langword="null"/>。</summary>
    public static DateTimeZone? Find(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return Zones.TryGetValue(id, out DateTimeZone? zone) ? zone : null;
    }

    /// <summary>登錄時區；同一個識別碼已經登錄時保留原來的（識別碼相同代表內容相同）。</summary>
    internal static void Register(DateTimeZone zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        Zones.TryAdd(zone.Id, zone);
    }
}
