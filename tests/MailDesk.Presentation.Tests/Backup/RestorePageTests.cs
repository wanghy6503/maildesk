using System.Globalization;
using MailDesk.Core.Backup;
using MailDesk.Presentation.Backup;
using MailDesk.Presentation.Feedback;

namespace MailDesk.Presentation.Tests.Backup;

/// <summary>
/// 「還原」頁：檢查與盤點、檢查失敗的就地說明、目標的選擇（目前的設定檔只在沒有使用者資料時提供）、還原的進度與取消、
/// 完成後開啟還原的設定檔，以及還原到目前的設定檔後重新啟動。
/// </summary>
public sealed class RestorePageTests : IDisposable
{
    private BackupHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    [Fact]
    public async Task The_current_profile_is_not_offered_when_it_has_user_data()
    {
        using RestorePageViewModel page = Create();

        await page.LoadAsync();

        Assert.Equal("restore", page.Id);
        Assert.Equal(_harness.Restore.SuggestedFolder, page.NewFolderPath);
        Assert.False(page.IsCurrentProfileAvailable);
        Assert.Equal("目前的設定檔已經有帳號或郵件，只能還原到新的資料夾。", page.CurrentProfileUnavailableText);
        page.TargetCurrentProfile = true;
        Assert.False(page.TargetCurrentProfile);
        Assert.True(page.TargetNewFolder);
    }

    [Fact]
    public async Task The_current_profile_is_offered_while_it_has_no_user_data()
    {
        _harness.Restore.CurrentProfileIsEmpty = true;
        using RestorePageViewModel page = Create();

        await page.LoadAsync();

        Assert.True(page.IsCurrentProfileAvailable);
        Assert.Null(page.CurrentProfileUnavailableText);
        Assert.True(page.TargetNewFolder);
        page.TargetCurrentProfile = true;
        Assert.True(page.TargetCurrentProfile);
        Assert.False(page.TargetNewFolder);
    }

    [Fact]
    public async Task Checking_a_backup_shows_what_will_be_restored_and_the_hold()
    {
        using RestorePageViewModel page = Create();
        await page.LoadAsync();
        Assert.False(page.RestoreCommand.CanExecute(null));

        Task choosing = page.ChooseFileAsync();
        Assert.Equal(["Inspect " + FakeRestoreService.Inspection.FilePath], _harness.Restore.Calls);
        Assert.True(page.IsRunning);
        _harness.Restore.Progress!.Report(new RestoreProgress(RestoreStage.Verifying, 1, 4));
        Assert.Equal(("正在檢查備份檔…（25%）", 25), (page.ProgressText, page.Progress));
        _harness.Restore.FinishInspection(FakeRestoreService.Inspection);
        await choosing;

        Assert.True(page.HasInspection);
        Assert.False(page.IsRunning);
        Assert.Equal("建立於 " + new DateTime(2026, 12, 24, 15, 30, 0).ToString("g", CultureInfo.CurrentCulture) + "，MailDesk 0.1.0", page.CreatedText);
        Assert.Equal("範圍：設定與無法重新下載的資料", page.ScopeText);
        Assert.Equal(["林雅婷（yating.lin@example.com）", "工作（yating@example.org）"], page.Accounts);
        Assert.Equal(
            [
                ("帳號", "2"), ("郵件", "1,234"), ("草稿", "3"), ("待寄", "2（排程中 1、待送出 1）"), ("本機排程", "4"), ("規則", "5"),
                ("範本", "6"), ("聯絡人", "7"), ("本機封存的郵件", "8"), ("缺少的內容檔案", "0"),
            ],
            page.Counts.Select(row => (row.Label, row.Value)));
        Assert.Null(page.MissingContentText);
        Assert.Equal("還原的設定檔會先暫停：不同步、不執行規則、不寄出任何郵件，也不改動伺服器上的郵件，直到你核對之後恢復。未完成的寄送會改為需要處理。", page.HoldText);
        Assert.Equal("備份不含密碼、權杖與金鑰：還原後要重新登入所有帳號、重新輸入 AI 金鑰。", page.SecretsText);
        Assert.True(page.RestoreCommand.CanExecute(null));
    }

