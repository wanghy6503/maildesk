using MailDesk.Core.Accounts;
using MailDesk.Core.Contacts;
using MailDesk.Core.Mailbox;

namespace MailDesk.Infrastructure.Contacts.Sync;

/// <summary>伺服器原文的格式。</summary>
public enum ContactRawFormat
{
    /// <summary>vCard 2.1：可以讀取，不寫回（聯絡人唯讀）。</summary>
    VCard21,

    /// <summary>vCard 3.0。</summary>
    VCard30,

    /// <summary>vCard 4.0。</summary>
    VCard40,

    /// <summary>Google People API 的 Person JSON。</summary>
    GooglePerson,

    /// <summary>Microsoft Graph 的 Contact JSON。</summary>
    MicrosoftContact,
}

/// <summary>供應者看到的帳號：同步需要的身分、連線設定與通訊錄的設定。</summary>
/// <param name="Id">帳號。</param>
/// <param name="Address">帳號的電子郵件位址。</param>
/// <param name="Provider">帳號的供應者種類（<c>imap</c>、<c>gmail</c>、<c>microsoft</c>）。</param>
/// <param name="Connection">連線設定（帳密的參照與放行的憑證）。</param>
/// <param name="Settings">帳號設定中通訊錄的區段。</param>
public sealed record ContactSyncAccount(AccountId Id, string Address, string Provider, AccountConnectionSettings Connection, ContactSyncSettings Settings)
{
    /// <summary>電子郵件位址的網域（小寫）；位址沒有 <c>@</c> 時是空字串。</summary>
    public string Domain => Address.LastIndexOf('@') is int at and >= 0 ? Address[(at + 1)..].Trim().ToLowerInvariant() : string.Empty;
}

/// <summary>伺服器上的一本通訊錄。</summary>
/// <param name="Id">伺服器上的識別（CardDAV 是集合的網址）。</param>
/// <param name="Name">名稱（伺服器沒有提供時由供應者決定替代的名稱，例如網址的最後一段）。</param>
/// <param name="Description">說明；可以是空的。</param>
/// <param name="Capabilities">能力描述。</param>
public sealed record RemoteAddressBook(string Id, string Name, string Description, AddressBookCapabilities Capabilities);

/// <summary>同步一本通訊錄時供應者需要的狀態：上次保存的權杖與 <c>getctag</c>，以及目前的能力描述。</summary>
/// <param name="Id">伺服器上的識別。</param>
/// <param name="SyncToken">上次保存的同步權杖；沒有時為 <see langword="null"/>。</param>
/// <param name="CTag">上次保存的 <c>getctag</c>；沒有時為 <see langword="null"/>。</param>
/// <param name="Capabilities">能力描述（群組的形式已依通訊錄中已有的群組決定）。</param>
public sealed record RemoteAddressBookState(string Id, string? SyncToken, string? CTag, AddressBookCapabilities Capabilities);

/// <summary>一個新增或改變的項目（尚未讀取內容）。</summary>
/// <param name="Id">項目的識別（CardDAV 是資源的網址）。</param>
/// <param name="Version">列出時的版本（ETag）；沒有時為 <see langword="null"/>。</param>
public sealed record RemoteMember(string Id, string? Version);

/// <summary>一本通訊錄從上次同步之後的變更。</summary>
/// <param name="Changed">新增或改變的項目；版本與本機已知的相同者不列出。</param>
/// <param name="Removed">在伺服器已消失的項目。</param>
/// <param name="SyncToken">這一輪全部寫入之後要保存的同步權杖（沒有時清除）。</param>
/// <param name="CTag">這一輪全部寫入之後要保存的 <c>getctag</c>（沒有時清除）。</param>
public sealed record RemoteChanges(IReadOnlyList<RemoteMember> Changed, IReadOnlyList<string> Removed, string? SyncToken, string? CTag)
{
    /// <summary>伺服器支援增量同步（回報不支援時為否，能力描述據此更新）。</summary>
    public bool IncrementalSync { get; init; } = true;
}

