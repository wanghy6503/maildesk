using System.Text;

namespace MailDesk.PerfLab.Storage;

/// <summary>
/// 量測用的資料表。這不是產品 schema，只保留影響搜尋與清單查詢成本的欄位：
/// 清單表維持窄小，可搜尋文字另存一表，作為 trigram 外部內容索引的來源與補查掃描的對象。
/// </summary>
internal static class SearchSchema
{
    public const string Base = """
        CREATE TABLE messages(
            id INTEGER PRIMARY KEY,
            account_id INTEGER NOT NULL,
            folder_id INTEGER NOT NULL,
            received_at INTEGER NOT NULL,
            is_read INTEGER NOT NULL,
            subject TEXT NOT NULL,
            sender TEXT NOT NULL);
        CREATE INDEX messages_by_folder_date ON messages(folder_id, received_at, id);
        CREATE TABLE message_text(
            id INTEGER PRIMARY KEY REFERENCES messages(id) ON DELETE CASCADE,
            subject TEXT NOT NULL,
            sender TEXT NOT NULL,
            recipients TEXT NOT NULL,
            body TEXT NOT NULL);
        """;

    /// <summary>trigram，外部內容指向 message_text；預設不分大小寫、保留變音符號，才能同時支援索引化的 LIKE 與 GLOB。</summary>
    public const string Trigram = """
        CREATE VIRTUAL TABLE fts_tri USING fts5(subject, sender, recipients, body,
            content='message_text', content_rowid='id', tokenize='trigram');
        """;

    /// <summary>每個中日韓字元各自成為一個詞元的 unicode61 索引；不存內容但可刪除，文字在寫入前由程式切分。</summary>
    public const string Unigram = """
        CREATE VIRTUAL TABLE fts_uni USING fts5(subject, sender, recipients, body,
            content='', contentless_delete=1, tokenize='unicode61 remove_diacritics 2');
        """;

    /// <summary>
    /// 只索引非中日韓文字的 trigram：中文由 unigram 負責，這個索引只補足英文單字內、數字內與位址內的子字串搜尋。
    /// 同樣不存內容；因為只用 MATCH、不用 LIKE，可以開啟移除變音符號。
    /// </summary>
    public const string LatinTrigram = """
        CREATE VIRTUAL TABLE fts_latin USING fts5(subject, sender, recipients, body,
            content='', contentless_delete=1, tokenize='trigram remove_diacritics 1');
        """;

    /// <summary>只記錄列識別碼的 trigram 索引：體積最小，只適合 LIKE 與 GLOB，也只接受不超過三字的 MATCH 詞元。</summary>
    public const string TrigramDetailNone = """
        CREATE VIRTUAL TABLE fts_tri_none USING fts5(subject, sender, recipients, body,
            content='message_text', content_rowid='id', tokenize='trigram', detail='none');
        """;

    /// <summary>把字串包成 FTS5 片語，查詢字串中的雙引號以重複一次跳脫，其他符號都不會被當成查詢語法。</summary>
    public static string Phrase(string text) => "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    /// <summary>
    /// 為 unigram 索引準備文字：先做 NFKC 正規化（全形英數轉半形），再在每個中日韓字元前後補空白，
    /// 讓 unicode61 把每個字元當成獨立詞元；英文與數字維持原本的整詞切分。
    /// 索引與查詢必須使用同一個函式，否則片語無法對上。
    /// </summary>
    public static string Segment(string text)
    {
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

    /// <summary>查詢字串是否含有中日韓字元；含有時交給 unigram，否則三個字元以上的查詢交給非中日韓 trigram。</summary>
    public static bool ContainsCjk(string text)
    {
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
