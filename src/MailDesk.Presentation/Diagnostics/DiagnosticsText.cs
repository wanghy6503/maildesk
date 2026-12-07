using System.Globalization;
using MailDesk.Core.Diagnostics;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Compose;

namespace MailDesk.Presentation.Diagnostics;

/// <summary>把健康檢查的項目轉成介面上的文字。純函式；時間以 <see cref="TimeProvider.LocalTimeZone"/> 顯示。</summary>
public static class DiagnosticsText
{
    /// <summary>結果的文字：正常、警告、錯誤。</summary>
    public static string Status(HealthStatus status) => DiagnosticsStrings.Get("Status." + status);

    /// <summary>
    /// 項目的標題：部分的名稱；帳號的項目是帳號的名稱（不知道名稱時以識別碼表示）。
    /// </summary>
    public static string Title(HealthCheckItem item, IReadOnlyDictionary<AccountId, string>? accountNames = null)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.Area == HealthCheckArea.Account && item.Account is { } account)
        {
            return accountNames is not null && accountNames.TryGetValue(account, out string? name) && !string.IsNullOrWhiteSpace(name)
                ? DiagnosticsStrings.Format("Area.Account.Named", name)
                : DiagnosticsStrings.Format("Area.Account.Numbered", account.Value.ToString(CultureInfo.CurrentCulture));
        }

        return DiagnosticsStrings.Get("Area." + item.Area);
    }

    /// <summary>項目的說明：發現的情況與它的數字；帳號另外附上最後一次完整同步的時間與錯誤的分類。</summary>
    /// <param name="item">項目。</param>
    /// <param name="depth">這次檢查的範圍；郵件資料庫依它說明有沒有做完整性檢查。</param>
    /// <param name="time">當地時區。</param>
    public static string Description(HealthCheckItem item, HealthCheckDepth depth, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(time);
        string text = item.Finding switch
        {
            HealthFinding.BrowserRuntimeSupported => DiagnosticsStrings.Format("Finding.BrowserRuntimeSupported", item.Version),
            HealthFinding.BrowserRuntimeOutdated => DiagnosticsStrings.Format("Finding.BrowserRuntimeOutdated", item.Version, item.MinimumVersion),
            HealthFinding.DatabaseHealthy => DiagnosticsStrings.Format(
                depth == HealthCheckDepth.Full ? "Finding.DatabaseHealthy.Full" : "Finding.DatabaseHealthy.Quick",
                Number(item.SchemaVersion)),
            HealthFinding.DatabaseSchemaMismatch => DiagnosticsStrings.Format("Finding.DatabaseSchemaMismatch", Number(item.SchemaVersion), Number(item.SupportedSchemaVersion)),
            HealthFinding.DatabaseIntegrityFailed => DiagnosticsStrings.Format("Finding.DatabaseIntegrityFailed", Number(item.Count)),
            HealthFinding.SearchIndexUpdating => DiagnosticsStrings.Format("Finding.SearchIndexUpdating", Number(item.Count), Number(item.Total)),
            HealthFinding.SearchIndexNeedsRebuild => DiagnosticsStrings.Format("Finding.SearchIndexNeedsRebuild", Number(item.Count)),
            HealthFinding.DiskSpaceSufficient => DiagnosticsStrings.Format("Finding.DiskSpaceSufficient", Size(item.FreeBytes)),
            HealthFinding.DiskSpaceLow => DiagnosticsStrings.Format("Finding.DiskSpaceLow", Size(item.FreeBytes)),
            _ => DiagnosticsStrings.Get("Finding." + item.Finding),
        };

        if (item.Area != HealthCheckArea.Account)
        {
            return text;
        }

        if (item.ErrorCategory is { } category)
        {
            text += DiagnosticsStrings.Format("Account.ErrorCategory", DiagnosticsStrings.Get("ErrorCategory." + category));
        }

        if (item.LastSyncedAt is { } synced)
        {
            text += DiagnosticsStrings.Format("Account.LastSynced", LocalTime(synced, time));
        }

        return text;
    }

    /// <summary>動作按鈕的文字；沒有動作時為 <see langword="null"/>。</summary>
    public static string? ActionLabel(HealthAction action) =>
        action == HealthAction.None ? null : DiagnosticsStrings.Get("Action." + action);

    /// <summary>以目前的文化格式化當地的日期與時間（簡短的日期與時間）。</summary>
    public static string LocalTime(DateTimeOffset value, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);
        return TimeZoneInfo.ConvertTime(value, time.LocalTimeZone).ToString("g", CultureInfo.CurrentCulture);
    }

    internal static string Size(long? bytes) => ComposeAttachmentItem.FormatSize(bytes ?? 0);

    internal static string Number(int? value) => (value ?? 0).ToString("N0", CultureInfo.CurrentCulture);
}
