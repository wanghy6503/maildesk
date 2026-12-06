using MailDesk.Core.Mailbox;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Storage.Search;

/// <summary>
/// 最小的全文查詢：把查詢文字依內容路由到兩個索引，回傳符合的郵件識別碼，用來直接檢查索引的內容（診斷與測試）。
/// 搜尋語法、排除不存在的郵件、範圍、結果的排序與摘要不在這裡處理；產品的搜尋是搜尋結果的檢視，
/// 它的路由把中日韓字元與英數相連的詞切成段落分別路由，與這裡把整個詞當作 unigram 片語不同。
/// </summary>
public static class SearchQuery
{
    private const string UnigramSql =
        "SELECT rowid FROM search_unigram WHERE search_unigram MATCH $unigram ORDER BY rowid DESC LIMIT $limit";

    private const string TrigramSql =
        "SELECT rowid FROM search_trigram WHERE search_trigram MATCH $trigram ORDER BY rowid DESC LIMIT $limit";

    private const string BothSql =
        """
        SELECT rowid FROM search_unigram WHERE search_unigram MATCH $unigram
        INTERSECT
        SELECT rowid FROM search_trigram WHERE search_trigram MATCH $trigram
        ORDER BY 1 DESC LIMIT $limit
        """;

    /// <summary>
    /// 以空白把查詢文字分成多個詞，各自路由後取交集，依郵件識別碼由大到小（近似收信時間由新到舊）回傳最多
    /// <paramref name="limit"/> 個。含中日韓字元、或正規化後不超過兩個字元的詞，以 unigram 片語查詢（相鄰字元依序出現，
    /// 英數是整詞比對）；其他詞以非中日韓 trigram 片語查詢（英數子字串）。
    /// 路由到 unigram 而沒有任何字母或數字的詞（例如一兩個標點，unigram 的分詞把它們當成分隔）不參與查詢；
    /// 沒有任何詞參與時回傳空的清單。
    /// </summary>
    /// <param name="connection">讀取或寫入連線。</param>
    /// <param name="transaction">連線上進行中的交易；沒有時為 <see langword="null"/>。</param>
    /// <param name="text">查詢文字。</param>
    /// <param name="limit">最多回傳的郵件數。</param>
    public static IReadOnlyList<MessageId> FindMessages(SqliteConnection connection, SqliteTransaction? transaction, string text, int limit)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        var unigram = new List<string>();
        var trigram = new List<string>();
        foreach (string term in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            string latin = SearchText.LatinText(term);
            if (SearchText.ContainsCjk(term) || latin.Length <= 2)
            {
                string segmented = SearchText.Segment(term);
                if (segmented.Any(char.IsLetterOrDigit))
                {
                    unigram.Add(SearchText.Phrase(segmented));
                }
            }
            else
            {
                trigram.Add(SearchText.Phrase(latin));
            }
        }

        string sql = (unigram.Count > 0, trigram.Count > 0) switch
        {
            (true, true) => BothSql,
            (true, false) => UnigramSql,
            (false, true) => TrigramSql,
            _ => string.Empty,
        };
        if (sql.Length == 0)
        {
            return [];
        }

        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;

        // 同一個索引中的多個片語以空白連接，FTS5 視為全部都要符合
        if (unigram.Count > 0)
        {
            command.Parameters.AddWithValue("$unigram", string.Join(' ', unigram));
        }

        if (trigram.Count > 0)
        {
            command.Parameters.AddWithValue("$trigram", string.Join(' ', trigram));
        }

        command.Parameters.AddWithValue("$limit", limit);
        var messages = new List<MessageId>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            messages.Add(new MessageId(reader.GetInt64(0)));
        }

        return messages;
    }
}
