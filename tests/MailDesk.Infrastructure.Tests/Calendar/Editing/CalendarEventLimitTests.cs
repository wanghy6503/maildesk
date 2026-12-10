using System.Diagnostics;
using System.Globalization;
using System.Text;
using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Calendar.Editing;
using MailDesk.Infrastructure.Tests.Calendar.Expansion;
using static MailDesk.Infrastructure.Tests.Calendar.Editing.EditingTesting;

namespace MailDesk.Infrastructure.Tests.Calendar.Editing;

/// <summary>
/// 大型與惡意的輸入：接近大小上限、有 5,000 個例外或排除日期的系列，讀出與修改在 1 秒內（暖機之後）；
/// 以秒重複、次數極大、永遠不符合的規則在有限的時間內結束；超過大小上限與結構錯誤的原文無法解讀而不擲出例外。
/// 同一個操作先執行一次暖機、第二次才計時，測試本身也有逾時。
/// </summary>
[Collection(nameof(ExpansionTimingGroup))]
public sealed class CalendarEventLimitTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(1);

    [Fact(Timeout = 60_000)]
    public async Task A_series_with_five_thousand_exceptions_near_the_size_limit_is_read_and_changed_within_a_second()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string text = ManyExceptions(5_000);
        Assert.InRange(text.Length, 900_000, 1_000_000);
        CalendarTime target = Zoned("Europe/Paris", 2013, 9, 10, 9);
        CalendarTime plain = Zoned("Europe/Paris", 2015, 1, 5, 9);

        CalendarEventSnapshot snapshot = await Timed(() => Read(text, "big@example.org", target), cancellation);
        CalendarEventSnapshot second = await Timed(() => Read(text, "big@example.org", plain), cancellation);
        var one = new CalendarEventUpdate("big@example.org", target, CalendarEditScope.ThisOccurrence, snapshot.Fields, snapshot.Fields with { Summary = "One" }, snapshot.SeriesStart);
        var all = new CalendarEventUpdate("big@example.org", plain, CalendarEditScope.AllOccurrences, second.Fields, second.Fields with { Location = "Everywhere" }, second.SeriesStart);
        var moved = new CalendarEventUpdate(
            "big@example.org",
            plain,
            CalendarEditScope.AllOccurrences,
            second.Fields,
            second.Fields with { Start = Zoned("Europe/Paris", 2015, 1, 5, 10), End = Zoned("Europe/Paris", 2015, 1, 5, 11) },
            second.SeriesStart);

        var weekly = new CalendarEventUpdate("big@example.org", plain, CalendarEditScope.AllOccurrences, second.Fields, second.Fields with { Recurrence = new CalendarRecurrenceRule { Frequency = CalendarFrequency.Weekly } }, second.SeriesStart);
        var single = new CalendarEventUpdate("big@example.org", plain, CalendarEditScope.AllOccurrences, second.Fields, second.Fields with { Recurrence = null }, second.SeriesStart);
        var cut = new CalendarEventUpdate("big@example.org", plain, CalendarEditScope.ThisAndFollowing, second.Fields, second.Fields with { Summary = "Later" }, second.SeriesStart);

        CalendarApplyResult changed = await Timed(() => CalendarEventEditor.Update(text, one, Context()), cancellation);
        CalendarApplyResult everywhere = await Timed(() => CalendarEventEditor.Update(text, all, Context()), cancellation);
        CalendarApplyResult shifted = await Timed(() => CalendarEventEditor.Update(text, moved, Context()), cancellation);
        CalendarApplyResult pruned = await Timed(() => CalendarEventEditor.Update(text, weekly, Context()), cancellation);
        CalendarApplyResult alone = await Timed(() => CalendarEventEditor.Update(text, single, Context()), cancellation);
        CalendarSplitResult split = await Timed(() => CalendarEventEditor.Split(text, cut, "rest@maildesk", Context()), cancellation);

        Assert.True(snapshot.IsException);
        Assert.Equal(CalendarApplyStatus.Applied, changed.Status);
        Assert.Equal(CalendarApplyStatus.Applied, everywhere.Status);
        Assert.Equal(CalendarApplyStatus.Applied, shifted.Status);
        Assert.Contains("RECURRENCE-ID;TZID=Europe/Paris:20130910T100000", shifted.Text!, StringComparison.Ordinal);
        Assert.Equal(CalendarApplyStatus.Applied, pruned.Status);
        Assert.Equal(715, pruned.Text!.Split("RECURRENCE-ID").Length - 1);
        Assert.Equal(CalendarApplyStatus.Applied, alone.Status);
        Assert.DoesNotContain("RECURRENCE-ID", alone.Text!, StringComparison.Ordinal);
        Assert.Equal(CalendarApplyStatus.Applied, split.Status);
    }

    [Fact(Timeout = 60_000)]
    public async Task A_series_with_five_thousand_exclusions_is_read_moved_and_given_a_new_rule_within_a_second()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        var exclusions = new StringBuilder("EXDATE:");
        for (int day = 0; day < 5_000; day++)
        {
            exclusions.Append(day == 0 ? string.Empty : ",").Append(new DateTime(2000, 1, 4).AddDays(day * 2).ToString("yyyyMMdd'T'090000'Z'", CultureInfo.InvariantCulture));
        }

        string text = Text(Event("dates@example.org", "DTSTART:20000103T090000Z", "DTEND:20000103T100000Z", "RRULE:FREQ=DAILY", exclusions.ToString()));
        CalendarTime target = At("2000-01-05T09:00:00Z");

        CalendarEventSnapshot snapshot = await Timed(() => Read(text, "dates@example.org", target), cancellation);
        var moved = new CalendarEventUpdate("dates@example.org", target, CalendarEditScope.AllOccurrences, snapshot.Fields, snapshot.Fields with { Start = At("2000-01-05T10:00:00Z"), End = At("2000-01-05T11:00:00Z") }, snapshot.SeriesStart);
        var weekly = new CalendarEventUpdate("dates@example.org", target, CalendarEditScope.AllOccurrences, snapshot.Fields, snapshot.Fields with { Recurrence = new CalendarRecurrenceRule { Frequency = CalendarFrequency.Weekly } }, snapshot.SeriesStart);

        CalendarApplyResult shifted = await Timed(() => CalendarEventEditor.Update(text, moved, Context()), cancellation);
        CalendarApplyResult pruned = await Timed(() => CalendarEventEditor.Update(text, weekly, Context()), cancellation);

        Assert.Equal(CalendarApplyStatus.Applied, shifted.Status);
        Assert.Contains(",20000106T100000Z,", shifted.Text!, StringComparison.Ordinal);
        Assert.Equal(CalendarApplyStatus.Applied, pruned.Status);
        Assert.True(pruned.Text!.Length < text.Length / 2);
    }

    [Theory(Timeout = 60_000)]
    [InlineData("RRULE:FREQ=SECONDLY")]
    [InlineData("RRULE:FREQ=MINUTELY;COUNT=100000000")]
    [InlineData("RRULE:FREQ=HOURLY;INTERVAL=1")]
    [InlineData("RRULE:FREQ=YEARLY;BYMONTH=2;BYMONTHDAY=30")]
    [InlineData("RRULE:FREQ=DAILY;COUNT=2147483647")]
    [InlineData("RRULE:FREQ=WEEKLY;INTERVAL=613566757;BYDAY=MO")]
    public async Task Malicious_rules_finish_within_a_second(string rule)
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string text = Text(Event("bad@example.org", "DTSTART:19700105T090000Z", "DTEND:19700105T100000Z", rule));
        CalendarTime later = At("2026-12-14T09:00:00Z");

        CalendarEventSnapshot first = await Timed(() => Read(text, "bad@example.org", At("1970-01-05T09:00:00Z")), cancellation);
        CalendarEventSnapshot? late = await Timed(() => CalendarEventEditor.Read(text, "bad@example.org", later, Context()), cancellation);
        var update = new CalendarEventUpdate("bad@example.org", first.Occurrence, CalendarEditScope.AllOccurrences, first.Fields, first.Fields with { Summary = "x", Start = At("1970-01-05T10:00:00Z"), End = At("1970-01-05T11:00:00Z") }, first.SeriesStart);
        var split = update with { Occurrence = late?.Occurrence ?? later, Scope = CalendarEditScope.ThisAndFollowing };
        CalendarApplyResult result = await Timed(() => CalendarEventEditor.Update(text, update, Context()), cancellation);
        CalendarSplitResult cut = await Timed(() => CalendarEventEditor.Split(text, split, "new@maildesk", Context()), cancellation);

        Assert.True(first.IsFirstOccurrence);
        Assert.NotEqual(CalendarApplyStatus.Unreadable, result.Status);
        Assert.NotNull(cut);
    }

    [Fact]
    public void A_text_over_the_size_limit_or_with_a_broken_structure_is_unreadable()
    {
        string large = Text(Event("large@example.org", "DTSTART:20261215T060000Z", "DESCRIPTION:" + new string('x', 1_000_001)));
        CalendarEventFields seen = new() { Start = At("2026-12-15T06:00:00Z"), End = At("2026-12-15T06:00:00Z"), TimeZone = "UTC" };
        var update = new CalendarEventUpdate("large@example.org", null, CalendarEditScope.AllOccurrences, seen, seen with { Summary = "x" });

        Assert.Null(CalendarEventEditor.Read(large, "large@example.org", null, Context()));
        Assert.Equal(CalendarApplyStatus.Unreadable, CalendarEventEditor.Update(large, update, Context()).Status);
        Assert.Equal(CalendarApplyStatus.Unreadable, CalendarEventEditor.Update("BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nEND:VTODO\r\nEND:VCALENDAR\r\n", update, Context()).Status);
        Assert.Equal(CalendarApplyStatus.Unreadable, CalendarEventEditor.Delete(" continuation\r\nBEGIN:VCALENDAR\r\nEND:VCALENDAR\r\n", "large@example.org", null, CalendarEditScope.AllOccurrences, seen, Context()).Status);
        Assert.Equal(CalendarApplyStatus.Unreadable, CalendarEventEditor.Split(large, update, "new@maildesk", Context()).Status);
    }

    /// <summary>每天上午 9 點的系列（巴黎，2000 年起），前 <paramref name="count"/> 天各有一個移到 10 點的例外。</summary>
    private static string ManyExceptions(int count)
    {
        List<string> lines = [.. Event("big@example.org", "DTSTART;TZID=Europe/Paris:20000103T090000", "DTEND;TZID=Europe/Paris:20000103T100000", "RRULE:FREQ=DAILY", "SUMMARY:Daily")];
        var day = new DateTime(2000, 1, 3, 9, 0, 0);
        for (int index = 0; index < count; index++)
        {
            DateTime slot = day.AddDays(index);
            string at = slot.ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture);
            lines.AddRange(
            [
                "BEGIN:VEVENT",
                "UID:big@example.org",
                "RECURRENCE-ID;TZID=Europe/Paris:" + at,
                "DTSTART;TZID=Europe/Paris:" + slot.AddHours(1).ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture),
                "DTEND;TZID=Europe/Paris:" + slot.AddHours(2).ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture),
                "SUMMARY:E" + index.ToString(CultureInfo.InvariantCulture),
                "END:VEVENT",
            ]);
        }

        return Text([.. lines]);
    }

    /// <summary>暖機一次，再計時第二次；超過上限時測試失敗。</summary>
    private static async Task<T> Timed<T>(Func<T> action, CancellationToken cancellation)
    {
        await Task.Run(action, cancellation);
        var watch = Stopwatch.StartNew();
        T result = await Task.Run(action, cancellation);
        watch.Stop();
        TestContext.Current.TestOutputHelper?.WriteLine($"{watch.Elapsed.TotalMilliseconds:N0} ms");
        Assert.True(watch.Elapsed < Limit, $"{watch.Elapsed.TotalMilliseconds:N0} ms");
        return result;
    }
}
