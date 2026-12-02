using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using MailDesk.DesignSystem.Interaction;
using MailDesk.DesignSystem.Mail;
using static MailDesk.Gallery.Pages.Foundations.PageParts;
using static MailDesk.Gallery.Pages.Mail.MailPageParts;

namespace MailDesk.Gallery.Pages.Mail;

/// <summary>附件項目的四種下載狀態、危險類型、檔名省略與類型圖示。</summary>
[GalleryPage("mail-attachment", "郵件元件", "附件項目", Order = 308)]
public sealed class AttachmentPage : UserControl
{
    private static readonly CommandItem[] ReadActions =
    [
        new() { Id = "attachment.open", Label = "開啟", Icon = "Open20", Command = NoOp },
        new() { Id = "attachment.save", Label = "另存", Icon = "ArrowDownload20", Command = NoOp },
    ];

    public AttachmentPage()
    {
        var root = new StackPanel();
        root.Children.Add(Header(
            "附件項目",
            "類型圖示、檔名（過長時省略中間並保留副檔名）、大小、狀態（未下載、下載中含進度、已下載、失敗）、動作按鈕與危險類型的警示。"));

        root.Children.Add(Section("狀態"));
        root.Children.Add(Row("未下載", Item("第三季營運報告.pdf", "2.4 MB", AttachmentState.NotDownloaded)));
        root.Children.Add(Row("下載中", Item("第三季營運報告.pdf", "2.4 MB", AttachmentState.Downloading, progress: 45)));
        root.Children.Add(Row("已下載", Item("第三季營運報告.pdf", "2.4 MB", AttachmentState.Downloaded)));
        root.Children.Add(Row("失敗", Item("第三季營運報告.pdf", "2.4 MB", AttachmentState.Failed,
            actions: [new() { Id = "attachment.retry", Label = "重試", Icon = "ArrowClockwise20", Command = NoOp }])));
        root.Children.Add(Row("危險的檔案類型", Item("invoice-viewer.exe", "812 KB", AttachmentState.NotDownloaded, dangerous: true)));
        root.Children.Add(Row("撰寫中（可移除）", Item("會議紀錄.docx", "36 KB", AttachmentState.Downloaded,
            actions: [new() { Id = "attachment.remove", Label = "移除", Icon = "Dismiss20", Command = NoOp }])));
        root.Children.Add(Row("動作按鈕的焦點", Item("會議紀錄.docx", "36 KB", AttachmentState.Downloaded, focusFirstAction: true)));

        root.Children.Add(Section("檔名中間省略並保留副檔名（寬 300）"));
        root.Children.Add(Row("過長的檔名", Item("2026-Q4-cross-department-budget-reallocation-final-v3.xlsx", "1.1 MB", AttachmentState.Downloaded)));
        root.Children.Add(Row("過長的中文檔名", Item("關於第四季跨部門預算重新分配與後續行動項目的會議紀錄.pptx", "8.3 MB", AttachmentState.Downloaded)));

        root.Children.Add(Section("類型圖示"));
        string[] names = ["報告.pdf", "照片.jpg", "說明.docx", "預算.xlsx", "簡報.pptx", "原始檔.zip", "錄音.m4a", "影片.mp4", "設定.json", "資料.bin"];
        root.Children.Add(Samples([.. names.Select(name => (name, (UIElement)Item(name, "12 KB", AttachmentState.Downloaded, width: 220)))]));
        Content = root;
    }

