using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Calendar.Editing;
using static MailDesk.Infrastructure.Tests.Calendar.Editing.EditingSamples;
using static MailDesk.Infrastructure.Tests.Calendar.Editing.EditingTesting;

namespace MailDesk.Infrastructure.Tests.Calendar.Editing;

/// <summary>
/// 刪除：整個事件刪除資源（資源中還有其他事件時只去掉這個事件）；只有這一次加入 <c>EXDATE</c>、去掉那個 <c>RDATE</c> 或那一次的例外；
/// 這一次及之後截止系列；他人修改之後才刪除是已分歧；已經刪除是早已套用；來賓只能刪除整個事件；收到取消時從來賓的副本移除。
/// </summary>
public sealed class CalendarEventDeleteTests
{
    private static CalendarApplyResult Delete(string text, string uid, CalendarTime? occurrence, CalendarEditScope scope, CalendarEditContext? context = null) =>
        CalendarEventEditor.Delete(text, uid, occurrence, scope, Read(text, uid, occurrence, context).Fields, context ?? Context());

    [Fact]
    public void A_single_event_deletes_the_resource()
    {
        CalendarApplyResult result = Delete(Single(), "single@example.org", null, CalendarEditScope.ThisOccurrence);

        Assert.Equal(CalendarApplyStatus.Applied, result.Status);
        Assert.True(result.DeletesResource);
        Assert.Null(result.Text);
    }

    [Fact]
    public void All_occurrences_of_a_series_in_a_resource_with_another_event_remove_only_that_event()
    {
        string text = Weekly();

        CalendarApplyResult result = Delete(text, WeeklyUid, Zoned("America/New_York", 2026, 11, 9, 9), CalendarEditScope.AllOccurrences);

        Assert.Equal(CalendarApplyStatus.Applied, result.Status);
        Assert.False(result.DeletesResource);
        Assert.DoesNotContain(WeeklyUid, Readable(result.Text), StringComparison.Ordinal);
        Assert.Contains("UID:other@example.org", result.Text!, StringComparison.Ordinal);
        Assert.Contains("X-WR-CALNAME;x-Lower-Case=Mixed:Work", result.Text!, StringComparison.Ordinal);
    }

    [Fact]
    public void One_occurrence_is_excluded_in_the_form_of_the_series_start()
    {
        string text = Weekly();
        CalendarTime occurrence = Zoned("America/New_York", 2026, 11, 9, 9);

        CalendarApplyResult result = Delete(text, WeeklyUid, occurrence, CalendarEditScope.ThisOccurrence);

        Assert.Equal(CalendarApplyStatus.Applied, result.Status);
        AssertChanged(text, Readable(result.Text), ["DTSTAMP:20261201T010000Z", "SEQUENCE:2"], ["EXDATE;TZID=America/New_York:20261109T090000", "DTSTAMP:" + NowStamp, "SEQUENCE:3"]);
        Assert.DoesNotContain(Occurrences(result.Text!, "2026-11-01T00:00:00Z", "2026-11-20T00:00:00Z"), item => item.RecurrenceId == occurrence);
        Assert.Equal(CalendarApplyStatus.AlreadyApplied, CalendarEventEditor.Delete(result.Text!, WeeklyUid, occurrence, CalendarEditScope.ThisOccurrence, Read(text, WeeklyUid, occurrence).Fields, Context()).Status);
    }

    [Fact]
    public void An_occurrence_with_an_exception_is_excluded_and_its_exception_removed()
    {
        string text = Weekly();
        CalendarTime occurrence = Zoned("America/New_York", 2026, 10, 19, 9);

        CalendarApplyResult result = Delete(text, WeeklyUid, occurrence, CalendarEditScope.ThisOccurrence);

        Assert.Equal(CalendarApplyStatus.Applied, result.Status);
        Assert.DoesNotContain("RECURRENCE-ID;TZID=America/New_York:20261019T090000", Readable(result.Text), StringComparison.Ordinal);
        Assert.Contains("\r\nEXDATE;TZID=America/New_York:20261019T090000\r\n", result.Text!, StringComparison.Ordinal);
        Assert.Contains("RECURRENCE-ID;TZID=America/New_York:20261102T090000", result.Text!, StringComparison.Ordinal);
        Assert.DoesNotContain(Occurrences(result.Text!, "2026-10-01T00:00:00Z", "2026-11-01T00:00:00Z"), item => item.Summary == "Moved sync");
    }

