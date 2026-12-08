using MailDesk.Core.Backup;
using MailDesk.Core.Restore;
using MailDesk.Presentation.Backup;
using MailDesk.Presentation.Feedback;

namespace MailDesk.Presentation.Tests.Backup;

/// <summary>「備份」頁：說明文字、兩種範圍的估計、建立的進度與取消、失敗的就地說明，以及離開時的詢問。</summary>
public sealed class BackupPageTests : IDisposable
{
    private readonly BackupHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    [Fact]
    public async Task The_page_explains_what_a_backup_contains_and_estimates_both_scopes()
    {
        using BackupPageViewModel page = Create();

        await page.LoadAsync();

        Assert.Equal("backup", page.Id);
        Assert.Equal("這不是伺服器上信箱的完整備份：只包含這台電腦上的資料。", page.NotMailboxText);
        Assert.Equal("備份檔沒有加密，包含郵件內容（草稿、待寄、本機封存；完整快照時包含所有已下載的郵件），請存放在安全的位置。", page.UnencryptedText);
        Assert.Equal("備份不含密碼、權杖與金鑰：還原後要重新登入所有帳號、重新輸入 AI 金鑰。", page.SecretsText);
        Assert.Equal("日誌、暫存檔、衍生內容與 AI 結果快取都不包含。帳號同步的通訊錄（伺服器上已有）與還沒送出的聯絡人修改也不包含：還原並重新登入後，通訊錄會重新同步。", page.ExcludedText);
        Assert.Equal("設定、郵件資料庫的快照，以及草稿、待寄與本機封存的內容。", page.UserDataDescription);
        Assert.Equal("約 4 MB，9 個內容檔案", page.UserDataSize);
        Assert.Equal("約 504 MB，129 個內容檔案", page.FullSnapshotSize);
        Assert.Null(page.EstimateStatusText);
        Assert.True(page.IsUserData);
        Assert.Equal(
            [("帳號", "2"), ("郵件", "1,234"), ("草稿", "3"), ("待寄", "2"), ("本機排程", "4"), ("規則", "5"), ("範本", "6"), ("聯絡人", "7"), ("本機封存的郵件", "8")],
            page.Counts.Select(row => (row.Label, row.Value)));
    }

    [Fact]
    public async Task A_failed_estimate_is_explained_and_the_backup_can_still_be_created()
    {
        _harness.Backup.Estimating = _ => Task.FromException<BackupEstimate>(new IOException("disk"));
        using BackupPageViewModel page = Create();

        await page.LoadAsync();

        Assert.Equal("無法估計大小；仍然可以建立備份。", page.EstimateStatusText);
        Assert.Null(page.UserDataSize);
        Assert.Empty(page.Counts);
        Assert.IsType<IOException>(Assert.Single(_harness.Failures));
        Assert.True(page.CreateCommand.CanExecute(null));
    }

    [Fact]
    public async Task The_size_is_shown_as_being_estimated_until_the_estimate_arrives()
    {
        var estimate = new TaskCompletionSource<BackupEstimate>();
        _harness.Backup.Estimating = _ => estimate.Task;
        using BackupPageViewModel page = Create();

        Task loading = page.LoadAsync();
        Assert.Equal("正在估計大小…", page.EstimateStatusText);
        estimate.SetResult(FakeBackupService.Estimate);
        await loading;

        Assert.Null(page.EstimateStatusText);
    }

    [Fact]
    public async Task Choosing_no_location_does_not_start_a_backup()
    {
        _harness.Files.Destination = null;
        using BackupPageViewModel page = Create();

        await page.CreateAsync();

        Assert.Equal(["Destination MailDesk-backup-20261224-1530.mdbackup"], _harness.Files.Calls);
        Assert.Empty(_harness.Backup.Created);
        Assert.False(page.IsRunning);
    }

    [Fact]
    public async Task Creating_a_backup_of_the_chosen_scope_shows_its_progress_and_result()
    {
        using BackupPageViewModel page = Create();
        page.IsFullSnapshot = true;

        Task creating = page.CreateAsync();

        Assert.Equal([(BackupScope.FullSnapshot, @"D:\Backups\MailDesk-backup-20261224-1530.mdbackup")], _harness.Backup.Created);
        Assert.True(page.IsRunning);
        Assert.False(page.CreateCommand.CanExecute(null));
        Assert.True(page.CancelCommand.CanExecute(null));
        Assert.Equal("正在取得郵件資料庫的快照…（0%）", page.ProgressText);

        // 進行中不能改變範圍
        page.IsUserData = true;
        Assert.Equal(BackupScope.FullSnapshot, page.SelectedScope);

        _harness.Backup.Progress!.Report(new BackupProgress(BackupStage.Snapshot, 300, 1000));
        Assert.Equal(("正在取得郵件資料庫的快照…（30%）", 30), (page.ProgressText, page.Progress));
        _harness.Backup.Progress.Report(new BackupProgress(BackupStage.Writing, 512 * 1024, 2 * 1024 * 1024));
        Assert.Equal(("正在寫入備份檔…（512 KB / 2 MB）", 25), (page.ProgressText, page.Progress));
        _harness.Backup.Progress.Report(new BackupProgress(BackupStage.Verifying, 9, 10));
        Assert.Equal(("正在驗證備份檔…（90%）", 90), (page.ProgressText, page.Progress));

        _harness.Backup.Finish(new BackupResult(@"D:\Backups\MailDesk-backup-20261224-1530.mdbackup", 3 * 1024 * 1024, BackupScope.FullSnapshot, 129, 0));
        await creating;

        Assert.False(page.IsRunning);
        Assert.Null(page.ProgressText);
        Assert.Equal(@"已建立備份：D:\Backups\MailDesk-backup-20261224-1530.mdbackup（3 MB）", page.ResultText);
        Assert.Null(page.MissingText);
        Assert.Null(page.ErrorText);

        // 結束之後才送達的進度不再顯示
        _harness.Backup.Progress.Report(new BackupProgress(BackupStage.Verifying, 10, 10));
        Assert.Null(page.ProgressText);
    }

