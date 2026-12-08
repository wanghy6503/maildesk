using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Updates;

/// <summary>更新的介面文字（通知列的項目與「關於」頁的狀態）。資源檔與這個型別同名，預設為台灣繁體中文，另有英文。</summary>
public sealed class UpdateStrings
{
    private UpdateStrings()
    {
    }

    internal static StringTable Table { get; } = StringTable.For<UpdateStrings>();

    /// <summary>以資源鍵取得已在地化的文字。</summary>
    public static string Get(string key) => Table[key];

    /// <summary>以資源鍵取得格式字串並代入參數。</summary>
    public static string Format(string key, params object?[] arguments) => Table.Format(key, arguments);
}
