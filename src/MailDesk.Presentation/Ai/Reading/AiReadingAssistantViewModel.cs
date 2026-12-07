using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Mailbox;

namespace MailDesk.Presentation.Ai.Reading;

/// <summary>一次閱讀動作結束了。</summary>
public sealed class AiReadingFinishedEventArgs(AiReadingResultViewModel result) : EventArgs
{
    public AiReadingResultViewModel Result { get; } = result;
}

/// <summary>
/// 閱讀助手的側邊面板：範圍（此郵件、整串、選取的文字）、動作（摘要、翻譯、擷取待辦、建議回覆、提問，以及適用於範圍的自訂動作）、模型、
/// 「檢視將送出的內容」、執行與取消、狀態、串流中的結果、來源清單與頁尾。
/// </summary>
/// <remarks>
/// <para>
/// <b>綁定</b>：結果屬於建立時的討論串。面板只顯示目前來源（<see cref="IAiReadingSource.Thread"/>）的結果；切換到其他郵件時，
/// 進行中的任務繼續執行並寫入快取，但不顯示在新的郵件上；回到原郵件時再顯示（仍在進行或已結束的結果）。
/// 最近的 <see cref="MaxSessions"/> 個討論串的結果保留在記憶體；更早的被丟棄（停止監看新郵件，任務照常完成），之後執行會命中快取。
/// 面板開啟、目前的討論串沒有任何結果時，快取中的摘要（不執行任何 AI）以「先前的結果」顯示。
/// </para>
/// <para>
/// <b>外傳</b>：只有使用者按下「執行」（或翻譯的提示、重試、重新執行）才送出；「檢視將送出的內容」只建構請求，
/// 之後按下執行時送出的就是檢視的那一份（選項或來源改變時檢視作廢）。同意與預算由閘道處理。
/// </para>
/// <para>AI 尚未設定時面板顯示「尚未設定 AI」與「設定 AI」，不能執行。只能在介面執行緒上使用。</para>
/// </remarks>
public sealed partial class AiReadingAssistantViewModel : ObservableObject, IDisposable, IAiReadingResultHost
{
    /// <summary>保留結果的討論串數。</summary>
    public const int MaxSessions = 20;

    private readonly AiReadingServices _services;
    private readonly IAiReadingSource _source;
    private readonly Dictionary<ThreadId, Session> _sessions = [];
    private readonly LinkedList<ThreadId> _recent = new();
    private readonly IReadOnlyList<AiReadingActionOption> _builtInActions;
    private CancellationTokenSource _cached = new();
    private CancellationTokenSource? _previewing;
    private ThreadId? _thread;
    private bool _isOpen;
    private AiOption<AiReadingScopeKind> _selectedScope;
    private AiReadingActionOption _selectedAction;
    private AiOption<string> _selectedTargetLanguage;
    private AiOption<AiModelProfileId?>? _selectedModel;
    private string _question = string.Empty;
    private AiReadingPreviewViewModel? _preview;
    private string? _previewError;
    private bool _isPreparingPreview;
    private AiReadingResultViewModel? _result;
    private bool _refreshingModels;
    private bool _refreshingActions;
    private bool _disposed;

    public AiReadingAssistantViewModel(AiReadingServices services, IAiReadingSource source)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(source);
        _services = services;
        _source = source;
        Scopes = [.. new[] { AiReadingScopeKind.Message, AiReadingScopeKind.Thread, AiReadingScopeKind.Selection }.Select(kind => new AiOption<AiReadingScopeKind>(kind, AiReadingText.Scope(kind)))];
        _builtInActions = [.. new[] { AiAction.Summarize, AiAction.Translate, AiAction.ExtractTodos, AiAction.SuggestReplies, AiAction.AskThread }.Select(action => new AiReadingActionOption(action, AiReadingText.Action(action)))];
        TargetLanguages = [.. AiReadingText.TargetLanguages.Select(tag => new AiOption<string>(tag, AiReadingText.LanguageName(tag)))];
        _selectedScope = Scopes[1];
        _selectedAction = _builtInActions[0];
        string interfaceTag = AiReadingText.InterfaceLanguage().Tag;
        _selectedTargetLanguage = TargetLanguages.FirstOrDefault(option => option.Value == interfaceTag) ?? TargetLanguages[0];

