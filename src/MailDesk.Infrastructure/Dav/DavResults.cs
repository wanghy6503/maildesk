using MailDesk.Core.Accounts;

namespace MailDesk.Infrastructure.Dav;

/// <summary>讀取或寫入一個資源的結果種類。</summary>
public enum DavResourceOutcome
{
    /// <summary>成功（2xx）。</summary>
    Succeeded,

    /// <summary>版本衝突（412）：<c>If-Match</c> 的 ETag 已過期，或 <c>If-None-Match: *</c> 時同名的資源已存在。</summary>
    VersionConflict,

    /// <summary>資源不存在（404、410）。</summary>
    NotFound,

    /// <summary>
    /// 伺服器拒絕這次寫入（403、409、413、415 與其他 4xx）：內容不被接受、超過上限、沒有權限，或違反伺服器的條件
    /// （例如同一個 <c>UID</c> 已經被其他資源使用，見 <see cref="DavResourceResult.Condition"/>）。重送同樣的內容不會成功。
    /// </summary>
    Rejected,

    /// <summary>暫時的錯誤（5xx、408、429、逾時、無法連線、連線中斷）；可能附有 <see cref="DavResourceResult.RetryAfter"/>。</summary>
    Transient,

    /// <summary>伺服器拒絕帳密或權杖（401）；可以取得新的權杖後重送。</summary>
    CredentialRejected,

    /// <summary>只用於讀取：資源超過大小上限，沒有讀取內容。</summary>
    TooLarge,
}

/// <summary>讀取（GET）、建立、修改或刪除一個資源的結果。</summary>
/// <param name="Outcome">結果的種類。</param>
/// <param name="Href">資源的網址（正規化的絕對網址；建立時是新資源的網址）。</param>
public sealed record DavResourceResult(DavResourceOutcome Outcome, Uri Href)
{
    /// <summary>伺服器回應的狀態碼；沒有收到回應（逾時、連線錯誤）時為 <see langword="null"/>。</summary>
    public int? StatusCode { get; init; }

    /// <summary>成功時伺服器回傳的 ETag（含引號，弱 ETag 帶 <c>W/</c>）；沒有回傳時為 <see langword="null"/>。</summary>
    public string? ETag { get; init; }

    /// <summary>寫入成功但沒有可以用於下一次條件寫入的 ETag（沒有回傳或是弱 ETag）：伺服器可能改寫了內容，需要讀回。</summary>
    public bool NeedsReadBack { get; init; }

    /// <summary>讀取成功時的內容（換行一律是 CRLF）；其他情形為 <see langword="null"/>。</summary>
    public string? Content { get; init; }

    /// <summary>伺服器以 <c>Retry-After</c> 要求的等待時間；上限由呼叫端決定。</summary>
    public TimeSpan? RetryAfter { get; init; }

    /// <summary>錯誤回應中伺服器說明的條件元素的名稱（例如 <c>no-uid-conflict</c>）；沒有時為 <see langword="null"/>。</summary>
    public string? Condition { get; init; }

    /// <summary>不成功時的錯誤分類，供退避與日誌使用；成功時為 <see langword="null"/>。</summary>
    public MailError? Error { get; init; }
}

/// <summary>以網址清單讀取的一個資源的狀態。</summary>
public enum DavFetchStatus
{
    /// <summary>取得內容與 ETag。</summary>
    Fetched,

    /// <summary>內容超過大小上限，沒有回傳內容。</summary>
    TooLarge,

    /// <summary>資源已不存在（伺服器回 404，或回應中沒有這個網址）。</summary>
    Missing,
}

/// <summary>以網址清單讀取的一個資源。</summary>
/// <param name="Href">資源的網址（正規化的絕對網址）。</param>
/// <param name="Status">讀取的狀態。</param>
/// <param name="ETag">取得內容時的 ETag；伺服器沒有提供時為 <see langword="null"/>。</param>
/// <param name="Content">內容（換行一律是 CRLF）；只有 <see cref="DavFetchStatus.Fetched"/> 有。</param>
public sealed record DavFetchedResource(Uri Href, DavFetchStatus Status, string? ETag, string? Content);

/// <summary>一個集合上次同步留下的狀態。</summary>
/// <param name="Collection">集合的網址。</param>
/// <param name="SyncToken">上次保存的同步權杖；沒有時為 <see langword="null"/>（伺服器支援時以空的權杖完整列出）。</param>
/// <param name="CTag">上次保存的 <c>getctag</c>；沒有時為 <see langword="null"/>。</param>
/// <param name="SyncCollectionSupported">
/// 是否嘗試以同步報告取得變更：伺服器的 <c>supported-report-set</c> 列出它，或沒有提供這個屬性。
/// 為 <see langword="false"/> 時直接比對 <c>getctag</c> 與每個資源的 <c>getetag</c>。
/// </param>
public sealed record DavCollectionState(Uri Collection, string? SyncToken, string? CTag, bool SyncCollectionSupported = true);

/// <summary>變更是怎麼取得的。</summary>
public enum DavChangeSource
{
    /// <summary>以上次的同步權杖取得增量的變更。</summary>
    Incremental,

    /// <summary>以空的權杖完整列出，再與本機已知的資源比對。</summary>
    Initial,

    /// <summary><c>getctag</c> 與上次相同，沒有變更。</summary>
    Unchanged,

    /// <summary>列出所有資源的 <c>getetag</c> 與本機已知的比對。</summary>
    Compared,
}

/// <summary>集合中一個新增或改變的資源（尚未讀取內容）。</summary>
/// <param name="Href">資源的網址（正規化的絕對網址）。</param>
/// <param name="ETag">列出時的 ETag；伺服器沒有提供時為 <see langword="null"/>。讀取時以讀取回應的 ETag 為準。</param>
public sealed record DavMember(Uri Href, string? ETag);

/// <summary>
/// 一個集合的變更：新增或改變的資源（之後以 <see cref="DavClient.FetchAsync"/> 分批讀取）、消失的網址，
/// 以及這一輪全部寫入本機之後要保存的新權杖或 <c>getctag</c>。
/// </summary>
/// <param name="Changed">新增或改變的資源；ETag 與本機已知的相同者不列出。</param>
/// <param name="Removed">在伺服器已消失的網址。</param>
/// <param name="SyncToken">要保存的同步權杖；伺服器不支援同步報告時為 <see langword="null"/>。</param>
/// <param name="CTag">要保存的 <c>getctag</c>；以同步報告取得時為 <see langword="null"/>（不需要），保存時也以它取代舊值。</param>
/// <param name="Source">變更是怎麼取得的。</param>
/// <param name="SyncCollectionSupported">伺服器支援同步報告；回應不支援時為 <see langword="false"/>，呼叫端可以記錄下來。</param>
/// <param name="SyncTokenRejected">上次的同步權杖被伺服器判定無效（已捨棄，改以比對取得變更）。</param>
public sealed record DavChanges(
    IReadOnlyList<DavMember> Changed,
    IReadOnlyList<Uri> Removed,
    string? SyncToken,
    string? CTag,
    DavChangeSource Source,
    bool SyncCollectionSupported,
    bool SyncTokenRejected);
