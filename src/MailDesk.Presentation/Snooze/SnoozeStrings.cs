using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Snooze;

/// <summary>稍後處理的介面文字。資源檔與這個型別同名，預設為台灣繁體中文，另有英文。</summary>
internal sealed class SnoozeStrings
{
    private SnoozeStrings()
    {
    }

    public static StringTable Table { get; } = StringTable.For<SnoozeStrings>();
}
