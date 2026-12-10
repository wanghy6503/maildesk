using MailDesk.Core.Calendar;
using MailDesk.Core.Settings;
using MailDesk.Infrastructure.Calendar.Storage;
using MailDesk.Infrastructure.Calendar.Sync;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Calendar.Writes;

/// <summary>事件編輯的相依注入註冊。</summary>
public static class CalendarEditingServiceCollectionExtensions
{
    /// <summary>
    /// 註冊事件的建立、修改與刪除（<see cref="ICalendarEditing"/>）、移除被取消的事件（<see cref="ICalendarCancellations"/>）與行事曆的復原與重做
    /// （<see cref="ICalendarUndo"/>，同一個實例：<see cref="CalendarEditingService"/>），以及邀請的規劃者（<see cref="ICalendarInvitationPlanner"/>；預設不記錄任何邀請，
    /// 由用戶端寄出邀請的實作以 <c>Replace</c> 取代，或在這之前登錄）。已註冊過時不覆寫。
    /// </summary>
    /// <remarks>
    /// 容器中必須另有行事曆的儲存與同步（<c>AddCalendarSync</c> 會呼叫這個方法）、<see cref="ISettingsStore"/>（記住上次建立事件的行事曆）、
    /// <see cref="TimeProvider"/> 與日誌。
    /// </remarks>
    public static IServiceCollection AddCalendarEditing(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ICalendarInvitationPlanner, NoCalendarInvitations>();
        services.TryAddSingleton(provider => new CalendarEditingService(
            provider.GetRequiredService<CalendarStore>(),
            provider.GetRequiredService<ICalendarDirectory>(),
            provider.GetRequiredService<ISettingsStore>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<CalendarEditingService>>(),
            provider.GetService<ICalendarSyncTrigger>()));
        services.TryAddSingleton<ICalendarEditing>(provider => provider.GetRequiredService<CalendarEditingService>());
        services.TryAddSingleton<ICalendarUndo>(provider => provider.GetRequiredService<CalendarEditingService>());
        services.TryAddSingleton<ICalendarCancellations>(provider => provider.GetRequiredService<CalendarEditingService>());
        return services;
    }
}
