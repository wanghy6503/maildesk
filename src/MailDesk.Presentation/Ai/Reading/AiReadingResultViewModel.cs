using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Ai.Custom;

namespace MailDesk.Presentation.Ai.Reading;

/// <summary>面板交給一次執行的操作：準備、選到郵件、重試、重新執行與結果的動作。</summary>
internal interface IAiReadingResultHost
{
    Task<AiReadingRequest> PrepareAsync(AiReadingInvocation invocation, CancellationToken cancellationToken);

    void Reveal(MessageId message);

    void Retry(AiReadingResultViewModel result);

    void Rerun(AiReadingResultViewModel result);

    void Snooze(ThreadId thread, DateOnly? due);

    Task ReplyAsync(MessageId message, string text);

    void Finished(AiReadingResultViewModel result);
}

/// <summary>
/// 一次閱讀動作的進度與結果，綁定建立時的討論串（<see cref="Thread"/>）。面板只在目前的來源是這個討論串時顯示它；
/// 切換到其他郵件時它繼續接收任務的進度（任務繼續執行並寫入快取），回到原郵件時面板再顯示它。
/// </summary>
/// <remarks>
/// <para>
/// 狀態依任務的快照：排隊中、執行中、完成、未完整（列出缺口）、失敗（列出原因）、已取消；建構輸入的期間是「正在準備」。
/// 文字的動作（翻譯、提問）在執行中顯示串流的文字；結構化的動作（摘要、待辦、建議回覆）顯示已收到的字元數，完成後才解析成項目。
/// 未完整的結果照樣解析並顯示，原因列在 <see cref="Reasons"/>。
/// </para>
/// <para>頁尾：模型、時間、token 與費用（未知時是「費用未知」，不是零）；命中快取的結果標示「先前的結果」與當時的時間與模型。</para>
/// <para>任務的通知在背景執行緒上，一律轉到介面執行緒，再以任務最新的快照更新。屬性只在介面執行緒上讀取。</para>
/// </remarks>
public sealed partial class AiReadingResultViewModel : ObservableObject, IDisposable
{
    private readonly AiReadingServices _services;
    private readonly IAiReadingResultHost _host;
    private readonly Dictionary<string, AiSourceItemViewModel> _sourcesByCode = new(StringComparer.Ordinal);
    private CancellationTokenSource? _preparing;
    private IAiReadingRun? _run;
    private bool _cancelRequested;
    private bool _finished;
    private bool _disposed;
    private AiReadingStatus _status = AiReadingStatus.Preparing;
    private IReadOnlyList<string> _reasons = [];
    private string? _streamingText;
    private string? _progressText;
    private IReadOnlyList<AiSourceItemViewModel> _sources = [];
    private IReadOnlyList<AiSourcedItemViewModel> _points = [];
    private IReadOnlyList<AiSourcedItemViewModel> _asks = [];
    private string? _needsActionText;
    private string? _needsActionReason;
    private IReadOnlyList<AiTranslationViewModel> _translations = [];
    private IReadOnlyList<AiTodoItemViewModel> _todos = [];
    private IReadOnlyList<AiReplySuggestionViewModel> _replies = [];
    private string? _answerText;
    private string? _invalidCitationsText;
    private string? _emptyText;
    private string? _footerText;
    private string? _previousText;
    private bool _hasNewerMessages;
    private string? _copyStatus;

    internal AiReadingResultViewModel(AiReadingServices services, IAiReadingResultHost host, AiReadingInvocation invocation)
    {
        _services = services;
        _host = host;
        Invocation = invocation;
        CancelCommand = new RelayCommand(Cancel, () => IsBusy);
        RetryCommand = new RelayCommand(() => _host.Retry(this), () => _finished);
        RerunCommand = new RelayCommand(() => _host.Rerun(this), () => _finished);
        CopyCommand = new RelayCommand(Copy, () => HasContent);
        CitationCommand = new RelayCommand<object?>(parameter =>
        {
            if (parameter is MessageId message)
            {
                _host.Reveal(message);
            }
        });
        QuestionText = invocation.Question is { Length: > 0 } question ? AiReadingStrings.Format("Answer.Question", question) : null;
    }

