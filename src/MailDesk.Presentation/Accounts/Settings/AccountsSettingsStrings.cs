using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Accounts.Settings;

/// <summary>設定中心「帳號與寄件身分」的帳號頁的介面文字。資源檔與這個型別同名，預設為台灣繁體中文，另有英文。</summary>
public sealed class AccountsSettingsStrings
{
    private AccountsSettingsStrings()
    {
    }

    internal static StringTable Table { get; } = StringTable.For<AccountsSettingsStrings>();

    /// <summary>以資源鍵取得已在地化的文字。</summary>
    /// <exception cref="System.Resources.MissingManifestResourceException">資源檔中沒有這個鍵。</exception>
    public static string Get(string key) => Table[key];

    /// <summary>以目前的文化格式化含有預留位置的文字。</summary>
    public static string Format(string key, params object?[] arguments) => Table.Format(key, arguments);
}
