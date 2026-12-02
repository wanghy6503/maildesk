using System.Windows;
using System.Windows.Controls;
using MailDesk.DesignSystem.Interaction;

namespace MailDesk.Gallery.Pages.Controls;

/// <summary>控制項頁面共用的小工具。</summary>
internal static class ControlParts
{
    /// <summary>套用設計系統中以鍵命名的樣式。</summary>
    public static T Styled<T>(T element, string styleKey)
        where T : FrameworkElement
    {
        element.SetResourceReference(FrameworkElement.StyleProperty, styleKey);
        return element;
    }

    /// <summary>
    /// 把平常在浮動視窗裡的內容直接畫在頁面上的浮動表面中，離屏截圖才看得到（截圖不包含彈出視窗）。
    /// </summary>
    public static Border Surface(UIElement content, double width = double.NaN)
    {
        Border surface = Styled(new Border { Child = content, Width = width, HorizontalAlignment = HorizontalAlignment.Left }, "Md.FloatingSurface");
        surface.Margin = new Thickness(0, 0, 0, 12);
        return surface;
    }

    /// <summary>以 <see cref="InteractionState.Preview"/> 強制呈現一種互動狀態。</summary>
    public static T Previewed<T>(T element, InteractionPreview preview)
        where T : FrameworkElement
    {
        InteractionState.SetPreview(element, preview);
        return element;
    }

    /// <summary>一列水平排列的元素，元素之間留 16 DIP。</summary>
    public static WrapPanel Row(params UIElement[] elements)
    {
        var row = new WrapPanel();
        foreach (UIElement element in elements)
        {
            if (element is FrameworkElement framework)
            {
                framework.Margin = new Thickness(0, 0, 16, 12);
            }

            row.Children.Add(element);
        }

        return row;
    }
}
