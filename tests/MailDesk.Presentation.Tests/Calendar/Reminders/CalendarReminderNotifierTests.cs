using MailDesk.Core.Calendar;
using MailDesk.Presentation.Calendar;
using MailDesk.Presentation.Calendar.Reminders;
using MailDesk.Presentation.Notifications;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Shell;
using MailDesk.Presentation.Tests.Tray;
using static MailDesk.Presentation.Tests.Calendar.Reminders.ReminderData;

namespace MailDesk.Presentation.Tests.Calendar.Reminders;

/// <summary>
/// 行事曆提醒的通知：到了的提醒顯示成通知；按通知把主視窗帶到前面並在行事曆中選取那一次發生；「稍後提醒」在 5 分鐘之後；
/// 結束時移除行事曆提醒的通知；不顯示通知的執行不開始排程；「行事曆提醒」的設定只在它改變時通知排程。
/// </summary>
public sealed class CalendarReminderNotifierTests : IDisposable
{
    private readonly FakeCalendarReminders _reminders = new();
    private readonly FakeCalendarReminderPresenter _presenter = new();
    private readonly RecordingOccurrenceNavigator _navigator = new();
    private readonly RecordingLaunchShell _shell = new();
    private readonly NotificationSettingsService _settings = new(new InMemorySettingsStore());
    private readonly FixedReminderTime _time = new(Now, TimeZoneInfo.Utc);
    private readonly List<Exception> _failures = [];
    private readonly CalendarReminderNotifier _notifier;

    public CalendarReminderNotifierTests() => _notifier = Create(suppressed: false);

    public void Dispose() => _notifier.Dispose();

    [Fact]
    public void Starting_starts_the_schedule_and_due_reminders_are_shown()
    {
        _notifier.Start();
        _notifier.Start();
        Assert.Equal(1, _reminders.Started);

        _reminders.Raise([Timed("One", uid: "1"), Timed("Two", uid: "2")]);

        Assert.Equal(["One", "Two"], _presenter.Shown.Select(notification => notification.Title));
        Assert.Equal(_presenter.Shown.Select(notification => notification.Tag), _notifier.Shown);
        Assert.Empty(_failures);
    }

    [Fact]
    public void Clicking_a_notification_brings_the_main_window_forward_and_selects_the_occurrence_in_the_calendar()
    {
        _notifier.Start();
        CalendarReminder reminder = Timed();
        _reminders.Raise([reminder]);
        string tag = _presenter.Shown.Single().Tag;

        _presenter.Activate(tag, CalendarReminderActions.Open);

        Assert.Equal(1, _shell.BroughtToFront);
        Assert.Equal([new CalendarOccurrenceTarget(reminder.Calendar, reminder.Resource, reminder.RecurrenceId, reminder.StartsAt)], _navigator.Shown);
        Assert.Equal([tag], _presenter.Removed);
        Assert.Empty(_notifier.Shown);
    }

    [Fact]
    public void Snooze_asks_for_the_reminder_again_in_five_minutes()
    {
        _notifier.Start();
        CalendarReminder reminder = Timed();
        _reminders.Raise([reminder]);

        _presenter.Activate(_presenter.Shown.Single().Tag, CalendarReminderActions.Snooze);

        Assert.Equal([(reminder, Now + TimeSpan.FromMinutes(5))], _reminders.Snoozed);
        Assert.Empty(_navigator.Shown);
        Assert.Equal(0, _shell.BroughtToFront);
    }

    [Theory]
    [InlineData("10", 10)]
    [InlineData("15", 15)]
    [InlineData("5", 5)]
    [InlineData("99", 5)]
    [InlineData("", 5)]
    public void Snooze_waits_for_the_chosen_number_of_minutes_and_an_unknown_choice_waits_five(string choice, int minutes)
    {
        _notifier.Start();
        CalendarReminder reminder = Timed();
        _reminders.Raise([reminder]);

        _presenter.Activate(_presenter.Shown.Single().Tag, CalendarReminderActions.Snooze, choice);

        Assert.Equal([(reminder, Now + TimeSpan.FromMinutes(minutes))], _reminders.Snoozed);
    }

    [Fact]
    public void Snoozing_until_the_start_waits_for_the_start_and_an_event_that_has_started_waits_five_minutes()
    {
        _notifier.Start();
        CalendarReminder upcoming = Timed("Upcoming", uid: "upcoming");
        CalendarReminder started = Timed("Started", start: "2026-12-10T09:30:00Z", uid: "started");
        _reminders.Raise([upcoming, started]);

        foreach (CalendarReminderNotification shown in _presenter.Shown.ToList())
        {
            _presenter.Activate(shown.Tag, CalendarReminderActions.Snooze, CalendarReminderActions.SnoozeUntilStart);
        }

        Assert.Equal([(upcoming, upcoming.StartsAt), (started, Now + TimeSpan.FromMinutes(5))], _reminders.Snoozed);
    }

    [Fact]
    public void Clicking_a_merged_notification_opens_its_first_reminder()
    {
        _notifier.Start();
        _reminders.Raise([], [Timed("One", uid: "1"), Timed("Two", uid: "2", start: "2026-12-10T12:00:00Z", end: "2026-12-10T13:00:00Z")]);

        _presenter.Activate(_presenter.Shown.Single().Tag, CalendarReminderActions.Open);

        Assert.Equal(At("2026-12-10T10:00:00Z"), Assert.Single(_navigator.Shown).StartsAt);
        Assert.Equal(1, _shell.BroughtToFront);
    }

    [Fact]
    public void An_unknown_tag_or_a_second_click_does_nothing()
    {
        _notifier.Start();
        _reminders.Raise([Timed()]);
        string tag = _presenter.Shown.Single().Tag;

        _presenter.Activate("unknown", CalendarReminderActions.Open);
        _presenter.Activate(tag, CalendarReminderActions.Open);
        _presenter.Activate(tag, CalendarReminderActions.Open);

        Assert.Single(_navigator.Shown);
    }

    [Fact]
    public void Disposing_removes_the_calendar_reminder_notifications_and_stops_listening()
    {
        _notifier.Start();
        _notifier.Dispose();

        _reminders.Raise([Timed()]);

        Assert.Equal(1, _presenter.RemovedAll);
        Assert.Empty(_presenter.Shown);
    }

    [Fact]
    public void A_run_that_shows_no_notifications_does_not_start_the_schedule()
    {
        using CalendarReminderNotifier notifier = Create(suppressed: true);

        notifier.Start();

        Assert.Equal(0, _reminders.Started);
    }

    [Fact]
    public void The_calendar_reminder_setting_tells_the_schedule_only_when_it_changes()
    {
        using var reminders = new NotificationCalendarReminderSettings(_settings);
        int changes = 0;
        reminders.Changed += (_, _) => changes++;
        Assert.True(reminders.Enabled);

        _settings.Save(_settings.Current with { Sound = false });
        Assert.Equal(0, changes);

        _settings.Save(_settings.Current with { CalendarReminders = false });
        Assert.Equal(1, changes);
        Assert.False(reminders.Enabled);
    }

    private CalendarReminderNotifier Create(bool suppressed) => new(new CalendarReminderNotifierServices(
        _reminders,
        _presenter,
        _settings,
        _navigator,
        _shell,
        suppressed,
        _time,
        new InlineSynchronizationContext(),
        _failures.Add));
}
