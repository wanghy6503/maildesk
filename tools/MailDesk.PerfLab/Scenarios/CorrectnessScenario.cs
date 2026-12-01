using System.Text;
using MailDesk.PerfLab.Storage;
using Microsoft.Data.Sqlite;

namespace MailDesk.PerfLab.Scenarios;

/// <summary>
/// 以少量手寫文件逐案比較各做法的結果，涵蓋子字串、中英混排、大小寫、全形半形、標點與變音符號。
/// 「預期」是不分大小寫、不做正規化的原樣子字串比對。
/// </summary>
internal static class CorrectnessScenario
{
    private static readonly string[] Documents =
    [
        "週五會議記錄已上傳",
        "請確認報價單與 Invoice 編號 PO-2026123456",
        "會。議室借用",
        "會議",
        "ＰＯ單號與ｉｎｖｏｉｃｅ",
        "Q3報價已送出",
        "INVOICE OVERDUE 通知",
        "José 的 café 訂位",
        "請參考 https://docs.example.com/q3-report",
        "金鑫企業的報價",
    ];

    private static readonly string[] Queries =
    [
        "會議記錄", "會議", "會", "鑫", "報價", "報價單", "價單與", "會。議", "Q3報價", "voice", "INVOICE", "PO", "ＰＯ", "123456", "example.com", "jose",
    ];

    public static void Run(LabContext context, ReportSection section)
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        Db.Execute(connection, """
            CREATE TABLE docs(id INTEGER PRIMARY KEY, body TEXT NOT NULL);
            CREATE VIRTUAL TABLE d_tri USING fts5(body, content='docs', content_rowid='id', tokenize='trigram');
            CREATE VIRTUAL TABLE d_tri_nfkc USING fts5(body, content='', tokenize='trigram');
            CREATE VIRTUAL TABLE d_latin USING fts5(body, content='', contentless_delete=1, tokenize='trigram remove_diacritics 1');
            CREATE VIRTUAL TABLE d_uni USING fts5(body, content='', contentless_delete=1, tokenize='unicode61 remove_diacritics 2');
            """);
        for (int i = 0; i < Documents.Length; i++)
        {
            string text = Documents[i];
            (string, object?) id = ("$id", i + 1);
            Db.Execute(connection, "INSERT INTO docs(id, body) VALUES($id, $b)", id, ("$b", text));
            Db.Execute(connection, "INSERT INTO d_tri(rowid, body) VALUES($id, $b)", id, ("$b", text));
            Db.Execute(connection, "INSERT INTO d_tri_nfkc(rowid, body) VALUES($id, $b)", id, ("$b", text.Normalize(NormalizationForm.FormKC)));
            Db.Execute(connection, "INSERT INTO d_latin(rowid, body) VALUES($id, $b)", id, ("$b", SearchSchema.LatinText(text)));
            Db.Execute(connection, "INSERT INTO d_uni(rowid, body) VALUES($id, $b)", id, ("$b", SearchSchema.Segment(text)));
        }

        section.Note("Documents: " + string.Join("; ", Documents.Select((d, i) => $"{i + 1}=\"{d}\"")));
        section.Note("Cells list matching document ids; [+n] marks ids returned but not expected, [-n] ids expected but missing.");

        ReportTable table = section.Table("Matches per strategy", "Query", "Expected (exact substring, case-insensitive)",
            "trigram MATCH", "trigram LIKE", "instr scan", "trigram MATCH on NFKC text", "unigram phrase (NFKC)", "non-CJK trigram (NFKC, remove_diacritics)",
            "routed: unigram + non-CJK trigram");
        foreach (string query in Queries)
        {
            HashSet<long> expected = [.. Documents.Select((d, i) => (d, i)).Where(x => x.d.Contains(query, StringComparison.OrdinalIgnoreCase)).Select(x => (long)x.i + 1)];
            string unigram = Run(connection, "SELECT rowid FROM d_uni WHERE d_uni MATCH $q", SearchSchema.Phrase(SearchSchema.Segment(query)), expected);
            string latin = Run(connection, "SELECT rowid FROM d_latin WHERE d_latin MATCH $q", SearchSchema.Phrase(SearchSchema.LatinText(query)), expected);
            bool toUnigram = SearchSchema.ContainsCjk(query) || SearchSchema.LatinText(query).Length <= 2;
            table.Add(query, Format(expected, expected),
                Run(connection, "SELECT rowid FROM d_tri WHERE d_tri MATCH $q", SearchSchema.Phrase(query), expected),
                Run(connection, "SELECT rowid FROM d_tri WHERE body LIKE $q", "%" + query + "%", expected),
                Run(connection, "SELECT id FROM docs WHERE instr(body, $q) > 0", query, expected),
                Run(connection, "SELECT rowid FROM d_tri_nfkc WHERE d_tri_nfkc MATCH $q", SearchSchema.Phrase(query.Normalize(NormalizationForm.FormKC)), expected),
                unigram,
                latin,
                toUnigram ? unigram : latin);
        }
    }

    private static string Run(SqliteConnection connection, string sql, string argument, HashSet<long> expected)
    {
        try
        {
            using SqliteCommand command = Db.Command(connection, sql, ("$q", argument));
            return Format([.. Db.Ids(command)], expected);
        }
        catch (SqliteException e)
        {
            return "error: " + e.Message;
        }
    }

    private static string Format(HashSet<long> actual, HashSet<long> expected)
    {
        string ids = actual.Count == 0 ? "none" : string.Join(",", actual.Order());
        long[] extra = [.. actual.Except(expected).Order()];
        long[] missing = [.. expected.Except(actual).Order()];
        return ids
            + (extra.Length > 0 ? " [+" + string.Join(",", extra) + "]" : "")
            + (missing.Length > 0 ? " [-" + string.Join(",", missing) + "]" : "");
    }
}
