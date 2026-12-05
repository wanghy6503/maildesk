using System.Windows.Automation.Peers;
using Wpf.Ui.Controls;

namespace MailDesk.DesignSystem.Mail;

/// <summary>
/// 帶有意義的狀態圖示，例如閱讀區標頭的「這個變更還沒有送到伺服器」。一般的圖示沒有自動化介面，
/// 設在它上面的自動化識別碼與名稱都不會出現，螢幕閱讀程式因此完全讀不到這個狀態；
/// 這個圖示以圖片出現，名稱由呼叫端以 <c>AutomationProperties.Name</c> 提供。
/// </summary>
public sealed class StatusIcon : SymbolIcon
{
    protected override AutomationPeer OnCreateAutomationPeer() => new NamedAutomationPeer(this, AutomationControlType.Image, () => null);
}
