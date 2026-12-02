using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using MailDesk.DesignSystem.Theming;

namespace MailDesk.DesignSystem.Tests.Mail;

/// <summary>郵件元件測試共用的排版與查詢工具。都必須在 <see cref="WpfThread"/> 的執行緒上呼叫。</summary>
internal static class MailTestHost
{
    public static readonly AppearanceSettings Light = AppearanceSettings.Default with { Theme = ThemePreference.Light };

    /// <summary>以指定的可用寬度離屏排版：套用樣式、樣板與觸發條件，不建立視窗。</summary>
    public static T Layout<T>(T element, double width = 400)
        where T : FrameworkElement
    {
        var host = new Border { Width = width, Child = element };
        host.Measure(new Size(width, double.PositiveInfinity));
        host.Arrange(new Rect(host.DesiredSize));
        host.UpdateLayout();
        return element;
    }

    /// <summary>重新排版元素所在的最上層容器，讓屬性改變後的觸發條件與版面生效。</summary>
    public static void Relayout(FrameworkElement element)
    {
        var root = (UIElement)Root(element);
        root.InvalidateMeasure();
        root.UpdateLayout();
    }

    /// <summary>
    /// 放進一個不顯示的視窗來源，讓需要輸入來源的按鍵事件可以送到元素上。呼叫端負責處置回傳的來源。
    /// </summary>
    public static HwndSource Host(FrameworkElement element, double width = 400)
    {
        var source = new HwndSource(new HwndSourceParameters("MailDesk test host") { Width = (int)width, Height = 200, WindowStyle = 0 })
        {
            RootVisual = new Border { Width = width, Child = element },
        };
        ((UIElement)source.RootVisual).UpdateLayout();
        return source;
    }

    public static T Part<T>(Control control, string name)
        where T : class =>
        control.Template.FindName(name, control) as T
        ?? throw new InvalidOperationException($"The template of {control.GetType().Name} has no element named '{name}' of type {typeof(T).Name}.");

    public static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (DependencyObject descendant in Descendants(child))
            {
                yield return descendant;
            }
        }
    }

    private static DependencyObject Root(DependencyObject element)
    {
        DependencyObject current = element;
        while (VisualTreeHelper.GetParent(current) is { } parent)
        {
            current = parent;
        }

        return current;
    }
}
