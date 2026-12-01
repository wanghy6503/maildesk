using System.Globalization;
using MailDesk.Presentation.Mailbox;

namespace MailDesk.Presentation.Tests.Mailbox;

public sealed class DateGroupTests
{
    private static readonly TimeZoneInfo Zone = FixedTimeProvider.Taipei;

    // 2026-12-24 是星期四；一週從星期日開始時，本週是 20 到 26 日，上週是 13 到 19 日
    [Theory]
    [InlineData(24, DateGroupKind.Today)]
    [InlineData(23, DateGroupKind.Yesterday)]
    [InlineData(22, DateGroupKind.ThisWeek)]
    [InlineData(20, DateGroupKind.ThisWeek)]
    [InlineData(19, DateGroupKind.LastWeek)]
    [InlineData(13, DateGroupKind.LastWeek)]
    [InlineData(12, DateGroupKind.ThisMonth)]
    [InlineData(1, DateGroupKind.ThisMonth)]
    public void Days_of_this_month_fall_into_today_yesterday_this_week_last_week_or_this_month(int day, DateGroupKind expected)
    {
        DateGroup group = DateGroup.For(At(2026, 12, day), FixedTimeProvider.Thursday, Zone, DayOfWeek.Sunday);

        Assert.Equal(expected, group.Kind);
    }

    [Fact]
    public void Earlier_dates_are_grouped_by_month()
    {
        Assert.Equal(new DateGroup(DateGroupKind.Month, 2026, 11), DateGroup.For(At(2026, 11, 30), FixedTimeProvider.Thursday, Zone, DayOfWeek.Sunday));
        Assert.Equal(new DateGroup(DateGroupKind.Month, 2025, 12), DateGroup.For(At(2025, 12, 31), FixedTimeProvider.Thursday, Zone, DayOfWeek.Sunday));
    }

    [Fact]
    public void Yesterday_wins_over_last_week_and_last_week_wins_over_this_month()
    {
        var sunday = new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.FromHours(8));

        Assert.Equal(DateGroupKind.Yesterday, DateGroup.For(At(2026, 12, 19), sunday, Zone, DayOfWeek.Sunday).Kind);
        Assert.Equal(DateGroupKind.LastWeek, DateGroup.For(At(2026, 12, 13), sunday, Zone, DayOfWeek.Sunday).Kind);
        Assert.Equal(DateGroupKind.ThisMonth, DateGroup.For(At(2026, 12, 12), sunday, Zone, DayOfWeek.Sunday).Kind);
    }

    [Fact]
    public void Last_week_can_reach_into_the_previous_month()
    {
        var third = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.FromHours(8));

        Assert.Equal(DateGroupKind.LastWeek, DateGroup.For(At(2026, 11, 25), third, Zone, DayOfWeek.Sunday).Kind);
        Assert.Equal(DateGroupKind.Month, DateGroup.For(At(2026, 11, 21), third, Zone, DayOfWeek.Sunday).Kind);
    }

    [Fact]
    public void The_first_day_of_the_week_follows_the_culture_setting()
    {
        // 星期一開始時，本週是 21 到 27 日，所以 20 日屬於上週
        Assert.Equal(DateGroupKind.LastWeek, DateGroup.For(At(2026, 12, 20), FixedTimeProvider.Thursday, Zone, DayOfWeek.Monday).Kind);
        Assert.Equal(DateGroupKind.ThisWeek, DateGroup.For(At(2026, 12, 20), FixedTimeProvider.Thursday, Zone, DayOfWeek.Sunday).Kind);
    }

    [Fact]
    public void Future_times_count_as_today()
    {
        Assert.Equal(DateGroupKind.Today, DateGroup.For(FixedTimeProvider.Thursday.AddDays(2), FixedTimeProvider.Thursday, Zone, DayOfWeek.Sunday).Kind);
    }

    [Fact]
    public void Group_titles_are_localized()
    {
        using (CultureScope.Chinese())
        {
            Assert.Equal(
                ["今天", "昨天", "本週", "上週", "本月"],
                new[] { DateGroupKind.Today, DateGroupKind.Yesterday, DateGroupKind.ThisWeek, DateGroupKind.LastWeek, DateGroupKind.ThisMonth }
                    .Select(kind => new DateGroup(kind).Title));
            Assert.Equal(
                new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Unspecified).ToString("Y", CultureInfo.CurrentCulture),
                new DateGroup(DateGroupKind.Month, 2026, 11).Title);
        }

        using (CultureScope.English())
        {
            Assert.Equal("Last week", new DateGroup(DateGroupKind.LastWeek).Title);
        }
    }

    private static DateTimeOffset At(int year, int month, int day) => new(year, month, day, 12, 0, 0, TimeSpan.FromHours(8));
}
