using System.Threading.Channels;
using MailDesk.Core.Search;
using MailDesk.Infrastructure.Conversion;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Storage.Search;

/// <summary>
/// 簡繁通用的變體的背景工作：功能開啟而且引擎可以使用時，重寫變體版本與目前不同（包含空）的郵件的變體；功能關閉時清除既有的變體。
/// 每 <see cref="BatchSize"/> 封一個背景優先級的交易，依郵件識別碼由大到小，不重寫主要的索引列。
/// 同時以 <see cref="ISearchIndexStatus"/> 提供全文索引的補上與變體的重寫合併的進度。
/// </summary>
/// <remarks>
/// <para>
/// 主機啟動後執行一次，之後每次正規化的狀態改變（功能開關、保護詞或字典改變、引擎載入完成或恢復）時再執行；
/// 每次都處理到依當時的狀態沒有剩下的郵件為止。功能開啟而引擎還在載入或無法使用時不做任何事，既有的變體保留。
/// </para>
/// <para>
/// 只重寫索引版本是目前版本的郵件：以舊規則索引的郵件由全文索引的補上整列重寫，那時變體索引的交易參與者在同一個交易中寫入變體。
/// 內文從內容檔案區重新萃取，內文已被回收的郵件只有主旨與附件檔名的變體。與增量的寫入同時進行時，兩者都在單一寫入者的交易中
/// 以當時的資料與當時的版本寫入，所以結果相同。批次的交易不記錄變更、不發布變更集；搜尋的檢視依進度與版本的通知重新查詢。
/// </para>
/// <para>失敗只記錄在日誌（數量與例外，不含郵件的內容），下一次狀態改變或下次啟動時再試。</para>
/// </remarks>
public sealed partial class SearchVariantBackfill : BackgroundService, ISearchIndexStatus
{
    /// <summary>一個交易處理的郵件數：在應用程式執行期間進行，交易要短，才不會讓使用者的操作久等。</summary>
    public const int BatchSize = 50;

    private readonly SearchIndex _index;
    private readonly IStorageWriter _writer;
    private readonly ChineseSearchTextNormalizer _normalizer;
    private readonly ISearchIndexStatus? _indexStatus;
    private readonly ILogger<SearchVariantBackfill> _logger;
    private readonly Lock _gate = new();

    // 要求執行一次：最多累積一個，執行時依當時的狀態處理，所以執行期間的多次改變合併成之後的一次
    private readonly Channel<bool> _requests = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    private SearchIndexProgress _variants;

    /// <param name="index">萃取索引欄位的全文索引；可以是與交易參與者不同的實例，規則相同。</param>
    /// <param name="writer">寫入者。</param>
    /// <param name="normalizer">簡繁通用的正規化與它的狀態。</param>
    /// <param name="logger">日誌；只記錄數量與失敗。</param>
    /// <param name="indexStatus">全文索引補上的進度，合併進 <see cref="Current"/>；沒有時只有變體的進度。</param>
    public SearchVariantBackfill(
        SearchIndex index,
        IStorageWriter writer,
        ChineseSearchTextNormalizer normalizer,
        ILogger<SearchVariantBackfill> logger,
        ISearchIndexStatus? indexStatus = null)
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(normalizer);
        ArgumentNullException.ThrowIfNull(logger);
        _index = index;
        _writer = writer;
        _normalizer = normalizer;
        _logger = logger;
        _indexStatus = indexStatus;
        _normalizer.StateChanged += OnNormalizationChanged;
        if (_indexStatus is not null)
        {
            _indexStatus.Changed += OnIndexProgressChanged;
        }

