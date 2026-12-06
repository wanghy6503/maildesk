using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using MailDesk.Core.Conversion;
using MailDesk.Core.Reading;
using MailDesk.Infrastructure.Conversion;
using MailDesk.Infrastructure.Reading;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Rendering;

/// <summary>
/// 單一安全渲染服務的實作：把一封郵件已解碼的內文部分轉成可以放進沙箱框架的框架文件。
/// 各內文部分依結構順序各自經過 HTML 或純文字的管線，結果依序串接在同一個框架文件中；
/// 一個部分失敗時以「無法顯示這段內容」取代並記錄資料問題，不影響其他部分。結果依輸入快取在記憶體中。
/// </summary>
/// <remarks>
/// <para>
/// 框架文件中的圖片一律是這裡產生的 <c>data:</c> 網址（PNG、GIF、JPEG、WebP，依內容的開頭判斷）；
/// 每個框架文件只含它自己那封郵件的內嵌部分與放行後代取的遠端圖片。
/// </para>
/// <para>
/// 請求的模式不是不轉換時，管線在序列化之前轉換允許的文字（台灣繁體顯示）；不轉換時不建立轉換、不載入引擎，
/// 結果與沒有這項功能時完全相同。引擎無法使用時顯示原文。轉換的結果另外存入衍生內容快取（有郵件資料庫時），
/// 同一封郵件以同樣的鍵再次開啟時不再呼叫引擎。
/// </para>
/// </remarks>
public sealed partial class MessageRenderer : IMessageRenderer, IMessageTextSource
{
    /// <summary>管線的版本；任何改變輸出的規則修改都要遞增，舊的快取因此不再使用。</summary>
    public const int PipelineVersion = 1;

    /// <summary>框架文件自己的內容安全政策：不允許任何請求與指令碼，只允許 <c>data:</c> 圖片與行內樣式。</summary>
    public const string FrameContentSecurityPolicy = "default-src 'none'; img-src data:; style-src 'unsafe-inline'; form-action 'none'; base-uri 'none'";

    private readonly IMessagePartContent _parts;
    private readonly IRemoteImageFetcher _fetcher;
    private readonly ILogger<MessageRenderer> _logger;
    private readonly IChineseConverter? _converter;
    private readonly IDisplayConversion? _display;
    private readonly DerivedContentCache? _derived;
    private readonly RenderCache _cache = new();

