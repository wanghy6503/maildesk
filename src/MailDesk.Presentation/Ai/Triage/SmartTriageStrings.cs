using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Ai.Triage;

/// <summary>
/// 智慧整理（AI 管理視窗的分頁、清單列的重點與提示、閱讀區的卡片）與每日簡報的介面文字。
/// 資源檔與這個型別同名，預設為台灣繁體中文，另有英文。
/// </summary>
public sealed class SmartTriageStrings
{
    private SmartTriageStrings()
    {
    }

    internal static StringTable Table { get; } = StringTable.For<SmartTriageStrings>();

    /// <summary>以資源鍵取得已在地化的文字。</summary>
    /// <exception cref="System.Resources.MissingManifestResourceException">資源檔中沒有這個鍵。</exception>
    public static string Get(string key) => Table[key];

    /// <summary>以資源鍵取得格式字串並代入參數。</summary>
    /// <exception cref="System.Resources.MissingManifestResourceException">資源檔中沒有這個鍵。</exception>
    public static string Format(string key, params object?[] arguments) => Table.Format(key, arguments);
}
