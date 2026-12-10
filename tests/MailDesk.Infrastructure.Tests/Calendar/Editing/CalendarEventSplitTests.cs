using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Calendar.Editing;
using static MailDesk.Infrastructure.Tests.Calendar.Editing.EditingSamples;
using static MailDesk.Infrastructure.Tests.Calendar.Editing.EditingTesting;

namespace MailDesk.Infrastructure.Tests.Calendar.Editing;

/// <summary>
/// 這一次及之後：原系列截止在目標之前（<c>UNTIL</c> 是前一刻、<c>COUNT</c> 去掉），剩下的部分是新的 <c>UID</c>、從目標開始、
/// <c>COUNT</c> 是剩下的次數（以展開計算、被排除的也算），之後的例外與排除日期移過去並套用改變的欄位；兩份都帶著用到的時區定義；
/// 兩個系列的發生合起來等於原來的；第一次、多個規則與來賓不能分割；已經截止時是早已套用。
/// </summary>
public sealed class CalendarEventSplitTests
{
    private const string NewUid = "remainder@maildesk";

    private static (CalendarSplitResult Result, CalendarEventUpdate Update) Split(string text, string uid, CalendarTime? occurrence, Func<CalendarEventFields, CalendarEventFields> change, CalendarEditContext? context = null)
    {
        CalendarEventSnapshot snapshot = Read(text, uid, occurrence, context);
        var update = new CalendarEventUpdate(uid, snapshot.Occurrence, CalendarEditScope.ThisAndFollowing, snapshot.Fields, change(snapshot.Fields), snapshot.SeriesStart);
        return (CalendarEventEditor.Split(text, update, NewUid, context ?? Context()), update);
    }

    [Fact]
    public void A_series_with_an_end_date_is_cut_before_the_occurrence_and_the_rest_becomes_a_new_event()
    {
        string text = Weekly();
        CalendarTime occurrence = Zoned("America/New_York", 2026, 11, 16, 9);

        (CalendarSplitResult result, CalendarEventUpdate update) = Split(text, WeeklyUid, occurrence, fields => fields with { Summary = "Later" });

        Assert.Equal(CalendarApplyStatus.Applied, result.Status);
        Assert.Equal([CalendarFieldKind.Summary], result.ChangedFields);
        Readable(result.Original);
        Readable(result.Remainder);
        AssertChanged(
            text,
            result.Original!,
            ["RRULE:FREQ=WEEKLY;BYDAY=MO;UNTIL=20261231T235959Z", "DTSTAMP:20261201T010000Z", "SEQUENCE:2"],
            ["RRULE:FREQ=WEEKLY;BYDAY=MO;UNTIL=20261116T135959Z", "DTSTAMP:" + NowStamp, "SEQUENCE:3"]);
        string remainder = result.Remainder!;
        Assert.StartsWith("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:" + CalendarEventEditor.ProductId + "\r\nCALSCALE:GREGORIAN\r\nBEGIN:VTIMEZONE\r\nTZID:America/New_York\r\n", remainder, StringComparison.Ordinal);
        List<string> lines = [.. LogicalLines(remainder).Select(Unfold)];
        Assert.Contains("UID:" + NewUid, lines);
        Assert.Contains("SEQUENCE:0", lines);
        Assert.Contains("CREATED:" + NowStamp, lines);
        Assert.Contains("DTSTAMP:" + NowStamp, lines);
        Assert.Contains("DTSTART;TZID=America/New_York:20261116T090000", lines);
        Assert.Contains("DTEND;TZID=America/New_York:20261116T100000", lines);
        Assert.Contains("RRULE:FREQ=WEEKLY;BYDAY=MO;UNTIL=20261231T235959Z", lines);
        Assert.Contains("SUMMARY;LANGUAGE=en:Later", lines);
        Assert.DoesNotContain(lines, line => line.StartsWith("EXDATE", StringComparison.Ordinal) || line.StartsWith("RECURRENCE-ID", StringComparison.Ordinal) || line.Contains(WeeklyUid, StringComparison.Ordinal) || line.Contains("other@", StringComparison.Ordinal));
        Assert.All(Unusual, line => Assert.Contains(line, lines));

        List<DateTime> before = Walls(Occurrences(text, "2026-10-01T00:00:00Z", "2027-01-02T00:00:00Z").Where(item => item.Uid == WeeklyUid));
        List<DateTime> first = Walls(Occurrences(result.Original!, "2026-10-01T00:00:00Z", "2027-01-02T00:00:00Z").Where(item => item.Uid == WeeklyUid));
        IReadOnlyList<CalendarOccurrence> rest = Occurrences(remainder, "2026-10-01T00:00:00Z", "2027-01-02T00:00:00Z");
        Assert.Equal(before, [.. first, .. Walls(rest)]);
        Assert.All(rest, item => Assert.Equal("Later", item.Summary));
        Assert.Equal(CalendarApplyStatus.AlreadyApplied, CalendarEventEditor.Split(result.Original!, update, NewUid, Context()).Status);
    }

