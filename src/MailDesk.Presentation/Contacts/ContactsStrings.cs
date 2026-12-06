using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Contacts;

/// <summary>本機聯絡人（清單、詳情、編輯表單、對話框與結果）的介面文字。資源檔與這個型別同名，預設為台灣繁體中文，另有英文。</summary>
public sealed class ContactsStrings
{
    private ContactsStrings()
    {
    }

    internal static StringTable Table { get; } = StringTable.For<ContactsStrings>();

    /// <summary>以資源鍵取得已在地化的文字。</summary>
    /// <exception cref="System.Resources.MissingManifestResourceException">資源檔中沒有這個鍵。</exception>
    public static string Get(string key) => Table[key];

    /// <summary>以資源鍵取得格式字串並代入參數。</summary>
    /// <exception cref="System.Resources.MissingManifestResourceException">資源檔中沒有這個鍵。</exception>
    public static string Format(string key, params object?[] arguments) => Table.Format(key, arguments);
}
