using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Mailbox;

/// <summary>導覽與清單的介面文字。資源檔與這個型別同名，預設為台灣繁體中文，另有英文。</summary>
public sealed class MailboxStrings
{
    private MailboxStrings()
    {
    }

    internal static StringTable Table { get; } = StringTable.For<MailboxStrings>();
}
