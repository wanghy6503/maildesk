using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Contacts;

/// <summary>帳號設定中通訊錄的區段。</summary>
public sealed record ContactSyncSettings
{
    /// <summary>從未開啟過的帳號。</summary>
    public static ContactSyncSettings Off { get; } = new();

    /// <summary>同步這個帳號的通訊錄（預設關閉）。</summary>
    public bool Enabled { get; init; }

    /// <summary>探索成功的服務網址（CardDAV 的起點）；沒有時為 <see langword="null"/>。</summary>
    public Uri? ServiceUrl { get; init; }

    /// <summary>使用者輸入的 CardDAV 網址（只接受 https）；沒有時為 <see langword="null"/>。</summary>
    public Uri? UserUrl { get; init; }

    /// <summary>使用者確認過的服務主機（DNS 服務紀錄指向與電子郵件不同網域的主機時）；沒有時為 <see langword="null"/>。</summary>
    public string? ConfirmedHost { get; init; }

    /// <summary>已授予的 OAuth 範圍（OAuth 帳號）；依授予的順序。</summary>
    public IReadOnlyList<string> GrantedScopes { get; init; } = [];

    public bool Equals(ContactSyncSettings? other) =>
        other is not null
        && Enabled == other.Enabled
        && ServiceUrl == other.ServiceUrl
        && UserUrl == other.UserUrl
        && ConfirmedHost == other.ConfirmedHost
        && GrantedScopes.SequenceEqual(other.GrantedScopes, StringComparer.Ordinal);

    public override int GetHashCode() => HashCode.Combine(Enabled, ServiceUrl, UserUrl, ConfirmedHost, GrantedScopes.Count);
}

/// <summary>一個帳號的通訊錄同步的狀態。</summary>
public enum ContactSyncState
{
    /// <summary>沒有開啟同步。</summary>
    Off,

    /// <summary>正在同步（含送出待送出的變更）。</summary>
    Syncing,

    /// <summary>最近一次同步完成，等待下一次。</summary>
    Synced,

    /// <summary>暫時的錯誤，依退避等待重試（<see cref="ContactSyncStatus.NextAttemptAt"/>）。</summary>
    Retrying,

    /// <summary>伺服器拒絕帳密或權杖：需要重新登入；只影響通訊錄同步。</summary>
    NeedsSignIn,

    /// <summary>不會自動重試的錯誤（<see cref="ContactSyncStatus.Failure"/>），使用者「立即同步」時再試。</summary>
    Failed,

    /// <summary>帳號已停用：通訊錄保留、唯讀，不同步。</summary>
    AccountDisabled,

    /// <summary>還原後的暫停：不同步、不送出。</summary>
    RestoreHeld,
}

/// <summary>同步或開啟同步失敗的原因（介面依它說明）。</summary>
public enum ContactSyncFailure
{
    /// <summary>沒有失敗。</summary>
    None,

    /// <summary>無法連線、連線中斷或逾時。</summary>
    Unreachable,

    /// <summary>伺服器暫時無法服務（5xx、429 等）。</summary>
    ServerUnavailable,

    /// <summary>網址不是 https（只接受 https）。</summary>
    HttpsRequired,

    /// <summary>伺服器回傳的網址或轉址不屬於服務的網域，沒有送出帳密。</summary>
    OutsideOrigin,

    /// <summary>伺服器拒絕帳密或權杖。</summary>
    CredentialRejected,

    /// <summary>伺服器的憑證不受信任。</summary>
    CertificateUntrusted,

    /// <summary>找不到通訊錄服務。</summary>
    ServiceNotFound,

    /// <summary>服務在與電子郵件不同網域的主機上，送出帳密之前需要使用者確認那台主機（<see cref="ContactSyncStatus.Host"/>）。</summary>
    HostConfirmationRequired,

    /// <summary>伺服器拒絕存取（403）。</summary>
    Forbidden,

    /// <summary>伺服器的回應無法解讀或不預期。</summary>
    InvalidResponse,

    /// <summary>這種帳號還不能同步通訊錄（沒有供應者）。</summary>
    NotSupported,

    /// <summary>OAuth 帳號尚未授予通訊錄的範圍。</summary>
    ScopeNotGranted,

