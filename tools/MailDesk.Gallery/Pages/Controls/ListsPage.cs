using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using MailDesk.DesignSystem.Interaction;
using static MailDesk.Gallery.Pages.Controls.ControlParts;
using static MailDesk.Gallery.Pages.Controls.StateTable;
using static MailDesk.Gallery.Pages.Foundations.PageParts;
using ListView = Wpf.Ui.Controls.ListView;
using ListViewItem = Wpf.Ui.Controls.ListViewItem;
using SymbolIcon = Wpf.Ui.Controls.SymbolIcon;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

namespace MailDesk.Gallery.Pages.Controls;

/// <summary>清單與樹狀的列。</summary>
[GalleryPage("controls-lists", "基礎控制項", "清單與樹狀", Order = 245)]
public sealed class ListsPage : UserControl
{
    private static readonly StateColumn SelectedInactive = new("選取・無焦點", element => Select(element));

    private static readonly StateColumn SelectedActive = new("選取・有焦點", element =>
    {
        Select(element);
        InteractionState.SetPreview(element, InteractionPreview.Focus);
    });

    private static readonly StateColumn SelectedHover = new("選取加滑過", element =>
    {
        Select(element);
        InteractionState.SetPreview(element, InteractionPreview.Hover);
    });

    public ListsPage()
    {
        var root = new StackPanel();
        root.Children.Add(Header(
            "清單與樹狀",
            "選取底色帶圓角並在左右各留 4 DIP，左側有強調色的指示條。區域有焦點與沒有焦點時的選取底色不同；已選取的列被指到時使用自己的滑過色。焦點框畫在列的內側。"));

        root.Children.Add(Section("列的狀態"));
        root.Children.Add(Build(
            [Normal, Hover, Pressed, KeyboardFocus, SelectedInactive, SelectedActive, SelectedHover, Disabled],
            [
                new VariantRow("清單項目", () => new ListBoxItem { Content = "收件匣", Width = 120 }),
                new VariantRow("ui:ListView 項目", () => new ListViewItem { Content = "已加星號", Width = 120 }),
                new VariantRow("樹狀項目", () => Sized(TreeItem("工作", SymbolRegular.Folder24, "專案", "報表"))),
            ]));
        root.Children.Add(Note("「選取・有焦點」以鍵盤焦點強制呈現：項目顯示鍵盤焦點時，所在的區域一定有焦點。實際的清單取得或失去焦點時，選取底色在兩種之間切換。"));

        root.Children.Add(Section("樹狀的展開與縮排"));
        var tree = new TreeView { Width = 300, HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(tree, "資料夾");
        TreeViewItem account = TreeItem("wang@example.com", SymbolRegular.Mail24, "收件匣", "草稿");
        account.IsExpanded = true;
        TreeViewItem work = TreeItem("工作", SymbolRegular.Folder24, "專案", "報表");
        work.IsExpanded = true;
        ((TreeViewItem)work.Items[0]!).IsSelected = true;
        account.Items.Add(work);
        account.Items.Add(TreeItem("封存", SymbolRegular.Archive24, "2025"));
        tree.Items.Add(account);
        tree.Items.Add(TreeItem("personal@example.com", SymbolRegular.Mail24, "收件匣"));
        root.Children.Add(tree);
        root.Children.Add(Note("左右方向鍵展開與收合，上下方向鍵移動；每一層縮排 16 DIP，選取底色仍然橫跨整列。"));

        root.Children.Add(Section("虛擬化的長清單"));
        var list = new ListBox { Width = 300, Height = 240, HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(list, "郵件");
        list.ItemsSource = Enumerable.Range(1, 5000).Select(i => $"第 {i} 封郵件").ToList();
        list.SelectedIndex = 2;
        var listView = new ListView { Width = 300, Height = 240, HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(listView, "帳號");
        listView.ItemsSource = Enumerable.Range(1, 5000).Select(i => $"帳號 {i}").ToList();
        listView.SelectedIndex = 0;
        root.Children.Add(Row(list, listView));
        root.Children.Add(Note("五千個項目，只建立看得見的列；捲軸是細線。"));
        root.Children.Add(RealInputOnly("區域取得與失去焦點時選取底色的切換"));

        Content = root;
    }

    private static TreeViewItem Sized(TreeViewItem item)
    {
        item.Width = 120;
        return item;
    }

    private static void Select(FrameworkElement element)
    {
        switch (element)
        {
            case ListBoxItem item:
                item.IsSelected = true;
                break;
            case TreeViewItem item:
                item.IsSelected = true;
                break;
        }
    }

    private static TreeViewItem TreeItem(string header, SymbolRegular icon, params string[] children)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        var symbol = new SymbolIcon { Symbol = icon, Margin = new Thickness(0, 0, 8, 0) };
        symbol.SetResourceReference(FontSizeProperty, "Md.Icon.Small");
        content.Children.Add(symbol);
        content.Children.Add(new TextBlock { Text = header });
        var item = new TreeViewItem { Header = content };
        AutomationProperties.SetName(item, header);
        foreach (string child in children)
        {
            item.Items.Add(TreeItem(child, SymbolRegular.Folder24));
        }

        return item;
    }
}
