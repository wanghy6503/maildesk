using System.Text;

namespace MailDesk.Infrastructure.Storage.Search;

/// <summary>一個文字值路由到兩個索引的 FTS5 片語（已加引號；詞首查詢已加星號）。同一個索引中的片語要全部符合。</summary>
/// <param name="Unigram">unigram 索引的片語。</param>
/// <param name="Trigram">非中日韓 trigram 索引的片語。</param>
internal sealed record RoutedText(IReadOnlyList<string> Unigram, IReadOnlyList<string> Trigram)
{
    /// <summary>沒有任何可以搜尋的內容（例如只有標點）。</summary>
    public bool IsEmpty => Unigram.Count == 0 && Trigram.Count == 0;
}

/// <summary>
/// 查詢文字的路由：與寫入索引相同的正規化（NFKC）之後，以空白切成詞（片語內的空白不切），每個詞依內容交給兩個索引。
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>含任何中日韓字元的詞：整個詞是 unigram 索引的一個片語，任何長度都由索引回答；詞中的英數在 unigram 中是完整的詞元，
/// 依詞元比對，所以「附件7.pdf」不會找到「附件17.pdf」，「Q3報價」找得到「Q3報價單」。</item>
/// <item>只有英數、三個字元以上：trigram 索引的片語，也就是子字串查詢（單字內、數字內、位址內的部分都找得到）。</item>
/// <item>只有英數、一或兩個字元：unigram 索引的詞首查詢（<c>"ab"*</c>）。</item>
/// </list>
/// 已知的限制來自索引的設計：被標點、空白或換行隔開的中文字視為相鄰；英數詞元的一部分直接接中文時找不到
/// （例如「AQ3報價」中的「Q3報價」）；一、兩個字元的英數只比對詞首。只有英數、沒有字母或數字的一、兩個字元的詞不參與查詢。
/// </remarks>
internal static class SearchRouting
{
    /// <summary>路由一個文字值。不是片語時以空白切成多個詞，片語整個是一個詞。</summary>
    public static RoutedText Route(string value, bool isPhrase)
    {
        ArgumentNullException.ThrowIfNull(value);
        var unigram = new List<string>();
        var trigram = new List<string>();
        string normalized = value.IsNormalized(NormalizationForm.FormKC) ? value : value.Normalize(NormalizationForm.FormKC);
        IEnumerable<string> words = isPhrase ? [normalized] : normalized.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        foreach (string word in words)
        {
            RouteWord(word, unigram, trigram);
        }

        return new RoutedText(unigram, trigram);
    }

    /// <summary>
    /// 驗證用的片段：NFKC 正規化並轉為小寫後，以字母與數字以外的字元切開的每一段。
    /// 全文索引只能縮小到欄位，需要再確認文字落在哪一個位址時，以這些片段做子字串比對。
    /// </summary>
    public static IReadOnlyList<string> Pieces(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        string normalized = value.Normalize(NormalizationForm.FormKC).ToLowerInvariant();
        var pieces = new List<string>();
        var current = new StringBuilder();
        foreach (Rune rune in normalized.EnumerateRunes())
        {
            if (Rune.IsLetterOrDigit(rune))
            {
                current.Append(rune);
                continue;
            }

            Flush(current, pieces);
        }

        Flush(current, pieces);
        return pieces;

        static void Flush(StringBuilder current, List<string> pieces)
        {
            if (current.Length > 0)
            {
                pieces.Add(current.ToString());
                current.Clear();
            }
        }
    }

    private static void RouteWord(string word, List<string> unigram, List<string> trigram)
    {
        // 含中日韓字元：整個詞（包括其中的英數與標點）是一個 unigram 片語，相鄰與詞元都由索引判斷
        if (SearchText.ContainsCjk(word))
        {
            unigram.Add(SearchText.Phrase(SearchText.Segment(word)));
            return;
        }

        // 只有英數的詞（片語可以含有空白）：整個詞是一個子字串或一個詞首
        RouteLatin(SearchText.LatinText(word), unigram, trigram);
    }

    private static void RouteLatin(string latin, List<string> unigram, List<string> trigram)
    {
        if (latin.Length >= 3)
        {
            trigram.Add(SearchText.Phrase(latin));
            return;
        }

        // unigram 的分詞把標點當成分隔；沒有字母或數字的詞在索引中沒有詞元
        string segmented = SearchText.Segment(latin);
        if (segmented.Any(char.IsLetterOrDigit))
        {
            unigram.Add(SearchText.Phrase(segmented) + "*");
        }
    }
}