    [Fact]
    public async Task Missing_content_in_the_backup_is_pointed_out()
    {
        using RestorePageViewModel page = Create();

        Task choosing = page.ChooseFileAsync();
        _harness.Restore.FinishInspection(FakeRestoreService.Inspection with { MissingContentFiles = 3 });
        await choosing;

        Assert.Equal("建立備份時有 3 個內容檔案找不到，沒有包含在備份中。", page.MissingContentText);
        Assert.Equal(("缺少的內容檔案", "3"), (page.Counts[^1].Label, page.Counts[^1].Value));
    }

    [Theory]
    [InlineData(RestoreFailure.NotABackup, null, "這個檔案不是 MailDesk 的備份檔，或檔案不完整。")]
    [InlineData(RestoreFailure.NewerFormat, null, "這個備份檔由較新版本的 MailDesk 建立，請先更新 MailDesk 再還原。")]
    [InlineData(RestoreFailure.NewerSchema, null, "備份中的郵件資料庫來自較新版本的 MailDesk，請先更新 MailDesk 再還原。")]
    [InlineData(RestoreFailure.Damaged, null, "備份檔已經損毀或被修改，無法還原。")]
    [InlineData(RestoreFailure.Damaged, "mail.db", "備份檔已經損毀或被修改（mail.db 與清單不符），無法還原。")]
    [InlineData(RestoreFailure.Damaged, "content/0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", "備份檔已經損毀或被修改（content/01234567… 與清單不符），無法還原。")]
    [InlineData(RestoreFailure.Unreadable, null, "無法讀取這個檔案。請確認檔案存在、沒有被其他程式使用，而且你有讀取的權限。")]
    public async Task A_backup_that_fails_the_check_is_explained_in_place_and_cannot_be_restored(RestoreFailure failure, string? item, string expected)
    {
        using RestorePageViewModel page = Create();

        Task choosing = page.ChooseFileAsync();
        _harness.Restore.FailInspection(new RestoreException(failure, "The check failed.", item));
        await choosing;

        Assert.Equal(expected, page.InspectionError);
        Assert.False(page.HasInspection);
        Assert.Empty(page.Counts);
        Assert.False(page.RestoreCommand.CanExecute(null));
        Assert.Empty(_harness.Failures);
    }

    [Fact]
    public async Task Choosing_no_file_changes_nothing()
    {
        _harness.Files.BackupFile = null;
        using RestorePageViewModel page = Create();

        await page.ChooseFileAsync();

        Assert.Empty(_harness.Restore.Calls);
        Assert.False(page.IsRunning);
    }

    [Fact]
    public async Task Cancelling_a_check_says_so()
    {
        using RestorePageViewModel page = Create();
        Task choosing = page.ChooseFileAsync();

        page.CancelCommand.Execute(null);
        await choosing;

        Assert.Equal("已取消檢查。", page.InspectionError);
        Assert.False(page.HasInspection);
    }

    [Fact]
    public async Task Restoring_to_a_new_folder_shows_progress_and_offers_to_open_the_restored_profile()
    {
        using RestorePageViewModel page = await InspectedAsync();
        Assert.False(page.OpenRestoredCommand.CanExecute(null));

        Task restoring = page.RestoreAsync();
        Assert.Equal($"RestoreToNewFolder {FakeRestoreService.Inspection.FilePath} -> {_harness.Restore.SuggestedFolder}", _harness.Restore.Calls[^1]);
        _harness.Restore.Progress!.Report(new RestoreProgress(RestoreStage.Extracting, 1024 * 1024, 4 * 1024 * 1024));
        Assert.Equal(("正在寫入還原的檔案…（1 MB / 4 MB）", 25, false), (page.ProgressText, page.Progress, page.IsProgressIndeterminate));
        _harness.Restore.Progress.Report(new RestoreProgress(RestoreStage.Migrating, 0, 0));
        Assert.Equal(("正在更新郵件資料庫…", true), (page.ProgressText, page.IsProgressIndeterminate));
        _harness.Restore.Progress.Report(new RestoreProgress(RestoreStage.Preparing, 0, 0));
        Assert.Equal("正在檢查還原的資料…", page.ProgressText);
        string restored = _harness.Restore.SuggestedFolder;
        _harness.Restore.SuggestedFolder = restored + "-2";
        _harness.Restore.FinishRestore(new RestoredProfile(restored));
        await restoring;

        Assert.False(page.IsRunning);
        Assert.Equal($"已還原到「{restored}」。開啟之後先核對待寄與未完成的郵件操作，再恢復同步。", page.ResultText);
        Assert.Equal(restored, page.RestoredFolder);
        Assert.Equal(restored + "-2", page.NewFolderPath);
        Assert.True(page.OpenRestoredCommand.CanExecute(null));

        page.OpenRestoredCommand.Execute(null);
        Assert.Equal([restored], _harness.Launcher.Opened);
        Assert.Null(page.ErrorText);

        _harness.Launcher.Succeeds = false;
        page.OpenRestoredCommand.Execute(null);
        Assert.Equal("無法啟動另一個 MailDesk。", page.ErrorText);
    }

