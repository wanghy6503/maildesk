using MailDesk.Core.Operations;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Integration.Tests.MailKit;
using MailDesk.Integration.Tests.Mime;
using MailDesk.Integration.Tests.Sync;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Messages;
using MailDesk.ProtocolTesting.Proxy;

namespace MailDesk.Integration.Tests.Operations;

/// <summary>
/// 搬移的結果不明時的核對：以故障注入代理在命令送出後切斷或吞掉回覆，重新連線後先核對伺服器的實際狀態，
/// 不盲目重做複製；重新啟動時也一樣。
/// </summary>
[Collection(nameof(ProcessWideMimeSettings))]
public sealed class OperationVerificationTests(DovecotFixture fixture)
{
    /// <summary>重試之間推進的時間：帳號的退避最長 5 分鐘。</summary>
    private static readonly TimeSpan RetryStep = TimeSpan.FromMinutes(6);

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_move_whose_reply_is_lost_is_verified_and_never_copied_a_second_time()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture, time: clock);
        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(3, firstSeed: 1), _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();

        // 伺服器做完搬移，回覆卻在路上消失
        ProxyRule lost = harness.Proxy.AddRule(new ProxyRule("UID MOVE", ProxyAction.CutBeforeReply));
        long operation = await harness.MoveAsync("INBOX", "Archive", "seed-1@example.com", "seed-2@example.com");
        await lost.Fired.WaitAsync(SyncHarness.Timeout, _cancellationToken);

        await harness.WaitForOperationAsync(operation, RetryStep, OperationState.Done);

        Assert.Equal(1, harness.Commands().Count(command => command.StartsWith("UID MOVE", StringComparison.OrdinalIgnoreCase)));
        await AssertExactlyOneCopyAsync(harness, "Archive", "seed-1@example.com", "seed-2@example.com");
        harness.AssertBareExpunges();
        await harness.AssertConsistentAsync();
    }

    [Fact]
    public async Task A_move_without_the_move_extension_interrupted_after_the_copy_only_marks_and_expunges_the_source()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture, time: clock, hideCapabilities: ["MOVE"]);
        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(3, firstSeed: 1), _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();

        // 複製在伺服器上完成，用戶端沒收到回覆：核對後只剩標記刪除與只清除這些 UID
        ProxyRule lost = harness.Proxy.AddRule(new ProxyRule("UID COPY", ProxyAction.CutBeforeReply));
        long operation = await harness.MoveAsync("INBOX", "Archive", "seed-1@example.com", "seed-2@example.com");
        await lost.Fired.WaitAsync(SyncHarness.Timeout, _cancellationToken);

        await harness.WaitForOperationAsync(operation, RetryStep, OperationState.Done);

        Assert.Equal(1, harness.Commands().Count(command => command.StartsWith("UID COPY", StringComparison.OrdinalIgnoreCase)));
        Assert.Contains(harness.Commands(), command => command.StartsWith("UID EXPUNGE", StringComparison.OrdinalIgnoreCase));
        await AssertExactlyOneCopyAsync(harness, "Archive", "seed-1@example.com", "seed-2@example.com");
        harness.AssertBareExpunges();
        await harness.AssertConsistentAsync();
    }

    [Fact]
    public async Task Targets_that_the_verification_finds_in_neither_folder_are_skipped()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture, time: clock);
        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(3, firstSeed: 1), _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();

        // 命令沒有送到伺服器就斷線，結果同樣不明
        ProxyRule lost = harness.Proxy.AddRule(new ProxyRule("UID MOVE", ProxyAction.CutBeforeCommand));
        long operation = await harness.MoveAsync("INBOX", "Archive", "seed-1@example.com");
        await lost.Fired.WaitAsync(SyncHarness.Timeout, _cancellationToken);

        // 另一個用戶端在這段期間永久刪除了那封郵件：兩邊都找不到
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Account, _cancellationToken))
        {
            IReadOnlyList<ServerMessage> inbox = (await seeder.GetFolderStateAsync("INBOX", _cancellationToken)).Messages;
            await seeder.ExpungeAsync("INBOX", [inbox.Single(m => m.MessageId == "seed-1@example.com").Uid], _cancellationToken);
        }

        OperationSnapshot done = await harness.WaitForOperationAsync(operation, RetryStep, OperationState.Done);

        Assert.Equal(["skipped"], done.Outcomes);
        Assert.Empty(await harness.QueryAsync<long>(
            "SELECT p.id FROM placement p JOIN folder f ON f.id = p.folder_id WHERE f.path = 'Archive'"));
        harness.AssertBareExpunges();
        await harness.AssertConsistentAsync();
    }

    [Fact]
    public async Task Restarting_keeps_every_unfinished_operation_and_verifies_the_sending_one_before_it_continues()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture, time: clock);
        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(4, firstSeed: 1), _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();

        ProxyRule lost = harness.Proxy.AddRule(new ProxyRule("UID MOVE", ProxyAction.CutBeforeReply));
        long move = await harness.MoveAsync("INBOX", "Archive", "seed-1@example.com");
        await lost.Fired.WaitAsync(SyncHarness.Timeout, _cancellationToken);
        await harness.WaitForOperationAsync(move, OperationState.Sending);

        // 重新啟動：記憶體中的狀態重新開始，日誌中未結束的操作一個都不刪除
        await harness.StopActorAsync();
        long flag = await harness.SetFlagAsync("INBOX", MailFlagKind.Seen, true, "seed-3@example.com");
        Assert.Equal(OperationState.Sending, (await harness.SnapshotAsync(move)).State);
        Assert.Equal(2, (await harness.QueryAsync<long>("SELECT count(*) FROM operation")).Single());

        harness.StartActor();

        await harness.WaitForOperationAsync(move, RetryStep, OperationState.Done);
        await harness.WaitForOperationAsync(flag, RetryStep, OperationState.Done);
        Assert.Equal(1, harness.Commands().Count(command => command.StartsWith("UID MOVE", StringComparison.OrdinalIgnoreCase)));
        await AssertExactlyOneCopyAsync(harness, "Archive", "seed-1@example.com");
        harness.AssertBareExpunges();
        await harness.AssertConsistentAsync();
    }

    [Fact]
    public async Task A_copy_fallback_interrupted_after_the_copy_resumes_at_the_next_step_after_a_restart()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture, time: clock, hideCapabilities: ["MOVE"]);
        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(3, firstSeed: 1), _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();

        // 複製完成並記錄了進度；標記刪除送到伺服器，回覆卻遺失
        ProxyRule lost = harness.Proxy.AddRule(new ProxyRule(
            command => command.StartsWith("UID STORE", StringComparison.OrdinalIgnoreCase) && command.Contains("\\Deleted", StringComparison.Ordinal),
            ProxyAction.CutBeforeReply));
        long operation = await harness.MoveAsync("INBOX", "Archive", "seed-1@example.com", "seed-2@example.com");
        await lost.Fired.WaitAsync(SyncHarness.Timeout, _cancellationToken);
        await harness.WaitForOperationAsync(operation, OperationState.Sending);
        Assert.Equal(["copied"], await harness.QueryAsync<string>("SELECT progress FROM operation WHERE id = @Id", new { Id = operation }));

        await harness.StopActorAsync();
        harness.StartActor();
        await harness.WaitForOperationAsync(operation, RetryStep, OperationState.Done);

        // 重新開始時從下一步繼續：不再複製，只標記刪除並清除這些 UID
        Assert.Equal(1, harness.Commands().Count(command => command.StartsWith("UID COPY", StringComparison.OrdinalIgnoreCase)));
        Assert.Contains(harness.Commands(), command => command.StartsWith("UID EXPUNGE", StringComparison.OrdinalIgnoreCase));
        await AssertExactlyOneCopyAsync(harness, "Archive", "seed-1@example.com", "seed-2@example.com");
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Account, _cancellationToken))
        {
            IReadOnlyList<ServerMessage> inbox = (await seeder.GetFolderStateAsync("INBOX", _cancellationToken)).Messages;
            Assert.Equal(["seed-3@example.com"], inbox.Select(m => m.MessageId));
        }

        harness.AssertBareExpunges();
        await harness.AssertConsistentAsync();
    }

    [Fact]
    public async Task A_sending_move_fails_at_verification_without_sending_anything_when_its_folder_was_recreated()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture, time: clock);
        await harness.Account.SeedAsync("Archive", TestMessageBuilder.CreateMany(3, firstSeed: 1), _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();

        ProxyRule lost = harness.Proxy.AddRule(new ProxyRule("UID MOVE", ProxyAction.CutBeforeReply));
        long operation = await harness.MoveAsync("Archive", "Trash", "seed-1@example.com");
        await lost.Fired.WaitAsync(SyncHarness.Timeout, _cancellationToken);
        await harness.WaitForOperationAsync(operation, OperationState.Sending);

        // 結果不明的期間，來源資料夾在伺服器上被刪除重建
        await harness.StopActorAsync();
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Account, _cancellationToken))
        {
            await seeder.ForceUidValidityChangeAsync("Archive", _cancellationToken);
        }

        int sentBefore = harness.Commands().Count;
        harness.StartActor();
        OperationSnapshot failed = await harness.WaitForOperationAsync(operation, RetryStep, OperationState.Failed);

        Assert.Equal(OperationReasons.UnknownResultAfterFolderRecreated, failed.Error!.Value.Reason);
        Assert.DoesNotContain(
            harness.Commands().Skip(sentBefore),
            command => command.StartsWith("UID MOVE", StringComparison.OrdinalIgnoreCase)
                || command.StartsWith("UID COPY", StringComparison.OrdinalIgnoreCase)
                || command.StartsWith("UID STORE", StringComparison.OrdinalIgnoreCase)
                || command.StartsWith("UID EXPUNGE", StringComparison.OrdinalIgnoreCase));
        harness.AssertBareExpunges();
        await harness.SyncNowAsync();
        await harness.AssertConsistentAsync();
    }

    [Fact]
    public async Task A_move_awaiting_its_destination_at_restart_binds_on_the_next_successful_new_mail_step()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture, time: clock);
        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(3, firstSeed: 1), _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();
        long moved = (await harness.MessageIdOfAsync("seed-1@example.com"))!.Value;

        // 搬移在伺服器上完成；接著對目的資料夾的新郵件步驟在開啟它時斷線，搬移停在等待目的地
        ProxyRule cut = harness.Proxy.AddRule(new ProxyRule(
            command => command.StartsWith("EXAMINE Archive", StringComparison.Ordinal),
            ProxyAction.CutBeforeCommand));
        long operation = await harness.MoveAsync("INBOX", "Archive", "seed-1@example.com");
        await cut.Fired.WaitAsync(SyncHarness.Timeout, _cancellationToken);
        await harness.WaitForOperationAsync(operation, OperationState.AwaitingDestination);

        // 重新啟動：未結束的操作一個都不刪除，目的資料夾下一次成功的新郵件步驟繫結
        await harness.StopActorAsync();
        Assert.Equal(OperationState.AwaitingDestination, (await harness.SnapshotAsync(operation)).State);
        harness.StartActor();
        OperationSnapshot done = await harness.WaitForOperationAsync(operation, RetryStep, OperationState.Done);

        Assert.Equal(["applied"], done.Outcomes);
        Assert.Equal(1, (await harness.QueryAsync<long>("SELECT count(*) FROM operation WHERE id = @Id", new { Id = operation })).Single());
        Assert.Single(await harness.QueryAsync<long>("SELECT result_uid FROM operation_target WHERE operation_id = @Id AND result_uid IS NOT NULL", new { Id = operation }));
        Assert.Equal(moved, await harness.MessageIdOfAsync("seed-1@example.com"));
        Assert.Equal(
            [(await harness.FolderAsync("Archive")).Value],
            await harness.QueryAsync<long>("SELECT folder_id FROM placement WHERE message_id = @Id", new { Id = moved }));
        Assert.Equal(1, harness.Commands().Count(command => command.StartsWith("UID MOVE", StringComparison.OrdinalIgnoreCase)));
        await AssertExactlyOneCopyAsync(harness, "Archive", "seed-1@example.com");
        harness.AssertBareExpunges();
        await harness.AssertConsistentAsync();
    }

    /// <summary>每封郵件在資料夾中恰好一份副本（沒有因為重做而複製兩次）。</summary>
    private static async Task AssertExactlyOneCopyAsync(SyncHarness harness, string folderPath, params string[] messageIds)
    {
        await using ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Account, TestContext.Current.CancellationToken);
        IReadOnlyList<ServerMessage> messages = (await seeder.GetFolderStateAsync(folderPath, TestContext.Current.CancellationToken)).Messages;
        foreach (string messageId in messageIds)
        {
            Assert.Equal(1, messages.Count(m => m.MessageId == messageId));
        }
    }
}
