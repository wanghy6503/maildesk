using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Sync;

/// <summary>帳號狀態：同步執行者呈現的帳號狀況。</summary>
public enum AccountSyncState
{
    /// <summary>使用者停用；沒有任何連線，郵件仍然顯示。使用者可以啟用。</summary>
    Disabled,

    /// <summary>連線設定無法使用、參照的機密不存在，或 OAuth 用戶端登錄無效。使用者要重新設定。</summary>
    NeedsSetup,

    /// <summary>密碼或權杖重試後仍被拒、refresh token 失效，或機密無法解密。使用者要重新登入。</summary>
    NeedsReauthorization,

    /// <summary>
    /// 憑證不受信任、供應者或組織不允許（政策），或伺服器與協定錯誤超過重試上限。
    /// 依 <see cref="AccountSyncStatus.Error"/> 的原因：檢視憑證、查看說明或重試。
    /// </summary>
    NeedsAttention,

    /// <summary>正在建立連線。</summary>
    Connecting,

    /// <summary>正在執行同步步驟；進度在 <see cref="AccountSyncStatus.Activity"/>。</summary>
    Syncing,

    /// <summary>已連線，沒有待做的同步工作。使用者可以立即同步。</summary>
    Synced,

    /// <summary>
    /// 網路無法使用或連線失敗，等待重試（<see cref="AccountSyncStatus.NextAttemptAt"/>；沒有時等待網路恢復）。使用者可以立即重試。
    /// </summary>
    Offline,

    /// <summary>
    /// 設定檔由備份還原、使用者還沒有恢復同步與遠端寫入：同步執行者不啟動，沒有任何連線。重新登入不會離開這個狀態；
    /// 使用者在還原核對中恢復之後，啟用的帳號開始同步。
    /// </summary>
    RestoreHeld,
}

/// <summary>同步執行者正在做的事的種類。</summary>
public enum SyncActivityKind
{
    /// <summary>列出伺服器上的資料夾並寫成集合。</summary>
    ListingFolders,

    /// <summary>同步一個資料夾。</summary>
    SyncingFolder,
}

/// <summary>同步執行者目前的步驟與進度。</summary>
/// <param name="Kind">正在做的事。</param>
/// <param name="Pass">完整的一輪或快速同步。</param>
/// <param name="Folder">正在同步的資料夾；列出資料夾時為 <see langword="null"/>。</param>
/// <param name="Step">目前步驟的用途；列出資料夾或尚未開始步驟時為 <see langword="null"/>。</param>
/// <param name="Processed">這個資料夾這一輪已處理的郵件（UID）數。</param>
/// <param name="EstimatedTotal">
/// 這個資料夾這一輪估計要處理的總數：已處理數加上剩下的步驟涵蓋的 UID 數。步驟可能在執行中增減，所以只是估計；
/// 無法估計時為 <see langword="null"/>。
/// </param>
public sealed record SyncActivity(SyncActivityKind Kind, SyncPass Pass, FolderId? Folder, SyncStepPurpose? Step, long Processed, long? EstimatedTotal);

/// <summary>
/// 一個帳號的同步狀態快照。只在記憶體中，供狀態列、資料夾窗格與通知使用；每次改變都發布新的快照。
/// </summary>
public sealed record AccountSyncStatus
{
    /// <summary>帳號。</summary>
    public required AccountId Account { get; init; }

    /// <summary>帳號狀態。</summary>
    public required AccountSyncState State { get; init; }

    /// <summary>目前的步驟與進度；只在 <see cref="AccountSyncState.Syncing"/> 時有值。</summary>
    public SyncActivity? Activity { get; init; }

    /// <summary>這次執行中最近一次完成完整一輪的時間；還沒有時為 <see langword="null"/>。</summary>
    public DateTimeOffset? LastFullRoundCompletedAt { get; init; }

    /// <summary>
    /// 造成目前狀態的錯誤：需要設定、需要重新授權、需要處理與離線時說明原因（憑證不受信任時附有憑證資訊）；
    /// 其他狀態為 <see langword="null"/>。
    /// </summary>
    public MailError? Error { get; init; }

    /// <summary>離線時下一次自動重試的時間；等待網路恢復或使用者的動作時為 <see langword="null"/>。</summary>
    public DateTimeOffset? NextAttemptAt { get; init; }

    /// <summary>
    /// 目前無法同步、正依自己的退避略過的資料夾。資料夾的錯誤不改變帳號狀態，只列在這裡。
    /// </summary>
    public IReadOnlyList<FolderId> FailingFolders { get; init; } = [];
}

/// <summary>停止一個帳號的同步執行者的原因。</summary>
public enum AccountStopReason
{
    /// <summary>使用者停用帳號：狀態成為 <see cref="AccountSyncState.Disabled"/>。</summary>
    Disabled,

    /// <summary>帳號被移除：不再發布它的狀態。</summary>
    Removed,
}

/// <summary>
/// 帳號同步的控制與狀態：每個啟用的帳號有一個同步執行者，由監督者啟動與停止。
/// 介面訂閱狀態；帳號的用例在使用者的動作之後呼叫對應的方法。所有方法都可以從任何執行緒呼叫。
/// </summary>
public interface IMailSyncService
{
    /// <summary>目前已知的每個帳號的狀態。</summary>
    IReadOnlyList<AccountSyncStatus> Statuses { get; }

    /// <summary>帳號目前的狀態；監督者不知道這個帳號時為 <see langword="null"/>。</summary>
    AccountSyncStatus? StatusOf(AccountId account);

    /// <summary>
    /// 訂閱狀態的改變。處理常式在同步執行者的執行緒上依序呼叫，必須立即返回（介面自行轉到介面執行緒）；
    /// 它擲出的例外記錄後忽略。釋放傳回值即取消訂閱。
    /// </summary>
    IDisposable Subscribe(Action<AccountSyncStatus> handler);

    /// <summary>為帳號啟動同步執行者（新增帳號、啟用帳號）；已在執行時不做任何事。</summary>
    Task StartAccountAsync(AccountId account, CancellationToken cancellationToken = default);

    /// <summary>
    /// 停止帳號的同步執行者（停用、移除帳號）：不再開始新的步驟，IDLE 以 DONE 結束，連線在 2 秒內登出，
    /// 已排入寫入者的寫入照常完成。完成時已沒有任何連線。
    /// </summary>
    Task StopAccountAsync(AccountId account, AccountStopReason reason, CancellationToken cancellationToken = default);

    /// <summary>使用者要求立即同步：在目前的步驟之後開始完整的一輪，並重試所有正在退避的資料夾。</summary>
    void SyncNow(AccountId account);

    /// <summary>
    /// 使用者要求重試（離線時的「立即重試」、需要處理時的「重試」）：重設退避，捨棄可能已失效的連線，回到連線中。
    /// </summary>
    void Retry(AccountId account);

    /// <summary>
    /// 帳號的連線設定、機密或放行的憑證改變了（修改設定、重新登入、放行憑證之後）：重新讀取設定，重設退避並重新連線。
    /// </summary>
    void SettingsChanged(AccountId account);

    /// <summary>系統從睡眠恢復：所有帳號重設退避，捨棄可能已失效的連線並重新連線。</summary>
    void SystemResumed();
}
