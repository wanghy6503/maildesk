using MailDesk.Core.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Diagnostics;

/// <summary>
/// 主機啟動 1 分鐘後在背景做一次不耗時的健康檢查（不做資料庫的完整性檢查），結果供需要處理中心等讀取；
/// 等待的期間讓啟動時的同步與索引先開始，帳號的狀態也比較有意義。主機停止時取消，失敗只記錄。
/// </summary>
public sealed partial class HealthCheckStartupRun : BackgroundService
{
    /// <summary>主機啟動到背景檢查的等待時間。</summary>
    public static readonly TimeSpan Delay = TimeSpan.FromMinutes(1);

    private readonly IHealthCheckService _health;
    private readonly TimeProvider _time;
    private readonly ILogger<HealthCheckStartupRun> _logger;

    public HealthCheckStartupRun(IHealthCheckService health, TimeProvider time, ILogger<HealthCheckStartupRun> logger)
    {
        ArgumentNullException.ThrowIfNull(health);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _health = health;
        _time = time;
        _logger = logger;
    }

#pragma warning disable CA1031 // 背景檢查沒有人等待：任何失敗都只記錄，應用程式照常執行
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(Delay, _time, stoppingToken).ConfigureAwait(false);
            await _health.RunAsync(HealthCheckDepth.Quick, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            Failed(_logger, exception);
        }
    }
#pragma warning restore CA1031

    [LoggerMessage(Level = LogLevel.Warning, Message = "The background health check after startup failed")]
    private static partial void Failed(ILogger logger, Exception exception);
}
