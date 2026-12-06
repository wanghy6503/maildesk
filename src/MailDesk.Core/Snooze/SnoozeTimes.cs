namespace MailDesk.Core.Snooze;

/// <summary>稍後處理的時間選項；自訂的日期與時間不在其中。</summary>
public enum SnoozeChoice
{
    /// <summary>今天稍晚：三小時後，進位到整點。</summary>
    LaterToday,

    /// <summary>今晚 19:00；已過 19:00 時是明天 19:00。</summary>
    Tonight,

    /// <summary>明天 08:00。</summary>
    Tomorrow,

    /// <summary>本週末：星期六 08:00；今天是星期六或星期日時是下週六。</summary>
    ThisWeekend,

    /// <summary>下週：下週一 08:00；今天是星期一時是七天後。</summary>
    NextWeek,

    /// <summary>下個月同一天 08:00；下個月沒有這一天時取那個月的最後一天。</summary>
    NextMonth,
}

/// <summary>稍後處理的時間選項的計算。以本機時區的日期與時鐘計算，再換成絕對時間。純邏輯。</summary>
public static class SnoozeTimes
{
    /// <summary>選擇器依這個順序列出選項。</summary>
    public static IReadOnlyList<SnoozeChoice> Choices { get; } =
    [
        SnoozeChoice.LaterToday,
        SnoozeChoice.Tonight,
        SnoozeChoice.Tomorrow,
        SnoozeChoice.ThisWeekend,
        SnoozeChoice.NextWeek,
        SnoozeChoice.NextMonth,
    ];

    /// <summary>選項的喚回時間：以 <paramref name="zone"/> 的本機時間計算後換成絕對時間。</summary>
    /// <param name="choice">選項。</param>
    /// <param name="now">現在。</param>
    /// <param name="zone">本機時區。</param>
    public static DateTimeOffset For(SnoozeChoice choice, DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        DateTime localNow = TimeZoneInfo.ConvertTime(now, zone).DateTime;
        return ToInstant(LocalTimeFor(choice, localNow), zone);
    }

    /// <summary>選項的本機時間（日期與時鐘），<paramref name="localNow"/> 是本機的現在時間。</summary>
    /// <exception cref="ArgumentOutOfRangeException">不認得的選項。</exception>
    public static DateTime LocalTimeFor(SnoozeChoice choice, DateTime localNow)
    {
        DateTime today = localNow.Date;
        return choice switch
        {
            SnoozeChoice.LaterToday => RoundUpToHour(localNow.AddHours(3)),
            SnoozeChoice.Tonight => (localNow.TimeOfDay >= TimeSpan.FromHours(19) ? today.AddDays(1) : today).AddHours(19),
            SnoozeChoice.Tomorrow => today.AddDays(1).AddHours(8),
            SnoozeChoice.ThisWeekend => today.AddDays(DaysUntilWeekend(today.DayOfWeek)).AddHours(8),
            SnoozeChoice.NextWeek => today.AddDays(DaysUntilNextMonday(today.DayOfWeek)).AddHours(8),

            // 加一個月時，下個月沒有這一天會落在那個月的最後一天
            SnoozeChoice.NextMonth => today.AddMonths(1).AddHours(8),
            _ => throw new ArgumentOutOfRangeException(nameof(choice), choice, "Unknown snooze choice."),
        };
    }

    /// <summary>
    /// 把本機的日期與時鐘換成絕對時間。日光節約開始時不存在的時刻（時鐘被撥快而跳過的那段）移到跳過之後的第一個存在的時刻；
    /// 日光節約結束時出現兩次的時刻取第一次。
    /// </summary>
    public static DateTimeOffset ToInstant(DateTime local, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        DateTime value = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(value))
        {
            // 跳過的時段以分鐘為單位（目前各地都是 30 或 60 分鐘），前進到第一個存在的分鐘
            DateTime start = value;
            while (zone.IsInvalidTime(value) && value - start < TimeSpan.FromDays(1))
            {
                value = value.AddMinutes(1);
            }
        }

        TimeSpan offset = zone.IsAmbiguousTime(value) ? zone.GetAmbiguousTimeOffsets(value).Max() : zone.GetUtcOffset(value);
        return new DateTimeOffset(value, offset);
    }

    private static DateTime RoundUpToHour(DateTime value)
    {
        DateTime hour = new(value.Year, value.Month, value.Day, value.Hour, 0, 0, value.Kind);
        return hour == value ? hour : hour.AddHours(1);
    }

    /// <summary>到「本週末」的星期六的天數：平日是這週的星期六，週末是下週六。</summary>
    private static int DaysUntilWeekend(DayOfWeek today) => today switch
    {
        DayOfWeek.Saturday => 7,
        DayOfWeek.Sunday => 6,
        _ => DayOfWeek.Saturday - today,
    };

    private static int DaysUntilNextMonday(DayOfWeek today)
    {
        int days = ((int)DayOfWeek.Monday - (int)today + 7) % 7;
        return days == 0 ? 7 : days;
    }
}

/// <summary>
/// 稍後處理的偏好，保存在設定的 <see cref="SectionName"/> 區段。設定檔中缺少的內容退回預設值。
/// </summary>
public sealed record SnoozePreferences
{
    public const string SectionName = "snooze";

    public static SnoozePreferences Default { get; } = new();

    /// <summary>稍後處理期間收到別人的新郵件時提早喚回；預設開啟。</summary>
    public bool WakeOnReply { get; init; } = true;
}
