using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using MailDesk.DesignSystem.Feedback;
using MailDesk.DesignSystem.Mail;
using static MailDesk.DesignSystem.Tests.Feedback.FeedbackTestSupport;

namespace MailDesk.DesignSystem.Tests.Feedback;

/// <summary>活動面板中工作清單之後的內容、以鍵盤收起面板，以及郵件列待同步圖示的說明。</summary>
public sealed class ActivityDetailsSurfaceTests
{
    [Fact]
    public void The_activity_panel_shows_the_caller_details_after_the_activities_and_takes_no_space_without_them()
    {
        (Visibility without, Visibility with, bool found) = WpfThread.Invoke(_ =>
        {
            var panel = new ActivityPanel { Title = "Tasks", EmptyText = "No tasks" };
            Layout(panel, new Size(400, 400));
            var slot = (UIElement)panel.Template.FindName("Details", panel);
            Visibility before = slot.Visibility;

            panel.Details = new Button { Content = "Try again" };
            panel.UpdateLayout();
            return (before, slot.Visibility, FindAll<Button>(panel, button => Equals(button.Content, "Try again")).Any());
        });

        Assert.Equal(Visibility.Collapsed, without);
        Assert.Equal(Visibility.Visible, with);
        Assert.True(found);
    }

    [Fact]
    public void Escape_inside_the_activity_panel_closes_it()
    {
        (bool before, bool after) = WpfThread.Invoke(_ =>
        {
            var details = new Button { Content = "Abandon" };
            var status = new ShellStatusBar
            {
                StatusText = "3 changes waiting to be sent",
                Indicator = StatusIndicator.Attention,
                ActivityPanelDetails = details,
            };
            Window window = ShowWindow(status);
            try
            {
                var popup = (Popup)status.Template.FindName("ActivityPanel", status);

                // 測試視窗不是作用中的視窗，面板會因此收起；這裡要驗證的是 Esc，所以讓它保持開啟
                popup.StaysOpen = true;
                status.IsActivityPanelOpen = true;
                Pump();
                bool open = status.IsActivityPanelOpen && popup.IsOpen;

                PressKey(details, Key.Escape);
                Pump();
                return (open, status.IsActivityPanelOpen);
            }
            finally
            {
                window.Close();
            }
        });

        Assert.True(before);
        Assert.False(after);
    }

    [Fact]
    public void The_status_is_a_polite_live_region_so_its_changes_are_announced()
    {
        AutomationLiveSetting setting = WpfThread.Invoke(_ =>
        {
            var status = new ShellStatusBar { StatusText = "Ready" };
            Layout(status, new Size(600, 100));
            var button = (ButtonBase)status.Template.FindName("PART_StatusButton", status);
            UIElementAutomationPeer.CreatePeerForElement(button);
            status.StatusText = "3 changes waiting to be sent";
            return AutomationProperties.GetLiveSetting(button);
        });

        Assert.Equal(AutomationLiveSetting.Polite, setting);
    }

    [Fact]
    public void The_pending_sync_explanation_replaces_the_general_word_in_the_row_name_and_on_the_icon()
    {
        (string general, string specific, string? iconName, object? tooltip) = WpfThread.Invoke(_ =>
        {
            var row = new MailRow { Sender = "Ming", Subject = "Report", TimeText = "14:32", IsPendingSync = true };
            Layout(row, new Size(600, 80));
            string before = UIElementAutomationPeer.CreatePeerForElement(row).GetName();

            row.PendingSyncText = "This change has not reached the server yet.";
            row.UpdateLayout();
            var icon = (FrameworkElement)row.Template.FindName("SyncIcon", row);
            return (before, UIElementAutomationPeer.CreatePeerForElement(row).GetName(), AutomationProperties.GetName(icon), icon.ToolTip);
        });

        Assert.DoesNotContain("This change has not reached the server yet.", general, StringComparison.Ordinal);
        Assert.Contains("This change has not reached the server yet.", specific, StringComparison.Ordinal);
        Assert.Equal("This change has not reached the server yet.", iconName);
        Assert.Equal("This change has not reached the server yet.", tooltip);
    }
}
