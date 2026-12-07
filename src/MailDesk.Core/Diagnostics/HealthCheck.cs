using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Diagnostics;

/// <summary>健康檢查一個項目的結果，依嚴重程度由輕到重排列。</summary>
public enum HealthStatus
{
    Ok,
    Warning,
    Error,
}

/// <summary>健康檢查的範圍：手動執行時做完整的檢查，啟動後的背景檢查只做不耗時的項目。</summary>
public enum HealthCheckDepth
{
    /// <summary>不耗時的項目：不做資料庫的完整性檢查。</summary>
    Quick,

    /// <summary>全部的項目，包含郵件資料庫的完整性檢查（<c>PRAGMA quick_check</c>，資料庫很大時需要數秒以上）。</summary>
    Full,
}

/// <summary>健康檢查的項目所屬的部分。</summary>
public enum HealthCheckArea
{
    /// <summary>瀏覽器元件（WebView2 執行階段）。</summary>
    BrowserRuntime,

    /// <summary>郵件資料庫。</summary>
    MailDatabase,

    /// <summary>全文索引。</summary>
    SearchIndex,

    /// <summary>一個帳號；<see cref="HealthCheckItem.Account"/> 是哪一個。</summary>
    Account,

    /// <summary>設定檔所在磁碟的剩餘空間。</summary>
    Disk,

    /// <summary>設定檔。</summary>
    Settings,
}

/// <summary>
/// 健康檢查發現的情況。每個值只屬於一個 <see cref="HealthCheckArea"/>；介面依它顯示說明，診斷匯出以它的名稱記錄。
/// </summary>
public enum HealthFinding
{
    /// <summary>瀏覽器元件的版本不低於支援的最低版本。</summary>
    BrowserRuntimeSupported,

    /// <summary>瀏覽器元件的版本低於支援的最低版本：郵件可能無法正確顯示。</summary>
    BrowserRuntimeOutdated,

    /// <summary>找不到瀏覽器元件：無法顯示郵件與撰寫。</summary>
    BrowserRuntimeMissing,

    /// <summary>郵件資料庫的 schema 是這個版本的應用程式支援的最新版本（完整檢查時也通過完整性檢查）。</summary>
    DatabaseHealthy,

    /// <summary>郵件資料庫的 schema 版本與應用程式不同。啟動時的移轉應該已經處理，出現時表示資料庫被外部改動。</summary>
    DatabaseSchemaMismatch,

    /// <summary>完整性檢查發現問題（或資料庫在檢查途中回報損毀）。</summary>
    DatabaseIntegrityFailed,

    /// <summary>無法讀取郵件資料庫。</summary>
    DatabaseUnavailable,

    /// <summary>所有郵件都以目前的規則索引。</summary>
    SearchIndexCurrent,

    /// <summary>正在背景補上索引：期間搜尋照常，但補上中的郵件可能還找不到。</summary>
    SearchIndexUpdating,

    /// <summary>補上沒有完成就停止（取消或失敗）：有郵件不在索引中，需要重建。</summary>
    SearchIndexNeedsRebuild,

    /// <summary>本機封存的帳號：沒有伺服器，不需要連線。</summary>
    AccountLocalArchive,

    /// <summary>已連線，沒有待做的同步工作。</summary>
    AccountSynced,

    /// <summary>正在連線或同步。</summary>
    AccountSyncing,

    /// <summary>使用者停用了帳號。</summary>
    AccountDisabled,

    /// <summary>同步還沒有開始（啟動後尚未發布狀態）。</summary>
    AccountNotStarted,

    /// <summary>離線，等待重試或網路恢復。</summary>
    AccountOffline,

    /// <summary>連線設定無法使用，需要重新設定。</summary>
    AccountNeedsSetup,

    /// <summary>密碼或授權被拒，需要重新登入。</summary>
    AccountNeedsSignIn,

