using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Triage;
using MailDesk.Presentation.Ai.Reading;
using MailDesk.Presentation.Reading.Links;

namespace MailDesk.Presentation.Ai.Triage;

/// <summary>每日簡報的進度。</summary>
public enum DailyBriefingStatus
{
    /// <summary>還沒有產生。</summary>
    Idle,

    /// <summary>正在讀取今天的重點並建構請求。</summary>
    Preparing,

    Queued,
    Running,
    Completed,
    Incomplete,
    Failed,
    Cancelled,
}

/// <summary>每日簡報需要的服務。</summary>
/// <param name="Briefing">每日簡報的建構與執行。</param>
/// <param name="Availability">AI 的可用性（「尚未設定 AI」與「設定 AI」）。</param>
/// <param name="Clipboard">剪貼簿（複製簡報）。</param>
/// <param name="Time">當地時區（可以再試的時間）。</param>
/// <param name="Ui">介面執行緒的同步內容；任務的通知轉到這裡。</param>
public sealed record DailyBriefingServices(
    IDailyBriefing Briefing,
    IAiAvailability Availability,
    ITextClipboard Clipboard,
    TimeProvider Time,
    SynchronizationContext Ui)
{
    /// <summary>非預期的失敗（記錄用）；失敗的原因另外顯示在畫面上。</summary>
    public Action<Exception>? ReportFailure { get; init; }
}

/// <summary>
/// 每日簡報：使用者按下「產生簡報」時，以今天智慧整理已有的重點彙整一次（只送重點，不送內文）。可以先「檢視將送出的內容」，
/// 檢視的就是之後送出的請求。結果是受限的 Markdown（不可信的模型文字）。只能在介面執行緒上使用。
/// </summary>
public sealed class DailyBriefingViewModel : ObservableObject, IDisposable
{
    private readonly DailyBriefingServices _services;
    private CancellationTokenSource? _work;
    private DailyBriefingRequest? _prepared;
    private IAiTask? _task;
    private DailyBriefingStatus _status;
    private string? _statusText;
    private string _text = string.Empty;
    private string? _previewText;
    private string? _footerText;
    private bool _disposed;

    public DailyBriefingViewModel(DailyBriefingServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
        GenerateCommand = new AsyncRelayCommand(GenerateAsync, () => !IsBusy && _services.Availability.IsConfigured);
        PreviewCommand = new AsyncRelayCommand(TogglePreviewAsync, () => !IsBusy && _services.Availability.IsConfigured);
        CancelCommand = new RelayCommand(Cancel, () => IsBusy);
        CopyCommand = new RelayCommand(Copy, () => HasText);
        SetUpCommand = new RelayCommand(_services.Availability.OpenSettings, () => _services.Availability.CanOpenSettings);
        _services.Availability.Changed += OnAvailabilityChanged;
    }

    public string Title { get; } = SmartTriageStrings.Get("Briefing.Title");

    public string Description { get; } = SmartTriageStrings.Get("Briefing.Description");

    public string GenerateLabel { get; } = SmartTriageStrings.Get("Briefing.Generate");

    public string CancelLabel { get; } = SmartTriageStrings.Get("Briefing.Cancel");

    public string CopyLabel { get; } = SmartTriageStrings.Get("Briefing.Copy");

    public string PreviewHeading { get; } = SmartTriageStrings.Get("Briefing.PreviewHeading");

    public string SetUpLabel => _services.Availability.SetUpLabel;

    /// <summary>AI 尚未設定時的說明；已設定時為 <see langword="null"/>。</summary>
    public string? UnavailableText => _services.Availability.UnavailableReason;

    /// <summary>「檢視將送出的內容」或「隱藏將送出的內容」。</summary>
    public string PreviewLabel => SmartTriageStrings.Get(IsPreviewOpen ? "Briefing.HidePreview" : "Briefing.Preview");

