using System.Globalization;
using MailDesk.Core.Snooze;

namespace MailDesk.Core.Tests.Snooze;

/// <summary>
/// 稍後處理的時間選項：今天稍晚進位到整點、已過的今晚改到明天、週末時的本週末是下週六、下週一、
/// 下個月沒有同一天時取月底，以及以本機時區換成絕對時間（含日光節約跳過與重複的時刻）。
/// </summary>
public sealed class SnoozeTimesTests
{
    // 2026-12-01 是星期二
    [Theory]
    [InlineData("2026-12-01T15:30", SnoozeChoice.LaterToday, "2026-12-01T19:00")]
    [InlineData("2026-12-01T16:00", SnoozeChoice.LaterToday, "2026-12-01T19:00")]
    [InlineData("2026-12-01T22:10", SnoozeChoice.LaterToday, "2026-12-02T02:00")]
    [InlineData("2026-12-01T00:30", SnoozeChoice.Tonight, "2026-12-01T19:00")]
    [InlineData("2026-12-01T18:59", SnoozeChoice.Tonight, "2026-12-01T19:00")]
    [InlineData("2026-12-01T19:00", SnoozeChoice.Tonight, "2026-12-02T19:00")]
    [InlineData("2026-12-31T23:30", SnoozeChoice.Tonight, "2027-01-01T19:00")]
    [InlineData("2026-12-01T15:30", SnoozeChoice.Tomorrow, "2026-12-02T08:00")]
    [InlineData("2026-12-31T23:00", SnoozeChoice.Tomorrow, "2027-01-01T08:00")]
    [InlineData("2026-12-01T15:30", SnoozeChoice.ThisWeekend, "2026-12-05T08:00")]
    [InlineData("2026-12-04T23:00", SnoozeChoice.ThisWeekend, "2026-12-05T08:00")]
    [InlineData("2026-12-05T07:00", SnoozeChoice.ThisWeekend, "2026-12-12T08:00")]
    [InlineData("2026-12-06T20:00", SnoozeChoice.ThisWeekend, "2026-12-12T08:00")]
    [InlineData("2026-12-01T15:30", SnoozeChoice.NextWeek, "2026-12-07T08:00")]
    [InlineData("2026-12-06T20:00", SnoozeChoice.NextWeek, "2026-12-07T08:00")]
    [InlineData("2026-12-07T07:00", SnoozeChoice.NextWeek, "2026-12-14T08:00")]
    [InlineData("2026-12-01T15:30", SnoozeChoice.NextMonth, "2027-01-01T08:00")]
    [InlineData("2026-12-31T20:00", SnoozeChoice.NextMonth, "2027-01-31T08:00")]
    [InlineData("2027-01-31T09:00", SnoozeChoice.NextMonth, "2027-02-28T08:00")]
    [InlineData("2028-01-30T09:00", SnoozeChoice.NextMonth, "2028-02-29T08:00")]
    [InlineData("2026-03-31T09:00", SnoozeChoice.NextMonth, "2026-04-30T08:00")]
    public void Each_choice_is_computed_from_the_local_date_and_clock(string now, SnoozeChoice choice, string expected)
    {
        DateTime local = SnoozeTimes.LocalTimeFor(choice, Parse(now));

        Assert.Equal(Parse(expected), local);
    }

    [Fact]
    public void The_choices_are_listed_from_the_soonest()
    {
        Assert.Equal(
            [SnoozeChoice.LaterToday, SnoozeChoice.Tonight, SnoozeChoice.Tomorrow, SnoozeChoice.ThisWeekend, SnoozeChoice.NextWeek, SnoozeChoice.NextMonth],
            SnoozeTimes.Choices);
    }

    [Fact]
    public void The_same_instant_gives_different_times_in_different_time_zones()
    {
        TimeZoneInfo taipei = TimeZoneInfo.CreateCustomTimeZone("Test+08", TimeSpan.FromHours(8), "Test+08", "Test+08");
        TimeZoneInfo minusFive = TimeZoneInfo.CreateCustomTimeZone("Test-05", TimeSpan.FromHours(-5), "Test-05", "Test-05");

        // 台北 15:30，是 UTC−5 的凌晨 02:30
        var now = new DateTimeOffset(2026, 12, 1, 7, 30, 0, TimeSpan.Zero);

        Assert.Equal(new DateTimeOffset(2026, 12, 1, 19, 0, 0, TimeSpan.FromHours(8)), SnoozeTimes.For(SnoozeChoice.Tonight, now, taipei));
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 19, 0, 0, TimeSpan.FromHours(-5)), SnoozeTimes.For(SnoozeChoice.Tonight, now, minusFive));
        Assert.Equal(new DateTimeOffset(2026, 12, 2, 8, 0, 0, TimeSpan.FromHours(8)), SnoozeTimes.For(SnoozeChoice.Tomorrow, now, taipei));
        Assert.Equal(new DateTimeOffset(2026, 12, 2, 8, 0, 0, TimeSpan.FromHours(-5)), SnoozeTimes.For(SnoozeChoice.Tomorrow, now, minusFive));
    }

    [Fact]
    public void A_time_skipped_when_daylight_saving_starts_moves_to_the_first_time_that_exists()
    {
        // 這個時區在 3 月 8 日 08:00 撥快到 09:00
        TimeZoneInfo zone = DaylightZone();
        var now = new DateTimeOffset(2026, 3, 7, 12, 0, 0, TimeSpan.FromHours(-5));

        DateTimeOffset tomorrow = SnoozeTimes.For(SnoozeChoice.Tomorrow, now, zone);

        Assert.Equal(new DateTimeOffset(2026, 3, 8, 9, 0, 0, TimeSpan.FromHours(-4)), tomorrow);
    }

    [Fact]
    public void A_time_repeated_when_daylight_saving_ends_is_the_first_of_the_two()
    {
        // 這個時區在 11 月 1 日 19:30 撥慢到 18:30，所以 19:00 出現兩次
        TimeZoneInfo zone = DaylightZone();
        var now = new DateTimeOffset(2026, 11, 1, 12, 0, 0, TimeSpan.FromHours(-4));

        DateTimeOffset tonight = SnoozeTimes.For(SnoozeChoice.Tonight, now, zone);

        Assert.Equal(new DateTimeOffset(2026, 11, 1, 19, 0, 0, TimeSpan.FromHours(-4)), tonight);
    }

    [Fact]
    public void Wake_on_reply_is_on_by_default()
    {
        Assert.True(SnoozePreferences.Default.WakeOnReply);
        Assert.Equal("snooze", SnoozePreferences.SectionName);
    }

    private static DateTime Parse(string value) => DateTime.Parse(value, CultureInfo.InvariantCulture);

    private static TimeZoneInfo DaylightZone()
    {
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            new DateTime(2026, 1, 1),
            new DateTime(2026, 12, 31),
            TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 8, 0, 0), 3, 8),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 19, 30, 0), 11, 1));
        return TimeZoneInfo.CreateCustomTimeZone("Test-05/-04", TimeSpan.FromHours(-5), "Test", "Test standard", "Test daylight", [rule]);
    }
}
