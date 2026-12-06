using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Storage.Search;

/// <summary>
/// 文字與欄位詞項對真正的 SQLite 與索引：長主旨、兩字姓名、英文技術詞、混合標點、一到兩字與三字以上的中文、英數子字串、
/// 完整位址的相等比較、<c>cc:</c>、<c>filename:</c>、否定、只有否定與 OR。每封郵件自成一個討論串，郵件越後面越新。
/// </summary>
public sealed class LocalSearchTextTests : IAsyncLifetime
{
    private readonly LocalSearchFixture _fixture = new();
    private readonly List<long> _threads = [];

    public async ValueTask InitializeAsync()
    {
        (AccountId account, FolderId inbox) = await _fixture.AccountAsync();
        SearchMessage[] corpus =
        [
            new("2026 年第四季全公司業務檢討會議與明年度預算規劃說明，請各部門主管準時出席") { From = new EmailAddress("王小明", "ming@example.com") },
            new("Kubernetes deployment rollback 演練") { From = new EmailAddress("Alice", "alice@example.com"), Body = "請確認 PO-2026123456 的報價單（第2版）-final 版本" },
            new("會。議室借用"),
            new("會議"),
            new("Q3報價已送出") { To = [new EmailAddress(null, "bob@example.com")], Cc = [new EmailAddress("陳大文", "dawen@example.org")] },
            new("年度報告") { From = new EmailAddress(null, "malice@example.com"), Attachments = ["report-2026.pdf", "會議記錄.docx"] },
            new("invoice overdue") { Body = "Please pay the INVOICE", Cc = [new EmailAddress(null, "carol@example.org")], Bcc = [new EmailAddress(null, "hidden@example.net")] },
            new("週報") { To = [new EmailAddress("陳小華", "hua@example.org")] },
        ];
        for (int i = 0; i < corpus.Length; i++)
        {
            StoredMessage stored = await _fixture.DeliverAsync(account, inbox, corpus[i] with { Minute = (i + 1) * 10 });
            _threads.Add(stored.Thread.Value);
        }
    }

    public ValueTask DisposeAsync()
    {
        _fixture.Dispose();
        return ValueTask.CompletedTask;
    }

    [Theory]
    // 長主旨中的片段
    [InlineData("業務檢討會議", new[] { 1 })]
    [InlineData("預算規劃", new[] { 1 })]
    // 兩字姓名與單字（寄件者的名稱）
    [InlineData("小明", new[] { 1 })]
    [InlineData("王", new[] { 1 })]
    // 英文技術詞與單字內的子字串
    [InlineData("kubernetes", new[] { 2 })]
    [InlineData("ROLLBACK", new[] { 2 })]
    [InlineData("deploy", new[] { 2 })]
    // 混合標點：全形括號、減號與中英相連
    [InlineData("報價單", new[] { 2 })]
    [InlineData("第2版", new[] { 2 })]
    [InlineData("final", new[] { 2 })]
    [InlineData("Q3報價", new[] { 5 })]
    // 一到兩字與三字以上的中文；被標點隔開的字視為相鄰（索引的已知限制）
    [InlineData("會", new[] { 1, 3, 4, 6 })]
    [InlineData("會議", new[] { 1, 3, 4, 6 })]
    [InlineData("會議記錄", new[] { 6 })]
    [InlineData("報價", new[] { 2, 5 })]
    // 英數的子字串：數字內、檔名內
    [InlineData("123456", new[] { 2 })]
    [InlineData("2026", new[] { 1, 2, 6 })]
    [InlineData("\"PO-2026\"", new[] { 2 })]
    // 多個詞取交集
    [InlineData("報價 final", new[] { 2 })]
    [InlineData("翡翠", new int[0])]
    public async Task Text_is_routed_to_the_indexes_and_words_are_intersected(string query, int[] documents) =>
        Assert.Equal(Expect(documents), await _fixture.ThreadsAsync(query));

    [Theory]
    [InlineData("from:alice@example.com", new[] { 2 })]
    [InlineData("from:ALICE@Example.COM", new[] { 2 })]
    [InlineData("from:alice", new[] { 2, 6 })]
    [InlineData("from:王", new[] { 1 })]
    [InlineData("from:ming", new[] { 1 })]
    [InlineData("to:bob@example.com", new[] { 5 })]
    // to: 包含 Cc 與 Bcc
    [InlineData("to:carol@example.org", new[] { 7 })]
    [InlineData("to:hidden@example.net", new[] { 7 })]
    [InlineData("to:陳", new[] { 5, 8 })]
    // cc: 只有 Cc
    [InlineData("cc:carol@example.org", new[] { 7 })]
    [InlineData("cc:hidden@example.net", new int[0])]
    [InlineData("cc:陳", new[] { 5 })]
    [InlineData("cc:大文", new[] { 5 })]
    [InlineData("cc:dawen", new[] { 5 })]
    [InlineData("filename:report", new[] { 6 })]
    [InlineData("filename:會議", new[] { 6 })]
    [InlineData("filename:pdf", new[] { 6 })]
    [InlineData("report", new[] { 6 })]
    [InlineData("subject:invoice", new[] { 7 })]
    [InlineData("body:invoice", new[] { 7 })]
    [InlineData("subject:報價", new[] { 5 })]
    [InlineData("body:報價", new[] { 2 })]
    [InlineData("subject:(會議 OR 週報)", new[] { 1, 3, 4, 8 })]
    public async Task Field_terms_only_match_their_fields_and_full_addresses_are_compared_for_equality(string query, int[] documents) =>
        Assert.Equal(Expect(documents), await _fixture.ThreadsAsync(query));