    /// <param name="parts">讀取已下載的內嵌部分。</param>
    /// <param name="fetcher">放行後代取遠端圖片；只有放行而且不在垃圾郵件中的郵件才會呼叫。</param>
    /// <param name="logger">日誌：只記錄郵件識別碼、部分編號與原因，不記錄內容。</param>
    /// <param name="converter">轉換引擎；沒有時一律顯示原文。</param>
    /// <param name="displayConversion">保護詞與它的版本；沒有時沒有保護詞。</param>
    /// <param name="derivedContent">衍生內容快取；沒有時（例如以範例資料執行）只有記憶體中的快取。</param>
    public MessageRenderer(
        IMessagePartContent parts,
        IRemoteImageFetcher fetcher,
        ILogger<MessageRenderer> logger,
        IChineseConverter? converter = null,
        IDisplayConversion? displayConversion = null,
        DerivedContentCache? derivedContent = null)
    {
        ArgumentNullException.ThrowIfNull(parts);
        ArgumentNullException.ThrowIfNull(fetcher);
        ArgumentNullException.ThrowIfNull(logger);
        _parts = parts;
        _fetcher = fetcher;
        _logger = logger;
        _converter = converter;
        _display = displayConversion;
        _derived = derivedContent;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// 解析與轉換在執行緒集區上進行，可以從介面執行緒呼叫。結果以目前的介面文化產生管線自己的文字。
    /// 遠端圖片取得失敗、宣告已下載的內嵌部分讀不到、有部分處理失敗，或有文字轉換失敗時，結果不快取（下次重新產生）。
    /// </remarks>
    public async Task<RenderedMessage> RenderAsync(MessageRenderRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        CultureInfo culture = CultureInfo.CurrentUICulture;
        ConversionPlan? plan = await PlanAsync(request, cancellationToken).ConfigureAwait(false);
        string key = RenderCache.KeyFor(request, PipelineVersion, culture, ConversionKey(request, plan));
        if (_cache.TryGet(key, out RenderedMessage? cached))
        {
            return cached!;
        }

        (RenderedMessage result, bool cacheable) = await Task.Run(() => RenderCoreAsync(request, culture, plan, cancellationToken), cancellationToken).ConfigureAwait(false);
        if (cacheable)
        {
            _cache.Add(key, result);
        }

        return result;
    }

    /// <inheritdoc/>
    public async Task<MessageText> GetTextAsync(MessageRenderRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        ConversionPlan? plan = await PlanAsync(request, cancellationToken).ConfigureAwait(false);
        return await Task.Run(() => GetTextCoreAsync(request, plan, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 內文部分的內容雜湊（衍生內容的鍵的一部分）：是否截斷，以及每個部分的部分編號、格式與文字，各自以長度為前綴，
    /// 以 UTF-8 計算 SHA-256，在任何程序與版本都相同。
    /// </summary>
    public static string BodyHash(MessageRenderRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Append(hash, request.Untruncated ? "u1" : "u0");
        foreach (BodyText body in request.Bodies)
        {
            Append(hash, body.Section);
            Append(hash, body.Format == BodyTextFormat.Html ? "html" : "text");
            Append(hash, body.Text);
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());

        static void Append(IncrementalHash hash, string text)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            hash.AppendData(Encoding.ASCII.GetBytes(bytes.Length.ToString(CultureInfo.InvariantCulture) + ":"));
            hash.AppendData(bytes);
        }
    }

    /// <summary>記憶體快取的鍵中與轉換有關的部分：模式、引擎與字典的版本、保護詞版本、是否顯示原文與是否以純文字閱讀。</summary>
    private static string ConversionKey(MessageRenderRequest request, ConversionPlan? plan) => plan is { } active
        ? string.Create(CultureInfo.InvariantCulture, $"x{active.Mode}|e{active.EngineVersion}|d{active.DictionaryVersion}|t{active.TermsVersion}|s{request.ShowOriginal}|p{request.PlainTextReading}")
        : string.Create(CultureInfo.InvariantCulture, $"x-|p{request.PlainTextReading}");

    /// <summary>
    /// 這次要不要轉換、以什麼版本轉換。請求不轉換或沒有引擎時是 <see langword="null"/>（不載入引擎）；
    /// 引擎還沒載入時在這裡等它載入，無法使用時也是 <see langword="null"/>，顯示原文。
    /// </summary>
    private async Task<ConversionPlan?> PlanAsync(MessageRenderRequest request, CancellationToken cancellationToken)
    {
        if (request.Conversion == ChineseConversionMode.Off || _converter is null)
        {
            return null;
        }

        ChineseConverterStatus status = _converter.Status;
        if (status.State == ChineseConverterState.NotLoaded)
        {
            status = await _converter.EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
        }

        if (status is not { State: ChineseConverterState.Available, EngineVersion: { } engine, DictionaryVersion: { } dictionary })
        {
            return null;
        }

        DisplayConversionSnapshot snapshot = _display?.Current ?? DisplayConversionSnapshot.Default;
        return new ConversionPlan(request.Conversion, snapshot.ProtectedTerms, snapshot.ProtectedTermsVersion, engine, dictionary);
    }

    private async Task<(TextConversionSession? Session, DerivedContentKey? Key)> StartConversionAsync(
        MessageRenderRequest request,
        ConversionPlan? plan,
        bool useDerivedContent,
        CancellationToken cancellationToken)
    {
        if (plan is not { } active || _converter is null)
        {
            return (null, null);
        }

        DerivedContentKey? key = null;
        IReadOnlyDictionary<string, string>? known = null;
        if (useDerivedContent && _derived is not null)
        {
            key = new DerivedContentKey(request.Message, BodyHash(request), active.Mode, active.EngineVersion, active.DictionaryVersion, active.TermsVersion, PipelineVersion);
            known = await _derived.TryReadAsync(key, cancellationToken).ConfigureAwait(false);
        }

        return (new TextConversionSession(_converter, active.Mode, active.Terms, known), key);
    }

    private async Task<(RenderedMessage Result, bool Cacheable)> RenderCoreAsync(MessageRenderRequest request, CultureInfo culture, ConversionPlan? plan, CancellationToken cancellationToken)
    {
        if (request.PlainTextReading)
        {
            return await RenderPlainReadingAsync(request, culture, plan, cancellationToken).ConfigureAwait(false);
        }

        (TextConversionSession? conversion, DerivedContentKey? derivedKey) = await StartConversionAsync(request, plan, useDerivedContent: true, cancellationToken).ConfigureAwait(false);
        var session = new RenderSession(request, _parts, _fetcher) { Conversion = conversion, ApplyConversion = !request.ShowOriginal };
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
                    : PlainTextPipeline.Render(body, request.Untruncated, mayFold, outcome, conversion, session.ApplyConversion);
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

        bool cacheable = session.Cacheable && conversion is not { Failed: true };
        if (conversion is { Failed: false, ConvertedByEngine: true } && derivedKey is not null && failed.Count == 0)
        {
            _derived!.Save(derivedKey, conversion.Results);
        }

        RenderedMessage combined = Combine(request, fragments, outcomes, failed, session);
        bool available = conversion?.Changed ?? false;
        return (combined with { ConversionAvailable = available, ConversionApplied = available && session.ApplyConversion }, cacheable);
    }

    /// <summary>
    /// 純文字閱讀的框架：各內文部分轉成純文字，以段落為單位整段轉換。不顯示圖片、不摺疊引文、沒有遠端內容；
    /// 不使用衍生內容快取（段落與文件樹中的文字節點不同），結果只快取在記憶體中。
    /// </summary>
    private async Task<(RenderedMessage Result, bool Cacheable)> RenderPlainReadingAsync(MessageRenderRequest request, CultureInfo culture, ConversionPlan? plan, CancellationToken cancellationToken)
    {
        (TextConversionSession? conversion, _) = await StartConversionAsync(request, plan, useDerivedContent: false, cancellationToken).ConfigureAwait(false);
        bool apply = !request.ShowOriginal;
        var texts = new List<string>(request.Bodies.Count);
        var failed = new List<string>();
        bool truncated = false;
        bool cacheable = true;
        foreach (BodyText body in request.Bodies)
        {
            try
            {
                (ExtractedText extracted, bool partTruncated) = await ExtractAsync(body, request.Untruncated, conversion is not null, cancellationToken).ConfigureAwait(false);
                truncated |= partTruncated;
                string converted = PlainTextReading.Convert(extracted, conversion);
                texts.Add(apply ? converted : extracted.Text);
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                PartFailed(_logger, request.Message.Value, body.Section, exception.GetType().Name);
                texts.Add(RenderingStrings.PartFailed(culture));
                failed.Add(body.Section);
                cacheable &= exception is ContentTooComplexException;
            }
        }

        bool available = conversion?.Changed ?? false;
        var result = new RenderedMessage(request.Message)
        {
            FrameContent = PlainTextReading.Render(string.Join("\n\n", texts.Where(text => text.Length > 0))),
            FrameCsp = FrameContentSecurityPolicy,
            Colors = ColorTreatment.Theme,
            Truncated = truncated,
            InlineSectionsForAttachments = [.. request.InlineParts.Select(part => part.Section).Distinct(StringComparer.Ordinal)],
            Problems = [.. failed.Select(section => new RenderProblem(RenderProblemKind.PartFailed, section))],
            ConversionAvailable = available,
            ConversionApplied = available && apply,
        };
        return (result, cacheable && conversion is not { Failed: true });
    }

    private async Task<MessageText> GetTextCoreAsync(MessageRenderRequest request, ConversionPlan? plan, CancellationToken cancellationToken)
    {
        (TextConversionSession? conversion, _) = await StartConversionAsync(request, plan, useDerivedContent: !request.PlainTextReading, cancellationToken).ConfigureAwait(false);
        TextConversionSession? applied = request.ShowOriginal ? null : conversion;
        var originals = new List<string>(request.Bodies.Count);
        var displayed = new List<string>(request.Bodies.Count);
        foreach (BodyText body in request.Bodies)
        {
            try
            {
                if (request.PlainTextReading || applied is null || body.Format != BodyTextFormat.Html)
                {
                    (ExtractedText extracted, _) = await ExtractAsync(body, request.Untruncated, applied is not null, cancellationToken).ConfigureAwait(false);
                    originals.Add(extracted.Text);
                    displayed.Add(applied is null ? extracted.Text
                        : request.PlainTextReading ? PlainTextReading.Convert(extracted, applied)
                        : applied.Convert(extracted.Text));
                }
                else
                {
                    // 格式化的顯示逐一轉換文件樹中的文字節點：先取原文，再轉換同一棵樹後取顯示的文字
                    using PreparedHtml prepared = await HtmlPipeline.PrepareAsync(body, request.Untruncated, collectNoTranslate: true, cancellationToken).ConfigureAwait(false);
                    originals.Add(BodyTextExtractor.FromHtml(prepared.Root, prepared.NoTranslate).Text);
                    DomTextConversion.Apply(prepared.Root, applied, apply: true, prepared.NoTranslate);
                    displayed.Add(BodyTextExtractor.FromHtml(prepared.Root, prepared.NoTranslate).Text);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                PartFailed(_logger, request.Message.Value, body.Section, exception.GetType().Name);
                originals.Add(string.Empty);
                displayed.Add(string.Empty);
            }
        }

        return new MessageText(Join(originals), Join(displayed));

        static string Join(List<string> parts) => string.Join("\n\n", parts.Where(part => part.Length > 0));
    }

    /// <summary>一個內文部分的純文字；HTML 經過與管線相同的截斷、上限與消毒。</summary>
    private static async Task<(ExtractedText Text, bool Truncated)> ExtractAsync(BodyText body, bool untruncated, bool collectNoTranslate, CancellationToken cancellationToken)
    {
        if (body.Format != BodyTextFormat.Html)
        {
            bool textTruncated = false;
            string text = untruncated ? body.Text : ContentLimits.TruncateText(body.Text, out textTruncated);
            return (BodyTextExtractor.FromPlainText(text), textTruncated);
        }

        using PreparedHtml prepared = await HtmlPipeline.PrepareAsync(body, untruncated, collectNoTranslate, cancellationToken).ConfigureAwait(false);
        return (BodyTextExtractor.FromHtml(prepared.Root, prepared.NoTranslate), prepared.Truncated);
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

    /// <summary>一次轉換使用的模式、保護詞與版本。</summary>
    private sealed record ConversionPlan(ChineseConversionMode Mode, ProtectedTermSet Terms, int TermsVersion, string EngineVersion, string DictionaryVersion);
}
