using System.Globalization;
using System.Text;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Ai.Triage;
using MailDesk.Core.Mailbox;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Ai.Triage;

/// <summary>
/// <see cref="IDailyBriefing"/> 的實作：以今天智慧整理已有的重點（最新的 <see cref="SmartTriageLimits.MaxBriefingHighlights"/> 則）
/// 組成一個請求。每則重點放在自己的 <c>&lt;data&gt;</c> 圍欄（重點是由郵件產生的文字，同樣不可信），只附「可能需要處理」；
/// 不送內文、寄件者與主旨。沒有郵件來源，所以不寫入結果快取。
/// </summary>
public sealed partial class DailyBriefingService : IDailyBriefing
{
    private readonly IAiGateway _gateway;
    private readonly SmartTriageStore _store;
    private readonly ILogger<DailyBriefingService> _logger;

    /// <param name="gateway">AI 閘道。</param>
    /// <param name="store">智慧整理的資料表（今天的重點）。</param>
    /// <param name="logger">日誌：只記錄重點的數量。</param>
    public DailyBriefingService(IAiGateway gateway, SmartTriageStore store, ILogger<DailyBriefingService> logger)
    {
        ArgumentNullException.ThrowIfNull(gateway);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(logger);
        _gateway = gateway;
        _store = store;
        _logger = logger;
    }

    public async Task<DailyBriefingRequest> PrepareAsync(AiOutputLanguage language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(language);
        AiEndpointDescription endpoint = _gateway.DescribeEndpoint(AiAction.DailyBriefing)
            ?? throw new AiGatewayException(new AiFailure(AiFailureReason.NotConfigured));
        IReadOnlyList<(MessageId Message, string Gist, AiNeedsAction NeedsAction, DateTimeOffset ProcessedAt)> highlights =
            await _store.HighlightsTodayAsync(SmartTriageLimits.MaxBriefingHighlights, cancellationToken).ConfigureAwait(false);
        if (highlights.Count == 0)
        {
            throw new DailyBriefingException(DailyBriefingProblem.NoHighlights);
        }

        var data = new StringBuilder();
        for (int i = 0; i < highlights.Count; i++)
        {
            string needs = highlights[i].NeedsAction switch
            {
                AiNeedsAction.Yes => "yes",
                AiNeedsAction.No => "no",
                _ => "unclear",
            };
            AiDataFence.AppendFence(
                data,
                AiDataFence.Data,
                "h" + (i + 1).ToString(CultureInfo.InvariantCulture),
                "needsAction: " + needs + "\ngist: " + highlights[i].Gist);
        }

        var definition = new AiTaskDefinition
        {
            Action = AiAction.DailyBriefing,
            Priority = AiPriority.Interactive,
            Source = AiTaskSource.None,
            Model = endpoint.Model,
            PromptVersion = SmartTriagePrompts.BriefingVersion,
            OutputOptions = "lang=" + language.Tag,
            Content = AiOutboundContent.Highlights,
            Segments =
            [
                new AiTaskSegment(
                    "briefing",
                    new AiModelRequest
                    {
                        Instructions = SmartTriagePrompts.BriefingInstructions(language),
                        Messages = [AiMessage.User(SmartTriagePrompts.BriefingPreface(highlights.Count) + "\n" + data)],
                    }),
            ],
            ReadCache = false,
        };
        (DateOnly day, _, _) = _store.Today();
        Prepared(_logger, highlights.Count);
        return new DailyBriefingRequest
        {
            Day = day,
            Highlights = highlights.Count,
            Language = language,
            Definition = definition,
            Preview = AiRequestPreview.For(endpoint, definition),
        };
    }

    public Task<IAiTask> StartAsync(DailyBriefingRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return _gateway.StartTaskAsync(request.Definition, cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Daily briefing prepared from {Count} highlight(s)")]
    private static partial void Prepared(ILogger logger, int count);
}
