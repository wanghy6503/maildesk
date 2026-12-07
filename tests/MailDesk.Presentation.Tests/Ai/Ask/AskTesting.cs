using System.Globalization;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Access;
using MailDesk.Core.Ai.Agent;
using MailDesk.Core.Ai.Proposals;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Ai.Access;
using MailDesk.Presentation.Ai.Ask;
using MailDesk.Presentation.Tests.Ai.Proposals;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Operations;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Tests.Ai.Ask;

/// <summary>依腳本回答的對話：記錄每個問題與語言；引用以測試設定的「工具回傳過的識別碼」判斷。</summary>
internal sealed class ScriptedConversation : IAskMailboxConversation
{
    public AiProposalOrigin Origin { get; } = new(AiClientKind.Assistant, Guid.NewGuid().ToString("N"), "Ask mailbox");

    public bool IsAsking { get; private set; }

    /// <summary>這次對話中工具回傳過的討論串與郵件。</summary>
    public HashSet<ThreadId> Threads { get; } = [];

    public HashSet<MessageId> Messages { get; } = [];

    public List<(string Question, CultureInfo Language)> Asked { get; } = [];

    /// <summary>回答的腳本；預設直接完成並回覆「OK」。</summary>
    public Func<string, Action<AskMailboxProgress>, CancellationToken, Task<AskMailboxAnswer>> Script { get; set; }

    public ScriptedConversation() => Script = (_, _, _) => Task.FromResult(Answer("OK"));

    public IReadOnlyList<AskMailboxCitation> FindCitations(string text) => AskMailboxCitations.Find(text, Threads, Messages);

    public AskMailboxPreview Preview(string question, CultureInfo language) => new(
        AskTesting.Endpoint,
        new AiModelRequest
        {
            Instructions = "Fixed instructions for the mailbox assistant.",
            Messages = [AiMessage.User(question)],
            Tools = [new AiToolDefinition("search_mail", "Search the mail.", """{"type":"object"}""")],
        },
        1234);

    public async Task<AskMailboxAnswer> AskAsync(string question, CultureInfo language, Action<AskMailboxProgress>? progress, CancellationToken cancellationToken)
    {
        Asked.Add((question, language));
        IsAsking = true;
        try
        {
            return await Script(question, progress ?? (_ => { }), cancellationToken);
        }
        finally
        {
            IsAsking = false;
        }
    }

    /// <summary>以這次對話的引用判斷組成結果。</summary>
    public AskMailboxAnswer Answer(string text, AiTaskState state = AiTaskState.Completed, IReadOnlyList<AskMailboxToolStep>? steps = null, AiUsageTotals? usage = null) => new()
    {
        State = state,
        Text = text,
        Steps = steps ?? [],
        Usage = usage ?? new AiUsageTotals(100, 20, 0.0012m),
        Endpoint = AskTesting.Endpoint,
        Rounds = 1 + (steps?.Count ?? 0),
        Citations = FindCitations(text),
    };
}

internal sealed class ScriptedAgent : IAskMailboxAgent
{
    public List<ScriptedConversation> Started { get; } = [];

    public ScriptedConversation Current => Started[^1];

    public IAskMailboxConversation StartConversation()
    {
        var conversation = new ScriptedConversation();
        Started.Add(conversation);
        return conversation;
    }
}

/// <summary>AI 的設定：只有目前的設定與變更通知，修改的方法不使用。</summary>
internal sealed class FakeAiSettings : IAiSettingsService
{
    public AiSettings Current { get; private set; } = AiSettings.Default;

    public event EventHandler<AiSettingsChangedEventArgs>? Changed;

    public void Set(AiSettings settings)
    {
        Current = settings;
        Changed?.Invoke(this, new AiSettingsChangedEventArgs(settings));
    }

    public AiProviderSettings AddProvider(AiProviderKind kind, string name, string baseAddress, string? apiKey) => throw new NotSupportedException();

