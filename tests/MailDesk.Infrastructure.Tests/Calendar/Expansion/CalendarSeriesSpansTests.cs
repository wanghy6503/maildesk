using MailDesk.Infrastructure.Calendar;
using MailDesk.Infrastructure.Calendar.Expansion;
using static MailDesk.Infrastructure.Tests.Calendar.CalendarSamples;
using static MailDesk.Infrastructure.Tests.Calendar.Expansion.ExpansionTesting;

namespace MailDesk.Infrastructure.Tests.Calendar.Expansion;

/// <summary>
/// 系列跨度：<c>COUNT</c>、<c>UNTIL</c>（日期與時刻）、沒有結束、<c>RDATE</c> 在跨度之外、例外移出跨度、<c>THISANDFUTURE</c> 與 <c>EXDATE</c> 改變最後一次、
/// 全天與浮動以最早與最晚的時區換算、走不完的 <c>COUNT</c> 與 <c>UNTIL</c>、一個資源中的多個系列，以及無法解讀的原文。
/// </summary>
public sealed class CalendarSeriesSpansTests
{
    /// <summary>每週一 9 點、一小時，從 2026 年 12 月 7 日起（UTC）。</summary>
    private static string[] Mondays(params string[] lines) =>
        Event("mondays@example.com", ["DTSTART:20261207T090000Z", "DTEND:20261207T100000Z", .. lines]);

    private static string[] Exception(string recurrenceId, params string[] lines) =>
        Event("mondays@example.com", [recurrenceId, .. lines]);

    public static TheoryData<string, string[], string, string?> Spans => new()
    {
        { "count", Mondays("RRULE:FREQ=WEEKLY;COUNT=4"), "2026-12-07T09:00:00Z", "2026-12-28T10:00:00Z" },
        { "until as a moment", Mondays("RRULE:FREQ=WEEKLY;UNTIL=20261231T235959Z"), "2026-12-07T09:00:00Z", "2026-12-28T10:00:00Z" },
        { "until on the last occurrence", Mondays("RRULE:FREQ=WEEKLY;UNTIL=20261228T090000Z"), "2026-12-07T09:00:00Z", "2026-12-28T10:00:00Z" },
        { "until as a date of a timed series", Mondays("RRULE:FREQ=WEEKLY;UNTIL=20261228"), "2026-12-07T09:00:00Z", "2026-12-28T10:00:00Z" },
        { "endless", Mondays("RRULE:FREQ=WEEKLY"), "2026-12-07T09:00:00Z", null },
        { "a single event", Mondays(), "2026-12-07T09:00:00Z", "2026-12-07T10:00:00Z" },
        { "rdates outside the rule", Mondays("RRULE:FREQ=WEEKLY;COUNT=2", "RDATE:20270301T090000Z", "RDATE:20261101T090000Z"), "2026-11-01T09:00:00Z", "2027-03-01T10:00:00Z" },
        { "rdates alone", Mondays("RDATE:20270105T120000Z,20261220T090000Z"), "2026-12-07T09:00:00Z", "2027-01-05T13:00:00Z" },
        {
            "an exception moved after the last occurrence",
            [.. Mondays("RRULE:FREQ=WEEKLY;COUNT=3"), .. Exception("RECURRENCE-ID:20261214T090000Z", "DTSTART:20270501T090000Z", "DTEND:20270501T120000Z")],
            "2026-12-07T09:00:00Z",
            "2027-05-01T12:00:00Z"
        },
        {
            "an exception moved before the start",
            [.. Mondays("RRULE:FREQ=WEEKLY;COUNT=3"), .. Exception("RECURRENCE-ID:20261207T090000Z", "DTSTART:20261130T090000Z", "DTEND:20261130T100000Z")],
            "2026-11-30T09:00:00Z",
            "2026-12-21T10:00:00Z"
        },
        {
            "an endless series with an exception moved before the start",
            [.. Mondays("RRULE:FREQ=WEEKLY"), .. Exception("RECURRENCE-ID:20261214T090000Z", "DTSTART:20261201T090000Z", "DTEND:20261201T100000Z")],
            "2026-12-01T09:00:00Z",
            null
        },
        {
            "a thisandfuture that moves the last occurrence a day later",
            [.. Mondays("RRULE:FREQ=WEEKLY;COUNT=3"), .. Exception("RECURRENCE-ID;RANGE=THISANDFUTURE:20261214T090000Z", "DTSTART:20261215T090000Z", "DTEND:20261215T110000Z")],
            "2026-12-07T09:00:00Z",
            "2026-12-22T11:00:00Z"
        },
        { "an exdate on the last occurrence", Mondays("RRULE:FREQ=WEEKLY;COUNT=3", "EXDATE:20261221T090000Z"), "2026-12-07T09:00:00Z", "2026-12-14T10:00:00Z" },
        { "a count too large to finish", Mondays("RRULE:FREQ=DAILY;COUNT=2147483647"), "2026-12-07T09:00:00Z", null },
        { "an until too far to reach", Mondays("RRULE:FREQ=HOURLY;UNTIL=21000101T000000Z"), "2026-12-07T09:00:00Z", null },
        { "a secondly rule with a count", Mondays("RRULE:FREQ=SECONDLY;COUNT=10"), "2026-12-07T09:00:00Z", "2026-12-07T10:00:09Z" },
        {
            "an all-day series",
            Event("days@example.com", "DTSTART;VALUE=DATE:20261207", "DTEND;VALUE=DATE:20261208", "RRULE:FREQ=WEEKLY;UNTIL=20261221"),
            "2026-12-06T10:00:00Z",
            "2026-12-22T12:00:00Z"
        },
        { "a floating series", Event("floating@example.com", "DTSTART:20261207T090000", "DTEND:20261207T100000", "RRULE:FREQ=DAILY;COUNT=2"), "2026-12-06T19:00:00Z", "2026-12-08T22:00:00Z" },
        {
            "only exceptions",
            [.. Exception("RECURRENCE-ID:20261214T090000Z", "DTSTART:20261214T100000Z", "DTEND:20261214T110000Z"), .. Exception("RECURRENCE-ID:20261228T090000Z", "DTSTART:20261228T090000Z", "DTEND:20261228T100000Z")],
            "2026-12-14T10:00:00Z",
            "2026-12-28T10:00:00Z"
        },
    };

