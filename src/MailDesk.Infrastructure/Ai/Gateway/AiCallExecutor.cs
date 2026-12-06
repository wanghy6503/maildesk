using System.Text;
using MailDesk.Core.Accounts;
using MailDesk.Core.Ai;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Ai.Gateway;

/// <summary>
/// 一次執行凍結的呼叫目標：供應者與端點（建立時的副本）、模型設定檔、推理強度與記錄用的動作。
/// </summary>
internal sealed record AiCallTarget(
    AiProviderSettings Provider,
    AiEndpointAddress Endpoint,
    AiModelProfile Profile,
    AiEffort? Effort,
    AiAction Action,
    string ActionCode,
    AiPriority Priority,
    AiTaskId? Task)
{
    public string Lane => AiScheduler.LaneOf(Provider.Id, Endpoint.IsLoopback);
}

/// <summary>這次執行（任務或工作階段）得到的同意：只在端點來源與金鑰的參照仍然相同時有效。</summary>
internal sealed record AiConsentAllowance(string Origin, SecretId? Key);

/// <summary>呼叫的觀察者：任務與工作階段以它更新快照或轉送事件。在呼叫的執行緒上依序呼叫。</summary>
internal interface IAiCallObserver
{
    /// <summary>請求即將送出（每次嘗試一次）。</summary>
    ValueTask OnSendingAsync();

    /// <summary>轉送的事件：輸出、結束，以及輸出之後的用量。重試前那次嘗試的用量不轉送。</summary>
    void OnEvent(AiStreamEvent streamEvent);

    /// <summary>一次嘗試的用量已經記錄。</summary>
    void OnCharged(AiCallCharge charge);
}

/// <summary>一次呼叫（含重試）的結果。</summary>
/// <param name="Completion">收到的結束事件；沒有收到時為 <see langword="null"/>。</param>
/// <param name="Failure">
/// 失敗：送出前的檢查、錯誤、逾時；或是沒有任何輸出也沒有結束事件（回應格式錯誤）。
/// 有輸出但串流在結束事件之前正常結束時是 <see langword="null"/>，由呼叫端判為中斷。
/// </param>
/// <param name="HadOutput">收到了文字或工具呼叫。</param>
/// <param name="Text">最後一次嘗試的文字。</param>
/// <param name="Sent">至少送出了一次請求。</param>
/// <param name="Elapsed">最後一次嘗試從送出到結束的時間。</param>
/// <param name="UsageReported">最後一次嘗試回報了用量。</param>
internal sealed record AiCallOutcome(
    AiResponseCompleted? Completion,
    AiFailure? Failure,
    bool HadOutput,
    string Text,
    bool Sent,
    TimeSpan? Elapsed,
    bool UsageReported);

/// <summary>
/// 一次模型呼叫：佇列的名額、送出前再次檢查設定（供應者、端點來源、金鑰的綁定、同意）、讀取金鑰、預算、
/// 分段逾時、有限的重試與每次嘗試的用量紀錄。配接器只在這裡被呼叫。
/// </summary>
internal sealed partial class AiCallExecutor
{
    private readonly IAiSettingsService _settings;
    private readonly IReadOnlyList<IAiProviderAdapter> _adapters;
    private readonly ISecretStore _secrets;
    private readonly AiScheduler _scheduler;
    private readonly AiBudgetLedger _budget;
    private readonly AiTaskStore _store;
    private readonly AiGatewayOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;

    public AiCallExecutor(
        IAiSettingsService settings,
        IReadOnlyList<IAiProviderAdapter> adapters,
        ISecretStore secrets,
        AiScheduler scheduler,
        AiBudgetLedger budget,
        AiTaskStore store,
        AiGatewayOptions options,
        TimeProvider time,
        ILogger logger)
    {
        _settings = settings;
        _adapters = adapters;
        _secrets = secrets;
        _scheduler = scheduler;
        _budget = budget;
        _store = store;
        _options = options;
        _time = time;
        _logger = logger;
    }

    /// <summary>找到處理這種供應者的配接器；沒有登錄時為 <see langword="null"/>。</summary>
    public IAiProviderAdapter? AdapterFor(AiProviderKind kind) => _adapters.FirstOrDefault(a => a.Kind == kind);

