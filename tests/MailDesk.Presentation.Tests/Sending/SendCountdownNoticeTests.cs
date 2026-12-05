using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Feedback;

namespace MailDesk.Presentation.Tests.Sending;

/// <summary>
/// 寄送使用的倒數通知：自訂的剩餘時間文字與朗讀、歸零後不消失（等待寄送離開排程中），以及由發起者關閉。
/// </summary>
public sealed class SendCountdownNoticeTests
{
    private readonly FakeTime _time = new();
    private readonly RecordingAnnouncer _announcer = new();
    private readonly ToastService _toasts;

    public SendCountdownNoticeTests()
    {
        _toasts = FeedbackTest.Create(() => new ToastService(_time, _announcer));
    }

    private static CountdownOptions Held => new()
    {
        RunNowLabel = "Send now",
        CancelLabel = "Cancel",
        RemainingFormat = "Sending in {0} s",
        Announcement = "To Bob, sending in 5 seconds.",
        ClosesWhenElapsed = false,
    };

    [Fact]
    public void The_custom_texts_are_shown_and_only_the_given_announcement_is_read()
    {
        Countdown countdown = _toasts.StartCountdown("To Bob", 5, Held);

        Assert.Equal(("To Bob", "Send now", "Cancel", "Sending in 5 s"), (countdown.Message, countdown.RunNowLabel, countdown.CancelLabel, countdown.RemainingText));
        Assert.Equal(["To Bob, sending in 5 seconds."], _announcer.Announcements);
        _time.Advance(2);
        Assert.Equal("Sending in 3 s", countdown.RemainingText);
        Assert.Single(_announcer.Announcements);
    }

    [Fact]
    public async Task A_held_countdown_stays_at_zero_until_its_owner_closes_it()
    {
        Countdown countdown = _toasts.StartCountdown("To Bob", 5, Held);

        _time.Advance(30);

        Assert.Same(countdown, _toasts.CurrentCountdown);
        Assert.Equal(0, countdown.RemainingSeconds);
        Assert.False(countdown.IsFinished);
        Assert.Equal(0, _time.ActiveTimers);

        Assert.True(countdown.Close());
        Assert.Null(_toasts.CurrentCountdown);
        Assert.Equal(CountdownOutcome.Closed, await countdown.Completion);
        Assert.False(countdown.Cancel());
    }

    [Fact]
    public async Task The_user_can_still_cancel_a_held_countdown_after_it_reached_zero()
    {
        Countdown countdown = _toasts.StartCountdown("To Bob", 5, Held);
        _time.Advance(5);

        Assert.True(countdown.Cancel());

        Assert.Equal(CountdownOutcome.Cancelled, await countdown.Completion);
        Assert.False(countdown.Close());
        Assert.Null(_toasts.CurrentCountdown);
    }

    [Fact]
    public async Task A_regular_countdown_still_ends_when_it_elapses()
    {
        Countdown countdown = _toasts.StartCountdown("Archive", 3);

        _time.Advance(3);

        Assert.Equal(CountdownOutcome.Elapsed, await countdown.Completion);
        Assert.Null(_toasts.CurrentCountdown);
    }
}
