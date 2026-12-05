using System.Collections;
using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using MailDesk.DesignSystem.Mail;

namespace MailDesk.DesignSystem.Feedback;

/// <summary>行內通知的嚴重程度；決定圖示與底色。</summary>
public enum NotificationKind
{
    Info,
    Success,
    Warning,
    Error,
}

/// <summary>通知列中的一則通知要顯示的內容。</summary>
public sealed class NotificationBarItem
{
    /// <summary>呼叫端用來辨認是哪一則通知的識別碼。</summary>
    public required string Id { get; init; }

    public NotificationKind Kind { get; init; }

    public required string Title { get; init; }

    public string? Message { get; init; }

    /// <summary>第一個動作的文字；空白時不顯示。</summary>
    public string? PrimaryActionText { get; init; }

    /// <summary>第二個動作的文字；空白時不顯示。</summary>
    public string? SecondaryActionText { get; init; }

    public bool IsDismissible { get; init; } = true;
}

/// <summary>通知列中的按鈕被按下：哪一則通知、第幾個動作（0 或 1）。</summary>
public sealed class NotificationActionEventArgs(RoutedEvent routedEvent, NotificationBarItem item, int actionIndex) : RoutedEventArgs(routedEvent)
{
    public NotificationBarItem Item { get; } = item;

    /// <summary>動作的索引；關閉按鈕為 -1。</summary>
    public int ActionIndex { get; } = actionIndex;
}

/// <summary>
/// 內容區頂端的通知堆疊：依 <see cref="ItemsSource"/> 的順序顯示，收合時最多 <see cref="VisibleLimit"/> 則，
/// 其餘以「還有 N 則」的按鈕展開；展開後全部顯示並可收合。
/// </summary>
public class NotificationBar : Control
{
    /// <summary>收合時最多顯示的則數。</summary>
    public const int VisibleLimit = 3;

    public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(
        nameof(ItemsSource), typeof(IEnumerable), typeof(NotificationBar), new PropertyMetadata(null, OnLayoutInputChanged));

