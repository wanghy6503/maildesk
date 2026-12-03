using System.Text.RegularExpressions;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Sync;
using MailDesk.Integration.Tests.Mime;
using MailDesk.ProtocolTesting.Imap;

namespace MailDesk.Integration.Tests.Sync;

/// <summary>
/// 某個資料夾持續失敗：其他資料夾照常同步、帳號狀態不變，該資料夾依自己的退避重試；被搬進它的郵件在它被看到之前不被清除，
/// 看到之後郵件識別碼不變；每個資料夾都成功處理過之後，成為孤兒超過 24 小時的郵件依帳號清除。
/// </summary>
[Collection(nameof(ProcessWideMimeSettings))]
public sealed partial class SyncActorFolderFailureTests(DovecotFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_folder_that_keeps_failing_is_skipped_with_its_own_backoff_and_mail_moved_into_it_is_not_purged_before_it_is_seen()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture, time: clock, withRewriter: true);
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Account, _cancellationToken))
        {
            await seeder.CreateFolderAsync("Broken", _cancellationToken);
            await seeder.AppendAsync("INBOX", 10, firstSeed: 1, _cancellationToken);
            await seeder.AppendAsync("Broken", 3, firstSeed: 100, _cancellationToken);
        }

        // 伺服器對這個資料夾的開啟一律回應不存在，對其他命令（STATUS、LIST）照常回應
        harness.Rewriter!.Rewrite(line => ExamineBroken().Replace(line, "$1Missing-Folder"));
        harness.StartActor();
        AccountSyncStatus synced = await harness.WaitForSyncedAsync();
        FolderId broken = await harness.FolderAsync("Broken");

        Assert.Equal([broken], synced.FailingFolders);
        Assert.Null(synced.Error);
        Assert.Equal(1, BrokenOpens(harness));
        await harness.AssertConsistentAsync(ignore: difference => difference.FolderPath == "Broken");

        // 5 分鐘的資料夾退避期間，排程的完整一輪略過它；到期後再試一次（仍然失敗，之後是 30 分鐘）
        await ScheduledRoundAsync(harness, clock, TimeSpan.FromMinutes(2) + TimeSpan.FromSeconds(1));
        Assert.Equal(1, BrokenOpens(harness));
        await ScheduledRoundAsync(harness, clock, TimeSpan.FromMinutes(3));
        Assert.Equal(2, BrokenOpens(harness));
        Assert.Equal(AccountSyncState.Synced, harness.Status!.State);

        // 其他用戶端把一封郵件搬進失敗的資料夾：收件匣的副本消失，郵件成為孤兒
        long movedId = (await harness.MessageIdOfAsync("seed-5@example.com"))!.Value;
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Account, _cancellationToken))
        {
            ServerMessage message = (await seeder.GetFolderStateAsync("INBOX", _cancellationToken)).Messages.Single(m => m.MessageId == "seed-5@example.com");
            await seeder.MoveAsync("INBOX", [message.Uid], "Broken", _cancellationToken);
        }

        await harness.SyncNowAsync();
        Assert.Equal(3, BrokenOpens(harness));
        Assert.NotNull(await OrphanedAtAsync(harness, movedId));

        // 超過 24 小時仍不清除：失敗的資料夾在這次執行中還沒有成功過，郵件可能就在那裡
        clock.Advance(TimeSpan.FromHours(25));
        await harness.SyncNowAsync();
        Assert.Equal(movedId, await harness.MessageIdOfAsync("seed-5@example.com"));

        // 資料夾恢復：使用者的立即同步重試所有資料夾，郵件在目的資料夾被看到，識別碼不變
        harness.Rewriter.Rewrite(null);
        AccountSyncStatus recovered = await harness.SyncNowAsync();
        Assert.Empty(recovered.FailingFolders);
        Assert.Equal(movedId, await harness.MessageIdOfAsync("seed-5@example.com"));
        Assert.Null(await OrphanedAtAsync(harness, movedId));
        Assert.Equal([broken.Value], await harness.QueryAsync<long>("SELECT folder_id FROM placement WHERE message_id = @Id", new { Id = movedId }));
        await harness.AssertConsistentAsync();

        // 每個資料夾都成功處理過之後，成為孤兒超過 24 小時的郵件被清除，較新的孤兒保留
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Account, _cancellationToken))
        {
            ServerMessage message = (await seeder.GetFolderStateAsync("INBOX", _cancellationToken)).Messages.Single(m => m.MessageId == "seed-7@example.com");
            await seeder.ExpungeAsync("INBOX", [message.Uid], _cancellationToken);
        }

        await harness.SyncNowAsync();
        long expunged = (await harness.MessageIdOfAsync("seed-7@example.com"))!.Value;
        Assert.NotNull(await OrphanedAtAsync(harness, expunged));
        clock.Advance(TimeSpan.FromHours(23));
        await harness.SyncNowAsync();
        Assert.Equal(expunged, await harness.MessageIdOfAsync("seed-7@example.com"));
        clock.Advance(TimeSpan.FromHours(2));
        await harness.SyncNowAsync();
        Assert.Null(await harness.MessageIdOfAsync("seed-7@example.com"));
        await harness.AssertConsistentAsync();
        harness.AssertOnlyReadCommands();
    }

    [Fact]
    public async Task A_folder_whose_open_is_rejected_as_a_bad_command_is_retried_once_on_a_new_connection_and_then_backs_off()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture, time: clock, withRewriter: true);
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Account, _cancellationToken))
        {
            await seeder.CreateFolderAsync("Broken", _cancellationToken);
            await seeder.AppendAsync("INBOX", 3, firstSeed: 1, _cancellationToken);
            await seeder.AppendAsync("Broken", 2, firstSeed: 100, _cancellationToken);
        }

        // 缺少參數的命令：伺服器以 BAD 拒絕，是協定類的錯誤
        harness.Rewriter!.Rewrite(line => ExamineBrokenWithArguments().Replace(line, "$1"));
        harness.StartActor();
        AccountSyncStatus synced = await harness.WaitForSyncedAsync();

        Assert.Equal([await harness.FolderAsync("Broken")], synced.FailingFolders);
        Assert.Equal(2, harness.Proxy.Transcript.ClientCommands().Count(command => command == "EXAMINE"));
        Assert.Equal(2, harness.Sessions.Attempts(ImapConnectionPurpose.Command));
        Assert.DoesNotContain(harness.Statuses, status => status.State is AccountSyncState.Offline or AccountSyncState.NeedsAttention);
        await harness.AssertConsistentAsync(ignore: difference => difference.FolderPath == "Broken");
    }

    [GeneratedRegex(@"^(\S+ EXAMINE )Broken(?=\s|$)")]
    private static partial Regex ExamineBroken();

    [GeneratedRegex(@"^(\S+ EXAMINE) Broken(\s.*)?$")]
    private static partial Regex ExamineBrokenWithArguments();

    /// <summary>失敗的資料夾被嘗試開啟的次數。</summary>
    private static int BrokenOpens(SyncHarness harness) =>
        harness.Proxy.Transcript.ClientCommands().Count(command => command.StartsWith("EXAMINE Missing-Folder", StringComparison.Ordinal));

    private static async Task<long?> OrphanedAtAsync(SyncHarness harness, long message) =>
        (await harness.QueryAsync<long?>("SELECT orphaned_at FROM message WHERE id = @Id", new { Id = message })).Single();

    /// <summary>推進時鐘讓排程的完整一輪開始，等它結束。</summary>
    private static async Task ScheduledRoundAsync(SyncHarness harness, ManualClock clock, TimeSpan advance)
    {
        clock.Advance(advance);
        DateTimeOffset now = clock.GetUtcNow();
        await harness.WaitForAsync(
            status => status.State == AccountSyncState.Synced && status.LastFullRoundCompletedAt >= now,
            "the scheduled round");
    }
}
