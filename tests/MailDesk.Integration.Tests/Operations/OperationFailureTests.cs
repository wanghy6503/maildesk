using System.Text.RegularExpressions;
using MailDesk.Core.Accounts;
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

namespace MailDesk.Integration.Tests.Operations;

/// <summary>
/// 操作遇到錯誤時的處理，以真實的伺服器重現：命令改寫中繼讓伺服器回應資料夾不存在、唯讀與 BAD，
/// 故障注入代理切斷連線，錯誤的密碼讓帳號無法登入。網路與驗證類的錯誤不計入操作的失敗，帳號恢復後送出；
/// 其他依類別失敗或重試。
/// </summary>
[Collection(nameof(ProcessWideMimeSettings))]
public sealed partial class OperationFailureTests(DovecotFixture fixture)
{
    /// <summary>重試之間推進的時間：帳號的退避最長 5 分鐘。</summary>
    private static readonly TimeSpan RetryStep = TimeSpan.FromMinutes(6);

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_destination_missing_on_the_server_fails_the_move_schedules_a_folder_listing_and_changes_nothing()
    {
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture, withRewriter: true);
        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(2, firstSeed: 1), _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();

        // 本機還認得目的資料夾，伺服器上卻已經沒有它：搬移的命令得到 NO [TRYCREATE]
        harness.Rewriter!.Rewrite(line => MoveToArchive().Replace(line, "$1Nowhere"));
        long operation = await harness.MoveAsync("INBOX", "Archive", "seed-1@example.com");

        OperationSnapshot failed = await harness.WaitForOperationAsync(operation, OperationState.Failed);

        Assert.Equal((nameof(MailErrorCategory.Data), nameof(MailErrorReason.FolderMissing)), failed.Error);
        Assert.Equal(["failed"], failed.Outcomes);
        Assert.Contains(harness.Commands(), command => command.StartsWith("UID MOVE", StringComparison.OrdinalIgnoreCase));
        await AssertServerAsync(harness, "INBOX", "seed-1@example.com", "seed-2@example.com");
        await AssertServerAsync(harness, "Archive");

