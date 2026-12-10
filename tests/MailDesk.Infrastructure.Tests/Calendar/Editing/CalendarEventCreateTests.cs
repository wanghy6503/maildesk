using System.Text;
using MailDesk.Core.Calendar;
using MailDesk.Core.Invites;
using MailDesk.Infrastructure.Calendar.Editing;
using NodaTime;
using static MailDesk.Infrastructure.Tests.Calendar.Editing.EditingTesting;

namespace MailDesk.Infrastructure.Tests.Calendar.Editing;

/// <summary>
/// 新事件的原文：結構與每一行、每個用到的時區都有定義而且定義與時區資料庫一致、全天與浮動、來賓與提醒、
/// 以既有的解析與展開讀回、CRLF 與摺行，以及不合法的值。
/// </summary>
public sealed class CalendarEventCreateTests
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static CalendarEventFields Meeting => new()
    {
        Summary = "Planning, phase 1; draft",
        Location = "Room 3",
        Description = "Line one\nLine two \\ end",
        Start = Zoned("America/New_York", 2026, 12, 15, 9),
        End = Zoned("America/New_York", 2026, 12, 15, 10, 30),
        TimeZone = "America/New_York",
        Guests = [new CalendarAttendee(new InvitePerson("Bob", "bob@example.net"), CalendarAttendeeRole.Required, InviteParticipation.Accepted)],
        Alarms = [new CalendarAlarm(TimeSpan.FromMinutes(-10)), new CalendarAlarm(TimeSpan.FromHours(-1))],
        Recurrence = new CalendarRecurrenceRule { Frequency = CalendarFrequency.Weekly, Weekdays = CalendarWeekdays.Tuesday, Count = 10 },
    };

    [Fact]
    public void A_timed_meeting_is_written_with_every_line_in_order_and_its_zone_definition()
    {
        CalendarApplyResult result = CalendarEventEditor.Create(Meeting, "new@maildesk", Context());

        Assert.Equal(CalendarApplyStatus.Applied, result.Status);
        List<string> lines = [.. LogicalLines(result.Text!).Select(Unfold)];
        int zoneEnd = lines.IndexOf("END:VTIMEZONE");
        Assert.Equal(["BEGIN:VCALENDAR", "VERSION:2.0", "PRODID:" + CalendarEventEditor.ProductId, "CALSCALE:GREGORIAN", "BEGIN:VTIMEZONE", "TZID:America/New_York"], lines[..6]);
        Assert.Equal(
            [
                "BEGIN:VEVENT",
                "UID:new@maildesk",
                "DTSTAMP:" + NowStamp,
                "CREATED:" + NowStamp,
                "SEQUENCE:0",
                "DTSTART;TZID=America/New_York:20261215T090000",
                "DTEND;TZID=America/New_York:20261215T103000",
                "SUMMARY:Planning\\, phase 1\\; draft",
                "LOCATION:Room 3",
                "DESCRIPTION:Line one\\nLine two \\\\ end",
                "TRANSP:OPAQUE",
                "RRULE:FREQ=WEEKLY;BYDAY=TU;COUNT=10",
                "ORGANIZER;CN=Me:mailto:me@example.com",
                "ATTENDEE;CN=Me;ROLE=CHAIR;PARTSTAT=ACCEPTED:mailto:me@example.com",
                "ATTENDEE;CN=Bob;ROLE=REQ-PARTICIPANT;PARTSTAT=NEEDS-ACTION;RSVP=TRUE:mailto:bob@example.net",
                "BEGIN:VALARM",
                "ACTION:DISPLAY",
                "DESCRIPTION:Reminder",
                "TRIGGER:-PT1H",
                "END:VALARM",
                "BEGIN:VALARM",
                "ACTION:DISPLAY",
                "DESCRIPTION:Reminder",
                "TRIGGER:-PT10M",
                "END:VALARM",
                "END:VEVENT",
                "END:VCALENDAR",
            ],
            lines[(zoneEnd + 1)..]);
        Assert.EndsWith("END:VCALENDAR\r\n", result.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("\r\n\r\n", result.Text, StringComparison.Ordinal);
        Assert.Equal(FieldsOrder, result.ChangedFields);
    }

    [Fact]
    public void The_written_event_reads_back_with_the_same_fields_and_occurrences()
    {
        string text = CalendarEventEditor.Create(Meeting, "new@maildesk", Context()).Text!;

        CalendarEventSnapshot snapshot = Read(text, "new@maildesk", Zoned("America/New_York", 2026, 12, 15, 9));
        CalendarEventComponent parsed = Assert.Single(Parsed(text, "new@maildesk").Components);
        IReadOnlyList<CalendarOccurrence> occurrences = Occurrences(text, "2026-12-01T00:00:00Z", "2027-06-01T00:00:00Z");

        Assert.Empty(FieldsDifferences(Meeting with { Guests = snapshot.Fields.Guests }, snapshot.Fields));
        Assert.Equal("Bob", Assert.Single(snapshot.Fields.Guests).Person.Name);
        Assert.Equal(InviteParticipation.NeedsAction, Assert.Single(snapshot.Fields.Guests).Participation);
        Assert.Equal("Planning, phase 1; draft", parsed.Summary);
        Assert.Equal("Line one\nLine two \\ end", parsed.Description);
        Assert.Equal(new InvitePerson("Me", "me@example.com"), parsed.Organizer);
        Assert.Equal(10, occurrences.Count);
        Assert.All(occurrences, occurrence => Assert.Equal(9, occurrence.Start.Instant!.Value.Hour));
        Assert.Equal(new DateTime(2027, 2, 16, 14, 0, 0), occurrences[^1].StartsAt.UtcDateTime);
    }

    [Theory]
    [InlineData("America/New_York", 2026, 2027)]
    [InlineData("Australia/Sydney", 2026, 2029)]
    [InlineData("America/Sao_Paulo", 2015, 2020)]
    [InlineData("Asia/Tehran", 2020, 2024)]
    [InlineData("Africa/Casablanca", 2025, 2027)]
    [InlineData("Asia/Taipei", 2026, 2026)]
    [InlineData("Australia/Lord_Howe", 2026, 2027)]
    public void The_generated_zone_definition_gives_the_database_offsets_when_read_on_its_own(string zone, int fromYear, int toYear)
    {
        var fields = new CalendarEventFields
        {
            Start = Zoned(zone, fromYear, 1, 5, 9),
            End = Zoned(zone, fromYear, 1, 5, 10),
            TimeZone = zone,
            Recurrence = new CalendarRecurrenceRule { Frequency = CalendarFrequency.Daily, Until = Zoned(zone, toYear, 12, 28, 9) },
        };
        string text = CalendarEventEditor.Create(fields, "zone@maildesk", Context()).Text!;

        // 改用時區資料庫不認得的名稱，讀取端只能以檔內的定義解讀
        string renamed = text.Replace(zone, "Somewhere Else", StringComparison.Ordinal);
        DateTimeZone database = DateTimeZoneProviders.Tzdb[zone];
        IReadOnlyList<CalendarOccurrence> occurrences = Occurrences(renamed, $"{fromYear}-01-01T00:00:00Z", $"{toYear + 1}-01-01T00:00:00Z");

        Assert.True(occurrences.Count > 300);
        Assert.All(occurrences, occurrence =>
        {
            ZonedDateTime expected = database.AtLeniently(LocalDateTime.FromDateTime(occurrence.Start.Instant!.Value.DateTime.Date.AddHours(9)));
            Assert.Equal(expected.ToDateTimeOffset(), occurrence.StartsAt);
        });
    }

    [Fact]
    public void Every_zone_used_by_the_new_event_has_a_definition_and_utc_and_floating_need_none()
    {
        string zoned = CalendarEventEditor.Create(Meeting with { Recurrence = null }, "a@maildesk", Context()).Text!;
        string utc = CalendarEventEditor.Create(Meeting with { Recurrence = null, TimeZone = "Etc/UTC", Start = At("2026-12-15T09:00:00Z"), End = At("2026-12-15T10:00:00Z") }, "b@maildesk", Context()).Text!;
        string floating = CalendarEventEditor.Create(Meeting with { Recurrence = null, TimeZone = null, Start = Floating(2026, 12, 15, 9), End = Floating(2026, 12, 15, 10) }, "c@maildesk", Context()).Text!;

        Assert.Contains("TZID:America/New_York\r\n", zoned, StringComparison.Ordinal);
        Assert.Contains("DTSTART:20261215T090000Z\r\n", utc, StringComparison.Ordinal);
        Assert.DoesNotContain("VTIMEZONE", utc, StringComparison.Ordinal);
        Assert.Contains("DTSTART:20261215T090000\r\n", floating, StringComparison.Ordinal);
        Assert.DoesNotContain("VTIMEZONE", floating, StringComparison.Ordinal);
    }

    [Fact]
    public void An_all_day_event_is_written_with_dates_and_without_guests_has_no_organizer()
    {
        var fields = new CalendarEventFields { Summary = "Holiday", Start = Day(2026, 12, 24), End = Day(2026, 12, 26), Transparency = CalendarTransparency.Free };

        string text = CalendarEventEditor.Create(fields, "day@maildesk", Context()).Text!;

        Assert.Contains("DTSTART;VALUE=DATE:20261224\r\nDTEND;VALUE=DATE:20261226\r\n", text, StringComparison.Ordinal);
        Assert.Contains("TRANSP:TRANSPARENT\r\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("ORGANIZER", text, StringComparison.Ordinal);
        Assert.DoesNotContain("VALARM", text, StringComparison.Ordinal);
        Assert.DoesNotContain("VTIMEZONE", text, StringComparison.Ordinal);
        Assert.DoesNotContain("LOCATION", text, StringComparison.Ordinal);
        Assert.Equal(Day(2026, 12, 26), Assert.Single(Parsed(text, "day@maildesk").Components).End);
    }

    [Fact]
    public void Without_alarms_a_placeholder_is_written_only_when_asked()
    {
        var fields = new CalendarEventFields { Start = Day(2026, 12, 24), End = Day(2026, 12, 25) };

        string placeholder = CalendarEventEditor.Create(fields, "day@maildesk", Context(placeholder: true)).Text!;

        Assert.Contains("BEGIN:VALARM\r\nACTION:NONE\r\nTRIGGER;VALUE=DATE-TIME:19760401T005545Z\r\nEND:VALARM\r\n", placeholder, StringComparison.Ordinal);
        Assert.Empty(Read(placeholder, "day@maildesk").Fields.Alarms);
        Assert.True(Read(placeholder, "day@maildesk").AlarmsEditable);
    }

    [Fact]
    public void Long_lines_are_folded_at_75_bytes_without_splitting_characters()
    {
        string summary = string.Concat(Enumerable.Repeat("會議室\U0001F4C5規劃", 12));

        string text = CalendarEventEditor.Create(Meeting with { Summary = summary, Recurrence = null }, "long@maildesk", Context()).Text!;

        Assert.All(text.Split("\r\n"), line => Assert.InRange(StrictUtf8.GetByteCount(line), 0, 75));
        Assert.Equal(summary, Read(text, "long@maildesk").Fields.Summary);
    }

    [Fact]
    public void Invalid_fields_are_refused_and_a_read_only_calendar_is_not_written()
    {
        CalendarEventFields fields = Meeting with { Recurrence = null };

        Assert.Equal(CalendarApplyStatus.InvalidFields, CalendarEventEditor.Create(fields with { End = Zoned("America/New_York", 2026, 12, 15, 8) }, "x@maildesk", Context()).Status);
        Assert.Equal(CalendarApplyStatus.InvalidFields, CalendarEventEditor.Create(fields with { TimeZone = "Nowhere/Zone" }, "x@maildesk", Context()).Status);
        Assert.Equal(CalendarApplyStatus.InvalidFields, CalendarEventEditor.Create(fields with { Start = Day(2026, 12, 15), End = Day(2026, 12, 15) }, "x@maildesk", Context()).Status);
        Assert.Equal(CalendarApplyStatus.InvalidFields, CalendarEventEditor.Create(fields with { Guests = [new CalendarAttendee(new InvitePerson(null, "not an address"), CalendarAttendeeRole.Required, InviteParticipation.NeedsAction)] }, "x@maildesk", Context()).Status);
        Assert.Equal(CalendarApplyStatus.InvalidFields, CalendarEventEditor.Create(fields with { Alarms = [.. Enumerable.Range(1, 6).Select(minutes => new CalendarAlarm(TimeSpan.FromMinutes(-minutes)))] }, "x@maildesk", Context()).Status);
        Assert.Equal(CalendarApplyStatus.InvalidFields, CalendarEventEditor.Create(fields with { Alarms = [new CalendarAlarm(TimeSpan.FromMinutes(5))] }, "x@maildesk", Context()).Status);
        Assert.Equal(CalendarApplyStatus.InvalidFields, CalendarEventEditor.Create(fields with { Recurrence = new CalendarRecurrenceRule { Frequency = CalendarFrequency.Daily, Count = 2, Until = At("2027-01-01T00:00:00Z") } }, "x@maildesk", Context()).Status);
        Assert.Equal(CalendarApplyStatus.InvalidFields, CalendarEventEditor.Create(fields with { Recurrence = new CalendarRecurrenceRule { Frequency = CalendarFrequency.Yearly, Month = 3 } }, "x@maildesk", Context()).Status);
        Assert.Equal(CalendarApplyStatus.InvalidFields, CalendarEventEditor.Create(fields, "x@maildesk", Context() with { Organizer = null }).Status);
        Assert.Equal(CalendarApplyStatus.NotAllowed, CalendarEventEditor.Create(fields, "x@maildesk", Context(writable: false)).Status);
    }

    private static IReadOnlyList<CalendarFieldKind> FieldsOrder =>
        [CalendarFieldKind.Summary, CalendarFieldKind.Location, CalendarFieldKind.Description, CalendarFieldKind.Time, CalendarFieldKind.Transparency, CalendarFieldKind.Guests, CalendarFieldKind.Alarms, CalendarFieldKind.Recurrence];

    /// <summary>以讀出的欄位與預期的欄位比較（時間以時刻、清單以內容）。</summary>
    private static List<string> FieldsDifferences(CalendarEventFields expected, CalendarEventFields actual)
    {
        List<string> differences = [];
        if (expected.Summary != actual.Summary || expected.Location != actual.Location || expected.Description != actual.Description)
        {
            differences.Add("text");
        }

        if (expected.Start != actual.Start || expected.End != actual.End || expected.TimeZone != actual.TimeZone)
        {
            differences.Add("time");
        }

        if (!expected.Alarms.OrderBy(alarm => alarm.Offset).SequenceEqual(actual.Alarms.OrderBy(alarm => alarm.Offset)))
        {
            differences.Add("alarms");
        }

        if (expected.Recurrence != actual.Recurrence)
        {
            differences.Add("rule");
        }

        return differences;
    }
}
