using System.Globalization;
using System.Text;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Custom;
using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Ai.Inputs;
using MailDesk.Infrastructure.Ai.PostProcessing;
using MailDesk.Infrastructure.Ai.Prompts;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Ai.Custom;

/// <summary>
/// <see cref="IAiCustomActionService"/> 的實作。準備的方式與閱讀助手相同：向閘道取得「自訂動作」的端點與模型、以閱讀的輸入建構讀取郵件、
/// 依預算分段、組成每段的請求（固定指令；使用者訊息中依序是使用者的指示、資料的說明與圍欄中的資料）與彙整的函式，得到任務定義與它的預覽。
/// </summary>
/// <remarks>
/// <para>
/// 這個型別只參考閘道與輸入的建構：沒有工具、提案、存取政策或任何會造成副作用的服務。請求的 <see cref="AiModelRequest.Tools"/> 一律是空的，
/// 任務也不要求工具呼叫的能力。
/// </para>
/// <para>
/// 快取鍵的輸出選項是 <c>scope=…;lang=…;effort=…</c>：範圍的種類、預設的輸出語言與送出的推理強度；提示詞的版本另含使用者指示的雜湊
/// （<see cref="AiCustomActionPrompts.Version"/>）。自訂動作的名稱與識別碼不在鍵中：指示與輸出類型相同的兩個自訂動作共用結果。
/// </para>
/// </remarks>
public sealed partial class AiCustomActionService : IAiCustomActionService
{
    // 圍欄標籤、換行與說明行等估計之外的餘裕
    private const long Overhead = 256;

    private readonly IAiGateway _gateway;
    private readonly AiReadingInputBuilder _inputs;
    private readonly ILogger<AiCustomActionService> _logger;

    /// <param name="gateway">AI 閘道。</param>
    /// <param name="inputs">閱讀的輸入建構（原文、圍欄與下載的等待）。</param>
    /// <param name="logger">日誌：只記錄自訂動作的識別碼、範圍的種類與數量，不記錄名稱、指示與任何內容。</param>
    public AiCustomActionService(IAiGateway gateway, AiReadingInputBuilder inputs, ILogger<AiCustomActionService> logger)
    {
        ArgumentNullException.ThrowIfNull(gateway);
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(logger);
        _gateway = gateway;
        _inputs = inputs;
        _logger = logger;
    }

    public async Task<AiReadingRequest> PrepareAsync(AiCustomAction action, AiReadingScope scope, AiReadingOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(options);
        if (!action.AppliesTo(AiCustomActionRules.ScopeOf(scope.Kind)))
        {
            throw new ArgumentException("The custom action does not apply to this scope.", nameof(scope));
        }

        AiEndpointDescription endpoint = Endpoint(options.Model ?? action.Model);
        AiReadingInput input = await _inputs.BuildAsync(scope, textOnly: false, download: true, cancellationToken).ConfigureAwait(false);

        AiOutputLanguage language = options.Language;
        string instructions = AiCustomActionPrompts.Instructions(action.Output, draft: false, language, endpoint.Capabilities);
        string userBlock = AiCustomActionPrompts.UserInstructions(action.Instructions);
        AiOutputFormat format = AiCustomActionPrompts.OutputFormat(action.Output, endpoint.Capabilities);
        AiOutputValidator? validator = AiCustomActionPrompts.Validator(action.Output);

        long fixedCost = AiTokenEstimator.Estimate(new AiModelRequest { Instructions = instructions, Messages = [AiMessage.User(userBlock)], Output = format })
            + AiTokenEstimator.Estimate(AiReadingPrompts.DataPreface(AiReadingScopeKind.Thread, 99, 99))
            + Overhead;
        long budget = (long)endpoint.ContextWindow - endpoint.MaxOutputTokens - fixedCost;

        // 建議回覆只需要最近的往來，而且只能是一個 JSON 物件：只送放得下的最近郵件，不分段
        IReadOnlyList<AiInputMessage> sent = input.Messages;
        IReadOnlyList<MessageId> omitted = [];
        if (action.Output == AiCustomActionOutput.ReplySuggestions)
        {
            (sent, omitted) = AiInputSegmenter.KeepLatest(sent, budget);
        }

        IReadOnlyList<AiInputPart> parts = AiInputSegmenter.Split(sent, budget);
        AiTaskSegment[] segments = [.. parts.Select((part, index) => new AiTaskSegment(
            part.Id,
            Request(instructions, userBlock, AiReadingPrompts.DataPreface(scope.Kind, index + 1, parts.Count), part.Data, format),
            validator))];

        var gaps = new List<AiSourceGap>();
        if (input.MissingBodies.Count > 0)
        {
            gaps.Add(new AiSourceGap(AiSourceGapKind.MissingBody, input.MissingBodies));
        }

        if (omitted.Count > 0)
        {
            gaps.Add(new AiSourceGap(AiSourceGapKind.InputTruncated, omitted));
        }

        var definition = new AiTaskDefinition
        {
            Action = AiAction.CustomAction,
            Priority = AiPriority.Interactive,
            Account = input.Account,
            Source = input.TaskSource(sent),
            Model = endpoint.Model,
            PromptVersion = AiCustomActionPrompts.Version(action.Output, action.Instructions),
            OutputOptions = OutputOptions(ScopeName(scope.Kind), language, endpoint.Effort),
            Content = AiOutboundContent.MessageText | AiOutboundContent.UserText
                | (scope.Kind == AiReadingScopeKind.Selection ? AiOutboundContent.Selection : AiOutboundContent.None),
            Segments = segments,
            Combine = parts.Count > 1 && action.Output == AiCustomActionOutput.Text ? Combiner(language, userBlock) : null,
            SourceGaps = gaps,
            ReadCache = options.ReadCache,
        };

        Prepared(_logger, action.Id.Value, scope.Kind, sent.Count, input.MissingBodies.Count, omitted.Count, segments.Length);
        return new AiReadingRequest
        {
            Action = AiAction.CustomAction,
            Scope = scope,
            Language = language,
            Sources = [.. sent.Select(message => message.ToSource())],
            MissingBodies = input.MissingBodies,
            OmittedForLength = omitted,
            ThreadMessages = input.ThreadMessages,
            Definition = definition,
            Preview = AiRequestPreview.For(endpoint, definition),
        };
    }

