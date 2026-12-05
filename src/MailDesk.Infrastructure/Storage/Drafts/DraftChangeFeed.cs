using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Storage.Drafts;

/// <summary>
/// 草稿變動的通知：寫入草稿的元件在交易提交之後，把交易中記錄的變動（<see cref="DraftChangeLog"/>）交給
/// <see cref="Publish"/>，監看那份草稿的撰寫檢視因此重新讀取。整個程序一個實例。
/// </summary>
/// <remarks>
/// 變更集只描述郵件、討論串與集合，伺服器的保存狀態與附件的狀態不在其中，所以草稿另有這個通知。
/// 處理常式在發布者的執行緒上依序呼叫，必須立即返回；它擲出的例外記錄在日誌後忽略。
/// </remarks>
public sealed partial class DraftChangeFeed
{
    private readonly Lock _gate = new();
    private readonly ILogger<DraftChangeFeed> _logger;
    private Watcher[] _watchers = [];
    private Action<IReadOnlyDictionary<DraftId, DraftChangeKinds>>[] _subscribers = [];

    public DraftChangeFeed(ILogger<DraftChangeFeed> logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
    }

    /// <summary>監看一份草稿；釋放傳回的物件後不再通知。</summary>
    public IDisposable Watch(DraftId draft, Action<DraftChangeKinds> changed)
    {
        ArgumentNullException.ThrowIfNull(changed);
        var watcher = new Watcher(this, draft, changed);
        lock (_gate)
        {
            _watchers = [.. _watchers, watcher];
        }

        return watcher;
    }

    /// <summary>
    /// 監看所有草稿的變動（草稿同步以它得知要重新檢查哪些草稿）：每次發布都以那次的全部變動呼叫，包括只記錄了
    /// <see cref="DraftChangeKinds.None"/> 的草稿（介面看不到差別、但同步要知道，例如撰寫檢視關閉）。釋放傳回的物件後不再通知。
    /// </summary>
    public IDisposable SubscribeAll(Action<IReadOnlyDictionary<DraftId, DraftChangeKinds>> changed)
    {
        ArgumentNullException.ThrowIfNull(changed);
        lock (_gate)
        {
            _subscribers = [.. _subscribers, changed];
        }

        return new Subscription(() =>
        {
            lock (_gate)
            {
                _subscribers = [.. _subscribers.Where(existing => existing != changed)];
            }
        });
    }

    /// <summary>通知已提交的變動。</summary>
    public void Publish(IReadOnlyDictionary<DraftId, DraftChangeKinds> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        if (changes.Count == 0)
        {
            return;
        }

        foreach (Action<IReadOnlyDictionary<DraftId, DraftChangeKinds>> subscriber in Volatile.Read(ref _subscribers))
        {
#pragma warning disable CA1031 // 一個訂閱者的失敗不能影響其他訂閱者與寫入的呼叫端
            try
            {
                subscriber(changes);
            }
            catch (Exception exception)
            {
                SubscriberFailed(_logger, exception);
            }
#pragma warning restore CA1031
        }

        foreach (Watcher watcher in Volatile.Read(ref _watchers))
        {
            if (!changes.TryGetValue(watcher.Draft, out DraftChangeKinds kinds) || kinds == DraftChangeKinds.None)
            {
                continue;
            }

#pragma warning disable CA1031 // 一個監看者的失敗不能影響其他監看者與寫入的呼叫端
            try
            {
                watcher.Changed(kinds);
            }
            catch (Exception exception)
            {
                WatcherFailed(_logger, watcher.Draft.Value, exception);
            }
#pragma warning restore CA1031
        }
    }

    private void Remove(Watcher watcher)
    {
        lock (_gate)
        {
            _watchers = [.. _watchers.Where(existing => existing != watcher)];
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "A watcher of draft {DraftId} failed while handling a change; it was skipped")]
    private static partial void WatcherFailed(ILogger logger, long draftId, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "A subscriber of all draft changes failed while handling a change; it was skipped")]
    private static partial void SubscriberFailed(ILogger logger, Exception exception);

    private sealed class Subscription(Action dispose) : IDisposable
    {
        private Action? _dispose = dispose;

        public void Dispose() => Interlocked.Exchange(ref _dispose, null)?.Invoke();
    }

    private sealed class Watcher(DraftChangeFeed owner, DraftId draft, Action<DraftChangeKinds> changed) : IDisposable
    {
        public DraftId Draft { get; } = draft;

        public Action<DraftChangeKinds> Changed { get; } = changed;

        public void Dispose() => owner.Remove(this);
    }
}
