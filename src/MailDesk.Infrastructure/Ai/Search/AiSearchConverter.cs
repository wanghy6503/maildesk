using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Ai.Search;
using MailDesk.Infrastructure.Ai.Prompts;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Ai.Search;

/// <summary>
/// <see cref="IAiSearchConverter"/> 的實作：向閘道取得自然語言搜尋的端點與模型，組成一個段落的任務（固定指令、使用者訊息與輸出格式），
/// 段落帶有查詢的驗證，所以模型的查詢不被解析器接受時，閘道附上錯誤再試一次；仍不合格時任務以「回應格式錯誤」失敗，這裡把它說成無法轉換。
/// </summary>
/// <remarks>
/// 任務沒有郵件來源，閘道不查也不寫結果快取；優先級是互動，送出的內容種類是使用者輸入的文字。
/// 日誌只記錄任務的識別碼與結果的種類，不記錄描述、查詢或說明。
/// </remarks>
public sealed partial class AiSearchConverter : IAiSearchConverter
{
    /// <summary>段落的識別。</summary>
    internal const string SegmentId = "query";

    private readonly IAiGateway _gateway;
    private readonly TimeProvider _time;
    private readonly ILogger<AiSearchConverter> _logger;

    /// <param name="gateway">AI 閘道。</param>
    /// <param name="time">今天的日期與當地時區。</param>
    /// <param name="logger">日誌。</param>
    public AiSearchConverter(IAiGateway gateway, TimeProvider time, ILogger<AiSearchConverter> logger)
    {
        ArgumentNullException.ThrowIfNull(gateway);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _gateway = gateway;
        _time = time;
        _logger = logger;
    }

    public AiSearchRequest Prepare(string description, AiOutputLanguage language, AiModelProfileId? model = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentNullException.ThrowIfNull(language);
        AiEndpointDescription endpoint = _gateway.DescribeEndpoint(AiAction.NaturalLanguageSearch, model)
            ?? throw new AiGatewayException(new AiFailure(AiFailureReason.NotConfigured));

        string text = description.Trim();
        DateTimeOffset now = TimeZoneInfo.ConvertTime(_time.GetUtcNow(), _time.LocalTimeZone);
        var today = DateOnly.FromDateTime(now.DateTime);
        var request = new AiModelRequest
        {
            Instructions = AiSearchPrompts.Instructions(language, endpoint.Capabilities),
            Messages = [AiMessage.User(AiSearchPrompts.UserMessage(text, today, now.Offset))],
            Output = AiSearchPrompts.OutputFormat(endpoint.Capabilities),
        };
        var definition = new AiTaskDefinition
        {
            Action = AiAction.NaturalLanguageSearch,
            Priority = AiPriority.Interactive,
            Source = AiTaskSource.None,
            Model = endpoint.Model,
            PromptVersion = AiSearchPrompts.Version,
            OutputOptions = "lang=" + language.Tag + ";effort=" + EffortName(endpoint.Effort),
            Content = AiOutboundContent.UserText,
            Segments = [new AiTaskSegment(SegmentId, request, AiSearchPrompts.Validate)],
            ReadCache = false,
        };

        return new AiSearchRequest
        {
            Description = text,
            Today = today,
            UtcOffset = now.Offset,
            Language = language,
            Definition = definition,
            Preview = AiRequestPreview.For(endpoint, definition),
        };
    }

    public async Task<AiSearchResult> ConvertAsync(AiSearchRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        IAiTask task;
        try
        {
            task = await _gateway.StartTaskAsync(request.Definition, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new AiSearchResult { Outcome = AiSearchOutcome.Cancelled };
        }

        AiTaskSnapshot final;
        using (cancellationToken.Register(task.Cancel))
        {
            final = await task.Completion.ConfigureAwait(false);
        }

        AiSearchResult result = Interpret(final);
        Finished(_logger, task.Id.Value, result.Outcome);
        return result;
    }

    /// <summary>
    /// 把任務的最後狀態轉成結果：完成而且輸出合格是轉換成功；失敗的原因只有「回應格式錯誤」時（輸出兩次都不合格）是無法轉換，
    /// 其他原因是失敗；未完整（截斷、沒有正常結束）在缺口帶有原因時是失敗，否則是無法轉換；已取消是取消。
    /// </summary>
    internal static AiSearchResult Interpret(AiTaskSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        switch (snapshot.State)
        {
            case AiTaskState.Completed when AiSearchPrompts.Output.Parse(snapshot.Text) is { Query: { } text, Explanation: { } explanation }
                && AiSearchPrompts.Parse(text) is { Query: { } query, IsValid: true, Corrections.Count: 0 }:
                return new AiSearchResult { Outcome = AiSearchOutcome.Converted, Query = query, Explanation = explanation.Trim() };
            case AiTaskState.Cancelled:
                return new AiSearchResult { Outcome = AiSearchOutcome.Cancelled };
            case AiTaskState.Failed when snapshot.Failures.Any(failure => failure.Reason != AiFailureReason.InvalidResponse):
                return new AiSearchResult
                {
                    Outcome = AiSearchOutcome.Failed,
                    Failures = [.. snapshot.Failures.Where(failure => failure.Reason != AiFailureReason.InvalidResponse)],
                };
            case AiTaskState.Incomplete when snapshot.Gaps.Select(gap => gap.Failure).OfType<AiFailure>().ToList() is { Count: > 0 } interrupted:
                return new AiSearchResult { Outcome = AiSearchOutcome.Failed, Failures = interrupted };
            default:
                return new AiSearchResult { Outcome = AiSearchOutcome.NotConvertible };
        }
    }

    private static string EffortName(AiEffort? effort) => effort switch
    {
        AiEffort.Low => "low",
        AiEffort.Medium => "medium",
        AiEffort.High => "high",
        AiEffort.ExtraHigh => "xhigh",
        AiEffort.Max => "max",
        _ => "none",
    };

    [LoggerMessage(Level = LogLevel.Information, Message = "Natural language search task {Task} finished as {Outcome}")]
    private static partial void Finished(ILogger logger, long task, AiSearchOutcome outcome);
}