/// <summary>讀取一個項目的狀態。</summary>
public enum RemoteItemStatus
{
    /// <summary>取得內容與版本。</summary>
    Fetched,

    /// <summary>內容超過大小上限，沒有讀取：以無法解讀保留。</summary>
    TooLarge,

    /// <summary>項目已不存在。</summary>
    Missing,
}

/// <summary>伺服器上的一個項目（聯絡人或群組）。</summary>
/// <param name="Id">識別。</param>
/// <param name="Status">讀取的狀態。</param>
/// <param name="Version">版本（ETag）；沒有時為 <see langword="null"/>。</param>
/// <param name="Content">原文；只有 <see cref="RemoteItemStatus.Fetched"/> 有。</param>
public sealed record RemoteItem(string Id, RemoteItemStatus Status, string? Version, string? Content);

/// <summary>原文解析的結果。</summary>
/// <param name="Format">原文的格式。</param>
/// <param name="Card">欄位；無法解讀時只有名稱（<see cref="ContactCard.DisplayName"/>）。</param>
public sealed record ParsedRemoteItem(ContactRawFormat Format, ContactCard Card)
{
    /// <summary>原文可以解讀。</summary>
    public bool Readable { get; init; } = true;

    /// <summary>群組以它指稱這位聯絡人（vCard 的 <c>UID</c>，或供應者的識別碼）；沒有時為 <see langword="null"/>。</summary>
    public string? Uid { get; init; }

    /// <summary>是群組；名稱是 <see cref="ContactCard.DisplayName"/>。</summary>
    public bool IsGroup { get; init; }

    /// <summary>群組的形式（只有群組有）。</summary>
    public ContactGroupForm? GroupForm { get; init; }

    /// <summary>群組的成員（成員的 <see cref="Uid"/>，比對時不分大小寫）；不是群組時是空的。</summary>
    public IReadOnlyList<string> MemberUids { get; init; } = [];
}

/// <summary>伺服器上一個項目的目前版本。</summary>
/// <param name="Id">識別。</param>
/// <param name="Version">版本（ETag）；沒有時為 <see langword="null"/>（不帶條件寫入不會發生：沒有版本時以讀回取得）。</param>
/// <param name="Raw">最後確認的原文；沒有時為 <see langword="null"/>。</param>
public sealed record RemoteVersion(string Id, string? Version, string? Raw);

/// <summary>要送到伺服器的一個意圖。</summary>
public abstract record ContactIntent;

/// <summary>新增聯絡人。</summary>
/// <param name="ClientKey">這個新增的穩定識別（UUID）：重送同一個新增時不變，CardDAV 以它作為資源名稱與 <c>UID</c>，讀回時以它判斷是不是自己先前的寫入。</param>
/// <param name="Card">欄位。</param>
public sealed record CreateContactIntent(string ClientKey, ContactCard Card) : ContactIntent;

/// <summary>修改聯絡人：只寫入 <paramref name="Before"/> 與 <paramref name="After"/> 不同的欄位。</summary>
/// <param name="Target">伺服器的目前版本（最後確認的原文）。</param>
/// <param name="Before">原文的欄位。</param>
/// <param name="After">要寫入的欄位：原文的欄位，使用者變更的欄位改為本機的值。</param>
public sealed record UpdateContactIntent(RemoteVersion Target, ContactCard Before, ContactCard After) : ContactIntent;

/// <summary>刪除聯絡人（帶版本的條件）。</summary>
public sealed record DeleteContactIntent(RemoteVersion Target) : ContactIntent;

/// <summary>新增群組。</summary>
/// <param name="ClientKey">同 <see cref="CreateContactIntent.ClientKey"/>。</param>
/// <param name="Name">名稱。</param>
/// <param name="MemberUids">成員的 <see cref="ParsedRemoteItem.Uid"/>。</param>
public sealed record CreateGroupIntent(string ClientKey, string Name, IReadOnlyList<string> MemberUids) : ContactIntent;