    /// <summary>憑證不受信任、供應者的政策或伺服器的錯誤，需要使用者處理。</summary>
    AccountNeedsAttention,

    /// <summary>設定檔由備份還原，使用者還沒有在還原核對中恢復同步。</summary>
    AccountRestoreHeld,

    /// <summary>剩餘空間足夠。</summary>
    DiskSpaceSufficient,

    /// <summary>剩餘空間低於 <see cref="HealthCheckThresholds.LowDiskSpaceBytes"/>。</summary>
    DiskSpaceLow,

    /// <summary>無法取得剩餘空間（例如設定檔在網路位置上）。</summary>
    DiskSpaceUnknown,

    /// <summary>設定檔在啟動時正常讀取（或還不存在）。</summary>
    SettingsLoaded,

    /// <summary>設定檔在啟動時無法解析，已另存為備份並改用預設值。</summary>
    SettingsResetUnreadable,

    /// <summary>設定檔由較新的版本寫入，已另存為備份並改用預設值。</summary>
    SettingsResetNewerVersion,
}

/// <summary>
/// 非正常的項目可以做的事。這裡只表達意圖；介面把它對應到設定中心的頁面或命令後執行。
/// </summary>
public enum HealthAction
{
    /// <summary>沒有可以在應用程式中做的事。</summary>
    None,

    /// <summary>重建全文索引。</summary>
    RebuildSearchIndex,

    /// <summary>檢視帳號的狀態與連線設定。</summary>
    ReviewAccount,

    /// <summary>重新登入帳號。</summary>
    SignInAgain,

    /// <summary>前往還原核對，恢復同步與遠端寫入。</summary>
    ReviewRestore,

    /// <summary>從備份還原。</summary>
    RestoreFromBackup,

    /// <summary>清除快取以釋出空間。</summary>
    FreeDiskSpace,
}

/// <summary>健康檢查的固定門檻。</summary>
public static class HealthCheckThresholds
{
    /// <summary>設定檔所在磁碟的剩餘空間低於這個值（1 GB）時警告。</summary>
    public const long LowDiskSpaceBytes = 1L * 1024 * 1024 * 1024;
}

/// <summary>
/// 健康檢查的一個項目。只有代碼、數字與識別碼，沒有已在地化的文字、帳號名稱或位址：介面自己產生說明，
/// 診斷匯出照原樣寫出也不含個人資料。
/// </summary>
/// <param name="Area">所屬的部分。</param>
/// <param name="Status">結果。</param>
/// <param name="Finding">發現的情況。</param>
public sealed record HealthCheckItem(HealthCheckArea Area, HealthStatus Status, HealthFinding Finding)
{
    /// <summary>可以做的事；正常的項目是 <see cref="HealthAction.None"/>。</summary>
    public HealthAction Action { get; init; }

    /// <summary>帳號的項目是哪一個帳號；其他部分為 <see langword="null"/>。</summary>
    public AccountId? Account { get; init; }

    /// <summary>瀏覽器元件的版本；找不到元件或不是這個部分時為 <see langword="null"/>。</summary>
    public string? Version { get; init; }

    /// <summary>瀏覽器元件支援的最低版本；不是這個部分時為 <see langword="null"/>。</summary>
    public string? MinimumVersion { get; init; }

    /// <summary>郵件資料庫目前的 schema 版本；無法讀取或不是這個部分時為 <see langword="null"/>。</summary>
    public int? SchemaVersion { get; init; }

    /// <summary>應用程式支援的 schema 版本；不是郵件資料庫時為 <see langword="null"/>。</summary>
    public int? SupportedSchemaVersion { get; init; }

    /// <summary>
    /// 數量：全文索引尚未以目前規則索引的郵件數，或完整性檢查回報的問題數；沒有意義時為 <see langword="null"/>。
    /// </summary>
    public int? Count { get; init; }

    /// <summary>全文索引的郵件總數（與 <see cref="Count"/> 一起估計進度）；不是全文索引時為 <see langword="null"/>。</summary>
    public int? Total { get; init; }

