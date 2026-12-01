using System.Globalization;

namespace MailDesk.Presentation.Mailbox;

/// <summary>清單的日期群組。</summary>
public enum DateGroupKind
{
    Today,
    Yesterday,
    ThisWeek,
    LastWeek,
    ThisMonth,

    /// <summary>比本月更早，依月份分組。</summary>
    Month,
}

/// <summary>一個討論串所屬的日期群組；種類是 <see cref="DateGroupKind.Month"/> 時帶有年月，其他種類的年月為零。</summary>
public readonly record struct DateGroup(DateGroupKind Kind, int Year = 0, int Month = 0)
{
    /// <summary>群組標頭的文字。</summary>
    public string Title => Kind switch
    {
        DateGroupKind.Today => MailboxStrings.Table["DateGroupToday"],
        DateGroupKind.Yesterday => MailboxStrings.Table["DateGroupYesterday"],
        DateGroupKind.ThisWeek => MailboxStrings.Table["DateGroupThisWeek"],
        DateGroupKind.LastWeek => MailboxStrings.Table["DateGroupLastWeek"],
        DateGroupKind.ThisMonth => MailboxStrings.Table["DateGroupThisMonth"],
        _ => new DateTime(Year, Month, 1, 0, 0, 0, DateTimeKind.Unspecified).ToString("Y", CultureInfo.CurrentCulture),
    };

    /// <summary>
    /// 依「現在」決定時間所屬的群組。前面的群組優先：昨天即使也在上週仍是「昨天」；
    /// 本月只包含比上週更早的日子；未來的時間歸入「今天」。
    /// </summary>
    /// <param name="time">討論串最後一封郵件的時間。</param>
    /// <param name="now">現在。</param>
    /// <param name="zone">使用者的時區，日期的邊界以它為準。</param>
    /// <param name="firstDayOfWeek">一週的第一天，依使用者的文化設定。</param>
    public static DateGroup For(DateTimeOffset time, DateTimeOffset now, TimeZoneInfo zone, DayOfWeek firstDayOfWeek)
    {
        DateOnly today = LocalDate(now, zone);
        DateOnly day = LocalDate(time, zone);
        DateOnly weekStart = today.AddDays(-(((int)today.DayOfWeek - (int)firstDayOfWeek + 7) % 7));
        if (day >= today)
        {
            return new DateGroup(DateGroupKind.Today);
        }

        if (day == today.AddDays(-1))
        {
            return new DateGroup(DateGroupKind.Yesterday);
        }

        if (day >= weekStart)
        {
            return new DateGroup(DateGroupKind.ThisWeek);
        }

        if (day >= weekStart.AddDays(-7))
        {
            return new DateGroup(DateGroupKind.LastWeek);
        }

        return day.Year == today.Year && day.Month == today.Month
            ? new DateGroup(DateGroupKind.ThisMonth)
            : new DateGroup(DateGroupKind.Month, day.Year, day.Month);
    }

    internal static DateOnly LocalDate(DateTimeOffset time, TimeZoneInfo zone) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time, zone).DateTime);
}
