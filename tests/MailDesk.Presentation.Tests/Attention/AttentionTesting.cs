using MailDesk.Core.Restore;
using MailDesk.Core.Settings;
using MailDesk.Presentation.Attention;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Attention;

/// <summary>只在測試推進時前進的時鐘；計時器在時間越過到期的時刻時觸發。當地時區是 UTC+8。</summary>
internal sealed class TestClock : TimeProvider
{
    private readonly List<TestTimer> _timers = [];

    public DateTimeOffset Now { get; private set; } = FixedTimeProvider.Thursday;

    public override TimeZoneInfo LocalTimeZone => FixedTimeProvider.Taipei;

    public int ActiveTimers => _timers.Count(timer => timer.DueAt is not null);

    public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new TestTimer(this, callback, state);
        timer.Change(dueTime, period);
        _timers.Add(timer);
        return timer;
    }

    public void Advance(TimeSpan duration)
    {
        Now += duration;
        foreach (TestTimer timer in _timers.Where(timer => timer.DueAt <= Now).ToList())
        {
            timer.Fire();
        }
    }

    private sealed class TestTimer(TestClock clock, TimerCallback callback, object? state) : ITimer
    {
        private TimeSpan _period = Timeout.InfiniteTimeSpan;

        public DateTimeOffset? DueAt { get; private set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            _period = period;
            DueAt = dueTime == Timeout.InfiniteTimeSpan ? null : clock.Now + dueTime;
            return true;
        }

        public void Fire()
        {
            // 週期性的計時器觸發之後排下一次；一次性的（週期是無限）不再觸發
            DueAt = _period == Timeout.InfiniteTimeSpan ? null : clock.Now + _period;
            callback(state);
        }

        public void Dispose()
        {
            DueAt = null;
            _period = Timeout.InfiniteTimeSpan;
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>記錄要開啟的設定中心頁面與項目。</summary>
internal sealed class RecordingSettingsLinks
{
    public List<(string Page, string? Item)> Opened { get; } = [];

    public void Open(string page, string? item) => Opened.Add((page, item));
}

/// <summary>由測試決定狀態、可以通知解除的還原後暫停。</summary>
internal sealed class StubRestoreHold : IRestoreHold
{
    private readonly List<Action<RestoreHoldState>> _handlers = [];

    public RestoreHoldState State { get; set; } = RestoreHoldState.NotRestored;

    public bool IsHeld => State.IsHeld;

    public IDisposable Subscribe(Action<RestoreHoldState> handler)
    {
        _handlers.Add(handler);
        return new Subscription(() => _handlers.Remove(handler));
    }

    public Task ReleaseAsync(CancellationToken cancellationToken = default)
    {
        State = State with { IsHeld = false, ReleasedAt = FixedTimeProvider.Thursday };
        foreach (Action<RestoreHoldState> handler in _handlers.ToList())
        {
            handler(State);
        }

        return Task.CompletedTask;
    }

    private sealed class Subscription(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }
}

/// <summary>由測試設定的全文索引需要重建的狀態。</summary>
internal sealed class StubIndexSignal : ISearchIndexRebuildSignal
{
    private bool _needsRebuild;

    public event EventHandler? Changed;

    public bool NeedsRebuild
    {
        get => _needsRebuild;
        set
        {
            _needsRebuild = value;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}

/// <summary>寫入一律失敗的設定儲存（例如設定檔被其他程式鎖住）。</summary>
internal sealed class FailingSettingsStore(SettingsRecovery? recovery = null) : ISettingsStore
{
    public SettingsRecovery? Recovery => recovery;

    public T Read<T>(string section, T defaultValue) => defaultValue;

    public void Write<T>(string section, T value) => throw new IOException("The settings file is locked.");
}

/// <summary>建立測試用的項目。</summary>
internal static class Items
{
    public static AttentionItem Make(
        string kind = "test",
        string entity = "1",
        AttentionPriority priority = AttentionPriority.Normal,
        DateTimeOffset? at = null,
        string? dismissState = null,
        Action? invoke = null,
        string title = "標題") => new(
            kind,
            entity,
            title,
            "說明",
            at ?? FixedTimeProvider.Thursday,
            AttentionSeverity.Warning,
            priority,
            AttentionAction.Of("前往", invoke ?? (() => { })))
        {
            DismissState = dismissState,
        };
}
