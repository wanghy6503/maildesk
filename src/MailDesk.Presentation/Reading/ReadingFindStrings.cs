using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Reading;

/// <summary>信內尋找（尋找列）的介面文字。資源檔與這個型別同名，預設為台灣繁體中文，另有英文。</summary>
public sealed class ReadingFindStrings
{
    private ReadingFindStrings()
    {
    }

    internal static StringTable Table { get; } = StringTable.For<ReadingFindStrings>();
}
