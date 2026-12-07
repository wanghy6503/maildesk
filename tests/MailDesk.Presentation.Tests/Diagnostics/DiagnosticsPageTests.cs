using System.Globalization;
using MailDesk.Core.Accounts;
using MailDesk.Core.Diagnostics;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Accounts.Settings;
using MailDesk.Presentation.Diagnostics;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Diagnostics;

/// <summary>「診斷」頁：健康檢查的結果與動作、手動檢查、匯出前的清單與匯出、詳細記錄的開關與剩餘時間。</summary>
public sealed class DiagnosticsPageTests : IDisposable
{
    private static readonly DateTimeOffset CompletedAt = new(2026, 12, 24, 7, 0, 0, TimeSpan.Zero);

    private readonly DiagnosticsHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    [Fact]
    public async Task Without_any_check_the_page_says_so_and_lists_what_an_export_contains()
    {
        using DiagnosticsPageViewModel page = _harness.Create();

        await page.LoadAsync();

        Assert.Equal("diagnostics", page.Id);
        Assert.Equal("還沒有執行過健康檢查。", page.LastCheckText);
        Assert.Empty(page.Rows);
        Assert.Equal(
            [
                "環境：作業系統、.NET、瀏覽器元件與 MailDesk 的版本、螢幕數量與每個螢幕的 DPI、介面語言",
                "最近一次健康檢查的結果",
                "最近 7 天的日誌（3 個檔案），匯出前再遮罩一次",
                "設定檔：位址、網域與保護詞的清單只以數量代替，機密的參照、網址與 AI 自訂動作的指示不包含",
                "資料庫的統計：每個帳號的郵件數與資料夾數、操作與待寄各狀態的數量、移轉版本",
            ],
            page.ExportRows.Select(row => row.Text));
        Assert.Equal("不包含：密碼、權杖與金鑰，郵件的內容、主旨、位址與檔名，AI 的提示詞與模型的回應。", page.ExportExcludedText);
        Assert.Equal("未開啟", page.VerboseStatusText);
        Assert.False(page.IsVerbose);
    }

    [Fact]
    public async Task The_latest_background_result_is_shown_with_texts_and_actions()
    {
        _harness.Health.Latest = Report(HealthCheckDepth.Quick, Items());
        using DiagnosticsPageViewModel page = _harness.Create();

        await page.LoadAsync();

        Assert.Equal($"上次檢查：{Local(CompletedAt)}（啟動後的背景檢查，不含資料庫的完整性檢查），結果：錯誤", page.LastCheckText);
        Assert.Equal(
            [
                (HealthStatus.Ok, "正常", "瀏覽器元件", "WebView2 執行階段 158.0.4370.45。", (string?)null),
                (HealthStatus.Ok, "正常", "郵件資料庫", "schema 版本 22。完整性檢查只在手動執行時進行。", null),
                (HealthStatus.Warning, "警告", "全文索引", "有 1,200 封郵件不在索引中，搜尋可能找不到它們。請重建索引。", "重建索引"),
                (HealthStatus.Ok, "正常", "帳號：青嶼科技", $"已同步。上次完整同步：{Local(CompletedAt.AddMinutes(-5))}。", null),
                (HealthStatus.Error, "錯誤", "帳號：個人信箱", "密碼或授權被拒，需要重新登入。錯誤的分類：驗證或憑證。", "重新登入"),
                (HealthStatus.Warning, "警告", "帳號 9", "還原後暫停：在還原核對中恢復同步與遠端寫入之前不會同步。", "前往還原核對"),
                (HealthStatus.Warning, "警告", "磁碟空間", "設定檔所在的磁碟只剩 512 MB，低於 1 GB。請清除快取或釋出磁碟空間。", "清除快取"),
                (HealthStatus.Warning, "警告", "設定檔", "啟動時設定檔無法讀取，原本的檔案已另存為備份，目前使用預設值。", null),
            ],
            page.Rows.Select(row => (row.Status, row.StatusText, row.Title, row.Description, row.ActionLabel)));
        Assert.All(page.Rows, row => Assert.Equal(row.ActionLabel is null, row.ActionCommand is null));
    }

