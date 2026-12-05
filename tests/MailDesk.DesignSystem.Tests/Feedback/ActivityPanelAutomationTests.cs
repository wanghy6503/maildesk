using System.Windows;
using System.Windows.Automation.Peers;
using MailDesk.DesignSystem.Feedback;
using static MailDesk.DesignSystem.Tests.Feedback.FeedbackTestSupport;

namespace MailDesk.DesignSystem.Tests.Feedback;

public sealed class ActivityPanelAutomationTests
{
    [Fact]
    public void The_activity_panel_is_exposed_to_assistive_technology_as_a_pane_named_by_its_title()
    {
        (string? id, string? name, AutomationControlType type) = WpfThread.Invoke(_ =>
        {
            var panel = new ActivityPanel { Title = "活動" };
            Window window = ShowWindow(panel);
            try
            {
                AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(panel);
                return (peer.GetAutomationId(), peer.GetName(), peer.GetAutomationControlType());
            }
            finally
            {
                window.Close();
            }
        });

        Assert.Equal("ActivityPanel", id);
        Assert.Equal("活動", name);
        Assert.Equal(AutomationControlType.Pane, type);
    }
}
