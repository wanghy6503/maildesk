using System.Windows;
using System.Windows.Controls;

namespace MailDesk.DesignSystem.Mail;

/// <summary>
/// 收件者輸入的版面：子元素由左到右排列，放不下時換行；最後一個子元素（文字輸入）延伸到該行剩下的寬度，
/// 剩下的寬度小於它的最小寬度時移到下一行。同一行的元素垂直置中。
/// <see cref="HangingIndent"/> 為是時，第一個子元素（欄位名稱）只佔第一行，之後的每一行都從它的右邊開始。
/// </summary>
public sealed class RecipientWrapPanel : Panel
{
    public static readonly DependencyProperty HangingIndentProperty = DependencyProperty.Register(
        nameof(HangingIndent), typeof(bool), typeof(RecipientWrapPanel), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>第一個子元素是欄位名稱：換行後的每一行都從它的右邊開始，名稱與第一行垂直置中。</summary>
    public bool HangingIndent { get => (bool)GetValue(HangingIndentProperty); set => SetValue(HangingIndentProperty, value); }

    protected override Size MeasureOverride(Size availableSize)
    {
        List<Placement> placements = Place(availableSize.Width, measure: true);
        double width = placements.Count == 0 ? 0 : placements.Max(placement => placement.Bounds.Right);
        double height = placements.Count == 0 ? 0 : placements.Max(placement => placement.Bounds.Top + placement.RowHeight);
        return new Size(double.IsInfinity(availableSize.Width) ? width : Math.Min(width, availableSize.Width), height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (Placement placement in Place(finalSize.Width, measure: false))
        {
            Rect bounds = placement.Bounds;
            double offset = (placement.RowHeight - bounds.Height) / 2;
            placement.Child.Arrange(new Rect(bounds.X, bounds.Y + offset, bounds.Width, bounds.Height));
        }

        return finalSize;
    }

    private List<Placement> Place(double width, bool measure)
    {
        List<(UIElement Child, Rect Bounds, int Row)> items = [];
        double indent = 0;
        double x = 0;
        double y = 0;
        double rowHeight = 0;
        int row = 0;
        int count = InternalChildren.Count;
        for (int index = 0; index < count; index++)
        {
            UIElement child = InternalChildren[index];
            if (measure)
            {
                child.Measure(new Size(Math.Max(0, width - indent), double.PositiveInfinity));
            }

            Size desired = child.DesiredSize;
            bool last = index == count - 1;
            double minimum = last ? Math.Max(desired.Width, (child as FrameworkElement)?.MinWidth ?? 0) : desired.Width;
            if (x > indent && x + minimum > width)
            {
                y += rowHeight;
                x = indent;
                rowHeight = 0;
                row++;
            }

            double childWidth = last && !double.IsInfinity(width) ? Math.Max(width - x, minimum) : desired.Width;
            if (measure && last && childWidth != desired.Width)
            {
                child.Measure(new Size(childWidth, double.PositiveInfinity));
            }

            items.Add((child, new Rect(x, y, childWidth, child.DesiredSize.Height), row));
            x += childWidth;
            rowHeight = Math.Max(rowHeight, child.DesiredSize.Height);
            if (index == 0 && HangingIndent)
            {
                indent = childWidth;
            }
        }

        Dictionary<int, double> rowHeights = items.GroupBy(item => item.Row).ToDictionary(group => group.Key, group => group.Max(item => item.Bounds.Height));
        return [.. items.Select(item => new Placement(item.Child, item.Bounds, rowHeights[item.Row]))];
    }

    private sealed record Placement(UIElement Child, Rect Bounds, double RowHeight);
}
