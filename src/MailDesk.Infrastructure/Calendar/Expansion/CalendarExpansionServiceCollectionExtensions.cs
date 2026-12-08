using MailDesk.Core.Calendar;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Calendar.Expansion;

/// <summary>重複事件的展開與發生的查詢的相依注入註冊。</summary>
public static class CalendarExpansionServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="ICalendarSeriesSpans"/>（行事曆的儲存在寫入資源時呼叫）、展開的快取與 <see cref="ICalendarOccurrenceQuery"/>（都是單一實例）。
    /// 查詢需要容器中已有 <see cref="ICalendarResourceSource"/> 與 <see cref="ICalendarDirectory"/>（行事曆的儲存與同步）以及日誌；
    /// 已註冊過時不覆寫。
    /// </summary>
    public static IServiceCollection AddCalendarExpansion(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ICalendarSeriesSpans, CalendarSeriesSpans>();
        services.TryAddSingleton(_ => new CalendarExpansionCache());
        services.TryAddSingleton<ICalendarOccurrenceQuery>(provider => new CalendarOccurrenceQuery(
            provider.GetRequiredService<ICalendarResourceSource>(),
            provider.GetRequiredService<ICalendarDirectory>(),
            provider.GetRequiredService<CalendarExpansionCache>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<CalendarOccurrenceQuery>>()));
        return services;
    }
}
