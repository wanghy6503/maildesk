using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace MailDesk.DesignSystem.Mail;

/// <summary>
/// 郵件清單的日期群組標頭（今天、昨天、本週……）。文字由呼叫端提供；
/// 捲動時固定在清單頂端是清單的行為，由放置它的清單負責。
/// </summary>
public sealed class DateGroupHeader : Control
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(DateGroupHeader), new PropertyMetadata(null));

    public string? Title { get => (string?)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }

    protected override AutomationPeer OnCreateAutomationPeer() => new NamedAutomationPeer(this, AutomationControlType.HeaderItem, () => Title);
}
