using Ical.Net;
using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;
using MailDesk.Infrastructure.Calendar.TimeZones;
using NodaTime;
using static MailDesk.Infrastructure.Tests.Calendar.CalendarSamples;
using IcalCalendar = Ical.Net.Calendar;
using IcalPeriod = Ical.Net.DataTypes.Period;

namespace MailDesk.Infrastructure.Tests.Calendar.TimeZones;

/// <summary>
/// 給 Ical.Net 用的工作複本：自訂時區的系列可以展開、每個帶時區的值都被改寫而牆上時間不變、不同檔案的同名定義互不影響，
/// 以及全域解析的安裝與登錄表在多執行緒下正確。
/// </summary>
public sealed class IcalWorkingCopyTests
{
    /// <summary>南半球的自訂時區中每週一次、跨過 4 月 5 日結束日光節約時間的系列。</summary>
    private static readonly string[] SouthernSeries =
    [
        .. CustomizedSouthern,
        .. Event(
            "weekly@example.org",
            "DTSTART;TZID=Customized Time Zone:20260329T090000",
            "DTEND;TZID=Customized Time Zone:20260329T100000",
            "RRULE:FREQ=WEEKLY;COUNT=4",
            "EXDATE;TZID=Customized Time Zone:20260412T090000"),
        .. Event(
            "weekly@example.org",
            "RECURRENCE-ID;TZID=Customized Time Zone:20260419T090000",
            "DTSTART;TZID=Customized Time Zone:20260419T140000",
            "DTEND;TZID=Customized Time Zone:20260419T150000"),
    ];

    [Fact]
    public void A_customized_zone_cannot_be_expanded_as_it_is_written()
    {
        IcalCalendar calendar = Load(SouthernSeries);

        Assert.ThrowsAny<ArgumentException>(() => calendar.GetOccurrences(new CalDateTime(2026, 3, 1, 0, 0, 0, "UTC")).ToList());
    }

    [Fact]
    public void After_its_tzids_are_resolved_a_customized_zone_is_expanded_with_its_exceptions()
    {
        IcalCalendar calendar = Load(SouthernSeries);

        IcalWorkingCopy.ResolveTimeZones(calendar);

        Assert.Equal(
            [
                new DateTime(2026, 3, 28, 22, 0, 0, DateTimeKind.Utc),
                new DateTime(2026, 4, 4, 23, 0, 0, DateTimeKind.Utc),
                new DateTime(2026, 4, 19, 4, 0, 0, DateTimeKind.Utc),
            ],
            Starts(calendar));
    }

    [Fact]
    public void Every_zoned_value_gets_the_resolved_identifier_and_keeps_its_wall_time()
    {
        IcalCalendar calendar = Load(
        [
            .. Event(
                "series@example.org",
                "DTSTART;TZID=Taipei Standard Time:20261207T090000",
                "DTEND;TZID=Not A Real Zone:20261207T100000",
                "RRULE:FREQ=DAILY;COUNT=5",
                "EXDATE;TZID=Taipei Standard Time:20261208T090000,20261209T090000",
                "EXDATE:20261210T010000Z",
                "RDATE;VALUE=PERIOD;TZID=Taipei Standard Time:20261231T090000/PT2H",
                "RECURRENCE-ID;TZID=/Asia/Taipei;RANGE=THISANDFUTURE:20261211T090000"),
        ]);
        CalendarEvent item = calendar.Events.Single();

        IcalWorkingCopy.ResolveTimeZones(calendar);

        Assert.Equal(("Asia/Taipei", new DateTime(2026, 12, 7, 9, 0, 0)), (item.DtStart!.TzId, item.DtStart.Value));
        Assert.True(item.DtEnd!.IsFloating);
        Assert.Equal(new DateTime(2026, 12, 7, 10, 0, 0), item.DtEnd.Value);
        Assert.Equal(("Asia/Taipei", RecurrenceRange.ThisAndFuture), (item.RecurrenceIdentifier!.StartTime.TzId, item.RecurrenceIdentifier.Range));
        List<CalDateTime> excluded = [.. Periods(item, "EXDATE").Select(period => period.StartTime)];
        Assert.Equal(3, excluded.Count);
        Assert.Contains(excluded, value => value.IsUtc && value.Value == new DateTime(2026, 12, 10, 1, 0, 0));
        Assert.Equal(2, excluded.Count(value => value.TzId == "Asia/Taipei"));
        IcalPeriod added = Assert.Single(Periods(item, "RDATE"));
        Assert.Equal(("Asia/Taipei", new DateTime(2026, 12, 31, 9, 0, 0)), (added.StartTime.TzId, added.StartTime.Value));
        Assert.Equal(TimeSpan.FromHours(2), added.Duration!.Value.ToTimeSpanUnspecified());
    }