    public AiReadingInvocation Invocation { get; }

    /// <summary>建立時的討論串；結果只屬於它。</summary>
    public ThreadId Thread => Invocation.Scope.Thread;

    public AiAction Action => Invocation.Action;

    /// <summary>動作（自訂動作是它的名稱）與範圍，例如「摘要 · 整串」。</summary>
    public string Title => (Invocation.Custom?.Name ?? AiReadingText.Action(Action)) + AiReadingStrings.Get("Footer.Separator") + AiReadingText.Scope(Invocation.Scope.Kind);

    public bool IsSummary => Action == AiAction.Summarize;

    public bool IsTranslation => Action == AiAction.Translate;

    public bool IsTodos => Action == AiAction.ExtractTodos;

    /// <summary>建議回覆，或輸出類型是建議回覆的自訂動作。</summary>
    public bool IsReplies => Action == AiAction.SuggestReplies || Invocation.Custom?.Output == AiCustomActionOutput.ReplySuggestions;

    /// <summary>提問的回答，或輸出類型是文字的自訂動作（同樣以受限的 Markdown 與來源引用呈現）。</summary>
    public bool IsAnswer => Action == AiAction.AskThread || Invocation.Custom?.Output == AiCustomActionOutput.Text;

    /// <summary>建構完成的請求（預覽與執行使用的同一個物件）；還在準備或準備失敗時為 <see langword="null"/>。</summary>
    public AiReadingRequest? Request { get; private set; }

    /// <summary>最後套用的任務快照；還沒有任務時為 <see langword="null"/>。</summary>
    public AiTaskSnapshot? Snapshot { get; private set; }

