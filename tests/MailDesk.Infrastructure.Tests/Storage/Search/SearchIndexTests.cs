using System.Text;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Storage.Search;

/// <summary>全文索引的增量維護：新增、附件檔名、內文下載、內文回收、清除與帳號刪除，以查詢函式驗證找得到與找不到。</summary>
public sealed class SearchIndexTests
{
    [Fact]
    public async Task New_message_is_indexed_by_subject_sender_and_every_recipient_field()
    {
        using var fixture = new SearchFixture();
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();
        IncomingMessage message = TestMail.Message("<a@x>", subject: "第三季報價單 Quarterly") with
        {
            Addresses = new MessageAddresses
            {
                From = [new EmailAddress("王小明", "ming@example.com")],
                To = [new EmailAddress("Alice Chen", "alice@example.org")],
                Cc = [new EmailAddress(null, "carol@example.net")],
                Bcc = [new EmailAddress("隱藏收件者", "hidden@example.com")],
            },
        };

        StoredMessage stored = await fixture.DeliverAsync(account, inbox, message, uid: 1);

        long[] expected = [stored.Id.Value];
        Assert.Equal(expected, fixture.Find("報價單"));
        Assert.Equal(expected, fixture.Find("Quarterly"));
        Assert.Equal(expected, fixture.Find("小明"));
        Assert.Equal(expected, fixture.Find("ming@example.com"));
        Assert.Equal(expected, fixture.Find("Alice"));
        Assert.Equal(expected, fixture.Find("alice@example.org"));
        Assert.Equal(expected, fixture.Find("carol"));
        Assert.Equal(expected, fixture.Find("隱藏"));
        Assert.Equal(expected, fixture.Find("hidden@example"));
        Assert.Empty(fixture.Find("發票"));
        Assert.Empty(fixture.Find("bob@example.com"));
    }

    [Fact]
    public async Task Rowid_of_both_indexes_is_the_message_id()
    {
        using var fixture = new SearchFixture();
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();
        for (int i = 0; i < 5; i++)
        {
            await fixture.DeliverAsync(account, inbox, TestMail.Message($"<m{i}@x>", subject: $"主旨 {i}", received: MailFixture.Start.AddMinutes(i)), uid: i + 1);
        }

        long[] messages = fixture.MessageIds();
        Assert.Equal(5, messages.Length);
        Assert.Equal(messages, fixture.Rowids("search_unigram"));
        Assert.Equal(messages, fixture.Rowids("search_trigram"));
    }

    [Fact]
    public async Task Body_is_empty_until_downloaded_and_then_the_whole_row_is_rewritten()
    {
        using var fixture = new SearchFixture();
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();
        StoredMessage stored = await fixture.DeliverAsync(account, inbox, TestMail.Message("<a@x>", subject: "會議通知", parts: SearchMail.PlainBody), uid: 1);
        Assert.Empty(fixture.Find("蝴蝶蘭"));

        await fixture.DownloadAsync(stored.Id, "1", "請帶蝴蝶蘭到會場，發票號碼 INV-2026123456。");

        long[] expected = [stored.Id.Value];
        Assert.Equal(expected, fixture.Find("蝴蝶蘭"));
        Assert.Equal(expected, fixture.Find("123456"));
        Assert.Equal(expected, fixture.Find("會議通知"));
        Assert.Equal(expected, fixture.Find("alice@example.com"));
        Assert.Equal([stored.Id.Value], fixture.Rowids("search_unigram"));
        Assert.Equal([stored.Id.Value], fixture.Rowids("search_trigram"));
    }

