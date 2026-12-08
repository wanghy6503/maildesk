using System.Globalization;
using MailDesk.Presentation.Calendar;

namespace MailDesk.Presentation.Tests.Calendar;

public sealed class CalendarPeriodsTests
{
    private static readonly DateOnly Thursday = new(2026, 12, 24);

    [Fact]
    public void A_day_is_the_anchor_day_alone()
    {
        CalendarPeriod period = CalendarPeriods.For(CalendarViewMode.Day, Thursday, DayOfWeek.Sunday);

        Assert.Equal(new CalendarPeriod(CalendarViewMode.Day, Thursday, Thursday.AddDays(1)), period);
        Assert.Equal(1, period.DayCount);
    }

    [Theory]
    [InlineData(DayOfWeek.Sunday, "2026-12-20")]
    [InlineData(DayOfWeek.Monday, "2026-12-21")]
    [InlineData(DayOfWeek.Saturday, "2026-12-19")]
    [InlineData(DayOfWeek.Thursday, "2026-12-24")]
    public void A_week_starts_on_the_first_day_of_the_week_of_the_culture(DayOfWeek firstDay, string expectedStart)
    {
        CalendarPeriod period = CalendarPeriods.For(CalendarViewMode.Week, Thursday, firstDay);

        DateOnly start = DateOnly.Parse(expectedStart, CultureInfo.InvariantCulture);
        Assert.Equal(new CalendarPeriod(CalendarViewMode.Week, start, start.AddDays(7)), period);
        Assert.Equal(7, period.Days().Count());
    }

    [Theory]
    [InlineData("zh-TW", DayOfWeek.Sunday)]
    [InlineData("en-US", DayOfWeek.Sunday)]
    [InlineData("en-GB", DayOfWeek.Monday)]
    public void The_first_day_of_the_week_follows_the_interface_culture(string culture, DayOfWeek expected)
    {
        using var scope = new Commands.UiCultureScope(culture);

        var services = new CalendarServices(null!, null!, null!, null!, null!, null!, null!, TimeProvider.System, SynchronizationContext.Current ?? new SynchronizationContext());

        Assert.Equal(expected, services.FirstDayOfWeek);
    }

    [Fact]
    public void A_month_is_the_first_of_the_month_to_the_first_of_the_next()
    {
        CalendarPeriod period = CalendarPeriods.For(CalendarViewMode.Month, Thursday, DayOfWeek.Sunday);

        Assert.Equal(new CalendarPeriod(CalendarViewMode.Month, new DateOnly(2026, 12, 1), new DateOnly(2027, 1, 1)), period);
    }

    [Theory]
    [InlineData("2026-12-01", DayOfWeek.Sunday, "2026-11-29", "2027-01-03")]
    [InlineData("2026-12-01", DayOfWeek.Monday, "2026-11-30", "2027-01-04")]
    [InlineData("2026-02-01", DayOfWeek.Sunday, "2026-02-01", "2026-03-01")]
    [InlineData("2027-01-01", DayOfWeek.Sunday, "2026-12-27", "2027-02-07")]
    public void The_month_grid_covers_whole_weeks_around_the_month(string month, DayOfWeek firstDay, string expectedStart, string expectedEnd)
    {
        (DateOnly start, DateOnly end) = CalendarPeriods.MonthGrid(DateOnly.Parse(month, CultureInfo.InvariantCulture), firstDay);

        Assert.Equal(DateOnly.Parse(expectedStart, CultureInfo.InvariantCulture), start);
        Assert.Equal(DateOnly.Parse(expectedEnd, CultureInfo.InvariantCulture), end);
        Assert.Equal(0, (end.DayNumber - start.DayNumber) % 7);
    }

    [Fact]
    public void The_agenda_lists_thirty_days_and_loading_more_adds_thirty_more()
    {
        CalendarPeriod agenda = CalendarPeriods.For(CalendarViewMode.Agenda, Thursday, DayOfWeek.Sunday);
        CalendarPeriod more = CalendarPeriods.Extend(agenda);

        Assert.Equal(30, agenda.DayCount);
        Assert.Equal(Thursday, agenda.Start);
        Assert.Equal(Thursday, more.Start);
        Assert.Equal(60, more.DayCount);
        Assert.Throws<ArgumentException>(() => CalendarPeriods.Extend(CalendarPeriods.For(CalendarViewMode.Week, Thursday, DayOfWeek.Sunday)));
    }

    [Theory]
    [InlineData(CalendarViewMode.Day, 1, "2026-12-25")]
    [InlineData(CalendarViewMode.Day, -1, "2026-12-23")]
    [InlineData(CalendarViewMode.Week, 1, "2026-12-31")]
    [InlineData(CalendarViewMode.Week, -1, "2026-12-17")]
    [InlineData(CalendarViewMode.Month, 1, "2027-01-24")]
    [InlineData(CalendarViewMode.Agenda, 1, "2027-01-23")]
    [InlineData(CalendarViewMode.Agenda, -1, "2026-11-24")]
    public void Previous_and_next_move_by_the_length_of_the_view(CalendarViewMode mode, int direction, string expected)
    {
        Assert.Equal(DateOnly.Parse(expected, CultureInfo.InvariantCulture), CalendarPeriods.Step(mode, Thursday, direction));
    }

    [Fact]
    public void The_next_month_of_the_thirty_first_is_the_last_day_of_a_shorter_month()
    {
        Assert.Equal(new DateOnly(2027, 2, 28), CalendarPeriods.Step(CalendarViewMode.Month, new DateOnly(2027, 1, 31), 1));
    }

    [Fact]
    public void A_day_whose_midnight_is_skipped_by_daylight_saving_time_starts_at_the_first_existing_time()
    {
        // 日光節約時間在午夜開始的時區：3 月 1 日的 00:00 到 01:00 不存在
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            new DateTime(2020, 1, 1),
            new DateTime(2030, 12, 31),
            TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 0, 0, 0), 3, 1),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 1, 0, 0), 10, 1));
        TimeZoneInfo zone = TimeZoneInfo.CreateCustomTimeZone("Test-Midnight", TimeSpan.FromHours(-3), "Test", "Test", "Test DST", [rule]);

        DateTimeOffset start = CalendarPeriods.StartOfDay(new DateOnly(2026, 3, 1), zone);

        Assert.Equal(new DateTimeOffset(2026, 3, 1, 1, 0, 0, TimeSpan.FromHours(-2)), start);
        Assert.Equal(new DateTimeOffset(2026, 3, 2, 0, 0, 0, TimeSpan.FromHours(-2)), CalendarPeriods.StartOfDay(new DateOnly(2026, 3, 2), zone));
    }
}
