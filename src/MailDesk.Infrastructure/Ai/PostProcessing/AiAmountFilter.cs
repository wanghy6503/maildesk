using System.Text;
using System.Text.RegularExpressions;

namespace MailDesk.Infrastructure.Ai.PostProcessing;

/// <summary>
/// 金額的過濾：模型擷取的金額必須像金額，而且出現在原文中，否則是空值。小模型很容易把郵件中附近的數字（訂單編號、數量、日期）
/// 填進金額的欄位，這一層與模型無關地把它們擋掉。
/// </summary>
/// <remarks>
/// 「像金額」是：有幣別符號（<c>$</c>、<c>NT$</c>、<c>€</c>、<c>£</c>、<c>¥</c> 等）或幣別代碼（<c>USD</c>、<c>TWD</c>、<c>EUR</c> 等），
/// 或中文的幣別（<c>元</c>、<c>新台幣</c>、<c>美金</c> 等），或剛好兩位小數（<c>1,234.50</c>）。
/// 費率與縮寫的數量（<c>$25/hr</c>、<c>$150K/yr</c>、<c>$3 per month</c>）不是一筆金額，一律排除。
/// </remarks>
public static partial class AiAmountFilter
{
    /// <summary>
    /// 通過時傳回去掉前後空白、引號的金額文字；不像金額、是費率，或不在 <paramref name="source"/> 中時為 <see langword="null"/>。
    /// </summary>
    /// <param name="value">模型擷取的金額。</param>
    /// <param name="source">來源郵件的原文。</param>
    public static string? Accept(string? value, string? source)
    {
        if (AiTextMatch.IsNoValue(value))
        {
            return null;
        }

        string amount = AiTextMatch.Unwrap(value);
        return LooksLikeAmount(amount) && AiTextMatch.OccursIn(amount, source) ? amount : null;
    }

    /// <summary>文字像一筆金額（規則見類別說明）。</summary>
    public static bool LooksLikeAmount(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        string text = value.Normalize(NormalizationForm.FormKC).Trim();
        if (Rate().IsMatch(text))
        {
            return false;
        }

        return SymbolAmount().IsMatch(text) || CodeAmount().IsMatch(text) || ChineseAmount().IsMatch(text) || TwoDecimals().IsMatch(text);
    }

    // 數字：可以有千分位的逗號與小數
    private const string Number = @"\d{1,3}(?:,\d{3})+(?:\.\d+)?|\d+(?:\.\d+)?";

    private const string Codes = "USD|TWD|NTD|EUR|GBP|JPY|CNY|RMB|HKD|KRW|SGD|AUD|CAD|CHF|NZD|INR|THB|MYR|PHP|IDR|VND";

    [GeneratedRegex(@"(?:US\$|NT\$|HK\$|S\$|A\$|C\$|NZ\$|R\$|\$|\u20AC|\u00A3|\u00A5|\u20A9|\u20B9|\u20AB|\u0E3F)\s?-?(?:" + Number + ")", RegexOptions.CultureInvariant)]
    private static partial Regex SymbolAmount();

    [GeneratedRegex(@"(?:\b(?:" + Codes + @")\s?-?(?:" + Number + @"))|(?:(?:" + Number + @")\s?(?:" + Codes + @")\b)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex CodeAmount();

    // 數字之後的元、圓、円、塊，或數字之前的新台幣、新臺幣、台幣、臺幣、人民幣、人民币、美金、美元、日圓、日幣、日元、歐元、港幣、韓元
    [GeneratedRegex(
        @"(?:(?:" + Number + @")\s?(?:\u5143|\u5713|\u5186|\u584A))"
        + @"|(?:(?:\u65B0\u53F0\u5E63|\u65B0\u81FA\u5E63|\u53F0\u5E63|\u81FA\u5E63|\u4EBA\u6C11\u5E63|\u4EBA\u6C11\u5E01|\u7F8E\u91D1|\u7F8E\u5143|\u65E5\u5713|\u65E5\u5E63|\u65E5\u5143|\u6B50\u5143|\u6E2F\u5E63|\u97D3\u5143)\s?(?:" + Number + "))",
        RegexOptions.CultureInvariant)]
    private static partial Regex ChineseAmount();

    [GeneratedRegex(@"(?<![\d.])\d{1,3}(?:,\d{3})*\.\d{2}(?![\d.])|(?<![\d.,])\d+\.\d{2}(?![\d.])", RegexOptions.CultureInvariant)]
    private static partial Regex TwoDecimals();

    // 費率與縮寫的數量：數字之後接 K、M、B（千、百萬、十億），或接 /單位、per 單位
    [GeneratedRegex(@"\d\s?[kmb]\b|\d\s?(?:/|per\s)\s?(?:h|hr|hour|d|day|wk|week|mo|month|yr|year|annum|unit|item|person|user|seat)\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Rate();
}
