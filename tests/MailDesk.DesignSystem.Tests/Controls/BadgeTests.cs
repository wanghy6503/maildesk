using System.Windows;
using System.Windows.Automation.Peers;
using MailDesk.DesignSystem.Controls;

namespace MailDesk.DesignSystem.Tests.Controls;

public sealed class BadgeTests
{
    [Theory]
    [InlineData(0, "0")]
    [InlineData(1, "1")]
    [InlineData(42, "42")]
    [InlineData(999, "999")]
    [InlineData(1000, "999+")]
    [InlineData(12345, "999+")]
    [InlineData(int.MaxValue, "999+")]
    [InlineData(-5, "0")]
    public void Counts_above_999_are_shown_as_999_plus(int count, string expected)
    {
        Assert.Equal(expected, Badge.Format(count));
    }

    [Theory]
    [InlineData(BadgeKind.Count, 0, true)]
    [InlineData(BadgeKind.Count, -1, true)]
    [InlineData(BadgeKind.Count, 1, false)]
    [InlineData(BadgeKind.Attention, 0, true)]
    [InlineData(BadgeKind.Attention, 7, false)]
    [InlineData(BadgeKind.Dot, 0, false)]
    public void A_badge_with_nothing_to_show_takes_no_space(BadgeKind kind, int count, bool empty)
    {
        (bool isEmpty, Visibility visibility) = WpfThread.Invoke(_ =>
        {
            Badge badge = Layout.Host(new Badge { Kind = kind, Count = count });
            return (badge.IsEmpty, badge.Visibility);
        });

        Assert.Equal(empty, isEmpty);
        Assert.Equal(empty ? Visibility.Collapsed : Visibility.Visible, visibility);
    }

    [Fact]
    public void The_text_follows_the_count_and_is_the_default_accessible_name()
    {
        (string text, string name, bool focusable) = WpfThread.Invoke(_ =>
        {
            Badge badge = Layout.Host(new Badge { Count = 3 });
            badge.Count = 1500;
            AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(badge);
            return (badge.Text, peer.GetName(), badge.Focusable);
        });

        Assert.Equal("999+", text);
        Assert.Equal("999+", name);
        Assert.False(focusable);
    }
}
