using System.Collections.Concurrent;
using System.Text.Json;
using MailDesk.Core.Accounts;
using MailDesk.Core.Accounts.Providers;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Restore;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Accounts;
using MailDesk.Infrastructure.OAuth;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.OAuth;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Accounts;

/// <summary>
/// 登入檢查的替身：預設兩個伺服器都成功；記下每次檢查的設定，以及檢查當時收信伺服器參照的機密讀到的值，
/// 證明機密在檢查之前就已建立。
/// </summary>
internal sealed class FakeSignInCheck(ISecretStore secrets) : ISignInCheck
{
    private readonly Lock _gate = new();
    private readonly List<AccountConnectionSettings> _checked = [];
    private readonly List<string?> _secretValues = [];

    /// <summary>決定結果；為 <see langword="null"/> 時兩個伺服器都成功。</summary>
    public Func<AccountConnectionSettings, SignInCheckResult>? Respond { get; set; }

    /// <summary>檢查開始時執行，例如等待取消。</summary>
    public Func<CancellationToken, Task>? OnCheck { get; set; }

    public IReadOnlyList<AccountConnectionSettings> Checked
    {
        get
        {
            lock (_gate)
            {
                return [.. _checked];
            }
        }
    }

    /// <summary>每次檢查時收信伺服器的機密的值；讀不到時為 <see langword="null"/>。</summary>
    public IReadOnlyList<string?> SecretValuesSeen
    {
        get
        {
            lock (_gate)
            {
                return [.. _secretValues];
            }
        }
    }

    public static SignInCheckResult Success { get; } =
        new(new ServerSignInCheck(MailService.Incoming, null), new ServerSignInCheck(MailService.Outgoing, null));

    public static SignInCheckResult Failure(MailService service, MailError error) => service == MailService.Incoming
        ? new SignInCheckResult(new ServerSignInCheck(MailService.Incoming, error), new ServerSignInCheck(MailService.Outgoing, null))
        : new SignInCheckResult(new ServerSignInCheck(MailService.Incoming, null), new ServerSignInCheck(MailService.Outgoing, error));

    public async Task<SignInCheckResult> CheckAsync(AccountConnectionSettings settings, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _checked.Add(settings);
            _secretValues.Add(secrets.Read(settings.Incoming.Secret) is SecretFound found ? found.Value : null);
        }

        if (OnCheck is not null)
        {
            await OnCheck(cancellationToken);
        }

        return Respond?.Invoke(settings) ?? Success;
    }
}

/// <summary>同步控制的替身：依序記下用例的呼叫，例如 <c>start:1</c>、<c>stop:1:Disabled</c>、<c>settings:1</c>。</summary>
/// <summary>記錄被通知帳密已經取代的帳號。</summary>
internal sealed class RecordingCredentialsListener : IAccountCredentialsListener
{
    private readonly ConcurrentQueue<AccountId> _replaced = new();

    public IReadOnlyList<AccountId> Replaced => [.. _replaced];

    public void CredentialsReplaced(AccountId account) => _replaced.Enqueue(account);
}

internal sealed class RecordingSyncService : IMailSyncService
{
    private readonly Lock _gate = new();
    private readonly List<string> _calls = [];

    public IReadOnlyList<string> Calls
    {
        get
        {
            lock (_gate)
            {
                return [.. _calls];
            }
        }
    }

    /// <summary>停止帳號時執行，讓測試確認停止發生在其他步驟之前。</summary>
    public Action<AccountId>? OnStop { get; set; }

    public IReadOnlyList<AccountSyncStatus> Statuses => [];

    public AccountSyncStatus? StatusOf(AccountId account) => null;

    public IDisposable Subscribe(Action<AccountSyncStatus> handler) => new Nothing();

    public Task StartAccountAsync(AccountId account, CancellationToken cancellationToken = default)
    {
        Record($"start:{account.Value}");
        return Task.CompletedTask;
    }

    public Task StopAccountAsync(AccountId account, AccountStopReason reason, CancellationToken cancellationToken = default)
    {
        Record($"stop:{account.Value}:{reason}");
        OnStop?.Invoke(account);
        return Task.CompletedTask;
    }

    public void SyncNow(AccountId account) => Record($"sync-now:{account.Value}");

    public void Retry(AccountId account) => Record($"retry:{account.Value}");

    public void SettingsChanged(AccountId account) => Record($"settings:{account.Value}");

    public void SystemResumed() => Record("resumed");

    private void Record(string call)
    {
        lock (_gate)
        {
            _calls.Add(call);
        }
    }

    private sealed class Nothing : IDisposable
    {
        public void Dispose()
        {
        }
    }
}

/// <summary>
/// 帳號用例的測試組合：記憶體中的郵件資料庫、OAuth 的測試組合（記憶體中的機密、假的授權伺服器、「瀏覽器」替身）、
/// 真正的 OAuth 用戶端登錄與帳號設定的讀寫、暫存目錄中的內容檔案區、登入檢查與同步控制的替身。
/// 釋放時檢查機密沒有流入日誌、結果與例外。
/// </summary>
internal sealed class AccountUseCaseHarness : IAsyncDisposable
{
    public const string Password = "fictional-password-1";

    private readonly HashSet<SecretId> _baseline;
    private readonly string _contentRoot = Path.Combine(Path.GetTempPath(), "maildesk-tests", Guid.NewGuid().ToString("N"));

