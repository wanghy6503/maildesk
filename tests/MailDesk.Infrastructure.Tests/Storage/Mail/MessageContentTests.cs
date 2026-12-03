using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Storage.Mail;

/// <summary>MIME 部分、下載完整性、摘要、快取回收、遺失的內容檔案與內容參照的來源。</summary>
public sealed class MessageContentTests
{
    private static readonly MessagePart[] Alternative =
    [
        new MessagePart("1.1", "text/plain", PartRole.Body) { Charset = "utf-8", Size = 120 },
        new MessagePart("1.2", "text/html", PartRole.Body) { Charset = "utf-8", Size = 400 },
        new MessagePart("2", "image/png", PartRole.Inline) { ContentId = "logo", Size = 2000 },
        new MessagePart("3", "application/pdf", PartRole.Attachment) { FileName = "報價.pdf", Size = 50_000 },
    ];

    [Fact]
    public async Task Mime_structure_is_stored_with_every_field_and_the_attachment_flag()
    {
        using var fixture = new MailFixture();
        (AccountId account, FolderId inbox) = await SetupAsync(fixture);

        StoredMessage message = await fixture.DeliverAsync(account, inbox, TestMail.Message("<a@x>", parts: Alternative), uid: 1);

        Assert.Equal(
            [
                ("1.1", "text/plain", "utf-8", "body", null, null, 120L),
                ("1.2", "text/html", "utf-8", "body", null, null, 400L),
                ("2", "image/png", null, "inline", null, "logo", 2000L),
                ("3", "application/pdf", null, "attachment", "報價.pdf", null, 50_000L),
            ],
            fixture.Query<(string, string, string?, string, string?, string?, long)>(
                "SELECT section, content_type, charset, role, file_name, content_id, size FROM message_part ORDER BY section"));
        Assert.Equal(1, fixture.Scalar<long>("SELECT has_attachments FROM message"));
        Assert.Equal(1, fixture.Scalar<long>("SELECT has_attachments FROM thread WHERE id = @id", new { id = message.Thread.Value }));
    }

    [Fact]
    public async Task Download_state_is_body_only_after_every_body_part_and_full_with_the_raw_content()
    {
        using var fixture = new MailFixture();
        (AccountId account, FolderId inbox) = await SetupAsync(fixture);
        StoredMessage message = await fixture.DeliverAsync(account, inbox, TestMail.Message("<a@x>", parts: Alternative), uid: 1);
        Assert.Equal(0, State(fixture, message));

        await fixture.WriteAsync(t => fixture.Store.WritePartContent(t, message.Id, "3", TestMail.Hash(3), 49_000));
        Assert.Equal(0, State(fixture, message));
        await fixture.WriteAsync(t => fixture.Store.WritePartContent(t, message.Id, "1.1", TestMail.Hash(1), 100));
        Assert.Equal(0, State(fixture, message));
        await fixture.WriteAsync(t => fixture.Store.WritePartContent(t, message.Id, "1.2", TestMail.Hash(2), 380));
        Assert.Equal(1, State(fixture, message));
        Assert.Equal(
            (TestMail.Hash(2), fixture.Time.Now.ToUnixTimeMilliseconds(), 380L),
            fixture.Query<(string, long, long)>("SELECT content_hash, fetched_at, size FROM message_part WHERE section = '1.2'").Single());

        await fixture.WriteAsync(t => fixture.Store.WriteRawContent(t, message.Id, TestMail.Hash(9)));
        Assert.Equal(2, State(fixture, message));
        Assert.Contains(fixture.LastChanges.Messages, m => m.Message == message.Id);
        fixture.AssertConsistent();
    }

