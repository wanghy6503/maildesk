using System.Globalization;
using System.Text.RegularExpressions;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Compose.Editor;

/// <summary>編輯器的外觀與介面文字：<c>init</c> 的 <c>tokens</c>、<c>strings</c> 與 <c>language</c>。</summary>
public static partial class ComposeEditorAppearance
{
    /// <summary>編輯器一次最多接受的 CSS 變數數量。</summary>
    public const int MaxTokens = 500;

    private static readonly StringTable Text = ComposeEditorStrings.Table;

    /// <summary>
    /// 濾出編輯器接受的 CSS 變數。編輯器只接受 <c>--md-</c> 開頭的名稱，值只能是色彩、長度、純數字或字型，
    /// 有任何一個不合規就整則 <c>init</c> 拒絕，所以主機先濾掉：動態相關的變數（<c>--md-motion-</c>，時間與緩動曲線）一律不送，
    /// 其餘的值依與編輯器相同的規則檢查，不合規的略過；超過上限時只保留前面的。
    /// </summary>
    /// <param name="variables">主題服務提供的網頁用 CSS 變數（名稱到值）。</param>
    /// <returns>依原本順序、可以直接放進 <c>init</c> 的變數；值已去掉前後空白。</returns>
    public static IReadOnlyDictionary<string, string> FilterTokens(IEnumerable<KeyValuePair<string, string>> variables)
    {
        ArgumentNullException.ThrowIfNull(variables);
        var tokens = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string name, string raw) in variables)
        {
            if (tokens.Count == MaxTokens)
            {
                break;
            }

            if (name is null || raw is null || !TokenName().IsMatch(name) || name.StartsWith("--md-motion-", StringComparison.Ordinal))
            {
                continue;
            }

            string value = raw.Trim();
            if (ColorValue().IsMatch(value) || LengthValue().IsMatch(value) || IsFontValue(value))
            {
                tokens[name] = value;
            }
        }

        return tokens;
    }

    /// <summary>
    /// 編輯器的語言（頁面語言與拼字檢查）：介面語言是中文時為 <c>zh-TW</c>，其他（包含英文與虛擬語系）為 <c>en-US</c>。
    /// MailDesk 的介面只有這兩種語言。
    /// </summary>
    public static string LanguageFor(CultureInfo uiCulture)
    {
        ArgumentNullException.ThrowIfNull(uiCulture);
        return uiCulture.TwoLetterISOLanguageName == "zh" ? "zh-TW" : "en-US";
    }

    /// <summary>以目前的介面文化取得編輯器的介面文字，鍵是協定的鍵。</summary>
    public static IReadOnlyDictionary<string, string> Strings() => new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["quoteExpand"] = Text["QuoteExpand"],
        ["quoteCollapse"] = Text["QuoteCollapse"],
        ["quoteRemove"] = Text["QuoteRemove"],
        ["quoteMakeEditable"] = Text["QuoteMakeEditable"],
        ["quoteUnavailable"] = Text["QuoteUnavailable"],
        ["variablePlaceholder"] = Text["VariablePlaceholder"],
        ["imageAlt"] = Text["ImageAlt"],
    };

    /// <summary>字型的值：1 ～ 200 個英數字、空白、逗號、引號、連字號，或 U+3000 ～ U+9FFF 的字元（字型的中日韓名稱）。</summary>
    private static bool IsFontValue(string value) =>
        value.Length is >= 1 and <= 200
        && value.All(character => char.IsAsciiLetterOrDigit(character) || character is ' ' or ',' or '"' or '\'' or '-' || (character >= (char)0x3000 && character <= (char)0x9FFF));

    // 名稱與以下兩個值的規則（以及字型的規則）與編輯器頁面相同；任何一個比編輯器寬鬆都會讓整則 init 被拒絕
    [GeneratedRegex(@"^--md-[a-z0-9-]{1,64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex TokenName();

    [GeneratedRegex(@"^(?:#[0-9A-Fa-f]{3,8}|(?:rgb|rgba|hsl|hsla)\([0-9.,%\s/]+\)|[A-Za-z]{3,20})\z", RegexOptions.CultureInvariant)]
    private static partial Regex ColorValue();

    [GeneratedRegex(@"^-?[0-9]*\.?[0-9]+(?:px|em|rem|%|pt)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex LengthValue();
}
