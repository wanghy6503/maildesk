using System.Text;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Compose;
using MailDesk.Core.Ai.Reading;
using MailDesk.Infrastructure.Ai.Inputs;
using MailDesk.Infrastructure.Ai.Prompts;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Ai.Compose;

/// <summary>
/// <see cref="IAiComposeAssistant"/> 的實作：向閘道取得動作的端點與模型，組成一個段落的任務（固定指令、使用者訊息中的圍欄資料、
/// 輸出格式與驗證），得到任務定義與它的預覽。回覆與轉寄的來源郵件以閱讀助手的輸入建構取得（原文、單封的範圍，缺少的內文等待下載）。
/// </summary>
/// <remarks>
/// <para>
/// 長度：輸入的預算是模型的 context 上限減去輸出上限。放不下時先拿掉來源郵件（結果標示沒有附上、最多未完整）；仍然放不下時擲出
/// <see cref="AiComposeException"/>（太長）。改寫的輸出大約和原文一樣長，原文超過輸出上限時同樣是太長。
/// </para>
/// <para>
/// 任務的來源是草稿與它的修訂（選取時另帶選取文字的 SHA-256），閘道不查也不寫結果快取。日誌只記錄動作、方式、是否附上來源郵件與草稿的識別碼。
/// </para>
/// </remarks>
public sealed partial class AiComposeAssistant : IAiComposeAssistant
{
    /// <summary>段落的識別。</summary>
    internal const string SegmentId = "compose";

    private readonly IAiGateway _gateway;
    private readonly AiReadingInputBuilder _inputs;
    private readonly ILogger<AiComposeAssistant> _logger;

    /// <param name="gateway">AI 閘道。</param>
    /// <param name="inputs">來源郵件的輸入建構（與閱讀助手相同）。</param>
    /// <param name="logger">日誌。</param>
    public AiComposeAssistant(IAiGateway gateway, AiReadingInputBuilder inputs, ILogger<AiComposeAssistant> logger)
    {
        ArgumentNullException.ThrowIfNull(gateway);
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(logger);
        _gateway = gateway;
        _inputs = inputs;
        _logger = logger;
    }

    public async Task<AiComposeRequest> PrepareDraftAsync(AiComposeDraft draft, string instruction, AiComposeTarget target, AiComposeOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentException.ThrowIfNullOrWhiteSpace(instruction);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(options);
        AiEndpointDescription endpoint = Describe(AiAction.Draft, options.Model);
        Source source = await ReadSourceAsync(draft, cancellationToken).ConfigureAwait(false);
        string instructions = AiComposePrompts.DraftInstructions(options.Language, endpoint.Capabilities);
        return Build(
            AiAction.Draft,
            draft,
            endpoint,
            instructions,
            email => AiComposePrompts.DraftMessage(instruction, target.Text, email),
            source,
            target.Text,
            target.IsSelection,
            options,
            style: null,
            translateTo: null,
            content: AiOutboundContent.Draft | AiOutboundContent.UserText | (target.IsSelection ? AiOutboundContent.Selection : AiOutboundContent.None));
    }

    public Task<AiComposeRequest> PrepareRewriteAsync(
        AiComposeDraft draft,
        AiRewriteStyle style,
        AiComposeTarget target,
        AiComposeOptions options,
        AiOutputLanguage? translateTo,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(options);
        if ((style == AiRewriteStyle.Translate) != (translateTo is not null))
        {
            throw new ArgumentException("A translation needs a target language, and only a translation has one.", nameof(translateTo));
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(target.Text))
        {
            throw new AiComposeException(AiComposeProblem.NothingToRewrite);
        }

        AiEndpointDescription endpoint = Describe(AiAction.Rewrite, options.Model);
        if (AiTokenEstimator.Estimate(target.Text) > endpoint.MaxOutputTokens)
        {
            throw new AiComposeException(AiComposeProblem.TooLong);
        }

        string instructions = AiComposePrompts.RewriteInstructions(style, translateTo, endpoint.Capabilities);
        return Task.FromResult(Build(
            AiAction.Rewrite,
            draft,
            endpoint,
            instructions,
            _ => AiComposePrompts.RewriteMessage(style, translateTo, target),
            Source.None,
            target.Text,
            target.IsSelection,
            options,
            style,
            translateTo,
            content: target.IsSelection ? AiOutboundContent.Draft | AiOutboundContent.Selection : AiOutboundContent.Draft));
    }

