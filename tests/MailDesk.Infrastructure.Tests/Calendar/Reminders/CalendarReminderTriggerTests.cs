using MailDesk.Core.Calendar;
using static MailDesk.Infrastructure.Tests.Calendar.Reminders.ReminderSamples;

namespace MailDesk.Infrastructure.Tests.Calendar.Reminders;

/// <summary>
/// 觸發時刻的計算：相對開始、相對結束與絕對時間；全天的事件以牆上時間計算；名目上的天數跨日光節約時間仍是同一個牆上時間；
/// 重複事件的每一次各自提醒；只處理顯示與音效的提醒、重複只取第一次；一週前的提醒準時通知。
/// </summary>
public sealed class CalendarReminderTriggerTests
{
    [Fact]
    public async Task A_reminder_before_the_start_fires_at_its_trigger_time_and_not_before()
    {
        await using ReminderFixture fixture = await ReminderFixture.CreateAsync("2026-12-10T09:00:00Z");
        await fixture.PutAsync("review", Event("review", "DTSTART:20261210T100000Z", "DTEND:20261210T110000Z", Alarm("TRIGGER:-PT15M")));
        await fixture.StartAsync();

        await fixture.AdvanceAsync(TimeSpan.FromMinutes(44));
        Assert.Empty(fixture.Raised);

        await fixture.AdvanceAsync(TimeSpan.FromMinutes(1));

        CalendarReminder reminder = Assert.Single(fixture.Notified);
        Assert.Equal(At("2026-12-10T09:45:00Z"), reminder.TriggerAt);
        Assert.Equal("review", reminder.Uid);
        Assert.Equal("Review", reminder.Summary);
        Assert.Equal(fixture.Calendar(), reminder.Calendar);
        Assert.Null(reminder.RecurrenceId);
        Assert.Empty(fixture.Raised.Single().Missed);
    }

    [Fact]
    public async Task Triggers_relative_to_the_start_relative_to_the_end_and_at_an_absolute_time_are_all_computed()
    {
        await using ReminderFixture fixture = await ReminderFixture.CreateAsync("2026-12-10T07:00:00Z");
        await fixture.PutAsync(
            "three",
            Event(
                "three",
                "DTSTART:20261210T100000Z",
                "DTEND:20261210T110000Z",
                Alarm("TRIGGER:-PT30M")
                + Alarm("TRIGGER;RELATED=END:-PT5M", action: "AUDIO")
                + Alarm("TRIGGER;VALUE=DATE-TIME:20261210T080000Z")
                + Alarm("TRIGGER;RELATED=START:PT0S")));
        await fixture.StartAsync();

        await fixture.RunUntilAsync("2026-12-10T12:00:00Z");

        Assert.Equal(
            [At("2026-12-10T08:00:00Z"), At("2026-12-10T09:30:00Z"), At("2026-12-10T10:00:00Z"), At("2026-12-10T10:55:00Z")],
            fixture.Notified.Select(reminder => reminder.TriggerAt));
        Assert.All(fixture.Raised, raised => Assert.Empty(raised.Missed));
    }

    [Fact]
    public async Task An_all_day_reminder_at_nine_is_at_nine_on_the_day_the_clocks_change()
    {
        // 紐約 2027 年 3 月 14 日凌晨 2 點日光節約時間開始：那一天只有 23 小時，以確切的時間相加會差一小時
        await using ReminderFixture fixture = await ReminderFixture.CreateAsync("2027-03-13T00:00:00Z", "Eastern Standard Time");
        await fixture.PutAsync(
            "holiday",
            Event("holiday", "DTSTART;VALUE=DATE:20270314", "DTEND;VALUE=DATE:20270315", Alarm("TRIGGER:PT9H") + Alarm("TRIGGER:-PT15H")));
        await fixture.StartAsync();

        await fixture.RunUntilAsync("2027-03-15T00:00:00Z");

        Assert.Equal(
            [At("2027-03-13T09:00:00-05:00"), At("2027-03-14T09:00:00-04:00")],
            fixture.Notified.Select(reminder => reminder.TriggerAt));
        Assert.All(fixture.Notified, reminder => Assert.True(reminder.IsAllDay));
    }

