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
/// <item>中日韓字元：unigram 索引的片語查詢，任何長度都由索引回答。只隔著標點或空白的中日韓字元合成同一個片語，
/// 與索引一樣把標點與空白當成分隔。</item>
/// <item>只有英數、三個字元以上：trigram 索引的片語，也就是子字串查詢（單字內、數字內、位址內的部分都找得到）。</item>
/// <item>只有英數、一或兩個字元：unigram 索引的詞首查詢（<c>"ab"*</c>）。</item>
/// <item>中日韓字元與英數相連的詞，切成連續的段落分別路由，再以郵件取交集。</item>
/// </list>
/// 已知的限制來自索引的設計：被標點、空白或換行隔開的中文字視為相鄰；英數詞元的一部分直接接中文的查詢
/// （例如「O單號」中的「O單」）找不到；一、兩個字元的英數只比對詞首。沒有字母或數字的一、兩個字元的段落不參與查詢。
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
        List<(string Text, bool Cjk)> runs = Runs(word);
        if (runs.All(run => !run.Cjk))
        {
            // 只有英數的詞（片語可以含有空白）：整個詞是一個子字串或一個詞首
            RouteLatin(SearchText.LatinText(word), unigram, trigram);
            return;
        }

        foreach ((string text, bool cjk) in Merge(runs))
        {
            if (cjk)
            {
                unigram.Add(SearchText.Phrase(SearchText.Segment(text)));
                continue;
            }

            foreach (string piece in SearchText.LatinText(text).Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                RouteLatin(piece, unigram, trigram);
            }
        }
    }

    private static void RouteLatin(string latin, List<string> unigram, List<string> trigram)
    {
        if (latin.Length >= 3)
        {
            trigram.Add(SearchText.Phrase(latin));
            return;
        }

        // unigram 的分詞把標點當成分隔；沒有字母或數字的段落在索引中沒有詞元
        string segmented = SearchText.Segment(latin);
        if (segmented.Any(char.IsLetterOrDigit))
        {
            unigram.Add(SearchText.Phrase(segmented) + "*");
        }
    }

    /// <summary>把詞切成中日韓字元與其他字元交替的連續段落。</summary>
    private static List<(string Text, bool Cjk)> Runs(string word)
    {
        var runs = new List<(string Text, bool Cjk)>();
        var current = new StringBuilder();
        bool? currentCjk = null;
        foreach (Rune rune in word.EnumerateRunes())
        {
            string text = rune.ToString();
            bool cjk = SearchText.ContainsCjk(text);
            if (currentCjk is { } previous && previous != cjk)
            {
                runs.Add((current.ToString(), previous));
                current.Clear();
            }

            current.Append(text);
            currentCjk = cjk;
        }

        if (currentCjk is { } last)
        {
            runs.Add((current.ToString(), last));
        }

        return runs;
    }

    /// <summary>夾在兩段中日韓字元之間、沒有任何字母或數字的段落（標點、空白）併入前後的中日韓段落，成為同一個片語。</summary>
    private static List<(string Text, bool Cjk)> Merge(List<(string Text, bool Cjk)> runs)
    {
        var merged = new List<(string Text, bool Cjk)>();
        for (int i = 0; i < runs.Count; i++)
        {
            (string text, bool cjk) = runs[i];
            bool separator = !cjk && i > 0 && i + 1 < runs.Count && runs[i - 1].Cjk && runs[i + 1].Cjk && !text.Any(char.IsLetterOrDigit);
            if ((cjk || separator) && merged.Count > 0 && merged[^1].Cjk)
            {
                merged[^1] = (merged[^1].Text + text, true);
            }
            else
            {
                merged.Add((text, cjk || separator));
            }
        }

        return merged;
    }
}
