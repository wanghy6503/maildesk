using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Calendar.Reminders;

/// <summary>行事曆提醒的排程的相依注入註冊。</summary>
public static class CalendarRemindersServiceCollectionExtensions
{
    /// <summary>
    /// 註冊提醒的記錄（<see cref="CalendarAlarmStore"/>）與排程（<see cref="CalendarReminderScheduler"/>，也是 <see cref="ICalendarReminders"/>），都是單一實例。
    /// 需要容器中已有郵件資料庫的寫入者與讀取端、<see cref="ICalendarOccurrenceQuery"/>、<see cref="ICalendarDirectory"/>、
    /// <see cref="ICalendarResourceSource"/>（行事曆的同步與展開）、<see cref="ICalendarReminderSettings"/> 與日誌。
    /// 排程由使用它的通知在 <see cref="ICalendarReminders.Start"/> 之後才開始；已註冊過時不覆寫。
    /// </summary>
    public static IServiceCollection AddCalendarReminders(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(provider => new CalendarAlarmStore(
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton(provider => new CalendarReminderScheduler(
            provider.GetRequiredService<ICalendarOccurrenceQuery>(),
            provider.GetRequiredService<ICalendarDirectory>(),
            provider.GetRequiredService<ICalendarResourceSource>(),
            provider.GetRequiredService<CalendarAlarmStore>(),
            provider.GetRequiredService<ICalendarReminderSettings>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<CalendarReminderScheduler>>()));
        services.TryAddSingleton<ICalendarReminders>(provider => provider.GetRequiredService<CalendarReminderScheduler>());
        return services;
    }
}
