using System.Runtime.Versioning;
using Dapper;
using MailDesk.Core.Accounts;
using MailDesk.Core.Accounts.Providers;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Sync;
using MailDesk.Integration.Tests.Sync;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.SyncCli;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using MimeKit;

namespace MailDesk.Integration.Tests.Accounts;

/// <summary>
/// 帳號用例的整合測試環境：暫存的設定檔目錄，以命令列診斷的組合（與應用程式相同的註冊方法：郵件資料庫、DPAPI 機密、
/// OAuth、同步與帳號的用例）組成，但帳號的用例以真正的監督者控制同步。同步執行者的時間與網路可用性可以由測試控制；
/// 登入檢查與連線使用實際的時間。建立時呼叫 <see cref="MimeStartup.Configure"/>，使用它的測試類別屬於
/// <c>ProcessWideMimeSettings</c> 集合，釋放時還原。
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class AccountEnvironment : IAsyncDisposable
{
    private readonly int _previousHeaderLimit;
    private readonly Lock _gate = new();
    private readonly List<AccountSyncStatus> _statuses = [];
    private readonly IDisposable _subscription;

    private AccountEnvironment(ProfileLayout profile, ServiceProvider services, TestNetwork network, int previousHeaderLimit)
    {
        Profile = profile;
        Network = network;
        Services = services;
        _previousHeaderLimit = previousHeaderLimit;
        _subscription = Supervisor.Subscribe(Record);
    }

    public ProfileLayout Profile { get; }

    public ServiceProvider Services { get; }

    public TestNetwork Network { get; }

    public IAccountUseCases UseCases => Services.GetRequiredService<IAccountUseCases>();

    public MailSyncSupervisor Supervisor => Services.GetRequiredService<MailSyncSupervisor>();

    public ISecretStore Secrets => Services.GetRequiredService<ISecretStore>();

    public IAccountSettingsStore Settings => Services.GetRequiredService<IAccountSettingsStore>();

    public IOAuthClientRegistry Clients => Services.GetRequiredService<IOAuthClientRegistry>();

    public IStorageReader Reader => Services.GetRequiredService<IStorageReader>();

    public IStorageWriter Writer => Services.GetRequiredService<IStorageWriter>();

    public MailStore Store => Services.GetRequiredService<MailStore>();

    public ContentStore Content => Services.GetRequiredService<ContentStore>();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <param name="syncTime">同步執行者與監督者的時間；預設是系統時鐘。</param>
    public static AccountEnvironment Create(TimeProvider? syncTime = null)
    {
        int previousHeaderLimit = ParserOptions.Default.MaxHeaderLength;
        MimeStartup.Configure();
        ProfileLayout profile = ProfileLayout.Resolve(Path.Combine(Path.GetTempPath(), "maildesk-account-tests", Guid.NewGuid().ToString("N")));
        profile.EnsureCreated();
        var network = new TestNetwork();
        ServiceProvider services = SyncCliServices.Build(profile, logger: null, protocolLog: null, services =>
        {
            services.AddSingleton<INetworkAvailability>(network);
            services.AddSingleton<IMailSyncService>(provider => provider.GetRequiredService<MailSyncSupervisor>());
            if (syncTime is not null)
            {
                services.AddSingleton(provider => new MailSyncDependencies
                {
                    Settings = provider.GetRequiredService<IAccountSettingsStore>(),
                    Credentials = provider.GetRequiredService<IMailCredentialSource>(),
                    Sessions = provider.GetRequiredService<IImapSessionFactory>(),
                    Writer = provider.GetRequiredService<IStorageWriter>(),
                    Reader = provider.GetRequiredService<IStorageReader>(),
                    Store = provider.GetRequiredService<MailStore>(),
                    Content = provider.GetRequiredService<ContentStore>(),
                    ContentSources = [.. provider.GetServices<IContentReferenceSource>()],
                    Time = syncTime,
                    Loggers = provider.GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>(),
                    Network = network,
                    Random = () => 0.5,
                });
            }
        });
        services.GetRequiredService<MigrationRunner>().Migrate();
        return new AccountEnvironment(profile, services, network, previousHeaderLimit);
    }

    /// <summary>以 Dovecot 帳號（不加密）與 SMTP 測試伺服器（不加密）組成的密碼帳號請求。</summary>
    public static PasswordAccountRequest PasswordRequest(ImapTestAccount account, string imapHost, int imapPort, string smtpHost, int smtpPort, ConnectionSecurity security = ConnectionSecurity.None)
    {
        Assert.True(ProviderAutofill.TrySuggest(account.UserName, out ConnectionSuggestion? suggestion));
        return new PasswordAccountRequest(
            suggestion with
            {
                Incoming = suggestion.Incoming with { Host = imapHost, Port = imapPort, Security = security, UserName = account.UserName },
                Outgoing = suggestion.Outgoing with { Host = smtpHost, Port = smtpPort, Security = security, UserName = account.UserName },
            },
            "Test");
    }

    /// <summary>以密碼新增帳號，預期成功。</summary>
    public async Task<AccountId> AddAsync(PasswordAccountRequest request, string password)
    {
        AccountSetupResult result = await UseCases.AddPasswordAccountAsync(request, password, Token);
        Assert.True(result.Succeeded, $"Adding the account failed: {result}");
        return result.Account!.Value;
    }

    /// <summary>最近一次發布的狀態。</summary>
    public AccountSyncStatus? StatusOf(AccountId account)
    {
        lock (_gate)
        {
            return _statuses.LastOrDefault(status => status.Account == account);
        }
    }

    /// <summary>等待帳號發布符合條件的狀態（包括已經發布過的最新狀態）。</summary>
    public async Task<AccountSyncStatus> WaitForAsync(AccountId account, Func<AccountSyncStatus, bool> condition, string description)
    {
        DateTime deadline = DateTime.UtcNow + SyncHarness.Timeout;
        while (true)
        {
            if (StatusOf(account) is { } status && condition(status))
            {
                return status;
            }

            Assert.True(DateTime.UtcNow < deadline, $"Timed out waiting for {description}; last status: {StatusOf(account)}");
            await Task.Delay(20, Token);
        }
    }

    /// <summary>等待帳號第一次完成完整的一輪而且沒有待做的工作。</summary>
    public Task<AccountSyncStatus> WaitForSyncedAsync(AccountId account, DateTimeOffset? after = null) =>
        WaitForAsync(
            account,
            status => status.State == AccountSyncState.Synced && status.LastFullRoundCompletedAt is { } completed && (after is null || completed >= after),
            $"account {account.Value} to be synced");

    public Task<List<T>> QueryAsync<T>(string sql, object? parameters = null) =>
        Reader.ReadAsync((connection, transaction) => connection.Query<T>(sql, parameters, transaction).AsList(), Token);

    public async ValueTask DisposeAsync()
    {
        _subscription.Dispose();
        await Supervisor.StopAsync(CancellationToken.None);
        await Services.DisposeAsync();
        ParserOptions.Default.MaxHeaderLength = _previousHeaderLimit;
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(Profile.Root, recursive: true);
        }
        catch (IOException)
        {
            // 防毒或索引服務暫時開著檔案時留給系統清理暫存目錄
        }
    }

    private void Record(AccountSyncStatus status)
    {
        lock (_gate)
        {
            _statuses.Add(status);
        }
    }
}
