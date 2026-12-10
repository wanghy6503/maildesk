using System.Xml.Linq;

namespace MailDesk.Presentation.Calendar.Reminders;

/// <summary>
/// 把一則行事曆提醒的通知寫成 Windows 通知的 XML。所有文字都以 XML 的寫入者輸出，因此一定經過跳脫；內容中不放任何圖片元素。
/// </summary>
/// <remarks>
/// 與新郵件通知相同，以一般的通知顯示：不使用提醒的情境，因為那個情境可以穿過系統的勿擾（使用者的優先通知設定中「顯示提醒」），
/// 勿擾要與新郵件通知一樣完全由 Windows 處理。
/// 按通知本身與每個按鈕都帶回動作的識別字（<see cref="CalendarReminderActions"/>）；通知是哪一則由呈現層以識別字（<c>Tag</c>）判斷。
/// 有稍後提醒的選項時，按鈕之前是一個選擇欄位（<see cref="CalendarReminderActions.SnoozeInput"/>），使用者選的選項隨動作一起回報。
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

        var toast = new XElement(
            "toast",
            new XAttribute("launch", CalendarReminderActions.Open),
            new XAttribute("activationType", "foreground"),
            new XElement("visual", binding));

        if (notification.Actions.Count > 0)
        {
            var actions = new XElement("actions");
            if (notification.SnoozeChoices.Count > 0)
            {
                actions.Add(new XElement(
                    "input",
                    new XAttribute("id", CalendarReminderActions.SnoozeInput),
                    new XAttribute("type", "selection"),
                    new XAttribute("defaultInput", notification.SnoozeChoices[0].Id),
                    notification.SnoozeChoices.Select(choice => new XElement(
                        "selection",
                        new XAttribute("id", choice.Id),
                        new XAttribute("content", choice.Label)))));
            }

            actions.Add(notification.Actions.Select(action => new XElement(
                "action",
                new XAttribute("content", action.Label),
                new XAttribute("arguments", action.Id),
                new XAttribute("activationType", "foreground"))));
            toast.Add(actions);
        }

        // 音效開啟時不寫 audio 元素，通知使用系統的預設音效
        if (!notification.Sound)
        {
            toast.Add(new XElement("audio", new XAttribute("silent", "true")));
        }

        return toast.ToString(SaveOptions.DisableFormatting);
    }
}
