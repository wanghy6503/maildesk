using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Dapper;
using MailDesk.Core.Accounts;
using MailDesk.Core.Compose;
using MailDesk.Core.Contacts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Restore;
using MailDesk.Infrastructure.Contacts;
using MailDesk.Infrastructure.Contacts.Sync;
using MailDesk.Infrastructure.Contacts.VCard;
using MailDesk.Infrastructure.Dav;
using MailDesk.Infrastructure.Sync;
using MailDesk.Infrastructure.Tests.Dav;
using MailDesk.Infrastructure.Tests.Storage;
using MailDesk.Infrastructure.Tests.Storage.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Contacts.Sync;

/// <summary>假伺服器上的一個項目：版本與原文。</summary>
internal sealed record FakeItem(string ETag, string Content);

/// <summary>假伺服器上的一本通訊錄。</summary>
internal sealed class FakeCollection(string id, string name)
{
    public string Id { get; } = id;

    public string Name { get; set; } = name;

    public bool ReadOnly { get; set; }

    public string Version { get; set; } = "3.0";

    public Dictionary<string, FakeItem> Items { get; } = new(StringComparer.Ordinal);
}

/// <summary>
/// 行程內的假通訊錄伺服器：記憶體中的通訊錄與項目、帶版本的條件寫入（與 CardDAV 相同的語意）、可以指定下一次寫入或讀取的結果，
/// 並記錄送來的意圖與請求的數量。項目的原文是 vCard，解析與寫入使用產品的 vCard 引擎。
/// </summary>
internal sealed class FakeAddressBookServer
{
    public const string Base = "https://dav.example.com/books/";

    private int _version;

    public Dictionary<string, FakeCollection> Collections { get; } = new(StringComparer.Ordinal);

    /// <summary>下一次寫入（依序）要直接傳回的結果；空的時照常處理。</summary>
    public Queue<RemoteResult> ForcedWrites { get; } = new();

    /// <summary>開啟連線、列出通訊錄或取得變更時要擲出的例外（一次）；沒有時照常處理。</summary>
    public ContactSyncException? NextFailure { get; set; }

    /// <summary>探索要擲出的例外；沒有時成功。</summary>
    public ContactSyncException? DiscoveryFailure { get; set; }

    /// <summary>收到的意圖，依順序。</summary>
    public List<ContactIntent> Applied { get; } = [];

    /// <summary>開啟連線的次數。</summary>
    public int Sessions { get; set; }

    public FakeCollection AddCollection(string name, string? displayName = null)
    {
        var collection = new FakeCollection(Base + name + "/", displayName ?? name);
        Collections[collection.Id] = collection;
        return collection;
    }

    /// <summary>以其他用戶端的身分放入（或取代）一個項目，傳回它的網址。</summary>
    public string Put(FakeCollection collection, string name, string content)
    {
        string id = collection.Id + name;
        collection.Items[id] = new FakeItem(NewETag(), content.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\r\n", StringComparison.Ordinal));
        return id;
    }

    public FakeItem Item(string id) => Collections.Values.Select(collection => collection.Items.GetValueOrDefault(id)).First(item => item is not null)!;

    public string NewETag() => "\"v" + (++_version).ToString(CultureInfo.InvariantCulture) + "\"";

    public void ThrowIfFailing()
    {
        if (NextFailure is { } failure)
        {
            NextFailure = null;
            throw failure;
        }
    }
}

/// <summary>以假伺服器實作的供應者；原文的解析交給 CardDAV 的供應者（不連線）。</summary>
internal sealed class FakeAddressBookProvider : IAddressBookProvider
{
    private readonly CardDavAddressBookProvider _parser = new(
        new DavConnector(new FakeDns(), TimeProvider.System, NullLoggerFactory.Instance),
        new NoSecrets(),
        CultureInfo.InvariantCulture);

    public FakeAddressBookProvider(FakeAddressBookServer server)
    {
        Server = server;
    }

