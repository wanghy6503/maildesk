using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Messages;
using MailDesk.ProtocolTesting.Proxy;
using MailKit;
using MailKit.Net.Imap;

namespace MailDesk.Integration.Tests.MailKit;

/// <summary>
/// IDLE：另一條連線造成的新信、旗標與刪除通知；以 done token 結束與以取消 token 中斷的差別；
/// 連線在 IDLE 中被切斷或停滯；ImapIdleSession 的批次、重送與輪詢退回。
/// </summary>
public sealed class ImapIdleTests(DovecotFixture fixture)
{
    private static readonly TimeSpan NotificationTimeout = TimeSpan.FromSeconds(15);

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Idle_reports_new_mail_flag_changes_and_expunges_made_on_a_command_connection()
    {
        ImapTestAccount account = fixture.CreateAccount();
        IReadOnlyList<UniqueId> uids = await account.SeedAsync("INBOX", 2, _cancellationToken);
        await using FaultProxy proxy = fixture.StartProxy();
        using ImapClient idler = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        using ImapClient command = await account.ConnectAsync(_cancellationToken);
        await idler.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);
        await command.Inbox.OpenAsync(FolderAccess.ReadWrite, _cancellationToken);
        var events = new List<string>();
        var signal = new SemaphoreSlim(0);
        idler.Inbox.CountChanged += (_, _) => Record($"count {idler.Inbox.Count} idle={idler.IsIdle}");
        idler.Inbox.MessageFlagsChanged += (_, e) => Record($"flags index={e.Index} uid={e.UniqueId?.ToString() ?? "none"} {e.Flags} modseq={e.ModSeq is > 0}");
        idler.Inbox.MessageExpunged += (_, e) => Record($"expunged index={e.Index}");
        using var done = new CancellationTokenSource();
        Task idle = idler.IdleAsync(done.Token, _cancellationToken);

        await command.Inbox.AppendAsync(new TestMessageBuilder(30).Build().ToAppendRequest(), _cancellationToken);
        await signal.WaitAsync(NotificationTimeout, _cancellationToken);
        await command.Inbox.AddFlagsAsync(uids[0], MessageFlags.Flagged, true, _cancellationToken);
        await signal.WaitAsync(NotificationTimeout, _cancellationToken);
        await command.Inbox.AddFlagsAsync(uids[1], MessageFlags.Deleted, true, _cancellationToken);
        await signal.WaitAsync(NotificationTimeout, _cancellationToken);
        await command.Inbox.ExpungeAsync([uids[1]], _cancellationToken);
        await signal.WaitAsync(NotificationTimeout, _cancellationToken);
        bool countChangedWhileIdle = await signal.WaitAsync(TimeSpan.FromSeconds(2), _cancellationToken);
        await done.CancelAsync();
        await idle;

        // 處理常式在 IDLE 進行中、於讀取回應的執行緒上執行；未啟用 QRESYNC 時，主動送來的 FETCH 不帶 UID，只有序號。
        // 刪除造成的 CountChanged 延到命令結束（送出 DONE 之後）才觸發；IDLE 中要靠 MessageExpunged 得知刪除
        Assert.False(countChangedWhileIdle);
        Assert.Equal(
            [
                "count 3 idle=True",
                "flags index=0 uid=none Flagged, Recent modseq=True",
                "flags index=1 uid=none Deleted, Recent modseq=True",
                "expunged index=1",
                "count 2 idle=False",
            ],
            events);
        Assert.Contains("DONE", proxy.Transcript.Entries.Where(e => e.Direction == TranscriptDirection.ClientToServer).Select(e => e.Text));
        Assert.True(idler.IsConnected);
        await idler.NoOpAsync(_cancellationToken);

