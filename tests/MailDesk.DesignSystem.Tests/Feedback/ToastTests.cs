using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using MailDesk.DesignSystem.Feedback;
using static MailDesk.DesignSystem.Tests.Feedback.FeedbackTestSupport;

namespace MailDesk.DesignSystem.Tests.Feedback;

public sealed class ToastTests
{
    private const int ExtendedStyle = -20;
    private const int Topmost = 0x00000008;
    private const int Owner = 4;

    [Fact]
    public void A_message_toast_shows_its_action_and_close_buttons()
    {
        (Visibility action, Visibility cancel, Visibility close, Visibility progress) = WpfThread.Invoke(_ =>
        {
            var toast = new Toast { Message = "Archived 3 conversations", ActionText = "Undo" };
            Layout(toast);
            return (Part(toast, "PART_Action").Visibility, Part(toast, "PART_Cancel").Visibility, Part(toast, "PART_Close").Visibility, Part(toast, "Progress").Visibility);
        });

        Assert.Equal((Visibility.Visible, Visibility.Collapsed, Visibility.Visible, Visibility.Collapsed), (action, cancel, close, progress));
    }

    [Fact]
    public void A_countdown_shows_the_remaining_time_progress_and_cancel_instead_of_close()
    {
        (Visibility detail, Visibility progress, Visibility cancel, Visibility close, double value) = WpfThread.Invoke(_ =>
        {
            var toast = new Toast { Message = "Sending", ActionText = "Send now", CancelText = "Cancel", IsCountdown = true, Detail = "4 s", Progress = 0.2 };
            Layout(toast);
            return (Part(toast, "Detail").Visibility, Part(toast, "Progress").Visibility, Part(toast, "PART_Cancel").Visibility, Part(toast, "PART_Close").Visibility,
                ((ProgressBar)Part(toast, "Progress")).Value);
        });

        Assert.Equal((Visibility.Visible, Visibility.Visible, Visibility.Visible, Visibility.Collapsed), (detail, progress, cancel, close));
        Assert.Equal(0.2, value);
    }

    [Fact]
    public void Assistive_technology_sees_the_toast_as_a_group_named_by_its_message_with_its_automation_id()
    {
        (string type, string name, string id, string named) = WpfThread.Invoke(_ =>
        {
            var toast = new Toast { Message = "Archived 3 conversations", ActionText = "Undo" };
            System.Windows.Automation.AutomationProperties.SetAutomationId(toast, "MailDesk.Toast");
            Layout(toast);
            System.Windows.Automation.Peers.AutomationPeer peer = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(toast);
            var renamed = new Toast { Message = "Sending" };
            System.Windows.Automation.AutomationProperties.SetName(renamed, "Explicit");
            return (peer.GetAutomationControlType().ToString(), peer.GetName(), peer.GetAutomationId(),
                System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(renamed).GetName());
        });

        Assert.Equal("Group", type);
        Assert.Equal("Archived 3 conversations", name);
        Assert.Equal("MailDesk.Toast", id);
        Assert.Equal("Explicit", named);
    }

    [Fact]
    public void The_buttons_raise_the_toast_events()
    {
        List<string> raised = WpfThread.Invoke(_ =>
        {
            List<string> raised = [];
            var toast = new Toast { Message = "Sending", ActionText = "Send now", CancelText = "Cancel" };
            toast.ActionClick += (_, _) => raised.Add("action");
            toast.CancelClick += (_, _) => raised.Add("cancel");
            toast.CloseClick += (_, _) => raised.Add("close");
            Layout(toast);
            foreach (string part in new[] { "PART_Action", "PART_Cancel", "PART_Close" })
            {
                Part(toast, part).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            }

            return raised;
        });

        Assert.Equal(["action", "cancel", "close"], raised);
    }

    [Fact]
    public void The_toast_is_a_popup_owned_by_the_window_that_does_not_stay_above_other_applications()
    {
        (bool showing, nint owner, nint window, bool topmost) = WpfThread.Invoke(_ =>
        {
            var host = new ToastHost { Content = new Toast { Message = "Copied" } };
            Window shell = ShowWindow(host);
            try
            {
                host.IsOpen = true;
                Pump();
                var popupWindow = (HwndSource)PresentationSource.FromVisual(((Popup)host.Template.FindName("PART_Popup", host)).Child)!;
                nint handle = popupWindow.Handle;
                return (host.IsShowing, GetWindow(handle, Owner), new WindowInteropHelper(shell).Handle, (GetWindowLongPtr(handle, ExtendedStyle) & Topmost) != 0);
            }
            finally
            {
                shell.Close();
            }
        });

        Assert.True(showing);
        Assert.Equal(window, owner);
        Assert.False(topmost);
    }

