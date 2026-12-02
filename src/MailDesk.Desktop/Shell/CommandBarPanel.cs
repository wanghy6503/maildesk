using System.Windows;
using System.Windows.Controls;

namespace MailDesk.Desktop.Shell;

/// <summary>
/// 命令列的排列：由左到右放置命令按鈕，空間不足時從右側開始收起來，並顯示最後一個子元素作為「更多」。
/// 收起來的按鈕由 <see cref="OverflowChanged"/> 通知呼叫端放進「更多」的選單。
/// </summary>
/// <remarks>
/// 每個按鈕不受限制時的寬度會記住：按鈕收起來之後量不到自己的寬度，沒有記住的話就無法判斷視窗變寬後它是否放得下。
/// </remarks>
internal sealed class CommandBarPanel : Panel
{
    private readonly Dictionary<UIElement, double> _widths = [];
    private readonly List<UIElement> _hidden = [];

    /// <summary>收起來的按鈕改變。</summary>
    public event EventHandler? OverflowChanged;

    /// <summary>目前收起來的按鈕，依原本的順序。</summary>
    public IReadOnlyList<UIElement> Hidden => _hidden;

    /// <summary>重新建立按鈕之後清掉記住的寬度。</summary>
    public void Reset()
    {
        _widths.Clear();
        _hidden.Clear();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (InternalChildren.Count == 0)
        {
            return new Size(0, 0);
        }

        UIElement overflow = InternalChildren[^1];
        UIElement[] commands = [.. InternalChildren.Cast<UIElement>().Take(InternalChildren.Count - 1)];

        // 「更多」一律顯示：即使沒有命令被收起來，它仍然列出不在命令列上的命令，因此一律保留它的寬度
        double overflowWidth = FullWidth(overflow);
        double limit = double.IsInfinity(availableSize.Width) ? double.MaxValue : availableSize.Width;
        double budget = Math.Max(0, limit - overflowWidth);

        List<UIElement> hidden = [];
        double used = overflowWidth;
        foreach (UIElement command in commands)
        {
            double width = FullWidth(command);
            if (used + width <= budget + overflowWidth)
            {
                used += width;
                command.Visibility = Visibility.Visible;
            }
            else
            {
                hidden.Add(command);
                command.Visibility = Visibility.Collapsed;
            }
        }

        overflow.Visibility = Visibility.Visible;

        double height = 0;
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(new Size(double.PositiveInfinity, availableSize.Height));
            height = Math.Max(height, child.DesiredSize.Height);
        }

        if (!hidden.SequenceEqual(_hidden))
        {
            _hidden.Clear();
            _hidden.AddRange(hidden);
            OverflowChanged?.Invoke(this, EventArgs.Empty);
        }

        return new Size(double.IsInfinity(availableSize.Width) ? used : Math.Min(used, availableSize.Width), height);
    }

    /// <summary>命令由左往右排列，「更多」固定在最右側。</summary>
    protected override Size ArrangeOverride(Size finalSize)
    {
        double x = 0;
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            UIElement child = InternalChildren[i];
            if (child.Visibility != Visibility.Visible)
            {
                continue;
            }

            double width = child.DesiredSize.Width;
            bool isOverflow = i == InternalChildren.Count - 1;
            child.Arrange(new Rect(isOverflow ? Math.Max(x, finalSize.Width - width) : x, 0, width, finalSize.Height));
            x += width;
        }

        return finalSize;
    }

    /// <summary>按鈕不受限制時的寬度；收起來之後沿用上一次量到的值。</summary>
    private double FullWidth(UIElement child)
    {
        if (child.Visibility == Visibility.Visible)
        {
            child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            _widths[child] = child.DesiredSize.Width;
        }
        else if (!_widths.ContainsKey(child))
        {
            child.Visibility = Visibility.Visible;
            child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            _widths[child] = child.DesiredSize.Width;
        }

        return _widths[child];
    }
}