    public AiReadingStatus Status
    {
        get => _status;
        private set
        {
            if (SetProperty(ref _status, value))
            {
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(IsBusy));
                OnPropertyChanged(nameof(IsFinished));
                CancelCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string StatusText => AiReadingText.Status(Status);

    /// <summary>正在準備、排隊或執行中：可以取消。</summary>
    public bool IsBusy => Status is AiReadingStatus.Preparing or AiReadingStatus.Queued or AiReadingStatus.Running;

    public bool IsFinished => !IsBusy;

    /// <summary>未完整的缺口、失敗或取消的原因。</summary>
    public IReadOnlyList<string> Reasons
    {
        get => _reasons;
        private set
        {
            if (SetProperty(ref _reasons, value))
            {
                OnPropertyChanged(nameof(HasReasons));
            }
        }
    }

    public bool HasReasons => _reasons.Count > 0;

    /// <summary>文字的動作在執行中（與取消之後）已收到的文字；其他時候為 <see langword="null"/>。</summary>
    public string? StreamingText
    {
        get => _streamingText;
        private set => SetProperty(ref _streamingText, value);
    }

    /// <summary>結構化的動作在執行中已收到的字元數；其他時候為 <see langword="null"/>。</summary>
    public string? ProgressText
    {
        get => _progressText;
        private set => SetProperty(ref _progressText, value);
    }

    /// <summary>送出的郵件：代號、寄件者與時間。</summary>
    public IReadOnlyList<AiSourceItemViewModel> Sources
    {
        get => _sources;
        private set
        {
            if (SetProperty(ref _sources, value))
            {
                OnPropertyChanged(nameof(HasSources));
            }
        }
    }

    public bool HasSources => _sources.Count > 0;

    public IReadOnlyList<AiSourcedItemViewModel> Points
    {
        get => _points;
        private set => SetProperty(ref _points, value);
    }

    public IReadOnlyList<AiSourcedItemViewModel> Asks
    {
        get => _asks;
        private set
        {
            if (SetProperty(ref _asks, value))
            {
                OnPropertyChanged(nameof(HasAsks));
            }
        }
    }

    public bool HasAsks => _asks.Count > 0;

    /// <summary>是否需要處理（摘要）。</summary>
    public string? NeedsActionText
    {
        get => _needsActionText;
        private set => SetProperty(ref _needsActionText, value);
    }

    public string? NeedsActionReason
    {
        get => _needsActionReason;
        private set => SetProperty(ref _needsActionReason, value);
    }

    public IReadOnlyList<AiTranslationViewModel> Translations
    {
        get => _translations;
        private set => SetProperty(ref _translations, value);
    }

    public IReadOnlyList<AiTodoItemViewModel> Todos
    {
        get => _todos;
        private set => SetProperty(ref _todos, value);
    }

    public IReadOnlyList<AiReplySuggestionViewModel> Replies
    {
        get => _replies;
        private set => SetProperty(ref _replies, value);
    }

    /// <summary>提問的問題，例如「問題：…」；其他動作為 <see langword="null"/>。</summary>
    public string? QuestionText { get; }

    /// <summary>回答（受限的 Markdown，以 <see cref="AiReadingCitations.Pattern"/> 辨識來源引用）。</summary>
    public string? AnswerText
    {
        get => _answerText;
        private set => SetProperty(ref _answerText, value);
    }

    /// <summary>回答中無效的引用；沒有時為 <see langword="null"/>。</summary>
    public string? InvalidCitationsText
    {
        get => _invalidCitationsText;
        private set => SetProperty(ref _invalidCitationsText, value);
    }

    /// <summary>結束了但沒有任何項目時的說明（例如「沒有擷取到待辦」）；其他時候為 <see langword="null"/>。</summary>
    public string? EmptyText
    {
        get => _emptyText;
        private set => SetProperty(ref _emptyText, value);
    }

    /// <summary>有可以複製的結果。</summary>
    public bool HasContent => CopyText().Length > 0;

    /// <summary>頁尾：模型、時間、token 與費用；還沒有結束時為 <see langword="null"/>。</summary>
    public string? FooterText
    {
        get => _footerText;
        private set => SetProperty(ref _footerText, value);
    }

    /// <summary>命中快取時「先前的結果（時間，模型）」；其他時候為 <see langword="null"/>。</summary>
    public string? PreviousText
    {
        get => _previousText;
        private set
        {
            if (SetProperty(ref _previousText, value))
            {
                OnPropertyChanged(nameof(IsPrevious));
            }
        }
    }

    public bool IsPrevious => _previousText is not null;

    /// <summary>建構之後討論串有新郵件，結果不包含它（只有整串的範圍）；提供重新執行。</summary>
    public bool HasNewerMessages
    {
        get => _hasNewerMessages;
        private set => SetProperty(ref _hasNewerMessages, value);
    }

    public string NewerMessagesText { get; } = AiReadingStrings.Get("Newer.Text");

    public string RerunText { get; } = AiReadingStrings.Get("Newer.Rerun");

    /// <summary>複製的結果（「已複製」或剪貼簿無法使用）；還沒有複製時為 <see langword="null"/>。</summary>
    public string? CopyStatus
    {
        get => _copyStatus;
        private set => SetProperty(ref _copyStatus, value);
    }

    public IRelayCommand CancelCommand { get; }

    /// <summary>以同樣的動作、範圍與選項重新執行，不讀快取（完成的結果取代快取中的）。</summary>
    public IRelayCommand RetryCommand { get; }

    /// <summary>之後有新郵件時重新執行（新的內容有新的快取鍵）。</summary>
    public IRelayCommand RerunCommand { get; }

    public IRelayCommand CopyCommand { get; }

    /// <summary>按下回答中的來源引用：參數是郵件（<see cref="AiCitationInfo.Message"/>）。</summary>
    public IRelayCommand<object?> CitationCommand { get; }

    /// <summary>把回答中的引用解析成標籤：這次輸入中的代號是有效的引用，其他是無效的。</summary>
    public AiCitationInfo? ResolveCitation(string token)
    {
        if (AiReadingCitations.Normalize(token) is not { } code)
        {
            return null;
        }

        return _sourcesByCode.TryGetValue(code, out AiSourceItemViewModel? source)
            ? new AiCitationInfo(code, IsValid: true, source.Message, source.Description)
            : new AiCitationInfo(code, IsValid: false, null, null);
    }

    /// <summary>準備（或使用已準備好的請求）並開始執行；只呼叫一次。</summary>
    internal async Task StartAsync(AiReadingRequest? prepared)
    {
        _preparing = new CancellationTokenSource();
        AiReadingRequest request;
        IAiReadingRun run;
        try
        {
            request = prepared ?? await _host.PrepareAsync(Invocation, _preparing.Token).ConfigureAwait(true);
            _preparing.Dispose();
            _preparing = null;
            Request = request;
            ShowSources(request);
            if (_cancelRequested || _disposed)
            {
                throw new OperationCanceledException();
            }

            run = await _services.Assistant.StartAsync(request, CancellationToken.None).ConfigureAwait(true);
        }
#pragma warning disable CA1031 // 準備與開始的任何失敗都以原因顯示在面板上，不得讓應用程式結束
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _preparing?.Dispose();
            _preparing = null;
            Fail(exception);
            return;
        }

        if (_disposed)
        {
            // 面板已經不保留這個結果：任務照常完成並寫入快取，不再接收它的進度
            run.Dispose();
            return;
        }

        _run = run;
        run.NewerMessagesArrived += OnNewerMessages;
        run.Task.Changed += OnTaskChanged;
        if (_cancelRequested)
        {
            run.Task.Cancel();
        }

        Apply(run.Task.Current);
        if (run.HasNewerMessages)
        {
            HasNewerMessages = true;
        }
    }

    /// <summary>以快取中的摘要建立已完成的結果（不執行任何 AI），標示先前的結果。</summary>
    internal void ShowCached(AiCachedSummary cached, IReadOnlyList<AiSourceItemViewModel> sources)
    {
        foreach (AiSourceItemViewModel source in sources)
        {
            _sourcesByCode[source.Code] = source;
        }

        Sources = sources;
        ShowSummary(cached.Summary);
        PreviousText = AiReadingStrings.Format("Footer.Previous", AiText.LocalTime(cached.Result.CreatedAt, _services.Time), cached.Result.ModelDisplayName);
        FooterText = Footer(cached.Result.ModelDisplayName, cached.Result.ResponseModel, cached.Result.CreatedAt, cached.Result.Usage);
        Finish(AiReadingStatus.Completed);
    }

    /// <summary>
    /// 不再追蹤（面板不再保留這個結果）：已開始的任務照常執行並寫入快取，只停止接收它的進度與監看新郵件；
    /// 還在建構輸入時停止建構（還沒有送出任何內容）。
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _preparing?.Cancel();
        if (_run is { } run)
        {
            run.Task.Changed -= OnTaskChanged;
            run.NewerMessagesArrived -= OnNewerMessages;
            run.Dispose();
        }
    }

