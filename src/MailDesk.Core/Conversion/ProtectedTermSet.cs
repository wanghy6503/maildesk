namespace MailDesk.Core.Conversion;

/// <summary>
/// 使用者的保護詞（姓名、公司、產品、技術詞）：出現在文字中時不轉換。以原文比對（序數比較，區分大小寫），
/// 同一個位置有多個保護詞時取最長的。不可變，可以由多個執行緒同時使用；清單改變時建立新的物件。
/// </summary>
/// <remarks>
/// 比對的是轉換前的原文，所以保護簡體原文中的詞要輸入簡體的寫法。保護詞清單的版本由保存它的設定負責，不在這裡。
/// </remarks>
public sealed class ProtectedTermSet
{
    private readonly Dictionary<char, string[]> _byFirstCharacter;

    /// <param name="terms">保護詞；去掉前後空白，空白的項目與重複的項目忽略。</param>
    public ProtectedTermSet(IEnumerable<string?> terms)
    {
        ArgumentNullException.ThrowIfNull(terms);
        _byFirstCharacter = terms
            .Select(term => term?.Trim())
            .Where(term => !string.IsNullOrEmpty(term))
            .Select(term => term!)
            .Distinct(StringComparer.Ordinal)
            .GroupBy(term => term[0])
            .ToDictionary(
                group => group.Key,
                group => group.OrderByDescending(term => term.Length).ThenBy(term => term, StringComparer.Ordinal).ToArray());
        Count = _byFirstCharacter.Values.Sum(group => group.Length);
    }

    /// <summary>沒有任何保護詞。</summary>
    public static ProtectedTermSet Empty { get; } = new([]);

    /// <summary>不重複的保護詞數量。</summary>
    public int Count { get; }

    /// <summary>從 <paramref name="index"/> 開始最長的保護詞長度；沒有符合的保護詞時是 0。</summary>
    internal int LongestMatchAt(string text, int index)
    {
        if (!_byFirstCharacter.TryGetValue(text[index], out string[]? candidates))
        {
            return 0;
        }

        ReadOnlySpan<char> rest = text.AsSpan(index);
        foreach (string candidate in candidates)
        {
            if (rest.StartsWith(candidate, StringComparison.Ordinal))
            {
                return candidate.Length;
            }
        }

        return 0;
    }
}