    private static AttachmentItem Item(
        string name,
        string size,
        AttachmentState state,
        double progress = 0,
        bool dangerous = false,
        CommandItem[]? actions = null,
        bool focusFirstAction = false,
        double width = 300)
    {
        var item = new AttachmentItem
        {
            FileName = name,
            SizeText = size,
            State = state,
            Progress = progress,
            IsDangerous = dangerous,
            Actions = actions ?? ReadActions,
            Width = width,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        if (focusFirstAction)
        {
            item.Loaded += (_, _) =>
            {
                if (item.Template.FindName("Actions", item) is ItemsControl list
                    && list.ItemContainerGenerator.ContainerFromIndex(0) is DependencyObject container)
                {
                    InteractionState.SetPreview(container, InteractionPreview.Focus);
                }
            };
        }

        return item;
    }
}

/// <summary>收件者標記的狀態。</summary>
[GalleryPage("mail-recipient", "郵件元件", "收件者標記", Order = 309)]
public sealed class RecipientPage : UserControl
{
    public RecipientPage()
    {
        var root = new StackPanel();
        root.Children.Add(Header(
            "收件者標記",
            "Pill 圓角。顯示名稱，完整地址在工具提示與輔助名稱。狀態：一般、選取、無效（危險色外框與圖示）、重複（警告色外框與圖示）。"));

        (string Label, Func<RecipientChip> Create)[] states =
        [
            ("一般", () => Chip()),
            ("滑過", () => Preview(Chip(), InteractionPreview.Hover)),
            ("鍵盤焦點", () => Preview(Chip(), InteractionPreview.Focus)),
            ("選取", () => Chip(selected: true)),
            ("選取並有鍵盤焦點", () => Preview(Chip(selected: true), InteractionPreview.Focus)),
            ("無效", () => Chip(name: null, address: "ming.wang@example", problem: RecipientProblem.Invalid)),
            ("無效並選取", () => Chip(name: null, address: "ming.wang@example", problem: RecipientProblem.Invalid, selected: true)),
            ("重複", () => Chip(problem: RecipientProblem.Duplicate)),
            ("只有地址", () => Chip(name: null)),
            ("過長的名稱（最大寬 240）", () => Chip(name: "Alexandra Whitfield-Montgomery（研發中心）", maxWidth: 240)),
        ];

        foreach ((string label, Func<RecipientChip> create) in states)
        {
            root.Children.Add(Row(label, create()));
        }

        Content = root;
    }

    private static RecipientChip Chip(
        string? name = "王小明",
        string address = "ming.wang@example.com",
        RecipientProblem problem = RecipientProblem.None,
        bool selected = false,
        double maxWidth = double.PositiveInfinity) =>
        new() { DisplayName = name, Address = address, Problem = problem, IsSelected = selected, MaxWidth = maxWidth };
}

/// <summary>空狀態。</summary>
[GalleryPage("mail-empty-state", "郵件元件", "空狀態", Order = 310)]
public sealed class EmptyStatePage : UserControl
{
    public EmptyStatePage()
    {
        var root = new StackPanel();
        root.Children.Add(Header("空狀態", "置中的 48 DIP 圖示、Subtitle 的標題、Body 的說明，最多一個主要動作與一個次要動作。文字說明為什麼是空的，以及接下來可以做什麼。"));
        var panes = new WrapPanel();
        panes.Children.Add(new Border
        {
            Margin = new Thickness(0, 0, 24, 24),
            Child = Pane(new EmptyState
            {
                Icon = "Mail48",
                Title = "尚未新增帳號",
                Description = "新增一個郵件帳號後，郵件會出現在這裡。也可以先以範例資料瀏覽介面。",
                PrimaryAction = new CommandItem { Id = "account.add", Label = "新增帳號", Command = NoOp },
                SecondaryAction = new CommandItem { Id = "sample.open", Label = "瀏覽範例資料", Command = NoOp },
                Height = 360,
            }, 480),
        });
        panes.Children.Add(new Border
        {
            Margin = new Thickness(0, 0, 24, 24),
            Child = Pane(new EmptyState
            {
                Icon = "Search48",
                Title = "找不到符合的郵件",
                Description = "試試其他關鍵字，或移除部分搜尋條件。",
                Height = 360,
            }, 400),
        });
        root.Children.Add(panes);
        Content = root;
    }
}

/// <summary>行內通知的四種嚴重程度與組成。</summary>
[GalleryPage("mail-inline-notice", "郵件元件", "行內通知", Order = 311)]
public sealed class InlineNoticePage : UserControl
{
    public InlineNoticePage()
    {
        var root = new StackPanel();
        root.Children.Add(Header("行內通知", "畫在內容之中、與它說明的對象相鄰。四種嚴重程度各有圖示與底色；標題、說明、最多兩個動作與可選的關閉按鈕。通知可以取得焦點，第一次出現時朗讀一次。"));

        CommandItem[] actions =
        [
            new() { Id = "notice.retry", Label = "重試", Command = NoOp },
            new() { Id = "notice.details", Label = "檢視詳細資料", Command = NoOp },
        ];

        root.Children.Add(Row("資訊", Notice(new InlineNotice { Severity = NoticeSeverity.Info, Title = "正在同步", Message = "工作帳號的郵件正在下載，完成前搜尋結果可能不完整。" })));
        root.Children.Add(Row("成功", Notice(new InlineNotice { Severity = NoticeSeverity.Success, Title = "已完成匯出", Message = "已將 128 封郵件匯出到「文件」資料夾。", DismissCommand = NoOp })));
        root.Children.Add(Row("警告", Notice(new InlineNotice { Severity = NoticeSeverity.Warning, Title = "目前離線", Message = "變更會在恢復連線後同步。", Actions = actions[..1], DismissCommand = NoOp })));
        root.Children.Add(Row("錯誤", Notice(new InlineNotice { Severity = NoticeSeverity.Error, Title = "無法傳送郵件", Message = "伺服器拒絕了這封郵件：附件超過 25 MB 的上限。郵件仍保留在寄件匣。", Actions = actions, DismissCommand = NoOp })));
        root.Children.Add(Row("只有說明", Notice(new InlineNotice { Severity = NoticeSeverity.Info, Message = "這封郵件含有外部圖片，已暫時封鎖。" })));
        root.Children.Add(Row("鍵盤焦點", Notice(Preview(new InlineNotice { Severity = NoticeSeverity.Warning, Title = "需要重新登入", Message = "個人帳號的登入已過期。", Actions = actions[..1], DismissCommand = NoOp }, InteractionPreview.Focus))));
        Content = root;
    }

