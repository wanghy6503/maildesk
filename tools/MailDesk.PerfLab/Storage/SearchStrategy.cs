using MailDesk.PerfLab.Corpus;
using Microsoft.Data.Sqlite;

namespace MailDesk.PerfLab.Storage;

/// <summary>一種搜尋做法：依使用者輸入決定要執行的 SQL 與查詢參數。結果一律是符合的郵件識別碼。</summary>
internal sealed record SearchStrategy(string Name, Func<string, (string Sql, string Argument)> Plan, bool Scoped = false)
{
    private const string TrigramSql = "SELECT rowid FROM fts_tri WHERE fts_tri MATCH $q";
    private const string UnigramSql = "SELECT rowid FROM fts_uni WHERE fts_uni MATCH $q";
    private const string LatinSql = "SELECT rowid FROM fts_latin WHERE fts_latin MATCH $q";

    public static readonly SearchStrategy TrigramMatch = new("trigram MATCH", q => (TrigramSql, SearchSchema.Phrase(q)));

    public static readonly SearchStrategy TrigramLike = new("trigram LIKE", q => (
        "SELECT rowid FROM fts_tri WHERE subject LIKE $q OR sender LIKE $q OR recipients LIKE $q OR body LIKE $q", "%" + q + "%"));

    public static readonly SearchStrategy ScanAll = new("scan instr (all rows)", q => (
        "SELECT id FROM message_text WHERE instr(subject, $q) > 0 OR instr(sender, $q) > 0 OR instr(recipients, $q) > 0 OR instr(body, $q) > 0", q));

    public static readonly SearchStrategy ScanNarrow = new("scan instr (folder + 180 days)", q => (
        """
        SELECT m.id FROM messages m JOIN message_text t ON t.id = m.id
        WHERE m.folder_id = $folder AND m.received_at >= $since
          AND (instr(t.subject, $q) > 0 OR instr(t.sender, $q) > 0 OR instr(t.recipients, $q) > 0 OR instr(t.body, $q) > 0)
        """, q), Scoped: true);

    public static readonly SearchStrategy UnigramPhrase = new("unigram phrase", q => (UnigramSql, SearchSchema.Phrase(SearchSchema.Segment(q))));

    public static readonly SearchStrategy LatinTrigramMatch = new("non-CJK trigram MATCH", q => (LatinSql, SearchSchema.Phrase(SearchSchema.LatinText(q))));

    /// <summary>
    /// 路由：含中日韓字元或不超過兩個字元的查詢走 unigram 片語，其餘（三個字元以上的英數查詢）走非中日韓 trigram。
    /// </summary>
    public static readonly SearchStrategy Routed = new("routed: unigram + non-CJK trigram", q =>
        SearchSchema.ContainsCjk(q) || SearchSchema.LatinText(q).Length <= 2
            ? (UnigramSql, SearchSchema.Phrase(SearchSchema.Segment(q)))
            : (LatinSql, SearchSchema.Phrase(SearchSchema.LatinText(q))));

    public static readonly SearchStrategy TrigramNoneLike = new("trigram detail=none LIKE", q => (
        "SELECT rowid FROM fts_tri_none WHERE subject LIKE $q OR sender LIKE $q OR recipients LIKE $q OR body LIKE $q", "%" + q + "%"));

    public SqliteCommand Prepare(SqliteConnection connection, string query)
    {
        (string sql, string argument) = Plan(query);
        SqliteCommand command = Db.Command(connection, sql, ("$q", argument));
        if (Scoped)
        {
            command.Parameters.AddWithValue("$folder", MailCorpus.NarrowFolderId);
            command.Parameters.AddWithValue("$since", MailCorpus.NarrowSince);
        }

        command.Prepare();
        return command;
    }
}

internal sealed record SearchQuery(string Text, string Kind);

/// <summary>
/// 產生資料時同步計算每個查詢的正確答案：在各欄位中以不分大小寫的序數比對做子字串搜尋，
/// 不做任何正規化。這是「使用者輸入的字串原樣出現在郵件中」的嚴格定義，用來判斷各做法的漏找與多找。
/// </summary>
internal sealed class GroundTruth(IReadOnlyList<SearchQuery> queries)
{
    public IReadOnlyList<SearchQuery> Queries { get; } = queries;

    public Dictionary<string, HashSet<long>> All { get; } = queries.ToDictionary(q => q.Text, _ => new HashSet<long>());

    public Dictionary<string, HashSet<long>> Narrow { get; } = queries.ToDictionary(q => q.Text, _ => new HashSet<long>());

    public long NarrowCandidates { get; private set; }

    /// <summary>找出郵件符合的查詢；不修改狀態，可以平行呼叫。</summary>
    public SearchQuery[] Match(MailMessage message) => [.. Queries.Where(query =>
        Contains(message.Subject, query.Text) || Contains(message.Sender, query.Text)
        || Contains(message.Recipients, query.Text) || Contains(message.Body, query.Text))];

    public void Record(MailMessage message, SearchQuery[] matches)
    {
        bool inScope = message.FolderId == MailCorpus.NarrowFolderId && message.ReceivedAt >= MailCorpus.NarrowSince;
        if (inScope)
        {
            NarrowCandidates++;
        }

        foreach (SearchQuery query in matches)
        {
            All[query.Text].Add(message.Id);
            if (inScope)
            {
                Narrow[query.Text].Add(message.Id);
            }
        }
    }

    private static bool Contains(string field, string query) => field.Contains(query, StringComparison.OrdinalIgnoreCase);
}

internal static class StandardQueries
{
    public static readonly SearchQuery[] All =
    [
        new("鑫", "1 char, planted 1%"),
        new("會", "1 char, natural"),
        new("麒麟", "2 chars, planted 0.1%"),
        new("琥珀", "2 chars, planted 1%"),
        new("翡翠", "2 chars, planted 10%"),
        new("會議", "2 chars, natural"),
        new("發票", "2 chars, natural"),
        new("報價", "2 chars, natural"),
        new("PO", "2 Latin, natural"),
        new("ＰＯ", "2 full-width, natural"),
        new("蝴蝶蘭", "3 chars, planted 0.1%"),
        new("鳳梨酥", "3 chars, planted 1%"),
        new("報價單", "3 chars, natural"),
        new("會議記錄", "4 chars, natural"),
        new("教育訓練", "4 chars, natural"),
        new("請參考附件", "5 chars, natural"),
        new("Q3報價", "mixed, natural"),
        new("invoice", "Latin word, natural"),
        new("voice", "Latin substring, natural"),
        new("2026", "digits inside numbers, natural"),
        new("example.org", "domain, natural"),
    ];
}
