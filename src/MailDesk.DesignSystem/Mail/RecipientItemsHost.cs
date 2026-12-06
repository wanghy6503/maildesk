using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace MailDesk.DesignSystem.Mail;

/// <summary>
/// 收件者欄位中排列欄位名稱、標記與文字輸入的清單。
/// </summary>
/// <remarks>
/// 一般清單的自動化對等項把每個項目包成資料項目，而直接放進清單的元素（欄位名稱與文字輸入）在資料項目之下沒有子項目，
/// 文字輸入因此不在自動化樹中：螢幕助讀程式與自動化工具都無法輸入位址。這裡改用一般元素的對等項，
/// 直接以視覺樹的子元素作為子項目，文字輸入以可編輯的文字方塊出現，標記維持它們自己的對等項。
/// </remarks>
public sealed class RecipientItemsHost : ItemsControl
{
    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);
}
