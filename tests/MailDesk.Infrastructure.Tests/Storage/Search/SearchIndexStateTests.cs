using Dapper;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Storage.Search;

/// <summary>
/// 每封郵件的索引狀態：與索引列在同一個交易中寫入、刪除與回復；內文下載後內文已索引，快取回收不改變它；
/// 整列重寫時一併清除變體。
/// </summary>
public sealed class SearchIndexStateTests
{
    [Fact]
    public async Task New_message_gets_an_index_status_at_the_current_version_in_the_same_transaction()
    {
        using var fixture = new SearchFixture();
        long[] states = [];
        long[] rows = [];
        var observer = new Observer(t =>
        {
            states = [.. t.Connection.Query<long>("SELECT message_id FROM search_document", transaction: t.Transaction)];
            rows = [.. t.Connection.Query<long>("SELECT rowid FROM search_unigram", transaction: t.Transaction)];
        });
        using var storage = new TestStorage(fixture.Store, fixture.Index, observer);

        StoredMessage stored = await storage.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, t =>
        {
            AccountId account = fixture.Store.AddAccount(t, new NewAccount("me@example.com", "Me", AccountProvider.Imap));
            FolderId inbox = fixture.Store.UpsertCollection(t, account, CollectionKind.Folder, "INBOX", "/", CollectionRole.Inbox);
            StoredMessage message = fixture.Store.WriteMessage(t, account, TestMail.Message("<a@x>", parts: SearchMail.PlainBody));
            fixture.Store.UpsertPlacement(t, message.Id, inbox, 1, 1, PlacementFlagSet.None);
            return message;
        }, TestContext.Current.CancellationToken);