    [Fact]
    public void A_series_with_a_count_gives_the_rest_the_remaining_count_including_excluded_occurrences()
    {
        string text = Text(
        [
            .. Event("count@example.org", "DTSTART:20261005T130000Z", "DTEND:20261005T140000Z", "RRULE:FREQ=DAILY;COUNT=10", "EXDATE:20261007T130000Z", "SUMMARY:Daily"),
            .. Event("count@example.org", "RECURRENCE-ID:20261009T130000Z", "DTSTART:20261009T150000Z", "DTEND:20261009T160000Z", "SUMMARY:Ninth"),
            .. Event("count@example.org", "RECURRENCE-ID:20261012T130000Z", "DTSTART:20261012T170000Z", "DTEND:20261012T180000Z", "SUMMARY:Twelfth"),
        ]);

        (CalendarSplitResult result, _) = Split(text, "count@example.org", At("2026-10-10T13:00:00Z"), fields => fields with { Location = "Moved" });

        Assert.Equal(CalendarApplyStatus.Applied, result.Status);
        Assert.Contains("RRULE:FREQ=DAILY;UNTIL=20261010T125959Z\r\n", Readable(result.Original), StringComparison.Ordinal);
        Readable(result.Remainder);
        Assert.Contains("RECURRENCE-ID:20261009T130000Z", result.Original!, StringComparison.Ordinal);
        Assert.DoesNotContain("RECURRENCE-ID:20261012T130000Z", result.Original!, StringComparison.Ordinal);
        Assert.Contains("RRULE:FREQ=DAILY;COUNT=5\r\n", result.Remainder!, StringComparison.Ordinal);
        Assert.Contains("RECURRENCE-ID:20261012T130000Z", result.Remainder!, StringComparison.Ordinal);
        Assert.DoesNotContain("EXDATE", result.Remainder!, StringComparison.Ordinal);
        Assert.DoesNotContain("count@example.org", result.Remainder!, StringComparison.Ordinal);
        List<DateTime> before = Utc(Occurrences(text, "2026-10-01T00:00:00Z", "2026-11-01T00:00:00Z"));
        List<DateTime> after = [.. Utc(Occurrences(result.Original!, "2026-10-01T00:00:00Z", "2026-11-01T00:00:00Z")), .. Utc(Occurrences(result.Remainder!, "2026-10-01T00:00:00Z", "2026-11-01T00:00:00Z"))];
        Assert.Equal(before.Order(), after.Order());
        Assert.All(Occurrences(result.Remainder!, "2026-10-01T00:00:00Z", "2026-11-01T00:00:00Z"), item => Assert.Equal("Moved", item.Location));
    }

    [Fact]
    public void Moving_this_and_following_shifts_the_rest_and_its_exceptions_and_exclusions()
    {
        string text = Weekly(extra: ["EXDATE;TZID=America/New_York:20261116T090000"]);
        CalendarTime occurrence = Zoned("America/New_York", 2026, 10, 26, 9);

        (CalendarSplitResult result, CalendarEventUpdate update) = Split(text, WeeklyUid, occurrence, fields => fields with
        {
            Start = Zoned("America/New_York", 2026, 10, 27, 14),
            End = Zoned("America/New_York", 2026, 10, 27, 15),
        });

        Assert.Equal(CalendarApplyStatus.Applied, result.Status);
        List<string> rest = [.. LogicalLines(Readable(result.Remainder)).Select(Unfold)];
        Readable(result.Original);
        Assert.Contains("DTSTART;TZID=America/New_York:20261027T140000", rest);
        Assert.Contains("RRULE:FREQ=WEEKLY;BYDAY=TU;UNTIL=20270102T045959Z", rest);
        Assert.Contains("EXDATE;TZID=America/New_York:20261117T140000", rest);
        Assert.Contains("RECURRENCE-ID;TZID=America/New_York:20261103T140000", rest);
        Assert.Contains("DTSTART;TZID=America/New_York:20261103T140000", rest);
        Assert.Contains("RECURRENCE-ID;TZID=America/New_York:20261019T090000", result.Original!, StringComparison.Ordinal);
        Assert.DoesNotContain("20261102T090000", result.Original!, StringComparison.Ordinal);
        Assert.DoesNotContain("20261116T090000", result.Original!, StringComparison.Ordinal);
        Assert.All(Occurrences(result.Remainder!, "2026-10-01T00:00:00Z", "2027-01-03T00:00:00Z"), item => Assert.Equal((DayOfWeek.Tuesday, 14), (item.Start.Instant!.Value.DayOfWeek, item.Start.Instant!.Value.Hour)));
        Assert.Equal(9, Occurrences(result.Remainder!, "2026-10-01T00:00:00Z", "2027-01-03T00:00:00Z").Count);
        Assert.Equal(CalendarApplyStatus.AlreadyApplied, CalendarEventEditor.Split(result.Original!, update, NewUid, Context()).Status);
    }

