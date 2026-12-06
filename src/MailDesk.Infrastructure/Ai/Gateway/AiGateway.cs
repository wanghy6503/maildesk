using MailDesk.Core.Accounts;
using MailDesk.Core.Ai;
using MailDesk.Infrastructure.Storage;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Ai.Gateway;

/// <summary>
/// <see cref="IAiGateway"/> 的實作。任務在背景執行（不佔用呼叫端與介面的執行緒）；任務列、用量與快取寫在郵件資料庫，
/// 經由它的單一寫入者。第一次使用前（或啟動時由主機服務）把上次結束時還在排隊或執行中的任務標為已取消。
/// </summary>
public sealed partial class AiGateway : IAiGateway, IDisposable
{
    /// <summary>連線測試送出的固定文字；沒有任何郵件內容。</summary>
    public const string ConnectionTestPrompt = "Reply with the single word OK.";

    private const string ConnectionTestInstructions = "This is a connection test.";

    private readonly IAiSettingsService _settings;
    private readonly AiTaskStore _store;
    private readonly AiGatewayOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<AiGateway> _logger;
    private readonly AiCallExecutor _executor;
    private readonly AiConsentCoordinator _consent;
    private readonly AiBudgetLedger _budget;
    private readonly SemaphoreSlim _initialization = new(1, 1);
    private bool _initialized;

