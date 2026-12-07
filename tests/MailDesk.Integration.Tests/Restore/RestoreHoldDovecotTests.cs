using System.Text;
using MailDesk.Core.Operations;
using MailDesk.Core.Restore;
using MailDesk.Core.Sending;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Integration.Tests.MailKit;
using MailDesk.Integration.Tests.Mime;
using MailDesk.Integration.Tests.Operations;
using MailDesk.Integration.Tests.Sync;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Messages;
using MailKit;

namespace MailDesk.Integration.Tests.Restore;

/// <summary>
/// 還原後的暫停在真實的 IMAP 伺服器與行程內的 SMTP 伺服器上：一個含待執行的郵件操作（搬移、旗標）、待上傳的草稿與待寄
/// （待送出與排程中）的資料庫經還原的準備之後啟動同步、操作的執行、寄送與規則，兩輪同步的時間（含一次重新啟動）之後
/// 伺服器上的郵件與旗標沒有任何變化、SMTP 收到 0 封；全部捨棄並恢復之後郵件操作不執行、待寄仍需要處理、SMTP 仍是 0 封，
/// 直到逐筆恢復其中一封，SMTP 才收到恰好那一封。另外檢查同步執行者本身的閘門：暫停中只讀取，解除之後才送出操作與上傳草稿。
/// </summary>
[Collection(nameof(ProcessWideMimeSettings))]
public sealed class RestoreHoldDovecotTests(DovecotFixture fixture)
{
    private static readonly RestoreOrigin Origin = new(new DateTimeOffset(2026, 11, 30, 18, 0, 0, TimeSpan.Zero), BackupScope.UserData, "1.0.0");

    private static readonly string[] WriteCommands =
    [
        "SELECT", "STORE", "UID STORE", "EXPUNGE", "UID EXPUNGE", "COPY", "UID COPY", "MOVE", "UID MOVE", "APPEND", "CREATE", "DELETE", "RENAME",
    ];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_restored_profile_changes_nothing_on_the_server_and_sends_only_the_message_the_user_resumes()
    {
        await using RestoreHarness harness = await RestoreHarness.CreateAsync(fixture);
        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(3, firstSeed: 1), Token);
        await harness.Rules.CreateAsync(harness.AccountId, RestoreRules.ArchiveEverything, Token);

        // 原來的設定檔：同步之後留下待執行的旗標與搬移、待上傳的草稿、待送出與排程中的寄送，然後做了備份
        harness.Sync.StartActor();
        await harness.Sync.WaitForSyncedAsync();
        await harness.Sync.StopActorAsync();
        long flag = await harness.Sync.SetFlagAsync("INBOX", MailFlagKind.Seen, true, "seed-1@example.com");
        long move = await harness.Sync.MoveAsync("INBOX", "Archive", "seed-2@example.com");
        await harness.CreateDraftAsync("Unfinished draft");
        (SubmissionId queued, string queuedMessageId) = await harness.FreezeAsync("Queued before the backup");
        (SubmissionId scheduled, _) = await harness.FreezeAsync("Scheduled before the backup", harness.Clock.GetUtcNow().AddMinutes(30));
        Assert.Equal("scheduled", (await harness.SubmissionStateAsync(scheduled)).State);

        harness.Apply(Origin);
        IReadOnlyList<(string?, MessageFlags)> inbox = await harness.ServerFolderAsync("INBOX");
        int commandsBefore = harness.Commands().Count;

