using MailDesk.Core.Search;

namespace MailDesk.Core.Tests.Search;

public sealed class SearchValuesTests
{
    [Theory]
    [InlineData("2026-03-05", 2026, 3, 5)]
    [InlineData("2026/3/5", 2026, 3, 5)]
    [InlineData("2024-02-29", 2024, 2, 29)]
    [InlineData(" 2026-12-31 ", 2026, 12, 31)]
    public void Explicit_dates_are_parsed(string value, int year, int month, int day)
    {
        Assert.True(SearchValues.TryParseDate(value, out SearchDate date));
        Assert.Equal(new SearchDate(SearchDateKind.Date, new DateOnly(year, month, day)), date);
    }

    [Theory]
    [InlineData("2025-02-29")]
    [InlineData("2026-00-10")]
    [InlineData("2026-04-31")]
    [InlineData("2026-4")]
    [InlineData("2026/04-01")]
    [InlineData("0000-01-01")]
    [InlineData("２０２６-01-01")]
    [InlineData("")]
    public void Impossible_or_malformed_dates_are_rejected(string value) =>
        Assert.False(SearchValues.TryParseDate(value, out _));

    [Fact]
    public void Today_and_yesterday_resolve_against_the_given_day()
    {
        var today = new DateOnly(2026, 3, 1);
        Assert.True(SearchValues.TryParseDate("Today", out SearchDate t));
        Assert.True(SearchValues.TryParseDate("YESTERDAY", out SearchDate y));

        Assert.Equal(today, t.Resolve(today));
        Assert.Equal(new DateOnly(2026, 2, 28), y.Resolve(today));
    }

    [Theory]
    [InlineData("3d", 2026, 3, 28)]
    [InlineData("2w", 2026, 3, 17)]
    [InlineData("1m", 2026, 2, 28)]
    [InlineData("13M", 2025, 2, 28)]
    [InlineData("1y", 2025, 3, 31)]
    [InlineData("0d", 2026, 3, 31)]
    public void Relative_times_count_days_weeks_and_calendar_months_and_years_back_from_today(string value, int year, int month, int day)
    {
        Assert.True(SearchValues.TryParseRelativeTime(value, out SearchRelativeTime time));
        Assert.Equal(new DateOnly(year, month, day), time.Start(new DateOnly(2026, 3, 31)));
    }

    [Fact]
    public void A_relative_time_beyond_the_calendar_starts_at_its_beginning()
    {
        Assert.True(SearchValues.TryParseRelativeTime("2147483647w", out SearchRelativeTime time));
        Assert.Equal(DateOnly.MinValue, time.Start(new DateOnly(2026, 3, 31)));
    }

    [Theory]
    [InlineData("0", 0L)]
    [InlineData("512", 512L)]
    [InlineData("10k", 10_240L)]
    [InlineData("10K", 10_240L)]
    [InlineData("2m", 2_097_152L)]
    [InlineData("8796093022207m", 8_796_093_022_207L * 1024 * 1024)]
    public void Sizes_are_bytes_with_optional_binary_multipliers(string value, long bytes)
    {
        Assert.True(SearchValues.TryParseSize(value, out long parsed));
        Assert.Equal(bytes, parsed);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("1.5k")]
    [InlineData("1g")]
    [InlineData("m")]
    [InlineData("8796093022208m")]
    public void Malformed_or_overflowing_sizes_are_rejected(string value) =>
        Assert.False(SearchValues.TryParseSize(value, out _));

    [Fact]
    public void The_start_of_a_day_is_local_midnight_in_the_zone()
    {
        TimeZoneInfo taipei = TimeZoneInfo.CreateCustomTimeZone("Test/Plus8", TimeSpan.FromHours(8), "UTC+8", "UTC+8");

        DateTimeOffset start = SearchValues.StartOfDay(new DateOnly(2026, 3, 5), taipei);

        Assert.Equal(new DateTimeOffset(2026, 3, 4, 16, 0, 0, TimeSpan.Zero), start.ToUniversalTime());
        Assert.Equal(new DateOnly(2026, 3, 5), SearchValues.Today(new DateTimeOffset(2026, 3, 4, 16, 0, 0, TimeSpan.Zero), taipei));
        Assert.Equal(new DateOnly(2026, 3, 4), SearchValues.Today(new DateTimeOffset(2026, 3, 4, 15, 59, 59, TimeSpan.Zero), taipei));
    }

    [Fact]
    public void A_midnight_skipped_by_daylight_saving_starts_at_the_first_existing_moment()
    {
        // 3 月 10 日 0 時起跳到 1 時：當天的 0 時不存在
        TimeZoneInfo.AdjustmentRule rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            new DateTime(2000, 1, 1),
            new DateTime(2099, 12, 31),
            TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 0, 0, 0), 3, 10),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 1, 0, 0), 11, 1));
        TimeZoneInfo zone = TimeZoneInfo.CreateCustomTimeZone("Test/MidnightGap", TimeSpan.FromHours(-3), "gap", "standard", "daylight", [rule]);

        DateTimeOffset start = SearchValues.StartOfDay(new DateOnly(2026, 3, 10), zone);

        Assert.Equal(new DateTimeOffset(2026, 3, 10, 1, 0, 0, TimeSpan.FromHours(-2)), start);
    }
}
