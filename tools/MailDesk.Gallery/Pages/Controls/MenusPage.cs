using System.Windows;
using System.Windows.Controls;
using MailDesk.DesignSystem.Interaction;
using static MailDesk.Gallery.Pages.Controls.ControlParts;
using static MailDesk.Gallery.Pages.Controls.StateTable;
using static MailDesk.Gallery.Pages.Foundations.PageParts;
using MdButton = MailDesk.DesignSystem.Controls.Button;
using SymbolIcon = Wpf.Ui.Controls.SymbolIcon;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

namespace MailDesk.Gallery.Pages.Controls;

/// <summary>選單與右鍵選單的項目。選單平常在彈出視窗中，這裡把項目直接畫在頁面的浮動表面上。</summary>
[GalleryPage("controls-menus", "基礎控制項", "選單與右鍵選單", Order = 230)]
public sealed class MenusPage : UserControl
{
    public MenusPage()
    {
        var root = new StackPanel();
        root.Children.Add(Header("選單與右鍵選單", "項目有圖示、文字、右側的快捷鍵（Text.Tertiary）、子選單箭頭與勾選。不可用的項目是停用的外觀，但可以取得焦點，工具提示與輔助說明是原因。"));

        root.Children.Add(Section("完整的選單"));
        var menu = new StackPanel();
        Grid.SetIsSharedSizeScope(menu, true);
        menu.Children.Add(Item("回覆", SymbolRegular.ArrowReply24, "Ctrl+R"));
        menu.Children.Add(Item("全部回覆", SymbolRegular.ArrowReplyAll24, "Ctrl+Shift+R"));
        menu.Children.Add(Item("轉寄", SymbolRegular.ArrowForward24, "Ctrl+F"));
        menu.Children.Add(new Separator());
        var move = Item("移至", SymbolRegular.FolderArrowRight24);
        move.Items.Add(new MenuItem { Header = "封存" });
        menu.Children.Add(move);
        menu.Children.Add(new MenuItem { Header = "顯示摘要", IsCheckable = true, IsChecked = true });
        menu.Children.Add(new MenuItem { Header = "顯示頭像", IsCheckable = true });
        menu.Children.Add(new Separator());
        MenuItem unavailable = Item("以封存規則處理", SymbolRegular.Filter24, "Ctrl+E");
        Availability.SetReason(unavailable, UnavailableReason);
        menu.Children.Add(unavailable);
        root.Children.Add(Surface(menu));
        root.Children.Add(Note($"「以封存規則處理」不可用；滑鼠停留時工具提示顯示「{UnavailableReason}」，輔助技術以說明文字讀出同一段原因。"));

        root.Children.Add(Section("項目的狀態"));
        root.Children.Add(Build(
            [Normal, Hover, Pressed, KeyboardFocus, Disabled, Unavailable],
            [
                new VariantRow("文字", () => InSurface(new MenuItem { Header = "標示為已讀" })) { Target = FirstItem },
                new VariantRow("圖示與快捷鍵", () => InSurface(Item("刪除", SymbolRegular.Delete24, "Del"))) { Target = FirstItem },
                new VariantRow("已勾選", () => InSurface(new MenuItem { Header = "顯示摘要", IsCheckable = true, IsChecked = true })) { Target = FirstItem },
                new VariantRow("子選單", () => InSurface(SubmenuHeader())) { Target = FirstItem },
            ]));
        root.Children.Add(Note("以鍵盤或指標指到的項目（反白）與滑過的外觀相同。"));

        root.Children.Add(Section("實際操作"));
        var button = Styled(new MdButton { Content = "開啟右鍵選單" }, "Md.Button.Standard");
        button.ContextMenu = new ContextMenu();
        button.ContextMenu.Items.Add(Item("回覆", SymbolRegular.ArrowReply24, "Ctrl+R"));
        button.ContextMenu.Items.Add(Item("轉寄", SymbolRegular.ArrowForward24, "Ctrl+F"));
        button.ContextMenu.Items.Add(new Separator());
        MenuItem liveMove = Item("移至", SymbolRegular.FolderArrowRight24);
        liveMove.Items.Add(new MenuItem { Header = "封存" });
        liveMove.Items.Add(new MenuItem { Header = "垃圾郵件" });
        button.ContextMenu.Items.Add(liveMove);
        MenuItem liveUnavailable = new() { Header = "以封存規則處理" };
        Availability.SetReason(liveUnavailable, UnavailableReason);
        button.ContextMenu.Items.Add(liveUnavailable);
        button.Click += (_, _) =>
        {
            button.ContextMenu.PlacementTarget = button;
            button.ContextMenu.IsOpen = true;
        };
        root.Children.Add(Row(button));
        root.Children.Add(RealInputOnly("選單的開啟、子選單的展開與方向鍵移動"));

        Content = root;
    }

    private static MenuItem Item(string header, SymbolRegular icon, string? gesture = null) => new()
    {
        Header = header,
        Icon = new SymbolIcon { Symbol = icon },
        InputGestureText = gesture ?? "",
    };

    private static MenuItem SubmenuHeader()
    {
        MenuItem item = Item("移至", SymbolRegular.FolderArrowRight24);
        item.Items.Add(new MenuItem { Header = "封存" });
        return item;
    }

    private static Border InSurface(MenuItem item)
    {
        var host = new StackPanel();
        Grid.SetIsSharedSizeScope(host, true);
        host.Children.Add(item);
        Border surface = Surface(host);
        surface.Margin = new Thickness(0);
        return surface;
    }

    private static FrameworkElement FirstItem(FrameworkElement surface) =>
        (FrameworkElement)((Panel)((Border)surface).Child).Children[0];
}