    /// <summary>帳號的連線設定或機密無法使用（需要重新設定或重新登入）。</summary>
    AccountUnusable,
}

/// <summary>一本在伺服器消失的通訊錄：它與它的聯絡人已在本機刪除，還沒送出的變更一併捨棄。</summary>
/// <param name="Name">通訊錄的名稱。</param>
/// <param name="DiscardedChanges">捨棄的待送出變更數。</param>
/// <param name="OccurredAt">發生的時間。</param>
public sealed record RemovedAddressBook(string Name, int DiscardedChanges, DateTimeOffset OccurredAt);

/// <summary>一個帳號的通訊錄同步的狀態，供帳號設定與需要處理中心顯示。</summary>
/// <param name="Account">帳號。</param>
/// <param name="State">狀態。</param>
public sealed record ContactSyncStatus(AccountId Account, ContactSyncState State)
{
    /// <summary>最近一次同步完成的時間；從未完成時為 <see langword="null"/>。</summary>
    public DateTimeOffset? LastCompletedAt { get; init; }

    /// <summary>失敗的原因（<see cref="ContactSyncState.Retrying"/>、<see cref="ContactSyncState.NeedsSignIn"/>、<see cref="ContactSyncState.Failed"/>）。</summary>
    public ContactSyncFailure Failure { get; init; }

    /// <summary>需要確認的主機（<see cref="ContactSyncFailure.HostConfirmationRequired"/>）；其他情形為 <see langword="null"/>。</summary>
    public string? Host { get; init; }

    /// <summary>連續失敗的次數。</summary>
    public int ConsecutiveFailures { get; init; }

    /// <summary>
    /// 錯誤已超過重試的上限（暫時的錯誤連續失敗 <see cref="ContactSyncLimits.FailuresBeforeAttention"/> 次，或不會自動重試的錯誤）：
    /// 帳號設定與需要處理中心顯示「通訊錄無法同步」與原因。
    /// </summary>
    public bool NeedsAttention { get; init; }

    /// <summary>下一次自動重試的時間；不會自動重試時為 <see langword="null"/>。</summary>
    public DateTimeOffset? NextAttemptAt { get; init; }

    /// <summary>還沒送到伺服器的變更數（不含需要處理的）。</summary>
    public int PendingChanges { get; init; }

    /// <summary>這次執行期間在伺服器消失、還有變更被捨棄的通訊錄；使用者確認（<see cref="IContactSync.AcknowledgeRemovedAddressBooks"/>）後清除。</summary>
    public IReadOnlyList<RemovedAddressBook> RemovedAddressBooks { get; init; } = [];
}

/// <summary>通訊錄同步的固定值。</summary>
public static class ContactSyncLimits
{
    /// <summary>自動同步的間隔。</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(30);

    /// <summary>開啟聯絡人檢視時，上次同步超過這麼久就同步一次。</summary>
    public static readonly TimeSpan StaleOnView = TimeSpan.FromMinutes(5);

    /// <summary>伺服器的 <c>Retry-After</c> 最多等這麼久。</summary>
    public static readonly TimeSpan MaxRetryAfter = TimeSpan.FromHours(1);

    /// <summary>暫時的錯誤連續失敗這麼多次之後，狀態列為需要處理。</summary>
    public const int FailuresBeforeAttention = 5;

    /// <summary>同一筆變更連續這麼多輪版本衝突之後列為需要處理。</summary>
    public const int ConflictRoundsBeforeAttention = 5;
}

/// <summary>開啟同步的輸入。</summary>
public sealed record ContactSyncEnableRequest
{
    /// <summary>使用者輸入的 CardDAV 網址（只接受 https）；沒有時依供應者描述的端點與探索。</summary>
    public Uri? Url { get; init; }

    /// <summary>使用者確認過的服務主機（上一次開啟回報需要確認時的主機）。</summary>
    public string? ConfirmedHost { get; init; }
}

/// <summary>開啟同步的結果種類。</summary>
public enum ContactSyncEnableOutcome
{
    /// <summary>已開啟：通訊錄已建立，第一次同步已開始。</summary>
    Enabled,