/// <summary>群組改名。</summary>
public sealed record RenameGroupIntent(RemoteVersion Target, string Name) : ContactIntent;

/// <summary>刪除群組（成員不刪除）。</summary>
public sealed record DeleteGroupIntent(RemoteVersion Target) : ContactIntent;

/// <summary>加入與移出群組的成員（成員的 <see cref="ParsedRemoteItem.Uid"/>）。</summary>
public sealed record ChangeGroupMembersIntent(RemoteVersion Target, IReadOnlyList<string> Add, IReadOnlyList<string> Remove) : ContactIntent;

/// <summary>讀取或寫入一個項目的結果種類。</summary>
public enum RemoteOutcome
{
    /// <summary>成功。</summary>
    Succeeded,

    /// <summary>版本衝突（412，或供應者的版本不符）。</summary>
    VersionConflict,

    /// <summary>對象不存在（404、410）。</summary>
    NotFound,

    /// <summary>伺服器拒絕（403、409 與其他 4xx、內容不被接受、超過上限）：重送同樣的內容不會成功。</summary>
    Rejected,

    /// <summary>暫時的錯誤（網路、5xx、429）；可能附有 <see cref="RemoteResult.RetryAfter"/>。</summary>
    Transient,

    /// <summary>伺服器拒絕帳密或權杖。</summary>
    CredentialRejected,
}

/// <summary>讀取或寫入一個項目的結果。</summary>
/// <param name="Outcome">結果種類。</param>
public sealed record RemoteResult(RemoteOutcome Outcome)
{
    /// <summary>
    /// 成功時伺服器目前的版本：新增與修改是寫入後的項目（伺服器可能改寫內容，以讀回的為準），讀取是讀到的項目；刪除時為 <see langword="null"/>。
    /// </summary>
    public RemoteItem? Item { get; init; }

    /// <summary>伺服器回應的狀態碼。</summary>
    public int? StatusCode { get; init; }

    /// <summary>伺服器說明的條件（例如 <c>no-uid-conflict</c>）。</summary>
    public string? Condition { get; init; }

    /// <summary>伺服器以 <c>Retry-After</c> 要求的等待時間（上限由同步套用）。</summary>
    public TimeSpan? RetryAfter { get; init; }

    /// <summary>失敗的原因（暫時錯誤與帳密被拒時）。</summary>
    public ContactSyncFailure Failure { get; init; }

    /// <summary>以種類建立。</summary>
    public static RemoteResult Of(RemoteOutcome outcome) => new(outcome);
}

/// <summary>
/// 同步或探索失敗。<see cref="Failure"/> 決定處理：暫時的錯誤退避重試，帳密被拒依重試的規則，其他的需要處理。
/// 訊息只含原因與狀態碼，不含網址、帳密或伺服器的內容。
/// </summary>
public sealed class ContactSyncException : Exception
{
    public ContactSyncException()
        : this(ContactSyncFailure.InvalidResponse)
    {
    }

    public ContactSyncException(string message)
        : base(message)
    {
    }

    public ContactSyncException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public ContactSyncException(ContactSyncFailure failure, Exception? innerException = null)
        : base("Contact sync failed: " + failure, innerException)
    {
        Failure = failure;
    }

    /// <summary>原因。</summary>
    public ContactSyncFailure Failure { get; }

    /// <summary>伺服器回應的狀態碼。</summary>
    public int? StatusCode { get; init; }

    /// <summary>伺服器以 <c>Retry-After</c> 要求的等待時間。</summary>
    public TimeSpan? RetryAfter { get; init; }

    /// <summary>需要確認的主機（<see cref="ContactSyncFailure.HostConfirmationRequired"/>）。</summary>
    public string? Host { get; init; }

    /// <summary>通訊錄（集合）已在伺服器消失：在本機刪除它。</summary>
    public bool AddressBookGone { get; init; }

    /// <summary>暫時的錯誤：退避後重試。</summary>
    public bool IsTransient => Failure is ContactSyncFailure.Unreachable or ContactSyncFailure.ServerUnavailable;
}

