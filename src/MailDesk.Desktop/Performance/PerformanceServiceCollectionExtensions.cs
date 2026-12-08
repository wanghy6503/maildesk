using MailDesk.Core.Scheduling;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog.Core;
using Serilog.Events;

namespace MailDesk.Desktop.Performance;

/// <summary>把量測用的監測與控制通道註冊進相依注入容器。</summary>
internal static class PerformanceServiceCollectionExtensions
{
    /// <summary>
    /// 註冊介面停頓的監測與量測控制通道。兩者都是主機服務，而且都預設關閉：
    /// 沒有設定對應的環境變數（詳細記錄開啟時也會開啟停頓監測）時，啟動不做任何事。
    /// 容器中必須另有記錄層級的開關；同步服務、本機排程與變更集的來源不在容器中時（以範例資料啟動），
    /// 控制通道的 <c>resume</c> 不做任何事，訂閱數回報為未知。
    /// </summary>
    public static IServiceCollection AddPerformanceMonitoring(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton(provider => PerformanceSettings.Read(
            provider.GetRequiredService<LoggingLevelSwitch>().MinimumLevel <= LogEventLevel.Debug));
        services.AddSingleton(provider => new UiStallMonitor(
            provider.GetRequiredService<PerformanceSettings>(),
            provider.GetRequiredService<ILogger<UiStallMonitor>>()));
        services.AddSingleton<IHostedService>(provider => provider.GetRequiredService<UiStallMonitor>());
        services.AddSingleton<IHostedService>(provider => new PerformanceControlServer(
            provider.GetRequiredService<PerformanceSettings>(),
            provider.GetRequiredService<UiStallMonitor>(),
            provider.GetRequiredService<ILogger<PerformanceControlServer>>(),
            provider.GetService<IMailSyncService>(),
            provider.GetService<ILocalScheduler>(),
            provider.GetService<IChangeSetFeed>()));
        return services;
    }
}
