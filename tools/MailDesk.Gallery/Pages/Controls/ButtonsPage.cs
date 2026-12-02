using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using static MailDesk.Gallery.Pages.Controls.StateTable;
using static MailDesk.Gallery.Pages.Foundations.PageParts;
using DropDownButton = Wpf.Ui.Controls.DropDownButton;
using MdButton = MailDesk.DesignSystem.Controls.Button;
using SplitButton = Wpf.Ui.Controls.SplitButton;
using SymbolIcon = Wpf.Ui.Controls.SymbolIcon;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

namespace MailDesk.Gallery.Pages.Controls;

/// <summary>按鈕家族的每個變體在每個狀態下的樣子。</summary>
[GalleryPage("controls-buttons", "基礎控制項", "按鈕", Order = 205)]
public sealed class ButtonsPage : UserControl
{
    private static readonly StateColumn Busy = new("忙碌", element => ((MdButton)element).IsBusy = true);

    public ButtonsPage()
    {
        var root = new StackPanel();
        root.Children.Add(Header("按鈕", "主要、標準、隱約、只含圖示與破壞性按鈕，以及切換、分割與下拉按鈕。高度是目前密度的控制項高度；忙碌時保留原寬度並不再觸發。"));

        root.Children.Add(Section("動作按鈕"));
        string[] notBusy = [Busy.Header];
        root.Children.Add(Build(
            [Normal, Hover, Pressed, KeyboardFocus, Disabled, Unavailable, Busy],
            [
                new VariantRow("主要", () => Styled("傳送", "Md.Button.Primary")),
                new VariantRow("標準", () => Styled("儲存草稿", "Md.Button.Standard")),
                new VariantRow("隱約", () => Styled("稍後處理", "Md.Button.Subtle")),
                new VariantRow("只含圖示", IconButton),
                new VariantRow("破壞性", () => Styled("刪除 3 個討論串", "Md.Button.Danger")),
            ]));
        root.Children.Add(Note("只含圖示的按鈕以工具提示與相同文字的輔助名稱說明用途；工具提示是浮動視窗，見「工具提示」頁。"));

        root.Children.Add(Section("切換、分割與下拉按鈕"));
        root.Children.Add(Build(
            [Normal, Hover, Pressed, KeyboardFocus, Disabled, Unavailable],
            [
                new VariantRow("切換按鈕（關）", () => new ToggleButton { Content = "顯示摘要" }),
                new VariantRow("切換按鈕（開）", () => new ToggleButton { Content = "顯示摘要", IsChecked = true }),
                new VariantRow("分割按鈕（左側）", SplitButton),
                new VariantRow("分割按鈕（右側）", SplitButton) { PreviewTarget = SplitToggle },
                new VariantRow("下拉按鈕", () => new DropDownButton { Content = "排序方式", Flyout = Menu() }),
            ]));
        root.Children.Add(Note("分割按鈕的兩個部分各自有滑過與按下狀態，右側是獨立的 Tab 停駐點；選單開啟時右側（或下拉按鈕本身）維持按下的底色。"));

        Content = root;
    }

    private static MdButton Styled(string text, string style)
    {
        var button = new MdButton { Content = text };
        button.SetResourceReference(StyleProperty, style);
        return button;
    }

    private static MdButton IconButton()
    {
        MdButton button = Styled("", "Md.Button.Icon");
        button.Content = new SymbolIcon { Symbol = SymbolRegular.Archive24 };
        button.ToolTip = "封存";
        AutomationProperties.SetName(button, "封存");
        return button;
    }

    private static SplitButton SplitButton() => new() { Content = "回覆", Flyout = Menu() };

    private static FrameworkElement SplitToggle(FrameworkElement splitButton)
    {
        var control = (Control)splitButton;
        control.ApplyTemplate();
        return (FrameworkElement)control.Template.FindName("PART_ToggleButton", control);
    }

    private static ContextMenu Menu() => new()
    {
        Items =
        {
            new MenuItem { Header = "回覆" },
            new MenuItem { Header = "全部回覆" },
            new MenuItem { Header = "轉寄" },
        },
    };
}
