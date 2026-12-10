using MailDesk.Core.Calendar;
using MailDesk.Core.Invites;
using MailDesk.Infrastructure.Calendar.Editing;
using static MailDesk.Infrastructure.Tests.Calendar.Editing.EditingSamples;
using static MailDesk.Infrastructure.Tests.Calendar.Editing.EditingTesting;

namespace MailDesk.Infrastructure.Tests.Calendar.Editing;

/// <summary>
/// 與檢視的一致：檢視的每一次發生（展開的識別）都讀得出同樣的時間與標題，包括只寫日期的例外識別與寫成 UTC 的排除日期；
/// 每年的規則沒有月份時以開始的月份整理；原有的與會者不阻擋修改；在有自己的例外的那一次分割。
/// </summary>
public sealed class CalendarEventRoundTripTests
{
    [Fact]
    public void Every_occurrence_the_view_shows_is_read_with_the_same_time_and_title()
    {
        string text = Weekly(extra: ["EXDATE:20261207T140000Z"]).Replace(
            "BEGIN:VEVENT\r\nUID:other@example.org",
            string.Join("\r\n", Event(WeeklyUid, "RECURRENCE-ID;VALUE=DATE:20261123", "DTSTART;TZID=America/New_York:20261123T130000", "DTEND;TZID=America/New_York:20261123T133000", "SUMMARY:By date")) + "\r\nBEGIN:VEVENT\r\nUID:other@example.org",
            StringComparison.Ordinal);

        IReadOnlyList<CalendarOccurrence> occurrences = [.. Occurrences(text, "2026-10-01T00:00:00Z", "2027-01-02T00:00:00Z", "Asia/Taipei").Where(item => item.Uid == WeeklyUid)];

        Assert.Equal(11, occurrences.Count);
        Assert.Contains(occurrences, item => item.Summary == "By date");
        Assert.All(occurrences, occurrence =>
        {
            CalendarEventSnapshot snapshot = Read(text, WeeklyUid, occurrence.RecurrenceId);
            Assert.Equal(occurrence.Start, snapshot.Fields.Start);
            Assert.Equal(occurrence.End, snapshot.Fields.End);
            Assert.Equal(occurrence.Summary, snapshot.Fields.Summary);
            Assert.Equal(occurrence.IsException, snapshot.IsException);
        });
        Assert.Null(CalendarEventEditor.Read(text, WeeklyUid, Zoned("America/New_York", 2026, 12, 7, 9), Context()));
    }

    [Fact]
    public void A_yearly_rule_without_a_month_takes_the_month_of_its_start()
    {
        var fields = new CalendarEventFields
        {
            Start = Day(2026, 12, 15),
            End = Day(2026, 12, 16),
            Recurrence = new CalendarRecurrenceRule { Frequency = CalendarFrequency.Yearly, MonthDay = 15 },
        };

        string text = Readable(CalendarEventEditor.Create(fields, "yearly@maildesk", Context()).Text);
        string plain = Readable(CalendarEventEditor.Create(fields with { Recurrence = new CalendarRecurrenceRule { Frequency = CalendarFrequency.Yearly, Month = 12 } }, "plain@maildesk", Context()).Text);
        (CalendarApplyResult result, CalendarEventUpdate update) = Edit(text, "yearly@maildesk", Day(2026, 12, 15), CalendarEditScope.AllOccurrences, changed => changed with
        {
            Recurrence = new CalendarRecurrenceRule { Frequency = CalendarFrequency.Yearly, NthWeekday = new CalendarNthWeekday(3, DayOfWeek.Tuesday) },
        });

        Assert.Contains("RRULE:FREQ=YEARLY;BYMONTHDAY=15;BYMONTH=12\r\n", text, StringComparison.Ordinal);
        Assert.Equal(12, Read(text, "yearly@maildesk", Day(2026, 12, 15)).Fields.Recurrence!.Month);
        Assert.Contains("RRULE:FREQ=YEARLY\r\n", plain, StringComparison.Ordinal);
        Assert.Contains("RRULE:FREQ=YEARLY;BYDAY=3TU;BYMONTH=12\r\n", Applied(result, update), StringComparison.Ordinal);
        Assert.Equal(
            CalendarApplyStatus.InvalidFields,
            CalendarEventEditor.Create(fields with { Recurrence = new CalendarRecurrenceRule { Frequency = CalendarFrequency.Yearly, Month = 3 } }, "x@maildesk", Context()).Status);
    }

