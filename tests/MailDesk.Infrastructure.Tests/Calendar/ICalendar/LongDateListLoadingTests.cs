using System.Diagnostics;
using System.Globalization;
using MailDesk.Core.Calendar;
using MailDesk.Core.Invites;
using MailDesk.Infrastructure.Calendar.ICalendar;
using MailDesk.Infrastructure.Calendar.TimeZones;
using MailDesk.Infrastructure.Invites;
using static MailDesk.Infrastructure.Tests.Calendar.CalendarSamples;
using IcalCalendar = Ical.Net.Calendar;

namespace MailDesk.Infrastructure.Tests.Calendar.ICalendar;

/// <summary>量測時間的測試不與其他測試同時執行，避免互相搶用處理器而影響數值。</summary>
[CollectionDefinition(nameof(CalendarLoadingTimingGroup), DisableParallelization = true)]
public sealed class CalendarLoadingTimingGroup;

/// <summary>
/// 一行很多個 EXDATE 或 RDATE 值（包括時區觀測中的 RDATE）的原文：資源與邀請的解析在一秒內完成，
/// 結果與每行一個值、以及程式庫直接載入原來的多值行相同。
/// </summary>
[Collection(nameof(CalendarLoadingTimingGroup))]
public sealed class LongDateListLoadingTests
{
    private const int Many = 8_000;

    private static readonly string[] Me = ["me@example.com"];

