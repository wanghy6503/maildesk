using System.Collections.Frozen;
using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Css.Dom;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using Ganss.Xss;

namespace MailDesk.Infrastructure.Rendering;

/// <summary>
/// 消毒：在解析後的文件樹上套用 allowlist，不在清單中的一律移除。分三段：
/// 先移除連同內容一起移除的元素並處理表單欄位與每種元素各自允許的屬性，再由消毒器套用元素、屬性與 CSS 的清單，
/// 最後套用連結網址與 CSS 的細部規則。完成後文件中沒有指令碼、事件屬性、可以送出資料的元素與外來命名空間的內容。
/// </summary>
internal static partial class MailSanitizer
{
    /// <summary>保留的元素。<c>html</c>、<c>head</c>、<c>body</c> 不在其中：只保留它們的內容（<c>head</c> 只取樣式）。</summary>
    private static readonly string[] KeptElements =
    [
        "a", "abbr", "address", "b", "bdi", "bdo", "big", "blockquote", "br", "caption", "center", "cite", "code", "col",
        "colgroup", "dd", "del", "details", "dfn", "div", "dl", "dt", "em", "figcaption", "figure", "font", "h1", "h2", "h3",
        "h4", "h5", "h6", "hr", "i", "img", "ins", "kbd", "li", "mark", "ol", "p", "pre", "q", "s", "samp", "small", "span",
        "strike", "strong", "style", "sub", "summary", "sup", "table", "tbody", "td", "tfoot", "th", "thead", "time", "tr",
        "tt", "u", "ul", "var", "wbr",
    ];

    /// <summary>連同內容一起移除的元素；其他不在保留清單中的元素只移除元素本身、保留內容。</summary>
    private static readonly FrozenSet<string> RemovedWithContent = FrozenSet.Create(
        StringComparer.Ordinal,
        "script", "template", "iframe", "frame", "frameset", "object", "embed", "applet", "portal", "link", "meta", "base",
        "title", "svg", "math", "audio", "video", "source", "track", "canvas", "picture", "select", "textarea", "datalist",
        "dialog", "output", "progress", "meter", "keygen", "map", "area", "noembed");

    /// <summary>保留的屬性。其中幾個只在特定的元素上保留（<see cref="AttributeAllowedOn"/>）。</summary>
    private static readonly string[] KeptAttributes =
    [
        "align", "alt", "bgcolor", "border", "cellpadding", "cellspacing", "class", "color", "colspan", "dir", "face",
        "height", "hspace", "id", "lang", "name", "nowrap", "reversed", "rowspan", "scope", "size", "span", "start", "style",
        "summary", "title", "type", "valign", "vspace", "width", "headers", "abbr", "datetime", "open", "href", "src",
        "background",
    ];

