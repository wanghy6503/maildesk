using Dapper;
using MailDesk.Core.Calendar;
using static MailDesk.Infrastructure.Tests.Calendar.Reminders.ReminderSamples;

namespace MailDesk.Infrastructure.Tests.Calendar.Reminders;

/// <summary>
/// 提醒的排程：重新啟動不重複通知、事件被移動是新的提醒、錯過的提醒合併而已結束的不提醒、稍後提醒在重新啟動之後仍然觸發、
/// 排除的行事曆與發生、設定關閉時不排程也不記錄、時區改變與睡眠恢復時重新計算，以及記錄的清除與帳號移除。
/// </summary>
public sealed class CalendarReminderSchedulerTests
{
    private static readonly string Review = Event("review", "DTSTART:20261210T100000Z", "DTEND:20261210T110000Z", Alarm("TRIGGER:-PT15M"));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_reminder_that_has_fired_is_not_notified_again_after_a_restart_or_a_recalculation()
    {
        await using ReminderFixture fixture = await ReminderFixture.CreateAsync("2026-12-10T09:00:00Z");
        await fixture.PutAsync("review", Review);
        await fixture.StartAsync();
        await fixture.RunUntilAsync("2026-12-10T09:50:00Z");
        Assert.Single(fixture.Notified);

        fixture.Scheduler!.Reevaluate();
        await fixture.IdleAsync();
        await fixture.Restart();
        await fixture.RunUntilAsync("2026-12-10T10:30:00Z");

        Assert.Single(fixture.Raised);
        Assert.Equal(1, fixture.Count());
        Assert.Equal("fired", fixture.Storage.Connection.ExecuteScalar<string>("SELECT state FROM calendar_alarm"));
    }

    [Fact]
    public async Task Moving_the_event_after_its_reminder_fired_makes_a_new_reminder_at_the_new_time()
    {
        await using ReminderFixture fixture = await ReminderFixture.CreateAsync("2026-12-10T09:00:00Z");
        await fixture.PutAsync("review", Review);
        await fixture.StartAsync();
        await fixture.RunUntilAsync("2026-12-10T09:50:00Z");

        await fixture.PutAsync("review", Event("review", "DTSTART:20261210T120000Z", "DTEND:20261210T130000Z", Alarm("TRIGGER:-PT15M")));
        await fixture.RunUntilAsync("2026-12-10T13:00:00Z");

        Assert.Equal([At("2026-12-10T09:45:00Z"), At("2026-12-10T11:45:00Z")], fixture.Notified.Select(reminder => reminder.TriggerAt));
        Assert.Equal(2, fixture.Count());
    }

    [Fact]
    public async Task Missed_reminders_of_occurrences_that_have_not_ended_are_merged_and_ended_ones_are_only_recorded()
    {
        await using ReminderFixture fixture = await ReminderFixture.CreateAsync("2026-12-10T10:30:00Z");
        await fixture.PutAsync("ongoing", Event("ongoing", "DTSTART:20261210T100000Z", "DTEND:20261210T110000Z", Alarm("TRIGGER:-PT15M"), summary: "Ongoing"));
        await fixture.PutAsync("soon", Event("soon", "DTSTART:20261210T110000Z", "DTEND:20261210T120000Z", Alarm("TRIGGER:-PT1H"), summary: "Soon"));
        await fixture.PutAsync("over", Event("over", "DTSTART:20261210T080000Z", "DTEND:20261210T090000Z", Alarm("TRIGGER:-PT15M"), summary: "Over"));

        await fixture.StartAsync();

        CalendarRemindersDueEventArgs raised = Assert.Single(fixture.Raised);
        Assert.Empty(raised.Reminders);
        Assert.Equal(["Ongoing", "Soon"], raised.Missed.Select(reminder => reminder.Summary));
        Assert.Equal(3, fixture.Count("SELECT count(*) FROM calendar_alarm WHERE state = 'fired'"));

        await fixture.Restart();
        Assert.Single(fixture.Raised);
    }

