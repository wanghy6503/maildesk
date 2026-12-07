using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Restore;

/// <summary>還原核對（來源、還原前未寄出的郵件、未送出的郵件操作與恢復）的介面文字。資源檔與這個型別同名，預設為台灣繁體中文，另有英文。</summary>
public sealed class RestoreStrings
{
    private RestoreStrings()
    {
    }

    internal static StringTable Table { get; } = StringTable.For<RestoreStrings>();

    /// <summary>以資源鍵取得已在地化的文字。</summary>
    /// <exception cref="System.Resources.MissingManifestResourceException">資源檔中沒有這個鍵。</exception>
    public static string Get(string key) => Table[key];

    /// <summary>以資源鍵取得格式字串並代入參數。</summary>
    /// <exception cref="System.Resources.MissingManifestResourceException">資源檔中沒有這個鍵。</exception>
    public static string Format(string key, params object?[] arguments) => Table.Format(key, arguments);
}