    [Fact]
    public void A_resource_with_thousands_of_dates_on_one_line_is_parsed_quickly_and_as_if_each_date_had_its_own_line()
    {
        string text = Resource(Many, oneLine: true);
        _ = CalendarResourceParser.Parse(text, Me);

        var watch = Stopwatch.StartNew();
        CalendarParseResult result = CalendarResourceParser.Parse(text, Me);
        watch.Stop();

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), $"Parsing took {watch.Elapsed}.");
        Assert.Equal(CalendarResourceStatus.Readable, result.Status);
        CalendarEventComponent series = Assert.Single(Assert.Single(result.Groups).Components);
        Assert.True(series.IsRecurring);
        Assert.Equal(new DateTimeOffset(2026, 7, 6, 9, 0, 0, TimeSpan.FromMinutes(90)), series.Start.Instant);
        CalendarEventComponent separate = Assert.Single(Assert.Single(CalendarResourceParser.Parse(Resource(Many, oneLine: false), Me).Groups).Components);
        Assert.Equal(separate with { Attendees = [] }, series with { Attendees = [] });
        Assert.Equal(separate.Attendees, series.Attendees);
    }

    [Fact]
    public void An_invitation_with_thousands_of_dates_on_one_line_is_parsed_quickly_and_as_if_each_date_had_its_own_line()
    {
        string text = Resource(Many, oneLine: true, method: "REQUEST");
        _ = CalendarInviteParser.Parse(text, TimeZoneInfo.Utc);

        var watch = Stopwatch.StartNew();
        CalendarInvite? invite = CalendarInviteParser.Parse(text, TimeZoneInfo.Utc);
        watch.Stop();

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), $"Parsing took {watch.Elapsed}.");
        Assert.NotNull(invite);
        CalendarInvite separate = CalendarInviteParser.Parse(Resource(Many, oneLine: false, method: "REQUEST"), TimeZoneInfo.Utc)!;
        Assert.Equal(new DateTimeOffset(2026, 7, 6, 9, 0, 0, TimeSpan.FromMinutes(90)), invite.Time.Start);
        Assert.Equal(separate.Time, invite.Time);
        Assert.Equal(separate.Recurrence?.Frequency, invite.Recurrence?.Frequency);
        Assert.Equal((separate.Uid, separate.Sequence, separate.IsSingleOccurrence), (invite.Uid, invite.Sequence, invite.IsSingleOccurrence));
    }

    [Fact]
    public void A_short_date_list_gives_the_same_times_as_the_library_loading_the_original_line()
    {
        // 數量少時程式庫直接載入原來的多值行也很快：以它為準比較時區觀測的結果
        string text = Resource(200, oneLine: true, method: "REQUEST");
        IcalCalendar original = IcalCalendar.Load(text)!;
        CalendarTime expected = new CalendarTimeZoneResolver(original).TimeOf(original.Events.Single().DtStart!);

        CalendarEventComponent parsed = Assert.Single(Assert.Single(CalendarResourceParser.Parse(text, Me).Groups).Components);
        CalendarInvite invite = CalendarInviteParser.Parse(text, TimeZoneInfo.Utc)!;

        Assert.Equal(expected, parsed.Start);
        Assert.Equal(expected.Instant, invite.Time.Start);
    }

    [Fact]
    public void A_folded_date_list_with_quoted_commas_in_its_parameters_is_read_as_before()
    {
        string text = DateList("EXDATE;X-NOTE=\"a, b: c\";TZID=Many Dates:20260713T090000,20260720T090000,\r\n 20260727T090000");
        IcalCalendar original = IcalCalendar.Load(text)!;
        CalendarTime expected = new CalendarTimeZoneResolver(original).TimeOf(original.Events.Single().DtStart!);

        CalendarEventComponent parsed = Assert.Single(Assert.Single(CalendarResourceParser.Parse(text, Me).Groups).Components);

        Assert.True(parsed.IsRecurring);
        Assert.Equal(expected, parsed.Start);
        Assert.Equal(new DateTimeOffset(2026, 7, 6, 9, 0, 0, TimeSpan.FromMinutes(90)), parsed.Start.Instant);
    }

    [Fact]
    public void A_date_list_with_an_empty_value_stays_unreadable_as_the_library_reads_it()
    {
        string text = DateList("EXDATE;TZID=Many Dates:20260713T090000,,20260720T090000");

        Assert.ThrowsAny<Exception>(() => IcalCalendar.Load(text));
        Assert.Equal(CalendarResourceStatus.Unreadable, CalendarResourceParser.Parse(text, Me).Status);
        Assert.Null(CalendarInviteParser.Parse(text, TimeZoneInfo.Utc));
    }

    private static string DateList(string line) =>
        Text(
        [
            .. Zone(3, oneLine: true),
            .. Event("weekly@example.org", ["DTSTART;TZID=Many Dates:20260706T090000", "RRULE:FREQ=WEEKLY", line, "ATTENDEE;PARTSTAT=NEEDS-ACTION:mailto:me@example.com"]),
        ]);

    /// <summary>
    /// 一個自訂時區（觀測中有 <paramref name="count"/> 個 RDATE）中每週一的系列（有 <paramref name="count"/> 個 EXDATE），
    /// 日期清單寫在一行（<paramref name="oneLine"/>）或每行一個。
    /// </summary>
    private static string Resource(int count, bool oneLine, string? method = null) =>
        Text(
        [
            .. method is null ? [] : new[] { "METHOD:" + method },
            .. Zone(count, oneLine),
            .. Event(
                "weekly@example.org",
                [
                    "DTSTART;TZID=Many Dates:20260706T090000",
                    "DTEND;TZID=Many Dates:20260706T100000",
                    "RRULE:FREQ=WEEKLY",
                    .. Dates("EXDATE;TZID=Many Dates", Enumerable.Range(1, count).Select(week => new DateTime(2026, 7, 6, 9, 0, 0).AddDays(7 * week)), oneLine),
                    "ORGANIZER:mailto:organizer@example.org",
                    "ATTENDEE;PARTSTAT=NEEDS-ACTION:mailto:me@example.com",
                ]),
        ]);

    /// <summary>固定 +01:30 的時區；它唯一的觀測以 <paramref name="count"/> 個 RDATE 列出開始的時刻。</summary>
    private static string[] Zone(int count, bool oneLine) =>
    [
        "BEGIN:VTIMEZONE",
        "TZID:Many Dates",
        "BEGIN:STANDARD",
        "DTSTART:19700101T000000",
        .. Dates("RDATE", Enumerable.Range(1, count).Select(day => new DateTime(1970, 1, 1).AddDays(day)), oneLine),
        "TZOFFSETFROM:+0130",
        "TZOFFSETTO:+0130",
        "END:STANDARD",
        "END:VTIMEZONE",
    ];

    private static string[] Dates(string prefix, IEnumerable<DateTime> dates, bool oneLine)
    {
        List<string> values = [.. dates.Select(date => date.ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture))];
        return oneLine ? [prefix + ":" + string.Join(',', values)] : [.. values.Select(value => prefix + ":" + value)];
    }
}
