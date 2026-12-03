using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Reading.Links;

/// <summary>連結確認的介面文字。資源檔與這個型別同名，預設為台灣繁體中文，另有英文。</summary>
public sealed class LinkStrings
{
    private LinkStrings()
    {
    }

    internal static StringTable Table { get; } = StringTable.For<LinkStrings>();
}
