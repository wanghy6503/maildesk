using System.Globalization;
using System.Text;
using Dapper;
using MailDesk.Core.Accounts;
using MailDesk.Core.Contacts;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Contacts;
using MailDesk.Infrastructure.Contacts.Sync;
using MailDesk.Infrastructure.OAuth;
using MailDesk.Infrastructure.Tests.Contacts.Sync;
using MailDesk.Infrastructure.Tests.Storage;
using MailDesk.Infrastructure.Tests.Storage.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Contacts.Google;

/// <summary>
/// 依範圍的 access token 的替身：發出 <c>token-1</c>、<c>token-2</c>…，被拒時換下一個；記錄被拒的權杖。
/// <see cref="Failure"/> 設定時取得權杖以它失敗。
/// </summary>
internal sealed class FakeAccessTokens : IOAuthAccessTokens
{
    private int _issued = 1;

    public string Current => "token-" + _issued.ToString(CultureInfo.InvariantCulture);

    public List<string> Rejected { get; } = [];

    public List<OAuthScopeKind> Requested { get; } = [];

    public MailErrorException? Failure { get; set; }

    public ValueTask<OAuthAccessToken> GetAsync(AccountConnectionSettings connection, OAuthScopeKind kind, CancellationToken cancellationToken)
    {
        Requested.Add(kind);
        return Failure is { } failure ? throw failure : ValueTask.FromResult(new OAuthAccessToken(Current, DateTimeOffset.MaxValue));
    }

    public void Reject(AccountConnectionSettings connection, string accessToken)
    {
        Rejected.Add(accessToken);
        if (accessToken == Current)
        {
            _issued++;
        }
    }
}

/// <summary>
/// Google 與 Microsoft 通訊錄的同步測試環境：記憶體中的資料庫（帳號 1 是 OAuth 帳號）、聯絡人服務、真正的供應者（連到本機回送位址上的假服務）、
/// 依範圍的權杖替身，以及不啟動迴圈的同步協調（每一輪由測試以 <see cref="RoundAsync"/> 執行）。
/// </summary>
internal sealed class CloudContactsFixture : IAsyncDisposable
{
    public static readonly DateTimeOffset Start = new(2026, 12, 8, 9, 0, 0, TimeSpan.Zero);

    private readonly HttpClient _http = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });

    public CloudContactsFixture(OAuthProvider provider, Func<HttpClient, IOAuthAccessTokens, IAddressBookProvider> create, IOAuthAccessTokens? tokens = null, SecretId? refreshToken = null, OAuthClientRegistration? client = null)
    {
        string kind = provider == OAuthProvider.Google ? "gmail" : "microsoft";
        Storage.Connection.Execute($"INSERT INTO account (id, address, display_name, identity_color, provider, sort_order, created_at) VALUES (1, 'user@example.com', 'User', 1, '{kind}', 0, 0)");
        SecretId secret = refreshToken ?? SecretId.New();
        OAuthClientRegistration registration = client ?? (provider == OAuthProvider.Google
            ? new OAuthClientRegistration(provider, "fictional-client.example.com", SecretId.New(), null)
            : new OAuthClientRegistration(provider, "00000000-0000-4000-8000-0000000000aa", null, null));
        Settings.Result = AccountSettingsReadResult.Loaded(new AccountConnectionSettings(
            new ServerSettings("imap.example.com", 993, ConnectionSecurity.SslOnConnect, "user@example.com", AuthenticationMethod.OAuth2, secret),
            new ServerSettings("smtp.example.com", 465, ConnectionSecurity.SslOnConnect, "user@example.com", AuthenticationMethod.OAuth2, secret),
            registration));
        Tokens = tokens ?? FakeTokens;
        Book = new StorageContactBook(Storage, Storage, Time, Encoding.UTF8, CultureInfo.InvariantCulture);
        Provider = create(_http, Tokens);
        Sync = new ContactSyncCoordinator(new ContactSyncDependencies
        {
            Reader = Storage,
            Writer = Storage,
            Changes = Storage,
            Settings = Settings,
            Providers = [Provider],
            Contacts = Book,
            Network = new FakeNetwork(),
            Time = Time,
            Loggers = NullLoggerFactory.Instance,
            Random = () => 0,
        });
    }

    public static AccountId Account { get; } = new(1);

    public static CancellationToken Token => TestContext.Current.CancellationToken;

    public TestStorage Storage { get; } = new();

    public ManualTimeProvider Time { get; } = new(Start);

    public FixedAccountSettings Settings { get; } = new();

    public FakeAccessTokens FakeTokens { get; } = new();

    public IOAuthAccessTokens Tokens { get; }

    public IAddressBookProvider Provider { get; }

    public StorageContactBook Book { get; }

    public ContactSyncCoordinator Sync { get; }

    /// <summary>保存已授予的範圍並開啟同步，必須成功。</summary>
    public async Task<ContactSyncEnableResult> EnableAsync(params string[] grantedScopes)
    {
        Assert.True(await Sync.SetGrantedScopesAsync(Account, grantedScopes, Token));
        ContactSyncEnableResult result = await Sync.EnableAsync(Account, new ContactSyncEnableRequest(), Token);
        Assert.Equal(ContactSyncEnableOutcome.Enabled, result.Outcome);
        return result;
    }

    /// <summary>執行一輪，必須成功。</summary>
    public async Task<ContactSyncStatus> SyncAsync()
    {
        ContactSyncStatus status = await RoundAsync();
        Assert.Equal(ContactSyncState.Synced, status.State);
        return status;
    }

    public Task<ContactSyncStatus> RoundAsync() => Sync.SyncOnceAsync(Account, Token);

    public async Task<IReadOnlyList<ContactEntry>> ContactsAsync(AddressBookId? book = null) =>
        await Book.ListContactsAsync(new ContactQuery { AddressBook = book }, Token);

    public async Task<ContactEntry> ContactAsync(string displayName) =>
        (await ContactsAsync()).Single(entry => entry.Card.DisplayName == displayName);

    public async Task<IReadOnlyList<AddressBook>> BooksAsync() =>
        [.. (await Book.ListAddressBooksAsync(Token)).Where(book => !book.Id.IsThisComputer)];

    public int Count(string sql) => Storage.Connection.ExecuteScalar<int>(sql);

    public async ValueTask DisposeAsync()
    {
        await Sync.DisposeAsync();
        Storage.Dispose();
        _http.Dispose();
    }
}
