using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Access;
using MailDesk.Core.Ai.Agent;
using MailDesk.Core.Ai.Proposals;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Ai.Access;
using MailDesk.Presentation.Ai.Proposals;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Ai.Ask;

/// <summary>「詢問信箱」需要的服務。</summary>
/// <param name="Agent">代理迴圈；每個對話一個 <see cref="IAskMailboxConversation"/>。</param>
/// <param name="Settings">AI 的設定（可用性的判斷、頁尾的模型）。</param>
/// <param name="Access">授權的讀取與編輯（<see cref="MailboxGrantEditorServices.Access"/> 也用於可用性的判斷）。</param>
/// <param name="Proposals">提案的保存：讀取這次對話建立的提案、觀察它們的狀態，以及找出引用的郵件所在的討論串。</param>
/// <param name="Cards">提案卡片的服務（唯一能採用提案的執行者在其中）。</param>
/// <param name="Memory">「在本次對話內記住」；對話結束時忘記它記住的範圍。</param>
/// <param name="Identities">寄件身分（草稿類提案的身分選項）。</param>
/// <param name="Workspace">工作脈絡：助手取代清單與閱讀區的顯示。</param>
/// <param name="Ui">介面執行緒的同步內容；進行中的通知與提案的改變轉到這裡。</param>
public sealed record AskMailboxServices(
    IAskMailboxAgent Agent,
    IAiSettingsService Settings,
    MailboxGrantEditorServices Access,
    IAiProposalStore Proposals,
    AiProposalCardServices Cards,
    AiProposalMemory Memory,
    IIdentityDirectory Identities,
    WorkspaceContext Workspace,
    SynchronizationContext Ui)
{
    /// <summary>每個問題的上限（說明未完整的原因）；應與代理迴圈使用的相同。</summary>
    public AskMailboxLimits Limits { get; init; } = AskMailboxLimits.Default;

    /// <summary>開啟引用的討論串：回到郵件的工作區並選到它。沒有時引用不能開啟。</summary>
    public Func<ThreadId, Task>? OpenThread { get; init; }

    /// <summary>
    /// 顯示授權的編輯（例如對話框），使用者保存時傳回 <see langword="true"/>。傳入的編輯器已讀取完成；保存由介面呼叫
    /// <see cref="MailboxGrantEditorViewModel.Save"/>。沒有時「設定存取範圍」不可用。
    /// </summary>
    public Func<MailboxGrantEditorViewModel, Task<bool>>? ShowAccessEditor { get; init; }

    /// <summary>開啟 AI 的設定；沒有時不顯示「設定 AI」。</summary>
    public Action? OpenAiSettings { get; init; }

    /// <summary>非預期的例外（記錄用）。</summary>
    public Action<Exception>? ReportFailure { get; init; }
}

/// <summary>
/// 「詢問信箱」助手（導覽軌的「助手」、命令 <c>ai.ask.open</c>）：取代清單與閱讀區的工作區模式。一個對話、提問與取消、
/// 新的對話、串流中的回答與狀態、每個回答的工具呼叫軌跡、引用的開啟、提案卡片的就地確認、頁尾的模型與用量，
/// 以及「檢視將送出的內容」。對話只在記憶體中，應用程式結束時清除。
/// </summary>
/// <remarks>
/// 可用性依序是：AI 已設定、「詢問信箱」的模型宣告工具呼叫、授權開放了至少一個帳號（<see cref="AskMailboxReadiness"/>）；
/// 不可用時說明原因並提供設定的入口。授權在每個問題開始時由代理迴圈讀取，改變之後下一個問題生效。只能在介面執行緒上使用。
/// </remarks>
public sealed class AskMailboxViewModel : ObservableObject, IDisposable
{
    private readonly AskMailboxServices _services;
    private readonly StringTable _text = AskMailboxStrings.Table;
    private readonly Dictionary<AiProposalId, AiProposalCardViewModel> _cards = [];
    private readonly List<Task> _cardLoads = [];
    private IAskMailboxConversation _conversation;
    private CancellationTokenSource? _running;
    private string _question = string.Empty;
    private AskMailboxReadinessState _readiness = AskMailboxReadinessState.NotConfigured;
    private AiUsageTotals _usage = AiUsageTotals.Zero;
    private string? _answeredModel;
    private bool _isPreviewOpen;
    private string _previewText = string.Empty;
    private string? _message;
    private bool _activated;
    private bool _disposed;

