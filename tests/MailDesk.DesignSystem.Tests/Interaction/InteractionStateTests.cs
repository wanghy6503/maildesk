using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using MailDesk.DesignSystem.Interaction;

namespace MailDesk.DesignSystem.Tests.Interaction;

public sealed class InteractionStateTests
{
    [Fact]
    public void A_tracked_element_starts_in_no_state()
    {
        (bool hovered, bool pressed, bool focus) = WpfThread.Invoke(_ =>
        {
            var button = new Button();
            InteractionState.SetTrack(button, true);
            return States(button);
        });

        Assert.False(hovered);
        Assert.False(pressed);
        Assert.False(focus);
    }

    [Theory]
    [InlineData(InteractionPreview.Hover, true, false, false)]
    [InlineData(InteractionPreview.Pressed, false, true, false)]
    [InlineData(InteractionPreview.Focus, false, false, true)]
    [InlineData(InteractionPreview.Hover | InteractionPreview.Focus, true, false, true)]
    [InlineData(InteractionPreview.Hover | InteractionPreview.Pressed | InteractionPreview.Focus, true, true, true)]
    public void Preview_forces_exactly_the_requested_states(InteractionPreview preview, bool hovered, bool pressed, bool focus)
    {
        (bool Hovered, bool Pressed, bool Focus) actual = WpfThread.Invoke(_ =>
        {
            var border = new Border();
            InteractionState.SetTrack(border, true);
            InteractionState.SetPreview(border, preview);
            return States(border);
        });

        Assert.Equal((hovered, pressed, focus), actual);
    }

    [Fact]
    public void Preview_set_on_a_container_reaches_tracked_descendants_only()
    {
        ((bool, bool, bool) tracked, (bool, bool, bool) untracked) = WpfThread.Invoke(_ =>
        {
            var trackedButton = new Button();
            var untrackedButton = new Button();
            InteractionState.SetTrack(trackedButton, true);

            // 設計系統的按鈕樣式預設會追蹤；這裡明確關閉，代表一個沒有追蹤的元素
            InteractionState.SetTrack(untrackedButton, false);
            var panel = new StackPanel { Children = { trackedButton, untrackedButton } };

            InteractionState.SetPreview(panel, InteractionPreview.Hover | InteractionPreview.Pressed);
            return (States(trackedButton), States(untrackedButton));
        });

        Assert.Equal((true, true, false), tracked);
        Assert.Equal((false, false, false), untracked);
    }

    [Fact]
    public void Clearing_the_preview_returns_the_element_to_its_real_state()
    {
        (bool, bool, bool) states = WpfThread.Invoke(_ =>
        {
            var button = new Button();
            InteractionState.SetTrack(button, true);
            InteractionState.SetPreview(button, InteractionPreview.Hover | InteractionPreview.Focus);
            InteractionState.SetPreview(button, InteractionPreview.None);
            return States(button);
        });

        Assert.Equal((false, false, false), states);
    }

    [Fact]
    public void An_element_that_stops_being_tracked_reports_no_state()
    {
        (bool, bool, bool) states = WpfThread.Invoke(_ =>
        {
            var button = new Button();
            InteractionState.SetTrack(button, true);
            InteractionState.SetPreview(button, InteractionPreview.Hover | InteractionPreview.Pressed | InteractionPreview.Focus);
            InteractionState.SetTrack(button, false);
            return States(button);
        });

        Assert.Equal((false, false, false), states);
    }

    [Fact]
    public void A_style_can_turn_tracking_on_and_trigger_on_the_states()
    {
        (Thickness rest, Thickness hovered) = WpfThread.Invoke(_ =>
        {
            var style = new Style(typeof(Border));
            style.Setters.Add(new Setter(InteractionState.TrackProperty, true));
            var trigger = new Trigger { Property = InteractionState.IsHoveredProperty, Value = true };
            trigger.Setters.Add(new Setter(Border.BorderThicknessProperty, new Thickness(3)));
            style.Triggers.Add(trigger);

            var border = new Border { Style = style };
            Thickness before = border.BorderThickness;
            InteractionState.SetPreview(border, InteractionPreview.Hover);
            return (before, border.BorderThickness);
        });

        Assert.Equal(new Thickness(0), rest);
        Assert.Equal(new Thickness(3), hovered);
    }

    [Fact]
    public void An_unavailable_reason_marks_the_element_and_is_exposed_to_assistive_technology()
    {
        (bool unavailable, string help, bool enabled, bool focusable) = WpfThread.Invoke(_ =>
        {
            var button = new Button();
            Availability.SetReason(button, "Add an account first.");
            return (Availability.GetIsUnavailable(button), AutomationProperties.GetHelpText(button), button.IsEnabled, button.Focusable);
        });

        Assert.True(unavailable);
        Assert.Equal("Add an account first.", help);

        // 不可用的控制項仍然是啟用且可取得焦點的：鍵盤使用者才到得了它並得知原因
        Assert.True(enabled);
        Assert.True(focusable);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Without_a_reason_the_element_is_available(string? reason)
    {
        (bool unavailable, string help) = WpfThread.Invoke(_ =>
        {
            var button = new Button();
            Availability.SetReason(button, "Add an account first.");
            Availability.SetReason(button, reason);
            return (Availability.GetIsUnavailable(button), AutomationProperties.GetHelpText(button));
        });

        Assert.False(unavailable);
        Assert.Equal(string.Empty, help);
    }

    private static (bool Hovered, bool Pressed, bool Focus) States(DependencyObject element) =>
        (InteractionState.GetIsHovered(element), InteractionState.GetIsPressed(element), InteractionState.GetIsFocusVisible(element));
}
