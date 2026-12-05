using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using MailDesk.DesignSystem.Feedback;
using static MailDesk.DesignSystem.Tests.Feedback.FeedbackTestSupport;

namespace MailDesk.DesignSystem.Tests.Feedback;

public sealed class NotificationBarTests
{
    [Fact]
    public void More_than_three_notifications_collapse_to_three_with_a_button_counting_the_rest()
    {
        (string[] titles, Visibility toggle, string toggleText) = WpfThread.Invoke(_ =>
        {
            NotificationBar bar = Bar(5);
            return (DisplayedTitles(bar), ToggleButton(bar).Visibility, (string)ToggleButton(bar).Content);
        });

        Assert.Equal(["1", "2", "3"], titles);
        Assert.Equal(Visibility.Visible, toggle);
        Assert.Equal("2 more", toggleText);
    }

    [Fact]
    public void Three_notifications_are_all_shown_without_a_toggle()
    {
        (string[] titles, Visibility toggle) = WpfThread.Invoke(_ =>
        {
            NotificationBar bar = Bar(3);
            return (DisplayedTitles(bar), ToggleButton(bar).Visibility);
        });

        Assert.Equal(["1", "2", "3"], titles);
        Assert.Equal(Visibility.Collapsed, toggle);
    }

    [Fact]
    public void The_toggle_expands_to_show_everything_and_collapses_again()
    {
        (string[] expanded, string expandedText, bool isExpanded, string[] collapsed) = WpfThread.Invoke(_ =>
        {
            NotificationBar bar = Bar(5);
            Click(ToggleButton(bar));
            Layout(bar);
            (string[] all, string text, bool state) = (DisplayedTitles(bar), (string)ToggleButton(bar).Content, bar.IsExpanded);
            Click(ToggleButton(bar));
            Layout(bar);
            return (all, text, state, DisplayedTitles(bar));
        });

        Assert.Equal(["1", "2", "3", "4", "5"], expanded);
        Assert.Equal("Show less", expandedText);
        Assert.True(isExpanded);
        Assert.Equal(["1", "2", "3"], collapsed);
    }

    [Fact]
    public void Action_and_dismiss_buttons_report_which_notification_and_which_action()
    {
        List<string> events = WpfThread.Invoke(_ =>
        {
            List<string> events = [];
            NotificationBar bar = Bar(2);
            bar.ActionInvoked += (_, e) => events.Add($"action {e.ActionIndex} on {e.Item.Id}");
            bar.DismissRequested += (_, e) => events.Add($"dismiss {e.Item.Id}");

            Click(ButtonIn(bar, "Secondary", 1));
            Click(ButtonIn(bar, "Primary", 0));
            Click(ButtonIn(bar, "Dismiss", 1));
            return events;
        });

        Assert.Equal(["action 1 on 2", "action 0 on 1", "dismiss 2"], events);
    }

    [Fact]
    public void Missing_actions_and_the_dismiss_button_of_a_permanent_notification_are_hidden()
    {
        (Visibility primary, Visibility secondary, Visibility dismiss) = WpfThread.Invoke(_ =>
        {
            var bar = new NotificationBar
            {
                ItemsSource = new[] { new NotificationBarItem { Id = "offline", Kind = NotificationKind.Warning, Title = "Offline", IsDismissible = false } },
            };
            Layout(bar);
            return (ButtonIn(bar, "Primary", 0).Visibility, ButtonIn(bar, "Secondary", 0).Visibility, ButtonIn(bar, "Dismiss", 0).Visibility);
        });

        Assert.Equal((Visibility.Collapsed, Visibility.Collapsed, Visibility.Collapsed), (primary, secondary, dismiss));
    }

    [Fact]
    public void The_bar_is_exposed_to_assistive_technology_as_a_group_with_its_automation_id()
    {
        (string? id, AutomationControlType type, string? child) = WpfThread.Invoke(_ =>
        {
            NotificationBar bar = Bar(1);
            AutomationProperties.SetAutomationId(bar, "Notifications");
            AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(bar);
            return (peer.GetAutomationId(), peer.GetAutomationControlType(), peer.GetChildren()?.FirstOrDefault()?.GetName());
        });

        Assert.Equal("Notifications", id);
        Assert.Equal(AutomationControlType.Group, type);
        Assert.NotNull(child);
    }

    private static NotificationBar Bar(int count)
    {
        var bar = new NotificationBar
        {
            OverflowTextFormat = "{0} more",
            CollapseText = "Show less",
            ItemsSource = Enumerable.Range(1, count).Select(number => new NotificationBarItem
            {
                Id = number.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Kind = (NotificationKind)(number % 4),
                Title = number.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Message = "Details",
                PrimaryActionText = "Retry",
                SecondaryActionText = "Details",
            }).ToArray(),
        };
        Layout(bar);
        return bar;
    }

    private static void Layout(FrameworkElement element) => FeedbackTestSupport.Layout(element, new Size(800, 2000));

    private static string[] DisplayedTitles(NotificationBar bar) =>
        [.. FindAll<ContentPresenter>(bar, presenter => presenter.Content is NotificationBarItem).Select(presenter => ((NotificationBarItem)presenter.Content).Title)];

    private static Button ToggleButton(NotificationBar bar) => (Button)bar.Template.FindName("PART_Toggle", bar);

    private static Button ButtonIn(NotificationBar bar, string tag, int index)
    {
        ContentPresenter item = FindAll<ContentPresenter>(bar, presenter => presenter.Content is NotificationBarItem).ElementAt(index);
        return Find<Button>(item, button => Equals(button.Tag, tag));
    }

    private static void Click(ButtonBase button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
}