    [Fact]
    public async Task A_folder_that_cannot_be_used_is_explained_before_anything_is_written()
    {
        using RestorePageViewModel page = await InspectedAsync();
        _harness.Files.Folder = @"D:\Occupied";
        _harness.Restore.TargetProblems[@"D:\Occupied"] = RestoreFailure.TargetNotEmpty;

        page.ChangeFolderCommand.Execute(null);

        Assert.Equal(["BackupFile", "Folder " + _harness.Restore.SuggestedFolder], _harness.Files.Calls);
        Assert.Equal(@"D:\Occupied", page.NewFolderPath);
        Assert.Equal("目標資料夾已經有檔案，請選擇一個新的或空的資料夾。", page.TargetError);
        await page.RestoreAsync();
        Assert.DoesNotContain(_harness.Restore.Calls, call => call.StartsWith("RestoreToNewFolder", StringComparison.Ordinal));
        Assert.False(page.IsRunning);

        _harness.Files.Folder = @"D:\Empty";
        page.ChangeFolderCommand.Execute(null);
        Assert.Null(page.TargetError);
    }

    [Theory]
    [InlineData(RestoreFailure.Damaged, "備份檔已經損毀或被修改，無法還原。")]
    [InlineData(RestoreFailure.AccessDenied, "沒有寫入目標資料夾的權限。")]
    [InlineData(RestoreFailure.DiskFull, "磁碟空間不足，還原沒有完成；已移除寫入的檔案。")]
    [InlineData(RestoreFailure.MigrationFailed, "備份中的郵件資料庫無法更新到目前的版本，還原沒有完成；已移除寫入的檔案。")]
    [InlineData(RestoreFailure.Failed, "還原沒有完成，已移除寫入的檔案；詳細的原因記錄在日誌中。")]
    public async Task A_failed_restore_is_explained_in_place(RestoreFailure failure, string expected)
    {
        using RestorePageViewModel page = await InspectedAsync();

        Task restoring = page.RestoreAsync();
        _harness.Restore.FailRestore(new RestoreException(failure, "The restore failed."));
        await restoring;

        Assert.Equal(expected, page.ErrorText);
        Assert.Null(page.ResultText);
        Assert.Null(page.RestoredFolder);
        Assert.False(page.IsRunning);
    }

    [Fact]
    public async Task Cancelling_a_restore_says_nothing_was_left_behind()
    {
        using RestorePageViewModel page = await InspectedAsync();
        Task restoring = page.RestoreAsync();

        page.CancelCommand.Execute(null);
        await restoring;

        Assert.True(_harness.Restore.Token.IsCancellationRequested);
        Assert.Equal("已取消，沒有留下任何檔案。", page.ResultText);
        Assert.Null(page.RestoredFolder);
    }

    [Fact]
    public async Task Restoring_into_the_current_profile_asks_first_and_restarts_after_staging()
    {
        _harness.Restore.CurrentProfileIsEmpty = true;
        using RestorePageViewModel page = await InspectedAsync();
        page.TargetCurrentProfile = true;

        Task declined = page.RestoreAsync();
        ConfirmationDialog dialog = _harness.Dialogs.Shown.Single().Dialog;
        Assert.Equal(("還原到目前的設定檔並重新啟動？", "還原並重新啟動", true), (dialog.Title, dialog.PrimaryText, dialog.IsDestructive));
        _harness.Answer(ConfirmationChoice.Cancel);
        await declined;
        Assert.DoesNotContain(_harness.Restore.Calls, call => call.StartsWith("RestoreIntoCurrentProfile", StringComparison.Ordinal));

        Task restoring = page.RestoreAsync();
        _harness.Answer(ConfirmationChoice.Primary);
        Assert.Equal("RestoreIntoCurrentProfile " + FakeRestoreService.Inspection.FilePath, _harness.Restore.Calls[^1]);
        Assert.Equal(0, _harness.Restart.Restarts);
        _harness.Restore.FinishStaging();
        await restoring;

        Assert.Equal(1, _harness.Restart.Restarts);
        Assert.Equal("還原已準備好，MailDesk 正在重新啟動…", page.ResultText);
        Assert.DoesNotContain("DiscardPendingRestore", _harness.Restore.Calls);
    }