    public FakeAddressBookServer Server { get; }

    public AddressBookSource Source => AddressBookSource.CardDav;

    public bool Supports(ContactSyncAccount account) => account.Connection.Incoming.Authentication == AuthenticationMethod.Password;

    public Task<ContactServiceDiscovery> DiscoverAsync(ContactSyncAccount account, ContactSyncEnableRequest request, CancellationToken cancellationToken)
    {
        if (Server.DiscoveryFailure is { } failure)
        {
            throw failure;
        }

        return Task.FromResult(new ContactServiceDiscovery(new Uri(FakeAddressBookServer.Base), Books()));
    }

    public Task<IAddressBookSession> OpenAsync(ContactSyncAccount account, CancellationToken cancellationToken)
    {
        Server.Sessions++;
        Server.ThrowIfFailing();
        return Task.FromResult<IAddressBookSession>(new Session(this));
    }

    public ParsedRemoteItem Parse(string id, string? content) => _parser.Parse(id, content);

    private List<RemoteAddressBook> Books() =>
    [
        .. Server.Collections.Values.Select(collection => new RemoteAddressBook(
            collection.Id,
            collection.Name,
            string.Empty,
            new AddressBookCapabilities
            {
                CanWrite = !collection.ReadOnly,
                Groups = collection.Version == "4.0" ? ContactGroupForm.VCardKind : ContactGroupForm.AddressBookServer,
                NewCardVersion = collection.Version,
                IncrementalSync = true,
            })),
    ];

    private sealed class Session(FakeAddressBookProvider provider) : IAddressBookSession
    {
        private FakeAddressBookServer Server => provider.Server;

        public Task<IReadOnlyList<RemoteAddressBook>> ListAddressBooksAsync(CancellationToken cancellationToken)
        {
            Server.ThrowIfFailing();
            return Task.FromResult<IReadOnlyList<RemoteAddressBook>>(provider.Books());
        }

        public Task<RemoteChanges> GetChangesAsync(RemoteAddressBookState book, IReadOnlyDictionary<string, string> knownVersions, CancellationToken cancellationToken)
        {
            Server.ThrowIfFailing();
            if (!Server.Collections.TryGetValue(book.Id, out FakeCollection? collection))
            {
                throw new ContactSyncException(ContactSyncFailure.ServiceNotFound) { AddressBookGone = true };
            }

            return Task.FromResult(new RemoteChanges(
                [.. collection.Items.Where(item => knownVersions.GetValueOrDefault(item.Key) != item.Value.ETag).Select(item => new RemoteMember(item.Key, item.Value.ETag))],
                [.. knownVersions.Keys.Where(id => !collection.Items.ContainsKey(id))],
                "token-" + collection.Items.Count.ToString(CultureInfo.InvariantCulture),
                null));
        }

        public async IAsyncEnumerable<IReadOnlyList<RemoteItem>> FetchAsync(RemoteAddressBookState book, IReadOnlyList<string> ids, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            FakeCollection collection = Server.Collections[book.Id];
            foreach (string[] batch in ids.Chunk(2))
            {
                yield return [.. batch.Select(id => collection.Items.TryGetValue(id, out FakeItem? item)
                    ? new RemoteItem(id, RemoteItemStatus.Fetched, item.ETag, item.Content)
                    : new RemoteItem(id, RemoteItemStatus.Missing, null, null))];
            }
        }

        public Task<RemoteResult> GetAsync(RemoteAddressBookState book, string id, CancellationToken cancellationToken)
        {
            FakeCollection? collection = Server.Collections.Values.FirstOrDefault(c => c.Items.ContainsKey(id));
            return Task.FromResult(collection is null
                ? RemoteResult.Of(RemoteOutcome.NotFound)
                : new RemoteResult(RemoteOutcome.Succeeded) { Item = Fetched(id, collection.Items[id]) });
        }