    [Fact]
    public async Task A_reminder_that_became_due_while_the_computer_slept_is_missed_when_it_resumes()
    {
        await using ReminderFixture fixture = await ReminderFixture.CreateAsync("2026-12-10T09:00:00Z");
        await fixture.PutAsync("review", Review);
        await fixture.StartAsync();

        // 睡眠：牆上時鐘前進、計時器沒有觸發；恢復時重新計算
        fixture.Clock.Jump(TimeSpan.FromMinutes(55));
        fixture.Scheduler!.Reevaluate();
        await fixture.IdleAsync();

        CalendarRemindersDueEventArgs raised = Assert.Single(fixture.Raised);
        Assert.Empty(raised.Reminders);
        Assert.Equal(At("2026-12-10T09:45:00Z"), Assert.Single(raised.Missed).TriggerAt);
    }

    [Fact]
    public async Task A_snoozed_reminder_fires_again_after_a_restart_even_when_the_event_has_ended()
    {
        await using ReminderFixture fixture = await ReminderFixture.CreateAsync("2026-12-10T09:00:00Z");
        await fixture.PutAsync("review", Review);
        await fixture.StartAsync();
        await fixture.RunUntilAsync("2026-12-10T09:46:00Z");
        CalendarReminder first = Assert.Single(fixture.Notified);

        await fixture.Scheduler!.SnoozeAsync(first, At("2026-12-10T11:30:00Z"), Token);
        await fixture.IdleAsync();
        Assert.Equal("snoozed", fixture.Storage.Connection.ExecuteScalar<string>("SELECT state FROM calendar_alarm"));
        fixture.Scheduler.Dispose();
        fixture.Clock.Jump(TimeSpan.FromHours(1));

        await fixture.Restart();
        await fixture.RunUntilAsync("2026-12-10T12:00:00Z");

        Assert.Equal(2, fixture.Raised.Count);
        CalendarReminder again = Assert.Single(fixture.Raised[1].Reminders);
        Assert.Equal(first.TriggerAt, again.TriggerAt);
        Assert.Equal(first.Uid, again.Uid);
        Assert.Equal("fired", fixture.Storage.Connection.ExecuteScalar<string>("SELECT state FROM calendar_alarm"));
    }

    [Fact]
    public async Task A_snooze_of_an_occurrence_that_no_longer_exists_is_dropped_without_a_notification()
    {
        await using ReminderFixture fixture = await ReminderFixture.CreateAsync("2026-12-10T09:00:00Z");
        await fixture.PutAsync("review", Review);
        await fixture.StartAsync();
        await fixture.RunUntilAsync("2026-12-10T09:46:00Z");
        await fixture.Scheduler!.SnoozeAsync(Assert.Single(fixture.Notified), At("2026-12-10T09:51:00Z"), Token);
        await fixture.IdleAsync();

        await fixture.PutAsync("review", Review.Replace("SUMMARY:Review", "SUMMARY:Review\r\nSTATUS:CANCELLED", StringComparison.Ordinal));
        await fixture.RunUntilAsync("2026-12-10T10:00:00Z");

        Assert.Single(fixture.Raised);
        Assert.Equal("fired", fixture.Storage.Connection.ExecuteScalar<string>("SELECT state FROM calendar_alarm"));
    }

    [Fact]
    public async Task Calendars_that_are_not_mine_or_are_hidden_and_cancelled_or_declined_occurrences_are_not_reminded()
    {
        await using ReminderFixture fixture = await ReminderFixture.CreateAsync("2026-12-10T09:00:00Z");
        await fixture.PutAsync("shared", Event("shared", "DTSTART:20261210T100000Z", "DTEND:20261210T110000Z", Alarm("TRIGGER:-PT15M")), ReminderFixture.Shared);
        await fixture.PutAsync("cancelled", Event("cancelled", "DTSTART:20261210T100000Z", "DTEND:20261210T110000Z", "STATUS:CANCELLED\r\n" + Alarm("TRIGGER:-PT15M")));
        await fixture.PutAsync(
            "declined",
            Event(
                "declined",
                "DTSTART:20261210T100000Z",
                "DTEND:20261210T110000Z",
                "ORGANIZER:mailto:boss@example.org\r\nATTENDEE;PARTSTAT=DECLINED:mailto:" + Sync.CalendarTesting.Me + "\r\n" + Alarm("TRIGGER:-PT15M")));
        await fixture.PutAsync("hidden", Event("hidden", "DTSTART:20261210T120000Z", "DTEND:20261210T130000Z", Alarm("TRIGGER:-PT15M")));
        await fixture.StartAsync();
        await fixture.RunUntilAsync("2026-12-10T11:00:00Z");
        Assert.Empty(fixture.Raised);

        await fixture.Directory.SetHiddenAsync(fixture.Calendar(), true, Token);
        await fixture.IdleAsync();
        await fixture.RunUntilAsync("2026-12-10T14:00:00Z");

        Assert.Empty(fixture.Raised);
        Assert.Equal(0, fixture.Count());
    }

