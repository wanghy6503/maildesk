using MailDesk.Core.Calendar;
using MailDesk.Desktop.Integration;
using MailDesk.Infrastructure.Calendar.Reminders;
using MailDesk.Presentation.Calendar;
using MailDesk.Presentation.Calendar.Reminders;
using MailDesk.Presentation.Launch;
using MailDesk.Presentation.Notifications;
using MailDesk.Presentation.Startup;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Notifications;

internal static partial class CalendarReminderNotificationsServiceCollectionExtensions
{
    /// <summary>
    /// 行事曆提醒的通知：「行事曆提醒」的設定（<see cref="ICalendarReminderSettings"/>，來自通知設定）、提醒的記錄與排程
    /// （<see cref="ICalendarReminders"/>）、Windows 的呈現（<see cref="WindowsCalendarReminderPresenter"/>）與通知
    /// （<see cref="CalendarReminderNotifier"/>）。
    /// </summary>
    /// <remarks>
    /// 需要容器中已有新郵件通知的服務（<c>AddNewMailNotifications</c>：通知設定與應用程式識別的註冊）、行事曆的同步與展開
    /// （<see cref="ICalendarOccurrenceQuery"/>、<see cref="ICalendarDirectory"/>、<c>ICalendarResourceSource</c>）、郵件資料庫的寫入者與讀取端、
    /// 在行事曆中顯示某一次發生（<see cref="ICalendarOccurrenceNavigator"/>）、<see cref="ILaunchShell"/>、<see cref="TimeProvider"/>
    /// 與介面執行緒的同步內容；以範例資料啟動時不登錄。
    /// 通知由啟動流程在主視窗建立之後 <see cref="CalendarReminderNotifier.Start"/>（同時開始排程），結束時釋放（移除行事曆提醒的通知）；
    /// 系統從睡眠恢復、時間或時區改變時呼叫 <see cref="ICalendarReminders.Reevaluate"/>。以無人值守啟動時排程不開始。
    /// </remarks>
    public static IServiceCollection AddCalendarReminderNotifications(this IServiceCollection services, StartupOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        services.AddSingleton(provider => new NotificationCalendarReminderSettings(provider.GetRequiredService<INotificationSettings>()));
        services.AddSingleton<ICalendarReminderSettings>(provider => provider.GetRequiredService<NotificationCalendarReminderSettings>());
        services.AddCalendarReminders();
        services.AddSingleton(provider => new WindowsCalendarReminderPresenter(
            provider.GetRequiredService<AppIdentity>(),
            provider.GetRequiredService<AppUserModelRegistration>(),
            provider.GetRequiredService<ILogger<WindowsCalendarReminderPresenter>>()));
        services.AddSingleton<ICalendarReminderPresenter>(provider => provider.GetRequiredService<WindowsCalendarReminderPresenter>());
        services.AddSingleton(provider =>
        {
            ILogger<CalendarReminderNotifier> logger = provider.GetRequiredService<ILogger<CalendarReminderNotifier>>();
            return new CalendarReminderNotifier(new CalendarReminderNotifierServices(
                provider.GetRequiredService<ICalendarReminders>(),
                provider.GetRequiredService<ICalendarReminderPresenter>(),
                provider.GetRequiredService<INotificationSettings>(),
                provider.GetRequiredService<ICalendarOccurrenceNavigator>(),
                provider.GetRequiredService<ILaunchShell>(),

                // 無人值守的執行不應該彈出任何東西，也不把提醒記為已通知
                options.Unattended,
                provider.GetRequiredService<TimeProvider>(),
                provider.GetRequiredService<SynchronizationContext>(),
                exception => ReminderWorkFailed(logger, exception)));
        });
        return services;
    }

    /// <summary>只記錄失敗本身，不記錄事件的標題、地點或時間。</summary>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Calendar reminder notification work failed")]
    private static partial void ReminderWorkFailed(ILogger logger, Exception exception);
}