    private void Cancel()
    {
        _cancelRequested = true;
        _preparing?.Cancel();
        _run?.Task.Cancel();
    }

    /// <summary>準備或開始失敗：設定為失敗（或取消）；不是預期的例外時另外記錄。</summary>
    private void Fail(Exception exception)
    {
        switch (exception)
        {
            case OperationCanceledException:
                Reasons = [AiReadingText.Cancel(AiCancelReason.User)];
                Finish(AiReadingStatus.Cancelled);
                return;
            case AiGatewayException gateway:
                Reasons = [AiText.Failure(gateway.Failure, _services.Time)];
                break;
            case AiReadingException reading:
                Reasons = [AiReadingText.Problem(reading.Problem)];
                break;
            default:
                _services.ReportFailure?.Invoke(exception);
                Reasons = [AiReadingStrings.Get("Problem.Unexpected")];
                break;
        }

        Finish(AiReadingStatus.Failed);
    }

    private void OnTaskChanged(object? sender, AiTaskSnapshot e) => _services.Ui.Post(_ => Refresh(), null);

    private void OnNewerMessages(object? sender, EventArgs e) => _services.Ui.Post(_ => HasNewerMessages = true, null);

    /// <summary>通知可能晚到、也可能不依序：一律以任務最新的快照更新。</summary>
    private void Refresh()
    {
        if (_run is { } run && !_finished)
        {
            Apply(run.Task.Current);
        }
    }

