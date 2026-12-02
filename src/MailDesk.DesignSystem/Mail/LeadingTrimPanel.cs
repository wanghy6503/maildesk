using System.Windows;
using System.Windows.Controls;

namespace MailDesk.DesignSystem.Mail;

/// <summary>
/// 由左至右排列子項目；空間不足時只壓縮第一個子項目（由它自己的 <c>TextTrimming</c> 加上省略號），
/// 其餘子項目保持需要的寬度並緊接在第一個之後。用於「寄件者摘要後接草稿標籤」這類標籤必須跟在文字後面、
/// 但文字過長時要截斷文字而不是擠掉標籤的排列。
/// </summary>
public sealed class LeadingTrimPanel : Panel
{
    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children.Count == 0)
        {
            return default;
        }

        double trailing = 0;
        double height = 0;
        for (int i = 1; i < Children.Count; i++)
        {
            UIElement child = Children[i];
            child.Measure(new Size(double.PositiveInfinity, availableSize.Height));
            trailing += child.DesiredSize.Width;
            height = Math.Max(height, child.DesiredSize.Height);
        }

        UIElement first = Children[0];
        first.Measure(new Size(Math.Max(0, availableSize.Width - trailing), availableSize.Height));
        return new Size(first.DesiredSize.Width + trailing, Math.Max(height, first.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Children.Count == 0)
        {
            return finalSize;
        }

        double trailing = 0;
        for (int i = 1; i < Children.Count; i++)
        {
            trailing += Children[i].DesiredSize.Width;
        }

        UIElement first = Children[0];
        double x = Math.Min(first.DesiredSize.Width, Math.Max(0, finalSize.Width - trailing));
        first.Arrange(new Rect(0, 0, x, finalSize.Height));
        for (int i = 1; i < Children.Count; i++)
        {
            UIElement child = Children[i];
            child.Arrange(new Rect(x, 0, child.DesiredSize.Width, finalSize.Height));
            x += child.DesiredSize.Width;
        }

        return finalSize;
    }
}
