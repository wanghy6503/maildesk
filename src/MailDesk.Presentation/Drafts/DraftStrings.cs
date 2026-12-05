using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Drafts;

/// <summary>草稿的捨棄、復原、採用與當機復原通知的介面文字。資源檔與這個型別同名，預設為台灣繁體中文，另有英文。</summary>
internal sealed class DraftStrings
{
    private DraftStrings()
    {
    }

    public static StringTable Table { get; } = StringTable.For<DraftStrings>();
}
