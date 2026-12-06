using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Infrastructure.Ai.Inputs;
using MailDesk.Infrastructure.Ai.PostProcessing;
using MailDesk.Infrastructure.Ai.Prompts;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Ai.Reading;

/// <summary>
/// <see cref="IAiReadingAssistant"/> 的實作。準備：向閘道取得動作的端點與模型（能力、context、輸出上限、推理強度）、建構輸入、
/// 依預算分段、組成每段的請求（固定指令、使用者訊息中的圍欄資料、輸出格式與驗證）與彙整的函式，得到任務定義與它的預覽。
/// </summary>
/// <remarks>
/// <para>
/// 輸入的預算是模型的 context 上限減去輸出上限、固定指令與其他文字，再與動作的上限取較小值（摘要與擷取 <see cref="SummaryLimit"/>、
/// 翻譯 <see cref="TranslationLimit"/>）；翻譯的輸出與輸入大約一樣長，所以另外不超過輸出上限。超過時分段：摘要與提問以一次請求彙整，
/// 擷取待辦由程式合併各段的項目，翻譯依郵件各自呈現；建議回覆只送放得下的最近郵件。
/// </para>
/// <para>
/// 結構化輸出的驗證交給閘道：每段與彙整的請求都帶驗證，不合格時閘道附上錯誤再試一次（同一個任務的一部分），仍不合格就是「回應格式錯誤」。
/// </para>
/// <para>
/// 快取鍵的輸出選項是 <c>scope=…;lang=…;effort=…</c>（提問另加問題與先前問答的雜湊 <c>q=…</c>）：範圍的種類、輸出的語言（翻譯是目標語言）與送出的推理強度。
/// 任務定義指定準備時描述的模型設定檔，所以預覽與執行使用同一個模型。
/// </para>
/// </remarks>
public sealed partial class AiReadingAssistant : IAiReadingAssistant
{
    /// <summary>摘要與擷取待辦的輸入上限（token）。</summary>
    public const long SummaryLimit = 60_000;

    /// <summary>翻譯的輸入上限（token）。</summary>
    public const long TranslationLimit = 30_000;

    // 圍欄標籤、換行與說明行等估計之外的餘裕
    private const long Overhead = 256;

    private readonly IAiGateway _gateway;
    private readonly AiReadingInputBuilder _inputs;
    private readonly IThreadReader _threads;
    private readonly IThreadContentWatcher _watcher;
    private readonly ILogger<AiReadingAssistant> _logger;

    /// <param name="gateway">AI 閘道。</param>
    /// <param name="inputs">輸入的建構。</param>
    /// <param name="threads">討論串的讀取（偵測之後的新郵件）。</param>
    /// <param name="watcher">討論串的變化通知。</param>
    /// <param name="logger">日誌：只記錄動作、範圍的種類、數量與識別碼。</param>
    public AiReadingAssistant(IAiGateway gateway, AiReadingInputBuilder inputs, IThreadReader threads, IThreadContentWatcher watcher, ILogger<AiReadingAssistant> logger)
    {
        ArgumentNullException.ThrowIfNull(gateway);
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(threads);
        ArgumentNullException.ThrowIfNull(watcher);
        ArgumentNullException.ThrowIfNull(logger);
        _gateway = gateway;
        _inputs = inputs;
        _threads = threads;
        _watcher = watcher;
        _logger = logger;
    }

    public Task<AiReadingRequest> PrepareSummaryAsync(AiReadingScope scope, AiReadingOptions options, CancellationToken cancellationToken) =>
        PrepareAsync(AiAction.Summarize, scope, options, null, [], download: true, cancellationToken);

    public Task<AiReadingRequest> PrepareTranslationAsync(AiReadingScope scope, AiReadingOptions options, CancellationToken cancellationToken) =>
        PrepareAsync(AiAction.Translate, scope, options, null, [], download: true, cancellationToken);

    public Task<AiReadingRequest> PrepareTodosAsync(AiReadingScope scope, AiReadingOptions options, CancellationToken cancellationToken) =>
        PrepareAsync(AiAction.ExtractTodos, scope, options, null, [], download: true, cancellationToken);

    public Task<AiReadingRequest> PrepareReplySuggestionsAsync(AiReadingScope scope, AiReadingOptions options, CancellationToken cancellationToken) =>
        PrepareAsync(AiAction.SuggestReplies, scope, options, null, [], download: true, cancellationToken);

    public Task<AiReadingRequest> PrepareQuestionAsync(
        AiReadingScope scope,
        string question,
        IReadOnlyList<AiThreadExchange> history,
        AiReadingOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(question);
        ArgumentNullException.ThrowIfNull(history);
        return PrepareAsync(AiAction.AskThread, scope, options, question.Trim(), history, download: true, cancellationToken);
    }

