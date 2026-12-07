using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Mailbox;

namespace MailDesk.Presentation.Ai.Reading;

/// <summary>
/// 閱讀區頂端的精簡卡片：目前的討論串已有快取的摘要時，顯示前兩個重點與「開啟助手」；另外顯示翻譯的提示。
/// <b>不執行任何 AI</b>：只查詢結果快取（<see cref="IAiReadingAssistant.FindCachedSummaryAsync"/>），沒有快取就不顯示摘要。
/// </summary>
/// <remarks>
/// 設定中關閉「閱讀區的精簡卡片」或 AI 尚未設定時不顯示摘要。顯示的討論串換了、重新讀取、設定改變，
/// 或這個討論串的摘要剛完成時重新查詢。只能在介面執行緒上使用。
/// </remarks>
public sealed partial class AiReadingCardViewModel : ObservableObject, IDisposable
{
    /// <summary>卡片顯示的重點數。</summary>
    public const int PointCount = 2;

    private readonly AiReadingServices _services;
    private readonly IAiReadingSource _source;
    private readonly AiReadingAssistantViewModel _panel;
    private CancellationTokenSource _refresh = new();
    private bool _isVisible;
    private IReadOnlyList<string> _points = [];
    private string _title = AiReadingStrings.Get("Card.Title");
    private ThreadId? _finishedThread;
    private bool _disposed;

    /// <param name="services">閱讀助手的服務。</param>
    /// <param name="source">閱讀區的來源。</param>
    /// <param name="panel">面板：「開啟助手」開啟它，翻譯的提示與它共用。</param>
    public AiReadingCardViewModel(AiReadingServices services, IAiReadingSource source, AiReadingAssistantViewModel panel)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(panel);
        _services = services;
        _source = source;
        _panel = panel;
        OpenCommand = new RelayCommand(panel.Open);
        _source.Changed += OnSourceChanged;
        _services.Settings.Changed += OnSettingsChanged;
        _services.Availability.Changed += OnAvailabilityChanged;
        _panel.ResultFinished += OnResultFinished;
        TranslationPrompt.PropertyChanged += OnPromptChanged;
        Refresh();
    }

    /// <summary>有快取的摘要可以顯示。</summary>
    public bool IsVisible
    {
        get => _isVisible;
        private set
        {
            if (SetProperty(ref _isVisible, value))
            {
                OnPropertyChanged(nameof(HasContent));
            }
        }
    }

    /// <summary>摘要的前兩個重點（模型的文字，以純文字呈現）。</summary>
    public IReadOnlyList<string> Points
    {
        get => _points;
        private set => SetProperty(ref _points, value);
    }

    /// <summary>卡片有任何內容（摘要或翻譯的提示）。</summary>
    public bool HasContent => IsVisible || TranslationPrompt.IsVisible;

    public string Name { get; } = AiReadingStrings.Get("Card.Name");

    /// <summary>
    /// 摘要是面板在這次閱讀這個討論串時剛執行完成的就只稱「AI 摘要」；其他時候（換過討論串、重新開啟）標示「先前的結果」。
    /// </summary>
    public string Title
    {
        get => _title;
        private set => SetProperty(ref _title, value);
    }

    public string OpenText { get; } = AiReadingStrings.Get("Card.Open");

    /// <summary>開啟助手（面板顯示快取中的完整摘要）。</summary>
    public IRelayCommand OpenCommand { get; }

    public AiTranslationPromptViewModel TranslationPrompt => _panel.TranslationPrompt;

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
        _services.Settings.Changed -= OnSettingsChanged;
        _services.Availability.Changed -= OnAvailabilityChanged;
        _panel.ResultFinished -= OnResultFinished;
        TranslationPrompt.PropertyChanged -= OnPromptChanged;
        _refresh.Cancel();
        _refresh.Dispose();
    }

    private void OnSourceChanged(object? sender, EventArgs e)
    {
        if (_source.Thread != _finishedThread)
        {
            _finishedThread = null;
        }

        Refresh();
    }

    private void OnAvailabilityChanged(object? sender, EventArgs e) => Refresh();

    private void OnSettingsChanged(object? sender, AiSettingsChangedEventArgs e) => _services.Ui.Post(
        _ =>
        {
            if (!_disposed)
            {
                Refresh();
            }
        },
        null);

    private void OnResultFinished(object? sender, AiReadingFinishedEventArgs e)
    {
        if (e.Result.Action == AiAction.Summarize && e.Result.Status == AiReadingStatus.Completed && e.Result.Thread == _source.Thread)
        {
            _finishedThread = e.Result.Thread;
            Refresh();
        }
    }

    private void OnPromptChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AiTranslationPromptViewModel.IsVisible) or null or "")
        {
            OnPropertyChanged(nameof(HasContent));
        }
    }

    private void Refresh()
    {
        _refresh.Cancel();
        _refresh.Dispose();
        _refresh = new CancellationTokenSource();
        CurrentRefresh = RefreshAsync(_source.Thread, _refresh.Token);
    }

    private async Task RefreshAsync(ThreadId? thread, CancellationToken cancellationToken)
    {
        if (thread is not { } id || !_services.Availability.IsConfigured || !_services.Settings.Current.Features.ReadingCard)
        {
            Hide();
            return;
        }

        try
        {
            AiCachedSummary? cached = await _services.Assistant.FindCachedSummaryAsync(id, new AiReadingOptions(AiReadingText.InterfaceLanguage()), cancellationToken).ConfigureAwait(true);
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            if (cached is null || cached.Summary.Points.Count == 0)
            {
                Hide();
                return;
            }

            Points = [.. cached.Summary.Points.Take(PointCount).Select(point => point.Text)];
            Title = AiReadingStrings.Get(id == _finishedThread ? "Card.Name" : "Card.Title");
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
            _services.ReportFailure?.Invoke(exception);
            Hide();
        }
    }

    private void Hide()
    {
        IsVisible = false;
        Points = [];
    }
}
