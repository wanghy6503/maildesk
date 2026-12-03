using MailDesk.Core.Mailbox;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Storage.Lists;

/// <summary>
/// 以郵件資料庫實作的討論串清單：檢視解析為集合，依成員關係以鍵集分頁讀取，
/// 訂閱變更集並在相關的變更之後重新查詢已載入的範圍。所有讀取都經由 <see cref="IStorageReader"/>。
/// </summary>
/// <remarks>開啟的查詢訂閱了變更集與計時器，使用完一定要釋放。</remarks>
public sealed class ThreadListSource : IThreadListSource
{
    private readonly IStorageReader _reader;
    private readonly IChangeSetFeed _changes;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ThreadListSource> _logger;
    private long _generation;

    /// <param name="reader">唯讀的資料庫讀取。</param>
    /// <param name="changes">寫入者發布的變更集。</param>
    /// <param name="timeProvider">重新查詢的去抖動計時。</param>
    /// <param name="logger">日誌；只記錄重新查詢的失敗，不記錄任何郵件內容。</param>
    public ThreadListSource(IStorageReader reader, IChangeSetFeed changes, TimeProvider timeProvider, ILogger<ThreadListSource> logger)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(changes);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        _reader = reader;
        _changes = changes;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public IThreadListQuery Open(MailboxView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        return new ThreadListQuery(_reader, _changes, _timeProvider, _logger, view, Interlocked.Increment(ref _generation));
    }
}
