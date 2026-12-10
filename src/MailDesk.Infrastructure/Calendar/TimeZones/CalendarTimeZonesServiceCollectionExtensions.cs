using MailDesk.Core.Calendar;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MailDesk.Infrastructure.Calendar.TimeZones;

/// <summary>事件編輯用的時區的相依注入註冊。</summary>
public static class CalendarTimeZonesServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="ICalendarTimeZones"/>（<see cref="CalendarTimeZoneCatalog"/>，單一實例）；本機時區取自容器中的 <see cref="TimeProvider"/>，
    /// 沒有時使用系統的。已註冊過時不覆寫。
    /// </summary>
    public static IServiceCollection AddCalendarTimeZones(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ICalendarTimeZones>(provider => new CalendarTimeZoneCatalog(provider.GetRequiredService<TimeProvider>()));
        return services;
    }
}