    [Fact]
    public async Task Rewrite_uses_the_current_header_values_so_old_text_is_no_longer_found()
    {
        // 同步不會改寫標頭，但索引在任何一個欄位改變時都整列重寫：直接改變資料列來驗證重寫讀的是提交前的資料
        using var fixture = new SearchFixture();
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();
        StoredMessage stored = await fixture.DeliverAsync(account, inbox, TestMail.Message("<a@x>", subject: "舊的主旨 alpha", parts: SearchMail.PlainBody), uid: 1);
        StoredContent body = await fixture.Content.WriteAsync(Encoding.UTF8.GetBytes("內文"), TestContext.Current.CancellationToken);

        await fixture.WriteAsync(t =>
        {
            SearchFixture.Execute(
                t,
                """UPDATE message SET subject = '新的主旨 bravo', addresses = '{"from":[{"name":"新寄件者","address":"new@example.org"}]}' WHERE id = @id""",
                new { id = stored.Id.Value });
            fixture.Store.WritePartContent(t, stored.Id, "1", body.Hash.Value, body.Length);
        });

        long[] expected = [stored.Id.Value];
        Assert.Equal(expected, fixture.Find("新的主旨"));
        Assert.Equal(expected, fixture.Find("bravo"));
        Assert.Equal(expected, fixture.Find("new@example.org"));
        Assert.Equal(expected, fixture.Find("寄件者"));
        Assert.Empty(fixture.Find("舊的"));
        Assert.Empty(fixture.Find("alpha"));
        Assert.Empty(fixture.Find("alice@example.com"));
    }

    [Fact]
    public async Task Html_body_is_indexed_without_markup_scripts_or_styles()
    {
        using var fixture = new SearchFixture();
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();
        StoredMessage stored = await fixture.DeliverAsync(account, inbox, TestMail.Message("<a@x>", parts: SearchMail.HtmlBody), uid: 1);

        await fixture.DownloadAsync(
            stored.Id,
            "1",
            """
            <html><head><style>.翡翠 { color: red }</style><script>var 琥珀 = "secret";</script></head>
            <body><p class="invoice-style">請確認<b>鳳梨酥</b>訂單，AT&amp;T 付款</p><!-- 麒麟 --></body></html>
            """);

        long[] expected = [stored.Id.Value];
        Assert.Equal(expected, fixture.Find("鳳梨酥訂單"));
        Assert.Equal(expected, fixture.Find("AT&T"));
        Assert.Empty(fixture.Find("翡翠"));
        Assert.Empty(fixture.Find("琥珀"));
        Assert.Empty(fixture.Find("secret"));
        Assert.Empty(fixture.Find("麒麟"));
        Assert.Empty(fixture.Find("invoice"));
        Assert.Empty(fixture.Find("&amp;"));
    }

    [Theory]
    [InlineData("big5")]
    [InlineData("gb18030")]
    public async Task Body_is_decoded_with_the_part_charset(string charset)
    {
        using var fixture = new SearchFixture();
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();
        StoredMessage stored = await fixture.DeliverAsync(account, inbox, TestMail.Message("<a@x>", parts: SearchMail.Body("text/plain", charset)), uid: 1);

        await fixture.DownloadAsync(stored.Id, "1", Encoding.GetEncoding(charset).GetBytes("年度報告已完成"));

        Assert.Equal([stored.Id.Value], fixture.Find("年度報告"));
    }

    [Fact]
    public async Task Unknown_charset_is_decoded_as_utf8()
    {
        using var fixture = new SearchFixture();
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();
        StoredMessage stored = await fixture.DeliverAsync(account, inbox, TestMail.Message("<a@x>", parts: SearchMail.Body("text/plain", "x-no-such-charset")), uid: 1);

        await fixture.DownloadAsync(stored.Id, "1", "年度報告已完成");

        Assert.Equal([stored.Id.Value], fixture.Find("年度報告"));
    }

    [Fact]
    public async Task Missing_content_file_is_indexed_as_not_downloaded_without_throwing()
    {
        using var fixture = new SearchFixture();
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();
        StoredMessage stored = await fixture.DeliverAsync(account, inbox, TestMail.Message("<a@x>", subject: "會議", parts: SearchMail.PlainBody), uid: 1);

        await fixture.WriteAsync(t => fixture.Store.WritePartContent(t, stored.Id, "1", TestMail.Hash(1), 10));

        Assert.Equal([stored.Id.Value], fixture.Find("會議"));
        Assert.Equal([stored.Id.Value], fixture.Rowids("search_unigram"));
    }

