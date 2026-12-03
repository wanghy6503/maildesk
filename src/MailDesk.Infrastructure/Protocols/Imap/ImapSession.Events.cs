using MailKit;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Protocols.Imap;

/// <summary>
/// 資料夾事件的處理：MailKit 在命令進行中、讀取回應的執行緒上觸發這些事件，處理常式內不能下命令，
/// 所以這裡只記錄資料。序號與 UID 的對應只記得這條連線抓取過的郵件，用來把只帶序號的 EXPUNGE 與旗標變更對應到 UID。
/// </summary>
public sealed partial class ImapSession
{
    private void Attach(IMailFolder folder)
    {
        folder.MessageExpunged += OnMessageExpunged;
        folder.MessagesVanished += OnMessagesVanished;
        folder.MessageFlagsChanged += OnMessageFlagsChanged;
        folder.CountChanged += OnCountChanged;
        folder.MessageSummaryFetched += OnMessageSummaryFetched;
    }

    private void Detach(IMailFolder folder)
    {
        folder.MessageExpunged -= OnMessageExpunged;
        folder.MessagesVanished -= OnMessagesVanished;
        folder.MessageFlagsChanged -= OnMessageFlagsChanged;
        folder.CountChanged -= OnCountChanged;
        folder.MessageSummaryFetched -= OnMessageSummaryFetched;
    }

    private void OnMessageExpunged(object? sender, MessageEventArgs e)
    {
        lock (_lock)
        {
            uint uid = 0;
            if (e.Index < _sequence.Count)
            {
                uid = _sequence[e.Index];
                _sequence.RemoveAt(e.Index);
            }

            if (_idleObserver is not null)
            {
                Notify(new IdleNotification(IdleNotificationKind.Expunged, null, uid == 0 ? [] : [uid]));
                return;
            }

            PendingChanges changes = Pending(sender);
            if (uid == 0)
            {
                changes.UnresolvedExpunges++;
            }
            else
            {
                changes.Removed.Add(uid);
            }
        }
    }

    private void OnMessagesVanished(object? sender, MessagesVanishedEventArgs e)
    {
        lock (_lock)
        {
            uint[] uids = [.. e.UniqueIds.Select(u => u.Id)];

            // VANISHED (EARLIER) 是 CHANGEDSINCE 抓取的一部分：屬於這個命令的結果，不是連線上即時的刪除
            if (e.Earlier && _collector is not null)
            {
                _collector.Vanished.UnionWith(uids);
                return;
            }

            // 即時的 VANISHED 取代 EXPUNGE：被刪除的郵件之後的序號都往前移一位
            foreach (uint uid in uids)
            {
                int index = _sequence.IndexOf(uid);
                if (index >= 0)
                {
                    _sequence.RemoveAt(index);
                }
            }

            if (_idleObserver is not null)
            {
                Notify(new IdleNotification(IdleNotificationKind.Vanished, null, uids));
                return;
            }

            Pending(sender).Removed.AddRange(uids);
        }
    }

    private void OnMessageFlagsChanged(object? sender, MessageFlagsChangedEventArgs e)
    {
        lock (_lock)
        {
            uint uid = e.UniqueId is { IsValid: true } known ? known.Id
                : e.Index < _sequence.Count ? _sequence[e.Index]
                : 0;
            if (_idleObserver is not null)
            {
                Notify(new IdleNotification(IdleNotificationKind.FlagsChanged, null, uid == 0 ? [] : [uid]));
                return;
            }

            // 不知道 UID 的旗標變更無法套用；下一次掃描會取得它
            if (uid != 0)
            {
                Pending(sender).Flags.Add(new UnsolicitedFlagChange(uid, SummaryMapper.ToFlags(e.Flags) ?? ImapFlagSet.None, [.. e.Keywords], e.ModSeq));
            }
        }
    }

    private void OnCountChanged(object? sender, EventArgs e)
    {
        if (sender is not IMailFolder folder)
        {
            return;
        }

        lock (_lock)
        {
            int count = folder.Count;
            if (count > _sequence.Count)
            {
                _sequence.AddRange(Enumerable.Repeat(0u, count - _sequence.Count));
            }
            else if (count < _sequence.Count)
            {
                _sequence.RemoveRange(count, _sequence.Count - count);
            }

            if (_idleObserver is not null)
            {
                Notify(new IdleNotification(IdleNotificationKind.CountChanged, count, []));
                return;
            }

            Pending(sender).Count = count;
        }
    }

    private void OnMessageSummaryFetched(object? sender, MessageSummaryFetchedEventArgs e)
    {
        lock (_lock)
        {
            IMessageSummary summary = e.Message;
            if (summary.UniqueId.IsValid && summary.Index >= 0)
            {
                if (summary.Index >= _sequence.Count)
                {
                    _sequence.AddRange(Enumerable.Repeat(0u, summary.Index + 1 - _sequence.Count));
                }

                _sequence[summary.Index] = summary.UniqueId.Id;
            }

            _collector?.Received.Add(summary);
        }
    }

    /// <summary>呼叫時已持有 <see cref="_lock"/>。</summary>
    private PendingChanges Pending(object? sender)
    {
        string path = (sender as IMailFolder)?.FullName ?? string.Empty;
        if (!_unsolicited.TryGetValue(path, out PendingChanges? changes))
        {
            changes = new PendingChanges();
            _unsolicited.Add(path, changes);
            _unsolicitedOrder.Add(path);
        }

        return changes;
    }

    /// <summary>以序號找出已知的 UID；不知道時為 0。呼叫時已持有 <see cref="_lock"/>。</summary>
    private uint UidAt(int index) => index >= 0 && index < _sequence.Count ? _sequence[index] : 0;

    /// <summary>
    /// 把 IDLE 的通知交給呼叫端。通知在 MailKit 讀取回應的執行緒上執行；呼叫端的例外若傳回 MailKit 會中斷連線，
    /// 所以在這裡攔下並記錄。
    /// </summary>
    private void Notify(IdleNotification notification)
    {
        try
        {
            _idleObserver?.Invoke(notification);
        }
        catch (Exception ex)
        {
            IdleObserverFailed(_logger, ex.GetType().Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "An IDLE notification handler threw {ErrorKind}; the notification was dropped")]
    private static partial void IdleObserverFailed(ILogger logger, string errorKind);

    /// <summary>一個抓取命令進行中收到的資料：MailKit 只在事件中提供斷線前已收到的摘要。</summary>
    private sealed class FetchCollector
    {
        public List<IMessageSummary> Received { get; } = [];

        public SortedSet<uint> Vanished { get; } = [];
    }
}
