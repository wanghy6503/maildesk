using MailDesk.Core.Accounts;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Protocols;
using MailDesk.Infrastructure.Sync;
using MailDesk.Integration.Tests.MailKit;
using MailDesk.Integration.Tests.Mime;
using MailDesk.ProtocolTesting.Messages;
using MailDesk.ProtocolTesting.Proxy;

namespace MailDesk.Integration.Tests.Sync;

/// <summary>
/// 同步執行者的連線：IDLE 的通知與命令連線的序列化、IDLE 與命令連線的停滯、抓取途中斷線、驗證失敗的重試，
/// 以及伺服器因連線數上限拒絕 IDLE 連線時改為輪詢。
/// </summary>
[Collection(nameof(ProcessWideMimeSettings))]
public sealed class SyncActorConnectionTests(DovecotFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task New_mail_during_idle_triggers_a_quick_sync_and_user_syncs_and_idle_notifications_run_one_at_a_time_on_the_command_connection()
    {
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture);
        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(5, firstSeed: 1), _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();
        await harness.WaitUntilAsync(() => Task.FromResult(harness.IdleConnections().Count > 0), "the IDLE connection");

        // 其他用戶端的新信：IDLE 通知去抖動之後在命令連線上做一次快速同步，不必等完整一輪的排程
        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(1, firstSeed: 100), _cancellationToken);
        await harness.WaitUntilAsync(async () => await harness.MessageIdOfAsync("seed-100@example.com") is not null, "the new mail seen through IDLE");
        Assert.Contains(harness.Statuses, status => status.Activity is { Pass: SyncPass.Quick });

        // IDLE 期間使用者的立即同步與 IDLE 通知同時到達
        Task seeding = harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(3, firstSeed: 200), _cancellationToken);
        harness.Actor!.SyncNow();
        await seeding;
        await harness.WaitUntilAsync(
            async () => await harness.MessageIdOfAsync("seed-202@example.com") is not null,
            "the mail added while a user sync ran");
        await harness.SyncNowAsync();

        await harness.AssertConsistentAsync();
        harness.AssertOnlyReadCommands();

        // IDLE 連線只發出通知；所有抓取與搜尋都在同一條命令連線上依序執行
        int idle = Assert.Single(harness.IdleConnections());
        IReadOnlyList<int> fetching = harness.ConnectionsWith(command => command.StartsWith("UID FETCH", StringComparison.Ordinal) || command.StartsWith("UID SEARCH", StringComparison.Ordinal));
        Assert.DoesNotContain(idle, fetching);
        Assert.Single(fetching);
        Assert.All(harness.Statuses, status => Assert.Contains(status.State, new[] { AccountSyncState.Connecting, AccountSyncState.Syncing, AccountSyncState.Synced }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Without_idle_or_when_the_idle_connection_is_refused_for_the_connection_limit_the_inbox_is_polled_without_an_account_error(bool refuseIdleConnection)
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture, time: clock, hideCapabilities: refuseIdleConnection ? null : ["IDLE"]);
        if (refuseIdleConnection)
        {
            harness.Sessions.Refuse(ImapConnectionPurpose.Idle);
        }

        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(3, firstSeed: 1), _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();
        if (refuseIdleConnection)
        {
            await harness.WaitUntilAsync(() => Task.FromResult(harness.Sessions.Attempts(ImapConnectionPurpose.Idle) > 0), "the refused IDLE connection");
        }

        DateTimeOffset since = clock.GetUtcNow();

        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(1, firstSeed: 100), _cancellationToken);
        await harness.WaitUntilAsync(async () => await harness.MessageIdOfAsync("seed-100@example.com") is not null, "the polled new mail", advance: TimeSpan.FromSeconds(10));

        // 輪詢的快速同步在完整一輪的 2 分鐘排程之前就看到新信；IDLE 被拒不是帳號的錯誤
        Assert.True(clock.GetUtcNow() - since < SyncRoundSchedule.FullRoundInterval, $"The poll took {clock.GetUtcNow() - since} of clock time.");
        Assert.Contains(harness.Statuses, status => status.Activity is { Pass: SyncPass.Quick });
        Assert.Empty(harness.IdleConnections());
        Assert.Equal(refuseIdleConnection ? 1 : 0, harness.Sessions.Attempts(ImapConnectionPurpose.Idle));
        Assert.DoesNotContain(harness.Statuses, status => status.State is AccountSyncState.Offline or AccountSyncState.NeedsAttention);
        await harness.AssertConsistentAsync();
        harness.AssertOnlyReadCommands();
    }

    [Fact]
    public async Task A_connection_cut_in_the_middle_of_a_fetch_keeps_what_was_received_and_the_actor_reconnects_after_its_backoff()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture, time: clock);
        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(300, firstSeed: 1), _cancellationToken);
        ProxyRule cut = harness.Proxy.AddRule(new ProxyRule(
            command => command.StartsWith("UID FETCH", StringComparison.Ordinal) && command.Contains("BODYSTRUCTURE", StringComparison.Ordinal),
            ProxyAction.CutAfterReplyLines(40)));

        harness.StartActor();
        await cut.Fired;
        AccountSyncStatus offline = await harness.WaitForAsync(status => status.State == AccountSyncState.Offline, "offline after the cut");

        Assert.Equal(MailErrorCategory.Network, offline.Error?.Category);
        Assert.Equal(clock.GetUtcNow() + SyncBackoff.Account(1, 0.5), offline.NextAttemptAt);
        long written = (await harness.QueryAsync<long>("SELECT count(*) FROM placement")).Single();
        Assert.InRange(written, 1, 299);

        clock.Advance(TimeSpan.FromMinutes(5));
        await harness.WaitForAsync(status => status.State == AccountSyncState.Synced && status.LastFullRoundCompletedAt is not null, "the sync after reconnecting");
        await harness.AssertConsistentAsync();
        harness.AssertOnlyReadCommands();
        Assert.Equal(2, harness.Sessions.Attempts(ImapConnectionPurpose.Command));
    }

    [Fact]
    public async Task Without_a_network_the_actor_waits_offline_and_reconnects_at_once_when_the_network_returns()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture, time: clock);
        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(20, firstSeed: 1), _cancellationToken);
        ProxyRule cut = harness.Proxy.AddRule(new ProxyRule(command => command.StartsWith("UID FETCH", StringComparison.Ordinal), ProxyAction.CutBeforeCommand));
        harness.Network.IsAvailable = false;

        harness.StartActor();
        await cut.Fired;
        AccountSyncStatus offline = await harness.WaitForAsync(status => status.State == AccountSyncState.Offline, "offline without a network");

        // 作業系統回報沒有網路時不重試，直到網路恢復
        Assert.Null(offline.NextAttemptAt);
        clock.Advance(TimeSpan.FromMinutes(30));
        await Task.Delay(200, _cancellationToken);
        Assert.Equal(1, harness.Sessions.Attempts(ImapConnectionPurpose.Command));

        harness.Network.IsAvailable = true;
        harness.Actor!.ConnectionsMayBeStale();
        await harness.WaitForAsync(status => status.State == AccountSyncState.Synced && status.LastFullRoundCompletedAt is not null, "the sync after the network returned");
        Assert.Equal(2, harness.Sessions.Attempts(ImapConnectionPurpose.Command));
        await harness.AssertConsistentAsync();
    }

    [Fact]
    public async Task A_user_retry_while_offline_skips_the_rest_of_the_backoff()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture, time: clock);
        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(5, firstSeed: 1), _cancellationToken);
        ProxyRule cut = harness.Proxy.AddRule(new ProxyRule(command => command.StartsWith("UID FETCH", StringComparison.Ordinal), ProxyAction.CutBeforeCommand));

        harness.StartActor();
        await cut.Fired;
        AccountSyncStatus offline = await harness.WaitForAsync(status => status.State == AccountSyncState.Offline, "offline after the cut");
        Assert.NotNull(offline.NextAttemptAt);

        harness.Actor!.Retry();
        await harness.WaitForAsync(status => status.State == AccountSyncState.Synced && status.LastFullRoundCompletedAt is not null, "the sync after the retry");
        Assert.True(clock.GetUtcNow() < offline.NextAttemptAt, "The retry should not wait for the backoff.");
        await harness.AssertConsistentAsync();
    }

    [Fact]
    public async Task The_first_command_on_a_connection_idle_for_over_a_minute_that_fails_is_redone_at_once_on_a_new_connection_without_going_offline()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture, time: clock);
        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(5, firstSeed: 1), _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();
        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(1, firstSeed: 100), _cancellationToken);

        // NAT 或伺服器切斷了閒置的連線：下一輪的第一個命令失敗
        ProxyRule cut = harness.Proxy.AddRule(new ProxyRule("STATUS", ProxyAction.CutBeforeCommand));
        clock.Advance(SyncRoundSchedule.FullRoundInterval + TimeSpan.FromSeconds(1));
        DateTimeOffset scheduled = clock.GetUtcNow();
        await cut.Fired;
        await harness.WaitForAsync(status => status.State == AccountSyncState.Synced && status.LastFullRoundCompletedAt >= scheduled, "the redone round");

        Assert.Equal(2, harness.Sessions.Attempts(ImapConnectionPurpose.Command));
        Assert.DoesNotContain(harness.Statuses, status => status.State == AccountSyncState.Offline);
        Assert.NotNull(await harness.MessageIdOfAsync("seed-100@example.com"));
        await harness.AssertConsistentAsync();
    }

    [Fact]
    public async Task Stopping_ends_idle_with_done_and_logs_out_every_connection()
    {
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture);
        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(2, firstSeed: 1), _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();
        await harness.WaitUntilAsync(() => Task.FromResult(harness.IdleConnections().Count > 0), "the IDLE connection");

        await harness.StopActorAsync();

        int idle = Assert.Single(harness.IdleConnections());
        int command = Assert.Single(harness.ConnectionsWith(c => c.StartsWith("UID FETCH", StringComparison.Ordinal)));
        Assert.Contains(harness.Proxy.Transcript.Entries, entry => entry.ConnectionId == idle && entry.Direction == TranscriptDirection.ClientToServer && entry.Text == "DONE");
        Assert.Equal("LOGOUT", harness.Proxy.Transcript.ClientCommands(idle)[^1]);
        Assert.Equal("LOGOUT", harness.Proxy.Transcript.ClientCommands(command)[^1]);
        harness.AssertOnlyReadCommands();
    }

    [Fact]
    public async Task A_stalled_command_connection_times_out_and_the_actor_reconnects_after_its_backoff()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture, time: clock, connection: new MailConnectionOptions { CommandTimeout = TimeSpan.FromSeconds(1) });
        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(20, firstSeed: 1), _cancellationToken);
        ProxyRule stall = harness.Proxy.AddRule(new ProxyRule(command => command.StartsWith("UID FETCH", StringComparison.Ordinal), ProxyAction.StallBeforeReply));

        harness.StartActor();
        await stall.Fired;
        AccountSyncStatus offline = await harness.WaitForAsync(status => status.State == AccountSyncState.Offline, "offline after the stall");
        Assert.Equal(MailErrorReason.TimedOut, offline.Error?.Reason);

        clock.Advance(TimeSpan.FromMinutes(5));
        await harness.WaitForAsync(status => status.State == AccountSyncState.Synced && status.LastFullRoundCompletedAt is not null, "the sync after reconnecting");
        await harness.AssertConsistentAsync();
        harness.AssertOnlyReadCommands();
    }

    [Fact]
    public async Task An_idle_whose_done_never_completes_is_dropped_by_the_watchdog_and_reconnected_without_changing_the_account_state()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var options = new MailConnectionOptions { IdleRefreshInterval = TimeSpan.FromMilliseconds(200), IdleDoneTimeout = TimeSpan.FromMilliseconds(300) };
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture, time: clock, connection: options);
        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(3, firstSeed: 1), _cancellationToken);
        ProxyRule stall = harness.Proxy.AddRule(new ProxyRule("IDLE", ProxyAction.StallAfterReplyLines(1)));

        harness.StartActor();
        await harness.WaitForSyncedAsync();
        await stall.Fired;

        // 看門狗在 DONE 之後中斷連線；IDLE 連線依退避（手動時鐘）重新連上
        await harness.WaitUntilAsync(
            () => Task.FromResult(harness.Sessions.Attempts(ImapConnectionPurpose.Idle) >= 2 && harness.IdleConnections().Count >= 2),
            "the IDLE connection to reconnect",
            advance: TimeSpan.FromSeconds(2));

        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(1, firstSeed: 100), _cancellationToken);
        await harness.WaitUntilAsync(
            async () => await harness.MessageIdOfAsync("seed-100@example.com") is not null,
            "the new mail seen through the new IDLE connection",
            advance: TimeSpan.FromMilliseconds(100));

        Assert.DoesNotContain(harness.Statuses, status => status.State is AccountSyncState.Offline or AccountSyncState.NeedsAttention);
        await harness.AssertConsistentAsync();
        harness.AssertOnlyReadCommands();
    }

    [Fact]
    public async Task A_rejected_password_is_retried_after_thirty_and_then_one_hundred_twenty_seconds_then_needs_reauthorization_and_recovers_once_fixed_and_retried()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture, time: clock);
        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(3, firstSeed: 1), _cancellationToken);
        harness.Credentials.UsePassword("a-wrong-password");
        harness.StartActor();

        AccountSyncStatus first = await harness.WaitForAsync(status => status.State == AccountSyncState.Offline, "the first rejection");
        Assert.Equal(MailErrorReason.CredentialRejected, first.Error?.Reason);
        Assert.Equal(clock.GetUtcNow() + TimeSpan.FromSeconds(30), first.NextAttemptAt);
        Assert.Equal(1, harness.Sessions.Attempts(ImapConnectionPurpose.Command));

        clock.Advance(TimeSpan.FromSeconds(29));
        await Task.Delay(200, _cancellationToken);
        Assert.Equal(1, harness.Sessions.Attempts(ImapConnectionPurpose.Command));

        clock.Advance(TimeSpan.FromSeconds(1));
        AccountSyncStatus second = await harness.WaitForAsync(
            status => status.State == AccountSyncState.Offline && status.NextAttemptAt == clock.GetUtcNow() + TimeSpan.FromSeconds(120),
            "the second rejection");
        Assert.Equal(2, harness.Sessions.Attempts(ImapConnectionPurpose.Command));
        Assert.Equal(MailErrorReason.CredentialRejected, second.Error?.Reason);

        clock.Advance(TimeSpan.FromSeconds(120));
        AccountSyncStatus blocked = await harness.WaitForAsync(status => status.State == AccountSyncState.NeedsReauthorization, "needs reauthorization");
        Assert.Equal(MailErrorReason.CredentialRejected, blocked.Error?.Reason);
        Assert.Equal(3, harness.Sessions.Attempts(ImapConnectionPurpose.Command));
        Assert.Equal(3, harness.Credentials.Rejections);

        // 不再自動重試，不會讓供應者鎖住帳號
        clock.Advance(TimeSpan.FromHours(1));
        await Task.Delay(200, _cancellationToken);
        Assert.Equal(3, harness.Sessions.Attempts(ImapConnectionPurpose.Command));

        harness.Credentials.UsePassword(harness.Account.Password);
        harness.Actor!.Retry();
        AccountSyncStatus synced = await harness.WaitForSyncedAsync();
        Assert.Null(synced.Error);
        await harness.AssertConsistentAsync();
        harness.AssertOnlyReadCommands();
    }
}
