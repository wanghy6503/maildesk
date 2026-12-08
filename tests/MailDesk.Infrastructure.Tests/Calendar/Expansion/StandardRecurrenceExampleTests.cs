using System.Globalization;
using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Calendar;
using MailDesk.Infrastructure.Calendar.Expansion;
using static MailDesk.Infrastructure.Tests.Calendar.CalendarSamples;
using static MailDesk.Infrastructure.Tests.Calendar.Expansion.ExpansionTesting;

namespace MailDesk.Infrastructure.Tests.Calendar.Expansion;

/// <summary>
/// 重複規則的各種組合（每天、每週、每月、每年，間隔、次數、期限、各種 <c>BY</c> 部分與週的開始）：系列從美東時間（America/New_York）早上 9 點開始，以預期的牆上時間斷言；
/// 跨過日光節約時間的發生牆上時間不變。以秒或分鐘重複的範例依展開的上限只有第一次發生，以系列跨度確認規則本身的最後一次。
/// </summary>
public sealed class StandardRecurrenceExampleTests
{
    [Fact]
    public void Daily_for_ten_occurrences()
    {
        Expect("19970902T090000", ["RRULE:FREQ=DAILY;COUNT=10"], On(1997, 9, 9, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11));
    }

    [Fact]
    public void Daily_until_the_twenty_fourth_of_december()
    {
        Expect("19970902T090000", ["RRULE:FREQ=DAILY;UNTIL=19971224T000000Z"], Every(new DateTime(1997, 9, 2, 9, 0, 0), new DateTime(1997, 12, 23, 9, 0, 0), 1));
    }

    [Fact]
    public void Every_other_day_forever()
    {
        Expect("19970902T090000", ["RRULE:FREQ=DAILY;INTERVAL=2"], Every(new DateTime(1997, 9, 2, 9, 0, 0), new DateTime(1997, 12, 31, 9, 0, 0), 2), open: true);
    }

    [Fact]
    public void Every_ten_days_for_five_occurrences()
    {
        Expect("19970902T090000", ["RRULE:FREQ=DAILY;INTERVAL=10;COUNT=5"], [.. On(1997, 9, 9, 2, 12, 22), .. On(1997, 10, 9, 2, 12)]);
    }

    [Fact]
    public void Every_day_in_january_for_three_years_written_yearly_or_daily()
    {
        List<DateTime> expected = [.. new[] { 1998, 1999, 2000 }.SelectMany(year => Every(new DateTime(year, 1, 1, 9, 0, 0), new DateTime(year, 1, 31, 9, 0, 0), 1))];

        Expect("19980101T090000", ["RRULE:FREQ=YEARLY;UNTIL=20000131T140000Z;BYMONTH=1;BYDAY=SU,MO,TU,WE,TH,FR,SA"], expected);
        Expect("19980101T090000", ["RRULE:FREQ=DAILY;UNTIL=20000131T140000Z;BYMONTH=1"], expected);
    }

    [Fact]
    public void Weekly_for_ten_occurrences_keeps_its_wall_clock_when_daylight_saving_time_ends()
    {
        CalendarResourceExpansion expansion = Expect("19970902T090000", ["RRULE:FREQ=WEEKLY;COUNT=10"], [.. On(1997, 9, 9, 2, 9, 16, 23, 30), .. On(1997, 10, 9, 7, 14, 21, 28), .. On(1997, 11, 9, 4)]);

        Assert.Equal(new DateTime(1997, 10, 21, 13, 0, 0), expansion.Occurrences[7].StartsAt.UtcDateTime);
        Assert.Equal(new DateTime(1997, 10, 28, 14, 0, 0), expansion.Occurrences[8].StartsAt.UtcDateTime);
    }

    [Fact]
    public void Weekly_until_the_twenty_fourth_of_december()
    {
        Expect("19970902T090000", ["RRULE:FREQ=WEEKLY;UNTIL=19971224T000000Z"], Every(new DateTime(1997, 9, 2, 9, 0, 0), new DateTime(1997, 12, 23, 9, 0, 0), 7));
    }

    [Fact]
    public void Every_other_week_forever()
    {
        Expect(
            "19970902T090000",
            ["RRULE:FREQ=WEEKLY;INTERVAL=2;WKST=SU"],
            [.. On(1997, 9, 9, 2, 16, 30), .. On(1997, 10, 9, 14, 28), .. On(1997, 11, 9, 11, 25), .. On(1997, 12, 9, 9, 23), .. On(1998, 1, 9, 6, 20), .. On(1998, 2, 9, 3, 17)],
            open: true);
    }

