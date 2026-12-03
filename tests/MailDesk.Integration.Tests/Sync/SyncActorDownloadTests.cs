using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Sync;
using MailDesk.Integration.Tests.MailKit;
using MailDesk.Integration.Tests.Mime;
using MailDesk.ProtocolTesting.Messages;

namespace MailDesk.Integration.Tests.Sync;

/// <summary>
/// 下載的入口：工作在需要時建立的下載連線上依優先級執行；伺服器因連線數上限拒絕下載連線時，改在命令連線上、同步的步驟之間執行。
/// </summary>
[Collection(nameof(ProcessWideMimeSettings))]
public sealed class SyncActorDownloadTests(DovecotFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Downloads_run_on_their_own_connection_by_priority_and_then_in_order()
    {
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture);
        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(3, firstSeed: 1), _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();

        // 第一個工作佔住下載連線，其他工作排隊；放行之後互動優先級先執行，同一優先級依排入的順序
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var order = new List<string>();
        Task<byte[]> first = harness.Actor!.RunDownloadAsync(DownloadPriority.Prefetch, async (session, ct) =>
        {
            await gate.Task.WaitAsync(ct);
            return await DownloadAsync(session, 1, ct);
        }, _cancellationToken);
        await harness.WaitUntilAsync(() => Task.FromResult(harness.Sessions.Attempts(ImapConnectionPurpose.Download) == 1), "the download connection");
        Task<byte[]> prefetchA = Record(harness, order, "prefetch A", DownloadPriority.Prefetch);
        Task<byte[]> prefetchB = Record(harness, order, "prefetch B", DownloadPriority.Prefetch);
        Task<byte[]> interactive = Record(harness, order, "interactive", DownloadPriority.Interactive);
        gate.SetResult();

        byte[][] results = await Task.WhenAll(first, prefetchA, prefetchB, interactive);
        Assert.Equal(["interactive", "prefetch A", "prefetch B"], order);
        Assert.All(results, bytes => Assert.NotEmpty(bytes));
        Assert.Equal(1, harness.Sessions.Attempts(ImapConnectionPurpose.Download));

        // 下載在自己的連線上，不是命令連線也不是 IDLE 連線
        IReadOnlyList<int> downloading = harness.ConnectionsWith(command => command.Contains("BODY.PEEK[1]", StringComparison.Ordinal));
        IReadOnlyList<int> syncing = harness.ConnectionsWith(command => command.StartsWith("UID FETCH", StringComparison.Ordinal) && command.Contains("BODYSTRUCTURE", StringComparison.Ordinal));
        int download = Assert.Single(downloading);
        Assert.DoesNotContain(download, syncing);
        Assert.DoesNotContain(download, harness.IdleConnections());
        harness.AssertOnlyReadCommands();
    }

    [Fact]
    public async Task When_the_server_refuses_the_download_connection_downloads_run_on_the_command_connection_without_an_account_error()
    {
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture);
        harness.Sessions.Refuse(ImapConnectionPurpose.Download);
        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(3, firstSeed: 1), _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();

        byte[] first = await harness.Actor!.RunDownloadAsync(DownloadPriority.Interactive, (session, ct) => DownloadAsync(session, 2, ct), _cancellationToken);
        byte[] second = await harness.Actor.RunDownloadAsync(DownloadPriority.Prefetch, (session, ct) => DownloadAsync(session, 3, ct), _cancellationToken);

        Assert.NotEmpty(first);
        Assert.NotEmpty(second);
        Assert.Equal(1, harness.Sessions.Attempts(ImapConnectionPurpose.Download));
        IReadOnlyList<int> downloading = harness.ConnectionsWith(command => command.Contains("BODY.PEEK[1]", StringComparison.Ordinal));
        IReadOnlyList<int> syncing = harness.ConnectionsWith(command => command.StartsWith("UID FETCH", StringComparison.Ordinal) && command.Contains("BODYSTRUCTURE", StringComparison.Ordinal));
        Assert.Equal(syncing, downloading);
        Assert.DoesNotContain(harness.Statuses, status => status.State is AccountSyncState.Offline or AccountSyncState.NeedsAttention);

        // 下載把命令連線開到別的資料夾之後，同步照常進行
        await harness.Account.SeedAsync("Archive", TestMessageBuilder.CreateMany(2, firstSeed: 50), _cancellationToken);
        await harness.SyncNowAsync();
        await harness.AssertConsistentAsync();
        harness.AssertOnlyReadCommands();
    }

    [Fact]
    public async Task The_download_connection_is_closed_after_five_idle_minutes()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture, time: clock);
        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(1, firstSeed: 1), _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();

        await harness.Actor!.RunDownloadAsync(DownloadPriority.Interactive, (session, ct) => DownloadAsync(session, 1, ct), _cancellationToken);
        DateTimeOffset finished = clock.GetUtcNow();
        int download = Assert.Single(harness.ConnectionsWith(command => command.Contains("BODY.PEEK[1]", StringComparison.Ordinal)));

        await harness.WaitUntilAsync(
            () => Task.FromResult(harness.Proxy.Transcript.ClientCommands(download)[^1] == "LOGOUT"),
            "the idle download connection to log out",
            advance: TimeSpan.FromSeconds(30));
        Assert.True(clock.GetUtcNow() - finished >= TimeSpan.FromMinutes(5), $"The download connection closed after {clock.GetUtcNow() - finished}.");

        // 下一個下載重新建立連線
        await harness.Actor.RunDownloadAsync(DownloadPriority.Prefetch, (session, ct) => DownloadAsync(session, 1, ct), _cancellationToken);
        Assert.Equal(2, harness.Sessions.Attempts(ImapConnectionPurpose.Download));
    }

    private static Task<byte[]> Record(SyncHarness harness, List<string> order, string name, DownloadPriority priority) =>
        harness.Actor!.RunDownloadAsync(priority, async (session, ct) =>
        {
            lock (order)
            {
                order.Add(name);
            }

            return await DownloadAsync(session, 1, ct);
        }, TestContext.Current.CancellationToken);

    private static async Task<byte[]> DownloadAsync(ImapSession session, uint uid, CancellationToken cancellationToken)
    {
        await session.ExamineAsync("INBOX", cancellationToken);
        using var buffer = new MemoryStream();
        await session.DownloadAsync(uid, "1", buffer, null, cancellationToken);
        return buffer.ToArray();
    }
}
