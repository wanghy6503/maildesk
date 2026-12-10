using MailDesk.Core.Accounts;
using MailDesk.Core.Calendar;
using MailDesk.Core.Notifications;
using MailDesk.Core.Restore;
using MailDesk.Core.Settings;
using MailDesk.Infrastructure.Calendar.Storage;
using MailDesk.Infrastructure.Calendar.Writes;
using MailDesk.Infrastructure.Dav;
using MailDesk.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Calendar.Sync;

/// <summary>行事曆的儲存、同步與寫入的相依注入註冊。</summary>
public static class CalendarSyncServiceCollectionExtensions
{
    /// <summary>
    /// 註冊行事曆的儲存（<see cref="CalendarStore"/>，也是 <see cref="ICalendarResourceSource"/>）、行事曆清單與本機的顯示設定
    /// （<see cref="ICalendarDirectory"/>、<see cref="ICalendarDisplaySettings"/>）、同步（<see cref="ICalendarSync"/>，並登錄為主機服務：
    /// 主機啟動時開始同步開啟的帳號）、寫入（<see cref="ICalendarWrites"/>）、事件的編輯與復原（<see cref="CalendarEditingServiceCollectionExtensions.AddCalendarEditing"/>），
    /// 以及 DAV 核心。送出意圖時以容器中的 <see cref="ICalendarInvitationPlanner"/> 記錄要寄的邀請。
    /// </summary>
    /// <remarks>
    /// 容器中必須另有郵件儲存（寫入者、讀取端與變更集）、<see cref="ICalendarSeriesSpans"/>（展開引擎）、<see cref="ISettingsStore"/>、
    /// <see cref="IAccountSettingsStore"/>、<see cref="ISecretStore"/> 與日誌。有 <see cref="ICalendarAccessTokens"/> 時 Google 帳號可以開啟同步；
    /// 有 <see cref="IRestoreHold"/> 時暫停期間不同步、不送出。資料庫必須在啟動主機之前移轉到最新版本。
    /// </remarks>
    public static IServiceCollection AddCalendarSync(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddDav();
        services.TryAddSingleton(provider => new CalendarStore(
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<ICalendarSeriesSpans>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<CalendarStore>>()));
        services.TryAddSingleton<ICalendarResourceSource>(provider => provider.GetRequiredService<CalendarStore>());
        services.TryAddSingleton(provider => new CalendarDirectory(provider.GetRequiredService<CalendarStore>(), provider.GetRequiredService<ISettingsStore>()));
        services.TryAddSingleton<ICalendarDirectory>(provider => provider.GetRequiredService<CalendarDirectory>());
        services.TryAddSingleton<ICalendarDisplaySettings>(provider => provider.GetRequiredService<CalendarDirectory>());
        services.TryAddSingleton<ICalendarAccountAccess>(provider => new CalendarAccountAccess(
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<IAccountSettingsStore>(),
            provider.GetRequiredService<ISecretStore>(),
            provider.GetService<ICalendarAccessTokens>()));
        services.TryAddSingleton(provider => new CalendarChangeSender(
            provider.GetRequiredService<CalendarStore>(),
            provider.GetRequiredService<ILogger<CalendarChangeSender>>(),
            provider.GetService<IRestoreHold>(),
            provider.GetService<ICalendarInvitationPlanner>()));
        services.TryAddSingleton(provider => new CalendarSyncService(
            provider.GetRequiredService<CalendarStore>(),
            provider.GetRequiredService<DavConnector>(),
            provider.GetRequiredService<ICalendarAccountAccess>(),
            provider.GetRequiredService<CalendarChangeSender>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<CalendarSyncService>>(),
            provider.GetService<IChangeSetFeed>(),
            provider.GetService<IRestoreHold>()));
        services.TryAddSingleton<ICalendarSync>(provider => provider.GetRequiredService<CalendarSyncService>());
        services.TryAddSingleton<ICalendarSyncTrigger>(provider => provider.GetRequiredService<CalendarSyncService>());
        services.AddSingleton<IHostedService>(provider => provider.GetRequiredService<CalendarSyncService>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAccountCredentialsListener, CalendarSyncService>(provider => provider.GetRequiredService<CalendarSyncService>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, CalendarMailArrivals>(provider => new CalendarMailArrivals(
            provider.GetService<INewMailWatch>(),
            provider.GetService<IChangeSetFeed>(),
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<CalendarSyncService>().CalendarMailArrived,
            provider.GetRequiredService<ILogger<CalendarMailArrivals>>())));
        services.TryAddSingleton<ICalendarWrites>(provider => new CalendarWriteService(
            provider.GetRequiredService<CalendarStore>(),
            provider.GetRequiredService<ICalendarDirectory>(),
            provider.GetRequiredService<ICalendarSyncTrigger>()));
        services.AddCalendarEditing();
        return services;
    }
}