    [Fact]
    public async Task An_action_opens_the_settings_page_that_can_handle_it()
    {
        _harness.Health.Latest = Report(HealthCheckDepth.Quick, Items());
        using DiagnosticsPageViewModel page = _harness.Create();
        await page.LoadAsync();

        foreach (HealthCheckRow row in page.Rows.Where(row => row.ActionCommand is not null))
        {
            row.ActionCommand!.Execute(null);
        }

        Assert.Equal(
            [("storage", "rebuildIndex"), ("accounts", AccountsSettingsPage.ItemFor(Mail.Personal)), ("restoreReview", null), ("storage", null)],
            _harness.Shown);
    }

    [Fact]
    public async Task Running_a_check_runs_the_full_check_and_shows_its_result()
    {
        using DiagnosticsPageViewModel page = _harness.Create();
        await page.LoadAsync();

        Task running = page.RunCheckAsync();

        Assert.Equal([HealthCheckDepth.Full], _harness.Health.Runs);
        Assert.True(page.IsChecking);
        Assert.False(page.RunCheckCommand.CanExecute(null));
        Assert.Equal("正在檢查…", page.LastCheckText);
        _harness.Health.Finish(Report(
            HealthCheckDepth.Full,
            [new HealthCheckItem(HealthCheckArea.MailDatabase, HealthStatus.Error, HealthFinding.DatabaseIntegrityFailed) { Count = 3, Action = HealthAction.RestoreFromBackup }]));
        await running;

        Assert.False(page.IsChecking);
        Assert.Equal($"上次檢查：{Local(CompletedAt)}（完整檢查），結果：錯誤", page.LastCheckText);
        HealthCheckRow row = Assert.Single(page.Rows);
        Assert.Equal("完整性檢查發現 3 個問題，資料庫可能已損毀。建議從備份還原，並把診斷匯出提供給支援人員。", row.Description);
        Assert.Equal("從備份還原", row.ActionLabel);
        row.ActionCommand!.Execute(null);
        Assert.Equal([("restore", "file")], _harness.Shown);
    }

