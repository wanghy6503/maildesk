using Dapper;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.LocalArchive;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Reading;
using MailDesk.Infrastructure.Tests.Storage.Core;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.LocalArchive;

/// <summary>
/// 本機封存在郵件儲存中的規則：帳號與資料夾、以原始內容的雜湊識別的郵件、沒有伺服器識別的本機副本，
/// 只改本機資料的旗標、搬移與永久刪除，以及同步與快取回收碰不到它。每一步都以從頭計算的結果核對。
/// </summary>
public sealed class LocalArchiveStoreTests
{
    [Fact]
    public async Task The_local_archive_is_created_once_with_its_views_and_first_folder_and_no_identity()
    {
        using var fixture = new MailFixture();

        LocalArchiveAccount created = await fixture.WriteAsync(t => fixture.Store.EnsureLocalArchive(t, " Archive ", " Imported "));
        LocalArchiveAccount again = await fixture.WriteAsync(t => fixture.Store.EnsureLocalArchive(t, "Other", "Other"));

        Assert.True(created.Created);
        Assert.NotNull(created.Folder);
        Assert.Equal(new LocalArchiveAccount(created.Account, null, Created: false), again);
        Assert.Equal(
            ("", "Archive", null, "local_archive"),
            fixture.Query<(string, string, string?, string)>("SELECT address, display_name, provider, kind FROM account").Single());
        Assert.Equal(
            ["Imported|folder", "all_mail|view", "starred|view"],
            fixture.Query<string>("SELECT path || '|' || kind FROM folder ORDER BY path"));
        Assert.Equal(0, fixture.Scalar<long>("SELECT count(*) FROM identity"));
        Assert.Contains(created.Account, fixture.Storage.Published[0].Accounts);
        await fixture.WriteAsync(t => Assert.Equal(created.Account, MailStore.FindLocalArchive(t)));
    }

    [Fact]
    public async Task An_imported_message_is_identified_by_its_raw_content_and_has_a_local_copy_without_server_identity()
    {
        using var fixture = new MailFixture();
        (AccountId archive, FolderId imported) = await ArchiveAsync(fixture);

        ArchivedMessage message = await ImportAsync(fixture, imported, TestMail.Message("<a@example.com>", parts: [new MessagePart("1", "text/plain", PartRole.Body)]), seed: 1);

        Assert.True(message.Created);
        Assert.Equal(
            ("a:" + TestMail.Hash(1), TestMail.Hash(1), 2L),
            fixture.Query<(string, string, long)>("SELECT identity_key, raw_content_hash, download_state FROM message").Single());
        Assert.Equal(
            (imported.Value, (long?)null, (long?)null, 1L),
            fixture.Query<(long, long?, long?, long)>("SELECT folder_id, uid_validity, uid, flags FROM placement").Single());
        (FolderId starred, FolderId allMail) = fixture.Views(archive);
        Assert.Equal([allMail.Value, imported.Value], fixture.Memberships(message.Thread).Keys.Order());
        Assert.Equal((1, 0), fixture.Counts(imported));
        Assert.Equal((0, 0), fixture.Counts(starred));
        fixture.AssertConsistent();
    }

    [Fact]
    public async Task The_same_raw_content_is_archived_once_and_reports_where_it_already_is()
    {
        using var fixture = new MailFixture();
        (AccountId archive, FolderId imported) = await ArchiveAsync(fixture);
        FolderId other = await fixture.WriteAsync(t => fixture.Store.AddArchiveFolder(t, archive, "Other"));
        ArchivedMessage first = await ImportAsync(fixture, imported, TestMail.Message("<a@example.com>"), seed: 1);

        ArchivedMessage again = await ImportAsync(fixture, other, TestMail.Message("<a@example.com>", subject: "Changed"), seed: 1);
        ArchivedMessage sameHeaders = await ImportAsync(fixture, other, TestMail.Message("<a@example.com>"), seed: 2);

        Assert.Equal(new ArchivedMessage(first.Message, first.Thread, imported, Created: false), again);
        Assert.True(sameHeaders.Created);
        Assert.Equal(2, fixture.Scalar<long>("SELECT count(*) FROM message"));
        Assert.Equal("Subject", fixture.Scalar<string>("SELECT subject FROM message WHERE id = @id", new { id = first.Message.Value }));
        fixture.AssertConsistent();
    }

