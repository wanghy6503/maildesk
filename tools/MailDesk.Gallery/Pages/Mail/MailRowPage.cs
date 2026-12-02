using System.Windows.Controls;
using MailDesk.DesignSystem.Interaction;
using MailDesk.DesignSystem.Mail;
using static MailDesk.Gallery.Pages.Foundations.PageParts;
using static MailDesk.Gallery.Pages.Mail.MailPageParts;

namespace MailDesk.Gallery.Pages.Mail;

/// <summary>郵件列的每一種狀態與組合，分別放在 380（複合版型）與 720（單行版型）寬的清單表面中。</summary>
[GalleryPage("mail-row", "郵件元件", "郵件列", Order = 302)]
public sealed class MailRowPage : UserControl
{
    private static readonly CommandItem[] QuickActions =
    [
        new() { Id = "mail.archive", Label = "封存", Icon = "Archive20" },
        new() { Id = "mail.delete", Label = "刪除", Icon = "Delete20" },
        new() { Id = "mail.markRead", Label = "標為已讀", Icon = "MailRead20" },
    ];

    private static readonly CommandItem[] UnavailableQuickActions =
    [
        new() { Id = "mail.archive", Label = "封存", Icon = "Archive20", UnavailableReason = "範例資料僅供瀏覽" },
        new() { Id = "mail.delete", Label = "刪除", Icon = "Delete20", UnavailableReason = "範例資料僅供瀏覽" },
    ];

    public MailRowPage()
    {
        var root = new StackPanel();
        root.Children.Add(Header(
            "郵件列",
            "版型由列的寬度決定：清單窄於 560 時是複合版型（標準密度三行、緊密密度兩行），達到 560 時是單行版型。"
            + "未讀、已選取、鍵盤焦點、待同步、需要處理各有獨立而不只靠顏色的表達；滑過時出現勾選方塊與快速動作。"));

        root.Children.Add(Section("複合版型（清單寬 380）"));
        AddStates(root, 380);
        root.Children.Add(Section("單行版型（清單寬 720）"));
        AddStates(root, 720);
        Content = root;
    }

    private static void AddStates(Panel root, double width)
    {
        (string Label, Action<MailRow> Configure)[] states =
        [
            ("一般", _ => { }),
            ("滑過（勾選方塊與快速動作）", row => InteractionState.SetPreview(row, InteractionPreview.Hover)),
            ("已選取，區域有焦點", row => { row.IsSelected = true; row.IsRegionFocused = true; }),
            ("已選取，區域沒有焦點", row => row.IsSelected = true),
            ("已選取並滑過", row => { row.IsSelected = true; row.IsRegionFocused = true; InteractionState.SetPreview(row, InteractionPreview.Hover); }),
            ("鍵盤焦點", row => InteractionState.SetPreview(row, InteractionPreview.Focus)),
            ("未讀", row => row.IsUnread = true),
            ("未讀＋已選取＋鍵盤焦點", row =>
            {
                row.IsUnread = true;
                row.IsSelected = true;
                row.IsRegionFocused = true;
                InteractionState.SetPreview(row, InteractionPreview.Focus);
            }),
            ("待同步", row => row.IsPendingSync = true),
            ("需要處理", row => row.NeedsAttention = true),
            ("草稿、附件、星號、討論串", row =>
            {
                row.HasDraft = true;
                row.HasAttachment = true;
                row.IsStarred = true;
                row.ThreadCount = 4;
            }),
            ("多帳號檢視（帳號標記）", row => { row.AccountName = "工作信箱（公司）"; row.AccountIdentity = 2; }),
            ("有多選（固定顯示勾選方塊）", row => row.ShowCheckBox = true),
            ("沒有主旨、內文未下載", row => { row.Subject = null; row.Preview = null; }),
            ("過長的寄件者與主旨", row =>
            {
                row.Sender = "林雅婷、Christopher Montgomery、陳志豪、Alexandra Whitfield";
                row.Subject = "關於第四季跨部門預算重新分配與 Q4 Marketing Campaign Review 的會議記錄與後續行動項目";
                row.HasDraft = true;
                row.ThreadCount = 12;
            }),
            ("快速動作不可用（滑過）", row =>
            {
                row.QuickActions = UnavailableQuickActions;
                InteractionState.SetPreview(row, InteractionPreview.Hover);
            }),
            ("全部狀態同時成立", row =>
            {
                row.IsUnread = true;
                row.IsSelected = true;
                row.IsRegionFocused = true;
                row.IsPendingSync = true;
                row.NeedsAttention = true;
                row.HasDraft = true;
                row.HasAttachment = true;
                row.IsStarred = true;
                row.ThreadCount = 3;
                row.AccountName = "個人";
                row.AccountIdentity = 5;
                InteractionState.SetPreview(row, InteractionPreview.Hover | InteractionPreview.Focus);
            }),
        ];

        foreach ((string label, Action<MailRow> configure) in states)
        {
            MailRow row = Sample();
            configure(row);
            root.Children.Add(Row(label, Pane(row, width)));
        }
    }

    private static MailRow Sample() => new()
    {
        Sender = "王小明",
        Subject = "第三季營運報告初稿",
        Preview = "附件是初稿，請在週五前回覆意見，特別是第二章的數字。",
        TimeText = "下午 2:32",
        TimeFullText = "2026年12月1日 星期二 下午 2:32",
        AvatarName = "王小明",
        AvatarAddress = "ming.wang@example.com",
        AvatarIdentity = Avatar.IdentityFor("ming.wang@example.com"),
        QuickActions = QuickActions,
        IsLead = true,
    };
}
