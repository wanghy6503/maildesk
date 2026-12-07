using System.Globalization;
using MailDesk.Core.Diagnostics;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Core.Settings;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Search;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Diagnostics;

/// <summary>健康檢查需要的服務；沒有提供的部分不列出項目。</summary>
/// <param name="Profile">設定檔目錄：磁碟的剩餘空間以它所在的磁碟計算。</param>
/// <param name="Settings">設定檔：啟動時是否改用了預設值。</param>
/// <param name="Time">完成的時間。</param>
public sealed record HealthCheckSources(ProfileLayout Profile, ISettingsStore Settings, TimeProvider Time)
{
    /// <summary>郵件資料庫的讀取；沒有時不檢查資料庫。</summary>
    public IStorageReader? Storage { get; init; }

    /// <summary>瀏覽器元件的探測；沒有時不檢查瀏覽器元件。</summary>
    public IBrowserRuntimeProbe? Browser { get; init; }

    /// <summary>全文索引補上的進度；沒有時不檢查全文索引。</summary>
    public ISearchIndexStatus? SearchIndex { get; init; }

    /// <summary>帳號的清單（含本機封存）；沒有時不檢查帳號。</summary>
    public IMailboxDirectory? Accounts { get; init; }

    /// <summary>帳號的同步狀態；沒有時有伺服器的帳號都是「同步還沒有開始」。</summary>
    public IMailSyncService? Sync { get; init; }

    /// <summary>
    /// 取得路徑所在磁碟的剩餘空間（位元組），無法取得時傳回 <see langword="null"/>；預設以 <see cref="DriveInfo"/> 讀取。
    /// </summary>
    public Func<string, long?> FreeSpace { get; init; } = DriveFreeSpace;

    private static long? DriveFreeSpace(string path)
    {
        try
        {
            string? root = Path.GetPathRoot(Path.GetFullPath(path));
            return string.IsNullOrEmpty(root) ? null : new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException)
        {
            // 網路位置等不是磁碟機的路徑
            return null;
        }
    }
}

/// <summary>
/// <see cref="IHealthCheckService"/> 的實作。每個部分獨立檢查，一個部分失敗只成為該部分的結果；
/// 項目只記錄代碼、數字與識別碼（帳號以識別碼表示），所以結果可以直接寫進診斷匯出。
/// </summary>
public sealed partial class HealthCheckService : IHealthCheckService
{
    private readonly HealthCheckSources _sources;
    private readonly ILogger<HealthCheckService> _logger;
    private readonly Lock _gate = new();
    private HealthCheckReport? _latest;

