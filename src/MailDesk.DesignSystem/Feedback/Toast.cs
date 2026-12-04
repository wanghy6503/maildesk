using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using MailDesk.DesignSystem.Mail;

namespace MailDesk.DesignSystem.Feedback;

/// <summary>
/// 短暫通知的外觀：反相表面上的一行訊息、最多一個動作與關閉按鈕。
/// <see cref="IsCountdown"/> 時是倒數通知：顯示剩餘時間與進度。設定 <see cref="CancelText"/> 時以「取消」取代關閉按鈕。
/// </summary>
/// <remarks>
/// 這個元件只負責外觀與按鈕事件；它要蓋在網頁區上，所以在視窗中由 <see cref="ToastHost"/> 以彈出層呈現。
/// Gallery 的靜態預覽直接把它放在頁面內。
/// </remarks>
[TemplatePart(Name = ActionPart, Type = typeof(ButtonBase))]
[TemplatePart(Name = CancelPart, Type = typeof(ButtonBase))]
[TemplatePart(Name = ClosePart, Type = typeof(ButtonBase))]
public class Toast : Control
{
    public static readonly DependencyProperty MessageProperty = DependencyProperty.Register(
        nameof(Message), typeof(string), typeof(Toast), new PropertyMetadata(string.Empty));

    /// <summary>動作的文字，例如「復原」或「立即傳送」；空白時不顯示動作。</summary>
    public static readonly DependencyProperty ActionTextProperty = DependencyProperty.Register(
        nameof(ActionText), typeof(string), typeof(Toast), new PropertyMetadata(null, OnTextChanged));

    /// <summary>倒數通知的「取消」文字；設定後以它取代關閉按鈕。</summary>
    public static readonly DependencyProperty CancelTextProperty = DependencyProperty.Register(
        nameof(CancelText), typeof(string), typeof(Toast), new PropertyMetadata(null, OnTextChanged));

    /// <summary>倒數的剩餘時間，例如「4 秒」。</summary>
    public static readonly DependencyProperty DetailProperty = DependencyProperty.Register(
        nameof(Detail), typeof(string), typeof(Toast), new PropertyMetadata(null));

    /// <summary>倒數已經過的比例，0 到 1。</summary>
    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        nameof(Progress), typeof(double), typeof(Toast), new PropertyMetadata(0.0, null, (_, value) => double.IsNaN((double)value) ? 0.0 : Math.Clamp((double)value, 0, 1)));

    /// <summary>是否為倒數通知：顯示 <see cref="Detail"/> 與 <see cref="Progress"/>。</summary>
    public static readonly DependencyProperty IsCountdownProperty = DependencyProperty.Register(
        nameof(IsCountdown), typeof(bool), typeof(Toast), new PropertyMetadata(false));

    public static readonly RoutedEvent ActionClickEvent = EventManager.RegisterRoutedEvent(
        nameof(ActionClick), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(Toast));

    public static readonly RoutedEvent CancelClickEvent = EventManager.RegisterRoutedEvent(
        nameof(CancelClick), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(Toast));

    public static readonly RoutedEvent CloseClickEvent = EventManager.RegisterRoutedEvent(
        nameof(CloseClick), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(Toast));

    private static readonly DependencyPropertyKey HasActionKey = DependencyProperty.RegisterReadOnly(
        nameof(HasAction), typeof(bool), typeof(Toast), new PropertyMetadata(false));

    private static readonly DependencyPropertyKey HasCancelKey = DependencyProperty.RegisterReadOnly(
        nameof(HasCancel), typeof(bool), typeof(Toast), new PropertyMetadata(false));


    public static readonly DependencyProperty HasActionProperty = HasActionKey.DependencyProperty;

    public static readonly DependencyProperty HasCancelProperty = HasCancelKey.DependencyProperty;


    private const string ActionPart = "PART_Action";
    private const string CancelPart = "PART_Cancel";
    private const string ClosePart = "PART_Close";

    private ButtonBase? _action;
    private ButtonBase? _cancel;
    private ButtonBase? _close;

    static Toast()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(Toast), new FrameworkPropertyMetadata(typeof(Toast)));
    }

    public event RoutedEventHandler ActionClick
    {
        add => AddHandler(ActionClickEvent, value);
        remove => RemoveHandler(ActionClickEvent, value);
    }

    public event RoutedEventHandler CancelClick
    {
        add => AddHandler(CancelClickEvent, value);
        remove => RemoveHandler(CancelClickEvent, value);
    }

    public event RoutedEventHandler CloseClick
    {
        add => AddHandler(CloseClickEvent, value);
        remove => RemoveHandler(CloseClickEvent, value);
    }

    public string Message
    {
        get => (string)GetValue(MessageProperty);
        set => SetValue(MessageProperty, value);
    }

    public string? ActionText
    {
        get => (string?)GetValue(ActionTextProperty);
        set => SetValue(ActionTextProperty, value);
    }

    public string? CancelText
    {
        get => (string?)GetValue(CancelTextProperty);
        set => SetValue(CancelTextProperty, value);
    }

    public string? Detail
    {
        get => (string?)GetValue(DetailProperty);
        set => SetValue(DetailProperty, value);
    }

    public double Progress
    {
        get => (double)GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, value);
    }

    public bool HasAction => (bool)GetValue(HasActionProperty);

    public bool HasCancel => (bool)GetValue(HasCancelProperty);

    public bool IsCountdown
    {
        get => (bool)GetValue(IsCountdownProperty);
        set => SetValue(IsCountdownProperty, value);
    }

    /// <summary>
    /// 通知在輔助技術中是一個以訊息為名稱的群組，裡面是動作與關閉按鈕；沒有自己的自動化介面時，
    /// 呼叫端設定的自動化識別碼與名稱都不會出現，輔助技術只看到零散的文字與按鈕。
    /// </summary>
    protected override AutomationPeer OnCreateAutomationPeer() => new NamedAutomationPeer(this, AutomationControlType.Group, () => Message);

    public override void OnApplyTemplate()
    {
        Hook(ref _action, ActionPart, ActionClickEvent);
        Hook(ref _cancel, CancelPart, CancelClickEvent);
        Hook(ref _close, ClosePart, CloseClickEvent);
        base.OnApplyTemplate();
    }

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var toast = (Toast)d;
        toast.SetValue(HasActionKey, !string.IsNullOrWhiteSpace(toast.ActionText));
        toast.SetValue(HasCancelKey, !string.IsNullOrWhiteSpace(toast.CancelText));
    }


    private void Hook(ref ButtonBase? button, string part, RoutedEvent raised)
    {
        if (button is not null)
        {
            button.Click -= OnPartClick;
        }

        button = GetTemplateChild(part) as ButtonBase;
        if (button is not null)
        {
            button.Tag = raised;
            button.Click += OnPartClick;
        }
    }

    private void OnPartClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        RaiseEvent(new RoutedEventArgs((RoutedEvent)((ButtonBase)sender).Tag, this));
    }
}