    [Fact]
    public void Two_files_that_define_the_same_name_differently_keep_their_own_times()
    {
        string[] fixedZone = ["BEGIN:VTIMEZONE", "TZID:Customized Time Zone", "BEGIN:STANDARD", "DTSTART:16010101T000000", "TZOFFSETFROM:+0530", "TZOFFSETTO:+0530", "END:STANDARD", "END:VTIMEZONE"];
        IcalCalendar one = Load([.. fixedZone, .. Event("one@example.org", "DTSTART;TZID=Customized Time Zone:20260710T090000", "RRULE:FREQ=DAILY;COUNT=1")]);
        IcalCalendar two = Load([.. CustomizedSouthern, .. Event("two@example.org", "DTSTART;TZID=Customized Time Zone:20260710T090000", "RRULE:FREQ=DAILY;COUNT=1")]);

        IcalWorkingCopy.ResolveTimeZones(one);
        IcalWorkingCopy.ResolveTimeZones(two);

        Assert.Equal([new DateTime(2026, 7, 10, 3, 30, 0, DateTimeKind.Utc)], Starts(one));
        Assert.Equal([new DateTime(2026, 7, 9, 23, 0, 0, DateTimeKind.Utc)], Starts(two));
        Assert.NotEqual(one.Events.Single().DtStart!.TzId, two.Events.Single().DtStart!.TzId);
    }

    [Fact]
    public void A_resolved_definition_is_registered_under_its_identifier()
    {
        IcalCalendar calendar = Load(SouthernSeries);

        IcalWorkingCopy.ResolveTimeZones(calendar);

        string id = calendar.Events.First().DtStart!.TzId!;
        DateTimeZone zone = Assert.IsType<DateTimeZone>(CalendarTimeZoneRegistry.Find(id), exactMatch: false);
        Assert.Same(zone, TimeZoneResolvers.TimeZoneResolver(id));
        Assert.Equal("Asia/Taipei", TimeZoneResolvers.TimeZoneResolver("Asia/Taipei").Id);
    }

    [Fact]
    public void Installing_again_from_many_threads_keeps_the_one_installed_resolver()
    {
        CalendarTimeZoneRegistry.Install();
        Func<string, DateTimeZone> installed = TimeZoneResolvers.TimeZoneResolver;

        Parallel.For(0, 64, new ParallelOptions { CancellationToken = TestContext.Current.CancellationToken }, _ => CalendarTimeZoneRegistry.Install());

        Assert.Same(installed, TimeZoneResolvers.TimeZoneResolver);
    }

    [Fact]
    public void Preparing_and_expanding_from_many_threads_gives_the_same_results_as_one_thread()
    {
        List<string[]> samples =
        [
            SouthernSeries,
            [.. OutlookEastern, .. Event("eastern@example.org", "DTSTART;TZID=\"(UTC-05:00) Eastern Time (US & Canada)\":20260301T090000", "RRULE:FREQ=WEEKLY;COUNT=4")],
            [.. CustomizedSouthern.Select(line => line.Replace("BYDAY=1SU;BYMONTH=10", "BYDAY=2SU;BYMONTH=10", StringComparison.Ordinal)), .. Event("shifted@example.org", "DTSTART;TZID=Customized Time Zone:20260927T090000", "RRULE:FREQ=WEEKLY;COUNT=4")],
        ];
        List<List<DateTime>> expected = [.. samples.Select(lines => Prepared(lines))];
        var results = new List<DateTime>[96];

        Parallel.For(0, results.Length, new ParallelOptions { CancellationToken = TestContext.Current.CancellationToken }, index => results[index] = Prepared(samples[index % samples.Count]));

        for (int index = 0; index < results.Length; index++)
        {
            Assert.Equal(expected[index % samples.Count], results[index]);
        }
    }

    private static List<DateTime> Prepared(string[] lines)
    {
        IcalCalendar calendar = Load(lines);
        IcalWorkingCopy.ResolveTimeZones(calendar);
        return Starts(calendar);
    }

    private static List<DateTime> Starts(IcalCalendar calendar) =>
        [.. calendar.GetOccurrences(new CalDateTime(2026, 1, 1, 0, 0, 0, "UTC")).Take(20).Select(occurrence => occurrence.Period.StartTime.AsUtc)];

    private static IEnumerable<IcalPeriod> Periods(CalendarEvent item, string name) =>
        item.Properties.AllOf(name).SelectMany(property => property.Values.OfType<IEnumerable<IcalPeriod>>()).SelectMany(list => list);
}