        // 啟動後先執行一次
        _requests.Writer.TryWrite(true);
    }

    private enum Mode
    {
        /// <summary>功能開啟而引擎還不能使用：不做任何事。</summary>
        Idle,

        /// <summary>功能開啟而且引擎可以使用：重寫變體版本與目前不同的郵件。</summary>
        Rewrite,

        /// <summary>功能關閉：清除變體。</summary>
        Clear,
    }

    /// <inheritdoc />
    /// <remarks>全文索引的補上或變體的進度改變時引發。</remarks>
    public event EventHandler? Changed;

    /// <summary>
    /// 全文索引的補上與變體的重寫合併的進度：剩下的郵件數相加（以舊規則索引的郵件不計入變體的剩下數，所以不重複）、
    /// 總數取兩者較大的、任一個在進行就是在補上。
    /// </summary>
    public SearchIndexProgress Current
    {
        get
        {
            SearchIndexProgress index = _indexStatus?.Current ?? default;
            SearchIndexProgress variants = VariantProgress;
            return new SearchIndexProgress(index.Pending + variants.Pending, Math.Max(index.Total, variants.Total), index.IsBackfilling || variants.IsBackfilling);
        }
    }

    /// <summary>
    /// 只有變體的進度：重寫期間是變體版本與目前不同、索引版本是目前版本的郵件數（估計值）與郵件總數；
    /// 沒有在重寫時（包括清除變體與等待引擎時）是 <c>default</c>，或在重寫被取消、失敗時保留最後的估計並標為沒有在補上。
    /// 清除變體不算補上：功能關閉時搜尋不使用變體，不會有郵件因此找不到。
    /// </summary>
    public SearchIndexProgress VariantProgress
    {
        get
        {
            lock (_gate)
            {
                return _variants;
            }
        }
    }

    /// <summary>
    /// 依目前的狀態處理到沒有剩下的郵件：功能開啟而引擎可以使用時重寫變體版本與目前不同的郵件，功能關閉時清除變體，
    /// 功能開啟而引擎還不能使用時不做任何事。處理期間狀態改變時，之後的批次依新的狀態處理。主機服務在啟動與狀態改變時呼叫它；
    /// 同一時間只能有一個呼叫。
    /// </summary>
    /// <param name="cancellationToken">在批次之間取消；已提交的批次不復原，剩下的郵件之後依變體版本繼續。</param>
    /// <returns>重寫或清除的郵件數。</returns>
    /// <exception cref="OperationCanceledException">被取消。</exception>
    public async Task<int> UpdateAsync(CancellationToken cancellationToken)
    {
        int processed = 0;
        int pending = 0;
        int total = 0;
        long before = long.MaxValue;
        Mode? previous = null;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            long cursor = before;
            Mode? last = previous;
            Step step = await _writer.ExecuteAsync(
                WritePriority.Background,
                ChangeOrigin.Maintenance,
                transaction => Process(transaction, cursor, last),
                cancellationToken).ConfigureAwait(false);
            if (step.Mode == Mode.Idle)
            {
                Publish(default);
                return processed;
            }

            processed += step.Processed;
            if (step.Before is { } counted)
            {
                (pending, total) = counted;
            }

            pending = Math.Max(0, pending - step.Processed);
            bool done = false;
            if (step.After is { } recounted)
            {
                // 這一輪已經走到最舊的郵件：精確地重新計算；仍有剩下的郵件（只可能在游標之上）時，再從最新的開始一輪
                (pending, total) = recounted;
                done = pending == 0;
                before = long.MaxValue;
            }
            else
            {
                before = step.Last;
            }

            previous = step.Mode;
            Publish(step.Mode == Mode.Rewrite && !done ? new SearchIndexProgress(pending, total, IsBackfilling: true) : default);
            if (done)
            {
                return processed;
            }
        }
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        // 啟動流程在介面執行緒上呼叫，第一個等待之前的工作也不佔用它
        Task.Run(() => RunAsync(stoppingToken), stoppingToken);

    public override void Dispose()
    {
        _normalizer.StateChanged -= OnNormalizationChanged;
        if (_indexStatus is not null)
        {
            _indexStatus.Changed -= OnIndexProgressChanged;
        }

        base.Dispose();
    }