    [Fact]
    public async Task Replies_are_threaded_inside_the_archive_only()
    {
        using var fixture = new MailFixture();
        AccountId server = await fixture.AddAccountAsync();
        FolderId inbox = await fixture.CollectionAsync(server, "INBOX", CollectionRole.Inbox);
        StoredMessage original = await fixture.DeliverAsync(server, inbox, TestMail.Message("<root@example.com>"), uid: 1);
        (_, FolderId imported) = await ArchiveAsync(fixture);

        ArchivedMessage root = await ImportAsync(fixture, imported, TestMail.Message("<root@example.com>"), seed: 1);
        ArchivedMessage reply = await ImportAsync(fixture, imported, TestMail.Message("<reply@example.com>", inReplyTo: ["<root@example.com>"]), seed: 2);

        Assert.Equal(root.Thread, reply.Thread);
        Assert.NotEqual(original.Thread, root.Thread);
        fixture.AssertConsistent();
    }

    [Fact]
    public async Task Read_and_star_change_only_the_local_copy_and_report_the_previous_value()
    {
        using var fixture = new MailFixture();
        (AccountId archive, FolderId imported) = await ArchiveAsync(fixture);
        ArchivedMessage message = await ImportAsync(fixture, imported, TestMail.Message("<a@example.com>"), seed: 1, PlacementFlagSet.None);
        Assert.Equal((1, 1), fixture.Counts(imported));

        bool? wasRead = await fixture.WriteAsync(t => fixture.Store.SetArchiveFlag(t, message.Message, PlacementFlagSet.Seen, true), ChangeOrigin.LocalAction);
        bool? wasStarred = await fixture.WriteAsync(t => fixture.Store.SetArchiveFlag(t, message.Message, PlacementFlagSet.Flagged, true), ChangeOrigin.LocalAction);
        bool? again = await fixture.WriteAsync(t => fixture.Store.SetArchiveFlag(t, message.Message, PlacementFlagSet.Flagged, true), ChangeOrigin.LocalAction);

        Assert.Equal((false, false, true), (wasRead, wasStarred, again));
        Assert.Equal(3L, fixture.Scalar<long>("SELECT flags FROM placement"));
        Assert.Equal((1, 0), fixture.Counts(imported));
        Assert.Equal((1, 0), fixture.Counts(fixture.Views(archive).Starred));
        fixture.AssertConsistent();
        await Assert.ThrowsAsync<ArgumentException>(() => fixture.WriteAsync(t => fixture.Store.SetArchiveFlag(t, message.Message, PlacementFlagSet.Draft, true)));
    }