    [Fact]
    public async Task Evicted_body_stays_in_the_index()
    {
        using var fixture = new SearchFixture();
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();
        StoredMessage stored = await fixture.DeliverAsync(account, inbox, TestMail.Message("<a@x>", parts: SearchMail.PlainBody), uid: 1);
        ContentHash hash = await fixture.DownloadAsync(stored.Id, "1", "蝴蝶蘭 orchid");

        ContentRelease release = await fixture.WriteAsync(t =>
            fixture.Store.EvictContent(t, MailFixture.Start.AddDays(1), MailFixture.Start.AddDays(1), limit: 10));
        File.Delete(fixture.PathOf(hash));

        Assert.Equal(1, release.MessageCount);
        Assert.Equal([stored.Id.Value], fixture.Find("蝴蝶蘭"));
        Assert.Equal([stored.Id.Value], fixture.Find("orchid"));
    }

    [Fact]
    public async Task Orphan_stays_in_the_index_and_purged_message_is_removed()
    {
        using var fixture = new SearchFixture();
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();
        StoredMessage purged = await fixture.DeliverAsync(account, inbox, TestMail.Message("<a@x>", subject: "鳳梨酥 pineapple"), uid: 1);
        StoredMessage kept = await fixture.DeliverAsync(account, inbox, TestMail.Message("<b@x>", subject: "鳳梨酥 cake", received: MailFixture.Start.AddMinutes(1)), uid: 2);

        await fixture.WriteAsync(t => fixture.Store.RemovePlacement(t, inbox, 1, 1));
        Assert.Equal([kept.Id.Value, purged.Id.Value], fixture.Find("鳳梨酥"));

        fixture.Time.Advance(TimeSpan.FromHours(25));
        ContentRelease release = await fixture.WriteAsync(t => fixture.Store.PurgeOrphans(t, account, fixture.Time.Now - TimeSpan.FromHours(24), limit: 10));

        Assert.Equal(1, release.MessageCount);
        Assert.Equal([kept.Id.Value], fixture.Find("鳳梨酥"));
        Assert.Empty(fixture.Find("pineapple"));
        Assert.Equal([kept.Id.Value], fixture.Rowids("search_unigram"));
        Assert.Equal([kept.Id.Value], fixture.Rowids("search_trigram"));
    }

    [Fact]
    public async Task Deleting_an_account_removes_its_messages_from_the_index()
    {
        using var fixture = new SearchFixture();
        (AccountId first, FolderId firstInbox) = await fixture.SetupAsync("first@example.com");
        (AccountId second, FolderId secondInbox) = await fixture.SetupAsync("second@example.com");
        await fixture.DeliverAsync(first, firstInbox, TestMail.Message("<a@x>", subject: "報價"), uid: 1);
        StoredMessage kept = await fixture.DeliverAsync(second, secondInbox, TestMail.Message("<b@x>", subject: "報價", received: MailFixture.Start.AddMinutes(1)), uid: 1);

        await fixture.WriteAsync(t => fixture.Store.DeleteAccount(t, first));

        Assert.Equal([kept.Id.Value], fixture.Find("報價"));
        Assert.Equal([kept.Id.Value], fixture.Rowids("search_unigram"));
        Assert.Equal([kept.Id.Value], fixture.Rowids("search_trigram"));
    }

    [Fact]
    public async Task Message_created_and_deleted_in_one_transaction_leaves_no_row()
    {
        using var fixture = new SearchFixture();
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();

        await fixture.WriteAsync(t =>
        {
            StoredMessage stored = fixture.Store.WriteMessage(t, account, TestMail.Message("<a@x>", subject: "短暫"));
            fixture.Store.UpsertPlacement(t, stored.Id, inbox, 1, 1, PlacementFlagSet.None);
            fixture.Store.DeleteAccount(t, account);
        });

        Assert.Empty(fixture.MessageIds());
        Assert.Empty(fixture.Rowids("search_unigram"));
        Assert.Empty(fixture.Rowids("search_trigram"));
        Assert.Empty(fixture.Find("短暫"));
    }

    [Fact]
    public async Task Failed_transaction_leaves_the_index_unchanged()
    {
        using var fixture = new SearchFixture();
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.WriteAsync(t =>
        {
            StoredMessage stored = fixture.Store.WriteMessage(t, account, TestMail.Message("<a@x>", subject: "回復"));
            fixture.Store.UpsertPlacement(t, stored.Id, inbox, 1, 1, PlacementFlagSet.None);
            throw new InvalidOperationException("Simulated failure.");
        }));

