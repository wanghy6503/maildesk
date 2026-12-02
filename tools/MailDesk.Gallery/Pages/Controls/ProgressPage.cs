using System.Windows;
using System.Windows.Controls;
using static MailDesk.Gallery.Pages.Controls.ControlParts;
using static MailDesk.Gallery.Pages.Controls.StateTable;
using static MailDesk.Gallery.Pages.Foundations.PageParts;
using MdButton = MailDesk.DesignSystem.Controls.Button;
using ProgressRing = Wpf.Ui.Controls.ProgressRing;

namespace MailDesk.Gallery.Pages.Controls;

/// <summary>進度環、進度條與清單載入用的骨架列。</summary>
[GalleryPage("controls-progress", "基礎控制項", "進度與骨架", Order = 255)]
public sealed class ProgressPage : UserControl
{
    public ProgressPage()
    {
        var root = new StackPanel();
        root.Children.Add(Header("進度與骨架", "不確定的進度用進度環或細進度條；清單載入時以骨架列佔位，骨架沒有閃動動畫。"));

        root.Children.Add(Section("進度條"));
        root.Children.Add(Labeled("確定：0%", new ProgressBar { Width = 320, Value = 0 }));
        root.Children.Add(Labeled("確定：40%", new ProgressBar { Width = 320, Value = 40 }));
        root.Children.Add(Labeled("確定：100%", new ProgressBar { Width = 320, Value = 100 }));
        root.Children.Add(Labeled("不確定", new ProgressBar { Width = 320, IsIndeterminate = true }));
        root.Children.Add(Labeled("停用", new ProgressBar { Width = 320, Value = 40, IsEnabled = false }));
        root.Children.Add(Note("不確定的進度條是一段在軌道上反覆移動的指示條，截圖只拍到其中一個位置。"));

        root.Children.Add(Section("進度環"));
        root.Children.Add(Row(Ring(16, false), Ring(24, false), Ring(32, false), Ring(48, true)));
        root.Children.Add(Row(Styled(new MdButton { Content = "傳送", IsBusy = true }, "Md.Button.Primary"), Styled(new MdButton { Content = "儲存草稿", IsBusy = true }, "Md.Button.Standard")));
        root.Children.Add(Note("第一列由左至右是 16、24、32 DIP 的不確定進度與 48 DIP 的確定進度（60%），線寬隨尺寸等比例。第二列是忙碌中的按鈕，使用最小的尺寸並保留原寬度。"));

        root.Children.Add(Section("清單載入用的骨架列"));
        var skeleton = new StackPanel { Width = 360, HorizontalAlignment = HorizontalAlignment.Left };
        for (int i = 0; i < 4; i++)
        {
            skeleton.Children.Add(Styled(new Control(), "Md.SkeletonRow"));
        }

        root.Children.Add(skeleton);
        root.Children.Add(Note("骨架列的最小高度是目前密度的單行郵件列高度；它不會出現在輔助技術中，由清單本身告知正在載入。"));

        Content = root;
    }

    private static ProgressRing Ring(double size, bool determinate) => new()
    {
        Width = size,
        Height = size,
        IsIndeterminate = !determinate,
        Progress = determinate ? 60 : 0,
    };

    private static StackPanel Labeled(string label, FrameworkElement element)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };
        panel.Children.Add(Text(label, "Caption", "Text.Secondary"));
        element.Margin = new Thickness(0, 8, 0, 0);
        element.HorizontalAlignment = HorizontalAlignment.Left;
        panel.Children.Add(element);
        return panel;
    }
}
