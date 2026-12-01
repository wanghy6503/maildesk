using System.Windows;
using MailDesk.DesignSystem.Feedback;

namespace MailDesk.Gallery.Pages.Feedback;

[GalleryPage("feedback-dialog", "回饋元件", "確認對話框", Order = 420)]
public partial class DialogPage
{
    public DialogPage()
    {
        InitializeComponent();
        Standard.Content = FeedbackSamples.Backdrop();
        Destructive.Content = FeedbackSamples.Backdrop();
        Long.Content = FeedbackSamples.Backdrop();

        // 對話框需要所在的視窗才能開啟；頁面卸載時主機會自動取消
        Loaded += OnLoaded;

        // 開啟時焦點移到預設按鈕，會讓 Gallery 把頁面捲到該按鈕；預覽頁維持在頂端，截圖才完整
        RequestBringIntoView += (_, e) => e.Handled = true;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        _ = Standard.ShowAsync(new ConfirmationContent("移動 2 個討論串？", "討論串會移到「工作／專案」，並從收件匣移除。", "移到「專案」", "取消"));
        _ = Destructive.ShowAsync(new ConfirmationContent("永久刪除 3 個討論串？", "這些討論串會從伺服器上永久刪除，無法復原。", "永久刪除 3 個討論串", "取消")
        {
            IsDestructive = true,
            DefaultButton = DialogButton.Cancel,
            SecondaryText = "改為封存",
            CheckBoxText = "不再詢問",
        });
        _ = Long.ShowAsync(new ConfirmationContent(
            "關閉前要儲存寄給「2026 年度預算與採購專案小組（含外部顧問）」的草稿嗎？",
            "草稿含有 3 個附件與尚未寄出的回覆。不儲存就關閉時，自上次自動儲存之後的變更會遺失；儲存後可以在「草稿」中繼續編輯。",
            "儲存並關閉",
            "繼續編輯")
        {
            SecondaryText = "不儲存就關閉",
        });
    }
}
