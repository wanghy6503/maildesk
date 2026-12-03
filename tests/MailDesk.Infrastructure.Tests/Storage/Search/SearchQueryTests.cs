using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Search;
using MailDesk.Infrastructure.Tests.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Storage.Search;

/// <summary>最小查詢函式的路由、交集、排序與上限，以及共用的文字轉換。</summary>
public sealed class SearchQueryTests
{
    // 文件依序寫入，識別碼依收信時間遞增；索引從 1 開始，與手寫案例的編號一致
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

    [Theory]
    [InlineData("會議記錄", new[] { 1 })]
    [InlineData("會議", new[] { 1, 3, 4 })]
    [InlineData("會", new[] { 1, 3, 4 })]
    [InlineData("報價單", new[] { 2 })]
    [InlineData("Q3報價", new[] { 6 })]
    [InlineData("voice", new[] { 2, 5, 7 })]
    [InlineData("INVOICE", new[] { 2, 5, 7 })]
    [InlineData("PO", new[] { 2, 5 })]
    [InlineData("ＰＯ", new[] { 2, 5 })]
    [InlineData("123456", new[] { 2 })]
    [InlineData("example.com", new[] { 9 })]
    [InlineData("jose", new[] { 8 })]
    [InlineData("報價 invoice", new[] { 2 })]
    [InlineData("會議 記錄", new[] { 1 })]
    [InlineData("報價 送出 Q3", new[] { 6 })]
    [InlineData("翡翠", new int[0])]
    public async Task Query_is_routed_by_content_and_terms_are_intersected(string query, int[] documents)
    {
        using var fixture = new SearchFixture();
        long[] ids = await IndexDocumentsAsync(fixture);

        long[] expected = [.. documents.Select(d => ids[d - 1]).OrderDescending()];
        Assert.Equal(expected, fixture.Find(query));
    }

    [Fact]
    public async Task Results_are_ordered_by_message_id_descending_and_limited()
    {
        using var fixture = new SearchFixture();
        long[] ids = await IndexDocumentsAsync(fixture);

        Assert.Equal([ids[3], ids[2]], fixture.Find("會", limit: 2));
        Assert.Equal([ids[6], ids[4], ids[1]], fixture.Find("invoice", limit: 3));
        Assert.Equal([ids[1]], fixture.Find("invoice 報價", limit: 1));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("。")]
    [InlineData("、 ，")]
    public async Task Query_without_searchable_terms_returns_nothing(string query)
    {
        using var fixture = new SearchFixture();
        await IndexDocumentsAsync(fixture);

        Assert.Empty(fixture.Find(query));
    }

    [Theory]
    [InlineData("\"")]
    [InlineData("a\"b")]
    [InlineData("NEAR(會 議)")]
    [InlineData("invoice OR 報價")]
    [InlineData("*")]
    [InlineData("-PO")]
    public async Task Query_syntax_characters_are_searched_as_text_without_errors(string query)
    {
        using var fixture = new SearchFixture();
        await IndexDocumentsAsync(fixture);

        Exception? error = Record.Exception(() => fixture.Find(query));

        Assert.Null(error);
    }

    [Fact]
    public void Limit_must_be_positive()
    {
        using var fixture = new SearchFixture();

        Assert.Throws<ArgumentOutOfRangeException>(() => SearchQuery.FindMessages(fixture.Connection, null, "會議", 0));
    }

    [Theory]
    [InlineData("會議ABC", " 會  議 ABC")]
    [InlineData("ＰＯ單號", "PO 單  號 ")]
    [InlineData("José", "José")]
    public void Segment_puts_spaces_around_each_cjk_character_after_nfkc(string text, string expected) =>
        Assert.Equal(expected, SearchText.Segment(text));

    [Theory]
    [InlineData("請確認 Invoice 編號 PO-2026", "Invoice PO-2026")]
    [InlineData("ＰＯ單號與ｉｎｖｏｉｃｅ", "PO invoice")]
    [InlineData("報價。", "")]
    public void Latin_text_collapses_cjk_and_whitespace_into_single_spaces(string text, string expected) =>
        Assert.Equal(expected, SearchText.LatinText(text));

    [Theory]
    [InlineData("會議", true)]
    [InlineData("カタカナ", true)]
    [InlineData("한국어", true)]
    [InlineData("ㄅㄆㄇ", true)]
    [InlineData("invoice。", false)]
    [InlineData("ＰＯ", false)]
    public void Cjk_detection_covers_chinese_japanese_korean_and_bopomofo(string text, bool expected) =>
        Assert.Equal(expected, SearchText.ContainsCjk(text));

    [Fact]
    public void Phrase_escapes_double_quotes() => Assert.Equal("\"a\"\"b\"", SearchText.Phrase("a\"b"));

    /// <summary>每份文件是一封郵件的主旨，回傳依文件順序的郵件識別碼。</summary>
    private static async Task<long[]> IndexDocumentsAsync(SearchFixture fixture)
    {
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();
        var ids = new long[Documents.Length];
        for (int i = 0; i < Documents.Length; i++)
        {
            IncomingMessage message = TestMail.Message($"<d{i}@x>", subject: Documents[i], received: MailFixture.Start.AddMinutes(i)) with
            {
                Addresses = new MessageAddresses { From = [new EmailAddress(null, "sender@mail.test")] },
            };
            ids[i] = (await fixture.DeliverAsync(account, inbox, message, uid: i + 1)).Id.Value;
        }

        return ids;
    }
}
