using MailDesk.Presentation.Feedback;

namespace MailDesk.Presentation.Tests.Feedback;

/// <summary>
/// 只在測試推進時前進的時間，包含計時器：推進時依到期的先後在呼叫端的執行緒上同步觸發，測試不需要真的等待。
/// </summary>
internal sealed class FakeTime : TimeProvider
{
    private readonly List<FakeTimer> _timers = [];
    private long _ticks;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    /// <summary>還會觸發的計時器數量。</summary>
    public int ActiveTimers => _timers.Count(timer => timer.Due is not null);

    public override long GetTimestamp() => _ticks;

    public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddTicks(_ticks);

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new FakeTimer(this, callback, state);
        _timers.Add(timer);
        timer.Change(dueTime, period);
        return timer;
    }

    public void Advance(TimeSpan duration)
    {
        long target = _ticks + duration.Ticks;
        while (_timers.Where(timer => timer.Due <= target).MinBy(timer => timer.Due) is { } next)
        {
            _ticks = next.Due!.Value;
            next.Fire();
        }

        _ticks = target;
    }

    public void Advance(double seconds) => Advance(TimeSpan.FromSeconds(seconds));

    private sealed class FakeTimer(FakeTime owner, TimerCallback callback, object? state) : ITimer
    {
        private long _period;

        public long? Due { get; private set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            Due = dueTime == Timeout.InfiniteTimeSpan ? null : owner._ticks + dueTime.Ticks;
            _period = period == Timeout.InfiniteTimeSpan ? 0 : period.Ticks;
            return true;
        }

        public void Fire()
        {
            Due = _period > 0 ? Due + _period : null;
            callback(state);
        }

        public void Dispose()
        {
            Due = null;
            owner._timers.Remove(this);
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

internal sealed class RecordingAnnouncer : IAnnouncer
{
    public List<string> Announcements { get; } = [];

    public void Announce(string text) => Announcements.Add(text);
}

/// <summary>記錄每個要求顯示的對話框，由測試決定何時以什麼結果關閉。</summary>
internal sealed class RecordingConfirmationPresenter : IConfirmationPresenter
{
    public List<(ConfirmationDialog Dialog, TaskCompletionSource<ConfirmationResult> Result)> Shown { get; } = [];

    public Task<ConfirmationResult> ShowAsync(ConfirmationDialog dialog)
    {
        var result = new TaskCompletionSource<ConfirmationResult>();
        Shown.Add((dialog, result));
        return result.Task;
    }
}

internal static class FeedbackTest
{
    /// <summary>
    /// 在沒有同步內容的情況下建立服務：服務把計時器的回呼轉回建立時的同步內容，
    /// 測試框架的同步內容會讓回呼延後執行，推進時間後就無法立即檢查結果。
    /// </summary>
    public static T Create<T>(Func<T> create)
    {
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try
        {
            return create();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    public static FeedbackAction Action(string label, Func<Task>? run = null, Action<Exception>? onFailed = null) =>
        new(label, run ?? (() => Task.CompletedTask), onFailed ?? (exception => throw new InvalidOperationException("Unexpected action failure.", exception)));
}