        RunCommand = new AsyncRelayCommand(RunAsync, CanRun);
        PreviewCommand = new AsyncRelayCommand(PreviewAsync, CanPrepare);
        ClosePreviewCommand = new RelayCommand(() => ClearPreview());
        CloseCommand = new RelayCommand(Close);
        SetUpCommand = new RelayCommand(() => _services.Availability.OpenSettings(), () => _services.Availability.CanOpenSettings);

        TranslationPrompt = new AiTranslationPromptViewModel(services, source);
        TranslationPrompt.TranslateRequested += OnTranslateRequested;
        _thread = source.Thread;
        _source.Changed += OnSourceChanged;
        _services.Settings.Changed += OnSettingsChanged;
        _services.Availability.Changed += OnAvailabilityChanged;
        RefreshActions();
        RefreshModels();
    }

    /// <summary>一次閱讀動作結束了（任何討論串）；在介面執行緒上引發。精簡卡片以它在摘要完成之後重新查詢快取。</summary>
    public event EventHandler<AiReadingFinishedEventArgs>? ResultFinished;

    public bool IsOpen
    {
        get => _isOpen;
        private set => SetProperty(ref _isOpen, value);
    }

    public string Title { get; } = AiReadingStrings.Get("Panel.Title");

    public string CloseText { get; } = AiReadingStrings.Get("Panel.Close");

    /// <summary>AI 已設定。否則面板只顯示 <see cref="UnavailableText"/> 與「設定 AI」。</summary>
    public bool IsAvailable => _services.Availability.IsConfigured;

    public string? UnavailableText => _services.Availability.UnavailableReason;

    public string SetUpText => _services.Availability.SetUpLabel;

    public bool CanSetUp => _services.Availability.CanOpenSettings;

    public IRelayCommand SetUpCommand { get; }

    /// <summary>閱讀區正顯示一個討論串。</summary>
    public bool HasSource => _thread is not null;

    public string NoSourceText { get; } = AiReadingStrings.Get("Panel.NoSource");

    public string ScopeLabel { get; } = AiReadingStrings.Get("Panel.Scope");

    public string ActionLabel { get; } = AiReadingStrings.Get("Panel.Action");

    public string TargetLanguageLabel { get; } = AiReadingStrings.Get("Panel.TargetLanguage");

    public string QuestionLabel { get; } = AiReadingStrings.Get("Panel.Question");

    public string ModelLabel { get; } = AiReadingStrings.Get("Panel.Model");

    public string PreviewText { get; } = AiReadingStrings.Get("Panel.Preview");

    public string RunText { get; } = AiReadingStrings.Get("Panel.Run");

    public string CancelText { get; } = AiReadingStrings.Get("Panel.Cancel");

    public string SourcesLabel { get; } = AiReadingStrings.Get("Sources.Title");

    public string CopyText { get; } = AiReadingStrings.Get("Result.Copy");

    public string RetryText { get; } = AiReadingStrings.Get("Result.Retry");

    public string PointsLabel { get; } = AiReadingStrings.Get("Summary.Points");

    public string AsksLabel { get; } = AiReadingStrings.Get("Summary.Asks");

    public string OriginalLabel { get; } = AiReadingStrings.Get("Translation.Original");

    public string TranslatedLabel { get; } = AiReadingStrings.Get("Translation.Translated");

    public string InsertReplyText { get; } = AiReadingStrings.Get("Reply.Insert");

    public IReadOnlyList<AiOption<AiReadingScopeKind>> Scopes { get; }

    public AiOption<AiReadingScopeKind> SelectedScope
    {
        get => _selectedScope;
        set
        {
            if (value is not null && SetProperty(ref _selectedScope, value))
            {
                OptionsChanged();
                OnPropertyChanged(nameof(IsSelectionScope));

                // 自訂動作只列在它適用的範圍
                RefreshActions();
            }
        }
    }

    public bool IsSelectionScope => _selectedScope.Value == AiReadingScopeKind.Selection;

    /// <summary>目前的討論串有從右鍵選單帶來的選取文字。</summary>
    public bool HasSelection => CurrentSession?.Selection is not null;

    /// <summary>選取的文字的開頭（最多 80 個字元）；沒有選取時是如何選取的說明。</summary>
    public string SelectionText => CurrentSession?.Selection is { } selection
        ? AiReadingStrings.Format("Scope.SelectionPreview", Shorten(selection.Text, 80))
        : AiReadingStrings.Get("Scope.SelectionHint");

    /// <summary>
    /// 動作：摘要、翻譯、擷取待辦、建議回覆、提問，之後是適用於目前範圍的自訂動作（依設定中的順序）。
    /// 範圍或設定改變時重新列出；選取的自訂動作不再適用或被刪除時回到摘要。
    /// </summary>
    public ObservableCollection<AiReadingActionOption> Actions { get; } = [];

    public AiReadingActionOption SelectedAction
    {
        get => _selectedAction;
        set
        {
            if (value is not null && !_refreshingActions && SetProperty(ref _selectedAction, value))
            {
                OnPropertyChanged(nameof(IsTranslate));
                OnPropertyChanged(nameof(IsQuestion));
                RefreshModels();
                OptionsChanged();
            }
        }
    }

    public bool IsTranslate => _selectedAction.Value == AiAction.Translate;

    public bool IsQuestion => _selectedAction.Value == AiAction.AskThread;

    public IReadOnlyList<AiOption<string>> TargetLanguages { get; }

    public AiOption<string> SelectedTargetLanguage
    {
        get => _selectedTargetLanguage;
        set
        {
            if (value is not null && SetProperty(ref _selectedTargetLanguage, value))
            {
                OptionsChanged();
            }
        }
    }

    /// <summary>提問的問題；送出之後清空。</summary>
    public string Question
    {
        get => _question;
        set
        {
            if (SetProperty(ref _question, value ?? string.Empty))
            {
                OptionsChanged();
            }
        }
    }

    /// <summary>模型的選項：「動作的預設（名稱）」與每個模型設定檔。</summary>
    public ObservableCollection<AiOption<AiModelProfileId?>> Models { get; } = [];

    public AiOption<AiModelProfileId?>? SelectedModel
    {
        get => _selectedModel;
        set
        {
            if (value is not null && SetProperty(ref _selectedModel, value) && !_refreshingModels)
            {
                OptionsChanged();
            }
        }
    }

    public IAsyncRelayCommand RunCommand { get; }

    /// <summary>建構將送出的內容並顯示（不送出）。</summary>
    public IAsyncRelayCommand PreviewCommand { get; }

    public IRelayCommand ClosePreviewCommand { get; }

    public IRelayCommand CloseCommand { get; }

    /// <summary>將送出的內容；沒有檢視時為 <see langword="null"/>。</summary>
    public AiReadingPreviewViewModel? Preview
    {
        get => _preview;
        private set
        {
            if (SetProperty(ref _preview, value))
            {
                OnPropertyChanged(nameof(HasPreview));
            }
        }
    }

    public bool HasPreview => _preview is not null;

    /// <summary>無法建構將送出的內容的原因；沒有時為 <see langword="null"/>。</summary>
    public string? PreviewError
    {
        get => _previewError;
        private set => SetProperty(ref _previewError, value);
    }

    /// <summary>目前的討論串最近一次的結果；沒有時為 <see langword="null"/>。</summary>
    public AiReadingResultViewModel? Result
    {
        get => _result;
        private set
        {
            AiReadingResultViewModel? previous = _result;
            if (SetProperty(ref _result, value))
            {
                if (previous is not null)
                {
                    previous.PropertyChanged -= OnResultChanged;
                }

                if (value is not null)
                {
                    value.PropertyChanged += OnResultChanged;
                }

                OnPropertyChanged(nameof(HasResult));
                RunCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool HasResult => _result is not null;

    /// <summary>翻譯的提示（與精簡卡片共用）。</summary>
    public AiTranslationPromptViewModel TranslationPrompt { get; }

    /// <summary>目前的討論串；與 <see cref="IAiReadingSource.Thread"/> 相同（換了之後才更新）。</summary>
    public ThreadId? Thread => _thread;

    /// <summary>最近一次查詢快取中的摘要；供呼叫端等待。</summary>
    public Task CurrentCachedLookup { get; private set; } = Task.CompletedTask;

    /// <summary>最近一次開始的執行（含準備）；供呼叫端等待。</summary>
    public Task CurrentRun { get; private set; } = Task.CompletedTask;

    private Session? CurrentSession => _thread is { } thread ? _sessions.GetValueOrDefault(thread) : null;

    /// <summary>開啟面板；目前的討論串沒有結果時顯示快取中的摘要（如果有）。</summary>
    public void Open()
    {
        IsOpen = true;
        ShowCachedSummaryIfIdle();
    }

    /// <summary>關閉面板；結果與進行中的任務都保留，問題的文字也保留。</summary>
    public void Close()
    {
        IsOpen = false;
        ClearPreview();
    }

    public void Toggle()
    {
        if (IsOpen)
        {
            Close();
        }
        else
        {
            Open();
        }
    }

    /// <summary>
    /// 以閱讀頁的選取文字開啟（右鍵選單）：範圍改為「選取的文字」。選取所屬的郵件是閱讀區中有焦點的郵件，沒有時是最後一封顯示的郵件。
    /// 沒有顯示討論串或文字是空白時只開啟面板。
    /// </summary>
    public void OpenWithSelection(string? selectedText)
    {
        if (_thread is { } thread && !string.IsNullOrWhiteSpace(selectedText) && (_source.FocusedMessage ?? _source.LastMessage) is { } message)
        {
            SessionFor(thread).Selection = new SelectedText(selectedText, message);
            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(SelectionText));
            SelectedScope = Scopes.First(option => option.Value == AiReadingScopeKind.Selection);
            OptionsChanged();
        }

        Open();
    }

    /// <summary>翻譯一封郵件到介面語言（翻譯的提示）：開啟面板並立即執行。</summary>
    public void TranslateMessage(MessageId message)
    {
        if (_thread is not { } thread || !IsAvailable)
        {
            Open();
            return;
        }

        SelectedAction = Actions.First(option => option.Value == AiAction.Translate);
        SelectedScope = Scopes.First(option => option.Value == AiReadingScopeKind.Message);
        string tag = AiReadingText.InterfaceLanguage().Tag;
        SelectedTargetLanguage = TargetLanguages.FirstOrDefault(option => option.Value == tag) ?? SelectedTargetLanguage;
        Open();
        if (Result?.IsBusy == true)
        {
            return;
        }

        var invocation = new AiReadingInvocation(
            AiAction.Translate,
            AiReadingScope.ForMessage(thread, message),
            new AiReadingOptions(new AiOutputLanguage(SelectedTargetLanguage.Value)) { Model = SelectedModel?.Value },
            null,
            []);
        CurrentRun = Start(invocation, null);
    }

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
        TranslationPrompt.TranslateRequested -= OnTranslateRequested;
        TranslationPrompt.Dispose();
        _cached.Cancel();
        _cached.Dispose();
        _previewing?.Cancel();
        foreach (Session session in _sessions.Values)
        {
            session.Result?.Dispose();
        }

        _sessions.Clear();
    }

    Task<AiReadingRequest> IAiReadingResultHost.PrepareAsync(AiReadingInvocation invocation, CancellationToken cancellationToken) =>
        PrepareAsync(invocation, cancellationToken);

    void IAiReadingResultHost.Reveal(MessageId message) => _source.Reveal(message);

    void IAiReadingResultHost.Retry(AiReadingResultViewModel result) =>
        Restart(result, result.Invocation with { Options = result.Invocation.Options with { ReadCache = false } });

    void IAiReadingResultHost.Rerun(AiReadingResultViewModel result) =>
        Restart(result, result.Invocation with { Options = result.Invocation.Options with { ReadCache = true } });

    void IAiReadingResultHost.Snooze(ThreadId thread, DateOnly? due) => _services.Handoff?.OpenSnoozePicker(thread, due);

    async Task IAiReadingResultHost.ReplyAsync(MessageId message, string text)
    {
        if (_services.Handoff is not { } handoff)
        {
            return;
        }

        try
        {
            await handoff.ReplyWithTextAsync(message, text, CancellationToken.None).ConfigureAwait(true);
        }
#pragma warning disable CA1031 // 放進回覆草稿的失敗由交接的一方說明；這裡只記錄，不讓應用程式結束
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.ReportFailure?.Invoke(exception);
        }
    }

    void IAiReadingResultHost.Finished(AiReadingResultViewModel result)
    {
        // 完成的回答成為同一個討論串之後提問的上下文
        if (result.Action == AiAction.AskThread
            && result.Status is AiReadingStatus.Completed or AiReadingStatus.Incomplete
            && result.Invocation.Question is { } question
            && result.AnswerText is { } answer
            && _sessions.TryGetValue(result.Thread, out Session? session))
        {
            session.History.Add(new AiThreadExchange(question, answer));
        }

        RunCommand.NotifyCanExecuteChanged();
        PreviewCommand.NotifyCanExecuteChanged();
        ResultFinished?.Invoke(this, new AiReadingFinishedEventArgs(result));
    }

    private Task<AiReadingRequest> PrepareAsync(AiReadingInvocation invocation, CancellationToken cancellationToken)
    {
        IAiReadingAssistant assistant = _services.Assistant;
        return invocation.Action switch
        {
            AiAction.Summarize => assistant.PrepareSummaryAsync(invocation.Scope, invocation.Options, cancellationToken),
            AiAction.Translate => assistant.PrepareTranslationAsync(invocation.Scope, invocation.Options, cancellationToken),
            AiAction.ExtractTodos => assistant.PrepareTodosAsync(invocation.Scope, invocation.Options, cancellationToken),
            AiAction.SuggestReplies => assistant.PrepareReplySuggestionsAsync(invocation.Scope, invocation.Options, cancellationToken),
            AiAction.CustomAction => _services.CustomActions is { } custom && invocation.Custom is { } action
                ? custom.PrepareAsync(action, invocation.Scope, invocation.Options, cancellationToken)
                : throw new InvalidOperationException("Custom actions are not available."),
            _ => assistant.PrepareQuestionAsync(invocation.Scope, invocation.Question ?? string.Empty, invocation.History, invocation.Options, cancellationToken),
        };
    }

    private bool CanPrepare() =>
        IsAvailable
        && _thread is not null
        && !_isPreparingPreview
        && (!IsQuestion || !string.IsNullOrWhiteSpace(_question))
        && (!IsSelectionScope || HasSelection)
        && (_selectedScope.Value != AiReadingScopeKind.Message || (_source.FocusedMessage ?? _source.LastMessage) is not null);

    private bool CanRun() => CanPrepare() && Result?.IsBusy != true;

    private async Task RunAsync()
    {
        if (Invocation() is not { } invocation)
        {
            return;
        }

        AiReadingRequest? prepared = Preview?.Request;
        ClearPreview();
        if (IsQuestion)
        {
            Question = string.Empty;
        }

        CurrentRun = Start(invocation, prepared);
        await CurrentRun.ConfigureAwait(true);
    }

    private async Task PreviewAsync()
    {
        if (Invocation() is not { } invocation)
        {
            return;
        }

        ClearPreview();
        _previewing = new CancellationTokenSource();
        CancellationToken token = _previewing.Token;
        _isPreparingPreview = true;
        PreviewCommand.NotifyCanExecuteChanged();
        try
        {
            AiReadingRequest request = await PrepareAsync(invocation, token).ConfigureAwait(true);
            if (!token.IsCancellationRequested)
            {
                Preview = new AiReadingPreviewViewModel(request);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // 選項或來源改變了：檢視作廢
        }
        catch (AiGatewayException exception)
        {
            PreviewError = AiReadingStrings.Format("Preview.Failed", AiText.Failure(exception.Failure, _services.Time));
        }
        catch (AiReadingException exception)
        {
            PreviewError = AiReadingStrings.Format("Preview.Failed", AiReadingText.Problem(exception.Problem));
        }
        finally
        {
            _isPreparingPreview = false;
            PreviewCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>以面板目前的選項建立呼叫內容；不能執行時為 <see langword="null"/>。</summary>
    private AiReadingInvocation? Invocation()
    {
        if (_thread is not { } thread || !CanPrepare())
        {
            return null;
        }

        Session session = SessionFor(thread);
        AiReadingScope scope;
        switch (_selectedScope.Value)
        {
            case AiReadingScopeKind.Thread:
                scope = AiReadingScope.ForThread(thread);
                break;
            case AiReadingScopeKind.Selection when session.Selection is { } selection:
                scope = AiReadingScope.ForSelection(thread, selection.Message, selection.Text);
                break;
            default:
                if ((_source.FocusedMessage ?? _source.LastMessage) is not { } message)
                {
                    return null;
                }

                scope = AiReadingScope.ForMessage(thread, message);
                break;
        }

        AiOutputLanguage language = IsTranslate ? new AiOutputLanguage(_selectedTargetLanguage.Value) : AiReadingText.InterfaceLanguage();
        return new AiReadingInvocation(
            _selectedAction.Value,
            scope,
            new AiReadingOptions(language) { Model = _selectedModel?.Value },
            IsQuestion ? _question.Trim() : null,
            IsQuestion ? [.. session.History] : [])
        {
            Custom = _selectedAction.Custom,
        };
    }

    private Task Start(AiReadingInvocation invocation, AiReadingRequest? prepared)
    {
        Session session = SessionFor(invocation.Scope.Thread);
        var result = new AiReadingResultViewModel(_services, this, invocation);

        // 同一個討論串只保留最近的一個結果；被取代的停止監看新郵件，任務照常完成並寫入快取
        session.Result?.Dispose();
        session.Result = result;
        if (_thread == invocation.Scope.Thread)
        {
            Result = result;
        }

        return result.StartAsync(prepared);
    }

    private void Restart(AiReadingResultViewModel previous, AiReadingInvocation invocation)
    {
        if (!_sessions.TryGetValue(previous.Thread, out Session? session) || !ReferenceEquals(session.Result, previous) || previous.IsBusy)
        {
            return;
        }

        CurrentRun = Start(invocation, null);
    }

    private Session SessionFor(ThreadId thread)
    {
        if (_sessions.TryGetValue(thread, out Session? session))
        {
            _recent.Remove(thread);
            _recent.AddFirst(thread);
            return session;
        }

        session = new Session();
        _sessions[thread] = session;
        _recent.AddFirst(thread);
        while (_recent.Count > MaxSessions && _recent.Last is { } oldest)
        {
            _recent.RemoveLast();
            if (_sessions.Remove(oldest.Value, out Session? dropped))
            {
                dropped.Result?.Dispose();
            }
        }

        return session;
    }

    private void OnSourceChanged(object? sender, EventArgs e)
    {
        ThreadId? thread = _source.Thread;
        if (thread == _thread)
        {
            RunCommand.NotifyCanExecuteChanged();
            PreviewCommand.NotifyCanExecuteChanged();
            return;
        }

        // 換了來源：檢視作廢，面板改為顯示新來源的結果（沒有時是空的），其他討論串的任務照常進行
        _thread = thread;
        ClearPreview();
        _cached.Cancel();
        Result = CurrentSession?.Result;
        if (_selectedScope.Value == AiReadingScopeKind.Selection && !HasSelection)
        {
            SelectedScope = Scopes.First(option => option.Value == AiReadingScopeKind.Thread);
        }

        OnPropertyChanged(nameof(Thread));
        OnPropertyChanged(nameof(HasSource));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SelectionText));
        RunCommand.NotifyCanExecuteChanged();
        PreviewCommand.NotifyCanExecuteChanged();
        if (IsOpen)
        {
            ShowCachedSummaryIfIdle();
        }
    }

    private void OnAvailabilityChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(IsAvailable));
        OnPropertyChanged(nameof(UnavailableText));
        OnPropertyChanged(nameof(CanSetUp));
        SetUpCommand.NotifyCanExecuteChanged();
        RunCommand.NotifyCanExecuteChanged();
        PreviewCommand.NotifyCanExecuteChanged();
        RefreshModels();
    }

    private void OnSettingsChanged(object? sender, AiSettingsChangedEventArgs e) => _services.Ui.Post(
        _ =>
        {
            if (!_disposed)
            {
                RefreshActions();
                RefreshModels();
            }
        },
        null);

    private void OnTranslateRequested(object? sender, AiTranslateRequestedEventArgs e) => TranslateMessage(e.Message);

    private void OnResultChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AiReadingResultViewModel.Status) or null or "")
        {
            RunCommand.NotifyCanExecuteChanged();
        }
    }

    private void OptionsChanged()
    {
        ClearPreview();
        RunCommand.NotifyCanExecuteChanged();
        PreviewCommand.NotifyCanExecuteChanged();
    }

    private void ClearPreview()
    {
        _previewing?.Cancel();
        _previewing = null;
        Preview = null;
        PreviewError = null;
    }

    /// <summary>
    /// 動作的選項：內建的動作，之後是適用於目前範圍的自訂動作（沒有自訂動作的服務時不列出）。內建的動作一律保留，只更新後面的自訂動作；
    /// 選取的自訂動作仍然存在而且適用時保留它（內容改變時換成新的內容），否則回到第一個動作。
    /// </summary>
    private void RefreshActions()
    {
        AiCustomActionScopes scope = AiCustomActionRules.ScopeOf(_selectedScope.Value);
        List<AiReadingActionOption> custom = _services.CustomActions is null
            ? []
            : [.. _services.Settings.Current.CustomActionsFor(scope).Select(action => new AiReadingActionOption(AiAction.CustomAction, action.Name) { Custom = action })];
        if (Actions.Count == _builtInActions.Count + custom.Count && Actions.Skip(_builtInActions.Count).SequenceEqual(custom))
        {
            return;
        }

        AiReadingActionOption selected = _selectedAction.Custom is { } chosen
            ? custom.FirstOrDefault(option => option.Custom!.Id == chosen.Id) ?? _builtInActions[0]
            : _selectedAction;
        _refreshingActions = true;
        try
        {
            if (Actions.Count == 0)
            {
                foreach (AiReadingActionOption option in _builtInActions)
                {
                    Actions.Add(option);
                }
            }

            while (Actions.Count > _builtInActions.Count)
            {
                Actions.RemoveAt(Actions.Count - 1);
            }

            foreach (AiReadingActionOption option in custom)
            {
                Actions.Add(option);
            }
        }
        finally
        {
            _refreshingActions = false;
        }

        SelectedAction = selected;

        // 清單控制項在項目被移除時可能清除了選取：通知它再選回目前的動作
        OnPropertyChanged(nameof(SelectedAction));
    }

    /// <summary>模型的選項；保留目前選的模型設定檔，它不存在時回到動作的預設。</summary>
    private void RefreshModels()
    {
        AiSettings settings = _services.Settings.Current;
        AiModelProfileId? selected = _selectedModel?.Value;
        string defaultName = settings.ModelFor(_selectedAction.Value, _selectedAction.Custom?.Model)?.DisplayName ?? string.Empty;
        _refreshingModels = true;
        try
        {
            Models.Clear();
            Models.Add(new AiOption<AiModelProfileId?>(null, AiReadingStrings.Format("Model.Default", defaultName)));
            foreach (AiModelProfile profile in settings.Models)
            {
                Models.Add(new AiOption<AiModelProfileId?>(profile.Id, profile.DisplayName));
            }

            SelectedModel = Models.FirstOrDefault(option => option.Value == selected) ?? Models[0];
        }
        finally
        {
            _refreshingModels = false;
        }
    }

    /// <summary>面板開著、目前的討論串沒有任何結果時，查詢快取中的摘要（不執行任何 AI）並以「先前的結果」顯示。</summary>
    private void ShowCachedSummaryIfIdle()
    {
        if (_thread is not { } thread || !IsAvailable || CurrentSession?.Result is not null)
        {
            return;
        }

        _cached.Cancel();
        _cached.Dispose();
        _cached = new CancellationTokenSource();
        CurrentCachedLookup = ShowCachedSummaryAsync(thread, _cached.Token);
    }

    private async Task ShowCachedSummaryAsync(ThreadId thread, CancellationToken cancellationToken)
    {
        try
        {
            AiCachedSummary? cached = await _services.Assistant.FindCachedSummaryAsync(thread, new AiReadingOptions(AiReadingText.InterfaceLanguage()), cancellationToken).ConfigureAwait(true);
            if (cached is null || cancellationToken.IsCancellationRequested || _thread != thread || CurrentSession?.Result is not null)
            {
                return;
            }

            ThreadContent? content = await _services.Threads.GetThreadAsync(thread, cancellationToken).ConfigureAwait(true);
            if (cancellationToken.IsCancellationRequested || _thread != thread || CurrentSession?.Result is not null)
            {
                return;
            }

            var invocation = new AiReadingInvocation(AiAction.Summarize, AiReadingScope.ForThread(thread), new AiReadingOptions(AiReadingText.InterfaceLanguage()), null, []);
            var result = new AiReadingResultViewModel(_services, this, invocation);
            result.ShowCached(cached, CitedSources(cached.Summary, content));
            SessionFor(thread).Result = result;
            Result = result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 來源又換了
        }
#pragma warning disable CA1031 // 快取的摘要只是輔助，讀取失敗時面板維持空的，不影響執行
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.ReportFailure?.Invoke(exception);
        }
    }

    /// <summary>快取中的摘要引用的郵件，依代號的順序，寄件者與時間取自討論串目前的內容。</summary>
    private List<AiSourceItemViewModel> CitedSources(AiSummaryResult summary, ThreadContent? content)
    {
        var sources = new List<AiSourceItemViewModel>();
        foreach (AiCitation citation in summary.Points.Concat(summary.Asks).SelectMany(item => item.Sources).OrderBy(citation => citation.Code.Length).ThenBy(citation => citation.Code, StringComparer.Ordinal))
        {
            string code = AiReadingCitations.Normalize(citation.Code) ?? citation.Code;
            if (sources.Any(source => source.Code == code) || content?.Messages.FirstOrDefault(message => message.Id == citation.Message) is not { } message)
            {
                continue;
            }

            sources.Add(new AiSourceItemViewModel(code, message.Id, AiReadingText.Sender(message.From), AiText.LocalTime(message.Date, _services.Time), _source.Reveal));
        }

        return sources;
    }

    private static string Shorten(string text, int length)
    {
        string single = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return single.Length <= length ? single : string.Concat(single.AsSpan(0, length), "…");
    }

    /// <summary>右鍵選單帶來的選取文字與它所屬的郵件。</summary>
    private sealed record SelectedText(string Text, MessageId Message);

    /// <summary>一個討論串在面板中的狀態：最近的結果、提問的上下文與選取的文字。</summary>
    private sealed class Session
    {
        public AiReadingResultViewModel? Result { get; set; }

        public List<AiThreadExchange> History { get; } = [];

        public SelectedText? Selection { get; set; }
    }
}
