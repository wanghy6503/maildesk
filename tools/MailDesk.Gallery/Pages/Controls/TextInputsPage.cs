using System.Windows.Controls;
using MailDesk.DesignSystem.Controls;
using static MailDesk.Gallery.Pages.Controls.ControlParts;
using static MailDesk.Gallery.Pages.Controls.StateTable;
using static MailDesk.Gallery.Pages.Foundations.PageParts;
using PasswordBox = Wpf.Ui.Controls.PasswordBox;
using SymbolIcon = Wpf.Ui.Controls.SymbolIcon;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;
using TextBox = Wpf.Ui.Controls.TextBox;

namespace MailDesk.Gallery.Pages.Controls;

/// <summary>文字框、密碼框與多行文字框。</summary>
[GalleryPage("controls-text-inputs", "基礎控制項", "文字輸入", Order = 210)]
public sealed class TextInputsPage : UserControl
{
    private const double FieldWidth = 220;

    public TextInputsPage()
    {
        var root = new StackPanel();
        root.Children.Add(Header(
            "文字輸入",
            "Surface.Subtle 底與 Border.Control 外框；取得焦點時底色變為 Surface.Content、外框變為 2 DIP 的 Accent.Fill。欄位下方可以有說明文字，錯誤時改為錯誤圖示加訊息。"));

        root.Children.Add(Build(
            [Normal, Hover, KeyboardFocus, Disabled],
            [
                new VariantRow("預留位置文字", () => Field(placeholder: "搜尋郵件")),
                new VariantRow("有內容與清除按鈕", () => WithClearButton(Field(text: "季度報告"))),
                new VariantRow("圖示", () => Field(placeholder: "搜尋郵件", icon: SymbolRegular.Search24)),
                new VariantRow("說明文字", () => Described(Field(text: "王小明"), "顯示在寄出郵件的寄件者名稱")),
                new VariantRow("錯誤", () => Failed(Field(text: "wang@example"), "地址缺少網域，例如 example.com")),
                new VariantRow("唯讀", () => new TextBox { Width = FieldWidth, Text = "imap.example.com", IsReadOnly = true }),
                new VariantRow("密碼框", () => new PasswordBox { Width = FieldWidth, PlaceholderText = "密碼", Password = "secret-password" }),
                new VariantRow("多行文字框", () => Styled(new TextBox { Width = FieldWidth, PlaceholderText = "新增附註" }, "Md.TextBox.Multiline")),
            ]));
        root.Children.Add(Note("「鍵盤焦點」欄以 InteractionState.Preview 強制呈現取得焦點的外觀；以滑鼠點進欄位時外觀相同。清除按鈕只在欄位有焦點且有內容時出現，這裡直接把它顯示出來。"));
        root.Children.Add(Note("清除按鈕不是 Tab 停駐點（以鍵盤清除內容使用全選後刪除）；密碼框的顯示密碼按鈕是 Tab 停駐點。兩者都有輔助名稱。"));

        Content = root;
    }

    private static TextBox Field(string? text = null, string? placeholder = null, SymbolRegular? icon = null)
    {
        var box = new TextBox { Width = FieldWidth, Text = text ?? "", PlaceholderText = placeholder ?? "" };
        if (icon is { } symbol)
        {
            box.Icon = new SymbolIcon { Symbol = symbol };
        }

        return box;
    }

    private static TextBox WithClearButton(TextBox box)
    {
        // 清除按鈕平常只在欄位有焦點時出現；它的設定子不公開，以相依性屬性直接設定
        box.SetCurrentValue(TextBox.ShowClearButtonProperty, true);
        return box;
    }

    private static TextBox Described(TextBox box, string description)
    {
        FieldInfo.SetDescription(box, description);
        return box;
    }

    private static TextBox Failed(TextBox box, string error)
    {
        FieldInfo.SetError(box, error);
        return box;
    }
}
