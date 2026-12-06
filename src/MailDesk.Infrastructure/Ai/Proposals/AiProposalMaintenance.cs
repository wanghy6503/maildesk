using MailDesk.Core.Ai.Proposals;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Ai.Proposals;

/// <summary>
/// 提案的啟動處理與定期過期：主機啟動（郵件資料庫已移轉）之後，已結束的助手對話中待確認的提案改為已過期、
/// 上次中斷時處理中的提案改為執行失敗；之後每 <see cref="Interval"/> 把超過期限的待確認提案改為已過期，
/// 讓提案清單與通知不必等到有人讀取才更新。任何失敗只記錄，下一次再試。
/// </summary>
internal sealed partial class AiProposalMaintenance(IAiProposalStore store, TimeProvider timeProvider, ILogger<AiProposalMaintenance> logger) : BackgroundService
{
    /// <summary>兩次過期檢查之間的間隔。</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.Run(() => RunAsync(stoppingToken), stoppingToken);

#pragma warning disable CA1031 // 背景的過期處理失敗只記錄；提案在採用時仍會檢查期限
    private async Task RunAsync(CancellationToken stoppingToken)
    {
        try
        {
            await store.RecoverAfterRestartAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception exception)
        {
            MaintenanceFailed(logger, exception.GetType().Name);
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(Interval, timeProvider, stoppingToken).ConfigureAwait(false);
                await store.ExpireAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                MaintenanceFailed(logger, exception.GetType().Name);
            }
        }
    }
#pragma warning restore CA1031

    [LoggerMessage(Level = LogLevel.Error, Message = "Expiring AI proposals failed ({Reason}); it is retried at the next scheduled run")]
    private static partial void MaintenanceFailed(ILogger logger, string reason);
}
