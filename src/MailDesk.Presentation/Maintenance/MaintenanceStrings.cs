using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Maintenance;

/// <summary>
/// 快取與帳號資料的管理（設定中心「資料與維護」的「儲存空間」頁、移除帳號的確認與結果）的介面文字。
/// 資源檔與這個型別同名，預設為台灣繁體中文，另有英文。
/// </summary>
public sealed class MaintenanceStrings
{
    private MaintenanceStrings()
    {
    }

    internal static StringTable Table { get; } = StringTable.For<MaintenanceStrings>();

    /// <summary>以資源鍵取得已在地化的文字。</summary>
    /// <exception cref="System.Resources.MissingManifestResourceException">資源檔中沒有這個鍵。</exception>
    public static string Get(string key) => Table[key];

    /// <summary>以資源鍵取得格式字串並代入參數。</summary>
    /// <exception cref="System.Resources.MissingManifestResourceException">資源檔中沒有這個鍵。</exception>
    public static string Format(string key, params object?[] arguments) => Table.Format(key, arguments);
}
