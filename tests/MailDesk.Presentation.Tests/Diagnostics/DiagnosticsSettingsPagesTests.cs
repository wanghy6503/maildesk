using MailDesk.Core.Diagnostics;
using MailDesk.Presentation.Backup;
using MailDesk.Presentation.Diagnostics;
using MailDesk.Presentation.Restore;
using MailDesk.Presentation.Settings.Center;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Diagnostics;

public sealed class DiagnosticsSettingsPagesTests
{
    [Fact]
    public void The_page_is_the_fifth_of_data_and_maintenance_with_three_searchable_items()
    {
        using CultureScope culture = CultureScope.Chinese();
        SettingsCenterPageDescriptor page = DiagnosticsSettingsPages.Diagnostics;

        Assert.Equal(("diagnostics", SettingsCategory.DataAndMaintenance, 500, "診斷"), (page.Id, page.Category, page.Order, page.Title()));
        IReadOnlyList<SettingsSearchEntry> entries = page.SearchEntries();
        Assert.Equal(["healthCheck", "export", "verboseLogging"], entries.Select(entry => entry.ItemId));
        Assert.Equal(["健康檢查", "匯出診斷資訊", "詳細記錄"], entries.Select(entry => entry.Title));
        Assert.Contains("WebView2", entries[0].Keywords);
        Assert.Contains("偵錯", entries[2].Keywords);
    }

    [Fact]
    public void The_search_entries_are_translated()
    {
        using CultureScope culture = CultureScope.English();

        Assert.Equal("Diagnostics", DiagnosticsSettingsPages.Diagnostics.Title());
        Assert.Equal(["Health check", "Export diagnostics", "Verbose logging"], DiagnosticsSettingsPages.Diagnostics.SearchEntries().Select(entry => entry.Title));
    }

    [Theory]
    [InlineData(HealthAction.RebuildSearchIndex, "storage", "rebuildIndex")]
    [InlineData(HealthAction.FreeDiskSpace, "storage", null)]
    [InlineData(HealthAction.ReviewAccount, "accounts", null)]
    [InlineData(HealthAction.SignInAgain, "accounts", null)]
    public void Actions_on_pages_of_later_work_use_the_agreed_identifiers(HealthAction action, string page, string? item)
    {
        Assert.Equal(new HealthActionTarget(page, item), HealthActionTargets.For(action));
    }

    [Fact]
    public void Actions_on_existing_pages_use_their_identifiers()
    {
        Assert.Equal(new HealthActionTarget(RestoreReviewPageViewModel.PageId, null), HealthActionTargets.For(HealthAction.ReviewRestore));
        Assert.Equal(new HealthActionTarget(BackupSettingsPages.RestorePageId, BackupSettingsPages.FileItem), HealthActionTargets.For(HealthAction.RestoreFromBackup));
        Assert.Null(HealthActionTargets.For(HealthAction.None));
    }
}
