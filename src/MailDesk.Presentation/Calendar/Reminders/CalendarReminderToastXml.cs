using System.Xml.Linq;

namespace MailDesk.Presentation.Calendar.Reminders;

/// <summary>
/// 把一則行事曆提醒的通知寫成 Windows 通知的 XML。所有文字都以 XML 的寫入者輸出，因此一定經過跳脫；內容中不放任何圖片元素。
/// </summary>
/// <remarks>
/// 以提醒的情境顯示（停留在畫面上直到使用者處理），按鈕是通知的動作加上系統的「關閉」（系統處理，不回報給應用程式）。
/// 按通知本身與每個按鈕都帶回動作的識別字（<see cref="CalendarReminderActions"/>）；通知是哪一則由呈現層以識別字（<c>Tag</c>）判斷。
/// </remarks>
public static class CalendarReminderToastXml
{
    /// <summary>產生通知的 XML。</summary>
    public static string Build(CalendarReminderNotification notification)
    {
        ArgumentNullException.ThrowIfNull(notification);
        var binding = new XElement("binding", new XAttribute("template", "ToastGeneric"), new XElement("text", notification.Title));
        foreach (string line in notification.Body)
        {
            binding.Add(new XElement("text", line));
        }

        var actions = new XElement(
            "actions",
            notification.Actions.Select(action => new XElement(
                "action",
                new XAttribute("content", action.Label),
                new XAttribute("arguments", action.Id),
                new XAttribute("activationType", "foreground"))));

        // 系統的「關閉」：文字由 Windows 以介面語言提供
        actions.Add(new XElement(
            "action",
            new XAttribute("content", string.Empty),
            new XAttribute("arguments", "dismiss"),
            new XAttribute("activationType", "system")));

        var toast = new XElement(
            "toast",
            new XAttribute("launch", CalendarReminderActions.Open),
            new XAttribute("activationType", "foreground"),
            new XAttribute("scenario", "reminder"),
            new XElement("visual", binding),
            actions);

        // 音效開啟時不寫 audio 元素，通知使用系統的預設音效
        if (!notification.Sound)
        {
            toast.Add(new XElement("audio", new XAttribute("silent", "true")));
        }

        return toast.ToString(SaveOptions.DisableFormatting);
    }
}
