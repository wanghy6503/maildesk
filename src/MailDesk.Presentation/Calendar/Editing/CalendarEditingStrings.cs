using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Calendar.Editing;

/// <summary>事件編輯器（欄位、重複規則、提醒、範圍的詢問、確認與結果的說明）的介面文字。資源檔與這個型別同名，預設為台灣繁體中文，另有英文。</summary>
public sealed class CalendarEditingStrings
{
    private CalendarEditingStrings()
    {
    }

    internal static StringTable Table { get; } = StringTable.For<CalendarEditingStrings>();

    /// <summary>以資源鍵取得已在地化的文字。</summary>
    /// <exception cref="System.Resources.MissingManifestResourceException">資源檔中沒有這個鍵。</exception>
    public static string Get(string key) => Table[key];

    /// <summary>以資源鍵取得格式字串並代入參數。</summary>
    /// <exception cref="System.Resources.MissingManifestResourceException">資源檔中沒有這個鍵。</exception>
    public static string Format(string key, params object?[] arguments) => Table.Format(key, arguments);
}