    [Fact]
    public async Task A_failed_check_is_explained_and_keeps_the_previous_result()
    {
        _harness.Health.Latest = Report(HealthCheckDepth.Quick, Items());
        using DiagnosticsPageViewModel page = _harness.Create();
        await page.LoadAsync();

        Task running = page.RunCheckAsync();
        _harness.Health.Fail(new InvalidOperationException("boom"));
        await running;

        Assert.Equal("無法完成健康檢查。", page.CheckErrorText);
        Assert.Equal(8, page.Rows.Count);
        Assert.IsType<InvalidOperationException>(Assert.Single(_harness.Failures));
        Assert.True(page.RunCheckCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_background_check_that_completes_while_the_page_is_open_updates_it()
    {
        using DiagnosticsPageViewModel page = _harness.Create();
        await page.LoadAsync();

        _harness.Health.Publish(Report(HealthCheckDepth.Quick, [new HealthCheckItem(HealthCheckArea.Settings, HealthStatus.Ok, HealthFinding.SettingsLoaded)]));

        Assert.Equal("啟動時正常讀取。", Assert.Single(page.Rows).Description);
    }

    [Fact]
    public async Task Exporting_asks_for_a_location_and_reports_the_result()
    {
        using DiagnosticsPageViewModel page = _harness.Create();
        await page.LoadAsync();

        Task exporting = page.ExportAsync();

        Assert.Equal(["MailDesk-diagnostics-20261224-1530.zip"], _harness.Dialogs.Calls);
        Assert.Equal([@"D:\Support\MailDesk-diagnostics-20261224-1530.zip"], _harness.Export.Exported);
        Assert.True(page.IsExporting);
        Assert.Equal("正在匯出…", page.ExportProgressText);
        _harness.Export.Finish(new DiagnosticsExportResult(@"D:\Support\MailDesk-diagnostics-20261224-1530.zip", 2 * 1024 * 1024));
        await exporting;

        Assert.False(page.IsExporting);
        Assert.Null(page.ExportProgressText);
        Assert.Equal(@"已匯出到 D:\Support\MailDesk-diagnostics-20261224-1530.zip（2 MB）。", page.ExportResultText);
        Assert.Null(page.ExportErrorText);
    }

    [Fact]
    public async Task Choosing_no_location_does_not_export()
    {
        _harness.Dialogs.Destination = null;
        using DiagnosticsPageViewModel page = _harness.Create();

        await page.ExportAsync();

        Assert.Empty(_harness.Export.Exported);
        Assert.False(page.IsExporting);
    }

    [Fact]
    public async Task An_unwritable_location_and_an_unexpected_failure_are_explained()
    {
        using DiagnosticsPageViewModel page = _harness.Create();

        Task first = page.ExportAsync();
        _harness.Export.Fail(new UnauthorizedAccessException("denied"));
        await first;
        Assert.Equal("無法寫入選擇的位置。請選擇其他資料夾，或確認有寫入的權限與足夠的空間。", page.ExportErrorText);
        Assert.Empty(_harness.Failures);

        Task second = page.ExportAsync();
        _harness.Export.Fail(new InvalidOperationException("boom"));
        await second;
        Assert.Equal("無法匯出診斷資訊。", page.ExportErrorText);
        Assert.Single(_harness.Failures);
    }

    [Fact]
    public async Task Turning_verbose_logging_on_shows_the_remaining_time_and_turning_it_off_stops_it()
    {
        using DiagnosticsPageViewModel page = _harness.Create();
        await page.LoadAsync();

        page.IsVerbose = true;

        Assert.Equal(FixedTimeProvider.Thursday + VerboseLoggingPeriod.Duration, _harness.Verbose.ActiveUntil);
        Assert.True(page.IsVerbose);
        Assert.Equal($"還剩 30 分鐘（{LocalClock(FixedTimeProvider.Thursday.AddMinutes(30))} 結束）", page.VerboseStatusText);


        page.IsVerbose = false;

        Assert.Null(_harness.Verbose.ActiveUntil);
        Assert.False(page.IsVerbose);
        Assert.Equal("未開啟", page.VerboseStatusText);
    }

    [Fact]
    public async Task The_page_follows_verbose_logging_that_was_on_before_or_ends_by_itself()
    {
        _harness.Verbose.Enable();
        _harness.Time.Now = FixedTimeProvider.Thursday.AddMinutes(10);
        using DiagnosticsPageViewModel page = _harness.Create();

        await page.LoadAsync();
        Assert.True(page.IsVerbose);
        Assert.Equal($"還剩 20 分鐘（{LocalClock(FixedTimeProvider.Thursday.AddMinutes(30))} 結束）", page.VerboseStatusText);

        _harness.Verbose.Expire();

        Assert.False(page.IsVerbose);
        Assert.Equal("未開啟", page.VerboseStatusText);
    }

    [Fact]
    public async Task A_verbose_setting_that_cannot_be_saved_leaves_the_switch_off()
    {
        _harness.Verbose.FailSaving = true;
        using DiagnosticsPageViewModel page = _harness.Create();
        await page.LoadAsync();

        page.IsVerbose = true;

        Assert.False(page.IsVerbose);
        Assert.Equal("無法保存詳細記錄的設定。", page.VerboseErrorText);
        Assert.IsType<IOException>(Assert.Single(_harness.Failures));
    }

    [Fact]
    public async Task A_disposed_page_no_longer_follows_the_services()
    {
        DiagnosticsPageViewModel page = _harness.Create();
        await page.LoadAsync();
        page.Dispose();

        _harness.Health.Publish(Report(HealthCheckDepth.Quick, Items()));
        _harness.Verbose.Enable();

        Assert.Empty(page.Rows);
        Assert.False(page.IsVerbose);
        Assert.True(await page.ConfirmLeaveAsync());
    }

    [Fact]
    public void Every_finding_action_area_and_error_category_has_a_text()
    {
        foreach (HealthFinding finding in Enum.GetValues<HealthFinding>())
        {
            Assert.NotEmpty(DiagnosticsText.Description(new HealthCheckItem(HealthCheckArea.Settings, HealthStatus.Ok, finding), HealthCheckDepth.Full, _harness.Time));
        }

        foreach (HealthAction action in Enum.GetValues<HealthAction>().Where(action => action != HealthAction.None))
        {
            Assert.NotNull(DiagnosticsText.ActionLabel(action));
            Assert.NotNull(HealthActionTargets.For(action));
        }

        foreach (HealthCheckArea area in Enum.GetValues<HealthCheckArea>())
        {
            Assert.NotEmpty(DiagnosticsText.Title(new HealthCheckItem(area, HealthStatus.Ok, HealthFinding.SettingsLoaded)));
        }

        foreach (MailErrorCategory category in Enum.GetValues<MailErrorCategory>())
        {
            string text = DiagnosticsText.Description(
                new HealthCheckItem(HealthCheckArea.Account, HealthStatus.Error, HealthFinding.AccountNeedsAttention) { Account = new AccountId(1), ErrorCategory = category },
                HealthCheckDepth.Full,
                _harness.Time);
            Assert.StartsWith("無法同步，需要處理。錯誤的分類：", text, StringComparison.Ordinal);
        }
    }

    private static HealthCheckReport Report(HealthCheckDepth depth, IReadOnlyList<HealthCheckItem> items) => new(CompletedAt, depth, items);

    private static HealthCheckItem[] Items() =>
    [
        new(HealthCheckArea.BrowserRuntime, HealthStatus.Ok, HealthFinding.BrowserRuntimeSupported) { Version = "158.0.4370.45", MinimumVersion = "158.0.4370.0" },
        new(HealthCheckArea.MailDatabase, HealthStatus.Ok, HealthFinding.DatabaseHealthy) { SchemaVersion = 22, SupportedSchemaVersion = 22 },
        new(HealthCheckArea.SearchIndex, HealthStatus.Warning, HealthFinding.SearchIndexNeedsRebuild) { Action = HealthAction.RebuildSearchIndex, Count = 1200, Total = 5000 },
        new(HealthCheckArea.Account, HealthStatus.Ok, HealthFinding.AccountSynced) { Account = Mail.Work, LastSyncedAt = CompletedAt.AddMinutes(-5) },
        new(HealthCheckArea.Account, HealthStatus.Error, HealthFinding.AccountNeedsSignIn)
        {
            Account = Mail.Personal,
            Action = HealthAction.SignInAgain,
            ErrorCategory = MailErrorCategory.Authentication,
        },
        new(HealthCheckArea.Account, HealthStatus.Warning, HealthFinding.AccountRestoreHeld) { Account = new AccountId(9), Action = HealthAction.ReviewRestore },
        new(HealthCheckArea.Disk, HealthStatus.Warning, HealthFinding.DiskSpaceLow) { Action = HealthAction.FreeDiskSpace, FreeBytes = 512L * 1024 * 1024 },
        new(HealthCheckArea.Settings, HealthStatus.Warning, HealthFinding.SettingsResetUnreadable),
    ];

    private static string Local(DateTimeOffset value) =>
        TimeZoneInfo.ConvertTime(value, FixedTimeProvider.Taipei).ToString("g", CultureInfo.GetCultureInfo("zh-TW"));

    private static string LocalClock(DateTimeOffset value) =>
        TimeZoneInfo.ConvertTime(value, FixedTimeProvider.Taipei).ToString("t", CultureInfo.GetCultureInfo("zh-TW"));
}