        public Task<RemoteResult> ApplyAsync(RemoteAddressBookState book, ContactIntent intent, CancellationToken cancellationToken)
        {
            Server.Applied.Add(intent);
            if (Server.ForcedWrites.TryDequeue(out RemoteResult? forced))
            {
                return Task.FromResult(forced);
            }

            FakeCollection collection = Server.Collections[book.Id];
            VCardVersion version = collection.Version == "4.0" ? VCardVersion.Version40 : VCardVersion.Version30;
            RemoteResult result = intent switch
            {
                CreateContactIntent create => Create(collection, create.ClientKey, VCardContacts.Create(create.Card, version, Fill(create.ClientKey)).ToText()),
                CreateGroupIntent group => Create(collection, group.ClientKey, VCardGroups.Create(group.Name, group.MemberUids, version == VCardVersion.Version40 ? VCardGroupForm.Kind : VCardGroupForm.AddressBookServer, version, Fill(group.ClientKey)).ToText()),
                UpdateContactIntent update => Write(collection, update.Target, document => VCardContacts.Apply(document, update.Before, update.After)),
                RenameGroupIntent rename => Write(collection, rename.Target, document => VCardGroups.Rename(document, rename.Name)),
                ChangeGroupMembersIntent members => Write(collection, members.Target, document => VCardGroups.RemoveMembers(VCardGroups.AddMembers(document, members.Add), members.Remove)),
                DeleteContactIntent delete => Delete(collection, delete.Target),
                DeleteGroupIntent delete => Delete(collection, delete.Target),
                _ => throw new ArgumentException("Unknown intent.", nameof(intent)),
            };
            return Task.FromResult(result);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private RemoteResult Create(FakeCollection collection, string key, string content)
        {
            string id = collection.Id + key + ".vcf";
            if (collection.Items.TryGetValue(id, out FakeItem? existing))
            {
                return provider.Parse(id, existing.Content).Uid == key
                    ? new RemoteResult(RemoteOutcome.Succeeded) { Item = Fetched(id, existing) }
                    : new RemoteResult(RemoteOutcome.VersionConflict) { StatusCode = 412 };
            }

            var item = new FakeItem(Server.NewETag(), content);
            collection.Items[id] = item;
            return new RemoteResult(RemoteOutcome.Succeeded) { Item = Fetched(id, item), StatusCode = 201 };
        }

        private RemoteResult Write(FakeCollection collection, RemoteVersion target, Func<VCardDocument, VCardDocument> change)
        {
            if (!collection.Items.TryGetValue(target.Id, out FakeItem? current))
            {
                return new RemoteResult(RemoteOutcome.NotFound) { StatusCode = 404 };
            }

            if (current.ETag != target.Version)
            {
                return new RemoteResult(RemoteOutcome.VersionConflict) { StatusCode = 412 };
            }

            var item = new FakeItem(Server.NewETag(), change(VCardDocument.Parse(target.Raw!).Document!).ToText());
            collection.Items[target.Id] = item;
            return new RemoteResult(RemoteOutcome.Succeeded) { Item = Fetched(target.Id, item), StatusCode = 204 };
        }

        private static RemoteResult Delete(FakeCollection collection, RemoteVersion target)
        {
            if (!collection.Items.TryGetValue(target.Id, out FakeItem? current))
            {
                return new RemoteResult(RemoteOutcome.NotFound) { StatusCode = 404 };
            }

            if (current.ETag != target.Version)
            {
                return new RemoteResult(RemoteOutcome.VersionConflict) { StatusCode = 412 };
            }

            collection.Items.Remove(target.Id);
            return new RemoteResult(RemoteOutcome.Succeeded) { StatusCode = 204 };
        }

        private static RemoteItem Fetched(string id, FakeItem item) => new(id, RemoteItemStatus.Fetched, item.ETag, item.Content);

        private static RandomFill Fill(string key)
        {
            Guid guid = Guid.Parse(key);
            return buffer => guid.TryWriteBytes(buffer, bigEndian: true, out _);
        }
    }

