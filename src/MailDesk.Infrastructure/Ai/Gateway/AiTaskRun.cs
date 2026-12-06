using System.Text;
using MailDesk.Core.Ai;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Ai.Gateway;

/// <summary>
/// 一個任務的執行與它的把手。依序：檢查設定、能力與金鑰 → 詢問同意 → 各段落（每個請求經 <see cref="AiCallExecutor"/>，
/// 有驗證時不合格附上錯誤再試一次）→ 彙整 → 判定狀態 → 在一個交易中寫入結束的狀態與（完成時）快取，之後才發布最後的快照。
/// </summary>
/// <remarks>
/// 判定：沒有任何段落有輸出是失敗；有輸出時，任何缺口（截斷、無法辨識的結束、中斷、段落失敗、呼叫端的來源缺口、之後有新郵件）
/// 讓結果是未完整，沒有缺口才是完成。有彙整時以彙整的輸出為結果：彙整沒有輸出就是失敗。拒絕與內容過濾是失敗（帶類別）。
/// 設定、金鑰、同意與預算的失敗讓之後的段落不再送出。
/// </remarks>
internal sealed partial class AiTaskRun : IAiTask, IDisposable
{
    private const string CorrectionPrefix = "The previous output was rejected by validation: ";

    private const string CorrectionSuffix = " Reply again with only the corrected output.";

    private readonly AiCallExecutor _executor;
    private readonly AiConsentCoordinator _consent;
    private readonly AiTaskStore _store;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly AiCallTarget? _target;
    private readonly string? _cacheKey;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly TaskCompletionSource<AiTaskSnapshot> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lock _gate = new();
    private readonly StringBuilder[] _segmentTexts;
    private readonly AiSegmentState[] _segmentStates;
    private readonly StringBuilder _combineText = new();
    private AiTaskSnapshot _current;
    private int _sourceChanged;

    public AiTaskRun(
        AiTaskId id,
        AiTaskDefinition definition,
        AiCallTarget? target,
        string? cacheKey,
        DateTimeOffset createdAt,
        AiCallExecutor executor,
        AiConsentCoordinator consent,
        AiTaskStore store,
        TimeProvider time,
        ILogger logger)
    {
        Id = id;
        Definition = definition;
        _target = target;
        _cacheKey = cacheKey;
        _executor = executor;
        _consent = consent;
        _store = store;
        _time = time;
        _logger = logger;
        _segmentTexts = [.. definition.Segments.Select(_ => new StringBuilder())];
        _segmentStates = [.. definition.Segments.Select(_ => AiSegmentState.Pending)];
        _current = new AiTaskSnapshot
        {
            Id = id,
            State = AiTaskState.Queued,
            CreatedAt = createdAt,
            Model = target is null ? null : new AiTaskModel(target.Profile.Id, target.Profile.Version, target.Profile.ModelId, target.Profile.DisplayName, null),
            Segments = SegmentSnapshots(),
        };
    }

    public AiTaskId Id { get; }

    public AiTaskDefinition Definition { get; }

    public AiTaskSnapshot Current => Volatile.Read(ref _current);

    public event EventHandler<AiTaskSnapshot>? Changed;

    public Task<AiTaskSnapshot> Completion => _completion.Task;

    public void Cancel()
    {
        try
        {
            _cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 任務已經結束
        }
    }

    public void ReportSourceChanged() => Interlocked.Exchange(ref _sourceChanged, 1);

    /// <summary>釋放取消的來源；任務結束時自動呼叫。</summary>
    public void Dispose() => _cancellation.Dispose();