    /// <summary>探索失敗，維持關閉（<see cref="ContactSyncEnableResult.Failure"/>）。</summary>
    Failed,

    /// <summary>送出帳密之前需要使用者確認服務的主機（<see cref="ContactSyncEnableResult.Host"/>）；確認後帶著它再開啟一次。</summary>
    HostConfirmationRequired,

    /// <summary>還原後的暫停期間不連線（不探索、不開啟），維持關閉；解除暫停之後再開啟。</summary>
    PausedAfterRestore,
}

/// <summary>開啟同步的結果。</summary>
/// <param name="Outcome">結果種類。</param>
public sealed record ContactSyncEnableResult(ContactSyncEnableOutcome Outcome)
{
    /// <summary>失敗的原因。</summary>
    public ContactSyncFailure Failure { get; init; }

    /// <summary>需要確認的主機。</summary>
    public string? Host { get; init; }

    /// <summary>開啟時建立的通訊錄數。</summary>
    public int AddressBooks { get; init; }
}

/// <summary>關閉同步會移除的資料，供確認的文字使用。</summary>
/// <param name="Contacts">這個帳號同步下來的聯絡人數。</param>
/// <param name="PendingChanges">還沒送出、會捨棄的變更數。</param>
public sealed record ContactSyncDisableImpact(int Contacts, int PendingChanges);

/// <summary>待送出變更的識別碼。</summary>
public readonly record struct ContactChangeId(long Value);

/// <summary>需要處理的變更的種類。</summary>
public enum ContactChangeProblemKind
{
    /// <summary>連續版本衝突：變更仍然有效，可以再試一次或放棄。</summary>
    Conflict,

    /// <summary>對象已在伺服器刪除，修改沒有保存；聯絡人可以在這台電腦重新建立。</summary>
    DeletedOnServer,

    /// <summary>伺服器拒絕這筆變更，已放棄，本機回到伺服器的版本。</summary>
    Rejected,
}

/// <summary>一筆需要處理的變更。</summary>
/// <param name="Id">變更。</param>
/// <param name="Account">帳號。</param>
/// <param name="AddressBook">通訊錄。</param>
/// <param name="Kind">種類。</param>
/// <param name="Title">對象的名稱（建立變更時）。</param>
/// <param name="OccurredAt">變更建立的時間。</param>
public sealed record ContactChangeProblem(ContactChangeId Id, AccountId Account, AddressBookId AddressBook, ContactChangeProblemKind Kind, string Title, DateTimeOffset OccurredAt)
{
    /// <summary>變更的對象是群組（否則是聯絡人）。</summary>
    public bool IsGroup { get; init; }

    /// <summary>還在的聯絡人（版本衝突時）；其他情形為 <see langword="null"/>。</summary>
    public ContactId? Contact { get; init; }

    /// <summary>伺服器回應的狀態碼；沒有時為 <see langword="null"/>。</summary>
    public int? StatusCode { get; init; }

    /// <summary>伺服器說明的條件（例如 <c>no-uid-conflict</c>）；沒有時為 <see langword="null"/>。</summary>
    public string? Condition { get; init; }

    /// <summary>可以在這台電腦重新建立（對象已在伺服器刪除的聯絡人修改）。</summary>
    public bool CanRecreate { get; init; }
}

/// <summary>
/// 通訊錄的同步：開啟與關閉（帳號設定）、狀態、立即同步，以及需要處理的變更。開啟同步的帳號各有一個依序的同步迴圈，
/// 不與郵件同步共用執行者；同步時先送出待送出的變更，再取得伺服器的變更。
/// </summary>
/// <remarks>
/// 時機：開啟後立即、之後每 <see cref="ContactSyncLimits.Interval"/>、使用者立即同步、開啟聯絡人檢視而上次同步超過
/// <see cref="ContactSyncLimits.StaleOnView"/>、網路恢復與系統從睡眠恢復、有新的待送出變更。
/// 還原後的暫停期間不同步也不送出；帳號停用時停止，資料保留。
/// </remarks>
public interface IContactSync
{
    /// <summary>所有開啟過同步、或目前有狀態的帳號的狀態，依帳號識別碼。</summary>
    IReadOnlyList<ContactSyncStatus> Statuses { get; }

