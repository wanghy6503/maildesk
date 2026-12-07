using Dapper;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Sync;
using MailDesk.Infrastructure.Tests.Storage.Core;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Restore;

/// <summary>
/// 同步的閘門：還原後的暫停中監督者不啟動任何執行者（新增、啟用、重新登入與重試都一樣），啟用的帳號顯示「還原後暫停」；
/// 解除時每個啟用的帳號各啟動一次。不是由還原建立的設定檔照常啟動。
/// </summary>
public sealed class SyncSupervisorRestoreGateTests : IDisposable
{
    private readonly MailFixture _fixture = new();
    private readonly ManualTimeProvider _time = new(MailFixture.Start);
    private readonly Lock _gate = new();
    private readonly List<IdleActor> _actors = [];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task While_held_no_actor_starts_and_every_enabled_account_reports_the_hold()
    {
        AccountId enabled = await _fixture.AddAccountAsync("enabled@example.com");
        AccountId disabled = await _fixture.AddAccountAsync("disabled@example.com");
        _fixture.Connection.Execute("UPDATE account SET enabled = 0 WHERE id = @id", new { id = disabled.Value });
        var hold = new TestRestoreHold();
        await using MailSyncSupervisor supervisor = Supervisor(hold);

        await supervisor.StartAsync(Token);
        AccountId added = await _fixture.AddAccountAsync("added@example.com");
        await supervisor.StartAccountAsync(added, Token);
        supervisor.SettingsChanged(enabled);
        supervisor.Retry(enabled);
        supervisor.SyncNow(enabled);
        await Task.Delay(200, Token);

        Assert.Empty(Actors());
        Assert.Equal(AccountSyncState.RestoreHeld, supervisor.StatusOf(enabled)?.State);
        Assert.Equal(AccountSyncState.RestoreHeld, supervisor.StatusOf(added)?.State);
        Assert.Equal(AccountSyncState.Disabled, supervisor.StatusOf(disabled)?.State);
        MailErrorException command = await Assert.ThrowsAsync<MailErrorException>(() => supervisor.RunFolderCommandAsync(enabled, (_, _) => Task.FromResult(0), Token));
        Assert.Equal(MailErrorReason.Unreachable, command.Error.Reason);
    }

    [Fact]
    public async Task Releasing_starts_every_enabled_account_once_and_replaces_the_hold_status()
    {
        AccountId first = await _fixture.AddAccountAsync("first@example.com");
        AccountId second = await _fixture.AddAccountAsync("second@example.com");
        AccountId disabled = await _fixture.AddAccountAsync("disabled@example.com");
        _fixture.Connection.Execute("UPDATE account SET enabled = 0 WHERE id = @id", new { id = disabled.Value });
        var hold = new TestRestoreHold();
        await using MailSyncSupervisor supervisor = Supervisor(hold);
        var published = new List<AccountSyncStatus>();
        using IDisposable subscription = supervisor.Subscribe(status =>
        {
            lock (published)
            {
                published.Add(status);
            }
        });
        await supervisor.StartAsync(Token);

        hold.Release(_time.GetUtcNow());
        await WaitUntilAsync(() => Actors().Count == 2, "both enabled accounts to start");
        await supervisor.StartAccountAsync(first, Token);
        await Task.Delay(100, Token);

        Assert.Equal([first, second], Actors().Select(actor => actor.Account).OrderBy(account => account.Value).ToArray());
        Assert.Equal(AccountSyncState.Disabled, supervisor.StatusOf(disabled)?.State);
        lock (published)
        {
            foreach (AccountId account in (AccountId[])[first, second])
            {
                AccountSyncState[] states = [.. published.Where(status => status.Account == account).Select(status => status.State)];
                Assert.Equal([AccountSyncState.RestoreHeld, AccountSyncState.Connecting], states);
            }
        }
    }

    [Fact]
    public async Task A_profile_that_was_not_restored_starts_its_accounts_as_before()
    {
        AccountId account = await _fixture.AddAccountAsync();
        await using MailSyncSupervisor supervisor = Supervisor(new TestRestoreHold(held: false));

        await supervisor.StartAsync(Token);
        await WaitUntilAsync(() => Actors().Count == 1, "the account to start");

        Assert.Equal(account, Actors()[0].Account);
        Assert.NotEqual(AccountSyncState.RestoreHeld, supervisor.StatusOf(account)?.State);
    }

    [Fact]
    public async Task Stopping_the_supervisor_stops_listening_for_the_release()
    {
        await _fixture.AddAccountAsync();
        var hold = new TestRestoreHold();
        MailSyncSupervisor supervisor = Supervisor(hold);
        await supervisor.StartAsync(Token);
        Assert.Equal(1, hold.Subscribers);

        await supervisor.DisposeAsync();
        hold.Release(_time.GetUtcNow());
        await Task.Delay(100, Token);

        Assert.Equal(0, hold.Subscribers);
        Assert.Empty(Actors());
    }

    private MailSyncSupervisor Supervisor(TestRestoreHold hold) =>
        new(
            _fixture.Storage,
            (account, publish) =>
            {
                lock (_gate)
                {
                    var actor = new IdleActor(account);
                    _actors.Add(actor);
                    return actor;
                }
            },
            new NoNetworkChanges(),
            _time,
            NullLogger<MailSyncSupervisor>.Instance,
            hold);

    private List<IdleActor> Actors()
    {
        lock (_gate)
        {
            return [.. _actors];
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string description)
    {
        DateTime deadline = DateTime.UtcNow + StorageScratch.Timeout;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"Timed out waiting for {description}.");
            await Task.Delay(10, Token);
        }
    }

    /// <summary>只等待停止的執行者：測試只看它有沒有被建立與啟動。</summary>
    private sealed class IdleActor(AccountId account) : IAccountSyncActor
    {
        public AccountId Account => account;

        public async Task RunAsync(CancellationToken stopToken)
        {
            try
            {
                await Task.Delay(Timeout.Infinite, stopToken);
            }
            catch (OperationCanceledException)
            {
                // 停止
            }
        }

        public void SyncNow()
        {
        }

        public void Retry()
        {
        }

        public void SettingsChanged()
        {
        }

        public void ConnectionsMayBeStale()
        {
        }

        public void OutgoingAuthenticationFailed(MailError failure)
        {
        }

        public void WakeOutbound()
        {
        }

        public Task<T> RunDownloadAsync<T>(DownloadPriority priority, Func<ImapSession, CancellationToken, Task<T>> work, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<T> RunFolderCommandAsync<T>(Func<ImapSession, CancellationToken, Task<T>> command, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class NoNetworkChanges : INetworkAvailability
    {
        public bool IsAvailable => true;

        public IDisposable Subscribe(Action<bool> changed) => new Nothing();

        private sealed class Nothing : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }
}
