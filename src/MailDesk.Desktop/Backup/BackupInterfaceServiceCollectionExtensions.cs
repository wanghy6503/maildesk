using MailDesk.Core.Backup;
using MailDesk.Desktop.SettingsCenter;
using MailDesk.Presentation.Backup;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Startup;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Backup;

/// <summary>把設定中心的「備份」與「還原」頁、檔案選擇對話框、開啟還原的設定檔與啟動時換入的通知註冊進相依注入容器。</summary>
internal static class BackupInterfaceServiceCollectionExtensions
{
    /// <summary>
    /// 不是範例資料時，在設定中心「資料與維護」加入「備份」（順序 100）與「還原」（順序 200），並在主機啟動時以通知列說明這次啟動換入還原資料的結果。
    /// 以範例資料啟動時沒有郵件資料庫，不登錄。
    /// </summary>
    /// <remarks>
    /// 容器中必須另有（不是範例資料時）：備份與還原的服務（基礎設施的 <c>AddBackup</c>）、通知列（<see cref="NotificationBarService"/>）、
    /// 介面執行緒的同步內容與日誌。<see cref="IApplicationRestart"/> 有註冊時，還原到目前的設定檔之後自動重新啟動；
    /// 沒有時請使用者自己重新開啟 MailDesk。
    /// </remarks>
    public static IServiceCollection AddBackupInterface(this IServiceCollection services, StartupOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        if (options.SampleData)
        {
            return services;
        }

        services.TryAddSingleton<IBackupFileDialogs, WpfBackupFileDialogs>();
        services.TryAddSingleton<IProfileLauncher>(provider => new ProcessProfileLauncher(provider.GetRequiredService<ILogger<ProcessProfileLauncher>>()));
        services.AddSettingsCenterPage<BackupPageViewModel, BackupPageView>(
            BackupSettingsPages.Backup,
            (provider, context) => new BackupPageViewModel(
                new BackupPageServices(
                    provider.GetRequiredService<IBackupService>(),
                    provider.GetRequiredService<IBackupFileDialogs>(),
                    provider.GetRequiredService<SynchronizationContext>())
                {
                    ReportFailure = Reporter(provider),
                },
                context));
        services.AddSettingsCenterPage<RestorePageViewModel, RestorePageView>(
            BackupSettingsPages.Restore,
            (provider, context) => new RestorePageViewModel(
                new RestorePageServices(
                    provider.GetRequiredService<IRestoreService>(),
                    provider.GetRequiredService<IBackupFileDialogs>(),
                    provider.GetRequiredService<IProfileLauncher>(),
                    provider.GetService<IApplicationRestart>(),
                    provider.GetRequiredService<TimeProvider>(),
                    provider.GetRequiredService<SynchronizationContext>())
                {
                    ReportFailure = Reporter(provider),
                },
                context));
        services.AddHostedService(provider => new RestoreSwapNoticeService(
            RestoreStagingStartup.Outcome,
            provider.GetRequiredService<NotificationBarService>(),
            provider.GetRequiredService<SynchronizationContext>()));
        return services;
    }

    private static Action<Exception> Reporter(IServiceProvider provider)
    {
        ILogger logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger("MailDesk.Backup");
        return exception => BackupLog.PageFailed(logger, exception);
    }
}

internal static partial class BackupLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "A backup or restore page action failed unexpectedly")]
    public static partial void PageFailed(ILogger logger, Exception exception);
}
