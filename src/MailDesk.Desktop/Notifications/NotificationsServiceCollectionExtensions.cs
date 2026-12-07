using MailDesk.Core.Conversion;
using MailDesk.Core.Notifications;
using MailDesk.Core.Operations;
using MailDesk.Core.Restore;
using MailDesk.Core.Settings;
using MailDesk.Desktop.Integration;
using MailDesk.Desktop.SettingsCenter;
using MailDesk.Presentation.ActivityDetails;
using MailDesk.Presentation.Launch;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Notifications;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Startup;
using MailDesk.Presentation.Workspace;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Notifications;

internal static class NotificationsServiceCollectionExtensions
{
    /// <summary>
    /// 新郵件通知的服務：設定（<see cref="INotificationSettings"/>）、Windows 的呈現與系統現況
    /// （<see cref="WindowsNotificationPresenter"/>）、應用程式識別的註冊、按通知之後的導覽、通知上的動作、
    /// 協調者（<see cref="NewMailNotifier"/>）與設定中心的頁面。
    /// </summary>
    /// <remarks>
    /// 需要容器中已有新到達的來源（<c>AddNewMailWatch</c>）、郵件操作與復原、工作脈絡、清單、獨立閱讀視窗與
    /// <see cref="AppIdentity"/>、<see cref="IUserRegistry"/>；以範例資料啟動時不登錄這些服務。
    /// 協調者由啟動流程在主視窗建立之後 <see cref="NewMailNotifier.Start"/>，結束時釋放（移除所有通知）。
    /// </remarks>
    public static IServiceCollection AddNewMailNotifications(this IServiceCollection services, StartupOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        services.AddSingleton(provider => new NotificationSettingsService(provider.GetRequiredService<ISettingsStore>()));
        services.AddSingleton<INotificationSettings>(provider => provider.GetRequiredService<NotificationSettingsService>());
        services.AddSingleton(provider => new AppUserModelRegistration(
            provider.GetRequiredService<IUserRegistry>(),
            provider.GetRequiredService<AppIdentity>(),
            provider.GetRequiredService<ILogger<AppUserModelRegistration>>()));
        services.AddSingleton(provider => new WindowsNotificationPresenter(
            provider.GetRequiredService<AppIdentity>(),
            provider.GetRequiredService<AppUserModelRegistration>(),
            ShellLauncher.Open,
            provider.GetRequiredService<ILogger<WindowsNotificationPresenter>>()));
        services.AddSingleton<INotificationPresenter>(provider => provider.GetRequiredService<WindowsNotificationPresenter>());
        services.AddSingleton<INotificationSystemState>(provider => provider.GetRequiredService<WindowsNotificationPresenter>());
        services.AddSingleton<INotificationTextConversion>(provider =>
            new DisplayNotificationTextConversion(provider.GetRequiredService<IDisplayConversion>()));
        services.AddSingleton<INotificationNavigation>(provider => new NotificationNavigation(
            provider.GetRequiredService<ILaunchShell>(),
            new ActivityNavigation(provider.GetRequiredService<WorkspaceContext>(), provider.GetRequiredService<ThreadListViewModel>()),
            provider.GetRequiredService<StandaloneReaderWindows>()));
        services.AddSingleton(provider => new NotificationActionRunner(
            provider.GetRequiredService<IMailOperations>(),
            provider.GetRequiredService<IUndoHistory>(),
            provider.GetRequiredService<INotificationNavigation>()));
        services.AddSingleton(provider =>
        {
            ILogger<NewMailNotifier> logger = provider.GetRequiredService<ILogger<NewMailNotifier>>();
            return new NewMailNotifier(new NewMailNotifierServices(
                provider.GetRequiredService<INewMailWatch>(),
                provider.GetRequiredService<INotificationPresenter>(),
                provider.GetRequiredService<INotificationSettings>(),
                provider.GetRequiredService<INotificationTextConversion>(),
                provider.GetRequiredService<NotificationActionRunner>(),
                provider.GetService<IRestoreHold>(),

                // 無人值守的執行不應該彈出任何東西；範例資料連這些服務都不登錄
                options.Unattended,
                provider.GetRequiredService<TimeProvider>(),
                provider.GetRequiredService<SynchronizationContext>(),
                exception => NotificationLog.Failed(logger, exception)));
        });
        services.AddSettingsCenterPage<NotificationsPage, NotificationsPageView>(
            NotificationsPage.Descriptor,
            (provider, _) => new NotificationsPage(
                provider.GetRequiredService<INotificationSettings>(),
                provider.GetRequiredService<INotificationSystemState>()));
        return services;
    }
}

/// <summary>新郵件通知的診斷紀錄。只記錄失敗本身，不記錄郵件的內容、位址或主旨。</summary>
internal static partial class NotificationLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "New mail notification work failed")]
    public static partial void Failed(ILogger logger, Exception exception);
}
