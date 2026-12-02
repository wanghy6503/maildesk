using System.Windows;
using System.Windows.Automation.Peers;

namespace MailDesk.DesignSystem.Mail;

/// <summary>讓輔助技術完全略過的元素（連同它的子元素）；它代表的資訊由所在的元件讀出。</summary>
internal sealed class HiddenAutomationPeer(FrameworkElement owner) : FrameworkElementAutomationPeer(owner)
{
    protected override bool IsControlElementCore() => false;

    protected override bool IsContentElementCore() => false;

    protected override List<AutomationPeer>? GetChildrenCore() => null;
}
