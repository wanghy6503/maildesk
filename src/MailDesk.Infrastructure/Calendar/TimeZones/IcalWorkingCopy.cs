using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;
using NodaTime;
using IcalCalendar = Ical.Net.Calendar;

namespace MailDesk.Infrastructure.Calendar.TimeZones;

/// <summary>
/// 給 Ical.Net 評估重複規則用的工作複本：Ical.Net 不使用檔內的 <c>VTIMEZONE</c>，自訂的時區名稱會讓展開擲出例外，
/// 所以評估之前把每個 <c>TZID</c> 換成時區層解析出的識別碼。
/// </summary>
public static class IcalWorkingCopy
{
    /// <summary>
    /// 就地改寫 <paramref name="calendar"/>：每個帶時區的值（<c>DTSTART</c>、<c>DTEND</c>、<c>RECURRENCE-ID</c>、<c>EXDATE</c>、<c>RDATE</c> 等）
    /// 的 <c>TZID</c> 換成解析後的識別碼（IANA 名稱、<c>UTC</c>、固定位移，或檔內定義的合成識別碼並登錄到
    /// <see cref="CalendarTimeZoneRegistry"/>），無法辨識的改為浮動；牆上時間不變。同時確保全域的時區解析已經安裝。
    /// </summary>
    /// <remarks>
    /// <paramref name="calendar"/> 必須是為了評估而從原文新載入的物件：改寫之後序列化不再等於原文，所以不可以拿來寫回。
    /// 原文本身不受影響。
    /// </remarks>
    public static void ResolveTimeZones(IcalCalendar calendar)
    {
        ArgumentNullException.ThrowIfNull(calendar);
        CalendarTimeZoneRegistry.Install();
        var resolver = new CalendarTimeZoneResolver(calendar);
        foreach (CalendarComponent component in ZonedValues.Components(calendar).ToList())
        {
            ZonedValues.Rewrite(component, value =>
            {
                if (resolver.Resolve(value.TzId) is not { } zone)
                {
                    return new CalDateTime(value.Date, value.Time, null);
                }

                // 資料庫認得的識別碼（包括固定位移）由 Ical.Net 預設的解析處理；其他的是檔內定義的時區
                if (DateTimeZoneProviders.Tzdb.GetZoneOrNull(zone.Id) is null)
                {
                    CalendarTimeZoneRegistry.Register(zone);
                }

                return new CalDateTime(value.Date, value.Time, zone.Id);
            });
        }
    }
}
