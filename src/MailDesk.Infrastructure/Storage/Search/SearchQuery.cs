using MailDesk.Core.Mailbox;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Storage.Search;

/// <summary>
/// 最小的全文查詢：把查詢文字依內容路由到兩個索引，回傳符合的郵件識別碼。用來直接檢查索引的內容（診斷與測試）；
/// 搜尋語法、排除不存在的郵件、範圍、結果的排序與摘要都不在這裡處理，產品的搜尋使用搜尋結果的檢視。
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
    /// <paramref name="limit"/> 個。路由的規則與搜尋相同：中日韓字元以 unigram 片語查詢（相鄰字元依序出現），
    /// 三個字元以上的英數以非中日韓 trigram 片語查詢（子字串），一或兩個字元的英數以 unigram 的詞首查詢，
    /// 中日韓字元與英數相連的詞切成段落分別路由。沒有字母或數字的一兩個字元（例如標點）不參與查詢；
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

        RoutedText routed = SearchRouting.Route(text, isPhrase: false);
        IReadOnlyList<string> unigram = routed.Unigram;
        IReadOnlyList<string> trigram = routed.Trigram;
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
