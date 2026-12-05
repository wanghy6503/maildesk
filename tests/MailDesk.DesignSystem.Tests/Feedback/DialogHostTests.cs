using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using MailDesk.DesignSystem.Feedback;
using MailDesk.DesignSystem.Overlays;
using static MailDesk.DesignSystem.Tests.Feedback.FeedbackTestSupport;

namespace MailDesk.DesignSystem.Tests.Feedback;

public sealed class DialogHostTests
{
    private static readonly ConfirmationContent Delete = new("Delete 3 conversations?", "They are moved to Deleted Items.", "Delete 3 conversations", "Cancel")
    {
        SecondaryText = "Archive instead",
        CheckBoxText = "Don't ask again",
    };

    [Fact]
    public void The_dialog_waits_for_web_regions_to_be_covered_before_it_appears_and_releases_them_after_it_closes()
    {
        List<string> log = WpfThread.Invoke(_ =>
        {
            List<string> log = [];
            var host = new DialogHost { Content = new Button { Content = "Behind" } };
            Window window = ShowWindow(host);
            try
            {
                var region = new RecordingRegion(log, () => OverlayState(host));
                OverlayCoordinator.For(window).Register(region);

                Task<DialogOutcome> showing = host.ShowAsync(Delete);
                log.Add("requested: " + OverlayState(host));

                region.Pending.SetResult();
                Pump();
                log.Add("covered: " + OverlayState(host));

                host.Cancel();
                Pump();
                log.Add($"closed: {OverlayState(host)}, outcome {showing.GetAwaiter().GetResult().Button}");
                return log;
            }
            finally
            {
                window.Close();
            }
        });

        Assert.Equal(
        [
            "cover requested: overlay hidden",
            "requested: overlay hidden",
            "covered: overlay visible",
            "uncovered: overlay hidden",
            "closed: overlay hidden, outcome Cancel",
        ],
        log);
    }

    [Fact]
    public void A_dialog_cancelled_while_waiting_for_the_cover_never_appears_and_releases_the_cover()
    {
        (List<string> log, DialogButton outcome) = WpfThread.Invoke(_ =>
        {
            List<string> log = [];
            var host = new DialogHost();
            Window window = ShowWindow(host);
            try
            {
                var region = new RecordingRegion(log, () => OverlayState(host));
                OverlayCoordinator.For(window).Register(region);

                Task<DialogOutcome> showing = host.ShowAsync(Delete);
                bool openWhileCovering = host.IsOpen;
                host.Cancel();
                region.Pending.SetResult();
                Pump();
                log.Add($"open while covering: {openWhileCovering}, open now: {host.IsOpen}, covered now: {OverlayCoordinator.For(window).IsCovered}");
                return (log, showing.GetAwaiter().GetResult().Button);
            }
            finally
            {
                window.Close();
            }
        });

        Assert.Equal(DialogButton.Cancel, outcome);
        Assert.Equal(["cover requested: overlay hidden", "uncovered: overlay hidden", "open while covering: True, open now: False, covered now: False"], log);
    }

    [Fact]
    public void Opening_focuses_the_default_button_and_Tab_cycles_within_the_dialog()
    {
        (string? initial, List<string?> cycle, bool behindReached) = WpfThread.Invoke(theme =>
        {
            var behind = new Button { Content = "Behind" };
            var host = new DialogHost { Content = new StackPanel { Children = { behind, new TextBox() } } };
            Window window = ShowWindow(host);
            try
            {
                behind.Focus();
                _ = host.ShowAsync(Delete);
                string? first = FocusedId();

                List<string?> visited = [];
                for (int step = 0; step < 8; step++)
                {
                    ((UIElement)Keyboard.FocusedElement).MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                    visited.Add(FocusedId());
                }

                bool reachedBehind = behind.IsKeyboardFocused;
                host.Cancel();
                return (first, visited, reachedBehind);
            }
            finally
            {
                window.Close();
            }
        });

        Assert.Equal("Dialog.Primary", initial);
        Assert.False(behindReached);
        Assert.Equal(["Dialog.CheckBox", "Dialog.Secondary", "Dialog.Cancel", "Dialog.Primary"], cycle.Take(4));
        Assert.Equal(cycle.Take(4), cycle.Skip(4));
    }

    [Fact]
    public void The_open_dialog_is_exposed_to_assistive_technology_as_a_dialog_named_by_its_title_and_described_by_its_message()
    {
        (string? id, string? name, string? help, string? type, bool isDialog) = WpfThread.Invoke(theme =>
        {
            var host = new DialogHost();
            Window window = ShowWindow(host);
            try
            {
                _ = host.ShowAsync(Delete);
                Pump();
                var surface = (FrameworkElement)host.Template.FindName("Surface", host);
                System.Windows.Automation.Peers.AutomationPeer peer = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(surface);
                (string?, string?, string?, string?, bool) result = (peer.GetAutomationId(), peer.GetName(), peer.GetHelpText(), peer.GetAutomationControlType().ToString(), peer.IsDialog());
                host.Cancel();
                return result;
            }
            finally
            {
                window.Close();
            }
        });

        Assert.Equal("Dialog", id);
        Assert.Equal(Delete.Title, name);
        Assert.Equal(Delete.Message, help);
        Assert.Equal("Window", type);
        Assert.True(isDialog);
    }

