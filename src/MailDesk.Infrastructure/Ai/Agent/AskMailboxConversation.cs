using System.Diagnostics;
using System.Globalization;
using System.Text;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Access;
using MailDesk.Core.Ai.Agent;
using MailDesk.Core.Ai.Proposals;
using MailDesk.Core.Mailbox;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Ai.Agent;

/// <summary>
/// 一個「詢問信箱」對話：對話歷史、這次對話中工具回傳過的識別碼，以及代理迴圈本身。
/// </summary>
/// <remarks>
/// <para>
/// 每個問題開一個閘道的工作階段（同意在這時詢問），逐輪以 <see cref="IAiCallSession.CallAsync"/> 送出；工具呼叫依序以
/// <see cref="IMailboxTools.InvokeAsync"/> 執行，同一輪的結果（含錯誤）放在同一則使用者訊息中。模型回傳的助手訊息原樣放回歷史，
/// 所以供應者要求原樣送回的內容（<see cref="AiOpaqueContent"/>）會保留。
/// </para>
/// <para>
/// 歷史在問題結束時才寫入，而且一定維持「使用者、助手」交替、每個工具呼叫都有結果：問題在模型回應之前就停止時不寫入；
/// 停在工具結果之後時，工具結果留到下一個問題的使用者訊息中；停在要求工具的助手訊息之後時（輪數上限、取消），
/// 沒有執行的工具以「沒有執行」的錯誤結果補上，同樣留到下一個問題。中斷而沒有結束事件的那一輪不寫入歷史。
/// </para>
/// <para>這個型別只參考閘道與信箱工具，不參考任何會造成副作用的服務；寫入只能經由工具建立的提案。</para>
/// </remarks>
internal sealed partial class AskMailboxConversation : IAskMailboxConversation
{
    private const string LimitNotRunText = "Not run: the tool call limit for this question was reached.";
    private const string CancelledNotRunText = "Not run: the user cancelled the question.";
    private const string StoppedNotRunText = "Not run: the answer stopped before this tool call could run.";

    private readonly IAiGateway _gateway;
    private readonly IMailboxTools _tools;
    private readonly AskMailboxLimits _limits;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private readonly List<AiMessage> _history = [];
    private readonly HashSet<ThreadId> _threads = [];
    private readonly HashSet<MessageId> _messages = [];
    private List<AiContent> _carried = [];
    private int _asking;

    public AskMailboxConversation(IAiGateway gateway, IMailboxTools tools, AskMailboxLimits limits, ILogger logger)
    {
        _gateway = gateway;
        _tools = tools;
        _limits = limits;
        _logger = logger;
        Origin = new AiProposalOrigin(AiClientKind.Assistant, Guid.NewGuid().ToString("N"), "Ask mailbox");
    }

    public AiProposalOrigin Origin { get; }

    public bool IsAsking => Volatile.Read(ref _asking) == 1;

    public IReadOnlyList<AskMailboxCitation> FindCitations(string text)
    {
        lock (_gate)
        {
            return AskMailboxCitations.Find(text, _threads, _messages);
        }
    }

    public AskMailboxPreview Preview(string question, CultureInfo language)
    {
        ArgumentNullException.ThrowIfNull(question);
        ArgumentNullException.ThrowIfNull(language);
        AiModelRequest request = BuildRequest(AskMailboxInstructions.For(language), [.. Snapshot(), FirstMessage(question)], _tools.GetTools(AiClientKind.Assistant));
        return new AskMailboxPreview(_gateway.DescribeEndpoint(AiAction.AskMailbox), request, AiTokenEstimator.Estimate(request));
    }

