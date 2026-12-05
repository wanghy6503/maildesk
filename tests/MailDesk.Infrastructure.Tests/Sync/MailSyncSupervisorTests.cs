using Dapper;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Sync;
using MailDesk.Infrastructure.Tests.Storage.Core;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Sync;

/// <summary>監督者：啟動啟用的帳號、停用與移除、控制要求的轉交，以及執行者擲出未預期例外後的重新啟動間隔。</summary>
public sealed class MailSyncSupervisorTests : IDisposable
{
    private readonly MailFixture _fixture = new();
    private readonly ManualTimeProvider _time = new(MailFixture.Start);
    private readonly FakeNetwork _network = new();
    private readonly Lock _gate = new();
    private readonly List<FakeActor> _actors = [];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task Start_runs_an_actor_for_each_enabled_account_and_reports_disabled_accounts()
    {
        AccountId enabled = await _fixture.AddAccountAsync("enabled@example.com");
        AccountId disabled = await _fixture.AddAccountAsync("disabled@example.com");
        _fixture.Connection.Execute("UPDATE account SET enabled = 0 WHERE id = @id", new { id = disabled.Value });
        await using MailSyncSupervisor supervisor = Supervisor(_ => ActorBehavior.RunUntilStopped);

        await supervisor.StartAsync(Token);
        FakeActor actor = await ActorAsync(0);

        Assert.Equal(enabled, actor.Account);
        Assert.Equal(AccountSyncState.Disabled, supervisor.StatusOf(disabled)?.State);
        Assert.Equal(AccountSyncState.Connecting, supervisor.StatusOf(enabled)?.State);
        Assert.Single(Actors());
    }

    [Fact]
    public async Task A_crashing_actor_is_restarted_after_one_five_and_thirty_minutes_and_then_every_thirty_minutes()
    {
        AccountId account = await _fixture.AddAccountAsync();
        await using MailSyncSupervisor supervisor = Supervisor(_ => ActorBehavior.Crash);
        await supervisor.StartAsync(Token);

        TimeSpan[] waits = [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(30)];
        for (int index = 0; index < waits.Length; index++)
        {
            await ActorAsync(index);
            AccountSyncStatus status = await StatusAsync(supervisor, account, s => s.State == AccountSyncState.Offline && s.NextAttemptAt == _time.GetUtcNow() + waits[index]);
            Assert.Null(status.Error);

            // 間隔到期之前不重新啟動
            _time.Advance(waits[index] - TimeSpan.FromSeconds(1));
            await Task.Delay(50, Token);
            Assert.Equal(index + 1, Actors().Count);
            _time.Advance(TimeSpan.FromSeconds(1));
        }

        await ActorAsync(waits.Length);
    }

