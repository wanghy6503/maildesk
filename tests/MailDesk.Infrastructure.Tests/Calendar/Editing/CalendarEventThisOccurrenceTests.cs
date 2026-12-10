using MailDesk.Core.Calendar;
using MailDesk.Core.Invites;
using MailDesk.Infrastructure.Calendar.Editing;
using static MailDesk.Infrastructure.Tests.Calendar.Editing.EditingSamples;
using static MailDesk.Infrastructure.Tests.Calendar.Editing.EditingTesting;

namespace MailDesk.Infrastructure.Tests.Calendar.Editing;

/// <summary>
/// 只有這一次：每種欄位在已有的例外（沒有移動過與移動過的）上只改動那幾行，在沒有例外的那一次新增例外
/// （以系列為基礎、去掉規則與日期清單、<c>RECURRENCE-ID</c> 寫成系列的形式）；其他行逐字相同、重新套用是早已套用、展開讀回符合預期。
/// </summary>
public sealed class CalendarEventThisOccurrenceTests
{
    private static readonly CalendarTime Moved = Zoned("America/New_York", 2026, 10, 19, 9);

    private static readonly CalendarTime Unmoved = Zoned("America/New_York", 2026, 11, 2, 9);

    private static readonly CalendarTime Plain = Zoned("America/New_York", 2026, 11, 9, 9);

    public static TheoryData<string> Kinds => ["summary", "location", "description", "transparency", "alarms", "guests", "time"];