    /// <summary>執行到結束；不會擲出例外。</summary>
    public async Task RunAsync()
    {
        CancellationToken token = _cancellation.Token;
        try
        {
            if (Preflight() is { } failure)
            {
                await FinishAsync(AiTaskState.Failed, [failure], [], null).ConfigureAwait(false);
                return;
            }

            AiCallTarget target = _target!;
            (AiConsentAllowance? allowance, AiFailure? consentFailure) = await _consent.EnsureAsync(target, Definition.Content, token).ConfigureAwait(false);
            if (consentFailure is not null)
            {
                await FinishAsync(AiTaskState.Failed, [consentFailure], [], null).ConfigureAwait(false);
                return;
            }

            var outcomes = new List<RequestOutcome>();
            AiFailure? stop = null;
            for (int i = 0; i < Definition.Segments.Count; i++)
            {
                AiTaskSegment segment = Definition.Segments[i];
                RequestOutcome outcome = stop is null
                    ? await RunRequestAsync(target, allowance, segment.Request, segment.Validator, i, token).ConfigureAwait(false)
                    : RequestOutcome.NotSent(stop);
                outcomes.Add(outcome);
                SetSegment(i, outcome.Usable ? AiSegmentState.Done : AiSegmentState.Failed);
                if (stop is null && outcome is { Usable: false, Failure: { } halted } && AiTaskStates.CanFailWhileQueued(halted.Reason))
                {
                    // 設定、金鑰、同意或預算的問題：之後的段落也一定不能送出
                    stop = halted;
                }
            }

            await ConcludeAsync(target, allowance, outcomes, stop, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            await FinishAsync(AiTaskState.Cancelled, [], [], AiCancelReason.User).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // 任務一定要結束並帶原因；非預期的例外記錄後以失敗結束
        catch (Exception exception)
#pragma warning restore CA1031
        {
            TaskCrashed(_logger, exception, Id.Value);
            await FinishAsync(AiTaskState.Failed, [new AiFailure(AiFailureReason.InvalidResponse)], [], null).ConfigureAwait(false);
        }
    }

    /// <summary>建立時就命中快取：直接以完成結束（不經過轉移）。</summary>
    public void CompleteFromCache(AiCachedResult cached)
    {
        AiTaskSnapshot snapshot = Current with
        {
            State = AiTaskState.Completed,
            Text = cached.Text,
            Segments = [.. Definition.Segments.Select(s => new AiSegmentSnapshot(s.Id, AiSegmentState.Done, string.Empty))],
            Model = new AiTaskModel(cached.Model, cached.ModelVersion, _target?.Profile.ModelId ?? string.Empty, cached.ModelDisplayName, cached.ResponseModel),
            Cached = new AiCachedResultInfo(cached.CreatedAt, cached.ModelDisplayName, cached.ResponseModel, cached.Usage),
            FinishedAt = Current.CreatedAt,
        };
        Volatile.Write(ref _current, snapshot);
        Dispose();
        _completion.TrySetResult(snapshot);
    }

    private AiFailure? Preflight()
    {
        if (_target is null)
        {
            return new AiFailure(AiFailureReason.NotConfigured);
        }

        AiModelCapabilities required = Definition.RequiredCapabilities;
        if (Definition.Segments.Any(s => s.Request.Tools.Count > 0))
        {
            required |= AiModelCapabilities.ToolUse;
        }

        AiModelCapabilities missing = required & ~_target.Profile.Capabilities;
        if (missing != AiModelCapabilities.None)
        {
            return new AiFailure(AiFailureReason.CapabilityMissing) { MissingCapabilities = missing };
        }

        return _executor.CheckCurrent(_target, allowance: null, requireConsent: false, out AiProviderSettings? current)
            ?? _executor.ReadKey(current!, out _);
    }

    private async Task<RequestOutcome> RunRequestAsync(
        AiCallTarget target,
        AiConsentAllowance? allowance,
        AiModelRequest request,
        AiOutputValidator? validator,
        int segment,
        CancellationToken token)
    {
        var observer = new Observer(this, segment);
        AiCallOutcome outcome = await _executor
            .ExecuteAsync(target, allowance, requireConsent: true, request, target.Profile.MaxOutputTokens, observer, allowRetry: true, token)
            .ConfigureAwait(false);
        if (validator is not null && outcome.Completion is { Reason: AiFinishReason.EndTurn } completed && Validate(validator, outcome.Text) is { } error)
        {
            var corrected = request with
            {
                Messages = [.. request.Messages, completed.AssistantMessage, AiMessage.User(CorrectionPrefix + error + CorrectionSuffix)],
            };
            observer.ResetText();
            outcome = await _executor
                .ExecuteAsync(target, allowance, requireConsent: true, corrected, target.Profile.MaxOutputTokens, observer, allowRetry: true, token)
                .ConfigureAwait(false);
            if (outcome.Completion is { Reason: AiFinishReason.EndTurn } && Validate(validator, outcome.Text) is not null)
            {
                return RequestOutcome.Failed(new AiFailure(AiFailureReason.InvalidResponse), outcome.Text, outcome.Completion.Reason);
            }
        }

        return Classify(outcome);
    }

    private static RequestOutcome Classify(AiCallOutcome outcome)
    {
        if (outcome.Completion is { } completion)
        {
            return completion.Reason switch
            {
                AiFinishReason.EndTurn or AiFinishReason.ToolUse => new RequestOutcome(outcome.Text, true, true, completion.Reason, null, null),
                AiFinishReason.MaxTokens => new RequestOutcome(outcome.Text, true, false, completion.Reason, null, new AiTaskGap(AiGapKind.OutputTruncated)),
                AiFinishReason.Refusal => RequestOutcome.Failed(new AiFailure(AiFailureReason.Refusal) { RefusalCategory = completion.RefusalCategory }, outcome.Text, completion.Reason),
                AiFinishReason.ContentFilter => RequestOutcome.Failed(
                    new AiFailure(AiFailureReason.Refusal) { RefusalCategory = AiFailure.ContentFilterCategory }, outcome.Text, completion.Reason),
                _ => new RequestOutcome(outcome.Text, true, false, completion.Reason, null, new AiTaskGap(AiGapKind.UnknownFinish)),
            };
        }

        if (outcome.HadOutput)
        {
            // 已有輸出之後中斷：逾時、錯誤，或串流沒有結束訊號就結束了
            return new RequestOutcome(outcome.Text, true, false, null, outcome.Failure, new AiTaskGap(AiGapKind.Interrupted) { Failure = outcome.Failure });
        }

        return RequestOutcome.Failed(outcome.Failure ?? new AiFailure(AiFailureReason.InvalidResponse), outcome.Text, null);
    }

    private async Task ConcludeAsync(AiCallTarget target, AiConsentAllowance? allowance, List<RequestOutcome> outcomes, AiFailure? stop, CancellationToken token)
    {
        var gaps = new List<AiTaskGap>();
        bool anyUsable = outcomes.Any(o => o.Usable);
        for (int i = 0; i < outcomes.Count; i++)
        {
            string id = Definition.Segments[i].Id;
            if (outcomes[i].Gap is { } gap)
            {
                gaps.Add(gap with { Segment = id });
            }
            else if (!outcomes[i].Usable && anyUsable)
            {
                gaps.Add(new AiTaskGap(AiGapKind.SegmentFailed) { Segment = id, Failure = outcomes[i].Failure });
            }
        }

        if (!anyUsable)
        {
            await FinishAsync(AiTaskState.Failed, Distinct(outcomes.Select(o => o.Failure).OfType<AiFailure>()), gaps, null).ConfigureAwait(false);
            return;
        }

        if (Definition.Combine is { } combine)
        {
            RequestOutcome combined;
            if (stop is not null)
            {
                combined = RequestOutcome.NotSent(stop);
            }
            else
            {
                AiCombineRequest? request = null;
                try
                {
                    request = combine([.. outcomes.Select((o, i) => new AiSegmentResult(Definition.Segments[i].Id, o.Text, o.Succeeded, o.Finish, o.Failure))]);
                }
#pragma warning disable CA1031 // 彙整的函式解析各段落的輸出；它的失敗等於輸出的格式不對
                catch (Exception exception)
#pragma warning restore CA1031
                {
                    CombineFailed(_logger, exception.GetType().Name, Id.Value);
                }

                combined = request is null
                    ? RequestOutcome.NotSent(new AiFailure(AiFailureReason.InvalidResponse))
                    : await RunRequestAsync(target, allowance, request.Request, request.Validator, segment: -1, token).ConfigureAwait(false);
            }

            if (!combined.Usable)
            {
                await FinishAsync(AiTaskState.Failed, [combined.Failure!], gaps, null).ConfigureAwait(false);
                return;
            }

            if (combined.Gap is { } combineGap)
            {
                gaps.Add(combineGap);
            }
        }

        gaps.AddRange(Definition.SourceGaps.Select(source => new AiTaskGap(AiGapKind.SourceGap) { Source = source }));
        await FinishAsync(gaps.Count == 0 ? AiTaskState.Completed : AiTaskState.Incomplete, [], gaps, null).ConfigureAwait(false);
    }

    private async Task FinishAsync(AiTaskState state, List<AiFailure> failures, List<AiTaskGap> gaps, AiCancelReason? cancel)
    {
        if (state is AiTaskState.Completed or AiTaskState.Incomplete && Volatile.Read(ref _sourceChanged) == 1)
        {
            gaps.Add(new AiTaskGap(AiGapKind.SourceChanged));
            state = AiTaskState.Incomplete;
        }

        AiTaskSnapshot before = Current;
        if (!AiTaskStates.CanTransition(before.State, state))
        {
            // 防禦：不允許的轉移只會是程式錯誤；以失敗（排隊與執行中都允許）結束，而不是留下不一致的狀態
            InvalidTransition(_logger, Id.Value, before.State, state);
            state = AiTaskState.Failed;
            failures = failures.Count == 0 ? [new AiFailure(AiFailureReason.InvalidResponse)] : failures;
        }

        DateTimeOffset finishedAt = _time.GetUtcNow();
        AiTaskSnapshot final;
        lock (_gate)
        {
            final = _current with
            {
                State = state,
                Text = CurrentText(),
                Segments = SegmentSnapshots(),
                Failures = failures,
                Gaps = gaps,
                CancelReason = cancel,
                FinishedAt = finishedAt,
            };
        }

        AiResultWrite? result = null;
        if (state == AiTaskState.Completed && _cacheKey is not null && _target is not null)
        {
            result = new AiResultWrite(
                _cacheKey,
                Definition.Action,
                Definition.Account,
                final.Text,
                _target.Provider.Id,
                _target.Profile.Id,
                _target.Profile.Version,
                _target.Profile.DisplayName,
                final.Model?.ResponseModel,
                final.Usage,
                finishedAt,
                AiCacheKey.SourceMessages(Definition.Source));
        }

        try
        {
            await _store.FinishTaskAsync(Id, Definition.Priority, state, AiTaskRecords.Reasons(failures, gaps, cancel), finishedAt, result).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // 結果仍然交給使用者；寫不進資料庫的只是紀錄與快取
        catch (Exception exception)
#pragma warning restore CA1031
        {
            TaskNotRecorded(_logger, exception, Id.Value);
        }

        Publish(final);
        if (_logger.IsEnabled(LogLevel.Information))
        {
            long elapsed = (long)(finishedAt - final.CreatedAt).TotalMilliseconds;
            string action = AiCodes.Action(Definition.Action);
            TaskFinished(_logger, Id.Value, action, state, elapsed, final.Usage.InputTokens, final.Usage.OutputTokens);
        }

        Dispose();
        _completion.TrySetResult(final);
    }

    private async ValueTask MarkRunningAsync()
    {
        if (Current.State != AiTaskState.Queued)
        {
            return;
        }

        DateTimeOffset now = _time.GetUtcNow();
        try
        {
            await _store.MarkRunningAsync(Id, Definition.Priority, now).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // 狀態寫不進資料庫不影響執行；結束時會再寫一次
        catch (Exception exception)
#pragma warning restore CA1031
        {
            TaskNotRecorded(_logger, exception, Id.Value);
        }

        Update(snapshot => snapshot with { State = AiTaskState.Running, StartedAt = now });
    }

    private void Update(Func<AiTaskSnapshot, AiTaskSnapshot> change)
    {
        AiTaskSnapshot next;
        lock (_gate)
        {
            next = change(_current);
            Volatile.Write(ref _current, next);
        }

        Raise(next);
    }

    private void Publish(AiTaskSnapshot snapshot)
    {
        Volatile.Write(ref _current, snapshot);
        Raise(snapshot);
    }

    private void Raise(AiTaskSnapshot snapshot)
    {
        try
        {
            Changed?.Invoke(this, snapshot);
        }
#pragma warning disable CA1031 // 訂閱者的錯誤不能中斷任務
        catch (Exception exception)
#pragma warning restore CA1031
        {
            SubscriberFailed(_logger, exception, Id.Value);
        }
    }

    private void SetSegment(int index, AiSegmentState state) => Update(snapshot =>
    {
        _segmentStates[index] = state;
        return snapshot with { Segments = SegmentSnapshots() };
    });

    /// <summary>在鎖中呼叫。</summary>
    private string CurrentText() =>
        Definition.Combine is not null
            ? _combineText.ToString()
            : string.Join("\n\n", _segmentTexts.Select(t => t.ToString()).Where(t => t.Length > 0));

    /// <summary>在鎖中呼叫。</summary>
    private AiSegmentSnapshot[] SegmentSnapshots() =>
        [.. Definition.Segments.Select((s, i) => new AiSegmentSnapshot(s.Id, _segmentStates[i], _segmentTexts[i].ToString()))];

    private static string? Validate(AiOutputValidator validator, string output)
    {
        try
        {
            return validator(output);
        }
#pragma warning disable CA1031 // 驗證擲出例外等於輸出不合格
        catch (Exception)
#pragma warning restore CA1031
        {
            return "The output could not be validated.";
        }
    }

    private static List<AiFailure> Distinct(IEnumerable<AiFailure> failures) => [.. failures.Distinct()];

    [LoggerMessage(Level = LogLevel.Information, Message = "AI task {Task} ({Action}) finished as {State} after {ElapsedMs} ms, {InputTokens} input and {OutputTokens} output tokens")]
    private static partial void TaskFinished(ILogger logger, long task, string action, AiTaskState state, long elapsedMs, long? inputTokens, long? outputTokens);

    [LoggerMessage(Level = LogLevel.Error, Message = "AI task {Task} stopped on an unexpected error")]
    private static partial void TaskCrashed(ILogger logger, Exception exception, long task);

    [LoggerMessage(Level = LogLevel.Error, Message = "The state of AI task {Task} could not be recorded")]
    private static partial void TaskNotRecorded(ILogger logger, Exception exception, long task);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A subscriber of AI task {Task} raised an exception")]
    private static partial void SubscriberFailed(ILogger logger, Exception exception, long task);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The combining function of AI task {Task} raised {ExceptionType}")]
    private static partial void CombineFailed(ILogger logger, string exceptionType, long task);

    [LoggerMessage(Level = LogLevel.Error, Message = "AI task {Task} attempted a transition from {From} to {To}; it ends as failed")]
    private static partial void InvalidTransition(ILogger logger, long task, AiTaskState from, AiTaskState to);

    /// <summary>一個請求（段落或彙整）的結果。</summary>
    /// <param name="Text">輸出的文字。</param>
    /// <param name="Usable">有可用的結果（可能有缺口）。</param>
    /// <param name="Succeeded">正常結束且通過驗證。</param>
    /// <param name="Finish">結束原因。</param>
    /// <param name="Failure">失敗或中斷的原因。</param>
    /// <param name="Gap">結果的缺口。</param>
    private sealed record RequestOutcome(string Text, bool Usable, bool Succeeded, AiFinishReason? Finish, AiFailure? Failure, AiTaskGap? Gap)
    {
        public static RequestOutcome Failed(AiFailure failure, string text, AiFinishReason? finish) => new(text, false, false, finish, failure, null);

        public static RequestOutcome NotSent(AiFailure failure) => new(string.Empty, false, false, null, failure, null);
    }

    /// <summary>一個請求的觀察者：文字寫進段落（或彙整）的緩衝並發布快照，用量加進合計。</summary>
    private sealed class Observer(AiTaskRun owner, int segment) : IAiCallObserver
    {
        private StringBuilder Buffer => segment < 0 ? owner._combineText : owner._segmentTexts[segment];

        public async ValueTask OnSendingAsync()
        {
            await owner.MarkRunningAsync().ConfigureAwait(false);
            if (segment >= 0 && owner._segmentStates[segment] == AiSegmentState.Pending)
            {
                owner.SetSegment(segment, AiSegmentState.Running);
            }
        }

        public void OnEvent(AiStreamEvent streamEvent)
        {
            switch (streamEvent)
            {
                case AiTextDelta delta:
                    owner.Update(snapshot =>
                    {
                        Buffer.Append(delta.Text);
                        return snapshot with { Text = owner.CurrentText(), Segments = owner.SegmentSnapshots() };
                    });
                    break;
                case AiResponseCompleted { ResponseModel: { } responseModel }:
                    owner.Update(snapshot => snapshot with { Model = snapshot.Model! with { ResponseModel = responseModel } });
                    break;
            }
        }

        public void OnCharged(AiCallCharge charge) =>
            owner.Update(snapshot => snapshot with { Usage = snapshot.Usage.Add(charge.Totals) });

        public void ResetText() =>
            owner.Update(snapshot =>
            {
                Buffer.Clear();
                return snapshot with { Text = owner.CurrentText(), Segments = owner.SegmentSnapshots() };
            });
    }
}