    public async Task<IAiReadingRun> StartAsync(AiReadingRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var run = new AiReadingRun(request, _threads, request.Scope.Kind == AiReadingScopeKind.Thread ? _watcher : null, _logger);
        try
        {
            IAiTask task = await _gateway.StartTaskAsync(request.Definition, cancellationToken).ConfigureAwait(false);
            run.Attach(task);
            return run;
        }
        catch
        {
            run.Dispose();
            throw;
        }
    }

    public AiSummaryResult? ParseSummary(AiReadingRequest request, AiTaskSnapshot snapshot) =>
        AiReadingResultParser.Summary(Checked(request, snapshot, AiAction.Summarize), snapshot.Text);

    public AiTranslationResult? ParseTranslation(AiReadingRequest request, AiTaskSnapshot snapshot) =>
        AiReadingResultParser.Translation(Checked(request, snapshot, AiAction.Translate), snapshot.Text);

    public AiTodoResult? ParseTodos(AiReadingRequest request, AiTaskSnapshot snapshot) =>
        AiReadingResultParser.Todos(Checked(request, snapshot, AiAction.ExtractTodos), snapshot.Text);

    public AiReplySuggestionsResult? ParseReplySuggestions(AiReadingRequest request, AiTaskSnapshot snapshot)
    {
        Checked(request, snapshot, AiAction.SuggestReplies);
        return AiReadingResultParser.Replies(snapshot.Text);
    }

    public AiThreadAnswer? ParseAnswer(AiReadingRequest request, AiTaskSnapshot snapshot) =>
        AiReadingResultParser.Answer(Checked(request, snapshot, AiAction.AskThread), snapshot.Text);

