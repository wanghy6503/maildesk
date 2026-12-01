using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MailDesk.DesignSystem.Overlays;

namespace MailDesk.DesignSystem.Tests.Feedback;

internal static class FeedbackTestSupport
{
    /// <summary>
    /// 在螢幕範圍之外顯示一個不取得作用中狀態、不出現在工作列的視窗：焦點與彈出層需要真的視窗，
    /// 但測試不能干擾正在使用這台電腦的人。
    /// </summary>
    public static Window ShowWindow(object content) => ShowWindow(content, 640, 480);

    public static Window ShowWindow(object content, double width, double height)
    {
        var window = new Window
        {
            Content = content,
            Width = width,
            Height = height,
            Left = -20000,
            Top = -20000,
            WindowStartupLocation = WindowStartupLocation.Manual,
            ShowActivated = false,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
        };
        window.Show();
        window.UpdateLayout();
        return window;
    }

    /// <summary>
    /// 把元件放進一個容器後完成版面配置。應用程式層級的預設樣式只套用在有上層元素的元件上，
    /// 實際使用時元件一定在視窗裡，測試以容器代替視窗。
    /// </summary>
    public static void Layout(FrameworkElement element, Size size)
    {
        FrameworkElement parent = element.Parent as FrameworkElement ?? new System.Windows.Controls.Border { Child = element };
        parent.Measure(size);
        parent.Arrange(new Rect(size));
        parent.UpdateLayout();
    }

    /// <summary>讓介面執行緒上已排入的工作（例如 await 之後的續接）先執行完。</summary>
    public static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);

    public static void PressKey(UIElement target, Key key)
    {
        PresentationSource source = PresentationSource.FromVisual(target) ?? throw new InvalidOperationException("The element is not on screen.");
        target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.KeyDownEvent });
    }

    public static T Find<T>(DependencyObject root, Func<T, bool>? predicate = null)
        where T : DependencyObject =>
        FindAll(root, predicate).FirstOrDefault() ?? throw new InvalidOperationException($"No {typeof(T).Name} was found.");

    public static IEnumerable<T> FindAll<T>(DependencyObject root, Func<T, bool>? predicate = null)
        where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T match && (predicate is null || predicate(match)))
            {
                yield return match;
            }

            foreach (T descendant in FindAll(child, predicate))
            {
                yield return descendant;
            }
        }
    }

    public static Color BrushColor(object? brush) => brush is SolidColorBrush solid ? solid.Color : throw new InvalidOperationException($"Not a solid brush: {brush}");

    public static Color Token(string name) => BrushColor(Application.Current.FindResource($"Md.Brush.{name}"));
}

/// <summary>測試用的網頁區：記錄被要求蓋住與換回的時刻，並可以讓「蓋住」等到測試放行才完成。</summary>
internal sealed class RecordingRegion(List<string> log, Func<string> describe) : ICoverableRegion
{
    public TaskCompletionSource Pending { get; } = new();

    public Task CoverAsync()
    {
        log.Add("cover requested: " + describe());
        return Pending.Task;
    }

    public void Uncover() => log.Add("uncovered: " + describe());
}