    public async Task<AskMailboxAnswer> AskAsync(string question, CultureInfo language, Action<AskMailboxProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(question);
        ArgumentNullException.ThrowIfNull(language);
        if (Interlocked.CompareExchange(ref _asking, 1, 0) != 0)
        {
            throw new InvalidOperationException("A question is already being answered in this conversation.");
        }

        try
        {
            var run = new QuestionRun(this, question, language, progress ?? (_ => { }));
            return await run.ExecuteAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref _asking, 0);
        }
    }

    private static AiModelRequest BuildRequest(string instructions, IReadOnlyList<AiMessage> messages, IReadOnlyList<AiToolDefinition> tools) =>
        new() { Instructions = instructions, Messages = messages, Tools = tools };

    private List<AiMessage> Snapshot()
    {
        lock (_gate)
        {
            return [.. _history];
        }
    }

    /// <summary>問題的使用者訊息：上一個問題留下的工具結果在前，問題在後。</summary>
    private AiMessage FirstMessage(string question)
    {
        lock (_gate)
        {
            return new AiMessage(AiRole.User, [.. _carried, new AiTextContent(question)]);
        }
    }

    private void Remember(MailboxToolResult result)
    {
        lock (_gate)
        {
            _threads.UnionWith(result.Threads);
            _messages.UnionWith(result.Messages);
        }
    }

    /// <summary>把問題的訊息寫入歷史，維持交替與每個工具呼叫都有結果（規則見型別的說明）。</summary>
    private void Commit(List<AiMessage> turn, IReadOnlyList<AiContent> unanswered)
    {
        lock (_gate)
        {
            if (turn.Count <= 1)
            {
                // 模型沒有回應任何東西：問題不留在歷史中，上一個問題留下的工具結果繼續等下一個問題
                return;
            }

            AiMessage last = turn[^1];
            if (last.Role == AiRole.User)
            {
                _history.AddRange(turn.Take(turn.Count - 1));
                _carried = [.. last.Content];
                return;
            }

            _history.AddRange(turn);
            _carried = [.. unanswered];
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Ask mailbox question in session {Session} started with {Tools} tools ({Instructions})")]
    private static partial void QuestionStarted(ILogger logger, string session, int tools, string instructions);

    [LoggerMessage(Level = LogLevel.Information, Message = "Ask mailbox question in session {Session} finished as {State} after {Rounds} rounds and {ToolCalls} tool calls with {InputTokens} input and {OutputTokens} output tokens in {ElapsedMs} ms")]
    private static partial void QuestionFinished(ILogger logger, string session, AiTaskState state, int rounds, int toolCalls, long? inputTokens, long? outputTokens, long elapsedMs);

    [LoggerMessage(Level = LogLevel.Information, Message = "Ask mailbox question in session {Session} stopped at round {Round}: {Gap}")]
    private static partial void QuestionStopped(ILogger logger, string session, int round, AskMailboxGapKind gap);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Ask mailbox question in session {Session} failed at round {Round}: {Reason}")]
    private static partial void QuestionFailed(ILogger logger, string session, int round, AiFailureReason reason);

    /// <summary>一個問題的執行；只在 <see cref="AskAsync"/> 中使用一次。</summary>
    private sealed class QuestionRun(AskMailboxConversation owner, string question, CultureInfo language, Action<AskMailboxProgress> progress)
    {
        private readonly List<AiMessage> _turn = [];
        private readonly List<AskMailboxToolStep> _steps = [];
        private readonly List<AskMailboxGap> _gaps = [];
        private readonly StringBuilder _text = new();
        private readonly List<AiContent> _results = [];
        private List<AiToolCallContent> _pendingCalls = [];
        private IAiCallSession? _session;
        private AiFailure? _failure;
        private string? _responseModel;
        private bool _cancelled;
        private int _round;
        private bool _roundHasText;

        public async Task<AskMailboxAnswer> ExecuteAsync(CancellationToken cancellationToken)
        {
            long started = Stopwatch.GetTimestamp();
            string instructions = AskMailboxInstructions.For(language);
            IReadOnlyList<AiToolDefinition> tools = owner._tools.GetTools(AiClientKind.Assistant);
            QuestionStarted(owner._logger, owner.Origin.SessionId, tools.Count, AskMailboxInstructions.Version);
            _turn.Add(owner.FirstMessage(question));
            try
            {
                await RunAsync(instructions, tools, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                _cancelled = true;
            }

            IReadOnlyList<AiContent> unanswered = Unanswered();
            owner.Commit(_turn, unanswered);
            AskMailboxAnswer answer = Answer();
            long elapsed = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            QuestionFinished(owner._logger, owner.Origin.SessionId, answer.State, answer.Rounds, _steps.Count, answer.Usage.InputTokens, answer.Usage.OutputTokens, elapsed);
            return answer;
        }

        private async Task RunAsync(string instructions, IReadOnlyList<AiToolDefinition> tools, CancellationToken cancellationToken)
        {
            try
            {
                _session = await owner._gateway.OpenSessionAsync(
                    new AiSessionOptions
                    {
                        Action = AiAction.AskMailbox,
                        Priority = AiPriority.Interactive,
                        Content = AiOutboundContent.UserText | AiOutboundContent.MailboxData,
                        RequiredCapabilities = AiModelCapabilities.ToolUse,
                    },
                    cancellationToken).ConfigureAwait(false);
            }
            catch (AiGatewayException exception)
            {
                Fail(exception.Failure);
                return;
            }

            progress(new AskMailboxStarted(_session.Endpoint));
            long consumed = 0;
            int toolRounds = 0;
            while (true)
            {
                AiModelRequest request = BuildRequest(instructions, [.. owner.Snapshot(), .. _turn], tools);
                long estimate = AiTokenEstimator.Estimate(request);
                if (consumed + estimate > owner._limits.MaxInputTokens)
                {
                    Stop(AskMailboxGapKind.TokenLimit);
                    return;
                }

                _round++;
                _roundHasText = false;
                progress(new AskMailboxRoundStarted(_round));
                RoundOutcome outcome = await CallAsync(_session, request, cancellationToken).ConfigureAwait(false);
                consumed += outcome.ReportedInputTokens ?? estimate;
                progress(new AskMailboxUsageUpdated(_session.Usage));

                if (outcome.Failure is { } failure)
                {
                    if (_text.Length > 0)
                    {
                        Stop(AskMailboxGapKind.Interrupted, failure);
                    }
                    else
                    {
                        Fail(failure);
                    }

                    return;
                }

                if (outcome.Completion is not { } completion)
                {
                    Stop(AskMailboxGapKind.Interrupted);
                    return;
                }

                _turn.Add(completion.AssistantMessage);
                _responseModel = completion.ResponseModel ?? _responseModel;
                List<AiToolCallContent> calls = [.. completion.AssistantMessage.Content.OfType<AiToolCallContent>()];
                switch (completion.Reason)
                {
                    case AiFinishReason.Refusal or AiFinishReason.ContentFilter:
                        _pendingCalls = calls;
                        Fail(new AiFailure(AiFailureReason.Refusal)
                        {
                            RefusalCategory = completion.Reason == AiFinishReason.ContentFilter ? AiFailure.ContentFilterCategory : completion.RefusalCategory,
                        });
                        return;
                    case AiFinishReason.MaxTokens:
                        _pendingCalls = calls;
                        Stop(AskMailboxGapKind.OutputTruncated);
                        return;
                    case AiFinishReason.Other when calls.Count == 0:
                        Stop(AskMailboxGapKind.UnknownFinish);
                        return;
                }

                if (calls.Count == 0)
                {
                    return;
                }

                _pendingCalls = calls;
                if (toolRounds >= owner._limits.MaxToolRounds)
                {
                    Stop(AskMailboxGapKind.ToolRoundLimit);
                    return;
                }

                toolRounds++;
                await RunToolsAsync(calls, cancellationToken).ConfigureAwait(false);
                _turn.Add(new AiMessage(AiRole.User, [.. _results]));
                _results.Clear();
                _pendingCalls = [];
            }
        }

        /// <summary>送出一輪並收集事件；文字增量即時轉給介面。</summary>
        private async Task<RoundOutcome> CallAsync(IAiCallSession session, AiModelRequest request, CancellationToken cancellationToken)
        {
            AiResponseCompleted? completion = null;
            long? reported = null;
            try
            {
                await foreach (AiStreamEvent streamEvent in session.CallAsync(request, cancellationToken).ConfigureAwait(false))
                {
                    switch (streamEvent)
                    {
                        case AiTextDelta delta when delta.Text.Length > 0:
                            AddText(delta.Text);
                            break;
                        case AiUsageReported usage:
                            reported = usage.Usage.InputTokens ?? reported;
                            break;
                        case AiResponseCompleted completed:
                            completion = completed;
                            break;
                    }
                }
            }
            catch (AiGatewayException exception)
            {
                return new RoundOutcome(null, reported, exception.Failure);
            }

            return new RoundOutcome(completion, reported, null);
        }

        private void AddText(string text)
        {
            if (!_roundHasText && _text.Length > 0)
            {
                const string Separator = "\n\n";
                _text.Append(Separator);
                progress(new AskMailboxTextAdded(Separator));
            }

            _roundHasText = true;
            _text.Append(text);
            progress(new AskMailboxTextAdded(text));
        }

        /// <summary>依序執行同一輪的工具；結果（含錯誤）收在 <see cref="_results"/>，取消時已執行的結果仍保留。</summary>
        private async Task RunToolsAsync(IReadOnlyList<AiToolCallContent> calls, CancellationToken cancellationToken)
        {
            foreach (AiToolCallContent call in calls)
            {
                cancellationToken.ThrowIfCancellationRequested();
                MailboxToolResult result = await owner._tools.InvokeAsync(owner.Origin, call.ToolName, call.ArgumentsJson, cancellationToken).ConfigureAwait(false);
                owner.Remember(result);
                _results.Add(new AiToolResultContent(call.CallId, result.Text, result.IsError));
                var step = new AskMailboxToolStep(_round, call.ToolName, result.Outcome, result.ItemCount, result.Proposal);
                _steps.Add(step);
                progress(new AskMailboxToolFinished(step));
            }
        }

        /// <summary>助手訊息中要求了、但沒有結果的工具呼叫：已執行的結果加上「沒有執行」的錯誤結果。</summary>
        private List<AiContent> Unanswered()
        {
            if (_pendingCalls.Count == 0)
            {
                return [];
            }

            string reason = _cancelled ? CancelledNotRunText
                : _gaps.Exists(gap => gap.Kind == AskMailboxGapKind.ToolRoundLimit) ? LimitNotRunText
                : StoppedNotRunText;
            HashSet<string> answered = [.. _results.OfType<AiToolResultContent>().Select(result => result.CallId)];
            return
            [
                .. _results,
                .. _pendingCalls.Where(call => !answered.Contains(call.CallId)).Select(call => new AiToolResultContent(call.CallId, reason, IsError: true)),
            ];
        }

        private void Stop(AskMailboxGapKind kind, AiFailure? failure = null)
        {
            _gaps.Add(new AskMailboxGap(kind, failure));
            QuestionStopped(owner._logger, owner.Origin.SessionId, _round, kind);
        }

        private void Fail(AiFailure failure)
        {
            _failure = failure;
            QuestionFailed(owner._logger, owner.Origin.SessionId, _round, failure.Reason);
        }

        private AskMailboxAnswer Answer()
        {
            AiTaskState state = _cancelled ? AiTaskState.Cancelled
                : _failure is not null ? AiTaskState.Failed
                : _gaps.Count > 0 ? AiTaskState.Incomplete
                : AiTaskState.Completed;
            string text = _text.ToString();
            return new AskMailboxAnswer
            {
                State = state,
                Text = text,
                Steps = [.. _steps],
                Gaps = state == AiTaskState.Incomplete ? [.. _gaps] : [],
                Failure = state == AiTaskState.Failed ? _failure : null,
                Usage = _session?.Usage ?? AiUsageTotals.Zero,
                Endpoint = _session?.Endpoint,
                ResponseModel = _responseModel,
                Rounds = _round,
                Citations = owner.FindCitations(text),
            };
        }

        private sealed record RoundOutcome(AiResponseCompleted? Completion, long? ReportedInputTokens, AiFailure? Failure);
    }
}
