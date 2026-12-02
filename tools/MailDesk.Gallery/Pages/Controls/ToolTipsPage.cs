using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using MailDesk.DesignSystem.Controls;
using MailDesk.DesignSystem.Interaction;
using static MailDesk.Gallery.Pages.Controls.ControlParts;
using static MailDesk.Gallery.Pages.Controls.StateTable;
using static MailDesk.Gallery.Pages.Foundations.PageParts;
using MdButton = MailDesk.DesignSystem.Controls.Button;
using SymbolIcon = Wpf.Ui.Controls.SymbolIcon;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

namespace MailDesk.Gallery.Pages.Controls;

/// <summary>工具提示的三種內容。工具提示平常在彈出視窗中，這裡把它直接畫在頁面上。</summary>
[GalleryPage("controls-tooltips", "基礎控制項", "工具提示", Order = 235)]
public sealed class ToolTipsPage : UserControl
{
    public ToolTipsPage()
    {
        var root = new StackPanel();
        root.Children.Add(Header("工具提示", "反相表面（Surface.Inverse 與 Text.Inverse），延遲後出現。內容是命令名稱加快捷鍵，或一段說明；控制項不可用時改為顯示原因。"));

        root.Children.Add(Section("內容"));
        root.Children.Add(Row(
            Labeled("名稱加快捷鍵", Tip(new ShortcutToolTip("封存", "E"))),
            Labeled("只有名稱", Tip(new ShortcutToolTip("標示為已讀"))),
            Labeled("一段說明", Tip("同步會在連線恢復後自動繼續，不需要重新開啟應用程式。")),
            Labeled("不可用的原因", Tip(UnavailableReason))));
        root.Children.Add(Note("工具提示是彈出視窗的根元素，這裡以相同的樣式（Md.ToolTip）畫在頁面上。附著的控制項不可用時，不論原本的內容是什麼都改為顯示原因；下方「實際操作」的第二個按鈕原本的工具提示是「封存 E」，滑鼠停留時顯示的是原因。說明文字超過寬度時換行。"));

        root.Children.Add(Section("實際操作"));
        MdButton archive = Styled(new MdButton { Content = new SymbolIcon { Symbol = SymbolRegular.Archive24 }, ToolTip = new ShortcutToolTip("封存", "E") }, "Md.Button.Icon");
        AutomationProperties.SetName(archive, "封存");
        MdButton live = Styled(new MdButton { Content = "封存", ToolTip = new ShortcutToolTip("封存", "E") }, "Md.Button.Standard");
        Availability.SetReason(live, UnavailableReason);
        root.Children.Add(Row(archive, live));
        root.Children.Add(RealInputOnly("工具提示的延遲出現"));

        Content = root;
    }

    private static ContentControl Tip(object content) => Styled(new ContentControl { Content = content }, "Md.ToolTip");

    private static StackPanel Labeled(string label, FrameworkElement tip)
    {
        var panel = new StackPanel();
        panel.Children.Add(Text(label, "Caption", "Text.Secondary"));
        tip.Margin = new Thickness(0, 8, 0, 0);
        tip.HorizontalAlignment = HorizontalAlignment.Left;
        panel.Children.Add(tip);
        return panel;
    }
}
