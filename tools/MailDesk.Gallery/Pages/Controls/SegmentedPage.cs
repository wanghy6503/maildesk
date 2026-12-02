using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using MailDesk.DesignSystem.Controls;
using static MailDesk.Gallery.Pages.Controls.StateTable;
using static MailDesk.Gallery.Pages.Foundations.PageParts;

namespace MailDesk.Gallery.Pages.Controls;

/// <summary>分段控制。</summary>
[GalleryPage("controls-segmented", "基礎控制項", "分段控制", Order = 225)]
public sealed class SegmentedPage : UserControl
{
    public SegmentedPage()
    {
        var root = new StackPanel();
        root.Children.Add(Header("分段控制", "一組互斥的選項；選取的一段是 Surface.Content 加外框並改為粗體。左右方向鍵切換並同時選取，整組只有一個 Tab 停駐點；輔助技術看到的是一組選項按鈕。"));

        root.Children.Add(Build(
            [Normal, Hover, Pressed, KeyboardFocus, Disabled],
            [
                new VariantRow("三段", () => Segmented("閱讀窗格", "右側", "下方", "關閉")) { PreviewTarget = Segment(1) },
                new VariantRow("兩段（選取第二段）", () => Segmented("密度", "標準", "緊密")) { PreviewTarget = Segment(1) },
            ]));
        root.Children.Add(Note("強制顯示的狀態都在第二段：三段的例子中第二段未選取，兩段的例子中第二段已選取。鍵盤焦點的焦點框畫在那一段的外圍。"));

        Content = root;
    }

    private static SegmentedControl Segmented(string name, params string[] options)
    {
        var control = new SegmentedControl();
        AutomationProperties.SetName(control, name);
        foreach (string option in options)
        {
            control.Items.Add(new SegmentedItem { Content = option });
        }

        control.SelectedIndex = options.Length == 2 ? 1 : 0;
        return control;
    }

    private static Func<FrameworkElement, FrameworkElement> Segment(int index) =>
        control => (FrameworkElement)((SegmentedControl)control).Items[index];
}
