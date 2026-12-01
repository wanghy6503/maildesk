using MailDesk.DesignSystem.Feedback;

namespace MailDesk.Gallery.Pages.Feedback;

[GalleryPage("feedback-notification-bar", "回饋元件", "通知列", Order = 410)]
public partial class NotificationBarPage
{
    public NotificationBarPage()
    {
        InitializeComponent();

        AllKinds.ItemsSource = new[]
        {
            new NotificationBarItem
            {
                Id = "relogin",
                Kind = NotificationKind.Error,
                Title = "需要重新登入「工作」帳號",
                Message = "密碼已變更或授權已過期，這個帳號暫停同步。重新登入後會繼續同步，已排入的郵件不會遺失。",
                PrimaryActionText = "重新登入",
                SecondaryActionText = "稍後",
            },
            new NotificationBarItem
            {
                Id = "offline",
                Kind = NotificationKind.Warning,
                Title = "目前離線",
                Message = "變更會先保存在這台電腦，連線恢復後送出。",
                PrimaryActionText = "重試連線",
            },
            new NotificationBarItem
            {
                Id = "settings-restored",
                Kind = NotificationKind.Info,
                Title = "設定檔無法讀取，已使用預設值",
                Message = "原本的設定檔已保留為 settings.backup-20261201.json。",
            },
            new NotificationBarItem
            {
                Id = "import-done",
                Kind = NotificationKind.Success,
                Title = "已匯入 2,431 封郵件",
            },
        };

        Overflow.ItemsSource = new[]
        {
            Item("a", NotificationKind.Error, "「個人」帳號的寄件伺服器拒絕連線"),
            Item("b", NotificationKind.Warning, "「工作」帳號的儲存空間剩下 5%"),
            Item("c", NotificationKind.Warning, "有 3 封郵件無法送出"),
            Item("d", NotificationKind.Info, "有新版本可以安裝"),
            Item("e", NotificationKind.Info, "已停用遠端圖片的自動載入"),
        };

        Permanent.ItemsSource = new[]
        {
            new NotificationBarItem
            {
                Id = "sample-data",
                Kind = NotificationKind.Info,
                Title = "正在以範例資料瀏覽",
                Message = "範例資料僅供瀏覽，郵件操作不可用。",
                IsDismissible = false,
            },
        };
    }

    private static NotificationBarItem Item(string id, NotificationKind kind, string title) => new()
    {
        Id = id,
        Kind = kind,
        Title = title,
        PrimaryActionText = "查看",
    };
}
