using System.Globalization;
using System.Net;
using MailDesk.Core.Reading;
using MailDesk.Infrastructure.Reading;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Rendering;

/// <summary>
/// 單一安全渲染服務的實作：把一封郵件已解碼的內文部分轉成可以放進沙箱框架的框架文件。
/// 各內文部分依結構順序各自經過 HTML 或純文字的管線，結果依序串接在同一個框架文件中；
/// 一個部分失敗時以「無法顯示這段內容」取代並記錄資料問題，不影響其他部分。結果依輸入快取在記憶體中。
/// </summary>
/// <remarks>
/// 框架文件中的圖片一律是這裡產生的 <c>data:</c> 網址（PNG、GIF、JPEG、WebP，依內容的開頭判斷）；
/// 每個框架文件只含它自己那封郵件的內嵌部分與放行後代取的遠端圖片。
/// </remarks>
public sealed partial class MessageRenderer : IMessageRenderer
{
    /// <summary>管線的版本；任何改變輸出的規則修改都要遞增，舊的快取因此不再使用。</summary>
    public const int PipelineVersion = 1;

    /// <summary>框架文件自己的內容安全政策：不允許任何請求與指令碼，只允許 <c>data:</c> 圖片與行內樣式。</summary>
    public const string FrameContentSecurityPolicy = "default-src 'none'; img-src data:; style-src 'unsafe-inline'; form-action 'none'; base-uri 'none'";

    private readonly IMessagePartContent _parts;
    private readonly IRemoteImageFetcher _fetcher;
    private readonly ILogger<MessageRenderer> _logger;
    private readonly RenderCache _cache = new();

    /// <param name="parts">讀取已下載的內嵌部分。</param>
    /// <param name="fetcher">放行後代取遠端圖片；只有放行而且不在垃圾郵件中的郵件才會呼叫。</param>
    /// <param name="logger">日誌：只記錄郵件識別碼、部分編號與原因，不記錄內容。</param>
    public MessageRenderer(IMessagePartContent parts, IRemoteImageFetcher fetcher, ILogger<MessageRenderer> logger)
    {
        ArgumentNullException.ThrowIfNull(parts);
        ArgumentNullException.ThrowIfNull(fetcher);
        ArgumentNullException.ThrowIfNull(logger);
        _parts = parts;
        _fetcher = fetcher;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// 解析與轉換在執行緒集區上進行，可以從介面執行緒呼叫。結果以目前的介面文化產生管線自己的文字。
    /// 遠端圖片取得失敗、宣告已下載的內嵌部分讀不到，或有部分處理失敗時，結果不快取（下次重新產生）。
    /// </remarks>
    public async Task<RenderedMessage> RenderAsync(MessageRenderRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        CultureInfo culture = CultureInfo.CurrentUICulture;
        string key = RenderCache.KeyFor(request, PipelineVersion, culture);
        if (_cache.TryGet(key, out RenderedMessage? cached))
        {
            return cached!;
        }

        (RenderedMessage result, bool cacheable) = await Task.Run(() => RenderCoreAsync(request, culture, cancellationToken), cancellationToken).ConfigureAwait(false);
        if (cacheable)
        {
            _cache.Add(key, result);
        }

        return result;
    }

    private async Task<(RenderedMessage Result, bool Cacheable)> RenderCoreAsync(MessageRenderRequest request, CultureInfo culture, CancellationToken cancellationToken)
    {
        var session = new RenderSession(request, _parts, _fetcher);
        var fragments = new List<string>(request.Bodies.Count);
        var outcomes = new List<PartOutcome>(request.Bodies.Count);
        var failed = new List<string>();
        int lastWithContent = LastIndexWithContent(request.Bodies);
        for (int index = 0; index < request.Bodies.Count; index++)
        {
            BodyText body = request.Bodies[index];
            var outcome = new PartOutcome(body.Section);
            try
            {
                bool mayFold = index == lastWithContent;
                string fragment = body.Format == BodyTextFormat.Html
                    ? await HtmlPipeline.RenderAsync(body, session, outcome, mayFold, cancellationToken).ConfigureAwait(false)
                    : PlainTextPipeline.Render(body, request.Untruncated, mayFold, outcome);
                fragments.Add(fragment);
                outcomes.Add(outcome);
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                PartFailed(_logger, request.Message.Value, body.Section, exception.GetType().Name);
                fragments.Add("<div>" + WebUtility.HtmlEncode(RenderingStrings.PartFailed(culture)) + "</div>");
                failed.Add(body.Section);

                // 結構過於複雜是內容決定的，下次結果相同；其他失敗（例如讀取內容檔案）可能是暫時的
                if (exception is not ContentTooComplexException)
                {
                    session.Cacheable = false;
                }
            }
        }

        return (Combine(request, fragments, outcomes, failed, session), session.Cacheable);
    }

    private static RenderedMessage Combine(MessageRenderRequest request, List<string> fragments, List<PartOutcome> outcomes, List<string> failed, RenderSession session)
    {
        var written = new HashSet<string>(outcomes.SelectMany(outcome => outcome.WrittenInline), StringComparer.Ordinal);
        var pending = new HashSet<string>(outcomes.SelectMany(outcome => outcome.PendingInline), StringComparer.Ordinal);
        pending.ExceptWith(written);

        // 附件列：沒有寫進內文、也不是等待下載的內嵌部分（沒有被參照、格式不支援或超過上限）
        List<string> forAttachments = [.. request.InlineParts
            .Select(part => part.Section)
            .Where(section => !written.Contains(section) && !pending.Contains(section))
            .Distinct(StringComparer.Ordinal)];

        List<RenderProblem> problems = [.. failed.Select(section => new RenderProblem(RenderProblemKind.PartFailed, section))
            .Concat(outcomes.SelectMany(outcome => outcome.Problems))
            .Distinct()];

        ColorTreatment colors = outcomes.Count == 0
            ? ColorTreatment.Theme
            : outcomes.Select(outcome => outcome.Colors).Aggregate(ColorClassifier.Combine);
        int remote = outcomes.Sum(outcome => outcome.RemoteResources);
        bool hasQuote = outcomes.Any(outcome => outcome.HasQuote);

        return new RenderedMessage(request.Message)
        {
            FrameContent = string.Concat(fragments),
            FrameCsp = FrameContentSecurityPolicy,
            RemoteResourceCount = remote,
            RemoteContentShown = session.RemoteAllowed && remote > 0,
            TrackersRemoved = outcomes.Sum(outcome => outcome.TrackersRemoved),
            DeceptiveLinkCount = outcomes.Sum(outcome => outcome.DeceptiveLinks),
            HasQuote = hasQuote,
            QuoteFoldedByDefault = hasQuote,
            Colors = colors,
            Truncated = outcomes.Any(outcome => outcome.Truncated),
            PendingInlineSections = [.. request.InlineParts.Select(part => part.Section).Where(pending.Contains).Distinct(StringComparer.Ordinal)],
            InlineSectionsForAttachments = forAttachments,
            Problems = problems,
        };
    }

    /// <summary>最後一個有非空白內容的部分；只有它的末端引文是整封郵件的末端引文。</summary>
    private static int LastIndexWithContent(IReadOnlyList<BodyText> bodies)
    {
        for (int index = bodies.Count - 1; index >= 0; index--)
        {
            if (!string.IsNullOrWhiteSpace(bodies[index].Text))
            {
                return index;
            }
        }

        return -1;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Part {Section} of message {MessageId} could not be rendered ({Reason}); it is replaced by a notice")]
    private static partial void PartFailed(ILogger logger, long messageId, string section, string reason);
}