    [Theory]
    [InlineData("會議 -預算", new[] { 3, 4, 6 })]
    [InlineData("-會議", new[] { 2, 5, 7, 8 })]
    [InlineData("-會議 -報價", new[] { 7, 8 })]
    [InlineData("NOT (會議 OR 報價)", new[] { 7, 8 })]
    [InlineData("預算 OR invoice", new[] { 1, 7 })]
    [InlineData("-from:alice@example.com 報價", new[] { 5 })]
    [InlineData("-cc:陳 to:陳", new[] { 8 })]
    public async Task Negation_and_or_combine_the_conditions(string query, int[] documents) =>
        Assert.Equal(Expect(documents), await _fixture.ThreadsAsync(query));

    [Theory]
    [InlineData("。")]
    [InlineData("\"、 ，\"")]
    [InlineData("-。")]
    public async Task A_query_without_any_searchable_content_has_no_results(string query) =>
        Assert.Empty(await _fixture.ThreadsAsync(query));

    [Fact]
    public async Task Punctuation_next_to_searchable_words_is_ignored()
    {
        Assert.Equal(Expect(2), await _fixture.ThreadsAsync("報價單 ，"));
        Assert.Equal(Expect(1, 3, 4, 6), await _fixture.ThreadsAsync("會議 OR 。"));
    }

    /// <summary>
    /// 含中日韓字元的詞整個是一個 unigram 片語，詞中的英數依詞元比對：「附件7.pdf」不會找到「附件17.pdf」，
    /// 「Q3報價」找得到「Q3報價單」。欄位詞項、否定與片語都套用同一個規則。
    /// </summary>
    [Fact]
    public async Task A_word_with_cjk_characters_is_one_phrase_whose_latin_parts_match_whole_tokens()
    {
        (AccountId account, FolderId inbox) = await _fixture.AccountAsync("other@example.com", "Other");
        long seven = (await _fixture.DeliverAsync(account, inbox, new SearchMessage("附件") { Attachments = ["附件7.pdf"], Minute = 100 })).Thread.Value;
        long seventeen = (await _fixture.DeliverAsync(account, inbox, new SearchMessage("附件") { Attachments = ["附件17.pdf"], Minute = 101 })).Thread.Value;
        long quote = (await _fixture.DeliverAsync(account, inbox, new SearchMessage("Q3報價單 已確認") { Minute = 102 })).Thread.Value;

        Assert.Equal([seven], await _fixture.ThreadsAsync("附件7.pdf"));
        Assert.Equal([seventeen], await _fixture.ThreadsAsync("附件17.pdf"));
        Assert.Equal([seven], await _fixture.ThreadsAsync("filename:\"附件7.pdf\""));
        Assert.Equal([seventeen], await _fixture.ThreadsAsync("filename:附件 -附件7.pdf"));
        Assert.Equal([quote, _threads[4]], await _fixture.ThreadsAsync("Q3報價"));
        Assert.Equal([quote], await _fixture.ThreadsAsync("subject:Q3報價單"));
    }

    /// <summary>
    /// 已知的限制：英數詞元的一部分直接接中文時找不到，「AQ3報價」中的「Q3」只是詞元「aq3」的一部分。
    /// 只有英數的詞仍是子字串，所以「Q3」以外的寫法不受影響。
    /// </summary>
    [Fact]
    public async Task Part_of_a_latin_token_directly_before_cjk_characters_is_not_found()
    {
        (AccountId account, FolderId inbox) = await _fixture.AccountAsync("other@example.com", "Other");
        long glued = (await _fixture.DeliverAsync(account, inbox, new SearchMessage("AQ3報價") { Minute = 100 })).Thread.Value;

        Assert.DoesNotContain(glued, await _fixture.ThreadsAsync("Q3報價"));
        Assert.Contains(glued, await _fixture.ThreadsAsync("AQ3報價"));
        Assert.Contains(glued, await _fixture.ThreadsAsync("報價 aq3"));
    }

    /// <summary>任意的查詢文字（含 FTS5 的語法字元、跳脫字元與各種字元集）都不會讓搜尋失敗：結果是完成或查詢無效。</summary>
    [Fact]
    public async Task Any_query_text_completes_or_is_reported_invalid()
    {
        string[] fragments =
        [
            "a", "報", "會議", " ", "\"", "\\", "*", "^", "NEAR(", ")", "(", "-", "OR", "AND", "NOT", ":", "{", "}", "+", "'", "%",
            "from:", "cc:", "subject:", "in:", "is:", "after:", "larger:", "account:", "x@example.com", "。", "，", "ｆｕｌｌ",
            "́", "😀", "한국", "カナ", "\t", "PO-1", "Q3", "e-mail", "//", "1.5", "　",
        ];
        var random = new Random(206);
        for (int i = 0; i < 300; i++)
        {
            string query = string.Concat(Enumerable.Range(0, random.Next(1, 8)).Select(_ => fragments[random.Next(fragments.Length)]));
            if (string.IsNullOrWhiteSpace(query))
            {
                continue;
            }

            SearchOutcome outcome = await _fixture.SearchAsync(query);
            Assert.True(
                outcome.Status.State is SearchResultState.Completed or SearchResultState.Invalid,
                $"case {i}: «{query}» was {outcome.Status.State}");
        }
    }

    /// <summary>文件編號（從 1 開始）轉為討論串識別碼，依結果的順序（越後面的文件越新）。</summary>
    private long[] Expect(params int[] documents) => [.. documents.OrderDescending().Select(d => _threads[d - 1])];
}