    public async Task<AiComposeRequest> PrepareSubjectAsync(AiComposeDraft draft, string body, string subject, AiComposeOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(options);
        AiEndpointDescription endpoint = Describe(AiAction.SuggestSubject, options.Model);
        Source source = await ReadSourceAsync(draft, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(body) && source.Email is null)
        {
            throw new AiComposeException(AiComposeProblem.NothingToRewrite);
        }

        string instructions = AiComposePrompts.SubjectInstructions(options.Language, endpoint.Capabilities);
        return Build(
            AiAction.SuggestSubject,
            draft,
            endpoint,
            instructions,
            email => AiComposePrompts.SubjectMessage(body, subject, email),
            source,
            subject,
            isSelection: false,
            options,
            style: null,
            translateTo: null,
            content: AiOutboundContent.Draft);
    }

    public async Task<IAiTask> StartAsync(AiComposeRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        IAiTask task = await _gateway.StartTaskAsync(request.Definition, cancellationToken).ConfigureAwait(false);
        Started(_logger, task.Id.Value, request.Action, request.Draft.Draft.Value);
        return task;
    }

    public AiComposeSuggestion? ParseSuggestion(AiComposeRequest request, AiTaskSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(snapshot);
        bool usable = snapshot.State == AiTaskState.Completed
            || (snapshot.State == AiTaskState.Incomplete && snapshot.Gaps.All(gap => gap.Kind == AiGapKind.SourceGap));
        if (!usable)
        {
            return null;
        }

        if (request.Action == AiAction.SuggestSubject)
        {
            return AiComposePrompts.SubjectOutput.Parse(snapshot.Text)?.Subject is { } subject && OneLine(subject) is { Length: > 0 } line
                ? new AiComposeSuggestion(line)
                : null;
        }

        return AiComposePrompts.TextOutput.Parse(snapshot.Text)?.Text is { } text && SuggestionBody(request.Original, text) is { } body
            ? new AiComposeSuggestion(body)
            : null;
    }

    /// <summary>
    /// 整理建議的內文：LF 換行、去掉換行與 Tab 以外的控制字元、去掉前後的空白，再保留原文開頭與結尾的空白
    /// （例如原文結尾的空行），所以取代之後段落之間的間隔不變。整理之後是空白時為 <see langword="null"/>。
    /// </summary>
    public static string? SuggestionBody(string original, string text)
    {
        string cleaned = Clean(text).Trim();
        if (cleaned.Length == 0)
        {
            return null;
        }

        string normalized = Clean(original);
        string leading = normalized[..(normalized.Length - normalized.TrimStart().Length)];
        string trailing = normalized[normalized.TrimEnd().Length..];
        return normalized.Trim().Length == 0 ? cleaned : leading + cleaned + trailing;
    }

    /// <summary>單行的主旨：換行與 Tab 換成空白、去掉其他控制字元、連續的空白合併、去掉前後的空白。</summary>
    internal static string OneLine(string text)
    {
        var line = new StringBuilder(text.Length);
        foreach (char c in Clean(text))
        {
            char value = c is '\n' or '\t' ? ' ' : c;
            if (value == ' ' && (line.Length == 0 || line[^1] == ' '))
            {
                continue;
            }

            line.Append(value);
        }

        return line.ToString().Trim();
    }

    /// <summary>LF 換行，去掉換行與 Tab 以外的控制字元。</summary>
    private static string Clean(string text) =>
        string.Concat(text.ReplaceLineEndings("\n").Where(c => !char.IsControl(c) || c is '\n' or '\t'));

    private static string Hash(string text) => AiReadingInput.Hash(text.ReplaceLineEndings("\n"));

    private static string EffortName(AiEffort? effort) => effort switch
    {
        AiEffort.Low => "low",
        AiEffort.Medium => "medium",
        AiEffort.High => "high",
        AiEffort.ExtraHigh => "xhigh",
        AiEffort.Max => "max",
        _ => "none",
    };

    private AiEndpointDescription Describe(AiAction action, AiModelProfileId? model) =>
        _gateway.DescribeEndpoint(action, model) ?? throw new AiGatewayException(new AiFailure(AiFailureReason.NotConfigured));