    [Fact]
    public async Task A_copy_moves_between_archive_folders_and_never_to_another_account()
    {
        using var fixture = new MailFixture();
        AccountId server = await fixture.AddAccountAsync();
        FolderId inbox = await fixture.CollectionAsync(server, "INBOX", CollectionRole.Inbox);
        (AccountId archive, FolderId imported) = await ArchiveAsync(fixture);
        FolderId other = await fixture.WriteAsync(t => fixture.Store.AddArchiveFolder(t, archive, "Other"));
        ArchivedMessage message = await ImportAsync(fixture, imported, TestMail.Message("<a@example.com>"), seed: 1);

        FolderId? from = await fixture.WriteAsync(t => fixture.Store.MoveArchiveCopy(t, message.Message, other), ChangeOrigin.LocalAction);

        Assert.Equal(imported, from);
        Assert.Equal(other.Value, fixture.Scalar<long>("SELECT folder_id FROM placement"));
        Assert.Equal((0, 0), fixture.Counts(imported));
        Assert.Equal((1, 0), fixture.Counts(other));
        ThreadChange change = Assert.Single(fixture.LastChanges.Threads);
        Assert.Contains(imported, change.Before);
        Assert.Contains(other, change.After);
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.WriteAsync(t => fixture.Store.MoveArchiveCopy(t, message.Message, inbox)));
        fixture.AssertConsistent();
    }

    [Fact]
    public async Task Permanent_deletion_removes_the_message_its_empty_thread_and_releases_the_content()
    {
        using var fixture = new MailFixture();
        (_, FolderId imported) = await ArchiveAsync(fixture);
        ArchivedMessage root = await ImportAsync(fixture, imported, TestMail.Message("<root@example.com>"), seed: 1);
        ArchivedMessage reply = await ImportAsync(fixture, imported, TestMail.Message("<reply@example.com>", inReplyTo: ["<root@example.com>"]), seed: 2);
        ArchivedMessage single = await ImportAsync(fixture, imported, TestMail.Message("<single@example.com>", parts: [new MessagePart("1", "text/plain", PartRole.Body)]), seed: 3);
        await fixture.WriteAsync(t => fixture.Store.WritePartContent(t, single.Message, "1", TestMail.Hash(30), 10));

        IReadOnlyList<string> released = await fixture.WriteAsync(t => fixture.Store.DeleteArchiveMessages(t, [reply.Message, single.Message]), ChangeOrigin.LocalAction);

        Assert.Equal(new[] { TestMail.Hash(2), TestMail.Hash(3), TestMail.Hash(30) }.Order(StringComparer.Ordinal), released.Order(StringComparer.Ordinal));
        Assert.Equal([root.Message.Value], fixture.Query<long>("SELECT id FROM message"));
        Assert.Equal([root.Thread.Value], fixture.Query<long>("SELECT id FROM thread"));
        Assert.Equal((1, 0), fixture.Counts(imported));
        Assert.Contains(fixture.LastChanges.Threads, change => change.Thread == single.Thread && change.After.Count == 0);
        fixture.AssertConsistent();
    }

    [Fact]
    public async Task Deleting_messages_of_a_server_account_through_the_archive_path_does_nothing()
    {
        using var fixture = new MailFixture();
        AccountId server = await fixture.AddAccountAsync();
        FolderId inbox = await fixture.CollectionAsync(server, "INBOX", CollectionRole.Inbox);
        StoredMessage message = await fixture.DeliverAsync(server, inbox, TestMail.Message("<a@example.com>"), uid: 1);

        IReadOnlyList<string> released = await fixture.WriteAsync(t => fixture.Store.DeleteArchiveMessages(t, [message.Id]));
        bool? flag = await fixture.WriteAsync(t => fixture.Store.SetArchiveFlag(t, message.Id, PlacementFlagSet.Seen, true));

        Assert.Empty(released);
        Assert.Null(flag);
        Assert.Equal(1, fixture.Scalar<long>("SELECT count(*) FROM message"));
        Assert.Equal(0L, fixture.Scalar<long>("SELECT flags FROM placement"));
    }

    [Fact]
    public async Task Folders_are_added_renamed_and_deleted_only_when_empty_with_unique_names()
    {
        using var fixture = new MailFixture();
        (AccountId archive, FolderId imported) = await ArchiveAsync(fixture);
        FolderId other = await fixture.WriteAsync(t => fixture.Store.AddArchiveFolder(t, archive, "Other"));
        await ImportAsync(fixture, imported, TestMail.Message("<a@example.com>"), seed: 1);

        await fixture.WriteAsync(t => fixture.Store.RenameArchiveFolder(t, other, " Projects "), ChangeOrigin.LocalAction);
        Assert.Equal("Projects", fixture.Scalar<string>("SELECT path FROM folder WHERE id = @id", new { id = other.Value }));
        Assert.Contains(fixture.LastChanges.Folders, change => change.Folder == other && change.Kind == FolderChangeKind.Structure);

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.WriteAsync(t => fixture.Store.AddArchiveFolder(t, archive, "projects")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.WriteAsync(t => fixture.Store.RenameArchiveFolder(t, other, "IMPORTED")));
        await Assert.ThrowsAsync<ArgumentException>(() => fixture.WriteAsync(t => fixture.Store.AddArchiveFolder(t, archive, "  ")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.WriteAsync(t => fixture.Store.DeleteArchiveFolder(t, imported)));

        await fixture.WriteAsync(t => fixture.Store.DeleteArchiveFolder(t, other), ChangeOrigin.LocalAction);
        Assert.Equal(0, fixture.Scalar<long>("SELECT count(*) FROM folder WHERE id = @id", new { id = other.Value }));
        fixture.AssertConsistent();
    }

    [Fact]
    public async Task The_archive_can_be_renamed_but_server_accounts_are_not_renamed_here()
    {
        using var fixture = new MailFixture();
        AccountId server = await fixture.AddAccountAsync();
        (AccountId archive, _) = await ArchiveAsync(fixture);

        await fixture.WriteAsync(t => fixture.Store.RenameLocalArchive(t, archive, "My archive"), ChangeOrigin.LocalAction);

        Assert.Equal("My archive", fixture.Scalar<string>("SELECT display_name FROM account WHERE id = @id", new { id = archive.Value }));
        Assert.Contains(archive, fixture.LastChanges.Accounts);
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.WriteAsync(t => fixture.Store.RenameLocalArchive(t, server, "Renamed")));
    }

    [Fact]
    public async Task Synchronization_writes_are_refused_for_the_local_archive()
    {
        using var fixture = new MailFixture();
        (AccountId archive, FolderId imported) = await ArchiveAsync(fixture);
        ArchivedMessage message = await ImportAsync(fixture, imported, TestMail.Message("<a@example.com>"), seed: 1);

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.WriteAsync(t => fixture.Store.UpsertCollection(t, archive, CollectionKind.Folder, "INBOX", "/", CollectionRole.Inbox)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.WriteAsync(t => fixture.Store.WriteMessage(t, archive, TestMail.Message("<b@example.com>"))));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.WriteAsync(t => fixture.Store.UpsertPlacement(t, message.Message, imported, 1, 1, PlacementFlagSet.None)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.WriteAsync(t => fixture.Store.DeleteCollection(t, imported)));

        // 以世代與 UID 指認副本的寫入比對不到沒有世代的本機副本
        Assert.False(await fixture.WriteAsync(t => fixture.Store.RemovePlacement(t, imported, 1, 1)));
        Assert.Equal(0, await fixture.WriteAsync(t => fixture.Store.RemovePlacementsOutsideEpoch(t, imported, 5)));
        Assert.False(await fixture.WriteAsync(t => fixture.Store.SetPlacementFlags(t, imported, 1, 1, PlacementFlagSet.None)));
        Assert.Equal(1, fixture.Scalar<long>("SELECT count(*) FROM placement"));
        fixture.AssertConsistent();
    }

    [Fact]
    public async Task Cache_eviction_never_releases_archived_content_however_old_it_is()
    {
        using var fixture = new MailFixture();
        AccountId server = await fixture.AddAccountAsync();
        FolderId inbox = await fixture.CollectionAsync(server, "INBOX", CollectionRole.Inbox);
        StoredMessage cached = await fixture.DeliverAsync(server, inbox, TestMail.Message("<cached@example.com>", received: MailFixture.Start.AddDays(-200)), uid: 1);
        await fixture.WriteAsync(t => fixture.Store.WriteRawContent(t, cached.Id, TestMail.Hash(100)));
        (_, FolderId imported) = await ArchiveAsync(fixture);
        ArchivedMessage archived = await ImportAsync(
            fixture,
            imported,
            TestMail.Message("<old@example.com>", date: MailFixture.Start.AddDays(-400), received: MailFixture.Start.AddDays(-400), parts: [new MessagePart("1", "text/plain", PartRole.Body)]),
            seed: 1);
        await fixture.WriteAsync(t => fixture.Store.WritePartContent(t, archived.Message, "1", TestMail.Hash(10), 5));

        fixture.Time.Advance(TimeSpan.FromDays(365));
        ContentRelease release = await fixture.WriteAsync(t => fixture.Store.EvictContent(t, fixture.Time.Now.AddDays(-90), fixture.Time.Now.AddDays(-14), 50), ChangeOrigin.Maintenance);

        Assert.Equal(1, release.MessageCount);
        Assert.Equal([TestMail.Hash(100)], release.UnreferencedHashes);
        Assert.Equal(
            (TestMail.Hash(1), 2L),
            fixture.Query<(string, long)>("SELECT raw_content_hash, download_state FROM message WHERE id = @id", new { id = archived.Message.Value }).Single());
        Assert.Equal(TestMail.Hash(10), fixture.Scalar<string>("SELECT content_hash FROM message_part WHERE message_id = @id", new { id = archived.Message.Value }));
        fixture.AssertConsistent();
    }

    [Fact]
    public async Task Archived_content_and_unfinished_uploads_are_user_data_that_is_never_evicted()
    {
        using var fixture = new MailFixture();
        AccountId server = await fixture.AddAccountAsync();
        FolderId inbox = await fixture.CollectionAsync(server, "INBOX", CollectionRole.Inbox);
        StoredMessage cached = await fixture.DeliverAsync(server, inbox, TestMail.Message("<cached@example.com>"), uid: 1);
        await fixture.WriteAsync(t => fixture.Store.WriteRawContent(t, cached.Id, TestMail.Hash(100)));
        (_, FolderId imported) = await ArchiveAsync(fixture);
        ArchivedMessage archived = await ImportAsync(fixture, imported, TestMail.Message("<a@example.com>", parts: [new MessagePart("1", "text/plain", PartRole.Body)]), seed: 1);
        await fixture.WriteAsync(t => fixture.Store.WritePartContent(t, archived.Message, "1", TestMail.Hash(10), 5));
        await fixture.WriteAsync(t =>
        {
            long request = t.Connection.ExecuteScalar<long>("INSERT INTO archive_upload_request (account_id, folder_id, created_at) VALUES (@a, @f, 0) RETURNING id", new { a = server.Value, f = inbox.Value }, t.Transaction);
            t.Connection.Execute(
                "INSERT INTO archive_upload (request_id, content_hash, created_at) VALUES (@r, @h1, 0); INSERT INTO archive_upload (request_id, content_hash, state, created_at, finished_at) VALUES (@r, @h2, 'done', 0, 1)",
                new { r = request, h1 = TestMail.Hash(50), h2 = TestMail.Hash(51) },
                t.Transaction);
        });

        var source = new LocalArchiveContentSource();
        IEnumerable<string> hashes = await fixture.Storage.ReadAsync((connection, transaction) => source.ReadReferencedHashes(connection, transaction), TestContext.Current.CancellationToken);

        Assert.False(source.IsEvictable);
        Assert.Equal(new[] { TestMail.Hash(1), TestMail.Hash(10), TestMail.Hash(50) }.Order(StringComparer.Ordinal), hashes.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task The_mailbox_directory_marks_the_local_archive()
    {
        using var fixture = new MailFixture();
        AccountId server = await fixture.AddAccountAsync();
        (AccountId archive, _) = await ArchiveAsync(fixture);

        using var reader = new StorageMailboxDirectory(fixture.Storage, fixture.Storage, new ManualTimeProvider(MailFixture.Start), NullLogger<StorageMailboxDirectory>.Instance);
        MailboxDirectory directory = await reader.GetAsync(TestContext.Current.CancellationToken);

        Assert.Equal([(server, false), (archive, true)], directory.Accounts.Select(entry => (entry.Account.Id, entry.Account.IsLocalArchive)));
        Assert.Equal(["Imported"], directory.Accounts[1].Folders.Select(folder => folder.Name));
    }

    internal static async Task<(AccountId Account, FolderId Folder)> ArchiveAsync(MailFixture fixture)
    {
        LocalArchiveAccount archive = await fixture.WriteAsync(t => fixture.Store.EnsureLocalArchive(t, "Archive", "Imported"), ChangeOrigin.LocalAction);
        return (archive.Account, archive.Folder!.Value);
    }

    internal static Task<ArchivedMessage> ImportAsync(MailFixture fixture, FolderId folder, IncomingMessage message, int seed, PlacementFlagSet flags = PlacementFlagSet.Seen) =>
        fixture.WriteAsync(t => fixture.Store.WriteArchiveMessage(t, folder, message, TestMail.Hash(seed), flags), ChangeOrigin.LocalAction);
}
