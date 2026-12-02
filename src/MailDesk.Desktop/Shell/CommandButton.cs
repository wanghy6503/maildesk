using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using MailDesk.DesignSystem.Controls;
using MailDesk.DesignSystem.Interaction;
using MailDesk.Desktop.Input;
using MailDesk.Presentation.Commands;
using Button = MailDesk.DesignSystem.Controls.Button;

namespace MailDesk.Desktop.Shell;

/// <summary>命令列、閱讀窗格標頭與其他地方共用的命令按鈕：外觀、工具提示與不可用時的原因都一致。</summary>
internal static class CommandButton
{
    /// <summary>做出執行指定命令的按鈕；<paramref name="withLabel"/> 為否時只有圖示。</summary>
    public static Button Create(ShellContext context, string commandId, bool withLabel = false)
    {
        CommandDefinition definition = context.Commands.Registry.Get(commandId);
        Button button = Create(definition.Icon, definition.Title, withLabel ? definition.Title : null);
        AutomationProperties.SetAutomationId(button, commandId);
        button.Click += (_, _) => context.Execute(commandId);
        Refresh(context, button, commandId);
        return button;
    }

    /// <summary>以命令目前的可用性更新按鈕的原因與工具提示。</summary>
    public static void Refresh(ShellContext context, Button button, string commandId)
    {
        CommandDefinition definition = context.Commands.Registry.Get(commandId);
        CommandAvailability availability = context.Commands.GetAvailability(commandId);
        Availability.SetReason(button, availability.IsAvailable ? null : availability.Reason);
        button.ToolTip = new ShortcutToolTip(definition.Title, context.Shortcuts.Keymap.ShortcutText(commandId));
    }

    public static Button Create(string? icon, string name, string? label)
    {
        Button button = new();
        button.SetResourceReference(FrameworkElement.StyleProperty, label is null ? "Md.Button.Icon" : "Md.Button.Standard");
        AutomationProperties.SetName(button, name);

        if (label is null)
        {
            button.Content = icon is null ? null : CommandMenuItems.CreateIcon(icon);
            return button;
        }

        StackPanel content = new() { Orientation = Orientation.Horizontal };
        if (icon is not null)
        {
            content.Children.Add(CommandMenuItems.CreateIcon(icon));
        }

        double gap = icon is null ? 0 : LayoutTokens.Get("Md.Space.8");
        content.Children.Add(new TextBlock
        {
            Text = label,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(gap, 0, 0, 0),
        });
        button.Content = content;
        return button;
    }
}
