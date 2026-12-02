using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace MailDesk.DesignSystem.Mail;

/// <summary>
/// 空狀態：置中的圖示、標題、說明，最多一個主要動作與一個次要動作。文字說明為什麼是空的，以及接下來可以做什麼。
/// </summary>
public sealed class EmptyState : Control
{
    /// <summary>Fluent System Icons 的符號名稱，建議使用 48 尺寸的版本（例如 <c>Mail48</c>）。</summary>
    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
        nameof(Icon), typeof(string), typeof(EmptyState), new PropertyMetadata(null));

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(EmptyState), new PropertyMetadata(null));

    public static readonly DependencyProperty DescriptionProperty = DependencyProperty.Register(
        nameof(Description), typeof(string), typeof(EmptyState), new PropertyMetadata(null));

    public static readonly DependencyProperty PrimaryActionProperty = DependencyProperty.Register(
        nameof(PrimaryAction), typeof(CommandItem), typeof(EmptyState), new PropertyMetadata(null));

    public static readonly DependencyProperty SecondaryActionProperty = DependencyProperty.Register(
        nameof(SecondaryAction), typeof(CommandItem), typeof(EmptyState), new PropertyMetadata(null));

    public string? Icon { get => (string?)GetValue(IconProperty); set => SetValue(IconProperty, value); }

    public string? Title { get => (string?)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }

    public string? Description { get => (string?)GetValue(DescriptionProperty); set => SetValue(DescriptionProperty, value); }

    public CommandItem? PrimaryAction { get => (CommandItem?)GetValue(PrimaryActionProperty); set => SetValue(PrimaryActionProperty, value); }

    public CommandItem? SecondaryAction { get => (CommandItem?)GetValue(SecondaryActionProperty); set => SetValue(SecondaryActionProperty, value); }

    protected override AutomationPeer OnCreateAutomationPeer() =>
        new NamedAutomationPeer(this, AutomationControlType.Group, () => MailStrings.Join([Title, Description]));
}