    [Fact]
    public async Task With_calendar_reminders_off_nothing_is_scheduled_or_recorded_and_turning_them_on_does_not_notify_the_past()
    {
        await using ReminderFixture fixture = await ReminderFixture.CreateAsync("2026-12-10T09:00:00Z");
        await fixture.PutAsync("review", Review);
        await fixture.PutAsync("later", Event("later", "DTSTART:20261210T120000Z", "DTEND:20261210T130000Z", Alarm("TRIGGER:-PT15M"), summary: "Later"));
        fixture.Settings.Enabled = false;
        await fixture.StartAsync();
        Assert.Equal(0, fixture.Clock.ArmedTimers);

        await fixture.AdvanceAsync(TimeSpan.FromMinutes(50));
        Assert.Empty(fixture.Raised);
        Assert.Equal(0, fixture.Count());

        fixture.Settings.Enabled = true;
        await fixture.IdleAsync();
        Assert.Empty(fixture.Raised);
        Assert.Equal(1, fixture.Count());

        await fixture.RunUntilAsync("2026-12-10T12:00:00Z");
        Assert.Equal(["Later"], fixture.Notified.Select(reminder => reminder.Summary));
    }

    [Fact]
    public async Task A_change_of_the_local_time_zone_moves_the_reminders_of_floating_events_after_a_recalculation()
    {
        await using ReminderFixture fixture = await ReminderFixture.CreateAsync("2026-12-10T00:00:00Z", "Taipei Standard Time");
        await fixture.PutAsync("local", Event("local", "DTSTART:20261210T100000", "DTEND:20261210T110000", Alarm("TRIGGER:-PT15M")));
        await fixture.StartAsync();

        // 台北的上午 9:45 是 01:45Z；時區改成紐約之後是紐約的上午 9:45（14:45Z）
        fixture.Clock.Zone = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
        fixture.Scheduler!.Reevaluate();
        await fixture.IdleAsync();
        await fixture.RunUntilAsync("2026-12-10T16:00:00Z");

        Assert.Equal([At("2026-12-10T09:45:00-05:00")], fixture.Notified.Select(reminder => reminder.TriggerAt));
    }

    [Fact]
    public async Task Records_are_cleared_a_while_after_their_occurrence_ended()
    {
        await using ReminderFixture fixture = await ReminderFixture.CreateAsync("2026-12-10T09:00:00Z");
        await fixture.PutAsync("review", Review);
        await fixture.StartAsync();
        await fixture.RunUntilAsync("2026-12-10T09:50:00Z");
        Assert.Equal(1, fixture.Count());

        fixture.Clock.Jump(TimeSpan.FromDays(31));
        fixture.Scheduler!.Reevaluate();
        await fixture.IdleAsync();

        Assert.Equal(0, fixture.Count());
    }

    [Fact]
    public async Task Removing_the_account_removes_its_reminder_records()
    {
        await using ReminderFixture fixture = await ReminderFixture.CreateAsync("2026-12-10T09:00:00Z");
        await fixture.PutAsync("review", Review);
        await fixture.StartAsync();
        await fixture.RunUntilAsync("2026-12-10T09:50:00Z");
        Assert.Equal(1, fixture.Count());

        fixture.Storage.Connection.Execute("DELETE FROM account WHERE id = @Id", new { Id = fixture.Account.Value });

        Assert.Equal(0, fixture.Count());
    }
}