        // 備份之後才到達的郵件：伺服器在恢復之前收到它
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Account, Token))
        {
            await seeder.AppendAsync(
                "INBOX",
                [new TestMessageBuilder(900).WithMessageId("after-backup@example.com").WithDate(harness.Clock.GetUtcNow().AddMinutes(-5)).Build()],
                Token);
        }

        IReadOnlyList<(string?, MessageFlags)> inboxWithLate = await harness.ServerFolderAsync("INBOX");

        // 還原的設定檔：暫停中啟動，經過兩輪同步的時間，再重新啟動一次
        await harness.StartRestoredAsync();
        await harness.PassTwoSyncRoundsAsync();
        Assert.Equal(AccountSyncState.RestoreHeld, harness.SupervisedStatus?.State);
        await harness.StopRestoredAsync();
        await harness.StartRestoredAsync();
        Assert.True(harness.Hold!.IsHeld);
        await harness.PassTwoSyncRoundsAsync();

        Assert.Equal(commandsBefore, harness.Commands().Count);
        Assert.Equal(inboxWithLate, await harness.ServerFolderAsync("INBOX"));
        Assert.Empty(await harness.ServerFolderAsync("Archive"));
        Assert.Empty(await harness.ServerFolderAsync("Drafts"));
        Assert.Empty(harness.Smtp.Messages);
        Assert.Equal(("attention", "restored"), await harness.SubmissionStateAsync(queued));
        Assert.Equal(("attention", "restored"), await harness.SubmissionStateAsync(scheduled));
        Assert.Equal(AccountSyncState.RestoreHeld, harness.SupervisedStatus?.State);
        Assert.Contains(inbox, message => message.Item1 == "seed-2@example.com");

        // 全部捨棄並恢復：同步開始（兩輪），郵件操作不執行，待寄仍需要處理，備份之後才到達的郵件不被規則處理
        Assert.True(await harness.Review!.ResumeAsync(RestoreOperationsChoice.Discard, Token));
        await harness.WaitUntilAsync(
            () => Task.FromResult(harness.SupervisedStatus is { State: AccountSyncState.Synced, LastFullRoundCompletedAt: not null }),
            "the first sync after the release");
        DateTimeOffset firstRound = harness.SupervisedStatus!.LastFullRoundCompletedAt!.Value;
        await harness.WaitUntilAsync(
            () => Task.FromResult(harness.SupervisedStatus is { State: AccountSyncState.Synced } status && status.LastFullRoundCompletedAt > firstRound),
            "a second sync after the release",
            advance: TimeSpan.FromSeconds(30));
        await harness.WaitUntilAsync(async () => (await harness.ServerFolderAsync("Drafts")).Count == 1, "the draft upload after the release", advance: TimeSpan.FromSeconds(5));
        Assert.NotNull(await harness.Sync.MessageIdOfAsync("after-backup@example.com"));
        Assert.Equal(0, await harness.Engine!.ProcessPendingAsync(Token));

        Assert.Equal(OperationState.Cancelled, (await harness.Sync.SnapshotAsync(flag)).State);
        Assert.Equal(OperationState.Cancelled, (await harness.Sync.SnapshotAsync(move)).State);
        Assert.Equal(inboxWithLate, await harness.ServerFolderAsync("INBOX"));
        Assert.Empty(await harness.ServerFolderAsync("Archive"));
        Assert.Empty(await harness.Sync.QueryAsync<long>("SELECT message_id FROM rule_evaluation"));
        Assert.DoesNotContain(
            harness.Commands().Skip(commandsBefore),
            command => command.StartsWith("UID STORE", StringComparison.OrdinalIgnoreCase)
                || command.StartsWith("UID MOVE", StringComparison.OrdinalIgnoreCase)
                || command.StartsWith("UID COPY", StringComparison.OrdinalIgnoreCase)
                || command.Contains("EXPUNGE", StringComparison.OrdinalIgnoreCase));
        await Task.Delay(500, Token);
        Assert.Empty(harness.Smtp.Messages);
        Assert.Equal(("attention", "restored"), await harness.SubmissionStateAsync(queued));
        Assert.Equal(("attention", "restored"), await harness.SubmissionStateAsync(scheduled));

        // 逐筆恢復其中一封：SMTP 恰好收到那一封
        Assert.Equal(SubmissionCommandStatus.Completed, (await harness.Service.SendNowAsync(queued, Token)).Status);
        await harness.WaitUntilAsync(() => Task.FromResult(harness.Smtp.Messages.Count >= 1), "the resumed message to be sent");
        await harness.WaitUntilAsync(async () => (await harness.SubmissionStateAsync(queued)).State == "accepted", "the resumed message to be accepted");
        await Task.Delay(500, Token);

        Assert.Single(harness.Smtp.Messages);
        Assert.Contains(queuedMessageId, Encoding.ASCII.GetString(harness.Smtp.Messages[0].Data.Span), StringComparison.Ordinal);
        Assert.Equal(("attention", "restored"), await harness.SubmissionStateAsync(scheduled));
    }

    [Fact]
    public async Task An_actor_started_while_held_only_reads_and_runs_the_operations_and_the_draft_upload_after_the_release()
    {
        await using RestoreHarness harness = await RestoreHarness.CreateAsync(fixture);
        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(2, firstSeed: 1), Token);
        harness.Sync.StartActor();
        await harness.Sync.WaitForSyncedAsync();
        await harness.Sync.StopActorAsync();
        long flag = await harness.Sync.SetFlagAsync("INBOX", MailFlagKind.Seen, true, "seed-1@example.com");
        long move = await harness.Sync.MoveAsync("INBOX", "Archive", "seed-2@example.com");
        await harness.CreateDraftAsync("Draft waiting for the release");
        harness.Apply(Origin);
        await using RestoreHoldScope hold = RestoreHoldScope.Load(harness);
        int commandsBefore = harness.Commands().Count;

        (_, Task run, CancellationTokenSource stop) = harness.StartActorDirectly(hold.Hold);
        try
        {
            await harness.WaitUntilAsync(
                () => Task.FromResult(harness.ActorStatus is { State: AccountSyncState.Synced, LastFullRoundCompletedAt: not null }),
                "the held actor to sync");
            await harness.PassTwoSyncRoundsAsync();

            IReadOnlyList<string> whileHeld = [.. harness.Commands().Skip(commandsBefore)];
            Assert.NotEmpty(whileHeld);
            Assert.DoesNotContain(whileHeld, command => WriteCommands.Any(name => command.Equals(name, StringComparison.OrdinalIgnoreCase) || command.StartsWith(name + " ", StringComparison.OrdinalIgnoreCase)));
            Assert.Equal(OperationState.Pending, (await harness.Sync.SnapshotAsync(flag)).State);
            Assert.Equal(OperationState.Pending, (await harness.Sync.SnapshotAsync(move)).State);
            Assert.Empty(await harness.ServerFolderAsync("Drafts"));
            Assert.All(await harness.ServerFolderAsync("INBOX"), message => Assert.False(message.Flags.HasFlag(MessageFlags.Seen)));

            await hold.Hold.ReleaseAsync(Token);

            await harness.WaitUntilAsync(async () => (await harness.Sync.SnapshotAsync(flag)).State == OperationState.Done, "the flag to be sent", advance: TimeSpan.FromSeconds(5));
            await harness.WaitUntilAsync(async () => (await harness.Sync.SnapshotAsync(move)).State == OperationState.Done, "the move to be bound", advance: TimeSpan.FromSeconds(5));
            await harness.WaitUntilAsync(async () => (await harness.ServerFolderAsync("Drafts")).Count == 1, "the draft upload", advance: TimeSpan.FromSeconds(5));
            Assert.Contains(await harness.ServerFolderAsync("INBOX"), message => message.MessageId == "seed-1@example.com" && message.Flags.HasFlag(MessageFlags.Seen));
            Assert.Equal(["seed-2@example.com"], (await harness.ServerFolderAsync("Archive")).Select(message => message.MessageId));
        }
        finally
        {
            await stop.CancelAsync();
            harness.Clock.Advance(TimeSpan.FromSeconds(3));
            await run.WaitAsync(SyncHarness.Timeout, Token);
            stop.Dispose();
        }
    }

    /// <summary>直接讀出的暫停，測試結束時釋放。</summary>
    private sealed class RestoreHoldScope(Infrastructure.Restore.StoredRestoreHold hold) : IAsyncDisposable
    {
        public Infrastructure.Restore.StoredRestoreHold Hold => hold;

        public static RestoreHoldScope Load(RestoreHarness harness) =>
            new(Infrastructure.Restore.StoredRestoreHold.Load(harness.Connections, harness.Sync.Writer, harness.Clock, Microsoft.Extensions.Logging.Abstractions.NullLogger<Infrastructure.Restore.StoredRestoreHold>.Instance));

        public ValueTask DisposeAsync()
        {
            hold.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
