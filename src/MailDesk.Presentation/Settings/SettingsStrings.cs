using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Settings;

/// <summary>設定中心與它內建頁面的介面文字。資源檔與這個型別同名，預設為台灣繁體中文，另有英文。</summary>
public sealed class SettingsStrings
{
    private SettingsStrings()
    {
    }

    internal static StringTable Table { get; } = StringTable.For<SettingsStrings>();

    /// <summary>以資源鍵取得已在地化的文字。</summary>
    /// <exception cref="System.Resources.MissingManifestResourceException">資源檔中沒有這個鍵。</exception>
    public static string Get(string key) => Table[key];

    /// <summary>以資源鍵取得含有預留位置的文字並格式化。</summary>
    public static string Format(string key, params object?[] arguments) => Table.Format(key, arguments);

    /// <summary>以分號分隔的關鍵字清單（資源檔中一個鍵保存一組關鍵字）。</summary>
    internal static IReadOnlyList<string> Keywords(string key) =>
        Table[key].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
