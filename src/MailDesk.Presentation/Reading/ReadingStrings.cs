using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Reading;

/// <summary>閱讀區的介面文字。資源檔與這個型別同名，預設為台灣繁體中文，另有英文。</summary>
public sealed class ReadingStrings
{
    private ReadingStrings()
    {
    }

    internal static StringTable Table { get; } = StringTable.For<ReadingStrings>();

    /// <summary>
    /// 以資源鍵取得已在地化的文字。閱讀頁不寫死任何介面語言的文字，主機以橋接把它需要的字串表傳給它。
    /// </summary>
    /// <exception cref="System.Resources.MissingManifestResourceException">資源檔中沒有這個鍵。</exception>
    public static string Get(string key) => Table[key];
}