    [Theory]
    [MemberData(nameof(Spans))]
    public void The_span_runs_from_the_first_start_to_the_last_end(string situation, string[] lines, string start, string? end)
    {
        IReadOnlyDictionary<string, CalendarSeriesSpan> spans = new CalendarSeriesSpans().Compute(Text(lines));

        CalendarSeriesSpan span = Assert.Single(spans).Value;
        Assert.True(At(start) == span.Start, $"{situation}: start {span.Start:O}");
        Assert.True((end is null ? null : At(end)) == span.End, $"{situation}: end {span.End:O}");
    }

    [Fact]
    public void Each_uid_of_a_resource_has_its_own_span()
    {
        IReadOnlyDictionary<string, CalendarSeriesSpan> spans = new CalendarSeriesSpans().Compute(Text(
        [
            .. Event("b@example.com", "DTSTART:20261208T090000Z", "RRULE:FREQ=DAILY;COUNT=2"),
            .. Event("a@example.com", "DTSTART:20261207T120000Z", "RRULE:FREQ=DAILY"),
        ]));

        Assert.Equal(new CalendarSeriesSpan(At("2026-12-08T09:00:00Z"), At("2026-12-09T09:00:00Z")), spans["b@example.com"]);
        Assert.Equal(new CalendarSeriesSpan(At("2026-12-07T12:00:00Z"), null), spans["a@example.com"]);
    }

    [Fact]
    public void An_unreadable_resource_has_no_spans()
    {
        Assert.Empty(new CalendarSeriesSpans().Compute("not a calendar"));
        Assert.Empty(new CalendarSeriesSpans().Compute(string.Empty));
    }

