namespace MailDesk.Core.Reminders;

/// <summary>「若沒有回覆就提醒我」的預設選項。</summary>
public enum ReminderChoice
{
    OneDay,
    TwoDays,
    ThreeDays,
    OneWeek,
}

/// <summary>提醒的預設選項與它們的期限。</summary>
public static class ReminderTimes
{
    /// <summary>預設選項，依 1 天、2 天、3 天、1 週的順序；之後另有自訂的日期與時間。</summary>
    public static IReadOnlyList<ReminderChoice> Choices { get; } =
        [ReminderChoice.OneDay, ReminderChoice.TwoDays, ReminderChoice.ThreeDays, ReminderChoice.OneWeek];

    /// <summary>選項的經過時間：整數個 24 小時，與時區無關。</summary>
    public static TimeSpan Delay(ReminderChoice choice) => choice switch
    {
        ReminderChoice.OneDay => TimeSpan.FromDays(1),
        ReminderChoice.TwoDays => TimeSpan.FromDays(2),
        ReminderChoice.ThreeDays => TimeSpan.FromDays(3),
        ReminderChoice.OneWeek => TimeSpan.FromDays(7),
        _ => throw new ArgumentOutOfRangeException(nameof(choice), choice, null),
    };
}
