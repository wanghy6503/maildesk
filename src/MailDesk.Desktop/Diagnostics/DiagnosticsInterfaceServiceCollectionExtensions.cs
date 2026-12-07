using MailDesk.Core.Diagnostics;
using MailDesk.Core.Mailbox;
using MailDesk.Desktop.SettingsCenter;
using MailDesk.Infrastructure.Diagnostics;
using MailDesk.Presentation.Diagnostics;
using MailDesk.Presentation.Startup;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Diagnostics;

/// <summary>把診斷（健康檢查、診斷匯出、詳細記錄）與設定中心的「診斷」頁註冊進相依注入容器。</summary>
internal static class DiagnosticsInterfaceServiceCollectionExtensions
{
    /// <summary>
    /// 不是範例資料時：基礎設施的診斷服務（<see cref="DiagnosticsServiceCollectionExtensions.AddDiagnostics"/>，含啟動 1 分鐘後的背景檢查與
    /// 主機啟動時套用詳細記錄保存的結束時間）、瀏覽器元件的探測、環境資訊、檔案對話框，以及設定中心「資料與維護」的「診斷」頁（順序 500）。
    /// 以範例資料啟動時沒有郵件資料庫，不登錄。
    /// </summary>
    /// <remarks>
    /// 容器中必須另有：設定檔目錄、設定、時間、日誌、建立檔案日誌時使用的 <see cref="Serilog.Core.LoggingLevelSwitch"/>、
    /// 郵件資料庫的讀取與介面執行緒的同步內容。帳號（<see cref="IMailboxDirectory"/>、同步服務）與全文索引的進度有登錄時一併檢查。
    /// </remarks>
    public static IServiceCollection AddDiagnosticsInterface(this IServiceCollection services, StartupOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        if (options.SampleData)
        {
            return services;
        }

        services.TryAddSingleton<IBrowserRuntimeProbe, WebView2RuntimeProbe>();
        services.TryAddSingleton<IDiagnosticsEnvironmentSource>(provider => new WindowsDiagnosticsEnvironment(provider.GetRequiredService<IBrowserRuntimeProbe>()));
        services.TryAddSingleton<IDiagnosticsFileDialogs, WpfDiagnosticsFileDialogs>();
        services.AddDiagnostics();
        services.AddSettingsCenterPage<DiagnosticsPageViewModel, DiagnosticsPageView>(
            DiagnosticsSettingsPages.Diagnostics,
            (provider, context) => new DiagnosticsPageViewModel(
                new DiagnosticsPageServices(
                    provider.GetRequiredService<IHealthCheckService>(),
                    provider.GetRequiredService<IDiagnosticsExportService>(),
                    provider.GetRequiredService<IVerboseLogging>(),
                    provider.GetRequiredService<IDiagnosticsFileDialogs>(),
                    provider.GetRequiredService<TimeProvider>(),
                    provider.GetRequiredService<SynchronizationContext>())
                {
                    Accounts = provider.GetService<IMailboxDirectory>(),
                    ReportFailure = Reporter(provider),
                },
                context));
        return services;
    }

    private static Action<Exception> Reporter(IServiceProvider provider)
    {
        ILogger logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger("MailDesk.Diagnostics");
        return exception => DiagnosticsLog.PageFailed(logger, exception);
    }
}

internal static partial class DiagnosticsLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "A diagnostics page action failed unexpectedly")]
    public static partial void PageFailed(ILogger logger, Exception exception);
}