    /// <summary>
    /// 檢查目前的設定是否仍然允許以凍結的目標送出：供應者存在、端點的來源沒有改變、金鑰綁定目前的來源，
    /// 遠端供應者另要有效的同意（保存的同意，或這次執行得到的同意）。通過時傳回目前的供應者設定（金鑰的參照取自它）。
    /// </summary>
    public AiFailure? CheckCurrent(AiCallTarget target, AiConsentAllowance? allowance, bool requireConsent, out AiProviderSettings? current)
    {
        current = _settings.Current.FindProvider(target.Provider.Id);
        if (current?.Endpoint is not { } endpoint || !string.Equals(endpoint.Origin, target.Endpoint.Origin, StringComparison.Ordinal)
            || AdapterFor(current.Kind) is null)
        {
            return new AiFailure(AiFailureReason.NotConfigured);
        }

        if (current.KeyState == AiKeyState.NeedsConfirmation)
        {
            return new AiFailure(AiFailureReason.KeyNotConfirmed);
        }

        if (requireConsent && !endpoint.IsLoopback && !HasConsent(current, allowance))
        {
            return new AiFailure(AiFailureReason.ConsentRequired);
        }

        return null;
    }

    /// <summary>供應者目前有沒有可以使用的同意。</summary>
    public static bool HasConsent(AiProviderSettings provider, AiConsentAllowance? allowance) =>
        (allowance is { } granted && provider.Endpoint is { } endpoint
            && string.Equals(granted.Origin, endpoint.Origin, StringComparison.Ordinal) && granted.Key == provider.ApiKey)
        || (!provider.ConfirmEachSend && provider.HasValidConsent);

    /// <summary>讀取供應者的金鑰；沒有金鑰時是 <see langword="null"/>，讀不到時傳回失敗。</summary>
    public AiFailure? ReadKey(AiProviderSettings provider, out AiApiKey? key)
    {
        key = null;
        if (provider.ApiKey is not { } secret)
        {
            return null;
        }

        if (_secrets.Read(secret) is SecretFound found && !string.IsNullOrWhiteSpace(found.Value))
        {
            key = new AiApiKey(found.Value);
            return null;
        }

        return new AiFailure(AiFailureReason.KeyUnavailable);
    }

