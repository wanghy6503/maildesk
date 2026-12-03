using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Css.Dom;
using AngleSharp.Dom;
using MailDesk.Core.Reading;
using MailDesk.Infrastructure.Reading;

namespace MailDesk.Infrastructure.Rendering;

/// <summary>
/// 資源改寫與追蹤像素移除：<c>img</c> 的 <c>src</c>、<c>background</c> 屬性與背景圖片的 <c>url()</c>。
/// 框架本身不發出任何請求，所以框架文件中能顯示的圖片只有這裡寫入的 <c>data:</c> 網址：
/// 已下載的內嵌圖片，以及放行後由主機代取的遠端圖片（格式都依內容的開頭判斷）。其他一律改為佔位或移除。
/// </summary>
internal static class ResourceRewriter
{
    /// <summary>不顯示破圖、保留寬高的空白佔位（1×1 透明的 GIF）。</summary>
    public const string Placeholder = "data:image/gif;base64,R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7";

    // 寬與高都不大於這個像素數的遠端圖片是追蹤像素
    private const double TrackingPixelSize = 2;

    private enum Site
    {
        Image,
        BackgroundAttribute,
        Css,
    }

    private enum UrlKind
    {
        Remote,
        Inline,
        MailData,
        Other,
    }

    /// <summary>改寫 <paramref name="root"/> 之下的所有資源參照；已放行而且不在垃圾郵件中時先取得遠端圖片。</summary>
    public static async Task RewriteAsync(IElement root, RenderSession session, PartOutcome outcome, CancellationToken cancellationToken)
    {
        (List<Use> uses, List<CssValue> cssValues, List<(IElement Element, ICssStyleSheet Sheet)> sheets) = Collect(root, outcome);

        IReadOnlyDictionary<string, RemoteImageResult> fetched = session.RemoteAllowed
            ? await session.FetchAsync([.. uses.Where(use => use.Remote is not null).Select(use => use.Remote!).DistinctBy(url => url.AbsoluteUri)], cancellationToken).ConfigureAwait(false)
            : new Dictionary<string, RemoteImageResult>();

        // 圖片的額度依文件中出現的順序計算
        foreach (Use use in uses)
        {
            use.Replacement = await ResolveAsync(use, session, outcome, fetched, cancellationToken).ConfigureAwait(false);
        }

        foreach (Use use in uses.Where(use => use.Site != Site.Css && !use.RemoveElement))
        {
            Apply(use);
        }

        DomEdit.Remove(uses.Where(use => use.RemoveElement).Select(use => (INode)use.Element!));

        foreach (CssValue value in cssValues)
        {
            value.Apply();

            // 行內樣式寫回元素；因此變空時移除整個屬性
            if (value.Owner is { } owner)
            {
                if (value.Style.Length == 0)
                {
                    owner.RemoveAttribute("style");
                }
                else
                {
                    owner.SetAttribute("style", value.Style.CssText);
                }
            }
        }

        foreach ((IElement element, ICssStyleSheet sheet) in sheets)
        {
            CssPolicy.WriteBack(element, sheet);
        }
    }

    private static (List<Use> Uses, List<CssValue> CssValues, List<(IElement, ICssStyleSheet)> Sheets) Collect(IElement root, PartOutcome outcome)
    {
        var uses = new List<Use>();
        var cssValues = new List<CssValue>();
        var sheets = new List<(IElement, ICssStyleSheet)>();
        var trackers = new List<INode>();

        // 追蹤像素的判斷只讀取樣式：同樣的樣式文字只解析一次
        var parsedStyles = new Dictionary<string, ICssStyleDeclaration>(StringComparer.Ordinal);
        foreach (IElement element in MailHtml.Elements(root).ToList())
        {
            if (element.Is("style"))
            {
                if (MayContainUrl(element.TextContent))
                {
                    ICssStyleSheet sheet = CssPolicy.ParseSheet(element.TextContent);
                    int before = cssValues.Count;
                    foreach (ICssStyleDeclaration style in CssPolicy.Declarations(sheet))
                    {
                        AddCss(style, owner: null, uses, cssValues);
                    }

                    if (cssValues.Count > before)
                    {
                        sheets.Add((element, sheet));
                    }
                }

                continue;
            }

            if (element.Is("img") && element.GetAttribute("src") is { } src)
            {
                var use = new Use(Site.Image, src) { Element = element };
                if (use.Remote is { } remote && IsTrackingPixel(element, remote, parsedStyles))
                {
                    trackers.Add(element);
                    continue;
                }

                uses.Add(use);
            }

            if (element.GetAttribute("background") is { } background)
            {
                uses.Add(new Use(Site.BackgroundAttribute, background) { Element = element });
            }

            if (element.GetAttribute("style") is { } inline && MayContainUrl(inline))
            {
                AddCss(CssPolicy.ParseInline(inline), element, uses, cssValues);
            }
        }

        DomEdit.Remove(trackers);
        outcome.TrackersRemoved += trackers.Count;
        outcome.RemoteResources += uses.Count(use => use.Remote is not null);
        return (uses, cssValues, sheets);
    }

