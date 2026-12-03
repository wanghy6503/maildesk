using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Accounts;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Sync;
using MailDesk.Infrastructure.Tests.Storage.Core;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Sync;

/// <summary>
/// 啟動或啟用時的轉換：設定無法使用時需要設定，機密無法解密時需要重新授權，兩者都不連線；
/// 使用者修改設定或重新登入之後回到連線中。
/// </summary>
public sealed class AccountSyncActorStartupTests : IDisposable
{
    private readonly MailFixture _fixture = new();
    private readonly string _content = Path.Combine(Path.GetTempPath(), "maildesk-tests", Guid.NewGuid().ToString("N"));
    private readonly FailingCredentials _credentials = new();
    private readonly RefusingSessions _sessions = new();
    private readonly List<AccountSyncStatus> _statuses = [];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _fixture.Dispose();
        if (Directory.Exists(_content))
        {
            Directory.Delete(_content, recursive: true);
        }
    }

    [Fact]
    public async Task An_account_without_usable_settings_needs_setup_without_connecting_and_connects_after_its_settings_change()
    {
        AccountId account = await _fixture.AddAccountAsync();
        AccountSettingsStore settings = Settings();
        using var stop = new CancellationTokenSource();
        var actor = new AccountSyncActor(account, Dependencies(settings), Record);
        Task run = actor.RunAsync(stop.Token);

        AccountSyncStatus status = await WaitForAsync(s => s.State == AccountSyncState.NeedsSetup);
        Assert.Null(status.Error);
        Assert.Equal(0, _sessions.Attempts);

        await settings.WriteAsync(account, ConnectionSettings(), Token);
        actor.SettingsChanged();
        status = await WaitForAsync(s => s.State == AccountSyncState.Offline);
        Assert.Equal(MailErrorReason.Unreachable, status.Error?.Reason);
        Assert.Equal(1, _sessions.Attempts);
        Assert.Contains(_statuses, s => s.State == AccountSyncState.Connecting);

        await stop.CancelAsync();
        await run.WaitAsync(StorageScratch.Timeout, Token);
        await actor.DisposeAsync();
    }

    [Theory]
    [InlineData(MailErrorReason.SecretUndecryptable, AccountSyncState.NeedsReauthorization)]
    [InlineData(MailErrorReason.AuthorizationRevoked, AccountSyncState.NeedsReauthorization)]
    [InlineData(MailErrorReason.SecretMissing, AccountSyncState.NeedsSetup)]
    [InlineData(MailErrorReason.ClientRegistrationInvalid, AccountSyncState.NeedsSetup)]
    public async Task A_credential_that_cannot_be_obtained_blocks_the_account_without_connecting_until_the_user_signs_in_again(MailErrorReason reason, AccountSyncState expected)
    {
        AccountId account = await _fixture.AddAccountAsync();
        AccountSettingsStore settings = Settings();
        await settings.WriteAsync(account, ConnectionSettings(), Token);
        _credentials.Failure = new MailError(reason);
        using var stop = new CancellationTokenSource();
        var actor = new AccountSyncActor(account, Dependencies(settings), Record);
        Task run = actor.RunAsync(stop.Token);

        AccountSyncStatus status = await WaitForAsync(s => s.State == expected);
        Assert.Equal(reason, status.Error?.Reason);
        Assert.Equal(0, _sessions.Attempts);

        // 重新登入之後（機密已取代）回到連線中
        _credentials.Failure = null;
        actor.SettingsChanged();
        await WaitForAsync(s => s.State == AccountSyncState.Offline);
        Assert.Equal(1, _sessions.Attempts);

        await stop.CancelAsync();
        await run.WaitAsync(StorageScratch.Timeout, Token);
        await actor.DisposeAsync();
    }

    private static AccountConnectionSettings ConnectionSettings() =>
        new(
            new ServerSettings("imap.example.com", 993, ConnectionSecurity.SslOnConnect, "me@example.com", AuthenticationMethod.Password, SecretId.New()),
            new ServerSettings("smtp.example.com", 465, ConnectionSecurity.SslOnConnect, "me@example.com", AuthenticationMethod.Password, SecretId.New()));

    private AccountSettingsStore Settings() => new(_fixture.Storage, _fixture.Storage, NullLogger<AccountSettingsStore>.Instance);

    private MailSyncDependencies Dependencies(AccountSettingsStore settings) => new()
    {
        Settings = settings,
        Credentials = _credentials,
        Sessions = _sessions,
        Writer = _fixture.Storage,
        Reader = _fixture.Storage,
        Store = _fixture.Store,
        Content = new ContentStore(_content, NullLogger<ContentStore>.Instance),
        ContentSources = [new MessagePartContentSource(), new RawMessageContentSource()],
        Time = new ManualTimeProvider(MailFixture.Start),
        Loggers = NullLoggerFactory.Instance,
        Network = new AvailableNetwork(),
        Random = () => 0.5,
    };

    private void Record(AccountSyncStatus status)
    {
        lock (_statuses)
        {
            _statuses.Add(status);
        }
    }

    private async Task<AccountSyncStatus> WaitForAsync(Func<AccountSyncStatus, bool> condition)
    {
        DateTime deadline = DateTime.UtcNow + StorageScratch.Timeout;
        while (true)
        {
            lock (_statuses)
            {
                if (_statuses.Count > 0 && condition(_statuses[^1]))
                {
                    return _statuses[^1];
                }
            }

            Assert.True(DateTime.UtcNow < deadline, "The expected status was not published.");
            await Task.Delay(10, Token);
        }
    }

    private sealed class FailingCredentials : IMailCredentialSource
    {
        private MailError? _failure;

        public MailError? Failure
        {
            get => Volatile.Read(ref _failure);
            set => Volatile.Write(ref _failure, value);
        }

        public ValueTask<MailCredential> GetAsync(AccountConnectionSettings settings, MailService service, CancellationToken cancellationToken = default) =>
            Failure is { } failure
                ? ValueTask.FromException<MailCredential>(new MailErrorException(failure))
                : ValueTask.FromResult<MailCredential>(new PasswordCredential(settings.Incoming.UserName, "fictional-password"));

        public void Reject(AccountConnectionSettings settings, MailService service, MailCredential rejected)
        {
        }
    }

    /// <summary>每次連線都以無法連線失敗：這些測試不需要伺服器。</summary>
    private sealed class RefusingSessions : IImapSessionFactory
    {
        private int _attempts;

        public int Attempts => Volatile.Read(ref _attempts);

        public Task<ImapSession> ConnectAsync(AccountConnectionSettings settings, ImapConnectionPurpose purpose, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _attempts);
            return Task.FromException<ImapSession>(new MailErrorException(new MailError(MailErrorReason.Unreachable, "CONNECT refused")));
        }
    }

    private sealed class AvailableNetwork : INetworkAvailability
    {
        public bool IsAvailable => true;

        public IDisposable Subscribe(Action<bool> changed) => throw new NotSupportedException();
    }
}