    [Fact]
    public void An_occurrence_from_an_extra_date_removes_that_date_without_excluding_it()
    {
        string text = Text(Event("dates@example.org", "DTSTART:20261005T130000Z", "RRULE:FREQ=WEEKLY;COUNT=3", "RDATE:20261007T130000Z,20261009T130000Z"));

        CalendarApplyResult result = Delete(text, "dates@example.org", At("2026-10-07T13:00:00Z"), CalendarEditScope.ThisOccurrence);

        Assert.Equal(CalendarApplyStatus.Applied, result.Status);
        AssertChanged(text, Readable(result.Text), ["RDATE:20261007T130000Z,20261009T130000Z", "DTSTAMP:20261201T010000Z"], ["RDATE:20261009T130000Z", "DTSTAMP:" + NowStamp, "SEQUENCE:1"]);
        Assert.Equal([W(2026, 10, 5, 13), W(2026, 10, 9, 13), W(2026, 10, 12, 13), W(2026, 10, 19, 13)], Walls(Occurrences(result.Text!, "2026-10-01T00:00:00Z", "2026-11-01T00:00:00Z")));
    }

    [Fact]
    public void An_extra_date_that_the_rule_also_produces_is_removed_and_excluded()
    {
        string text = Text(Event("dates@example.org", "DTSTART:20261005T130000Z", "RRULE:FREQ=WEEKLY;COUNT=3", "RDATE:20261012T130000Z"));

        CalendarApplyResult result = Delete(text, "dates@example.org", At("2026-10-12T13:00:00Z"), CalendarEditScope.ThisOccurrence);

        Assert.DoesNotContain("RDATE", Readable(result.Text), StringComparison.Ordinal);
        Assert.Contains("EXDATE:20261012T130000Z", result.Text!, StringComparison.Ordinal);
        Assert.Equal([W(2026, 10, 5, 13), W(2026, 10, 19, 13)], Walls(Occurrences(result.Text!, "2026-10-01T00:00:00Z", "2026-11-01T00:00:00Z")));
    }

    [Fact]
    public void This_and_following_ends_the_series_before_the_occurrence_and_drops_later_exceptions_and_exclusions()
    {
        string text = Weekly(extra: ["EXDATE;TZID=America/New_York:20261116T090000"]);
        CalendarTime occurrence = Zoned("America/New_York", 2026, 11, 2, 9);

        CalendarApplyResult result = Delete(text, WeeklyUid, occurrence, CalendarEditScope.ThisAndFollowing);

        Assert.Equal(CalendarApplyStatus.Applied, result.Status);
        Assert.Contains("RRULE:FREQ=WEEKLY;BYDAY=MO;UNTIL=20261102T135959Z\r\n", Readable(result.Text), StringComparison.Ordinal);
        Assert.DoesNotContain("RECURRENCE-ID;TZID=America/New_York:20261102T090000", result.Text!, StringComparison.Ordinal);
        Assert.DoesNotContain("20261116T090000", result.Text!, StringComparison.Ordinal);
        Assert.Contains("EXDATE;TZID=America/New_York:20261012T090000", result.Text!, StringComparison.Ordinal);
        Assert.Equal(
            [W(2026, 10, 5, 9), W(2026, 10, 19, 11), W(2026, 10, 26, 9)],
            Walls(Occurrences(result.Text!, "2026-10-01T00:00:00Z", "2027-01-01T00:00:00Z").Where(item => item.Uid == WeeklyUid)));
        Assert.Equal(CalendarApplyStatus.AlreadyApplied, CalendarEventEditor.Delete(result.Text!, WeeklyUid, occurrence, CalendarEditScope.ThisAndFollowing, Read(text, WeeklyUid, occurrence).Fields, Context()).Status);
    }

    [Fact]
    public void This_and_following_removes_the_count_and_is_not_available_for_the_first_occurrence()
    {
        string text = Text(Event("count@example.org", "DTSTART;VALUE=DATE:20261201", "RRULE:FREQ=DAILY;COUNT=10;INTERVAL=1"));

        CalendarApplyResult result = Delete(text, "count@example.org", Day(2026, 12, 4), CalendarEditScope.ThisAndFollowing);
        CalendarApplyResult first = Delete(text, "count@example.org", Day(2026, 12, 1), CalendarEditScope.ThisAndFollowing);

        Assert.Contains("RRULE:FREQ=DAILY;INTERVAL=1;UNTIL=20261203\r\n", Readable(result.Text), StringComparison.Ordinal);
        Assert.Equal(3, Occurrences(result.Text!, "2026-11-01T00:00:00Z", "2027-01-01T00:00:00Z").Count);
        Assert.Equal(CalendarApplyStatus.ScopeNotAvailable, first.Status);
    }

