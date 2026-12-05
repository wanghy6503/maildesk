using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Folders;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Integration.Tests.MailKit;
using MailDesk.Integration.Tests.Mime;
using MailDesk.Integration.Tests.Operations;
using MailDesk.Integration.Tests.Sync;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Messages;
using MailDesk.ProtocolTesting.Proxy;
using MailKit;

namespace MailDesk.Integration.Tests.Folders;

/// <summary>
/// 資料夾與標籤管理對真實的 IMAP 伺服器：建立、更名與刪除經由同步執行者在命令連線上立即執行，
/// 指定用途只改本機而且不被之後的列出資料夾覆蓋，清空與全部標為已讀經由操作日誌送出。
/// 每個測試都斷言伺服器與資料庫兩邊。
/// </summary>
[Collection(nameof(ProcessWideMimeSettings))]
public sealed class FolderManagementDovecotTests(DovecotFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Folders_are_created_at_the_top_level_and_under_another_folder_on_the_server_and_in_the_database()
    {
        await using SyncHarness harness = await StartAsync();
        FolderManagement folders = harness.Folders();

        FolderCommandResult top = await folders.CreateAsync(harness.AccountId, null, "Projects", _cancellationToken);
        FolderCommandResult nested = await folders.CreateAsync(harness.AccountId, top.Collection, "2024", _cancellationToken);

        Assert.True(top.Succeeded);
        Assert.True(nested.Succeeded);
        Assert.Equal("Projects", await harness.PathOfAsync(top.Collection!.Value));
        Assert.Equal("Projects/2024", await harness.PathOfAsync(nested.Collection!.Value));
        Assert.Contains("Projects", await harness.ServerFoldersAsync(fixture));
        Assert.Contains("Projects/2024", await harness.ServerFoldersAsync(fixture));
        Assert.Contains(harness.Commands(), command => command == "CREATE Projects");

        // 下一次列出資料夾認得同一個路徑，識別碼不變
        await harness.RelistAsync();
        Assert.Equal(top.Collection, await harness.FolderAsync("Projects"));
        Assert.Equal(nested.Collection, await harness.FolderAsync("Projects/2024"));
        await harness.AssertConsistentAsync();
    }

    /// <summary>伺服器上已經有這個資料夾（本機還沒列出）：視同成功，使用者得到那個資料夾。</summary>
    [Fact]
    public async Task A_folder_that_already_exists_on_the_server_counts_as_created()
    {
        await using SyncHarness harness = await StartAsync();
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Account, _cancellationToken))
        {
            await seeder.CreateFolderAsync("Shared", _cancellationToken);
        }

        FolderCommandResult result = await harness.Folders().CreateAsync(harness.AccountId, null, "Shared", _cancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal("Shared", await harness.PathOfAsync(result.Collection!.Value));
        await harness.AssertConsistentAsync();
    }

    /// <summary>
    /// 更名更新它與下層的路徑、識別碼不變；更名之前排入、還沒送出的搬移以它為目的地，更名之後仍然完成。
    /// </summary>
    [Fact]
    public async Task Renaming_keeps_identifiers_renames_children_and_a_waiting_move_still_reaches_the_folder()
    {
        await using SyncHarness harness = await StartAsync(seed: 3, extraFolders: ["Work/2024"]);
        FolderId work = await harness.FolderAsync("Work");
        FolderId year = await harness.FolderAsync("Work/2024");

        // 以不喚醒執行者的來源寫入意圖：搬移在更名時仍然等待送出
        long move = await WaitingMoveAsync(harness, "INBOX", work, "seed-1@example.com");

        FolderCommandResult renamed = await harness.Folders().RenameAsync(work, "Projects", _cancellationToken);

        Assert.True(renamed.Succeeded);
        Assert.Equal("Projects", await harness.PathOfAsync(work));
        Assert.Equal("Projects/2024", await harness.PathOfAsync(year));
        Assert.Equal(OperationState.Pending, (await harness.SnapshotAsync(move)).State);
        IReadOnlyList<string> server = await harness.ServerFoldersAsync(fixture);
        Assert.Contains("Projects/2024", server);
        Assert.DoesNotContain("Work", server);

        // 之後的任何本機操作喚醒執行者，等待中的搬移照建立的順序先送出
        long flag = await harness.SetFlagAsync("INBOX", MailFlagKind.Flagged, true, "seed-2@example.com");
        await harness.WaitForOperationAsync(flag, OperationState.Done);
        await harness.WaitForOperationAsync(move, OperationState.Done);

        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Account, _cancellationToken))
        {
            Assert.Equal(["seed-1@example.com"], (await seeder.GetFolderStateAsync("Projects", _cancellationToken)).MessageIds());
        }

        Assert.Equal(work, await harness.FolderAsync("Projects"));
        harness.AssertBareExpunges();
        await harness.AssertConsistentAsync();
    }

    [Fact]
    public async Task Deleting_removes_the_folder_on_the_server_and_in_the_database()
    {
        await using SyncHarness harness = await StartAsync(extraFolders: ["Old"]);
        await harness.Account.SeedAsync("Old", TestMessageBuilder.CreateMany(2, firstSeed: 40), _cancellationToken);
        await harness.SyncNowAsync();
        FolderId old = await harness.FolderAsync("Old");

        FolderCommandResult result = await harness.Folders().DeleteAsync(old, _cancellationToken);

        Assert.True(result.Succeeded);
        Assert.Null(await harness.PathOfAsync(old));
        Assert.DoesNotContain("Old", await harness.ServerFoldersAsync(fixture));
        Assert.Empty(await harness.QueryAsync<long>("SELECT message_id FROM placement WHERE folder_id = @Id", new { Id = old.Value }));
        await harness.AssertConsistentAsync();
    }

    /// <summary>有角色、有下層、或是未結束操作的目的地的資料夾，服務在送出之前拒絕，伺服器上什麼都沒有發生。</summary>
    [Fact]
    public async Task Folders_with_a_role_children_or_an_open_operation_are_not_deleted()
    {
        await using SyncHarness harness = await StartAsync(seed: 1, extraFolders: ["Parent/Child", "Target"]);
        FolderManagement folders = harness.Folders();
        FolderId target = await harness.FolderAsync("Target");
        await WaitingMoveAsync(harness, "INBOX", target, "seed-1@example.com");

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await folders.DeleteAsync(await harness.FolderAsync("Trash"), _cancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await folders.DeleteAsync(await harness.FolderAsync("Parent"), _cancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await folders.DeleteAsync(target, _cancellationToken));

        Assert.DoesNotContain(harness.Commands(), command => command.StartsWith("DELETE", StringComparison.OrdinalIgnoreCase));
        IReadOnlyList<string> server = await harness.ServerFoldersAsync(fixture);
        Assert.Contains("Trash", server);
        Assert.Contains("Parent", server);
        Assert.Contains("Target", server);
    }

    /// <summary>
    /// 使用者指定的角色在重新列出資料夾之後不被伺服器的特殊用途屬性覆蓋；取消指定之後，偵測也不把角色還給那個資料夾。
    /// </summary>
    [Fact]
    public async Task A_role_the_user_assigned_survives_relisting_and_unassigning_keeps_detection_from_giving_it_back()
    {
        await using SyncHarness harness = await StartAsync(extraFolders: ["Copies"]);
        FolderManagement folders = harness.Folders();
        FolderId copies = await harness.FolderAsync("Copies");
        FolderId sent = await harness.FolderAsync("Sent");
        FolderId drafts = await harness.FolderAsync("Drafts");
        Assert.Equal("sent", (await harness.RoleOfAsync(sent)).Role);

        await folders.AssignRoleAsync(copies, FolderRole.Sent, _cancellationToken);
        await folders.AssignRoleAsync(drafts, FolderRole.General, _cancellationToken);
        await harness.RelistAsync();

        // Dovecot 仍然以 \Sent 與 \Drafts 回報那兩個資料夾，使用者的決定不變
        Assert.Equal(("sent", "user"), await harness.RoleOfAsync(copies));
        Assert.Equal("general", (await harness.RoleOfAsync(sent)).Role);
        Assert.Equal(("general", "user"), await harness.RoleOfAsync(drafts));
        await harness.AssertConsistentAsync();
    }

    [Fact]
    public async Task Emptying_trash_removes_only_the_mail_up_to_the_bound_without_a_bare_expunge()
    {
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture);
        await harness.Account.SeedAsync("Trash", TestMessageBuilder.CreateMany(3, firstSeed: 1), _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();
        FolderId trash = await harness.FolderAsync("Trash");

        OperationOutcome outcome = await harness.Folders().EmptyAsync(trash, _cancellationToken);

        // 寫入之後才到達的郵件（UID 大於上界）不受影響
        await harness.Account.SeedAsync("Trash", TestMessageBuilder.CreateMany(2, firstSeed: 50), _cancellationToken);
        long operation = (await harness.QueryAsync<long>("SELECT id FROM operation WHERE batch_id = @Batch", new { outcome.Batch })).Single();
        await harness.WaitForOperationAsync(operation, OperationState.Done);
        await harness.SyncNowAsync();

        Assert.False(outcome.CanUndo);
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Account, _cancellationToken))
        {
            IReadOnlyList<ServerMessage> remaining = (await seeder.GetFolderStateAsync("Trash", _cancellationToken)).Messages;
            Assert.Equal(["seed-50@example.com", "seed-51@example.com"], remaining.Select(m => m.MessageId).Order());
        }

        Assert.Contains(harness.Commands(), command => command.StartsWith("UID EXPUNGE", StringComparison.OrdinalIgnoreCase));
        harness.AssertBareExpunges();
        await harness.AssertConsistentAsync();
    }

    [Fact]
    public async Task Marking_a_folder_read_reaches_the_server_and_undoing_it_marks_the_mail_unread_again()
    {
        await using SyncHarness harness = await StartAsync(seed: 3);
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Account, _cancellationToken))
        {
            IReadOnlyList<ServerMessage> inbox = (await seeder.GetFolderStateAsync("INBOX", _cancellationToken)).Messages;
            await seeder.AddFlagsAsync("INBOX", [inbox[0].Uid], MessageFlags.Seen, _cancellationToken);
        }

        await harness.SyncNowAsync();
        FolderId inboxId = await harness.FolderAsync("INBOX");
        UndoHistory undo = harness.Undo();

        OperationOutcome outcome = await harness.Folders().MarkAllReadAsync(FolderTarget.ForCollection(harness.AccountId, inboxId), _cancellationToken);
        UndoEntry? entry = undo.Push(MailActionKind.MarkRead, outcome);
        await WaitForBatchAsync(harness, outcome.Batch!.Value);

        Assert.True(outcome.CanUndo);
        Assert.NotNull(entry);
        Assert.Equal(2, outcome.Changed.Count);
        bool[] marked = await SeenAsync(harness);
        Assert.Equal([true, true, true], marked);

        UndoOutcome? undone = await undo.UndoLatestAsync(_cancellationToken);
        Assert.Equal(outcome.Batch, undone?.Entry.Batch);
        await WaitForBatchAsync(harness, (await harness.QueryAsync<long>("SELECT max(id) FROM operation_batch WHERE source = 'undo'")).Single());

        // 復原只把原本未讀的兩封設回未讀，原本就已讀的那封不變
        bool[] restored = await SeenAsync(harness);
        Assert.Equal([true, false, false], restored);
        harness.AssertBareExpunges();
        await harness.AssertConsistentAsync();
    }

    /// <summary>帳號離線時，資料夾命令不可用：服務不送出，直接交給執行者的命令也不送出。</summary>
    [Fact]
    public async Task No_folder_command_is_sent_while_the_account_is_not_syncing_or_synced()
    {
        await using SyncHarness harness = await StartAsync();
        harness.Network.IsAvailable = false;
        harness.Proxy.AddRule(new ProxyRule(command => command.StartsWith("LOGIN", StringComparison.OrdinalIgnoreCase) || command.StartsWith("AUTHENTICATE", StringComparison.OrdinalIgnoreCase), ProxyAction.CutBeforeCommand) { Repeat = true });
        harness.Actor!.Retry();
        await harness.WaitForAsync(status => status.State == AccountSyncState.Offline, "offline without a network");

        FolderCommandResult result = await harness.Folders().CreateAsync(harness.AccountId, null, "Projects", _cancellationToken);
        MailErrorException unsent = await Assert.ThrowsAsync<MailErrorException>(() =>
            harness.Actor.RunFolderCommandAsync((session, ct) => session.CreateFolderAsync(null, "Direct", ct), _cancellationToken));

        Assert.Equal(FolderCommandFailure.NotConnected, result.Failure);
        Assert.Equal(MailErrorReason.Unreachable, unsent.Error.Reason);
        Assert.DoesNotContain(harness.Commands(), command => command.StartsWith("CREATE", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(await harness.QueryAsync<long>("SELECT id FROM folder WHERE path IN ('Projects', 'Direct')"));
    }

    /// <summary>命令送出之後連線中斷：結果不明，不自動重做；重新連線之後的列出資料夾決定實際的狀態。</summary>
    [Fact]
    public async Task A_connection_lost_after_create_is_sent_leaves_the_result_to_the_next_folder_listing()
    {
        await using SyncHarness harness = await StartAsync();
        ProxyRule cut = harness.Proxy.AddRule(new ProxyRule("CREATE", ProxyAction.CutBeforeReply));

        FolderCommandResult result = await harness.Folders().CreateAsync(harness.AccountId, null, "Projects", _cancellationToken);

        Assert.Equal(FolderCommandFailure.Unknown, result.Failure);
        await cut.Fired;
        await harness.WaitUntilAsync(
            async () => (await harness.QueryAsync<long>("SELECT id FROM folder WHERE account_id = @Account AND path = 'Projects'", new { Account = harness.AccountId.Value })).Count == 1,
            "the folder the server did create to be listed");
        Assert.Single(harness.Commands(), command => command.StartsWith("CREATE", StringComparison.OrdinalIgnoreCase));
        await harness.SyncNowAsync();
        await harness.AssertConsistentAsync();
    }

    private async Task<SyncHarness> StartAsync(int seed = 0, string[]? extraFolders = null)
    {
        SyncHarness harness = await SyncHarness.CreateAsync(fixture);
        if (extraFolders is { Length: > 0 })
        {
            await using ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Account, _cancellationToken);
            foreach (string folder in extraFolders)
            {
                await seeder.CreateFolderAsync(folder, _cancellationToken);
            }
        }

        if (seed > 0)
        {
            await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(seed, firstSeed: 1), _cancellationToken);
        }

        harness.StartActor();
        await harness.WaitForSyncedAsync();
        return harness;
    }

    /// <summary>
    /// 寫入一個搬移的意圖，來源不是本機操作所以不喚醒執行者：它一直等待送出，直到之後有本機操作喚醒執行者。
    /// </summary>
    private static async Task<long> WaitingMoveAsync(SyncHarness harness, string folderPath, FolderId destination, string messageId)
    {
        FolderId folder = await harness.FolderAsync(folderPath);
        (long Message, long Epoch, long Uid) copy = (await harness.QueryAsync<(long, long, long)>(
            """
            SELECT m.id, p.uid_validity, p.uid FROM message m JOIN placement p ON p.message_id = m.id
            WHERE m.account_id = @Account AND p.folder_id = @Folder AND m.header_message_id = @Header
            """,
            new { Account = harness.AccountId.Value, Folder = folder.Value, Header = messageId })).Single();
        return await harness.Writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.Sync,
            transaction =>
            {
                long batch = harness.Operations.CreateBatch(transaction, "MoveToFolder", 1, OperationSource.User);
                return harness.Operations.Append(
                    transaction,
                    batch,
                    new PlannedOperation(
                        harness.AccountId,
                        folder,
                        new MoveIntent(destination),
                        [new OperationTarget(new MessageId(copy.Message), new ConfirmedCopy(folder, (uint)copy.Epoch, (uint)copy.Uid))]));
            },
            TestContext.Current.CancellationToken);
    }

    private static async Task WaitForBatchAsync(SyncHarness harness, long batch)
    {
        foreach (long operation in await harness.QueryAsync<long>("SELECT id FROM operation WHERE batch_id = @Batch", new { Batch = batch }))
        {
            await harness.WaitForOperationAsync(operation, OperationState.Done);
        }
    }

    private async Task<bool[]> SeenAsync(SyncHarness harness)
    {
        await using ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Account, _cancellationToken);
        return [.. (await seeder.GetFolderStateAsync("INBOX", _cancellationToken)).Messages.Select(m => m.Flags.HasFlag(MessageFlags.Seen))];
    }
}
