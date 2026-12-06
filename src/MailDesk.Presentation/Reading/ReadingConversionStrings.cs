using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Reading;

/// <summary>閱讀卡片上台灣繁體顯示的標示與動作的介面文字。資源檔與這個型別同名，預設為台灣繁體中文，另有英文。</summary>
public sealed class ReadingConversionStrings
{
    private ReadingConversionStrings()
    {
    }

    internal static StringTable Table { get; } = StringTable.For<ReadingConversionStrings>();
}
