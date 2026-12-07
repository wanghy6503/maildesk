using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Integration.Tests.Mime;
using MailDesk.ProtocolTesting.Imap;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Integration.Tests.LocalArchive;

/// <summary>
/// 同一個設定檔中有一個 Dovecot 帳號正在同步時，對本機封存的郵件標已讀、加星號、在本機封存的資料夾之間搬移與刪除：
/// 整段期間所有連線都只送出讀取類的命令（沒有 STORE、COPY、MOVE、EXPUNGE、APPEND），伺服器上的郵件數也沒有改變；
/// 已讀、星號與搬移可以復原，復原同樣不送出任何命令。
/// </summary>
[Collection(nameof(ProcessWideMimeSettings))]
public sealed class LocalArchiveOperationsDovecotTests(DovecotFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Archive_operations_during_a_running_sync_send_no_write_command_to_the_server()
    {
        await using LocalArchiveHarness harness = await LocalArchiveHarness.CreateAsync(fixture);
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Sync.Account, Token))
        {
            await seeder.AppendAsync("INBOX", 2, firstSeed: 1, Token);
        }

        await harness.ImportAsync(
            ArchiveUploadDovecotTests.Eml("one@example.com", "One", new DateTimeOffset(2026, 4, 1, 8, 0, 0, TimeSpan.Zero)),
            ArchiveUploadDovecotTests.Eml("two@example.com", "Two", new DateTimeOffset(2026, 4, 2, 8, 0, 0, TimeSpan.Zero)),
            ArchiveUploadDovecotTests.Eml("three@example.com", "Three", new DateTimeOffset(2026, 4, 3, 8, 0, 0, TimeSpan.Zero)),
            ArchiveUploadDovecotTests.Eml("four@example.com", "Four", new DateTimeOffset(2026, 4, 4, 8, 0, 0, TimeSpan.Zero)));

        // 同步執行者整段期間都在運作：操作如果產生伺服器命令，它會送出
        await harness.StartAndSyncAsync();
        int serverMessages = await harness.ServerMessageCountAsync();

        var archive = new AccountId((await harness.Sync.QueryAsync<long>("SELECT id FROM account WHERE kind = 'local_archive'")).Single());
        var imported = new FolderId((await harness.Sync.QueryAsync<long>(
            "SELECT id FROM folder WHERE account_id = @account AND kind = 'folder' ORDER BY id", new { account = archive.Value })).Single());
        FolderId projects = await harness.Sync.WriteAsync(t => harness.Sync.Store.AddArchiveFolder(t, archive, "Projects"));
        ThreadId[] threads =
        [
            .. (await harness.Sync.QueryAsync<long>(
                "SELECT thread_id FROM message WHERE account_id = @account ORDER BY id", new { account = archive.Value })).Select(id => new ThreadId(id)),
        ];
        Assert.Equal(4, threads.Length);

        var operations = new MailOperations(harness.Sync.Writer, harness.Sync.Operations, new MailActionPlanner(), harness.Sync.Store);
        var undo = new UndoHistory(harness.Sync.Writer, harness.Sync.Operations, NullLogger<UndoHistory>.Instance, harness.Sync.Store);
        var view = new MailboxView(MailboxViewKind.Folder, archive, imported);

        // 匯入的郵件是已讀的：先標為未讀再標為已讀，兩次都要有改變
        OperationOutcome unread = await operations.PerformAsync(new MailAction(MailActionKind.MarkUnread), view, [threads[0]], OperationSource.User, Token);
        OperationOutcome read = await operations.PerformAsync(new MailAction(MailActionKind.MarkRead), view, [threads[0]], OperationSource.User, Token);
        OperationOutcome starred = await operations.PerformAsync(new MailAction(MailActionKind.Star), view, [threads[1]], OperationSource.User, Token);
        OperationOutcome moved = await operations.PerformAsync(new MailAction(MailActionKind.MoveToFolder, projects), view, [threads[2]], OperationSource.User, Token);
        OperationOutcome deleted = await operations.PerformAsync(new MailAction(MailActionKind.Delete), view, [threads[3]], OperationSource.User, Token);

        // 立即完成：沒有任何等待送出的操作，所以同步執行者沒有命令可以送出
        Assert.All(new[] { unread, read, starred, moved, deleted }, outcome => Assert.Single(outcome.Changed));
        Assert.Equal(MailActionKind.DeletePermanently, deleted.Action);
        Assert.False(deleted.CanUndo);
        Assert.Empty(await harness.Sync.QueryAsync<long>("SELECT id FROM operation WHERE state IN ('pending', 'sending', 'awaiting_destination')"));

        // 已讀、星號與搬移可以復原
        foreach (OperationOutcome outcome in new[] { read, starred, moved })
        {
            UndoEntry entry = Assert.IsType<UndoEntry>(undo.Push(outcome.Action!.Value, outcome));
            Assert.NotNull(await undo.UndoAsync(entry.Batch, Token));
        }

        // 復原之後：第一封回到未讀、第二封只剩匯入時的已讀、第三封回到原本的資料夾，刪除的那一封不再存在
        Assert.Equal([0L, 1L, 1L], await FlagsAsync(harness, archive));
        Assert.Empty(await harness.Sync.QueryAsync<long>("SELECT message_id FROM placement WHERE folder_id = @folder", new { folder = projects.Value }));
        Assert.Equal(3, (await harness.Sync.QueryAsync<long>("SELECT id FROM message WHERE account_id = @account", new { account = archive.Value })).Count);

        // 再同步一輪，操作如果留下了什麼要送出的，這一輪會送出
        await harness.SyncNowAsync();

        harness.Sync.AssertOnlyReadCommands();
        Assert.Equal(0, harness.Appends());
        Assert.Equal(serverMessages, await harness.ServerMessageCountAsync());
        await harness.Sync.AssertConsistentAsync();
    }

    /// <summary>本機封存每封郵件的旗標，依郵件的順序。</summary>
    private static Task<List<long>> FlagsAsync(LocalArchiveHarness harness, AccountId archive) =>
        harness.Sync.QueryAsync<long>(
            "SELECT p.flags FROM placement p JOIN message m ON m.id = p.message_id WHERE m.account_id = @account ORDER BY m.id",
            new { account = archive.Value });
}
