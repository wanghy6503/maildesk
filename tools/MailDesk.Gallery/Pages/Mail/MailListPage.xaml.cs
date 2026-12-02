using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using MailDesk.DesignSystem.Interaction;
using MailDesk.DesignSystem.Mail;
using static MailDesk.Gallery.Pages.Mail.MailPageParts;

namespace MailDesk.Gallery.Pages.Mail;

/// <summary>
/// 郵件清單的組合：篩選條件列、日期群組標頭與啟用虛擬化與容器回收的郵件列。
/// 資料是寫在這裡的假資料，人名虛構、地址都在 example.com。
/// </summary>
[GalleryPage("mail-list", "郵件元件", "郵件清單組合", Order = 303)]
public partial class MailListPage
{
    private static readonly CommandItem[] QuickActions =
    [
        new() { Id = "mail.archive", Label = "封存", Icon = "Archive20" },
        new() { Id = "mail.delete", Label = "刪除", Icon = "Delete20" },
        new() { Id = "mail.toggleStar", Label = "加上星號", Icon = "Star20" },
    ];

    private static readonly (string Name, string Address)[] People =
    [
        ("王小明", "ming.wang@example.com"),
        ("林雅婷", "yating.lin@example.com"),
        ("Christopher Hale", "chris.hale@example.com"),
        ("陳志豪", "zhihao.chen@example.com"),
        ("Mei Tanaka", "mei.tanaka@example.com"),
        ("張惠如", "huiru.chang@example.com"),
        ("系統通知", "noreply@example.com"),
        ("Alexandra Whitfield", "alex.whitfield@example.com"),
    ];

    private static readonly string[] Subjects =
    [
        "第三季營運報告初稿",
        "Re: 下週專案啟動會議的議程",
        "Quarterly planning — draft agenda",
        "您的訂單已出貨",
        "差旅申請已核准",
        "",
        "Weekly sync notes and action items for the design review",
        "關於新版合約條款的確認",
    ];

    private static readonly string?[] Previews =
    [
        "附件是初稿，請在週五前回覆意見，特別是第二章的數字。",
        "我把議程整理在下面，有需要補充的地方請直接回覆。",
        "Here is a rough outline for the planning session next Tuesday.",
        null,
        "您的差旅申請（台北—東京）已由主管核准，請於出發前完成訂票。",
        "照片在附件中，原始檔請到共用資料夾下載。",
        "Attendees: Mei, Chris, Alexandra. Decisions: ship the new list layout.",
        "法務提出了三處修改，請在本週內確認是否接受。",
    ];

    private static readonly (string Group, string Time, string Full)[] Times =
    [
        ("今天", "下午 2:32", "2026年12月1日 下午 2:32"),
        ("今天", "上午 9:05", "2026年12月1日 上午 9:05"),
        ("昨天", "下午 6:40", "2026年11月30日 下午 6:40"),
        ("本週", "週日", "2026年11月29日 上午 11:12"),
        ("上週", "11/24", "2026年11月24日 下午 4:20"),
        ("本月", "11/12", "2026年11月12日 上午 10:00"),
        ("更早：2026年10月", "10/28", "2026年10月28日 下午 3:15"),
    ];

    public MailListPage()
    {
        InitializeComponent();
        NarrowPane.Child = List(380, wide: false);
        WidePane.Child = List(720, wide: true);
    }

    private Border List(double width, bool wide)
    {
        var filters = new FilterBar { Margin = new Thickness(12, 12, 12, 4) };
        AutomationProperties.SetName(filters, "篩選");
        filters.Items.Add(new FilterChip { Content = "全部", IsChecked = true });
        filters.Items.Add(new FilterChip { Content = "未讀", Count = 12 });
        filters.Items.Add(new FilterChip { Content = "星號", Count = 3 });
        filters.Items.Add(new FilterChip { Content = "有附件" });

        var view = new ListCollectionView(Threads(wide).ToList());
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ThreadSample.Group)));

        var list = new ListBox
        {
            Height = 560,
            ItemsSource = view,
            ItemTemplate = (DataTemplate)FindResource("RowTemplate"),
            ItemContainerStyle = (Style)FindResource("Md.Mail.RowContainer"),
            Background = null,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
        };
        list.GroupStyle.Add(new GroupStyle { HeaderTemplate = (DataTemplate)FindResource("GroupHeader") });
        VirtualizingPanel.SetIsVirtualizing(list, true);
        VirtualizingPanel.SetIsVirtualizingWhenGrouping(list, true);
        VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
        ScrollViewer.SetCanContentScroll(list, true);
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(list, "郵件");

        var layout = new DockPanel();
        DockPanel.SetDock(filters, Dock.Top);
        layout.Children.Add(filters);
        layout.Children.Add(list);
        return Pane(layout, width);
    }

    /// <summary>40 個討論串，涵蓋未讀、選取、焦點、待同步、需要處理、草稿、附件、星號、多帳號與沒有主旨的組合。</summary>
    private static IEnumerable<ThreadSample> Threads(bool wide)
    {
        for (int i = 0; i < 40; i++)
        {
            (string name, string address) = People[i % People.Length];
            (string group, string time, string full) = Times[Math.Min(i / 6, Times.Length - 1)];
            bool selected = wide ? i == 2 : i is 1 or 2;
            yield return new ThreadSample
            {
                Group = group,
                Sender = i % 9 == 4 ? $"{name}、林雅婷、陳志豪" : name,
                Address = address,
                AvatarIdentity = Avatar.IdentityFor(address),
                Subject = Subjects[i % Subjects.Length],
                Preview = Previews[i % Previews.Length],
                Time = time,
                TimeFull = full,
                IsUnread = i % 3 == 0,
                ThreadCount = i % 4 == 1 ? (i % 7) + 2 : 1,
                HasAttachment = i % 5 == 0,
                IsStarred = i % 6 == 2,
                IsPendingSync = i % 11 == 3,
                NeedsAttention = i % 13 == 5,
                HasDraft = i % 8 == 6,
                AccountName = i % 2 == 0 ? "工作" : "個人",
                AccountIdentity = i % 2 == 0 ? 1 : 6,
                IsSelected = selected,
                IsLead = i == 2,
                ShowCheckBox = !wide,
                QuickActions = QuickActions,

                // 前導項目以鍵盤焦點呈現；另一列呈現滑過
                Interaction = i == 2 ? InteractionPreview.Focus : i == 4 ? InteractionPreview.Hover : InteractionPreview.None,
            };
        }
    }

    private sealed class ThreadSample
    {
        public required string Group { get; init; }

        public required string Sender { get; init; }

        public required string Address { get; init; }

        public int AvatarIdentity { get; init; }

        public string? Subject { get; init; }

        public string? Preview { get; init; }

        public required string Time { get; init; }

        public required string TimeFull { get; init; }

        public bool IsUnread { get; init; }

        public int ThreadCount { get; init; }

        public bool HasAttachment { get; init; }

        public bool IsStarred { get; init; }

        public bool IsPendingSync { get; init; }

        public bool NeedsAttention { get; init; }

        public bool HasDraft { get; init; }

        public string? AccountName { get; init; }

        public int AccountIdentity { get; init; }

        public bool IsSelected { get; init; }

        public bool IsLead { get; init; }

        public bool ShowCheckBox { get; init; }

        public IReadOnlyList<CommandItem>? QuickActions { get; init; }

        public InteractionPreview Interaction { get; init; }
    }
}