    private static InlineNotice Notice(InlineNotice notice)
    {
        notice.Width = 560;
        AutomationProperties.SetAutomationId(notice, "GalleryNotice");
        return notice;
    }
}

/// <summary>導覽項目：一般與目前所在、數量的兩種樣式、資料夾樹的展開與縮排、拖放目標。</summary>
[GalleryPage("mail-nav-item", "郵件元件", "導覽項目", Order = 313)]
public sealed class NavItemPage : UserControl
{
    public NavItemPage()
    {
        var root = new StackPanel();
        root.Children.Add(Header(
            "導覽項目",
            "圖示、名稱、右側的數量（未讀數用 Caption、Text.Secondary；需要注意的數量用強調變體的徽章）。目前所在的項目是選取底色加左側指示條與實心圖示。"
            + "資料夾可以展開與收合（左右方向鍵）；作為拖放目標時顯示強調色外框，停留後通知呼叫端自動展開。"));

        root.Children.Add(Section("狀態"));
        (string Label, Func<NavItem> Create)[] states =
        [
            ("一般", () => Item("收件匣", "MailInbox20", 12)),
            ("滑過", () => Preview(Item("收件匣", "MailInbox20", 12), InteractionPreview.Hover)),
            ("按下", () => Preview(Item("收件匣", "MailInbox20", 12), InteractionPreview.Hover | InteractionPreview.Pressed)),
            ("鍵盤焦點", () => Preview(Item("收件匣", "MailInbox20", 12), InteractionPreview.Focus)),
            ("目前所在", () => Item("收件匣", "MailInbox20", 12, current: true)),
            ("目前所在並滑過", () => Preview(Item("收件匣", "MailInbox20", 12, current: true), InteractionPreview.Hover)),
            ("目前所在並有鍵盤焦點", () => Preview(Item("收件匣", "MailInbox20", 12, current: true), InteractionPreview.Focus)),
            ("需要注意的數量", () => Item("需要處理", "Warning20", 3, attention: true)),
            ("數量超過 999", () => Item("所有郵件", "MailMultiple20", 4821)),
            ("沒有數量", () => Item("寄件備份", "Send20", 0)),
            ("拖放目標", () => Item("專案", "Folder20", 0, expandable: true, dropTarget: true)),
        ];
        foreach ((string label, Func<NavItem> create) in states)
        {
            NavItem item = create();
            root.Children.Add(Row(label, Pane(item, 260)));
        }

        root.Children.Add(Section("資料夾樹（縮排層級、展開與收合）"));
        var tree = new StackPanel();
        tree.Children.Add(Item("工作", "Mail20", 0, expandable: true, expanded: true));
        tree.Children.Add(Item("收件匣", "MailInbox20", 8, level: 1, current: true));
        tree.Children.Add(Item("專案", "Folder20", 0, level: 1, expandable: true, expanded: true));
        tree.Children.Add(Item("2026 年度計畫", "Folder20", 2, level: 2));
        tree.Children.Add(Item("合約與法務文件（含歷年版本與附件）", "Folder20", 0, level: 2));
        tree.Children.Add(Item("封存", "Archive20", 0, level: 1, expandable: true));
        tree.Children.Add(Item("個人", "Mail20", 0, expandable: true));
        root.Children.Add(Pane(tree, 260));
        Content = root;
    }

    private static NavItem Item(
        string label,
        string icon,
        int count,
        bool current = false,
        bool attention = false,
        bool expandable = false,
        bool expanded = false,
        int level = 0,
        bool dropTarget = false) => new()
        {
            Label = label,
            Icon = icon,
            Count = count,
            IsCurrent = current,
            IsCountAttention = attention,
            IsExpandable = expandable,
            IsExpanded = expanded,
            Level = level,
            IsDropTarget = dropTarget,
            Command = NoOp,
        };
}
