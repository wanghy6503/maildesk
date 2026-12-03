using System.Text;

namespace MailDesk.Infrastructure.Storage.Search;

/// <summary>
/// 全文索引的文字轉換。寫入索引與查詢必須使用同一套轉換，否則片語無法對上；
/// 轉換規則一旦改變，既有的索引就要重建。
/// </summary>
/// <remarks>
/// 兩個索引各有一種轉換：unigram 索引讓每個中日韓字元成為一個詞元，回答中文與一到二個字元的查詢；
/// 非中日韓 trigram 索引只保留中日韓以外的文字，回答英文單字內、數字內與位址內的子字串查詢。
/// 兩者都先做 NFKC 正規化，所以全形與半形英數視為相同。
/// </remarks>
public static class SearchText
{
    /// <summary>把字串包成 FTS5 片語，查詢字串中的雙引號以重複一次跳脫，其他符號都不會被當成查詢語法。</summary>
    public static string Phrase(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    /// <summary>
    /// 為 unigram 索引準備文字：先做 NFKC 正規化（全形英數轉半形），再在每個中日韓字元前後補空白，
    /// 讓 unicode61 把每個字元當成獨立詞元；英文與數字維持原本的整詞切分。
    /// </summary>
    public static string Segment(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string normalized = text.IsNormalized(NormalizationForm.FormKC) ? text : text.Normalize(NormalizationForm.FormKC);
        var builder = new StringBuilder(normalized.Length * 2);
        Span<char> buffer = stackalloc char[2];
        foreach (Rune rune in normalized.EnumerateRunes())
        {
            bool cjk = IsCjk(rune.Value);
            int written = rune.EncodeToUtf16(buffer);
            if (cjk)
            {
                builder.Append(' ');
            }

            builder.Append(buffer[..written]);
            if (cjk)
            {
                builder.Append(' ');
            }
        }

        return builder.ToString();
    }

    /// <summary>
    /// 為非中日韓 trigram 索引準備文字：NFKC 正規化後，U+3000 以上的字元（中日韓文字與其標點）與所有空白
    /// 一律視為分隔，連續的分隔收斂成一個空白。英數、符號、網址與電子郵件位址原樣保留。
    /// </summary>
    public static string LatinText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string normalized = text.IsNormalized(NormalizationForm.FormKC) ? text : text.Normalize(NormalizationForm.FormKC);
        var builder = new StringBuilder(normalized.Length);
        bool separated = true;
        foreach (char c in normalized)
        {
            if (c >= 0x3000 || char.IsWhiteSpace(c))
            {
                if (!separated)
                {
                    builder.Append(' ');
                    separated = true;
                }
            }
            else
            {
                builder.Append(c);
                separated = false;
            }
        }

        return builder.ToString().TrimEnd();
    }

    /// <summary>字串是否含有中日韓字元；含有時查詢交給 unigram，否則三個字元以上的查詢交給非中日韓 trigram。</summary>
    public static bool ContainsCjk(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (IsCjk(rune.Value))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsCjk(int codePoint) => codePoint switch
    {
        >= 0x3040 and <= 0x30FF => true, // 平假名、片假名
        >= 0x3100 and <= 0x312F => true, // 注音符號
        >= 0x3400 and <= 0x4DBF => true, // 擴充 A
        >= 0x4E00 and <= 0x9FFF => true, // 基本區
        >= 0xAC00 and <= 0xD7AF => true, // 韓文音節
        >= 0xF900 and <= 0xFAFF => true, // 相容表意文字
        >= 0x20000 and <= 0x3134F => true, // 擴充 B 以後
        _ => false,
    };
}