    public AskMailboxViewModel(AskMailboxServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
        _conversation = services.Agent.StartConversation();
        AskCommand = new AsyncRelayCommand(AskAsync, CanAsk);
        CancelCommand = new RelayCommand(Cancel, () => IsBusy);
        NewConversationCommand = new RelayCommand(NewConversation);
        EditAccessCommand = new AsyncRelayCommand(EditAccessAsync, () => _services.ShowAccessEditor is not null);
        SetUpAiCommand = new RelayCommand(() => _services.OpenAiSettings?.Invoke(), () => _services.OpenAiSettings is not null);
        TogglePreviewCommand = new RelayCommand(TogglePreview);
        RefreshReadiness();
    }

    public string Title => _text["Title"];

    public string RailName => _text["RailName"];

    public string Intro => _text["Intro"];

    public string QuestionName => _text["Question.Name"];

    public string QuestionPlaceholder => _text["Question.Placeholder"];

    public string AskLabel => _text["Ask"];

    public string CancelLabel => _text["Cancel"];

    public string NewConversationLabel => _text["NewConversation"];

    public string EditAccessLabel => _text["EditAccess"];

    public string SetUpAccessLabel => _text["SetUpAccess"];

    public string SetUpAiLabel => _text["SetUpAi"];

    public string ConversationName => _text["Conversation.Name"];

    public string PreviewOpenLabel => _text["Preview.Open"];

    public string PreviewCloseLabel => _text["Preview.Close"];

    public string PreviewTitle => _text["Preview.Title"];

    public string PreviewNote => _text["Preview.Note"];

    public string PreviewName => _text["Preview.Name"];

    /// <summary>助手正顯示在工作區中。</summary>
    public bool IsCurrent => _services.Workspace.IsAssistantShown;

    /// <summary>這次對話的提案來源（工作階段的識別）。</summary>
    public AiProposalOrigin Origin => _conversation.Origin;

    /// <summary>對話中的問題與回答，由舊到新。</summary>
    public ObservableCollection<AskMailboxTurnViewModel> Turns { get; } = [];

    /// <summary>還沒有任何問題時的說明；有問題時為 <see langword="null"/>。</summary>
    public string? EmptyText => Turns.Count == 0 ? _text["Conversation.Empty"] : null;