    [Fact]
    public async Task Completing_a_full_round_resets_the_restart_interval()
    {
        AccountId account = await _fixture.AddAccountAsync();
        await using MailSyncSupervisor supervisor = Supervisor(index => index == 1 ? ActorBehavior.CompleteRoundThenCrash : ActorBehavior.Crash);
        await supervisor.StartAsync(Token);

        await ActorAsync(0);
        await StatusAsync(supervisor, account, s => s.NextAttemptAt == _time.GetUtcNow() + TimeSpan.FromMinutes(1));
        _time.Advance(TimeSpan.FromMinutes(1));

        await ActorAsync(1);
        await StatusAsync(supervisor, account, s => s.State == AccountSyncState.Offline && s.NextAttemptAt == _time.GetUtcNow() + TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task Disabling_stops_the_actor_and_reports_disabled_and_removing_forgets_the_account()
    {
        AccountId account = await _fixture.AddAccountAsync();
        await using MailSyncSupervisor supervisor = Supervisor(_ => ActorBehavior.RunUntilStopped);
        await supervisor.StartAsync(Token);
        FakeActor first = await ActorAsync(0);

        await supervisor.StopAccountAsync(account, AccountStopReason.Disabled, Token);
        Assert.True(first.Stopped);
        Assert.Equal(AccountSyncState.Disabled, supervisor.StatusOf(account)?.State);

        await supervisor.StartAccountAsync(account, Token);
        FakeActor second = await ActorAsync(1);
        await supervisor.StartAccountAsync(account, Token);
        Assert.Equal(2, Actors().Count);

        await supervisor.StopAccountAsync(account, AccountStopReason.Removed, Token);
        Assert.True(second.Stopped);
        Assert.Null(supervisor.StatusOf(account));
    }

    [Fact]
    public async Task Control_requests_reach_the_running_actor_and_network_recovery_and_resume_mark_connections_stale()
    {
        AccountId account = await _fixture.AddAccountAsync();
        await using MailSyncSupervisor supervisor = Supervisor(_ => ActorBehavior.RunUntilStopped);
        await supervisor.StartAsync(Token);
        FakeActor actor = await ActorAsync(0);

        supervisor.SyncNow(account);
        supervisor.Retry(account);
        supervisor.SettingsChanged(account);
        supervisor.SystemResumed();
        _network.Raise(available: false);
        _network.Raise(available: true);
        supervisor.WakeOutbound(account);
        supervisor.WakeOutbound(new AccountId(999));

        Assert.Equal(["SyncNow", "Retry", "SettingsChanged", "Stale", "Stale", "WakeOutbound"], actor.Requests);
        Assert.Equal(42, await supervisor.RunDownloadAsync(account, DownloadPriority.Interactive, (_, _) => Task.FromResult(42), Token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => supervisor.RunDownloadAsync(new AccountId(999), DownloadPriority.Prefetch, (_, _) => Task.FromResult(0), Token));
    }

    /// <summary>資料夾命令由帳號的執行者執行；帳號沒有在同步時命令不送出，以無法連線結束。</summary>
    [Fact]
    public async Task A_folder_command_reaches_the_actor_of_its_account_and_fails_unsent_without_one()
    {
        AccountId account = await _fixture.AddAccountAsync();
        await using MailSyncSupervisor supervisor = Supervisor(_ => ActorBehavior.RunUntilStopped);
        await supervisor.StartAsync(Token);
        await ActorAsync(0);

        Assert.Equal(7, await supervisor.RunFolderCommandAsync(account, (_, _) => Task.FromResult(7), Token));
        MailErrorException failure = await Assert.ThrowsAsync<MailErrorException>(() =>
            supervisor.RunFolderCommandAsync(new AccountId(999), (_, _) => Task.FromResult(0), Token));
        Assert.Equal(MailErrorReason.Unreachable, failure.Error.Reason);
    }

    [Fact]
    public async Task A_throwing_status_handler_does_not_keep_other_handlers_from_the_status()
    {
        AccountId account = await _fixture.AddAccountAsync();
        await using MailSyncSupervisor supervisor = Supervisor(_ => ActorBehavior.Crash);
        var received = new List<AccountSyncState>();
        using IDisposable failing = supervisor.Subscribe(_ => throw new InvalidOperationException("handler failure"));
        using IDisposable recording = supervisor.Subscribe(status =>
        {
            lock (received)
            {
                received.Add(status.State);
            }
        });

        await supervisor.StartAsync(Token);
        await StatusAsync(supervisor, account, s => s.State == AccountSyncState.Offline);

        lock (received)
        {
            Assert.Contains(AccountSyncState.Offline, received);
        }
    }

    private MailSyncSupervisor Supervisor(Func<int, ActorBehavior> behaviors) =>
        new(
            _fixture.Storage,
            (account, publish) =>
            {
                lock (_gate)
                {
                    var actor = new FakeActor(account, publish, behaviors(_actors.Count), _time);
                    _actors.Add(actor);
                    return actor;
                }
            },
            _network,
            _time,
            NullLogger<MailSyncSupervisor>.Instance);

    private List<FakeActor> Actors()
    {
        lock (_gate)
        {
            return [.. _actors];
        }
    }

    private async Task<FakeActor> ActorAsync(int index)
    {
        await WaitUntilAsync(() => Actors().Count > index && Actors()[index].Started, $"actor {index} was not started");
        return Actors()[index];
    }

    private static async Task<AccountSyncStatus> StatusAsync(MailSyncSupervisor supervisor, AccountId account, Func<AccountSyncStatus, bool> condition)
    {
        await WaitUntilAsync(() => supervisor.StatusOf(account) is { } status && condition(status), "the expected status was not published");
        return supervisor.StatusOf(account)!;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string failure)
    {
        DateTime deadline = DateTime.UtcNow + StorageScratch.Timeout;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, failure);
            await Task.Delay(10, Token);
        }
    }

    private enum ActorBehavior
    {
        RunUntilStopped,
        Crash,
        CompleteRoundThenCrash,
    }

    private sealed class FakeActor(AccountId account, Action<AccountSyncStatus> publish, ActorBehavior behavior, TimeProvider time) : IAccountSyncActor
    {
        private readonly Lock _gate = new();
        private readonly List<string> _requests = [];

        public AccountId Account => account;

        public bool Started { get; private set; }

        public bool Stopped { get; private set; }

        public IReadOnlyList<string> Requests
        {
            get
            {
                lock (_gate)
                {
                    return [.. _requests];
                }
            }
        }

        public async Task RunAsync(CancellationToken stopToken)
        {
            publish(new AccountSyncStatus { Account = account, State = AccountSyncState.Connecting });
            Started = true;
            switch (behavior)
            {
                case ActorBehavior.Crash:
                    throw new InvalidOperationException("An unexpected failure.");
                case ActorBehavior.CompleteRoundThenCrash:
                    publish(new AccountSyncStatus { Account = account, State = AccountSyncState.Synced, LastFullRoundCompletedAt = time.GetUtcNow() });
                    throw new InvalidOperationException("An unexpected failure after a round.");
            }

            try
            {
                await Task.Delay(Timeout.Infinite, stopToken);
            }
            catch (OperationCanceledException)
            {
                Stopped = true;
            }
        }

        public void SyncNow() => Record("SyncNow");

        public void Retry() => Record("Retry");

        public void SettingsChanged() => Record("SettingsChanged");

        public void ConnectionsMayBeStale() => Record("Stale");

        public void OutgoingAuthenticationFailed(MailError failure) => Record("OutgoingAuthenticationFailed");

        public void WakeOutbound() => Record("WakeOutbound");

        public Task<T> RunDownloadAsync<T>(DownloadPriority priority, Func<ImapSession, CancellationToken, Task<T>> work, CancellationToken cancellationToken) =>
            work(null!, cancellationToken);

        public Task<T> RunFolderCommandAsync<T>(Func<ImapSession, CancellationToken, Task<T>> command, CancellationToken cancellationToken) =>
            command(null!, cancellationToken);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private void Record(string request)
        {
            lock (_gate)
            {
                _requests.Add(request);
            }
        }
    }

    private sealed class FakeNetwork : INetworkAvailability
    {
        private Action<bool>? _changed;

        public bool IsAvailable => true;

        public IDisposable Subscribe(Action<bool> changed)
        {
            _changed = changed;
            return new Unsubscribe(() => _changed = null);
        }

        public void Raise(bool available) => _changed?.Invoke(available);

        private sealed class Unsubscribe(Action action) : IDisposable
        {
            public void Dispose() => action();
        }
    }
}
