using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MailDesk.Core.Calendar;
using MailDesk.Presentation.Calendar;
using MailDesk.Presentation.Calendar.Editing;

namespace MailDesk.Desktop.Calendar;

/// <summary>
/// 檢視中的拖曳：拖曳事件的本體移動它、拖曳上下緣調整開始或結束，在空白的時間格框選或按兩下建立事件。拖曳期間只移動一個預覽的元素
/// （不重新查詢、不重建事件的元素），放下之後交給檢視模型（重複的事件詢問範圍，排入之後重新查詢）。Esc 取消拖曳。
/// </summary>
/// <remarks>
/// 指標的處理只是轉接：位置換成檢視中的座標之後交給 <see cref="DragPress"/>、<see cref="DragMove"/> 與 <see cref="DragRelease"/>，
/// 點擊判斷與預覽都以座標計算，所以行程內的測試可以直接以座標呼叫它們（模擬的滑鼠事件沒有座標）。
/// 只有主辦人的事件可以拖曳：角色在指標第一次經過事件或按下時讀取，讀到之前不開始拖曳，來賓與唯讀的事件游標不變。
/// 編輯器開著時不開始拖曳事件（由檢視模型說明原因）。
/// </remarks>
internal sealed partial class CalendarView
{
    /// <summary>事件上下緣可以拖曳調整的高度。</summary>
    private const double ResizeEdge = 5;

    /// <summary>事件比這個矮時只能移動（上下緣太近，調整會蓋過移動）。</summary>
    private const double ResizableHeight = 16;

    /// <summary>拖曳靠近時間格的上下邊時自動捲動的範圍與每次捲動的距離。</summary>
    private const double AutoScrollEdge = 24;
    private const double AutoScrollStep = 12;

    private DragState? _drag;
    private bool _releasing;
    private object? _beforeScopePrompt;

    /// <summary>拖曳或框選已經開始（指標已移動超過拖曳的距離）。</summary>
    internal bool IsDragging => _drag is { Started: true };

    /// <summary>
    /// 在檢視的 <paramref name="point"/>（<c>ViewArea</c> 的座標）按下：在可以移動的事件上記下拖曳的起點（事件的按鈕照常處理點擊）；
    /// 在空白的時間格按兩下時以那一格開啟新事件的編輯器。傳回是否已處理（按兩下建立事件）。
    /// </summary>
    internal bool DragPress(Point point, int clickCount = 1)
    {
        _drag = null;
        if (Calendar is not { } calendar || DropPointAt(point) is not { } grab)
        {
            return false;
        }

        DependencyObject? hit = HitAt(point);
        if (Ancestor<CalendarEventChip>(hit) is { DataContext: CalendarEventItemViewModel item } chip)
        {
            if (!calendar.CanMoveEvents)
            {
                return false;
            }

            _ = calendar.GetRoleAsync(item);
            _drag = new DragState(item, KindAt(chip, point), grab, point);
            return false;
        }

        // 「還有 N 個」、月的日期等按鈕照常處理
        if (Ancestor<ButtonBase>(hit) is not null || !calendar.CanEditEvents)
        {
            return false;
        }

        if (clickCount >= 2)
        {
            // 按兩下：那一個半小時起的一小時（全天列與月的格子是那一天的全天事件）
            CalendarDropPoint first = grab.Area == CalendarDropArea.TimeGrid ? grab with { Minute = Math.Floor(grab.Minute / 30) * 30 } : grab;
            CalendarDropPoint last = first.Area == CalendarDropArea.TimeGrid ? first with { Minute = Math.Min(first.Minute + 60, 24 * 60) } : first;
            _ = calendar.NewEventInRangeAsync(first, last);
            return true;
        }

        _drag = new DragState(null, CalendarDragKind.Move, grab, point);
        return false;
    }

