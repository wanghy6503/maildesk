using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;

namespace MailDesk.DesignSystem.Feedback;

/// <summary>
/// 請螢幕助讀程式朗讀一段文字一次，不移動焦點、不需要畫面上有對應的元素取得焦點。
/// </summary>
public static class FeedbackAnnouncer
{
    private const string ActivityId = "MailDesk.Feedback";

    /// <param name="anchor">代表發出通知的視窗或元件；必須已經在畫面上。</param>
    /// <param name="text">要朗讀的文字。</param>
    public static void Announce(UIElement anchor, string text)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        // 較新的通知取代還沒讀完的舊通知，避免連續的通知排成一長串
        AutomationPeer peer = UIElementAutomationPeer.FromElement(anchor) ?? UIElementAutomationPeer.CreatePeerForElement(anchor);
        peer.RaiseNotificationEvent(AutomationNotificationKind.Other, AutomationNotificationProcessing.ImportantMostRecent, text, ActivityId);
    }
}
