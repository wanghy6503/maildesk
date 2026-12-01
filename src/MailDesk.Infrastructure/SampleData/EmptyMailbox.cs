using MailDesk.Core.Mailbox;

namespace MailDesk.Infrastructure.SampleData;

/// <summary>
/// 沒有任何帳號時的讀取介面：沒有帳號、沒有資料夾、每個檢視都是空的。
/// 尚未接上真正的儲存之前，這是預設的實作，讓應用程式顯示「尚未新增帳號」的狀態。
/// </summary>
public sealed class EmptyMailbox : IMailboxDirectory, IThreadListSource, IThreadReader
{
    private static readonly MailboxDirectory Nothing = new([], new Dictionary<MailboxViewKind, FolderCounts>());

    private long _generation;

    // 內容永遠不會改變，訂閱不需要保存
    public event EventHandler? Changed
    {
        add { }
        remove { }
    }

    public ValueTask<MailboxDirectory> GetAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Nothing);
    }

    public IThreadListQuery Open(MailboxView view) => new Query(view, Interlocked.Increment(ref _generation));

    public ValueTask<ThreadContent?> GetThreadAsync(ThreadId thread, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult<ThreadContent?>(null);
    }

    public ValueTask<MessageBody?> GetBodyAsync(MessageId message, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult<MessageBody?>(null);
    }

    private sealed class Query(MailboxView view, long generation) : IThreadListQuery
    {
        public event EventHandler<ThreadListChange>? Changed
        {
            add { }
            remove { }
        }

        public MailboxView View { get; } = view;

        public long Generation { get; } = generation;

        public ValueTask<ThreadListPage> LoadMoreAsync(int count, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(new ThreadListPage(Generation, [], HasMore: false));
        }

        public void Dispose()
        {
        }
    }
}