        Assert.Empty(fixture.Find("回復"));
        Assert.Empty(fixture.Rowids("search_unigram"));
        Assert.Empty(fixture.IndexStates());
    }

    [Fact]
    public async Task Attachment_file_names_are_indexed_including_chinese_long_and_several_names()
    {
        using var fixture = new SearchFixture();
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();
        const string longName = "2026年度第三季營運檢討會議_財務部彙整版本_v12_最終確認稿（請勿外流）_附錄A至附錄F完整資料.xlsx";
        MessagePart[] parts =
        [
            new("1", "text/plain", PartRole.Body) { Charset = "utf-8" },
            new("2", "application/pdf", PartRole.Attachment) { FileName = "報價單.pdf" },
            new("3", "application/vnd.ms-excel", PartRole.Attachment) { FileName = longName },
            new("4", "image/png", PartRole.Attachment) { FileName = "Screenshot 2026-12-01 at 10.15.42.png" },
        ];
        StoredMessage stored = await fixture.DeliverAsync(account, inbox, TestMail.Message("<a@x>", subject: "附件", parts: parts), uid: 1);
        StoredMessage other = await fixture.DeliverAsync(account, inbox, TestMail.Message("<b@x>", subject: "沒有附件", received: MailFixture.Start.AddMinutes(1)), uid: 2);

        long[] expected = [stored.Id.Value];
        Assert.Equal(expected, fixture.Find("報價單"));
        Assert.Equal(expected, fixture.Find("報價單.pdf"));
        Assert.Equal(expected, fixture.Find("營運檢討會議"));
        Assert.Equal(expected, fixture.Find("財務部彙整版本"));
        Assert.Equal(expected, fixture.Find("請勿外流"));
        Assert.Equal(expected, fixture.Find("附錄A"));
        Assert.Equal(expected, fixture.Find("v12"));
        Assert.Equal(expected, fixture.Find("xlsx"));
        Assert.Equal(expected, fixture.Find("Screenshot"));
        Assert.Equal(expected, fixture.Find("10.15.42"));
        Assert.Equal(expected, fixture.Find("2026-12-01"));
        Assert.Equal(expected, fixture.Find("pdf"));
        Assert.Equal(expected, fixture.Find("報價單 xlsx Screenshot"));
        Assert.Empty(fixture.Find("docx"));
        Assert.Equal([other.Id.Value, stored.Id.Value], fixture.Find("附件"));
    }

    [Fact]
    public async Task Only_named_attachment_parts_contribute_file_names()
    {
        using var fixture = new SearchFixture();
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();
        MessagePart[] parts =
        [
            new("1", "text/html", PartRole.Body) { Charset = "utf-8", FileName = "內文檔名.html" },
            new("2", "image/png", PartRole.Inline) { FileName = "內嵌標誌.png", ContentId = "logo@example.com" },
            new("3", "application/octet-stream", PartRole.Attachment),
            new("4", "application/octet-stream", PartRole.Other) { FileName = "其他部分.bin" },
            new("5", "application/zip", PartRole.Attachment) { FileName = "   " },
        ];

        StoredMessage stored = await fixture.DeliverAsync(account, inbox, TestMail.Message("<a@x>", subject: "主旨", parts: parts), uid: 1);

        Assert.Equal([stored.Id.Value], fixture.Find("主旨"));
        Assert.Empty(fixture.Find("內文檔名"));
        Assert.Empty(fixture.Find("內嵌標誌"));
        Assert.Empty(fixture.Find("其他部分"));
        Assert.Empty(fixture.Find("html"));
        Assert.Empty(fixture.Find("png"));
    }

    [Fact]
    public async Task Attachment_file_names_are_normalized_like_the_other_fields()
    {
        using var fixture = new SearchFixture();
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();
        MessagePart[] parts = [new("2", "application/pdf", PartRole.Attachment) { FileName = "ＱＵＯＴＥ－２０２６（修訂）.pdf" }];

        StoredMessage stored = await fixture.DeliverAsync(account, inbox, TestMail.Message("<a@x>", parts: parts), uid: 1);

        long[] expected = [stored.Id.Value];
        Assert.Equal(expected, fixture.Find("quote"));
        Assert.Equal(expected, fixture.Find("QUOTE-2026"));
        Assert.Equal(expected, fixture.Find("修訂"));
        Assert.Equal(expected, fixture.Find("２０２６"));
    }
}