    public async Task<AiCachedSummary?> FindCachedSummaryAsync(ThreadId thread, AiReadingOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        AiReadingRequest request;
        try
        {
            request = await PrepareAsync(AiAction.Summarize, AiReadingScope.ForThread(thread), options, null, [], download: false, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is AiGatewayException or AiReadingException)
        {
            return null;
        }

        if (request.MissingBodies.Count > 0)
        {
            return null;
        }

        AiTaskDefinition definition = request.Definition;
        var lookup = new AiResultLookup(definition.Action, definition.PromptVersion, definition.OutputOptions, definition.Source, definition.Model);
        IReadOnlyList<AiCachedResult?> found = await _gateway.FindCachedResultsAsync([lookup], cancellationToken).ConfigureAwait(false);
        return found[0] is { } cached && AiReadingResultParser.Summary(request, cached.Text) is { } summary
            ? new AiCachedSummary(summary, cached)
            : null;
    }

    private async Task<AiReadingRequest> PrepareAsync(
        AiAction action,
        AiReadingScope scope,
        AiReadingOptions options,
        string? question,
        IReadOnlyList<AiThreadExchange> history,
        bool download,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(options);
        AiEndpointDescription endpoint = _gateway.DescribeEndpoint(action, options.Model)
            ?? throw new AiGatewayException(new AiFailure(AiFailureReason.NotConfigured));
        AiReadingInput input = await _inputs.BuildAsync(scope, textOnly: action == AiAction.Translate, download, cancellationToken).ConfigureAwait(false);

        AiOutputLanguage language = options.Language;
        string instructions = AiReadingPrompts.Instructions(action, language, endpoint.Capabilities);
        AiOutputFormat format = AiReadingPrompts.OutputFormat(action, endpoint.Capabilities);
        AiOutputValidator? validator = AiReadingPrompts.Validator(action);
        IReadOnlyList<AiMessage> earlier = action == AiAction.AskThread ? AiReadingPrompts.History(history) : [];
        string suffix = question is null ? string.Empty : "\n\n" + AiReadingPrompts.Question(question);

        long budget = Budget(action, endpoint, instructions, format, earlier, suffix);
        IReadOnlyList<AiInputMessage> sent = input.Messages;
        IReadOnlyList<MessageId> omitted = [];
        if (action == AiAction.SuggestReplies)
        {
            (sent, omitted) = AiInputSegmenter.KeepLatest(sent, budget);
        }

        IReadOnlyList<AiInputPart> parts = AiInputSegmenter.Split(sent, budget);
        AiTaskSegment[] segments = [.. parts.Select((part, index) => new AiTaskSegment(
            part.Id,
            new AiModelRequest
            {
                Instructions = instructions,
                Messages = [.. earlier, AiMessage.User(AiReadingPrompts.DataPreface(scope.Kind, index + 1, parts.Count) + "\n" + part.Data + suffix)],
                Output = format,
            },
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
            Action = action,
            Priority = AiPriority.Interactive,
            Account = input.Account,
            Source = input.TaskSource(sent),
            Model = endpoint.Model,
            PromptVersion = AiReadingPrompts.Version(action),
            OutputOptions = OutputOptions(scope.Kind, language, endpoint.Effort, question, history),
            Content = AiOutboundContent.MessageText
                | (scope.Kind == AiReadingScopeKind.Selection ? AiOutboundContent.Selection : AiOutboundContent.None)
                | (action == AiAction.AskThread ? AiOutboundContent.UserText : AiOutboundContent.None),
            Segments = segments,
            Combine = parts.Count > 1 && AiReadingPrompts.HasCombine(action)
                ? Combiner(AiReadingPrompts.CombineInstructions(action, language, endpoint.Capabilities), format, validator, earlier, suffix)
                : null,
            SourceGaps = gaps,
            ReadCache = options.ReadCache,
        };

        Prepared(_logger, action, scope.Kind, sent.Count, input.MissingBodies.Count, omitted.Count, segments.Length);
        return new AiReadingRequest
        {
            Action = action,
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

    /// <summary>每段資料的預算（token）。</summary>
    private static long Budget(AiAction action, AiEndpointDescription endpoint, string instructions, AiOutputFormat format, IReadOnlyList<AiMessage> earlier, string suffix)
    {
        long fixedCost = AiTokenEstimator.Estimate(new AiModelRequest { Instructions = instructions, Messages = [.. earlier, AiMessage.User(suffix)], Output = format })
            + AiTokenEstimator.Estimate(AiReadingPrompts.DataPreface(AiReadingScopeKind.Thread, 99, 99))
            + Overhead;
        long budget = (long)endpoint.ContextWindow - endpoint.MaxOutputTokens - fixedCost;
        return action switch
        {
            AiAction.Summarize or AiAction.ExtractTodos => Math.Min(budget, SummaryLimit),
            AiAction.Translate => Math.Min(Math.Min(budget, TranslationLimit), endpoint.MaxOutputTokens),
            _ => budget,
        };
    }

    /// <summary>
    /// 彙整的函式：只取有文字、而且（有驗證時）通過驗證的段落，各放進一個 <c>&lt;data&gt;</c> 圍欄；一段都沒有時擲出例外（閘道以「回應格式錯誤」結束）。
    /// </summary>
    private static Func<IReadOnlyList<AiSegmentResult>, AiCombineRequest> Combiner(
        string instructions,
        AiOutputFormat format,
        AiOutputValidator? validator,
        IReadOnlyList<AiMessage> earlier,
        string suffix) => results =>
        {
            List<AiSegmentResult> usable = [.. results.Where(r => r.Text.Trim().Length > 0 && (validator is null || validator(r.Text) is null))];
            if (usable.Count == 0)
            {
                throw new InvalidOperationException("No part produced a usable result.");
            }

            var data = new StringBuilder();
            for (int i = 0; i < usable.Count; i++)
            {
                AiDataFence.AppendFence(data, AiDataFence.Data, "part" + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), usable[i].Text.Trim());
            }

            var request = new AiModelRequest
            {
                Instructions = instructions,
                Messages = [.. earlier, AiMessage.User(AiReadingPrompts.CombinePreface(usable.Count) + "\n" + data + suffix)],
                Output = format,
            };
            return new AiCombineRequest(request, validator);
        };

    /// <summary>輸出選項的固定文字（快取鍵的一部分）。</summary>
    private static string OutputOptions(AiReadingScopeKind scope, AiOutputLanguage language, AiEffort? effort, string? question, IReadOnlyList<AiThreadExchange> history)
    {
        string text = "scope=" + scope switch
        {
            AiReadingScopeKind.Thread => "thread",
            AiReadingScopeKind.Selection => "selection",
            _ => "message",
        }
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
        return question is null ? text : text + ";q=" + ConversationHash(question, history);
    }

    /// <summary>問題與先前問答的 SHA-256（各欄位以長度前綴編碼）。</summary>
    private static string ConversationHash(string question, IReadOnlyList<AiThreadExchange> history)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (AiThreadExchange exchange in history)
        {
            Append(hash, exchange.Question);
            Append(hash, exchange.Answer);
        }

        Append(hash, question);
        return Convert.ToHexStringLower(hash.GetHashAndReset());

        static void Append(IncrementalHash hash, string value)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(value);
            Span<byte> length = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(length, bytes.Length);
            hash.AppendData(length);
            hash.AppendData(bytes);
        }
    }

    private static AiReadingRequest Checked(AiReadingRequest request, AiTaskSnapshot snapshot, AiAction action)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(snapshot);
        return request.Action == action ? request : throw new ArgumentException($"The request is not a {action} request.", nameof(request));
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "AI reading action {Action} prepared for a {Scope} scope: {Messages} message(s) sent, {Missing} without a body, {Omitted} omitted for length, {Segments} segment(s)")]
    private static partial void Prepared(ILogger logger, AiAction action, AiReadingScopeKind scope, int messages, int missing, int omitted, int segments);
}