    [Fact]
    public async Task A_restart_that_fails_discards_the_staged_restore()
    {
        _harness.Restore.CurrentProfileIsEmpty = true;
        _harness.Restart.Succeeds = false;
        using RestorePageViewModel page = await InspectedAsync();
        page.TargetCurrentProfile = true;

        Task restoring = page.RestoreAsync();
        _harness.Answer(ConfirmationChoice.Primary);
        _harness.Restore.FinishStaging();
        await restoring;

        Assert.Equal("DiscardPendingRestore", _harness.Restore.Calls[^1]);
        Assert.Equal("無法重新啟動 MailDesk，還原已取消；目前的設定檔沒有改變。", page.ErrorText);
        Assert.Null(page.ResultText);
    }

    [Fact]
    public async Task Without_a_restart_the_user_is_told_to_reopen_MailDesk()
    {
        _harness.Dispose();
        _harness = new BackupHarness(withRestart: false);
        _harness.Restore.CurrentProfileIsEmpty = true;
        using RestorePageViewModel page = await InspectedAsync();
        page.TargetCurrentProfile = true;

        Task restoring = page.RestoreAsync();
        _harness.Answer(ConfirmationChoice.Primary);
        _harness.Restore.FinishStaging();
        await restoring;

        Assert.Equal("還原已準備好。關閉 MailDesk 再重新開啟，就會換入還原的資料。", page.ResultText);
    }

    [Fact]
    public async Task A_current_profile_that_gained_data_is_explained_and_no_longer_offered()
    {
        _harness.Restore.CurrentProfileIsEmpty = true;
        using RestorePageViewModel page = await InspectedAsync();
        page.TargetCurrentProfile = true;

        Task restoring = page.RestoreAsync();
        _harness.Answer(ConfirmationChoice.Primary);
        _harness.Restore.CurrentProfileIsEmpty = false;
        _harness.Restore.FailStaging(new RestoreException(RestoreFailure.CurrentProfileNotEmpty, "The profile has data."));
        await restoring;

        Assert.Equal("目前的設定檔已經有帳號或郵件，只能還原到新的資料夾。", page.ErrorText);
        Assert.Equal(0, _harness.Restart.Restarts);
        Assert.False(page.IsCurrentProfileAvailable);
        Assert.True(page.TargetNewFolder);
    }

    [Fact]
    public async Task Leaving_while_restoring_asks_first_and_cancels_only_when_confirmed()
    {
        using RestorePageViewModel page = await InspectedAsync();
        Task restoring = page.RestoreAsync();

        Task<bool> stay = page.ConfirmLeaveAsync();
        _harness.Answer(ConfirmationChoice.Cancel);
        Assert.False(await stay);
        Assert.False(_harness.Restore.Token.IsCancellationRequested);

        Task<bool> leave = page.ConfirmLeaveAsync();
        ConfirmationDialog dialog = _harness.Dialogs.Shown[^1].Dialog;
        Assert.Equal(("要取消還原嗎？", "取消並離開"), (dialog.Title, dialog.PrimaryText));
        _harness.Answer(ConfirmationChoice.Primary);
        Assert.True(await leave);
        await restoring;
        Assert.True(_harness.Restore.Token.IsCancellationRequested);
    }

    private RestorePageViewModel Create() => new(_harness.RestoreServices, _harness.Context);

    private async Task<RestorePageViewModel> InspectedAsync()
    {
        RestorePageViewModel page = Create();
        await page.LoadAsync();
        Task choosing = page.ChooseFileAsync();
        _harness.Restore.FinishInspection(FakeRestoreService.Inspection);
        await choosing;
        return page;
    }
}