    private sealed class NoSecrets : ISecretStore
    {
        public SecretId Create(string value) => throw new NotSupportedException();

        public SecretReadResult Read(SecretId id) => new SecretFound("fictional-password");

        public void Replace(SecretId id, string value) => throw new NotSupportedException();

        public void Delete(SecretId id) => throw new NotSupportedException();
    }
}

/// <summary>固定的連線設定（以密碼登入）。</summary>
internal sealed class FixedAccountSettings : IAccountSettingsStore
{
    public static readonly AccountConnectionSettings Password = new(
        new ServerSettings("imap.example.com", 993, ConnectionSecurity.SslOnConnect, "user@example.com", AuthenticationMethod.Password, SecretId.New()),
        new ServerSettings("smtp.example.com", 465, ConnectionSecurity.SslOnConnect, "user@example.com", AuthenticationMethod.Password, SecretId.New()));

    public AccountSettingsReadResult Result { get; set; } = AccountSettingsReadResult.Loaded(Password);

    public Task<AccountSettingsReadResult> ReadAsync(AccountId account, CancellationToken cancellationToken = default) => Task.FromResult(Result);

    public Task<bool> WriteAsync(AccountId account, AccountConnectionSettings settings, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<IReadOnlySet<SecretId>> ListSecretsAsync(AccountId account, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}

/// <summary>可以由測試切換的網路可用性。</summary>
internal sealed class FakeNetwork : INetworkAvailability
{
    private readonly List<Action<bool>> _handlers = [];

    public bool IsAvailable { get; private set; } = true;

    public IDisposable Subscribe(Action<bool> changed)
    {
        _handlers.Add(changed);
        return new Unsubscriber(() => _handlers.Remove(changed));
    }

    public void Set(bool available)
    {
        IsAvailable = available;
        foreach (Action<bool> handler in _handlers.ToArray())
        {
            handler(available);
        }
    }

    private sealed class Unsubscriber(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }
}

/// <summary>可以由測試設定與解除的還原後暫停。</summary>
internal sealed class FakeRestoreHold : IRestoreHold
{
    private readonly List<Action<RestoreHoldState>> _handlers = [];

    public RestoreHoldState State { get; private set; } = RestoreHoldState.NotRestored;

    public bool IsHeld => State.IsHeld;

    public void Hold() => State = new RestoreHoldState(true, new RestoreOrigin(DateTimeOffset.UnixEpoch, BackupScope.UserData, "1.0"), DateTimeOffset.UnixEpoch, null);

    public IDisposable Subscribe(Action<RestoreHoldState> handler)
    {
        _handlers.Add(handler);
        return new Unsubscriber(() => _handlers.Remove(handler));
    }

    public Task ReleaseAsync(CancellationToken cancellationToken = default)
    {
        State = State with { IsHeld = false, ReleasedAt = DateTimeOffset.UnixEpoch };
        foreach (Action<RestoreHoldState> handler in _handlers.ToArray())
        {
            handler(State);
        }

        return Task.CompletedTask;
    }

    private sealed class Unsubscriber(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }
}

/// <summary>
/// 通訊錄同步的測試環境：記憶體中的資料庫（帳號 1 是以密碼登入的 IMAP 帳號）、聯絡人服務、假伺服器與供應者、手動前進的時間，
/// 以及不啟動迴圈的同步協調（每一輪由測試以 <see cref="RoundAsync"/> 執行）。退避的亂數固定為 0（等待時間是下限）。
/// </summary>
internal sealed class ContactSyncFixture : IAsyncDisposable
{
    public static readonly DateTimeOffset Start = new(2026, 12, 8, 9, 0, 0, TimeSpan.Zero);

    public ContactSyncFixture()
    {
        Storage.Connection.Execute("INSERT INTO account (id, address, display_name, identity_color, provider, sort_order, created_at) VALUES (1, 'user@example.com', 'User', 1, 'imap', 0, 0)");
        Book = new StorageContactBook(Storage, Storage, Time, Encoding.UTF8, CultureInfo.InvariantCulture);
        Provider = new FakeAddressBookProvider(Server);
        Sync = new ContactSyncCoordinator(new ContactSyncDependencies
        {
            Reader = Storage,
            Writer = Storage,
            Changes = Storage,
            Settings = Settings,
            Providers = [Provider],
            Contacts = Book,
            Network = Network,
            Time = Time,
            Loggers = NullLoggerFactory.Instance,
            RestoreHold = Hold,
            Random = () => 0,
        });
    }

    public static AccountId Account { get; } = new(1);

    public static CancellationToken Token => TestContext.Current.CancellationToken;

    public TestStorage Storage { get; } = new();

    public ManualTimeProvider Time { get; } = new(Start);

    public FakeAddressBookServer Server { get; } = new();

    public FakeAddressBookProvider Provider { get; }

    public FixedAccountSettings Settings { get; } = new();

    public FakeNetwork Network { get; } = new();

    public FakeRestoreHold Hold { get; } = new();

    public StorageContactBook Book { get; }

    public ContactSyncCoordinator Sync { get; }

    /// <summary>開啟同步（探索假伺服器上目前的通訊錄），必須成功。</summary>
    public async Task EnableAsync()
    {
        ContactSyncEnableResult result = await Sync.EnableAsync(Account, new ContactSyncEnableRequest(), Token);
        Assert.Equal(ContactSyncEnableOutcome.Enabled, result.Outcome);
    }

    public Task<ContactSyncStatus> RoundAsync() => Sync.SyncOnceAsync(Account, Token);

    /// <summary>名稱為 <paramref name="name"/> 的同步通訊錄。</summary>
    public async Task<AddressBook> BookAsync(string name) =>
        (await Book.ListAddressBooksAsync(Token)).Single(book => book.Name == name);

    public async Task<ContactEntry> ContactAsync(string displayName) =>
        (await Book.ListContactsAsync(ContactQuery.All, Token)).Single(entry => entry.Card.DisplayName == displayName);

    public int Count(string sql) => Storage.Connection.ExecuteScalar<int>(sql);

    public async ValueTask DisposeAsync()
    {
        await Sync.DisposeAsync();
        Storage.Dispose();
    }

    /// <summary>一張 vCard 3.0（CRLF），含 MailDesk 不認得的屬性。</summary>
    public static string Card(string uid, string name, string email, string? extra = null) =>
        $"BEGIN:VCARD\r\nVERSION:3.0\r\nUID:{uid}\r\nFN:{name}\r\nN:{name};;;;\r\nEMAIL;TYPE=WORK:{email}\r\nTEL;TYPE=CELL:0912-000-000\r\nX-UNKNOWN;FOO=bar:keep me\r\n{extra}END:VCARD\r\n";

    /// <summary>一張 Apple 形式的群組卡片（3.0）。</summary>
    public static string AppleGroup(string uid, string name, params string[] members) =>
        $"BEGIN:VCARD\r\nVERSION:3.0\r\nUID:{uid}\r\nFN:{name}\r\nN:{name};;;;\r\nX-ADDRESSBOOKSERVER-KIND:group\r\n{string.Concat(members.Select(member => $"X-ADDRESSBOOKSERVER-MEMBER:urn:uuid:{member}\r\n"))}END:VCARD\r\n";

    /// <summary>一張 vCard 4 形式的群組卡片。</summary>
    public static string KindGroup(string uid, string name, params string[] members) =>
        $"BEGIN:VCARD\r\nVERSION:4.0\r\nUID:urn:uuid:{uid}\r\nFN:{name}\r\nKIND:group\r\n{string.Concat(members.Select(member => $"MEMBER:urn:uuid:{member}\r\n"))}END:VCARD\r\n";
}
