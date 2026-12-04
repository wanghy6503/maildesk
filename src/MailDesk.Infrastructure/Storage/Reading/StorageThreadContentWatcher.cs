using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;

namespace MailDesk.Infrastructure.Storage.Reading;

/// <summary>
/// 以變更集實作閱讀區的討論串變化通知：郵件的內容、旗標或副本改變（<see cref="MessageChange"/>），
/// 以及討論串本身進出集合、新增或消失（<see cref="ThreadChange"/>）都會通知。
/// </summary>
/// <remarks>
/// 通知在寫入者的執行緒上引發，而且可能很密集（一輪同步寫入很多次）；呼叫端自行延遲與合併。
/// 一個討論串可以有多個觀察者，彼此互不影響。
/// </remarks>
public sealed class StorageThreadContentWatcher : IThreadContentWatcher
{
    private readonly IChangeSetFeed _changes;

    public StorageThreadContentWatcher(IChangeSetFeed changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        _changes = changes;
    }

    /// <inheritdoc/>
    public IDisposable Watch(ThreadId thread, Action changed)
    {
        ArgumentNullException.ThrowIfNull(changed);
        return _changes.Subscribe(change =>
        {
            if (Affects(change, thread))
            {
                changed();
            }
        });
    }

    private static bool Affects(ChangeSet change, ThreadId thread) =>
        change.Messages.Any(message => message.Thread == thread)
        || change.Threads.Any(changed => changed.Thread == thread);
}
