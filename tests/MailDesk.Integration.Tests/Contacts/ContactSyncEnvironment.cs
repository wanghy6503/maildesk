using System.Globalization;
using System.Text;
using Dapper;
using MailDesk.Core.Accounts;
using MailDesk.Core.Contacts;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Accounts;
using MailDesk.Infrastructure.Contacts;
using MailDesk.Infrastructure.Contacts.CardDav;
using MailDesk.Infrastructure.Contacts.Sync;
using MailDesk.Infrastructure.Dav;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Sync;
using MailDesk.Integration.Tests.Dav;
using MailDesk.ProtocolTesting.Dav;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Integration.Tests.Contacts;

/// <summary>
/// 通訊錄同步對 Radicale 的測試環境：暫存資料夾中真正的郵件資料庫（移轉到最新版本）、一個以密碼登入的 IMAP 帳號
/// （使用者名稱與密碼是 Radicale 的測試帳號，放行 Radicale 的自簽憑證）、聯絡人服務、CardDAV 供應者與同步協調（不啟動迴圈，每一輪由測試執行）。
/// </summary>
internal sealed class ContactSyncEnvironment : IAsyncDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "maildesk-tests", "contacts-" + Guid.NewGuid().ToString("N"));
    private readonly StorageWriter _writer;
    private readonly StorageReader _reader;
    private readonly StorageConnectionFactory _connections;

    private ContactSyncEnvironment(RadicaleServer server, DavTestAccount account)
    {
        Server = server;
        DavAccount = account;
        Directory.CreateDirectory(_root);
        _connections = new StorageConnectionFactory(Path.Combine(_root, "mail.db"));
        new MigrationRunner(_connections, Path.Combine(_root, "backups"), StorageSchema.Migrations, TimeProvider.System, NullLogger<MigrationRunner>.Instance).Migrate();
        Store = new MailStore(TimeProvider.System);
        _writer = new StorageWriter(_connections, [Store], TimeProvider.System, NullLogger<StorageWriter>.Instance);
        _reader = new StorageReader(_connections);
        Book = new StorageContactBook(_reader, _writer, TimeProvider.System, Encoding.UTF8, CultureInfo.InvariantCulture);
        var secrets = new MemorySecrets(account.Password);
        Provider = new CardDavAddressBookProvider(new DavConnector(new StaticDnsLookup(), TimeProvider.System, NullLoggerFactory.Instance), secrets, CultureInfo.InvariantCulture);
        Settings = new AccountSettingsStore(_writer, _reader, NullLogger<AccountSettingsStore>.Instance);
        Sync = new ContactSyncCoordinator(new ContactSyncDependencies
        {
            Reader = _reader,
            Writer = _writer,
            Changes = _writer,
            Settings = Settings,
            Providers = [Provider],
            Contacts = Book,
            Network = new AlwaysOnline(),
            Time = TimeProvider.System,
            Loggers = NullLoggerFactory.Instance,
        });
    }

    public static AccountId Account { get; } = new(1);

    public static CancellationToken Token => TestContext.Current.CancellationToken;

    public RadicaleServer Server { get; }

    public DavTestAccount DavAccount { get; }

    public MailStore Store { get; }

    public StorageContactBook Book { get; }

    public CardDavAddressBookProvider Provider { get; }

    public AccountSettingsStore Settings { get; }

    public ContactSyncCoordinator Sync { get; }

    /// <summary>以新的 Radicale 帳號建立環境；帳號的連線設定以密碼登入、放行伺服器的憑證。</summary>
    public static async Task<ContactSyncEnvironment> CreateAsync(RadicaleServer server)
    {
        var environment = new ContactSyncEnvironment(server, server.CreateAccount());
        using (SqliteConnection connection = environment._connections.OpenWriteConnection())
        {
            connection.Execute(
                "INSERT INTO account (id, address, display_name, identity_color, provider, sort_order, created_at) VALUES (1, @address, 'Contacts', 1, 'imap', 0, 0)",
                new { address = environment.DavAccount.UserName });
        }

        var incoming = new ServerSettings("imap.example.com", 993, ConnectionSecurity.SslOnConnect, environment.DavAccount.UserName, AuthenticationMethod.Password, MemorySecrets.Id, server.CertificateSha256);
        var outgoing = new ServerSettings("smtp.example.com", 465, ConnectionSecurity.SslOnConnect, environment.DavAccount.UserName, AuthenticationMethod.Password, MemorySecrets.Id);
        Assert.True(await environment.Settings.WriteAsync(Account, new AccountConnectionSettings(incoming, outgoing), Token));
        return environment;
    }

    /// <summary>在帳號的首頁建立一本通訊錄。</summary>
    public Task<Uri> AddressBookAsync(string name, string displayName) => Server.CreateAddressBookAsync(DavAccount, name, displayName, null, Token);

    /// <summary>以其他用戶端的身分放入一張卡片，傳回它的網址。</summary>
    public async Task<Uri> PutAsync(Uri book, string name, string vCard)
    {
        var resource = new Uri(book, name);
        await Server.PutAsync(DavAccount, resource, vCard, "text/vcard", Token);
        return resource;
    }

    /// <summary>以 CardDAV 讀取伺服器上目前的內容。</summary>
    public async Task<DavResourceResult> GetAsync(Uri resource)
    {
        using CardDavClient client = new CardDavService(DavTestSupport.Connector()).Open(Server.BaseUri, DavAccount.Basic(), Server.Trusted());
        return await client.GetAsync(resource, Token);
    }

    public Task<ContactSyncStatus> RoundAsync() => Sync.SyncOnceAsync(Account, Token);

    public async Task<ContactEntry> ContactAsync(string displayName) =>
        (await Book.ListContactsAsync(ContactQuery.All, Token)).Single(entry => entry.Card.DisplayName == displayName);

    public async Task<AddressBook> BookAsync(string name) =>
        (await Book.ListAddressBooksAsync(Token)).Single(book => book.Name == name);

    public Task<T> ReadAsync<T>(string sql) => _reader.ReadAsync((connection, transaction) => connection.ExecuteScalar<T>(sql, transaction: transaction)!, Token);

    public async ValueTask DisposeAsync()
    {
        await Sync.DisposeAsync();
        _reader.Dispose();
        _writer.Dispose();
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // 暫存資料夾刪不掉時留給系統清理
        }
    }

    /// <summary>一張 vCard 3.0，含伺服器與 MailDesk 都不認得的屬性與參數。</summary>
    public static string Card(string uid, string name, string email, string? extra = null) =>
        $"BEGIN:VCARD\r\nVERSION:3.0\r\nUID:{uid}\r\nFN:{name}\r\nN:{name};;;;\r\nEMAIL;TYPE=WORK:{email}\r\nX-MAILDESK-TEST;FOO=bar:keep me\r\n{extra}END:VCARD\r\n";

    private sealed class MemorySecrets(string password) : ISecretStore
    {
        public static readonly SecretId Id = SecretId.New();

        public SecretId Create(string value) => throw new NotSupportedException();

        public SecretReadResult Read(SecretId id) => new SecretFound(password);

        public void Replace(SecretId id, string value) => throw new NotSupportedException();

        public void Delete(SecretId id) => throw new NotSupportedException();
    }

    private sealed class AlwaysOnline : INetworkAvailability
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
