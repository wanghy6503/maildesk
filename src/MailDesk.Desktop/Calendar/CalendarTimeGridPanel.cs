using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MailDesk.Presentation.Calendar;

namespace MailDesk.Desktop.Calendar;

/// <summary>
/// 日與週檢視的格線：每個項目是一個 <see cref="CalendarTimedSegment"/>，依它的日子、開始與結束的分鐘與分欄的位置排列；
/// 高度是 24 小時乘上每小時的高度。只排列查詢結果中的段落，不為空白的時段建立元素。
/// 同一個事件在同一天的段落（「還有 N 個」是同一天的同一群）沿用同一個元素，只移動位置與大小。
/// </summary>
internal sealed class CalendarTimeGridPanel : CalendarItemsPanel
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

    /// <summary>
    /// 事件比一行標題（含外框）還矮（例如 15 分鐘的事件）：改用精簡的一行，標題以較小的字整行顯示，不被外框裁掉一半。
    /// 由面板在量測之前設定，子元素繼承。
    /// </summary>
    public static readonly DependencyProperty IsCompactProperty = DependencyProperty.RegisterAttached(
        "IsCompact", typeof(bool), typeof(CalendarTimeGridPanel), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    /// <summary>事件的寬度小於這個值時只畫出顏色。</summary>
    public const double NarrowWidth = 40;

    /// <summary>事件的高度小於這個值時改用精簡的一行（一行標題加上外框的高度）。</summary>
    public const double CompactHeight = 22;

    private static readonly object EventKind = new();
    private static readonly object MoreKind = new();

    public static bool GetIsNarrow(DependencyObject element) => (bool)element.GetValue(IsNarrowProperty);

    public static void SetIsNarrow(DependencyObject element, bool value) => element.SetValue(IsNarrowProperty, value);

    public static bool GetIsCompact(DependencyObject element) => (bool)element.GetValue(IsCompactProperty);

    public static void SetIsCompact(DependencyObject element, bool value) => element.SetValue(IsCompactProperty, value);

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

    /// <summary>
    /// 事件以它與那一天的日期為鍵（週與日檢視互換時同一天的同一個事件沿用同一個元素）；「還有 N 個」以那一天與那一群為鍵。
    /// </summary>
    protected override object KeyOf(object item) => item is CalendarTimedSegment segment
        ? segment.Item is { } occurrence ? (object)(occurrence, segment.Date) : (segment.Date, segment.Slot.Group)
        : item;

    /// <summary>事件與「還有 N 個」使用不同的範本。</summary>
    protected override object KindOf(object item) => item is CalendarTimedSegment { Item: null } ? MoreKind : EventKind;

    protected override Size MeasureItems(Size availableSize)
    {
        double width = double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width;
        double dayWidth = width / Math.Max(1, DayCount);
        foreach (ContentPresenter child in Shown)
        {
            Rect slot = SlotOf(child, dayWidth);
            bool narrow = slot.Width < NarrowWidth;
            if (GetIsNarrow(child) != narrow)
            {
                SetIsNarrow(child, narrow);
            }

            bool compact = slot.Height < CompactHeight;
            if (GetIsCompact(child) != compact)
            {
                SetIsCompact(child, compact);
            }

            child.Measure(new Size(slot.Width, slot.Height));
        }

        return new Size(width, 24 * HourHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double dayWidth = finalSize.Width / Math.Max(1, DayCount);
        foreach (ContentPresenter child in Shown)
        {
            child.Arrange(SlotOf(child, dayWidth));
        }

        return new Size(finalSize.Width, 24 * HourHeight);
    }

    private Rect SlotOf(ContentPresenter child, double dayWidth)
    {
        if (child.Content is not CalendarTimedSegment segment)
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

/// <summary>格線上的段落的範本：事件是 <see cref="Event"/>，「還有 N 個」是 <see cref="More"/>。</summary>
internal sealed class CalendarSegmentTemplateSelector : DataTemplateSelector
{
    public DataTemplate? Event { get; set; }

    public DataTemplate? More { get; set; }

    public override DataTemplate? SelectTemplate(object item, DependencyObject container) =>
        item is CalendarTimedSegment { Item: null } ? More : Event;
}

/// <summary>
/// 事件中的文字行（標題、時間、標示）由上而下排列，只顯示完整放得下的行：放不下的那一行與之後的行整行不顯示，
/// 不會出現只露出一半的字；省略的內容仍在工具提示與自動化名稱中。第一行（標題）一定顯示，事件比一行還矮時由事件的外框裁切。
/// 高度沒有限制時（議程）所有的行都顯示。
/// </summary>
internal sealed class CalendarLinesPanel : Panel
{
    // 版面捨入的誤差
    private const double Tolerance = 0.5;

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = 0;
        double height = 0;
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
            width = Math.Max(width, child.DesiredSize.Width);
            height += child.DesiredSize.Height;
        }

        return new Size(width, Math.Min(height, availableSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double top = 0;
        bool fits = true;
        for (int index = 0; index < InternalChildren.Count; index++)
        {
            UIElement child = InternalChildren[index];
            double height = child.DesiredSize.Height;
            fits = fits && (index == 0 || top + height <= finalSize.Height + Tolerance);

            // 放不下的行排成沒有大小，整行都被裁掉
            child.Arrange(fits ? new Rect(0, top, finalSize.Width, height) : new Rect(0, top, 0, 0));
            top += height;
        }

        return finalSize;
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
