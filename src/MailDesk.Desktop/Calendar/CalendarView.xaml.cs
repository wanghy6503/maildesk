using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MailDesk.Presentation.Calendar;

namespace MailDesk.Desktop.Calendar;

/// <summary>
/// 行事曆的檢視；資料與動作都在 <see cref="CalendarViewModel"/>。這裡只處理畫面才知道的部分：方向鍵與 Enter 交給檢視模型、
/// 焦點跟著選取的事件移動、捲到要求的時刻、目前時間線的位置、月檢視每格放得下的列數、詳情的顯示，以及行事曆的右鍵選單。
/// </summary>
internal sealed partial class CalendarView : UserControl
{
    /// <summary>日與週檢視中每小時的高度。</summary>
    public const double HourHeight = 48;

    /// <summary>月檢視中一列的高度（日期、事件與「還有 N 個」都是一列，含間距）與格子的內距。</summary>
    private const double MonthLineHeight = 24;
    private const double MonthCellPadding = 6;

    private const double DetailsWidth = 340;

    /// <summary>右側編輯器的寬度（編輯器本身可以在 320 到 400 之間）。</summary>
    private const double EditorWidth = 380;

    /// <summary>議程的列改變超過這麼多時整份換掉（只建立看得到的列），否則只換掉不同的那一段。</summary>
    private const int AgendaPatchLimit = 200;

    private ObservableCollection<CalendarAgendaRow> _agendaRows = [];

    public CalendarView()
    {
        InitializeComponent();
        Agenda.ItemsSource = _agendaRows;
        DataContextChanged += OnDataContextChanged;
        TimeScroll.SizeChanged += (_, _) => UpdateNowLine();
        IsVisibleChanged += (_, _) => UpdateDetails();

        // 拖曳中與範圍的詢問中的 Esc 要在命令系統之前處理：只在檢視載入期間接上輸入的前置處理
        Loaded += (_, _) => InputManager.Current.PreProcessInput += OnPreProcessInput;
        Unloaded += (_, _) =>
        {
            InputManager.Current.PreProcessInput -= OnPreProcessInput;
            CancelDrag();
        };
    }

    private CalendarViewModel? Calendar => DataContext as CalendarViewModel;

    /// <summary>左側窗格的範圍（導覽區域）。</summary>
    public FrameworkElement SidebarArea => Sidebar;

    /// <summary>右側的範圍（閱讀區域）：詳情或事件的編輯器。</summary>
    public FrameworkElement DetailsArea => SidePane;

    /// <summary>詳情正顯示。</summary>
    public bool IsDetailsOpen => DetailsPane.Visibility == Visibility.Visible;

    /// <summary>區域取得焦點時的預設元素：選取的事件，沒有時是第一個事件，沒有事件時是「今天」。</summary>
    public bool FocusDefault()
    {
        if (Calendar is { } calendar && (calendar.SelectedItem ?? (calendar.Items.Count > 0 ? calendar.Items[0] : null)) is { } item && FocusItem(item))
        {
            return true;
        }

        return TodayButton.Focus();
    }

    /// <summary>左側窗格的預設元素：迷你月曆中今天或期間的第一天，沒有時是上個月的按鈕。</summary>
    public bool FocusSidebar()
    {
        if (Calendar is { } calendar
            && (calendar.MiniDays.FirstOrDefault(day => day.IsToday) ?? calendar.MiniDays.FirstOrDefault(day => day.IsInPeriod)) is { } day
            && MiniDays.ElementFor(day) is DependencyObject container
            && Descendant<Button>(container) is { } button)
        {
            return button.Focus();
        }

        return Sidebar.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }

    /// <summary>右側的預設元素：編輯器開著時是它的第一個欄位，否則是關閉詳情的按鈕。</summary>
    public bool FocusDetails()
    {
        if (EditorPane.Visibility == Visibility.Visible)
        {
            EditorView.FocusFirstField();
            return true;
        }

        return IsDetailsOpen && CloseDetails.Focus();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is CalendarViewModel old)
        {
            old.PropertyChanged -= OnViewModelChanged;
            old.ScrollRequested -= OnScrollRequested;
            old.ScopePrompt.PropertyChanged -= OnScopePromptChanged;
            old.SelectionFocusRequested -= OnSelectionFocusRequested;
        }

