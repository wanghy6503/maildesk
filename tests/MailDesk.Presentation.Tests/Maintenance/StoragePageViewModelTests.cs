using MailDesk.Core.Maintenance;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Maintenance;
using MailDesk.Presentation.Settings.Center;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Maintenance;

/// <summary>
/// 「儲存空間」頁：登錄的資料、用量的各列、清除前的確認與清除後重新計算、清除的失敗，以及全文索引重建的進度、取消與狀態。
/// </summary>
public sealed class StoragePageViewModelTests : IDisposable
{
    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly FakeStorageMaintenance _storage = new();
    private readonly FakeSearchIndexRebuild _rebuild = new();
    private readonly RecordingConfirmationPresenter _dialogs = new();
    private readonly List<Exception> _failures = [];
    private readonly StoragePageViewModel _page;

    public StoragePageViewModelTests()
    {
        var confirmations = new ConfirmationService(_dialogs);
        var context = new SettingsCenterPageContext(() => confirmations, (_, _) => { }, CancellationToken.None);
        _page = new StoragePageViewModel(new StoragePageServices(_storage, _rebuild, new InlineSynchronizationContext()) { ReportFailure = _failures.Add }, context);
    }

    public void Dispose()
    {
        _page.Dispose();
        _culture.Dispose();
    }

    [Fact]
    public void The_page_is_the_fourth_page_of_data_and_maintenance_and_every_action_can_be_searched()
    {
        SettingsCenterPageDescriptor descriptor = StorageSettingsPages.Storage;

        Assert.Equal(("storage", SettingsCategory.DataAndMaintenance, 400), (descriptor.Id, descriptor.Category, descriptor.Order));
        Assert.Equal("儲存空間", descriptor.Title());
        Assert.Equal(["usage", "clearDerived", "clearAi", "clearMail", "rebuildIndex"], descriptor.SearchEntries().Select(entry => entry.ItemId));
        Assert.Contains("離線", descriptor.SearchEntries().Single(entry => entry.ItemId == "clearMail").Keywords);
        Assert.Equal("storage", _page.Id);
    }

    [Fact]
    public async Task The_usage_lists_the_database_with_its_parts_and_each_content_category_with_the_total()
    {
        await _page.LoadAsync();

        Assert.Null(_page.UsageStatusText);
        Assert.Equal(
            [
                ("郵件資料庫", "10 MB", false),
                ("其中全文索引", "2 MB", true),
                ("其中 AI 結果快取", "3 KB", true),
                ("可重新下載的郵件內文與附件", "5 MB（40 個檔案）", false),
                ("衍生內容（台灣繁體顯示的轉換結果）", "2 KB（3 個檔案）", false),
                ("使用者資料（草稿、待寄、本機封存、簽名與範本；不可清除）", "1 MB（2 個檔案）", false),
                ("等待清理（下次啟動時刪除）", "512 位元組（1 個檔案）", false),
                ("合計", "16 MB", false),
            ],
            _page.UsageRows.Select(row => (row.Label, row.Value, row.IsPart)));
    }

    [Fact]
    public async Task Without_page_statistics_the_search_index_is_shown_as_part_of_the_database()
    {
        _storage.Usage = _storage.Usage with { SearchIndexBytes = null };

        await _page.LoadAsync();

        Assert.Equal("包含在郵件資料庫中", _page.UsageRows.Single(row => row.Label == "其中全文索引").Value);
    }

    [Fact]
    public async Task Clearing_downloaded_mail_explains_the_offline_impact_first_and_measures_again_afterwards()
    {
        await _page.LoadAsync();

        Task cancelled = _page.ClearMailCommand.ExecuteAsync(null);
        ConfirmationDialog dialog = _dialogs.Shown[0].Dialog;
        Assert.Equal("清除已下載的郵件內容？", dialog.Title);
        Assert.Contains("離線時無法閱讀", dialog.Message, StringComparison.Ordinal);
        Assert.Equal(ConfirmationChoice.Cancel, dialog.DefaultChoice);
        _dialogs.Shown[0].Result.SetResult(ConfirmationResult.Cancelled);
        await cancelled;
        Assert.Empty(_storage.Cleared);

        Task confirmed = _page.ClearMailCommand.ExecuteAsync(null);
        _dialogs.Shown[1].Result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        await confirmed;

        Assert.Equal([CacheKind.DownloadedMail], _storage.Cleared);
        Assert.Equal("已把 12 封郵件標回未下載，釋放 4 MB。本次執行中下載的內容在下次啟動時釋放。", _page.ClearStatusText);
        Assert.Equal(2, _storage.Measures);
        Assert.False(_page.IsClearing);
    }

