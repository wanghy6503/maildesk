using System.Xml.Linq;

namespace MailDesk.Presentation.Notifications;

/// <summary>
/// 把一則通知寫成 Windows 通知的 XML。所有文字都以 XML 的寫入者輸出，因此一定經過跳脫；
/// 內容中不放任何圖片元素，通知不會去取遠端圖片。
/// </summary>
/// <remarks>
/// 按通知本身與每個按鈕都帶回動作的識別字（<see cref="NotificationActions"/>）；
/// 通知是哪一則由呈現層以識別字（<c>Tag</c>）判斷，不放在引數裡。
/// </remarks>
public static class NotificationToastXml
{
    /// <summary>產生通知的 XML。</summary>
    public static string Build(NewMailNotification notification)
    {
        ArgumentNullException.ThrowIfNull(notification);
        var binding = new XElement("binding", new XAttribute("template", "ToastGeneric"), new XElement("text", notification.Title));
        foreach (string line in notification.Body)
        {
            binding.Add(new XElement("text", line));
        }

        var toast = new XElement(
            "toast",
            new XAttribute("launch", NotificationActions.Open),
            new XAttribute("activationType", "foreground"),
            new XElement("visual", binding));

        if (notification.Actions.Count > 0)
        {
            toast.Add(new XElement(
                "actions",
                notification.Actions.Select(action => new XElement(
                    "action",
                    new XAttribute("content", action.Label),
                    new XAttribute("arguments", action.Id),
                    new XAttribute("activationType", "foreground")))));
        }

        // 音效開啟時不寫 audio 元素，通知使用系統的預設音效
        if (!notification.Sound)
        {
            toast.Add(new XElement("audio", new XAttribute("silent", "true")));
        }

        return toast.ToString(SaveOptions.DisableFormatting);
    }
}