    /// <summary>
    /// 指標移到 <paramref name="point"/>：超過拖曳的距離時開始拖曳（事件的角色是主辦人時；還沒讀到時等下一次移動），
    /// 之後以放下的位置更新預覽與時間提示。<paramref name="fine"/> 是按住 Alt（以 1 分鐘對齊）。
    /// </summary>
    internal void DragMove(Point point, bool fine = false)
    {
        if (_drag is not { } drag || Calendar is not { } calendar)
        {
            return;
        }

        if (!drag.Started)
        {
            if (Math.Abs(point.X - drag.Origin.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(point.Y - drag.Origin.Y) < SystemParameters.MinimumVerticalDragDistance)
            {
                return;
            }

            if (drag.Item is { } item)
            {
                CalendarEventRole? role = calendar.KnownRole(item);
                if (role is null)
                {
                    return;
                }

                if (role != CalendarEventRole.Organizer || !calendar.TryBeginDrag())
                {
                    _drag = null;
                    return;
                }
            }

            // 檢視取得指標：事件的按鈕失去指標，放開時不會再當成點擊。真正的拖曳一定在作用中的視窗（按下時已啟用它）；
            // 不在作用中的視窗（例如行程內的測試）不取得指標，以免擋住使用者在其他視窗的點按
            drag.Started = true;
            if (Window.GetWindow(this) is { IsActive: true })
            {
                ViewArea.CaptureMouse();
            }
        }

        drag.Fine = fine;
        AutoScroll(point);
        if (DropPointAt(point) is { } current)
        {
            CalendarMoveTimes? times = drag.Item is { } moving
                ? calendar.DragTimes(moving, drag.Kind, drag.Grab, current, fine)
                : calendar.SelectionTimes(drag.Grab, current);
            if (times is not null)
            {
                drag.Times = times;
                drag.Area = drag.Item is null ? drag.Grab.Area : current.Area;
            }
        }

        ShowPreview(drag);
    }

    /// <summary>
    /// 在 <paramref name="point"/> 放開：拖曳中時交給檢視模型（移動事件，或以框選的範圍開啟新事件的編輯器），預覽保留到它完成；
    /// 沒有開始拖曳時不做任何事（事件的按鈕照常處理點擊）。
    /// </summary>
    internal async Task DragRelease(Point point)
    {
        if (_drag is not { Started: true } drag || Calendar is not { } calendar)
        {
            _drag = null;
            return;
        }

        DragMove(point, drag.Fine);
        EndCapture();
        _drag = null;
        try
        {
            if (drag.Times is not { } times)
            {
                return;
            }

            if (drag.Item is { } item)
            {
                // 移動的結果在重新查詢之後出現；範圍的詢問期間與送出之前預覽留在放下的位置，取消或失敗時事件留在原位
                await calendar.MoveAsync(item, times);
            }
            else
            {
                HidePreview();
                await calendar.NewEventAsync(times.Start, times.End);
            }
        }
        finally
        {
            if (_drag is null)
            {
                HidePreview();
            }
        }
    }

    /// <summary>取消拖曳（Esc、失去指標）：預覽消失，事件留在原位。沒有在拖曳時傳回 <see langword="false"/>。</summary>
    internal bool CancelDrag()
    {
        if (_drag is not { Started: true })
        {
            _drag = null;
            return false;
        }

        _drag = null;
        EndCapture();
        HidePreview();
        return true;
    }

    /// <summary>
    /// 檢視中的位置換成日子與時刻：日與週檢視的時間格（時間格的上方是全天列），或月檢視的格子；議程與其他位置沒有。
    /// 超出時間格兩側或上下的位置歸到最近的一天與時間格的邊緣。
    /// </summary>
    internal CalendarDropPoint? DropPointAt(Point point)
    {
        if (Calendar is not { } calendar)
        {
            return null;
        }

        if (calendar.IsDayOrWeek && calendar.Days.Count > 0)
        {
            int days = calendar.Days.Count;
            Point scroll = ViewArea.TranslatePoint(point, TimeScroll);
            if (scroll.Y < 0)
            {
                Point row = ViewArea.TranslatePoint(point, AllDay);
                return new CalendarDropPoint(CalendarDropArea.AllDayRow, calendar.Days[DayIndex(row.X, AllDay.ActualWidth, days)].Date);
            }

            Point grid = ViewArea.TranslatePoint(point, TimedEvents);
            double top = TimeScroll.VerticalOffset;
            double y = Math.Clamp(grid.Y, top, top + TimeScroll.ViewportHeight);
            return new CalendarDropPoint(
                CalendarDropArea.TimeGrid,
                calendar.Days[DayIndex(grid.X, TimedEvents.ActualWidth, days)].Date,
                Math.Clamp(y / HourHeight * 60, 0, 24 * 60));
        }

        if (calendar.IsMonth && calendar.MonthWeeks > 0 && MonthCells.ActualWidth > 0 && MonthCells.ActualHeight > 0)
        {
            Point cell = ViewArea.TranslatePoint(point, MonthCells);
            int column = DayIndex(cell.X, MonthCells.ActualWidth, 7);
            int row = Math.Clamp((int)Math.Floor(cell.Y / (MonthCells.ActualHeight / calendar.MonthWeeks)), 0, calendar.MonthWeeks - 1);
            int index = (row * 7) + column;
            return index < calendar.MonthCells.Count ? new CalendarDropPoint(CalendarDropArea.MonthCell, calendar.MonthCells[index].Date) : null;
        }

        return null;
    }

    private static int DayIndex(double x, double width, int days) =>
        width <= 0 ? 0 : Math.Clamp((int)Math.Floor(x / (width / days)), 0, days - 1);

    private void OnViewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (DragPress(e.GetPosition(ViewArea), e.ClickCount))
        {
            e.Handled = true;
        }
    }