    private void Apply(AiTaskSnapshot snapshot)
    {
        Snapshot = snapshot;
        bool text = IsTranslation || IsAnswer;
        switch (snapshot.State)
        {
            case AiTaskState.Queued or AiTaskState.Running:
                Status = snapshot.State == AiTaskState.Queued ? AiReadingStatus.Queued : AiReadingStatus.Running;
                StreamingText = text && snapshot.Text.Length > 0 ? snapshot.Text : null;
                ProgressText = !text && snapshot.Text.Length > 0 ? AiReadingStrings.Format("Status.Received", snapshot.Text.Length) : null;
                return;
            case AiTaskState.Completed or AiTaskState.Incomplete:
                StreamingText = null;
                ProgressText = null;
                ShowResult(snapshot);
                Reasons = [.. snapshot.Gaps.Select(gap => AiReadingText.Gap(gap, _services.Time))];
                break;
            case AiTaskState.Failed:
                StreamingText = null;
                ProgressText = null;
                Reasons = [.. snapshot.Failures.Select(failure => AiText.Failure(failure, _services.Time))];
                break;
            default:
                ProgressText = null;
                StreamingText = text && snapshot.Text.Length > 0 ? snapshot.Text : null;
                Reasons = [AiReadingText.Cancel(snapshot.CancelReason)];
                break;
        }

        if (snapshot.Cached is { } cached)
        {
            PreviousText = AiReadingStrings.Format("Footer.Previous", AiText.LocalTime(cached.CreatedAt, _services.Time), cached.ModelDisplayName);
            FooterText = Footer(cached.ModelDisplayName, cached.ResponseModel, cached.CreatedAt, cached.Usage);
        }
        else
        {
            FooterText = Footer(snapshot.Model?.DisplayName, snapshot.Model?.ResponseModel, snapshot.FinishedAt ?? _services.Time.GetUtcNow(), snapshot.Usage);
        }

        Finish(snapshot.State switch
        {
            AiTaskState.Completed => AiReadingStatus.Completed,
            AiTaskState.Incomplete => AiReadingStatus.Incomplete,
            AiTaskState.Failed => AiReadingStatus.Failed,
            _ => AiReadingStatus.Cancelled,
        });
    }

