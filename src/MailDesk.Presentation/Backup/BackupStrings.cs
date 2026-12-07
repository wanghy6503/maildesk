using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Backup;

/// <summary>
/// 備份與還原（設定中心「資料與維護」的「備份」與「還原」頁、檔案選擇對話框、啟動時換入的通知）的介面文字。
/// 資源檔與這個型別同名，預設為台灣繁體中文，另有英文。
/// </summary>
public sealed class BackupStrings
{
    private BackupStrings()
    {
    }

    internal static StringTable Table { get; } = StringTable.For<BackupStrings>();

    /// <summary>以資源鍵取得已在地化的文字。</summary>
    /// <exception cref="System.Resources.MissingManifestResourceException">資源檔中沒有這個鍵。</exception>
    public static string Get(string key) => Table[key];

    /// <summary>以資源鍵取得格式字串並代入參數。</summary>
    /// <exception cref="System.Resources.MissingManifestResourceException">資源檔中沒有這個鍵。</exception>
    public static string Format(string key, params object?[] arguments) => Table.Format(key, arguments);
}
