using System.Globalization;
using System.Text.RegularExpressions;
using AngleSharp;
using AngleSharp.Css;
using AngleSharp.Css.Dom;
using AngleSharp.Dom;

namespace MailDesk.Infrastructure.Rendering;

/// <summary>
/// 郵件 CSS 的規則（消毒器處理屬性名稱與規則類型之後的部分）：任何 <c>url()</c> 只留在背景圖片中，
/// 其他宣告中出現時整個宣告移除；<c>position: fixed</c> 改為 <c>absolute</c>；樣式元素的內容重新寫回時不可能結束元素本身。
/// </summary>
internal static partial class CssPolicy
{
    /// <summary>唯一可以帶有 <c>url()</c> 的屬性（<c>background</c> 縮寫展開後也落在這裡）。</summary>
    public const string BackgroundImage = "background-image";

    /// <summary>屬性的縮寫與展開關係（只讀的屬性資料）。</summary>
    private static readonly DefaultDeclarationFactory Properties = new();

    /// <summary>
    /// 消毒器在每個宣告的值（解除跳脫與註解之後）上比對，符合就移除整個宣告：
    /// 角括號、以字串載入圖片的函式（<c>image-set</c>、<c>image</c>、<c>src</c>）、
    /// 引用其他值而可能藏住網址的函式（<c>var</c>、<c>attr</c>、<c>env</c>），以及舊式瀏覽器會執行的運算式。
    /// </summary>
    [GeneratedRegex(@"[<>]|image-set\s*\(|(?<![\w-])image\s*\(|(?<![\w-])src\s*\(|(?<![\w-])var\s*\(|(?<![\w-])attr\s*\(|(?<![\w-])env\s*\(|expression|javascript:|vbscript:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    public static partial Regex DisallowedValue();

    /// <summary>值中是否有 <c>url(</c>（含舊式瀏覽器接受的變形字母與括號前的空白）。</summary>
    [GeneratedRegex(@"[uU][rR\u0280][lL\u029F]\s*\(", RegexOptions.CultureInvariant)]
    private static partial Regex UrlFunction();

    [GeneratedRegex(@"\\([0-9a-fA-F]{1,6})\s?|\\([^\r\n\f0-9a-fA-F])", RegexOptions.CultureInvariant)]
    private static partial Regex Escape();

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex Comment();

    /// <summary>
    /// CSS 物件模型序列化的 <c>url(...)</c>：群組 1 是雙引號字串、2 是單引號字串、3 是沒有引號的網址。
    /// </summary>
    [GeneratedRegex(@"url\(\s*(?:""((?:[^""\\]|\\.)*)""|'((?:[^'\\]|\\.)*)'|([^)""'\s]*))\s*\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    public static partial Regex UrlToken();

    /// <summary>
    /// 解除 CSS 的跳脫並移除註解，只用來<em>判斷</em>；寫回的一律是 CSS 物件模型自己的序列化，
    /// 否則跳脫過的引號會在寫回後結束字串，讓後面的文字變成新的宣告。
    /// </summary>
    public static string Decode(string css)
    {
        string decoded = Escape().Replace(css, match => match.Groups[1].Success
            ? CodePoint(match.Groups[1].Value)
            : match.Groups[2].Value);
        return Comment().Replace(decoded, string.Empty);
    }

    /// <summary>值中 <c>url(</c> 的個數（解除跳脫之後）。</summary>
    public static int UrlFunctionCount(string value) => UrlFunction().Count(Decode(value));

    /// <summary>解開 CSS 字串中的跳脫，取得字串真正的內容。</summary>
    public static string Unescape(string value) => Escape().Replace(value, match => match.Groups[1].Success
        ? CodePoint(match.Groups[1].Value)
        : match.Groups[2].Value);

    /// <summary>解析一段行內樣式（宣告的清單）；無法解析時是空的宣告。</summary>
    public static ICssStyleDeclaration ParseInline(string style) =>
        MailHtml.CssParser.ParseDeclaration(style) ?? MailHtml.CssParser.ParseDeclaration(string.Empty)!;

    /// <summary>解析樣式元素的內容。</summary>
    public static ICssStyleSheet ParseSheet(string css) => MailHtml.CssParser.ParseStyleSheet(css);

    /// <summary>
    /// 對消毒器處理過的一段行內樣式套用 <c>url()</c> 與固定定位的規則，傳回最後的文字；沒有剩下任何宣告時為 <see langword="null"/>。
    /// 傳回的是 CSS 物件模型的序列化，瀏覽器讀到的就是這裡檢查過的宣告。
    /// </summary>
    public static string? FinishInline(string style)
    {
        ICssStyleDeclaration declaration = ParseInline(style);
        Apply(declaration);
        return declaration.Length == 0 ? null : declaration.CssText;
    }

    /// <summary>
    /// 套用到樣式元素的每一條規則後寫回元素。只允許一般規則與 <c>@media</c>（消毒器已移除其他規則，這裡再次確認）；
    /// 寫回時把 <c>&lt;</c> 改為 CSS 的跳脫，元素的內容不可能出現 <c>&lt;/style</c>。
    /// </summary>
    public static void ApplyToStyleSheet(IElement styleElement)
    {
        ICssStyleSheet sheet = ParseSheet(styleElement.TextContent);
        foreach (ICssStyleDeclaration style in Declarations(sheet, removeOthers: true))
        {
            Apply(style);
        }

        WriteBack(styleElement, sheet);
    }

    /// <summary>依順序列出樣式表中所有一般規則的宣告（含 <c>@media</c> 之中的）。</summary>
    public static IEnumerable<ICssStyleDeclaration> Declarations(ICssStyleSheet sheet) => Declarations(sheet, removeOthers: false);

    /// <summary>依順序列出樣式表中的 <c>@media</c> 規則（含巢狀的）。</summary>
    public static IEnumerable<ICssMediaRule> MediaRules(ICssStyleSheet sheet)
    {
        var stack = new Stack<ICssRule>(sheet.Rules.Reverse());
        while (stack.Count > 0)
        {
            ICssRule rule = stack.Pop();
            if (rule is ICssMediaRule media)
            {
                yield return media;
                foreach (ICssRule child in media.Rules.Reverse())
                {
                    stack.Push(child);
                }
            }
        }
    }

    /// <summary>把修改過的樣式表寫回樣式元素（規則之間一律以 LF 分隔，輸出不隨作業系統改變）。</summary>
    public static void WriteBack(IElement styleElement, ICssStyleSheet sheet) =>
        styleElement.TextContent = sheet.ToCss().ReplaceLineEndings("\n").Replace("<", "\\3c ", StringComparison.Ordinal);

    /// <summary>套用 <c>url()</c> 只留在背景圖片中、固定定位改為絕對定位的規則。</summary>
    public static void Apply(ICssStyleDeclaration style)
    {
        var removing = new List<string>();
        bool fixedPosition = false;
        bool important = false;
        foreach (ICssProperty property in style)
        {
            string name = property.Name;
            string value = Decode(property.Value);
            if (!string.Equals(name, BackgroundImage, StringComparison.OrdinalIgnoreCase) && UrlFunction().IsMatch(value))
            {
                removing.Add(name);
            }
            else if (string.Equals(name, "position", StringComparison.OrdinalIgnoreCase)
                && string.Equals(value.Trim(), "fixed", StringComparison.OrdinalIgnoreCase))
            {
                fixedPosition = true;
                important = property.IsImportant;
            }
        }

        foreach (string name in removing)
        {
            RemoveDeclaration(style, name);
        }

        // 固定定位會讓內容停在框架的可見範圍不隨捲動，改為一般的絕對定位
        if (fixedPosition)
        {
            style.SetProperty("position", "absolute", important ? "important" : null);
        }
    }

    /// <summary>
    /// 背景只剩預設值：除了背景圖片之外的背景屬性都沒有指定或是 <c>initial</c>。這時移除整個背景比寫成 <c>none</c> 乾淨
    /// （物件模型會把只有預設值的縮寫序列化成空的值）。
    /// </summary>
    public static bool BackgroundHasOnlyImage(ICssStyleDeclaration style) =>
        (Properties.Create("background")?.Longhands ?? []).All(name =>
            string.Equals(name, BackgroundImage, StringComparison.OrdinalIgnoreCase)
            || style.GetPropertyValue(name) is "" or "initial");

    /// <summary>
    /// 移除一個宣告。它是縮寫展開的一部分時連同縮寫的其他部分一起移除：宣告是作者寫的整個縮寫，
    /// 只拿掉一部分時物件模型會把剩下的部分序列化成空的值。
    /// </summary>
    public static void RemoveDeclaration(ICssStyleDeclaration style, string name)
    {
        foreach (string shorthand in Properties.Create(name)?.Shorthands ?? [])
        {
            style.RemoveProperty(shorthand);
        }

        style.RemoveProperty(name);
    }

    private static List<ICssStyleDeclaration> Declarations(ICssStyleSheet sheet, bool removeOthers)
    {
        var lists = new Stack<ICssRuleList>();
        lists.Push(sheet.Rules);
        var found = new List<ICssStyleDeclaration>();
        while (lists.Count > 0)
        {
            ICssRuleList rules = lists.Pop();
            for (int i = 0; i < rules.Length; i++)
            {
                switch (rules[i])
                {
                    case ICssStyleRule rule:
                        found.Add(rule.Style);
                        break;
                    case ICssMediaRule media:
                        lists.Push(media.Rules);
                        break;
                    default:
                        if (removeOthers)
                        {
                            RemoveRule(sheet, rules[i]);
                            i--;
                        }

                        break;
                }
            }
        }

        return found;
    }

    private static void RemoveRule(ICssStyleSheet sheet, ICssRule rule)
    {
        if (rule.Parent is ICssGroupingRule group)
        {
            group.RemoveAt(IndexOf(group.Rules, rule));
        }
        else
        {
            sheet.RemoveAt(IndexOf(sheet.Rules, rule));
        }
    }

    private static int IndexOf(ICssRuleList rules, ICssRule rule)
    {
        for (int i = 0; i < rules.Length; i++)
        {
            if (ReferenceEquals(rules[i], rule))
            {
                return i;
            }
        }

        throw new InvalidOperationException("The rule is not in its parent's rule list.");
    }

    private static string CodePoint(string hex)
    {
        int value = int.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return value is 0 or > 0x10FFFF or (>= 0xD800 and <= 0xDFFF) ? "\uFFFD" : char.ConvertFromUtf32(value);
    }
}