    public AiCustomDraftRequest PrepareForDraft(AiCustomAction action, AiCustomDraftInput input, AiOutputLanguage language, AiModelProfileId? model = null)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(language);
        if (!action.AppliesTo(AiCustomActionScopes.Draft))
        {
            throw new ArgumentException("The custom action does not apply to drafts.", nameof(action));
        }

        string text = (input.Text ?? string.Empty).ReplaceLineEndings("\n").Trim();
        if (text.Length == 0)
        {
            throw new ArgumentException("The draft text is empty.", nameof(input));
        }

        AiEndpointDescription endpoint = Endpoint(model ?? action.Model);
        var definition = new AiTaskDefinition
        {
            Action = AiAction.CustomAction,
            Priority = AiPriority.Interactive,
            Account = input.Account,
            Source = AiTaskSource.FromDraft(input.Draft, input.Revision, input.IsSelection ? AiReadingInput.Hash(text) : null),
            Model = endpoint.Model,
            PromptVersion = AiCustomActionPrompts.Version(action.Output, action.Instructions),
            OutputOptions = OutputOptions("draft", language, endpoint.Effort),
            Content = AiOutboundContent.Draft | AiOutboundContent.UserText,
            Segments = [DraftSegment(action.Output, action.Instructions, language, endpoint, input.IsSelection, text)],
        };