    /// <param name="settings">AI 的設定。</param>
    /// <param name="adapters">登錄的配接器；每種供應者一個。沒有對應配接器的供應者視為尚未設定。</param>
    /// <param name="secrets">讀取金鑰。</param>
    /// <param name="consentPrompt">外傳同意的詢問；沒有介面時使用 <see cref="DenyingAiConsentPrompt"/>。</param>
    /// <param name="writer">郵件資料庫的寫入者（任務、用量與快取的資料表；資料庫必須已經移轉）。</param>
    /// <param name="reader">郵件資料庫的讀取端。</param>
    /// <param name="options">時間與數量限制。</param>
    /// <param name="time">時間來源（逾時、重試的等待、紀錄的時間、預算的日曆）。</param>
    /// <param name="logger">日誌：只記錄識別碼、動作、狀態、耗時與 token 數。</param>
    public AiGateway(
        IAiSettingsService settings,
        IEnumerable<IAiProviderAdapter> adapters,
        ISecretStore secrets,
        IAiConsentPrompt consentPrompt,
        IStorageWriter writer,
        IStorageReader reader,
        AiGatewayOptions options,
        TimeProvider time,
        ILogger<AiGateway> logger)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(adapters);
        ArgumentNullException.ThrowIfNull(secrets);
        ArgumentNullException.ThrowIfNull(consentPrompt);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        var storage = new AiTaskStore(writer, reader);
        _settings = settings;
        _store = storage;
        _options = options;
        _time = time;
        _logger = logger;
        _budget = new AiBudgetLedger(storage, time);
        _executor = new AiCallExecutor(settings, [.. adapters], secrets, new AiScheduler(options), _budget, storage, options, time, logger);
        _consent = new AiConsentCoordinator(settings, consentPrompt, logger);
    }

    /// <summary>釋放內部的同步物件；之後不得再使用閘道。由相依注入容器在應用程式結束時呼叫。</summary>
    public void Dispose()
    {
        _initialization.Dispose();
        _budget.Dispose();
        _consent.Dispose();
    }

    /// <summary>
    /// 把上次結束時還在排隊或執行中的任務標為已取消（應用程式結束）。只執行一次；建立任務之前一定先完成，
    /// 所以這次執行建立的任務不會被誤標。
    /// </summary>
    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _initialized))
        {
            return;
        }

        await _initialization.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_initialized)
            {
                return;
            }

            int cancelled = await _store
                .CancelUnfinishedAsync(AiTaskRecords.Reasons([], [], AiCancelReason.ApplicationExited), _time.GetUtcNow(), cancellationToken)
                .ConfigureAwait(false);
            if (cancelled > 0)
            {
                AbandonedTasksCancelled(_logger, cancelled);
            }

            Volatile.Write(ref _initialized, true);
        }
        finally
        {
            _initialization.Release();
        }
    }

    /// <summary>刪除超過保留期限或保留筆數的任務，以及超過保留期限的用量紀錄。</summary>
    public async Task PruneAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = _time.GetUtcNow();
        int removed = await _store.PruneAsync(now - _options.TaskRetention, _options.TaskRetentionCount, now - _options.UsageRetention, cancellationToken).ConfigureAwait(false);
        if (removed > 0)
        {
            TasksPruned(_logger, removed);
        }
    }

    public async Task<IAiTask> StartTaskAsync(AiTaskDefinition definition, CancellationToken cancellationToken)
    {
        Validate(definition);
        await InitializeAsync(cancellationToken).ConfigureAwait(false);

        AiSettings settings = _settings.Current;
        AiCallTarget? target = Resolve(settings, definition.Action, definition.Model, definition.Priority, task: null);
        string? cacheKey = target is null
            ? null
            : AiCacheKey.Compute(definition.Action, definition.PromptVersion, definition.OutputOptions, target.Provider.Id, target.Profile.Id, target.Profile.Version, definition.Source);
        DateTimeOffset now = _time.GetUtcNow();
        string actionCode = AiCodes.Action(definition.Action);
        var insert = new AiTaskInsert(definition.Action, definition.Priority, definition.Account, AiTaskRecords.Frozen(definition, target), now);

        if (cacheKey is not null && definition.ReadCache
            && (await _store.FindResultsAsync([cacheKey], cancellationToken).ConfigureAwait(false))[0] is { } hit)
        {
            AiTaskId cachedId = await _store.InsertCachedTaskAsync(insert, hit.Id, cancellationToken).ConfigureAwait(false);
            var cachedRun = new AiTaskRun(cachedId, definition, target, cacheKey, now, _executor, _consent, _store, _time, _logger);
            cachedRun.CompleteFromCache(hit.Result);
            TaskFromCache(_logger, cachedId.Value, actionCode);
            return cachedRun;
        }

        AiTaskId id = await _store.InsertTaskAsync(insert, cancellationToken).ConfigureAwait(false);
        var run = new AiTaskRun(
            id,
            definition,
            target is null ? null : target with { Task = id },
            cacheKey,
            now,
            _executor,
            _consent,
            _store,
            _time,
            _logger);
        string? providerId = target?.Provider.Id.Value;
        string? profileId = target?.Profile.Id.Value;
        TaskQueued(_logger, id.Value, actionCode, providerId, profileId);
        _ = Task.Run(run.RunAsync, CancellationToken.None);
        return run;
    }

    public async Task<IAiCallSession> OpenSessionAsync(AiSessionOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        AiSettings settings = _settings.Current;
        AiCallTarget target = Resolve(settings, options.Action, options.Model, options.Priority, task: null)
            ?? throw new AiGatewayException(new AiFailure(AiFailureReason.NotConfigured));
        AiModelCapabilities missing = options.RequiredCapabilities & ~target.Profile.Capabilities;
        if (missing != AiModelCapabilities.None)
        {
            throw new AiGatewayException(new AiFailure(AiFailureReason.CapabilityMissing) { MissingCapabilities = missing });
        }

        if ((_executor.CheckCurrent(target, allowance: null, requireConsent: false, out AiProviderSettings? current)
            ?? _executor.ReadKey(current!, out _)) is { } failure)
        {
            throw new AiGatewayException(failure);
        }

        (AiConsentAllowance? allowance, AiFailure? consentFailure) = await _consent.EnsureAsync(target, options.Content, cancellationToken).ConfigureAwait(false);
        if (consentFailure is not null)
        {
            throw new AiGatewayException(consentFailure);
        }

        return new AiCallSession(_executor, target, allowance, Describe(target, _settings.Current.FindProvider(target.Provider.Id) ?? target.Provider));
    }

    public AiEndpointDescription? DescribeEndpoint(AiAction action, AiModelProfileId? model = null)
    {
        AiSettings settings = _settings.Current;
        return Resolve(settings, action, model, AiPriority.Interactive, task: null) is { } target ? Describe(target, target.Provider) : null;
    }

    public async Task<IReadOnlyList<AiCachedResult?>> FindCachedResultsAsync(IReadOnlyList<AiResultLookup> lookups, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(lookups);
        AiSettings settings = _settings.Current;
        string?[] keys = [.. lookups.Select(lookup =>
            Resolve(settings, lookup.Action, lookup.Model, AiPriority.Interactive, task: null) is { } target
                ? AiCacheKey.Compute(lookup.Action, lookup.PromptVersion, lookup.OutputOptions, target.Provider.Id, target.Profile.Id, target.Profile.Version, lookup.Source)
                : null)];
        IReadOnlyList<AiResultRow?> rows = await _store.FindResultsAsync(keys, cancellationToken).ConfigureAwait(false);
        return [.. rows.Select(row => row?.Result)];
    }

    public async Task<int> ClearCacheAsync(CancellationToken cancellationToken)
    {
        int removed = await _store.ClearResultsAsync(cancellationToken).ConfigureAwait(false);
        CacheCleared(_logger, removed);
        return removed;
    }

    public async Task<AiModelListResult> ListModelsAsync(AiProviderId provider, CancellationToken cancellationToken)
    {
        AiProviderSettings settings = _settings.Current.FindProvider(provider) ?? throw new AiGatewayException(new AiFailure(AiFailureReason.NotConfigured));
        if (settings.Endpoint is not { } endpoint || _executor.AdapterFor(settings.Kind) is not { } adapter)
        {
            throw new AiGatewayException(new AiFailure(AiFailureReason.NotConfigured));
        }

        if (settings.KeyState == AiKeyState.NeedsConfirmation)
        {
            throw new AiGatewayException(new AiFailure(AiFailureReason.KeyNotConfirmed));
        }

        if (_executor.ReadKey(settings, out AiApiKey? key) is { } keyFailure)
        {
            throw new AiGatewayException(keyFailure);
        }

        return await _executor.ListModelsAsync(adapter, new AiConnection(settings.Kind, endpoint.BaseAddress, key), endpoint.IsLoopback, cancellationToken).ConfigureAwait(false);
    }

    public async Task<AiConnectionTestResult> TestConnectionAsync(AiModelProfileId model, CancellationToken cancellationToken)
    {
        AiSettings settings = _settings.Current;
        if (Resolve(settings, AiAction.Summarize, model, AiPriority.Interactive, task: null) is not { } resolved)
        {
            return new AiConnectionTestResult(false, null, null, false, null, new AiFailure(AiFailureReason.NotConfigured));
        }

        AiCallTarget target = resolved with
        {
            ActionCode = AiCodes.ConnectionTest,
            Effort = resolved.Profile.SupportsEffort ? AiEffort.Low : null,
        };
        var request = new AiModelRequest
        {
            Instructions = ConnectionTestInstructions,
            Messages = [AiMessage.User(ConnectionTestPrompt)],
        };
        var observer = new ConnectionTestObserver();
        AiCallOutcome outcome = await _executor
            .ExecuteAsync(
                target,
                allowance: null,
                requireConsent: false,
                request,
                Math.Min(target.Profile.MaxOutputTokens, _options.ConnectionTestMaxOutputTokens),
                observer,
                allowRetry: false,
                cancellationToken)
            .ConfigureAwait(false);
        AiFinishReason? finish = outcome.Completion?.Reason;
        bool succeeded = finish is { } reason && reason is not (AiFinishReason.Refusal or AiFinishReason.ContentFilter);
        AiFailure? failure = outcome.Failure
            ?? (finish is AiFinishReason.Refusal or AiFinishReason.ContentFilter
                ? new AiFailure(AiFailureReason.Refusal) { RefusalCategory = finish == AiFinishReason.ContentFilter ? AiFailure.ContentFilterCategory : outcome.Completion!.RefusalCategory }
                : null)
            ?? (succeeded ? null : new AiFailure(AiFailureReason.InvalidResponse));
        return new AiConnectionTestResult(
            succeeded,
            outcome.Sent ? outcome.Elapsed : null,
            outcome.Completion?.ResponseModel,
            observer.UsageReported,
            finish,
            failure);
    }

    public Task<AiUsageOverview> GetUsageAsync(CancellationToken cancellationToken) =>
        _budget.OverviewAsync(_settings.Current.Budget, cancellationToken);

    /// <summary>動作的模型設定檔、它的供應者與端點；任何一個不存在或不能使用時為 <see langword="null"/>。</summary>
    private AiCallTarget? Resolve(AiSettings settings, AiAction action, AiModelProfileId? model, AiPriority priority, AiTaskId? task)
    {
        if (settings.ModelFor(action, model) is not { } profile
            || settings.FindProvider(profile.Provider) is not { } provider
            || provider.Endpoint is not { } endpoint
            || _executor.AdapterFor(provider.Kind) is null)
        {
            return null;
        }

        AiEffort? effort = profile.SupportsEffort ? settings.EffortFor(action) : null;
        return new AiCallTarget(provider, endpoint, profile, effort, action, AiCodes.Action(action), priority, task);
    }

    private static AiEndpointDescription Describe(AiCallTarget target, AiProviderSettings provider)
    {
        string path = target.Endpoint.Path + (target.Provider.Kind == AiProviderKind.Anthropic ? "/v1/messages" : "/chat/completions");
        AiConsentState consent = target.Endpoint.IsLoopback ? AiConsentState.NotRequired
            : provider.ConfirmEachSend ? AiConsentState.EachSend
            : provider.HasValidConsent ? AiConsentState.Granted
            : AiConsentState.Required;
        return new AiEndpointDescription(
            provider.Id,
            provider.Name,
            provider.Kind,
            target.Endpoint.Origin,
            target.Endpoint.Host,
            path,
            target.Profile.Id,
            target.Profile.Version,
            target.Profile.ModelId,
            target.Profile.DisplayName,
            target.Endpoint.IsLoopback,
            consent,
            provider.KeyState,
            target.Effort,
            target.Profile.Capabilities,
            target.Profile.ContextWindow,
            target.Profile.MaxOutputTokens);
    }

    private static void Validate(AiTaskDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(definition.Source);
        ArgumentNullException.ThrowIfNull(definition.Segments);
        ArgumentNullException.ThrowIfNull(definition.SourceGaps);
        ArgumentNullException.ThrowIfNull(definition.OutputOptions);
        if (!Enum.IsDefined(definition.Action) || !Enum.IsDefined(definition.Priority))
        {
            throw new ArgumentException("The task action or priority is not defined.", nameof(definition));
        }

        if (string.IsNullOrWhiteSpace(definition.PromptVersion))
        {
            throw new ArgumentException("A prompt version is required.", nameof(definition));
        }

        if (definition.Segments.Count == 0
            || definition.Segments.Any(s => s is null || string.IsNullOrWhiteSpace(s.Id) || s.Request is null)
            || definition.Segments.Select(s => s.Id).Distinct(StringComparer.Ordinal).Count() != definition.Segments.Count)
        {
            throw new ArgumentException("A task needs at least one segment, and segment identifiers must be present and unique.", nameof(definition));
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "AI task {Task} ({Action}) queued on provider {Provider} with profile {Profile}")]
    private static partial void TaskQueued(ILogger logger, long task, string action, string? provider, string? profile);

    [LoggerMessage(Level = LogLevel.Information, Message = "AI task {Task} ({Action}) completed from the result cache")]
    private static partial void TaskFromCache(ILogger logger, long task, string action);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Count} AI task(s) left queued or running by the previous run were marked as cancelled")]
    private static partial void AbandonedTasksCancelled(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Count} finished AI task(s) past the retention were removed")]
    private static partial void TasksPruned(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "The AI result cache was cleared ({Count} result(s))")]
    private static partial void CacheCleared(ILogger logger, int count);

    private sealed class ConnectionTestObserver : IAiCallObserver
    {
        public bool UsageReported { get; private set; }

        public ValueTask OnSendingAsync() => ValueTask.CompletedTask;

        public void OnEvent(AiStreamEvent streamEvent)
        {
            if (streamEvent is AiUsageReported { Usage: { InputTokens: not null } or { OutputTokens: not null } })
            {
                UsageReported = true;
            }
        }

        public void OnCharged(AiCallCharge charge)
        {
        }
    }
}