    /// <summary>輸入中的問題。</summary>
    public string Question
    {
        get => _question;
        set
        {
            if (SetProperty(ref _question, value ?? string.Empty))
            {
                AskCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>有問題正在進行。</summary>
    public bool IsBusy => _running is not null;

    /// <summary>可用性。</summary>
    public AskMailboxReadinessState Readiness
    {
        get => _readiness;
        private set
        {
            if (SetProperty(ref _readiness, value))
            {
                OnPropertyChanged(nameof(IsReady));
                OnPropertyChanged(nameof(ReadinessText));
                OnPropertyChanged(nameof(ShowsSetUpAccess));
                OnPropertyChanged(nameof(ShowsSetUpAi));
                AskCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool IsReady => _readiness == AskMailboxReadinessState.Ready;

    /// <summary>不能提問的原因；可以提問時為 <see langword="null"/>。</summary>
    public string? ReadinessText => _readiness switch
    {
        AskMailboxReadinessState.NotConfigured => _text["Readiness.NotConfigured"],
        AskMailboxReadinessState.NoToolUse => _text["Readiness.NoToolUse"],
        AskMailboxReadinessState.NoAccess => _text["Readiness.NoAccess"],
        _ => null,
    };

    /// <summary>沒有授權任何帳號時，在說明旁顯示「設定存取範圍」。</summary>
    public bool ShowsSetUpAccess => _readiness == AskMailboxReadinessState.NoAccess && _services.ShowAccessEditor is not null;

    /// <summary>AI 尚未設定或模型不支援工具呼叫時，在說明旁顯示「設定 AI」（有入口時）。</summary>
    public bool ShowsSetUpAi => _readiness is AskMailboxReadinessState.NotConfigured or AskMailboxReadinessState.NoToolUse && _services.OpenAiSettings is not null;

    /// <summary>開啟引用或其他動作的說明；沒有時為 <see langword="null"/>。</summary>
    public string? Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    /// <summary>頁尾：模型（最近一次回答的模型，還沒有回答時是設定中「詢問信箱」的模型）。</summary>
    public string FooterModel
    {
        get
        {
            string? name = _answeredModel ?? _services.Settings.Current.ModelFor(AiAction.AskMailbox)?.DisplayName;
            return name is null ? _text["Footer.NoModel"] : AskMailboxStrings.Format("Footer.Model", name);
        }
    }

    /// <summary>頁尾：這次對話的 token（任何一次呼叫的用量未知時是「token 未知」）。</summary>
    public string FooterTokens => _usage.InputTokens is { } input && _usage.OutputTokens is { } output
        ? AskMailboxStrings.Format("Footer.Tokens", input.ToString("N0", CultureInfo.CurrentCulture), output.ToString("N0", CultureInfo.CurrentCulture))
        : _text["Footer.TokensUnknown"];

    /// <summary>頁尾：這次對話的費用，或「費用未知」（單價或用量未知時，不是零）。</summary>
    public string FooterCost => _usage.CostUsd is { } cost
        ? AskMailboxStrings.Format("Footer.Cost", cost.ToString("0.####", CultureInfo.CurrentCulture))
        : _text["Footer.CostUnknown"];

    /// <summary>「檢視將送出的內容」開啟中。</summary>
    public bool IsPreviewOpen
    {
        get => _isPreviewOpen;
        private set => SetProperty(ref _isPreviewOpen, value);
    }

    /// <summary>將送出的內容（以輸入中的問題建構，與實際送出的第一輪相同）。</summary>
    public string PreviewText
    {
        get => _previewText;
        private set => SetProperty(ref _previewText, value);
    }

    public IAsyncRelayCommand AskCommand { get; }

    public IRelayCommand CancelCommand { get; }

    public IRelayCommand NewConversationCommand { get; }

    public IAsyncRelayCommand EditAccessCommand { get; }

    public IRelayCommand SetUpAiCommand { get; }

    public IRelayCommand TogglePreviewCommand { get; }

    /// <summary>最近一次提問（含提案卡片的讀取）；供呼叫端與測試等待，這個工作本身不會失敗。</summary>
    public Task CurrentAsk { get; private set; } = Task.CompletedTask;

    /// <summary>開始追蹤設定、提案與工作區的改變。只呼叫一次。</summary>
    public void Activate()
    {
        if (_activated)
        {
            return;
        }

        _activated = true;
        _services.Settings.Changed += OnSettingsChanged;
        _services.Proposals.Changed += OnProposalsChanged;
        _services.Workspace.PropertyChanged += OnWorkspaceChanged;
        RefreshReadiness();
    }

    /// <summary>以助手取代清單與閱讀區，並重新判斷可用性（授權可能在其他地方改變了）。</summary>
    public void Open()
    {
        _services.Workspace.ShowAssistant();
        RefreshReadiness();
    }

    /// <summary>重新判斷可用性：AI 的設定與授權。</summary>
    public void RefreshReadiness()
    {
        Readiness = AskMailboxReadiness.Evaluate(_services.Settings.Current, _services.Access.Access.GetGrant(AiClientKind.Assistant));
        OnPropertyChanged(nameof(FooterModel));
    }

    /// <summary>提出輸入中的問題。不能提問（不可用、正在回答、問題是空白）時不做任何事。</summary>
    public Task AskAsync()
    {
        RefreshReadiness();
        if (!CanAsk())
        {
            return Task.CompletedTask;
        }

        return CurrentAsk = RunAsync(_question.Trim());
    }

    /// <summary>取消進行中的問題；已收到的文字保留，狀態是已取消。</summary>
    public void Cancel() => _running?.Cancel();

    /// <summary>開始新的對話：取消進行中的問題、忘記這次對話記住的「不再詢問」、清空對話與用量。</summary>
    public void NewConversation()
    {
        EndConversation();
        _conversation = _services.Agent.StartConversation();
        Turns.Clear();
        _cards.Clear();
        _usage = AiUsageTotals.Zero;
        _answeredModel = null;
        Message = null;
        IsPreviewOpen = false;
        OnPropertyChanged(nameof(Origin));
        OnPropertyChanged(nameof(EmptyText));
        RaiseFooter();
    }

    /// <summary>
    /// 開啟引用：討論串直接開啟，郵件先找出它目前所在的討論串。無效的引用不做任何事；找不到時以 <see cref="Message"/> 說明。
    /// </summary>
    public async Task OpenCitationAsync(AskMailboxCitation citation)
    {
        ArgumentNullException.ThrowIfNull(citation);
        if (!citation.IsValid || _services.OpenThread is not { } open)
        {
            return;
        }

        try
        {
            ThreadId? thread = citation.Thread
                ?? (citation.Message is { } message ? await _services.Proposals.FindThreadOfMessageAsync(message, CancellationToken.None).ConfigureAwait(true) : null);
            if (thread is not { } target)
            {
                Message = _text["Citation.NotFound"];
                return;
            }

            Message = null;
            await open(target).ConfigureAwait(true);
        }
#pragma warning disable CA1031 // 開啟失敗就地說明，不讓例外離開介面
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.ReportFailure?.Invoke(exception);
            Message = _text["Citation.NotFound"];
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        EndConversation();
        if (_activated)
        {
            _services.Settings.Changed -= OnSettingsChanged;
            _services.Proposals.Changed -= OnProposalsChanged;
            _services.Workspace.PropertyChanged -= OnWorkspaceChanged;
        }
    }

    private bool CanAsk() => IsReady && !IsBusy && !string.IsNullOrWhiteSpace(_question);

    private async Task RunAsync(string question)
    {
        var turn = new AskMailboxTurnViewModel(question, _services.Limits);
        Turns.Add(turn);
        OnPropertyChanged(nameof(EmptyText));
        Question = string.Empty;
        Message = null;
        IsPreviewOpen = false;
        using var running = new CancellationTokenSource();
        SetRunning(running);
        IAskMailboxConversation conversation = _conversation;
        try
        {
            AskMailboxAnswer answer = await conversation
                .AskAsync(question, CultureInfo.CurrentUICulture, progress => _services.Ui.Post(_ => OnProgress(turn, conversation, progress), null), running.Token)
                .ConfigureAwait(true);
            turn.Finish(answer, OpenCitationAsync);
            if (ReferenceEquals(conversation, _conversation))
            {
                _usage = _usage.Add(answer.Usage);
                _answeredModel = answer.Endpoint?.ModelDisplayName ?? _answeredModel;
                RaiseFooter();
            }

            await Task.WhenAll([.. _cardLoads]).ConfigureAwait(true);
        }
#pragma warning disable CA1031 // 非預期的失敗只記錄，這個問題標示失敗，對話仍可以繼續
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.ReportFailure?.Invoke(exception);
            turn.Finish(new AskMailboxAnswer { State = AiTaskState.Failed, Text = turn.Answer }, OpenCitationAsync);
        }
        finally
        {
            _cardLoads.Clear();
            SetRunning(null);
        }
    }

    private void OnProgress(AskMailboxTurnViewModel turn, IAskMailboxConversation conversation, AskMailboxProgress progress)
    {
        if (_disposed)
        {
            return;
        }

        turn.Apply(progress);
        if (!ReferenceEquals(conversation, _conversation))
        {
            return;
        }

        switch (progress)
        {
            case AskMailboxStarted started:
                _answeredModel = started.Endpoint.ModelDisplayName;
                RaiseFooter();
                break;
            case AskMailboxToolFinished { Step.Proposal: { } proposal }:
                _cardLoads.Add(AddCardAsync(turn, proposal));
                break;
        }
    }

    private async Task AddCardAsync(AskMailboxTurnViewModel turn, AiProposalId id)
    {
        try
        {
            AiProposal? proposal = await _services.Proposals.GetAsync(id, CancellationToken.None).ConfigureAwait(true);
            IReadOnlyList<SendingIdentity> identities = await _services.Identities.ListAsync(CancellationToken.None).ConfigureAwait(true);
            if (proposal is null || _cards.ContainsKey(id) || !Turns.Contains(turn))
            {
                return;
            }

            var card = new AiProposalCardViewModel(proposal, identities, _services.Cards);
            _cards[id] = card;
            turn.AddProposal(card);
        }
#pragma warning disable CA1031 // 卡片讀取失敗只記錄；提案仍在提案清單中，可以從那裡確認
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.ReportFailure?.Invoke(exception);
        }
    }

    private async Task EditAccessAsync()
    {
        if (_services.ShowAccessEditor is not { } show)
        {
            return;
        }

        var editor = new MailboxGrantEditorViewModel(AiClientKind.Assistant, _services.Access);
        await editor.LoadAsync(CancellationToken.None).ConfigureAwait(true);
        await show(editor).ConfigureAwait(true);
        RefreshReadiness();
    }

    private void TogglePreview()
    {
        if (IsPreviewOpen)
        {
            IsPreviewOpen = false;
            return;
        }

        PreviewText = AskMailboxPreviewText.Render(_conversation.Preview(_question.Trim(), CultureInfo.CurrentUICulture));
        IsPreviewOpen = true;
    }

    private void EndConversation()
    {
        _running?.Cancel();
        _services.Memory.Forget(AiClientKind.Assistant, _conversation.Origin.SessionId);
    }

    private void SetRunning(CancellationTokenSource? running)
    {
        _running = running;
        OnPropertyChanged(nameof(IsBusy));
        AskCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
    }

    private void RaiseFooter()
    {
        OnPropertyChanged(nameof(FooterModel));
        OnPropertyChanged(nameof(FooterTokens));
        OnPropertyChanged(nameof(FooterCost));
    }

    private void OnSettingsChanged(object? sender, AiSettingsChangedEventArgs e) => _services.Ui.Post(_ => RefreshReadiness(), null);

    private void OnProposalsChanged(object? sender, AiProposalsChangedEventArgs e) => _services.Ui.Post(_ => _ = RefreshCardsAsync(e.Proposals), null);

    private async Task RefreshCardsAsync(IReadOnlyList<AiProposalId> changed)
    {
        foreach (AiProposalId id in changed)
        {
            if (_disposed || !_cards.TryGetValue(id, out AiProposalCardViewModel? card))
            {
                continue;
            }

            try
            {
                if (await _services.Proposals.GetAsync(id, CancellationToken.None).ConfigureAwait(true) is { } latest)
                {
                    card.Update(latest);
                }
            }
#pragma warning disable CA1031 // 狀態的讀取失敗只記錄；下一次改變時再讀
            catch (Exception exception)
#pragma warning restore CA1031
            {
                _services.ReportFailure?.Invoke(exception);
            }
        }
    }

    private void OnWorkspaceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(WorkspaceContext.IsAssistantShown) or null or "")
        {
            OnPropertyChanged(nameof(IsCurrent));
        }
    }
}
