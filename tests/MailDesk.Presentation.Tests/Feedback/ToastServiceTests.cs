using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Commands;

namespace MailDesk.Presentation.Tests.Feedback;

public sealed class ToastServiceTests
{
    private readonly FakeTime _time = new();
    private readonly RecordingAnnouncer _announcer = new();
    private readonly ToastService _toasts;

    public ToastServiceTests() => _toasts = FeedbackTest.Create(() => new ToastService(_time, _announcer));

    [Fact]
    public void Showing_a_toast_makes_it_current_and_announces_it_once()
    {
        _toasts.Show(new Toast("Copied"));

        Assert.Equal("Copied", _toasts.CurrentToast?.Message);
        Assert.Equal(["Copied"], _announcer.Announcements);
    }

    [Fact]
    public void The_announcement_mentions_the_available_action()
    {
        using var culture = new UiCultureScope("en");

        _toasts.Show(new Toast("Archived 3 conversations", FeedbackTest.Action("Undo")));

        Assert.Equal(["Archived 3 conversations. Undo is available."], _announcer.Announcements);
    }

    [Fact]
    public void A_toast_disappears_after_five_seconds_by_default()
    {
        _toasts.Show(new Toast("Copied"));

        _time.Advance(4.99);
        Assert.NotNull(_toasts.CurrentToast);

        _time.Advance(0.01);
        Assert.Null(_toasts.CurrentToast);
    }

    [Fact]
    public void A_toast_disappears_after_its_own_duration()
    {
        _toasts.Show(new Toast("Copied", duration: TimeSpan.FromSeconds(2)));

        _time.Advance(2);

        Assert.Null(_toasts.CurrentToast);
    }

    [Fact]
    public void A_new_toast_replaces_the_current_one_and_keeps_its_own_full_duration()
    {
        _toasts.Show(new Toast("First"));
        _time.Advance(3);

        _toasts.Show(new Toast("Second"));
        Assert.Equal("Second", _toasts.CurrentToast?.Message);

        // 第一則原本在第 5 秒到期；它的計時器不得關掉第二則
        _time.Advance(4.99);
        Assert.Equal("Second", _toasts.CurrentToast?.Message);

        _time.Advance(0.01);
        Assert.Null(_toasts.CurrentToast);
        Assert.Equal(["First", "Second"], _announcer.Announcements);
    }

    [Fact]
    public void Pausing_stops_the_timer_and_resuming_continues_with_the_remaining_time()
    {
        _toasts.Show(new Toast("Copied"));
        _time.Advance(2);

        _toasts.Pause();
        _time.Advance(60);
        Assert.NotNull(_toasts.CurrentToast);
        Assert.True(_toasts.IsPaused);

        _toasts.Resume();
        _time.Advance(2.99);
        Assert.NotNull(_toasts.CurrentToast);

        _time.Advance(0.01);
        Assert.Null(_toasts.CurrentToast);
    }

    [Fact]
    public void Pausing_and_resuming_twice_has_the_same_effect_as_once()
    {
        _toasts.Show(new Toast("Copied"));
        _time.Advance(1);
        _toasts.Pause();
        _time.Advance(1);
        _toasts.Pause();
        _toasts.Resume();
        _toasts.Resume();

        _time.Advance(3.99);
        Assert.NotNull(_toasts.CurrentToast);
        _time.Advance(0.01);
        Assert.Null(_toasts.CurrentToast);
    }

    [Fact]
    public void A_replacing_toast_is_not_paused_by_the_previous_toast()
    {
        _toasts.Show(new Toast("First"));
        _toasts.Pause();

        _toasts.Show(new Toast("Second"));
        Assert.False(_toasts.IsPaused);

        _time.Advance(5);
        Assert.Null(_toasts.CurrentToast);
    }

    [Fact]
    public void Dismissing_closes_the_toast()
    {
        _toasts.Show(new Toast("Copied"));

        _toasts.Dismiss();

        Assert.Null(_toasts.CurrentToast);
        Assert.Equal(0, _time.ActiveTimers);
    }

    [Fact]
    public async Task Invoking_the_action_runs_it_once_and_then_closes_the_toast()
    {
        int runs = 0;
        var pending = new TaskCompletionSource();
        _toasts.Show(new Toast("Archived", FeedbackTest.Action("Undo", () =>
        {
            runs++;
            return pending.Task;
        })));

        Task first = _toasts.InvokeActionAsync();
        Task second = _toasts.InvokeActionAsync();

        // 執行期間通知仍在，而且不會因為時間到而在動作完成前消失
        _time.Advance(30);
        Assert.NotNull(_toasts.CurrentToast);

        pending.SetResult();
        await Task.WhenAll(first, second);

        Assert.Equal(1, runs);
        Assert.Null(_toasts.CurrentToast);
    }

    [Fact]
    public async Task A_failing_action_closes_the_toast_and_hands_the_exception_to_the_caller()
    {
        var failure = new InvalidOperationException("The server rejected the undo.");
        Exception? reported = null;
        bool closedBeforeReport = false;
        _toasts.Show(new Toast("Archived", FeedbackTest.Action(
            "Undo",
            () => throw failure,
            exception =>
            {
                closedBeforeReport = _toasts.CurrentToast is null;
                reported = exception;
            })));

        await _toasts.InvokeActionAsync();

        Assert.Same(failure, reported);
        Assert.True(closedBeforeReport);
        Assert.Null(_toasts.CurrentToast);
    }

    [Fact]
    public async Task A_toast_that_replaced_the_one_whose_action_ran_stays_open()
    {
        var pending = new TaskCompletionSource();
        _toasts.Show(new Toast("Archived", FeedbackTest.Action("Undo", () => pending.Task)));
        Task running = _toasts.InvokeActionAsync();

        _toasts.Show(new Toast("Copied"));
        pending.SetResult();
        await running;

        Assert.Equal("Copied", _toasts.CurrentToast?.Message);
    }

    [Fact]
    public async Task Invoking_without_an_action_does_nothing()
    {
        _toasts.Show(new Toast("Copied"));

        await _toasts.InvokeActionAsync();

        Assert.NotNull(_toasts.CurrentToast);
    }

    [Fact]
    public void Property_changes_are_reported_for_binding()
    {
        List<string?> changed = [];
        _toasts.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        _toasts.Show(new Toast("Copied"));
        _time.Advance(5);

        Assert.Equal([nameof(ToastService.CurrentToast), nameof(ToastService.CurrentToast)], changed);
    }
}
