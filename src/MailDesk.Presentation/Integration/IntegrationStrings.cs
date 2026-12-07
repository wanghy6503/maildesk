using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Integration;

/// <summary>Windows 整合（預設郵件程式）的介面文字。資源檔與這個型別同名，預設為台灣繁體中文，另有英文。</summary>
public sealed class IntegrationStrings
{
    private IntegrationStrings()
    {
    }

    internal static StringTable Table { get; } = StringTable.For<IntegrationStrings>();

    /// <summary>以資源鍵取得已在地化的文字。</summary>
    /// <exception cref="System.Resources.MissingManifestResourceException">資源檔中沒有這個鍵。</exception>
    public static string Get(string key) => Table[key];
}