    public static readonly DependencyProperty IsExpandedProperty = DependencyProperty.Register(
        nameof(IsExpanded), typeof(bool), typeof(NotificationBar), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnLayoutInputChanged));

    /// <summary>展開按鈕的格式字串，<c>{0}</c> 是沒有顯示的則數，例如「還有 {0} 則」。</summary>
    public static readonly DependencyProperty OverflowTextFormatProperty = DependencyProperty.Register(
        nameof(OverflowTextFormat), typeof(string), typeof(NotificationBar), new PropertyMetadata("{0}", OnLayoutInputChanged));

    /// <summary>收合按鈕的文字。</summary>
    public static readonly DependencyProperty CollapseTextProperty = DependencyProperty.Register(
        nameof(CollapseText), typeof(string), typeof(NotificationBar), new PropertyMetadata(string.Empty, OnLayoutInputChanged));

    public static readonly RoutedEvent ActionInvokedEvent = EventManager.RegisterRoutedEvent(
        nameof(ActionInvoked), RoutingStrategy.Bubble, typeof(EventHandler<NotificationActionEventArgs>), typeof(NotificationBar));

    public static readonly RoutedEvent DismissRequestedEvent = EventManager.RegisterRoutedEvent(
        nameof(DismissRequested), RoutingStrategy.Bubble, typeof(EventHandler<NotificationActionEventArgs>), typeof(NotificationBar));

    private static readonly DependencyPropertyKey DisplayedItemsKey = DependencyProperty.RegisterReadOnly(
        nameof(DisplayedItems), typeof(IReadOnlyList<NotificationBarItem>), typeof(NotificationBar), new PropertyMetadata(Array.Empty<NotificationBarItem>()));

    private static readonly DependencyPropertyKey HasOverflowKey = DependencyProperty.RegisterReadOnly(
        nameof(HasOverflow), typeof(bool), typeof(NotificationBar), new PropertyMetadata(false));

    private static readonly DependencyPropertyKey ToggleTextKey = DependencyProperty.RegisterReadOnly(
        nameof(ToggleText), typeof(string), typeof(NotificationBar), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty DisplayedItemsProperty = DisplayedItemsKey.DependencyProperty;

    public static readonly DependencyProperty HasOverflowProperty = HasOverflowKey.DependencyProperty;

    public static readonly DependencyProperty ToggleTextProperty = ToggleTextKey.DependencyProperty;

    /// <summary>範本中按鈕的 <see cref="FrameworkElement.Tag"/>，用來分辨按下的是哪一個按鈕。</summary>
    public const string PrimaryActionTag = "Primary";

    public const string SecondaryActionTag = "Secondary";

    public const string DismissTag = "Dismiss";

    public const string ToggleTag = "Toggle";

    static NotificationBar()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(NotificationBar), new FrameworkPropertyMetadata(typeof(NotificationBar)));
    }

    public NotificationBar() => AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnButtonClick));

    /// <summary>
    /// 以群組呈現給輔助技術：沒有自己的介面元素時，通知列在 UI Automation 樹中只剩散落的文字與按鈕，
    /// 螢幕閱讀器無法得知它們同屬一個通知區，以識別碼也找不到它。
    /// </summary>
    protected override AutomationPeer OnCreateAutomationPeer() => new NamedAutomationPeer(this, AutomationControlType.Group, () => null);

    public event EventHandler<NotificationActionEventArgs> ActionInvoked
    {
        add => AddHandler(ActionInvokedEvent, value);
        remove => RemoveHandler(ActionInvokedEvent, value);
    }

    public event EventHandler<NotificationActionEventArgs> DismissRequested
    {
        add => AddHandler(DismissRequestedEvent, value);
        remove => RemoveHandler(DismissRequestedEvent, value);
    }

    /// <summary>要顯示的通知，已依重要性排序的 <see cref="NotificationBarItem"/>。</summary>
    public IEnumerable? ItemsSource
    {
        get => (IEnumerable?)GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    public bool IsExpanded
    {
        get => (bool)GetValue(IsExpandedProperty);
        set => SetValue(IsExpandedProperty, value);
    }

    public string OverflowTextFormat
    {
        get => (string)GetValue(OverflowTextFormatProperty);
        set => SetValue(OverflowTextFormatProperty, value);
    }

    public string CollapseText
    {
        get => (string)GetValue(CollapseTextProperty);
        set => SetValue(CollapseTextProperty, value);
    }

    /// <summary>目前畫在畫面上的通知。</summary>
    public IReadOnlyList<NotificationBarItem> DisplayedItems => (IReadOnlyList<NotificationBarItem>)GetValue(DisplayedItemsProperty);

    /// <summary>通知超過上限，顯示展開或收合的按鈕。</summary>
    public bool HasOverflow => (bool)GetValue(HasOverflowProperty);

    /// <summary>展開或收合按鈕目前的文字。</summary>
    public string ToggleText => (string)GetValue(ToggleTextProperty);

    private static void OnLayoutInputChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((NotificationBar)d).UpdateLayoutState();

    private void UpdateLayoutState()
    {
        NotificationBarItem[] all = ItemsSource?.OfType<NotificationBarItem>().ToArray() ?? [];
        int hidden = Math.Max(0, all.Length - VisibleLimit);
        bool expanded = IsExpanded && hidden > 0;
        SetValue(DisplayedItemsKey, expanded ? all : all.Take(VisibleLimit).ToArray());
        SetValue(HasOverflowKey, hidden > 0);
        SetValue(ToggleTextKey, expanded ? CollapseText : string.Format(CultureInfo.CurrentCulture, OverflowTextFormat, hidden));
    }

    private void OnButtonClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not FrameworkElement { Tag: string tag } button)
        {
            return;
        }

        if (tag == ToggleTag)
        {
            e.Handled = true;
            IsExpanded = !IsExpanded;
            return;
        }

        if (button.DataContext is not NotificationBarItem item)
        {
            return;
        }

        e.Handled = true;
        switch (tag)
        {
            case PrimaryActionTag:
                RaiseEvent(new NotificationActionEventArgs(ActionInvokedEvent, item, 0));
                break;
            case SecondaryActionTag:
                RaiseEvent(new NotificationActionEventArgs(ActionInvokedEvent, item, 1));
                break;
            case DismissTag:
                RaiseEvent(new NotificationActionEventArgs(DismissRequestedEvent, item, -1));
                break;
        }
    }
}
