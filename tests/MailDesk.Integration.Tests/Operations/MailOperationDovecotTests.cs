using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Integration.Tests.MailKit;
using MailDesk.Integration.Tests.Mime;
using MailDesk.Integration.Tests.Sync;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Messages;
using MailKit;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Integration.Tests.Operations;

/// <summary>
/// 每一種郵件操作對真實的 IMAP 伺服器：設定旗標、搬移（有 MOVE 與退回複製兩條路徑）、永久刪除與清空資料夾。
/// 每個測試結束時確認資料庫與伺服器一致，而且整個過程沒有送出一般 <c>EXPUNGE</c>。
/// </summary>
[Collection(nameof(ProcessWideMimeSettings))]
public sealed class MailOperationDovecotTests(DovecotFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Setting_a_flag_is_one_uid_store_that_leaves_the_other_flags_alone()
    {
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture);
        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(4, firstSeed: 1), _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Account, _cancellationToken))
        {
            IReadOnlyList<ServerMessage> inbox = (await seeder.GetFolderStateAsync("INBOX", _cancellationToken)).Messages;
            await seeder.AddFlagsAsync("INBOX", [inbox[0].Uid], MessageFlags.Answered, _cancellationToken);
        }

        await harness.SyncNowAsync();
        long operation = await harness.SetFlagAsync("INBOX", MailFlagKind.Seen, true, "seed-1@example.com", "seed-2@example.com");

        OperationSnapshot done = await harness.WaitForOperationAsync(operation, OperationState.Done);

        Assert.Equal(OperationState.Done, done.State);
        Assert.Equal(["applied", "applied"], done.Outcomes);
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Account, _cancellationToken))
        {
            IReadOnlyList<ServerMessage> inbox = (await seeder.GetFolderStateAsync("INBOX", _cancellationToken)).Messages;

            // 只加上 \Seen：其他用戶端設定的 \Answered 保留，沒有被整組旗標覆寫
            Assert.Equal(MessageFlags.Seen | MessageFlags.Answered, inbox[0].Flags & (MessageFlags.Seen | MessageFlags.Answered));
            Assert.Equal(MessageFlags.Seen, inbox[1].Flags & MessageFlags.Seen);
            Assert.Equal((MessageFlags)0, inbox[2].Flags & MessageFlags.Seen);
        }

        Assert.Contains(harness.Commands(), command => command.StartsWith("UID STORE", StringComparison.OrdinalIgnoreCase) && command.Contains("+FLAGS", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(harness.Commands(), command => command.Contains("UNCHANGEDSINCE", StringComparison.OrdinalIgnoreCase));
        harness.AssertBareExpunges();
        await harness.AssertConsistentAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_move_reaches_the_destination_and_binds_the_new_copy_to_the_same_message(bool withMoveExtension)
    {
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture, hideCapabilities: withMoveExtension ? null : ["MOVE"]);
        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(5, firstSeed: 1), _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();
        long moved = (await harness.MessageIdOfAsync("seed-2@example.com"))!.Value;

        long operation = await harness.MoveAsync("INBOX", "Archive", "seed-2@example.com", "seed-3@example.com");

        await harness.WaitForOperationAsync(operation, OperationState.Done);

        // 郵件的識別碼不變：目的地的新副本以識別鍵繫結到同一封郵件
        Assert.Equal(moved, await harness.MessageIdOfAsync("seed-2@example.com"));
        FolderId archive = await harness.FolderAsync("Archive");
        Assert.Equal(
            [archive.Value],
            await harness.QueryAsync<long>("SELECT folder_id FROM placement WHERE message_id = @Id", new { Id = moved }));
        Assert.Equal(2, (await harness.QueryAsync<long>(
            "SELECT count(*) FROM operation_target WHERE operation_id = @Id AND outcome = 'applied' AND result_uid IS NOT NULL",
            new { Id = operation })).Single());

        IReadOnlyList<string> commands = harness.Commands();
        if (withMoveExtension)
        {
            Assert.Contains(commands, command => command.StartsWith("UID MOVE", StringComparison.OrdinalIgnoreCase));
        }
        else
        {
            Assert.Contains(commands, command => command.StartsWith("UID COPY", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(commands, command => command.StartsWith("UID EXPUNGE", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(commands, command => command.StartsWith("UID MOVE", StringComparison.OrdinalIgnoreCase));
        }

        harness.AssertBareExpunges();
        await harness.AssertConsistentAsync();
    }

    [Fact]
    public async Task Two_copies_of_one_message_moved_together_bind_to_their_own_copies_and_undo_moves_both_back()
    {
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture);

        // 同一封郵件在收件匣有兩份副本（內容相同，識別鍵相同）
        TestMessage message = TestMessageBuilder.CreateMany(1, firstSeed: 1)[0];
        await harness.Account.SeedAsync("INBOX", [message, message], _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();
        long id = (await harness.MessageIdOfAsync("seed-1@example.com"))!.Value;
        Assert.Equal(2, (await harness.QueryAsync<long>("SELECT count(*) FROM placement WHERE message_id = @Id", new { Id = id })).Single());

        long operation = await harness.MoveEveryCopyAsync("INBOX", "Archive", "seed-1@example.com");

        await harness.WaitForOperationAsync(operation, OperationState.Done);

        // 兩份都搬到了目的地，已確認狀態與伺服器一致
        FolderId archive = await harness.FolderAsync("Archive");
        List<long> copies = await harness.QueryAsync<long>("SELECT uid FROM placement WHERE message_id = @Id AND folder_id = @Folder ORDER BY uid", new { Id = id, Folder = archive.Value });
        Assert.Equal(2, copies.Count);
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Account, _cancellationToken))
        {
            Assert.Equal(2, (await seeder.GetFolderStateAsync("Archive", _cancellationToken)).Messages.Count);
            Assert.Empty((await seeder.GetFolderStateAsync("INBOX", _cancellationToken)).Messages);
        }

        // 每個目標各自繫結到一份副本：來源 UID 較小的目標得到目的地 UID 較小的那一份
        Assert.Equal(
            copies,
            await harness.QueryAsync<long>("SELECT result_uid FROM operation_target WHERE operation_id = @Id ORDER BY uid", new { Id = operation }));

        // 復原把兩份都移回收件匣
        long batch = (await harness.QueryAsync<long>("SELECT batch_id FROM operation WHERE id = @Id", new { Id = operation })).Single();
        var history = new UndoHistory(harness.Writer, harness.Operations, NullLogger<UndoHistory>.Instance);
        history.Push(MailActionKind.MoveToFolder, new OperationOutcome(batch, [], [], [], CanUndo: true));
        UndoOutcome? undone = await history.UndoLatestAsync(_cancellationToken);
        Assert.NotNull(undone);
        long reverse = (await harness.QueryAsync<long>(
            "SELECT id FROM operation WHERE id > @Id AND kind = 'move'", new { Id = operation })).Single();
        await harness.WaitForOperationAsync(reverse, OperationState.Done);
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Account, _cancellationToken))
        {
            Assert.Empty((await seeder.GetFolderStateAsync("Archive", _cancellationToken)).Messages);
            Assert.Equal(2, (await seeder.GetFolderStateAsync("INBOX", _cancellationToken)).Messages.Count);
        }

        harness.AssertBareExpunges();
        await harness.AssertConsistentAsync();
    }

    [Fact]
    public async Task A_permanent_delete_marks_the_target_uids_deleted_and_expunges_only_them()
    {
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture);
        await harness.Account.SeedAsync("Trash", TestMessageBuilder.CreateMany(4, firstSeed: 1), _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();

        // 另一個用戶端把另一封標記刪除：只清除指定的 UID，它必須留下
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Account, _cancellationToken))
        {
            IReadOnlyList<ServerMessage> trash = (await seeder.GetFolderStateAsync("Trash", _cancellationToken)).Messages;
            await seeder.AddFlagsAsync("Trash", [trash[3].Uid], MessageFlags.Deleted, _cancellationToken);
        }

        long operation = await harness.ExpungeAsync("Trash", "seed-1@example.com", "seed-2@example.com");

        await harness.WaitForOperationAsync(operation, OperationState.Done);

        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Account, _cancellationToken))
        {
            IReadOnlyList<ServerMessage> trash = (await seeder.GetFolderStateAsync("Trash", _cancellationToken)).Messages;
            Assert.Equal(["seed-3@example.com", "seed-4@example.com"], trash.Select(m => m.MessageId).Order());
        }

        Assert.Contains(harness.Commands(), command => command.StartsWith("UID EXPUNGE", StringComparison.OrdinalIgnoreCase));
        harness.AssertBareExpunges();
        await harness.AssertConsistentAsync();
    }

    [Fact]
    public async Task Emptying_a_folder_only_removes_the_messages_up_to_the_bound_recorded_when_it_was_created()
    {
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture);
        await harness.Account.SeedAsync("Trash", TestMessageBuilder.CreateMany(3, firstSeed: 1), _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();

        long operation = await harness.EmptyFolderAsync("Trash");

        // 建立之後才到達的郵件（UID 大於上界）不受影響
        await harness.Account.SeedAsync("Trash", TestMessageBuilder.CreateMany(2, firstSeed: 50), _cancellationToken);
        await harness.WaitForOperationAsync(operation, OperationState.Done);
        await harness.SyncNowAsync();

        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Account, _cancellationToken))
        {
            IReadOnlyList<ServerMessage> trash = (await seeder.GetFolderStateAsync("Trash", _cancellationToken)).Messages;
            Assert.Equal(["seed-50@example.com", "seed-51@example.com"], trash.Select(m => m.MessageId).Order());
        }

        harness.AssertBareExpunges();
        await harness.AssertConsistentAsync();
    }

    [Fact]
    public async Task Emptying_a_folder_without_uidplus_sends_exactly_one_bare_expunge()
    {
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture, hideCapabilities: ["UIDPLUS"]);
        await harness.Account.SeedAsync("Trash", TestMessageBuilder.CreateMany(3, firstSeed: 1), _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();

        long operation = await harness.EmptyFolderAsync("Trash");

        await harness.WaitForOperationAsync(operation, OperationState.Done);

        // 使用者確認過的清空資料夾是唯一允許一般 EXPUNGE 的情形
        harness.AssertBareExpunges(expected: 1);
        await harness.SyncNowAsync();
        await harness.AssertConsistentAsync();
    }

    [Fact]
    public async Task Without_move_and_uidplus_a_move_and_a_permanent_delete_fail_and_the_server_is_unchanged()
    {
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture, hideCapabilities: ["MOVE", "UIDPLUS"]);
        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(2, firstSeed: 1), _cancellationToken);
        await harness.Account.SeedAsync("Trash", TestMessageBuilder.CreateMany(2, firstSeed: 10), _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();

        long move = await harness.MoveAsync("INBOX", "Archive", "seed-1@example.com");
        long expunge = await harness.ExpungeAsync("Trash", "seed-10@example.com");

        OperationSnapshot moveResult = await harness.WaitForOperationAsync(move, OperationState.Failed);
        OperationSnapshot expungeResult = await harness.WaitForOperationAsync(expunge, OperationState.Failed);

        Assert.Equal(OperationReasons.NotSupported, moveResult.Error!.Value.Reason);
        Assert.Equal(OperationReasons.NotSupported, expungeResult.Error!.Value.Reason);
        Assert.DoesNotContain(harness.Commands(), command =>
            command.StartsWith("UID COPY", StringComparison.OrdinalIgnoreCase)
            || command.StartsWith("UID MOVE", StringComparison.OrdinalIgnoreCase)
            || command.StartsWith("UID EXPUNGE", StringComparison.OrdinalIgnoreCase));
        harness.AssertBareExpunges();
        await harness.AssertConsistentAsync();
    }
}
