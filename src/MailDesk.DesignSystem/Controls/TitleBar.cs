using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using Wpf.Ui.Controls;
using UiTitleBarButton = Wpf.Ui.Controls.TitleBarButton;

namespace MailDesk.DesignSystem.Controls;

/// <summary>
/// 視窗標題列。
/// </summary>
/// <remarks>
/// 與基底相同，另外讓最小化、最大化、關閉與說明按鈕有名稱：基底的按鈕只有識別碼，
/// 螢幕助讀程式只能念出「按鈕」。最大化的按鈕在視窗已經最大化時改為還原，名稱跟著換。
/// </remarks>
public class TitleBar : Wpf.Ui.Controls.TitleBar
{
    public TitleBar()
    {
        // 套件的樣式以基底的型別為索引鍵，衍生的型別不會自動套用，因此明確指向同一個樣式
        SetResourceReference(StyleProperty, typeof(Wpf.Ui.Controls.TitleBar));
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        NameButtons();
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == IsMaximizedProperty)
        {
            NameButtons();
        }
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

    private void NameButtons()
    {
        foreach (UiTitleBarButton button in Buttons(this))
        {
            if (NameFor(button.ButtonType) is { } name)
            {
                AutomationProperties.SetName(button, name);
            }
        }
    }

    private string? NameFor(TitleBarButtonType type) => type switch
    {
        TitleBarButtonType.Minimize => ControlStrings.WindowMinimize,
        TitleBarButtonType.Maximize => IsMaximized ? ControlStrings.WindowRestore : ControlStrings.WindowMaximize,
        TitleBarButtonType.Restore => ControlStrings.WindowRestore,
        TitleBarButtonType.Close => ControlStrings.WindowClose,
        TitleBarButtonType.Help => ControlStrings.WindowHelp,
        _ => null,
    };
}