        DraftPrepared(_logger, action.Id.Value, input.Draft.Value, input.IsSelection);
        return new AiCustomDraftRequest
        {
            Action = action,
            Input = input,
            Definition = definition,
            Preview = AiRequestPreview.For(endpoint, definition),
        };
    }

    public Task<IAiTask> StartAsync(AiCustomDraftRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return _gateway.StartTaskAsync(request.Definition, cancellationToken);
    }

    public AiThreadAnswer? ParseText(AiReadingRequest request, AiTaskSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(snapshot);
        return request.Action == AiAction.CustomAction
            ? AiReadingResultParser.Answer(request, snapshot.Text)
            : throw new ArgumentException("The request is not a custom action request.", nameof(request));
    }

    public AiReplySuggestionsResult? ParseReplies(AiTaskSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return AiReadingResultParser.Replies(snapshot.Text);
    }

    public string? ParseDraftText(AiTaskSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return string.IsNullOrWhiteSpace(snapshot.Text) ? null : snapshot.Text.Trim();
    }

    public AiRequestPreview? PreviewTemplate(AiCustomActionDraft draft, AiCustomActionScopes scope, AiOutputLanguage language, string placeholder)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(language);
        ArgumentNullException.ThrowIfNull(placeholder);
        if (scope is not (AiCustomActionScopes.Message or AiCustomActionScopes.Thread or AiCustomActionScopes.Selection or AiCustomActionScopes.Draft))
        {
            throw new ArgumentException("The preview needs exactly one scope.", nameof(scope));
        }

        AiCustomActionDraft normalized = AiCustomActionRules.Normalize(draft);
        if (_gateway.DescribeEndpoint(AiAction.CustomAction, normalized.Model) is not { } endpoint)
        {
            return null;
        }

        AiTaskSegment segment;
        if (scope == AiCustomActionScopes.Draft)
        {
            segment = DraftSegment(normalized.Output, normalized.Instructions, language, endpoint, selection: false, placeholder);
        }
        else
        {
            AiReadingScopeKind kind = scope switch
            {
                AiCustomActionScopes.Message => AiReadingScopeKind.Message,
                AiCustomActionScopes.Selection => AiReadingScopeKind.Selection,
                _ => AiReadingScopeKind.Thread,
            };
            string data = AiDataFence.Wrap(kind == AiReadingScopeKind.Selection ? AiDataFence.Selection : AiDataFence.Email, "m1", placeholder);
            AiModelRequest request = Request(
                AiCustomActionPrompts.Instructions(normalized.Output, draft: false, language, endpoint.Capabilities),
                AiCustomActionPrompts.UserInstructions(normalized.Instructions),
                AiReadingPrompts.DataPreface(kind, 1, 1),
                data,
                AiCustomActionPrompts.OutputFormat(normalized.Output, endpoint.Capabilities));
            segment = new AiTaskSegment("m1", request, AiCustomActionPrompts.Validator(normalized.Output));
        }

        var definition = new AiTaskDefinition
        {
            Action = AiAction.CustomAction,
            Source = AiTaskSource.None,
            Model = endpoint.Model,
            PromptVersion = AiCustomActionPrompts.Version(normalized.Output, normalized.Instructions),
            Segments = [segment],
        };
        return AiRequestPreview.For(endpoint, definition);
    }

    /// <summary>一個請求：固定指令，以及依序是使用者的指示、資料的說明與資料的使用者訊息；沒有任何工具。</summary>
    private static AiModelRequest Request(string instructions, string userBlock, string preface, string data, AiOutputFormat format) => new()
    {
        Instructions = instructions,
        Messages = [AiMessage.User(userBlock + "\n\n" + preface + "\n" + data)],
        Output = format,
    };

    private static AiTaskSegment DraftSegment(AiCustomActionOutput output, string instructions, AiOutputLanguage language, AiEndpointDescription endpoint, bool selection, string text) =>
        new(
            "draft",
            Request(
                AiCustomActionPrompts.Instructions(output, draft: true, language, endpoint.Capabilities),
                AiCustomActionPrompts.UserInstructions(instructions),
                AiCustomActionPrompts.DraftPreface(selection),
                AiDataFence.Wrap(AiDataFence.Draft, null, text),
                AiCustomActionPrompts.OutputFormat(output, endpoint.Capabilities)),
            AiCustomActionPrompts.Validator(output));

    private AiEndpointDescription Endpoint(AiModelProfileId? model) =>
        _gateway.DescribeEndpoint(AiAction.CustomAction, model) ?? throw new AiGatewayException(new AiFailure(AiFailureReason.NotConfigured));

    /// <summary>
    /// 文字輸出的彙整：只取有文字的段落，各放進一個 <c>&lt;data&gt;</c> 圍欄，前面同樣是使用者的指示；一段都沒有時擲出例外
    /// （閘道以「回應格式錯誤」結束）。
    /// </summary>
    private static Func<IReadOnlyList<AiSegmentResult>, AiCombineRequest> Combiner(AiOutputLanguage language, string userBlock) => results =>
    {
        List<AiSegmentResult> usable = [.. results.Where(r => r.Text.Trim().Length > 0)];
        if (usable.Count == 0)
        {
            throw new InvalidOperationException("No part produced a usable result.");
        }

        var data = new StringBuilder();
        for (int i = 0; i < usable.Count; i++)
        {
            AiDataFence.AppendFence(data, AiDataFence.Data, "part" + (i + 1).ToString(CultureInfo.InvariantCulture), usable[i].Text.Trim());
        }

        return new AiCombineRequest(Request(AiCustomActionPrompts.CombineInstructions(language), userBlock, AiReadingPrompts.CombinePreface(usable.Count), data.ToString(), AiOutputFormat.Text));
    };

    private static string ScopeName(AiReadingScopeKind scope) => scope switch
    {
        AiReadingScopeKind.Thread => "thread",
        AiReadingScopeKind.Selection => "selection",
        _ => "message",
    };

    /// <summary>輸出選項的固定文字（快取鍵的一部分）。</summary>
    private static string OutputOptions(string scope, AiOutputLanguage language, AiEffort? effort) =>
        "scope=" + scope
        + ";lang=" + language.Tag
        + ";effort=" + effort switch
        {
            AiEffort.Low => "low",
            AiEffort.Medium => "medium",
            AiEffort.High => "high",
            AiEffort.ExtraHigh => "xhigh",
            AiEffort.Max => "max",
            _ => "none",
        };

    [LoggerMessage(Level = LogLevel.Information, Message = "AI custom action {CustomAction} prepared for a {Scope} scope: {Messages} message(s) sent, {Missing} without a body, {Omitted} omitted for length, {Segments} segment(s)")]
    private static partial void Prepared(ILogger logger, string customAction, AiReadingScopeKind scope, int messages, int missing, int omitted, int segments);

    [LoggerMessage(Level = LogLevel.Information, Message = "AI custom action {CustomAction} prepared for draft {Draft} (selection: {Selection})")]
    private static partial void DraftPrepared(ILogger logger, string customAction, long draft, bool selection);
}
