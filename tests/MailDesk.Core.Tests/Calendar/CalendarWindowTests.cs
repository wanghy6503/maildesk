using MailDesk.Core.Calendar;

namespace MailDesk.Core.Tests.Calendar;

/// <summary>視窗與一段時間的重疊：半開區間，長度為零的時間在視窗開始的那一刻也算。</summary>
public sealed class CalendarWindowTests
{
    private static readonly DateTimeOffset Nine = new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);

    private static readonly CalendarWindow Morning = new(Nine, Nine.AddHours(3));

    [Theory]
    [InlineData(-1, 1, true)]
    [InlineData(1, 2, true)]
    [InlineData(2, 4, true)]
    [InlineData(-2, 0, false)]
    [InlineData(3, 4, false)]
    [InlineData(0, 0, true)]
    [InlineData(1, 1, true)]
    [InlineData(3, 3, false)]
    [InlineData(-1, -1, false)]
    public void A_span_overlaps_the_window_as_a_half_open_interval_and_an_instant_counts_from_the_start(int startHour, int endHour, bool expected) =>
        Assert.Equal(expected, Morning.Overlaps(Nine.AddHours(startHour), Nine.AddHours(endHour)));
}
