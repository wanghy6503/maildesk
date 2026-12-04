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
using MailDesk.Desktop.Shell;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Mailbox;

namespace MailDesk.Desktop.Views;

/// <summary>
/// 清單窗格：檢視標題、篩選條件與依日期分組的郵件列。清單控制項不自行保存選取，
/// 滑鼠與鍵盤的輸入都轉成對工作脈絡的呼叫。
/// </summary>
internal sealed partial class ListPaneView : UserControl
{
    /// <summary>右鍵選單的內容。</summary>
    private static readonly string[] ContextMenuEntries =
    [
        CommandIds.ListOpen,
        CommandIds.ReadingOpenInNewWindow,
        CommandMenu.Separator,
        CommandIds.Reply,
        CommandIds.ReplyAll,
        CommandIds.Forward,
        CommandMenu.Separator,
        CommandIds.Archive,
        CommandIds.Delete,
        CommandIds.Move,
        CommandMenu.Separator,
        CommandIds.MarkRead,
        CommandIds.MarkUnread,
        CommandIds.ToggleStar,
    ];

    // 接近底部這麼多個畫面高度時開始載入更多
    private const double LoadMoreMargin = 0.5;

    private ScrollViewer? _scroller;
    private ThreadRowViewModel? _anchor;
    private double _anchorOffset;
    private bool _restoring;

    public ListPaneView()
    {
        InitializeComponent();
        AddHandler(MailRow.SelectionToggleRequestedEvent, new RoutedEventHandler(OnSelectionToggleRequested));
        AddHandler(MailRow.OpenRequestedEvent, new RoutedEventHandler(OnOpenRequested));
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
        UpdateFilters();
        UpdateEmptyAction();
    }

    private void OnListChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ThreadListViewModel.EmptyKind) or null or "")
        {
            UpdateEmptyAction();
        }
    }

    /// <summary>還沒有任何帳號時，空狀態的主要按鈕是「新增帳號」。</summary>
    private void UpdateEmptyAction() =>
        Empty.PrimaryAction = Context?.List.EmptyKind == ThreadListEmptyKind.NoAccounts ? CommandItems.For(Context, CommandIds.AddAccount) : null;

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
            context.Workspace.Click(row.Id);
        }

        e.Handled = true;
    }

    private void OnRowContextMenu(object sender, ContextMenuEventArgs e)
    {
        if (sender is not MailRow { DataContext: ThreadRowViewModel row } control || Context is not { } context)
        {
            return;
        }

        control.Focus();
        context.Workspace.ContextClick(row.Id);
        var menu = new ContextMenu { PlacementTarget = control };
        foreach (Control item in CommandMenuItems.Create(
            new CommandMenu(ContextMenuEntries).Expand(context.Commands, context.Shortcuts.Keymap),
            context.ShowUnavailableReason))
        {
            menu.Items.Add(item);
        }

        control.ContextMenu = menu;
    }
}
