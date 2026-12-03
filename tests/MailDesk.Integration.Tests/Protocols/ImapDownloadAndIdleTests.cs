using System.Diagnostics;
using System.Text;
using MailDesk.Core.Accounts;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Protocols;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Integration.Tests.MailKit;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Messages;
using MailDesk.ProtocolTesting.Proxy;
using MimeKit;

namespace MailDesk.Integration.Tests.Protocols;

/// <summary>按部分分段下載（進度、取消、郵件不存在）與 IDLE（其他連線造成的新信、重新整理、DONE 停滯的看門狗）。</summary>
public sealed class ImapDownloadAndIdleTests(DovecotFixture fixture)
{
    private static readonly TimeSpan NotificationTimeout = TimeSpan.FromSeconds(15);

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_complete_raw_message_downloads_in_1_mb_peek_ranges_identical_to_the_appended_bytes()
    {
        ImapTestAccount account = fixture.CreateAccount();
        TestMessage message = new TestMessageBuilder(11).WithAttachment("large.bin", 2_000_000).Build();
        await account.SeedAsync("INBOX", [message], _cancellationToken);
        await using FaultProxy proxy = fixture.StartProxy();
        await using ImapSession session = await account.ConnectAsync(proxy, _cancellationToken);
        await session.ExamineAsync("INBOX", _cancellationToken);
        var progress = new RecordingProgress();
        using var destination = new MemoryStream();

        await session.DownloadAsync(1, string.Empty, destination, progress, _cancellationToken);

        byte[] expected = MimeBytes.Of(message.Message);
        Assert.Equal(expected, destination.ToArray());
        Assert.Equal([ImapSession.DownloadChunkSize, 2L * ImapSession.DownloadChunkSize, expected.Length], progress.Reports);
        Assert.Equal(
            ["UID FETCH 1 (BODY.PEEK[]<0.1048576>)", "UID FETCH 1 (BODY.PEEK[]<1048576.1048576>)", "UID FETCH 1 (BODY.PEEK[]<2097152.1048576>)"],
            proxy.Transcript.ClientCommands(1).Where(c => c.StartsWith("UID FETCH", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_part_downloads_as_its_still_encoded_bytes()
    {
        ImapTestAccount account = fixture.CreateAccount();
        TestMessage message = new TestMessageBuilder(12).WithAttachment("report.bin", 50_000).Build();
        await account.SeedAsync("INBOX", [message], _cancellationToken);
        await using FaultProxy proxy = fixture.StartProxy();
        await using ImapSession session = await account.ConnectAsync(proxy, _cancellationToken);
        await session.ExamineAsync("INBOX", _cancellationToken);
        using var destination = new MemoryStream();

        await session.DownloadAsync(1, "2", destination, null, _cancellationToken);

        // 寫入的是伺服器上的原始位元組（base64），解碼後等於附件的內容；解碼不是配接器的事
        var attachment = (MimePart)message.Message.Attachments.Single();
        using var original = new MemoryStream();
        await attachment.Content!.DecodeToAsync(original, _cancellationToken);
        byte[] decoded = Convert.FromBase64String(Encoding.ASCII.GetString(destination.ToArray()));
        Assert.Equal(original.ToArray(), decoded);
        Assert.Contains("UID FETCH 1 (BODY.PEEK[2]<0.1048576>)", proxy.Transcript.ClientCommands(1));
    }

    [Fact]
    public async Task The_body_of_a_single_part_message_is_part_1_and_downloads_without_the_header()
    {
        ImapTestAccount account = fixture.CreateAccount();
        TestMessage message = new TestMessageBuilder(14).WithTextBody("Plain body line").Build();
        await account.SeedAsync("INBOX", [message], _cancellationToken);
        await using FaultProxy proxy = fixture.StartProxy();
        await using ImapSession session = await account.ConnectAsync(proxy, _cancellationToken);
        await session.ExamineAsync("INBOX", _cancellationToken);
        using var destination = new MemoryStream();

        FetchResult<FullMessageSummary> summary = await session.FetchSummariesAsync(new UidRange(1, 1), _cancellationToken);
        BodyStructurePart body = summary.Items.Single().Body!;
        await session.DownloadAsync(1, body.PartSpecifier, destination, null, _cancellationToken);

        Assert.Equal("1", body.PartSpecifier);
        Assert.False(body.IsMultipart);
        string downloaded = Encoding.ASCII.GetString(destination.ToArray());
        Assert.Contains("Plain body line", downloaded, StringComparison.Ordinal);
        Assert.DoesNotContain("Subject:", downloaded, StringComparison.Ordinal);
        Assert.Equal(body.Octets, destination.Length);
    }

    [Fact]
    public async Task Cancelling_between_chunks_stops_the_download_after_the_written_chunk()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await account.SeedAsync("INBOX", [new TestMessageBuilder(13).WithAttachment("large.bin", 2_000_000).Build()], _cancellationToken);
        await using FaultProxy proxy = fixture.StartProxy();
        await using ImapSession session = await account.ConnectAsync(proxy, _cancellationToken);
        await session.ExamineAsync("INBOX", _cancellationToken);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(_cancellationToken);
        var progress = new RecordingProgress(cancel.Cancel);
        using var destination = new MemoryStream();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.DownloadAsync(1, string.Empty, destination, progress, cancel.Token));

        Assert.Equal(ImapSession.DownloadChunkSize, destination.Length);
        Assert.Equal([ImapSession.DownloadChunkSize], progress.Reports);

        // 取消發生在兩個命令之間，沒有命令在途中，所以連線仍然可用
        Assert.True(session.IsConnected);
        Assert.Single(proxy.Transcript.ClientCommands(1), c => c.StartsWith("UID FETCH", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Downloading_a_message_that_no_longer_exists_is_message_missing_and_keeps_the_connection()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await account.SeedAsync("INBOX", 1, _cancellationToken);
        await using FaultProxy proxy = fixture.StartProxy();
        await using ImapSession session = await account.ConnectAsync(proxy, _cancellationToken);
        await session.ExamineAsync("INBOX", _cancellationToken);
        using var destination = new MemoryStream();

        MailErrorException error = await Assert.ThrowsAsync<MailErrorException>(() => session.DownloadAsync(7, "1", destination, null, _cancellationToken));

        Assert.Equal(MailErrorReason.MessageMissing, error.Error.Reason);
        Assert.Equal(MailErrorCategory.Data, error.Error.Category);
        Assert.True(session.IsConnected);
    }

    [Fact]
    public async Task Idle_reports_new_mail_delivered_by_another_connection_and_stops_with_done()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await account.SeedAsync("INBOX", 1, _cancellationToken);
        await using FaultProxy proxy = fixture.StartProxy();
        await using ImapSession session = await account.ConnectAsync(proxy, _cancellationToken);
        await session.ExamineAsync("INBOX", _cancellationToken);
        var arrived = new TaskCompletionSource<IdleNotification>(TaskCreationOptions.RunContinuationsAsynchronously);
        ProxyRule idling = proxy.AddRule(new ProxyRule("IDLE", ProxyAction.DelayCommand(TimeSpan.Zero)));
        using var stop = new CancellationTokenSource();
        Task idle = session.IdleAsync(
            n =>
            {
                if (n.Kind == IdleNotificationKind.CountChanged)
                {
                    arrived.TrySetResult(n);
                }
            },
            stop.Token,
            _cancellationToken);

        await idling.Fired.WaitAsync(NotificationTimeout, _cancellationToken);
        await account.SeedAsync("INBOX", [new TestMessageBuilder(2).Build()], _cancellationToken);
        IdleNotification notification = await arrived.Task.WaitAsync(NotificationTimeout, _cancellationToken);
        await stop.CancelAsync();
        await idle.WaitAsync(NotificationTimeout, _cancellationToken);

        Assert.Equal(2, notification.Count);
        Assert.True(session.IsConnected);
        Assert.Empty(session.TakeUnsolicitedChanges());

        // IDLE 結束後連線照常使用
        FolderServerState state = await session.ExamineAsync("INBOX", _cancellationToken);
        Assert.Equal(2, state.Count);
    }

    [Fact]
    public async Task Idle_is_refreshed_with_done_and_a_new_idle_at_the_refresh_interval()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await using FaultProxy proxy = fixture.StartProxy();
        var options = new MailConnectionOptions { IdleRefreshInterval = TimeSpan.FromMilliseconds(300) };
        await using ImapSession session = await account.ConnectAsync(proxy, _cancellationToken, options);
        await session.ExamineAsync("INBOX", _cancellationToken);
        ProxyRule thirdIdle = proxy.AddRule(new ProxyRule("IDLE", ProxyAction.DelayCommand(TimeSpan.Zero)) { Occurrence = 3 });
        using var stop = new CancellationTokenSource();

        Task idle = session.IdleAsync(_ => { }, stop.Token, _cancellationToken);
        await thirdIdle.Fired.WaitAsync(NotificationTimeout, _cancellationToken);
        await stop.CancelAsync();
        await idle.WaitAsync(NotificationTimeout, _cancellationToken);

        Assert.True(session.IsConnected);
        Assert.True(proxy.Transcript.ClientCommands(1).Count(c => c == "IDLE") >= 3);
    }

    [Fact]
    public async Task A_stalled_done_drops_the_connection_within_the_shortened_deadline_as_a_network_error()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await using FaultProxy proxy = fixture.StartProxy();
        ProxyRule stall = proxy.AddRule(new ProxyRule("IDLE", ProxyAction.StallAfterReplyLines(1)));
        var options = new MailConnectionOptions
        {
            IdleRefreshInterval = TimeSpan.FromMilliseconds(500),
            IdleDoneTimeout = TimeSpan.FromMilliseconds(500),
        };
        await using ImapSession session = await account.ConnectAsync(proxy, _cancellationToken, options);
        await session.ExamineAsync("INBOX", _cancellationToken);
        var watch = Stopwatch.StartNew();

        MailErrorException error = await Assert.ThrowsAsync<MailErrorException>(() =>
            session.IdleAsync(_ => { }, CancellationToken.None, _cancellationToken).WaitAsync(NotificationTimeout, _cancellationToken));
        watch.Stop();
        await stall.Fired;

        // 進入 IDLE 後連線悄悄停滯：0.5 秒時送出 DONE（被代理扣住），再 0.5 秒沒有完成就中斷連線
        Assert.Equal(MailErrorReason.TimedOut, error.Error.Reason);
        Assert.Equal(MailErrorCategory.Network, error.Error.Category);
        Assert.InRange(watch.Elapsed, TimeSpan.FromMilliseconds(900), TimeSpan.FromSeconds(10));
        Assert.False(session.IsConnected);
    }

    [Fact]
    public async Task Idle_needs_an_open_folder_and_the_idle_capability()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await using FaultProxy proxy = fixture.StartProxy();
        proxy.HideCapabilities("IDLE");
        await using ImapSession withoutIdle = await account.ConnectAsync(proxy, _cancellationToken);
        await withoutIdle.ExamineAsync("INBOX", _cancellationToken);
        await using FaultProxy plain = fixture.StartProxy();
        await using ImapSession closed = await account.ConnectAsync(plain, _cancellationToken);

        await Assert.ThrowsAsync<NotSupportedException>(() => withoutIdle.IdleAsync(_ => { }, CancellationToken.None, _cancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(() => closed.IdleAsync(_ => { }, CancellationToken.None, _cancellationToken));
    }

    private sealed class RecordingProgress(Action? onReport = null) : IProgress<long>
    {
        public List<long> Reports { get; } = [];

        public void Report(long value)
        {
            Reports.Add(value);
            onReport?.Invoke();
        }
    }
}
