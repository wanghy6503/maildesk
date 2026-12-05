using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Accounts;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Sync;
using MailDesk.Infrastructure.Sync.Outbound;
using MailDesk.Infrastructure.Tests.Storage.Core;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Sync.Outbound;

/// <summary>
/// 同步執行者的寄出類工作掛點：執行者建立時依來源的順序為帳號建立工作、結束時釋放它們；
/// 帳號沒有連上伺服器時，喚醒（執行者的與工作自己要求的）都不會執行工作。
/// </summary>
public sealed class OutboundWorkHookTests : IDisposable
{
    private readonly MailFixture _fixture = new();
    private readonly string _content = Path.Combine(Path.GetTempPath(), "maildesk-tests", Guid.NewGuid().ToString("N"));
    private readonly List<string> _events = [];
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
    public async Task The_works_are_created_in_the_order_of_their_sources_for_the_account_and_disposed_with_the_actor()
    {
        AccountId account = await _fixture.AddAccountAsync();
        var late = new RecordingSource("late", OutboundWorkOrder.SentCopy, _events);
        var early = new RecordingSource("early", OutboundWorkOrder.DraftSync, _events);

        var actor = new AccountSyncActor(account, Dependencies(Settings(), [late, early]), Record);
        Assert.Equal(["create early", "create late"], Events());
        Assert.Equal([account, account], [early.Account, late.Account]);

        await actor.DisposeAsync();
        Assert.Equal(["create early", "create late", "dispose early", "dispose late"], Events());
    }

    [Fact]
    public async Task An_account_that_cannot_reach_its_server_does_not_run_its_works_when_they_are_woken()
    {
        AccountId account = await _fixture.AddAccountAsync();
        AccountSettingsStore settings = Settings();
        await settings.WriteAsync(account, ConnectionSettings(), Token);
        var source = new RecordingSource("draft", OutboundWorkOrder.DraftSync, _events);
        using var stop = new CancellationTokenSource();
        var actor = new AccountSyncActor(account, Dependencies(settings, [source]), Record);
        Task run = actor.RunAsync(stop.Token);
        await WaitForAsync(status => status.State == AccountSyncState.Offline);

        actor.WakeOutbound();
        source.Host!.Wake();
        await Task.Delay(200, Token);

        Assert.DoesNotContain(Events(), entry => entry.StartsWith("run", StringComparison.Ordinal));
        await stop.CancelAsync();
        await run.WaitAsync(StorageScratch.Timeout, Token);
        await actor.DisposeAsync();
    }

    private static AccountConnectionSettings ConnectionSettings() =>
        new(
            new ServerSettings("imap.example.com", 993, ConnectionSecurity.SslOnConnect, "me@example.com", AuthenticationMethod.Password, SecretId.New()),
            new ServerSettings("smtp.example.com", 465, ConnectionSecurity.SslOnConnect, "me@example.com", AuthenticationMethod.Password, SecretId.New()));

    private AccountSettingsStore Settings() => new(_fixture.Storage, _fixture.Storage, NullLogger<AccountSettingsStore>.Instance);

    private MailSyncDependencies Dependencies(AccountSettingsStore settings, IReadOnlyList<IOutboundWorkSource> outbound) => new()
    {
        Settings = settings,
        Credentials = new PasswordCredentials(),
        Sessions = new RefusingSessions(),
        Writer = _fixture.Storage,
        Reader = _fixture.Storage,
        Store = _fixture.Store,
        Outbound = outbound,
        Content = new ContentStore(_content, NullLogger<ContentStore>.Instance),
        ContentSources = [new MessagePartContentSource(), new RawMessageContentSource()],
        Time = new ManualTimeProvider(MailFixture.Start),
        Loggers = NullLoggerFactory.Instance,
        Network = new AvailableNetwork(),
        Random = () => 0.5,
    };

    private string[] Events()
    {
        lock (_events)
        {
            return [.. _events];
        }
    }

    private void Record(AccountSyncStatus status)
    {
        lock (_statuses)
        {
            _statuses.Add(status);
        }
    }

    private async Task WaitForAsync(Func<AccountSyncStatus, bool> condition)
    {
        DateTime deadline = DateTime.UtcNow + StorageScratch.Timeout;
        while (true)
        {
            lock (_statuses)
            {
                if (_statuses.Count > 0 && condition(_statuses[^1]))
                {
                    return;
                }
            }

            Assert.True(DateTime.UtcNow < deadline, "The expected status was not published.");
            await Task.Delay(10, Token);
        }
    }

    /// <summary>記錄建立、執行與釋放的寄出類工作來源；記下交給它的帳號與喚醒方法。</summary>
    private sealed class RecordingSource(string name, int order, List<string> events) : IOutboundWorkSource
    {
        public int Order => order;

        public string Name => name;

        public AccountId Account { get; private set; }

        public IOutboundWorkHost? Host { get; private set; }

        public IAccountOutboundWork Create(AccountId account, IOutboundWorkHost host)
        {
            Account = account;
            Host = host;
            Add($"create {name}");
            return new Work(this);
        }

        private void Add(string entry)
        {
            lock (events)
            {
                events.Add(entry);
            }
        }

        private sealed class Work(RecordingSource source) : IAccountOutboundWork
        {
            public Task<DateTimeOffset?> RunAsync(IOutboundSession session, CancellationToken cancellationToken)
            {
                source.Add($"run {source.Name}");
                return Task.FromResult<DateTimeOffset?>(null);
            }

            public void FolderSynced(FolderId folder) => source.Add($"synced {source.Name}");

            public void Dispose() => source.Add($"dispose {source.Name}");
        }
    }

    private sealed class PasswordCredentials : IMailCredentialSource
    {
        public ValueTask<MailCredential> GetAsync(AccountConnectionSettings settings, MailService service, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<MailCredential>(new PasswordCredential(settings.Incoming.UserName, "fictional-password"));

        public void Reject(AccountConnectionSettings settings, MailService service, MailCredential rejected)
        {
        }
    }

    /// <summary>每次連線都以無法連線失敗：這些測試不需要伺服器。</summary>
    private sealed class RefusingSessions : IImapSessionFactory
    {
        public Task<ImapSession> ConnectAsync(AccountConnectionSettings settings, ImapConnectionPurpose purpose, CancellationToken cancellationToken) =>
            Task.FromException<ImapSession>(new MailErrorException(new MailError(MailErrorReason.Unreachable, "CONNECT refused")));
    }

    private sealed class AvailableNetwork : INetworkAvailability
    {
        public bool IsAvailable => true;

        public IDisposable Subscribe(Action<bool> changed) => throw new NotSupportedException();
    }
}
