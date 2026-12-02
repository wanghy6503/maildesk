using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using MailDesk.DesignSystem.Interaction;
using MailDesk.DesignSystem.Tests.Controls;
using MailDesk.DesignSystem.Theming;
using MdButton = MailDesk.DesignSystem.Controls.Button;

namespace MailDesk.DesignSystem.Tests.Styles;

public sealed class AvailabilityStyleTests
{
    private const string Reason = "Add an account first.";

    public static TheoryData<string> Controls { get; } =
    [
        "Button",
        "md:Button",
        "Md.Button.Primary",
        "Md.Button.Subtle",
        "Md.Button.Icon",
        "Md.Button.Danger",
        "ToggleButton",
        "ui:SplitButton",
        "ui:DropDownButton",
        "MenuItem",
    ];

    [Theory]
    [MemberData(nameof(Controls))]
    public void An_unavailable_control_looks_disabled_stays_reachable_and_explains_why(string kind)
    {
        (Color foreground, Color disabled, bool enabled, bool focusable, bool tabStop, object? toolTip, string help) = WpfThread.Invoke(theme =>
        {
            theme.Apply(AppearanceSettings.Default with { Theme = ThemePreference.Light });
            Control control = Layout.Host(Create(kind));
            Availability.SetReason(control, Reason);
            control.UpdateLayout();
            return (
                ((SolidColorBrush)control.Foreground).Color,
                theme.Colors["Text.Disabled"],
                control.IsEnabled,
                control.Focusable,
                KeyboardNavigation.GetIsTabStop(control),
                control.ToolTip,
                AutomationProperties.GetHelpText(control));
        });

        Assert.Equal(disabled, foreground);
        Assert.True(enabled);
        Assert.True(focusable);
        Assert.True(tabStop);
        Assert.Equal(Reason, toolTip);
        Assert.Equal(Reason, help);
    }

    [Theory]
    [MemberData(nameof(Controls))]
    public void Clearing_the_reason_restores_the_normal_appearance(string kind)
    {
        (Color before, Color after, Color disabled, object? toolTip, string help) = WpfThread.Invoke(theme =>
        {
            theme.Apply(AppearanceSettings.Default with { Theme = ThemePreference.Light });
            Control control = Layout.Host(Create(kind));
            Color normal = ((SolidColorBrush)control.Foreground).Color;
            Availability.SetReason(control, Reason);
            Availability.SetReason(control, null);
            control.UpdateLayout();
            return (normal, ((SolidColorBrush)control.Foreground).Color, theme.Colors["Text.Disabled"], control.ToolTip, AutomationProperties.GetHelpText(control));
        });

        Assert.NotEqual(disabled, before);
        Assert.Equal(before, after);
        Assert.Null(toolTip);
        Assert.Equal(string.Empty, help);
    }

    [Fact]
    public void A_control_with_its_own_tool_tip_shows_the_reason_while_unavailable()
    {
        (string shown, string restored) = WpfThread.Invoke(_ =>
        {
            MdButton button = Layout.Host(new MdButton { Content = "Archive", ToolTip = "Archive (E)" });
            Availability.SetReason(button, Reason);
            var tip = new ToolTip { Content = button.ToolTip, PlacementTarget = button };
            Layout.Arrange(tip);
            string whileUnavailable = ShownText(tip);

            Availability.SetReason(button, null);
            Layout.Arrange(tip);
            return (whileUnavailable, ShownText(tip));
        });

        Assert.Equal(Reason, shown);
        Assert.Equal("Archive (E)", restored);
    }

    private static string ShownText(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            string text = child is TextBlock block ? block.Text : ShownText(child);
            if (text.Length > 0)
            {
                return text;
            }
        }

        return string.Empty;
    }

    private static Control Create(string kind) => kind switch
    {
        "Button" => new Button { Content = "Archive" },
        "md:Button" => new MdButton { Content = "Archive" },
        "ToggleButton" => new ToggleButton { Content = "Show preview" },
        "ui:SplitButton" => new Wpf.Ui.Controls.SplitButton { Content = "Reply" },
        "ui:DropDownButton" => new Wpf.Ui.Controls.DropDownButton { Content = "Sort" },
        "MenuItem" => new MenuItem { Header = "Archive" },
        _ => Styled(new MdButton { Content = "Archive" }, kind),
    };

    private static Control Styled(Control control, string style)
    {
        control.SetResourceReference(FrameworkElement.StyleProperty, style);
        return control;
    }
}