    [Theory]
    [InlineData(CacheKind.DerivedContent, "清除衍生內容？", "重新轉換")]
    [InlineData(CacheKind.AiResults, "清除 AI 結果快取？", "產生費用")]
    public async Task Each_clear_asks_with_its_own_impact_and_clears_only_its_kind(CacheKind kind, string title, string impact)
    {
        Task clearing = kind == CacheKind.DerivedContent ? _page.ClearDerivedCommand.ExecuteAsync(null) : _page.ClearAiCommand.ExecuteAsync(null);
        Assert.Equal(title, _dialogs.Shown[0].Dialog.Title);
        Assert.Contains(impact, _dialogs.Shown[0].Dialog.Message, StringComparison.Ordinal);
        _dialogs.Shown[0].Result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        await clearing;

        Assert.Equal([kind], _storage.Cleared);
        Assert.Equal("已清除 12 個項目，釋放 4 MB。", _page.ClearStatusText);
    }

    [Fact]
    public async Task A_failed_clear_is_explained_on_the_page_and_reported()
    {
        _storage.ClearFailure = new IOException("The disk is busy.");

        Task clearing = _page.ClearDerivedCommand.ExecuteAsync(null);
        _dialogs.Shown[0].Result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        await clearing;

        Assert.Equal("清除時發生錯誤，請再試一次。", _page.ClearErrorText);
        Assert.Null(_page.ClearStatusText);
        Assert.Same(_storage.ClearFailure, Assert.Single(_failures));
    }

    [Fact]
    public async Task Rebuilding_shows_progress_can_be_cancelled_and_then_needs_a_rebuild()
    {
        Task starting = _page.RebuildCommand.ExecuteAsync(null);
        Assert.Contains("暫時搜尋不到", _dialogs.Shown[0].Dialog.Message, StringComparison.Ordinal);
        _dialogs.Shown[0].Result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        await starting;

        Assert.Equal(1, _rebuild.Starts);
        Assert.True(_page.IsRebuilding);
        Assert.False(_page.RebuildCommand.CanExecute(null));
        Assert.True(_page.CancelRebuildCommand.CanExecute(null));
        Assert.Equal("正在準備重建…", _page.RebuildStatusText);

        _rebuild.Set(new SearchIndexRebuildStatus(SearchIndexRebuildState.Rebuilding, 250, 1000));
        Assert.Equal(25, _page.RebuildPercent);
        Assert.Equal("已重建 250 / 1,000 封郵件", _page.RebuildStatusText);

        _page.CancelRebuildCommand.Execute(null);
        Assert.Equal(1, _rebuild.Cancels);
        Assert.False(_page.IsRebuilding);
        Assert.True(_page.RebuildCommand.CanExecute(null));
        Assert.Equal("重建沒有完成，索引只有一部分：請再重建一次，或重新啟動 MailDesk（啟動後會在背景補上）。", _page.RebuildStatusText);
    }

    [Fact]
    public async Task A_rebuild_that_finishes_says_so_and_a_page_opened_during_a_rebuild_shows_its_progress()
    {
        Task starting = _page.RebuildCommand.ExecuteAsync(null);
        _dialogs.Shown[0].Result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        await starting;
        _rebuild.Set(new SearchIndexRebuildStatus(SearchIndexRebuildState.Idle, 1000, 1000));
        Assert.Equal("全文索引已重建。", _page.RebuildStatusText);

        _rebuild.Set(new SearchIndexRebuildStatus(SearchIndexRebuildState.Rebuilding, 10, 40));
        using var reopened = new StoragePageViewModel(
            new StoragePageServices(_storage, _rebuild, new InlineSynchronizationContext()),
            new SettingsCenterPageContext(() => null, (_, _) => { }, CancellationToken.None));
        Assert.True(reopened.IsRebuilding);
        Assert.Equal("已重建 10 / 40 封郵件", reopened.RebuildStatusText);
        Assert.True(await reopened.ConfirmLeaveAsync());
    }
}
