using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Maintenance;
using MailDesk.Core.Settings;
using MailDesk.Desktop.SettingsCenter;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Maintenance;
using MailDesk.Presentation.Notifications;
using MailDesk.Presentation.Startup;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Maintenance;

/// <summary>把快取與帳號資料管理的介面註冊進相依注入容器。</summary>
internal static class MaintenanceInterfaceServiceCollectionExtensions
{
    /// <summary>
    /// 不是範例資料時：在設定中心「資料與維護」加入「儲存空間」頁（順序 400）；登錄介面層擁有的逐帳號設定的清理者
    /// （資料夾窗格的收合狀態、新郵件通知的逐帳號開關、撰寫的預設寄件身分）；註冊移除帳號的流程（<see cref="AccountRemovalFlow"/>，設定中心的帳號頁也使用它）
    /// 與「移除帳號」命令（<see cref="AccountRemovalCommands"/>；由程式進入點在介面執行緒的同步內容裝上之後綁到命令登錄表，因為它的短暫通知與確認在建立時擷取同步內容）。以範例資料啟動時沒有郵件資料庫，不登錄。
    /// </summary>
    /// <remarks>
    /// 容器中必須另有（不是範例資料時）：基礎設施的 <c>AddMaintenance</c>、設定檔、新郵件通知的設定（<see cref="NotificationSettingsService"/>）、寄件身分的管理、
    /// 命令登錄表、主視窗的確認服務與短暫通知、介面執行緒的同步內容與日誌。
    /// </remarks>
    public static IServiceCollection AddMaintenanceInterface(this IServiceCollection services, StartupOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        if (options.SampleData)
        {
            return services;
        }

        services.AddSingleton<IAccountSettingsCleaner>(provider => new FolderPaneSettingsCleaner(provider.GetRequiredService<ISettingsStore>()));
        services.AddSingleton<IAccountSettingsCleaner>(provider => new NotificationSettingsCleaner(provider.GetRequiredService<NotificationSettingsService>()));
        services.AddSingleton<IAccountSettingsCleaner>(provider => new ComposeSettingsCleaner(
            provider.GetRequiredService<ISettingsStore>(),
            () => AllIdentities(provider.GetRequiredService<IIdentityManager>())));
        services.TryAddSingleton(provider => new AccountRemovalFlow(provider.GetRequiredService<IAccountRemoval>(), Reporter(provider)));
        services.TryAddSingleton(provider => new AccountRemovalCommands(
            provider.GetRequiredService<AccountRemovalFlow>(),
            provider.GetRequiredService<ConfirmationService>(),
            provider.GetRequiredService<ToastService>()));
        services.AddSettingsCenterPage<StoragePageViewModel, StoragePageView>(
            StorageSettingsPages.Storage,
            (provider, context) => new StoragePageViewModel(
                new StoragePageServices(
                    provider.GetRequiredService<IStorageMaintenance>(),
                    provider.GetRequiredService<ISearchIndexRebuild>(),
                    provider.GetRequiredService<SynchronizationContext>())
                {
                    ReportFailure = Reporter(provider),
                },
                context));
        return services;
    }

    private static Action<Exception> Reporter(IServiceProvider provider)
    {
        ILogger logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger("MailDesk.Maintenance");
        return exception => MaintenanceLog.ActionFailed(logger, exception);
    }

    /// <summary>
    /// 所有帳號（包含停用中的）的寄件身分。清理者的介面是同步的，而且在背景執行緒上呼叫，所以在執行緒集區上讀取並等它完成；
    /// 讀取失敗時擲出例外，這次清理就略過撰寫的偏好。
    /// </summary>
    private static IReadOnlyList<SendingIdentity> AllIdentities(IIdentityManager identities) =>
        [.. Task.Run(() => identities.ListAsync()).GetAwaiter().GetResult().SelectMany(account => account.Identities)];

}

internal static partial class MaintenanceLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "A storage maintenance or account removal action failed unexpectedly")]
    public static partial void ActionFailed(ILogger logger, Exception exception);
}
