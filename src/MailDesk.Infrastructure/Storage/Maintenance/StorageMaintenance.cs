using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Operations;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Storage.Maintenance;

/// <summary>一次快取回收的結果。</summary>
/// <param name="EvictedMessages">回收了內容的郵件數。</param>
/// <param name="DeletedFiles">之後刪除的內容檔案數。</param>
public readonly record struct CollectionResult(int EvictedMessages, int DeletedFiles);

/// <summary>
/// 本機資料的背景維護：啟動後清理一次內容檔案區，之後每小時回收久未使用的內容、刪除保留期限已過的操作，
/// 並在每個交易提交後刪除不再被參照的內容檔案。寫入一律以背景優先級、維護來源的小交易進行，
/// 不擋住使用者的操作與同步；任何失敗只記錄，不影響應用程式。
/// 孤兒郵件不在這裡清除：清除的時間界線取決於帳號的每個資料夾是否都已同步過（被搬移的郵件要先在目的資料夾被看到），
/// 由同步執行者依帳號清除。
/// </summary>
public sealed partial class StorageMaintenance : BackgroundService
{
    /// <summary>兩次回收之間的間隔。</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    /// <summary>完成與取消的操作保留這麼久供復原，之後由背景維護刪除。</summary>
    public static readonly TimeSpan OperationRetention = TimeSpan.FromHours(24);

    /// <summary>收信時間超過這麼久的郵件才回收內容。</summary>
    public static readonly TimeSpan EvictReceivedAge = TimeSpan.FromDays(90);

    /// <summary>內容抓取超過這麼久才回收：最近才看過的郵件可能還會再看。</summary>
    public static readonly TimeSpan EvictFetchedAge = TimeSpan.FromDays(14);

    /// <summary>一個交易處理的郵件數上限。</summary>
    public const int BatchSize = 50;

    private readonly IStorageWriter _writer;
    private readonly IStorageReader _reader;
    private readonly MailStore _store;
    private readonly OperationLog _operations;
    private readonly ContentStore _content;
    private readonly IContentReferenceSource[] _sources;
    private readonly TimeProvider _time;
    private readonly ILogger<StorageMaintenance> _logger;
    private readonly DateTimeOffset _startedAt;

    /// <param name="writer">寫入者。</param>
    /// <param name="reader">讀取內容參照。</param>
    /// <param name="store">郵件儲存的回收。</param>
    /// <param name="operations">操作日誌；刪除保留期限已過的操作。</param>
    /// <param name="content">內容檔案區。</param>
    /// <param name="sources">所有參照內容檔案的來源。</param>
    /// <param name="timeProvider">排程與回收的時間界線。</param>
    /// <param name="logger">日誌；只記錄數量與失敗。</param>
    public StorageMaintenance(
        IStorageWriter writer,
        IStorageReader reader,
        MailStore store,
        OperationLog operations,
        ContentStore content,
        IEnumerable<IContentReferenceSource> sources,
        TimeProvider timeProvider,
        ILogger<StorageMaintenance> logger)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        _writer = writer;
        _reader = reader;
        _store = store;
        _operations = operations;
        _content = content;
        _sources = [.. sources];
        _time = timeProvider;
        _logger = logger;

