using MailDesk.Core.Search;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Storage.Search;

/// <summary>
/// 應用程式啟動後在背景補上以舊規則索引或沒有索引狀態的郵件（<see cref="SearchIndex.BackfillAsync"/>），
/// 並以 <see cref="ISearchIndexStatus"/> 提供進度。每次啟動執行一次，補上完成、被取消或失敗之後就結束；
/// 主機停止時取消，剩下的郵件在下次啟動時依索引狀態繼續。失敗只記錄在日誌，不影響應用程式，搜尋照常使用已有的索引。
/// </summary>
/// <remarks>
/// 以主機服務啟動而不由介面的啟動流程觸發：主機在郵件資料庫移轉之後才啟動，關閉時先停止它再釋放儲存；
/// 命令列診斷不啟動主機，所以不會在診斷期間補上。日誌只記錄數量與例外，不記錄任何郵件的內容。
/// </remarks>
public sealed partial class SearchIndexBackfill : BackgroundService, ISearchIndexStatus
{
    private readonly SearchIndex _index;
    private readonly IStorageWriter _writer;
    private readonly ILogger<SearchIndexBackfill> _logger;
    private readonly Lock _gate = new();
    private SearchIndexProgress _current;

    /// <param name="index">寫入索引的全文索引；可以是與交易參與者不同的實例，規則相同。</param>
    /// <param name="writer">寫入者。</param>
    /// <param name="logger">日誌；只記錄數量與失敗。</param>
    public SearchIndexBackfill(SearchIndex index, IStorageWriter writer, ILogger<SearchIndexBackfill> logger)
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(logger);
        _index = index;
        _writer = writer;
        _logger = logger;
    }

    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <inheritdoc />
    public SearchIndexProgress Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    /// <summary>在背景補上一次。</summary>
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        // 啟動流程在介面執行緒上呼叫，第一個等待之前的工作也不佔用它
        Task.Run(() => RunAsync(stoppingToken), stoppingToken);

#pragma warning disable CA1031 // 補上的任何失敗都只記錄；已有的索引照常使用，下次啟動再補
    private async Task RunAsync(CancellationToken stoppingToken)
    {
        try
        {
            int rewritten = await _index.BackfillAsync(_writer, new Reporter(this), stoppingToken).ConfigureAwait(false);
            if (rewritten > 0)
            {
                BackfillCompleted(_logger, rewritten);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            Stopped();
        }
        catch (Exception exception)
        {
            BackfillFailed(_logger, exception);
            Stopped();
        }
    }
#pragma warning restore CA1031

    /// <summary>補上沒有完成就結束：保留最後的估計，標為沒有在補上。</summary>
    private void Stopped()
    {
        SearchIndexProgress current = Current;
        Publish(current with { IsBackfilling = false });
    }

    private void Publish(SearchIndexProgress progress)
    {
        lock (_gate)
        {
            if (progress == _current)
            {
                return;
            }

            _current = progress;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "The search index backfill rewrote {Count} messages")]
    private static partial void BackfillCompleted(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The search index backfill failed; it continues on the next start")]
    private static partial void BackfillFailed(ILogger logger, Exception exception);

    /// <summary>在補上的執行緒上直接發布，不經由同步內容排程，所以依序而且不會晚到。</summary>
    private sealed class Reporter(SearchIndexBackfill owner) : IProgress<SearchIndexProgress>
    {
        public void Report(SearchIndexProgress value) => owner.Publish(value);
    }
}