    [Fact]
    public async Task Message_without_body_parts_stays_header_only_until_its_raw_content_arrives()
    {
        using var fixture = new MailFixture();
        (AccountId account, FolderId inbox) = await SetupAsync(fixture);
        StoredMessage message = await fixture.DeliverAsync(
            account, inbox, TestMail.Message("<a@x>", parts: [new MessagePart("1", "application/zip", PartRole.Attachment)]), uid: 1);

        await fixture.WriteAsync(t => fixture.Store.WritePartContent(t, message.Id, "1", TestMail.Hash(1), 10));

        Assert.Equal(0, State(fixture, message));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.WriteAsync(t => fixture.Store.WritePartContent(t, message.Id, "9", TestMail.Hash(1), 10)));
    }

    [Theory]
    [InlineData("ABCDEF0123456789abcdef0123456789abcdef0123456789abcdef0123456789")]
    [InlineData("abc")]
    [InlineData("../../../../../../../../../../../../../../../../../../../../../etc")]
    public async Task Content_hash_must_be_64_lowercase_hexadecimal_characters(string hash)
    {
        using var fixture = new MailFixture();
        (AccountId account, FolderId inbox) = await SetupAsync(fixture);
        StoredMessage message = await fixture.DeliverAsync(account, inbox, TestMail.Message("<a@x>", parts: Alternative), uid: 1);

        await Assert.ThrowsAsync<ArgumentException>(() => fixture.WriteAsync(t => fixture.Store.WriteRawContent(t, message.Id, hash)));
        await Assert.ThrowsAsync<ArgumentException>(() => fixture.WriteAsync(t => fixture.Store.WritePartContent(t, message.Id, "1.1", hash, 1)));
    }

    [Fact]
    public async Task Snippet_is_truncated_to_400_characters_without_splitting_a_surrogate_pair()
    {
        using var fixture = new MailFixture();
        (AccountId account, FolderId inbox) = await SetupAsync(fixture);
        StoredMessage message = await fixture.DeliverAsync(account, inbox, TestMail.Message("<a@x>"), uid: 1);

        await fixture.WriteAsync(t => fixture.Store.SetSnippet(t, message.Id, new string('字', 500)));
        Assert.Equal(new string('字', 400), Snippet(fixture));
        Assert.Equal(new string('字', 400), fixture.Scalar<string>("SELECT snippet FROM thread"));

        string emoji = new string('a', 399) + "😀" + "tail";
        await fixture.WriteAsync(t => fixture.Store.SetSnippet(t, message.Id, emoji));
        Assert.Equal(new string('a', 399), Snippet(fixture));

        await fixture.WriteAsync(t => fixture.Store.SetSnippet(t, message.Id, new string('b', 400)));
        Assert.Equal(new string('b', 400), Snippet(fixture));
    }

    [Fact]
    public async Task Eviction_takes_old_fetched_non_draft_messages_and_returns_only_hashes_nothing_else_references()
    {
        using var fixture = new MailFixture();
        (AccountId account, FolderId inbox) = await SetupAsync(fixture);
        FolderId drafts = await fixture.CollectionAsync(account, "Drafts", CollectionRole.Drafts);
        DateTimeOffset old = MailFixture.Start.AddDays(-100);
        MessagePart[] body = [new MessagePart("1", "text/plain", PartRole.Body)];

        StoredMessage oldMessage = await fixture.DeliverAsync(account, inbox, TestMail.Message("<old@x>", received: old, parts: body), uid: 1);
        StoredMessage sharing = await fixture.DeliverAsync(account, inbox, TestMail.Message("<recent@x>", parts: body), uid: 2);
        StoredMessage draft = await fixture.DeliverAsync(account, drafts, TestMail.Message("<draft@x>", received: old, parts: body), uid: 1);
        StoredMessage refetched = await fixture.DeliverAsync(account, inbox, TestMail.Message("<refetched@x>", received: old, parts: body), uid: 3);
        await fixture.WriteAsync(t =>
        {
            fixture.Store.WritePartContent(t, oldMessage.Id, "1", TestMail.Hash(1), 10);
            fixture.Store.WriteRawContent(t, oldMessage.Id, TestMail.Hash(2));
            fixture.Store.WritePartContent(t, sharing.Id, "1", TestMail.Hash(1), 10);
            fixture.Store.WritePartContent(t, draft.Id, "1", TestMail.Hash(3), 10);
        });
        fixture.Time.Advance(TimeSpan.FromDays(20));
        await fixture.WriteAsync(t => fixture.Store.WritePartContent(t, refetched.Id, "1", TestMail.Hash(4), 10));

        ContentRelease release = await fixture.WriteAsync(
            t => fixture.Store.EvictContent(t, fixture.Time.Now.AddDays(-90), fixture.Time.Now.AddDays(-14), 10), ChangeOrigin.Maintenance);

        Assert.Equal(1, release.MessageCount);
        Assert.Equal([TestMail.Hash(2)], release.UnreferencedHashes);
        Assert.Equal(0, State(fixture, oldMessage));
        Assert.Equal(0, fixture.Scalar<long>("SELECT count(*) FROM message_part WHERE message_id = @id AND content_hash IS NOT NULL", new { id = oldMessage.Id.Value }));
        Assert.Equal(1, State(fixture, draft));
        Assert.Equal(1, State(fixture, refetched));
        Assert.Equal(1, State(fixture, sharing));
        Assert.Equal([new MessageChange(oldMessage.Id, oldMessage.Thread, account)], fixture.LastChanges.Messages);

        ContentRelease again = await fixture.WriteAsync(t => fixture.Store.EvictContent(t, fixture.Time.Now.AddDays(-90), fixture.Time.Now.AddDays(-14), 10));
        Assert.Equal(0, again.MessageCount);
        fixture.AssertConsistent();
    }

    [Fact]
    public async Task Eviction_respects_the_batch_limit()
    {
        using var fixture = new MailFixture();
        (AccountId account, FolderId inbox) = await SetupAsync(fixture);
        for (int i = 0; i < 5; i++)
        {
            StoredMessage message = await fixture.DeliverAsync(account, inbox, TestMail.Message($"<{i}@x>", received: MailFixture.Start.AddDays(-100)), uid: i + 1);
            await fixture.WriteAsync(t => fixture.Store.WriteRawContent(t, message.Id, TestMail.Hash(i)));
        }

        fixture.Time.Advance(TimeSpan.FromDays(1));
        ContentRelease first = await fixture.WriteAsync(t => fixture.Store.EvictContent(t, fixture.Time.Now.AddDays(-90), fixture.Time.Now, 3));
        ContentRelease second = await fixture.WriteAsync(t => fixture.Store.EvictContent(t, fixture.Time.Now.AddDays(-90), fixture.Time.Now, 3));

        Assert.Equal((3, 2), (first.MessageCount, second.MessageCount));
        Assert.Equal(5, first.UnreferencedHashes.Concat(second.UnreferencedHashes).Distinct().Count());
    }

    [Fact]
    public async Task Raw_content_is_evicted_only_after_it_was_fetched_long_enough_ago()
    {
        using var fixture = new MailFixture();
        (AccountId account, FolderId inbox) = await SetupAsync(fixture);
        StoredMessage message = await fixture.DeliverAsync(account, inbox, TestMail.Message("<raw@x>", received: MailFixture.Start.AddDays(-100)), uid: 1);
        await fixture.WriteAsync(t => fixture.Store.WriteRawContent(t, message.Id, TestMail.Hash(7)));

        fixture.Time.Advance(TimeSpan.FromDays(10));
        ContentRelease tooSoon = await fixture.WriteAsync(t => fixture.Store.EvictContent(t, fixture.Time.Now.AddDays(-90), fixture.Time.Now.AddDays(-14), 10));
        fixture.Time.Advance(TimeSpan.FromDays(10));
        ContentRelease due = await fixture.WriteAsync(t => fixture.Store.EvictContent(t, fixture.Time.Now.AddDays(-90), fixture.Time.Now.AddDays(-14), 10));

        Assert.Equal(0, tooSoon.MessageCount);
        Assert.Equal(1, due.MessageCount);
        Assert.Equal([TestMail.Hash(7)], due.UnreferencedHashes);
        Assert.Equal(0, fixture.Scalar<long>("SELECT count(*) FROM message WHERE raw_fetched_at IS NOT NULL"));
        fixture.AssertConsistent();
    }

    [Fact]
    public async Task Missing_content_file_removes_every_reference_to_it_and_recomputes_the_download_state()
    {
        using var fixture = new MailFixture();
        (AccountId account, FolderId inbox) = await SetupAsync(fixture);
        MessagePart[] body = [new MessagePart("1", "text/plain", PartRole.Body)];
        StoredMessage a = await fixture.DeliverAsync(account, inbox, TestMail.Message("<a@x>", parts: body), uid: 1);
        StoredMessage b = await fixture.DeliverAsync(account, inbox, TestMail.Message("<b@x>", parts: body), uid: 2);
        await fixture.WriteAsync(t =>
        {
            fixture.Store.WritePartContent(t, a.Id, "1", TestMail.Hash(1), 10);
            fixture.Store.WritePartContent(t, b.Id, "1", TestMail.Hash(2), 10);
            fixture.Store.WriteRawContent(t, b.Id, TestMail.Hash(1));
        });

        await fixture.WriteAsync(t => fixture.Store.RemoveContentReferences(t, TestMail.Hash(1)), ChangeOrigin.Maintenance);

        Assert.Equal(0, State(fixture, a));
        Assert.Equal(1, State(fixture, b));
        Assert.Null(fixture.Scalar<string?>("SELECT raw_content_hash FROM message WHERE id = @id", new { id = b.Id.Value }));
        Assert.Equal(
            new[] { a.Id.Value, b.Id.Value }.Order(),
            fixture.LastChanges.Messages.Select(m => m.Message.Value).Order());

        int published = fixture.Storage.Published.Count;
        await fixture.WriteAsync(t => fixture.Store.RemoveContentReferences(t, TestMail.Hash(1)));
        Assert.Equal(published, fixture.Storage.Published.Count);
        fixture.AssertConsistent();
    }

    [Fact]
    public async Task Purging_returns_content_hashes_that_no_other_message_references()
    {
        using var fixture = new MailFixture();
        (AccountId account, FolderId inbox) = await SetupAsync(fixture);
        MessagePart[] body = [new MessagePart("1", "text/plain", PartRole.Body)];
        StoredMessage orphan = await fixture.DeliverAsync(account, inbox, TestMail.Message("<a@x>", parts: body), uid: 1);
        StoredMessage kept = await fixture.DeliverAsync(account, inbox, TestMail.Message("<b@x>", parts: body), uid: 2);
        await fixture.WriteAsync(t =>
        {
            fixture.Store.WritePartContent(t, orphan.Id, "1", TestMail.Hash(1), 10);
            fixture.Store.WriteRawContent(t, orphan.Id, TestMail.Hash(2));
            fixture.Store.WritePartContent(t, kept.Id, "1", TestMail.Hash(1), 10);
            fixture.Store.RemovePlacement(t, inbox, 1, 1);
        });
        fixture.Time.Advance(TimeSpan.FromDays(2));

        ContentRelease release = await fixture.WriteAsync(t => fixture.Store.PurgeOrphans(t, account, fixture.Time.Now - TimeSpan.FromDays(1), 10));

        Assert.Equal([TestMail.Hash(2)], release.UnreferencedHashes);
        Assert.Equal(0, fixture.Scalar<long>("SELECT count(*) FROM message_part WHERE message_id = @id", new { id = orphan.Id.Value }));
    }

    [Fact]
    public async Task Both_content_sources_list_the_hashes_they_reference_and_are_evictable()
    {
        using var fixture = new MailFixture();
        (AccountId account, FolderId inbox) = await SetupAsync(fixture);
        StoredMessage a = await fixture.DeliverAsync(account, inbox, TestMail.Message("<a@x>", parts: Alternative), uid: 1);
        StoredMessage b = await fixture.DeliverAsync(account, inbox, TestMail.Message("<b@x>", parts: Alternative), uid: 2);
        await fixture.WriteAsync(t =>
        {
            fixture.Store.WritePartContent(t, a.Id, "1.1", TestMail.Hash(1), 10);
            fixture.Store.WritePartContent(t, a.Id, "3", TestMail.Hash(2), 10);
            fixture.Store.WritePartContent(t, b.Id, "1.1", TestMail.Hash(1), 10);
            fixture.Store.WriteRawContent(t, b.Id, TestMail.Hash(5));
        });
        var parts = new MessagePartContentSource();
        var raw = new RawMessageContentSource();

        (List<string> partHashes, List<string> rawHashes) = await fixture.Storage.ReadAsync(
            (connection, transaction) => (parts.ReadReferencedHashes(connection, transaction).Order().ToList(), raw.ReadReferencedHashes(connection, transaction).ToList()),
            TestContext.Current.CancellationToken);

        Assert.Equal(new[] { TestMail.Hash(1), TestMail.Hash(2) }.Order(), partHashes);
        Assert.Equal([TestMail.Hash(5)], rawHashes);
        Assert.True(parts.IsEvictable);
        Assert.True(raw.IsEvictable);
    }

    [Fact]
    public async Task Write_log_lists_created_body_written_and_deleted_messages_of_the_transaction()
    {
        using var fixture = new MailFixture();
        (AccountId account, FolderId inbox) = await SetupAsync(fixture);
        StoredMessage old = await fixture.WriteAsync(t => fixture.Store.WriteMessage(t, account, TestMail.Message("<old@x>")));
        fixture.Time.Advance(TimeSpan.FromDays(2));

        MailWriteLog log = await fixture.WriteAsync(t =>
        {
            StoredMessage created = fixture.Store.WriteMessage(t, account, TestMail.Message("<new@x>", parts: Alternative, received: MailFixture.Start.AddDays(2)));
            fixture.Store.UpsertPlacement(t, created.Id, inbox, 1, 1, PlacementFlagSet.None);
            fixture.Store.WritePartContent(t, created.Id, "1.1", TestMail.Hash(1), 10);
            fixture.Store.WritePartContent(t, created.Id, "3", TestMail.Hash(2), 10);
            fixture.Store.PurgeOrphans(t, account, fixture.Time.Now - TimeSpan.FromDays(1), 10);
            return t.State<MailWriteLog>();
        });

        var written = new MessageId(fixture.Scalar<long>("SELECT id FROM message"));
        Assert.Equal([written], log.Created);
        Assert.Equal([written], log.BodyWritten);
        Assert.Equal([old.Id], log.Deleted);
    }

    private static async Task<(AccountId Account, FolderId Inbox)> SetupAsync(MailFixture fixture)
    {
        AccountId account = await fixture.AddAccountAsync();
        return (account, await fixture.CollectionAsync(account, "INBOX", CollectionRole.Inbox));
    }

    private static long State(MailFixture fixture, StoredMessage message) =>
        fixture.Scalar<long>("SELECT download_state FROM message WHERE id = @id", new { id = message.Id.Value });

    private static string? Snippet(MailFixture fixture) => fixture.Scalar<string?>("SELECT snippet FROM message");
}
