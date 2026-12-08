using MailDesk.Core.Calendar;

namespace MailDesk.Core.Tests.Calendar;

/// <summary>事件時間的三種表示恰好一個有值，以及解析結果的狀態與分組。</summary>
public sealed class CalendarTimeTests
{
    [Fact]
    public void An_instant_keeps_the_offset_of_its_original_zone()
    {
        var instant = new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.FromHours(8));

        CalendarTime time = CalendarTime.At(instant);

        Assert.Equal(CalendarTimeKind.Instant, time.Kind);
        Assert.Equal(instant, time.Instant);
        Assert.Equal(TimeSpan.FromHours(8), time.Instant!.Value.Offset);
        Assert.Null(time.Date);
        Assert.Null(time.Floating);
    }

    [Fact]
    public void A_date_has_only_the_date()
    {
        CalendarTime time = CalendarTime.OnDate(new DateOnly(2026, 12, 24));

        Assert.Equal(CalendarTimeKind.Date, time.Kind);
        Assert.Equal(new DateOnly(2026, 12, 24), time.Date);
        Assert.Null(time.Instant);
        Assert.Null(time.Floating);
    }

    [Fact]
    public void A_floating_wall_time_has_no_kind_of_its_own()
    {
        CalendarTime time = CalendarTime.FloatingAt(new DateTime(2026, 12, 10, 9, 0, 0, DateTimeKind.Utc));

        Assert.Equal(CalendarTimeKind.Floating, time.Kind);
        Assert.Equal(DateTimeKind.Unspecified, time.Floating!.Value.Kind);
        Assert.Equal(new DateTime(2026, 12, 10, 9, 0, 0), time.Floating);
        Assert.Null(time.Instant);
        Assert.Null(time.Date);
    }

    [Fact]
    public void Times_of_different_kinds_are_never_equal()
    {
        Assert.NotEqual(CalendarTime.FloatingAt(new DateTime(2026, 12, 24)), CalendarTime.OnDate(new DateOnly(2026, 12, 24)));
        Assert.NotEqual(CalendarTime.At(new DateTimeOffset(2026, 12, 24, 0, 0, 0, TimeSpan.Zero)), CalendarTime.FloatingAt(new DateTime(2026, 12, 24)));
    }

    [Fact]
    public void A_readable_result_needs_a_group_and_the_other_results_have_none()
    {
        var group = new CalendarEventGroup("u@example.org", [new CalendarEventComponent { Uid = "u@example.org", Start = CalendarTime.OnDate(new DateOnly(2026, 12, 24)), End = CalendarTime.OnDate(new DateOnly(2026, 12, 25)) }]);

        Assert.Equal(CalendarResourceStatus.Readable, CalendarParseResult.Readable([group]).Status);
        Assert.Throws<ArgumentException>(() => CalendarParseResult.Readable([]));
        Assert.Empty(CalendarParseResult.Unreadable.Groups);
        Assert.Equal(CalendarResourceStatus.TooLarge, CalendarParseResult.TooLarge.Status);
    }
}