    [Fact]
    public async Task Missing_content_files_are_explained_with_the_result()
    {
        using BackupPageViewModel page = Create();

        Task creating = page.CreateAsync();
        _harness.Backup.Finish(new BackupResult(@"D:\Backups\b.mdbackup", 1024, BackupScope.UserData, 7, 2));
        await creating;

        Assert.Equal("有 2 個內容檔案找不到或已經損毀，沒有包含在備份中。", page.MissingText);
    }

    [Fact]
    public async Task Cancelling_stops_the_backup_and_says_nothing_was_left_behind()
    {
        using BackupPageViewModel page = Create();
        Task creating = page.CreateAsync();

        page.CancelCommand.Execute(null);
        await creating;

        Assert.True(_harness.Backup.Token.IsCancellationRequested);
        Assert.False(page.IsRunning);
        Assert.Equal("已取消，沒有留下任何檔案。", page.ResultText);
        Assert.Null(page.ErrorText);
    }

    [Theory]
    [InlineData(BackupFailure.AccessDenied, "沒有寫入這個位置的權限，請選擇其他位置。")]
    [InlineData(BackupFailure.DiskFull, "磁碟空間不足，備份沒有完成。")]
    [InlineData(BackupFailure.VerificationFailed, "寫好的備份檔沒有通過驗證（可能是儲存裝置的問題），已經刪除。請換一個位置再試一次。")]
    [InlineData(BackupFailure.Failed, "備份沒有完成，詳細的原因記錄在日誌中。")]
    public async Task A_failed_backup_is_explained_in_place(BackupFailure failure, string expected)
    {
        using BackupPageViewModel page = Create();

        Task creating = page.CreateAsync();
        _harness.Backup.Fail(new BackupException(failure, "The backup failed."));
        await creating;

        Assert.Equal(expected, page.ErrorText);
        Assert.Null(page.ResultText);
        Assert.False(page.IsRunning);
        Assert.Empty(_harness.Failures);
    }

    [Fact]
    public async Task An_unexpected_failure_is_reported_and_explained_in_place()
    {
        using BackupPageViewModel page = Create();
        var failure = new InvalidOperationException("broken");

        Task creating = page.CreateAsync();
        _harness.Backup.Fail(failure);
        await creating;

        Assert.Equal("備份沒有完成，詳細的原因記錄在日誌中。", page.ErrorText);
        Assert.Same(failure, Assert.Single(_harness.Failures));
    }

    [Fact]
    public async Task Leaving_while_a_backup_runs_asks_first_and_cancels_it_only_when_confirmed()
    {
        using BackupPageViewModel page = Create();
        Assert.True(await page.ConfirmLeaveAsync());
        Task creating = page.CreateAsync();

        Task<bool> stay = page.ConfirmLeaveAsync();
        ConfirmationDialog dialog = _harness.Dialogs.Shown.Single().Dialog;
        Assert.Equal(("要取消備份嗎？", "取消備份並離開", "繼續備份", true), (dialog.Title, dialog.PrimaryText, dialog.CancelText, dialog.IsDestructive));
        _harness.Answer(ConfirmationChoice.Cancel);
        Assert.False(await stay);
        Assert.True(page.IsRunning);
        Assert.False(_harness.Backup.Token.IsCancellationRequested);

        Task<bool> leave = page.ConfirmLeaveAsync();
        _harness.Answer(ConfirmationChoice.Primary);
        Assert.True(await leave);
        await creating;
        Assert.True(_harness.Backup.Token.IsCancellationRequested);
    }

    [Fact]
    public async Task Disposing_the_page_cancels_a_running_backup()
    {
        BackupPageViewModel page = Create();
        Task creating = page.CreateAsync();

        page.Dispose();
        await creating;

        Assert.True(_harness.Backup.Token.IsCancellationRequested);
        Assert.Null(page.ResultText);
    }

    [Fact]
    public async Task Closing_the_settings_center_cancels_a_running_backup()
    {
        using BackupPageViewModel page = Create();
        Task creating = page.CreateAsync();

        await _harness.Lifetime.CancelAsync();
        await creating;

        Assert.True(_harness.Backup.Token.IsCancellationRequested);
        Assert.False(page.IsRunning);
    }

    private BackupPageViewModel Create() => new(_harness.BackupServices, _harness.Context);
}
