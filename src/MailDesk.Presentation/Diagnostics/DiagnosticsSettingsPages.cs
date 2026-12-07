using MailDesk.Core.Diagnostics;
using MailDesk.Presentation.Backup;
using MailDesk.Presentation.Restore;
using MailDesk.Presentation.Settings.Center;

namespace MailDesk.Presentation.Diagnostics;

/// <summary>設定中心的「診斷」頁：識別碼、分類、順序與可以搜尋的項目。</summary>
public static class DiagnosticsSettingsPages
{
    public const string PageId = "diagnostics";

    /// <summary>健康檢查（執行、結果清單與動作）。</summary>
    public const string HealthCheckItem = "healthCheck";

    /// <summary>診斷匯出。</summary>
    public const string ExportItem = "export";

    /// <summary>詳細記錄的開關與剩餘時間。</summary>
    public const string VerboseLoggingItem = "verboseLogging";

    /// <summary>分類「資料與維護」，順序 500。</summary>
    public static SettingsCenterPageDescriptor Diagnostics { get; } = new(
        PageId,
        SettingsCategory.DataAndMaintenance,
        500,
        () => DiagnosticsStrings.Get("Page.Title"),
        () =>
        [
            Entry(HealthCheckItem, "Health.Title", "Health.Description", "Health.Keywords"),
            Entry(ExportItem, "Export.Title", "Export.Description", "Export.Keywords"),
            Entry(VerboseLoggingItem, "Verbose.Title", "Verbose.Description", "Verbose.Keywords"),
        ]);

    private static SettingsSearchEntry Entry(string id, string title, string description, string keywords) =>
        new(id, DiagnosticsStrings.Get(title), DiagnosticsStrings.Get(description), DiagnosticsStrings.Get(keywords).Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
}

/// <summary>健康檢查的動作要前往的設定中心頁面與項目。</summary>
/// <param name="PageId">頁面識別碼。</param>
/// <param name="ItemId">頁面中要捲動到的項目；<see langword="null"/> 時不捲動。</param>
public sealed record HealthActionTarget(string PageId, string? ItemId);

/// <summary>
/// 把健康檢查的動作對應到設定中心的頁面。需要處理中心顯示健康檢查的項目時也以它執行動作。
/// </summary>
public static class HealthActionTargets
{
    /// <summary>「帳號與寄件身分」的帳號清單頁；頁面由之後的工作建立，識別碼依那份工作的約定。</summary>
    public const string AccountsPageId = "accounts";

    /// <summary>「資料與維護」的快取與帳號資料頁（用量、清除、重建索引）；頁面由之後的工作建立，識別碼依那份工作的約定。</summary>
    public const string StoragePageId = "storage";

    /// <summary>快取與帳號資料頁中的「重建全文索引」項目；識別碼是這裡假設的，頁面建立時以相同的值標示。</summary>
    public const string RebuildIndexItem = "rebuildIndex";

    /// <summary>動作要前往的位置；<see cref="HealthAction.None"/> 時為 <see langword="null"/>。</summary>
    /// <exception cref="ArgumentOutOfRangeException">動作不是定義的值。</exception>
    public static HealthActionTarget? For(HealthAction action) => action switch
    {
        HealthAction.None => null,
        HealthAction.RebuildSearchIndex => new HealthActionTarget(StoragePageId, RebuildIndexItem),
        HealthAction.FreeDiskSpace => new HealthActionTarget(StoragePageId, null),
        HealthAction.ReviewAccount or HealthAction.SignInAgain => new HealthActionTarget(AccountsPageId, null),
        HealthAction.ReviewRestore => new HealthActionTarget(RestoreReviewPageViewModel.PageId, null),
        HealthAction.RestoreFromBackup => new HealthActionTarget(BackupSettingsPages.RestorePageId, BackupSettingsPages.FileItem),
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, "The health action is not a defined value."),
    };
}
