using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Commands;

namespace MailDesk.Presentation.Tests.Feedback;

public sealed class CountdownTests
{
    private readonly FakeTime _time = new();
    private readonly RecordingAnnouncer _announcer = new();
    private readonly ToastService _toasts;

    public CountdownTests() => _toasts = FeedbackTest.Create(() => new ToastService(_time, _announcer));

    [Fact]
    public void A_countdown_starts_with_the_total_seconds_and_default_action_labels()
    {
        using var culture = new UiCultureScope("en");

        Countdown countdown = _toasts.StartCountdown("Sending", 5);

        Assert.Same(countdown, _toasts.CurrentCountdown);
        Assert.Equal((5, 5, 0.0, "5 s"), (countdown.TotalSeconds, countdown.RemainingSeconds, countdown.Progress, countdown.RemainingText));
        Assert.Equal(("Run now", "Cancel"), (countdown.RunNowLabel, countdown.CancelLabel));
    }

    [Fact]
    public void The_remaining_seconds_and_progress_update_once_per_second()
    {
        Countdown countdown = _toasts.StartCountdown("Sending", 5, "Send now");
        List<int> seen = [];
        countdown.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Countdown.RemainingSeconds))
            {
                seen.Add(countdown.RemainingSeconds);
            }
        };

        _time.Advance(0.99);
        Assert.Empty(seen);

        _time.Advance(0.01);
        Assert.Equal([4], seen);
        Assert.Equal(0.2, countdown.Progress, 3);
        Assert.Equal("Send now", countdown.RunNowLabel);

        _time.Advance(2);
        Assert.Equal([4, 3, 2], seen);
    }

    [Fact]
    public async Task Without_intervention_the_countdown_elapses_after_the_total_seconds()
    {
        Countdown countdown = _toasts.StartCountdown("Sending", 3);

        _time.Advance(2.99);
        Assert.False(countdown.Completion.IsCompleted);

        _time.Advance(0.01);
        Assert.Equal(CountdownOutcome.Elapsed, await countdown.Completion);
        Assert.Equal(0, countdown.RemainingSeconds);
        Assert.Equal(1.0, countdown.Progress);
        Assert.Null(_toasts.CurrentCountdown);
        Assert.Equal(0, _time.ActiveTimers);
    }

    [Theory]
    [InlineData(CountdownOutcome.Cancelled)]
    [InlineData(CountdownOutcome.RunNow)]
    public async Task Cancelling_or_running_now_ends_the_countdown_immediately(CountdownOutcome outcome)
    {
        Countdown countdown = _toasts.StartCountdown("Sending", 5);
        _time.Advance(2);

        bool decided = outcome == CountdownOutcome.Cancelled ? countdown.Cancel() : countdown.RunNow();

        Assert.True(decided);
        Assert.Equal(outcome, await countdown.Completion);
        Assert.Null(_toasts.CurrentCountdown);

        // 不再倒數，之後也不會再以「倒數結束」完成
        _time.Advance(10);
        Assert.Equal(3, countdown.RemainingSeconds);
        Assert.Equal(0, _time.ActiveTimers);
    }

    [Theory]
    [InlineData(CountdownOutcome.Elapsed)]
    [InlineData(CountdownOutcome.Cancelled)]
    [InlineData(CountdownOutcome.RunNow)]
    public async Task Once_an_outcome_is_decided_the_others_no_longer_take_effect(CountdownOutcome first)
    {
        Countdown countdown = _toasts.StartCountdown("Sending", 5);
        switch (first)
        {
            case CountdownOutcome.Elapsed:
                _time.Advance(5);
                break;
            case CountdownOutcome.Cancelled:
                countdown.Cancel();
                break;
            default:
                countdown.RunNow();
                break;
        }

        bool cancelled = countdown.Cancel();
        bool ranNow = countdown.RunNow();
        _time.Advance(10);

        Assert.False(cancelled);
        Assert.False(ranNow);
        Assert.Equal(first, await countdown.Completion);
    }

    [Fact]
    public async Task A_cancel_just_before_the_last_second_wins_over_the_end_of_the_countdown()
    {
        Countdown countdown = _toasts.StartCountdown("Sending", 5);
        _time.Advance(4.9999);

        Assert.True(countdown.Cancel());
        _time.Advance(0.0001);

        Assert.Equal(CountdownOutcome.Cancelled, await countdown.Completion);
        Assert.Equal(1, countdown.RemainingSeconds);
    }

    [Fact]
    public async Task A_cancel_arriving_at_the_same_moment_after_the_last_second_has_no_effect()
    {
        Countdown countdown = _toasts.StartCountdown("Sending", 5);

        _time.Advance(5);
        bool cancelled = countdown.Cancel();

        Assert.False(cancelled);
        Assert.Equal(CountdownOutcome.Elapsed, await countdown.Completion);
    }

    [Fact]
    public async Task Concurrent_cancel_and_run_now_decide_exactly_one_outcome()
    {
        for (int round = 0; round < 200; round++)
        {
            Countdown countdown = FeedbackTest.Create(() => new ToastService(new FakeTime(), new RecordingAnnouncer())).StartCountdown("Sending", 5);
            using var start = new Barrier(2);
            Task<bool> cancel = Task.Run(() =>
            {
                start.SignalAndWait();
                return countdown.Cancel();
            });
            Task<bool> runNow = Task.Run(() =>
            {
                start.SignalAndWait();
                return countdown.RunNow();
            });

            bool[] decided = await Task.WhenAll(cancel, runNow);
            CountdownOutcome outcome = await countdown.Completion;

            Assert.Single(decided, value => value);
            Assert.Equal(decided[0] ? CountdownOutcome.Cancelled : CountdownOutcome.RunNow, outcome);
        }
    }

    [Fact]
    public void The_countdown_is_announced_once_at_the_start_and_never_while_counting()
    {
        using var culture = new UiCultureScope("en");
        Countdown countdown = _toasts.StartCountdown("Sending your message", 10);
        int updates = 0;
        countdown.PropertyChanged += (_, e) => updates += e.PropertyName == nameof(Countdown.RemainingText) ? 1 : 0;

        _time.Advance(10);

        // 畫面每秒更新十次，朗讀只有開始時那一次，內容是總秒數
        Assert.Equal(10, updates);
        Assert.Equal(["Sending your message. Runs in 10 seconds."], _announcer.Announcements);
    }

    [Fact]
    public void A_countdown_replaces_the_current_toast()
    {
        _toasts.Show(new Toast("Copied"));

        _toasts.StartCountdown("Sending", 5);

        Assert.Null(_toasts.CurrentToast);
        Assert.NotNull(_toasts.CurrentCountdown);
    }

    [Fact]
    public async Task A_toast_that_replaces_a_countdown_does_not_stop_it()
    {
        Countdown countdown = _toasts.StartCountdown("Sending", 5);

        _toasts.Show(new Toast("Copied"));
        Assert.Null(_toasts.CurrentCountdown);

        _time.Advance(5);
        Assert.Equal(CountdownOutcome.Elapsed, await countdown.Completion);
    }

    [Fact]
    public void A_countdown_is_not_paused_by_pointer_or_focus()
    {
        Countdown countdown = _toasts.StartCountdown("Sending", 5);

        _toasts.Pause();
        _time.Advance(2);

        Assert.Equal(3, countdown.RemainingSeconds);
    }

    [Fact]
    public void A_countdown_needs_at_least_one_second()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => _toasts.StartCountdown("Sending", 0));
    }
}