        if (e.NewValue is CalendarViewModel current)
        {
            current.PropertyChanged += OnViewModelChanged;
            current.ScrollRequested += OnScrollRequested;
            current.ScopePrompt.PropertyChanged += OnScopePromptChanged;
            current.SelectionFocusRequested += OnSelectionFocusRequested;
        }

        UpdateDetails();
        UpdateNowLine();
        UpdateAgenda();
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(CalendarViewModel.Details) or nameof(CalendarViewModel.IsDetailsOpen):
                UpdateDetails();
                break;
            case nameof(CalendarViewModel.Editor):
                // 開啟編輯器時焦點移到它的第一個欄位；編輯器關閉時焦點在它之中的話回到選取的事件
                bool hadFocus = EditorPane.IsKeyboardFocusWithin;
                UpdateDetails();
                if (Calendar?.Editor is not null)
                {
                    EditorView.FocusFirstField();
                }
                else if (hadFocus)
                {
                    _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => FocusDefault());
                }

                break;
            case nameof(CalendarViewModel.NowMinute) or nameof(CalendarViewModel.TodayIndex) or nameof(CalendarViewModel.Days):
                UpdateNowLine();
                break;
            case nameof(CalendarViewModel.SelectedItem):
                // 選取由鍵盤改變時焦點跟著移動；滑鼠點按時焦點本來就在那個事件上
                if (ViewArea.IsKeyboardFocusWithin && Calendar?.SelectedItem is { } item)
                {
                    _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => FocusItem(item));
                }

                break;
            case nameof(CalendarViewModel.AgendaRows):
                UpdateAgenda();
                break;
            case null or "":
                UpdateDetails();
                UpdateNowLine();
                UpdateAgenda();
                break;
        }
    }

    /// <summary>方向鍵在事件之間移動（上下依時間、左右依日子），Enter 開啟詳情。命令系統沒有處理這些按鍵，所以由檢視處理。</summary>
    private void OnViewKeyDown(object sender, KeyEventArgs e)
    {
        // 拖曳中的 Esc 通常已在輸入的前置處理取消；沒有經過輸入管理員的按鍵在這裡取消
        if (e.Key == Key.Escape && CancelDrag())
        {
            e.Handled = true;
            return;
        }

        if (Calendar is not { } calendar || Keyboard.Modifiers != ModifierKeys.None)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Down:
                calendar.SelectNext();
                break;
            case Key.Up:
                calendar.SelectPrevious();
                break;
            case Key.Right:
                calendar.SelectNextDay();
                break;
            case Key.Left:
                calendar.SelectPreviousDay();
                break;
            case Key.Enter:
                if (!calendar.OpenDetails())
                {
                    return;
                }

                break;
            default:
                return;
        }

        e.Handled = true;
        if (calendar.SelectedItem is { } item)
        {
            FocusItem(item);
        }
    }

    /// <summary>把焦點移到事件的按鈕（議程中先捲到它）。</summary>
    private bool FocusItem(CalendarEventItemViewModel item)
    {
        if (Agenda.IsVisible && Calendar?.AgendaRows.FirstOrDefault(row => row.Item == item) is { } row)
        {
            Agenda.ScrollIntoView(row);
            Agenda.UpdateLayout();
        }

        Button? button = Descendants<Button>(ViewArea).FirstOrDefault(candidate => candidate.IsVisible && ReferenceEquals(candidate.DataContext, item));
        if (button is null)
        {
            return false;
        }

        button.BringIntoView();
        return button.Focus();
    }

    /// <summary>
    /// 議程的清單：換上新的畫面時不整份換掉（那會拆除並重建所有看得到的列），只換掉與原本不同的那一段；內容相同時什麼都不動。
    /// 不是議程時保留原本的列（隱藏的清單不更新），切換回議程時再比對。
    /// </summary>
    private void UpdateAgenda()
    {
        if (Calendar is not { IsAgenda: true } calendar)
        {
            return;
        }

        IReadOnlyList<CalendarAgendaRow> rows = calendar.AgendaRows;
        int prefix = 0;
        while (prefix < rows.Count && prefix < _agendaRows.Count && Equals(rows[prefix], _agendaRows[prefix]))
        {
            prefix++;
        }

        int suffix = 0;
        while (suffix < rows.Count - prefix && suffix < _agendaRows.Count - prefix && Equals(rows[^(suffix + 1)], _agendaRows[_agendaRows.Count - suffix - 1]))
        {
            suffix++;
        }

        int removed = _agendaRows.Count - prefix - suffix;
        int added = rows.Count - prefix - suffix;
        if (removed + added > AgendaPatchLimit)
        {
            _agendaRows = new ObservableCollection<CalendarAgendaRow>(rows);
            Agenda.ItemsSource = _agendaRows;
            return;
        }

        for (int index = 0; index < removed; index++)
        {
            _agendaRows.RemoveAt(prefix);
        }

        for (int index = 0; index < added; index++)
        {
            _agendaRows.Insert(prefix + index, rows[prefix + index]);
        }
    }

    /// <summary>以鍵盤移動之後焦點回到選取的事件（它可能已換到另一天的元素）；焦點已離開行事曆時不搶回。</summary>
    private void OnSelectionFocusRequested(object? sender, EventArgs e)
    {
        if (Keyboard.FocusedElement is DependencyObject focused and not Window && !IsAncestorOf(focused))
        {
            return;
        }

        _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (Calendar?.SelectedItem is { } item)
            {
                FocusItem(item);
            }
        });
    }

    private void OnScrollRequested(object? sender, double minute) =>
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => TimeScroll.ScrollToVerticalOffset(minute / 60 * HourHeight));

    private void UpdateNowLine()
    {
        if (Calendar is not { TodayIndex: >= 0 } calendar || calendar.Days.Count == 0)
        {
            NowLine.Visibility = Visibility.Collapsed;
            return;
        }

        double dayWidth = NowLayer.ActualWidth / calendar.Days.Count;
        Canvas.SetLeft(NowLine, calendar.TodayIndex * dayWidth);
        Canvas.SetTop(NowLine, (calendar.NowMinute / 60 * HourHeight) - 1);
        NowLine.Width = Math.Max(0, dayWidth);
        NowLine.Visibility = Visibility.Visible;
    }

    private void UpdateDetails()
    {
        bool editing = Calendar?.IsEditorOpen == true;
        bool open = !editing && Calendar?.IsDetailsOpen == true;
        DetailsPane.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        EditorPane.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        DetailsColumn.Width = editing ? new GridLength(EditorWidth) : open ? new GridLength(DetailsWidth) : new GridLength(0);
    }

    /// <summary>月檢視的格子高度改變時，重新算出每格放得下的列數（含「還有 N 個」）。</summary>
    private void OnMonthSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (Calendar is not { } calendar || calendar.MonthWeeks == 0 || e.NewSize.Height <= 0)
        {
            return;
        }

        double cellHeight = e.NewSize.Height / calendar.MonthWeeks;
        // 扣掉日期的一列之後，剩下的列數就是放得下的事件（放不下時最後一列是「還有 N 個」）
        calendar.MonthCellCapacity = Math.Max(1, (int)Math.Floor((cellHeight - MonthCellPadding) / MonthLineHeight) - 1);
    }

    /// <summary>行事曆的右鍵選單：改顏色（預先選好的顏色）與恢復伺服器的顏色。</summary>
    private void OnCalendarContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: CalendarRowViewModel row, ContextMenu: { } menu } || Calendar is not { } calendar)
        {
            return;
        }

        menu.Items.Clear();
        var colors = new MenuItem { Header = calendar.ChangeColorLabel };
        foreach (CalendarColorChoice choice in calendar.ColorChoices)
        {
            var swatch = new System.Windows.Shapes.Rectangle
            {
                Width = 12,
                Height = 12,
                Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(choice.Hex)),
            };
            var item = new MenuItem { Header = choice.Name, Icon = swatch };
            System.Windows.Automation.AutomationProperties.SetName(item, choice.Name);
            item.Click += (_, _) => _ = calendar.SetColorAsync(row, choice.Hex);
            colors.Items.Add(item);
        }

        var restore = new MenuItem { Header = calendar.RestoreColorLabel };
        restore.Click += (_, _) => _ = calendar.RestoreColorAsync(row);
        menu.Items.Add(colors);
        menu.Items.Add(restore);
    }

    private static T? Descendant<T>(DependencyObject root)
        where T : DependencyObject => Descendants<T>(root).FirstOrDefault();

    private static IEnumerable<T> Descendants<T>(DependencyObject root)
        where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T match)
            {
                yield return match;
            }

            foreach (T descendant in Descendants<T>(child))
            {
                yield return descendant;
            }
        }
    }
}