    public DailyBriefingStatus Status
    {
        get => _status;
        private set
        {
            if (SetProperty(ref _status, value))
            {
                OnPropertyChanged(nameof(IsBusy));
                GenerateCommand.NotifyCanExecuteChanged();
                PreviewCommand.NotifyCanExecuteChanged();
                CancelCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>正在準備、排隊或產生中。</summary>
    public bool IsBusy => Status is DailyBriefingStatus.Preparing or DailyBriefingStatus.Queued or DailyBriefingStatus.Running;

    /// <summary>狀態與失敗、未完整的原因；還沒有產生時為 <see langword="null"/>。</summary>
    public string? StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    /// <summary>簡報（受限的 Markdown；串流中逐步增加）。</summary>
    public string Text
    {
        get => _text;
        private set
        {
            if (SetProperty(ref _text, value))
            {
                OnPropertyChanged(nameof(HasText));
                CopyCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool HasText => Text.Length > 0;

    /// <summary>將送出的內容（端點、模型、估計的大小與完整的文字）；沒有開啟時為 <see langword="null"/>。</summary>
    public string? PreviewText
    {
        get => _previewText;
        private set
        {
            if (SetProperty(ref _previewText, value))
            {
                OnPropertyChanged(nameof(IsPreviewOpen));
                OnPropertyChanged(nameof(PreviewLabel));
            }
        }
    }

    public bool IsPreviewOpen => PreviewText is not null;

    /// <summary>模型、token 與費用；還沒有結果時為 <see langword="null"/>。</summary>
    public string? FooterText
    {
        get => _footerText;
        private set => SetProperty(ref _footerText, value);
    }

    public IAsyncRelayCommand GenerateCommand { get; }

    public IAsyncRelayCommand PreviewCommand { get; }

    public IRelayCommand CancelCommand { get; }

    public IRelayCommand CopyCommand { get; }

    public IRelayCommand SetUpCommand { get; }

    /// <summary>最近一次產生的工作；供呼叫端等待。</summary>
    public Task CurrentWork { get; private set; } = Task.CompletedTask;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _services.Availability.Changed -= OnAvailabilityChanged;
        _work?.Cancel();
        _work?.Dispose();
        DetachTask();
    }

    /// <summary>產生簡報。預覽開啟時送出的就是預覽的那一份請求；否則以今天的重點重新建構。</summary>
    public Task GenerateAsync()
    {
        CurrentWork = RunAsync();
        return CurrentWork;
    }

    private async Task RunAsync()
    {
        if (IsBusy || _disposed)
        {
            return;
        }

        CancellationToken token = Restart();
        Text = string.Empty;
        FooterText = null;
        Status = DailyBriefingStatus.Preparing;
        StatusText = SmartTriageStrings.Get("Briefing.Status.Preparing");
        DailyBriefingRequest? request = IsPreviewOpen ? _prepared : null;
        try
        {
            request ??= await _services.Briefing.PrepareAsync(AiReadingText.InterfaceLanguage(), token).ConfigureAwait(true);
            IAiTask task = await _services.Briefing.StartAsync(request, token).ConfigureAwait(true);
            AttachTask(task);
            AiTaskSnapshot final = await task.Completion.ConfigureAwait(true);
            if (ReferenceEquals(task, _task))
            {
                Show(final);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            Status = DailyBriefingStatus.Cancelled;
            StatusText = SmartTriageStrings.Get("Briefing.Status.Cancelled");
        }
        catch (Exception exception) when (exception is AiGatewayException or DailyBriefingException)
        {
            Status = DailyBriefingStatus.Failed;
            StatusText = Problem(exception);
        }
#pragma warning disable CA1031 // 簡報的非預期失敗不得讓應用程式結束；記錄並就地說明
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.ReportFailure?.Invoke(exception);
            Status = DailyBriefingStatus.Failed;
            StatusText = SmartTriageStrings.Get("Briefing.Status.Unexpected");
        }
    }

    private async Task TogglePreviewAsync()
    {
        if (IsPreviewOpen)
        {
            PreviewText = null;
            _prepared = null;
            return;
        }

        CancellationToken token = Restart();
        try
        {
            DailyBriefingRequest request = await _services.Briefing.PrepareAsync(AiReadingText.InterfaceLanguage(), token).ConfigureAwait(true);
            _prepared = request;
            PreviewText = Preview(request);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // 視窗關閉中或使用者取消
        }
        catch (Exception exception) when (exception is AiGatewayException or DailyBriefingException)
        {
            StatusText = Problem(exception);
        }
#pragma warning disable CA1031 // 預覽的非預期失敗不得讓應用程式結束；記錄並就地說明
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.ReportFailure?.Invoke(exception);
            StatusText = SmartTriageStrings.Get("Briefing.Status.Unexpected");
        }
    }

    private void Cancel()
    {
        _work?.Cancel();
        _task?.Cancel();
    }

    private void Copy()
    {
        if (!_services.Clipboard.TrySetText(Text))
        {
            StatusText = SmartTriageStrings.Get("Briefing.CopyFailed");
        }
    }

    private CancellationToken Restart()
    {
        _work?.Cancel();
        _work?.Dispose();
        _work = new CancellationTokenSource();
        return _work.Token;
    }

    private void AttachTask(IAiTask task)
    {
        DetachTask();
        _task = task;
        task.Changed += OnTaskChanged;
        Show(task.Current);
    }

    private void DetachTask()
    {
        if (_task is not null)
        {
            _task.Changed -= OnTaskChanged;
            _task = null;
        }
    }

    private void OnTaskChanged(object? sender, AiTaskSnapshot snapshot) => _services.Ui.Post(
        _ =>
        {
            if (!_disposed && ReferenceEquals(sender, _task))
            {
                Show(snapshot);
            }
        },
        null);

    private void Show(AiTaskSnapshot snapshot)
    {
        Text = snapshot.Text;
        (Status, StatusText) = snapshot.State switch
        {
            AiTaskState.Queued => (DailyBriefingStatus.Queued, SmartTriageStrings.Get("Briefing.Status.Queued")),
            AiTaskState.Running => (DailyBriefingStatus.Running, SmartTriageStrings.Get("Briefing.Status.Running")),
            AiTaskState.Completed => (DailyBriefingStatus.Completed, (string?)null),
            AiTaskState.Incomplete => (DailyBriefingStatus.Incomplete, SmartTriageStrings.Get("Briefing.Status.Incomplete")),
            AiTaskState.Cancelled => (DailyBriefingStatus.Cancelled, SmartTriageStrings.Get("Briefing.Status.Cancelled")),
            _ => (DailyBriefingStatus.Failed, snapshot.Failures.Count > 0
                ? AiText.Failure(snapshot.Failures[0], _services.Time)
                : SmartTriageStrings.Get("Briefing.Status.Unexpected")),
        };
        if (snapshot.IsFinished && snapshot.Model is { } model)
        {
            string cost = snapshot.Usage.CostUsd is { } usd ? AiText.Cost(usd) : AiStrings.Get("CostUnknown");
            string tokens = snapshot.Usage.InputTokens is { } input && snapshot.Usage.OutputTokens is { } output
                ? AiText.Tokens(input + output)
                : AiStrings.Get("CostUnknown");
            FooterText = SmartTriageStrings.Format("Briefing.Footer", model.DisplayName, tokens, cost);
        }
    }

    private string Problem(Exception exception) => exception switch
    {
        DailyBriefingException => SmartTriageStrings.Get("Briefing.NoHighlights"),
        AiGatewayException gateway => AiText.Failure(gateway.Failure, _services.Time),
        _ => SmartTriageStrings.Get("Briefing.Status.Unexpected"),
    };

    private static string Preview(DailyBriefingRequest request)
    {
        AiEndpointDescription endpoint = request.Preview.Endpoint;
        var text = new StringBuilder();
        text.Append(SmartTriageStrings.Format(
                "Briefing.PreviewSummary",
                endpoint.Origin + endpoint.Path,
                AiText.Location(endpoint.IsLocal),
                endpoint.ModelDisplayName,
                request.Highlights,
                AiText.Tokens(request.Preview.EstimatedInputTokens)))
            .Append("\n\n");
        foreach (AiPreviewSegment segment in request.Preview.Segments)
        {
            text.Append(segment.Text);
        }

        return text.ToString().TrimEnd();
    }

    private void OnAvailabilityChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(UnavailableText));
        GenerateCommand.NotifyCanExecuteChanged();
        PreviewCommand.NotifyCanExecuteChanged();
        SetUpCommand.NotifyCanExecuteChanged();
    }
}
