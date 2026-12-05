using System.Windows.Automation;
using System.Windows.Automation.Peers;
using MailDesk.DesignSystem.Mail;

namespace MailDesk.DesignSystem.Tests.Mail;

public sealed class StatusIconTests
{
    [Fact]
    public void A_status_icon_is_exposed_to_assistive_technology_as_an_image_named_by_its_caller()
    {
        (string? id, string? name, AutomationControlType type) = WpfThread.Invoke(_ =>
        {
            var icon = new StatusIcon();
            AutomationProperties.SetAutomationId(icon, "Pending");
            AutomationProperties.SetName(icon, "這個變更還沒有送到伺服器。");
            AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(icon);
            return (peer.GetAutomationId(), peer.GetName(), peer.GetAutomationControlType());
        });

        Assert.Equal("Pending", id);
        Assert.Equal("這個變更還沒有送到伺服器。", name);
        Assert.Equal(AutomationControlType.Image, type);
    }
}
