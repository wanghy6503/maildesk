using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Reading;

/// <summary>會議邀請卡片與回覆的介面文字。資源檔與這個型別同名，預設為台灣繁體中文，另有英文。</summary>
public sealed class InviteStrings
{
    private InviteStrings()
    {
    }

    internal static StringTable Table { get; } = StringTable.For<InviteStrings>();
}