    /// <summary>
    /// 執行一次呼叫。送出前的檢查失敗時不送出任何請求；伺服器明確表示可以重試、而且還沒有任何輸出時重試（最多
    /// <see cref="AiGatewayOptions.RetryDelays"/> 的次數），等待時釋放佇列的名額。
    /// </summary>
    /// <param name="target">凍結的目標。</param>
    /// <param name="allowance">這次執行得到的同意。</param>
    /// <param name="requireConsent">遠端供應者需要同意（連線測試不送郵件內容，不需要）。</param>
    /// <param name="request">請求。</param>
    /// <param name="maxOutputTokens">輸出上限。</param>
    /// <param name="observer">觀察者。</param>
    /// <param name="allowRetry">允許重試。</param>
    /// <param name="cancellationToken">取消：在等待名額時離開佇列；在送出之後停止本機的讀取，已收到的用量照記。</param>
    /// <exception cref="OperationCanceledException">取消。</exception>
    public async Task<AiCallOutcome> ExecuteAsync(
        AiCallTarget target,
        AiConsentAllowance? allowance,
        bool requireConsent,
        AiModelRequest request,
        int maxOutputTokens,
        IAiCallObserver observer,
        bool allowRetry,
        CancellationToken cancellationToken)
    {
        long estimatedInput = AiTokenEstimator.Estimate(request);
        decimal? estimatedCost = AiCost.Price(target.Profile, estimatedInput, maxOutputTokens);
        bool sent = false;
        for (int attemptNumber = 0; ; attemptNumber++)
        {
            Attempt attempt;
            using (await _scheduler.AcquireAsync(target.Lane, target.Endpoint.IsLoopback, target.Priority, cancellationToken).ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                AiFailure? preflight = CheckCurrent(target, allowance, requireConsent, out AiProviderSettings? current);
                AiApiKey? key = null;
                if (preflight is null)
                {
                    preflight = ReadKey(current!, out key);
                }

                if (preflight is not null)
                {
                    PreflightFailed(_logger, target.Task?.Value ?? 0, target.ActionCode, preflight.Reason);
                    return new AiCallOutcome(null, preflight, false, string.Empty, sent, null, false);
                }

                (IDisposable? reservation, AiFailure? budgetFailure) = await _budget
                    .TryReserveAsync(_settings.Current.Budget, estimatedInput + maxOutputTokens, estimatedCost, cancellationToken)
                    .ConfigureAwait(false);
                if (budgetFailure is not null)
                {
                    PreflightFailed(_logger, target.Task?.Value ?? 0, target.ActionCode, budgetFailure.Reason);
                    return new AiCallOutcome(null, budgetFailure, false, string.Empty, sent, null, false);
                }

                using (reservation)
                {
                    await observer.OnSendingAsync().ConfigureAwait(false);
                    sent = true;
                    var connection = new AiConnection(current!.Kind, target.Endpoint.BaseAddress, key);
                    var settings = new AiModelSettings(
                        target.Profile.ModelId,
                        target.Profile.Capabilities,
                        maxOutputTokens,
                        target.Effort,
                        target.Profile.TokenLimitField,
                        target.Profile.RefusalFallback);
                    long started = _time.GetTimestamp();
                    attempt = await StreamAsync(AdapterFor(current.Kind)!, connection, settings, request, target, observer, cancellationToken).ConfigureAwait(false);
                    attempt.Elapsed = _time.GetElapsedTime(started);
                    await RecordAsync(target, attempt, estimatedInput, observer).ConfigureAwait(false);
                }
            }

            if (attempt.Cancelled)
            {
                throw new OperationCanceledException(cancellationToken);
            }

            if (attempt.Failure is { } failure && allowRetry && !attempt.HadOutput && IsRetryable(attempt.Exception)
                && attemptNumber < _options.RetryDelays.Count)
            {
                TimeSpan delay = attempt.Exception?.RetryAfter ?? _options.RetryDelays[attemptNumber];
                delay = delay < TimeSpan.Zero ? TimeSpan.Zero : delay;
                if (delay <= _options.MaxRetryAfter)
                {
                    RetryScheduled(_logger, target.Task?.Value ?? 0, target.ActionCode, failure.Reason, attemptNumber + 1, (long)delay.TotalMilliseconds);
                    await Task.Delay(delay, _time, cancellationToken).ConfigureAwait(false);
                    continue;
                }
            }

            return new AiCallOutcome(
                attempt.Completion,
                attempt.Failure,
                attempt.HadOutput,
                attempt.Text.ToString(),
                sent,
                attempt.Elapsed,
                attempt.Usage is not null);
        }
    }

