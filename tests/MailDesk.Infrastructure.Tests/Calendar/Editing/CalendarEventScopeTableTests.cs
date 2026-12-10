using MailDesk.Core.Calendar;
using MailDesk.Core.Invites;
using MailDesk.Infrastructure.Calendar.Editing;
using static MailDesk.Infrastructure.Tests.Calendar.Editing.EditingSamples;
using static MailDesk.Infrastructure.Tests.Calendar.Editing.EditingTesting;

namespace MailDesk.Infrastructure.Tests.Calendar.Editing;

/// <summary>
/// 範圍與欄位的對照表：所有的發生與這一次及之後對每一種欄位的修改都寫入、讀回符合、不能表示的內容與其他事件逐字保留；
/// 以 Windows 時區名稱、只有例外的資源與 <c>THISANDFUTURE</c> 的系列的修改。
/// </summary>
public sealed class CalendarEventScopeTableTests
{
    private static readonly CalendarTime November9 = Zoned("America/New_York", 2026, 11, 9, 9);

    private static readonly CalendarTime November16 = Zoned("America/New_York", 2026, 11, 16, 9);

    public static TheoryData<string> Kinds => ["summary", "location", "description", "transparency", "alarms", "guests", "time", "rule"];

    [Theory]
    [MemberData(nameof(Kinds))]
    public void All_occurrences_of_a_series_get_each_kind_of_change(string kind)
    {
        string text = Weekly();

        (CalendarApplyResult result, CalendarEventUpdate update) = Edit(text, WeeklyUid, November9, CalendarEditScope.AllOccurrences, Change(kind));

        string output = Applied(result, update);
        Assert.Equal([KindOf(kind)], result.ChangedFields);
        AssertKept(text, output);
        CalendarTime later = kind == "time" ? Zoned("America/New_York", 2026, 11, 16, 10) : kind == "rule" ? Zoned("America/New_York", 2026, 11, 18, 9) : November16;
        AssertValue(Read(output, WeeklyUid, later).Fields, kind);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void This_and_following_gets_each_kind_of_change_in_the_rest_only(string kind)
    {
        string text = Weekly();
        CalendarEventSnapshot snapshot = Read(text, WeeklyUid, November9);
        var update = new CalendarEventUpdate(WeeklyUid, November9, CalendarEditScope.ThisAndFollowing, snapshot.Fields, Change(kind)(snapshot.Fields), snapshot.SeriesStart);

        CalendarSplitResult result = CalendarEventEditor.Split(text, update, "rest@maildesk", Context());

        Assert.Equal(CalendarApplyStatus.Applied, result.Status);
        Assert.Equal([KindOf(kind)], result.ChangedFields);
        AssertKept(text, Readable(result.Original));
        Readable(result.Remainder);
        Assert.All(Unusual, line => Assert.Contains("\r\n" + line + "\r\n", result.Remainder!, StringComparison.Ordinal));
        CalendarTime first = kind == "time" ? Zoned("America/New_York", 2026, 11, 9, 10) : November9;
        CalendarEventFields rest = Read(result.Remainder!, "rest@maildesk", first).Fields;
        AssertValue(rest, kind);
        CalendarEventFields before = Read(result.Original!, WeeklyUid, Zoned("America/New_York", 2026, 10, 26, 9)).Fields;
        Assert.Equal(snapshot.Fields.Summary, before.Summary);
        Assert.Equal(snapshot.Fields.Location, before.Location);
        Assert.Equal(CalendarApplyStatus.AlreadyApplied, CalendarEventEditor.Split(result.Original!, update, "rest@maildesk", Context()).Status);
    }

    [Fact]
    public void A_series_in_a_windows_zone_keeps_the_windows_name_when_moved_or_given_an_exception()
    {
        string[] zone =
        [
            "BEGIN:VTIMEZONE", "TZID:W. Europe Standard Time", "BEGIN:STANDARD", "DTSTART:16010101T030000", "TZOFFSETFROM:+0200", "TZOFFSETTO:+0100", "RRULE:FREQ=YEARLY;BYDAY=-1SU;BYMONTH=10", "END:STANDARD",
            "BEGIN:DAYLIGHT", "DTSTART:16010101T020000", "TZOFFSETFROM:+0100", "TZOFFSETTO:+0200", "RRULE:FREQ=YEARLY;BYDAY=-1SU;BYMONTH=3", "END:DAYLIGHT", "END:VTIMEZONE",
        ];
        string text = Text([.. zone, .. Event("outlook@example.org", "DTSTART;TZID=W. Europe Standard Time:20261019T090000", "DTEND;TZID=W. Europe Standard Time:20261019T100000", "RRULE:FREQ=WEEKLY;BYDAY=MO", "SUMMARY:Outlook")]);
        CalendarTime november = Zoned("Europe/Berlin", 2026, 11, 2, 9);

        CalendarEventSnapshot snapshot = Read(text, "outlook@example.org", november);
        (CalendarApplyResult moved, CalendarEventUpdate moveUpdate) = Edit(text, "outlook@example.org", november, CalendarEditScope.AllOccurrences, fields => fields with { Start = Zoned("Europe/Berlin", 2026, 11, 2, 10), End = Zoned("Europe/Berlin", 2026, 11, 2, 11) });
        (CalendarApplyResult once, CalendarEventUpdate onceUpdate) = Edit(text, "outlook@example.org", november, CalendarEditScope.ThisOccurrence, fields => fields with { Summary = "Once" });

        Assert.Equal("Europe/Berlin", snapshot.Fields.TimeZone);
        AssertChanged(
            text,
            Applied(moved, moveUpdate),
            ["DTSTART;TZID=W. Europe Standard Time:20261019T090000", "DTEND;TZID=W. Europe Standard Time:20261019T100000", "DTSTAMP:20261201T010000Z"],
            ["DTSTART;TZID=W. Europe Standard Time:20261019T100000", "DTEND;TZID=W. Europe Standard Time:20261019T110000", "DTSTAMP:" + NowStamp, "SEQUENCE:1"]);
        Assert.Contains("RECURRENCE-ID;TZID=W. Europe Standard Time:20261102T090000", Diff(text, Applied(once, onceUpdate)).Added);
    }

    [Fact]
    public void An_exception_in_a_resource_without_its_series_is_edited_as_a_single_event()
    {
        string text = Text(
        [
            .. Event("invited@example.org", "RECURRENCE-ID:20261215T060000Z", "DTSTART:20261215T070000Z", "DTEND:20261215T080000Z", "SUMMARY:Second", "ORGANIZER:mailto:alice@example.net", "ATTENDEE:mailto:me@example.com"),
            .. Event("invited@example.org", "RECURRENCE-ID:20261222T060000Z", "DTSTART:20261222T060000Z", "DTEND:20261222T070000Z", "SUMMARY:Third", "ORGANIZER:mailto:alice@example.net", "ATTENDEE:mailto:me@example.com"),
        ]);

        (CalendarApplyResult result, CalendarEventUpdate update) = Edit(text, "invited@example.org", At("2026-12-22T06:00:00Z"), CalendarEditScope.AllOccurrences, fields => fields with { Alarms = [new CalendarAlarm(TimeSpan.FromMinutes(-10))] });

        string output = Applied(result, update);
        AssertChanged(text, output, [], ["BEGIN:VALARM", "ACTION:DISPLAY", "DESCRIPTION:Reminder", "TRIGGER:-PT10M", "END:VALARM"]);
        Assert.Contains("SUMMARY:Third\r\nORGANIZER:mailto:alice@example.net\r\nATTENDEE:mailto:me@example.com\r\nBEGIN:VALARM", output, StringComparison.Ordinal);
    }

    [Fact]
    public void One_occurrence_after_a_this_and_future_exception_is_based_on_that_exception()
    {
        string text = Text(
        [
            .. Event("range@example.org", "DTSTART:20260706T010000Z", "DTEND:20260706T020000Z", "RRULE:FREQ=WEEKLY", "SUMMARY:Before", "LOCATION:Old"),
            .. Event("range@example.org", "RECURRENCE-ID;RANGE=THISANDFUTURE:20260720T010000Z", "DTSTART:20260720T030000Z", "DTEND:20260720T040000Z", "SUMMARY:After", "LOCATION:New"),
        ]);
        CalendarTime occurrence = At("2026-08-03T01:00:00Z");

        (CalendarApplyResult result, CalendarEventUpdate update) = Edit(text, "range@example.org", occurrence, CalendarEditScope.ThisOccurrence, fields => fields with { Summary = "Only this" });

        string output = Applied(result, update);
        List<string> added = Diff(text, output).Added;
        Assert.Contains("RECURRENCE-ID:20260803T010000Z", added);
        Assert.Contains("DTSTART:20260803T030000Z", added);
        Assert.Contains("LOCATION:New", added);
        Assert.DoesNotContain(added, line => line.Contains("THISANDFUTURE", StringComparison.Ordinal));
        CalendarEventFields fields = Read(output, "range@example.org", occurrence).Fields;
        Assert.Equal(("Only this", "New", At("2026-08-03T03:00:00Z")), (fields.Summary, fields.Location, fields.Start));
        Assert.Equal("After", Read(output, "range@example.org", At("2026-08-10T01:00:00Z")).Fields.Summary);
    }

    [Fact]
    public void All_occurrences_edited_from_after_a_this_and_future_exception_also_change_that_exception()
    {
        string text = Text(
        [
            .. Event("range@example.org", "DTSTART:20260706T010000Z", "DTEND:20260706T020000Z", "RRULE:FREQ=WEEKLY", "SUMMARY:Before", "LOCATION:Old"),
            .. Event("range@example.org", "RECURRENCE-ID;RANGE=THISANDFUTURE:20260720T010000Z", "DTSTART:20260720T030000Z", "DTEND:20260720T040000Z", "SUMMARY:After", "LOCATION:New"),
        ]);

        (CalendarApplyResult result, CalendarEventUpdate update) = Edit(text, "range@example.org", At("2026-08-03T01:00:00Z"), CalendarEditScope.AllOccurrences, fields => fields with { Summary = "Everyone" });

        string output = Applied(result, update);
        Assert.Equal("Everyone", Read(output, "range@example.org", At("2026-07-13T01:00:00Z")).Fields.Summary);
        Assert.Equal("Everyone", Read(output, "range@example.org", At("2026-08-10T01:00:00Z")).Fields.Summary);
        Assert.Contains("RECURRENCE-ID;RANGE=THISANDFUTURE:20260720T010000Z", output, StringComparison.Ordinal);
    }

    private static Func<CalendarEventFields, CalendarEventFields> Change(string kind) => kind switch
    {
        "summary" => fields => fields with { Summary = "New title" },
        "location" => fields => fields with { Location = "Room 9" },
        "description" => fields => fields with { Description = "New notes" },
        "transparency" => fields => fields with { Transparency = CalendarTransparency.Free },
        "alarms" => fields => fields with { Alarms = [new CalendarAlarm(TimeSpan.FromHours(-1))] },
        "guests" => fields => fields with { Guests = [.. fields.Guests, new CalendarAttendee(new InvitePerson("Carol", "carol@example.net"), CalendarAttendeeRole.Optional, InviteParticipation.NeedsAction)] },
        "time" => fields => fields with { Start = CalendarTime.At(fields.Start.Instant!.Value.AddHours(1)), End = CalendarTime.At(fields.End.Instant!.Value.AddHours(1)) },
        _ => fields => fields with { Recurrence = fields.Recurrence! with { Weekdays = CalendarWeekdays.Monday | CalendarWeekdays.Wednesday } },
    };

    private static CalendarFieldKind KindOf(string kind) => kind switch
    {
        "summary" => CalendarFieldKind.Summary,
        "location" => CalendarFieldKind.Location,
        "description" => CalendarFieldKind.Description,
        "transparency" => CalendarFieldKind.Transparency,
        "alarms" => CalendarFieldKind.Alarms,
        "guests" => CalendarFieldKind.Guests,
        "time" => CalendarFieldKind.Time,
        _ => CalendarFieldKind.Recurrence,
    };

    private static void AssertValue(CalendarEventFields fields, string kind)
    {
        switch (kind)
        {
            case "summary":
                Assert.Equal("New title", fields.Summary);
                break;
            case "location":
                Assert.Equal("Room 9", fields.Location);
                break;
            case "description":
                Assert.Equal("New notes", fields.Description);
                break;
            case "transparency":
                Assert.Equal(CalendarTransparency.Free, fields.Transparency);
                break;
            case "alarms":
                Assert.Equal([new CalendarAlarm(TimeSpan.FromHours(-1))], fields.Alarms);
                break;
            case "guests":
                Assert.Contains(fields.Guests, guest => guest.Person.Address == "carol@example.net" && guest.Role == CalendarAttendeeRole.Optional);
                break;
            case "time":
                Assert.Equal(10, fields.Start.Instant!.Value.Hour);
                break;
            default:
                Assert.Equal(CalendarWeekdays.Monday | CalendarWeekdays.Wednesday, fields.Recurrence!.Weekdays);
                break;
        }
    }

    /// <summary>不能表示的內容、日曆的屬性與其他事件逐字保留在輸出中。</summary>
    private static void AssertKept(string text, string output)
    {
        Assert.All(Unusual, line => Assert.Contains("\r\n" + line + "\r\n", output, StringComparison.Ordinal));
        Assert.StartsWith("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//Example Corp//Calendar//EN\r\nX-WR-CALNAME;x-Lower-Case=Mixed:Work\r\n" + string.Join("\r\n", NewYork) + "\r\n", output, StringComparison.Ordinal);
        string other = text[text.LastIndexOf("BEGIN:VEVENT", StringComparison.Ordinal)..];
        Assert.EndsWith(other, output, StringComparison.Ordinal);
    }
}