    /// <summary>帳號在這次執行中最後一次完成完整同步的時間；還沒有或不是帳號時為 <see langword="null"/>。</summary>
    public DateTimeOffset? LastSyncedAt { get; init; }

    /// <summary>帳號目前錯誤的分類；沒有錯誤或不是帳號時為 <see langword="null"/>。</summary>
    public MailErrorCategory? ErrorCategory { get; init; }

    /// <summary>設定檔所在磁碟的剩餘空間（位元組）；無法取得或不是磁碟時為 <see langword="null"/>。</summary>
    public long? FreeBytes { get; init; }
}

/// <summary>一次健康檢查的結果。</summary>
/// <param name="CompletedAt">完成的時間。</param>
/// <param name="Depth">檢查的範圍。</param>
/// <param name="Items">
/// 項目依部分排列：瀏覽器元件、郵件資料庫、全文索引、帳號（依帳號的顯示順序）、磁碟、設定檔。
/// 沒有提供的部分（例如沒有瀏覽器元件的探測）不列出。
/// </param>
public sealed record HealthCheckReport(DateTimeOffset CompletedAt, HealthCheckDepth Depth, IReadOnlyList<HealthCheckItem> Items)
{
    /// <summary>最嚴重的項目的結果；沒有項目時是 <see cref="HealthStatus.Ok"/>。</summary>
    public HealthStatus Overall => Items.Count == 0 ? HealthStatus.Ok : Items.Max(item => item.Status);
}

/// <summary>
/// 最近一次的健康檢查結果，供需要處理中心等其他功能讀取；整個應用程式一個。
/// 啟動 1 分鐘後在背景完成第一次（不耗時的項目），之後每次手動執行都更新。
/// </summary>
/// <remarks>成員可以在任何執行緒上使用。</remarks>
public interface IHealthCheckResults
{
    /// <summary>最近完成的一次檢查；還沒有任何檢查完成時為 <see langword="null"/>。</summary>
    HealthCheckReport? Latest { get; }

    /// <summary>
    /// <see cref="Latest"/> 換成新的結果之後引發。在完成檢查的那個執行緒上引發（通常是執行緒集區），
    /// 處理常式要立即返回，介面自行轉到介面執行緒。
    /// </summary>
    event EventHandler? Changed;
}

/// <summary>執行健康檢查。</summary>
public interface IHealthCheckService : IHealthCheckResults
{
    /// <summary>
    /// 執行一次檢查並把結果設為 <see cref="IHealthCheckResults.Latest"/>。各項目的失敗都成為該項目的結果，不以例外結束；
    /// 可以同時執行，較晚完成的結果取代較早的。不在呼叫端的執行緒上做資料庫或磁碟的讀取。
    /// </summary>
    /// <exception cref="OperationCanceledException">被取消；<see cref="IHealthCheckResults.Latest"/> 不變。</exception>
    Task<HealthCheckReport> RunAsync(HealthCheckDepth depth, CancellationToken cancellationToken = default);
}

/// <summary>瀏覽器元件的探測結果。</summary>
/// <param name="Version">安裝的 WebView2 執行階段的版本；沒有安裝時為 <see langword="null"/>。</param>
/// <param name="MinimumVersion">應用程式支援的最低版本。</param>
/// <param name="IsSupported">版本不低於 <paramref name="MinimumVersion"/>；沒有安裝時為 <see langword="false"/>。</param>
public sealed record BrowserRuntimeInfo(string? Version, string MinimumVersion, bool IsSupported);

/// <summary>探測安裝的瀏覽器元件，由桌面程式實作。</summary>
public interface IBrowserRuntimeProbe
{
    /// <summary>讀取目前安裝的版本並與支援的最低版本比較；可以在任何執行緒上呼叫，不建立瀏覽器程序。</summary>
    BrowserRuntimeInfo Probe();
}
