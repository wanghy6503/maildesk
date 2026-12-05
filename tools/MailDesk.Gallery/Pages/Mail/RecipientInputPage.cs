using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using MailDesk.DesignSystem.Interaction;
using MailDesk.DesignSystem.Mail;
using static MailDesk.Gallery.Pages.Foundations.PageParts;
using static MailDesk.Gallery.Pages.Mail.MailPageParts;

namespace MailDesk.Gallery.Pages.Mail;

/// <summary>撰寫檢視的收件者欄位：標記、文字輸入、三個欄位的排列與自動完成清單。</summary>
[GalleryPage("mail-recipient-input", "郵件元件", "收件者欄位", Order = 314)]
public sealed class RecipientInputPage : UserControl
{
    private const double FieldWidth = 520;

    public RecipientInputPage()
    {
        var root = new StackPanel();
        root.Children.Add(Header(
            "收件者欄位",
            "欄位名稱、位址標記與文字輸入排在同一個框內，放不下時換行，文字輸入延伸到最後一行剩下的寬度。"
            + "無效與不支援的位址有圖示、外框與朗讀的原因，不只靠顏色。自動完成清單以彈出層顯示在欄位下方，焦點留在文字輸入。"));

        root.Children.Add(Row("空白", Field("收件者")));
        root.Children.Add(Row("取得焦點，輸入中", Preview(Field("收件者", text: "wa"), InteractionPreview.Focus)));
        root.Children.Add(Row("一般的標記", Field("收件者", Item("王小明", "ming.wang@example.com"), Item(null, "amy.chen@example.org"))));
        root.Children.Add(Row("選取的標記", Field(
            "收件者",
            Item("王小明", "ming.wang@example.com"),
            Item("Amy Chen", "amy.chen@example.org", selected: true),
            Item(null, "li@example.net"))));
        root.Children.Add(Row("無效與不支援", Field(
            "副本",
            Item(null, "ming.wang@example", problem: RecipientProblem.Invalid),
            Item(null, "王小明@example.com", problem: RecipientProblem.Unsupported),
            Item("陳大文", "tai.man@example.com"))));
        root.Children.Add(Row("多行換行", Field(
            "收件者",
            Item("王小明", "ming.wang@example.com"),
            Item("Alexandra Whitfield-Montgomery", "alexandra@example.org"),
            Item("陳大文", "tai.man@example.com"),
            Item(null, "project-updates@example.net"),
            Item("林小華", "hua.lin@example.com"),
            Item("Christopher Hale", "chris.hale@example.org"))));

        root.Children.Add(Section("撰寫檢視中的三個欄位（副本與密件副本有值或展開時才顯示）"));
        root.Children.Add(Fields());

        root.Children.Add(Section("自動完成清單（彈出層的內容；第二項以上下鍵選取）"));
        var suggestions = new ListBox
        {
            Width = 360,
            HorizontalAlignment = HorizontalAlignment.Left,
            ItemsSource = new[]
            {
                Item("王小明", "ming.wang@example.com"),
                Item("Wang Lei", "lei.wang@example.org"),
                Item(null, "wanda@example.net"),
            },
            SelectedIndex = 1,
        };
        suggestions.SetResourceReference(StyleProperty, "Md.Mail.RecipientSuggestionList");
        root.Children.Add(suggestions);
        Content = root;
    }

    private static RecipientInput Field(string label, params Sample[] items) => Field(label, string.Empty, items);

    private static RecipientInput Field(string label, string text, params Sample[] items)
    {
        var field = new RecipientInput { Label = label, ItemsSource = items, Text = text, Width = FieldWidth };
        AutomationProperties.SetAutomationId(field, "GalleryRecipients");
        return field;
    }

    private static StackPanel Fields()
    {
        var to = new Grid { Width = FieldWidth, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 4) };
        to.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        to.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        to.Children.Add(new RecipientInput { Label = "收件者", ItemsSource = new[] { Item("王小明", "ming.wang@example.com") } });
        var links = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        links.Children.Add(Link("副本"));
        links.Children.Add(Link("密件副本"));
        Grid.SetColumn(links, 1);
        to.Children.Add(links);

        var panel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left };
        panel.Children.Add(to);
        panel.Children.Add(new RecipientInput
        {
            Label = "副本",
            Width = FieldWidth,
            ItemsSource = new[] { Item("Amy Chen", "amy.chen@example.org") },
        });
        return panel;
    }

    private static Button Link(string text)
    {
        var button = new Button { Content = text, Margin = new Thickness(4, 0, 0, 0) };
        button.SetResourceReference(StyleProperty, "Md.Button.Subtle");
        return button;
    }

    private static Sample Item(string? name, string address, RecipientProblem problem = RecipientProblem.None, bool selected = false) =>
        new(name, address) { Problem = problem, IsSelected = selected };

    /// <summary>標記與建議項目共用的範例資料；屬性名稱與元件預設樣板的繫結相同。</summary>
    private sealed record Sample(string? DisplayName, string Address)
    {
        public RecipientProblem Problem { get; init; }

        public bool IsSelected { get; init; }

        public string AutomationName => DisplayName is null ? Address : $"{DisplayName}，{Address}";
    }
}