    /// <summary>樣式中可能有 <c>url()</c>（含跳脫的寫法）；沒有時不必解析。</summary>
    private static bool MayContainUrl(string css) =>
        css.Contains("url", StringComparison.OrdinalIgnoreCase) || css.Contains('\\', StringComparison.Ordinal);

    private static void AddCss(ICssStyleDeclaration style, IElement? owner, List<Use> uses, List<CssValue> cssValues)
    {
        string value = style.GetPropertyValue(CssPolicy.BackgroundImage);
        if (value.Length == 0)
        {
            return;
        }

        var css = new CssValue(style, owner, value, string.Equals(style.GetPropertyPriority(CssPolicy.BackgroundImage), "important", StringComparison.OrdinalIgnoreCase));
        foreach (Match match in CssPolicy.UrlToken().Matches(value))
        {
            string url = match.Groups[1].Success ? CssPolicy.Unescape(match.Groups[1].Value)
                : match.Groups[2].Success ? CssPolicy.Unescape(match.Groups[2].Value)
                : match.Groups[3].Value;
            var use = new Use(Site.Css, url) { Token = match };
            css.Uses.Add(use);
            uses.Add(use);
        }

        if (css.Uses.Count > 0)
        {
            cssValues.Add(css);
        }
    }

    private static async Task<string?> ResolveAsync(
        Use use,
        RenderSession session,
        PartOutcome outcome,
        IReadOnlyDictionary<string, RemoteImageResult> fetched,
        CancellationToken cancellationToken)
    {
        switch (use.Kind)
        {
            case UrlKind.MailData:
                outcome.Problem(RenderProblemKind.MailDataUrlRemoved);
                return null;
            case UrlKind.Inline:
                return await ResolveInlineAsync(use, session, outcome, cancellationToken).ConfigureAwait(false);
            case UrlKind.Remote when session.RemoteAllowed:
                return ResolveRemote(use.Remote!, session, outcome, fetched);
            default:
                return null;
        }
    }

    private static async Task<string?> ResolveInlineAsync(Use use, RenderSession session, PartOutcome outcome, CancellationToken cancellationToken)
    {
        if (session.FindInline(use.ContentId!) is not { } part)
        {
            outcome.Problem(RenderProblemKind.InlineImageMissing);

            // 找不到對應部分的圖片移除；背景沒有佔位，改為無
            use.RemoveElement = use.Site == Site.Image;
            return null;
        }

        if (!part.IsDownloaded)
        {
            outcome.PendingInline.Add(part.Section);
            return null;
        }

        InlineImage image = await session.ReadInlineAsync(part, cancellationToken).ConfigureAwait(false);
        switch (image.State)
        {
            case InlineImageState.Unavailable:
                outcome.PendingInline.Add(part.Section);
                session.Cacheable = false;
                return null;
            case InlineImageState.Unsupported:
                outcome.RejectedInline.Add(part.Section);
                outcome.Problem(RenderProblemKind.InlineImageUnsupported, part.Section);
                return null;
            case InlineImageState.Image when session.TryConsume(image.Bytes!.Length):
                outcome.WrittenInline.Add(part.Section);
                return DataUrl(image.MediaType!, image.Bytes);
            default:
                outcome.RejectedInline.Add(part.Section);
                outcome.Problem(RenderProblemKind.ImageLimitReached, part.Section);
                return null;
        }
    }

    private static string? ResolveRemote(Uri url, RenderSession session, PartOutcome outcome, IReadOnlyDictionary<string, RemoteImageResult> fetched)
    {
        if (!fetched.TryGetValue(url.AbsoluteUri, out RemoteImageResult? result))
        {
            // 依文件順序已經不可能放進額度，所以沒有取得
            outcome.Problem(RenderProblemKind.ImageLimitReached);
            return null;
        }

        if (result is not { Outcome: RemoteImageOutcome.Fetched, Image: { } image })
        {
            session.Cacheable = false;
            return null;
        }

        // 取得端已檢查格式；寫進框架之前仍以自己的判斷為準
        byte[] bytes = image.Bytes.ToArray();
        if (ImageSignature.Detect(bytes) is not { } mediaType)
        {
            session.Cacheable = false;
            return null;
        }

        if (bytes.Length > ImageFormats.MaxImageBytes || !session.TryConsume(bytes.Length))
        {
            outcome.Problem(RenderProblemKind.ImageLimitReached);
            return null;
        }

        return DataUrl(mediaType, bytes);
    }

    private static void Apply(Use use)
    {
        IElement element = use.Element!;
        switch (use.Site)
        {
            case Site.Image:
                element.SetAttribute("src", use.Replacement ?? Placeholder);
                break;
            case Site.BackgroundAttribute when use.Replacement is null:
                element.RemoveAttribute("background");
                break;
            case Site.BackgroundAttribute:
                element.SetAttribute("background", use.Replacement);
                break;
        }
    }

