using System.Text.Json;
using MailDesk.Core.Calendar;
using MailDesk.Core.Invites;
using MailDesk.Infrastructure.Calendar.Writes;

namespace MailDesk.Infrastructure.Tests.Calendar.Writes;

/// <summary>
/// 編輯的意圖內容完整往返：時間的三種形式（確切的時刻保留原時區的位移與秒以下的值）、時區、來賓（名稱、位址、角色、回覆）、
/// 提醒（含正的值）、重複規則的每個部分；五種意圖各自的形式；強制的標記；不是這裡寫出的內容擲出 <see cref="JsonException"/>。
/// </summary>
public sealed class CalendarEditIntentsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 8, 30, 15, 123, TimeSpan.Zero);

    [Fact]
    public void An_edit_with_every_kind_of_value_round_trips()
    {
        var intent = new CalendarEditIntent(
            "series@example.com",
            CalendarTime.At(new DateTimeOffset(2026, 12, 14, 9, 0, 0, TimeSpan.FromHours(8))),
            CalendarEditScope.AllOccurrences,
            Fields(CalendarTime.At(new DateTimeOffset(2026, 12, 14, 9, 0, 0, 500, TimeSpan.FromHours(8))), CalendarTime.At(new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.FromHours(8))), "Asia/Taipei"),
            Fields(CalendarTime.OnDate(new DateOnly(2026, 12, 15)), CalendarTime.OnDate(new DateOnly(2026, 12, 16)), null) with
            {
                Alarms = [new CalendarAlarm(TimeSpan.FromHours(9)), new CalendarAlarm(TimeSpan.FromDays(-1))],
                Recurrence = new CalendarRecurrenceRule
                {
                    Frequency = CalendarFrequency.Yearly,
                    Interval = 2,
                    Month = 12,
                    NthWeekday = new CalendarNthWeekday(-1, DayOfWeek.Friday),
                    Until = CalendarTime.OnDate(new DateOnly(2030, 12, 31)),
                },
            },
            CalendarTime.At(new DateTimeOffset(2026, 12, 7, 9, 0, 0, TimeSpan.FromHours(8))),
            Now,
            Force: true,
            "Standup");

        CalendarEditIntent read = CalendarEditIntents.ReadEdit(CalendarEditIntents.Write(intent));

        AssertSameEdit(intent, read);
        Assert.Equal(TimeSpan.FromHours(8), read.Occurrence!.Value.Instant!.Value.Offset);
        Assert.Equal(500, read.Seen.Start.Instant!.Value.Millisecond);
    }

    [Fact]
    public void Floating_times_weekly_rules_and_counts_round_trip()
    {
        var floating = new DateTime(2026, 12, 14, 9, 30, 0);
        CalendarEventFields fields = Fields(CalendarTime.FloatingAt(floating), CalendarTime.FloatingAt(floating.AddHours(1)), null) with
        {
            Recurrence = new CalendarRecurrenceRule
            {
                Frequency = CalendarFrequency.Weekly,
                Weekdays = CalendarWeekdays.Monday | CalendarWeekdays.Thursday,
                Count = 10,
            },
        };
        var intent = new CalendarDeleteIntent("weekly", CalendarTime.FloatingAt(floating), CalendarEditScope.ThisOccurrence, fields, Now, false, "Gym");

        CalendarDeleteIntent read = CalendarEditIntents.ReadDelete(CalendarEditIntents.Write(intent));

        Assert.Equal((intent.Uid, intent.Occurrence, intent.Scope, intent.Now, intent.Force, intent.Summary), (read.Uid, read.Occurrence, read.Scope, read.Now, read.Force, read.Summary));
        AssertSameFields(fields, read.Seen);
        Assert.Equal(DateTimeKind.Unspecified, read.Seen.Start.Floating!.Value.Kind);
    }

    [Fact]
    public void Create_split_and_restore_keep_their_own_values()
    {
        var create = new CalendarCreateIntent("new@maildesk", "a.ics", "BEGIN:VCALENDAR\r\nEND:VCALENDAR\r\n", Now, "Planning");
        CalendarEventFields seen = Fields(CalendarTime.At(Now), CalendarTime.At(Now.AddHours(1)), "UTC");
        var split = new CalendarSplitIntent("weekly", CalendarTime.At(Now), seen, seen with { Summary = "New" }, CalendarTime.At(Now.AddDays(-14)), Now, false, "Standup", "rest@maildesk", "b.ics", "REMAINDER");
        var restore = new CalendarRestoreIntent(null, "TARGET", "https://dav.example.com/u/me/work/a.ics", Now, false, "Planning");

        Assert.Equal(create, CalendarEditIntents.ReadCreate(CalendarEditIntents.Write(create)));
        CalendarSplitIntent splitRead = CalendarEditIntents.ReadSplit(CalendarEditIntents.Write(split));
        Assert.Equal((split.Uid, split.Occurrence, split.NewUid, split.NewResourceName, split.Remainder, split.SeriesStart), (splitRead.Uid, splitRead.Occurrence, splitRead.NewUid, splitRead.NewResourceName, splitRead.Remainder, splitRead.SeriesStart));
        AssertSameFields(split.Changed, splitRead.Changed);
        Assert.Equal(restore, CalendarEditIntents.ReadRestore(CalendarEditIntents.Write(restore)));
    }

    [Fact]
    public void Overwriting_marks_the_intent_as_forced_and_creates_and_answers_cannot_be_forced()
    {
        CalendarEventFields seen = Fields(CalendarTime.At(Now), CalendarTime.At(Now.AddHours(1)), "UTC");
        string edit = CalendarEditIntents.Write(new CalendarEditIntent("a", null, CalendarEditScope.AllOccurrences, seen, seen with { Summary = "B" }, null, Now, false, "A"));
        string restore = CalendarEditIntents.Write(new CalendarRestoreIntent("x", "y", null, Now, false, "A"));

        Assert.True(CalendarEditIntents.ReadEdit(CalendarEditIntents.WithForce(CalendarIntentKinds.Edit, edit)!).Force);
        Assert.True(CalendarEditIntents.ReadRestore(CalendarEditIntents.WithForce(CalendarIntentKinds.Restore, restore)!).Force);
        Assert.Null(CalendarEditIntents.WithForce(CalendarIntentKinds.Create, edit));
        Assert.Null(CalendarEditIntents.WithForce(CalendarIntentKinds.Answer, edit));
        Assert.Equal("A", CalendarEditIntents.SummaryOf(CalendarIntentKinds.Edit, edit));
        Assert.Equal(string.Empty, CalendarEditIntents.SummaryOf(CalendarIntentKinds.Edit, "{"));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"uid\":\"a\",\"scope\":\"allOccurrences\",\"now\":\"2026-12-10T00:00:00+00:00\"}")]
    [InlineData("{\"uid\":\"a\",\"scope\":\"sometimes\",\"now\":\"2026-12-10T00:00:00+00:00\"}")]
    [InlineData("{\"uid\":\"a\",\"scope\":\"allOccurrences\",\"now\":\"2026-12-10T00:00:00+00:00\",\"seen\":{\"start\":\"X:1\",\"end\":\"D:2026-12-11\"},\"changed\":{\"start\":\"D:2026-12-10\",\"end\":\"D:2026-12-11\"}}")]
    [InlineData("not json")]
    public void Content_that_was_not_written_here_cannot_be_read(string json) =>
        Assert.ThrowsAny<JsonException>(() => CalendarEditIntents.ReadEdit(json));

    private static CalendarEventFields Fields(CalendarTime start, CalendarTime end, string? zone) => new()
    {
        Summary = "Standup",
        Location = "Room 1",
        Description = "Line one\nLine two",
        Start = start,
        End = end,
        TimeZone = zone,
        Transparency = CalendarTransparency.Free,
        Guests =
        [
            new CalendarAttendee(new InvitePerson("Guest", "guest@example.org"), CalendarAttendeeRole.Optional, InviteParticipation.Tentative),
            new CalendarAttendee(new InvitePerson(null, "other@example.org"), CalendarAttendeeRole.Required, InviteParticipation.NeedsAction),
        ],
        Alarms = [new CalendarAlarm(TimeSpan.FromMinutes(-10))],
    };

    private static void AssertSameEdit(CalendarEditIntent expected, CalendarEditIntent actual)
    {
        Assert.Equal((expected.Uid, expected.Occurrence, expected.Scope, expected.SeriesStart, expected.Now, expected.Force, expected.Summary), (actual.Uid, actual.Occurrence, actual.Scope, actual.SeriesStart, actual.Now, actual.Force, actual.Summary));
        AssertSameFields(expected.Seen, actual.Seen);
        AssertSameFields(expected.Changed, actual.Changed);
    }

    private static void AssertSameFields(CalendarEventFields expected, CalendarEventFields actual)
    {
        Assert.Equal(
            (expected.Summary, expected.Location, expected.Description, expected.Start, expected.End, expected.TimeZone, expected.Transparency, expected.Recurrence),
            (actual.Summary, actual.Location, actual.Description, actual.Start, actual.End, actual.TimeZone, actual.Transparency, actual.Recurrence));
        Assert.Equal(expected.Start.Instant?.Offset, actual.Start.Instant?.Offset);
        Assert.Equal(expected.Guests, actual.Guests);
        Assert.Equal(expected.Alarms, actual.Alarms);
    }
}
