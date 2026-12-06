namespace MailDesk.Core.Search;

/// <summary><see cref="ISearchTextNormalizer"/> 的輔助方法。</summary>
public static class SearchTextNormalizerExtensions
{
    /// <summary>
    /// 一段查詢文字要尋找的值：原文；簡繁通用開啟而正規化值與原文不同時，另外加上正規化值。
    /// 信內尋找以它同時尋找原文與正規化值，所以輸入簡體或繁體都找得到轉換後顯示的文字。
    /// </summary>
    /// <param name="normalizer">簡繁通用的正規化。</param>
    /// <param name="text">查詢文字，原樣作為第一個值。</param>
    /// <returns>一或兩個值，原文在前。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="normalizer"/> 或 <paramref name="text"/> 是 <see langword="null"/>。</exception>
    public static IReadOnlyList<string> QueryValues(this ISearchTextNormalizer normalizer, string text)
    {
        ArgumentNullException.ThrowIfNull(normalizer);
        ArgumentNullException.ThrowIfNull(text);
        return normalizer.Normalize(text) is { } normalized ? [text, normalized] : [text];
    }
}
