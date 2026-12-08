using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using MailDesk.DesignSystem.Tests.Mail;
using Wpf.Ui.Controls;
using TitleBar = MailDesk.DesignSystem.Controls.TitleBar;
using UiTitleBarButton = Wpf.Ui.Controls.TitleBarButton;

namespace MailDesk.DesignSystem.Tests.Accessibility;

/// <summary>
/// 標題列的視窗按鈕要有名稱：套件提供的按鈕只有識別碼，螢幕助讀程式只能念出「按鈕」。
/// </summary>
public sealed class TitleBarNameTests
{
    [Fact]
    public void Every_window_button_of_the_title_bar_has_a_name()
    {
        Dictionary<TitleBarButtonType, string> names = WpfThread.Invoke(_ => InEnglish(() =>
        {
            TitleBar bar = Build(showHelp: true);

            return Buttons(bar).ToDictionary(button => button.ButtonType, AutomationProperties.GetName);
        }));

        Assert.NotEmpty(names);
        Assert.All(names, entry => Assert.False(
            string.IsNullOrWhiteSpace(entry.Value),
            $"The {entry.Key} button of the title bar has no name."));
        Assert.Equal("Minimize", names[TitleBarButtonType.Minimize]);
        Assert.Equal("Maximize", names[TitleBarButtonType.Maximize]);
        Assert.Equal("Close", names[TitleBarButtonType.Close]);
        Assert.Equal("Help", names[TitleBarButtonType.Help]);
    }

    [Fact]
    public void The_maximize_button_is_named_restore_once_the_window_is_maximized()
    {
        (string before, string after) = WpfThread.Invoke(_ => InEnglish(() =>
        {
            TitleBar bar = Build(showHelp: false);
            UiTitleBarButton maximize = Buttons(bar).Single(button => button.ButtonType == TitleBarButtonType.Maximize);
            string restored = AutomationProperties.GetName(maximize);
            bar.SetValue(TitleBar.IsMaximizedProperty, true);

            return (restored, AutomationProperties.GetName(maximize));
        }));

        Assert.Equal("Maximize", before);
        Assert.Equal("Restore down", after);
    }

    /// <summary>標題列的樣板要套用才會有按鈕；排版一次就會套用，不需要顯示任何視窗。</summary>
    private static TitleBar Build(bool showHelp)
    {
        var bar = new TitleBar
        {
            Width = 600,
            ShowMaximize = true,
            ShowMinimize = true,
            ShowClose = true,
            ShowHelp = showHelp,
        };
        MailTestHost.Layout(bar, width: 600);
        return bar;
    }

    private static IEnumerable<UiTitleBarButton> Buttons(DependencyObject root)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is UiTitleBarButton button)
            {
                yield return button;
            }

            foreach (UiTitleBarButton descendant in Buttons(child))
            {
                yield return descendant;
            }
        }
    }

    /// <summary>名稱取自目前的介面文化；比對英文時在英文中執行。</summary>
    private static T InEnglish<T>(Func<T> action)
    {
        CultureInfo before = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
        try
        {
            return action();
        }
        finally
        {
            CultureInfo.CurrentUICulture = before;
        }
    }
}