    [Fact]
    public void The_toast_hides_while_the_window_is_minimized_and_returns_when_it_is_restored()
    {
        (bool minimized, bool restored) = WpfThread.Invoke(_ =>
        {
            var host = new ToastHost { Content = new Toast { Message = "Copied" } };
            Window shell = ShowWindow(host);
            try
            {
                host.IsOpen = true;
                Pump();
                shell.WindowState = WindowState.Minimized;
                Pump();
                bool whileMinimized = host.IsShowing;
                shell.WindowState = WindowState.Normal;
                Pump();
                return (whileMinimized, host.IsShowing);
            }
            finally
            {
                shell.Close();
            }
        });

        Assert.False(minimized);
        Assert.True(restored);
    }

    [Fact]
    public async Task Closing_fades_the_toast_out_and_then_removes_the_popup()
    {
        (ToastHost host, Window shell) = WpfThread.Invoke(_ =>
        {
            var host = new ToastHost { Content = new Toast { Message = "Copied" } };
            Window shell = ShowWindow(host);
            host.IsOpen = true;
            Pump();
            host.IsOpen = false;
            return (host, shell);
        });

        try
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(5);
            while (WpfThread.Invoke(_ => host.IsShowing) && DateTime.UtcNow < deadline)
            {
                await Task.Delay(20, TestContext.Current.CancellationToken);
            }

            Assert.False(WpfThread.Invoke(_ => host.IsShowing));
        }
        finally
        {
            WpfThread.Invoke(_ => shell.Close());
        }
    }

    [Fact]
    public void Moving_focus_into_the_toast_reports_interaction_and_closing_returns_focus()
    {
        (bool moved, string? focusedInside, bool interacting, bool returned, bool stillInteracting, int changes) = WpfThread.Invoke(_ =>
        {
            var behind = new Button { Content = "Behind" };
            var host = new ToastHost { Content = new Toast { Message = "Archived", ActionText = "Undo" } };

            // 鍵盤焦點是整條執行緒共用的，整段動作必須在同一次呼叫內完成；關閉不做淡出，才不需要跨呼叫等待
            host.Resources["Md.Motion.Normal"] = new Duration(TimeSpan.Zero);
            Window shell = ShowWindow(new Grid { Children = { behind, host } });
            try
            {
                host.IsOpen = true;
                Pump();
                behind.Focus();
                int changes = 0;
                host.InteractionChanged += (_, _) => changes++;

                bool moved = host.FocusContent();
                string? focused = Keyboard.FocusedElement is DependencyObject element ? System.Windows.Automation.AutomationProperties.GetAutomationId(element) : null;
                bool interacting = host.IsInteracting;
                host.IsOpen = false;
                Pump();
                return (moved, focused, interacting, behind.IsKeyboardFocused, host.IsInteracting, changes);
            }
            finally
            {
                shell.Close();
            }
        });

        Assert.True(moved);
        Assert.Equal("Toast.Action", focusedInside);
        Assert.True(interacting);
        Assert.True(returned);
        Assert.False(stillInteracting);
        Assert.Equal(2, changes);
    }

    [Fact]
    public void Focusing_a_closed_toast_does_nothing()
    {
        bool moved = WpfThread.Invoke(_ =>
        {
            var host = new ToastHost { Content = new Toast { Message = "Copied" } };
            Window shell = ShowWindow(host);
            try
            {
                return host.FocusContent();
            }
            finally
            {
                shell.Close();
            }
        });

        Assert.False(moved);
    }

    private static void Layout(FrameworkElement element) => FeedbackTestSupport.Layout(element, new Size(560, 200));

    private static FrameworkElement Part(Control control, string name) => (FrameworkElement)control.Template.FindName(name, control);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", ExactSpelling = true)]
    private static extern nint GetWindowLongPtr(nint window, int index);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetWindow(nint window, int command);
}