        // 與檔案系統記錄的建立時間比較，所以用系統時鐘而不是可替換的時間來源；
        // 服務在啟動流程中建立，在這之後才寫入的檔案都不屬於「本次啟動之前」
        _startedAt = DateTimeOffset.UtcNow;
    }

    /// <summary>
    /// 清理內容檔案區：刪除暫存檔，以及在這個服務建立之前就存在、而且沒有被任何來源參照的檔案。
    /// </summary>
    public Task<ContentCleanupResult> CleanUpContentAsync(CancellationToken cancellationToken) =>
        _content.CleanUpAsync(_sources, _reader, _startedAt, cancellationToken);

    /// <summary>
    /// 回收收信超過 <see cref="EvictReceivedAge"/>、內容抓取超過 <see cref="EvictFetchedAge"/> 的郵件的內容；
    /// 每批最多 <see cref="BatchSize"/> 封一個交易，直到沒有更多。每個交易提交後刪除仍然沒有被任何來源參照的內容檔案。
    /// </summary>
    /// <param name="cancellationToken">在批次之間取消；已提交的批次不復原。</param>
    public async Task<CollectionResult> CollectAsync(CancellationToken cancellationToken)
    {
        int evicted = 0;
        int deleted = 0;
        DateTimeOffset now = _time.GetUtcNow();
        while (true)
        {
            ContentRelease release = await _writer.ExecuteAsync(
                WritePriority.Background,
                ChangeOrigin.Maintenance,
                transaction => _store.EvictContent(transaction, now - EvictReceivedAge, now - EvictFetchedAge, BatchSize),
                cancellationToken).ConfigureAwait(false);
            evicted += release.MessageCount;
            deleted += await DeleteAsync(release, cancellationToken).ConfigureAwait(false);
            if (release.MessageCount < BatchSize)
            {
                break;
            }
        }

        var result = new CollectionResult(evicted, deleted);
        CollectionCompleted(_logger, result.EvictedMessages, result.DeletedFiles);
        return result;
    }

    /// <summary>
    /// 刪除結束超過 <see cref="OperationRetention"/> 的完成與取消的操作，以及不再有任何操作的批次。
    /// 失敗的操作保留到使用者重試或放棄。
    /// </summary>
    public async Task<int> PurgeOperationsAsync(CancellationToken cancellationToken)
    {
        int purged = await _writer.ExecuteAsync(
            WritePriority.Background,
            ChangeOrigin.Maintenance,
            transaction => _operations.PurgeFinished(transaction, OperationRetention),
            cancellationToken).ConfigureAwait(false);
        if (purged > 0)
        {
            OperationsPurged(_logger, purged);
        }

        return purged;
    }

    /// <summary>在背景執行：先清理一次內容檔案區，再立即與之後每 <see cref="Interval"/> 回收一次。</summary>
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        // 啟動流程在介面執行緒上呼叫，第一個等待之前的工作也不佔用它
        Task.Run(() => RunAsync(stoppingToken), stoppingToken);

#pragma warning disable CA1031 // 背景維護的任何失敗都只記錄，下一次排程再試
    private async Task RunAsync(CancellationToken stoppingToken)
    {
        try
        {
            await CleanUpContentAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception exception)
        {
            CleanupFailed(_logger, exception);
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await CollectAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                CollectionFailed(_logger, exception);
            }

            try
            {
                await PurgeOperationsAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                OperationPurgeFailed(_logger, exception);
            }

            try
            {
                await Task.Delay(Interval, _time, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
#pragma warning restore CA1031

    private async Task<int> DeleteAsync(ContentRelease release, CancellationToken cancellationToken)
    {
        if (release.UnreferencedHashes.Count == 0)
        {
            return 0;
        }

        ContentCleanupResult result = await _content.DeleteUnreferencedAsync(
            release.UnreferencedHashes.Select(ContentHash.Parse),
            _sources,
            _reader,
            cancellationToken).ConfigureAwait(false);
        return result.DeletedFiles;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Storage maintenance evicted the content of {EvictedMessages} message(s) and deleted {DeletedFiles} content file(s)")]
    private static partial void CollectionCompleted(ILogger logger, int evictedMessages, int deletedFiles);

    [LoggerMessage(Level = LogLevel.Error, Message = "Cleaning up the content store after startup failed; it is retried at the next startup")]
    private static partial void CleanupFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Evicting cached content failed; it is retried at the next scheduled run")]
    private static partial void CollectionFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Storage maintenance deleted {PurgedOperations} finished mail operation(s) past their retention")]
    private static partial void OperationsPurged(ILogger logger, int purgedOperations);

    [LoggerMessage(Level = LogLevel.Error, Message = "Deleting finished mail operations failed; it is retried at the next scheduled run")]
    private static partial void OperationPurgeFailed(ILogger logger, Exception exception);
}