#pragma warning disable CA1031 // 任何失敗都只記錄；搜尋照常使用已有的索引，下一次狀態改變或下次啟動再試
    private async Task RunAsync(CancellationToken stoppingToken)
    {
        while (true)
        {
            try
            {
                // 先取走要求再讀取狀態：之後的狀態改變會再要求一次，不會被這次漏掉
                await _requests.Reader.ReadAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                int processed = await UpdateAsync(stoppingToken).ConfigureAwait(false);
                if (processed > 0)
                {
                    UpdateCompleted(_logger, processed);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                Stopped();
                return;
            }
            catch (Exception exception)
            {
                UpdateFailed(_logger, exception);
                Stopped();
            }
        }
    }
#pragma warning restore CA1031

    /// <summary>在寫入者的交易中處理一批：依當時的狀態決定重寫、清除或不做任何事。</summary>
    private Step Process(IWriteTransaction transaction, long before, Mode? previous)
    {
        SearchNormalization? normalization = _normalizer.Current;
        Mode mode = !_normalizer.IsEnabled ? Mode.Clear : normalization is null ? Mode.Idle : Mode.Rewrite;
        if (mode == Mode.Idle)
        {
            return new Step(mode, 0, before, null, null);
        }

        string? version = mode == Mode.Rewrite ? normalization!.Version : null;
        (int Pending, int Total)? counted = mode != previous ? Count(transaction, version) : null;
        List<long> ids = version is null
            ? transaction.Query(
                """
                SELECT message_id FROM search_document
                WHERE message_id < @before AND variants_version IS NOT NULL
                ORDER BY message_id DESC LIMIT @limit
                """,
                r => r.GetInt64(0),
                ("@before", before),
                ("@limit", BatchSize))
            : transaction.Query(
                """
                SELECT message_id FROM search_document
                WHERE message_id < @before AND index_version = @index AND (variants_version IS NULL OR variants_version <> @version)
                ORDER BY message_id DESC LIMIT @limit
                """,
                r => r.GetInt64(0),
                ("@before", before),
                ("@index", SearchIndex.CurrentVersion),
                ("@version", version),
                ("@limit", BatchSize));
        if (version is null)
        {
            foreach (long message in ids)
            {
                SearchVariantIndex.Clear(transaction, message);
            }
        }
        else
        {
            foreach (long message in ids)
            {
                SearchVariantIndex.Delete(transaction, message);
            }

            foreach ((long message, SearchDocument document, _) in _index.Extract(transaction, ids))
            {
                SearchVariantIndex.Write(transaction, message, document, normalization!);
            }
        }

        (int Pending, int Total)? recounted = ids.Count < BatchSize ? Count(transaction, version) : null;
        return new Step(mode, ids.Count, ids.Count > 0 ? ids[^1] : before, counted, recounted);
    }

    /// <summary>剩下的郵件數與郵件總數：清除時是有變體版本的郵件，重寫時是索引版本是目前版本而變體版本不是 <paramref name="version"/> 的郵件。</summary>
    private static (int Pending, int Total) Count(IWriteTransaction transaction, string? version)
    {
        (long pending, long total) = version is null
            ? transaction.Query(
                "SELECT (SELECT count(*) FROM search_document WHERE variants_version IS NOT NULL), (SELECT count(*) FROM message)",
                r => (r.GetInt64(0), r.GetInt64(1)))[0]
            : transaction.Query(
                """
                SELECT (SELECT count(*) FROM search_document WHERE index_version = @index AND (variants_version IS NULL OR variants_version <> @version)),
                       (SELECT count(*) FROM message)
                """,
                r => (r.GetInt64(0), r.GetInt64(1)),
                ("@index", SearchIndex.CurrentVersion),
                ("@version", version))[0];
        return ((int)pending, (int)total);
    }

    private void OnNormalizationChanged(object? sender, EventArgs e) => _requests.Writer.TryWrite(true);

    private void OnIndexProgressChanged(object? sender, EventArgs e) => Changed?.Invoke(this, EventArgs.Empty);

    /// <summary>重寫沒有完成就結束：保留最後的估計，標為沒有在補上。</summary>
    private void Stopped() => Publish(VariantProgress with { IsBackfilling = false });

    private void Publish(SearchIndexProgress progress)
    {
        lock (_gate)
        {
            if (progress == _variants)
            {
                return;
            }

            _variants = progress;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "The search variant update rewrote or cleared the variants of {Count} messages")]
    private static partial void UpdateCompleted(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The search variant update failed; it runs again on the next change or start")]
    private static partial void UpdateFailed(ILogger logger, Exception exception);

    /// <summary>一個交易的結果。</summary>
    /// <param name="Mode">這個交易依的狀態。</param>
    /// <param name="Processed">重寫或清除的郵件數。</param>
    /// <param name="Last">這批中最舊（識別碼最小）的郵件；沒有任何郵件時是原本的游標。</param>
    /// <param name="Before">狀態與上一個交易不同時，在處理之前計算的剩下的郵件數與總數。</param>
    /// <param name="After">不滿一批時在處理之後重新計算的剩下的郵件數與總數。</param>
    private readonly record struct Step(Mode Mode, int Processed, long Last, (int Pending, int Total)? Before, (int Pending, int Total)? After);
}
