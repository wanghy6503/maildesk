using MailDesk.Core.Reminders;

namespace MailDesk.Core.Tests.Reminders;

/// <summary>撰寫時的提醒要求：預設選項是寄送被接受之後經過的整數個 24 小時，自訂的時間不隨接受的時間改變。</summary>
public sealed class ReminderRequestTests
{
    private static readonly DateTimeOffset Accepted = new(2026, 12, 1, 9, 30, 0, TimeSpan.FromHours(8));

    [Theory]
    [InlineData(ReminderChoice.OneDay, 1)]
    [InlineData(ReminderChoice.TwoDays, 2)]
    [InlineData(ReminderChoice.ThreeDays, 3)]
    [InlineData(ReminderChoice.OneWeek, 7)]
    public void A_preset_is_due_whole_days_after_the_submission_is_accepted(ReminderChoice choice, int days)
    {
        ReminderRequest request = ReminderRequest.After(ReminderTimes.Delay(choice));

        Assert.Equal(Accepted.AddDays(days), request.DueAfter(Accepted));
        Assert.Null(request.DueAt);
    }

    [Fact]
    public void A_custom_time_is_kept_whenever_the_submission_is_accepted()
    {
        DateTimeOffset due = new(2026, 12, 4, 8, 0, 0, TimeSpan.FromHours(8));
        ReminderRequest request = ReminderRequest.At(due);

        Assert.Equal(due, request.DueAfter(Accepted));
        Assert.Equal(due, request.DueAfter(Accepted.AddDays(5)));
        Assert.Null(request.Delay);
    }

    [Fact]
    public void The_presets_are_one_two_three_days_and_a_week_and_a_delay_must_be_positive()
    {
        Assert.Equal([ReminderChoice.OneDay, ReminderChoice.TwoDays, ReminderChoice.ThreeDays, ReminderChoice.OneWeek], ReminderTimes.Choices);
        Assert.Throws<ArgumentOutOfRangeException>(() => ReminderRequest.After(TimeSpan.Zero));
    }
}