    [Fact]
    public void A_series_in_a_zone_defined_in_the_file_carries_that_definition_to_the_rest()
    {
        string text = Text([.. CalendarSamples.CustomizedSouthern, .. Event("custom@example.org", "DTSTART;TZID=Customized Time Zone:20261005T090000", "RRULE:FREQ=WEEKLY", "SUMMARY:Custom")]);
        CalendarTime occurrence = Read(text, "custom@example.org").Fields.Start;
        CalendarTime third = Read(text, "custom@example.org", CalendarTime.At(occurrence.Instant!.Value.AddDays(14))).Fields.Start;

        (CalendarSplitResult result, _) = Split(text, "custom@example.org", third, fields => fields with { Summary = "Later" });

        Assert.Equal(CalendarApplyStatus.Applied, result.Status);
        Assert.Contains(string.Join("\r\n", CalendarSamples.CustomizedSouthern), Readable(result.Remainder), StringComparison.Ordinal);
        Readable(result.Original);
        Assert.Contains("DTSTART;TZID=Customized Time Zone:20261019T090000", result.Remainder!, StringComparison.Ordinal);
        Assert.Contains(string.Join("\r\n", CalendarSamples.CustomizedSouthern), result.Original!, StringComparison.Ordinal);
        Assert.Equal(third, Read(result.Remainder!, NewUid).Fields.Start);
    }

    [Fact]
    public void The_first_occurrence_two_rules_a_single_event_and_a_guest_cannot_be_split()
    {
        string guest = Weekly().Replace("ORGANIZER;CN=Me:mailto:me@example.com", "ORGANIZER:mailto:alice@example.net", StringComparison.Ordinal);
        string twoRules = Single("RRULE:FREQ=WEEKLY;BYDAY=TU", "RRULE:FREQ=WEEKLY;BYDAY=TH");

        Assert.Equal(CalendarApplyStatus.ScopeNotAvailable, Split(Weekly(), WeeklyUid, Zoned("America/New_York", 2026, 10, 5, 9), fields => fields with { Summary = "x" }).Result.Status);
        Assert.Equal(CalendarApplyStatus.ScopeNotAvailable, Split(twoRules, "single@example.org", At("2026-12-17T14:00:00+08:00"), fields => fields with { Summary = "x" }).Result.Status);
        Assert.Equal(CalendarApplyStatus.ScopeNotAvailable, Split(Single(), "single@example.org", null, fields => fields with { Summary = "x" }).Result.Status);
        Assert.Equal(CalendarApplyStatus.ScopeNotAvailable, Split(guest, WeeklyUid, Zoned("America/New_York", 2026, 11, 9, 9), fields => fields with { Alarms = [] }).Result.Status);
    }

    [Fact]
    public void Someone_else_changing_the_occurrence_is_diverged()
    {
        string text = Weekly();
        CalendarTime occurrence = Zoned("America/New_York", 2026, 11, 16, 9);
        CalendarEventSnapshot snapshot = Read(text, WeeklyUid, occurrence);
        var update = new CalendarEventUpdate(WeeklyUid, occurrence, CalendarEditScope.ThisAndFollowing, snapshot.Fields, snapshot.Fields with { Summary = "Later" }, snapshot.SeriesStart);
        string theirs = text.Replace(FoldedSummary, "SUMMARY:Theirs", StringComparison.Ordinal);

        CalendarSplitResult result = CalendarEventEditor.Split(theirs, update, NewUid, Context());

        Assert.Equal(CalendarApplyStatus.Diverged, result.Status);
        Assert.Equal([CalendarFieldKind.Summary], result.DivergedFields);
        Assert.Null(result.Original);
        Assert.Null(result.Remainder);
    }
}
