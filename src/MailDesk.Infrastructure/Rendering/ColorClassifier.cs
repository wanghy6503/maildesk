using System.Globalization;
using System.Text.RegularExpressions;
using AngleSharp.Css.Dom;
using AngleSharp.Dom;
using MailDesk.Core.Reading;

namespace MailDesk.Infrastructure.Rendering;

/// <summary>
/// 郵件框架色彩處理的判斷（只判斷，框架的底色與紙面由閱讀頁依結果繪製）。淺色主題與使用者選擇以原色顯示時一律原色；
/// 其他時候：郵件宣告支援深色時由郵件自己調整；沒有任何背景而且文字色只有黑或接近黑時以主題的顏色顯示；其餘在白色的紙面上以原色顯示。
/// </summary>
internal static partial class ColorClassifier
{
    // 每個色版都不超過這個值的顏色算接近黑
    private const int NearBlackChannel = 0x40;

    private static readonly string[] BackgroundElements = ["table", "td", "div"];

    [GeneratedRegex(@"^rgba?\(\s*(\d+(?:\.\d+)?)\s*,\s*(\d+(?:\.\d+)?)\s*,\s*(\d+(?:\.\d+)?)\s*(?:,\s*(\d+(?:\.\d+)?)\s*)?\)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Rgba();

    /// <summary>判斷一個 HTML 內文部分（已消毒、資源已改寫）的色彩處理方式。</summary>
    /// <param name="root">內文的根元素。</param>
    /// <param name="declaresDarkByMeta">郵件以 <c>meta</c> 宣告支援深色（消毒時記下）。</param>
    /// <param name="context">顯示的情境。</param>
    public static ColorTreatment ClassifyHtml(IElement root, bool declaresDarkByMeta, MessageRenderContext context)
    {
        if (context.ColorScheme == ReaderColorScheme.Light || context.ShowOriginalColors)
        {
            return ColorTreatment.OriginalOnPaper;
        }

        // 每種樣式文字只解析一次：同樣的行內樣式常出現上百次
        var parsed = new Dictionary<string, ICssStyleDeclaration>(StringComparer.Ordinal);
        var inline = new List<(IElement Element, ICssStyleDeclaration Style)>();
        var sheets = new List<ICssStyleSheet>();
        foreach (IElement element in MailHtml.Elements(root))
        {
            if (element.Is("style"))
            {
                sheets.Add(CssPolicy.ParseSheet(element.TextContent));
            }
            else if (element.GetAttribute("style") is { } text)
            {
                if (!parsed.TryGetValue(text, out ICssStyleDeclaration? style))
                {
                    style = CssPolicy.ParseInline(text);
                    parsed[text] = style;
                }

                inline.Add((element, style));
            }
        }

        List<ICssStyleDeclaration> declarations = [.. parsed.Values, .. sheets.SelectMany(CssPolicy.Declarations)];
        if (declaresDarkByMeta || DeclaresDark(declarations, sheets))
        {
            return ColorTreatment.MailAdapts;
        }

        return !HasBackground(root, inline, sheets) && TextIsBlack(root, declarations) ? ColorTreatment.Theme : ColorTreatment.OriginalOnPaper;
    }

    /// <summary>多個內文部分合併：任何一個需要紙面時用紙面，其次是郵件自己調整，都不需要時以主題的顏色顯示。</summary>
    public static ColorTreatment Combine(ColorTreatment first, ColorTreatment second) =>
        first == ColorTreatment.OriginalOnPaper || second == ColorTreatment.OriginalOnPaper ? ColorTreatment.OriginalOnPaper
        : first == ColorTreatment.MailAdapts || second == ColorTreatment.MailAdapts ? ColorTreatment.MailAdapts
        : ColorTreatment.Theme;

    /// <summary><c>color-scheme</c> 含 <c>dark</c>，或有 <c>prefers-color-scheme: dark</c> 的規則。</summary>
    private static bool DeclaresDark(List<ICssStyleDeclaration> declarations, List<ICssStyleSheet> sheets)
    {
        bool media = sheets.SelectMany(CssPolicy.MediaRules).Any(rule =>
            rule.Media.MediaText.Contains("prefers-color-scheme", StringComparison.OrdinalIgnoreCase)
            && rule.Media.MediaText.Contains("dark", StringComparison.OrdinalIgnoreCase));
        return media || declarations.Any(style =>
            style.GetPropertyValue("color-scheme").Contains("dark", StringComparison.OrdinalIgnoreCase)
            || style.GetPropertyValue("supported-color-schemes").Contains("dark", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 有沒有指定背景：<c>table</c>、<c>td</c>、<c>div</c>（含代表郵件 <c>body</c> 的包裝）的 <c>bgcolor</c>、<c>background</c> 或背景樣式，
    /// 或樣式表中任何規則的背景（無法得知規則套用在哪些元素上，一律算有背景）。
    /// </summary>
    private static bool HasBackground(IElement root, List<(IElement Element, ICssStyleDeclaration Style)> inline, List<ICssStyleSheet> sheets)
    {
        if (MailHtml.Elements(root).Any(element => IsBackgroundElement(element) && (element.HasAttribute("bgcolor") || element.HasAttribute("background")))
            || inline.Any(item => IsBackgroundElement(item.Element) && SetsBackground(item.Style)))
        {
            return true;
        }

        return sheets.SelectMany(CssPolicy.Declarations).Any(SetsBackground);
    }

    private static bool SetsBackground(ICssStyleDeclaration style)
    {
        string image = style.GetPropertyValue("background-image").Trim();
        if (image.Length > 0 && !image.Equals("none", StringComparison.OrdinalIgnoreCase) && !IsDefaultKeyword(image))
        {
            return true;
        }

        string color = style.GetPropertyValue("background-color").Trim();
        return color.Length > 0 && !IsDefaultKeyword(color) && (ParseColor(color) is not { } rgba || rgba.Alpha > 0);
    }

    /// <summary>指定的文字色（<c>font</c> 的 <c>color</c>、行內樣式與樣式表的 <c>color</c>）都是黑或接近黑；沒有指定任何文字色也算。</summary>
    private static bool TextIsBlack(IElement root, List<ICssStyleDeclaration> declarations)
    {
        foreach (IElement element in MailHtml.Elements(root))
        {
            if (element.Is("font") && element.GetAttribute("color") is { } legacy && !IsNearBlack(LegacyColor(legacy)))
            {
                return false;
            }
        }

        return declarations.All(style =>
        {
            string color = style.GetPropertyValue("color").Trim();
            return color.Length == 0 || IsDefaultKeyword(color) || IsNearBlack(ParseColor(color));
        });
    }

    private static bool IsBackgroundElement(IElement element) => BackgroundElements.Any(element.Is);

    private static bool IsNearBlack((double Red, double Green, double Blue, double Alpha)? color) =>
        color is { } rgba && rgba.Red <= NearBlackChannel && rgba.Green <= NearBlackChannel && rgba.Blue <= NearBlackChannel;

    private static bool IsDefaultKeyword(string value) =>
        value.Equals("initial", StringComparison.OrdinalIgnoreCase)
        || value.Equals("inherit", StringComparison.OrdinalIgnoreCase)
        || value.Equals("unset", StringComparison.OrdinalIgnoreCase)
        || value.Equals("revert", StringComparison.OrdinalIgnoreCase)
        || value.Equals("currentcolor", StringComparison.OrdinalIgnoreCase)
        || value.Equals("transparent", StringComparison.OrdinalIgnoreCase);

    /// <summary>舊式色彩屬性的值，經 CSS 解析器正規化（十六進位可以省略 <c>#</c>）。</summary>
    private static (double, double, double, double)? LegacyColor(string value)
    {
        string trimmed = value.Trim();
        if (trimmed.Length is 3 or 6 && trimmed.All(char.IsAsciiHexDigit))
        {
            trimmed = "#" + trimmed;
        }

        return MailHtml.CssParser.ParseDeclaration("color: " + trimmed)?.GetPropertyValue("color") is { } color ? ParseColor(color) : null;
    }

    /// <summary>CSS 物件模型正規化後的 <c>rgba(…)</c>；其他寫法（含無法解讀的值）為 <see langword="null"/>。</summary>
    private static (double Red, double Green, double Blue, double Alpha)? ParseColor(string value)
    {
        Match match = Rgba().Match(value.Trim());
        if (!match.Success)
        {
            return null;
        }

        double Number(int group) => double.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);
        return (Number(1), Number(2), Number(3), match.Groups[4].Success ? Number(4) : 1);
    }
}