    [Theory]
    [MemberData(nameof(Kinds))]
    public void A_moved_exception_changes_only_the_lines_of_the_field(string kind)
    {
        string text = Weekly();

        (CalendarApplyResult result, CalendarEventUpdate update) = Edit(text, WeeklyUid, Moved, CalendarEditScope.ThisOccurrence, Change(kind));

        string output = Applied(result, update);
        (string[] removed, string[] added) = Expected(kind, existing: "Moved sync", hasAlarm: false, hasTransparency: false, time: ("20261019T110000", "20261019T120000"));
        AssertChanged(text, output, removed, added);
        Assert.Equal([KindOf(kind)], result.ChangedFields);
        AssertOccurrence(output, Moved, kind);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void An_unmoved_exception_changes_only_the_lines_of_the_field(string kind)
    {
        string text = Weekly();

        (CalendarApplyResult result, CalendarEventUpdate update) = Edit(text, WeeklyUid, Unmoved, CalendarEditScope.ThisOccurrence, Change(kind));

        string output = Applied(result, update);
        (string[] removed, string[] added) = Expected(kind, existing: FoldedSummary, hasAlarm: false, hasTransparency: false, time: ("20261102T090000", "20261102T100000"));
        AssertChanged(text, output, removed, added);
        AssertOccurrence(output, Unmoved, kind);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void An_occurrence_without_an_exception_gets_a_new_one_based_on_the_series(string kind)
    {
        string text = Weekly();

        (CalendarApplyResult result, CalendarEventUpdate update) = Edit(text, WeeklyUid, Plain, CalendarEditScope.ThisOccurrence, Change(kind));

        string output = Applied(result, update);
        (List<string> removed, List<string> added) = Diff(text, output);
        Assert.Empty(removed);
        Assert.Single(added, line => line == "BEGIN:VEVENT");
        Assert.Single(added, line => line == "END:VEVENT");
        Assert.Contains("RECURRENCE-ID;TZID=America/New_York:20261109T090000", added);
        Assert.DoesNotContain(added, line => line.StartsWith("RRULE", StringComparison.Ordinal) || line.StartsWith("EXDATE", StringComparison.Ordinal));
        bool visible = kind is not ("alarms" or "transparency");
        Assert.Contains(visible ? "SEQUENCE:3" : "SEQUENCE:2", added);
        Assert.Contains("DTSTAMP:" + NowStamp, added);
        Assert.All(Unusual, line => Assert.Contains(line, added));
        Assert.All(Meeting, line => Assert.Contains(line, added));
        if (kind != "time")
        {
            Assert.Contains("DTSTART;TZID=America/New_York:20261109T090000", added);
            Assert.Contains("DTEND;TZID=America/New_York:20261109T100000", added);
        }

        // 新的例外放在同一個 UID 的最後一個事件之後、其他事件之前
        List<string> lines = [.. LogicalLines(output).Select(Unfold)];
        Assert.True(lines.IndexOf("RECURRENCE-ID;TZID=America/New_York:20261102T090000") < lines.IndexOf("RECURRENCE-ID;TZID=America/New_York:20261109T090000"));
        Assert.True(lines.IndexOf("RECURRENCE-ID;TZID=America/New_York:20261109T090000") < lines.IndexOf("UID:other@example.org"));
        AssertOccurrence(output, Plain, kind);
    }

    [Fact]
    public void Changing_the_rule_is_not_available_for_one_occurrence()
    {
        (CalendarApplyResult result, _) = Edit(Weekly(), WeeklyUid, Plain, CalendarEditScope.ThisOccurrence, fields => fields with { Recurrence = fields.Recurrence! with { Interval = 2 } });

        Assert.Equal(CalendarApplyStatus.ScopeNotAvailable, result.Status);
        Assert.Null(result.Text);
    }

    [Theory]
    [InlineData("DTSTART;VALUE=DATE:20261224", "RECURRENCE-ID;VALUE=DATE:20270124")]
    [InlineData("DTSTART:20261224T090000Z", "RECURRENCE-ID:20270124T090000Z")]
    [InlineData("DTSTART:20261224T090000", "RECURRENCE-ID:20270124T090000")]
    [InlineData("DTSTART;TZID=\"(UTC+08:00) Taipei\":20261224T090000", "RECURRENCE-ID;TZID=\"(UTC+08:00) Taipei\":20270124T090000")]
    public void A_new_exception_identifies_its_occurrence_in_the_form_of_the_series_start(string start, string identifier)
    {
        string text = Text([.. CalendarSamples.OutlookTaipei, .. Event("monthly@example.org", start, "RRULE:FREQ=MONTHLY", "SUMMARY:Monthly")]);
        CalendarTime occurrence = Read(text, "monthly@example.org").Fields.Start.Kind switch
        {
            CalendarTimeKind.Date => Day(2027, 1, 24),
            CalendarTimeKind.Floating => Floating(2027, 1, 24, 9),
            _ => start.Contains("Taipei", StringComparison.Ordinal) ? At("2027-01-24T09:00:00+08:00") : At("2027-01-24T09:00:00Z"),
        };

        (CalendarApplyResult result, CalendarEventUpdate update) = Edit(text, "monthly@example.org", occurrence, CalendarEditScope.ThisOccurrence, fields => fields with { Summary = "Only January" });

        string output = Applied(result, update);
        Assert.Contains(identifier, Diff(text, output).Added);
        CalendarEventComponent exception = Assert.Single(Parsed(output, "monthly@example.org").Components, component => component.RecurrenceId is not null);
        Assert.Equal("Only January", exception.Summary);
        Assert.Equal(occurrence, exception.Start);
    }

    [Fact]
    public void Moving_one_occurrence_of_an_all_day_series_keeps_dates()
    {
        string text = Text(Event("days@example.org", "DTSTART;VALUE=DATE:20261224", "DTEND;VALUE=DATE:20261225", "RRULE:FREQ=WEEKLY;COUNT=4"));

        (CalendarApplyResult result, CalendarEventUpdate update) = Edit(text, "days@example.org", Day(2026, 12, 31), CalendarEditScope.ThisOccurrence, fields => fields with { Start = Day(2027, 1, 2), End = Day(2027, 1, 4) });

        string output = Applied(result, update);
        Assert.Equal([W(2026, 12, 24), W(2027, 1, 2), W(2027, 1, 7), W(2027, 1, 14)], Walls(Occurrences(output, "2026-12-01T00:00:00Z", "2027-02-01T00:00:00Z")));
        Assert.Contains("DTEND;VALUE=DATE:20270104", Diff(text, output).Added);
    }

    [Fact]
    public void Changing_one_occurrence_to_another_zone_carries_the_new_zone_definition()
    {
        string text = Weekly();

        (CalendarApplyResult result, CalendarEventUpdate update) = Edit(
            text,
            WeeklyUid,
            Plain,
            CalendarEditScope.ThisOccurrence,
            fields => fields with { Start = Zoned("Europe/London", 2026, 11, 9, 15), End = Zoned("Europe/London", 2026, 11, 9, 16), TimeZone = "Europe/London" });

        string output = Applied(result, update);
        List<string> added = Diff(text, output).Added;
        Assert.Contains("DTSTART;TZID=Europe/London:20261109T150000", added);
        Assert.Contains("RECURRENCE-ID;TZID=America/New_York:20261109T090000", added);
        Assert.Contains("TZID:Europe/London", added);
        Assert.Equal(At("2026-11-09T15:00:00Z"), Read(output, WeeklyUid, Plain).Fields.Start);
    }

    private const string FoldedSummaryUnfolded = "SUMMARY;LANGUAGE=en:Weekly sync with a summary that is long enough to have been folded by the server";

    private static Func<CalendarEventFields, CalendarEventFields> Change(string kind) => kind switch
    {
        "summary" => fields => fields with { Summary = "New title" },
        "location" => fields => fields with { Location = "Room 9" },
        "description" => fields => fields with { Description = "Changed\nnotes, again" },
        "transparency" => fields => fields with { Transparency = CalendarTransparency.Free },
        "alarms" => fields => fields with { Alarms = [new CalendarAlarm(TimeSpan.FromMinutes(-30))] },
        "guests" => fields => fields with { Guests = [.. fields.Guests, new CalendarAttendee(new InvitePerson("Carol", "carol@example.net"), CalendarAttendeeRole.Optional, InviteParticipation.NeedsAction)] },
        _ => fields => fields with
        {
            Start = Zoned("America/New_York", WallDay(fields).Year, WallDay(fields).Month, WallDay(fields).Day, 13),
            End = Zoned("America/New_York", WallDay(fields).Year, WallDay(fields).Month, WallDay(fields).Day, 14, 30),
        },
    };

    private static DateTime WallDay(CalendarEventFields fields) => fields.Start.Instant!.Value.DateTime;

    private static CalendarFieldKind KindOf(string kind) => kind switch
    {
        "summary" => CalendarFieldKind.Summary,
        "location" => CalendarFieldKind.Location,
        "description" => CalendarFieldKind.Description,
        "transparency" => CalendarFieldKind.Transparency,
        "alarms" => CalendarFieldKind.Alarms,
        "guests" => CalendarFieldKind.Guests,
        _ => CalendarFieldKind.Time,
    };

    /// <summary>已有的例外中預期去掉與加入的行：欄位的行，加上主辦人的修改的序號與時間戳記（只改提醒或顯示為時只有時間戳記）。</summary>
    private static (string[] Removed, string[] Added) Expected(string kind, string existing, bool hasAlarm, bool hasTransparency, (string Start, string End) time)
    {
        string[] stampRemoved = kind is "alarms" or "transparency" ? ["DTSTAMP:20261201T010000Z"] : ["DTSTAMP:20261201T010000Z", "SEQUENCE:2"];
        string[] stampAdded = kind is "alarms" or "transparency" ? ["DTSTAMP:" + NowStamp] : ["DTSTAMP:" + NowStamp, "SEQUENCE:3"];
        string[] removed;
        string[] added;
        switch (kind)
        {
            case "summary" when existing.StartsWith("SUMMARY", StringComparison.Ordinal):
                removed = [Unfold(existing)];
                added = ["SUMMARY;LANGUAGE=en:New title"];
                break;
            case "summary":
                removed = ["SUMMARY:" + existing];
                added = ["SUMMARY:New title"];
                break;
            case "location":
                removed = ["LOCATION:" + (existing == "Moved sync" ? "Room 1" : "Room 2")];
                added = ["LOCATION:Room 9"];
                break;
            case "description":
                removed = ["DESCRIPTION:Agenda\\nItem one\\, item two"];
                added = ["DESCRIPTION:Changed\\nnotes\\, again"];
                break;
            case "transparency":
                removed = hasTransparency ? ["TRANSP:OPAQUE"] : [];
                added = ["TRANSP:TRANSPARENT"];
                break;
            case "alarms":
                removed = hasAlarm ? ["BEGIN:VALARM", "ACTION:DISPLAY", "DESCRIPTION:Reminder", TenMinutes, "END:VALARM"] : [];
                added = ["BEGIN:VALARM", "ACTION:DISPLAY", "DESCRIPTION:Reminder", "TRIGGER:-PT30M", "END:VALARM"];
                break;
            case "guests":
                removed = [];
                added = ["ATTENDEE;CN=Carol;ROLE=OPT-PARTICIPANT;PARTSTAT=NEEDS-ACTION;RSVP=TRUE:mailto:carol@example.net"];
                break;
            default:
                removed = [$"DTSTART;TZID=America/New_York:{time.Start}", $"DTEND;TZID=America/New_York:{time.End}"];
                added = [$"DTSTART;TZID=America/New_York:{time.Start[..9]}130000", $"DTEND;TZID=America/New_York:{time.End[..9]}143000"];
                break;
        }

        return ([.. removed, .. stampRemoved], [.. added, .. stampAdded]);
    }

    /// <summary>展開讀回：那一次有改成的值，其他的發生不變。</summary>
    private static void AssertOccurrence(string output, CalendarTime occurrence, string kind)
    {
        IReadOnlyList<CalendarOccurrence> occurrences = Occurrences(output, "2026-10-01T00:00:00Z", "2026-12-01T00:00:00Z");
        CalendarOccurrence target = Assert.Single(occurrences, item => item.RecurrenceId == occurrence);
        CalendarOccurrence other = Assert.Single(occurrences, item => item.RecurrenceId == Zoned("America/New_York", 2026, 11, 16, 9));
        Assert.Equal(FoldedSummaryUnfolded[(FoldedSummaryUnfolded.IndexOf(':', StringComparison.Ordinal) + 1)..], other.Summary);
        Assert.Equal(Zoned("America/New_York", 2026, 11, 16, 9), other.Start);
        switch (kind)
        {
            case "summary":
                Assert.Equal("New title", target.Summary);
                break;
            case "location":
                Assert.Equal("Room 9", target.Location);
                break;
            case "transparency":
                Assert.Equal(CalendarTransparency.Free, target.Transparency);
                break;
            case "time":
                Assert.Equal(13, target.Start.Instant!.Value.Hour);
                Assert.Equal(TimeSpan.FromMinutes(90), target.End.Instant!.Value - target.Start.Instant!.Value);
                break;
        }

        Assert.Equal(12, Occurrences(output, "2026-10-01T00:00:00Z", "2027-01-01T00:00:00Z").Count(item => item.Uid == WeeklyUid));
    }
}