    /// <summary>
    /// 組成任務定義與預覽。訊息放不下時先拿掉來源郵件（標示沒有附上並記為缺口），仍然放不下時擲出太長。
    /// </summary>
    private AiComposeRequest Build(
        AiAction action,
        AiComposeDraft draft,
        AiEndpointDescription endpoint,
        string instructions,
        Func<string?, string> message,
        Source source,
        string original,
        bool isSelection,
        AiComposeOptions options,
        AiRewriteStyle? style,
        AiOutputLanguage? translateTo,
        AiOutboundContent content)
    {
        AiOutputFormat format = AiComposePrompts.OutputFormat(action, endpoint.Capabilities);
        long budget = (long)endpoint.ContextWindow - endpoint.MaxOutputTokens;
        AiModelRequest Request(string? email) => new()
        {
            Instructions = instructions,
            Messages = [AiMessage.User(message(email))],
            Output = format,
        };

        string? email = source.Email;
        AiModelRequest request = Request(email);
        bool omitted = source.Omitted;
        if (AiTokenEstimator.Estimate(request) > budget && email is not null)
        {
            email = null;
            omitted = true;
            request = Request(null);
        }

        if (AiTokenEstimator.Estimate(request) > budget)
        {
            throw new AiComposeException(AiComposeProblem.TooLong);
        }

        IReadOnlyList<AiSourceGap> gaps = omitted && draft.Source is { } missing
            ? [new AiSourceGap(email is null && !source.Omitted ? AiSourceGapKind.InputTruncated : AiSourceGapKind.MissingBody, [missing])]
            : [];
        var definition = new AiTaskDefinition
        {
            Action = action,
            Priority = AiPriority.Interactive,
            Account = draft.Account,
            Source = AiTaskSource.FromDraft(draft.Draft, draft.Revision, isSelection ? Hash(original) : null),
            Model = endpoint.Model,
            PromptVersion = action switch
            {
                AiAction.Draft => AiComposePrompts.DraftVersion,
                AiAction.Rewrite => AiComposePrompts.RewriteVersion,
                _ => AiComposePrompts.SubjectVersion,
            },
            OutputOptions = "lang=" + options.Language.Tag
                + ";effort=" + EffortName(endpoint.Effort)
                + (style is { } s ? ";style=" + s.ToString().ToLowerInvariant() : string.Empty)
                + (translateTo is { } target ? ";target=" + target.Tag : string.Empty)
                + ";scope=" + (isSelection ? "selection" : "body"),
            Content = content | (email is null ? AiOutboundContent.None : AiOutboundContent.MessageText),
            Segments = [new AiTaskSegment(SegmentId, request, AiComposePrompts.Validator(action))],
            SourceGaps = gaps,
            ReadCache = false,
        };

        Prepared(_logger, action, style, email is not null, omitted, draft.Draft.Value);
        return new AiComposeRequest
        {
            Action = action,
            Style = style,
            TranslateTo = translateTo,
            Draft = draft,
            Original = original,
            IsSelection = isSelection,
            IncludesSourceMessage = email is not null,
            SourceMessageOmitted = omitted,
            Definition = definition,
            Preview = AiRequestPreview.For(endpoint, definition),
        };
    }

    /// <summary>
    /// 回覆與轉寄的來源郵件：以單封的範圍建構（新內容加上最多 2,000 個字元的引文），缺少的內文以互動優先級要求下載並等待。
    /// 郵件已不存在或仍然沒有內文時不附上，並標示沒有附上。
    /// </summary>
    private async Task<Source> ReadSourceAsync(AiComposeDraft draft, CancellationToken cancellationToken)
    {
        if (!draft.HasSourceMessage)
        {
            return Source.None;
        }

        try
        {
            AiReadingInput input = await _inputs.BuildAsync(AiReadingScope.ForMessage(draft.Thread!.Value, draft.Source!.Value), textOnly: false, download: true, cancellationToken)
                .ConfigureAwait(false);
            return new Source(input.Messages[0].Fenced, Omitted: false);
        }
        catch (AiReadingException exception)
        {
            SourceUnavailable(_logger, exception.Problem, draft.Draft.Value);
            return new Source(null, Omitted: true);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Writing assistant {Action} ({Style}) prepared for draft {Draft}: source message included {Included}, omitted {Omitted}")]
    private static partial void Prepared(ILogger logger, AiAction action, AiRewriteStyle? style, bool included, bool omitted, long draft);

    [LoggerMessage(Level = LogLevel.Information, Message = "Writing assistant task {Task} for {Action} started for draft {Draft}")]
    private static partial void Started(ILogger logger, long task, AiAction action, long draft);

    [LoggerMessage(Level = LogLevel.Information, Message = "The source message of draft {Draft} is not attached to the writing assistant request ({Problem})")]
    private static partial void SourceUnavailable(ILogger logger, AiReadingProblem problem, long draft);

    /// <summary>來源郵件：完整的圍欄，或沒有附上的原因。</summary>
    /// <param name="Email">圍欄；沒有來源郵件或沒有附上時為 <see langword="null"/>。</param>
    /// <param name="Omitted">應該附上但沒有內文或已不存在。</param>
    private sealed record Source(string? Email, bool Omitted)
    {
        public static Source None { get; } = new(null, false);
    }
}
