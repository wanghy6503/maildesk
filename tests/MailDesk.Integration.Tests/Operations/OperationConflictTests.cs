using MailDesk.Core.Operations;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Integration.Tests.MailKit;
using MailDesk.Integration.Tests.Mime;
using MailDesk.Integration.Tests.Sync;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Messages;
using MailKit;

namespace MailDesk.Integration.Tests.Operations;

/// <summary>
/// 其他用戶端同時改變伺服器時的行為：命令一律以 UID 指稱郵件、世代改變時不送出任何命令、
/// 離線期間的意圖在恢復後仍然勝出，以及操作只在命令連線上送出。
/// </summary>
[Collection(nameof(ProcessWideMimeSettings))]
public sealed class OperationConflictTests(DovecotFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_operation_still_acts_on_the_right_message_after_another_client_expunged_lower_sequence_numbers()
    {
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture);
        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(5, firstSeed: 1), _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();

        // 意圖先建立，執行者停著不送；接著其他用戶端清除序號較小的郵件，序號全部往前移
        await harness.StopActorAsync();
        long operation = await harness.SetFlagAsync("INBOX", MailFlagKind.Flagged, true, "seed-5@example.com");
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Account, _cancellationToken))
        {
            IReadOnlyList<ServerMessage> inbox = (await seeder.GetFolderStateAsync("INBOX", _cancellationToken)).Messages;
            await seeder.ExpungeAsync(
                "INBOX",
                [.. inbox.Where(m => m.MessageId is "seed-1@example.com" or "seed-2@example.com").Select(m => m.Uid)],
                _cancellationToken);
        }

        harness.StartActor();
        await harness.WaitForOperationAsync(operation, OperationState.Done);

        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Account, _cancellationToken))
        {
            IReadOnlyList<ServerMessage> inbox = (await seeder.GetFolderStateAsync("INBOX", _cancellationToken)).Messages;
            Assert.Equal(["seed-5@example.com"], inbox.Where(m => m.Flags.HasFlag(MessageFlags.Flagged)).Select(m => m.MessageId));
        }

        // 指稱郵件的命令一律以 UID 開頭，序號的變動因此不影響結果
        Assert.Contains(harness.Commands(), command => command.StartsWith("UID STORE", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(
            harness.Commands(),
            command => command.StartsWith("STORE", StringComparison.OrdinalIgnoreCase)
                || command.StartsWith("COPY", StringComparison.OrdinalIgnoreCase)
                || command.StartsWith("MOVE", StringComparison.OrdinalIgnoreCase)
                || command.StartsWith("SEARCH", StringComparison.OrdinalIgnoreCase)
                || command.StartsWith("FETCH", StringComparison.OrdinalIgnoreCase));
        harness.AssertBareExpunges();
        await harness.SyncNowAsync();
        await harness.AssertConsistentAsync();
    }

    [Fact]
    public async Task A_pending_operation_fails_without_sending_anything_when_the_folder_was_recreated()
    {
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture);
        await harness.Account.SeedAsync("Archive", TestMessageBuilder.CreateMany(3, firstSeed: 1), _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();

        // 意圖以目前的世代建立；伺服器上資料夾被刪除重建，世代因此改變
        await harness.StopActorAsync();
        long operation = await harness.SetFlagAsync("Archive", MailFlagKind.Seen, true, "seed-1@example.com");
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Account, _cancellationToken))
        {
            await seeder.ForceUidValidityChangeAsync("Archive", _cancellationToken);
        }

        harness.StartActor();
        OperationSnapshot failed = await harness.WaitForOperationAsync(operation, OperationState.Failed);

        Assert.Equal(OperationReasons.FolderRecreated, failed.Error!.Value.Reason);
        Assert.DoesNotContain(harness.Commands(), command => command.StartsWith("UID STORE", StringComparison.OrdinalIgnoreCase));
        harness.AssertBareExpunges();
        await harness.SyncNowAsync();
        await harness.AssertConsistentAsync();
    }

    [Fact]
    public async Task An_offline_intent_wins_over_the_same_flag_changed_by_another_client_meanwhile()
    {
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture);
        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(3, firstSeed: 1), _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();

        // 離線時標為已讀
        await harness.StopActorAsync();
        long operation = await harness.SetFlagAsync("INBOX", MailFlagKind.Seen, true, "seed-1@example.com");

        // 離線期間另一個用戶端加上星號並把已讀去掉
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Account, _cancellationToken))
        {
            IReadOnlyList<ServerMessage> inbox = (await seeder.GetFolderStateAsync("INBOX", _cancellationToken)).Messages;
            UniqueId uid = inbox.Single(m => m.MessageId == "seed-1@example.com").Uid;
            await seeder.AddFlagsAsync("INBOX", [uid], MessageFlags.Seen | MessageFlags.Flagged, _cancellationToken);
            await seeder.RemoveFlagsAsync("INBOX", [uid], MessageFlags.Seen, _cancellationToken);
        }

        harness.StartActor();
        await harness.WaitForOperationAsync(operation, OperationState.Done);
        await harness.SyncNowAsync();

        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Account, _cancellationToken))
        {
            ServerMessage message = (await seeder.GetFolderStateAsync("INBOX", _cancellationToken)).Messages.Single(m => m.MessageId == "seed-1@example.com");
            Assert.True(message.Flags.HasFlag(MessageFlags.Seen));
            Assert.True(message.Flags.HasFlag(MessageFlags.Flagged));
        }

        // 本機的已確認狀態相同：已讀是 1、星號是 2
        Assert.Equal(
            [3],
            await harness.QueryAsync<long>(
                """
                SELECT p.flags & 3 FROM placement p JOIN message m ON m.id = p.message_id
                WHERE m.header_message_id = 'seed-1@example.com'
                """));
        harness.AssertBareExpunges();
        await harness.AssertConsistentAsync();
    }

    [Fact]
    public async Task Operations_are_sent_only_on_the_command_connection_and_never_on_the_idle_one()
    {
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture);
        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(4, firstSeed: 1), _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();

        long flag = await harness.SetFlagAsync("INBOX", MailFlagKind.Seen, true, "seed-1@example.com");
        long move = await harness.MoveAsync("INBOX", "Archive", "seed-2@example.com");
        await harness.WaitForOperationAsync(flag, OperationState.Done);
        await harness.WaitForOperationAsync(move, OperationState.Done);

        IReadOnlyList<int> idle = harness.IdleConnections();
        IReadOnlyList<int> writing = harness.ConnectionsWith(command =>
            command.StartsWith("UID STORE", StringComparison.OrdinalIgnoreCase)
            || command.StartsWith("UID MOVE", StringComparison.OrdinalIgnoreCase)
            || command.StartsWith("UID COPY", StringComparison.OrdinalIgnoreCase)
            || command.StartsWith("UID EXPUNGE", StringComparison.OrdinalIgnoreCase)
            || command.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase));

        Assert.NotEmpty(idle);
        Assert.NotEmpty(writing);
        Assert.Empty(idle.Intersect(writing));

        // IDLE 連線整個過程只進入一次 IDLE：執行操作沒有打斷它
        Assert.Single(idle);
        harness.AssertBareExpunges();
        await harness.AssertConsistentAsync();
    }
}
