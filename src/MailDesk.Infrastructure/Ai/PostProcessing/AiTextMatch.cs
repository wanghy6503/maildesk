using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MailDesk.Infrastructure.Ai.PostProcessing;

/// <summary>
/// 比對模型抄錄的值是否真的出現在原文中：這是幻覺的過濾器，與模型無關。比較之前兩邊都正規化：
/// NFKC（全形與半形一致）、去掉格式字元（零寬度空白等）、不分大小寫、連續的空白合成一個空格、數字去掉千分位的逗號。
/// </summary>
public static partial class AiTextMatch
{
    // 模型常在抄錄的值前後加上的引號與括號，比對時去掉
    private const string Wrappers = "\"'`\u201C\u201D\u2018\u2019\u300C\u300D\u300E\u300F\u00AB\u00BB()[]";

    // 模型以這些文字表示「沒有值」（比較前已正規化成小寫）；中文是：無、无、未提供、不明、未知、沒有、没有
    private static readonly FrozenSet<string> NoValueWords = FrozenSet.Create(
        StringComparer.Ordinal,
        "null", "none", "n/a", "na", "nil", "unknown", "not provided", "not specified", "not mentioned", "unspecified", "tbd", "-", "--", "?",
        "\u7121", "\u65E0", "\u672A\u63D0\u4F9B", "\u4E0D\u660E", "\u672A\u77E5", "\u6C92\u6709", "\u6CA1\u6709");

    /// <summary>
    /// 正規化：NFKC、去掉格式字元、小寫、連續的空白合成一個空格並去掉前後的空白、數字之間的千分位逗號去掉。
    /// </summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        string normalized = text.Normalize(NormalizationForm.FormKC);
        var builder = new StringBuilder(normalized.Length);
        bool pendingSpace = false;
        foreach (char c in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.Format)
            {
                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            builder.Append(char.ToLowerInvariant(c));
        }

        return ThousandsSeparator().Replace(builder.ToString(), string.Empty);
    }

    /// <summary>
    /// <paramref name="value"/> 正規化之後（去掉前後的引號與括號）是否出現在正規化的 <paramref name="source"/> 中。空白的值一律不算出現。
    /// </summary>
    public static bool OccursIn(string? value, string? source)
    {
        string needle = Normalize(Unwrap(value));
        return needle.Length > 0 && Normalize(source).Contains(needle, StringComparison.Ordinal);
    }

    /// <summary>模型以文字表示沒有值（空白、<c>null</c>、<c>none</c>、<c>n/a</c>、「未提供」等）。</summary>
    public static bool IsNoValue(string? value)
    {
        string normalized = Normalize(Unwrap(value));
        return normalized.Length == 0 || NoValueWords.Contains(normalized);
    }

    /// <summary>去掉前後的空白、引號與括號。</summary>
    public static string Unwrap(string? value) => (value ?? string.Empty).Trim().Trim(Wrappers.ToCharArray()).Trim();

    [GeneratedRegex(@"(?<=\d),(?=\d{3}(?!\d))", RegexOptions.CultureInvariant)]
    private static partial Regex ThousandsSeparator();
}
