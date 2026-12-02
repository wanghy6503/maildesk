using System.Windows;
using System.Windows.Controls;

namespace MailDesk.DesignSystem.Tests.Controls;

/// <summary>
/// 把控制項放進一個沒有視窗的容器並量測、排列一次，讓預設樣式、樣板與動態資源都套用上去。
/// 必須在 <see cref="WpfThread"/> 的執行緒上呼叫。
/// </summary>
internal static class Layout
{
    public static T Host<T>(T element)
        where T : FrameworkElement
    {
        var root = new Border { Child = element };
        Arrange(root);
        return element;
    }

    public static void Arrange(FrameworkElement element)
    {
        element.ApplyTemplate();
        element.Measure(new Size(800, 600));
        element.Arrange(new Rect(element.DesiredSize));
        element.UpdateLayout();
    }
}