    private void OnViewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed && _drag is not null)
        {
            DragMove(e.GetPosition(ViewArea), (Keyboard.Modifiers & ModifierKeys.Alt) != 0);
            return;
        }

        // 指標經過事件時先讀取角色，按下拖曳時通常已經知道是否可以移動
        if (Calendar is { CanMoveEvents: true } calendar && Ancestor<CalendarEventChip>(e.OriginalSource as DependencyObject) is { DataContext: CalendarEventItemViewModel item })
        {
            _ = calendar.GetRoleAsync(item);
        }
    }

    private void OnViewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (IsDragging)
        {
            e.Handled = true;
            _ = DragRelease(e.GetPosition(ViewArea));
            return;
        }

        _drag = null;
    }

    private void OnViewLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (!_releasing && IsDragging)
        {
            CancelDrag();
        }
    }

    /// <summary>可以移動的事件：本體是移動的游標，上下緣是調整的游標；來賓與唯讀的事件（或角色還沒讀到）不改變游標。</summary>
    private void OnViewQueryCursor(object sender, QueryCursorEventArgs e)
    {
        if (_drag is { Started: true } drag)
        {
            e.Cursor = drag.Item is null ? Cursors.Cross : drag.Kind == CalendarDragKind.Move ? Cursors.SizeAll : Cursors.SizeNS;
            e.Handled = true;
            return;
        }

        if (Calendar is { CanMoveEvents: true } calendar
            && Ancestor<CalendarEventChip>(e.OriginalSource as DependencyObject) is { DataContext: CalendarEventItemViewModel item } chip
            && calendar.KnownRole(item) == CalendarEventRole.Organizer)
        {
            e.Cursor = KindAt(chip, e.GetPosition(ViewArea)) == CalendarDragKind.Move ? Cursors.SizeAll : Cursors.SizeNS;
            e.Handled = true;
        }
    }

    /// <summary>
    /// Esc 在命令系統之前處理：拖曳中時取消拖曳，範圍的詢問開著時取消詢問。命令系統在視窗上先收到按鍵，
    /// 它的 Esc 會關閉詳情或編輯器，所以要在輸入送到視窗之前攔下。
    /// </summary>
    private void OnPreProcessInput(object sender, PreProcessInputEventArgs e)
    {
        if (e.StagingItem.Input is not KeyEventArgs { Key: Key.Escape } key
            || key.RoutedEvent != Keyboard.PreviewKeyDownEvent
            || !IsVisible
            || Window.GetWindow(this) is not { IsActive: true })
        {
            return;
        }

        if (CancelDrag())
        {
            e.Cancel();
        }
        else if (Calendar?.ScopePrompt is { IsOpen: true } prompt)
        {
            prompt.Cancel();
            e.Cancel();
        }
    }

    private void OnScopePromptChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(CalendarScopePromptViewModel.IsOpen) or "") || sender is not CalendarScopePromptViewModel prompt)
        {
            return;
        }

        if (prompt.IsOpen)
        {
            // 詢問開啟時焦點移到選取的範圍；關閉時回到原本的位置
            _beforeScopePrompt ??= Keyboard.FocusedElement;
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, FocusScopeChoice);
        }
        else
        {
            if (ScopeOverlay.IsKeyboardFocusWithin && _beforeScopePrompt is IInputElement before)
            {
                before.Focus();
            }

            _beforeScopePrompt = null;
        }
    }

    /// <summary>在範圍的選項上按 Enter 等於確認。</summary>
    private void OnScopeKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.OriginalSource is RadioButton && Calendar?.ScopePrompt.ConfirmCommand is { } confirm && confirm.CanExecute(null))
        {
            confirm.Execute(null);
            e.Handled = true;
        }
    }

    private void FocusScopeChoice()
    {
        ScopeOptions.UpdateLayout();
        if (Descendants<RadioButton>(ScopeOptions).FirstOrDefault(radio => radio.IsChecked == true) is { } selected)
        {
            selected.Focus();
        }
        else
        {
            ScopeCancel.Focus();
        }
    }

    private void EndCapture()
    {
        _releasing = true;
        try
        {
            if (ViewArea.IsMouseCaptured)
            {
                ViewArea.ReleaseMouseCapture();
            }
        }
        finally
        {
            _releasing = false;
        }
    }

    /// <summary>拖曳靠近時間格的上下邊時捲動，讓畫面外的時刻也拖得到。</summary>
    private void AutoScroll(Point point)
    {
        if (Calendar is not { IsDayOrWeek: true })
        {
            return;
        }

        double y = ViewArea.TranslatePoint(point, TimeScroll).Y;
        if (y >= 0 && y < AutoScrollEdge)
        {
            TimeScroll.ScrollToVerticalOffset(TimeScroll.VerticalOffset - AutoScrollStep);
        }
        else if (y > TimeScroll.ViewportHeight - AutoScrollEdge && y <= TimeScroll.ViewportHeight + AutoScrollEdge)
        {
            TimeScroll.ScrollToVerticalOffset(TimeScroll.VerticalOffset + AutoScrollStep);
        }
    }

    /// <summary>
    /// 預覽放在新的時間：時間格中是那一天、從開始到結束（跨午夜時到那一天的底部）的一塊，全天列是那幾天，月檢視是開始的那一格；
    /// 不在畫面上的日子不畫方塊，只在指標附近顯示時間提示。
    /// </summary>
    private void ShowPreview(DragState drag)
    {
        if (drag.Times is not { } times || Calendar is not { } calendar)
        {
            return;
        }

        DragHint.Text = calendar.DescribeTimes(times);
        Rect area = PreviewArea(calendar, times, drag.Area);
        if (area.IsEmpty)
        {
            DragPreview.Visibility = Visibility.Collapsed;
            return;
        }

        Canvas.SetLeft(DragPreview, area.X);
        Canvas.SetTop(DragPreview, area.Y);
        // 高度至少是新的時間的範圍，文字換行之後比它高時預覽跟著長高，時間提示不被裁掉
        DragPreview.Width = Math.Max(area.Width, 24);
        DragPreview.MinHeight = Math.Max(area.Height, 20);
        DragPreview.Visibility = Visibility.Visible;
    }

    private void HidePreview() => DragPreview.Visibility = Visibility.Collapsed;

    private Rect PreviewArea(CalendarViewModel calendar, CalendarMoveTimes times, CalendarDropArea area)
    {
        if (calendar.LocalWallOf(times) is not { } wall)
        {
            return Rect.Empty;
        }

        DateOnly first = DateOnly.FromDateTime(wall.Start);
        if (calendar.IsMonth)
        {
            int index = calendar.MonthCells.ToList().FindIndex(cell => cell.Date == first);
            if (index < 0 || calendar.MonthWeeks == 0)
            {
                return Rect.Empty;
            }

            double width = MonthCells.ActualWidth / 7;
            double height = MonthCells.ActualHeight / calendar.MonthWeeks;
            return Transform(MonthCells, new Rect((index % 7) * width, (index / 7) * height, width, height));
        }

        if (!calendar.IsDayOrWeek || calendar.Days.Count == 0)
        {
            return Rect.Empty;
        }

        int days = calendar.Days.Count;
        if (times.IsAllDay || area == CalendarDropArea.AllDayRow)
        {
            DateOnly last = times.IsAllDay ? DateOnly.FromDateTime(wall.End).AddDays(-1) : first;
            int from = calendar.Days.ToList().FindIndex(day => day.Date >= first);
            int to = calendar.Days.ToList().FindLastIndex(day => day.Date <= (last < first ? first : last));
            if (from < 0 || to < from)
            {
                return Rect.Empty;
            }

            double width = AllDay.ActualWidth / days;
            return Transform(AllDay, new Rect(from * width, 0, (to - from + 1) * width, AllDay.ActualHeight));
        }

        int dayIndex = calendar.Days.ToList().FindIndex(day => day.Date == first);
        if (dayIndex < 0)
        {
            return Rect.Empty;
        }

        double dayWidth = TimedEvents.ActualWidth / days;
        double top = wall.Start.TimeOfDay.TotalMinutes / 60 * HourHeight;
        double bottom = DateOnly.FromDateTime(wall.End) == first ? wall.End.TimeOfDay.TotalMinutes / 60 * HourHeight : 24 * HourHeight;
        Rect inGrid = Transform(TimedEvents, new Rect(dayIndex * dayWidth, top, dayWidth, Math.Max(bottom - top, 1)));

        // 只畫在時間格看得到的範圍中（預覽在捲動區域之上的一層）
        Rect viewport = Transform(TimeScroll, new Rect(0, 0, TimeScroll.ViewportWidth, TimeScroll.ViewportHeight));
        inGrid.Intersect(viewport);
        return inGrid;
    }

    private Rect Transform(UIElement element, Rect rect) => element.TransformToVisual(DragLayer).TransformBounds(rect);

    /// <summary>
    /// 按下的位置在時間格中事件的上下緣時是調整，其他位置是移動；跨午夜的事件只有含開始（或結束）的那一段的上緣（或下緣）可以調整。
    /// </summary>
    private CalendarDragKind KindAt(CalendarEventChip chip, Point point)
    {
        if (!chip.IsDescendantOf(TimedEvents) || chip.ActualHeight < ResizableHeight
            || chip.DataContext is not CalendarEventItemViewModel item || DropPointAt(point) is not { } at)
        {
            return CalendarDragKind.Move;
        }

        double y = ViewArea.TranslatePoint(point, chip).Y;
        return CalendarMoves.EdgeKind(item, at.Date, topEdge: y <= ResizeEdge, bottomEdge: y >= chip.ActualHeight - ResizeEdge);
    }

    private DependencyObject? HitAt(Point point)
    {
        DependencyObject? hit = null;
        VisualTreeHelper.HitTest(
            ViewArea,
            candidate => candidate is UIElement { IsVisible: false } ? HitTestFilterBehavior.ContinueSkipSelfAndChildren : HitTestFilterBehavior.Continue,
            result =>
            {
                hit = result.VisualHit;
                return HitTestResultBehavior.Stop;
            },
            new PointHitTestParameters(point));
        return hit;
    }

    private static T? Ancestor<T>(DependencyObject? element)
        where T : DependencyObject
    {
        for (DependencyObject? current = element; current is not null; current = current is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current))
        {
            if (current is T match)
            {
                return match;
            }
        }

        return null;
    }

    /// <summary>一次拖曳或框選：拖曳的事件（框選時沒有）、部分、按下的位置與目前的時間。</summary>
    private sealed class DragState(CalendarEventItemViewModel? item, CalendarDragKind kind, CalendarDropPoint grab, Point origin)
    {
        public CalendarEventItemViewModel? Item { get; } = item;

        public CalendarDragKind Kind { get; } = kind;

        public CalendarDropPoint Grab { get; } = grab;

        public Point Origin { get; } = origin;

        public bool Started { get; set; }

        public bool Fine { get; set; }

        public CalendarDropArea Area { get; set; } = grab.Area;

        public CalendarMoveTimes? Times { get; set; }
    }
}
