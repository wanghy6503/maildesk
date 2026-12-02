using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace MailDesk.DesignSystem.Mail;

/// <summary>
/// 導覽項目（檢視或資料夾）：圖示、名稱、右側的數量，以及目前所在的指示。資料夾項目可以展開與收合並有縮排層級；
/// 作為拖放目標時顯示外框，停留一段時間後發出 <see cref="AutoExpandRequestedEvent"/>。
/// </summary>
/// <remarks>
/// 保留按鈕的語意：點擊、Enter 與空白鍵執行 <c>Command</c>。可展開的項目以右方向鍵展開、左方向鍵收合，
/// 展開箭頭只是滑鼠的捷徑，不是 Tab 鍵的停駐點。
/// </remarks>
public sealed class NavItem : Button
{
    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
        nameof(Icon), typeof(string), typeof(NavItem), new PropertyMetadata(null));

    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label), typeof(string), typeof(NavItem), new PropertyMetadata(null));

    /// <summary>右側的數量：一般是未讀數；<see cref="IsCountAttention"/> 時是需要處理的數量。零表示不顯示。</summary>
    public static readonly DependencyProperty CountProperty = DependencyProperty.Register(
        nameof(Count), typeof(int), typeof(NavItem), new PropertyMetadata(0, OnCountChanged));

    public static readonly DependencyProperty IsCountAttentionProperty = DependencyProperty.Register(
        nameof(IsCountAttention), typeof(bool), typeof(NavItem), new PropertyMetadata(false));

    public static readonly DependencyProperty IsCurrentProperty = DependencyProperty.Register(
        nameof(IsCurrent), typeof(bool), typeof(NavItem), new PropertyMetadata(false));

    public static readonly DependencyProperty IsExpandableProperty = DependencyProperty.Register(
        nameof(IsExpandable), typeof(bool), typeof(NavItem), new PropertyMetadata(false, OnDropStateChanged));

    public static readonly DependencyProperty IsExpandedProperty = DependencyProperty.Register(
        nameof(IsExpanded),
        typeof(bool),
        typeof(NavItem),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnIsExpandedChanged));

    /// <summary>資料夾樹中的層級，0 是最上層。</summary>
    public static readonly DependencyProperty LevelProperty = DependencyProperty.Register(
        nameof(Level), typeof(int), typeof(NavItem), new PropertyMetadata(0, OnLevelChanged), value => value is >= 0);

    /// <summary>拖曳中的項目正停在這個項目上，而且可以放下。</summary>
    public static readonly DependencyProperty IsDropTargetProperty = DependencyProperty.Register(
        nameof(IsDropTarget), typeof(bool), typeof(NavItem), new PropertyMetadata(false, OnDropStateChanged));

    private static readonly DependencyPropertyKey CountTextKey = DependencyProperty.RegisterReadOnly(
        nameof(CountText), typeof(string), typeof(NavItem), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty CountTextProperty = CountTextKey.DependencyProperty;

    private static readonly DependencyPropertyKey IndentKey = DependencyProperty.RegisterReadOnly(
        nameof(Indent), typeof(double), typeof(NavItem), new PropertyMetadata(0d));

    public static readonly DependencyProperty IndentProperty = IndentKey.DependencyProperty;

    public static readonly RoutedEvent AutoExpandRequestedEvent = EventManager.RegisterRoutedEvent(
        nameof(AutoExpandRequested), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(NavItem));

    /// <summary>每一層縮排的寬度，取間距階梯上的值。</summary>
    private const double IndentStep = 16;

    private const string ExpanderPart = "PART_Expander";

    // 與檔案總管拖曳時停在資料夾上自動展開的等待時間相近
    private static readonly TimeSpan AutoExpandDelay = TimeSpan.FromSeconds(1);

    private DispatcherTimer? _autoExpandTimer;

    public NavItem() => AddHandler(ClickEvent, new RoutedEventHandler(OnExpanderClick));

    public event RoutedEventHandler AutoExpandRequested
    {
        add => AddHandler(AutoExpandRequestedEvent, value);
        remove => RemoveHandler(AutoExpandRequestedEvent, value);
    }

    public string? Icon { get => (string?)GetValue(IconProperty); set => SetValue(IconProperty, value); }

    public string? Label { get => (string?)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }

    public int Count { get => (int)GetValue(CountProperty); set => SetValue(CountProperty, value); }

    public bool IsCountAttention { get => (bool)GetValue(IsCountAttentionProperty); set => SetValue(IsCountAttentionProperty, value); }

    public bool IsCurrent { get => (bool)GetValue(IsCurrentProperty); set => SetValue(IsCurrentProperty, value); }

    public bool IsExpandable { get => (bool)GetValue(IsExpandableProperty); set => SetValue(IsExpandableProperty, value); }

    public bool IsExpanded { get => (bool)GetValue(IsExpandedProperty); set => SetValue(IsExpandedProperty, value); }

    public int Level { get => (int)GetValue(LevelProperty); set => SetValue(LevelProperty, value); }

    public bool IsDropTarget { get => (bool)GetValue(IsDropTargetProperty); set => SetValue(IsDropTargetProperty, value); }

    public string CountText => (string)GetValue(CountTextProperty);

    /// <summary>依層級的縮排寬度。</summary>
    public double Indent => (double)GetValue(IndentProperty);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (IsExpandable && e.Key == Key.Right && !IsExpanded)
        {
            IsExpanded = true;
            e.Handled = true;
        }
        else if (IsExpandable && e.Key == Key.Left && IsExpanded)
        {
            IsExpanded = false;
            e.Handled = true;
        }
        else
        {
            base.OnKeyDown(e);
        }
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new NavItemAutomationPeer(this);

    private static void OnCountChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        d.SetValue(CountTextKey, CountFormat.Format((int)e.NewValue));

    private static void OnLevelChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        d.SetValue(IndentKey, (int)e.NewValue * IndentStep);

    private static void OnIsExpandedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var item = (NavItem)d;
        item.UpdateAutoExpandTimer();
        if (UIElementAutomationPeer.FromElement(item) is { } peer)
        {
            peer.RaisePropertyChangedEvent(
                ExpandCollapsePatternIdentifiers.ExpandCollapseStateProperty,
                (bool)e.OldValue ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed,
                (bool)e.NewValue ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed);
        }
    }

    private static void OnDropStateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((NavItem)d).UpdateAutoExpandTimer();

    private void UpdateAutoExpandTimer()
    {
        bool waiting = IsDropTarget && IsExpandable && !IsExpanded;
        if (!waiting)
        {
            _autoExpandTimer?.Stop();
            return;
        }

        if (_autoExpandTimer is null)
        {
            _autoExpandTimer = new DispatcherTimer(DispatcherPriority.Input, Dispatcher) { Interval = AutoExpandDelay };
            _autoExpandTimer.Tick += OnAutoExpandTick;
        }

        _autoExpandTimer.Stop();
        _autoExpandTimer.Start();
    }

    private void OnAutoExpandTick(object? sender, EventArgs e)
    {
        _autoExpandTimer?.Stop();
        RaiseEvent(new RoutedEventArgs(AutoExpandRequestedEvent, this));
    }

    // 展開箭頭是項目內的按鈕；它的點擊只切換展開，不當成點擊項目本身
    private void OnExpanderClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement { Name: ExpanderPart })
        {
            e.Handled = true;
            IsExpanded = !IsExpanded;
        }
    }

    private sealed class NavItemAutomationPeer(NavItem owner) : ButtonAutomationPeer(owner), IExpandCollapseProvider
    {
        private NavItem Item => (NavItem)Owner;

        ExpandCollapseState IExpandCollapseProvider.ExpandCollapseState =>
            !Item.IsExpandable ? ExpandCollapseState.LeafNode : Item.IsExpanded ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed;

        public override object? GetPattern(PatternInterface patternInterface) =>
            patternInterface == PatternInterface.ExpandCollapse && Item.IsExpandable ? this : base.GetPattern(patternInterface);

        void IExpandCollapseProvider.Expand() => Item.IsExpanded = true;

        void IExpandCollapseProvider.Collapse() => Item.IsExpanded = false;

        protected override AutomationControlType GetAutomationControlTypeCore() =>
            Item.IsExpandable || Item.Level > 0 ? AutomationControlType.TreeItem : AutomationControlType.ListItem;

        protected override string GetClassNameCore() => nameof(NavItem);

        protected override string GetNameCore() => MailStrings.Join(
        [
            Item.Label,
            Item.CountText.Length == 0 ? null : MailStrings.Format(Item.IsCountAttention ? "AttentionCount" : "UnreadCount", Item.CountText),
        ]);

        protected override string GetItemStatusCore() => Item.IsCurrent ? MailStrings.Get("CurrentLocation") : string.Empty;
    }
}
