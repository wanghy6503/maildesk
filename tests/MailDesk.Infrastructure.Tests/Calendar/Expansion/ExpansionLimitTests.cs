using System.Diagnostics;
using System.Globalization;
using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Calendar.Expansion;
using static MailDesk.Infrastructure.Tests.Calendar.CalendarSamples;
using static MailDesk.Infrastructure.Tests.Calendar.Expansion.ExpansionTesting;

namespace MailDesk.Infrastructure.Tests.Calendar.Expansion;

/// <summary>量測時間的展開測試不與其他測試同時執行，避免互相搶用處理器。</summary>
[CollectionDefinition(nameof(ExpansionTimingGroup), DisableParallelization = true)]
public sealed class ExpansionTimingGroup;

/// <summary>
/// 惡意的樣本在 1 秒內結束並帶有正確的標示：以秒或分鐘重複、從 1970 年起每小時而視窗在 2026 年、永遠不符合的規則、
/// <c>COUNT</c> 的最大值、非常多的 <c>RDATE</c> 與 <c>EXDATE</c>（含檔內時區的日期清單）、很多個例外、一個視窗中太多次、
/// 規則中重複的值、候選太多的規則、一個資源中很多個系列。同一個樣本先展開一次暖機、第二次才計時（第一次包含編譯程式碼的時間，
/// 與輸入無關），測試本身也有逾時。
/// </summary>
[Collection(nameof(ExpansionTimingGroup))]
public sealed class ExpansionLimitTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(1);

    [Fact(Timeout = 30_000)]
    public async Task A_secondly_series_from_1970_shows_only_its_first_occurrence()
    {
        string[] secondly = Event("secondly@example.com", "DTSTART:19700101T000000Z", "RRULE:FREQ=SECONDLY");

        CalendarResourceExpansion now = await Timed(secondly, "2026-12-01T00:00:00Z", "2026-12-08T00:00:00Z", TestContext.Current.CancellationToken);
        CalendarResourceExpansion then = await Timed(secondly, "1969-12-31T00:00:00Z", "1970-01-02T00:00:00Z", TestContext.Current.CancellationToken);

        Assert.Equal((CalendarExpansion.FirstOnly, 0), (Flag(now), now.Occurrences.Count));
        Assert.Equal([new DateTime(1970, 1, 1)], Instants(then));
        Assert.Equal(CalendarExpansion.FirstOnly, then.Occurrences.Single().Expansion);
    }

    [Fact(Timeout = 30_000)]
    public async Task A_minutely_series_shows_only_its_first_occurrence()
    {
        CalendarResourceExpansion expansion = await Timed(Event("minutely@example.com", "DTSTART:20261207T090000Z", "RRULE:FREQ=MINUTELY"), "2026-12-07T00:00:00Z", "2026-12-08T00:00:00Z", TestContext.Current.CancellationToken);

        Assert.Equal([new DateTime(2026, 12, 7, 9, 0, 0)], Instants(expansion));
        Assert.Equal(CalendarExpansion.FirstOnly, Flag(expansion));
    }

    [Fact(Timeout = 30_000)]
    public async Task An_hourly_series_from_1970_is_cut_at_two_hundred_thousand_increments_and_marked_partial()
    {
        string[] hourly = Event("hourly@example.com", "DTSTART:19700101T000000Z", "RRULE:FREQ=HOURLY");

        CalendarResourceExpansion late = await Timed(hourly, "2026-12-01T00:00:00Z", "2026-12-08T00:00:00Z", TestContext.Current.CancellationToken);
        CalendarResourceExpansion early = await Timed(hourly, "1975-01-01T00:00:00Z", "1975-01-02T00:00:00Z", TestContext.Current.CancellationToken);

        Assert.Equal((CalendarExpansion.Partial, 0), (Flag(late), late.Occurrences.Count));
        Assert.Equal((CalendarExpansion.Complete, 24), (Flag(early), early.Occurrences.Count));
    }

    [Fact(Timeout = 30_000)]
    public async Task An_hourly_series_just_under_the_increment_limit_is_complete()
    {
        CalendarResourceExpansion expansion = await Timed(
            Event("hourly@example.com", "DTSTART;TZID=America/New_York:20040901T000000", "RRULE:FREQ=HOURLY"),
            "2026-12-01T05:00:00Z",
            "2026-12-02T05:00:00Z", TestContext.Current.CancellationToken);

        Assert.Equal((CalendarExpansion.Complete, 24), (Flag(expansion), expansion.Occurrences.Count));
    }

    [Fact(Timeout = 30_000)]
    public async Task A_rule_that_never_matches_ends_at_once()
    {
        // 2 月沒有 30 日：在視窗中確認了沒有發生是完整的；從 2000 年逐一走到視窗的 COUNT 規則連續不符合超過 1,000 次，只有一部分
        CalendarResourceExpansion inWindow = await Timed(Event("never@example.com", "DTSTART:20260101T090000Z", "RRULE:FREQ=YEARLY;BYMONTH=2;BYMONTHDAY=30"), "2026-12-01T00:00:00Z", "2027-01-01T00:00:00Z", TestContext.Current.CancellationToken);
        CalendarResourceExpansion counted = await Timed(Event("never@example.com", "DTSTART:20000101T090000Z", "RRULE:FREQ=DAILY;BYMONTH=2;BYMONTHDAY=30;COUNT=5"), "2026-12-01T00:00:00Z", "2027-01-01T00:00:00Z", TestContext.Current.CancellationToken);
        string offsets = string.Join(',', Enumerable.Range(1, 21).Select(day => day.ToString(CultureInfo.InvariantCulture)));
        CalendarResourceExpansion heavy = await Timed(
            Event("never@example.com", "DTSTART:20260101T090000Z", $"RRULE:FREQ=YEARLY;BYMONTH=1,2,3,4,5,6,7,8,9,10,11,12;BYMONTHDAY={offsets};BYDAY=-1MO,-1TU,-1WE,-1TH,-1FR,-1SA,-1SU"),
            "2026-06-01T00:00:00Z",
            "2027-06-01T00:00:00Z", TestContext.Current.CancellationToken);

        Assert.Equal((CalendarExpansion.Complete, 0), (Flag(inWindow), inWindow.Occurrences.Count));
        Assert.Equal((CalendarExpansion.Partial, 0), (Flag(counted), counted.Occurrences.Count));
        Assert.Equal((CalendarExpansion.Complete, 0), (Flag(heavy), heavy.Occurrences.Count));
    }

    [Fact(Timeout = 30_000)]
    public async Task A_count_of_two_billion_ends_at_once()
    {
        CalendarResourceExpansion daily = await Timed(Event("count@example.com", "DTSTART:20200101T090000Z", "RRULE:FREQ=DAILY;COUNT=2147483647"), "2026-12-01T00:00:00Z", "2026-12-03T00:00:00Z", TestContext.Current.CancellationToken);
        CalendarResourceExpansion hourly = await Timed(Event("count@example.com", "DTSTART:19700101T090000Z", "RRULE:FREQ=HOURLY;COUNT=2147483647"), "2026-12-01T00:00:00Z", "2026-12-03T00:00:00Z", TestContext.Current.CancellationToken);

        Assert.Equal([new(2026, 12, 1, 9, 0, 0), new(2026, 12, 2, 9, 0, 0)], Instants(daily));
        Assert.Equal(CalendarExpansion.Complete, Flag(daily));
        Assert.Equal((CalendarExpansion.Partial, 0), (Flag(hourly), hourly.Occurrences.Count));
    }

    [Fact(Timeout = 30_000)]
    public async Task Very_many_exdates_and_rdates_end_at_once_and_mark_the_series_partial()
    {
        // 接近原文上限的單一行 EXDATE 與很多行 RDATE：前 2,000 個值之後的不採用
        string[] dates = [.. Enumerable.Range(0, 56_000).Select(day => new DateTime(2000, 1, 1, 9, 0, 0).AddDays(day).ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture))];
        string[] exdates = Event("exdates@example.com", "DTSTART:20000101T090000Z", "RRULE:FREQ=DAILY", $"EXDATE:{string.Join(',', dates)}");
        string[] rdates = Event("rdates@example.com", ["DTSTART:20000101T090000Z", .. dates.Take(30_000).Select(date => $"RDATE:{date}")]);

        CalendarResourceExpansion excluded = await Timed(exdates, "2026-12-01T00:00:00Z", "2026-12-03T00:00:00Z", TestContext.Current.CancellationToken);
        CalendarResourceExpansion added = await Timed(rdates, "2000-01-01T00:00:00Z", "2000-01-03T00:00:00Z", TestContext.Current.CancellationToken);

        Assert.True(Text(exdates).Length > 940_000);
        Assert.Equal((CalendarExpansion.Partial, 2), (Flag(excluded), excluded.Occurrences.Count));
        Assert.Equal((CalendarExpansion.Partial, 2), (Flag(added), added.Occurrences.Count));
    }

    [Fact(Timeout = 30_000)]
    public async Task A_zone_definition_with_a_very_long_date_list_ends_at_once_with_the_same_result()
    {
        // 時區只採用每個觀測的前 1,000 個日期：之後的日期不影響換算
        string[] onsets = [.. Enumerable.Range(0, 40_000).Select(day => new DateTime(1980, 3, 30, 2, 0, 0).AddDays(day * 7).ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture))];
        string[] zone(IEnumerable<string> dates) =>
        [
            "BEGIN:VTIMEZONE", "TZID:Long List",
            "BEGIN:STANDARD", "DTSTART:19700101T000000", "TZOFFSETFROM:+0300", "TZOFFSETTO:+0200", $"RDATE:{string.Join(',', dates)}", "END:STANDARD",
            "BEGIN:DAYLIGHT", "DTSTART:19700601T000000", "TZOFFSETFROM:+0200", "TZOFFSETTO:+0300", "END:DAYLIGHT",
            "END:VTIMEZONE",
        ];
        string[] series = Event("zone@example.com", "DTSTART;TZID=Long List:19900105T090000", "RRULE:FREQ=WEEKLY;COUNT=3");

        CalendarResourceExpansion full = await Timed([.. zone(onsets), .. series], "1990-01-01T00:00:00Z", "1990-02-01T00:00:00Z", TestContext.Current.CancellationToken);
        CalendarResourceExpansion shortened = await Timed([.. zone(onsets.Take(1_000)), .. series], "1990-01-01T00:00:00Z", "1990-02-01T00:00:00Z", TestContext.Current.CancellationToken);

        Assert.Equal(3, full.Occurrences.Count);
        Assert.Equal(Instants(shortened), Instants(full));
    }

    [Fact(Timeout = 30_000)]
    public async Task Very_many_exceptions_end_at_once()
    {
        List<string> lines = [.. Event("many@example.com", "DTSTART;TZID=America/New_York:20260101T090000", "DTEND;TZID=America/New_York:20260101T100000", "RRULE:FREQ=DAILY", "SUMMARY:Standup")];
        for (int day = 1; day <= 1_000; day++)
        {
            DateTime slot = new DateTime(2026, 1, 1, 9, 0, 0).AddDays(day);
            lines.AddRange(Event(
                "many@example.com",
                $"RECURRENCE-ID;TZID=America/New_York:{slot:yyyyMMdd'T'HHmmss}",
                $"DTSTART;TZID=America/New_York:{slot.AddHours(1):yyyyMMdd'T'HHmmss}",
                "DURATION:PT1H",
                "SUMMARY:Moved"));
        }

        CalendarResourceExpansion expansion = await Timed([.. lines], "2026-12-01T05:00:00Z", "2026-12-03T05:00:00Z", TestContext.Current.CancellationToken);

        Assert.Equal([new(2026, 12, 1, 15, 0, 0), new(2026, 12, 2, 15, 0, 0)], Instants(expansion));
        Assert.All(expansion.Occurrences, occurrence => Assert.Equal("Moved", occurrence.Summary));
        Assert.Equal(CalendarExpansion.Complete, Flag(expansion));
    }

    [Fact(Timeout = 30_000)]
    public async Task More_than_two_thousand_occurrences_of_one_series_in_a_window_are_cut_and_marked_partial()
    {
        CalendarResourceExpansion expansion = await Timed(
            Event("dense@example.com", "DTSTART:20261201T000000Z", "RRULE:FREQ=DAILY;BYHOUR=0,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18,19,20,21,22,23;BYMINUTE=0,30"),
            "2026-12-01T00:00:00Z",
            "2027-02-01T00:00:00Z", TestContext.Current.CancellationToken);

        Assert.Equal(2_000, expansion.Occurrences.Count);
        Assert.Equal(new DateTime(2026, 12, 1), expansion.Occurrences[0].StartsAt.UtcDateTime);
        Assert.Equal(CalendarExpansion.Partial, Flag(expansion));
    }

    [Fact(Timeout = 30_000)]
    public async Task Repeated_values_in_a_rule_neither_multiply_its_occurrences_nor_its_work()
    {
        string hours = string.Join(',', Enumerable.Repeat("9", 5_000));
        string minutes = string.Join(',', Enumerable.Repeat("0", 5_000));

        CalendarResourceExpansion expansion = await Timed(Event("repeated@example.com", "DTSTART:20261201T090000Z", $"RRULE:FREQ=DAILY;BYHOUR={hours};BYMINUTE={minutes};COUNT=3"), "2026-12-01T00:00:00Z", "2027-01-01T00:00:00Z", TestContext.Current.CancellationToken);

        Assert.Equal(On(2026, 12, 9, 1, 2, 3), Instants(expansion));
        Assert.Equal(CalendarExpansion.Complete, Flag(expansion));
    }

    [Fact(Timeout = 30_000)]
    public async Task A_rule_with_too_many_candidates_in_each_period_keeps_its_start_and_is_marked_partial()
    {
        string all(int count) => string.Join(',', Enumerable.Range(0, count).Select(value => value.ToString(CultureInfo.InvariantCulture)));
        string days = string.Join(',', Enumerable.Range(1, 366).Select(day => day.ToString(CultureInfo.InvariantCulture)));

        CalendarResourceExpansion expansion = await Timed(
            Event("heavy@example.com", "DTSTART:20261201T000000Z", $"RRULE:FREQ=YEARLY;BYYEARDAY={days};BYHOUR={all(24)};BYMINUTE={all(60)};BYSECOND={all(60)};BYSETPOS=-1"),
            "2026-12-01T00:00:00Z",
            "2026-12-02T00:00:00Z", TestContext.Current.CancellationToken);

        Assert.Equal([new DateTime(2026, 12, 1)], Instants(expansion));
        Assert.Equal(CalendarExpansion.Partial, Flag(expansion));
    }

    [Fact(Timeout = 30_000)]
    public async Task Many_series_in_one_resource_share_one_limit_and_end_at_once()
    {
        // 每個系列每年要產生與檢查的候選日期估計有兩萬多個（每週的星期一，以週數展開）：前幾個系列用完了資源共用的工作量，之後的只有一部分
        string weeks = string.Join(',', Enumerable.Range(1, 53).Select(week => week.ToString(CultureInfo.InvariantCulture)));
        List<string> lines = [];
        for (int index = 0; index < 300; index++)
        {
            lines.AddRange(Event($"series-{index}@example.com", "DTSTART:20260105T090000Z", $"RRULE:FREQ=YEARLY;BYWEEKNO={weeks};BYMONTH=1,2,3,4,5,6,7,8,9,10,11,12"));
        }

        CalendarResourceExpansion expansion = await Timed([.. lines], "2026-06-01T00:00:00Z", "2026-06-08T00:00:00Z", TestContext.Current.CancellationToken);

        int complete = expansion.Series.Values.Count(flag => flag == CalendarExpansion.Complete);
        Assert.Equal(300, expansion.Series.Count);
        Assert.InRange(complete, 1, 20);
        Assert.Equal(300 - complete, expansion.Series.Values.Count(flag => flag == CalendarExpansion.Partial));
        Assert.Equal(complete, expansion.Occurrences.Count);
        Assert.All(expansion.Occurrences, occurrence => Assert.Equal(At("2026-06-01T09:00:00Z"), occurrence.StartsAt));
    }

    [Fact(Timeout = 30_000)]
    public async Task A_cancelled_expansion_stops()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.Run(
            () => CalendarResourceExpander.Expand(Resource(Text(Event("daily@example.com", "DTSTART:20200101T090000Z", "RRULE:FREQ=DAILY;COUNT=1000"))), Window("2026-12-01T00:00:00Z", "2027-01-01T00:00:00Z"), Utc, cancellation.Token),
            TestContext.Current.CancellationToken));
    }

    /// <summary>同一個樣本暖機之後在背景執行緒展開，斷言在 1 秒內結束；量到的時間寫在測試輸出中。</summary>
    private static async Task<CalendarResourceExpansion> Timed(string[] lines, string from, string to, CancellationToken cancellation)
    {
        string text = Text(lines);
        await Task.Run(() => CalendarResourceExpander.Expand(Resource(text), Window(from, to), Utc, cancellation), cancellation);

        var stopwatch = Stopwatch.StartNew();
        CalendarResourceExpansion expansion = await Task.Run(() => CalendarResourceExpander.Expand(Resource(text), Window(from, to), Utc, cancellation), cancellation);
        stopwatch.Stop();

        TestContext.Current.TestOutputHelper?.WriteLine($"{text.Length:N0} characters: {stopwatch.Elapsed.TotalMilliseconds:N0} ms");
        Assert.True(stopwatch.Elapsed < Limit, $"{stopwatch.Elapsed.TotalMilliseconds:N0} ms");
        return expansion;
    }

    /// <summary>
    /// 間隔大到一次增量就超出可以表示的範圍（程式庫以 32 位元整數計算週的天數會溢位而往回走）：只有第一個週期的日期，立即結束。
    /// </summary>
    [Fact(Timeout = 30_000)]
    public async Task An_interval_too_large_to_take_one_step_keeps_the_first_period_and_ends_at_once()
    {
        string[] huge = Event("huge@example.com", "DTSTART:20261207T090000Z", "RRULE:FREQ=WEEKLY;INTERVAL=613566757;BYDAY=MO,WE,FR");

        CalendarResourceExpansion firstWeek = await Timed(huge, "2026-12-09T00:00:00Z", "2026-12-14T00:00:00Z", TestContext.Current.CancellationToken);
        CalendarResourceExpansion later = await Timed(huge, "2027-01-01T00:00:00Z", "2027-02-01T00:00:00Z", TestContext.Current.CancellationToken);

        Assert.Equal([new(2026, 12, 9, 9, 0, 0), new(2026, 12, 11, 9, 0, 0)], Instants(firstWeek));
        Assert.Empty(later.Occurrences);
        Assert.Equal(CalendarExpansion.Complete, Flag(later));
    }
}