    [Fact]
    public void Weekly_on_tuesday_and_thursday_for_five_weeks_written_with_until_or_count()
    {
        List<DateTime> expected = [.. On(1997, 9, 9, 2, 4, 9, 11, 16, 18, 23, 25, 30), .. On(1997, 10, 9, 2)];

        Expect("19970902T090000", ["RRULE:FREQ=WEEKLY;UNTIL=19971007T000000Z;WKST=SU;BYDAY=TU,TH"], expected);
        Expect("19970902T090000", ["RRULE:FREQ=WEEKLY;COUNT=10;WKST=SU;BYDAY=TU,TH"], expected);
    }

    [Fact]
    public void Every_other_week_on_monday_wednesday_and_friday_until_the_twenty_fourth_of_december()
    {
        Expect(
            "19970901T090000",
            ["RRULE:FREQ=WEEKLY;INTERVAL=2;UNTIL=19971224T000000Z;WKST=SU;BYDAY=MO,WE,FR"],
            [.. On(1997, 9, 9, 1, 3, 5, 15, 17, 19, 29), .. On(1997, 10, 9, 1, 3, 13, 15, 17, 27, 29, 31), .. On(1997, 11, 9, 10, 12, 14, 24, 26, 28), .. On(1997, 12, 9, 8, 10, 12, 22)]);
    }

    [Fact]
    public void Every_other_week_on_tuesday_and_thursday_for_eight_occurrences()
    {
        Expect("19970902T090000", ["RRULE:FREQ=WEEKLY;INTERVAL=2;COUNT=8;WKST=SU;BYDAY=TU,TH"], [.. On(1997, 9, 9, 2, 4, 16, 18, 30), .. On(1997, 10, 9, 2, 14, 16)]);
    }

    [Fact]
    public void Monthly_on_the_first_friday_for_ten_occurrences()
    {
        Expect(
            "19970905T090000",
            ["RRULE:FREQ=MONTHLY;COUNT=10;BYDAY=1FR"],
            [.. On(1997, 9, 9, 5), .. On(1997, 10, 9, 3), .. On(1997, 11, 9, 7), .. On(1997, 12, 9, 5), .. On(1998, 1, 9, 2), .. On(1998, 2, 9, 6), .. On(1998, 3, 9, 6), .. On(1998, 4, 9, 3), .. On(1998, 5, 9, 1), .. On(1998, 6, 9, 5)]);
    }

    [Fact]
    public void Monthly_on_the_first_friday_until_the_twenty_fourth_of_december()
    {
        Expect("19970905T090000", ["RRULE:FREQ=MONTHLY;UNTIL=19971224T000000Z;BYDAY=1FR"], [.. On(1997, 9, 9, 5), .. On(1997, 10, 9, 3), .. On(1997, 11, 9, 7), .. On(1997, 12, 9, 5)]);
    }

    [Fact]
    public void Every_other_month_on_the_first_and_last_sunday_for_ten_occurrences()
    {
        Expect(
            "19970907T090000",
            ["RRULE:FREQ=MONTHLY;INTERVAL=2;COUNT=10;BYDAY=1SU,-1SU"],
            [.. On(1997, 9, 9, 7, 28), .. On(1997, 11, 9, 2, 30), .. On(1998, 1, 9, 4, 25), .. On(1998, 3, 9, 1, 29), .. On(1998, 5, 9, 3, 31)]);
    }

    [Fact]
    public void Monthly_on_the_second_to_last_monday_for_six_months()
    {
        Expect(
            "19970922T090000",
            ["RRULE:FREQ=MONTHLY;COUNT=6;BYDAY=-2MO"],
            [.. On(1997, 9, 9, 22), .. On(1997, 10, 9, 20), .. On(1997, 11, 9, 17), .. On(1997, 12, 9, 22), .. On(1998, 1, 9, 19), .. On(1998, 2, 9, 16)]);
    }

    [Fact]
    public void Monthly_on_the_third_to_last_day_forever()
    {
        Expect(
            "19970928T090000",
            ["RRULE:FREQ=MONTHLY;BYMONTHDAY=-3"],
            [.. On(1997, 9, 9, 28), .. On(1997, 10, 9, 29), .. On(1997, 11, 9, 28), .. On(1997, 12, 9, 29), .. On(1998, 1, 9, 29), .. On(1998, 2, 9, 26)],
            open: true);
    }

    [Fact]
    public void Monthly_on_the_second_and_fifteenth_for_ten_occurrences()
    {
        Expect(
            "19970902T090000",
            ["RRULE:FREQ=MONTHLY;COUNT=10;BYMONTHDAY=2,15"],
            [.. On(1997, 9, 9, 2, 15), .. On(1997, 10, 9, 2, 15), .. On(1997, 11, 9, 2, 15), .. On(1997, 12, 9, 2, 15), .. On(1998, 1, 9, 2, 15)]);
    }

