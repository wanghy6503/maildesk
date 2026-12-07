using MailDesk.Core.Maintenance;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Search;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Maintenance;

/// <summary>
/// <see cref="ISearchIndexRebuild"/> 的實作：在背景執行全文索引既有的完整重建（<see cref="SearchIndex.RebuildAsync"/>，
/// 命令列診斷使用的同一個重建），以它的進度更新狀態。
/// </summary>
/// <remarks>
/// <para>
/// 重建先在一個交易中清空索引，再由新到舊逐批重寫，每批一個背景優先級的交易，所以使用者的操作與同步不必久等，
/// 搜尋照常執行，只是還沒重寫的郵件暫時搜尋不到。取消或失敗時已提交的批次保留、狀態成為需要重建；
/// 還沒重寫的郵件沒有索引狀態，下次啟動時由背景補上完成。變體索引由它的交易參與者在同一批中一併寫入。
/// </para>
/// <para>釋放時（應用程式結束）取消進行中的重建。</para>
/// </remarks>
public sealed partial class SearchIndexRebuildService : ISearchIndexRebuild, IDisposable
{
    private readonly SearchIndex _index;
    private readonly IStorageWriter _writer;
    private readonly ILogger<SearchIndexRebuildService> _logger;
    private readonly Lock _gate = new();
    private SearchIndexRebuildStatus _status;
    private CancellationTokenSource? _run;
    private Task _completion = Task.CompletedTask;
    private bool _disposed;

    /// <param name="index">重寫索引的全文索引；可以是與交易參與者不同的實例，規則相同。</param>
    /// <param name="writer">寫入者。</param>
    /// <param name="logger">日誌；只記錄數量與失敗。</param>
    public SearchIndexRebuildService(SearchIndex index, IStorageWriter writer, ILogger<SearchIndexRebuildService> logger)
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(logger);
        _index = index;
        _writer = writer;
        _logger = logger;
    }

    public event EventHandler? Changed;

    public SearchIndexRebuildStatus Status
    {
        get
        {
            lock (_gate)
            {
                return _status;
            }
        }
    }

    public Task Completion
    {
        get
        {
            lock (_gate)
            {
                return _completion;
            }
        }
    }

    public bool Start()
    {
        lock (_gate)
        {
            if (_disposed || _status.State == SearchIndexRebuildState.Rebuilding)
            {
                return false;
            }

            var run = new CancellationTokenSource();
            _run = run;
            _status = new SearchIndexRebuildStatus(SearchIndexRebuildState.Rebuilding, 0, 0);
            _completion = Task.Run(() => RunAsync(run), CancellationToken.None);
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void Cancel()
    {
        lock (_gate)
        {
            _run?.Cancel();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _run?.Cancel();
        }
    }

#pragma warning disable CA1031 // 重建的任何失敗都只記錄並反映在狀態；已有的索引照常使用
    private async Task RunAsync(CancellationTokenSource run)
    {
        SearchIndexRebuildState final = SearchIndexRebuildState.NeedsRebuild;
        try
        {
            RebuildStarted(_logger);
            await _index.RebuildAsync(_writer, new Reporter(this), run.Token).ConfigureAwait(false);
            final = SearchIndexRebuildState.Idle;
            SearchIndexRebuildStatus done = Status;
            RebuildCompleted(_logger, done.Processed);
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested)
        {
            RebuildCancelled(_logger, Status.Processed);
        }
        catch (Exception exception)
        {
            RebuildFailed(_logger, exception);
        }
        finally
        {
            lock (_gate)
            {
                _status = _status with { State = final };
                if (ReferenceEquals(_run, run))
                {
                    _run = null;
                }
            }

            run.Dispose();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }
#pragma warning restore CA1031

    private void Report(SearchRebuildProgress progress)
    {
        lock (_gate)
        {
            _status = new SearchIndexRebuildStatus(SearchIndexRebuildState.Rebuilding, progress.Processed, progress.Total);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Rebuilding the search index")]
    private static partial void RebuildStarted(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "The search index was rebuilt for {Processed} message(s)")]
    private static partial void RebuildCompleted(ILogger logger, int processed);

    [LoggerMessage(Level = LogLevel.Information, Message = "Rebuilding the search index was cancelled after {Processed} message(s); the index needs to be rebuilt")]
    private static partial void RebuildCancelled(ILogger logger, int processed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Rebuilding the search index failed; the index needs to be rebuilt")]
    private static partial void RebuildFailed(ILogger logger, Exception exception);

    /// <summary>在重建的執行緒上直接更新，不經由同步內容排程，所以依序而且不會晚到。</summary>
    private sealed class Reporter(SearchIndexRebuildService owner) : IProgress<SearchRebuildProgress>
    {
        public void Report(SearchRebuildProgress value) => owner.Report(value);
    }
}
