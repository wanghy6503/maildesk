using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;

namespace MailDesk.Infrastructure.Tests.Rendering;

/// <summary>
/// 以規則檢查框架文件：把它放進受信任頁面組出的框架文件中，以 HTML5 解析器重新解析（不執行指令碼，與沙箱框架相同），
/// 確認瀏覽器得到的樹只有允許的元素與屬性、沒有事件屬性與指令碼、沒有可以送出資料的元素、連結只有允許的協定、
/// CSS 沒有外部的 <c>url()</c>，而且 <c>data:</c> 網址只有主機產生的。清單依產品的消毒規則獨立寫在這裡，不引用實作。
/// </summary>
internal static partial class SafeOutput
{
    private static readonly HashSet<string> Elements = new(StringComparer.Ordinal)
    {
        "a", "abbr", "address", "b", "bdi", "bdo", "big", "blockquote", "br", "caption", "center", "cite", "code", "col",
        "colgroup", "dd", "del", "details", "dfn", "div", "dl", "dt", "em", "figcaption", "figure", "font", "h1", "h2", "h3",
        "h4", "h5", "h6", "hr", "i", "img", "ins", "kbd", "li", "mark", "ol", "p", "pre", "q", "s", "samp", "small", "span",
        "strike", "strong", "style", "sub", "summary", "sup", "table", "tbody", "td", "tfoot", "th", "thead", "time", "tr",
        "tt", "u", "ul", "var", "wbr",
    };

    private static readonly HashSet<string> Attributes = new(StringComparer.Ordinal)
    {
        "align", "alt", "bgcolor", "border", "cellpadding", "cellspacing", "class", "color", "colspan", "dir", "face",
        "height", "hspace", "id", "lang", "nowrap", "reversed", "rowspan", "scope", "size", "span", "start", "style",
        "summary", "title", "valign", "vspace", "width", "headers", "abbr", "datetime",
    };

    private static readonly Dictionary<string, string[]> RestrictedAttributes = new(StringComparer.Ordinal)
    {
        ["name"] = ["a"],
        ["type"] = ["ol", "ul", "li", "blockquote"],
        ["open"] = ["details"],
        ["href"] = ["a"],
        ["src"] = ["img"],
        ["background"] = ["table", "td", "th"],
    };

    /// <summary>管線的空白佔位（1×1 透明的 GIF）。</summary>
    public const string Placeholder = "data:image/gif;base64,R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7";

    private static readonly HtmlParser Parser = new(new HtmlParserOptions { IsScripting = false });

    [GeneratedRegex(@"^data:image/(?:png|gif|jpeg|webp);base64,[A-Za-z0-9+/]+=*$")]
    private static partial Regex HostDataUrl();

    [GeneratedRegex(@"\\([0-9a-fA-F]{1,6})\s?|\\(.)")]
    private static partial Regex CssEscape();

    [GeneratedRegex(@"url\(\s*""?([^"")]*)", RegexOptions.IgnoreCase)]
    private static partial Regex CssUrl();

    [GeneratedRegex(@"expression|behavior|-moz-binding|@import|@font-face|image-set|position:\s*fixed|javascript:|vbscript:", RegexOptions.IgnoreCase)]
    private static partial Regex ForbiddenCss();

    /// <summary>
    /// 檢查框架文件。<paramref name="allowedImages"/> 是測試提供的圖片產生的 <c>data:</c> 網址（佔位一律允許）。
    /// </summary>
    public static void Assert(string frameContent, IReadOnlyCollection<string>? allowedImages = null)
    {
        allowedImages ??= [];
        string document = "<!doctype html><html><head><meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'\"></head><body>"
            + frameContent + "</body></html>";
        using IHtmlDocument parsed = Parser.ParseDocument(document);
        List<string> violations = [];

        foreach (INode node in Descendants(parsed.Body!))
        {
            if (node is IComment)
            {
                violations.Add("comment node");
            }

            if (node is not IElement element)
            {
                continue;
            }

            string name = element.LocalName;
            if (element.NamespaceUri != "http://www.w3.org/1999/xhtml" || !Elements.Contains(name))
            {
                violations.Add($"element <{name}> ({element.NamespaceUri})");
            }

            foreach (IAttr attribute in element.Attributes)
            {
                string attributeName = attribute.Name;
                if (attributeName.StartsWith("on", StringComparison.OrdinalIgnoreCase))
                {
                    violations.Add($"event attribute {attributeName} on <{name}>");
                }

                if (!Attributes.Contains(attributeName)
                    && !(RestrictedAttributes.TryGetValue(attributeName, out string[]? on) && on.Contains(name)))
                {
                    violations.Add($"attribute {attributeName} on <{name}>");
                }

                string value = attribute.Value;
                if (value.Contains("javascript:", StringComparison.OrdinalIgnoreCase) || value.Contains("vbscript:", StringComparison.OrdinalIgnoreCase))
                {
                    violations.Add($"script URL in {attributeName} on <{name}>");
                }
            }

            if (element.GetAttribute("href") is { } href && !IsAllowedLink(href))
            {
                violations.Add($"link {href}");
            }

            foreach (string imageAttribute in new[] { "src", "background" })
            {
                if (element.GetAttribute(imageAttribute) is { } image && !IsHostImage(image, allowedImages))
                {
                    violations.Add($"{imageAttribute} {Shorten(image)}");
                }
            }

            if (element.GetAttribute("style") is { } style)
            {
                CheckCss(style, allowedImages, violations);
            }

            if (name == "style")
            {
                CheckCss(element.TextContent, allowedImages, violations);
                if (element.TextContent.Contains('<', StringComparison.Ordinal))
                {
                    violations.Add("'<' inside a style element");
                }
            }
        }

        Xunit.Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    private static void CheckCss(string css, IReadOnlyCollection<string> allowedImages, List<string> violations)
    {
        string decoded = DecodeCss(css);
        if (ForbiddenCss().Match(decoded) is { Success: true } forbidden)
        {
            violations.Add($"CSS {forbidden.Value}");
        }

        foreach (Match url in CssUrl().Matches(decoded))
        {
            if (!IsHostImage(url.Groups[1].Value, allowedImages))
            {
                violations.Add($"CSS url({Shorten(url.Groups[1].Value)})");
            }
        }
    }

    /// <summary>解除 CSS 的跳脫並移除註解，與瀏覽器讀到的文字相同。</summary>
    private static string DecodeCss(string css)
    {
        string unescaped = CssEscape().Replace(css, match =>
        {
            if (!match.Groups[1].Success)
            {
                return match.Groups[2].Value;
            }

            int code = Convert.ToInt32(match.Groups[1].Value, 16);
            return code is > 0 and <= 0x10FFFF and (< 0xD800 or > 0xDFFF) ? char.ConvertFromUtf32(code) : "�";
        });
        return Regex.Replace(unescaped, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
    }

    private static bool IsAllowedLink(string href) =>
        href.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
        || href.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
        || href.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)
        || href.StartsWith('#');

    private static bool IsHostImage(string url, IReadOnlyCollection<string> allowedImages) =>
        HostDataUrl().IsMatch(url) && (url == Placeholder || allowedImages.Contains(url));

    private static string Shorten(string value) => value.Length > 80 ? value[..80] + "…" : value;

    private static IEnumerable<INode> Descendants(INode root)
    {
        var stack = new Stack<INode>([root]);
        while (stack.Count > 0)
        {
            INode node = stack.Pop();
            if (node != root)
            {
                yield return node;
            }

            for (int i = node.ChildNodes.Length - 1; i >= 0; i--)
            {
                stack.Push(node.ChildNodes[i]);
            }
        }
    }
}
