using MailDesk.Core.Diagnostics;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Core.Settings;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Serilog.Core;

namespace MailDesk.Infrastructure.Diagnostics;

public static class DiagnosticsServiceCollectionExtensions
{
    /// <summary>
    /// 健康檢查（<see cref="IHealthCheckService"/>、<see cref="IHealthCheckResults"/> 與啟動 1 分鐘後的背景檢查）、
    /// 診斷匯出（<see cref="IDiagnosticsExportService"/>）與詳細記錄（<see cref="IVerboseLogging"/>，主機啟動時套用保存的結束時間）。
    /// </summary>
    /// <remarks>
    /// 容器中必須另有：<see cref="ProfileLayout"/>、<see cref="ISettingsStore"/>、<see cref="TimeProvider"/>、日誌，
    /// 以及建立檔案日誌時使用的 <see cref="LoggingLevelSwitch"/>。以下有登錄時才檢查或包含對應的部分：
    /// <see cref="IStorageReader"/>（郵件資料庫與它的統計）、<see cref="IBrowserRuntimeProbe"/>、<see cref="ISearchIndexStatus"/>、
    /// <see cref="IMailboxDirectory"/> 與 <see cref="IMailSyncService"/>（帳號）、<see cref="IDiagnosticsEnvironmentSource"/>（環境）。
    /// </remarks>
    public static IServiceCollection AddDiagnostics(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton(provider => new HealthCheckService(
            new HealthCheckSources(
                provider.GetRequiredService<ProfileLayout>(),
                provider.GetRequiredService<ISettingsStore>(),
                provider.GetRequiredService<TimeProvider>())
            {
                Storage = provider.GetService<IStorageReader>(),
                Browser = provider.GetService<IBrowserRuntimeProbe>(),
                SearchIndex = provider.GetService<ISearchIndexStatus>(),
                Accounts = provider.GetService<IMailboxDirectory>(),
                Sync = provider.GetService<IMailSyncService>(),
            },
            provider.GetRequiredService<ILogger<HealthCheckService>>()));
        services.TryAddSingleton<IHealthCheckService>(provider => provider.GetRequiredService<HealthCheckService>());
        services.TryAddSingleton<IHealthCheckResults>(provider => provider.GetRequiredService<HealthCheckService>());
        services.AddHostedService(provider => new HealthCheckStartupRun(
            provider.GetRequiredService<IHealthCheckService>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<HealthCheckStartupRun>>()));

        services.TryAddSingleton<IDiagnosticsExportService>(provider => new DiagnosticsExportService(
            provider.GetRequiredService<ProfileLayout>(),
            provider.GetRequiredService<IHealthCheckService>(),
            provider.GetService<IStorageReader>(),
            provider.GetService<IDiagnosticsEnvironmentSource>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<DiagnosticsExportService>>()));

        services.TryAddSingleton(provider => new VerboseLoggingService(
            provider.GetRequiredService<LoggingLevelSwitch>(),
            provider.GetRequiredService<ISettingsStore>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<VerboseLoggingService>>()));
        services.TryAddSingleton<IVerboseLogging>(provider => provider.GetRequiredService<VerboseLoggingService>());
        services.AddHostedService(provider => provider.GetRequiredService<VerboseLoggingService>());
        return services;
    }
}