    public AiProviderSettings UpdateProvider(AiProviderId id, string name, string baseAddress, bool confirmEachSend) => throw new NotSupportedException();

    public void SetApiKey(AiProviderId id, string apiKey) => throw new NotSupportedException();

    public void RemoveApiKey(AiProviderId id) => throw new NotSupportedException();

    public void ConfirmKeyForEndpoint(AiProviderId id) => throw new NotSupportedException();

    public void GrantConsent(AiProviderId id) => throw new NotSupportedException();

    public void RevokeConsent(AiProviderId id) => throw new NotSupportedException();

    public void RemoveProvider(AiProviderId id) => throw new NotSupportedException();

    public AiModelProfile AddModel(AiModelProfileDraft draft) => throw new NotSupportedException();

    public AiModelProfile UpdateModel(AiModelProfileId id, AiModelProfileDraft draft) => throw new NotSupportedException();

    public void RemoveModel(AiModelProfileId id) => throw new NotSupportedException();

    public void SetDefaultModel(AiModelProfileId? model) => throw new NotSupportedException();

    public void SetBulkModel(AiModelProfileId? model) => throw new NotSupportedException();

    public void SetAction(AiAction action, AiModelProfileId? model, AiEffort effort) => throw new NotSupportedException();

    public void SetBudget(AiBudgetSettings budget) => throw new NotSupportedException();

    public void SetFeatures(AiFeatureSettings features) => throw new NotSupportedException();

    public AiCustomAction AddCustomAction(AiCustomActionDraft draft) => throw new NotSupportedException();

    public AiCustomAction UpdateCustomAction(AiCustomActionId id, AiCustomActionDraft draft) => throw new NotSupportedException();

    public void RemoveCustomAction(AiCustomActionId id) => throw new NotSupportedException();

    public void MoveCustomAction(AiCustomActionId id, int index) => throw new NotSupportedException();
}

/// <summary>授權的保存與預設排除：授權存在記憶體，記錄每一次保存；預設排除由測試設定。</summary>
internal sealed class FakeGrants : IMailboxAccessPolicy, IMailboxGrantDefaults
{
    private readonly Dictionary<AiClientKind, MailboxGrant> _grants = [];

    public Dictionary<AccountId, FolderId[]> Defaults { get; } = [];

    public List<(AiClientKind Client, MailboxGrant Grant)> Saved { get; } = [];

    public MailboxGrant GetGrant(AiClientKind client) => _grants.GetValueOrDefault(client, MailboxGrant.None);

    public void SetGrant(AiClientKind client, MailboxGrant grant)
    {
        Saved.Add((client, grant));
        _grants[client] = grant;
    }