    [Fact]
    public void An_existing_attendee_with_an_address_the_app_would_reject_does_not_block_adding_a_guest()
    {
        string text = Single("ORGANIZER:mailto:me@example.com", "ATTENDEE:mailto:odd address@example.net");

        (CalendarApplyResult result, CalendarEventUpdate update) = Edit(text, "single@example.org", null, CalendarEditScope.AllOccurrences, fields => fields with
        {
            Guests = [.. fields.Guests, new CalendarAttendee(new InvitePerson("Carol", "carol@example.net"), CalendarAttendeeRole.Required, InviteParticipation.NeedsAction)],
        });
        (CalendarApplyResult invalid, _) = Edit(text, "single@example.org", null, CalendarEditScope.AllOccurrences, fields => fields with
        {
            Guests = [.. fields.Guests, new CalendarAttendee(new InvitePerson(null, "another odd@example.net"), CalendarAttendeeRole.Required, InviteParticipation.NeedsAction)],
        });

        string output = Applied(result, update);
        Assert.Contains("ATTENDEE:mailto:odd address@example.net\r\n", output, StringComparison.Ordinal);
        Assert.Equal(CalendarApplyStatus.InvalidFields, invalid.Status);
    }

    [Fact]
    public void Splitting_at_an_occurrence_with_its_own_moved_exception_starts_the_rest_at_its_place_in_the_series()
    {
        string text = Weekly();
        CalendarTime occurrence = Zoned("America/New_York", 2026, 10, 19, 9);
        CalendarEventSnapshot snapshot = Read(text, WeeklyUid, occurrence);
        var update = new CalendarEventUpdate(WeeklyUid, occurrence, CalendarEditScope.ThisAndFollowing, snapshot.Fields, snapshot.Fields with { Location = "Split room" }, snapshot.SeriesStart);

        CalendarSplitResult result = CalendarEventEditor.Split(text, update, "rest@maildesk", Context());

        Assert.Equal(CalendarApplyStatus.Applied, result.Status);
        string original = Readable(result.Original);
        string rest = Readable(result.Remainder);
        Assert.Contains("RRULE:FREQ=WEEKLY;BYDAY=MO;UNTIL=20261019T125959Z\r\n", original, StringComparison.Ordinal);
        Assert.DoesNotContain("RECURRENCE-ID", original, StringComparison.Ordinal);
        Assert.Contains("DTSTART;TZID=America/New_York:20261019T090000\r\n", rest, StringComparison.Ordinal);
        Assert.Contains("RECURRENCE-ID;TZID=America/New_York:20261019T090000\r\nDTSTART;TZID=America/New_York:20261019T110000\r\n", rest, StringComparison.Ordinal);
        List<DateTime> before = Walls(Occurrences(text, "2026-10-01T00:00:00Z", "2027-01-02T00:00:00Z").Where(item => item.Uid == WeeklyUid));
        IReadOnlyList<CalendarOccurrence> later = Occurrences(rest, "2026-10-01T00:00:00Z", "2027-01-02T00:00:00Z");
        Assert.Equal(before, [.. Walls(Occurrences(original, "2026-10-01T00:00:00Z", "2027-01-02T00:00:00Z").Where(item => item.Uid == WeeklyUid)), .. Walls(later)]);
        Assert.Equal("Split room", later.Single(item => item.Summary == "Moved sync").Location);
        Assert.Equal("Room 2", later.Single(item => item.RecurrenceId == Zoned("America/New_York", 2026, 11, 2, 9)).Location);
        Assert.Equal("Split room", later.Single(item => item.RecurrenceId == Zoned("America/New_York", 2026, 11, 9, 9)).Location);
        Assert.Equal(CalendarApplyStatus.AlreadyApplied, CalendarEventEditor.Split(original, update, "rest@maildesk", Context()).Status);
    }
}
