using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using MailDesk.DesignSystem.Interaction;
using MailDesk.DesignSystem.Mail;
using static MailDesk.Gallery.Pages.Foundations.PageParts;
using static MailDesk.Gallery.Pages.Mail.MailPageParts;

namespace MailDesk.Gallery.Pages.Mail;

/// <summary>搜尋欄的各種組成與狀態，以及建議清單（彈出層的內容）。</summary>
[GalleryPage("mail-search", "郵件元件", "搜尋欄", Order = 306)]
public sealed class SearchPage : UserControl
{
    private static readonly SearchChipItem[] Inbox = [new() { Label = "收件匣" }, new() { Label = "青嶼科技" }];
    private static readonly SearchChipItem[] AllMail = [new() { Label = "所有郵件", IsRemovable = false }];
    private static readonly SearchChipItem[] TwoConditions = [new() { Label = "寄件者：王小明" }, new() { Label = "有附件" }];
    private static readonly SearchChipItem[] OneCondition = [new() { Label = "寄件者：Christopher Hale" }];
    private static readonly SearchChipItem[] InvalidCondition = [new() { Label = "2026-13-40 起", Problem = "日期要寫成 YYYY-MM-DD" }];

    public SearchPage()
    {
        var root = new StackPanel();
        root.Children.Add(Header(
            "搜尋欄",
            "搜尋圖示、範圍 chip（有焦點、文字或條件時才顯示，可以移除）、條件 chip（退格鍵或關閉按鈕移除）、文字輸入、進行中的指示與清除按鈕。"
            + "輸入法組字期間不送出查詢；Esc 由呼叫端處理。"));

        root.Children.Add(Row("空白，有預留位置文字", Box(new MailSearchBox { PlaceholderText = "搜尋郵件、寄件者或主旨" })));
        root.Children.Add(Row("範圍 chip 與文字", Box(new MailSearchBox { Scopes = Inbox, Text = "季報" })));
        root.Children.Add(Row("不能再擴大的範圍、條件與文字", Box(new MailSearchBox
        {
            Scopes = AllMail,
            Conditions = TwoConditions,
            Text = "季報",
        })));
        root.Children.Add(Row("無效的條件", Box(new MailSearchBox { Scopes = Inbox, Conditions = InvalidCondition })));
        root.Children.Add(Row("搜尋中", Box(new MailSearchBox { Scopes = Inbox, Text = "quarterly report", IsBusy = true })));
        root.Children.Add(Row("取得焦點", Box(Preview(new MailSearchBox { Scopes = Inbox, Text = "報告" }, InteractionPreview.Focus))));
        root.Children.Add(Row("過長的文字", Box(new MailSearchBox
        {
            Scopes = Inbox,
            Conditions = OneCondition,
            Text = "關於第四季跨部門預算重新分配與後續行動項目的所有討論",
        })));

        root.Children.Add(Section("建議清單（取得焦點時以彈出層顯示在搜尋欄下方）"));
        var suggestions = new ListBox
        {
            Width = 480,
            HorizontalAlignment = HorizontalAlignment.Left,
            ItemsSource = new[] { "季報 2026", "寄件者：王小明", "主旨含「預算」", "有附件的郵件" },
            SelectedIndex = 1,
        };
        suggestions.SetResourceReference(StyleProperty, "Md.Mail.SearchSuggestionList");
        root.Children.Add(suggestions);
        Content = root;
    }

    private static MailSearchBox Box(MailSearchBox box)
    {
        box.Width = 480;
        AutomationProperties.SetAutomationId(box, "GallerySearch");
        return box;
    }
}

/// <summary>批次命令列與批次面板。</summary>
[GalleryPage("mail-batch", "郵件元件", "批次命令", Order = 307)]
public sealed class BatchPage : UserControl
{
    private static readonly CommandItem[] Commands =
    [
        new() { Id = "mail.archive", Label = "封存", Icon = "Archive20", Command = NoOp, Detail = "會處理 3 個討論串" },
        new() { Id = "mail.delete", Label = "刪除", Icon = "Delete20", Command = NoOp },
        new() { Id = "mail.markRead", Label = "標為已讀", Icon = "MailRead20", Command = NoOp, Detail = "會處理 2 個，略過 1 個已讀的討論串" },
        new() { Id = "mail.move", Label = "移動", Icon = "FolderArrowRight20", Command = NoOp, UnavailableReason = "選取的討論串來自不同帳號，無法一起移動", Detail = "不可用：選取包含 2 個帳號" },
    ];

    public BatchPage()
    {
        var root = new StackPanel();
        root.Children.Add(Header(
            "批次命令",
            "多選時，命令列顯示作用於選取的命令；閱讀窗格顯示批次面板：數量、來源帳號數與範圍說明、命令按鈕與取消選取。不可用的命令仍可用鍵盤到達並說明原因。"));

        root.Children.Add(Section("批次命令列"));
        var bar = new BatchCommandBar { ItemsSource = Commands, HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(bar, "作用於選取的命令");
        root.Children.Add(bar);

        root.Children.Add(Section("批次面板（閱讀窗格）"));
        var panel = new BatchPanel
        {
            Heading = "已選取 3 個討論串",
            AccountSummary = "來自 2 個帳號",
            ScopeDescription = "已選取已載入的 50 個討論串中的 3 個；尚未載入的討論串不包含在內。",
            Commands = Commands,
            ClearSelectionCommand = NoOp,
        };
        root.Children.Add(Pane(panel, 560));
        Content = root;
    }
}
