using MailDesk.Presentation.Localization;

namespace MailDesk.Desktop.Reading;

/// <summary>閱讀主機的介面文字（右鍵選單）。資源檔與這個型別同名，預設為台灣繁體中文，另有英文。</summary>
public sealed class ReaderStrings
{
    private ReaderStrings()
    {
    }

    internal static StringTable Table { get; } = StringTable.For<ReaderStrings>();
}