    public ValueTask<MailboxAccessResult> CheckThreadsAsync(AiClientKind client, MailboxAccessLevel required, IReadOnlyList<ThreadId> threads, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public ValueTask<MailboxAccessResult> CheckAccountAsync(AiClientKind client, MailboxAccessLevel required, AccountId account, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public ValueTask<AccountGrant> CreateAccountGrantAsync(AccountId account, CancellationToken cancellationToken) =>
        ValueTask.FromResult(new AccountGrant(account, Defaults.GetValueOrDefault(account, [])));
}

/// <summary>「詢問信箱」的測試環境：依腳本回答的代理、設定、授權、提案（與提案卡片的真正執行者）與工作脈絡。</summary>
internal sealed class AskHarness : IDisposable
{
    public AskHarness(bool withNavigation = true, bool withAccessEditor = true)
    {
        Services = new AskMailboxServices(
            Agent,
            Settings,
            new MailboxGrantEditorServices(Grants, Grants, Directory),
            Proposals.Store,
            Proposals.CardServices,
            Proposals.Memory,
            Proposals.Identities,
            Workspace,
            new InlineSynchronizationContext())
        {
            OpenThread = withNavigation ? thread =>
            {
                Opened.Add(thread);
                return Task.CompletedTask;
            }
            : null,
            ShowAccessEditor = withAccessEditor ? ShowEditorAsync : null,
            ReportFailure = Failures.Add,
        };
        ViewModel = new AskMailboxViewModel(Services);
        ViewModel.Activate();
    }

    public ScriptedAgent Agent { get; } = new();

    public FakeAiSettings Settings { get; } = new();

    public FakeGrants Grants { get; } = new();

    public FakeDirectory Directory { get; } = new();

    public ProposalHarness Proposals { get; } = new();

    public WorkspaceContext Workspace { get; } = new(new MailboxView(MailboxViewKind.UnifiedInbox));

    public AskMailboxServices Services { get; }

    public AskMailboxViewModel ViewModel { get; }

    public ScriptedConversation Conversation => Agent.Current;

    public List<ThreadId> Opened { get; } = [];

    public List<Exception> Failures { get; } = [];

    /// <summary>「設定存取範圍」顯示的編輯器；<see cref="EditorAction"/> 決定使用者在其中做什麼，傳回是否保存。</summary>
    public List<MailboxGrantEditorViewModel> Editors { get; } = [];

    public Func<MailboxGrantEditorViewModel, Task<bool>> EditorAction { get; set; } = _ => Task.FromResult(false);

    /// <summary>AI 已設定、模型宣告工具呼叫，助手開放了工作帳號。</summary>
    public AskHarness Ready()
    {
        Settings.Set(AskTesting.Configured(AiModelCapabilities.Streaming | AiModelCapabilities.ToolUse));
        Grants.SetGrant(AiClientKind.Assistant, new MailboxGrant(MailboxAccessLevel.Organize, [new AccountGrant(Ops.Work, [])]));
        Grants.Saved.Clear();
        ViewModel.RefreshReadiness();
        return this;
    }

    public void Dispose() => ViewModel.Dispose();

    private Task<bool> ShowEditorAsync(MailboxGrantEditorViewModel editor)
    {
        Editors.Add(editor);
        return EditorAction(editor);
    }
}

internal static class AskTesting
{
    public static readonly AiEndpointDescription Endpoint = new(
        new AiProviderId("local"),
        "Local",
        AiProviderKind.OpenAiCompatible,
        "http://127.0.0.1:11434",
        "127.0.0.1",
        "/v1/chat/completions",
        new AiModelProfileId("qwen"),
        1,
        "qwen3:8b",
        "Qwen local",
        IsLocal: true,
        AiConsentState.NotRequired,
        AiKeyState.None,
        Effort: null,
        AiModelCapabilities.Streaming | AiModelCapabilities.ToolUse,
        ContextWindow: 32_000,
        MaxOutputTokens: 1_000);

    public static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>本機的 OpenAI 相容供應者與一個模型設定檔（預設模型），能力由測試指定。</summary>
    public static AiSettings Configured(AiModelCapabilities capabilities)
    {
        var provider = new AiProviderSettings
        {
            Id = new AiProviderId("local"),
            Kind = AiProviderKind.OpenAiCompatible,
            Name = "Local",
            BaseAddress = "http://127.0.0.1:11434/v1",
        };
        var model = new AiModelProfile
        {
            Id = new AiModelProfileId("qwen"),
            Provider = provider.Id,
            ModelId = "qwen3:8b",
            DisplayName = "Qwen local",
            ContextWindow = 32_000,
            MaxOutputTokens = 1_000,
            Capabilities = capabilities,
        };
        return new AiSettings { Providers = [provider], Models = [model], DefaultModel = model.Id };
    }

    /// <summary>一個工具呼叫的軌跡。</summary>
    public static AskMailboxToolStep Step(string tool, MailboxToolOutcome outcome = MailboxToolOutcome.Allowed, int items = 1, AiProposalId? proposal = null, int round = 1) =>
        new(round, tool, outcome, items, proposal);
}
