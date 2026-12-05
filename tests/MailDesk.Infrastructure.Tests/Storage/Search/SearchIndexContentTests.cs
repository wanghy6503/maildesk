using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Storage.Search;

/// <summary>
/// 索引內容對常見的查詢資料：長主旨、兩字姓名、英文技術詞與混合標點，以最小的查詢函式驗證寫入的文字找得到、
/// 不相干的郵件找不到。查詢語言本身（欄位、否定、結構化條件）不在這裡。
/// </summary>
public sealed class SearchIndexContentTests
{
    private const string LongSubject =
        "【會議通知】2026 年度第三季跨部門營運檢討暨下半年預算規劃會議，請各單位主管於 12 月 15 日（星期二）前提交書面資料，"
        + "內容包括：業績達成率、人力配置調整建議、資訊系統升級（ERP v9.2 → v10）時程、客戶滿意度調查結果，以及其他需要討論的提案事項";

    [Theory]
    [InlineData("會議通知")]
    [InlineData("跨部門營運檢討")]
    [InlineData("下半年預算規劃")]
    [InlineData("人力配置調整建議")]
    [InlineData("客戶滿意度調查結果")]
    [InlineData("需要討論的提案事項")]
    [InlineData("ERP")]
    [InlineData("v9.2")]
    [InlineData("v10")]
    [InlineData("12 月 15 日")]
    [InlineData("星期二 書面資料 ERP")]
    public async Task Every_part_of_a_long_subject_is_found(string query)
    {
        using var fixture = new SearchFixture();
        long[] ids = await IndexAsync(fixture);

        Assert.Equal([ids[0]], fixture.Find(query));
    }

    [Theory]
    [InlineData("王明", new[] { 1 })]
    [InlineData("小明", new[] { 2 })]
    [InlineData("王", new[] { 1, 2 })]
    [InlineData("李華", new[] { 1 })]
    [InlineData("陳安", new[] { 3 })]
    [InlineData("林立", new[] { 3, 4 })]
    [InlineData("林立群", new[] { 4 })]
    [InlineData("王明 李華", new[] { 1 })]
    public async Task Two_character_names_are_found_in_senders_recipients_and_bodies(string query, int[] messages)
    {
        using var fixture = new SearchFixture();
        long[] ids = await IndexAsync(fixture);

        Assert.Equal([.. messages.Select(m => ids[m]).OrderDescending()], fixture.Find(query));
    }

    [Theory]
    [InlineData("Kubernetes", new[] { 5 })]
    [InlineData("kubernetes", new[] { 5 })]
    [InlineData("OAuth2", new[] { 5 })]
    [InlineData("IMAP4rev2", new[] { 5 })]
    [InlineData("rev2", new[] { 5 })]
    [InlineData("Node.js", new[] { 5 })]
    [InlineData("UTF-8", new[] { 5 })]
    [InlineData("x86_64", new[] { 5 })]
    [InlineData("gRPC", new[] { 5 })]
    [InlineData("TLS 1.3", new[] { 5 })]
    [InlineData(".NET", new[] { 5 })]
    [InlineData("SQLite FTS5", new[] { 5 })]
    [InlineData("fts5", new[] { 5 })]
    [InlineData("Ｋｕｂｅｒｎｅｔｅｓ", new[] { 5 })]
    [InlineData("部署 Kubernetes", new[] { 5 })]
    [InlineData("Docker", new int[0])]
    public async Task English_technical_terms_are_found_whole_or_by_substring(string query, int[] messages)
    {
        using var fixture = new SearchFixture();
        long[] ids = await IndexAsync(fixture);

        Assert.Equal([.. messages.Select(m => ids[m]).OrderDescending()], fixture.Find(query));
    }

    [Theory]
    [InlineData("緊急", new[] { 6 })]
    [InlineData("【緊急】", new[] { 6 })]
    [InlineData("伺服器維護通知", new[] { 6 })]
    [InlineData("12/24", new[] { 6 })]
    [InlineData("22:00", new[] { 6 })]
    [InlineData("#4521", new[] { 7 })]
    [InlineData("Ticket", new[] { 7 })]
    [InlineData("無法登入", new[] { 7 })]
    [InlineData("無法登入！！", new[] { 7 })]
    [InlineData("年終獎金", new[] { 8 })]
    [InlineData("「年終獎金」", new[] { 8 })]
    [InlineData("發放說明", new[] { 8 })]
    [InlineData("v2_final", new[] { 8 })]
    [InlineData("修正", new[] { 8 })]
    [InlineData("報價單-v2", new[] { 8 })]
    public async Task Text_with_mixed_punctuation_is_found(string query, int[] messages)
    {
        using var fixture = new SearchFixture();
        long[] ids = await IndexAsync(fixture);

        Assert.Equal([.. messages.Select(m => ids[m]).OrderDescending()], fixture.Find(query));
    }

    /// <summary>
    /// 寫入九封郵件（第 0 封最舊）：長主旨；兩字姓名在寄件者、收件者與內文中；英文技術詞；混合標點的主旨、內文與附件檔名。
    /// 回傳依序的郵件識別碼。
    /// </summary>
    private static async Task<long[]> IndexAsync(SearchFixture fixture)
    {
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();
        (string Subject, MessageAddresses Addresses, string? Body, string? Attachment)[] messages =
        [
            (LongSubject, Addresses("Organizer", "Attendee"), null, null),
            ("週會", Addresses("王明", "李華"), null, null),
            ("週會", Addresses("王小明", "Someone"), null, null),
            ("請款", Addresses("Finance", "Clerk"), "請陳安與林立確認款項", null),
            ("請款", Addresses("Finance", "Clerk"), "林立群已核准", null),
            ("部署 Kubernetes 叢集", Addresses("Ops", "Dev"), "改用 OAuth2 與 IMAP4rev2；Node.js 服務以 UTF-8 輸出，x86_64 與 gRPC，TLS 1.3，.NET 11，SQLite FTS5", null),
            ("【緊急】伺服器維護通知（12/24 22:00～23:30）", Addresses("IT", "All"), null, null),
            ("Re: Fwd: [Ticket #4521] 無法登入！！", Addresses("Support", "User"), null, null),
            ("「年終獎金」發放說明…", Addresses("HR", "Staff"), null, "報價單-v2_final(修正).xlsx"),
        ];

        var ids = new long[messages.Length];
        for (int i = 0; i < messages.Length; i++)
        {
            (string subject, MessageAddresses addresses, string? body, string? attachment) = messages[i];
            List<MessagePart> parts = [new("1", "text/plain", PartRole.Body) { Charset = "utf-8" }];
            if (attachment is not null)
            {
                parts.Add(new MessagePart("2", "application/vnd.ms-excel", PartRole.Attachment) { FileName = attachment });
            }

            IncomingMessage message = TestMail.Message($"<q{i}@x>", subject: subject, received: MailFixture.Start.AddMinutes(i), parts: [.. parts]) with { Addresses = addresses };
            StoredMessage stored = await fixture.DeliverAsync(account, inbox, message, uid: i + 1);
            if (body is not null)
            {
                await fixture.DownloadAsync(stored.Id, "1", body);
            }

            ids[i] = stored.Id.Value;
        }

        return ids;
    }

    /// <summary>寄件者與一位收件者，名稱各自不同，位址只用不會被查詢對到的通用值。</summary>
    private static MessageAddresses Addresses(string from, string to) => new()
    {
        From = [new EmailAddress(from, "sender@example.com")],
        To = [new EmailAddress(to, "recipient@example.org")],
    };
}