    [Fact]
    public async Task A_day_before_reminder_keeps_the_wall_clock_time_across_the_change_to_daylight_saving_time()
    {
        await using ReminderFixture fixture = await ReminderFixture.CreateAsync("2027-03-13T00:00:00Z", "Eastern Standard Time");
        await fixture.PutAsync(
            "standup",
            Event(
                "standup",
                "DTSTART;TZID=America/New_York:20270315T100000",
                "DTEND;TZID=America/New_York:20270315T103000",
                Alarm("TRIGGER:-P1D")));
        await fixture.StartAsync();

        await fixture.RunUntilAsync("2027-03-15T00:00:00Z");

        // 前一天的上午 10 點（夏令時間），不是開始之前的 24 小時（上午 9 點）
        Assert.Equal(At("2027-03-14T10:00:00-04:00"), Assert.Single(fixture.Notified).TriggerAt);
    }

    [Fact]
    public async Task Every_occurrence_of_a_recurring_event_is_reminded_at_its_own_wall_clock_time_across_the_clock_change()
    {
        await using ReminderFixture fixture = await ReminderFixture.CreateAsync("2027-03-08T00:00:00Z", "Eastern Standard Time");
        await fixture.PutAsync(
            "weekly",
            Event(
                "weekly",
                "DTSTART;TZID=America/New_York:20270308T100000",
                "DTEND;TZID=America/New_York:20270308T110000",
                "RRULE:FREQ=WEEKLY;COUNT=3\r\n" + Alarm("TRIGGER:-PT15M")));
        await fixture.StartAsync();

        await fixture.RunUntilAsync("2027-03-24T00:00:00Z");

        Assert.Equal(
            [At("2027-03-08T09:45:00-05:00"), At("2027-03-15T09:45:00-04:00"), At("2027-03-22T09:45:00-04:00")],
            fixture.Notified.Select(reminder => reminder.TriggerAt));
        Assert.Equal(3, fixture.Notified.Select(reminder => reminder.RecurrenceId).Distinct().Count());
    }

    [Fact]
    public async Task An_exception_uses_its_own_reminders_and_the_other_occurrences_use_the_series()
    {
        const string exception = "BEGIN:VEVENT\r\nUID:daily\r\nRECURRENCE-ID:20261211T100000Z\r\nDTSTAMP:20261201T000000Z\r\nDTSTART:20261211T120000Z\r\nDTEND:20261211T130000Z\r\nSUMMARY:Moved\r\n"
            + "BEGIN:VALARM\r\nACTION:DISPLAY\r\nDESCRIPTION:Reminder\r\nTRIGGER:-PT1H\r\nEND:VALARM\r\nEND:VEVENT\r\n";
        await using ReminderFixture fixture = await ReminderFixture.CreateAsync("2026-12-10T09:00:00Z");
        await fixture.PutAsync(
            "daily",
            Event("daily", "DTSTART:20261210T100000Z", "DTEND:20261210T110000Z", "RRULE:FREQ=DAILY;COUNT=3\r\n" + Alarm("TRIGGER:-PT10M"))
                .Replace("END:VCALENDAR", exception + "END:VCALENDAR", StringComparison.Ordinal));
        await fixture.StartAsync();

        await fixture.RunUntilAsync("2026-12-13T00:00:00Z");

        Assert.Equal(
            [(At("2026-12-10T09:50:00Z"), "Review"), (At("2026-12-11T11:00:00Z"), "Moved"), (At("2026-12-12T09:50:00Z"), "Review")],
            fixture.Notified.Select(reminder => (reminder.TriggerAt, reminder.Summary)));
    }