/// <summary>探索的結果：要保存的服務網址與找到的通訊錄。</summary>
/// <param name="ServiceUrl">之後連線的服務網址（CardDAV 的起點）；不以網址連線的供應者為 <see langword="null"/>。</param>
/// <param name="AddressBooks">找到的通訊錄。</param>
public sealed record ContactServiceDiscovery(Uri? ServiceUrl, IReadOnlyList<RemoteAddressBook> AddressBooks);

/// <summary>
/// 通訊錄的供應者（CardDAV、Google、Microsoft）：探索與連線、列出通訊錄、取得變更、讀取與套用意圖，以及原文的解析。
/// 供應者只處理伺服器；本機的資料、合併與投影由同步負責。新增供應者只需要實作這個介面並登錄。
/// </summary>
public interface IAddressBookProvider
{
    /// <summary>來源。</summary>
    AddressBookSource Source { get; }

    /// <summary>這個供應者負責的帳號（例如 CardDAV 負責以密碼登入的帳號）。</summary>
    bool Supports(ContactSyncAccount account);

    /// <summary>開啟同步時的探索。</summary>
    /// <exception cref="ContactSyncException">找不到服務、無法連線、帳密被拒、需要確認主機等。</exception>
    Task<ContactServiceDiscovery> DiscoverAsync(ContactSyncAccount account, ContactSyncEnableRequest request, CancellationToken cancellationToken);

    /// <summary>為一輪同步建立連線；用完釋放。</summary>
    /// <exception cref="ContactSyncException">帳號的設定或帳密無法使用。</exception>
    Task<IAddressBookSession> OpenAsync(ContactSyncAccount account, CancellationToken cancellationToken);

    /// <summary>解析原文；不擲出例外（無法解讀時 <see cref="ParsedRemoteItem.Readable"/> 為否，名稱以寬鬆的讀取或識別的最後一段代替）。</summary>
    /// <param name="id">項目的識別（無法解讀時的替代名稱）。</param>
    /// <param name="content">原文；太大而沒有讀取時為 <see langword="null"/>。</param>
    ParsedRemoteItem Parse(string id, string? content);
}

/// <summary>一輪同步的連線。所有方法依序呼叫，不同時呼叫。</summary>
public interface IAddressBookSession : IAsyncDisposable
{
    /// <summary>目前的通訊錄（用於偵測新增與消失）。</summary>
    /// <exception cref="ContactSyncException">失敗。</exception>
    Task<IReadOnlyList<RemoteAddressBook>> ListAddressBooksAsync(CancellationToken cancellationToken);

    /// <summary>一本通訊錄從上次同步之後的變更。</summary>
    /// <param name="book">上次的狀態。</param>
    /// <param name="knownVersions">本機已有的項目與版本（不含還沒送出的新項目）。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <exception cref="ContactSyncException">失敗；通訊錄已消失時 <see cref="ContactSyncException.AddressBookGone"/> 為真。</exception>
    Task<RemoteChanges> GetChangesAsync(RemoteAddressBookState book, IReadOnlyDictionary<string, string> knownVersions, CancellationToken cancellationToken);

    /// <summary>分批讀取項目；每個要求的識別在它的那一批中恰好有一筆結果。</summary>
    /// <exception cref="ContactSyncException">失敗。</exception>
    IAsyncEnumerable<IReadOnlyList<RemoteItem>> FetchAsync(RemoteAddressBookState book, IReadOnlyList<string> ids, CancellationToken cancellationToken);

    /// <summary>讀取一個項目（衝突時讀回）。</summary>
    Task<RemoteResult> GetAsync(RemoteAddressBookState book, string id, CancellationToken cancellationToken);

    /// <summary>套用一個意圖並傳回分類的結果；成功時附上伺服器的新版本。</summary>
    Task<RemoteResult> ApplyAsync(RemoteAddressBookState book, ContactIntent intent, CancellationToken cancellationToken);
}