    [Fact]
    public void Monthly_on_the_first_and_last_day_for_ten_occurrences()
    {
        Expect(
            "19970930T090000",
            ["RRULE:FREQ=MONTHLY;COUNT=10;BYMONTHDAY=1,-1"],
            [.. On(1997, 9, 9, 30), .. On(1997, 10, 9, 1, 31), .. On(1997, 11, 9, 1, 30), .. On(1997, 12, 9, 1, 31), .. On(1998, 1, 9, 1, 31), .. On(1998, 2, 9, 1)]);
    }

    [Fact]
    public void Every_eighteen_months_on_the_tenth_to_fifteenth_for_ten_occurrences()
    {
        Expect("19970910T090000", ["RRULE:FREQ=MONTHLY;INTERVAL=18;COUNT=10;BYMONTHDAY=10,11,12,13,14,15"], [.. On(1997, 9, 9, 10, 11, 12, 13, 14, 15), .. On(1999, 3, 9, 10, 11, 12, 13)]);
    }

    [Fact]
    public void Every_tuesday_every_other_month()
    {
        Expect(
            "19970902T090000",
            ["RRULE:FREQ=MONTHLY;INTERVAL=2;BYDAY=TU"],
            [.. On(1997, 9, 9, 2, 9, 16, 23, 30), .. On(1997, 11, 9, 4, 11, 18, 25), .. On(1998, 1, 9, 6, 13, 20, 27), .. On(1998, 3, 9, 3, 10, 17, 24, 31)],
            open: true);
    }

    [Fact]
    public void Yearly_in_june_and_july_for_ten_occurrences()
    {
        Expect("19970610T090000", ["RRULE:FREQ=YEARLY;COUNT=10;BYMONTH=6,7"], [.. Enumerable.Range(1997, 5).SelectMany(year => (DateTime[])[new(year, 6, 10, 9, 0, 0), new(year, 7, 10, 9, 0, 0)])]);
    }

    [Fact]
    public void Every_other_year_in_january_february_and_march_for_ten_occurrences()
    {
        Expect(
            "19970310T090000",
            ["RRULE:FREQ=YEARLY;INTERVAL=2;COUNT=10;BYMONTH=1,2,3"],
            [new(1997, 3, 10, 9, 0, 0), .. new[] { 1999, 2001, 2003 }.SelectMany(year => (DateTime[])[new(year, 1, 10, 9, 0, 0), new(year, 2, 10, 9, 0, 0), new(year, 3, 10, 9, 0, 0)])]);
    }

    [Fact]
    public void Every_third_year_on_the_first_hundredth_and_two_hundredth_day_for_ten_occurrences()
    {
        Expect(
            "19970101T090000",
            ["RRULE:FREQ=YEARLY;INTERVAL=3;COUNT=10;BYYEARDAY=1,100,200"],
            [.. On(1997, 1, 9, 1), .. On(1997, 4, 9, 10), .. On(1997, 7, 9, 19), .. On(2000, 1, 9, 1), .. On(2000, 4, 9, 9), .. On(2000, 7, 9, 18), .. On(2003, 1, 9, 1), .. On(2003, 4, 9, 10), .. On(2003, 7, 9, 19), .. On(2006, 1, 9, 1)]);
    }

    [Fact]
    public void Every_twentieth_monday_of_the_year_forever()
    {
        Expect("19970519T090000", ["RRULE:FREQ=YEARLY;BYDAY=20MO"], [.. On(1997, 5, 9, 19), .. On(1998, 5, 9, 18), .. On(1999, 5, 9, 17)], open: true);
    }

    [Fact]
    public void Monday_of_week_number_twenty_forever()
    {
        Expect("19970512T090000", ["RRULE:FREQ=YEARLY;BYWEEKNO=20;BYDAY=MO"], [.. On(1997, 5, 9, 12), .. On(1998, 5, 9, 11), .. On(1999, 5, 9, 17)], open: true);
    }

    [Fact]
    public void Every_thursday_in_march_forever()
    {
        Expect("19970313T090000", ["RRULE:FREQ=YEARLY;BYMONTH=3;BYDAY=TH"], [.. On(1997, 3, 9, 13, 20, 27), .. On(1998, 3, 9, 5, 12, 19, 26), .. On(1999, 3, 9, 4, 11, 18, 25)], open: true);
    }

