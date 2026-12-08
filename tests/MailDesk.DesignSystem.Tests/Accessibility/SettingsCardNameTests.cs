using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using MailDesk.DesignSystem.Controls;

namespace MailDesk.DesignSystem.Tests.Accessibility;

/// <summary>
/// 設定卡片右側的控制項以標籤指向卡片取得名稱：卡片要有以標題命名的自動化對等項，否則標籤取不到任何文字。
/// </summary>
public sealed class SettingsCardNameTests
{
    [Fact]
    public void A_control_labeled_by_a_settings_card_is_named_after_the_card_title()
    {
        (string card, AutomationControlType type, string control) = WpfThread.Invoke(_ =>
        {
            var toggle = new CheckBox();
            var settings = new SettingsCard { Header = "Show the reading card", Content = toggle };
            AutomationProperties.SetLabeledBy(toggle, settings);
            AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(settings);
            AutomationPeer toggled = UIElementAutomationPeer.CreatePeerForElement(toggle);
            return (peer.GetName(), peer.GetAutomationControlType(), toggled.GetName());
        });

        Assert.Equal("Show the reading card", card);
        Assert.Equal(AutomationControlType.Group, type);
        Assert.Equal("Show the reading card", control);
    }

    [Fact]
    public void An_explicit_name_on_the_card_wins_over_its_title()
    {
        string name = WpfThread.Invoke(_ =>
        {
            var settings = new SettingsCard { Header = "Title" };
            AutomationProperties.SetName(settings, "Explicit");
            return UIElementAutomationPeer.CreatePeerForElement(settings).GetName();
        });

        Assert.Equal("Explicit", name);
    }
}
