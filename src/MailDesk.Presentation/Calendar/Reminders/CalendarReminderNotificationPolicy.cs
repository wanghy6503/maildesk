using System.Globalization;
using MailDesk.Core.Calendar;
using MailDesk.Presentation.Notifications;

namespace MailDesk.Presentation.Calendar.Reminders;

/// <summary>
/// 決定到了的提醒要顯示成哪些通知與它們的文字：準時的提醒各一則；錯過的提醒只有一個時與準時的相同，兩個以上合併成一則
/// （「你錯過了 N 個提醒」加上前 3 個的標題與時間）。
/// </summary>
/// <remarks>
/// <para>
/// 單一提醒的通知：標題（沒有時是「（沒有標題）」）、時間（「10:00 – 11:00」，全天的是「全天」；不是今天的加上日期）、有地點時的地點，
/// 以及「稍後提醒」與它的選項（5、10、15 分鐘後；事件還沒開始時另有「開始時」）。隱私選項不是完整顯示時（只顯示寄件者、只顯示帳號）只顯示「行事曆提醒」，合併的通知另外只有錯過的數量。
/// 音效沿用新郵件通知的設定；系統的勿擾由 Windows 處理。
/// </para>
/// <para>時間以本機時區與介面文化的格式顯示（與行事曆的檢視相同）。</para>
/// </remarks>
public static class CalendarReminderNotificationPolicy
{
    /// <summary>稍後提醒的預設長度（沒有選擇或選擇無法辨識時）。</summary>
    public static readonly TimeSpan SnoozeLength = TimeSpan.FromMinutes(5);

    /// <summary>稍後提醒可選的分鐘數，第一個是預設。</summary>
    private static readonly int[] SnoozeMinutes = [5, 10, 15];

    /// <summary>合併的通知列出的提醒數。</summary>
    public const int MissedListed = 3;

    /// <summary>決定要顯示的通知。</summary>
    /// <param name="due">到了的提醒。</param>
    /// <param name="preferences">通知的設定（隱私與音效）。</param>
    /// <param name="now">現在（決定「今天」）。</param>
    /// <param name="zone">本機時區。</param>
    /// <param name="nextTag">產生下一則通知的識別字。</param>
    public static IReadOnlyList<CalendarReminderNotification> Decide(
        CalendarRemindersDueEventArgs due,
        NotificationPreferences preferences,
        DateTimeOffset now,
        TimeZoneInfo zone,
        Func<string> nextTag)
    {
        ArgumentNullException.ThrowIfNull(due);
        ArgumentNullException.ThrowIfNull(preferences);
        ArgumentNullException.ThrowIfNull(zone);
        ArgumentNullException.ThrowIfNull(nextTag);
        bool full = preferences.Privacy == NotificationPrivacy.SenderSubjectAndSummary;
        DateOnly today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        CultureInfo culture = CultureInfo.CurrentCulture;
        List<CalendarReminderNotification> notifications = [];
        IEnumerable<CalendarReminder> singles = due.Missed.Count == 1 ? [.. due.Reminders, due.Missed[0]] : due.Reminders;
        foreach (CalendarReminder reminder in singles)
        {
            notifications.Add(new CalendarReminderNotification(
                nextTag(),
                [reminder],
                full ? TitleOf(reminder) : Text("Private"),
                full ? [TimeText(reminder, today, zone, culture), .. reminder.Location.Trim() is { Length: > 0 } location ? [location] : Array.Empty<string>()] : [],
                [new CalendarReminderAction(CalendarReminderActions.Snooze, Text("Action.Snooze"))],
                preferences.Sound)
            {
                SnoozeChoices = SnoozeChoicesFor(reminder, now),
            });
        }

        if (due.Missed.Count > 1)
        {
            string count = CalendarReminderStrings.Format("Missed.Title", due.Missed.Count);
            notifications.Add(new CalendarReminderNotification(
                nextTag(),
                due.Missed,
                full ? count : Text("Private"),
                full
                    ? [.. due.Missed.Take(MissedListed).Select(reminder => CalendarReminderStrings.Format("Missed.Line", TitleOf(reminder), TimeText(reminder, today, zone, culture)))]
                    : [count],
                [],
                preferences.Sound));
        }

        return notifications;
    }

    /// <summary>
    /// 稍後提醒到哪一刻：選了分鐘數時是現在加上那麼多分鐘；選了「開始時」而事件還沒開始時是事件的開始；
    /// 其他情形（沒有選擇、無法辨識、事件已開始）是現在加上預設的長度。
    /// </summary>
    public static DateTimeOffset SnoozeUntil(string? choice, CalendarReminder reminder, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(reminder);
        if (choice == CalendarReminderActions.SnoozeUntilStart && reminder.StartsAt > now)
        {
            return reminder.StartsAt;
        }

        return int.TryParse(choice, NumberStyles.None, CultureInfo.InvariantCulture, out int minutes) && SnoozeMinutes.Contains(minutes)
            ? now + TimeSpan.FromMinutes(minutes)
            : now + SnoozeLength;
    }

    /// <summary>
    /// 提醒的時間：全天的是「全天」，計時的是「開始 – 結束」；開始不是今天時加上日期，結束在另一天時結束也加上日期。
    /// </summary>
    public static string TimeText(CalendarReminder reminder, DateOnly today, TimeZoneInfo zone, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(reminder);
        ArgumentNullException.ThrowIfNull(zone);
        ArgumentNullException.ThrowIfNull(culture);
        if (reminder.IsAllDay)
        {
            DateOnly day = reminder.Start.Date!.Value;
            return day == today ? Text("Time.AllDay") : CalendarReminderStrings.Format("Time.AllDayOn", day.ToString("m", culture));
        }

        DateTime start = TimeZoneInfo.ConvertTime(reminder.StartsAt, zone).DateTime;
        DateTime end = TimeZoneInfo.ConvertTime(reminder.EndsAt, zone).DateTime;
        bool dated = DateOnly.FromDateTime(start) != today;
        string from = dated ? start.ToString("m", culture) + " " + start.ToString("t", culture) : start.ToString("t", culture);
        string to = end.Date == start.Date ? end.ToString("t", culture) : end.ToString("m", culture) + " " + end.ToString("t", culture);
        return CalendarReminderStrings.Format("Time.Range", from, to);
    }

    /// <summary>稍後提醒的選項：5、10、15 分鐘後，事件還沒開始時另有「開始時」。</summary>
    private static List<CalendarReminderChoice> SnoozeChoicesFor(CalendarReminder reminder, DateTimeOffset now)
    {
        List<CalendarReminderChoice> choices = [.. SnoozeMinutes.Select(minutes => new CalendarReminderChoice(
            minutes.ToString(CultureInfo.InvariantCulture),
            CalendarReminderStrings.Format("Snooze.Minutes", minutes)))];
        if (reminder.StartsAt > now)
        {
            choices.Add(new CalendarReminderChoice(CalendarReminderActions.SnoozeUntilStart, Text("Snooze.AtStart")));
        }

        return choices;
    }

    private static string TitleOf(CalendarReminder reminder) =>
        reminder.Summary.Trim() is { Length: > 0 } summary ? summary : Text("Untitled");

    private static string Text(string key) => CalendarReminderStrings.Get(key);
}
