using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using MailDesk.DesignSystem.Feedback;
using MailDesk.DesignSystem.Interaction;
using static MailDesk.DesignSystem.Tests.Feedback.FeedbackTestSupport;

namespace MailDesk.DesignSystem.Tests.Feedback;

public sealed class StatusAndAttentionTests
{
    [Theory]
    [InlineData(0, false, "0")]
    [InlineData(1, true, "1")]
    [InlineData(999, true, "999")]
    [InlineData(1000, true, "999+")]
    public void The_attention_badge_takes_no_space_at_zero_and_caps_the_displayed_count(int count, bool visible, string text)
    {
        (Visibility visibility, string countText, double width) = WpfThread.Invoke(_ =>
        {
            var badge = new AttentionBadge { Count = count };
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Children = { badge } };
            panel.Measure(new Size(400, 100));
            return (badge.Visibility, badge.CountText, panel.DesiredSize.Width);
        });

        Assert.Equal(visible ? Visibility.Visible : Visibility.Collapsed, visibility);
        Assert.Equal(text, countText);
        Assert.Equal(visible, width > 0);
    }

    [Fact]
    public void The_attention_badge_is_a_button_with_a_focus_ring_that_follows_the_interaction_state()
    {
        (string peer, Visibility before, Visibility forced) = WpfThread.Invoke(_ =>
        {
            var badge = new AttentionBadge { Count = 2 };
            Layout(badge, new Size(200, 100));
            var ring = (UIElement)badge.Template.FindName("FocusRing", badge);
            Visibility rest = ring.Visibility;
            InteractionState.SetPreview(badge, InteractionPreview.Focus);
            return (UIElementAutomationPeer.CreatePeerForElement(badge).GetAutomationControlType().ToString(), rest, ring.Visibility);
        });

        Assert.Equal(nameof(AutomationControlType.Button), peer);
        Assert.Equal(Visibility.Collapsed, before);
        Assert.Equal(Visibility.Visible, forced);
    }

    [Theory]
    [InlineData(StatusIndicator.None, false, false)]
    [InlineData(StatusIndicator.Busy, true, false)]
    [InlineData(StatusIndicator.Attention, false, true)]
    public void The_status_indicator_shows_the_matching_icon(StatusIndicator indicator, bool ring, bool icon)
    {
        (bool ringVisible, bool iconVisible) = WpfThread.Invoke(_ =>
        {
            var status = new ShellStatusBar { StatusText = "Offline", Indicator = indicator };
            Layout(status, new Size(600, 100));
            return (((UIElement)status.Template.FindName("BusyRing", status)).Visibility == Visibility.Visible,
                ((UIElement)status.Template.FindName("AttentionIcon", status)).Visibility == Visibility.Visible);
        });

        Assert.Equal((ring, icon), (ringVisible, iconVisible));
    }

    [Fact]
    public void Pressing_the_status_opens_the_activity_panel_listing_every_activity()
    {
        (bool open, bool popupOpen, int listed, Visibility empty) = WpfThread.Invoke(_ =>
        {
            var status = new ShellStatusBar
            {
                StatusText = "2 tasks in progress",
                Indicator = StatusIndicator.Busy,
                ActivityPanelTitle = "Tasks in progress",
                ActivityPanelEmptyText = "No tasks in progress",
                Activities = new[]
                {
                    new StatusActivity { Description = "Syncing Inbox", AccountName = "Work", Progress = 0.4 },
                    new StatusActivity { Description = "Sending 1 message" },
                },
            };
            Window window = ShowWindow(status);
            try
            {
                var button = (ButtonBase)status.Template.FindName("PART_StatusButton", status);
                var popup = (Popup)status.Template.FindName("ActivityPanel", status);

                // 面板在視窗失去作用中狀態時收起；測試視窗在有人使用的桌面上不一定是作用中視窗，
                // 這裡要驗證的是按下會開啟並列出活動，所以讓它保持開啟，結果才不受桌面上其他程式影響
                popup.StaysOpen = true;
                button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Pump();
                popup.Child.UpdateLayout();
                int listed = FindAll<TextBlock>(popup.Child, text => text.Text is "Syncing Inbox" or "Sending 1 message").Count();
                Visibility emptyText = Find<TextBlock>(popup.Child, text => text.Text == "No tasks in progress").Visibility;
                (bool result, bool popupWasOpen) = (status.IsActivityPanelOpen, popup.IsOpen);
                status.IsActivityPanelOpen = false;
                return (result, popupWasOpen, listed, emptyText);
            }
            finally
            {
                window.Close();
            }
        });

        Assert.True(open);
        Assert.True(popupOpen);
        Assert.Equal(2, listed);
        Assert.Equal(Visibility.Collapsed, empty);
    }
}
