using System.Text;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Tests.Storage;

/// <summary>
/// 固定中文全文搜尋依賴的 FTS5 行為：
/// trigram 對三字以上是子字串比對，一到二字的 MATCH 沒有結果；
/// 採用的做法是「每個中日韓字元一個詞元的 unigram 索引」加上「只含非中日韓文字的 trigram 索引」，
/// 含中日韓字元或不超過兩個字元的查詢走 unigram 片語，其餘走非中日韓 trigram。
/// </summary>
public sealed class ChineseFullTextSearchTests : IDisposable
{
    private static readonly string[] Documents =
    [
        "週五會議記錄已上傳",
        "請確認報價單與 Invoice 編號 PO-2026123456",
        "會。議室借用",
        "會議",
        "ＰＯ單號與ｉｎｖｏｉｃｅ",
        "Q3報價已送出",
        "José 的 café 訂位",
        "金鑫企業的報價",
    ];

    private readonly SqliteConnection _connection = new("Data Source=:memory:");

    public ChineseFullTextSearchTests()
    {
        _connection.Open();
        Execute("""
            CREATE TABLE docs(id INTEGER PRIMARY KEY, body TEXT NOT NULL);
            CREATE VIRTUAL TABLE tri USING fts5(body, content='docs', content_rowid='id', tokenize='trigram');
            CREATE VIRTUAL TABLE uni USING fts5(body, content='', contentless_delete=1, tokenize='unicode61 remove_diacritics 2');
            CREATE VIRTUAL TABLE latin USING fts5(body, content='', contentless_delete=1, tokenize='trigram remove_diacritics 1');
            """);
        for (int i = 0; i < Documents.Length; i++)
        {
            Insert(i + 1, Documents[i]);
        }
    }

    public void Dispose() => _connection.Dispose();

    [Theory]
    [InlineData("會議記錄", new long[] { 1 })]
    [InlineData("報價單", new long[] { 2 })]
    [InlineData("價單與", new long[] { 2 })]
    [InlineData("Q3報價", new long[] { 6 })]
    [InlineData("INVOICE", new long[] { 2 })]
    public void Trigram_matches_substrings_of_three_or_more_characters(string query, long[] expected)
    {
        Assert.Equal(expected, Ids("SELECT rowid FROM tri WHERE tri MATCH $q", Phrase(query)));
    }

    [Theory]
    [InlineData("會")]
    [InlineData("會議")]
    [InlineData("PO")]
    public void Trigram_match_of_one_or_two_characters_returns_no_rows(string query)
    {
        Assert.Empty(Ids("SELECT rowid FROM tri WHERE tri MATCH $q", Phrase(query)));
    }

    [Fact]
    public void Trigram_does_not_fold_full_width_to_half_width()
    {
        Assert.Empty(Ids("SELECT rowid FROM tri WHERE tri MATCH $q", Phrase("PO單號")));
        Assert.Equal([5L], Ids("SELECT rowid FROM tri WHERE tri MATCH $q", Phrase("ＰＯ單號")));
    }

    [Fact]
    public void Trigram_like_answers_two_characters_but_without_the_index()
    {
        Assert.Equal([1L, 4L], Ids("SELECT rowid FROM tri WHERE body LIKE $q", "%會議%"));
    }

    [Theory]
    [InlineData("會", new long[] { 1, 3, 4 })]
    [InlineData("鑫", new long[] { 8 })]
    [InlineData("報價", new long[] { 2, 6, 8 })]
    [InlineData("報價單", new long[] { 2 })]
    [InlineData("價單與", new long[] { 2 })]
    [InlineData("會議記錄", new long[] { 1 })]
    [InlineData("Q3報價", new long[] { 6 })]
    [InlineData("voice", new long[] { 2, 5 })]
    [InlineData("INVOICE", new long[] { 2, 5 })]
    [InlineData("123456", new long[] { 2 })]
    [InlineData("jose", new long[] { 7 })]
    public void Routed_search_returns_the_expected_messages(string query, long[] expected)
    {
        Assert.Equal(expected, Search(query));
    }

