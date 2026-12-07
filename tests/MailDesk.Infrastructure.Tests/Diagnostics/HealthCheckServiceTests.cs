using Dapper;
using MailDesk.Core.Accounts;
using MailDesk.Core.Diagnostics;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Core.Settings;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Diagnostics;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Tests.Backup;
using MailDesk.Infrastructure.Tests.Storage.Core;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Diagnostics;

/// <summary>健康檢查的每個部分各有正常與非正常的情況，以替身的服務與暫存的資料庫驗證。</summary>
public sealed class HealthCheckServiceTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 2, 0, 0, TimeSpan.Zero);

    private readonly DiagnosticsProfile _profile = new();
    private readonly MemorySettings _settings = new();
    private readonly ManualTimeProvider _time = new(Now);

    public void Dispose() => _profile.Dispose();

    [Fact]
    public async Task A_supported_browser_runtime_is_ok_and_reports_its_version()
    {
        HealthCheckItem item = await RunAsync(HealthCheckArea.BrowserRuntime, sources => sources with
        {
            Browser = new FakeBrowser(() => new BrowserRuntimeInfo("158.0.4370.45", "158.0.4370.0", IsSupported: true)),
        });

        Assert.Equal((HealthStatus.Ok, HealthFinding.BrowserRuntimeSupported, "158.0.4370.45", "158.0.4370.0"), (item.Status, item.Finding, item.Version, item.MinimumVersion));
    }

    [Fact]
    public async Task An_outdated_browser_runtime_is_a_warning()
    {
        HealthCheckItem item = await RunAsync(HealthCheckArea.BrowserRuntime, sources => sources with
        {
            Browser = new FakeBrowser(() => new BrowserRuntimeInfo("120.0.2210.91", "158.0.4370.0", IsSupported: false)),
        });

        Assert.Equal((HealthStatus.Warning, HealthFinding.BrowserRuntimeOutdated, "120.0.2210.91"), (item.Status, item.Finding, item.Version));
    }

    [Fact]
    public async Task A_missing_or_failing_browser_runtime_is_an_error()
    {
        HealthCheckItem missing = await RunAsync(HealthCheckArea.BrowserRuntime, sources => sources with
        {
            Browser = new FakeBrowser(() => new BrowserRuntimeInfo(null, "158.0.4370.0", IsSupported: false)),
        });
        HealthCheckItem failing = await RunAsync(HealthCheckArea.BrowserRuntime, sources => sources with
        {
            Browser = new FakeBrowser(() => throw new InvalidOperationException("probe failed")),
        });

        Assert.Equal((HealthStatus.Error, HealthFinding.BrowserRuntimeMissing), (missing.Status, missing.Finding));
        Assert.Equal((HealthStatus.Error, HealthFinding.BrowserRuntimeMissing), (failing.Status, failing.Finding));
    }

    [Fact]
    public async Task A_current_database_is_healthy_with_and_without_the_integrity_check()
    {
        HealthCheckItem quick = await RunAsync(HealthCheckArea.MailDatabase, depth: HealthCheckDepth.Quick);
        HealthCheckItem full = await RunAsync(HealthCheckArea.MailDatabase, depth: HealthCheckDepth.Full);

        foreach (HealthCheckItem item in new[] { quick, full })
        {
            Assert.Equal(
                (HealthStatus.Ok, HealthFinding.DatabaseHealthy, StorageSchema.LatestVersion, StorageSchema.LatestVersion),
                (item.Status, item.Finding, item.SchemaVersion, item.SupportedSchemaVersion));
        }
    }

    [Fact]
    public async Task A_database_with_a_different_schema_version_is_an_error()
    {
        _profile.CloseConnections();
        File.WriteAllBytes(_profile.Profile.DatabaseFile, BackupTampering.WithUserVersion(File.ReadAllBytes(_profile.Profile.DatabaseFile), StorageSchema.LatestVersion - 1));
        using var reader = new StorageReader(_profile.Connections);

        HealthCheckItem item = await RunAsync(HealthCheckArea.MailDatabase, sources => sources with { Storage = reader });

        Assert.Equal((HealthStatus.Error, HealthFinding.DatabaseSchemaMismatch, StorageSchema.LatestVersion - 1), (item.Status, item.Finding, item.SchemaVersion));
    }

    [Fact]
    public async Task A_damaged_database_fails_only_the_manual_integrity_check()
    {
        CorruptMessageTable();
        using var reader = new StorageReader(_profile.Connections);

        HealthCheckItem quick = await RunAsync(HealthCheckArea.MailDatabase, sources => sources with { Storage = reader }, HealthCheckDepth.Quick);
        HealthCheckItem full = await RunAsync(HealthCheckArea.MailDatabase, sources => sources with { Storage = reader }, HealthCheckDepth.Full);

        Assert.Equal((HealthStatus.Ok, HealthFinding.DatabaseHealthy), (quick.Status, quick.Finding));
        Assert.Equal((HealthStatus.Error, HealthFinding.DatabaseIntegrityFailed, HealthAction.RestoreFromBackup), (full.Status, full.Finding, full.Action));
        Assert.True(full.Count >= 1);
    }

    [Fact]
    public async Task A_file_that_is_not_a_database_is_reported_as_unavailable()
    {
        _profile.CloseConnections();
        File.WriteAllText(_profile.Profile.DatabaseFile, "this is not a database file, only some text that is long enough");
        File.Delete(_profile.Profile.DatabaseFile + "-wal");
        File.Delete(_profile.Profile.DatabaseFile + "-shm");
        using var reader = new StorageReader(_profile.Connections);

        HealthCheckItem item = await RunAsync(HealthCheckArea.MailDatabase, sources => sources with { Storage = reader });

        Assert.Equal((HealthStatus.Error, HealthFinding.DatabaseUnavailable), (item.Status, item.Finding));
    }

    [Fact]
    public async Task An_unreadable_database_still_yields_a_report_when_the_account_list_cannot_be_read_either()
    {
        _profile.CloseConnections();
        File.WriteAllText(_profile.Profile.DatabaseFile, "this is not a database file, only some text that is long enough");
        File.Delete(_profile.Profile.DatabaseFile + "-wal");
        File.Delete(_profile.Profile.DatabaseFile + "-shm");
        using var reader = new StorageReader(_profile.Connections);

        HealthCheckReport report = await CreateService(sources => sources with { Storage = reader, Accounts = new FailingAccounts() })
            .RunAsync(HealthCheckDepth.Full, TestContext.Current.CancellationToken);

        Assert.Equal(HealthFinding.DatabaseUnavailable, Assert.Single(report.Items, item => item.Area == HealthCheckArea.MailDatabase).Finding);
        Assert.DoesNotContain(report.Items, item => item.Area == HealthCheckArea.Account);
        Assert.Contains(report.Items, item => item.Area == HealthCheckArea.Settings);
    }

    [Fact]
    public async Task The_search_index_is_current_updating_or_needs_a_rebuild()
    {
        HealthCheckItem current = await RunAsync(HealthCheckArea.SearchIndex, sources => sources with { SearchIndex = new FakeSearchIndex(new SearchIndexProgress(0, 500, false)) });
        HealthCheckItem updating = await RunAsync(HealthCheckArea.SearchIndex, sources => sources with { SearchIndex = new FakeSearchIndex(new SearchIndexProgress(120, 500, true)) });
        HealthCheckItem stopped = await RunAsync(HealthCheckArea.SearchIndex, sources => sources with { SearchIndex = new FakeSearchIndex(new SearchIndexProgress(120, 500, false)) });

        Assert.Equal((HealthStatus.Ok, HealthFinding.SearchIndexCurrent, HealthAction.None), (current.Status, current.Finding, current.Action));
        Assert.Equal((HealthStatus.Ok, HealthFinding.SearchIndexUpdating, 120, 500), (updating.Status, updating.Finding, updating.Count, updating.Total));
        Assert.Equal((HealthStatus.Warning, HealthFinding.SearchIndexNeedsRebuild, HealthAction.RebuildSearchIndex, 120), (stopped.Status, stopped.Finding, stopped.Action, stopped.Count));
    }

    [Fact]
    public async Task Each_account_is_checked_in_order_and_the_local_archive_needs_no_connection()
    {
        DateTimeOffset synced = Now.AddMinutes(-3);
        var sync = new FakeSync();
        sync.Set(new AccountSyncStatus { Account = new AccountId(1), State = AccountSyncState.Synced, LastFullRoundCompletedAt = synced });
        sync.Set(new AccountSyncStatus
        {
            Account = new AccountId(2),
            State = AccountSyncState.NeedsReauthorization,
            Error = new MailError(MailErrorReason.CredentialRejected),
        });
        var accounts = new FakeAccounts(
            new Account(new AccountId(1), "Work", "work@example.com", 1),
            new Account(new AccountId(2), "Home", "home@example.org", 2),
            new Account(new AccountId(3), "Archive", string.Empty, 3) { IsLocalArchive = true },
            new Account(new AccountId(4), "New", "new@example.net", 4));

        HealthCheckReport report = await CreateService(sources => sources with { Accounts = accounts, Sync = sync }).RunAsync(HealthCheckDepth.Quick, TestContext.Current.CancellationToken);

        HealthCheckItem[] items = [.. report.Items.Where(item => item.Area == HealthCheckArea.Account)];
        Assert.Equal([1L, 2L, 3L, 4L], items.Select(item => item.Account!.Value.Value));
        Assert.Equal((HealthStatus.Ok, HealthFinding.AccountSynced, synced), (items[0].Status, items[0].Finding, items[0].LastSyncedAt));
        Assert.Equal(
            (HealthStatus.Error, HealthFinding.AccountNeedsSignIn, HealthAction.SignInAgain, MailErrorCategory.Authentication),
            (items[1].Status, items[1].Finding, items[1].Action, items[1].ErrorCategory));
        Assert.Equal((HealthStatus.Ok, HealthFinding.AccountLocalArchive, HealthAction.None), (items[2].Status, items[2].Finding, items[2].Action));
        Assert.Equal((HealthStatus.Ok, HealthFinding.AccountNotStarted), (items[3].Status, items[3].Finding));
    }

    [Theory]
    [InlineData(AccountSyncState.Synced, HealthStatus.Ok, HealthFinding.AccountSynced, HealthAction.None)]
    [InlineData(AccountSyncState.Connecting, HealthStatus.Ok, HealthFinding.AccountSyncing, HealthAction.None)]
    [InlineData(AccountSyncState.Syncing, HealthStatus.Ok, HealthFinding.AccountSyncing, HealthAction.None)]
    [InlineData(AccountSyncState.Disabled, HealthStatus.Ok, HealthFinding.AccountDisabled, HealthAction.None)]
    [InlineData(AccountSyncState.Offline, HealthStatus.Warning, HealthFinding.AccountOffline, HealthAction.None)]
    [InlineData(AccountSyncState.NeedsSetup, HealthStatus.Error, HealthFinding.AccountNeedsSetup, HealthAction.ReviewAccount)]
    [InlineData(AccountSyncState.NeedsReauthorization, HealthStatus.Error, HealthFinding.AccountNeedsSignIn, HealthAction.SignInAgain)]
    [InlineData(AccountSyncState.NeedsAttention, HealthStatus.Error, HealthFinding.AccountNeedsAttention, HealthAction.ReviewAccount)]
    [InlineData(AccountSyncState.RestoreHeld, HealthStatus.Warning, HealthFinding.AccountRestoreHeld, HealthAction.ReviewRestore)]
    public void Every_account_state_has_a_result_and_an_action(AccountSyncState state, HealthStatus status, HealthFinding finding, HealthAction action)
    {
        HealthCheckItem item = HealthCheckService.AccountItem(new AccountId(7), new AccountSyncStatus { Account = new AccountId(7), State = state });

        Assert.Equal((status, finding, action), (item.Status, item.Finding, item.Action));
    }

    [Fact]
    public void Every_account_state_is_mapped()
    {
        foreach (AccountSyncState state in Enum.GetValues<AccountSyncState>())
        {
            HealthCheckService.AccountItem(new AccountId(1), new AccountSyncStatus { Account = new AccountId(1), State = state });
        }
    }

    [Fact]
    public async Task Free_space_below_one_gigabyte_is_a_warning()
    {
        string? asked = null;
        HealthCheckItem plenty = await RunAsync(HealthCheckArea.Disk, sources => sources with
        {
            FreeSpace = path =>
            {
                asked = path;
                return 5L * 1024 * 1024 * 1024;
            },
        });
        HealthCheckItem low = await RunAsync(HealthCheckArea.Disk, sources => sources with { FreeSpace = _ => HealthCheckThresholds.LowDiskSpaceBytes - 1 });
        HealthCheckItem unknown = await RunAsync(HealthCheckArea.Disk, sources => sources with { FreeSpace = _ => null });

        Assert.Equal(_profile.Profile.Root, asked);
        Assert.Equal((HealthStatus.Ok, HealthFinding.DiskSpaceSufficient, 5L * 1024 * 1024 * 1024), (plenty.Status, plenty.Finding, plenty.FreeBytes));
        Assert.Equal((HealthStatus.Warning, HealthFinding.DiskSpaceLow, HealthAction.FreeDiskSpace), (low.Status, low.Finding, low.Action));
        Assert.Equal((HealthStatus.Ok, HealthFinding.DiskSpaceUnknown), (unknown.Status, unknown.Finding));
    }

    [Fact]
    public async Task The_real_free_space_of_the_profile_drive_can_be_read()
    {
        HealthCheckItem item = await RunAsync(HealthCheckArea.Disk);

        Assert.True(item.FreeBytes > 0);
    }

    [Fact]
    public async Task Settings_reset_to_defaults_at_startup_are_a_warning()
    {
        HealthCheckItem loaded = await RunAsync(HealthCheckArea.Settings);
        _settings.Recovery = new SettingsRecovery(SettingsRecoveryReason.Unreadable, Path.Combine(_profile.Profile.Root, "settings.backup-x.json"));
        HealthCheckItem unreadable = await RunAsync(HealthCheckArea.Settings);
        _settings.Recovery = new SettingsRecovery(SettingsRecoveryReason.NewerVersion, Path.Combine(_profile.Profile.Root, "settings.backup-y.json"));
        HealthCheckItem newer = await RunAsync(HealthCheckArea.Settings);

        Assert.Equal((HealthStatus.Ok, HealthFinding.SettingsLoaded), (loaded.Status, loaded.Finding));
        Assert.Equal((HealthStatus.Warning, HealthFinding.SettingsResetUnreadable), (unreadable.Status, unreadable.Finding));
        Assert.Equal((HealthStatus.Warning, HealthFinding.SettingsResetNewerVersion), (newer.Status, newer.Finding));
    }

    [Fact]
    public async Task The_latest_report_is_kept_and_its_change_is_announced()
    {
        HealthCheckService service = CreateService(sources => sources with { FreeSpace = _ => 10 });
        int changes = 0;
        service.Changed += (_, _) => changes++;

        Assert.Null(service.Latest);
        HealthCheckReport report = await service.RunAsync(HealthCheckDepth.Full, TestContext.Current.CancellationToken);

        Assert.Same(report, service.Latest);
        Assert.Equal((Now, HealthCheckDepth.Full, HealthStatus.Warning), (report.CompletedAt, report.Depth, report.Overall));
        Assert.Equal(1, changes);
        Assert.Equal(
            [HealthCheckArea.MailDatabase, HealthCheckArea.Disk, HealthCheckArea.Settings],
            report.Items.Select(item => item.Area));
    }

    [Fact]
    public async Task The_background_check_runs_once_a_minute_after_startup_without_the_integrity_check()
    {
        HealthCheckService service = CreateService();
        var completed = new TaskCompletionSource();
        service.Changed += (_, _) => completed.TrySetResult();
        var waiting = new SignallingTime(_time);
        using var run = new HealthCheckStartupRun(service, waiting, NullLogger<HealthCheckStartupRun>.Instance);

        // 背景服務在執行緒集區上開始執行：等它開始等待之後才推進時間
        await run.StartAsync(TestContext.Current.CancellationToken);
        await waiting.TimerCreated.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        _time.Advance(TimeSpan.FromSeconds(59));
        Assert.Null(service.Latest);
        _time.Advance(TimeSpan.FromSeconds(1));
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        await run.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HealthCheckDepth.Quick, service.Latest!.Depth);
    }

    private HealthCheckService CreateService(Func<HealthCheckSources, HealthCheckSources>? configure = null)
    {
        var sources = new HealthCheckSources(_profile.Profile, _settings, _time) { Storage = _profile.Reader };
        return new HealthCheckService(configure is null ? sources : configure(sources), NullLogger<HealthCheckService>.Instance);
    }

    private async Task<HealthCheckItem> RunAsync(HealthCheckArea area, Func<HealthCheckSources, HealthCheckSources>? configure = null, HealthCheckDepth depth = HealthCheckDepth.Full)
    {
        HealthCheckReport report = await CreateService(configure).RunAsync(depth, TestContext.Current.CancellationToken);
        return Assert.Single(report.Items, item => item.Area == area);
    }

    private sealed class FailingAccounts : IMailboxDirectory
    {
        public event EventHandler? Changed
        {
            add { }
            remove { }
        }

        public ValueTask<MailboxDirectory> GetAsync(CancellationToken cancellationToken) => throw new SqliteException("file is not a database", 26);
    }

    /// <summary>轉給手動的時間來源，並在第一次建立計時器時通知。</summary>
    private sealed class SignallingTime(ManualTimeProvider inner) : TimeProvider
    {
        private readonly TaskCompletionSource _created = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task TimerCreated => _created.Task;

        public override DateTimeOffset GetUtcNow() => inner.GetUtcNow();

        public override long TimestampFrequency => inner.TimestampFrequency;

        public override long GetTimestamp() => inner.GetTimestamp();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            ITimer timer = inner.CreateTimer(callback, state, dueTime, period);
            _created.TrySetResult();
            return timer;
        }
    }

    /// <summary>把郵件資料表的根頁面寫成不合法的內容；檔案標頭與 schema 不受影響，所以資料庫仍然可以開啟。</summary>
    private void CorruptMessageTable()
    {
        int page;
        int pageSize;
        using (SqliteConnection connection = _profile.Connections.OpenWriteConnection())
        {
            connection.Execute("PRAGMA wal_checkpoint(TRUNCATE)");
            page = connection.ExecuteScalar<int>("SELECT rootpage FROM sqlite_schema WHERE type = 'table' AND name = 'message'");
            pageSize = connection.ExecuteScalar<int>("PRAGMA page_size");
        }

        _profile.CloseConnections();
        using var file = new FileStream(_profile.Profile.DatabaseFile, FileMode.Open, FileAccess.Write);
        file.Position = (long)(page - 1) * pageSize;
        file.Write(Enumerable.Repeat((byte)0xFF, 64).ToArray());
    }
}