        // 提交之前（下一個參與者執行時）兩者都已寫入
        Assert.Equal([stored.Id.Value], states);
        Assert.Equal([stored.Id.Value], rows);
        Assert.Equal(
            [IndexState.Current(stored.Id.Value, bodyIndexed: false)],
            storage.Connection.Query<IndexState>("SELECT message_id AS Message, index_version AS Version, body_indexed AS BodyIndexed, variants_version AS Variants FROM search_document"));
    }

    [Fact]
    public async Task A_failure_after_the_index_is_written_rolls_back_both_the_rows_and_the_status()
    {
        using var fixture = new SearchFixture();
        using var storage = new TestStorage(fixture.Store, fixture.Index, new Observer(_ => throw new InvalidOperationException("Simulated failure.")));
        CancellationToken token = TestContext.Current.CancellationToken;

        await Assert.ThrowsAsync<InvalidOperationException>(() => storage.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, t =>
        {
            AccountId account = fixture.Store.AddAccount(t, new NewAccount("me@example.com", "Me", AccountProvider.Imap));
            FolderId inbox = fixture.Store.UpsertCollection(t, account, CollectionKind.Folder, "INBOX", "/", CollectionRole.Inbox);
            StoredMessage message = fixture.Store.WriteMessage(t, account, TestMail.Message("<a@x>", subject: "回復"));
            fixture.Store.UpsertPlacement(t, message.Id, inbox, 1, 1, PlacementFlagSet.None);
        }, token));

        Assert.Empty(storage.Connection.Query<long>("SELECT id FROM message"));
        Assert.Empty(storage.Connection.Query<long>("SELECT rowid FROM search_unigram"));
        Assert.Empty(storage.Connection.Query<long>("SELECT rowid FROM search_trigram"));
        Assert.Empty(storage.Connection.Query<long>("SELECT message_id FROM search_document"));
    }

    [Fact]
    public async Task A_failed_body_write_keeps_the_previous_rows_and_status()
    {
        using var fixture = new SearchFixture();
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();
        StoredMessage stored = await fixture.DeliverAsync(account, inbox, TestMail.Message("<a@x>", subject: "季度會議", parts: SearchMail.PlainBody), uid: 1);
        StoredContent body = await fixture.Content.WriteAsync("蝴蝶蘭"u8.ToArray(), TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.WriteAsync(t =>
        {
            fixture.Store.WritePartContent(t, stored.Id, "1", body.Hash.Value, body.Length);
            throw new InvalidOperationException("Simulated failure.");
        }));

        Assert.Equal([IndexState.Current(stored.Id.Value, bodyIndexed: false)], fixture.IndexStates());
        Assert.Empty(fixture.Find("蝴蝶蘭"));
        Assert.Equal([stored.Id.Value], fixture.Find("季度會議"));
    }

    [Fact]
    public async Task Body_download_marks_the_body_indexed_and_cache_eviction_keeps_the_rows_and_the_flag()
    {
        using var fixture = new SearchFixture();
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();
        StoredMessage stored = await fixture.DeliverAsync(account, inbox, TestMail.Message("<a@x>", parts: SearchMail.PlainBody), uid: 1);
        Assert.Equal([IndexState.Current(stored.Id.Value, bodyIndexed: false)], fixture.IndexStates());

        ContentHash hash = await fixture.DownloadAsync(stored.Id, "1", "蝴蝶蘭 orchid");

        Assert.Equal([IndexState.Current(stored.Id.Value, bodyIndexed: true)], fixture.IndexStates());
        Assert.Equal([stored.Id.Value], fixture.Find("蝴蝶蘭"));

        ContentRelease release = await fixture.WriteAsync(t => fixture.Store.EvictContent(t, MailFixture.Start.AddDays(1), MailFixture.Start.AddDays(1), limit: 10));
        File.Delete(fixture.PathOf(hash));

        Assert.Equal(1, release.MessageCount);
        Assert.Equal(0, fixture.Connection.QuerySingle<long>("SELECT download_state FROM message WHERE id = @Id", new { Id = stored.Id.Value }));
        Assert.Equal([IndexState.Current(stored.Id.Value, bodyIndexed: true)], fixture.IndexStates());
        Assert.Equal([stored.Id.Value], fixture.Find("蝴蝶蘭"));
        Assert.Equal([stored.Id.Value], fixture.Find("orchid"));
    }

    [Fact]
    public async Task Body_is_indexed_when_any_body_part_has_content()
    {
        using var fixture = new SearchFixture();
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();
        MessagePart[] parts =
        [
            new("1", "text/plain", PartRole.Body) { Charset = "utf-8" },
            new("2", "text/plain", PartRole.Body) { Charset = "utf-8" },
            new("3", "application/pdf", PartRole.Attachment) { FileName = "a.pdf" },
        ];
        StoredMessage stored = await fixture.DeliverAsync(account, inbox, TestMail.Message("<a@x>", parts: parts), uid: 1);

        // 附件的內容不是內文
        await fixture.DownloadAsync(stored.Id, "3", "%PDF");
        Assert.Equal([IndexState.Current(stored.Id.Value, bodyIndexed: false)], fixture.IndexStates());

        await fixture.DownloadAsync(stored.Id, "2", "第二段");

        Assert.Equal([IndexState.Current(stored.Id.Value, bodyIndexed: true)], fixture.IndexStates());
        Assert.Equal([stored.Id.Value], fixture.Find("第二段"));
    }

    [Fact]
    public async Task A_missing_body_content_file_is_not_counted_as_an_indexed_body()
    {
        using var fixture = new SearchFixture();
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();
        StoredMessage stored = await fixture.DeliverAsync(account, inbox, TestMail.Message("<a@x>", parts: SearchMail.PlainBody), uid: 1);

        await fixture.WriteAsync(t => fixture.Store.WritePartContent(t, stored.Id, "1", TestMail.Hash(1), 10));

        Assert.Equal([IndexState.Current(stored.Id.Value, bodyIndexed: false)], fixture.IndexStates());
    }

    [Fact]
    public async Task Purge_and_account_deletion_delete_the_status_with_the_rows()
    {
        using var fixture = new SearchFixture();
        (AccountId first, FolderId firstInbox) = await fixture.SetupAsync("first@example.com");
        (AccountId second, FolderId secondInbox) = await fixture.SetupAsync("second@example.com");
        await fixture.DeliverAsync(first, firstInbox, TestMail.Message("<a@x>"), uid: 1);
        StoredMessage kept = await fixture.DeliverAsync(first, firstInbox, TestMail.Message("<b@x>", received: MailFixture.Start.AddMinutes(1)), uid: 2);
        await fixture.DeliverAsync(second, secondInbox, TestMail.Message("<c@x>", received: MailFixture.Start.AddMinutes(2)), uid: 1);
        Assert.Equal(3, fixture.IndexStates().Length);

        await fixture.WriteAsync(t => fixture.Store.RemovePlacement(t, firstInbox, 1, 1));
        fixture.Time.Advance(TimeSpan.FromHours(25));
        await fixture.WriteAsync(t => fixture.Store.PurgeOrphans(t, first, fixture.Time.Now - TimeSpan.FromHours(24), limit: 10));
        await fixture.WriteAsync(t => fixture.Store.DeleteAccount(t, second));

        Assert.Equal([IndexState.Current(kept.Id.Value, bodyIndexed: false)], fixture.IndexStates());
        Assert.Equal([kept.Id.Value], fixture.Rowids("search_unigram"));
        Assert.Equal([kept.Id.Value], fixture.Rowids("search_trigram"));
    }

    [Fact]
    public async Task Rewriting_a_message_clears_its_variants_and_their_version_and_purging_deletes_them()
    {
        using var fixture = new SearchFixture();
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();
        StoredMessage rewritten = await fixture.DeliverAsync(account, inbox, TestMail.Message("<a@x>", parts: SearchMail.PlainBody), uid: 1);
        StoredMessage purged = await fixture.DeliverAsync(account, inbox, TestMail.Message("<b@x>", received: MailFixture.Start.AddMinutes(1)), uid: 2);

        // 由變體的寫入者寫入的變體與它的版本
        await fixture.WriteAsync(t =>
        {
            foreach (long id in new[] { rewritten.Id.Value, purged.Id.Value })
            {
                SearchFixture.Execute(t, "INSERT INTO search_variant_unigram (rowid, subject, body, attachments) VALUES (@id, ' 軟  體 ', '', '')", new { id });
                SearchFixture.Execute(t, "INSERT INTO search_variant_trigram (rowid, subject, body, attachments) VALUES (@id, 'variant', '', '')", new { id });
                SearchFixture.Execute(t, "UPDATE search_document SET variants_version = 'engine-1|dictionary-1|words-1' WHERE message_id = @id", new { id });
            }
        });

        await fixture.DownloadAsync(rewritten.Id, "1", "內文");
        await fixture.WriteAsync(t => fixture.Store.RemovePlacement(t, inbox, 1, 2));
        fixture.Time.Advance(TimeSpan.FromHours(25));
        await fixture.WriteAsync(t => fixture.Store.PurgeOrphans(t, account, fixture.Time.Now - TimeSpan.FromHours(24), limit: 10));

        Assert.Equal([IndexState.Current(rewritten.Id.Value, bodyIndexed: true)], fixture.IndexStates());
        Assert.Empty(fixture.Rowids("search_variant_unigram"));
        Assert.Empty(fixture.Rowids("search_variant_trigram"));
    }

    [Fact]
    public async Task Every_message_has_exactly_one_status_and_one_row_in_each_main_index()
    {
        using var fixture = new SearchFixture();
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();
        for (int i = 0; i < 5; i++)
        {
            StoredMessage stored = await fixture.DeliverAsync(account, inbox, TestMail.Message($"<m{i}@x>", received: MailFixture.Start.AddMinutes(i), parts: SearchMail.PlainBody), uid: i + 1);
            if (i % 2 == 0)
            {
                await fixture.DownloadAsync(stored.Id, "1", $"內文 {i}");
            }
        }

        long[] messages = fixture.MessageIds();
        Assert.Equal(messages, fixture.Rowids("search_unigram"));
        Assert.Equal(messages, fixture.Rowids("search_trigram"));
        Assert.Equal([.. messages.Select((m, i) => IndexState.Current(m, bodyIndexed: i % 2 == 0))], fixture.IndexStates());
    }

    /// <summary>登錄在全文索引之後的參與者：在提交之前看到交易中的資料，或擲出例外讓交易回復。</summary>
    private sealed class Observer(Action<IWriteTransaction> before) : ITransactionParticipant
    {
        public void BeforeCommit(IWriteTransaction transaction) => before(transaction);
    }
}
