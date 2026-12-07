using Dapper;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Maintenance;
using MailDesk.Infrastructure.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Maintenance;

/// <summary>
/// 以所有登錄的 <see cref="IAccountSettingsCleaner"/> 移除已不存在的帳號的逐帳號設定：讀出郵件資料庫中目前存在的帳號，
/// 交給每個清理者。移除帳號之後與啟動後的背景清理共用這個流程。
/// </summary>
/// <remarks>
/// 一個清理者失敗只記錄在日誌，不影響其他清理者，下一次清理再試。讀取帳號失敗時這次不清理：
/// 以空的帳號清單清理會移除所有帳號的設定。可以從任何執行緒呼叫。
/// </remarks>
public sealed partial class AccountSettingsCleanup
{
    private readonly IStorageReader _reader;
    private readonly IAccountSettingsCleaner[] _cleaners;
    private readonly ILogger<AccountSettingsCleanup> _logger;

    /// <param name="reader">讀取目前存在的帳號。</param>
    /// <param name="cleaners">所有擁有逐帳號設定的區段的清理者。</param>
    /// <param name="logger">日誌；只記錄數量與失敗的種類。</param>
    public AccountSettingsCleanup(IStorageReader reader, IEnumerable<IAccountSettingsCleaner> cleaners, ILogger<AccountSettingsCleanup> logger)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(cleaners);
        ArgumentNullException.ThrowIfNull(logger);
        _reader = reader;
        _cleaners = [.. cleaners];
        _logger = logger;
    }

    /// <summary>讀出目前存在的帳號，以每個清理者移除其他帳號的設定。</summary>
    /// <returns>失敗的清理者數；0 表示全部完成。</returns>
    /// <exception cref="OperationCanceledException">讀取帳號時被取消；這時沒有任何清理者被呼叫。</exception>
    public async Task<int> CleanUpAsync(CancellationToken cancellationToken)
    {
        HashSet<AccountId> existing = await _reader.ReadAsync(
            (connection, transaction) => connection.Query<long>("SELECT id FROM account", transaction: transaction).Select(id => new AccountId(id)).ToHashSet(),
            cancellationToken).ConfigureAwait(false);
        int failed = 0;
        foreach (IAccountSettingsCleaner cleaner in _cleaners)
        {
            try
            {
                cleaner.RetainOnly(existing);
            }
#pragma warning disable CA1031 // 一個區段保存失敗不影響其他區段；下一次清理再試
            catch (Exception exception)
#pragma warning restore CA1031
            {
                failed++;
                CleanerFailed(_logger, cleaner.GetType().Name, exception.GetType().Name);
            }
        }

        CleanupFinished(_logger, existing.Count, _cleaners.Length, failed);
        return failed;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The per-account settings cleaner {Cleaner} failed ({ErrorKind}); the next cleanup retries it")]
    private static partial void CleanerFailed(ILogger logger, string cleaner, string errorKind);

    [LoggerMessage(Level = LogLevel.Information, Message = "Per-account settings kept for {Accounts} account(s) by {Cleaners} cleaner(s); {Failed} failed")]
    private static partial void CleanupFinished(ILogger logger, int accounts, int cleaners, int failed);
}

/// <summary>
/// 啟動後在背景清理一次設定檔中屬於已不存在帳號的設定，避免郵件資料庫重新建立之後，新帳號沿用舊帳號識別碼的設定。
/// 失敗只記錄在日誌，下次啟動再試。
/// </summary>
/// <remarks>以主機服務啟動：主機在郵件資料庫移轉之後才啟動。以範例資料執行時沒有郵件資料庫，不要登錄。</remarks>
public sealed partial class AccountSettingsStartupCleanup : BackgroundService
{
    private readonly AccountSettingsCleanup _cleanup;
    private readonly ILogger<AccountSettingsStartupCleanup> _logger;

    public AccountSettingsStartupCleanup(AccountSettingsCleanup cleanup, ILogger<AccountSettingsStartupCleanup> logger)
    {
        ArgumentNullException.ThrowIfNull(cleanup);
        ArgumentNullException.ThrowIfNull(logger);
        _cleanup = cleanup;
        _logger = logger;
    }

    /// <summary>在背景清理一次。</summary>
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        // 啟動流程在介面執行緒上呼叫，第一個等待之前的工作也不佔用它
        Task.Run(() => RunAsync(stoppingToken), stoppingToken);

#pragma warning disable CA1031 // 清理的任何失敗都只記錄；下次啟動再試
    private async Task RunAsync(CancellationToken stoppingToken)
    {
        try
        {
            await _cleanup.CleanUpAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            StartupCleanupFailed(_logger, exception);
        }
    }
#pragma warning restore CA1031

    [LoggerMessage(Level = LogLevel.Warning, Message = "Cleaning up the settings of removed accounts after startup failed; it is retried at the next start")]
    private static partial void StartupCleanupFailed(ILogger logger, Exception exception);
}