    [Fact]
    public void Every_occurrence_of_the_series_lies_inside_its_span()
    {
        string[] lines =
        [
            .. Mondays("RRULE:FREQ=WEEKLY;COUNT=6", "RDATE:20270210T150000Z", "EXDATE:20261221T090000Z"),
            .. Exception("RECURRENCE-ID;RANGE=THISANDFUTURE:20261228T090000Z", "DTSTART:20261229T080000Z", "DTEND:20261229T110000Z"),
            .. Exception("RECURRENCE-ID:20270104T090000Z", "DTSTART:20270120T090000Z", "DTEND:20270120T100000Z"),
        ];

        CalendarSeriesSpan span = Assert.Single(new CalendarSeriesSpans().Compute(Text(lines))).Value;
        CalendarResourceExpansion expansion = Expand(lines, "2026-01-01T00:00:00Z", "2028-01-01T00:00:00Z");

        Assert.Equal(6, expansion.Occurrences.Count);
        Assert.All(expansion.Occurrences, occurrence => Assert.True(occurrence.StartsAt >= span.Start && occurrence.EndsAt <= span.End));
        Assert.Equal(expansion.Occurrences.Min(occurrence => occurrence.StartsAt), span.Start);
        Assert.Equal(expansion.Occurrences.Max(occurrence => occurrence.EndsAt), span.End);
    }

    /// <summary>
    /// 浮動與全天的系列寫成 UTC 的期限在不同的本機時區包含不同的最後一天：跨度以最晚的牆上時間換算，涵蓋任何本機時區展開的每一次。
    /// </summary>
    [Theory]
    [InlineData("Asia/Taipei")]
    [InlineData("America/New_York")]
    [InlineData("Pacific/Kiritimati")]
    [InlineData("Etc/GMT+12")]
    public void Every_occurrence_in_any_local_zone_lies_inside_the_span_of_a_floating_or_all_day_series_with_a_utc_until(string zone)
    {
        string[][] samples =
        [
            Event("days@example.com", "DTSTART;VALUE=DATE:20261207", "RRULE:FREQ=WEEKLY;UNTIL=20261227T160000Z"),
            Event("floating@example.com", "DTSTART:20261207T230000", "DTEND:20261208T000000", "RRULE:FREQ=DAILY;UNTIL=20261210T200000Z"),
        ];

        foreach (string[] lines in samples)
        {
            CalendarSeriesSpan span = Assert.Single(new CalendarSeriesSpans().Compute(Text(lines))).Value;
            CalendarResourceExpansion expansion = Expand(lines, "2026-11-01T00:00:00Z", "2027-02-01T00:00:00Z", zone);

            Assert.NotEmpty(expansion.Occurrences);
            Assert.All(expansion.Occurrences, occurrence => Assert.True(occurrence.StartsAt >= span.Start && occurrence.EndsAt <= span.End, $"{occurrence.StartsAt:O} in {span.Start:O}..{span.End:O}"));
        }
    }

    /// <summary>期限寫在 9999 年最後一秒：計時、全天與浮動的系列都不會溢位，走不完的期限沒有結束。</summary>
    [Fact]
    public void An_until_at_the_end_of_the_last_representable_year_has_no_end_and_does_not_overflow()
    {
        string[][] samples =
        [
            Event("timed@example.com", "DTSTART;TZID=Asia/Taipei:20261207T090000", "RRULE:FREQ=WEEKLY;UNTIL=99991231T235959Z"),
            Event("days@example.com", "DTSTART;VALUE=DATE:20261207", "RRULE:FREQ=WEEKLY;UNTIL=99991231T235959Z"),
            Event("floating@example.com", "DTSTART:20261207T090000", "RRULE:FREQ=WEEKLY;UNTIL=99991231T235959Z"),
            Event("yearly@example.com", "DTSTART;TZID=Asia/Taipei:99981207T090000", "RRULE:FREQ=YEARLY;UNTIL=99991231T235959Z"),
        ];

        foreach (string[] lines in samples)
        {
            CalendarSeriesSpan span = Assert.Single(new CalendarSeriesSpans().Compute(Text(lines))).Value;

            Assert.True(span.End is null || span.End >= span.Start, $"{span.Start:O}..{span.End:O}");
        }
    }
}
