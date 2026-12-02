using System.Windows;
using System.Windows.Automation.Peers;

namespace MailDesk.DesignSystem.Mail;

/// <summary>
/// 指定控制項類型、名稱由元件組成的自動化介面。元件以自己的屬性決定名稱，
/// 呼叫端另外設定 <c>AutomationProperties.Name</c> 時以呼叫端的為準。
/// </summary>
internal sealed class NamedAutomationPeer(FrameworkElement owner, AutomationControlType type, Func<string?> name)
    : FrameworkElementAutomationPeer(owner)
{
    protected override AutomationControlType GetAutomationControlTypeCore() => type;

    protected override string GetClassNameCore() => Owner.GetType().Name;

    protected override string GetNameCore()
    {
        string explicitName = base.GetNameCore();
        return string.IsNullOrEmpty(explicitName) ? name() ?? string.Empty : explicitName;
    }
}
