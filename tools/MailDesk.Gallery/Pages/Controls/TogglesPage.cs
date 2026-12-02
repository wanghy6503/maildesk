using System.Windows.Controls;
using static MailDesk.Gallery.Pages.Controls.StateTable;
using static MailDesk.Gallery.Pages.Foundations.PageParts;
using ToggleSwitch = Wpf.Ui.Controls.ToggleSwitch;

namespace MailDesk.Gallery.Pages.Controls;

/// <summary>核取方塊（三態）、選項按鈕與切換開關。</summary>
[GalleryPage("controls-toggles", "基礎控制項", "核取方塊、選項按鈕與切換開關", Order = 220)]
public sealed class TogglesPage : UserControl
{
    public TogglesPage()
    {
        var root = new StackPanel();
        root.Children.Add(Header("核取方塊、選項按鈕與切換開關", "開啟的狀態使用 Accent.Fill，並以勾號、橫線、實心圓點或滑塊的位置表示，不只靠顏色。"));

        root.Children.Add(Build(
            [Normal, Hover, Pressed, KeyboardFocus, Disabled],
            [
                new VariantRow("核取方塊（未核取）", () => new CheckBox { Content = "顯示摘要" }),
                new VariantRow("核取方塊（已核取）", () => new CheckBox { Content = "顯示摘要", IsChecked = true }),
                new VariantRow("核取方塊（部分）", () => new CheckBox { Content = "全部帳號", IsThreeState = true, IsChecked = null }),
                new VariantRow("選項按鈕（未選）", () => new RadioButton { Content = "下方", GroupName = null }),
                new VariantRow("選項按鈕（已選）", () => new RadioButton { Content = "右側", IsChecked = true }),
                new VariantRow("切換開關（關）", () => new ToggleSwitch { Content = "通知" }),
                new VariantRow("切換開關（開）", () => new ToggleSwitch { Content = "通知", IsChecked = true }),
            ]));
        root.Children.Add(Note("標籤會換行並把控制項撐高；最小高度是目前密度的控制項高度。"));

        Content = root;
    }
}