    /// <summary>帳號目前的狀態；沒有開啟同步時為 <see langword="null"/>。</summary>
    ContactSyncStatus? StatusOf(AccountId account);

    /// <summary>訂閱狀態的改變；處理常式在任意執行緒上呼叫，必須立即返回。釋放傳回值即取消訂閱。</summary>
    IDisposable Subscribe(Action<ContactSyncStatus> handler);

    /// <summary>需要處理的變更增加或減少之後引發，在任意執行緒上。</summary>
    event EventHandler? ProblemsChanged;

    /// <summary>帳號設定中通訊錄的區段；帳號不存在時為 <see langword="null"/>。</summary>
    Task<ContactSyncSettings?> GetSettingsAsync(AccountId account, CancellationToken cancellationToken = default);

    /// <summary>
    /// 開啟同步：先探索服務，成功後在一個交易中建立通訊錄並保存設定，再開始第一次同步。探索失敗時維持關閉並說明原因。
    /// 已開啟時重新探索並更新設定（例如使用者輸入了新的網址）。還原後的暫停期間不探索，以
    /// <see cref="ContactSyncEnableOutcome.PausedAfterRestore"/> 回報，設定不變。
    /// </summary>
    /// <exception cref="KeyNotFoundException">帳號不存在。</exception>
    Task<ContactSyncEnableResult> EnableAsync(AccountId account, ContactSyncEnableRequest request, CancellationToken cancellationToken = default);

    /// <summary>關閉同步會移除的資料（確認的文字）。</summary>
    Task<ContactSyncDisableImpact> GetDisableImpactAsync(AccountId account, CancellationToken cancellationToken = default);

    /// <summary>
    /// 關閉同步：停止同步，在一個交易中刪除這個帳號的通訊錄、聯絡人、群組與待送出的變更，並保存為關閉。伺服器上的資料不受影響。
    /// </summary>
    Task DisableAsync(AccountId account, CancellationToken cancellationToken = default);

    /// <summary>使用者的「立即同步」：重設退避並立即同步（包含不會自動重試的錯誤）。</summary>
    void SyncNow(AccountId account);

    /// <summary>開啟了聯絡人檢視：上次同步超過 <see cref="ContactSyncLimits.StaleOnView"/> 的帳號立即同步。</summary>
    void ContactsViewOpened();

    /// <summary>系統從睡眠恢復：重設退避並立即同步。</summary>
    void SystemResumed();

    /// <summary>使用者確認了帳號狀態中消失的通訊錄（<see cref="ContactSyncStatus.RemovedAddressBooks"/>），清除它們。</summary>
    void AcknowledgeRemovedAddressBooks(AccountId account);

    /// <summary>需要處理的變更，依建立的時間由新到舊。</summary>
    Task<IReadOnlyList<ContactChangeProblem>> GetProblemsAsync(CancellationToken cancellationToken = default);

    /// <summary>「再試一次」：版本衝突的變更回到等待送出，並立即同步。</summary>
    /// <returns>找到可以再試的變更。</returns>
    Task<bool> RetryAsync(ContactChangeId change, CancellationToken cancellationToken = default);

    /// <summary>
    /// 「放棄這項修改」（版本衝突）或確認已放棄的變更：刪除這筆變更；還有效的變更被放棄時，本機的顯示回到伺服器的版本。
    /// </summary>
    /// <returns>找到並刪除了變更。</returns>
    Task<bool> DiscardAsync(ContactChangeId change, CancellationToken cancellationToken = default);

    /// <summary>
    /// 「在這台電腦重新建立」：對象已在伺服器刪除的聯絡人，以修改後的欄位在「這台電腦」新增（位址已屬於另一位手動聯絡人時合併），並刪除這筆變更。
    /// </summary>
    /// <returns>新增或合併的聯絡人；變更不存在或不能重新建立時為 <see langword="null"/>。</returns>
    /// <exception cref="ContactValidationException">修改後的欄位沒有合法的電子郵件位址。</exception>
    Task<ContactId?> RecreateOnThisComputerAsync(ContactChangeId change, CancellationToken cancellationToken = default);
}
