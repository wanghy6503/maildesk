using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MailDesk.Core.Mailbox;
using MailDesk.DesignSystem.Mail;
using MailDesk.Desktop.Input;
using MailDesk.Desktop.Operations;
using MailDesk.Desktop.Shell;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Search;

namespace MailDesk.Desktop.Views;

/// <summary>
/// 清單窗格：檢視標題、篩選條件與依日期分組的郵件列。清單控制項不自行保存選取，
/// 滑鼠與鍵盤的輸入都轉成對工作脈絡的呼叫。
/// </summary>
internal sealed partial class ListPaneView : UserControl
{
    // 接近底部這麼多個畫面高度時開始載入更多
    private const double LoadMoreMargin = 0.5;

    private ScrollViewer? _scroller;
    private MailRow? _pressed;
    private Point _pressedAt;
    private ThreadRowViewModel? _anchor;
    private double _anchorOffset;
    private bool _restoring;

    public ListPaneView()
    {
        InitializeComponent();
        AddHandler(MailRow.SelectionToggleRequestedEvent, new RoutedEventHandler(OnSelectionToggleRequested));
        AddHandler(MailRow.OpenRequestedEvent, new RoutedEventHandler(OnOpenRequested));
        AddHandler(MailRow.SelectRequestedEvent, new RoutedEventHandler(OnSelectRequested));
        Rows.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnScrollChanged));
        Filters.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnFilterClick));
        DataContextChanged += OnDataContextChanged;
        SizeChanged += (_, _) => UpdateRowsPerPage();
    }

    private ShellContext? Context => DataContext as ShellContext;

    /// <summary>區域取得焦點時的預設元素：前導項目，沒有時是第一列。</summary>
    public bool FocusDefault()
    {
        MailRow? row = FindRow(Context?.Workspace.ListFocusItem);
        if (row is null)
        {
            ScrollLeadIntoView();
            UpdateLayout();
            row = FindRow(Context?.Workspace.ListFocusItem);
        }

        return row?.Focus() ?? Rows.Focus();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is ShellContext old)
        {
            old.Workspace.SelectionChanged -= OnSelectionChanged;
            old.Workspace.ViewChanged -= OnViewChanged;
            old.List.Rows.CollectionChanged -= OnRowsChanged;
            old.List.PropertyChanged -= OnListChanged;
            old.Search.Status.PropertyChanged -= OnSearchStatusChanged;
            old.CommandAvailabilityChanged -= OnAvailabilityChanged;
            if (old.MailOperations.QuickActions is { } oldActions)
            {
                oldActions.Changed -= OnAvailabilityChanged;
            }
        }

        if (e.NewValue is not ShellContext context)
        {
            return;
        }

        var source = new CollectionViewSource { Source = context.List.Rows };
        source.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ThreadRowViewModel.DateGroup)));
        Rows.ItemsSource = source.View;

        context.Workspace.SelectionChanged += OnSelectionChanged;
        context.Workspace.ViewChanged += OnViewChanged;
        context.List.Rows.CollectionChanged += OnRowsChanged;
        context.List.PropertyChanged += OnListChanged;
        context.Search.Status.PropertyChanged += OnSearchStatusChanged;
        context.CommandAvailabilityChanged += OnAvailabilityChanged;
        if (context.MailOperations.QuickActions is { } actions)
        {
            actions.Changed += OnAvailabilityChanged;
        }

        UpdateFilters();
        UpdateEmptyAction();
    }

    private void OnListChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ThreadListViewModel.EmptyKind) or null or "")
        {
            UpdateEmptyAction();
        }

        // 清單自己開始的載入（例如已載入的列全被移除之後的下一批）失敗時，與捲動觸發的載入一樣要讓使用者知道
        if (e.PropertyName is nameof(ThreadListViewModel.CurrentLoad))
        {
            Context?.WatchCurrentLoads();
        }

        // 已全部載入之後才到達、排在最後一列之後的討論串（例如日期較舊的新郵件）讓清單又有更多可以載入；
        // 清單填不滿畫面時沒有捲動可以觸發載入，所以在這裡檢查。等這一輪的版面做完，捲動範圍才反映新插入的列
        if (e.PropertyName is nameof(ThreadListViewModel.HasMore) && Context?.List.HasMore == true)
        {
            Dispatcher.BeginInvoke(LoadMoreIfNearEnd, DispatcherPriority.Loaded);
        }
    }

    /// <summary>
    /// 還沒有任何帳號時，空狀態的主要按鈕是「新增帳號」；搜尋沒有結果或沒有完成時是搜尋的動作
    /// （也搜尋垃圾桶與垃圾郵件、清除條件、繼續搜尋）。
    /// </summary>
    private void UpdateEmptyAction()
    {
        if (Context is not { } context)
        {
            return;
        }

        if (context.List.EmptyKind == ThreadListEmptyKind.NoAccounts)
        {
            Empty.PrimaryAction = CommandItems.For(context, CommandIds.AddAccount);
            Empty.SecondaryAction = null;
            return;
        }

        IReadOnlyList<SearchStatusAction> actions = context.Search.Status.EmptyActions;
        Empty.PrimaryAction = actions.Count > 0 ? ToCommandItem(actions[0]) : null;
        Empty.SecondaryAction = actions.Count > 1 ? ToCommandItem(actions[1]) : null;

        static CommandItem ToCommandItem(SearchStatusAction action) => new()
        {
            Id = action.Id,
            Label = action.Label,
            Command = new CommunityToolkit.Mvvm.Input.RelayCommand(action.Execute),
        };
    }

    private void OnSearchStatusChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SearchStatusViewModel.EmptyActions) or null or "")
        {
            UpdateEmptyAction();
        }
    }

    /// <summary>說明列上的動作（取消、繼續搜尋、再找 200 封、也搜尋垃圾桶與垃圾郵件）。</summary>
    private void OnSearchActionClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: SearchStatusLine { Action: { } action } })
        {
            e.Handled = true;
            action.Execute();
        }
    }

    private void OnViewChanged(object? sender, EventArgs e)
    {
        _anchor = null;
        UpdateFilters();
    }

    private void UpdateFilters()
    {
        if (Context is not { } context)
        {
            return;
        }

        ThreadFilter filter = context.Workspace.CurrentView.Filter;
        FilterAll.IsChecked = filter == ThreadFilter.All;
        FilterUnread.IsChecked = filter == ThreadFilter.Unread;
        FilterStarred.IsChecked = filter == ThreadFilter.Starred;
        FilterAttachments.IsChecked = filter == ThreadFilter.HasAttachments;
    }

    private void OnFilterClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is FilterChip chip && Context is { } context)
        {
            context.Execute(AutomationProperties.GetAutomationId(chip));

            // 篩選條件是互斥的；勾選狀態一律依目前的檢視重新決定，不留下按下的狀態
            UpdateFilters();
        }
    }

    private void OnSelectionChanged(object? sender, EventArgs e) => ScrollLeadIntoView();

    /// <summary>前導項目移動時捲到看得見的位置；背景變動不會移動前導項目，也就不會捲動。</summary>
    private void ScrollLeadIntoView()
    {
        if (Context?.Workspace.Lead is not { } lead)
        {
            return;
        }

        ThreadRowViewModel? row = Context.List.Rows.FirstOrDefault(item => item.Id == lead);
        if (row is not null)
        {
            Rows.ScrollIntoView(row);
        }
    }

    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        _scroller ??= e.OriginalSource as ScrollViewer;
        UpdateRowsPerPage();
        if (_restoring)
        {
            return;
        }

        RecordAnchor();
        LoadMoreIfNearEnd();
    }

    private void UpdateRowsPerPage()
    {
        if (Context is not { } context || _scroller is not { ViewportHeight: > 0 } scroller)
        {
            return;
        }

        double rowHeight = LayoutTokens.Get("Md.Density.MailRowHeight");
        context.Shell.RowsPerPage = Math.Max(1, (int)(scroller.ViewportHeight / rowHeight));
    }

    private void LoadMoreIfNearEnd()
    {
        if (Context is not { } context || _scroller is not { } scroller || !context.List.HasMore)
        {
            return;
        }

        if (scroller.VerticalOffset >= scroller.ScrollableHeight - (scroller.ViewportHeight * LoadMoreMargin))
        {
            context.LoadMore();
        }
    }

    /// <summary>記住畫面上第一個可見的列與它離頂端的距離，背景變動之後用來把它放回原位。</summary>
    private void RecordAnchor()
    {
        MailRow? row = FirstVisibleRow();
        _anchor = row?.DataContext as ThreadRowViewModel;
        _anchorOffset = row is null ? 0 : OffsetInList(row);
        Context?.Workspace.SetScrollAnchor(_anchor?.Id);
    }

    private void OnRowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_anchor is null || _restoring)
        {
            return;
        }

        // 版面還沒更新，等這一輪的量測與排列做完再把捲動位置補回去
        _restoring = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, RestoreAnchor);
    }

    private void RestoreAnchor()
    {
        try
        {
            if (_anchor is null || _scroller is null || FindRow(_anchor.Id) is not { } row)
            {
                return;
            }

            double moved = OffsetInList(row) - _anchorOffset;
            if (Math.Abs(moved) >= 0.5)
            {
                _scroller.ScrollToVerticalOffset(_scroller.VerticalOffset + moved);
            }
        }
        finally
        {
            _restoring = false;
        }
    }

    private double OffsetInList(MailRow row) => row.TranslatePoint(default, Rows).Y;

    private MailRow? FirstVisibleRow()
    {
        double step = LayoutTokens.Get("Md.Density.MailRowHeight") / 2;
        for (double y = 1; y < Rows.ActualHeight && y < step * 8; y += step)
        {
            if (RowAt(y) is { } row)
            {
                return row;
            }
        }

        return null;
    }

    private MailRow? RowAt(double y)
    {
        if (Rows.ActualWidth <= 0)
        {
            return null;
        }

        HitTestResult? hit = VisualTreeHelper.HitTest(Rows, new Point(Rows.ActualWidth / 2, y));
        return hit?.VisualHit is DependencyObject visual ? Ancestor<MailRow>(visual) : null;
    }

    private MailRow? FindRow(ThreadId? thread) =>
        thread is { } id ? Realized(Rows).FirstOrDefault(row => (row.DataContext as ThreadRowViewModel)?.Id == id) : null;

    private static IEnumerable<MailRow> Realized(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is MailRow row)
            {
                yield return row;
                continue;
            }

            foreach (MailRow found in Realized(child))
            {
                yield return found;
            }
        }
    }

    private static T? Ancestor<T>(DependencyObject? node)
        where T : DependencyObject
    {
        while (node is not null and not T)
        {
            node = VisualTreeHelper.GetParent(node);
        }

        return node as T;
    }

    private void OnSelectionToggleRequested(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is MailRow { DataContext: ThreadRowViewModel row } && Context is { } context)
        {
            context.Workspace.Toggle(row.Id);
            e.Handled = true;
        }
    }

    /// <summary>輔助技術要求只選取一列：取代原本的選取，不開啟。</summary>
    private void OnSelectRequested(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is MailRow { DataContext: ThreadRowViewModel row } && Context is { } context)
        {
            context.Workspace.SelectOnly(row.Id);
            e.Handled = true;
        }
    }

    /// <summary>輔助技術叫用一列：如同點擊它（只選取這一列），再執行「開啟」命令。</summary>
    private void OnOpenRequested(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is MailRow { DataContext: ThreadRowViewModel row } && Context is { } context)
        {
            context.Workspace.Click(row.Id);
            context.Execute(CommandIds.ListOpen);
            e.Handled = true;
        }
    }

    private void OnRowMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not MailRow { DataContext: ThreadRowViewModel row } control || Context is not { } context)
        {
            return;
        }

        // 列中的按鈕（快速動作、勾選方塊）自己處理點擊，按下它們不改變選取
        if (IsInsideButton(e.OriginalSource as DependencyObject, control))
        {
            return;
        }

        control.Focus();
        ModifierKeys modifiers = Keyboard.Modifiers;
        if (modifiers.HasFlag(ModifierKeys.Shift))
        {
            context.Workspace.SelectRange(row.Id, modifiers.HasFlag(ModifierKeys.Control));
        }
        else if (modifiers.HasFlag(ModifierKeys.Control))
        {
            context.Workspace.Toggle(row.Id);
        }
        else
        {
            // 一般的點擊在放開時才選取：按下之後拖曳時選取不變（拖曳選取中的項目帶走整個選取，否則只帶走它）
            _pressed = control;
            _pressedAt = e.GetPosition(this);
        }

        e.Handled = true;
    }

    private static bool IsInsideButton(DependencyObject? node, MailRow row)
    {
        for (; node is not null && !ReferenceEquals(node, row); node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
        {
            if (node is ButtonBase)
            {
                return true;
            }
        }

        return false;
    }

    private void OnRowMouseUp(object sender, MouseButtonEventArgs e)
    {
        MailRow? pressed = _pressed;
        _pressed = null;
        if (pressed is not null && ReferenceEquals(sender, pressed) && pressed.DataContext is ThreadRowViewModel row && Context is { } context)
        {
            context.Workspace.Click(row.Id);
            e.Handled = true;
        }
    }

    /// <summary>按住拖曳超過系統的門檻時開始拖曳；放到資料夾窗格的項目上由那裡決定動作。</summary>
    private void OnRowMouseMove(object sender, MouseEventArgs e)
    {
        if (_pressed is not { DataContext: ThreadRowViewModel row } control
            || !ReferenceEquals(sender, control)
            || e.LeftButton != MouseButtonState.Pressed
            || Context is not { } context)
        {
            return;
        }

        Vector moved = e.GetPosition(this) - _pressedAt;
        if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        _pressed = null;
        IReadOnlyList<ThreadId> threads = context.Workspace.GetDragItems(row.Id);
        DragDrop.DoDragDrop(control, ThreadDragData.Create(threads), DragDropEffects.Move);
    }

    // 回收的列換成另一個討論串時，快速動作要跟著換；列的狀態（已讀、星號）改變時按鈕的文字與動作也要跟著改變
    private void OnRowDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is ThreadRowViewModel old)
        {
            old.PropertyChanged -= OnRowStateChanged;
        }

        if (e.NewValue is ThreadRowViewModel row)
        {
            row.PropertyChanged += OnRowStateChanged;
        }

        if (sender is MailRow control)
        {
            UpdateQuickActions(control);
        }
    }

    private void OnRowStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        // 整列換內容時以空白的屬性名稱通知
        if (e.PropertyName is null or "" or nameof(ThreadRowViewModel.IsUnread) or nameof(ThreadRowViewModel.IsStarred) && FindRow((sender as ThreadRowViewModel)?.Id) is { } control)
        {
            UpdateQuickActions(control);
        }
    }

    private void OnRowMouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is MailRow control)
        {
            UpdateQuickActions(control);
        }
    }

    // 可用性（選取、檢視、帳號、復原堆疊）或使用者選擇的按鈕改變：已實現的列都重新取得
    private void OnAvailabilityChanged(object? sender, EventArgs e)
    {
        foreach (MailRow control in Realized(Rows))
        {
            UpdateQuickActions(control);
        }
    }

    /// <summary>以該列目前的狀態與可用性產生快速動作；沒有操作日誌時沒有快速動作。</summary>
    private void UpdateQuickActions(MailRow control)
    {
        control.QuickActions = control.DataContext is ThreadRowViewModel row && Context is { MailOperations.QuickActions: { } actions } context
            ? QuickActionItems.For(actions, row.Id, context.ShowUnavailableReason)
            : null;
    }

    /// <summary>
    /// 右鍵或右鍵選單鍵：在選取中的列上不改變選取、不在選取中時只選取這一列，以當下的可用性產生選單並直接開啟。
    /// 選單不能只在這裡指定給列：系統在這個事件之前就決定了要開啟哪個元素的選單，
    /// 列原本沒有選單時什麼都不會出現（右鍵選單鍵永遠如此，滑鼠則是每一列的第一次）。
    /// </summary>
    private void OnRowContextMenu(object sender, ContextMenuEventArgs e)
    {
        if (sender is not MailRow { DataContext: ThreadRowViewModel row } control || Context is not { } context)
        {
            return;
        }

        e.Handled = true;
        control.Focus();
        context.Workspace.ContextClick(row.Id);

        // 由鍵盤開啟時沒有游標位置（座標是 -1），選單放在列的下方
        bool fromKeyboard = e.CursorLeft < 0 || e.CursorTop < 0;
        var menu = new ContextMenu
        {
            PlacementTarget = control,
            Placement = fromKeyboard ? PlacementMode.Bottom : PlacementMode.MousePoint,
        };
        AutomationProperties.SetAutomationId(menu, "MailDesk.ListPane.RowMenu");
        foreach (Control item in CommandMenuItems.Create(
            context.MailOperations.ThreadListMenu(
                context.Snooze.AnyKnownSnoozed(context.Workspace.SelectedThreads),
                context.Reminders.AnyActive(context.Workspace.SelectedThreads),
                context.Reminders.AnyNeedsAttention(context.Workspace.SelectedThreads)).Expand(context.Commands, context.Shortcuts.Keymap),
            context.ShowUnavailableReason))
        {
            menu.Items.Add(item);
        }

        menu.IsOpen = true;
    }
}
