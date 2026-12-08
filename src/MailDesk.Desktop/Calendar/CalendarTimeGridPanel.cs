using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MailDesk.Presentation.Calendar;

namespace MailDesk.Desktop.Calendar;

/// <summary>
/// 日與週檢視的格線：每個子元素的內容是一個 <see cref="CalendarTimedSegment"/>，依它的日子、開始與結束的分鐘與分欄的位置排列；
/// 高度是 24 小時乘上每小時的高度。只排列查詢結果中的段落，元素的數量與事件數相同，不為空白的時段建立元素。
/// </summary>
internal sealed class CalendarTimeGridPanel : Panel
{
    public static readonly DependencyProperty DayCountProperty = DependencyProperty.Register(
        nameof(DayCount), typeof(int), typeof(CalendarTimeGridPanel), new FrameworkPropertyMetadata(7, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty HourHeightProperty = DependencyProperty.Register(
        nameof(HourHeight), typeof(double), typeof(CalendarTimeGridPanel), new FrameworkPropertyMetadata(48.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>
    /// 事件太窄、放不下文字（同一時段重疊的事件很多）：事件只畫出顏色，標題與時間留在工具提示與自動化名稱中。
    /// 也避免在幾個像素寬的空間裡排版文字（截斷文字的排版在極窄的寬度下非常慢）。由面板在量測之前設定，子元素繼承。
    /// </summary>
    public static readonly DependencyProperty IsNarrowProperty = DependencyProperty.RegisterAttached(
        "IsNarrow", typeof(bool), typeof(CalendarTimeGridPanel), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    /// <summary>事件的寬度小於這個值時只畫出顏色。</summary>
    public const double NarrowWidth = 40;

    public static bool GetIsNarrow(DependencyObject element) => (bool)element.GetValue(IsNarrowProperty);

    public static void SetIsNarrow(DependencyObject element, bool value) => element.SetValue(IsNarrowProperty, value);

    /// <summary>畫面上的天數（日檢視是 1，週檢視是 7）。</summary>
    public int DayCount
    {
        get => (int)GetValue(DayCountProperty);
        set => SetValue(DayCountProperty, value);
    }

    /// <summary>每小時的高度。</summary>
    public double HourHeight
    {
        get => (double)GetValue(HourHeightProperty);
        set => SetValue(HourHeightProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width;
        double dayWidth = width / Math.Max(1, DayCount);
        foreach (UIElement child in InternalChildren)
        {
            Rect slot = SlotOf(child, dayWidth);
            bool narrow = slot.Width < NarrowWidth;
            if (GetIsNarrow(child) != narrow)
            {
                SetIsNarrow(child, narrow);
            }

            child.Measure(new Size(slot.Width, slot.Height));
        }

        return new Size(width, 24 * HourHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double dayWidth = finalSize.Width / Math.Max(1, DayCount);
        foreach (UIElement child in InternalChildren)
        {
            child.Arrange(SlotOf(child, dayWidth));
        }

        return new Size(finalSize.Width, 24 * HourHeight);
    }

    private Rect SlotOf(UIElement child, double dayWidth)
    {
        if (child is not FrameworkElement { DataContext: CalendarTimedSegment segment })
        {
            return new Rect(0, 0, 0, 0);
        }

        // 欄與欄之間留一點空隙，背對背的事件上下也留一條縫
        double columnWidth = dayWidth / Math.Max(1, segment.Slot.Columns);
        double left = (segment.DayIndex * dayWidth) + (segment.Slot.Column * columnWidth) + 1;
        double top = segment.StartMinute / 60 * HourHeight;
        double height = Math.Max(1, ((segment.EndMinute - segment.StartMinute) / 60 * HourHeight) - 1);
        return new Rect(left, top, Math.Max(1, columnWidth - 3), height);
    }
}

/// <summary>日與週檢視的背景：每小時一條橫線、每天一條直線，以一個元素畫出，不為每個時段建立元素。</summary>
internal sealed class CalendarHourLines : FrameworkElement
{
    public static readonly DependencyProperty DayCountProperty = DependencyProperty.Register(
        nameof(DayCount), typeof(int), typeof(CalendarHourLines), new FrameworkPropertyMetadata(7, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty HourHeightProperty = DependencyProperty.Register(
        nameof(HourHeight), typeof(double), typeof(CalendarHourLines), new FrameworkPropertyMetadata(48.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LineBrushProperty = DependencyProperty.Register(
        nameof(LineBrush), typeof(Brush), typeof(CalendarHourLines), new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    public int DayCount
    {
        get => (int)GetValue(DayCountProperty);
        set => SetValue(DayCountProperty, value);
    }

    public double HourHeight
    {
        get => (double)GetValue(HourHeightProperty);
        set => SetValue(HourHeightProperty, value);
    }

    public Brush LineBrush
    {
        get => (Brush)GetValue(LineBrushProperty);
        set => SetValue(LineBrushProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width, 24 * HourHeight);

    protected override void OnRender(DrawingContext drawingContext)
    {
        var pen = new Pen(LineBrush, 1);
        pen.Freeze();
        double width = ActualWidth;
        for (int hour = 0; hour <= 24; hour++)
        {
            double y = Math.Round(hour * HourHeight) + 0.5;
            drawingContext.DrawLine(pen, new Point(0, y), new Point(width, y));
        }

        int days = Math.Max(1, DayCount);
        for (int day = 0; day <= days; day++)
        {
            double x = Math.Round(day * width / days) + 0.5;
            drawingContext.DrawLine(pen, new Point(x, 0), new Point(x, 24 * HourHeight));
        }
    }
}