    /// <param name="restoreHold">還原後的暫停；省略時沒有暫停。</param>
    public AccountUseCaseHarness(IRestoreHold? restoreHold = null)
    {
        Check = new FakeSignInCheck(OAuth.Secrets);
        Settings = new AccountSettingsStore(Mail.Storage, Mail.Storage, OAuth.Log.For<AccountSettingsStore>());
        Clients = new OAuthClientRegistry(Mail.Storage, Mail.Storage, OAuth.Secrets, OAuth.Time, OAuth.Log.For<OAuthClientRegistry>());
        Content = new ContentStore(_contentRoot, NullLogger<ContentStore>.Instance);
        UseCases = new AccountUseCases(new AccountUseCaseDependencies
        {
            Writer = Mail.Storage,
            Reader = Mail.Storage,
            Store = Mail.Store,
            Content = Content,
            ContentSources = [new MessagePartContentSource(), new RawMessageContentSource()],
            Settings = Settings,
            Secrets = OAuth.Secrets,
            OAuth = OAuth.Authorizer,
            OAuthClients = Clients,
            SignInCheck = Check,
            Sync = Sync,
            Logger = OAuth.Log.For<AccountUseCases>(),
            RestoreHold = restoreHold,
            CredentialListeners = [Credentials],
        });
        _baseline = [.. Secrets.Values.Keys];
    }

    public MailFixture Mail { get; } = new();

    public OAuthHarness OAuth { get; } = new();

    public InMemorySecretStore Secrets => OAuth.Secrets;

    /// <summary>測試開始之後才存在的機密（OAuth 的測試組合一開始就有它自己的用戶端密鑰）。</summary>
    public IReadOnlySet<SecretId> AddedSecrets => Secrets.Values.Keys.Where(id => !_baseline.Contains(id)).ToHashSet();

    public FakeSignInCheck Check { get; }

    public RecordingSyncService Sync { get; } = new();

    /// <summary>重新授權成功後被通知的帳號（通訊錄與行事曆同步的替身）。</summary>
    public RecordingCredentialsListener Credentials { get; } = new();

    public AccountSettingsStore Settings { get; }

    public OAuthClientRegistry Clients { get; }

    public ContentStore Content { get; }

    public AccountUseCases UseCases { get; }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>以 <c>example.com</c> 的猜測帶入（不屬於任何內建供應者）的伺服器建立密碼帳號的請求。</summary>
    public static PasswordAccountRequest PasswordRequest(string address = "user@example.com", Func<ConnectionSuggestion, ConnectionSuggestion>? edit = null)
    {
        Assert.True(ProviderAutofill.TrySuggest(address, out ConnectionSuggestion? suggestion));
        return new PasswordAccountRequest(edit is null ? suggestion : edit(suggestion), "User");
    }

    /// <summary>匯入虛構的 Google 桌面用戶端（與假的授權伺服器相同的識別碼與密鑰）。</summary>
    public async Task ImportGoogleClientAsync()
    {
        string file = JsonSerializer.Serialize(new
        {
            installed = new { client_id = OAuthHarness.GoogleClientId, client_secret = OAuth.Google.ClientSecretValue },
        });
        Assert.True((await Clients.ImportGoogleAsync(file, Token)).Succeeded);
    }

    /// <summary>
    /// 在背景執行一個會開啟「瀏覽器」的用例，由假的授權伺服器授權並以真實的 HTTP 請求前往轉址網址，回傳用例的結果。
    /// </summary>
    public async Task<T> WithBrowserAsync<T>(FakeAuthorizationServer server, Func<Task<T>> useCase)
    {
        Task<T> running = useCase();
        Uri authorization = await OAuth.Browser.Opened.WaitAsync(OAuthHarness.Patience, Token);
        Uri redirect = server.Authorize(authorization);
        (int status, _) = await Loopback.GetAsync(redirect, Token);
        Assert.Equal(200, status);
        T result = await running.WaitAsync(OAuthHarness.Patience, Token);
        OAuth.Observe(result);
        return result;
    }

    /// <summary>帳號的位址、顯示名稱、供應者與是否啟用。</summary>
    public (string Address, string DisplayName, string Provider, long Enabled) AccountRow(AccountId account) =>
        Mail.Query<(string, string, string, long)>("SELECT address, display_name, provider, enabled FROM account WHERE id = @Id", new { Id = account.Value }).Single();

    public long AccountCount() => Mail.Scalar<long>("SELECT count(*) FROM account");

    public async Task<AccountConnectionSettings> SettingsOfAsync(AccountId account)
    {
        AccountSettingsReadResult read = await Settings.ReadAsync(account, Token);
        Assert.True(read.IsLoaded, $"The settings of account {account.Value} are {read.Status}.");
        return read.Settings;
    }

    /// <summary>直接建立一個以密碼驗證的帳號（不經用例），回傳帳號與它的密碼機密。</summary>
    public async Task<(AccountId Account, SecretId Secret)> SeedPasswordAccountAsync(string address, string password = Password, string host = "imap.example.com")
    {
        AccountId account = await Mail.AddAccountAsync(address);
        SecretId secret = Secrets.Create(password);
        var settings = new AccountConnectionSettings(
            new ServerSettings(host, 993, ConnectionSecurity.SslOnConnect, address, AuthenticationMethod.Password, secret),
            new ServerSettings("smtp.example.com", 465, ConnectionSecurity.SslOnConnect, address, AuthenticationMethod.Password, secret));
        Assert.True(await Settings.WriteAsync(account, settings, Token));
        return (account, secret);
    }

    public async ValueTask DisposeAsync()
    {
        await OAuth.DisposeAsync();
        Mail.Dispose();
        if (Directory.Exists(_contentRoot))
        {
            Directory.Delete(_contentRoot, recursive: true);
        }
    }
}
