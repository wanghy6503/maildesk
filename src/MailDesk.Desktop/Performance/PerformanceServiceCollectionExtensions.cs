using MailDesk.Core.Scheduling;
using MailDesk.Core.Settings;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Diagnostics;
using MailDesk.Infrastructure.Storage;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Workspace;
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
    /// 是否開啟在啟動時決定一次，執行中才開啟詳細記錄不會啟動停頓監測。
    /// 容器中必須另有記錄層級的開關、設定檔與時間來源；同步服務、本機排程與變更集的來源不在容器中時（以範例資料啟動），
    /// 控制通道的 <c>resume</c> 不做任何事，訂閱數回報為未知。
    /// </summary>
    public static IServiceCollection AddPerformanceMonitoring(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton(provider => PerformanceSettings.Read(IsVerboseAtStartup(provider)));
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
            provider.GetService<IChangeSetFeed>(),
            dispatcher => provider.GetService<WorkspaceContext>() is { } workspace
                && provider.GetService<ReadingViewModel>() is { } reading
                && provider.GetService<ThreadListViewModel>() is { } list
                    ? new InteractionTimings(workspace, reading, list, dispatcher)
                    : null));
        return services;
    }

    /// <summary>
    /// 啟動時詳細記錄是否開啟：層級開關已經是偵錯，或設定檔保存的詳細記錄結束時間還沒到。
    /// 主機先建立所有主機服務、之後才依序啟動，建立停頓監測時詳細記錄的服務還沒有把保存的時間套用到開關上，
    /// 所以除了開關也直接讀保存的結束時間，結果才不受主機服務的註冊順序影響。
    /// </summary>
    private static bool IsVerboseAtStartup(IServiceProvider provider)
    {
        if (provider.GetRequiredService<LoggingLevelSwitch>().MinimumLevel <= LogEventLevel.Debug)
        {
            return true;
        }

        DateTimeOffset? until = provider.GetRequiredService<ISettingsStore>()
            .Read<DiagnosticsSettings?>(DiagnosticsSettings.SectionName, null)?.VerboseUntil;
        return until > provider.GetRequiredService<TimeProvider>().GetUtcNow();
    }
}