        void Record(string text)
        {
            lock (events)
            {
                events.Add(text);
            }

            signal.Release();
        }
    }

    [Fact]
    public async Task With_qresync_enabled_unsolicited_flag_updates_carry_the_uid()
    {
        ImapTestAccount account = fixture.CreateAccount();
        IReadOnlyList<UniqueId> uids = await account.SeedAsync("INBOX", 2, _cancellationToken);
        using ImapClient idler = await account.ConnectAsync(_cancellationToken);
        using ImapClient command = await account.ConnectAsync(_cancellationToken);
        await idler.EnableAsync(ImapFeatures.QuickResync, _cancellationToken);
        await idler.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);
        var changed = new TaskCompletionSource<MessageFlagsChangedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        idler.Inbox.MessageFlagsChanged += (_, e) => changed.TrySetResult(e);
        using var done = new CancellationTokenSource();
        Task idle = idler.IdleAsync(done.Token, _cancellationToken);

        await command.Inbox.OpenAsync(FolderAccess.ReadWrite, _cancellationToken);
        await command.Inbox.AddFlagsAsync(uids[1], MessageFlags.Seen, true, _cancellationToken);
        MessageFlagsChangedEventArgs args = await changed.Task.WaitAsync(NotificationTimeout, _cancellationToken);
        await done.CancelAsync();
        await idle;

        Assert.Equal(uids[1], args.UniqueId);
        Assert.Equal(1, args.Index);
    }

    [Fact]
    public async Task Idle_session_returns_one_batch_in_server_order_and_leaves_the_client_free()
    {
        ImapTestAccount account = fixture.CreateAccount();
        IReadOnlyList<UniqueId> uids = await account.SeedAsync("INBOX", 2, _cancellationToken);
        using ImapClient idler = await account.ConnectAsync(_cancellationToken);
        using ImapClient command = await account.ConnectAsync(_cancellationToken);
        await idler.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);
        await command.Inbox.OpenAsync(FolderAccess.ReadWrite, _cancellationToken);
        ImapIdleSession session = idler.CreateIdleSession(new ImapIdleOptions { CoalesceDelay = TimeSpan.FromMilliseconds(500) });

        Task<ImapIdleChanges> wait = session.WaitForChangesAsync(_cancellationToken);
        await command.Inbox.AddFlagsAsync(uids[0], MessageFlags.Seen, true, _cancellationToken);
        await command.Inbox.AppendAsync(new TestMessageBuilder(31).Build().ToAppendRequest(), _cancellationToken);
        ImapIdleChanges changes = await wait.WaitAsync(NotificationTimeout, _cancellationToken);

        Assert.True(changes.MessagesArrived);
        Assert.Contains(changes.Events, e => e is MessageChangedIdleEvent { Message.Index: 0, Message.Flags: MessageFlags.Seen | MessageFlags.Recent });
        CountChangedIdleEvent count = Assert.Single(changes.Events.OfType<CountChangedIdleEvent>());
        Assert.Equal((2, 3), (count.PreviousCount, count.Count));
        Assert.False(idler.IsIdle);
        IList<IMessageSummary> fresh = await idler.Inbox.FetchAsync(count.PreviousCount, -1, MessageSummaryItems.UniqueId, _cancellationToken);
        Assert.Equal([new UniqueId(3)], fresh.Select(s => s.UniqueId));
    }

    [Fact]
    public async Task Cancelling_idle_through_the_cancellation_token_drops_the_connection()
    {
        await using FaultProxy proxy = fixture.StartProxy();
        using ImapClient client = await fixture.CreateAccount().ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);
        using var done = new CancellationTokenSource();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(_cancellationToken);

        Task idle = client.IdleAsync(done.Token, cancel.Token);
        await WaitUntilAsync(() => client.IsIdle);
        await cancel.CancelAsync();

        // 取消 token 不會送出 DONE，而是中斷連線；只有 done token 能正常結束 IDLE
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => idle);
        Assert.False(client.IsConnected);
        Assert.DoesNotContain("DONE", proxy.Transcript.Entries.Select(e => e.Text));
    }

    [Fact]
    public async Task Cancelling_an_idle_session_ends_idle_with_done_and_keeps_the_connection()
    {
        await using FaultProxy proxy = fixture.StartProxy();
        using ImapClient client = await fixture.CreateAccount().ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(_cancellationToken);

        Task<ImapIdleChanges> wait = client.CreateIdleSession().WaitForChangesAsync(cancel.Token);
        await WaitUntilAsync(() => client.IsIdle);
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait);
        Assert.True(client.IsConnected);
        Assert.Contains("DONE", proxy.Transcript.Entries.Select(e => e.Text));
        await client.NoOpAsync(_cancellationToken);
    }

    [Fact]
    public async Task Connection_cut_during_idle_ends_idle_at_once_with_a_protocol_exception()
    {
        await using FaultProxy proxy = fixture.StartProxy();
        ProxyRule cut = proxy.AddRule(new ProxyRule("IDLE", ProxyAction.CutAfterReplyLines(1)));
        using ImapClient client = await fixture.CreateAccount().ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);
        using var done = new CancellationTokenSource();

        Task idle = client.IdleAsync(done.Token, _cancellationToken);
        await cut.Fired.WaitAsync(_cancellationToken);

        ImapProtocolException exception = await Assert.ThrowsAsync<ImapProtocolException>(() => idle.WaitAsync(NotificationTimeout, _cancellationToken));
        Assert.Equal(ProtocolErrorType.UnexpectedDisconnect, exception.ErrorType);
        Assert.False(client.IsConnected);
    }

    [Fact]
    public async Task Quiet_idle_is_not_subject_to_the_client_timeout()
    {
        using ImapClient client = await fixture.CreateAccount().ConnectAsync(_cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);
        client.Timeout = 500;
        using var done = new CancellationTokenSource();

        Task idle = client.IdleAsync(done.Token, _cancellationToken);
        await Task.Delay(TimeSpan.FromMilliseconds(1500), _cancellationToken);

        // 等待通知時 Timeout 不適用：伺服器靜默三倍 Timeout 的時間，IDLE 仍然正常
        Assert.False(idle.IsCompleted);
        Assert.True(client.IsIdle);
        await done.CancelAsync();
        await idle;
        Assert.True(client.IsConnected);
    }

    [Fact]
    public async Task Stalled_connection_during_idle_goes_unnoticed_and_done_waits_until_the_cancellation_token_aborts()
    {
        await using FaultProxy proxy = fixture.StartProxy();
        ProxyRule stall = proxy.AddRule(new ProxyRule("IDLE", ProxyAction.StallAfterReplyLines(1)));
        using ImapClient client = await fixture.CreateAccount().ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);
        client.Timeout = 500;
        using var done = new CancellationTokenSource();
        using var abort = CancellationTokenSource.CreateLinkedTokenSource(_cancellationToken);

        Task idle = client.IdleAsync(done.Token, abort.Token);
        await stall.Fired.WaitAsync(_cancellationToken);
        await Task.Delay(TimeSpan.FromMilliseconds(1000), _cancellationToken);
        bool completedWhileIdle = idle.IsCompleted;
        await done.CancelAsync();
        await Task.Delay(TimeSpan.FromMilliseconds(1500), _cancellationToken);
        bool completedAfterDone = idle.IsCompleted;

        // 「+ idling」之後連線不再有任何資料往來：IDLE 期間察覺不到；送出 DONE 之後等待 tagged 回應也不套用 Timeout，
        // 只能由呼叫端自己的看門狗取消 cancellation token（或中斷連線）才會結束
        Assert.False(completedWhileIdle);
        Assert.False(completedAfterDone);
        Assert.True(client.IsConnected);
        await abort.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => idle.WaitAsync(NotificationTimeout, _cancellationToken));
        Assert.False(client.IsConnected);
    }

    [Fact]
    public async Task Cancelled_idle_session_on_a_stalled_connection_does_not_complete_until_the_client_is_disconnected()
    {
        await using FaultProxy proxy = fixture.StartProxy();
        ProxyRule stall = proxy.AddRule(new ProxyRule("IDLE", ProxyAction.StallAfterReplyLines(1)));
        using ImapClient client = await fixture.CreateAccount().ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);
        client.Timeout = 500;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(_cancellationToken);

        Task<ImapIdleChanges> wait = client.CreateIdleSession().WaitForChangesAsync(cancel.Token);
        await stall.Fired.WaitAsync(_cancellationToken);
        await WaitUntilAsync(() => client.IsIdle);
        await cancel.CancelAsync();
        Task settled = await Task.WhenAny(wait, Task.Delay(TimeSpan.FromSeconds(1), _cancellationToken));
        await client.DisconnectAsync(false, _cancellationToken);

        // 與 IdleAsync 不同：取消 ImapIdleSession 的等待只會送出 DONE 並等待永遠不會來的回應，不會中斷連線，
        // 也不套用 Timeout。看門狗必須另外中斷連線；中斷之後這個工作何時結束並不確定（實測有時不會結束），只能放棄它
        Assert.NotSame(wait, settled);
        Assert.False(client.IsConnected);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Idle_with_a_done_deadline_and_a_later_abort_deadline_ends_normally_or_drops_a_stalled_connection(bool stalled)
    {
        await using FaultProxy proxy = fixture.StartProxy();
        if (stalled)
        {
            proxy.AddRule(new ProxyRule("IDLE", ProxyAction.StallAfterReplyLines(1)));
        }

        using ImapClient client = await fixture.CreateAccount().ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);

        // 看門狗：done 到期時正常送出 DONE 重新整理 IDLE；abort 稍晚到期，代表 DONE 之後一直沒有回應，連線已失效
        using var done = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        using var abort = CancellationTokenSource.CreateLinkedTokenSource(_cancellationToken);
        abort.CancelAfter(TimeSpan.FromMilliseconds(1300));
        Exception? exception = await Record.ExceptionAsync(() => client.IdleAsync(done.Token, abort.Token).WaitAsync(NotificationTimeout, _cancellationToken));

        if (stalled)
        {
            Assert.IsAssignableFrom<OperationCanceledException>(exception);
            Assert.False(client.IsConnected);
        }
        else
        {
            Assert.Null(exception);
            Assert.True(client.IsConnected);
        }
    }

    [Fact]
    public async Task Idle_session_reissues_idle_after_the_refresh_interval()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await using FaultProxy proxy = fixture.StartProxy();
        using ImapClient idler = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        using ImapClient command = await account.ConnectAsync(_cancellationToken);
        await idler.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);
        ImapIdleSession session = idler.CreateIdleSession(new ImapIdleOptions { RefreshInterval = TimeSpan.FromMilliseconds(400) });

        Task<ImapIdleChanges> wait = session.WaitForChangesAsync(_cancellationToken);
        await Task.Delay(TimeSpan.FromMilliseconds(1100), _cancellationToken);
        await command.Inbox.AppendAsync(new TestMessageBuilder(32).Build().ToAppendRequest(), _cancellationToken);
        ImapIdleChanges changes = await wait.WaitAsync(NotificationTimeout, _cancellationToken);

        Assert.True(changes.MessagesArrived);
        Assert.True(proxy.Transcript.ClientCommands(1).Count(c => c == "IDLE") >= 3, string.Join(", ", proxy.Transcript.ClientCommands(1)));
    }

    [Fact]
    public void Idle_options_reject_non_positive_intervals_but_allow_more_than_29_minutes()
    {
        Assert.Equal(TimeSpan.FromMinutes(9), ImapIdleOptions.DefaultRefreshInterval);
        Assert.Equal(TimeSpan.FromMinutes(1), ImapIdleOptions.DefaultPollInterval);
        Assert.Equal(TimeSpan.FromMilliseconds(250), ImapIdleOptions.DefaultCoalesceDelay);
        Assert.Throws<ArgumentOutOfRangeException>(() => new ImapIdleOptions { RefreshInterval = TimeSpan.Zero });

        // IDLE 的標準要求用戶端至少每 29 分鐘重送一次，MailKit 並不檢查；設定值必須自行保持在安全範圍內
        var tooLong = new ImapIdleOptions { RefreshInterval = TimeSpan.FromMinutes(30) };
        Assert.Equal(TimeSpan.FromMinutes(30), tooLong.RefreshInterval);
    }

    [Fact]
    public async Task Idle_session_polls_with_noop_when_idle_is_not_advertised()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await using FaultProxy proxy = fixture.StartProxy();
        proxy.HideCapabilities("IDLE");
        using ImapClient poller = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        using ImapClient command = await account.ConnectAsync(_cancellationToken);
        await poller.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);
        ImapIdleSession session = poller.CreateIdleSession(new ImapIdleOptions { PollInterval = TimeSpan.FromMilliseconds(200) });

        Task<ImapIdleChanges> wait = session.WaitForChangesAsync(_cancellationToken);
        await command.Inbox.AppendAsync(new TestMessageBuilder(33).Build().ToAppendRequest(), _cancellationToken);
        ImapIdleChanges changes = await wait.WaitAsync(NotificationTimeout, _cancellationToken);

        Assert.True(changes.MessagesArrived);
        Assert.DoesNotContain("IDLE", proxy.Transcript.ClientCommands(1));
        Assert.Contains("NOOP", proxy.Transcript.ClientCommands(1));
    }

    [Fact]
    public async Task Commands_on_an_idling_client_throw_until_idle_is_ended()
    {
        using ImapClient client = await fixture.CreateAccount().ConnectAsync(_cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);
        using var done = new CancellationTokenSource();

        Task idle = client.IdleAsync(done.Token, _cancellationToken);
        await WaitUntilAsync(() => client.IsIdle);
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.NoOpAsync(_cancellationToken));
        await done.CancelAsync();
        await idle;

        await client.NoOpAsync(_cancellationToken);
        Assert.False(client.IsIdle);
    }

    private async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_cancellationToken);
        timeout.CancelAfter(NotificationTimeout);
        while (!condition())
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20), timeout.Token);
        }
    }
}
