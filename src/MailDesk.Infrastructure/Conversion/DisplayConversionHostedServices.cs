using MailDesk.Infrastructure.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Conversion;

/// <summary>啟動時在背景讀取帳號覆寫；讀取完成之前每個帳號都沿用全域模式。</summary>
internal sealed partial class DisplayConversionStartup(DisplayConversionService service, ILogger<DisplayConversionStartup> logger) : BackgroundService
{
#pragma warning disable CA1031 // 讀取失敗只記錄：帳號沿用全域，下一次帳號變更時再讀
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.Run(
        async () =>
        {
            try
            {
                await service.LoadAccountModesAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                LoadFailed(logger, exception.GetType().Name);
            }
        },
        stoppingToken);
#pragma warning restore CA1031

    [LoggerMessage(Level = LogLevel.Warning, Message = "Loading the per-account display conversion overrides failed ({Reason}); every account follows the global mode for now")]
    private static partial void LoadFailed(ILogger logger, string reason);
}

/// <summary>每 <see cref="Interval"/> 回收一次衍生內容（第一次在啟動之後）。任何失敗只記錄，下一次排程再試。</summary>
internal sealed partial class DerivedContentMaintenance(
    DerivedContentCache cache,
    IEnumerable<IContentReferenceSource> sources,
    TimeProvider timeProvider,
    ILogger<DerivedContentMaintenance> logger) : BackgroundService
{
    /// <summary>兩次回收之間的間隔，與內文快取的回收相同。</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    private readonly IContentReferenceSource[] _sources = [.. sources];

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.Run(() => RunAsync(stoppingToken), stoppingToken);

#pragma warning disable CA1031 // 背景回收的任何失敗都只記錄
    private async Task RunAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(Interval, timeProvider, stoppingToken).ConfigureAwait(false);
                await cache.CollectAsync(_sources, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                CollectionFailed(logger, exception.GetType().Name);
            }
        }
    }
#pragma warning restore CA1031

    [LoggerMessage(Level = LogLevel.Error, Message = "Evicting derived display content failed ({Reason}); it is retried at the next scheduled run")]
    private static partial void CollectionFailed(ILogger logger, string reason);
}