    [Fact]
    public void A_destructive_confirmation_focuses_cancel_and_makes_it_the_default_button()
    {
        (string? focused, bool cancelIsDefault, bool primaryIsDefault) = WpfThread.Invoke(theme =>
        {
            var host = new DialogHost();
            Window window = ShowWindow(host);
            try
            {
                _ = host.ShowAsync(Delete with { IsDestructive = true, DefaultButton = DialogButton.Cancel });
                var cancel = (Button)host.Template.FindName("PART_Cancel", host);
                var primary = (Button)host.Template.FindName("PART_Primary", host);
                string? id = FocusedId();
                host.Cancel();
                return (id, cancel.IsDefault, primary.IsDefault);
            }
            finally
            {
                window.Close();
            }
        });

        Assert.Equal("Dialog.Cancel", focused);
        Assert.True(cancelIsDefault);
        Assert.False(primaryIsDefault);
    }

    [Fact]
    public void Escape_cancels_and_focus_returns_to_the_element_that_had_it_before_opening()
    {
        (DialogOutcome outcome, bool open, bool behindFocused) = WpfThread.Invoke(_ =>
        {
            var behind = new Button { Content = "Behind" };
            var host = new DialogHost { Content = behind };
            Window window = ShowWindow(host);
            try
            {
                behind.Focus();
                Task<DialogOutcome> showing = host.ShowAsync(Delete);
                var checkBox = (CheckBox)host.Template.FindName("PART_CheckBox", host);
                checkBox.IsChecked = true;

                PressKey((UIElement)Keyboard.FocusedElement, Key.Escape);
                Pump();
                return (showing.GetAwaiter().GetResult(), host.IsOpen, behind.IsKeyboardFocused);
            }
            finally
            {
                window.Close();
            }
        });

        // 取消時不回報核取項目，即使它被勾選了
        Assert.Equal(new DialogOutcome(DialogButton.Cancel, false), outcome);
        Assert.False(open);
        Assert.True(behindFocused);
    }

    [Theory]
    [InlineData("PART_Primary", DialogButton.Primary)]
    [InlineData("PART_Secondary", DialogButton.Secondary)]
    [InlineData("PART_Cancel", DialogButton.Cancel)]
    public void Each_button_reports_its_choice_and_the_check_box_is_reported_unless_cancelled(string part, DialogButton expected)
    {
        DialogOutcome outcome = WpfThread.Invoke(_ =>
        {
            var host = new DialogHost();
            Window window = ShowWindow(host);
            try
            {
                Task<DialogOutcome> showing = host.ShowAsync(Delete);
                ((CheckBox)host.Template.FindName("PART_CheckBox", host)).IsChecked = true;
                var button = (Button)host.Template.FindName(part, host);
                button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, button));
                Pump();
                return showing.GetAwaiter().GetResult();
            }
            finally
            {
                window.Close();
            }
        });

        Assert.Equal(new DialogOutcome(expected, expected != DialogButton.Cancel), outcome);
    }

    [Fact]
    public void The_shell_can_tell_a_dialog_is_open_and_only_one_can_be_open_at_a_time()
    {
        (bool before, bool during, int changes, bool secondRejected, bool after) = WpfThread.Invoke(theme =>
        {
            var host = new DialogHost();
            Window window = ShowWindow(host);
            try
            {
                int changes = 0;
                host.IsOpenChanged += (_, _) => changes++;
                bool wasOpen = host.IsOpen;
                _ = host.ShowAsync(Delete);
                bool isOpen = host.IsOpen;
                Task<DialogOutcome> second = host.ShowAsync(Delete);
                host.Cancel();
                return (wasOpen, isOpen, changes, second.IsFaulted && second.Exception!.InnerException is InvalidOperationException, host.IsOpen);
            }
            finally
            {
                window.Close();
            }
        });

        Assert.False(before);
        Assert.True(during);
        Assert.Equal(2, changes);
        Assert.True(secondRejected);
        Assert.False(after);
    }

    [Fact]
    public void Optional_parts_are_hidden_when_not_requested()
    {
        (Visibility secondary, Visibility checkBox) = WpfThread.Invoke(theme =>
        {
            var host = new DialogHost();
            Window window = ShowWindow(host);
            try
            {
                _ = host.ShowAsync(new ConfirmationContent("Move?", "Move 2 conversations to Work.", "Move", "Cancel"));
                host.UpdateLayout();
                var result = (((UIElement)host.Template.FindName("PART_Secondary", host)).Visibility, ((UIElement)host.Template.FindName("PART_CheckBox", host)).Visibility);
                host.Cancel();
                return result;
            }
            finally
            {
                window.Close();
            }
        });

        Assert.Equal(Visibility.Collapsed, secondary);
        Assert.Equal(Visibility.Collapsed, checkBox);
    }

    private static string OverlayState(DialogHost host) =>
        host.Template.FindName("PART_Overlay", host) is UIElement { Visibility: Visibility.Visible } ? "overlay visible" : "overlay hidden";

    private static string? FocusedId() =>
        Keyboard.FocusedElement is DependencyObject focused ? AutomationProperties.GetAutomationId(focused) : null;
}
