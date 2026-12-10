using System.Globalization;
using MailDesk.Core.Calendar;
using MailDesk.Presentation.Calendar;
using MailDesk.Presentation.Calendar.Reminders;

namespace MailDesk.Presentation.Tests.Calendar.Reminders;

/// <summary>由測試引發到了的提醒、記錄稍後提醒的排程。</summary>
internal sealed class FakeCalendarReminders : ICalendarReminders
{
    public event EventHandler<CalendarRemindersDueEventArgs>? Due;

    public int Started { get; private set; }

    public int Reevaluated { get; private set; }

    public List<(CalendarReminder Reminder, DateTimeOffset Until)> Snoozed { get; } = [];

    public void Start() => Started++;

    public void Reevaluate() => Reevaluated++;

    public Task SnoozeAsync(CalendarReminder reminder, DateTimeOffset until, CancellationToken cancellationToken = default)
    {
        Snoozed.Add((reminder, until));
        return Task.CompletedTask;
    }

    public void Raise(IReadOnlyList<CalendarReminder> reminders, IReadOnlyList<CalendarReminder>? missed = null) =>
        Due?.Invoke(this, new CalendarRemindersDueEventArgs(reminders, missed ?? []));
}

/// <summary>記錄被要求顯示與移除的行事曆提醒的通知，不顯示任何真正的通知。</summary>
internal sealed class FakeCalendarReminderPresenter : ICalendarReminderPresenter
{
    public List<CalendarReminderNotification> Shown { get; } = [];

    public List<string> Removed { get; } = [];

    public int RemovedAll { get; private set; }

    public event EventHandler<CalendarReminderActivatedEventArgs>? Activated;

    public void Show(CalendarReminderNotification notification) => Shown.Add(notification);

    public void Remove(string tag) => Removed.Add(tag);

    public void RemoveAll() => RemovedAll++;

    /// <summary>模擬使用者按下通知或它的按鈕。</summary>
    public void Activate(string tag, string action, string? choice = null) => Activated?.Invoke(this, new CalendarReminderActivatedEventArgs(tag, action, choice));
}

/// <summary>記錄「在行事曆中顯示某一次發生」。</summary>
internal sealed class RecordingOccurrenceNavigator : ICalendarOccurrenceNavigator
{
    public List<CalendarOccurrenceTarget> Shown { get; } = [];

    public void ShowOccurrence(CalendarOccurrenceTarget target) => Shown.Add(target);
}

/// <summary>固定的現在與本機時區。</summary>
internal sealed class FixedReminderTime(DateTimeOffset now, TimeZoneInfo zone) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override TimeZoneInfo LocalTimeZone => zone;

    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>提醒的測試資料（虛構）。</summary>
internal static class ReminderData
{
    public static readonly DateTimeOffset Now = At("2026-12-10T09:45:00Z");

    public static DateTimeOffset At(string value) => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture);

    /// <summary>一個計時的提醒（UTC）。</summary>
    public static CalendarReminder Timed(string summary = "Review", string location = "Room 1", string start = "2026-12-10T10:00:00Z", string end = "2026-12-10T11:00:00Z", string uid = "review") => new()
    {
        Calendar = new CalendarId(3),
        Resource = new CalendarResourceId(30),
        Uid = uid,
        RecurrenceId = CalendarTime.At(At(start)),
        TriggerAt = At(start) - TimeSpan.FromMinutes(15),
        Start = CalendarTime.At(At(start)),
        End = CalendarTime.At(At(end)),
        StartsAt = At(start),
        EndsAt = At(end),
        Summary = summary,
        Location = location,
    };

    /// <summary>一個全天的提醒（以 UTC 為本機時區）。</summary>
    public static CalendarReminder AllDay(DateOnly day, string summary = "Holiday") => new()
    {
        Calendar = new CalendarId(3),
        Resource = new CalendarResourceId(31),
        Uid = "holiday",
        TriggerAt = new DateTimeOffset(day.ToDateTime(new TimeOnly(9, 0)), TimeSpan.Zero),
        Start = CalendarTime.OnDate(day),
        End = CalendarTime.OnDate(day.AddDays(1)),
        StartsAt = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero),
        EndsAt = new DateTimeOffset(day.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero),
        Summary = summary,
    };
}

/// <summary>在測試期間把目前文化換成不變文化（時間是 <c>HH:mm</c>、日期是 <c>MMMM dd</c>），結束時還原。</summary>
internal sealed class InvariantCultureScope : IDisposable
{
    private readonly CultureInfo _culture = CultureInfo.CurrentCulture;

    public InvariantCultureScope() => CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

    public void Dispose() => CultureInfo.CurrentCulture = _culture;
}
