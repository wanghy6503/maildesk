namespace MailDesk.Core.Compose.Recipients;

/// <summary>自動完成的比對與合併規則。純函式，供收件者歷史的配接器與測試共用。</summary>
public static class RecipientMatching
{
    /// <summary>
    /// 名稱或位址的開頭、或其中任何一個分詞的開頭以 <paramref name="query"/> 開始（不分大小寫）。
    /// 分詞以字母與數字以外的字元分隔，例如 <c>ming.wang@example.com</c> 的分詞是 <c>ming</c>、<c>wang</c>、
    /// <c>example</c>、<c>com</c>，名稱 <c>Wang Xiaoming</c> 的分詞是 <c>Wang</c> 與 <c>Xiaoming</c>。
    /// <paramref name="query"/> 先去掉前後空白；為空時不符合任何位址。
    /// </summary>
    public static bool Matches(string? displayName, string address, string query)
    {
        ArgumentNullException.ThrowIfNull(address);
        ArgumentNullException.ThrowIfNull(query);
        string trimmed = query.Trim();
        return trimmed.Length > 0 && (StartsAtWord(address, trimmed) || (displayName is not null && StartsAtWord(displayName, trimmed)));
    }

    /// <summary>
    /// 合併多個來源的建議：同一個位址（不分大小寫）只留一筆，名稱優先取手動聯絡人的名稱，其次取有名稱的那一筆
    /// （都有名稱時取分數較高者），分數與最近往來時間各取最大值，任何一筆是手動聯絡人時合併的結果也是；
    /// 再依分數由大到小、手動聯絡人優先、最近往來時間由新到舊、位址排列，取前 <paramref name="limit"/> 筆。
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="limit"/> 不大於 0。</exception>
    public static IReadOnlyList<RecipientSuggestion> Merge(IEnumerable<RecipientSuggestion> candidates, int limit)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        Dictionary<string, RecipientSuggestion> merged = new(StringComparer.OrdinalIgnoreCase);
        foreach (RecipientSuggestion candidate in candidates)
        {
            merged[candidate.Address] = merged.TryGetValue(candidate.Address, out RecipientSuggestion? existing)
                ? Combine(existing, candidate)
                : candidate;
        }

        return [.. merged.Values
            .OrderByDescending(suggestion => suggestion.Score)
            .ThenByDescending(suggestion => suggestion.IsContact)
            .ThenByDescending(suggestion => suggestion.LastSeenAt)
            .ThenBy(suggestion => suggestion.Address, StringComparer.OrdinalIgnoreCase)
            .Take(limit)];
    }

    private static RecipientSuggestion Combine(RecipientSuggestion first, RecipientSuggestion second)
    {
        RecipientSuggestion higher = second.Score > first.Score ? second : first;
        RecipientSuggestion lower = ReferenceEquals(higher, first) ? second : first;
        RecipientSuggestion? contact = first.IsContact && HasName(first) ? first : second.IsContact && HasName(second) ? second : null;
        string? name = contact?.DisplayName ?? (HasName(higher) ? higher.DisplayName : HasName(lower) ? lower.DisplayName : null);
        return higher with
        {
            DisplayName = name,
            LastSeenAt = first.LastSeenAt > second.LastSeenAt ? first.LastSeenAt : second.LastSeenAt,
            IsContact = first.IsContact || second.IsContact,
        };
    }

    private static bool HasName(RecipientSuggestion suggestion) => !string.IsNullOrWhiteSpace(suggestion.DisplayName);

    private static bool StartsAtWord(string text, string query)
    {
        for (int index = 0; index <= text.Length - query.Length; index++)
        {
            bool atWordStart = index == 0 || (!char.IsLetterOrDigit(text[index - 1]) && char.IsLetterOrDigit(text[index]));
            if (atWordStart && string.Compare(text, index, query, 0, query.Length, StringComparison.OrdinalIgnoreCase) == 0)
            {
                return true;
            }
        }

        return false;
    }
}
