using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Ai.Gateway;

/// <summary>
/// 主機啟動後：把上次結束時還在排隊或執行中的任務標為已取消（應用程式結束），再定期刪除超過保留期限的任務與用量紀錄。
/// 失敗只記錄，應用程式照常執行。
/// </summary>
public sealed partial class AiGatewayMaintenanceService : BackgroundService
{
    private readonly AiGateway _gateway;
    private readonly AiGatewayOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<AiGatewayMaintenanceService> _logger;

    public AiGatewayMaintenanceService(AiGateway gateway, AiGatewayOptions options, TimeProvider time, ILogger<AiGatewayMaintenanceService> logger)
    {
        ArgumentNullException.ThrowIfNull(gateway);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _gateway = gateway;
        _options = options;
        _time = time;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await _gateway.InitializeAsync(stoppingToken).ConfigureAwait(false);
            while (!stoppingToken.IsCancellationRequested)
            {
                await _gateway.PruneAsync(stoppingToken).ConfigureAwait(false);
                await Task.Delay(_options.MaintenanceInterval, _time, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // 應用程式結束
        }
#pragma warning disable CA1031 // 沒有人等待的背景工作失敗：記錄為錯誤，應用程式繼續執行
        catch (Exception exception)
#pragma warning restore CA1031
        {
            MaintenanceFailed(_logger, exception);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The AI task maintenance failed; it runs again at the next start")]
    private static partial void MaintenanceFailed(ILogger logger, Exception exception);
}
