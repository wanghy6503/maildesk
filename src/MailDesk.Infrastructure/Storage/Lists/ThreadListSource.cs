using System.Globalization;
using MailDesk.Core.Conversion;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Infrastructure.RemoteSearch;
using MailDesk.Infrastructure.Storage.Search;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Storage.Lists;

/// <summary>
/// 以郵件資料庫實作的討論串清單：檢視解析為集合，依成員關係以鍵集分頁讀取，
/// 訂閱變更集並在相關的變更之後重新查詢已載入的範圍。所有讀取都經由 <see cref="IStorageReader"/>。
/// 搜尋的檢視（<see cref="MailboxView.IsSearch"/>）開啟的查詢實作 <see cref="ISearchThreadListQuery"/>，結果由本機搜尋產生。
/// </summary>
/// <remarks>
/// 開啟的查詢訂閱了變更集與計時器，使用完一定要釋放。搜尋的涵蓋範圍的計數由這個來源開啟的所有查詢共用一份快取，
/// 快取在建立時訂閱變更集與索引進度的通知（與來源同壽命），任何變更都讓它失效。
/// </remarks>
public sealed class ThreadListSource : IThreadListSource
{
    private readonly IStorageReader _reader;
    private readonly IChangeSetFeed _changes;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ThreadListSource> _logger;
    private readonly ISearchTextNormalizer _searchTextNormalizer;
    private readonly ISearchIndexStatus? _searchIndexStatus;
    private readonly IDisplayConversion? _displayConversion;
    private readonly SearchCoverageCache _searchCoverage;
    private long _generation;

    /// <param name="reader">唯讀的資料庫讀取。</param>
    /// <param name="changes">寫入者發布的變更集。</param>
    /// <param name="timeProvider">重新查詢的去抖動計時、搜尋的時間預算，以及搜尋的日期界線（本機時區的今天）。</param>
    /// <param name="logger">日誌；只記錄重新查詢的失敗，不記錄任何郵件內容與查詢文字。</param>
    /// <param name="searchTextNormalizer">搜尋的簡繁通用；沒有時搜尋只比對原文。</param>
    /// <param name="searchIndexStatus">全文索引補上的進度：搜尋的涵蓋範圍顯示它，補上期間依它的通知重新查詢；沒有時不顯示進度。</param>
    /// <param name="displayConversion">
    /// 台灣繁體顯示：清單（包含搜尋結果）的主旨與摘要在背景查詢中依帳號的有效模式轉換，設定改變時重新查詢；
    /// 沒有時或模式是不轉換時清單只有原文。
    /// </param>
    public ThreadListSource(
        IStorageReader reader,
        IChangeSetFeed changes,
        TimeProvider timeProvider,
        ILogger<ThreadListSource> logger,
        ISearchTextNormalizer? searchTextNormalizer = null,
        ISearchIndexStatus? searchIndexStatus = null,
        IDisplayConversion? displayConversion = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(changes);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        _reader = reader;
        _changes = changes;
        _timeProvider = timeProvider;
        _logger = logger;
        _searchTextNormalizer = searchTextNormalizer ?? NoSearchTextNormalizer.Instance;
        _searchIndexStatus = searchIndexStatus;
        _displayConversion = displayConversion;
        _searchCoverage = new SearchCoverageCache(changes, searchIndexStatus);
    }

    /// <summary>搜尋第一頁的時間預算；超過時取消並回報沒有完成。不大於零時第一頁一律沒有完成（測試用）。</summary>
    public TimeSpan SearchTimeBudget { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>
    /// 遠端搜尋：搜尋的檢視在第一頁完成之後以它在伺服器上搜尋，進度在狀態的 <see cref="SearchListStatus.Remote"/>；
    /// 沒有時只有本機的結果，遠端的狀態是空的。
    /// </summary>
    public IRemoteSearchService? RemoteSearch { get; init; }

    /// <summary>
    /// 開啟一個檢視的即時查詢。搜尋的檢視以開啟時的介面語言（<see cref="CultureInfo.CurrentUICulture"/>）解析 <c>in:</c> 的角色名稱。
    /// </summary>
    public IThreadListQuery Open(MailboxView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        long generation = Interlocked.Increment(ref _generation);
        ThreadListQuery query = view.IsSearch
            ? new SearchThreadListQuery(
                _reader,
                _changes,
                _timeProvider,
                _logger,
                view,
                generation,
                _searchTextNormalizer,
                _searchIndexStatus,
                _searchCoverage,
                SearchTimeBudget,
                CultureInfo.CurrentUICulture,
                RemoteSearch)
            : view.Kind switch
            {
                MailboxViewKind.Snoozed => new SnoozedThreadListQuery(_reader, _changes, _timeProvider, _logger, view, generation),
                MailboxViewKind.Reminders => new ReminderThreadListQuery(_reader, _changes, _timeProvider, _logger, view, generation),
                _ => new ThreadListQuery(_reader, _changes, _timeProvider, _logger, view, generation),
            };
        query.DisplayConversion = _displayConversion;
        query.Start();
        return query;
    }
}