    [Fact]
    public void Every_thursday_in_june_july_and_august_forever()
    {
        Expect(
            "19970605T090000",
            ["RRULE:FREQ=YEARLY;BYDAY=TH;BYMONTH=6,7,8"],
            [
                .. On(1997, 6, 9, 5, 12, 19, 26), .. On(1997, 7, 9, 3, 10, 17, 24, 31), .. On(1997, 8, 9, 7, 14, 21, 28),
                .. On(1998, 6, 9, 4, 11, 18, 25), .. On(1998, 7, 9, 2, 9, 16, 23, 30), .. On(1998, 8, 9, 6, 13, 20, 27),
                .. On(1999, 6, 9, 3, 10, 17, 24), .. On(1999, 7, 9, 1, 8, 15, 22, 29), .. On(1999, 8, 9, 5, 12, 19, 26),
            ],
            open: true);
    }

    [Fact]
    public void Every_friday_the_thirteenth_forever_with_the_start_excluded()
    {
        Expect(
            "19970902T090000",
            ["EXDATE;TZID=America/New_York:19970902T090000", "RRULE:FREQ=MONTHLY;BYDAY=FR;BYMONTHDAY=13"],
            [.. On(1998, 2, 9, 13), .. On(1998, 3, 9, 13), .. On(1998, 11, 9, 13), .. On(1999, 8, 9, 13), .. On(2000, 10, 9, 13)],
            open: true);
    }

    [Fact]
    public void The_first_saturday_after_the_first_sunday_of_the_month_forever()
    {
        Expect(
            "19970913T090000",
            ["RRULE:FREQ=MONTHLY;BYDAY=SA;BYMONTHDAY=7,8,9,10,11,12,13"],
            [.. On(1997, 9, 9, 13), .. On(1997, 10, 9, 11), .. On(1997, 11, 9, 8), .. On(1997, 12, 9, 13), .. On(1998, 1, 9, 10), .. On(1998, 2, 9, 7), .. On(1998, 3, 9, 7), .. On(1998, 4, 9, 11), .. On(1998, 5, 9, 9), .. On(1998, 6, 9, 13)],
            open: true);
    }

    [Fact]
    public void Every_four_years_the_first_tuesday_after_a_monday_in_november()
    {
        Expect(
            "19961105T090000",
            ["RRULE:FREQ=YEARLY;INTERVAL=4;BYMONTH=11;BYDAY=TU;BYMONTHDAY=2,3,4,5,6,7,8"],
            [.. On(1996, 11, 9, 5), .. On(2000, 11, 9, 7), .. On(2004, 11, 9, 2)],
            open: true);
    }

    [Fact]
    public void The_third_tuesday_wednesday_or_thursday_of_the_month_for_three_months()
    {
        Expect("19970904T090000", ["RRULE:FREQ=MONTHLY;COUNT=3;BYDAY=TU,WE,TH;BYSETPOS=3"], [.. On(1997, 9, 9, 4), .. On(1997, 10, 9, 7), .. On(1997, 11, 9, 6)]);
    }

    [Fact]
    public void The_second_to_last_weekday_of_the_month()
    {
        Expect(
            "19970929T090000",
            ["RRULE:FREQ=MONTHLY;BYDAY=MO,TU,WE,TH,FR;BYSETPOS=-2"],
            [.. On(1997, 9, 9, 29), .. On(1997, 10, 9, 30), .. On(1997, 11, 9, 27), .. On(1997, 12, 9, 30), .. On(1998, 1, 9, 29), .. On(1998, 2, 9, 26), .. On(1998, 3, 9, 30)],
            open: true);
    }

    /// <summary>
    /// 期限是 UTC 17 點（美東夏令時間 13 點）而且包含在內：9 點與 12 點在期限之前，15 點已經在期限之後，所以系列只有兩次。
    /// </summary>
    [Fact]
    public void Every_three_hours_on_one_day_stops_at_its_until_in_utc()
    {
        Expect("19970902T090000", ["RRULE:FREQ=HOURLY;INTERVAL=3;UNTIL=19970902T170000Z"], [new(1997, 9, 2, 9, 0, 0), new(1997, 9, 2, 12, 0, 0)]);
    }

    [Fact]
    public void Every_fifteen_minutes_for_six_occurrences_shows_only_the_first_and_the_rule_ends_at_the_sixth()
    {
        ExpectFirstOnly("RRULE:FREQ=MINUTELY;INTERVAL=15;COUNT=6", new DateTime(1997, 9, 2, 14, 15, 0, DateTimeKind.Utc));
    }