    /// <summary>
    /// 追蹤像素：寬與高（屬性或行內樣式）都不大於 2 像素、以行內樣式隱藏，或主機名稱屬於內建的追蹤服務清單的遠端圖片。
    /// </summary>
    private static bool IsTrackingPixel(IElement image, Uri url, Dictionary<string, ICssStyleDeclaration> parsedStyles)
    {
        if (IsTrackingHost(url.IdnHost))
        {
            return true;
        }

        ICssStyleDeclaration? style = null;
        if (image.GetAttribute("style") is { } inline && !parsedStyles.TryGetValue(inline, out style))
        {
            style = CssPolicy.ParseInline(inline);
            parsedStyles[inline] = style;
        }
        if (style is not null
            && (string.Equals(style.GetPropertyValue("display").Trim(), "none", StringComparison.OrdinalIgnoreCase)
                || string.Equals(style.GetPropertyValue("visibility").Trim(), "hidden", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        double? width = Pixels(style?.GetPropertyValue("width")) ?? Pixels(image.GetAttribute("width"));
        double? height = Pixels(style?.GetPropertyValue("height")) ?? Pixels(image.GetAttribute("height"));
        return width <= TrackingPixelSize && height <= TrackingPixelSize;
    }

    private static bool IsTrackingHost(string host)
    {
        string normalized = host.TrimEnd('.').ToLowerInvariant();
        return TrackingServices.Hosts.Any(entry =>
            normalized == entry || normalized.EndsWith("." + entry, StringComparison.Ordinal));
    }

    /// <summary>以像素表示的長度（<c>1</c>、<c>1px</c>、<c>0.5px</c>）；百分比、<c>auto</c> 與其他單位為 <see langword="null"/>。</summary>
    private static double? Pixels(string? value)
    {
        string? text = value?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (text.EndsWith("px", StringComparison.OrdinalIgnoreCase))
        {
            text = text[..^2].TrimEnd();
        }

        return double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double pixels) ? pixels : null;
    }

    private static string DataUrl(string mediaType, byte[] bytes) =>
        string.Create(CultureInfo.InvariantCulture, $"data:{mediaType};base64,{Convert.ToBase64String(bytes)}");

    private static (UrlKind Kind, Uri? Remote, string? ContentId) Classify(string url)
    {
        string value = url.Trim();
        if (value.StartsWith("cid:", StringComparison.OrdinalIgnoreCase))
        {
            return (UrlKind.Inline, null, value[4..]);
        }

        if (value.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return (UrlKind.MailData, null, null);
        }

        return Uri.TryCreate(value, UriKind.Absolute, out Uri? uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            && uri.Host.Length > 0
            ? (UrlKind.Remote, uri, null)
            : (UrlKind.Other, null, null);
    }

    /// <summary>文件中的一處圖片參照。</summary>
    private sealed class Use
    {
        public Use(Site site, string url)
        {
            Site = site;
            (Kind, Remote, ContentId) = Classify(url);
        }

        public Site Site { get; }

        public UrlKind Kind { get; }

        public Uri? Remote { get; }

        public string? ContentId { get; }

        public IElement? Element { get; init; }

        public Match? Token { get; init; }

        public string? Replacement { get; set; }

        public bool RemoveElement { get; set; }
    }

    /// <summary>一個背景圖片的宣告與它之中的 <c>url()</c>：解析完成後一次改寫整個值。</summary>
    private sealed class CssValue(ICssStyleDeclaration style, IElement? owner, string value, bool important)
    {
        /// <summary>宣告所在的宣告清單（行內樣式解析出來的，或樣式表中的一條規則）。</summary>
        public ICssStyleDeclaration Style { get; } = style;

        /// <summary>行內樣式所屬的元素；樣式表中的宣告為 <see langword="null"/>。</summary>
        public IElement? Owner { get; } = owner;

        public List<Use> Uses { get; } = [];

        /// <summary>以 <c>data:</c> 網址或 <c>none</c> 取代每個 <c>url()</c>；值來自 CSS 物件模型的序列化，取代只發生在完整的 <c>url()</c> 上。</summary>
        public void Apply()
        {
            // 沒有任何圖片寫入而且背景沒有其他設定時，整個背景移除（「背景改為無」）
            if (Uses.All(use => use.Replacement is null) && CssPolicy.BackgroundHasOnlyImage(Style))
            {
                Style.RemoveProperty("background");
                return;
            }
            var rewritten = new StringBuilder(value.Length);
            int position = 0;
            foreach (Use use in Uses)
            {
                Match token = use.Token!;
                rewritten.Append(value, position, token.Index - position);
                rewritten.Append(use.Replacement is { } dataUrl ? $"url(\"{dataUrl}\")" : "none");
                position = token.Index + token.Length;
            }

            rewritten.Append(value, position, value.Length - position);
            string result = rewritten.ToString();

            // 改寫後剩下的 url() 必須正好是寫入的 data: 網址；有任何沒有對應到的寫法時整個宣告移除
            if (CssPolicy.UrlFunctionCount(result) != Uses.Count(use => use.Replacement is not null))
            {
                CssPolicy.RemoveDeclaration(Style, CssPolicy.BackgroundImage);
                return;
            }

            Style.SetProperty(CssPolicy.BackgroundImage, result, important ? "important" : null);
        }
    }
}
