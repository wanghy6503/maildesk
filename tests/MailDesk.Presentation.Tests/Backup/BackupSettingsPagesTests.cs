using MailDesk.Core.Backup;
using MailDesk.Presentation.Backup;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Settings.Center;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Backup;

/// <summary>兩個頁面在設定中心的登錄（分類、順序、可以搜尋的項目與頁面上相同的文字），以及啟動時換入還原資料的通知。</summary>
public sealed class BackupSettingsPagesTests : IDisposable
{
    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly BackupHarness _harness = new();

    public void Dispose()
    {
        _harness.Dispose();
        _culture.Dispose();
    }

    [Fact]
    public void Both_pages_are_in_data_and_maintenance_with_the_backup_page_first()
    {
        Assert.Equal(("backup", SettingsCategory.DataAndMaintenance, 100, "備份"), (BackupSettingsPages.Backup.Id, BackupSettingsPages.Backup.Category, BackupSettingsPages.Backup.Order, BackupSettingsPages.Backup.Title()));
        Assert.Equal(("restore", SettingsCategory.DataAndMaintenance, 200, "還原"), (BackupSettingsPages.Restore.Id, BackupSettingsPages.Restore.Category, BackupSettingsPages.Restore.Order, BackupSettingsPages.Restore.Title()));
    }

    [Fact]
    public void The_searchable_items_use_the_titles_and_descriptions_shown_on_the_pages()
    {
        using var backup = new BackupPageViewModel(_harness.BackupServices, _harness.Context);
        using var restore = new RestorePageViewModel(_harness.RestoreServices, _harness.Context);

        Assert.Equal(
            [
                (BackupSettingsPages.ScopeItem, backup.ScopeLabel, backup.ScopeDescription),
                (BackupSettingsPages.CreateItem, backup.CreateTitle, backup.CreateDescription),
            ],
            BackupSettingsPages.Backup.SearchEntries().Select(entry => (entry.ItemId, entry.Title, entry.Description)));
        Assert.Equal(
            [
                (BackupSettingsPages.FileItem, restore.FileTitle, restore.FileDescription),
                (BackupSettingsPages.TargetItem, restore.TargetTitle, restore.TargetDescription),
            ],
            BackupSettingsPages.Restore.SearchEntries().Select(entry => (entry.ItemId, entry.Title, entry.Description)));
        Assert.Contains("新電腦", BackupSettingsPages.Backup.SearchEntries()[1].Keywords);
        Assert.Contains("匯入", BackupSettingsPages.Restore.SearchEntries()[0].Keywords);
    }

    [Fact]
    public void A_swapped_in_restore_tells_where_the_original_files_are()
    {
        Notification notification = RestoreSwapNotices.Create(new RestoreSwapOutcome(RestoreSwapStatus.Applied, "before-restore-20261224-1530"))!;

        Assert.Equal(RestoreSwapNotices.NotificationId, notification.Id);
        Assert.Equal(NotificationSeverity.Success, notification.Severity);
        Assert.Equal("已還原備份", notification.Title);
        Assert.Equal("這個設定檔已換成備份的資料，原有的檔案保留在設定檔中的「before-restore-20261224-1530」資料夾。", notification.Message);
    }

    [Fact]
    public void A_swap_that_was_rolled_back_asks_to_restore_again()
    {
        Notification notification = RestoreSwapNotices.Create(new RestoreSwapOutcome(RestoreSwapStatus.RolledBack, null))!;

        Assert.Equal(NotificationSeverity.Error, notification.Severity);
        Assert.Equal("無法換入還原的資料", notification.Title);
        Assert.Equal("換入途中發生錯誤，已恢復原有的檔案，MailDesk 以原本的資料啟動。請再還原一次。", notification.Message);
    }

    [Fact]
    public void A_swap_refused_because_the_profile_gained_data_says_why()
    {
        Notification notification = RestoreSwapNotices.Create(new RestoreSwapOutcome(RestoreSwapStatus.Refused, null))!;

        Assert.Equal(NotificationSeverity.Warning, notification.Severity);
        Assert.Equal("沒有換入還原的資料", notification.Title);
        Assert.Equal("這個設定檔在還原準備好之後有了帳號、草稿或待寄，為了不把它們移開，這次沒有換入。要使用備份的資料，請還原到新的資料夾。", notification.Message);
    }

    [Theory]
    [InlineData(RestoreSwapStatus.None)]
    [InlineData(RestoreSwapStatus.Discarded)]
    public void Nothing_is_announced_when_nothing_was_swapped_in(RestoreSwapStatus status)
    {
        Assert.Null(RestoreSwapNotices.Create(new RestoreSwapOutcome(status, null)));
    }

    [Fact]
    public void The_english_texts_are_complete()
    {
        using CultureScope english = CultureScope.English();

        Assert.Equal("Back up", BackupSettingsPages.Backup.Title());
        Assert.Equal("Restore", BackupSettingsPages.Restore.Title());
        Assert.Equal("{0} ({1})", BackupStrings.Get("Count.OutboxDetail"));
        Assert.Equal("MailDesk backups (*.mdbackup)|*.mdbackup|All files (*.*)|*.*", BackupStrings.Get("Dialog.Filter"));
    }
}