    private void Finish(AiReadingStatus status)
    {
        Status = status;
        if (_finished)
        {
            return;
        }

        _finished = true;
        if (_run is { } run)
        {
            run.Task.Changed -= OnTaskChanged;
        }

        RetryCommand.NotifyCanExecuteChanged();
        RerunCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(HasContent));
        CopyCommand.NotifyCanExecuteChanged();
        _host.Finished(this);
    }

    private void ShowSources(AiReadingRequest request)
    {
        var sources = new List<AiSourceItemViewModel>(request.Sources.Count);
        foreach (AiReadingSource source in request.Sources)
        {
            // 分段送出的郵件有多個代號（m1#1、m1#2），來源清單只列一次
            string code = AiReadingCitations.Normalize(source.Code) ?? source.Code;
            if (_sourcesByCode.ContainsKey(code))
            {
                continue;
            }

            var item = new AiSourceItemViewModel(code, source.Message, AiReadingText.Sender(source.From), AiText.LocalTime(source.Date, _services.Time), _host.Reveal);
            _sourcesByCode[code] = item;
            sources.Add(item);
        }

        Sources = sources;
    }

    private void ShowResult(AiTaskSnapshot snapshot)
    {
        AiReadingRequest request = Request!;
        IAiReadingAssistant assistant = _services.Assistant;
        switch (Action)
        {
            case AiAction.Summarize:
                ShowSummary(assistant.ParseSummary(request, snapshot));
                break;
            case AiAction.Translate:
                AiTranslationResult? translation = assistant.ParseTranslation(request, snapshot);
                Translations = translation is null ? [] : [.. translation.Messages.Select(Translation)];
                EmptyText = Translations.Count == 0 ? AiReadingStrings.Get("Translation.Empty") : null;
                break;
            case AiAction.ExtractTodos:
                AiTodoResult? todos = assistant.ParseTodos(request, snapshot);
                bool canSnooze = _services.Handoff?.CanSnooze == true;
                Todos = todos is null ? [] : [.. todos.Items.Select(item => new AiTodoItemViewModel(item, Tags(item.Sources), canSnooze, due => _host.Snooze(Thread, due)))];
                EmptyText = Todos.Count == 0 ? AiReadingStrings.Get("Todo.Empty") : null;
                break;
            case AiAction.SuggestReplies:
                ShowReplies(request, assistant.ParseReplySuggestions(request, snapshot));
                break;
            case AiAction.CustomAction when _services.CustomActions is { } custom:
                // 自訂動作的結果只是文字或建議回覆，呈現與內建的動作相同；不會產生任何提案或其他動作
                if (IsReplies)
                {
                    ShowReplies(request, custom.ParseReplies(snapshot));
                }
                else
                {
                    ShowAnswer(custom.ParseText(request, snapshot), AiCustomActionStrings.Get("Result.Empty"));
                }

                break;
            default:
                ShowAnswer(assistant.ParseAnswer(request, snapshot), AiReadingStrings.Get("Answer.Empty"));
                break;
        }
    }

    private void ShowReplies(AiReadingRequest request, AiReplySuggestionsResult? replies)
    {
        bool canReply = _services.Handoff?.CanReply == true;
        MessageId target = Invocation.Scope.Message ?? request.Sources[^1].Message;
        Replies = replies is null ? [] : [.. replies.Replies.Select(reply => new AiReplySuggestionViewModel(reply, canReply, body => _host.ReplyAsync(target, body), CopyToClipboard))];
        EmptyText = Replies.Count == 0 ? AiReadingStrings.Get("Reply.Empty") : null;
    }

    private void ShowAnswer(AiThreadAnswer? answer, string emptyText)
    {
        AnswerText = answer?.Text;
        InvalidCitationsText = answer is { InvalidCitations.Count: > 0 } invalid
            ? AiReadingStrings.Format("Answer.InvalidCitations", string.Join(AiStrings.Get("ListSeparator"), invalid.InvalidCitations))
            : null;
        EmptyText = answer is null ? emptyText : null;
    }

    private void ShowSummary(AiSummaryResult? summary)
    {
        if (summary is null)
        {
            EmptyText = AiReadingStrings.Get("Summary.Empty");
            return;
        }

        Points = [.. summary.Points.Select(Sourced)];
        Asks = [.. summary.Asks.Select(Sourced)];
        NeedsActionText = AiReadingText.NeedsAction(summary.NeedsAction);
        NeedsActionReason = summary.Reason is { Length: > 0 } reason ? AiReadingStrings.Format("Summary.Reason", reason) : null;
        EmptyText = Points.Count == 0 && Asks.Count == 0 ? AiReadingStrings.Get("Summary.Empty") : null;
    }

    private AiSourcedItemViewModel Sourced(AiSourcedText item) => new(item.Text, Tags(item.Sources), AiReadingText.Marks(item.Marks));

    private List<AiSourceTagViewModel> Tags(IReadOnlyList<AiCitation> citations) =>
    [
        .. citations
            .Select(citation => _sourcesByCode.GetValueOrDefault(AiReadingCitations.Normalize(citation.Code) ?? citation.Code))
            .OfType<AiSourceItemViewModel>()
            .Select(source => new AiSourceTagViewModel(source.Code, source.Description, source.RevealCommand)),
    ];

    private AiTranslationViewModel Translation(AiTranslatedMessage message)
    {
        string code = AiReadingCitations.Normalize(message.Code) ?? message.Code;
        string header = _sourcesByCode.TryGetValue(code, out AiSourceItemViewModel? source) ? code + AiReadingStrings.Get("Footer.Separator") + source.Description : code;
        if (message.Aligned)
        {
            return new AiTranslationViewModel(code, header, [.. message.SourceParagraphs.Zip(message.TranslatedParagraphs, (original, translated) => new AiTranslationPairViewModel(original, translated))], null);
        }

        return new AiTranslationViewModel(
            code,
            header,
            [new AiTranslationPairViewModel(string.Join("\n\n", message.SourceParagraphs), string.Join("\n\n", message.TranslatedParagraphs))],
            AiReadingStrings.Get("Translation.NotAligned"));
    }

    private string Footer(string? model, string? responseModel, DateTimeOffset time, AiUsageTotals usage)
    {
        string separator = AiReadingStrings.Get("Footer.Separator");
        var parts = new List<string>();
        if (model is { Length: > 0 })
        {
            parts.Add(responseModel is { Length: > 0 } && !string.Equals(responseModel, model, StringComparison.Ordinal) ? $"{model} ({responseModel})" : model);
        }

        parts.Add(AiText.LocalTime(time, _services.Time));
        parts.Add(AiReadingText.Tokens(usage));
        parts.Add(AiReadingText.Cost(usage));
        return string.Join(separator, parts);
    }

    private void Copy()
    {
        string text = CopyText();
        if (text.Length > 0)
        {
            CopyToClipboard(text);
        }
    }

    private void CopyToClipboard(string text) =>
        CopyStatus = AiReadingStrings.Get(_services.Clipboard.TrySetText(text) ? "Result.Copied" : "Result.CopyFailed");

    /// <summary>可以複製的純文字：項目以「- 」開頭，翻譯是譯文，回答是回答的文字。</summary>
    private string CopyText()
    {
        var text = new StringBuilder();
        switch (Action)
        {
            case AiAction.Summarize:
                AppendItems(text, Points);
                if (Asks.Count > 0)
                {
                    text.Append(AiReadingStrings.Get("Summary.Asks")).Append('\n');
                    AppendItems(text, Asks);
                }

                if (NeedsActionText is { } needsAction && (Points.Count > 0 || Asks.Count > 0))
                {
                    text.Append(needsAction).Append('\n');
                }

                break;
            case AiAction.Translate:
                text.AppendJoin("\n\n", Translations.SelectMany(translation => translation.Pairs).Select(pair => pair.Translated));
                break;
            case AiAction.ExtractTodos:
                foreach (AiTodoItemViewModel todo in Todos)
                {
                    text.Append("- ").Append(todo.Task);
                    if (todo.OwnerText is { } owner)
                    {
                        text.Append(AiReadingStrings.Get("Footer.Separator")).Append(owner);
                    }

                    text.Append(AiReadingStrings.Get("Footer.Separator")).Append(todo.DueText).Append('\n');
                }

                break;
            case AiAction.SuggestReplies:
            case AiAction.CustomAction when IsReplies:
                text.AppendJoin("\n\n", Replies.Select(reply => reply.Body));
                break;
            default:
                text.Append(AnswerText);
                break;
        }

        return text.ToString().Trim();
    }

    private static void AppendItems(StringBuilder text, IReadOnlyList<AiSourcedItemViewModel> items)
    {
        foreach (AiSourcedItemViewModel item in items)
        {
            text.Append("- ").Append(item.Text);
            if (item.Sources.Count > 0)
            {
                text.Append(" [").AppendJoin(", ", item.Sources.Select(source => source.Code)).Append(']');
            }

            text.Append('\n');
        }
    }
}
