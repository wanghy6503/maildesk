using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Integration.Tests.MailKit;
using MailDesk.Integration.Tests.Mime;
using MailDesk.Integration.Tests.Sync;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Messages;
using MailDesk.ProtocolTesting.Proxy;
using MailKit;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Integration.Tests.Operations;

/// <summary>
/// 使用者在活動明細中看到的內容，對真實的 IMAP 伺服器：連線中斷時操作排進佇列並說明為什麼還沒送出，
/// 恢復後自動送出而這些列消失；失敗的操作依伺服器的能力決定能不能重試，重試之後完成，放棄之後投影回到已確認狀態。
/// </summary>
[Collection(nameof(ProcessWideMimeSettings))]
public sealed partial class OperationActivityDovecotTests(DovecotFixture fixture)
{
    /// <summary>重試之間推進的時間：帳號的退避最長 5 分鐘。</summary>
    private static readonly TimeSpan RetryStep = TimeSpan.FromMinutes(6);

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_operation_made_while_the_connection_is_cut_waits_in_the_activity_list_and_leaves_it_once_it_is_sent()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture, time: clock);
        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(2, firstSeed: 1), _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();
        using OperationActivity activity = ActivityOf(harness);

        // 只要還在切斷，每一次送出旗標的命令都在送到伺服器之前被切斷
        var cutting = new StrongBox<bool>(true);
        ProxyRule cut = harness.Proxy.AddRule(new ProxyRule(
            command => Volatile.Read(ref cutting.Value) && command.StartsWith("UID STORE", StringComparison.OrdinalIgnoreCase),
            ProxyAction.CutBeforeCommand)
        {
            Repeat = true,
        });
        long operation = await harness.SetFlagAsync("INBOX", MailFlagKind.Flagged, true, "seed-2@example.com");
        await cut.Fired.WaitAsync(SyncHarness.Timeout, _cancellationToken);
        await harness.WaitForAsync(status => status.State == AccountSyncState.Offline, "the account to go offline");

        // 送出途中被切斷的一列：等待中，帶著最後一次沒有送出的原因；嘗試次數沒有被連線問題耗掉
        Assert.Equal(1, await activity.CountUnfinishedAsync(harness.AccountId, _cancellationToken));
        ActivityBatch waiting = Assert.Single(await activity.GetBatchesAsync(_cancellationToken));
        Assert.Equal(ActivityBatchState.Pending, waiting.State);
        Assert.Equal(nameof(MailErrorCategory.Network), waiting.LastError!.Category);
        Assert.Equal(0, await AttemptsAsync(harness, operation));

        // 離線時建立的變更同樣排進佇列
        long offline = await harness.SetFlagAsync("INBOX", MailFlagKind.Flagged, true, "seed-1@example.com");
        Assert.Equal(2, await activity.CountUnfinishedAsync(harness.AccountId, _cancellationToken));
        Assert.Equal(2, (await activity.GetBatchesAsync(_cancellationToken)).Count(batch => batch.State == ActivityBatchState.Pending));
        Assert.Equal(0, await AttemptsAsync(harness, offline));

        Volatile.Write(ref cutting.Value, false);
        await harness.WaitForOperationAsync(operation, RetryStep, OperationState.Done);
        await harness.WaitForOperationAsync(offline, RetryStep, OperationState.Done);

        Assert.Empty(await activity.GetBatchesAsync(_cancellationToken));
        Assert.Equal(0, await activity.CountUnfinishedAsync(harness.AccountId, _cancellationToken));
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Account, _cancellationToken))
        {
            IReadOnlyList<ServerMessage> inbox = (await seeder.GetFolderStateAsync("INBOX", _cancellationToken)).Messages;
            Assert.Equal(
                ["seed-1@example.com", "seed-2@example.com"],
                inbox.Where(message => message.Flags.HasFlag(MessageFlags.Flagged)).Select(message => message.MessageId).Order());
        }

        harness.AssertBareExpunges();
        await harness.AssertConsistentAsync();
    }

    [Fact]
    public async Task A_failure_the_server_cannot_do_offers_no_retry_and_abandoning_it_puts_the_projection_back()
    {
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture, hideCapabilities: ["MOVE", "UIDPLUS"]);
        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(2, firstSeed: 1), _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();
        using OperationActivity activity = ActivityOf(harness);

        FolderId inbox = await harness.FolderAsync("INBOX");
        long operation = await harness.MoveAsync("INBOX", "Archive", "seed-1@example.com");
        OperationSnapshot result = await harness.WaitForOperationAsync(operation, OperationState.Failed);
        Assert.Equal(OperationReasons.NotSupported, result.Error!.Value.Reason);

        ActivityBatch failed = Assert.Single(await activity.GetBatchesAsync(_cancellationToken));
        Assert.Equal(ActivityBatchState.Failed, failed.State);
        Assert.Equal(OperationReasons.NotSupported, failed.LastError!.Reason);
        Assert.False(failed.CanRetry);
        Assert.Equal(ThreadOf(harness, failed), await ThreadOfAsync(harness, "seed-1@example.com"));

        await activity.AbandonAsync(failed.Batch, _cancellationToken);

        Assert.Empty(await activity.GetBatchesAsync(_cancellationToken));
        Assert.Equal(OperationState.Cancelled, (await harness.SnapshotAsync(operation)).State);
        Assert.Contains(inbox.Value, await CollectionsAsync(harness, "seed-1@example.com"));
        harness.AssertBareExpunges();
        await harness.AssertConsistentAsync();
    }

    [Fact]
    public async Task A_move_whose_destination_was_deleted_on_the_server_fails_and_offers_no_retry_once_the_folders_are_listed()
    {
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture);
        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(2, firstSeed: 1), _cancellationToken);
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Account, _cancellationToken))
        {
            await seeder.CreateFolderAsync("Projects", _cancellationToken);
        }

        harness.StartActor();
        await harness.WaitForSyncedAsync();
        using OperationActivity activity = ActivityOf(harness);
        FolderId inbox = await harness.FolderAsync("INBOX");

        // 本機還認得目的資料夾，伺服器上已經刪除了它（伺服器自動建立的特殊用途資料夾刪不掉，所以用一般資料夾）
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Account, _cancellationToken))
        {
            await seeder.DeleteFolderAsync("Projects", _cancellationToken);
        }

        long operation = await harness.MoveAsync("INBOX", "Projects", "seed-1@example.com");
        OperationSnapshot result = await harness.WaitForOperationAsync(operation, OperationState.Failed);
        Assert.Equal(nameof(MailErrorReason.FolderMissing), result.Error!.Value.Reason);

        // 失敗排定了列出資料夾；列出之後本機也不再有目的資料夾，重試不會有不同的結果
        await harness.SyncNowAsync();
        ActivityBatch failed = Assert.Single(await activity.GetBatchesAsync(_cancellationToken));
        Assert.Equal(ActivityBatchState.Failed, failed.State);
        Assert.Equal(nameof(MailErrorReason.FolderMissing), failed.LastError!.Reason);
        Assert.False(failed.CanRetry);
        Assert.Equal(ThreadOf(harness, failed), await ThreadOfAsync(harness, "seed-1@example.com"));
        Assert.Equal([failed.Batch], (await activity.GetFailedBatchesAsync(failed.Threads[0], _cancellationToken)).Select(batch => batch.Batch));

        // 不能重試的批次維持失敗；放棄之後回到已確認狀態，郵件仍在收件匣
        await activity.RetryAsync(failed.Batch, _cancellationToken);
        Assert.Equal(OperationState.Failed, (await harness.SnapshotAsync(operation)).State);
        await activity.AbandonAsync(failed.Batch, _cancellationToken);

        Assert.Empty(await activity.GetBatchesAsync(_cancellationToken));
        Assert.Empty(await activity.GetFailedBatchesAsync(failed.Threads[0], _cancellationToken));
        Assert.Contains(inbox.Value, await CollectionsAsync(harness, "seed-1@example.com"));
        harness.AssertBareExpunges();
        await harness.AssertConsistentAsync();
    }

    [Fact]
    public async Task A_failure_that_can_be_retried_is_sent_after_the_retry_and_the_row_disappears()
    {
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture, withRewriter: true);
        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(2, firstSeed: 1), _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();
        using OperationActivity activity = ActivityOf(harness);

        // 以讀寫開啟被伺服器降級成唯讀，操作在送出任何寫入之前就失敗
        harness.Rewriter!.Rewrite(line => SelectInbox().Replace(line, "$1EXAMINE $2"));
        long operation = await harness.SetFlagAsync("INBOX", MailFlagKind.Seen, true, "seed-1@example.com");
        await harness.WaitForOperationAsync(operation, OperationState.Failed);

        ActivityBatch failed = Assert.Single(await activity.GetBatchesAsync(_cancellationToken));
        Assert.Equal(ActivityBatchState.Failed, failed.State);
        Assert.Equal(OperationReasons.FolderReadOnly, failed.LastError!.Reason);
        Assert.True(failed.CanRetry);

        harness.Rewriter.Rewrite(null);
        await activity.RetryAsync(failed.Batch, _cancellationToken);
        await harness.WaitForOperationAsync(operation, OperationState.Done);

        Assert.Empty(await activity.GetBatchesAsync(_cancellationToken));
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Account, _cancellationToken))
        {
            IReadOnlyList<ServerMessage> inbox = (await seeder.GetFolderStateAsync("INBOX", _cancellationToken)).Messages;
            Assert.Equal(["seed-1@example.com"], inbox.Where(message => message.Flags.HasFlag(MessageFlags.Seen)).Select(message => message.MessageId));
        }

        harness.AssertBareExpunges();
        await harness.AssertConsistentAsync();
    }

    private static async Task<long> AttemptsAsync(SyncHarness harness, long operation) =>
        (await harness.QueryAsync<long>("SELECT attempts FROM operation WHERE id = @Id", new { Id = operation })).Single();

    private static OperationActivity ActivityOf(SyncHarness harness) => new(
        harness.Writer,
        new StorageOperationReader(harness.Reader),
        harness.Operations,
        harness.Writer,
        NullLogger<OperationActivity>.Instance);

    private static ThreadId ThreadOf(SyncHarness harness, ActivityBatch batch)
    {
        Assert.Equal(harness.AccountId, batch.Account);
        return Assert.Single(batch.Threads);
    }

    private static async Task<ThreadId> ThreadOfAsync(SyncHarness harness, string headerMessageId) =>
        new((await harness.QueryAsync<long>(
            "SELECT thread_id FROM message WHERE account_id = @Account AND header_message_id = @Header",
            new { Account = harness.AccountId.Value, Header = headerMessageId })).Single());

    /// <summary>一封郵件所屬討論串投影後所在的集合。</summary>
    private static async Task<IReadOnlyList<long>> CollectionsAsync(SyncHarness harness, string headerMessageId) =>
        await harness.QueryAsync<long>(
            """
            SELECT tf.folder_id FROM thread_folder tf
            JOIN message m ON m.thread_id = tf.thread_id
            WHERE m.account_id = @Account AND m.header_message_id = @Header
            """,
            new { Account = harness.AccountId.Value, Header = headerMessageId });

    [GeneratedRegex(@"^(\S+ )SELECT (INBOX(?:\s.*)?)$")]
    private static partial Regex SelectInbox();
}