    /// <summary>以閘道的逾時列出模型。</summary>
    public async Task<AiModelListResult> ListModelsAsync(IAiProviderAdapter adapter, AiConnection connection, bool isLocal, CancellationToken cancellationToken)
    {
        TimeSpan limit = isLocal ? _options.LocalFirstEventTimeout : _options.ModelListTimeout;
        using var timer = new CancellationTokenSource(limit, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timer.Token);
        try
        {
            return await adapter.ListModelsAsync(connection, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AiGatewayException(new AiFailure(AiFailureReason.Timeout));
        }
        catch (AiModelException exception)
        {
            throw new AiGatewayException(Map(exception));
        }
    }

    /// <summary>配接器的例外轉成失敗；伺服器指示的等待時間換成可以再試的時刻。</summary>
    public AiFailure Map(AiModelException exception) => new(exception.Kind switch
    {
        AiFailureKind.Authentication => AiFailureReason.Authentication,
        AiFailureKind.PermissionDenied => AiFailureReason.PermissionDenied,
        AiFailureKind.InvalidRequest => AiFailureReason.InvalidRequest,
        AiFailureKind.ModelNotFound => AiFailureReason.ModelNotFound,
        AiFailureKind.ContextTooLong => AiFailureReason.ContextTooLong,
        AiFailureKind.RateLimited => AiFailureReason.RateLimited,
        AiFailureKind.Overloaded => AiFailureReason.Overloaded,
        AiFailureKind.ServerError => AiFailureReason.ServerError,
        AiFailureKind.Network => AiFailureReason.Network,
        AiFailureKind.Redirected => AiFailureReason.Redirected,
        _ => AiFailureReason.InvalidResponse,
    })
    {
        StatusCode = exception.StatusCode,
        ServerErrorType = exception.ServerErrorType,
        RedirectOrigin = exception.RedirectOrigin,
        RetryAt = exception.RetryAfter is { } wait ? _time.GetUtcNow() + wait : null,
    };

    /// <summary>伺服器明確表示可以重試：429、503、529，或帶有等待時間。其他錯誤（含網路與逾時）不重試。</summary>
    private static bool IsRetryable(AiModelException? exception) =>
        exception is not null
        && (exception.Kind is AiFailureKind.RateLimited or AiFailureKind.Overloaded
            || exception.StatusCode is 429 or 503 or 529
            || exception.RetryAfter is not null);

    private async Task<Attempt> StreamAsync(
        IAiProviderAdapter adapter,
        AiConnection connection,
        AiModelSettings settings,
        AiModelRequest request,
        AiCallTarget target,
        IAiCallObserver observer,
        CancellationToken cancellationToken)
    {
        var attempt = new Attempt(observer);
        TimeSpan first = target.Endpoint.IsLoopback ? _options.LocalFirstEventTimeout : _options.FirstEventTimeout;
        TimeSpan total = target.Priority == AiPriority.Background ? _options.BackgroundTotalTimeout : _options.InteractiveTotalTimeout;
        using var totalTimer = new CancellationTokenSource(total, _time);
        using var idleTimer = new CancellationTokenSource(first, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, totalTimer.Token, idleTimer.Token);
        IAsyncEnumerator<AiStreamEvent>? enumerator = null;
        try
        {
            enumerator = adapter.StreamAsync(connection, settings, request, linked.Token).GetAsyncEnumerator(linked.Token);
            while (await enumerator.MoveNextAsync().ConfigureAwait(false))
            {
                idleTimer.CancelAfter(_options.IdleTimeout);
                attempt.Accept(enumerator.Current);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            attempt.Cancelled = true;
        }
        catch (OperationCanceledException)
        {
            // 閘道的逾時（第一個事件、事件間隔或整體）；配接器自己的逾時同樣視為逾時
            attempt.Failure = new AiFailure(AiFailureReason.Timeout);
        }
        catch (AiModelException exception)
        {
            attempt.Exception = exception;
            attempt.Failure = Map(exception);
        }
#pragma warning disable CA1031 // 配接器沒有轉換的例外也要成為帶原因的失敗，不能讓任務停在執行中
        catch (Exception exception)
#pragma warning restore CA1031
        {
            UnexpectedAdapterError(_logger, exception.GetType().Name, target.ActionCode);
            attempt.Failure = new AiFailure(exception is HttpRequestException or IOException ? AiFailureReason.Network : AiFailureReason.InvalidResponse);
        }
        finally
        {
            if (enumerator is not null)
            {
                try
                {
                    await enumerator.DisposeAsync().ConfigureAwait(false);
                }
#pragma warning disable CA1031 // 釋放失敗不影響已經得到的結果
                catch (Exception exception)
#pragma warning restore CA1031
                {
                    UnexpectedAdapterError(_logger, exception.GetType().Name, target.ActionCode);
                }
            }
        }

        if (attempt.Completion is null && attempt.Failure is null && !attempt.Cancelled && !attempt.HadOutput)
        {
            // 沒有任何輸出也沒有結束訊號：沒有可用的結果
            attempt.Failure = new AiFailure(AiFailureReason.InvalidResponse);
        }

        return attempt;
    }

    private async Task RecordAsync(AiCallTarget target, Attempt attempt, long estimatedInput, IAiCallObserver observer)
    {
        // 伺服器在產生任何事件之前以 HTTP 錯誤拒絕的請求沒有被處理：用量是已知的零，而不是未知
        AiUsage? usage = attempt.Usage
            ?? (attempt.Exception is { StatusCode: not null } && attempt.EventCount == 0 ? new AiUsage(0, 0) : null);
        AiCallCharge charge = AiCost.Charge(target.Profile, usage, estimatedInput, attempt.EstimatedOutput);
        try
        {
            await _store.RecordUsageAsync(
                new AiUsageRow(
                    _time.GetUtcNow(),
                    target.Provider.Id,
                    target.Profile.Id,
                    target.Profile.Version,
                    target.ActionCode,
                    target.Task,
                    charge,
                    attempt.Completion?.Reason),
                target.Priority).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // 用量寫不進資料庫時呼叫的結果仍然交給使用者；失敗記錄在日誌
        catch (Exception exception)
#pragma warning restore CA1031
        {
            UsageNotRecorded(_logger, exception, target.Task?.Value ?? 0, target.ActionCode);
        }

        observer.OnCharged(charge);
        if (_logger.IsEnabled(LogLevel.Information))
        {
            string outcome = attempt.Completion?.Reason.ToString() ?? attempt.Failure?.Reason.ToString() ?? (attempt.Cancelled ? "Cancelled" : "Interrupted");
            CallFinished(
                _logger,
                target.Task?.Value ?? 0,
                target.ActionCode,
                target.Provider.Id.Value,
                target.Profile.Id.Value,
                outcome,
                (long)(attempt.Elapsed?.TotalMilliseconds ?? 0),
                charge.Usage?.InputTokens,
                charge.Usage?.OutputTokens);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "AI call for task {Task} ({Action}) on provider {Provider} with profile {Profile} ended: {Outcome} after {ElapsedMs} ms, {InputTokens} input and {OutputTokens} output tokens")]
    private static partial void CallFinished(ILogger logger, long task, string action, string provider, string profile, string outcome, long elapsedMs, long? inputTokens, long? outputTokens);

    [LoggerMessage(Level = LogLevel.Information, Message = "AI call for task {Task} ({Action}) was not sent: {Reason}")]
    private static partial void PreflightFailed(ILogger logger, long task, string action, AiFailureReason reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "AI call for task {Task} ({Action}) failed with {Reason}; retry {Attempt} in {DelayMs} ms")]
    private static partial void RetryScheduled(ILogger logger, long task, string action, AiFailureReason reason, int attempt, long delayMs);

    [LoggerMessage(Level = LogLevel.Warning, Message = "An AI adapter raised an unexpected {ExceptionType} during a call ({Action})")]
    private static partial void UnexpectedAdapterError(ILogger logger, string exceptionType, string action);

    [LoggerMessage(Level = LogLevel.Error, Message = "The usage of an AI call for task {Task} ({Action}) could not be recorded")]
    private static partial void UsageNotRecorded(ILogger logger, Exception exception, long task, string action);

    /// <summary>一次嘗試收到的內容。</summary>
    private sealed class Attempt(IAiCallObserver observer)
    {
        private AiUsageReported? _pendingUsage;
        private bool _forwarding;

        public StringBuilder Text { get; } = new();

        public AiResponseCompleted? Completion { get; private set; }

        public AiUsage? Usage { get; private set; }

        public bool HadOutput { get; private set; }

        public int EventCount { get; private set; }

        public long EstimatedOutput { get; private set; }

        public AiFailure? Failure { get; set; }

        public AiModelException? Exception { get; set; }

        public bool Cancelled { get; set; }

        public TimeSpan? Elapsed { get; set; }

        public void Accept(AiStreamEvent streamEvent)
        {
            EventCount++;
            switch (streamEvent)
            {
                case AiUsageReported usage:
                    Usage = usage.Usage;
                    if (_forwarding)
                    {
                        observer.OnEvent(usage);
                    }
                    else
                    {
                        // 還沒有輸出時先保留：這次嘗試若失敗後重試，它不應出現在呼叫端的串流中
                        _pendingUsage = usage;
                    }

                    break;
                case AiTextDelta delta when delta.Text.Length == 0:
                    break;
                case AiTextDelta delta:
                    StartForwarding();
                    HadOutput = true;
                    Text.Append(delta.Text);
                    EstimatedOutput += AiTokenEstimator.Estimate(delta.Text);
                    observer.OnEvent(delta);
                    break;
                case AiToolCallRequested call:
                    StartForwarding();
                    HadOutput = true;
                    EstimatedOutput += AiTokenEstimator.Estimate(call.ToolName) + AiTokenEstimator.Estimate(call.ArgumentsJson);
                    observer.OnEvent(call);
                    break;
                case AiResponseCompleted completed:
                    StartForwarding();
                    Completion ??= completed;
                    observer.OnEvent(completed);
                    break;
                default:
                    StartForwarding();
                    observer.OnEvent(streamEvent);
                    break;
            }
        }

        private void StartForwarding()
        {
            _forwarding = true;
            if (_pendingUsage is { } pending)
            {
                _pendingUsage = null;
                observer.OnEvent(pending);
            }
        }
    }
}
