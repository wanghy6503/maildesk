using System.Windows;
using System.Windows.Controls;
using MailDesk.DesignSystem.Controls;
using MailDesk.DesignSystem.Interaction;
using static MailDesk.Gallery.Pages.Controls.ControlParts;
using static MailDesk.Gallery.Pages.Controls.StateTable;
using static MailDesk.Gallery.Pages.Foundations.PageParts;
using TextBox = Wpf.Ui.Controls.TextBox;

namespace MailDesk.Gallery.Pages.Controls;

/// <summary>下拉清單、可編輯的下拉清單，以及展開後的清單與自動完成的建議清單。</summary>
[GalleryPage("controls-combo-boxes", "基礎控制項", "下拉清單與自動完成", Order = 215)]
public sealed class ComboBoxesPage : UserControl
{
    private static readonly string[] Folders = ["收件匣", "封存", "草稿", "寄件備份"];

    public ComboBoxesPage()
    {
        var root = new StackPanel();
        root.Children.Add(Header("下拉清單與自動完成", "展開的清單是浮動表面，選取的項目有勾選標記。可編輯的下拉清單與文字框一樣以強調色外框表示正在輸入。"));

        root.Children.Add(Section("欄位"));
        root.Children.Add(Build(
            [Normal, Hover, Pressed, KeyboardFocus, Disabled],
            [
                new VariantRow("下拉清單", () => Combo()),
                new VariantRow("可編輯", () => Combo(editable: true)),
                new VariantRow("說明文字", () => Described(Combo(), "新郵件預設存放的資料夾")),
                new VariantRow("錯誤", () => Failed(Combo(), "這個資料夾已不存在")),
            ]));
        root.Children.Add(Note("展開時欄位維持按下的底色。"));

        root.Children.Add(Section("展開的清單"));
        root.Children.Add(Text("一般、選取（勾選）、指到（滑過）、按下、鍵盤焦點與停用的項目。", "Body", "Text.Secondary"));
        var items = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        items.Children.Add(new ComboBoxItem { Content = "收件匣" });
        items.Children.Add(new ComboBoxItem { Content = "封存（已選取）", IsSelected = true });
        items.Children.Add(Previewed(new ComboBoxItem { Content = "草稿（指到）" }, InteractionPreview.Hover));
        items.Children.Add(Previewed(new ComboBoxItem { Content = "寄件備份（按下）" }, InteractionPreview.Hover | InteractionPreview.Pressed));
        items.Children.Add(Previewed(new ComboBoxItem { Content = "垃圾郵件（鍵盤焦點）" }, InteractionPreview.Focus));
        items.Children.Add(new ComboBoxItem { Content = "已刪除（停用）", IsEnabled = false });
        root.Children.Add(Surface(items, 260));

        root.Children.Add(Section("自動完成的建議清單"));
        root.Children.Add(Text("建議清單放在使用它的元件自己的彈出視窗中，外觀是 Md.FloatingSurface 加上 Md.SuggestionList；開啟與篩選的行為由使用它的元件提供。", "Body", "Text.Secondary"));
        var suggestions = new StackPanel { Width = 300, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 12, 0, 0) };
        suggestions.Children.Add(new TextBox { Text = "wang", PlaceholderText = "收件者" });
        var list = Styled(new ListBox(), "Md.SuggestionList");
        list.Items.Add("王小明 <wang.xm@example.com>");
        list.Items.Add("王大同 <datong.wang@example.com>");
        list.Items.Add("Wang Support <support@wang.example>");
        list.SelectedIndex = 0;
        suggestions.Children.Add(Surface(list));
        root.Children.Add(suggestions);

        root.Children.Add(Section("實際操作"));
        root.Children.Add(Row(Combo(), Combo(editable: true)));
        root.Children.Add(RealInputOnly("清單的開啟與關閉、以鍵盤移動指到的項目"));

        Content = root;
    }

    private static ComboBox Combo(bool editable = false)
    {
        var combo = new ComboBox { Width = 200, IsEditable = editable, ItemsSource = Folders, SelectedIndex = 1 };
        return combo;
    }

    private static ComboBox Described(ComboBox combo, string description)
    {
        FieldInfo.SetDescription(combo, description);
        return combo;
    }

    private static ComboBox Failed(ComboBox combo, string error)
    {
        FieldInfo.SetError(combo, error);
        return combo;
    }

}