        // 失敗排定了列出資料夾：下一輪先以 LIST 列出所有資料夾
        harness.Rewriter.Rewrite(null);
        int listings = Listings(harness);
        await harness.SyncNowAsync();
        Assert.Equal(listings + 1, Listings(harness));
        harness.AssertBareExpunges();
        await harness.AssertConsistentAsync();
    }

    [Fact]
    public async Task A_folder_the_server_only_opens_read_only_fails_the_operation_before_any_write_is_sent()
    {
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture, withRewriter: true);
        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(2, firstSeed: 1), _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();

        // 以讀寫開啟被伺服器降級成唯讀（[READ-ONLY]）
        harness.Rewriter!.Rewrite(line => SelectInbox().Replace(line, "$1EXAMINE $2"));
        long operation = await harness.SetFlagAsync("INBOX", MailFlagKind.Seen, true, "seed-1@example.com");

        OperationSnapshot failed = await harness.WaitForOperationAsync(operation, OperationState.Failed);

        Assert.Equal(OperationReasons.FolderReadOnly, failed.Error!.Value.Reason);
        Assert.DoesNotContain(harness.Commands(), command => command.StartsWith("UID STORE", StringComparison.OrdinalIgnoreCase));
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Account, _cancellationToken))
        {
            Assert.All((await seeder.GetFolderStateAsync("INBOX", _cancellationToken)).Messages, message => Assert.False(message.Flags.HasFlag(MessageFlags.Seen)));
        }

        harness.Rewriter.Rewrite(null);
        harness.AssertBareExpunges();
        await harness.SyncNowAsync();
        await harness.AssertConsistentAsync();
    }

    [Fact]
    public async Task A_protocol_error_is_retried_once_on_a_new_connection_and_then_fails()
    {
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture, withRewriter: true);
        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(2, firstSeed: 1), _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();

        // 缺少右括號的命令：伺服器以 BAD 拒絕
        harness.Rewriter!.Rewrite(line => StoreSeen().Replace(line, "$1"));
        long operation = await harness.SetFlagAsync("INBOX", MailFlagKind.Seen, true, "seed-1@example.com");

        OperationSnapshot failed = await harness.WaitForOperationAsync(operation, OperationState.Failed);

        Assert.Equal((nameof(MailErrorCategory.Protocol), nameof(MailErrorReason.CommandRejected)), failed.Error);
        IReadOnlyList<int> stores = harness.ConnectionsWith(command => command.StartsWith("UID STORE", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(2, harness.Commands().Count(command => command.StartsWith("UID STORE", StringComparison.OrdinalIgnoreCase)));
        Assert.Equal(2, stores.Count);
        Assert.Equal(1, (await harness.QueryAsync<long>("SELECT attempts FROM operation WHERE id = @Id", new { Id = operation })).Single());

        // 帳號的狀態不受影響
        Assert.DoesNotContain(harness.Statuses, status => status.State is AccountSyncState.Offline or AccountSyncState.NeedsAttention);
        harness.Rewriter.Rewrite(null);
        harness.AssertBareExpunges();
        await harness.AssertConsistentAsync();
    }

    [Fact]
    public async Task A_lost_connection_leaves_the_operation_pending_without_counting_an_attempt_and_it_is_sent_after_reconnecting()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture, time: clock);
        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(2, firstSeed: 1), _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();

        ProxyRule cut = harness.Proxy.AddRule(new ProxyRule("UID STORE", ProxyAction.CutBeforeCommand));
        long operation = await harness.SetFlagAsync("INBOX", MailFlagKind.Flagged, true, "seed-2@example.com");
        await cut.Fired.WaitAsync(SyncHarness.Timeout, _cancellationToken);

        // 帳號離線等待重試；操作留在等待中，嘗試次數沒有增加
        await harness.WaitForAsync(status => status.State == AccountSyncState.Offline, "the account to go offline");
        Assert.Equal(OperationState.Pending, (await harness.SnapshotAsync(operation)).State);
        Assert.Equal(0, (await harness.QueryAsync<long>("SELECT attempts FROM operation WHERE id = @Id", new { Id = operation })).Single());

        await harness.WaitForOperationAsync(operation, RetryStep, OperationState.Done);

        Assert.Equal(0, (await harness.QueryAsync<long>("SELECT attempts FROM operation WHERE id = @Id", new { Id = operation })).Single());
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Account, _cancellationToken))
        {
            IReadOnlyList<ServerMessage> inbox = (await seeder.GetFolderStateAsync("INBOX", _cancellationToken)).Messages;
            Assert.Equal(["seed-2@example.com"], inbox.Where(m => m.Flags.HasFlag(MessageFlags.Flagged)).Select(m => m.MessageId));
        }

        harness.AssertBareExpunges();
        await harness.AssertConsistentAsync();
    }

    [Fact]
    public async Task An_operation_waits_while_the_account_cannot_sign_in_and_is_sent_once_the_account_recovers()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture, time: clock);
        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(2, firstSeed: 1), _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();

        // 離線時建立意圖；之後密碼被拒，帳號無法登入
        await harness.StopActorAsync();
        long operation = await harness.SetFlagAsync("INBOX", MailFlagKind.Seen, true, "seed-1@example.com");
        harness.Credentials.UsePassword("a-wrong-password");
        harness.StartActor();
        await harness.WaitForAsync(status => status.Error?.Reason == MailErrorReason.CredentialRejected, "the rejected password");

        Assert.Equal(OperationState.Pending, (await harness.SnapshotAsync(operation)).State);
        Assert.Equal(0, (await harness.QueryAsync<long>("SELECT attempts FROM operation WHERE id = @Id", new { Id = operation })).Single());

        // 使用者修正密碼並重試：恢復連線後送出
        harness.Credentials.UsePassword(harness.Account.Password);
        harness.Actor!.Retry();
        await harness.WaitForOperationAsync(operation, OperationState.Done);

        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Account, _cancellationToken))
        {
            IReadOnlyList<ServerMessage> inbox = (await seeder.GetFolderStateAsync("INBOX", _cancellationToken)).Messages;
            Assert.Equal(["seed-1@example.com"], inbox.Where(m => m.Flags.HasFlag(MessageFlags.Seen)).Select(m => m.MessageId));
        }

        harness.AssertBareExpunges();
        await harness.AssertConsistentAsync();
    }

    /// <summary>列出所有資料夾的命令數。</summary>
    private static int Listings(SyncHarness harness) =>
        harness.Commands().Count(command => command.StartsWith("LIST \"\" \"*\"", StringComparison.Ordinal));

    /// <summary>資料夾中恰好是這些郵件。</summary>
    private async Task AssertServerAsync(SyncHarness harness, string folderPath, params string[] messageIds)
    {
        await using ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Account, _cancellationToken);
        IReadOnlyList<ServerMessage> messages = (await seeder.GetFolderStateAsync(folderPath, _cancellationToken)).Messages;
        Assert.Equal(messageIds, messages.Select(m => m.MessageId).Order());
    }

    [GeneratedRegex(@"^(\S+ UID MOVE \S+ )Archive$")]
    private static partial Regex MoveToArchive();

    [GeneratedRegex(@"^(\S+ )SELECT (INBOX(?:\s.*)?)$")]
    private static partial Regex SelectInbox();

    [GeneratedRegex(@"^(\S+ UID STORE \S+ \+FLAGS\.SILENT \(\\Seen)\)$")]
    private static partial Regex StoreSeen();
}
