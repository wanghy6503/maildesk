using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Ai.Triage;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Tests.Ai.Reading;

namespace MailDesk.Presentation.Tests.Ai.Triage;

/// <summary>本機已有的結果：測試放入的結果與今天的狀態；記錄每次查詢，可以引發「有新結果」。</summary>
internal sealed class FakeTriageResults : ISmartTriageResults
{
    public Dictionary<ThreadId, SmartTriageResult> Latest { get; } = [];

    public Dictionary<ThreadId, SmartTriageResult> Cards { get; } = [];

    public List<SmartTriageDay> Today { get; } = [];

    public List<IReadOnlyList<ThreadId>> LatestQueries { get; } = [];

    public List<ThreadId> CardQueries { get; } = [];

    public event EventHandler<SmartTriageResultsChangedEventArgs>? ResultsChanged;

    public Task<IReadOnlyDictionary<ThreadId, SmartTriageResult>> FindLatestAsync(IReadOnlyList<ThreadId> threads, CancellationToken cancellationToken)
    {
        LatestQueries.Add([.. threads]);
        return Task.FromResult<IReadOnlyDictionary<ThreadId, SmartTriageResult>>(threads.Where(Latest.ContainsKey).ToDictionary(t => t, t => Latest[t]));
    }

    public Task<SmartTriageResult?> FindCardAsync(ThreadId thread, CancellationToken cancellationToken)
    {
        CardQueries.Add(thread);
        return Task.FromResult(Cards.GetValueOrDefault(thread));
    }

    public Task<IReadOnlyList<SmartTriageDay>> GetTodayAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<SmartTriageDay>>([.. Today]);

    public void Raise(params ThreadId[] threads) => ResultsChanged?.Invoke(this, new SmartTriageResultsChangedEventArgs(threads));

    public static SmartTriageResult Result(long thread, string? gist, AiNeedsAction needs = AiNeedsAction.No, SmartTriageCard? card = null, SmartTriageOrigin origin = SmartTriageOrigin.Model) =>
        new(new MessageId(thread * 10), new ThreadId(thread), origin, gist, needs, card, new DateTimeOffset(2026, 12, 24, 8, 0, 0, TimeSpan.Zero));
}

/// <summary>記憶體中的逐帳號設定；記錄每次保存，可以讓下一次保存失敗。</summary>
internal sealed class FakeTriageSettings : ISmartTriageSettings
{
    private readonly Dictionary<AccountId, SmartTriageAccountSettings> _accounts = [];

    public List<SmartTriageAccountSettings> Saved { get; } = [];

    public Exception? NextFailure { get; set; }

    public event EventHandler? Changed;

    public bool AnyEnabled => _accounts.Values.Any(a => a.Enabled);

    public SmartTriageAccountSettings ForAccount(AccountId account) => _accounts.GetValueOrDefault(account) ?? new SmartTriageAccountSettings(account);

    public void Save(SmartTriageAccountSettings settings)
    {
        if (NextFailure is { } failure)
        {
            NextFailure = null;
            throw failure;
        }

        Saved.Add(settings);
        _accounts[settings.Account] = settings;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>每日簡報的替身：記錄準備與開始；準備時傳回測試放入的請求或擲出例外，開始時傳回測試控制的任務。</summary>
internal sealed class FakeDailyBriefing : IDailyBriefing
{
    public List<string> Calls { get; } = [];

    public Exception? PrepareFailure { get; set; }

    public FakeAiTask? NextTask { get; set; }

    public DailyBriefingRequest? LastStarted { get; private set; }

    public Task<DailyBriefingRequest> PrepareAsync(AiOutputLanguage language, CancellationToken cancellationToken)
    {
        Calls.Add("prepare " + language.Tag);
        return PrepareFailure is { } failure ? Task.FromException<DailyBriefingRequest>(failure) : Task.FromResult(Request(language));
    }

    public Task<IAiTask> StartAsync(DailyBriefingRequest request, CancellationToken cancellationToken)
    {
        Calls.Add("start");
        LastStarted = request;
        return Task.FromResult<IAiTask>(NextTask ?? throw new InvalidOperationException("No task was prepared."));
    }

    public static DailyBriefingRequest Request(AiOutputLanguage language)
    {
        var definition = new AiTaskDefinition
        {
            Action = AiAction.DailyBriefing,
            Source = AiTaskSource.None,
            PromptVersion = "briefing/1",
            Content = AiOutboundContent.Highlights,
            Segments = [new AiTaskSegment("briefing", new AiModelRequest { Instructions = "Write the briefing.", Messages = [AiMessage.User("<data id=\"h1\">\ngist: Budget due\n</data>")] })],
        };
        var endpoint = new AiEndpointDescription(
            new AiProviderId("local"), "Local", AiProviderKind.OpenAiCompatible, "http://127.0.0.1:11434", "127.0.0.1", "/v1/chat/completions",
            new AiModelProfileId("profile"), 1, "local-model", "Local model", true, AiConsentState.NotRequired, AiKeyState.None, null,
            AiModelCapabilities.Streaming, 100_000, 1_000);
        return new DailyBriefingRequest
        {
            Day = new DateOnly(2026, 12, 24),
            Highlights = 1,
            Language = language,
            Definition = definition,
            Preview = AiRequestPreview.For(endpoint, definition),
        };
    }

    public static FakeAiTask NewTask(DailyBriefingRequest request) => new(request.Definition, new AiTaskSnapshot
    {
        Id = new AiTaskId(1),
        State = AiTaskState.Queued,
        CreatedAt = new DateTimeOffset(2026, 12, 24, 8, 0, 0, TimeSpan.Zero),
    });
}
