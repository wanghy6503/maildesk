using System.Collections.Specialized;
using System.ComponentModel;
using MailDesk.Core.Ai.Triage;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Mailbox;

namespace MailDesk.Presentation.Ai.Triage;

/// <summary>
/// 把智慧整理已有的重點與「可能需要處理」的提示放到清單列上。<b>只查詢本機已有的結果</b>（<see cref="ISmartTriageResults"/>），
/// 不執行任何 AI：捲動清單、載入更多與開啟郵件都不會觸發任何外傳。
/// </summary>
/// <remarks>
/// 列加入清單時、討論串有新郵件（郵件數或最後活動時間改變）時，以及背景的處理寫入了新結果時查詢；
/// 同一輪的多次變動合併成一次查詢。只能在介面執行緒上建立與釋放。
/// </remarks>
public sealed class SmartTriageListDecorator : IDisposable
{
    private readonly ThreadListViewModel _list;
    private readonly ISmartTriageResults _results;
    private readonly SynchronizationContext _ui;
    private readonly Action<Exception>? _reportFailure;
    private readonly Dictionary<ThreadRowViewModel, (int Count, DateTimeOffset Activity)> _watched = [];
    private readonly HashSet<ThreadId> _queued = [];
    private bool _scheduled;
    private bool _disposed;

    /// <param name="list">討論串清單。</param>
    /// <param name="results">本機已有的結果。</param>
    /// <param name="ui">介面執行緒的同步內容；結果的通知轉到這裡。</param>
    /// <param name="reportFailure">查詢的非預期失敗（記錄用）；失敗時列不顯示重點。</param>
    public SmartTriageListDecorator(ThreadListViewModel list, ISmartTriageResults results, SynchronizationContext ui, Action<Exception>? reportFailure = null)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(results);
        ArgumentNullException.ThrowIfNull(ui);
        _list = list;
        _results = results;
        _ui = ui;
        _reportFailure = reportFailure;
        _list.Rows.CollectionChanged += OnRowsChanged;
        _results.ResultsChanged += OnResultsChanged;
        Watch(_list.Rows);
    }

    /// <summary>最近一次查詢；供呼叫端等待。</summary>
    public Task CurrentRefresh { get; private set; } = Task.CompletedTask;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _list.Rows.CollectionChanged -= OnRowsChanged;
        _results.ResultsChanged -= OnResultsChanged;
        foreach (ThreadRowViewModel row in _watched.Keys)
        {
            row.PropertyChanged -= OnRowChanged;
        }

        _watched.Clear();
    }

    private void OnRowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            foreach (ThreadRowViewModel gone in _watched.Keys.Where(row => !_list.Rows.Contains(row)).ToList())
            {
                Unwatch(gone);
            }

            Watch(_list.Rows);
            return;
        }

        foreach (ThreadRowViewModel row in e.OldItems?.OfType<ThreadRowViewModel>() ?? [])
        {
            Unwatch(row);
        }

        Watch(e.NewItems?.OfType<ThreadRowViewModel>() ?? []);
    }

    private void Watch(IEnumerable<ThreadRowViewModel> rows)
    {
        foreach (ThreadRowViewModel row in rows)
        {
            if (_watched.TryAdd(row, (row.MessageCount, row.Summary.LastActivity)))
            {
                row.PropertyChanged += OnRowChanged;
                Queue(row.Id);
            }
        }
    }

    private void Unwatch(ThreadRowViewModel row)
    {
        if (_watched.Remove(row))
        {
            row.PropertyChanged -= OnRowChanged;
        }
    }

    // 列整列更新時（新郵件、時間的重算）只有郵件數或最後活動時間改變才需要重新查詢
    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not ThreadRowViewModel row || e.PropertyName is not (null or "") || !_watched.TryGetValue(row, out (int Count, DateTimeOffset Activity) seen))
        {
            return;
        }

        (int Count, DateTimeOffset Activity) now = (row.MessageCount, row.Summary.LastActivity);
        if (now != seen)
        {
            _watched[row] = now;
            Queue(row.Id);
        }
    }

    private void OnResultsChanged(object? sender, SmartTriageResultsChangedEventArgs e) => _ui.Post(
        _ =>
        {
            if (_disposed)
            {
                return;
            }

            HashSet<ThreadId> shown = [.. _list.Rows.Select(row => row.Id)];
            foreach (ThreadId thread in e.Threads.Where(shown.Contains))
            {
                Queue(thread);
            }
        },
        null);

    private void Queue(ThreadId thread)
    {
        _queued.Add(thread);
        if (_scheduled)
        {
            return;
        }

        _scheduled = true;
        _ui.Post(_ => Flush(), null);
    }

    private void Flush()
    {
        _scheduled = false;
        if (_disposed || _queued.Count == 0)
        {
            return;
        }

        List<ThreadId> threads = [.. _queued];
        _queued.Clear();
        CurrentRefresh = RefreshAsync(threads);
    }

    private async Task RefreshAsync(IReadOnlyList<ThreadId> threads)
    {
        IReadOnlyDictionary<ThreadId, SmartTriageResult> found;
        try
        {
            found = await _results.FindLatestAsync(threads, CancellationToken.None).ConfigureAwait(true);
        }
#pragma warning disable CA1031 // 重點只是輔助，查詢失敗時不顯示，不影響清單
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _reportFailure?.Invoke(exception);
            return;
        }

        if (_disposed)
        {
            return;
        }

        HashSet<ThreadId> requested = [.. threads];
        foreach (ThreadRowViewModel row in _list.Rows.Where(row => requested.Contains(row.Id)))
        {
            if (found.TryGetValue(row.Id, out SmartTriageResult? result) && SmartTriageText.RowText(result) is { } text)
            {
                row.SetTriage(text, SmartTriageStrings.Format(result.Gist is null ? "Row.CardAutomation" : "Row.GistAutomation", text), SmartTriageText.Hint(result));
            }
            else
            {
                row.SetTriage(null, null, null);
            }
        }
    }
}
