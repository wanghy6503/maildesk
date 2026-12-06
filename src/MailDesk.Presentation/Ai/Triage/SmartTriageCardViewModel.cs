using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Core.Ai.Triage;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Ai.Reading;

namespace MailDesk.Presentation.Ai.Triage;

/// <summary>
/// 閱讀區頂端的智慧整理卡片：目前的討論串中最新一封有結構化卡片（包裹、收據、訂位）的郵件的卡片。
/// <b>只讀本機已有的結果，不執行任何 AI</b>：開啟郵件不會觸發任何外傳。與閱讀助手的精簡卡片放在同一個位置。
/// </summary>
/// <remarks>顯示的討論串換了、重新讀取，或背景的處理寫入了這個討論串的新結果時重新查詢。只能在介面執行緒上使用。</remarks>
public sealed class SmartTriageCardViewModel : ObservableObject, IDisposable
{
    private readonly ISmartTriageResults _results;
    private readonly IAiReadingSource _source;
    private readonly SynchronizationContext _ui;
    private readonly Action<Exception>? _reportFailure;
    private CancellationTokenSource _refresh = new();
    private bool _isVisible;
    private string? _title;
    private IReadOnlyList<SmartTriageField> _fields = [];
    private string? _originText;
    private string? _automationName;
    private bool _disposed;

    /// <param name="results">本機已有的結果。</param>
    /// <param name="source">閱讀區的來源（目前顯示的討論串）。</param>
    /// <param name="ui">介面執行緒的同步內容；結果的通知轉到這裡。</param>
    /// <param name="reportFailure">查詢的非預期失敗（記錄用）；失敗時不顯示卡片。</param>
    public SmartTriageCardViewModel(ISmartTriageResults results, IAiReadingSource source, SynchronizationContext ui, Action<Exception>? reportFailure = null)
    {
        ArgumentNullException.ThrowIfNull(results);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(ui);
        _results = results;
        _source = source;
        _ui = ui;
        _reportFailure = reportFailure;
        _source.Changed += OnSourceChanged;
        _results.ResultsChanged += OnResultsChanged;
        Refresh();
    }

    /// <summary>有卡片可以顯示。</summary>
    public bool IsVisible
    {
        get => _isVisible;
        private set => SetProperty(ref _isVisible, value);
    }

    /// <summary>卡片的種類，例如「包裹」。</summary>
    public string? Title
    {
        get => _title;
        private set => SetProperty(ref _title, value);
    }

    /// <summary>有值的欄位。</summary>
    public IReadOnlyList<SmartTriageField> Fields
    {
        get => _fields;
        private set => SetProperty(ref _fields, value);
    }

    /// <summary>來源的說明：郵件中的結構化資料，或 AI 擷取而且每個值都出現在郵件中。</summary>
    public string? OriginText
    {
        get => _originText;
        private set => SetProperty(ref _originText, value);
    }

    /// <summary>卡片的輔助名稱（種類與欄位）。</summary>
    public string? AutomationName
    {
        get => _automationName;
        private set => SetProperty(ref _automationName, value);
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
        _source.Changed -= OnSourceChanged;
        _results.ResultsChanged -= OnResultsChanged;
        _refresh.Cancel();
        _refresh.Dispose();
    }

    private void OnSourceChanged(object? sender, EventArgs e) => Refresh();

    private void OnResultsChanged(object? sender, SmartTriageResultsChangedEventArgs e) => _ui.Post(
        _ =>
        {
            if (!_disposed && _source.Thread is { } thread && e.Threads.Contains(thread))
            {
                Refresh();
            }
        },
        null);

    private void Refresh()
    {
        _refresh.Cancel();
        _refresh.Dispose();
        _refresh = new CancellationTokenSource();
        CurrentRefresh = RefreshAsync(_source.Thread, _refresh.Token);
    }

    private async Task RefreshAsync(ThreadId? thread, CancellationToken cancellationToken)
    {
        if (thread is not { } id)
        {
            Hide();
            return;
        }

        try
        {
            SmartTriageResult? result = await _results.FindCardAsync(id, cancellationToken).ConfigureAwait(true);
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            if (result?.Card is not { } card || SmartTriageText.Fields(card) is not { Count: > 0 } fields)
            {
                Hide();
                return;
            }

            Title = SmartTriageText.Kind(card.Kind);
            Fields = fields;
            OriginText = SmartTriageStrings.Get(result.Origin == SmartTriageOrigin.Markup ? "Card.Origin.Markup" : "Card.Origin.Model");
            AutomationName = SmartTriageStrings.Format("Card.Name", SmartTriageText.Line(card));
            IsVisible = true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 來源又換了
        }
#pragma warning disable CA1031 // 卡片只是輔助，查詢失敗時不顯示，不影響閱讀
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _reportFailure?.Invoke(exception);
            Hide();
        }
    }

    private void Hide()
    {
        IsVisible = false;
        Fields = [];
        Title = null;
        OriginText = null;
        AutomationName = null;
    }
}