    [Fact]
    public void Routed_search_treats_full_width_and_half_width_alike()
    {
        Assert.Equal([2L, 5L], Search("PO"));
        Assert.Equal([2L, 5L], Search("ＰＯ"));
    }

    [Fact]
    public void Routed_search_matches_two_character_latin_queries_as_whole_words_only()
    {
        Insert(20, "monthly report");

        Assert.DoesNotContain(20L, Search("PO"));
        Assert.Contains(20L, Search("port"));
    }

    [Fact]
    public void Unigram_phrase_ignores_punctuation_between_characters()
    {
        // 已知且接受的限制：標點或空白隔開的兩個字也算相鄰
        Assert.Equal([1L, 3L, 4L], Search("會議"));
    }

    [Fact]
    public void Deleting_a_message_removes_it_from_both_contentless_indexes()
    {
        Execute("DELETE FROM uni WHERE rowid = 2; DELETE FROM latin WHERE rowid = 2;");

        Assert.DoesNotContain(2L, Search("報價單"));
        Assert.DoesNotContain(2L, Search("voice"));
    }

    private List<long> Search(string query)
    {
        bool toUnigram = SearchText.ContainsCjk(query) || SearchText.Latin(query).Length <= 2;
        return toUnigram
            ? Ids("SELECT rowid FROM uni WHERE uni MATCH $q", Phrase(SearchText.Segment(query)))
            : Ids("SELECT rowid FROM latin WHERE latin MATCH $q", Phrase(SearchText.Latin(query)));
    }

    private void Insert(long id, string text)
    {
        Execute("INSERT INTO docs(id, body) VALUES($id, $b)", ("$id", id), ("$b", text));
        Execute("INSERT INTO tri(rowid, body) VALUES($id, $b)", ("$id", id), ("$b", text));
        Execute("INSERT INTO uni(rowid, body) VALUES($id, $b)", ("$id", id), ("$b", SearchText.Segment(text)));
        Execute("INSERT INTO latin(rowid, body) VALUES($id, $b)", ("$id", id), ("$b", SearchText.Latin(text)));
    }

    private static string Phrase(string text) => "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private void Execute(string sql, params (string Name, object Value)[] parameters)
    {
        using SqliteCommand command = _connection.CreateCommand();
        command.CommandText = sql;
        foreach ((string name, object value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        command.ExecuteNonQuery();
    }

    private List<long> Ids(string sql, string argument)
    {
        using SqliteCommand command = _connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("$q", argument);
        using SqliteDataReader reader = command.ExecuteReader();
        var ids = new List<long>();
        while (reader.Read())
        {
            ids.Add(reader.GetInt64(0));
        }

        ids.Sort();
        return ids;
    }

    /// <summary>索引與查詢共用的文字轉換；兩邊必須一致，片語才能對上。</summary>
    private static class SearchText
    {
        /// <summary>NFKC 正規化後，每個中日韓字元前後補空白，讓 unicode61 把每個字元當成一個詞元。</summary>
        public static string Segment(string text)
        {
            var builder = new StringBuilder();
            foreach (Rune rune in text.Normalize(NormalizationForm.FormKC).EnumerateRunes())
            {
                if (IsCjk(rune.Value))
                {
                    builder.Append(' ').Append(rune).Append(' ');
                }
                else
                {
                    builder.Append(rune);
                }
            }

            return builder.ToString();
        }

        /// <summary>NFKC 正規化後，中日韓文字、其標點與空白都收斂成單一空白，只留下英數與符號。</summary>
        public static string Latin(string text)
        {
            var builder = new StringBuilder();
            bool separated = true;
            foreach (char c in text.Normalize(NormalizationForm.FormKC))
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

            return builder.ToString().Trim();
        }

        public static bool ContainsCjk(string text) => text.EnumerateRunes().Any(r => IsCjk(r.Value));

        private static bool IsCjk(int codePoint) => codePoint is (>= 0x3040 and <= 0x30FF) or (>= 0x3100 and <= 0x312F)
            or (>= 0x3400 and <= 0x4DBF) or (>= 0x4E00 and <= 0x9FFF) or (>= 0xAC00 and <= 0xD7AF) or (>= 0xF900 and <= 0xFAFF)
            or (>= 0x20000 and <= 0x3134F);
    }
}