    public HealthCheckService(HealthCheckSources sources, ILogger<HealthCheckService> logger)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(logger);
        _sources = sources;
        _logger = logger;
    }

    public event EventHandler? Changed;

    public HealthCheckReport? Latest
    {
        get
        {
            lock (_gate)
            {
                return _latest;
            }
        }
    }

    public Task<HealthCheckReport> RunAsync(HealthCheckDepth depth, CancellationToken cancellationToken = default) =>
        Task.Run(() => RunCoreAsync(depth, cancellationToken), cancellationToken);

    private async Task<HealthCheckReport> RunCoreAsync(HealthCheckDepth depth, CancellationToken cancellationToken)
    {
        List<HealthCheckItem> items = [];
        if (_sources.Browser is { } browser)
        {
            items.Add(CheckBrowser(browser));
        }

        if (_sources.Storage is { } storage)
        {
            items.Add(await CheckDatabaseAsync(storage, depth, cancellationToken).ConfigureAwait(false));
        }

        if (_sources.SearchIndex is { } index)
        {
            items.Add(CheckSearchIndex(index.Current));
        }

        if (_sources.Accounts is { } accounts)
        {
            items.AddRange(await CheckAccountsAsync(accounts, cancellationToken).ConfigureAwait(false));
        }

        items.Add(CheckDisk());
        items.Add(CheckSettings(_sources.Settings.Recovery));

        var report = new HealthCheckReport(_sources.Time.GetUtcNow(), depth, items);
        lock (_gate)
        {
            if (_latest is null || report.CompletedAt >= _latest.CompletedAt)
            {
                _latest = report;
            }
        }

        int problems = items.Count(item => item.Status != HealthStatus.Ok);
        Completed(_logger, depth, report.Overall, problems);
        Changed?.Invoke(this, EventArgs.Empty);
        return report;
    }

    /// <summary>帳號狀態的對應。本機封存另外處理：它沒有同步執行者，也就沒有狀態。</summary>
    /// <exception cref="ArgumentOutOfRangeException">狀態不是定義的值。</exception>
    public static HealthCheckItem AccountItem(AccountId account, AccountSyncStatus? status)
    {
        if (status is null)
        {
            return new HealthCheckItem(HealthCheckArea.Account, HealthStatus.Ok, HealthFinding.AccountNotStarted) { Account = account };
        }

        (HealthStatus result, HealthFinding finding, HealthAction action) = status.State switch
        {
            AccountSyncState.Synced => (HealthStatus.Ok, HealthFinding.AccountSynced, HealthAction.None),
            AccountSyncState.Connecting or AccountSyncState.Syncing => (HealthStatus.Ok, HealthFinding.AccountSyncing, HealthAction.None),

            // 停用是使用者自己的選擇，不是問題
            AccountSyncState.Disabled => (HealthStatus.Ok, HealthFinding.AccountDisabled, HealthAction.None),

            // 離線會自動重試，不需要使用者立即處理
            AccountSyncState.Offline => (HealthStatus.Warning, HealthFinding.AccountOffline, HealthAction.None),
            AccountSyncState.NeedsSetup => (HealthStatus.Error, HealthFinding.AccountNeedsSetup, HealthAction.ReviewAccount),
            AccountSyncState.NeedsReauthorization => (HealthStatus.Error, HealthFinding.AccountNeedsSignIn, HealthAction.SignInAgain),
            AccountSyncState.NeedsAttention => (HealthStatus.Error, HealthFinding.AccountNeedsAttention, HealthAction.ReviewAccount),

            // 還原後暫停是使用者還沒有核對的正常狀態：提醒並帶到還原核對，不算錯誤
            AccountSyncState.RestoreHeld => (HealthStatus.Warning, HealthFinding.AccountRestoreHeld, HealthAction.ReviewRestore),
            _ => throw new ArgumentOutOfRangeException(nameof(status), status.State, "The account state is not a defined value."),
        };

        return new HealthCheckItem(HealthCheckArea.Account, result, finding)
        {
            Action = action,
            Account = account,
            LastSyncedAt = status.LastFullRoundCompletedAt,
            ErrorCategory = status.Error?.Category,
        };
    }

    private HealthCheckItem CheckBrowser(IBrowserRuntimeProbe browser)
    {
        BrowserRuntimeInfo info;
        try
        {
            info = browser.Probe();
        }
#pragma warning disable CA1031 // 探測的任何失敗都表示無法使用瀏覽器元件，成為這個項目的結果
        catch (Exception exception)
#pragma warning restore CA1031
        {
            CheckFailed(_logger, HealthCheckArea.BrowserRuntime, exception);
            return new HealthCheckItem(HealthCheckArea.BrowserRuntime, HealthStatus.Error, HealthFinding.BrowserRuntimeMissing);
        }

        return info switch
        {
            { Version: null } => new HealthCheckItem(HealthCheckArea.BrowserRuntime, HealthStatus.Error, HealthFinding.BrowserRuntimeMissing)
            {
                MinimumVersion = info.MinimumVersion,
            },
            { IsSupported: false } => new HealthCheckItem(HealthCheckArea.BrowserRuntime, HealthStatus.Warning, HealthFinding.BrowserRuntimeOutdated)
            {
                Version = info.Version,
                MinimumVersion = info.MinimumVersion,
            },
            _ => new HealthCheckItem(HealthCheckArea.BrowserRuntime, HealthStatus.Ok, HealthFinding.BrowserRuntimeSupported)
            {
                Version = info.Version,
                MinimumVersion = info.MinimumVersion,
            },
        };
    }

    private async Task<HealthCheckItem> CheckDatabaseAsync(IStorageReader storage, HealthCheckDepth depth, CancellationToken cancellationToken)
    {
        int supported = StorageSchema.LatestVersion;
        DatabaseResult? read = null;
        DatabaseResult result;
        try
        {
            result = await storage.ReadAsync(
                (connection, transaction) => read = ReadDatabase(connection, transaction, depth, cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is SqliteException or InvalidOperationException)
        {
            CheckFailed(_logger, HealthCheckArea.MailDatabase, exception);

            // 檢查遇到損毀的頁面時 SQLite 自行結束了讀取交易，讀取端之後提交交易才失敗：檢查的結果已經在手上
            if (read is null)
            {
                // 無法開啟（檔案不是資料庫、被鎖住）或無法切換為 WAL 的資料庫
                return new HealthCheckItem(HealthCheckArea.MailDatabase, HealthStatus.Error, HealthFinding.DatabaseUnavailable) { SupportedSchemaVersion = supported };
            }

            result = read;
        }

        HealthCheckItem item = new(HealthCheckArea.MailDatabase, HealthStatus.Ok, HealthFinding.DatabaseHealthy)
        {
            SchemaVersion = result.SchemaVersion,
            SupportedSchemaVersion = supported,
        };

        if (result.IntegrityProblems is > 0 and var problems)
        {
            return item with { Status = HealthStatus.Error, Finding = HealthFinding.DatabaseIntegrityFailed, Action = HealthAction.RestoreFromBackup, Count = problems };
        }

        return result.SchemaVersion == supported
            ? item
            : item with { Status = HealthStatus.Error, Finding = HealthFinding.DatabaseSchemaMismatch };
    }

    /// <summary>
    /// 讀出 schema 版本；完整檢查時另做 <c>quick_check</c>。檢查發現的問題以列回報；資料庫已經開啟、讀得到版本，檢查卻在途中以錯誤中止（損毀的頁面、I/O 錯誤）時也算一個問題。取消造成的中斷不算。
    /// </summary>
    private static DatabaseResult ReadDatabase(SqliteConnection connection, SqliteTransaction transaction, HealthCheckDepth depth, CancellationToken cancellationToken)
    {
        int version = Convert.ToInt32(Scalar(connection, transaction, "PRAGMA user_version"), CultureInfo.InvariantCulture);
        if (depth != HealthCheckDepth.Full)
        {
            return new DatabaseResult(version, null);
        }

        int problems = SqliteInterrupt.Run(
            connection,
            () =>
            {
                try
                {
                    using SqliteCommand command = connection.CreateCommand();
                    command.Transaction = transaction;
                    command.CommandText = "PRAGMA quick_check";
                    using SqliteDataReader reader = command.ExecuteReader();
                    var rows = new List<string>();
                    while (reader.Read())
                    {
                        rows.Add(reader.GetString(0));
                    }

                    return rows is ["ok"] ? 0 : Math.Max(rows.Count, 1);
                }
                catch (SqliteException exception) when (exception.SqliteErrorCode != SQLitePCL.raw.SQLITE_INTERRUPT)
                {
                    return 1;
                }
            },
            cancellationToken);
        return new DatabaseResult(version, problems);
    }

    private static HealthCheckItem CheckSearchIndex(SearchIndexProgress progress)
    {
        if (progress.IsBackfilling)
        {
            return new HealthCheckItem(HealthCheckArea.SearchIndex, HealthStatus.Ok, HealthFinding.SearchIndexUpdating) { Count = progress.Pending, Total = progress.Total };
        }

        return progress.Pending > 0
            ? new HealthCheckItem(HealthCheckArea.SearchIndex, HealthStatus.Warning, HealthFinding.SearchIndexNeedsRebuild)
            {
                Action = HealthAction.RebuildSearchIndex,
                Count = progress.Pending,
                Total = progress.Total,
            }
            : new HealthCheckItem(HealthCheckArea.SearchIndex, HealthStatus.Ok, HealthFinding.SearchIndexCurrent) { Count = 0, Total = progress.Total };
    }

    private async Task<IReadOnlyList<HealthCheckItem>> CheckAccountsAsync(IMailboxDirectory accounts, CancellationToken cancellationToken)
    {
        MailboxDirectory directory;
        try
        {
            directory = await accounts.GetAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // 讀不到帳號清單（通常是郵件資料庫無法讀取，資料庫的項目已經說明）時不列出帳號，其他部分照常
        catch (Exception exception)
#pragma warning restore CA1031
        {
            CheckFailed(_logger, HealthCheckArea.Account, exception);
            return [];
        }

        List<HealthCheckItem> items = [];
        foreach (AccountFolders entry in directory.Accounts)
        {
            Account account = entry.Account;
            items.Add(account.IsLocalArchive
                ? new HealthCheckItem(HealthCheckArea.Account, HealthStatus.Ok, HealthFinding.AccountLocalArchive) { Account = account.Id }
                : AccountItem(account.Id, _sources.Sync?.StatusOf(account.Id)));
        }

        return items;
    }

    private HealthCheckItem CheckDisk()
    {
        long? free = _sources.FreeSpace(_sources.Profile.Root);
        return free switch
        {
            null => new HealthCheckItem(HealthCheckArea.Disk, HealthStatus.Ok, HealthFinding.DiskSpaceUnknown),
            < HealthCheckThresholds.LowDiskSpaceBytes => new HealthCheckItem(HealthCheckArea.Disk, HealthStatus.Warning, HealthFinding.DiskSpaceLow)
            {
                Action = HealthAction.FreeDiskSpace,
                FreeBytes = free,
            },
            _ => new HealthCheckItem(HealthCheckArea.Disk, HealthStatus.Ok, HealthFinding.DiskSpaceSufficient) { FreeBytes = free },
        };
    }

    private static HealthCheckItem CheckSettings(SettingsRecovery? recovery) => recovery?.Reason switch
    {
        null => new HealthCheckItem(HealthCheckArea.Settings, HealthStatus.Ok, HealthFinding.SettingsLoaded),
        SettingsRecoveryReason.NewerVersion => new HealthCheckItem(HealthCheckArea.Settings, HealthStatus.Warning, HealthFinding.SettingsResetNewerVersion),
        _ => new HealthCheckItem(HealthCheckArea.Settings, HealthStatus.Warning, HealthFinding.SettingsResetUnreadable),
    };

    private static object? Scalar(SqliteConnection connection, SqliteTransaction transaction, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
#pragma warning disable CA2100 // 敘述是程式中的常數
        command.CommandText = sql;
#pragma warning restore CA2100
        return command.ExecuteScalar();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Health check ({Depth}) completed: {Overall}, {Problems} item(s) need attention")]
    private static partial void Completed(ILogger logger, HealthCheckDepth depth, HealthStatus overall, int problems);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The health check of {Area} failed")]
    private static partial void CheckFailed(ILogger logger, HealthCheckArea area, Exception exception);

    /// <param name="SchemaVersion">目前的 schema 版本。</param>
    /// <param name="IntegrityProblems">完整性檢查回報的問題數；沒有做完整性檢查時為 <see langword="null"/>。</param>
    private sealed record DatabaseResult(int SchemaVersion, int? IntegrityProblems);
}