    [Fact]
    public async Task A_this_and_future_exception_gives_its_time_and_reminders_to_the_later_occurrences()
    {
        // 第二次起改到 12:00、提醒改成一小時前；之後的每一次都依它提醒，與檢視顯示的時間相同
        const string future = "BEGIN:VEVENT\r\nUID:daily\r\nRECURRENCE-ID;RANGE=THISANDFUTURE:20261211T100000Z\r\nDTSTAMP:20261201T000000Z\r\nDTSTART:20261211T120000Z\r\nDTEND:20261211T130000Z\r\nSUMMARY:Moved\r\n"
            + "BEGIN:VALARM\r\nACTION:DISPLAY\r\nDESCRIPTION:Reminder\r\nTRIGGER:-PT1H\r\nEND:VALARM\r\nEND:VEVENT\r\n";
        await using ReminderFixture fixture = await ReminderFixture.CreateAsync("2026-12-10T09:00:00Z");
        await fixture.PutAsync(
            "daily",
            Event("daily", "DTSTART:20261210T100000Z", "DTEND:20261210T110000Z", "RRULE:FREQ=DAILY;COUNT=4\r\n" + Alarm("TRIGGER:-PT10M"))
                .Replace("END:VCALENDAR", future + "END:VCALENDAR", StringComparison.Ordinal));
        await fixture.StartAsync();

        await fixture.RunUntilAsync("2026-12-14T00:00:00Z");

        Assert.Equal(
            [(At("2026-12-10T09:50:00Z"), "Review"), (At("2026-12-11T11:00:00Z"), "Moved"), (At("2026-12-12T11:00:00Z"), "Moved"), (At("2026-12-13T11:00:00Z"), "Moved")],
            fixture.Notified.Select(reminder => (reminder.TriggerAt, reminder.Summary)));
    }

    [Fact]
    public async Task A_this_and_future_exception_without_reminders_silences_the_later_occurrences()
    {
        const string future = "BEGIN:VEVENT\r\nUID:daily\r\nRECURRENCE-ID;RANGE=THISANDFUTURE:20261211T100000Z\r\nDTSTAMP:20261201T000000Z\r\nDTSTART:20261211T100000Z\r\nDTEND:20261211T110000Z\r\nSUMMARY:Quiet\r\nEND:VEVENT\r\n";
        await using ReminderFixture fixture = await ReminderFixture.CreateAsync("2026-12-10T09:00:00Z");
        await fixture.PutAsync(
            "daily",
            Event("daily", "DTSTART:20261210T100000Z", "DTEND:20261210T110000Z", "RRULE:FREQ=DAILY;COUNT=3\r\n" + Alarm("TRIGGER:-PT10M"))
                .Replace("END:VCALENDAR", future + "END:VCALENDAR", StringComparison.Ordinal));
        await fixture.StartAsync();

        await fixture.RunUntilAsync("2026-12-13T00:00:00Z");

        Assert.Equal([At("2026-12-10T09:50:00Z")], fixture.Notified.Select(reminder => reminder.TriggerAt));
    }

    [Fact]
    public async Task Only_display_and_audio_reminders_count_and_a_repeating_reminder_fires_only_its_first_time()
    {
        await using ReminderFixture fixture = await ReminderFixture.CreateAsync("2026-12-10T09:00:00Z");
        await fixture.PutAsync(
            "mixed",
            Event(
                "mixed",
                "DTSTART:20261210T100000Z",
                "DTEND:20261210T110000Z",
                Alarm("TRIGGER:-PT20M", action: "EMAIL", extra: "ATTENDEE:mailto:me@example.com\r\nSUMMARY:Mail\r\n")
                + Alarm("TRIGGER;VALUE=DATE-TIME:19760401T005545Z", action: "NONE")
                + Alarm("TRIGGER:-PT10M", action: "X-UNKNOWN")
                + Alarm("TRIGGER:not-a-duration")
                + Alarm("TRIGGER:-PT5M", extra: "REPEAT:3\r\nDURATION:PT1M\r\n")));
        await fixture.StartAsync();

        await fixture.RunUntilAsync("2026-12-10T12:00:00Z");

        Assert.Equal([At("2026-12-10T09:55:00Z")], fixture.Notified.Select(reminder => reminder.TriggerAt));
    }

    [Fact]
    public async Task A_reminder_a_week_before_the_start_fires_on_time_and_not_as_a_missed_one()
    {
        await using ReminderFixture fixture = await ReminderFixture.CreateAsync("2026-12-10T09:00:00Z");
        await fixture.PutAsync("trip", Event("trip", "DTSTART:20261218T100000Z", "DTEND:20261218T110000Z", Alarm("TRIGGER:-P1W")));
        await fixture.StartAsync();

        await fixture.RunUntilAsync("2026-12-12T00:00:00Z");

        CalendarRemindersDueEventArgs raised = Assert.Single(fixture.Raised);
        Assert.Equal(At("2026-12-11T10:00:00Z"), Assert.Single(raised.Reminders).TriggerAt);
        Assert.Empty(raised.Missed);
    }
}
