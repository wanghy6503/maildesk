using System.Globalization;
using MailDesk.Core.Calendar;

namespace MailDesk.Infrastructure.Calendar.Storage;

/// <summary>
/// 事件時間在資料表中的文字形式：確切的時刻 <c>I:</c> 加上帶原時區位移的 ISO 8601（往返不失真）、
/// 全天 <c>D:yyyy-MM-dd</c>、浮動 <c>F:yyyy-MM-ddTHH:mm:ss</c>。
/// </summary>
internal static class CalendarTimeText
{
    public static string Format(CalendarTime time) => time.Kind switch
    {
        CalendarTimeKind.Instant => "I:" + time.Instant!.Value.ToString("o", CultureInfo.InvariantCulture),
        CalendarTimeKind.Date => "D:" + time.Date!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        _ => "F:" + time.Floating!.Value.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
    };

    public static string? Format(CalendarTime? time) => time is { } value ? Format(value) : null;
}
