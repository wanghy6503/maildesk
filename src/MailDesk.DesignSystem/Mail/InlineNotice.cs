using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;

namespace MailDesk.DesignSystem.Mail;

public enum NoticeSeverity
{
    Info,
    Success,
    Warning,
    Error,
}

/// <summary>
/// 行內通知：畫在內容之中、與它說明的對象相鄰。圖示與底色依嚴重程度；標題、說明、最多兩個動作、可選的關閉按鈕。
/// 通知可以取得焦點；第一次出現時請輔助技術朗讀一次。
/// </summary>
public sealed class InlineNotice : Control
{
    public static readonly DependencyProperty SeverityProperty = DependencyProperty.Register(
        nameof(Severity), typeof(NoticeSeverity), typeof(InlineNotice), new PropertyMetadata(NoticeSeverity.Info));

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(InlineNotice), new PropertyMetadata(null));

    public static readonly DependencyProperty MessageProperty = DependencyProperty.Register(
        nameof(Message), typeof(string), typeof(InlineNotice), new PropertyMetadata(null));

    /// <summary>最多兩個動作。</summary>
    public static readonly DependencyProperty ActionsProperty = DependencyProperty.Register(
        nameof(Actions),
        typeof(IReadOnlyList<CommandItem>),
        typeof(InlineNotice),
        new PropertyMetadata(null),
        value => value is null or IReadOnlyList<CommandItem> { Count: <= 2 });

    /// <summary>關閉的命令；有提供時才顯示關閉按鈕。</summary>
    public static readonly DependencyProperty DismissCommandProperty = DependencyProperty.Register(
        nameof(DismissCommand), typeof(ICommand), typeof(InlineNotice), new PropertyMetadata(null));

    private bool _announced;

    public InlineNotice() => Loaded += OnLoaded;

    public NoticeSeverity Severity { get => (NoticeSeverity)GetValue(SeverityProperty); set => SetValue(SeverityProperty, value); }

    public string? Title { get => (string?)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }

    public string? Message { get => (string?)GetValue(MessageProperty); set => SetValue(MessageProperty, value); }

    public IReadOnlyList<CommandItem>? Actions
    {
        get => (IReadOnlyList<CommandItem>?)GetValue(ActionsProperty);
        set => SetValue(ActionsProperty, value);
    }

    public ICommand? DismissCommand { get => (ICommand?)GetValue(DismissCommandProperty); set => SetValue(DismissCommandProperty, value); }

    /// <summary>輔助名稱：嚴重程度、標題與說明。</summary>
    public string ComposeAccessibleName() => MailStrings.Join(
    [
        MailStrings.Get(Severity switch
        {
            NoticeSeverity.Success => "NoticeSuccess",
            NoticeSeverity.Warning => "NoticeWarning",
            NoticeSeverity.Error => "NoticeError",
            _ => "NoticeInfo",
        }),
        Title,
        Message,
    ]);

    protected override AutomationPeer OnCreateAutomationPeer() =>
        new NamedAutomationPeer(this, AutomationControlType.Group, ComposeAccessibleName);

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // 同一則通知只朗讀一次；之後從版面移除再加入（例如切換分頁）不再朗讀
        if (_announced)
        {
            return;
        }

        _announced = true;
        AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(this);
        peer.RaiseNotificationEvent(
            AutomationNotificationKind.Other,
            Severity == NoticeSeverity.Error ? AutomationNotificationProcessing.ImportantMostRecent : AutomationNotificationProcessing.MostRecent,
            ComposeAccessibleName(),
            nameof(InlineNotice));
    }
}
