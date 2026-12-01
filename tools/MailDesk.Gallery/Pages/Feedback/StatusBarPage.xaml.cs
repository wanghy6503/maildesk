using MailDesk.DesignSystem.Feedback;

namespace MailDesk.Gallery.Pages.Feedback;

[GalleryPage("feedback-status-bar", "回饋元件", "狀態列與活動面板", Order = 430)]
public partial class StatusBarPage
{
    public StatusBarPage()
    {
        InitializeComponent();
        Busy.Activities = new[]
        {
            new StatusActivity { Description = "正在同步收件匣", AccountName = "工作（wang@example.com）", Progress = 0.4 },
            new StatusActivity { Description = "正在傳送 1 封郵件", AccountName = "個人" },
            new StatusActivity { Description = "正在建立搜尋索引", Progress = 0.85 },
        };
    }
}
