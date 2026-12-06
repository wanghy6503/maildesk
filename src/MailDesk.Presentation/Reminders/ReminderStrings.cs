using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Reminders;

/// <summary>未回覆提醒的介面文字。資源檔與這個型別同名，預設為台灣繁體中文，另有英文。</summary>
internal sealed class ReminderStrings
{
    private ReminderStrings()
    {
    }

    public static StringTable Table { get; } = StringTable.For<ReminderStrings>();
}