    /// <summary>只在特定元素上保留的屬性與那些元素。</summary>
    private static readonly FrozenDictionary<string, FrozenSet<string>> AttributeAllowedOn = new Dictionary<string, FrozenSet<string>>
    {
        ["name"] = FrozenSet.Create(StringComparer.Ordinal, "a"),
        ["type"] = FrozenSet.Create(StringComparer.Ordinal, "ol", "ul", "li", "blockquote"),
        ["open"] = FrozenSet.Create(StringComparer.Ordinal, "details"),
        ["href"] = FrozenSet.Create(StringComparer.Ordinal, "a"),
        ["src"] = FrozenSet.Create(StringComparer.Ordinal, "img"),
        ["background"] = FrozenSet.Create(StringComparer.Ordinal, "table", "td", "th"),
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>以文字取代的表單欄位類型（取代為欄位的 <c>value</c>）；其他欄位直接移除。</summary>
    private static readonly FrozenSet<string> ButtonInputTypes = FrozenSet.Create(StringComparer.OrdinalIgnoreCase, "submit", "button", "reset");

    /// <summary>管線自己使用的類別名稱；郵件自己寫的一律移除，受信任頁面看到這些類別時一定是管線加上的。</summary>
    private static readonly string[] ReservedClasses = [QuoteDetector.QuoteClass, PlainTextPipeline.PlainClass];

    private static readonly MailHtmlSanitizer Sanitizer = CreateSanitizer();

    [GeneratedRegex(@"^#?(?:[0-9a-fA-F]{3}|[0-9a-fA-F]{6})$|^[a-zA-Z]+$", RegexOptions.CultureInvariant)]
    private static partial Regex LegacyColor();

    /// <summary>元素是否連同內容一起移除（含所有外來命名空間的元素，例如 SVG 與 MathML 之中的一切）。</summary>
    public static bool IsRemovedWithContent(IElement element) =>
        element.NamespaceUri != NamespaceNames.HtmlUri || RemovedWithContent.Contains(element.LocalName);

    /// <summary>
    /// 消毒整份文件。結果在 <c>body</c> 之中：<c>head</c> 的樣式元素移到 <c>body</c> 的開頭，
    /// <c>body</c> 自己的外觀屬性改由包住全部內容的 <c>div</c> 以樣式表達。
    /// </summary>
    /// <returns>郵件以 <c>meta</c> 宣告支援深色的配色方案（這個元素本身會被移除，所以在移除之前記下）。</returns>
    public static bool Sanitize(IHtmlDocument document)
    {
        IHtmlElement body = document.Body ?? throw new InvalidOperationException("The parsed document has no body.");
        bool declaresDark = RemoveElementsWithContent(document);
        MoveHeadStyles(document, body);
        ReplaceInputs(document, body);
        WrapBodyAttributes(document, body);
        RestrictAttributes(body);

        // 行內樣式先取下，消毒器處理完元素與屬性之後再逐一放回消毒過的樣式：
        // 同樣的樣式在電子報中常出現上百次，每種文字只處理一次
        List<(IElement Element, string Style)> styles = TakeInlineStyles(body);
        Sanitizer.SanitizeDom(document, body);
        RestoreInlineStyles(body, styles);

        foreach (IElement element in MailHtml.Elements(body).ToList())
        {
            RemoveReservedClasses(element);
            if (element.Is("a") && element.GetAttribute("href") is { } href)
            {
                SetOrRemove(element, "href", AllowedLink(href));
            }

            if (element.Is("style"))
            {
                CssPolicy.ApplyToStyleSheet(element);
            }
        }

        return declaresDark;
    }

    /// <summary>
    /// 連結可以保留的網址：<c>http</c>、<c>https</c>、<c>mailto</c> 與只有片段的 <c>#名稱</c>；其他（含相對網址）為 <see langword="null"/>。
    /// 先依瀏覽器的方式去掉前後的空白與控制字元、移除所有 tab 與換行，檢查的就是寫回的值。
    /// </summary>
    public static string? AllowedLink(string href)
    {
        string value = href.Replace("\t", string.Empty, StringComparison.Ordinal)
            .Replace("\n", string.Empty, StringComparison.Ordinal)
            .Replace("\r", string.Empty, StringComparison.Ordinal)
            .Trim(ControlOrSpace);
        if (value.StartsWith('#'))
        {
            return value;
        }

        int colon = value.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0)
        {
            return null;
        }

        string scheme = value[..colon];
        if (string.Equals(scheme, "mailto", StringComparison.OrdinalIgnoreCase))
        {
            return value;
        }

        bool web = string.Equals(scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            || string.Equals(scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
        return web && Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) && uri.Host.Length > 0 ? value : null;
    }

    private static readonly char[] ControlOrSpace = [.. Enumerable.Range(0, 0x21).Select(c => (char)c)];

    private static MailHtmlSanitizer CreateSanitizer()
    {
        // 從空白的設定開始：消毒器的預設清單比這裡寬，任何預設值都不能漏進來
        HtmlSanitizerOptions options = HtmlSanitizerOptions.Empty();
        options.AllowedTags.UnionWith(KeptElements);
        options.AllowedAttributes.UnionWith(KeptAttributes);

        // 網址屬性先擋下明顯不允許的協定（含以字元參照寫成的冒號）；細部的規則在之後的連結與資源步驟。
        // cid 與 data 留給資源步驟處理：前者對應內嵌部分，後者一律移除並記錄
        options.UriAttributes.UnionWith(["href", "src", "background"]);
        options.AllowedSchemes.UnionWith([Uri.UriSchemeHttp, Uri.UriSchemeHttps, Uri.UriSchemeMailto, "cid", "data"]);
        options.AllowedAtRules.UnionWith([CssRuleType.Style, CssRuleType.Media]);

        return new MailHtmlSanitizer(options)
        {
            KeepChildNodes = true,
            HtmlParserFactory = () => MailHtml.CssDocumentParser,
            DisallowCssPropertyValue = CssPolicy.DisallowedValue(),
        };
    }

    /// <summary>取下所有元素的 <c>style</c> 屬性，依文件順序傳回元素與原本的樣式。</summary>
    private static List<(IElement Element, string Style)> TakeInlineStyles(IHtmlElement body)
    {
        var styles = new List<(IElement, string)>();
        foreach (IElement element in MailHtml.Elements(body))
        {
            if (element.GetAttribute("style") is { } style)
            {
                styles.Add((element, style));
            }
        }

        foreach ((IElement element, _) in styles)
        {
            element.RemoveAttribute("style");
        }

        return styles;
    }

    /// <summary>把消毒過的樣式放回仍在文件中的元素；消毒後沒有剩下任何宣告的不放回。</summary>
    private static void RestoreInlineStyles(IHtmlElement body, List<(IElement Element, string Style)> styles)
    {
        List<(IElement Element, string Style)> remaining = [.. styles.Where(item => body.Contains(item.Element))];
        Dictionary<string, string?> sanitized = SanitizeInlineStyles([.. remaining.Select(item => item.Style).Distinct(StringComparer.Ordinal)]);
        foreach ((IElement element, string style) in remaining)
        {
            if (sanitized[style] is { } clean)
            {
                element.SetAttribute("style", clean);
            }
        }
    }

    /// <summary>
    /// 消毒行內樣式（每種文字一次）：放在空白文件中的元素上交給消毒器（與整份文件相同的 CSS 規則），再套用 <c>url()</c> 與固定定位的規則。
    /// 一份空白文件放多個元素，一次處理一批。
    /// </summary>
    private static Dictionary<string, string?> SanitizeInlineStyles(List<string> styles)
    {
        const int batchSize = 256;
        var sanitized = new Dictionary<string, string?>(styles.Count, StringComparer.Ordinal);
        for (int offset = 0; offset < styles.Count; offset += batchSize)
        {
            List<string> batch = styles.GetRange(offset, Math.Min(batchSize, styles.Count - offset));
            using IHtmlDocument template = MailHtml.CssDocumentParser.ParseDocument(string.Empty);
            IHtmlElement body = template.Body!;
            var holders = new List<IElement>(batch.Count);
            foreach (string style in batch)
            {
                IElement holder = template.CreateElement("div");
                holder.SetAttribute("style", style);
                body.AppendChild(holder);
                holders.Add(holder);
            }

            Sanitizer.SanitizeDom(template, body);
            for (int i = 0; i < batch.Count; i++)
            {
                sanitized[batch[i]] = holders[i].GetAttribute("style") is { Length: > 0 } clean ? CssPolicy.FinishInline(clean) : null;
            }
        }

        return sanitized;
    }
    /// <summary>移除連同內容移除的元素；傳回郵件是否以 <c>meta</c> 宣告支援深色。</summary>
    private static bool RemoveElementsWithContent(IHtmlDocument document)
    {
        bool declaresDark = false;
        var removing = new List<IElement>();
        foreach (IElement element in MailHtml.Elements(document))
        {
            if (element.Is("meta") && IsDarkColorSchemeMeta(element))
            {
                declaresDark = true;
            }

            if (IsRemovedWithContent(element))
            {
                removing.Add(element);
            }
        }

        DomEdit.Remove(removing);
        return declaresDark;
    }

    private static bool IsDarkColorSchemeMeta(IElement meta) =>
        meta.GetAttribute("name") is { } name
        && (name.Trim().Equals("color-scheme", StringComparison.OrdinalIgnoreCase)
            || name.Trim().Equals("supported-color-schemes", StringComparison.OrdinalIgnoreCase))
        && meta.GetAttribute("content") is { } content
        && content.Contains("dark", StringComparison.OrdinalIgnoreCase);

    /// <summary>郵件的內容只取 <c>body</c>；<c>head</c> 中只有樣式元素需要保留，依原本的順序移到 <c>body</c> 的開頭。</summary>
    private static void MoveHeadStyles(IHtmlDocument document, IHtmlElement body)
    {
        if (document.Head is not { } head)
        {
            return;
        }

        INode? reference = body.FirstChild;
        foreach (IElement style in MailHtml.Elements(head).Where(element => element.Is("style")).ToList())
        {
            body.InsertBefore(style, reference);
        }
    }

    /// <summary>按鈕類的表單欄位以它的文字取代，其他欄位移除。</summary>
    private static void ReplaceInputs(IHtmlDocument document, IHtmlElement body)
    {
        DomEdit.Replace([.. MailHtml.Elements(body).Where(element => element.Is("input")).Select(input =>
        {
            string type = input.GetAttribute("type")?.Trim() ?? string.Empty;
            string? value = input.GetAttribute("value");
            return ButtonInputTypes.Contains(type) && !string.IsNullOrEmpty(value)
                ? ((INode)input, new INode[] { document.CreateTextNode(value) })
                : ((INode)input, Array.Empty<INode>());
        })]);
    }

    /// <summary>
    /// 受信任頁面提供框架文件的 <c>body</c>，郵件自己的 <c>body</c> 元素不保留。它的背景、文字色、方向與語言
    /// 改由包住全部內容的 <c>div</c> 以樣式表達，之後與其他元素一樣經過消毒與資源改寫。
    /// </summary>
    private static void WrapBodyAttributes(IHtmlDocument document, IHtmlElement body)
    {
        var css = new StringBuilder();
        if (LegacyColorValue(body.GetAttribute("bgcolor")) is { } background)
        {
            css.Append("background-color: ").Append(background).Append("; ");
        }

        if (body.GetAttribute("background") is { Length: > 0 } image)
        {
            css.Append("background-image: url(\"").Append(CssString(image.Trim())).Append("\"); ");
        }

        if (LegacyColorValue(body.GetAttribute("text")) is { } text)
        {
            css.Append("color: ").Append(text).Append("; ");
        }

        css.Append(body.GetAttribute("style"));
        string? dir = body.GetAttribute("dir") ?? document.DocumentElement.GetAttribute("dir");
        string? lang = body.GetAttribute("lang") ?? document.DocumentElement.GetAttribute("lang");
        if (css.ToString().Trim().Length == 0 && dir is null && lang is null)
        {
            return;
        }

        IElement wrapper = document.CreateElement("div");
        SetIfPresent(wrapper, "style", css.ToString().Trim());
        SetIfPresent(wrapper, "dir", dir);
        SetIfPresent(wrapper, "lang", lang);

        // 樣式元素留在包裝之外（它們已在 body 的開頭），其餘依序移入
        INode? first = body.ChildNodes.SkipWhile(node => node.Is("style")).FirstOrDefault();
        foreach (INode node in first is null ? [] : DomEdit.DetachWithFollowing(first))
        {
            wrapper.AppendChild(node);
        }

        body.AppendChild(wrapper);
    }

    /// <summary>移除只在特定元素上保留的屬性；<c>blockquote</c> 的 <c>type</c> 只保留引文標記的 <c>cite</c>。</summary>
    private static void RestrictAttributes(IHtmlElement body)
    {
        foreach (IElement element in MailHtml.Elements(body))
        {
            foreach (IAttr attribute in element.Attributes.ToList())
            {
                if (AttributeAllowedOn.TryGetValue(attribute.Name, out FrozenSet<string>? elements) && !elements.Contains(element.LocalName))
                {
                    element.RemoveAttribute(attribute.Name);
                }
            }

            if (element.Is("blockquote") && element.GetAttribute("type") is { } type)
            {
                SetOrRemove(element, "type", type.Trim().Equals("cite", StringComparison.OrdinalIgnoreCase) ? "cite" : null);
            }
        }
    }

    private static void RemoveReservedClasses(IElement element)
    {
        // 大部分的類別都不含保留的名稱，先以字串判斷，不必為每個元素建立類別清單
        if (element.GetAttribute("class") is not { } classes || !classes.Contains("md-", StringComparison.Ordinal))
        {
            return;
        }

        element.ClassList.Remove(ReservedClasses);
        if (element.ClassList.Length == 0)
        {
            element.RemoveAttribute("class");
        }
    }

    /// <summary>舊式的色彩屬性值：只接受十六進位（可以省略 <c>#</c>）與色彩名稱，其他值不轉換。</summary>
    private static string? LegacyColorValue(string? value)
    {
        string? trimmed = value?.Trim();
        if (trimmed is null || !LegacyColor().IsMatch(trimmed))
        {
            return null;
        }

        return char.IsAsciiHexDigit(trimmed[0]) && trimmed.Length is 3 or 6 && trimmed.All(char.IsAsciiHexDigit) ? "#" + trimmed : trimmed;
    }

    private static string CssString(string value) => value
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("\"", "\\\"", StringComparison.Ordinal)
        .Replace("\n", "\\a ", StringComparison.Ordinal)
        .Replace("\r", string.Empty, StringComparison.Ordinal);

    private static void SetIfPresent(IElement element, string name, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            element.SetAttribute(name, value);
        }
    }

    private static void SetOrRemove(IElement element, string name, string? value)
    {
        if (value is null)
        {
            element.RemoveAttribute(name);
        }
        else if (value != element.GetAttribute(name))
        {
            element.SetAttribute(name, value);
        }
    }

    /// <summary>
    /// CSS 屬性的規則：除了會執行程式碼的 <c>behavior</c>、<c>-moz-binding</c> 這類屬性與自訂屬性（<c>--*</c>）之外都允許，
    /// 值另外由 <see cref="CssPolicy.DisallowedValue"/> 與網址的協定把關，<c>url()</c> 的位置由 <see cref="CssPolicy"/> 限制。
    /// </summary>
    private sealed class MailHtmlSanitizer(HtmlSanitizerOptions options) : HtmlSanitizer(options)
    {
        protected override bool IsAllowedCssProperty(string propertyName) =>
            !propertyName.Contains("behavior", StringComparison.OrdinalIgnoreCase)
            && !propertyName.Contains("binding", StringComparison.OrdinalIgnoreCase)
            && !propertyName.StartsWith("--", StringComparison.Ordinal);
    }
}
