using System.Windows.Automation.Peers;
using System.Windows.Controls;
using MailDesk.DesignSystem.Mail;

namespace MailDesk.DesignSystem.Feedback;

/// <summary>
/// 對話框置中的浮動表面。一般的框線元素沒有自動化介面，設在它上面的自動化識別碼與名稱都不會出現，
/// 螢幕閱讀程式因此只看到按鈕、不知道有一個對話框，範本中的說明文字也不會被讀到；這個表面以對話框出現，名稱是標題、說明是內容（在範本中設定）。
/// </summary>
public sealed class DialogSurface : Border
{
    protected override AutomationPeer OnCreateAutomationPeer() => new NamedAutomationPeer(this, AutomationControlType.Window, () => null);
}