    [Fact]
    public void Deleting_after_someone_else_changed_the_event_is_diverged_unless_overwriting()
    {
        string text = Weekly();
        CalendarTime occurrence = Zoned("America/New_York", 2026, 11, 9, 9);
        CalendarEventFields seen = Read(text, WeeklyUid, occurrence).Fields;
        string theirs = text.Replace("LOCATION:Room 1\r\nDESCRIPTION", "LOCATION:Their room\r\nDESCRIPTION", StringComparison.Ordinal);

        CalendarApplyResult diverged = CalendarEventEditor.Delete(theirs, WeeklyUid, occurrence, CalendarEditScope.ThisOccurrence, seen, Context());
        CalendarApplyResult whole = CalendarEventEditor.Delete(theirs, WeeklyUid, occurrence, CalendarEditScope.AllOccurrences, seen, Context());
        CalendarApplyResult forced = CalendarEventEditor.Delete(theirs, WeeklyUid, occurrence, CalendarEditScope.ThisOccurrence, seen, Context(force: true));

        Assert.Equal(CalendarApplyStatus.Diverged, diverged.Status);
        Assert.Equal([CalendarFieldKind.Location], diverged.DivergedFields);
        Assert.Equal(CalendarApplyStatus.Diverged, whole.Status);
        Assert.Equal(CalendarApplyStatus.Applied, forced.Status);
    }

    [Fact]
    public void Deleting_an_event_that_is_already_gone_is_already_applied()
    {
        CalendarEventFields seen = Read(Single(), "single@example.org").Fields;

        Assert.Equal(CalendarApplyStatus.AlreadyApplied, CalendarEventEditor.Delete(Weekly(), "single@example.org", null, CalendarEditScope.AllOccurrences, seen, Context()).Status);
    }

    [Fact]
    public void A_guest_can_only_remove_the_whole_event_and_a_read_only_calendar_nothing()
    {
        string text = Weekly().Replace("ORGANIZER;CN=Me:mailto:me@example.com", "ORGANIZER;CN=Alice:mailto:alice@example.net", StringComparison.Ordinal);
        CalendarTime occurrence = Zoned("America/New_York", 2026, 11, 9, 9);

        Assert.Equal(CalendarApplyStatus.ScopeNotAvailable, Delete(text, WeeklyUid, occurrence, CalendarEditScope.ThisOccurrence).Status);
        Assert.Equal(CalendarApplyStatus.ScopeNotAvailable, Delete(text, WeeklyUid, occurrence, CalendarEditScope.ThisAndFollowing).Status);
        Assert.Equal(CalendarApplyStatus.Applied, Delete(text, WeeklyUid, occurrence, CalendarEditScope.AllOccurrences).Status);
        Assert.Equal(CalendarApplyStatus.NotAllowed, Delete(Single(), "single@example.org", null, CalendarEditScope.AllOccurrences, Context(writable: false)).Status);
    }

    [Fact]
    public void A_cancelled_occurrence_is_removed_from_my_copy_without_changing_the_organizer_version()
    {
        string text = Weekly().Replace("ORGANIZER;CN=Me:mailto:me@example.com", "ORGANIZER;CN=Alice:mailto:alice@example.net", StringComparison.Ordinal);
        CalendarTime occurrence = Zoned("America/New_York", 2026, 11, 9, 9);

        CalendarApplyResult one = CalendarEventEditor.ApplyCancellation(text, WeeklyUid, occurrence, Context());
        CalendarApplyResult all = CalendarEventEditor.ApplyCancellation(text, WeeklyUid, null, Context());
        CalendarApplyResult again = CalendarEventEditor.ApplyCancellation(one.Text!, WeeklyUid, occurrence, Context());

        Assert.Equal(CalendarApplyStatus.Applied, one.Status);
        AssertChanged(text, Readable(one.Text), [], ["EXDATE;TZID=America/New_York:20261109T090000"]);
        Assert.Equal(CalendarApplyStatus.Applied, all.Status);
        Assert.False(all.DeletesResource);
        Assert.DoesNotContain(WeeklyUid, Readable(all.Text), StringComparison.Ordinal);
        Assert.Equal(CalendarApplyStatus.AlreadyApplied, again.Status);
        Assert.Equal(CalendarApplyStatus.NotAllowed, CalendarEventEditor.ApplyCancellation(Weekly(), WeeklyUid, occurrence, Context()).Status);
    }
}