    [Fact]
    public void Every_hour_and_a_half_for_four_occurrences_shows_only_the_first_and_the_rule_ends_at_the_fourth()
    {
        ExpectFirstOnly("RRULE:FREQ=MINUTELY;INTERVAL=90;COUNT=4", new DateTime(1997, 9, 2, 17, 30, 0, DateTimeKind.Utc));
    }

    [Fact]
    public void Every_twenty_minutes_from_nine_to_four_forty_every_day()
    {
        int[] hours = [9, 10, 11, 12, 13, 14, 15, 16];
        List<DateTime> day(int date) => [.. hours.SelectMany(hour => new[] { 0, 20, 40 }.Select(minute => new DateTime(1997, 9, date, hour, minute, 0)))];

        Expect("19970902T090000", ["RRULE:FREQ=DAILY;BYHOUR=9,10,11,12,13,14,15,16;BYMINUTE=0,20,40"], [.. day(2), .. day(3)], open: true);

        // 以分鐘重複的寫法依展開的上限只有第一次
        CalendarResourceExpansion minutely = Expand(Series("19970902T090000", "RRULE:FREQ=MINUTELY;INTERVAL=20;BYHOUR=9,10,11,12,13,14,15,16"), "1997-09-02T00:00:00Z", "1997-09-04T00:00:00Z");
        Assert.Equal(CalendarExpansion.FirstOnly, Flag(minutely));
        Assert.Equal([new DateTime(1997, 9, 2, 9, 0, 0)], Starts(minutely));
    }

    [Fact]
    public void The_week_start_decides_which_days_an_every_other_week_rule_produces()
    {
        Expect("19970805T090000", ["RRULE:FREQ=WEEKLY;INTERVAL=2;COUNT=4;BYDAY=TU,SU;WKST=MO"], On(1997, 8, 9, 5, 10, 19, 24));
        Expect("19970805T090000", ["RRULE:FREQ=WEEKLY;INTERVAL=2;COUNT=4;BYDAY=TU,SU;WKST=SU"], On(1997, 8, 9, 5, 17, 19, 31));
    }

    [Fact]
    public void An_invalid_date_such_as_the_thirtieth_of_february_is_skipped()
    {
        Expect("20070115T090000", ["RRULE:FREQ=MONTHLY;BYMONTHDAY=15,30;COUNT=5"], [.. On(2007, 1, 9, 15, 30), .. On(2007, 2, 9, 15), .. On(2007, 3, 9, 15, 30)]);
    }

    private static string[] Series(string start, params string[] lines) =>
        Event("example@example.com", [$"DTSTART;TZID=America/New_York:{start}", .. lines]);

    /// <summary>
    /// 以美東的系列展開，斷言牆上時間依序完全相同。有結束的規則以延伸到最後一次之後兩年的視窗確認沒有更多的發生；
    /// 沒有結束的（<paramref name="open"/>）視窗到最後一個預期的日子為止。
    /// </summary>
    private static CalendarResourceExpansion Expect(string start, string[] lines, List<DateTime> expected, bool open = false)
    {
        DateTime first = expected[0].Date;
        DateTime last = expected[^1].Date.AddDays(1);
        CalendarResourceExpansion expansion = Expand(
            Series(start, lines),
            first.ToString("yyyy-MM-dd'T'00:00:00'Z'", CultureInfo.InvariantCulture),
            (open ? last : last.AddYears(2)).ToString("yyyy-MM-dd'T'00:00:00'Z'", CultureInfo.InvariantCulture));

        Assert.Equal(expected, Starts(expansion));
        Assert.Equal(CalendarExpansion.Complete, Flag(expansion));
        Assert.All(expansion.Occurrences, occurrence => Assert.True(occurrence.IsRecurring));
        return expansion;
    }

    private static void ExpectFirstOnly(string rule, DateTime lastUtc)
    {
        string[] series = Series("19970902T090000", rule);
        CalendarResourceExpansion expansion = Expand(series, "1997-09-02T00:00:00Z", "1997-09-03T00:00:00Z");

        Assert.Equal(CalendarExpansion.FirstOnly, Flag(expansion));
        Assert.Equal([new DateTime(1997, 9, 2, 9, 0, 0)], Starts(expansion));
        CalendarSeriesSpan span = Assert.Single(new CalendarSeriesSpans().Compute(Text(series))).Value;
        Assert.Equal(lastUtc, span.End!.Value.UtcDateTime);
    }

    private static List<DateTime> Every(DateTime first, DateTime last, int days)
    {
        List<DateTime> walls = [];
        for (DateTime wall = first; wall <= last; wall = wall.AddDays(days))
        {
            walls.Add(wall);
        }

        return walls;
    }
}
